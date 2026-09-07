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
    public OnboardingConfigService(
        ConfigManager config,
        INpgsqlDataSourceProvider? dataSource = null,
        ILogger<OnboardingConfigService>? log = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _dataSource = dataSource;
        _log = (ILogger?)log ?? NullLogger.Instance;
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

            // Hovuzu yenidən qur — əks halda yeni DSN yalnız restart-dan sonra qüvvəyə minər.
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
                    details.Add($"Hovuz yenilənmədi ({ex.GetType().Name}) — proqramı yenidən başladın.");
                    _log.LogWarning("ONBOARD_POOL_RELOAD_FAILED type={Type}", ex.GetType().Name);
                }
            }

            var tenantMissing = config.TenantId is null;
            if (tenantMissing)
            {
                details.Add("XƏBƏRDARLIQ: TenantId TƏYİN EDİLMƏYİB — bu config ilə heç bir hesab login ola bilməz.");
                details.Add("Səbəb: login sorğusu `WHERE tenant_id = @t` şəklindədir; @t boş olduqda giriş rədd edilir.");
                details.Add("Proqram bu halda Login əvəzinə İlk-Quraşdırma sihirbazına yönləndirir.");
            }

            _log.LogInformation("ONBOARD_CONFIG_SAVED pepperGenerated={Gen} tenantSet={HasTenant}",
                pepper.Generated, !tenantMissing);

            return new OnboardingApplyResult(
                Saved: true,
                PepperGenerated: pepper.Generated,
                TenantIdMissing: tenantMissing,
                MessageAz: tenantMissing
                    ? "Konfiqurasiya yazıldı. Şirkət kimliyi hələ yoxdur — quraşdırma sihirbazı onu yaradacaq."
                    : "Konfiqurasiya yazıldı.",
                Details: details);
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
