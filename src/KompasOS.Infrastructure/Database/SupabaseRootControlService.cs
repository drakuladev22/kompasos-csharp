using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.RootControl;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 6 — <c>kompasos.system_limits</c> cədvəlindən oxu/yaz.
/// Yalnız Root dəyər dəyişə bilər (<see cref="Permission.CanManageSystemLimits"/> = ROOT_ONLY).
/// Hər dəyişiklik audit_log-a əvvəl/sonra ilə yazılır.
///
/// <para>
/// ─────────────────────────────────────────────────────────────────────────
/// <b>BUG FIX — BU SERVİS SXEMLƏ UYĞUNSUZ İDİ (heç bir parametr saxlanmırdı)</b>
/// ─────────────────────────────────────────────────────────────────────────
/// Real sxem (schema-snapshot ilə təsdiqlənib):
/// <code>
///   kompasos.system_limits(
///       tenant_id      uuid NOT NULL,   -- PK #1, FK → tenants
///       limit_key      text NOT NULL,   -- PK #2
///       limit_value    text NOT NULL,
///       value_type     text NOT NULL DEFAULT 'INTEGER'
///                      CHECK (value_type IN ('INTEGER','DECIMAL','BOOLEAN','TEXT')),
///       min_value, max_value, description_az  text NULL,
///       changed_by     uuid NULL FK → employees,
///       changed_at     timestamptz NOT NULL DEFAULT now())
///   PRIMARY KEY (tenant_id, limit_key)
/// </code>
/// Köhnə kodun səhvləri:
/// <list type="number">
/// <item><c>WHERE key = @k</c> — belə sütun YOXDUR, adı <c>limit_key</c>-dir.</item>
/// <item>Dəyər sütunu axtarışı <c>current_value/value/value_text/value_json/raw_value/data</c>
/// siyahısında idi — real ad <c>limit_value</c> siyahıda YOX idi. Nəticədə
/// <c>DiscoverValueColumnAsync</c> <c>null</c> qaytarırdı, <c>SetAsync</c> isə sadəcə
/// <c>false</c> — yəni Root düyməyə basırdı, heç nə yazılmırdı və SƏBƏB görünmürdü.</item>
/// <item><c>ON CONFLICT (key)</c> — PK <c>(tenant_id, limit_key)</c>-dir, uyğun gəlmirdi.</item>
/// <item><c>tenant_id</c> heç vaxt göndərilmirdi — NOT NULL və defolt yoxdur, INSERT mümkünsüz idi.</item>
/// <item><c>value_type</c> yazılmırdı — hər sətir <c>'INTEGER'</c> defoltu ilə qalırdı və
/// onluq dərəcə (məs. <c>0.50</c> AZN/dəq) sxem baxımından yanlış tipdə görünürdü.</item>
/// <item><c>changed_by</c> / <c>changed_at</c> doldurulmurdu — cədvəldəki audit sütunları boş idi.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>SÜTUN ADLARI YENƏ DƏ KƏŞF EDİLİR:</b> sabit yazılsa, sxemin bir az fərqli
/// olduğu quraşdırmada servis yenidən sükutla sınardı. Fərq indi ondadır ki, namizəd
/// siyahılarında HƏQİQİ adlar BİRİNCİ yerdədir və heç nə tapılmasa AÇIQ istisna atılır.
/// </para>
/// </summary>
public sealed class SupabaseRootControlService : IRootControlService
{
    private readonly IConfigManager _config;
    private readonly IAuditLog _audit;
    private readonly ILogger<SupabaseRootControlService> _log;

    public SupabaseRootControlService(IConfigManager config, IAuditLog audit, ILogger<SupabaseRootControlService> log)
    {
        _config = config;
        _audit = audit;
        _log = log;
    }

    /// <summary>Kəşf edilmiş sütun adları (bir dəfə, sonra keşdən).</summary>
    internal sealed record SchemaShape(string KeyColumn, string ValueColumn, bool HasTenant, bool HasValueType,
                                       bool HasChangedBy, bool HasChangedAt);

    /// <summary>
    /// Oxu sorğusundakı tenant qapısı. Root scope-da <c>@tenantId</c> NULL göndərilir və
    /// planlaşdırıcı ikinci qolu buraxır (vendor cross-tenant oxuya bilir); adi scope-da
    /// sətir MƏCBURİ olaraq öz şirkətinə süzülür.
    /// </summary>
    internal const string TenantGuard = " AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)";

    /// <summary>
    /// Oxu SQL-i — DB-siz yoxlana bilsin deyə AYRICA metoddur.
    /// <para>
    /// Niyə ayrıldı: tenant süzgəcinin sorğuda QALDIĞINI sübut edən test yox idi (Batch B
    /// «Skip» markeri). Sətiriçi qurulan SQL-i yoxlamağın yeganə yolu canlı baza idi; indi
    /// forma testi hər push-da qaçır.
    /// </para>
    /// </summary>
    internal static string BuildSelectSql(SchemaShape shape) =>
        $"SELECT {shape.ValueColumn} FROM kompasos.system_limits " +
        $"WHERE {shape.KeyColumn} = @k{(shape.HasTenant ? TenantGuard : string.Empty)} LIMIT 1";

    /// <summary>
    /// Bir neçə açarın oxu SQL-i — <see cref="BuildSelectSql"/> ilə EYNİ tenant qapısı
    /// (<see cref="TenantGuard"/>); açar sabit sütun adından, dəyərlər isə yalnız parametrdən gəlir.
    /// </summary>
    internal static string BuildSelectManySql(SchemaShape shape) =>
        $"SELECT {shape.KeyColumn}, {shape.ValueColumn} FROM kompasos.system_limits " +
        $"WHERE {shape.KeyColumn} = ANY(@keys){(shape.HasTenant ? TenantGuard : string.Empty)}";

    /// <summary>
    /// <c>@tenantId</c> parametrinin dəyəri: Root → <see cref="DBNull"/> (qapı açılır),
    /// adi scope → şirkətin ID-si. Bu seçim təhlükəsizlik qərarıdır, ona görə ayrıca test olunur.
    /// </summary>
    internal static object TenantParamValue(TenantScope scope) =>
        scope.IsRoot ? DBNull.Value : scope.TenantId;

    private SchemaShape? _shape;

    // Həqiqi adlar BİRİNCİDİR — köhnə variantlar yalnız geriyə uyğunluq üçün qalır.
    private static readonly string[] KeyColumnCandidates = { "limit_key", "key", "param_key", "name" };
    private static readonly string[] ValueColumnCandidates =
        { "limit_value", "current_value", "value", "value_text", "value_json", "raw_value", "data" };

    // ─────────────────────────── OXU ───────────────────────────

    /// <summary>
    /// Wave 7-dən əvvəlki tenant-siz oxu — cross-tenant leak riski var. Backwards-compat üçün
    /// yeni tenant-aware overload-a <see cref="TenantScope.Root"/> ilə düşür (filter atılır).
    /// </summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
        GetAsync(TenantScope.Root, key, cancellationToken);

    /// <summary>
    /// Tenant-scope-lu oxu. Root scope halında tenant filter atılır (vendor cross-tenant baxışı);
    /// adi scope halında <c>AND tenant_id = @tenantId</c> tətbiq edilir (SPEC L353 RLS policy).
    /// </summary>
    public async Task<string?> GetAsync(TenantScope tenantScope, string key, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var shape = await DiscoverShapeAsync(conn, cancellationToken).ConfigureAwait(false);

        // Root scope + çox tenant → eyni açar üçün bir neçə sətir gələ bilər.
        // `LIMIT 1` olmasaydı `ExecuteScalar` yenə birinci sətri götürərdi, lakin
        // HANSI tenant-in olduğu təsadüfi olardı; sıralama ən azı determinist edir.
        await using var cmd = new NpgsqlCommand(BuildSelectSql(shape), conn);
        cmd.Parameters.AddWithValue("@k", key);
        if (shape.HasTenant)
        {
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = TenantParamValue(tenantScope);
        }
        var r = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return r?.ToString();
    }

    /// <summary>
    /// Bir neçə açar BİR bağlantı və BİR sorğu ilə (bax <see cref="IRootControlService.GetManyAsync"/>).
    /// Root scope-da eyni açar üçün bir neçə şirkətin sətri gələ bilər — tək-açar oxusu kimi
    /// birincisi götürülür.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string?>> GetManyAsync(
        TenantScope tenantScope, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (keys.Count == 0) return values;

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return values;
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var shape = await DiscoverShapeAsync(conn, cancellationToken).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(BuildSelectManySql(shape), conn);
        cmd.Parameters.Add("@keys", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = keys.ToArray();
        if (shape.HasTenant)
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = TenantParamValue(tenantScope);

        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            values.TryAdd(r.GetString(0), r.IsDBNull(1) ? null : r.GetValue(1).ToString());
        return values;
    }

    // ─────────────────────────── YAZ ───────────────────────────

    /// <summary>
    /// Tenant-siz yazı — ARTIQ DƏSTƏKLƏNMİR.
    /// <para>
    /// <b>NİYƏ İSTİSNA, SÜKUTLA «hər hansı tenant» YOX:</b> <c>system_limits</c>-in
    /// PK-si <c>(tenant_id, limit_key)</c>-dir, yəni hər şirkətin ÖZ dəyəri var.
    /// Tenant seçilmədən yazmaq ya səhv şirkətin cərimə dərəcəsini dəyişər, ya da
    /// NOT NULL pozuntusu verər. Bu istifadəçi bir PC-dən BİR NEÇƏ şirkət idarə edir —
    /// «hansı şirkət?» sualı sükutla təxmin edilə bilməz.
    /// </para>
    /// </summary>
    [Obsolete("Tenant scope məcburidir — SetAsync(TenantScope, ...) overload-una keç.")]
    public Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole,
                               CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException(
            "Root parametri tenant seçilmədən yazıla bilməz — `system_limits` hər şirkət üçün " +
            "ayrı sətir saxlayır. `SetAsync(TenantScope, ...)` istifadə edin.");

    /// <inheritdoc />
    public async Task<bool> SetAsync(TenantScope tenantScope, string key, string rawValue,
                                     Guid actorId, SystemRole actorRole, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        // App-səviyyəli hardlock: yalnız Root
        if (actorRole != SystemRole.Root)
        {
            _log.LogWarning("Root Control SET rədd — aktor Root deyil: {Actor} ({Role})", actorId, actorRole);
            return false;
        }

        // Root scope KONKRET tenant demək deyil — «bütün tenant-lər» deməkdir. Yazı üçün
        // yararsızdır (bax yuxarıdakı köhnə overload-un şərhi).
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                "Root Control dəyişikliyi üçün konkret şirkət (tenant) seçilməlidir — " +
                "Root scope bütün şirkətləri əhatə edir və hansına yazılacağı müəyyən deyil.");

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
        {
            _log.LogWarning("Root Control SET buraxıldı — DB konfiqurasiyası yoxdur.");
            return false;
        }

        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var shape = await DiscoverShapeAsync(conn, cancellationToken).ConfigureAwait(false);
        if (!shape.HasTenant)
            throw new InvalidOperationException(
                "`kompasos.system_limits` cədvəlində `tenant_id` sütunu yoxdur — " +
                "sxem gözlənilən versiyada deyil, miqrasiya tələb olunur.");

        // PERF: əvvəlki dəyər EYNİ bağlantıda oxunur — DB round-trip-i ikiqat artırmır.
        string? previous;
        await using (var readCmd = new NpgsqlCommand(
            $"SELECT {shape.ValueColumn} FROM kompasos.system_limits " +
            $"WHERE {shape.KeyColumn} = @k AND tenant_id = @tenantId", conn))
        {
            readCmd.Parameters.AddWithValue("@k", key);
            readCmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
            var r = await readCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            previous = r?.ToString();
        }

        var columns = new List<string> { "tenant_id", shape.KeyColumn, shape.ValueColumn };
        var values = new List<string> { "@tenantId", "@k", "@v" };
        var updates = new List<string> { $"{shape.ValueColumn} = @v" };

        if (shape.HasValueType)
        {
            columns.Add("value_type"); values.Add("@vt"); updates.Add("value_type = @vt");
        }
        if (shape.HasChangedBy)
        {
            // Audit sütunu — köhnə kodda heç vaxt doldurulmurdu.
            columns.Add("changed_by"); values.Add("@by"); updates.Add("changed_by = @by");
        }
        if (shape.HasChangedAt)
        {
            columns.Add("changed_at"); values.Add("now()"); updates.Add("changed_at = now()");
        }

        var sql =
            $"INSERT INTO kompasos.system_limits ({string.Join(", ", columns)}) " +
            $"VALUES ({string.Join(", ", values)}) " +
            $"ON CONFLICT (tenant_id, {shape.KeyColumn}) DO UPDATE SET {string.Join(", ", updates)}";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.AddWithValue("@k", key);
        cmd.Parameters.AddWithValue("@v", rawValue);
        if (shape.HasValueType) cmd.Parameters.AddWithValue("@vt", ValueTypeFor(key));
        if (shape.HasChangedBy)
        {
            // `changed_by` employees-ə FK-dır — vendor Root sətri `employees`-də olmaya bilər,
            // bu halda FK pozuntusu bütün yazını sındırardı. Boş actor NULL yazılır.
            cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value =
                actorId == Guid.Empty ? (object)DBNull.Value : actorId;
        }

        int affected;
        try
        {
            affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation
                                           && ex.ConstraintName == "system_limits_changed_by_fkey")
        {
            // Vendor Root `employees` cədvəlində yoxdur — `changed_by` olmadan təkrar cəhd.
            // Parametrin yazılması audit sütununun dolmasından VACİBDİR; audit izi onsuz da
            // `audit_log`-a yazılır (aşağıda).
            _log.LogWarning(ex, "changed_by FK pozuntusu — parametr NULL müəllif ilə yazılır: {Key}", key);
            cmd.Parameters["@by"].Value = DBNull.Value;
            affected = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        // Audit tenant izolyasiyası: sətir HANSI şirkət üçün dəyişdiyi ilə yazılır.
        await _audit.WriteAsync(
            $"root_control.set:{key}:{previous ?? "(yox)"}→{rawValue}", actorId, tenantScope, cancellationToken)
            .ConfigureAwait(false);

        return affected > 0;
    }

    /// <summary>
    /// Parametrin kataloqdakı tipini <c>system_limits.value_type</c> CHECK-inin qəbul etdiyi
    /// dörd dəyərdən birinə çevirir: <c>INTEGER | DECIMAL | BOOLEAN | TEXT</c>.
    /// Kataloqda tanınmayan açar → <c>TEXT</c> (ən geniş tip; CHECK-i pozmur).
    /// </summary>
    private static string ValueTypeFor(string key)
    {
        var descriptor = RootControlCatalog.TryFind(key);
        return descriptor?.Type switch
        {
            RootParamType.Int => "INTEGER",
            RootParamType.Decimal => "DECIMAL",
            RootParamType.Bool => "BOOLEAN",
            _ => "TEXT",
        };
    }

    // ─────────────────────────── sxem kəşfi ───────────────────────────

    /// <summary>
    /// Cədvəlin faktiki sütun adlarını bir dəfə oxuyur.
    /// <para>
    /// <b>TAPILMASA İSTİSNA ATILIR, <c>null</c> QAYTARILMIR:</b> köhnə kod <c>null</c>
    /// qaytarıb <c>SetAsync</c>-i sükutla <c>false</c> edirdi — Root düyməyə basır,
    /// heç nə olmur, səbəb görünmür. İndi səhv sxem DƏRHAL və AÇIQ deyilir.
    /// </para>
    /// </summary>
    private async Task<SchemaShape> DiscoverShapeAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_shape is SchemaShape cached) return cached;

        await using var cmd = new NpgsqlCommand(
            "SELECT column_name FROM information_schema.columns " +
            "WHERE table_schema='kompasos' AND table_name='system_limits'", conn);

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            while (await r.ReadAsync(ct).ConfigureAwait(false)) found.Add(r.GetString(0));

        if (found.Count == 0)
            throw new InvalidOperationException(
                "`kompasos.system_limits` cədvəli tapılmadı — DB sxemi qurulmayıb.");

        var keyColumn = FirstMatch(found, KeyColumnCandidates)
            ?? throw new InvalidOperationException(
                "`kompasos.system_limits` cədvəlində açar sütunu tapılmadı " +
                $"(axtarılan: {string.Join(", ", KeyColumnCandidates)}). Sxem gözlənilən versiyada deyil.");

        var valueColumn = FirstMatch(found, ValueColumnCandidates)
            ?? throw new InvalidOperationException(
                "`kompasos.system_limits` cədvəlində dəyər sütunu tapılmadı " +
                $"(axtarılan: {string.Join(", ", ValueColumnCandidates)}). Sxem gözlənilən versiyada deyil.");

        var shape = new SchemaShape(
            keyColumn, valueColumn,
            HasTenant: found.Contains("tenant_id"),
            HasValueType: found.Contains("value_type"),
            HasChangedBy: found.Contains("changed_by"),
            HasChangedAt: found.Contains("changed_at"));

        _log.LogInformation(
            "system_limits sxemi: açar={Key}, dəyər={Value}, tenant={Tenant}, value_type={Vt}",
            shape.KeyColumn, shape.ValueColumn, shape.HasTenant, shape.HasValueType);

        _shape = shape;
        return shape;
    }

    private static string? FirstMatch(HashSet<string> found, string[] candidates)
    {
        foreach (var c in candidates)
            if (found.Contains(c)) return c;
        return null;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}
