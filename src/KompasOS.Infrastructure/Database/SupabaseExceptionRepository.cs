using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Exceptions;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 3 — <see cref="IExceptionRepository"/>-nin <c>kompasos.exceptions</c> üzərində
/// real implementasiyası.
///
/// <para>
/// <b>NİYƏ SONRADAN YAZILDI.</b> Bu portun <c>src/</c> altında HEÇ BİR implementasiyası yox
/// idi — yalnız interfeys və bir test-double. Nəticə zəncirvari idi:
/// <c>ExceptionEngineUseCase</c> qurula bilmirdi → <c>ExceptionDetectionWorker</c> DI-dan
/// resolve olunmurdu → <c>IHost.StartAsync()</c> «Unable to resolve service for type
/// ExceptionEngineUseCase» ilə DAYANIRDI → hostdakı QALAN ALTI arxa-fon servisi də
/// (offline drenaj, NTP, 1C sinxronu, məzuniyyət provisioning-i, sübut yükləməsi) işə
/// düşmürdü. Yəni tək çatışmayan adapter bütün arxa-fon qatını söndürürdü.
/// </para>
///
/// <para>
/// <b>Cədvəl artıq canlı sxemdədir</b> (`kompasos.exceptions`, 15 sütun) — miqrasiya
/// tələb olunmur (CLAUDE.md §7: bu port DB-ni idarə etmir).
/// </para>
///
/// <para>
/// <b>Enum mətn formaları DB CHECK güzgüsüdür:</b> `exceptions_severity_check` →
/// `LOW|MEDIUM|HIGH|CRITICAL`, `exceptions_status_check` → `OPEN|REVIEWED|DISMISSED`.
/// Kod tərəfdə <c>ToUpperInvariant</c> ilə deyil, AÇIQ xəritə ilə yazılır: enum adı
/// dəyişsə kompilyator xəbər versin, DB isə sükutla `23514` atmasın.
/// </para>
///
/// <para>
/// <b>`source` xarici açardır</b> (`exceptions_source_fkey` → `exception_sources.code`) —
/// qeydiyyatdan keçməmiş mənbə kodu ilə yazı `23503` verir. Bu QƏSDƏN belədir: mənbə
/// reyestri istisna növlərinin kanonik siyahısıdır; sərbəst mətn buraxılsaydı dedupe
/// açarı mənasını itirərdi.
/// </para>
/// </summary>
public sealed class SupabaseExceptionRepository : TenantScopedRepositoryBase, IExceptionRepository
{
    private const string Columns =
        "id, tenant_id, source, employee_id, store_id, detail, context_json, " +
        "severity, status, dedupe_key, reviewed_by, reviewed_at, review_note, created_at";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseExceptionRepository> _log;
    private bool? _tableExists;

    public SupabaseExceptionRepository(IConfigManager config, ILogger<SupabaseExceptionRepository> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    // ─────────────────────────────── OXU ─────────────────────────────── //

    public async Task<ExceptionRecord?> GetByIdAsync(
        Guid tenantId, Guid exceptionId, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
        if (session is null) return null;

        await using var cmd = new NpgsqlCommand(
            $"SELECT {Columns} FROM kompasos.exceptions " +
            "WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = exceptionId;
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return Read(r);
    }

    public async Task<ExceptionRecord?> FindByDedupeKeyAsync(
        Guid tenantId, string source, string dedupeKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dedupeKey)) return null;

        var scope = TenantScope.FromTenantId(tenantId);
        await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
        if (session is null) return null;

        // `source` və `dedupe_key` birlikdə axtarılır: eyni dedupe açarı fərqli mənbələrdə
        // təkrarlana bilər (məs. «gecikmə» və «üz qeydiyyatı» qaydaları eyni işçi-gün
        // açarını qura bilər) və onları qarışdırmaq bir tapıntını digərinin dublikatı sayardı.
        await using var cmd = new NpgsqlCommand(
            $"SELECT {Columns} FROM kompasos.exceptions " +
            "WHERE source = @src AND dedupe_key = @dk " +
            "  AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId) " +
            "ORDER BY created_at DESC LIMIT 1",
            session.Connection);
        cmd.Parameters.Add("@src", NpgsqlDbType.Text).Value = source.Trim().ToUpperInvariant();
        cmd.Parameters.Add("@dk", NpgsqlDbType.Text).Value = dedupeKey;
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return Read(r);
    }

    public async Task<IReadOnlyList<ExceptionRecord>> ListOpenAsync(
        Guid tenantId, ExceptionSeverity minSeverity, int pageSize, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        await using var session = await OpenAsync(scope, ct).ConfigureAwait(false);
        if (session is null) return Array.Empty<ExceptionRecord>();

        // Severity DB-də MƏTNDİR, ona görə «minimum severity» müqayisəsi SQL-də sıra
        // nömrəsinə çevrilir. Sabit siyahıdan qurulur (istifadəçi girişi deyil) —
        // `array_position` etiketin özünü deyil, kataloqdakı YERİNİ müqayisə edir.
        await using var cmd = new NpgsqlCommand(
            $"SELECT {Columns} FROM kompasos.exceptions " +
            "WHERE status = 'OPEN' " +
            "  AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId) " +
            "  AND array_position(ARRAY['LOW','MEDIUM','HIGH','CRITICAL'], severity) " +
            "      >= array_position(ARRAY['LOW','MEDIUM','HIGH','CRITICAL'], @minSev) " +
            "ORDER BY created_at DESC LIMIT @lim",
            session.Connection);
        AddTenant(cmd, scope);
        cmd.Parameters.Add("@minSev", NpgsqlDbType.Text).Value = ToDb(minSeverity);
        // Səhifə ölçüsü hər zaman məhduddur: LIMIT-siz sorğu böyük tenant-da UI-ı dondurardı.
        cmd.Parameters.Add("@lim", NpgsqlDbType.Integer).Value = pageSize <= 0 ? 100 : Math.Min(pageSize, 1000);

        var list = new List<ExceptionRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    // ─────────────────────────────── YAZI ─────────────────────────────── //

    public async Task SaveAsync(ExceptionRecord record, CancellationToken ct = default)
    {
        if (record is null) throw new ArgumentNullException(nameof(record));

        var scope = TenantScope.FromTenantId(record.TenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, record.TenantId, "exception.save");

        var session = await OpenAsync(scope, ct).ConfigureAwait(false);
        if (session is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — istisna sətri yazıla bilmədi.");

        await using (session)
        {
            // `created_at` QƏSDƏN göndərilmir: `enforce_server_created_at` BEFORE INSERT
            // trigger-i onu `now()` ilə əvəzləyir (TIME-1). Client dəyəri göndərmək
            // trigger-in nə etdiyini oxunmaz edərdi.
            await using var cmd = new NpgsqlCommand(@"
                INSERT INTO kompasos.exceptions
                    (id, tenant_id, source, employee_id, store_id, detail, context_json,
                     severity, status, dedupe_key, reviewed_by, reviewed_at, review_note, updated_at)
                VALUES
                    (@id, @tenantId, @src, @emp, @store, @detail, @ctx::jsonb,
                     @sev, @status, @dk, @revBy, @revAt, @revNote, now())
                ON CONFLICT (id) DO UPDATE SET
                    status      = EXCLUDED.status,
                    reviewed_by = EXCLUDED.reviewed_by,
                    reviewed_at = EXCLUDED.reviewed_at,
                    review_note = EXCLUDED.review_note,
                    updated_at  = now()",
                session.Connection);

            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = record.Id;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = record.TenantId;
            cmd.Parameters.Add("@src", NpgsqlDbType.Text).Value = record.Source;
            cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = record.EmployeeId;
            cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = record.StoreId;
            cmd.Parameters.Add("@detail", NpgsqlDbType.Text).Value = record.Detail;
            cmd.Parameters.Add("@ctx", NpgsqlDbType.Text).Value = JsonSerializer.Serialize(record.Context);
            cmd.Parameters.Add("@sev", NpgsqlDbType.Text).Value = ToDb(record.Severity);
            cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = ToDb(record.Status);
            cmd.Parameters.Add("@dk", NpgsqlDbType.Text).Value = (object?)record.DedupeKey ?? DBNull.Value;
            cmd.Parameters.Add("@revBy", NpgsqlDbType.Uuid).Value = (object?)record.ReviewedBy ?? DBNull.Value;
            cmd.Parameters.Add("@revAt", NpgsqlDbType.TimestampTz).Value = (object?)record.ReviewedAt ?? DBNull.Value;
            cmd.Parameters.Add("@revNote", NpgsqlDbType.Text).Value = (object?)record.ReviewNote ?? DBNull.Value;

            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    // ────────────────────────────── KÖMƏKÇİLƏR ────────────────────────────── //

    private async Task<TenantScopedNpgsqlSession?> OpenAsync(TenantScope scope, CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            // DSN hələ yoxdur (bootstrap fazası) — oxu boş qayıdır, yazı isə açıq istisna atır.
            // Bu, digər adapterlərlə eyni davranışdır.
            _log.LogDebug("Postgres DSN yoxdur — istisna repozitoriyası boş nəticə qaytarır.");
            return null;
        }

        var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        return session;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'exceptions')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists != true)
            throw new NotSupportedException(
                "kompasos.exceptions cədvəli canlı sxemdə mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    private static ExceptionRecord Read(NpgsqlDataReader r)
    {
        var record = new ExceptionRecord(
            exceptionId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            source: r.GetString(2),
            employeeId: r.GetGuid(3),
            storeId: r.GetGuid(4),
            detail: r.GetString(5),
            createdAt: r.GetFieldValue<DateTimeOffset>(13).ToUniversalTime(),
            context: ReadContext(r, 6),
            severity: ParseSeverity(r.GetString(7)),
            status: ParseStatus(r.GetString(8)),
            dedupeKey: r.IsDBNull(9) ? null : r.GetString(9),
            reviewedBy: r.IsDBNull(10) ? null : r.GetGuid(10),
            reviewedAt: r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11).ToUniversalTime(),
            reviewNote: r.IsDBNull(12) ? null : r.GetString(12));

        // REHİDRASİYA, YENİ TAPINTI DEYİL: konstruktor `Open` sətir üçün
        // `ExceptionRaisedEvent` qeyd edir — bu, YARADILMA yolunun davranışıdır.
        // DB-dən oxunan sətir üçün həmin hadisə TƏKRAR yayılsaydı, hər siyahı açılışında
        // bildiriş göndərilərdi. Ona görə toplanmış hadisələr burada atılır.
        record.DiscardEvents();
        return record;
    }

    private static IReadOnlyDictionary<string, object> ReadContext(NpgsqlDataReader r, int ordinal)
    {
        if (r.IsDBNull(ordinal)) return new Dictionary<string, object>();
        var json = r.GetString(ordinal);
        if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, object>();
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, object>>(json)
                   ?? new Dictionary<string, object>();
        }
        catch (JsonException)
        {
            // Pozulmuş kontekst BÜTÜN sətri yararsız etməməlidir: kontekst diaqnostik
            // əlavədir, istisnanın özü deyil. Boş lüğət qaytarılır və sətir oxunur.
            return new Dictionary<string, object>();
        }
    }

    // DB CHECK güzgüsü — açıq xəritə (bax sinif başlığı).
    private static string ToDb(ExceptionSeverity s) => s switch
    {
        ExceptionSeverity.Low => "LOW",
        ExceptionSeverity.Medium => "MEDIUM",
        ExceptionSeverity.High => "HIGH",
        ExceptionSeverity.Critical => "CRITICAL",
        _ => throw new NotSupportedException($"Naməlum istisna ciddiliyi: {s}"),
    };

    private static string ToDb(ExceptionStatus s) => s switch
    {
        ExceptionStatus.Open => "OPEN",
        ExceptionStatus.Reviewed => "REVIEWED",
        ExceptionStatus.Dismissed => "DISMISSED",
        _ => throw new NotSupportedException($"Naməlum istisna statusu: {s}"),
    };

    private static ExceptionSeverity ParseSeverity(string s) => s switch
    {
        "LOW" => ExceptionSeverity.Low,
        "MEDIUM" => ExceptionSeverity.Medium,
        "HIGH" => ExceptionSeverity.High,
        "CRITICAL" => ExceptionSeverity.Critical,
        _ => throw new NotSupportedException($"Naməlum istisna ciddiliyi DB-dən gəldi: {s}"),
    };

    private static ExceptionStatus ParseStatus(string s) => s switch
    {
        "OPEN" => ExceptionStatus.Open,
        "REVIEWED" => ExceptionStatus.Reviewed,
        "DISMISSED" => ExceptionStatus.Dismissed,
        _ => throw new NotSupportedException($"Naməlum istisna statusu DB-dən gəldi: {s}"),
    };
}
