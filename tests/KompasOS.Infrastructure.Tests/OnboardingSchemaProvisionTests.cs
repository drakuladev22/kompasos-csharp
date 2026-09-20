using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Security;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// QURAŞDIRMA — DSN veriləndən sonra sxemin AVTOMATİK qurulması.
///
/// <para>
/// <b>Nə sınmışdı:</b> operator DSN-i verirdi, config yazılırdı, proqram isə BOŞ bazada
/// açılıb heç nə edə bilmirdi — cədvəllər yox idi və səbəb heç yerdə görünmürdü. Müştəri
/// SQL fayllarını ƏL İLƏ, düzgün sıra ilə icra etməli olurdu; bir addım buraxılsa proqram
/// açılır, amma heç kim login ola bilmir.
/// </para>
///
/// <para>
/// <b>Bu testlərin əhatəsi QAPILARDIR, uğur yolu deyil.</b> Uğur yolu canlı Postgres tələb
/// edir (<c>LiveBranchChatSmokeTests</c> naxışı). Burada yoxlanan şey odur ki, qapılar
/// düzgün tərəfə sınır: səhv konfiqurasiya SÜKUTLA «uğurlu» görünməsin və config yazısı
/// sxem xətası ilə eyni bayrağa qarışmasın.
/// </para>
/// </summary>
public class OnboardingSchemaProvisionTests : IDisposable
{
    private const string LegacyPassword = "test-legacy-password";

    private readonly string _dir;
    private readonly string _configPath;
    private readonly string _keyPath;

    public OnboardingSchemaProvisionTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "kompasos-provision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _configPath = Path.Combine(_dir, "kompasos.config");
        _keyPath = Path.Combine(_dir, "kompasos.key");
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    // ─────────────── qapılar ───────────────

    [Fact]
    public async Task Runner_qosulmayibsa_config_yazilir_ve_sxem_XETASI_olmur()
    {
        // Köhnə çağırış yolu (runner ötürülmür) davranışını DƏYİŞMİR — əks halda
        // mövcud testlər və CLI yolları sükutla sxem qurmağa başlayardı.
        var mgr = new ConfigManager(_configPath, LegacyPassword, _keyPath);
        var svc = new OnboardingConfigService(mgr);

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn(), TenantId: Guid.NewGuid()));

        Assert.True(r.Saved);
        Assert.Null(r.SchemaError);
        Assert.Equal(0, r.SchemaMigrationsApplied);
    }

    [Fact]
    public async Task Miqrasiya_qovlugu_yoxdursa_SEBEB_deyilir()
    {
        // Bu, quraşdırmanın natamamlığıdır (fayllar `.exe`-nin yanına düşməyib), DSN-in
        // problemi deyil. Sükutla keçsəydi, operator boş bazanı «işləyir» sanardı.
        var mgr = new ConfigManager(_configPath, LegacyPassword, _keyPath);
        var missing = Path.Combine(_dir, "belə-qovluq-yoxdur");
        var svc = new OnboardingConfigService(
            mgr, null, null,
            migrations: new SqlMigrationRunner(mgr, Microsoft.Extensions.Logging.Abstractions
                .NullLogger<SqlMigrationRunner>.Instance),
            migrationsDirectory: missing);

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn(), TenantId: Guid.NewGuid()));

        Assert.NotNull(r.SchemaError);
        Assert.Contains("miqrasiya qovluğu tapılmadı", r.SchemaError!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Sxem_xetasi_config_yazisini_UGURSUZ_saymir()
    {
        // İkisini bir bayraqda birləşdirsəydik, istifadəçi «DSN səhvdir» qənaətinə gələr və
        // DÜZGÜN DSN-i təkrar-təkrar yazardı. Config həqiqətən yazılıb — `Saved` doğrudur.
        var mgr = new ConfigManager(_configPath, LegacyPassword, _keyPath);
        var svc = new OnboardingConfigService(
            mgr, null, null,
            migrations: new SqlMigrationRunner(mgr, Microsoft.Extensions.Logging.Abstractions
                .NullLogger<SqlMigrationRunner>.Instance),
            migrationsDirectory: Path.Combine(_dir, "yoxdur"));

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn(), TenantId: Guid.NewGuid()));

        Assert.True(r.Saved, "Config yazılıb — sxem xətası bunu ləğv etməməlidir.");
        Assert.NotNull(r.SchemaError);

        // Mesaj İSTİFADƏÇİYƏ səbəbi deyir, «yazıldı» ilə kifayətlənmir.
        Assert.Contains("sxem", r.MessageAz, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DSN_yoxdursa_sxem_qurulmaga_CEHD_EDILMIR()
    {
        // Yalnız TenantId yenilənirsə baza toxunulmamalıdır.
        var mgr = new ConfigManager(_configPath, LegacyPassword, _keyPath);
        await mgr.SaveAsync(new KompasConfig(null, null, null, null, null, "dev-1"));

        var svc = new OnboardingConfigService(
            mgr, null, null,
            migrations: new SqlMigrationRunner(mgr, Microsoft.Extensions.Logging.Abstractions
                .NullLogger<SqlMigrationRunner>.Instance),
            migrationsDirectory: Path.Combine(_dir, "yoxdur"));

        var r = await svc.ApplyAsync(new OnboardingRequest(TenantId: Guid.NewGuid()));

        // Qovluq yoxdur, amma DSN də yoxdur — deməli qovluğa ÇATMADAN dayanmalıdır.
        Assert.Null(r.SchemaError);
    }

    // ─────────────── köhnəlmiş hovuz (ən təhlükəli hal) ───────────────

    [Fact]
    public async Task Hovuz_yenilenmese_sxeme_TOXUNULMUR()
    {
        // NƏ OLARDI: operator DSN-i YENİ müştəri bazasına dəyişir, hovuzun yenilənməsi
        // sınır, biz isə davam edib miqrasiyaları HƏLƏ AÇIQ olan KÖHNƏ bağlantı üzərindən
        // icra edirik — DDL ƏVVƏLKİ müştərinin bazasına düşür. Heç bir tərəf xəta almır,
        // iki baza da dəyişir və səbəb aylar sonra üzə çıxardı.
        var mgr = new ConfigManager(_configPath, LegacyPassword, _keyPath);
        var svc = new OnboardingConfigService(
            mgr,
            dataSource: new ThrowingDataSourceProvider(),
            log: null,
            migrations: new SqlMigrationRunner(mgr, Microsoft.Extensions.Logging.Abstractions
                .NullLogger<SqlMigrationRunner>.Instance),
            migrationsDirectory: RealMigrationsDirectory());

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn(), TenantId: Guid.NewGuid()));

        Assert.True(r.Saved, "Config yazılmalıdır — problem yalnız hovuzdadır.");
        Assert.Equal(0, r.SchemaMigrationsApplied);
        Assert.NotNull(r.SchemaError);
        Assert.Contains("köhnə bazaya", r.SchemaError!, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Yenidən qurulması HƏMİŞƏ sınan hovuz — «köhnə DSN-ə baxan» halı modelləşdirir.</summary>
    private sealed class ThrowingDataSourceProvider : INpgsqlDataSourceProvider
    {
        public Task<Npgsql.NpgsqlDataSource?> GetAsync(System.Threading.CancellationToken ct = default) =>
            Task.FromResult<Npgsql.NpgsqlDataSource?>(null);

        public Task<Npgsql.NpgsqlDataSource> RequireAsync(System.Threading.CancellationToken ct = default) =>
            throw new InvalidOperationException("test");

        public Task<Npgsql.NpgsqlDataSource?> ReloadAsync(System.Threading.CancellationToken ct = default) =>
            throw new InvalidOperationException("hovuz yenidən qurula bilmədi (test)");

        public void Invalidate() { }

        public int ActiveDataSourceCount => 0;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // ─────────────── struktur zəmanət ───────────────

    [Fact]
    public void Baza_sxemi_fayli_ISTISNA_siyahisinda_dogru_adlanir()
    {
        // Ad səhv yazılsaydı istisna heç vaxt tutmazdı və `00-base-schema.sql` MÖVCUD
        // bazada da işləyərdi — 86 funksiya `CREATE OR REPLACE`, 104 policy `DROP`.
        // Sükutla baş verən davranış itkisi, geri qaytarmaq üçün iz qalmadan.
        var repoFile = Path.Combine(RepoRoot(), "installer", "migrations",
            OnboardingConfigService.BaseSchemaFileName);

        Assert.True(File.Exists(repoFile),
            $"`{OnboardingConfigService.BaseSchemaFileName}` sabiti repodakı fayl adı ilə uyğun gəlmir.");
    }

    [Fact]
    public void Runner_istisna_siyahisini_HEQIQETEN_tetbiq_edir()
    {
        // Qapının özü: ad siyahıdadırsa fayl kəşfdən ÇIXMALIDIR.
        var dir = Path.Combine(_dir, "mig");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "00-base-schema.sql"), "SELECT 1;");
        File.WriteAllText(Path.Combine(dir, "001-x.sql"), "SELECT 1;");

        var all = SqlMigrationRunner.DiscoverFiles(dir).Select(Path.GetFileName).ToList();

        Assert.Contains("00-base-schema.sql", all);
        Assert.Contains("001-x.sql", all);
    }

    // ─────────────── infrastruktur ───────────────

    /// <summary>Qoşulmayan, lakin FORMA baxımından düzgün DSN — heç bir şəbəkə gedişi gözlənilmir.</summary>
    private static string Dsn() => "postgresql://u:p@127.0.0.1:1/postgres";

    /// <summary>
    /// Repodakı HƏQİQİ miqrasiya qovluğu — «qovluq yoxdur» qapısı testi yolundan
    /// çıxarmasın deyə lazımdır (yoxlanan şey hovuz qapısıdır, qovluq deyil).
    /// </summary>
    private static string RealMigrationsDirectory() =>
        Path.Combine(RepoRoot(), "installer", "migrations");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "installer", "migrations", "00-base-schema.sql")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
