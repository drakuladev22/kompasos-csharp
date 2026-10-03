using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>Bir miqrasiya faylının icra nəticəsi.</summary>
/// <param name="Skipped">Artıq tətbiq olunub — heç nə icra edilmədi.</param>
/// <param name="Warning">
/// Diqqət tələb edən, lakin icranı dayandırmayan hal (məs. fayl tətbiqdən sonra dəyişdirilib).
/// Nəticə siyahısında qaytarılır ki, CLI rejimi onu jurnala yaza bilsin — həmin mərhələdə
/// Serilog hələ qurulmayıb.
/// </param>
public sealed record MigrationOutcome(
    string FileName, bool Applied, bool Skipped, string? Error, string? Warning = null);

/// <summary>
/// <c>installer/migrations/*.sql</c> fayllarını SIRA ilə tətbiq edən operator aləti.
///
/// <para>
/// <b>NİYƏ VAR — SATIŞ YOLUNUN ƏN BÖYÜK MANEƏSİ İDİ.</b> Müştəri Setup.exe-ni qurandan sonra
/// beş SQL faylını ƏL İLƏ Supabase SQL Editor-dan icra etməli idi, özü də DÜZGÜN SIRA ilə;
/// bir addım buraxılsa proqram açılır, amma heç kim daxil ola bilmir və səbəb görünmür.
/// Qeyri-texniki alıcı üçün bu, praktiki olaraq keçilməz addımdır.
/// </para>
///
/// <para>
/// <b>CLAUDE.md §7 ilə münasibət.</b> Sənəd deyir: «Miqrasiya YOX — DB-nin özü Python
/// quraşdırıcısı ilə idarə olunur». Bu sinif həmin qaydanı POZMUR: tətbiq DDL-i öz-özünə,
/// avtomatik İCRA ETMİR. Bu, operatorun AÇIQ çağırdığı CLI rejimidir —
/// <c>--seed-root</c>, <c>--provision-tenant</c>, <c>--dump-schema</c> ilə eyni kateqoriya
/// (onların ikisi onsuz da DB-yə YAZIR). Fərq budur: DDL mətnini bu port yazmır, sadəcə
/// paketlə gələn, insan tərəfindən yazılmış faylları icra edir.
/// </para>
///
/// <para>
/// <b>SQL PARSER YAZILMIR.</b> Faylları «;» ilə bölmək dollar-quoted <c>DO $$ … $$</c>
/// bloklarını və sətir literallarındakı nöqtəli vergülləri sındırardı. Bunun əvəzinə fayl
/// BÜTÖV göndərilir; ayrıca icra tələb edən nadir hal isə AÇIQ marker ilə bildirilir:
/// </para>
/// <code>
/// -- @@KOMPASOS-SPLIT@@
/// </code>
/// <para>
/// Marker faylı hissələrə bölür və hər hissə AYRI çağırışla icra olunur. Yeganə real
/// istifadəçisi <c>001</c>-dir: <c>ALTER TYPE … ADD VALUE</c> ilə əlavə edilən enum dəyəri
/// EYNİ transaksiyada İSTİFADƏ EDİLƏ BİLMİR, ona görə HİSSƏ 1 və HİSSƏ 2 ayrı getməlidir.
/// </para>
///
/// <para>
/// <b>Reyestr:</b> <c>kompasos.schema_migrations</c> — hansı faylın nə vaxt tətbiq olunduğu.
/// Təkrar çağırış artıq tətbiq olunmuşları ATLAYIR, yəni əmr istənilən sayda təhlükəsiz
/// təkrarlana bilər. Faylların özü də idempotentdir (<c>IF NOT EXISTS</c>) — iki qat müdafiə.
/// </para>
/// </summary>
public sealed class SqlMigrationRunner
{
    /// <summary>Faylı ayrıca icra olunan hissələrə bölən marker (bax sinif başlığı).</summary>
    public const string SplitMarker = "-- @@KOMPASOS-SPLIT@@";

    /// <summary>
    /// Miqrasiya SAYILMAYAN fayllar. <c>003-diagnose.sql</c> diaqnostikadır — DDL yazmır,
    /// yalnız vəziyyəti oxuyur; reyestrə düşsəydi «tətbiq olundu» kimi görünərdi.
    /// </summary>
    private static readonly string[] ExcludedMarkers = { "-diagnose" };

    private readonly IConfigManager _config;
    private readonly ILogger<SqlMigrationRunner> _log;

    public SqlMigrationRunner(IConfigManager config, ILogger<SqlMigrationRunner> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// Qovluqdakı bütün miqrasiyaları ad sırası ilə tətbiq edir.
    /// <para>
    /// <b>İlk xətada DAYANIR</b> — sonrakı miqrasiyalar əvvəlkinin nəticəsindən asılıdır
    /// (məs. <c>003</c> <c>000</c>-ın RLS köməkçilərini tələb edir). Davam etsəydik
    /// səbəb-nəticə zənciri qarışar və operator hansı addımın sındığını tapa bilməzdi.
    /// </para>
    /// </summary>
    /// <param name="excludeFiles">
    /// Bu fayllar ATLANIR (ad üzrə, böyük/kiçik hərf fərqi yoxdur) və nəticə siyahısına
    /// ümumiyyətlə düşmür.
    ///
    /// <para>
    /// <b>Yeganə real istifadəçisi:</b> avtomatik quraşdırma MÖVCUD bazada
    /// <c>00-base-schema.sql</c>-i işlətməməlidir. Həmin fayl 86 funksiyanı
    /// <c>CREATE OR REPLACE</c> edir və 104 policy-ni <c>DROP</c>/yenidən yaradır — boş
    /// bazada bu, quraşdırmanın ÖZÜDÜR, doldurulmuş bazada isə mövcud davranışın sükutla
    /// əvəzlənməsi olardı. Qərarı çağıran verir (bax
    /// <c>OnboardingConfigService.ProvisionSchemaAsync</c>) — lakin qərarın ÖZÜ artıq
    /// <see cref="IsSchemaEmptyAsync"/>-dədir, yəni tək implementasiyadır.
    /// </para>
    /// </param>
    /// <summary>Baza sxemi faylının adı — «yalnız boş bazada» qapısının hədəfi.</summary>
    public const string BaseSchemaFileName = "00-base-schema.sql";

    /// <summary>
    /// <c>kompasos</c> sxemində heç bir cədvəl yoxdursa baza BOŞ sayılır.
    ///
    /// <para>
    /// <b>Niyə burada, çağıranda deyil:</b> əvvəl bu yoxlama YALNIZ
    /// <c>OnboardingConfigService</c>-in içində, <c>private</c> olaraq vardı — nəticədə
    /// <c>--apply-migrations</c> operator əmri qapıdan TAMAMİLƏ kənarda qalırdı və
    /// doldurulmuş bazada <c>00-base-schema.sql</c>-i yenidən işlədirdi (86 funksiya
    /// <c>CREATE OR REPLACE</c>, 104 policy <c>DROP</c>/yenidən yaradılır). Bu, layihədə
    /// təkrarlanan qüsur sinfidir: eyni qayda iki yerdə, biri natamam.
    /// </para>
    /// <para>
    /// <b>Şübhə halında BOŞ DEYİL deyilir:</b> sorğu hər hansı səbəbdən sınsa <c>false</c>
    /// qayıdır — yəni baza sxemi ATLANIR. Səhv istiqamət ucuzdur (operator faylı açıq
    /// şəkildə tətbiq edə bilər), tərsi isə mövcud quraşdırmanı sükutla əvəzləyərdi.
    /// </para>
    /// </summary>
    public async Task<bool> IsSchemaEmptyAsync(CancellationToken ct = default)
    {
        try
        {
            var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
            if (src is null) return false;

            await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
            return await IsSchemaEmptyOnAsync(conn, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogWarning("MIGRATION_SCHEMA_EMPTYCHECK_FAILED type={Type}", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// <see cref="IsSchemaEmptyAsync"/>-in açıq bağlantı üzərindəki forması — şübhə halında da
    /// EYNİ istiqamət: sorğu sınsa <c>false</c> (baza sxemi atlanır).
    /// </summary>
    private async Task<bool> IsSchemaEmptyOnAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        try
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'kompasos'", conn);

            var count = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? 0L);
            return count == 0;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log.LogWarning("MIGRATION_SCHEMA_EMPTYCHECK_FAILED type={Type}", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Baza doldurulubsa <see cref="BaseSchemaFileName"/>-i siyahıdan çıxarır.
    /// <para>
    /// <b>Niyə icraçının öz daxilində də var (2026-10-03):</b> qapı əvvəl yalnız ÇAĞIRANLARDA
    /// idi — CLI, onboarding və bərpa onu qururdu, Root panelinin «Miqrasiyaları tətbiq et»
    /// düyməsi isə QURMURDU. Yəni doldurulmuş bazada düymə 86 funksiyanı və 104 policy-ni
    /// sükutla baza vəziyyətinə qaytarardı. Eyni qayda dördüncü dəfə çağıranın yaddaşına
    /// buraxılsaydı, növbəti çağıran da onu unuda bilərdi; indi qapını keçmək mümkün deyil.
    /// <see cref="BaseSchemaExclusionAsync"/> çağıranlarda QALIR — onlar «atlandı» mesajını
    /// operatora göstərmək üçün qərarı əvvəlcədən bilməlidirlər.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<string> GateBaseSchema(IReadOnlyList<string> paths, bool schemaIsEmpty) =>
        schemaIsEmpty
            ? paths
            : paths.Where(p => !string.Equals(
                    Path.GetFileName(p), BaseSchemaFileName, StringComparison.OrdinalIgnoreCase))
                .ToList();

    /// <summary>
    /// Tətbiq olunmamış faylların ADLARI, tətbiq sırası ilə. <see cref="ApplyAllAsync"/>-in
    /// icra edəcəyi dəstlə EYNİDİR: baza sxemi qapısı və reyestr eyni qaydada tətbiq olunur —
    /// zolaq «gözləyir» deyib düymə heç nə etməsəydi, operator səbəbi tapa bilməzdi.
    /// </summary>
    internal static IReadOnlyList<string> SelectPending(
        IReadOnlyList<string> paths, IEnumerable<string> appliedFileNames, bool schemaIsEmpty)
    {
        var applied = new HashSet<string>(appliedFileNames, StringComparer.OrdinalIgnoreCase);
        return GateBaseSchema(paths, schemaIsEmpty)
            .Select(p => Path.GetFileName(p))
            .Where(name => !applied.Contains(name))
            .ToList();
    }

    /// <summary>
    /// Qovluqdakı, bazada hələ tətbiq olunmamış miqrasiyalar — YALNIZ OXUYUR.
    ///
    /// <para>
    /// <b>Niyə var:</b> yeniləmə (Setup.exe və ya avtomatik yeniləmə) yeni faylı qovluğa
    /// qoyur, bazaya isə tətbiq ETMİR — bu, operatorun açıq addımıdır. Unudulanda yeni
    /// bölmələr sadəcə görünmür və səbəb heç yerdə yazılmır (027 ilə məhz belə oldu: flag-lər
    /// bazada olmadığı üçün CEO da üç yeni ekranı görmürdü). Root-un zolağı bu siyahıdan qurulur.
    /// </para>
    /// <para>
    /// <b>Reyestr YARADILMIR</b> (<see cref="ApplyAllAsync"/>-dən fərqli olaraq): yoxlama
    /// hər Root girişində işləyir və DDL icra etməməlidir. Reyestr yoxdursa heç nə tətbiq
    /// olunmayıb sayılır.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<string>> GetPendingAsync(
        string migrationsDirectory, CancellationToken ct = default)
    {
        var files = DiscoverFiles(migrationsDirectory);

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Postgres DSN konfiqurasiya olunmayıb.");

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        var schemaIsEmpty = await IsSchemaEmptyOnAsync(conn, ct).ConfigureAwait(false);

        await using var exists = new NpgsqlCommand(
            "SELECT to_regclass('kompasos.schema_migrations') IS NOT NULL", conn);
        var hasRegistry = (bool)(await exists.ExecuteScalarAsync(ct).ConfigureAwait(false) ?? false);

        var applied = hasRegistry
            ? (await ReadAppliedAsync(conn, ct).ConfigureAwait(false)).Keys
            : (IEnumerable<string>)Array.Empty<string>();

        return SelectPending(files, applied, schemaIsEmpty);
    }

    /// <summary>
    /// Baza boş DEYİLSƏ <see cref="BaseSchemaFileName"/>-i kənarlaşdıran dəst qaytarır;
    /// boşdursa <c>null</c> (heç nə atlanmır). Hər iki çağıran bunu işlədir ki, qərar
    /// TƏK yerdə qalsın.
    /// </summary>
    public async Task<IReadOnlySet<string>?> BaseSchemaExclusionAsync(CancellationToken ct = default)
        => await IsSchemaEmptyAsync(ct).ConfigureAwait(false)
            ? null
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { BaseSchemaFileName };

    public async Task<IReadOnlyList<MigrationOutcome>> ApplyAllAsync(
        string migrationsDirectory,
        CancellationToken ct = default,
        IReadOnlySet<string>? excludeFiles = null)
    {
        var files = DiscoverFiles(migrationsDirectory);

        if (excludeFiles is { Count: > 0 })
            files = files
                .Where(p => !excludeFiles.Contains(Path.GetFileName(p)))
                .ToList();

        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres DSN konfiqurasiya olunmayıb — əvvəlcə `--onboard-config` işlədin.");

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);

        // Baza sxemi qapısı — reyestr yaradılmazdan ƏVVƏL: `EnsureRegistryAsync` `kompasos`
        // sxemində cədvəl yaradır və ondan sonra boş baza «boş deyil» oxunardı.
        // Səbəb: bax `GateBaseSchema`.
        files = GateBaseSchema(files, await IsSchemaEmptyOnAsync(conn, ct).ConfigureAwait(false));

        // ── `search_path` — miqrasiya bağlantısı üçün də lazımdır ──
        //
        // NƏ SINMIŞDI: `TenantScopedNpgsqlSession` artıq `search_path` qurur, LAKİN runner
        // ondan keçmir — öz bağlantısını açır. Miqrasiya SQL-i özü tam kvalifikasiyalıdır,
        // yəni problem orada deyil: sətir yazılanda atəşlənən KÖHNƏ trigger funksiyaları
        // (Python dövrünün qalığı, `SET search_path` bəndi OLMADAN) cədvəllərə sxemsiz
        // müraciət edir. Supabase pooler-də defolt `search_path` `"$user", public`-dir, ona
        // görə seed bərpası `42P01: relation "permission_flags" does not exist` ilə dayanırdı
        // — halbuki cədvəl mövcuddur.
        //
        // Eyni kök səbəb, iki ayrı bağlantı yolu: birini düzəldib digərini unutmaq məhz
        // belə gec aşkarlanan qüsur yaradır.
        await using (var sp = new NpgsqlCommand(
            "SELECT set_config('search_path', 'kompasos, public', false)", conn))
        {
            await sp.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await EnsureRegistryAsync(conn, ct).ConfigureAwait(false);
        var applied = await ReadAppliedAsync(conn, ct).ConfigureAwait(false);

        var results = new List<MigrationOutcome>();
        foreach (var path in files)
        {
            var name = Path.GetFileName(path);
            var sql = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            var checksum = Sha256(sql);

            if (applied.TryGetValue(name, out var priorChecksum))
            {
                // Məzmun dəyişibsə TƏKRAR İCRA ETMİRİK: tətbiq olunmuş DDL-i yenidən
                // qaçırmaq gözlənilməz nəticə verə bilər. Operator xəbərdar edilir.
                string? warning = null;
                if (!string.Equals(priorChecksum, checksum, StringComparison.OrdinalIgnoreCase))
                {
                    warning = "Fayl tətbiqdən SONRA dəyişdirilib — təkrar icra edilmir, " +
                              "fərqi əl ilə nəzərdən keçirin.";
                    _log.LogWarning("MIGRATION_CHANGED {File} — {Warning}", name, warning);
                }

                results.Add(new MigrationOutcome(name, Applied: false, Skipped: true, Error: null, Warning: warning));
                _log.LogInformation("MIGRATION_SKIP {File} — artıq tətbiq olunub.", name);
                continue;
            }

            try
            {
                await ExecuteFileAsync(conn, sql, ct).ConfigureAwait(false);
                await RecordAsync(conn, name, checksum, ct).ConfigureAwait(false);
                results.Add(new MigrationOutcome(name, Applied: true, Skipped: false, Error: null));
                _log.LogInformation("MIGRATION_OK {File}", name);
            }
            catch (Exception ex)
            {
                results.Add(new MigrationOutcome(name, Applied: false, Skipped: false, Error: ex.Message));
                _log.LogError(ex, "MIGRATION_FAILED {File} — sonrakılar icra EDİLMƏDİ.", name);
                break;
            }
        }

        return results;
    }

    /// <summary>
    /// Tətbiq olunacaq faylları AD SIRASI ilə tapır. DB-yə TOXUNMUR — ona görə ayrıca
    /// metoddur: sıra, istisna və boş-qovluq davranışı DB olmadan test edilə bilsin.
    /// </summary>
    internal static IReadOnlyList<string> DiscoverFiles(string migrationsDirectory)
    {
        if (!Directory.Exists(migrationsDirectory))
            throw new DirectoryNotFoundException(
                $"Miqrasiya qovluğu tapılmadı: {migrationsDirectory}");

        var files = Directory.GetFiles(migrationsDirectory, "*.sql")
            .Where(f => !ExcludedMarkers.Any(m =>
                Path.GetFileName(f).Contains(m, StringComparison.OrdinalIgnoreCase)))
            // Ad sırası = tətbiq sırası. Fayllar `000-`, `001-` … ilə başlayır, ona görə
            // ordinal sıralama nömrə sırası ilə üst-üstə düşür.
            .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
            .ToList();

        if (files.Count == 0)
            throw new InvalidOperationException(
                $"Qovluqda .sql faylı yoxdur: {migrationsDirectory}");

        return files;
    }

    /// <summary>
    /// Faylı ayrıca icra olunacaq hissələrə bölür. Yalnız şərhdən ibarət hissələr atılır.
    /// DB-yə toxunmur — bölmə məntiqi ayrıca test olunur.
    /// </summary>
    internal static IReadOnlyList<string> SplitParts(string sql) =>
        sql.Split(SplitMarker, StringSplitOptions.None)
           .Where(p => !string.IsNullOrWhiteSpace(StripComments(p)))
           .ToList();

    /// <summary>
    /// Faylı icra edir. Marker varsa hissələr AYRI çağırışlarla gedir (bax sinif başlığı).
    /// Fayl öz <c>BEGIN;/COMMIT;</c>-ini daşıyırsa o, olduğu kimi işləyir — kənardan
    /// əlavə transaksiya AÇMIRIQ, əks halda `ALTER TYPE … ADD VALUE` sınardı.
    /// </summary>
    private static async Task ExecuteFileAsync(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        foreach (var part in SplitParts(sql))
        {
            await using var cmd = new NpgsqlCommand(part, conn) { CommandTimeout = 300 };
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Hissənin YALNIZ şərhdən ibarət olub-olmadığını müəyyən etmək üçün. Boş/şərh hissəni
    /// göndərmək xəta vermir, amma jurnalda mənasız sətir yaradır.
    /// </summary>
    private static string StripComments(string sql) =>
        string.Join('\n', sql.Split('\n')
            .Select(l => l.TrimStart())
            .Where(l => !l.StartsWith("--", StringComparison.Ordinal)));

    private static async Task EnsureRegistryAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        // Reyestrin ÖZÜ miqrasiya deyil — onsuz heç bir miqrasiya izlənə bilməz.
        // `kompasos` sxemi mövcud olmaya bilər (tam təmiz baza), ona görə o da yaradılır.
        //
        // SÜTUN ADI: `filename` — `file_name` DEYİL. Baza sxemində (00-base-schema.sql,
        // canlı DB-dən generasiya olunub) sütunun adı `filename`-dir və PK də onun üzərindədir.
        // Runner `file_name` yazırdı; provisionlanmış bazada `CREATE TABLE IF NOT EXISTS`
        // heç nə etmir, ona görə NÖVBƏTİ sorğu — `SELECT file_name …` — 42703 ilə düşürdü.
        // Yəni `--apply-migrations` real quraşdırmada ÜMUMİYYƏTLƏ işləmirdi; qüsur yalnız
        // tamamilə boş bazada gizlənirdi (orada runner cədvəli özü yaradırdı).
        //
        // Bootstrap forması baza sxemi ilə HƏRFİ-HƏRFİNƏ eyni saxlanılır: əks halda təmiz
        // bazada əvvəl runner 3 sütunlu cədvəl yaradar, sonra `00-base-schema.sql`-in
        // `IF NOT EXISTS` variantı atlanar və `applied_by`/`duration_ms` əbədi çatışmazdı.
        await using var cmd = new NpgsqlCommand(@"
            CREATE SCHEMA IF NOT EXISTS kompasos;
            CREATE TABLE IF NOT EXISTS kompasos.schema_migrations (
                filename   text        NOT NULL PRIMARY KEY,
                checksum   text        NOT NULL,
                applied_at timestamptz NOT NULL DEFAULT now(),
                applied_by text        NOT NULL DEFAULT CURRENT_USER,
                duration_ms integer
            );", conn);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<Dictionary<string, string>> ReadAppliedAsync(
        NpgsqlConnection conn, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = new NpgsqlCommand(
            "SELECT filename, checksum FROM kompasos.schema_migrations", conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            map[r.GetString(0)] = r.GetString(1);
        return map;
    }

    private static async Task RecordAsync(
        NpgsqlConnection conn, string fileName, string checksum, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.schema_migrations (filename, checksum)
            VALUES (@f, @c)
            ON CONFLICT (filename) DO UPDATE SET checksum = EXCLUDED.checksum,
                                                 applied_at = now()", conn);
        cmd.Parameters.Add("@f", NpgsqlDbType.Text).Value = fileName;
        cmd.Parameters.Add("@c", NpgsqlDbType.Text).Value = checksum;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
