using System;
using System.IO;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// BLOCKER #13 — <c>--onboard-config</c> məntiqinin porta köçürülməsi.
///
/// <para>
/// <b>Niyə bu testlər var.</b> Bu kod əvvəl <c>App.xaml.cs</c>-in içində, WPF
/// <c>Application</c> sinfinin private metodunda idi — yəni HEÇ CÜR test oluna bilmirdi.
/// Səhv qərarın qiyməti isə bütün hesabların kilidlənməsidir (pepper) və ya tenant
/// kimliyinin sükutla itməsidir. İndi məntiq
/// <see cref="OnboardingConfigService"/>-dədir və hər qayda ayrıca yoxlanılır.
/// </para>
///
/// <para>
/// <c>ProbeAsync</c> burada YOXLANMIR — o, canlı Postgres tələb edir və
/// <c>Requires=Postgres</c> trait-li inteqrasiya dəstinə aiddir. Burada yazma qərarları
/// yoxlanılır, çünki məhz onlar geri qaytarıla bilməyən nəticə verir.
/// </para>
/// </summary>
public class OnboardingConfigServiceTests : IDisposable
{
    private const string LegacyPassword = "test-legacy-password";

    private readonly string _dir;
    private readonly string _configPath;
    private readonly string _keyPath;

    public OnboardingConfigServiceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "kompasos-onboard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _configPath = Path.Combine(_dir, "kompasos.config");
        _keyPath = Path.Combine(_dir, "kompasos.key");
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* test qovluğu — silinməsə də nəticəyə təsir etmir */ }
    }

    private OnboardingConfigService NewService(out ConfigManager mgr)
    {
        mgr = new ConfigManager(_configPath, LegacyPassword, _keyPath);
        return new OnboardingConfigService(mgr);
    }

    // ─────────────── pepper (SEC-005) ───────────────

    /// <summary>
    /// TƏMİZ quraşdırmada pepper YARADILIR və <c>Previous</c> <c>null</c> qalır — hələ heç
    /// bir hesab yoxdur, deməli geriyə uyğunluğa ehtiyac da yoxdur.
    /// </summary>
    [Fact]
    public async Task A_fresh_install_generates_a_pepper_with_no_previous_value()
    {
        var svc = NewService(out var mgr);

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: "Host=db;Username=u;Password=p"));

        Assert.True(r.Saved);
        Assert.True(r.PepperGenerated);

        var cfg = await mgr.LoadAsync();
        Assert.False(string.IsNullOrWhiteSpace(cfg!.HashPepper));
        Assert.Null(cfg.HashPepperPrevious);
    }

    /// <summary>
    /// Mövcud pepper HEÇ VAXT sükutla dəyişdirilmir. Dəyişsəydi bütün mövcud parol/PIN
    /// hash-ları (ROOT və CEO daxil) bir anda etibarsız olardı — yəni «bağlantını yenilədim»
    /// əməliyyatı bütün şirkəti sistemdən kənarda qoyardı.
    /// </summary>
    [Fact]
    public async Task An_existing_pepper_is_never_rotated_by_a_second_run()
    {
        var svc = NewService(out var mgr);
        await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: "Host=db;Username=u;Password=p"));
        var first = (await mgr.LoadAsync())!.HashPepper;

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: "Host=db2;Username=u;Password=p"));

        Assert.False(r.PepperGenerated);
        Assert.Equal(first, (await mgr.LoadAsync())!.HashPepper);
    }

    /// <summary>
    /// Nüsxədən bərpa olunmuş bazaya keçid (2026-09-28): həmin bazanın hash-ları NÜSXƏNİ alan
    /// quraşdırmanın pepper-i ilə yaradılıb — bu kompüterin pepper-i saxlansaydı heç kim girə
    /// bilməzdi. Previous-un null/"" fərqi də olduğu kimi gəlir.
    /// </summary>
    [Fact]
    public async Task Switching_to_a_restored_database_takes_the_pepper_from_the_backup()
    {
        var svc = NewService(out var mgr);
        await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: "Host=db;Username=u;Password=p"));

        var r = await svc.ApplyAsync(new OnboardingRequest(
            PostgresDsn: "Host=localhost;Username=u;Password=p",
            TenantId: Guid.Parse("0acfb881-e084-41f0-80cc-e7fc90950142"),
            RestoredPepper: new RestoredPepper("nusxedeki-pepper", "")));

        var cfg = (await mgr.LoadAsync())!;
        Assert.True(r.Saved);
        Assert.False(r.PepperGenerated);
        Assert.Equal("nusxedeki-pepper", cfg.HashPepper);
        Assert.Equal(string.Empty, cfg.HashPepperPrevious);
        Assert.Contains(r.Details, d => d.Contains("HashPepper köçürüldü", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Details, d => d.Contains("nusxedeki-pepper", StringComparison.Ordinal));
    }

    // ─────────────── sahələrin saxlanması ───────────────

    /// <summary>
    /// Yalnız <c>TenantId</c> vermək KİFAYƏTDİR — DSN mövcuddan götürülür. Bu ssenari bir
    /// müddət MÜMKÜNSÜZ idi: əmr «heç bir açar dəsti təqdim olunmayıb» deyib dayanırdı,
    /// halbuki DSN onsuz da config-də vardı.
    /// </summary>
    [Fact]
    public async Task Supplying_only_a_tenant_id_keeps_the_existing_dsn()
    {
        var svc = NewService(out var mgr);
        await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: "Host=db;Username=u;Password=p"));

        var tenant = Guid.NewGuid();
        var r = await svc.ApplyAsync(new OnboardingRequest(TenantId: tenant));

        Assert.True(r.Saved);
        Assert.False(r.TenantIdMissing);

        var cfg = await mgr.LoadAsync();
        Assert.Equal("Host=db;Username=u;Password=p", cfg!.PostgresDsn);
        Assert.Equal(tenant, cfg.TenantId);
    }

    /// <summary>
    /// Cihaz UUID-si təkrar çağırışda DƏYİŞMİR.
    ///
    /// <para>
    /// <b>Bu, köçürmə zamanı düzələn real qüsurdur:</b> köhnə CLI kodu env dəyişəni boş
    /// olanda HƏR DƏFƏ <c>Guid.NewGuid()</c> yazırdı. Yəni operator sadəcə tenant-i təyin
    /// etmək üçün əmri təkrar işlətsə, maşın DB-də YENİ cihaz kimi görünürdü və köhnə
    /// qeydiyyat asılı qalırdı.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_device_uuid_survives_a_second_run()
    {
        var svc = NewService(out var mgr);
        await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: "Host=db;Username=u;Password=p"));
        var first = (await mgr.LoadAsync())!.DeviceUuid;

        await svc.ApplyAsync(new OnboardingRequest(TenantId: Guid.NewGuid()));

        Assert.Equal(first, (await mgr.LoadAsync())!.DeviceUuid);
    }

    // ─────────────── fail-closed hallar ───────────────

    /// <summary>
    /// Nə yeni açar, nə də yararlı köhnə config varsa YAZI OLMUR — boş config yaratmaq
    /// «quruldu» illüziyası verərdi, halbuki proqram yenə açıla bilməzdi.
    /// </summary>
    [Fact]
    public async Task Nothing_is_written_when_there_are_no_keys_at_all()
    {
        var svc = NewService(out _);

        var r = await svc.ApplyAsync(new OnboardingRequest());

        Assert.False(r.Saved);
        Assert.False(File.Exists(_configPath));
    }

    /// <summary>
    /// TenantId olmadan yazılan config TEXNİKİ olaraq etibarlıdır (DSN var), LAKİN bu
    /// quraşdırmada heç kim login edə bilmir. Nəticə bunu AÇIQ bildirir — əvvəl bu, heç
    /// yerdə deyilmirdi və istifadəçi «parolum düz idi, niyə girmir?» sualı ilə qalırdı.
    /// </summary>
    [Fact]
    public async Task A_config_without_a_tenant_is_reported_as_unusable_for_login()
    {
        var svc = NewService(out _);

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: "Host=db;Username=u;Password=p"));

        Assert.True(r.Saved);
        Assert.True(r.TenantIdMissing);
        Assert.Contains(r.Details, d => d.Contains("TenantId", StringComparison.Ordinal));
    }

    /// <summary>
    /// <b>Sirr heç bir diaqnostika sətrinə düşmür.</b> Bu sətirlər <c>onboard.log</c>-a yazılır
    /// və dəstəyə göndərilir — DSN parolu oraya düşsəydi, hər dəstək müraciəti credential
    /// sızması olardı.
    /// </summary>
    [Fact]
    public async Task No_detail_line_ever_contains_the_secret()
    {
        var svc = NewService(out _);
        const string secret = "sUpEr-Gizli-Parol-123";

        var r = await svc.ApplyAsync(new OnboardingRequest(
            PostgresDsn: $"Host=db;Username=u;Password={secret}"));

        Assert.All(r.Details, d => Assert.DoesNotContain(secret, d, StringComparison.Ordinal));
        Assert.DoesNotContain(secret, r.MessageAz, StringComparison.Ordinal);
    }

    // ─────────────── probe: DB-siz yoxlanan qollar ───────────────

    /// <summary>Boş sətir bağlantı cəhdinə belə çatmır.</summary>
    [Fact]
    public async Task An_empty_dsn_is_rejected_without_touching_the_network()
    {
        var svc = NewService(out _);

        var r = await svc.ProbeAsync("   ");

        Assert.False(r.CanConnect);
        Assert.False(r.SchemaReady);
    }

    /// <summary>
    /// Formatı pozuq sətir «bağlantı qurulmadı» yox, «sətir oxuna bilmədi» kimi bildirilir —
    /// iki halın həlli fərqlidir (birində şəbəkə, digərində yazı səhvi).
    /// </summary>
    [Fact]
    public async Task A_malformed_dsn_reports_a_format_problem()
    {
        var svc = NewService(out _);

        var r = await svc.ProbeAsync("bu ümumiyyətlə DSN deyil ===");

        Assert.False(r.CanConnect);
        Assert.Contains(r.Details, d => d.Contains("Format", StringComparison.Ordinal));
    }
}
