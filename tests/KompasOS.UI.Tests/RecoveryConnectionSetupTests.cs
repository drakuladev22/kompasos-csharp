using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// BLOCKER #13 — <b>bağlantını yalnız terminaldan qurmaq olurdu.</b>
///
/// <para>
/// <b>Nə sınmışdı:</b> Postgres DSN-ini və Argon2id pepper-ini yazmağın YEGANƏ yolu
/// <c>--onboard-config</c> CLI rejimi idi: terminal aç → dörd mühit dəyişəni təyin et →
/// <c>.exe</c>-ni arqumentlə işə sal → <c>%PROGRAMDATA%\KompasOS\onboard.log</c> faylını
/// oxu. Setup.exe alan qeyri-texniki müştəri üçün bu, praktiki olaraq keçilməz addımdır —
/// proqram açılır, «Konfiqurasiya faylı yoxdur» deyir və orada dayanır. Məntiq
/// <c>App.xaml.cs</c>-in içində, tək metodda kilidli idi və heç bir UI ondan istifadə
/// edə bilmirdi.
/// </para>
///
/// <para>
/// Bu testlər panelin ÜÇ qaydasını qoruyur: (1) yalnız sistem sınıq olanda açılır,
/// (2) yoxlanılmamış DSN yazılmır, (3) yazıdan sonra istifadəçi növbəti ekrana aparılır.
/// </para>
/// </summary>
public class RecoveryConnectionSetupTests
{
    private const string GoodDsn = "postgresql://u:p@db.example:5432/postgres";

    // ─────────────── 1) qapı ───────────────

    /// <summary>Config ümumiyyətlə yoxdursa panel AÇIQ olmalıdır — məhz o hal üçün var.</summary>
    [Fact]
    public async Task The_panel_opens_when_no_config_file_exists()
    {
        var vm = Build(new FakeConfig { Exists = false });

        await vm.InitializeCommand.ExecuteAsync(null);

        Assert.True(vm.IsSetupAllowed);
        Assert.Null(vm.SetupLockReason);
    }

    /// <summary>Config var, amma DSN boşdur — yenə açıq.</summary>
    [Fact]
    public async Task The_panel_opens_when_the_config_has_no_dsn()
    {
        var vm = Build(new FakeConfig { Exists = true, Config = ConfigWith(dsn: null, tenant: Guid.NewGuid()) });

        await vm.InitializeCommand.ExecuteAsync(null);

        Assert.True(vm.IsSetupAllowed);
    }

    /// <summary>
    /// TenantId yoxdursa panel açıqdır: həmin config ilə HEÇ KİM login edə bilmir
    /// (<c>Argon2PasswordAuthenticator</c> fail-closed rədd edir), yəni sistem sınıqdır.
    /// </summary>
    [Fact]
    public async Task The_panel_opens_when_the_tenant_id_is_missing()
    {
        var vm = Build(new FakeConfig { Exists = true, Config = ConfigWith(GoodDsn, tenant: null) });

        await vm.InitializeCommand.ExecuteAsync(null);

        Assert.True(vm.IsSetupAllowed);
    }

    /// <summary>Bağlantı qurulmursa açıq.</summary>
    [Fact]
    public async Task The_panel_opens_when_the_database_is_unreachable()
    {
        var vm = Build(new FakeConfig { Exists = true, Config = ConfigWith(GoodDsn, Guid.NewGuid()) },
                       healthy: false);

        await vm.InitializeCommand.ExecuteAsync(null);

        Assert.True(vm.IsSetupAllowed);
    }

    /// <summary>
    /// SAĞLAM quraşdırmada panel BAĞLIDIR. Bu, təhlükəsizlik qapısıdır: Bərpa ekranı
    /// giriş tələb etmir, ona görə işləyən sistemdə DSN-i dəyişməyə icazə vermək maşına
    /// fiziki çıxışı olan şəxsə tətbiqi ÖZ bazasına yönləndirmə imkanı verərdi.
    /// </summary>
    [Fact]
    public async Task The_panel_is_locked_on_a_healthy_installation()
    {
        var vm = Build(new FakeConfig { Exists = true, Config = ConfigWith(GoodDsn, Guid.NewGuid()) },
                       healthy: true);

        await vm.InitializeCommand.ExecuteAsync(null);

        Assert.False(vm.IsSetupAllowed);
        Assert.False(string.IsNullOrWhiteSpace(vm.SetupLockReason));
    }

    /// <summary>Qapı bağlı ikən əmr çağırılsa belə YAZI OLMUR — View-a etibar edilmir.</summary>
    [Fact]
    public async Task A_locked_panel_refuses_to_write_even_if_the_command_is_invoked()
    {
        var onboarding = new FakeOnboarding();
        var vm = Build(new FakeConfig { Exists = true, Config = ConfigWith(GoodDsn, Guid.NewGuid()) },
                       healthy: true, onboarding: onboarding);
        await vm.InitializeCommand.ExecuteAsync(null);

        vm.DsnInput = GoodDsn;
        vm.ProbeSucceeded = true;                 // ← saxta «yoxlanıldı» vəziyyəti
        await vm.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal(0, onboarding.ApplyCalls);
    }

    // ─────────────── 2) yoxlanılmamış DSN yazılmır ───────────────

    /// <summary>
    /// «Yoxla» basılmadan «Saxla» heç nə yazmır. Bu, «fayl uğurla yazıldı, proqram isə yenə
    /// açılmır» dövrəsini kəsir — əvvəl CLI verilən sətri OLDUĞU KİMİ yazırdı və səhv
    /// yalnız növbəti açılışda, tamam başqa mesajla üzə çıxırdı.
    /// </summary>
    [Fact]
    public async Task Saving_is_refused_until_the_dsn_has_been_probed()
    {
        var onboarding = new FakeOnboarding();
        var vm = Build(new FakeConfig { Exists = false }, onboarding: onboarding);
        await vm.InitializeCommand.ExecuteAsync(null);

        vm.DsnInput = GoodDsn;
        await vm.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal(0, onboarding.ApplyCalls);
        Assert.Contains("Yoxla", vm.HealthCheckMessage, StringComparison.Ordinal);
    }

    /// <summary>Uğursuz probe «yoxlanıldı» saymır.</summary>
    [Fact]
    public async Task A_failed_probe_does_not_unlock_saving()
    {
        var onboarding = new FakeOnboarding { CanConnect = false };
        var vm = Build(new FakeConfig { Exists = false }, onboarding: onboarding);
        await vm.InitializeCommand.ExecuteAsync(null);

        vm.DsnInput = "zibil";
        await vm.ProbeCommand.ExecuteAsync(null);

        Assert.False(vm.ProbeSucceeded);

        await vm.SaveConnectionCommand.ExecuteAsync(null);
        Assert.Equal(0, onboarding.ApplyCalls);
    }

    /// <summary>
    /// Bağlantı var, sxem yox — bu, DSN səhvi DEYİL. İstifadəçi miqrasiyalara yönləndirilir,
    /// çünki iki halın həlli TAMAMİLƏ FƏRQLİDİR.
    /// </summary>
    [Fact]
    public async Task A_reachable_database_without_the_schema_is_reported_separately()
    {
        var onboarding = new FakeOnboarding { CanConnect = true, SchemaReady = false };
        var vm = Build(new FakeConfig { Exists = false }, onboarding: onboarding);
        await vm.InitializeCommand.ExecuteAsync(null);

        vm.DsnInput = GoodDsn;
        await vm.ProbeCommand.ExecuteAsync(null);

        Assert.True(vm.ProbeSucceeded);   // DSN düzgündür → yazıla bilər
        Assert.True(vm.SchemaMissing);    // …lakin miqrasiyalar lazımdır
    }

    /// <summary>Səhv formatlı UUID yazılmır — sükutla «yoxdur» sayılsaydı tenant itərdi.</summary>
    [Fact]
    public async Task A_malformed_tenant_id_blocks_the_write()
    {
        var onboarding = new FakeOnboarding();
        var vm = Build(new FakeConfig { Exists = false }, onboarding: onboarding);
        await vm.InitializeCommand.ExecuteAsync(null);

        vm.DsnInput = GoodDsn;
        await vm.ProbeCommand.ExecuteAsync(null);
        vm.TenantIdInput = "bu-uuid-deyil";
        await vm.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal(0, onboarding.ApplyCalls);
    }

    // ─────────────── 3) yazıdan sonra növbəti addım ───────────────

    /// <summary>
    /// TenantId olmadan yazılan config ilə login MÜMKÜN DEYİL — istifadəçi Login-ə yox,
    /// sihirbaza aparılır. Əks halda o, boş Login ekranında «parolum düz idi, niyə girmir?»
    /// dövrəsinə düşür.
    /// </summary>
    [Fact]
    public async Task After_saving_without_a_tenant_the_user_is_sent_to_the_setup_wizard()
    {
        var nav = new FakeNav();
        var onboarding = new FakeOnboarding { TenantIdMissing = true };
        var vm = Build(new FakeConfig { Exists = false }, onboarding: onboarding, nav: nav);
        await vm.InitializeCommand.ExecuteAsync(null);

        vm.DsnInput = GoodDsn;
        await vm.ProbeCommand.ExecuteAsync(null);
        await vm.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal(1, onboarding.ApplyCalls);
        Assert.Equal("onboarding", nav.LastRoute);
    }

    /// <summary>Tenant verilibsə birbaşa Login-ə.</summary>
    [Fact]
    public async Task After_saving_with_a_tenant_the_user_is_sent_to_login()
    {
        var nav = new FakeNav();
        var tenant = Guid.NewGuid();
        var onboarding = new FakeOnboarding { TenantIdMissing = false };
        var vm = Build(new FakeConfig { Exists = false }, onboarding: onboarding, nav: nav);
        await vm.InitializeCommand.ExecuteAsync(null);

        vm.DsnInput = GoodDsn;
        vm.TenantIdInput = tenant.ToString();
        await vm.ProbeCommand.ExecuteAsync(null);
        await vm.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal(tenant, onboarding.LastRequest?.TenantId);
        Assert.Equal("login", nav.LastRoute);
    }

    /// <summary>Yazıdan sonra DSN ekranda QALMIR — sirr boş ekranda asılı saxlanmır.</summary>
    [Fact]
    public async Task The_dsn_field_is_cleared_after_a_successful_write()
    {
        var vm = Build(new FakeConfig { Exists = false });
        await vm.InitializeCommand.ExecuteAsync(null);

        vm.DsnInput = GoodDsn;
        await vm.ProbeCommand.ExecuteAsync(null);
        await vm.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal(string.Empty, vm.DsnInput);
    }

    // ─────────────── nüsxədən bərpa (2026-09-28) ───────────────

    private static readonly Guid RestoredTenant = new("0acfb881-e084-41f0-80cc-e7fc90950142");
    private const string TargetDsn = "postgresql://postgres:parol@localhost:5433/kompasos_restore";

    [Fact]
    public async Task Restore_runs_the_engine_and_shows_the_result()
    {
        var restore = new FakeRestore();
        var vm = Build(new FakeConfig { Exists = false }, restore: restore);
        using var file = new TempBackupFile();
        vm.RestoreFilePath = file.Path;
        vm.RestoreTargetDsn = TargetDsn;
        vm.AskRecoveryPassword = (_, _) => "berpa-sifresi-2026";

        await vm.RestoreFromBackupCommand.ExecuteAsync(null);

        Assert.Equal(1, restore.Calls);
        Assert.Equal((file.Path, "berpa-sifresi-2026", TargetDsn), (restore.LastFile, restore.LastPassword, restore.LastDsn));
        Assert.StartsWith("✓ Bərpa tamamlandı: 105 cədvəl, 2340 sətir", vm.RestoreStatus);
        Assert.Contains("qeyd: köhnə format", vm.RestoreNotes);
        Assert.False(vm.IsRestoring);
    }

    /// <summary>
    /// Progress mesajı POST olunur — yekun statusdan sonra çatıb onu «Yüklənir…» ilə əvəz edirdi
    /// (bu test dəsti belə sınırdı). Gecikmiş mesajlar yığılana qədər gözləyib yekunu yoxlayırıq.
    /// </summary>
    [Fact]
    public async Task A_late_progress_message_never_replaces_the_final_status()
    {
        var restore = new FakeRestore { ProgressMessages = 50 };
        var vm = Build(new FakeConfig { Exists = false }, restore: restore);
        using var file = new TempBackupFile();
        vm.RestoreFilePath = file.Path;
        vm.RestoreTargetDsn = TargetDsn;
        vm.AskRecoveryPassword = (_, _) => "berpa-sifresi-2026";

        await vm.RestoreFromBackupCommand.ExecuteAsync(null);
        await Task.Delay(300);

        Assert.StartsWith("✓ Bərpa tamamlandı", vm.RestoreStatus);
    }

    [Fact]
    public async Task A_wrong_recovery_password_is_said_plainly()
    {
        var vm = Build(new FakeConfig { Exists = false }, restore: new FakeRestore { Throw = new BackupWrongPasswordException() });
        using var file = new TempBackupFile();
        vm.RestoreFilePath = file.Path;
        vm.RestoreTargetDsn = TargetDsn;
        vm.AskRecoveryPassword = (_, _) => "sehv-sifre-123";

        await vm.RestoreFromBackupCommand.ExecuteAsync(null);

        Assert.Equal("✗ Bərpa şifrəsi bu nüsxəni açmır.", vm.RestoreStatus);
        Assert.Null(vm.RestoreResult);
        Assert.False(vm.CanSwitchToRestored);
    }

    [Fact]
    public async Task Cancelling_the_password_or_missing_inputs_never_reach_the_engine()
    {
        var restore = new FakeRestore();
        var vm = Build(new FakeConfig { Exists = false }, restore: restore);
        using var file = new TempBackupFile();

        vm.RestoreFilePath = @"C:\yoxdur
usxe.kbak";
        vm.RestoreTargetDsn = TargetDsn;
        vm.AskRecoveryPassword = (_, _) => throw new InvalidOperationException("şifrə soruşulmamalı idi");
        await vm.RestoreFromBackupCommand.ExecuteAsync(null);

        vm.RestoreFilePath = file.Path;
        vm.RestoreTargetDsn = "  ";
        await vm.RestoreFromBackupCommand.ExecuteAsync(null);

        vm.RestoreTargetDsn = TargetDsn;
        vm.AskRecoveryPassword = (_, _) => null;   // ləğv
        await vm.RestoreFromBackupCommand.ExecuteAsync(null);

        Assert.Equal(0, restore.Calls);
    }

    /// <summary>
    /// Sağlam sistemdə bərpa İCAZƏLİDİR (yalnız hədəfə yazır), amma proqramı ora keçirmək DSN
    /// dəyişməsidir — pre-auth ekranda bağlıdır və səbəb deyilir.
    /// </summary>
    [Fact]
    public async Task On_a_healthy_system_restore_works_but_switching_is_locked()
    {
        var onboarding = new FakeOnboarding();
        var vm = Build(new FakeConfig { Exists = true, Config = ConfigWith(GoodDsn, Guid.NewGuid()) },
            healthy: true, onboarding: onboarding, restore: new FakeRestore());
        await vm.InitializeCommand.ExecuteAsync(null);
        using var file = new TempBackupFile();
        vm.RestoreFilePath = file.Path;
        vm.RestoreTargetDsn = TargetDsn;
        vm.AskRecoveryPassword = (_, _) => "berpa-sifresi-2026";
        vm.Confirm = (_, _) => true;

        await vm.RestoreFromBackupCommand.ExecuteAsync(null);
        await vm.SwitchToRestoredCommand.ExecuteAsync(null);

        Assert.NotNull(vm.RestoreResult);
        Assert.False(vm.CanSwitchToRestored);
        Assert.True(vm.ShowsSwitchLockedHint);
        Assert.Equal(0, onboarding.ApplyCalls);
    }

    /// <summary>
    /// Sınıq sistemdə keçid: DSN, şirkət VƏ nüsxədəki pepper config-ə gedir — pepper olmadan
    /// bərpa olunmuş bazaya heç kim daxil ola bilməzdi.
    /// </summary>
    [Fact]
    public async Task On_a_broken_system_switching_writes_dsn_tenant_and_the_restored_pepper()
    {
        var onboarding = new FakeOnboarding();
        var nav = new FakeNav();
        var restore = new FakeRestore();
        var vm = Build(new FakeConfig { Exists = false }, onboarding: onboarding, nav: nav, restore: restore);
        await vm.InitializeCommand.ExecuteAsync(null);
        using var file = new TempBackupFile();
        vm.RestoreFilePath = file.Path;
        vm.RestoreTargetDsn = TargetDsn;
        vm.AskRecoveryPassword = (_, _) => "berpa-sifresi-2026";
        vm.Confirm = (_, _) => true;

        await vm.RestoreFromBackupCommand.ExecuteAsync(null);
        Assert.True(vm.CanSwitchToRestored);
        await vm.SwitchToRestoredCommand.ExecuteAsync(null);

        Assert.Equal(1, onboarding.ApplyCalls);
        Assert.Equal(TargetDsn, onboarding.LastRequest!.PostgresDsn);
        Assert.Equal(RestoredTenant, onboarding.LastRequest.TenantId);
        Assert.Same(restore.Result.Pepper, onboarding.LastRequest.RestoredPepper);
        Assert.Equal(string.Empty, vm.RestoreTargetDsn);
        Assert.Equal("login", nav.LastRoute);
    }

    [Fact]
    public void The_restored_pepper_never_prints_its_value()
    {
        var pepper = new RestoredPepper("cox-gizli-pepper", "");
        var result = new BackupRestoreResult(RestoredTenant, DateTimeOffset.UnixEpoch, 1, 1, pepper, Array.Empty<string>());

        Assert.DoesNotContain("cox-gizli-pepper", pepper.ToString());
        Assert.DoesNotContain("cox-gizli-pepper", result.ToString());
        Assert.DoesNotContain("cox-gizli-pepper", new OnboardingRequest(RestoredPepper: pepper).ToString());
    }

    // ─────────────── köməkçilər ───────────────

    private static KompasConfig ConfigWith(string? dsn, Guid? tenant) =>
        new(dsn, null, null, null, null, "device-1", "pepper", null, tenant);

    private static RecoveryViewModel Build(
        FakeConfig config,
        bool healthy = false,
        FakeOnboarding? onboarding = null,
        FakeNav? nav = null,
        FakeRestore? restore = null) =>
        new(new FakeDb { Healthy = healthy },
            config,
            onboarding ?? new FakeOnboarding(),
            nav ?? new FakeNav(),
            NullLogger<RecoveryViewModel>.Instance,
            restore ?? new FakeRestore());

    private sealed class FakeRestore : IBackupRestore
    {
        public Exception? Throw { get; init; }
        public int ProgressMessages { get; init; } = 1;
        public int Calls { get; private set; }
        public string? LastFile { get; private set; }
        public string? LastPassword { get; private set; }
        public string? LastDsn { get; private set; }

        public BackupRestoreResult Result { get; } = new(
            RestoredTenant, new DateTimeOffset(2026, 9, 27, 20, 8, 26, TimeSpan.Zero), 105, 2340,
            new RestoredPepper("pepper-nusxeden", ""), new[] { "qeyd: köhnə format" });

        public Task<BackupRestoreResult> RestoreAsync(
            string filePath, string recoveryPassword, string targetDsn,
            IProgress<string>? progress = null, CancellationToken ct = default)
        {
            Calls++;
            (LastFile, LastPassword, LastDsn) = (filePath, recoveryPassword, targetDsn);
            for (var i = 0; i < ProgressMessages; i++) progress?.Report("Yüklənir…");
            return Throw is null ? Task.FromResult(Result) : Task.FromException<BackupRestoreResult>(Throw);
        }
    }

    /// <summary>Yolu mövcud olan boş fayl — ViewModel faylın varlığını yoxlayır.</summary>
    private sealed class TempBackupFile : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kompasos-test-{Guid.NewGuid():N}.kbak");
        public TempBackupFile() => System.IO.File.WriteAllBytes(Path, Array.Empty<byte>());
        public void Dispose() { try { System.IO.File.Delete(Path); } catch (System.IO.IOException) { } }
    }

    private sealed class FakeDb : ISupabaseService
    {
        public bool Healthy { get; set; }

        public Task<HealthCheckResult> HealthCheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new HealthCheckResult(Healthy, Healthy ? "12 ms" : "əlaqə yoxdur"));
    }

    private sealed class FakeConfig : IConfigManager
    {
        public bool Exists { get; set; }
        public KompasConfig? Config { get; set; }
        public string ConfigFilePath => @"C:\ProgramData\KompasOS\kompasos.config";

        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Config);
    }

    /// <summary>
    /// Naviqasiyanın YALNIZ qeyd edən qoşması. View qurmur — bu testlər hara getdiyimizi
    /// yoxlayır, WPF ağacını yox.
    /// </summary>
    private sealed class FakeNav : INavigationService
    {
        public string? LastRoute { get; private set; }

        public System.Windows.Controls.UserControl? CurrentView => null;
        public string? CurrentRoute => LastRoute;
        public event EventHandler? Navigated;

        public void NavigateTo(string route)
        {
            LastRoute = route;
            Navigated?.Invoke(this, EventArgs.Empty);
        }

        public void NavigateTo<TView>() where TView : System.Windows.Controls.UserControl =>
            LastRoute = typeof(TView).Name;

        public void Register(string route, Type viewType) { }
        public void Register(string route, Type viewType, RouteAccessPolicy policy) { }
        public bool IsRouteVisible(string route) => true;
        public IReadOnlyList<string> VisibleRoutes() => Array.Empty<string>();
    }

    private sealed class FakeOnboarding : IOnboardingConfigService
    {
        public bool CanConnect { get; set; } = true;
        public bool SchemaReady { get; set; } = true;
        public bool TenantIdMissing { get; set; }
        public int ApplyCalls { get; private set; }
        public OnboardingRequest? LastRequest { get; private set; }

        public Task<OnboardingProbeResult> ProbeAsync(string? postgresDsn, CancellationToken ct = default) =>
            Task.FromResult(new OnboardingProbeResult(
                CanConnect, CanConnect && SchemaReady, CanConnect && SchemaReady,
                CanConnect ? "PostgreSQL 17" : null,
                CanConnect ? "Qaydasındadır." : "Bağlantı qurulmadı.",
                Array.Empty<string>()));

        public Task<OnboardingApplyResult> ApplyAsync(OnboardingRequest request, CancellationToken ct = default)
        {
            ApplyCalls++;
            LastRequest = request;
            return Task.FromResult(new OnboardingApplyResult(
                true, false, TenantIdMissing, "Yazıldı.", Array.Empty<string>()));
        }
    }
}
