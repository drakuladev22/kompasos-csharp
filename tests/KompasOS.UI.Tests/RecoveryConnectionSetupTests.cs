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

    // ─────────────── köməkçilər ───────────────

    private static KompasConfig ConfigWith(string? dsn, Guid? tenant) =>
        new(dsn, null, null, null, null, "device-1", "pepper", null, tenant);

    private static RecoveryViewModel Build(
        FakeConfig config,
        bool healthy = false,
        FakeOnboarding? onboarding = null,
        FakeNav? nav = null) =>
        new(new FakeDb { Healthy = healthy },
            config,
            onboarding ?? new FakeOnboarding(),
            nav ?? new FakeNav(),
            NullLogger<RecoveryViewModel>.Instance);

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
