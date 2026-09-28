using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// <see cref="IOnboardingConfigService"/> implementasiyası — <c>--onboard-config</c>
/// rejiminin ÇEKİRDƏYİ.
///
/// <para>
/// <b>Nə dəyişdi.</b> Bu məntiq əvvəl <c>App.xaml.cs</c>-in içində idi və yalnız CLI-dən,
/// yalnız mühit dəyişənləri ilə çağırıla bilirdi. İndi eyni kod həm CLI rejimini, həm də
/// Bərpa ekranındakı «Bağlantı Quraşdırması» panelini işlədir — yəni müştəri terminal
/// açmadan bazaya qoşula bilir. Davranış BİRE-BİR saxlanılıb (aşağıdakı üç qayda), çünki
/// hər biri konkret sınıq haldan doğub.
/// </para>
///
/// <list type="number">
/// <item>
/// <b><c>Exists</c> yazıdan ƏVVƏL oxunur.</b> Bu bayraq pepper qərarına girir: fayl artıq
/// var idisə, DB-də pepper-siz dövrdən qalma hash-lar ola bilər.
/// <c>existing is not null</c> bu suala düzgün cavab VERMİR — zədəli/köhnə formatlı fayl
/// da <c>null</c> qaytarır, halbuki həmin quraşdırmanın DB-sində hesablar mövcuddur.
/// </item>
/// <item>
/// <b>Verilməyən sahə mövcuddan götürülür.</b> «Config artıq var, mən yalnız TenantId-i
/// təyin etmək istəyirəm» ssenarisi bir müddət MÜMKÜNSÜZ idi — əmr «heç bir açar dəsti
/// təqdim olunmayıb» deyib dayanırdı.
/// </item>
/// <item>
/// <b>Sirr LOGLANMIR.</b> Nə DSN, nə pepper. Yalnız fakt: «yaradıldı», «qeyd olunub».
/// İstisna mətnləri də udulur — Npgsql xəta mesajında bağlantı sətrini əks etdirə bilir.
/// </item>
/// </list>
/// </summary>
// `ConfigManager` DPAPI ilə şifrələyir və `[SupportedOSPlatform("windows")]` daşıyır;
// bu servis onu birbaşa çağırdığı üçün eyni işarəni daşımalıdır (CA1416).
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class OnboardingConfigService : IOnboardingConfigService
{
    /// <summary>
    /// Probe bağlantısının taymautu. UI axını bunu GÖZLƏYİR — Npgsql-un standart 15
    /// saniyəsi «proqram dondu» kimi hiss olunur, 8 saniyə isə səhv host halında da
    /// istifadəçini gözlətmədən cavab verir.
    /// </summary>
    private const int ProbeTimeoutSeconds = 8;

    private readonly ConfigManager _config;
    private readonly INpgsqlDataSourceProvider? _dataSource;
    private readonly ILogger _log;

    /// <param name="config">
    /// KONKRET <see cref="ConfigManager"/>: <see cref="IConfigManager"/> portunda
    /// <c>SaveAsync</c> QƏSDƏN yoxdur (bax <see cref="IOnboardingConfigService"/> şərhi).
    /// </param>
    /// <param name="dataSource">
    /// Verilirsə, yazıdan sonra hovuz YENİDƏN QURULUR. Bu olmasa yeni DSN yalnız proqram
    /// yenidən başlayanda qüvvəyə minərdi və istifadəçi «saxladım, yenə işləmir» deyərdi.
    /// CLI rejimində proses onsuz da bitir — orada <c>null</c> ötürülür.
    /// </param>
    private readonly SqlMigrationRunner? _migrations;
    private readonly string _migrationsDirectory;

    /// <summary>
    /// Miqrasiya qovluğunun standart yeri — <c>.exe</c>-nin yanındakı <c>migrations\</c>.
    /// Inno Setup faylları məhz oraya qoyur (<c>installer/KompasOS.iss</c>:
    /// <c>DestDir: "{app}\migrations"</c>), ona görə quraşdırılmış nüsxədə əlavə
    /// konfiqurasiya tələb olunmur.
    /// </summary>
    public static string DefaultMigrationsDirectory =>
        Path.Combine(AppContext.BaseDirectory, "migrations");

    private readonly Core.Interfaces.IPinHasher? _pinHasher;
    private readonly SecretCipher? _cipher;
    private readonly Func<string, Guid?, CancellationToken, Task<bool>>? _existingCredentials;

    /// <param name="cipher">Sirr açarının köçürülməsi (paket/nüsxə). <c>null</c> = köçürmə mümkün deyil.</param>
    /// <param name="existingCredentials">
    /// «Bu bazada şirkətin parol/PIN-li hesabları varmı» yoxlaması — yeni pepper yaratmazdan ƏVVƏL
    /// soruşulur (bax <see cref="HasExistingCredentialsAsync"/>). <c>null</c> = yoxlanmır (köhnə/test
    /// yolları); produksiya qeydiyyatı onu MÜTLƏQ ötürür.
    /// </param>
    public OnboardingConfigService(
        ConfigManager config,
        INpgsqlDataSourceProvider? dataSource = null,
        ILogger<OnboardingConfigService>? log = null,
        SqlMigrationRunner? migrations = null,
        string? migrationsDirectory = null,
        Core.Interfaces.IPinHasher? pinHasher = null,
        SecretCipher? cipher = null,
        Func<string, Guid?, CancellationToken, Task<bool>>? existingCredentials = null)
    {
        _cipher = cipher;
        _existingCredentials = existingCredentials;
        // `null` = pepper keşi yenilənmir. Yalnız köhnə/test çağırış yolları üçün;
        // produksiya qeydiyyatı onu MÜTLƏQ ötürür (bax `App.ConfigureServices`).
        _pinHasher = pinHasher;

        _config = config ?? throw new ArgumentNullException(nameof(config));
        _dataSource = dataSource;
        _log = (ILogger?)log ?? NullLogger.Instance;

        // `null` = avtomatik qurulma SÖNÜKDÜR. Qəsdən belədir: mövcud çağıranların
        // (testlər, köhnə kod yolları) davranışı dəyişmir — sxem yalnız runner AÇIQ
        // verildikdə qurulur.
        _migrations = migrations;
        _migrationsDirectory = migrationsDirectory ?? DefaultMigrationsDirectory;
    }

    public async Task<OnboardingProbeResult> ProbeAsync(string? postgresDsn, CancellationToken ct = default)
    {
        var details = new List<string>();

        if (string.IsNullOrWhiteSpace(postgresDsn))
        {
            return new OnboardingProbeResult(false, false, false, null,
                "Bağlantı sətri boşdur.", details);
        }

        // 1) FORMAT. `DsnConverter` həm `postgresql://…` URI, həm də açar=dəyər formasını
        //    qəbul edir və hər ikisində SSL-i məcbur edir. Parse oluna bilməyən sətri isə
        //    olduğu kimi qaytarır — ona görə builder-i AYRICA çağırıb səhvi tuturuq.
        string connectionString;
        NpgsqlConnectionStringBuilder builder;
        try
        {
            connectionString = DsnConverter.ToNpgsql(postgresDsn!);
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex)
        {
            details.Add($"Format səhvi: {ex.GetType().Name}");
            return new OnboardingProbeResult(false, false, false, null,
                "Bağlantı sətri oxuna bilmədi. Nümunə: " +
                "postgresql://istifadəçi:parol@host:5432/postgres", details);
        }

        if (string.IsNullOrWhiteSpace(builder.Host))
        {
            return new OnboardingProbeResult(false, false, false, null,
                "Bağlantı sətrində host yoxdur.", details);
        }

        // Taymaut YALNIZ operator özü təyin etməyibsə qoyulur — verilmiş dəyəri əzmək
        // «mənim yazdığım parametr niyə işləmir?» sualını yaradardı.
        if (builder.Timeout == new NpgsqlConnectionStringBuilder().Timeout)
            builder.Timeout = ProbeTimeoutSeconds;
        builder.CommandTimeout = ProbeTimeoutSeconds;

        // Host/port/istifadəçi diaqnostikada GÖRÜNÜR, parol GÖRÜNMÜR.
        details.Add($"Host: {builder.Host}:{(builder.Port == 0 ? 5432 : builder.Port)}");
        details.Add($"Baza: {builder.Database ?? "(defolt)"} · İstifadəçi: {builder.Username ?? "(yox)"}");
        details.Add($"SSL: {builder.SslMode}");

        try
        {
            await using var conn = new NpgsqlConnection(builder.ConnectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            await using (var ping = new NpgsqlCommand("SELECT 1", conn))
                await ping.ExecuteScalarAsync(ct).ConfigureAwait(false);

            var server = $"PostgreSQL {conn.PostgreSqlVersion} @ {builder.Host}";
            details.Add($"Bağlantı AÇILDI — {server}");

            // 2) SXEM. `to_regclass` yoxdursa NULL qaytarır — istisna atmır, ona görə
            //    «cədvəl yoxdur» halı normal nəticə kimi oxunur.
            bool schemaReady;
            await using (var cmd = new NpgsqlCommand(
                "SELECT to_regclass('kompasos.employees') IS NOT NULL " +
                "   AND to_regclass('kompasos.positions') IS NOT NULL", conn))
            {
                schemaReady = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
            }

            if (!schemaReady)
            {
                details.Add("Sxem TAPILMADI — `kompasos.employees` yoxdur.");
                return new OnboardingProbeResult(true, false, false, server,
                    "Bağlantı işləyir, lakin baza sxemi tətbiq olunmayıb. " +
                    "`migrations` qovluğundakı faylları sıra ilə icra edin " +
                    "(00-base-schema.sql birinci).", details);
            }

            // 3) SEED. Qlobal vəzifələr (`tenant_id IS NULL`) RLS-siz görünür — siyasət
            //    məhz `tenant_id IS NULL` qolunu açıq saxlayır. Yəni bu yoxlama tenant
            //    kimliyi TƏYİN EDİLMƏMİŞ mərhələdə də işləyir; onboarding-in özü də
            //    məhz həmin mərhələdədir.
            int positions, flags;
            await using (var cmd = new NpgsqlCommand(
                "SELECT (SELECT count(*) FROM kompasos.positions WHERE tenant_id IS NULL), " +
                "       (SELECT count(*) FROM kompasos.permission_flags)", conn))
            await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                await r.ReadAsync(ct).ConfigureAwait(false);
                positions = (int)r.GetInt64(0);
                flags = (int)r.GetInt64(1);
            }

            details.Add($"Qlobal vəzifələr: {positions} · icazə flag-ləri: {flags}");
            var seedReady = positions > 0 && flags > 0;

            if (!seedReady)
            {
                return new OnboardingProbeResult(true, true, false, server,
                    "Sxem var, lakin sistem seed-i boşdur — quraşdırma sihirbazı «CEO kodu " +
                    "tapılmadı» ilə dayanacaq. `00-base-schema.sql` faylını təkrar icra edin.",
                    details);
            }

            return new OnboardingProbeResult(true, true, true, server,
                "Bağlantı, sxem və seed qaydasındadır.", details);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PostgresException ex)
        {
            // SQLSTATE İSTİFADƏÇİ ÜÇÜN TƏRCÜMƏ OLUNUR: «28P01» görən müştəri nə edəcəyini
            // bilmir, «parol səhvdir» görən bilir.
            var hint = ex.SqlState switch
            {
                "28P01" => "İstifadəçi adı və ya parol səhvdir.",
                "3D000" => "Belə adda baza yoxdur.",
                "28000" => "Bu istifadəçiyə giriş icazəsi verilməyib.",
                "42501" => "İstifadəçinin bu bazada icazəsi çatmır.",
                _ => $"Postgres xətası (SQLSTATE {ex.SqlState}).",
            };
            details.Add($"SQLSTATE {ex.SqlState}");
            _log.LogWarning("ONBOARD_PROBE_PG_ERROR sqlstate={SqlState}", ex.SqlState);
            return new OnboardingProbeResult(false, false, false, null, hint, details);
        }
        catch (Exception ex)
        {
            // Mətn DSN-i (parol daxil) əks etdirə bilər — yalnız tip.
            details.Add($"Xəta tipi: {ex.GetType().Name}");
            _log.LogWarning("ONBOARD_PROBE_FAILED type={Type}", ex.GetType().Name);
            return new OnboardingProbeResult(false, false, false, null,
                "Bağlantı qurulmadı — host, port və şəbəkəni yoxlayın.", details);
        }
    }

    /// <summary>
    /// Config yazıldıqdan sonra baza sxemini AVTOMATİK qurur.
    ///
    /// <para>
    /// <b>Nə sınmışdı — satış yolunun ən böyük maneəsi.</b> Əvvəl qayda «tətbiq öz-özünə DDL
    /// icra ETMİR» idi: operator DSN-i verirdi, proqram config-i yazırdı, sonra isə boş bazada
    /// açılıb heç nə edə bilmirdi. Cədvəllər yox idi, səbəb heç yerdə yazılmırdı və operator
    /// SQL fayllarını ƏL İLƏ, DÜZGÜN SIRA ilə Supabase Editor-a yapışdırmalı olurdu. Bir addım
    /// buraxılsa proqram açılır, amma heç kim login ola bilmir.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə təhlükəli deyil:</b> (1) miqrasiya YALNIZ operator DSN verəndən sonra işləyir —
    /// arxa-fonda öz-özünə baş vermir; (2) hər fayl idempotentdir (<c>IF NOT EXISTS</c>) və
    /// runner <c>kompasos.schema_migrations</c> reyestrinə baxıb tətbiq olunmuşları ATLAYIR,
    /// yəni təkrar çağırış mövcud məlumata toxunmur; (3) uğursuzluq SÜKUTLA udulmur.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə istisna yuxarı buraxılmır:</b> config artıq YAZILIB. İstisna atsaydıq, çağıran
    /// bütün əməliyyatı uğursuz sayar və istifadəçi düzgün DSN-i təkrar yazmağa çalışardı —
    /// halbuki problem DSN-də deyil, sxemdədir. Səbəb <c>SchemaError</c> ilə qaytarılır.
    /// </para>
    /// </summary>
    /// <summary>Bütöv sxemi quran fayl — yalnız BOŞ bazada icra olunur.</summary>
    internal const string BaseSchemaFileName = "00-base-schema.sql";

    /// <summary>
    /// <c>kompasos</c> sxemində heç bir cədvəl yoxdursa baza BOŞ sayılır.
    ///
    /// <para>
    /// <b>Şübhə halında BOŞ DEYİL deyilir:</b> sorğu hər hansı səbəbdən sınsa, `false`
    /// qaytarılır və `00-base-schema.sql` ATLANIR. Əks default seçsəydik, oxunmayan
    /// bazada 86 funksiya və 104 policy əvəzlənərdi — yəni ən az məlumatımız olan anda
    /// ən dağıdıcı addımı atardıq.
    /// </para>
    /// </summary>
    private async Task<(int Applied, string? Error)> ProvisionSchemaAsync(
        KompasConfig config, bool poolPointsAtNewDsn, List<string> details, CancellationToken ct)
    {
        // ── ƏN VACİB QAPI: hovuz KÖHNƏ DSN-ə baxırsa DDL İCRA EDİLMİR ──
        //
        // NƏ OLARDI: operator DSN-i YENİ müştəri bazasına dəyişir, hovuzun yenilənməsi
        // sınır (şəbəkə, pooler limiti, kilid), biz isə davam edib miqrasiyaları HƏLƏ
        // AÇIQ olan KÖHNƏ bağlantı üzərindən icra edirik — yəni DDL ƏVVƏLKİ müştərinin
        // bazasına düşür. Sxem yazısı «uğurlu» görünər, hədəf baza isə toxunulmamış qalar.
        //
        // Bu, sükutlu deyil, GÖRÜNMƏZ zərərdir: heç bir tərəf xəta almır, iki baza da
        // dəyişir və səbəb yalnız aylar sonra üzə çıxardı. Ona görə şübhə halında HEÇ NƏ
        // etmirik — operator restart edib təkrar cəhd edir, itki sıfırdır.
        if (!poolPointsAtNewDsn)
        {
            const string reason =
                "bağlantı hovuzu yeni DSN ilə yenidən qurulmadı — sxem TOXUNULMADI "
                + "(DDL köhnə bazaya düşə bilərdi). Proqramı yenidən başladıb təkrar tətbiq edin.";
            details.Add($"XƏTA: {reason}");
            _log.LogError("ONBOARD_SCHEMA_SKIPPED_STALE_POOL");
            return (0, reason);
        }

        if (_migrations is null)
        {
            details.Add("Sxem avtomatik qurulmadı — miqrasiya runner-i qoşulmayıb (köhnə çağırış yolu).");
            return (0, null);
        }

        if (string.IsNullOrWhiteSpace(config.PostgresDsn))
        {
            details.Add("Sxem qurulmadı — Postgres DSN yoxdur.");
            return (0, null);
        }

        if (!Directory.Exists(_migrationsDirectory))
        {
            // Bu, quraşdırmanın natamamlığıdır, DSN-in problemi deyil — ona görə səbəb
            // ADI İLƏ deyilir (yol daxil), yoxsa «niyə işləmir?» sualı cavabsız qalar.
            var missing = $"miqrasiya qovluğu tapılmadı: {_migrationsDirectory}";
            details.Add($"XƏTA: {missing}");
            _log.LogError("ONBOARD_MIGRATIONS_DIR_MISSING path={Path}", _migrationsDirectory);
            return (0, missing);
        }

        try
        {
            // ── BAZA BOŞDURMU — `00-base-schema.sql` yalnız BOŞ bazada işləyir ──
            //
            // NİYƏ: həmin fayl 86 funksiyanı `CREATE OR REPLACE` edir və 104 policy-ni
            // `DROP`/yenidən yaradır. BOŞ bazada bu, quraşdırmanın özüdür. DOLDURULMUŞ
            // bazada isə — məsələn müştəri əvvəlki quraşdırıcı ilə qurulmuş bazanı
            // göstərirsə — mövcud funksiya və görünürlük qaydalarını SÜKUTLA əvəz edərdi.
            // Bu, məlumat itkisi deyil, LAKİN davranış itkisidir və geri qaytarmaq üçün
            // heç bir iz qalmır.
            //
            // Ölçü meyarı `kompasos` sxemində CƏDVƏLİN olub-olmamasıdır — reyestr
            // (`schema_migrations`) MEYAR DEYİL: başqa quraşdırıcı ilə qurulmuş bazada
            // reyestr fərqli adlandırma daşıya bilər və «boşdur» kimi oxunardı.
            //
            // Qərar `SqlMigrationRunner`-dədir — ƏVVƏL bu sinifdə `private` idi və
            // `--apply-migrations` operator əmri ondan kənarda qalırdı, yəni eyni qayda
            // iki yerdə, biri natamam. İndi tək implementasiya, iki çağıran.
            var exclude = await _migrations.BaseSchemaExclusionAsync(ct).ConfigureAwait(false);
            if (exclude is not null)
            {
                // Mesaj YALNIZ fayl həqiqətən mövcuddursa verilir: qovluqda onsuz da
                // olmayan faylı «atladıq» demək operatoru yanlış izə salardı (o, baza
                // sxeminin qəsdən kənarda saxlandığını düşünərdi).
                if (File.Exists(Path.Combine(_migrationsDirectory, BaseSchemaFileName)))
                    details.Add($"Baza BOŞ DEYİL — `{BaseSchemaFileName}` ATLANDI (mövcud funksiya/policy-lər "
                                + "qorunur). Yalnız artımlı miqrasiyalar tətbiq olunur.");
            }

            var results = await _migrations.ApplyAllAsync(_migrationsDirectory, ct, exclude)
                .ConfigureAwait(false);

            var applied = 0;
            string? firstError = null;

            foreach (var r in results)
            {
                if (r.Applied) { applied++; details.Add($"  TƏTBİQ OLUNDU  {r.FileName}"); }
                else if (r.Skipped) details.Add($"  artıq var       {r.FileName}");
                else
                {
                    // İLK xəta saxlanılır: runner onsuz da orada dayanır, sonrakı fayllar
                    // icra edilmir, ona görə ilk səbəb YEGANƏ əsl səbəbdir.
                    firstError ??= $"{r.FileName}: {r.Error}";
                    details.Add($"  XƏTA            {r.FileName}: {r.Error}");
                }

                if (r.Warning is not null) details.Add($"                  DİQQƏT: {r.Warning}");
            }

            if (firstError is not null)
            {
                _log.LogError("ONBOARD_SCHEMA_FAILED applied={Applied}", applied);
                return (applied, firstError);
            }

            details.Add($"Baza sxemi hazırdır — {applied} yeni miqrasiya tətbiq olundu, "
                        + $"{results.Count - applied} artıq mövcud idi.");
            _log.LogInformation("ONBOARD_SCHEMA_OK applied={Applied} total={Total}", applied, results.Count);
            return (applied, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Sirr sızmasın deyə yalnız tip + mesaj; DSN heç vaxt yazılmır.
            var reason = $"{ex.GetType().Name}: {ex.Message}";
            details.Add($"XƏTA: sxem qurulmadı — {reason}");
            _log.LogError("ONBOARD_SCHEMA_EXCEPTION type={Type}", ex.GetType().Name);
            return (0, reason);
        }
    }

    public async Task<OnboardingApplyResult> ApplyAsync(OnboardingRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var details = new List<string>();

        try
        {
            // QAYDA 1 — `Exists` yazıdan ƏVVƏL (bax sinif başlığı).
            var configAlreadyExisted = _config.Exists;

            KompasConfig? existing = null;
            try { existing = await _config.LoadAsync(ct).ConfigureAwait(false); }
            catch (Exception ex)
            {
                // Köhnə format və ya zədəli fayl — sıfırdan yazacağıq. Fakt qeyd olunur,
                // çünki bu hal pepper qərarını dəyişmir, amma sonrakı diaqnozu izah edir.
                details.Add($"Mövcud config oxunmadı ({ex.GetType().Name}) — yenidən yazılır.");
            }

            var hasNewKeys = !string.IsNullOrWhiteSpace(request.PostgresDsn)
                             || (!string.IsNullOrWhiteSpace(request.SupabaseUrl)
                                 && !string.IsNullOrWhiteSpace(request.SupabaseAnonKey))
                             || request.TenantId is not null;
            var hasUsableExisting = !string.IsNullOrWhiteSpace(existing?.PostgresDsn)
                                    || (!string.IsNullOrWhiteSpace(existing?.TenantSupabaseUrl)
                                        && !string.IsNullOrWhiteSpace(existing?.TenantSupabaseAnonKey));

            if (!hasNewKeys && !hasUsableExisting)
            {
                return new OnboardingApplyResult(false, false, true,
                    "Heç bir açar verilmədi və mövcud config-də də yararlı açar yoxdur.", details);
            }

            if (string.IsNullOrWhiteSpace(request.PostgresDsn) && hasUsableExisting)
                details.Add("Yeni DSN verilmədi — mövcud dəyər SAXLANILIR.");

            // SEC-005 — pepper qərarı. Mövcud pepper heç vaxt sükutla dəyişmir.
            //
            // İSTİSNA — nüsxədən bərpa olunmuş bazaya keçid: həmin bazanın parol/PIN hash-ları
            // NÜSXƏNİ ALAN quraşdırmanın pepper-i ilə yaradılıb. Bu kompüterin pepper-ini
            // saxlasaydıq bərpa olunmuş bazaya heç kim daxil ola bilməzdi. Bu, SÜKUTLU rotasiya
            // deyil: operator açıq şəkildə «Bu bazaya keç» seçib və fakt jurnala yazılır.
            var pepper = request.RestoredPepper is { Current: { Length: > 0 } restored }
                ? new PepperDecision(restored, request.RestoredPepper.Previous, Generated: false)
                : HashPepperFactory.Decide(existing?.HashPepper, existing?.HashPepperPrevious, configAlreadyExisted);

            // ── YENİ PEPPER QAPISI (2026-09-28) ──
            //
            // Pepper hər kompüterin öz config-indədir. İkinci kompüter DSN ilə qurulanda burada
            // YENİ pepper yaradılırdı və birincidə yaradılmış bütün parol/PIN-lər orada heç vaxt
            // yoxlanmırdı — heç bir xəbərdarlıq olmadan. Config faylı itmiş kompüterdə də eyni idi.
            // İndi şirkətin bazada artıq parol/PIN-li hesabı varsa yeni pepper YARADILMIR: yol
            // quraşdırma paketidir (və ya nüsxə). İstisna — köhnə formatlı config (yüklənir, amma
            // pepper sahəsi yoxdur): onun hash-ları pepper-siz yaradılıb və `Previous=""` ilə
            // yoxlanır, yəni yeni pepper heç nəyi sındırmır.
            var legacyConfigWithoutPepper = configAlreadyExisted && existing is not null
                                            && string.IsNullOrEmpty(existing.HashPepper);
            if (pepper.Generated && !legacyConfigWithoutPepper && _existingCredentials is not null
                && !request.ForceNewPepper)
            {
                var dsnForCheck = string.IsNullOrWhiteSpace(request.PostgresDsn) ? existing?.PostgresDsn : request.PostgresDsn;
                if (!string.IsNullOrWhiteSpace(dsnForCheck))
                {
                    bool hasAccounts;
                    try
                    {
                        hasAccounts = await _existingCredentials(dsnForCheck!, request.TenantId ?? existing?.TenantId, ct)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        // FAIL-CLOSED: bilmədiyimiz halda pepper yaratmaq ən pis seçimdir — geri
                        // qaytarıla bilməz. Baza əlçatmazdırsa quraşdırma onsuz da mənasızdır.
                        _log.LogWarning("ONBOARD_PEPPER_GUARD_UNKNOWN type={Type}", ex.GetType().Name);
                        return new OnboardingApplyResult(false, false, request.TenantId is null,
                            "Bazada mövcud hesablar yoxlanmadı — yeni şifrə açarı (pepper) yaradılmadı. " +
                            "Bağlantını yoxlayıb yenidən cəhd edin.", details);
                    }

                    if (hasAccounts)
                    {
                        _log.LogWarning("ONBOARD_PEPPER_REFUSED — şirkətin hesabları var, bu kompüterdə pepper yoxdur.");
                        details.Add("Yeni pepper YARADILMADI: bu şirkətin bazada parol/PIN-li hesabları var.");
                        return new OnboardingApplyResult(false, false, request.TenantId is null,
                            "Bu şirkətin artıq parol/PIN-li hesabları var, bu kompüterdə isə onların şifrə açarı " +
                            "(pepper) yoxdur. Yeni açar yaradılsaydı heç kim daxil ola bilməzdi. Mövcud kompüterdə " +
                            "«Cihazlar → Quraşdırma paketi» yaradın və burada «Paketdən quraşdır» seçin.", details);
                    }
                }
            }

            // Sirr açarı config-dən ƏVVƏL: quraşdırılmasa config yazılmır (yarımçıq kompüter qalmasın).
            if (request.SecretKey is { } secretKey)
            {
                if (_cipher is null)
                    return new OnboardingApplyResult(false, false, request.TenantId is null,
                        "Sirr açarı quraşdırıla bilmədi — şifrələmə xidməti qoşulmayıb.", details);
                var installed = _cipher.InstallKey(secretKey);
                details.Add(installed switch
                {
                    SecretKeyInstallOutcome.Installed => "Sirr açarı quraşdırıldı (dəyər loglanmır).",
                    SecretKeyInstallOutcome.AlreadyInstalled => "Sirr açarı artıq eyni idi.",
                    _ => "Sirr açarı quraşdırıldı; bu kompüterin əvvəlki açarı SİLİNMƏDİ — köhnə sirləri açmaq üçün saxlanılır.",
                });
                _log.LogInformation("ONBOARD_SECRET_KEY outcome={Outcome}", installed);
            }

            if (request.RestoredPepper is { Current: { Length: > 0 } })
            {
                details.Add("HashPepper köçürüldü (nüsxə/quraşdırma paketi) — həmin bazanın hash-ları onunla yaradılıb. Dəyər loglanmır.");
                if (!string.IsNullOrWhiteSpace(existing?.HashPepper)
                    && !string.Equals(existing!.HashPepper, pepper.Pepper, StringComparison.Ordinal))
                    details.Add("DİQQƏT: bu kompüterin əvvəlki pepper-i fərqli idi — köhnə bazaya geri qayıtsanız " +
                                "oradakı girişlər üçün köhnə config lazım olacaq.");
            }
            else if (pepper.Generated)
            {
                details.Add($"HashPepper YARADILDI ({HashPepperFactory.PepperByteLength} bayt, CSPRNG). Dəyər loglanmır.");
                if (pepper.Previous is not null)
                    details.Add("Config əvvəlcədən var idi → HashPepperPrevious=\"\" yazıldı ki, " +
                                "pepper-siz dövrdə yaradılmış parol/PIN hash-ları işləməyə davam etsin.");
            }
            else
            {
                details.Add("HashPepper artıq mövcuddur — TOXUNULMADI " +
                            "(sükutlu rotasiya bütün hash-ları etibarsız edərdi).");
            }

            var deviceUuid = !string.IsNullOrWhiteSpace(request.DeviceUuid)
                ? request.DeviceUuid!
                : (existing?.DeviceUuid ?? Guid.NewGuid().ToString());

            var config = new KompasConfig(
                PostgresDsn: string.IsNullOrWhiteSpace(request.PostgresDsn) ? existing?.PostgresDsn : request.PostgresDsn,
                TenantSupabaseUrl: string.IsNullOrWhiteSpace(request.SupabaseUrl) ? existing?.TenantSupabaseUrl : request.SupabaseUrl,
                TenantSupabaseAnonKey: string.IsNullOrWhiteSpace(request.SupabaseAnonKey) ? existing?.TenantSupabaseAnonKey : request.SupabaseAnonKey,
                VendorSupabaseUrl: existing?.VendorSupabaseUrl,
                VendorSupabaseAnonKey: existing?.VendorSupabaseAnonKey,
                DeviceUuid: deviceUuid,
                HashPepper: pepper.Pepper,
                HashPepperPrevious: pepper.Previous,
                TenantId: request.TenantId ?? existing?.TenantId);

            await _config.SaveAsync(config, ct).ConfigureAwait(false);
            details.Add($"Config yazıldı: {_config.ConfigFilePath}");

            // ── PEPPER KEŞİNİ YENİLƏ — hovuzdan ƏVVƏL, çünki daha kritikdir ──
            //
            // NƏ SINMIŞDI: pepper proses ömrü boyu keşlənir (`PreloadAsync` idempotentdir).
            // Bu metod config-i YENİDƏN YAZIR və `HashPepperFactory` yeni pepper təyin edə
            // bilər. Keş yenilənməsə, bu andan SONRA yaradılan HƏR hesab köhnə pepper ilə
            // hash-lanır, login isə config-dəki yenisi ilə yoxlayır — hesab yaranır, parol
            // düzgün yazılır, giriş isə həmişə `BAD_PASSWORD` verir və beş cəhddən sonra
            // hesab KİLİDLƏNİR. Sihirbazı təkrar açmaq kömək etmir («sistem artıq qurulub»).
            //
            // Praktikada bu, ilk quraşdırmanın TAM blokeri idi: operator DSN verir, sihirbaz
            // CEO yaradır, sonra heç kim daxil ola bilmir və səbəb heç bir jurnalda görünmür.
            if (_pinHasher is not null)
            {
                try
                {
                    await _pinHasher.ReloadAsync(ct).ConfigureAwait(false);
                    details.Add("Parol pepper-i yenidən oxundu.");
                }
                catch (Exception ex)
                {
                    // Sükutla keçmir: bu uğursuzluq sonradan «parol düzgün, giriş olmur»
                    // kimi görünərdi — səbəbi tapmaq üçün heç bir iz qalmazdı.
                    details.Add($"XƏBƏRDARLIQ: pepper yenilənmədi ({ex.GetType().Name}) — "
                                + "indi yaradılan hesablar login ola bilməyə bilər. Proqramı yenidən başladın.");
                    _log.LogError("ONBOARD_PEPPER_RELOAD_FAILED type={Type}", ex.GetType().Name);
                }
            }

            // Hovuzu yenidən qur — əks halda yeni DSN yalnız restart-dan sonra qüvvəyə minər.
            var poolPointsAtNewDsn = true;
            if (_dataSource is not null)
            {
                try
                {
                    await _dataSource.ReloadAsync(ct).ConfigureAwait(false);
                    details.Add("Bağlantı hovuzu yeni DSN ilə yenidən quruldu.");
                }
                catch (Exception ex)
                {
                    // Yazı UĞURLU oldu — hovuzun yenilənməməsi yalnız «restart lazımdır»
                    // deməkdir, ona görə bu istisna yuxarı buraxılmır.
                    //
                    // LAKİN sxem qurulması ARTIQ BURAXILA BİLMƏZ (bax aşağıda): hovuz hələ
                    // KÖHNƏ DSN-ə baxır, yəni DDL səhv bazaya gedərdi.
                    poolPointsAtNewDsn = false;
                    details.Add($"Hovuz yenilənmədi ({ex.GetType().Name}) — proqramı yenidən başladın.");
                    _log.LogWarning("ONBOARD_POOL_RELOAD_FAILED type={Type}", ex.GetType().Name);
                }
            }

            // ── SXEMİN AVTOMATİK QURULMASI ──
            //
            // NİYƏ BURADA: bu metod hər iki quraşdırma yolunun TƏK qıfıdır
            // (`--onboard-config` və Bərpa ekranındakı «Bağlantı quraşdırması»). Sxemi
            // burada qursaq, operator DSN-i hansı yolla versə də nəticə eynidir.
            //
            // NİYƏ config YAZILDIQDAN SONRA: runner DSN-i `IConfigManager`-dən oxuyur,
            // yəni yeni dəyər faylda olmalıdır. Hovuz da yuxarıda yenidən qurulub, ona görə
            // miqrasiya KÖHNƏ bazaya getmir — bu sıra məcburidir.
            //
            // NİYƏ UĞURSUZLUQ `Saved`-i AŞAĞI SALMIR: config həqiqətən yazıldı. İkisini bir
            // bayraqda birləşdirsəydik, istifadəçi «DSN səhvdir» qənaətinə gələr və düzgün
            // DSN-i təkrar-təkrar yazardı. Səbəb ayrıca `SchemaError` sahəsindədir.
            var (migrationsApplied, schemaError) =
                await ProvisionSchemaAsync(config, poolPointsAtNewDsn, details, ct).ConfigureAwait(false);

            var tenantMissing = config.TenantId is null;
            if (tenantMissing)
            {
                details.Add("XƏBƏRDARLIQ: TenantId TƏYİN EDİLMƏYİB — bu config ilə heç bir hesab login ola bilməz.");
                details.Add("Səbəb: login sorğusu `WHERE tenant_id = @t` şəklindədir; @t boş olduqda giriş rədd edilir.");
                details.Add("Proqram bu halda Login əvəzinə İlk-Quraşdırma sihirbazına yönləndirir.");
            }

            _log.LogInformation("ONBOARD_CONFIG_SAVED pepperGenerated={Gen} tenantSet={HasTenant}",
                pepper.Generated, !tenantMissing);

            // Mesaj PRİORİTETİ: sxem xətası tenant xəbərdarlığından ÖNCƏDİR. Sxem yoxdursa
            // tenant sihirbazı onsuz da işləyə bilməz (cədvəllər yoxdur), ona görə istifadəçini
            // əvvəlcə HƏQİQİ maneəyə yönəltmək lazımdır.
            var message = schemaError is not null
                ? $"Konfiqurasiya yazıldı, LAKİN baza sxemi qurulmadı: {schemaError}"
                : tenantMissing
                    ? "Konfiqurasiya yazıldı. Şirkət kimliyi hələ yoxdur — quraşdırma sihirbazı onu yaradacaq."
                    : "Konfiqurasiya yazıldı.";

            return new OnboardingApplyResult(
                Saved: true,
                PepperGenerated: pepper.Generated,
                TenantIdMissing: tenantMissing,
                MessageAz: message,
                Details: details,
                SchemaMigrationsApplied: migrationsApplied,
                SchemaError: schemaError);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            details.Add($"Xəta tipi: {ex.GetType().Name}");
            _log.LogError("ONBOARD_CONFIG_SAVE_FAILED type={Type}", ex.GetType().Name);
            return new OnboardingApplyResult(false, false, true,
                "Konfiqurasiya yazıla bilmədi — fayl icazələrini yoxlayın.", details);
        }
    }

    // ─────────────────────────── QURAŞDIRMA PAKETİ ─────────────────────────── //

    public async Task<byte[]> CreateInstallBundleAsync(string code, CancellationToken ct = default)
    {
        if (_cipher is null)
            throw new InvalidOperationException("Şifrələmə xidməti qoşulmayıb — paket yaradıla bilməz.");
        var cfg = await _config.LoadAsync(ct).ConfigureAwait(false)
                  ?? throw new InvalidOperationException("Bu kompüterin konfiqurasiyası oxunmadı.");
        if (string.IsNullOrWhiteSpace(cfg.PostgresDsn) || cfg.TenantId is not Guid tenant || string.IsNullOrEmpty(cfg.HashPepper))
            throw new InvalidOperationException("Bu kompüterin konfiqurasiyası natamamdır (bağlantı, şirkət və ya pepper yoxdur).");

        var key = _cipher.ExportKey();
        try
        {
            var bundle = InstallBundle.Seal(
                new InstallBundleContent(cfg.PostgresDsn!, tenant, cfg.HashPepper!, cfg.HashPepperPrevious, key),
                code, DateTimeOffset.UtcNow, Environment.MachineName);
            _log.LogInformation("INSTALL_BUNDLE_CREATED tenant={Tenant}", tenant);
            return bundle;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }
    }

    public async Task<OnboardingApplyResult> ApplyInstallBundleAsync(byte[] bundle, string code, CancellationToken ct = default)
    {
        InstallBundleContent content;
        try
        {
            content = InstallBundle.Open(bundle, code);
        }
        catch (InstallBundleWrongCodeException)
        {
            _log.LogWarning("INSTALL_BUNDLE_WRONG_CODE");
            return new OnboardingApplyResult(false, false, true, "Kod bu paketi açmır — kodu yenidən yoxlayın.", Array.Empty<string>());
        }
        catch (InstallBundleFormatException ex)
        {
            return new OnboardingApplyResult(false, false, true, ex.Message, Array.Empty<string>());
        }

        var result = await ApplyAsync(new OnboardingRequest(
            PostgresDsn: content.PostgresDsn,
            TenantId: content.TenantId,
            RestoredPepper: new RestoredPepper(content.HashPepper, content.HashPepperPrevious),
            SecretKey: content.SecretKey), ct).ConfigureAwait(false);

        var details = new List<string>
        {
            $"Paket: «{content.CreatedOn ?? "?"}» kompüterində, {content.CreatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm} yaradılıb.",
        };
        details.AddRange(result.Details);
        _log.LogInformation("INSTALL_BUNDLE_APPLIED saved={Saved} tenant={Tenant}", result.Saved, content.TenantId);
        return result with
        {
            Details = details,
            MessageAz = result.Saved && result.SchemaError is null
                ? "Bu kompüter quraşdırma paketindən quruldu — digər kompüterlərlə eyni açarlar."
                : result.MessageAz,
        };
    }

    /// <summary>
    /// Bu bazada (verilən şirkətdə) parol və ya PIN-i olan işçi varmı. Sxem yoxdursa — yox (təzə baza).
    /// </summary>
    /// <remarks>
    /// Şirkət məlumdursa <c>app.tenant_id</c> qurulur — RLS-li istifadəçi ilə sorğu sükutla «0 sətir»
    /// qaytarıb qapını açardı. İstisna yuxarı buraxılır: çağıran onu «bilinmir → yaratma» kimi oxuyur.
    /// </remarks>
    public static async Task<bool> HasExistingCredentialsAsync(string postgresDsn, Guid? tenantId, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(DsnConverter.ToNpgsql(postgresDsn))
        {
            Timeout = ProbeTimeoutSeconds,
            CommandTimeout = ProbeTimeoutSeconds,
            Pooling = false,
        };
        await using var conn = new NpgsqlConnection(builder.ConnectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        await using (var exists = new NpgsqlCommand("SELECT to_regclass('kompasos.employees') IS NOT NULL", conn))
        {
            if (await exists.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true) return false;
        }

        if (tenantId is Guid t)
        {
            await using var set = new NpgsqlCommand("SELECT set_config('app.tenant_id', @t, false)", conn);
            set.Parameters.AddWithValue("@t", t.ToString());
            await set.ExecuteScalarAsync(ct).ConfigureAwait(false);
        }

        await using var cmd = new NpgsqlCommand(HasCredentialsSql, conn);
        cmd.Parameters.Add("@t", NpgsqlTypes.NpgsqlDbType.Uuid).Value = (object?)tenantId ?? DBNull.Value;
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }

    internal const string HasCredentialsSql =
        "SELECT EXISTS (SELECT 1 FROM kompasos.employees " +
        "WHERE (@t::uuid IS NULL OR tenant_id = @t) AND (password_hash IS NOT NULL OR pin_hash IS NOT NULL))";
}
