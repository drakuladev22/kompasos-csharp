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

    public OnboardingConfigService(
        ConfigManager config,
        INpgsqlDataSourceProvider? dataSource = null,
        ILogger<OnboardingConfigService>? log = null,
        SqlMigrationRunner? migrations = null,
        string? migrationsDirectory = null,
        Core.Interfaces.IPinHasher? pinHasher = null)
    {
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
    private async Task<bool> IsSchemaEmptyAsync(CancellationToken ct)
    {
        try
        {
            var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
            if (src is null) return false;

            await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var cmd = new Npgsql.NpgsqlCommand(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'kompasos'", conn);

            var count = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
            return count == 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning("ONBOARD_SCHEMA_EMPTYCHECK_FAILED type={Type}", ex.GetType().Name);
            return false;
        }
    }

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
            var baseSchemaAllowed = await IsSchemaEmptyAsync(ct).ConfigureAwait(false);

            IReadOnlySet<string>? exclude = null;
            if (!baseSchemaAllowed)
            {
                exclude = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { BaseSchemaFileName };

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
            var pepper = HashPepperFactory.Decide(
                existing?.HashPepper, existing?.HashPepperPrevious, configAlreadyExisted);

            if (pepper.Generated)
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
}
