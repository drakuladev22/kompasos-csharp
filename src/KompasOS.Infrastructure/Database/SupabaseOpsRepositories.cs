using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.Domain.Campaigns;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.Digests;
using KompasOS.Core.Domain.Overtime;
using KompasOS.Core.Domain.PosThresholds;
using KompasOS.Core.Domain.SalesReview;
using KompasOS.Core.Domain.SyncConflicts;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

// Bu fayl POS/Ops/Analytics cluster üçün Npgsql-əsaslı real Supabase*Repository impl-lərini
// saxlayır. Hər sinif:
//   • 100% parametrized SQL (@name) — CLAUDE.md §4 SQL qaydası.
//   • Cədvəl mövcudluğunu information_schema ilə YOXLAYIR; yoxdursa açıq NotSupportedException
//     (CLAUDE.md §7: bu port DDL yaratmır, Python quraşdırıcısı idarə edir).
//   • `created_at` client dəyəri GÖNDƏRMİR — `enforce_server_created_at` BEFORE INSERT
//     trigger-i onu server saatı ilə əvəzləyir (TIME-1, CLAUDE.md §4).
//   • DSN yoxdursa (bootstrap fazası) yumşaq deqradasiya: oxu boş, yazı InvalidOperationException.
//
// Ortaq lazy DataSource qapısı — hər sinifdə təkrar olunur (SupabaseFineRepository ilə eyni
// naxış; DsnConverter Infrastructure/Database/SupabasePermissionService.cs-də təyin olunub).

// ─────────────────────────── CATALOG ─────────────────────────── //

/// <summary>
/// Üç kataloq (İş Rejimləri / Cərimə Növləri / İcazə Növləri) — hər biri AYRI canlı cədvəldə.
///
/// <para>
/// <b>FAZA 6 / T-01 — MÖVCUD OLMAYAN CƏDVƏL DÜZƏLDİLDİ.</b> Bu sinif əvvəl üç kataloqu
/// <c>kompasos.catalog_items</c>-dən <c>kind</c> sütunu ilə ayıraraq oxuyurdu. Canlı sxemdə
/// (schema-snapshot.json, 152 cədvəl) belə cədvəl YOXDUR — üç ayrı cədvəl var və
/// <c>EnsureTableAsync</c> <see cref="NotSupportedException"/> atdığı üçün
/// <b>kataloq ekranı bütövlükdə açılmırdı</b>: istifadəçi cərimə növünün qiymətini nə görə,
/// nə dəyişə bilirdi. Xəritələmə:
/// </para>
/// <list type="table">
///   <item><term>WORK_MODE</term><description><c>kompasos.work_modes</c>
///     (<c>id, tenant_id, name, start_time, end_time, is_overnight, is_active, created_by, created_at, updated_at</c>)</description></item>
///   <item><term>FINE_TYPE</term><description><c>kompasos.fine_types</c>
///     (<c>id, tenant_id, name_az, standard_amount, is_active, created_by, created_at</c>)</description></item>
///   <item><term>LEAVE_TYPE</term><description><c>kompasos.leave_types</c>
///     (<c>id, tenant_id, name_az, default_duration_minutes, is_active, created_by, created_at, break_kind</c>)</description></item>
/// </list>
///
/// <para>
/// <b><c>ScheduleLabel</c> necə xəritələnir.</b> Domendəki <see cref="WorkMode.ScheduleLabel"/>
/// sərbəst mətndir («10:00–19:00»), canlı cədvəldə isə iki ayrı <c>time</c> sütunu var və
/// hər ikisi NOT NULL-dur. Oxuda etiket <c>to_char</c> ilə qurulur; yazıda
/// <see cref="ParseScheduleLabel"/> onu geri parçalayır və gecə növbəsini
/// (<c>end &lt;= start</c>) <c>is_overnight</c> sütununa çevirir. Parçalanmayan etiket
/// SÜKUTLA 00:00–00:00-a düşmür — açıq <see cref="ArgumentException"/> atılır, çünki
/// belə bir sətir bütün növbə hesablamalarını yanlış edərdi.
/// </para>
///
/// <para><b>Wave 10 Batch B DEEP:</b> hər DML-də <c>OpenScopedAsync</c> ilə GUC-lar qurulur
/// (Root aktoru cross-tenant görür). SELECT-də tenant filter — Root scope üçün NULL sentinel;
/// Save-də <see cref="TenantScopedRepositoryBase.AssertTenantMatch"/> aktorun scope-u ilə
/// aqreqatın <c>TenantId</c>-sini tutuşdurur (SEC-008 fail-closed).</para>
/// </summary>
public sealed class SupabaseCatalogRepository : TenantScopedRepositoryBase, ICatalogRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseCatalogRepository> _log;

    // Keş CƏDVƏL BAŞINA — üç ayrı cədvəl var, tək bayraq biri yoxdursa digərini gizlədərdi.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _checkedTables = new(StringComparer.Ordinal);

    /// <summary>
    /// İş rejimi etiketində istifadə olunan ayırıcı (en tire). Oxu SQL-i də bunu qurur —
    /// yazı yolu isə tire/em-tire variantlarını da qəbul edir.
    /// </summary>
    public const string ScheduleSeparator = "–";

    public SupabaseCatalogRepository(IConfigManager config, ILogger<SupabaseCatalogRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, string tableName, CancellationToken ct)
    {
        if (_checkedTables.ContainsKey(tableName)) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name = @tn)", conn);
        cmd.Parameters.Add("@tn", NpgsqlDbType.Text).Value = tableName;
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (!exists)
            throw new NotSupportedException(
                $"kompasos.{tableName} cədvəli mövcud deyil — DDL Python quraşdırıcısı ilə tətbiq edilməlidir.");
        _checkedTables[tableName] = true;
    }

    private static object TenantParam(TenantScope scope) =>
        scope.IsRoot ? DBNull.Value : scope.TenantId;

    // ─────────── WORK MODE ─────────── //

    /// <summary>
    /// İş rejimi oxusu. <c>ScheduleLabel</c> iki <c>time</c> sütunundan qurulur —
    /// canlı sxemdə hazır etiket sütunu yoxdur.
    /// </summary>
    public const string SelectWorkModeColumns = @"
        SELECT id, tenant_id, name,
               to_char(start_time, 'HH24:MI') || '–' || to_char(end_time, 'HH24:MI') AS schedule_label,
               is_active
          FROM kompasos.work_modes";

    /// <summary>
    /// İş rejimi upsert-i. <c>start_time</c>/<c>end_time</c> NOT NULL-dur, ona görə etiket
    /// hər yazıda parçalanır. <c>is_overnight</c> etiketdən hesablanır (bitiş ≤ başlanğıc).
    /// </summary>
    public const string UpsertWorkModeSql = @"
        INSERT INTO kompasos.work_modes
            (id, tenant_id, name, start_time, end_time, is_overnight, is_active)
        VALUES (@id, @tenant, @name, @start, @end, @overnight, @active)
        ON CONFLICT (id) DO UPDATE SET
            name         = EXCLUDED.name,
            start_time   = EXCLUDED.start_time,
            end_time     = EXCLUDED.end_time,
            is_overnight = EXCLUDED.is_overnight,
            is_active    = EXCLUDED.is_active,
            updated_at   = now()";

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<WorkMode?> GetWorkModeAsync(Guid id, CancellationToken ct = default) =>
        GetWorkModeAsync(TenantScope.Root, id, ct);

    public async Task<WorkMode?> GetWorkModeAsync(TenantScope tenantScope, Guid id, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "work_modes", ct).ConfigureAwait(false);
        // Root scope üçün tenant filtri atılır — sentinel NULL. Non-root üçün cross-tenant leakage bloklanır.
        await using var cmd = new NpgsqlCommand(
            SelectWorkModeColumns + " WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = TenantParam(tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new WorkMode(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetBoolean(4));
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListWorkModesAsync(scope, includeInactive, ct);
    }

    public async Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<WorkMode>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "work_modes", ct).ConfigureAwait(false);
        // `is_active` sabit literalla — parametr olsa index istifadə edilmir.
        var activeFilter = includeInactive ? "" : " AND is_active = TRUE";
        await using var cmd = new NpgsqlCommand(
            SelectWorkModeColumns +
            " WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)" + activeFilter +
            " ORDER BY name", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = TenantParam(tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new WorkMode(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetBoolean(4)));
        return list;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveWorkModeAsync(WorkMode entry, CancellationToken ct = default) =>
        SaveWorkModeAsync(
            TenantScope.FromTenantId(entry.TenantId),
            entry, ct);

    public async Task SaveWorkModeAsync(TenantScope tenantScope, WorkMode entry, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, entry.TenantId, "catalog.work_mode.save");

        var (start, end) = ParseScheduleLabel(entry.ScheduleLabel);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — kataloq yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "work_modes", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpsertWorkModeSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = entry.Id;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = entry.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = entry.Name;
        cmd.Parameters.Add("@start", NpgsqlDbType.Time).Value = start;
        cmd.Parameters.Add("@end", NpgsqlDbType.Time).Value = end;
        cmd.Parameters.Add("@overnight", NpgsqlDbType.Boolean).Value = end <= start;
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = entry.IsActive;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// «10:00–19:00» etiketini iki saata parçalayır. Ayırıcı kimi en tire, em tire və adi
    /// defis qəbul edilir (istifadəçi əl ilə yazır). Naməlum format UCADAN rədd edilir —
    /// sükutla 00:00 qoymaq bütün növbə/gecikmə hesablamalarını yanlış edərdi.
    /// </summary>
    public static (TimeSpan Start, TimeSpan End) ParseScheduleLabel(string? label)
    {
        var text = (label ?? string.Empty).Trim();
        var parts = text.Split(new[] { '–', '—', '-' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2
            && TimeSpan.TryParseExact(parts[0].Trim(), @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var start)
            && TimeSpan.TryParseExact(parts[1].Trim(), @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture, out var end))
            return (start, end);

        throw new ArgumentException(
            $"İş rejimi cədvəli «SS:DD{ScheduleSeparator}SS:DD» formatında olmalıdır (məs. 10:00{ScheduleSeparator}19:00). Alınan: «{label}».",
            nameof(label));
    }

    // ─────────── FINE TYPE ─────────── //

    /// <summary>Cərimə növü oxusu — canlı <c>fine_types</c> sütunları.</summary>
    public const string SelectFineTypeColumns = @"
        SELECT id, tenant_id, name_az, standard_amount, is_active
          FROM kompasos.fine_types";

    /// <summary><c>created_at</c> DB defoltundadır (server saatı) — klient göndərmir.</summary>
    public const string UpsertFineTypeSql = @"
        INSERT INTO kompasos.fine_types
            (id, tenant_id, name_az, standard_amount, is_active)
        VALUES (@id, @tenant, @name, @amount, @active)
        ON CONFLICT (id) DO UPDATE SET
            name_az         = EXCLUDED.name_az,
            standard_amount = EXCLUDED.standard_amount,
            is_active       = EXCLUDED.is_active";

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<FineTypeCatalogItem?> GetFineTypeAsync(Guid id, CancellationToken ct = default) =>
        GetFineTypeAsync(TenantScope.Root, id, ct);

    public async Task<FineTypeCatalogItem?> GetFineTypeAsync(TenantScope tenantScope, Guid id, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "fine_types", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectFineTypeColumns + " WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = TenantParam(tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new FineTypeCatalogItem(r.GetGuid(0), r.GetGuid(1), r.GetString(2), new Money(r.GetDecimal(3)), r.GetBoolean(4));
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListFineTypesAsync(scope, includeInactive, ct);
    }

    public async Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<FineTypeCatalogItem>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "fine_types", ct).ConfigureAwait(false);
        var activeFilter = includeInactive ? "" : " AND is_active = TRUE";
        await using var cmd = new NpgsqlCommand(
            SelectFineTypeColumns +
            " WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)" + activeFilter +
            " ORDER BY name_az", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = TenantParam(tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new FineTypeCatalogItem(r.GetGuid(0), r.GetGuid(1), r.GetString(2), new Money(r.GetDecimal(3)), r.GetBoolean(4)));
        return list;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveFineTypeAsync(FineTypeCatalogItem entry, CancellationToken ct = default) =>
        SaveFineTypeAsync(
            TenantScope.FromTenantId(entry.TenantId),
            entry, ct);

    public async Task SaveFineTypeAsync(TenantScope tenantScope, FineTypeCatalogItem entry, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, entry.TenantId, "catalog.fine_type.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — kataloq yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "fine_types", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpsertFineTypeSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = entry.Id;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = entry.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = entry.Name;
        cmd.Parameters.Add("@amount", NpgsqlDbType.Numeric).Value = entry.StandardAmount.Amount;
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = entry.IsActive;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // ─────────── LEAVE TYPE ─────────── //

    /// <summary>İcazə növü oxusu — canlı <c>leave_types</c> sütunları.</summary>
    public const string SelectLeaveTypeColumns = @"
        SELECT id, tenant_id, name_az, default_duration_minutes, is_active
          FROM kompasos.leave_types";

    /// <summary>
    /// <c>break_kind</c> QƏSDƏN yazılmır: onun üzərində qismən UNIQUE indeks var
    /// (<c>ux_leave_types_break_kind</c>, tenant başına bir LUNCH + bir TEA) və domen
    /// modelində qarşılığı yoxdur — göndərsəydik mövcud təyinatı poza bilərdik.
    /// </summary>
    public const string UpsertLeaveTypeSql = @"
        INSERT INTO kompasos.leave_types
            (id, tenant_id, name_az, default_duration_minutes, is_active)
        VALUES (@id, @tenant, @name, @minutes, @active)
        ON CONFLICT (id) DO UPDATE SET
            name_az                  = EXCLUDED.name_az,
            default_duration_minutes = EXCLUDED.default_duration_minutes,
            is_active                = EXCLUDED.is_active";

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(Guid id, CancellationToken ct = default) =>
        GetLeaveTypeAsync(TenantScope.Root, id, ct);

    public async Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(TenantScope tenantScope, Guid id, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "leave_types", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectLeaveTypeColumns + " WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = TenantParam(tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new LeaveTypeCatalogItem(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4));
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListLeaveTypesAsync(scope, includeInactive, ct);
    }

    public async Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<LeaveTypeCatalogItem>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "leave_types", ct).ConfigureAwait(false);
        var activeFilter = includeInactive ? "" : " AND is_active = TRUE";
        await using var cmd = new NpgsqlCommand(
            SelectLeaveTypeColumns +
            " WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)" + activeFilter +
            " ORDER BY name_az", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = TenantParam(tenantScope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new LeaveTypeCatalogItem(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt32(3), r.GetBoolean(4)));
        return list;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveLeaveTypeAsync(LeaveTypeCatalogItem entry, CancellationToken ct = default) =>
        SaveLeaveTypeAsync(
            TenantScope.FromTenantId(entry.TenantId),
            entry, ct);

    public async Task SaveLeaveTypeAsync(TenantScope tenantScope, LeaveTypeCatalogItem entry, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, entry.TenantId, "catalog.leave_type.save");

        // DB CHECK-i (`default_duration_minutes > 0`) domendəki `>= 0` qaydasından
        // SƏRTDİR. Xam `23514` yerinə oxunaqlı mesaj verilir — istifadəçi 0 dəqiqəlik
        // icazə növü yaratmağa çalışdığını anlasın.
        if (entry.DefaultDurationMinutes <= 0)
            throw new ArgumentException(
                "İcazə növünün defolt müddəti 0-dan böyük olmalıdır (kompasos.leave_types CHECK qaydası).",
                nameof(entry));

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — kataloq yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, "leave_types", ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpsertLeaveTypeSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = entry.Id;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = entry.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = entry.Name;
        cmd.Parameters.Add("@minutes", NpgsqlDbType.Integer).Value = entry.DefaultDurationMinutes;
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = entry.IsActive;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

// ─────────────────────────── CAMPAIGN PERIOD ─────────────────────────── //

public sealed class SupabaseCampaignPeriodRepository : TenantScopedRepositoryBase, ICampaignPeriodRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseCampaignPeriodRepository> _log;
    private bool? _tableExists;

    public SupabaseCampaignPeriodRepository(IConfigManager config, ILogger<SupabaseCampaignPeriodRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='campaign_periods')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.campaign_periods cədvəli mövcud deyil.");
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<CampaignPeriod?> GetAsync(Guid id, CancellationToken ct = default) =>
        GetAsync(TenantScope.Root, id, ct);

    public async Task<CampaignPeriod?> GetAsync(TenantScope tenantScope, Guid id, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, name, start_date, end_date, created_by, created_at, is_active
              FROM kompasos.campaign_periods
              WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<CampaignPeriod>> ListAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListAsync(scope, includeInactive, ct);
    }

    public async Task<IReadOnlyList<CampaignPeriod>> ListAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<CampaignPeriod>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        var filter = includeInactive ? "" : " AND is_active = TRUE";
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, name, start_date, end_date, created_by, created_at, is_active
              FROM kompasos.campaign_periods
              WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)" + filter +
            " ORDER BY start_date DESC", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveAsync(CampaignPeriod period, CancellationToken ct = default) =>
        SaveAsync(
            TenantScope.FromTenantId(period.TenantId),
            period, ct);

    public async Task SaveAsync(TenantScope tenantScope, CampaignPeriod period, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, period.TenantId, "campaign_period.save");
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — kampaniya yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // `created_at` sütunu INSERT-də göndərilmir — TIME-1 trigger-i onu doldurur.
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.campaign_periods
                (id, tenant_id, name, start_date, end_date, created_by, is_active)
              VALUES (@id, @tenant, @name, @start, @end, @createdBy, @active)
              ON CONFLICT (id) DO UPDATE SET
                is_active = EXCLUDED.is_active", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = period.Id;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = period.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = period.Name;
        cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = period.StartDate;
        cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = period.EndDate;
        cmd.Parameters.Add("@createdBy", NpgsqlDbType.Uuid).Value = period.CreatedBy;
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = period.IsActive;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static CampaignPeriod Read(NpgsqlDataReader r) =>
        new(id: r.GetGuid(0), tenantId: r.GetGuid(1), name: r.GetString(2),
            startDate: r.GetFieldValue<DateOnly>(3), endDate: r.GetFieldValue<DateOnly>(4),
            createdBy: r.GetGuid(5), createdAt: r.GetFieldValue<DateTimeOffset>(6),
            isActive: r.GetBoolean(7));
}

// ─────────────────────────── POS THRESHOLD ─────────────────────────── //

public sealed class SupabasePosThresholdRepository : TenantScopedRepositoryBase, IPosThresholdRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePosThresholdRepository> _log;
    private bool? _tableExists;

    public SupabasePosThresholdRepository(IConfigManager config, ILogger<SupabasePosThresholdRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='pos_permission_thresholds')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.pos_permission_thresholds cədvəli mövcud deyil.");
    }

    // Köhnə imza (Wave 8 B3-dən əvvəl) — Root scope halında bütün tenant-lərə açıqdır.
    // Yeni çağırıçılar TenantScope overload-una köçürülür (compile warning [Obsolete] rehber olur).
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<PosPermissionThreshold?> GetForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return GetForEmployeeAsync(scope, employeeId, ct);
    }

    public async Task<PosPermissionThreshold?> GetForEmployeeAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, employee_id, max_discount_pct, can_void, can_refund,
                     note, updated_by, created_at, updated_at, is_active,
                     deactivated_at, deactivated_by
              FROM kompasos.pos_permission_thresholds
              WHERE employee_id = @emp AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return ReadThreshold(r);
    }

    /// <summary>
    /// Bir neçə işçinin həddi BİR sorğu ilə — tək-işçi oxusu ilə EYNİ sütunlar və EYNİ tenant
    /// qapısı (bax <see cref="IPosThresholdRepository.GetForEmployeesAsync"/>).
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, PosPermissionThreshold>> GetForEmployeesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid> employeeIds, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var result = new Dictionary<Guid, PosPermissionThreshold>();
        if (employeeIds.Count == 0) return result;
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return result;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, employee_id, max_discount_pct, can_void, can_refund,
                     note, updated_by, created_at, updated_at, is_active,
                     deactivated_at, deactivated_by
              FROM kompasos.pos_permission_thresholds
              WHERE employee_id = ANY(@emps) AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@emps", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = employeeIds.ToArray();
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var threshold = ReadThreshold(r);
            result.TryAdd(threshold.EmployeeId, threshold);
        }
        return result;
    }

    private static PosPermissionThreshold ReadThreshold(NpgsqlDataReader r) =>
        new(
            thresholdId: r.GetGuid(0), tenantId: r.GetGuid(1), employeeId: r.GetGuid(2),
            maxDiscountPct: r.GetDecimal(3), canVoid: r.GetBoolean(4), canRefund: r.GetBoolean(5),
            note: r.IsDBNull(6) ? null : r.GetString(6),
            updatedBy: r.IsDBNull(7) ? (Guid?)null : r.GetGuid(7),
            createdAt: r.GetFieldValue<DateTimeOffset>(8),
            updatedAt: r.GetFieldValue<DateTimeOffset>(9),
            isActive: r.GetBoolean(10),
            deactivatedAt: r.IsDBNull(11) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(11),
            deactivatedBy: r.IsDBNull(12) ? (Guid?)null : r.GetGuid(12));

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveAsync(PosPermissionThreshold threshold, CancellationToken ct = default) =>
        SaveAsync(
            TenantScope.FromTenantId(threshold.TenantId),
            threshold, ct);

    public async Task SaveAsync(TenantScope tenantScope, PosPermissionThreshold threshold, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, threshold.TenantId, "pos_threshold.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — POS həddi yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // `created_at` client dəyəri göndərilmir (TIME-1). `updated_at` isə domendə
        // "dəyişiklik anı"nı təmsil edir — biznes məzmununu daşıyır və üzərinə yazılır.
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.pos_permission_thresholds
                (id, tenant_id, employee_id, max_discount_pct, can_void, can_refund,
                 note, updated_by, updated_at, is_active, deactivated_at, deactivated_by)
              VALUES (@id, @tenant, @emp, @pct, @void, @refund,
                      @note, @updatedBy, @updatedAt, @active, @deactAt, @deactBy)
              ON CONFLICT (id) DO UPDATE SET
                max_discount_pct = EXCLUDED.max_discount_pct,
                can_void = EXCLUDED.can_void,
                can_refund = EXCLUDED.can_refund,
                note = EXCLUDED.note,
                updated_by = EXCLUDED.updated_by,
                updated_at = EXCLUDED.updated_at,
                is_active = EXCLUDED.is_active,
                deactivated_at = EXCLUDED.deactivated_at,
                deactivated_by = EXCLUDED.deactivated_by", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = threshold.Id;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = threshold.TenantId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = threshold.EmployeeId;
        cmd.Parameters.Add("@pct", NpgsqlDbType.Numeric).Value = threshold.MaxDiscountPct;
        cmd.Parameters.Add("@void", NpgsqlDbType.Boolean).Value = threshold.CanVoid;
        cmd.Parameters.Add("@refund", NpgsqlDbType.Boolean).Value = threshold.CanRefund;
        cmd.Parameters.Add("@note", NpgsqlDbType.Text).Value = (object?)threshold.Note ?? DBNull.Value;
        cmd.Parameters.Add("@updatedBy", NpgsqlDbType.Uuid).Value = (object?)threshold.UpdatedBy ?? DBNull.Value;
        cmd.Parameters.Add("@updatedAt", NpgsqlDbType.TimestampTz).Value = threshold.UpdatedAt;
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = threshold.IsActive;
        cmd.Parameters.Add("@deactAt", NpgsqlDbType.TimestampTz).Value = (object?)threshold.DeactivatedAt ?? DBNull.Value;
        cmd.Parameters.Add("@deactBy", NpgsqlDbType.Uuid).Value = (object?)threshold.DeactivatedBy ?? DBNull.Value;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>
/// İşçinin sistem rolu — <see cref="RoleGuard"/> STRICT hierarchy yoxlaması üçün (POS həddi,
/// manual cərimə iyerarxiyası).
///
/// <para>
/// <b>Nə sınmışdı (canlı ssenari, 2026-09-28):</b> sorğu rolu <c>kompasos.employees</c>-in
/// <c>role</c>/<c>role_code</c>/<c>system_role</c> sütunundan oxuyurdu. Bazada o sütunların
/// HEÇ BİRİ YOXDUR — rol <c>position_id → positions</c>-dadır. Kəşf boş qayıdanda sütun adı
/// «role»a düşürdü, sorğu <c>42703</c> atırdı, tutulub <c>null</c> qaytarılırdı. Nəticə:
/// cərimə iyerarxiya qapısı (F11) HƏR manual cəriməni «sizdən aşağı vəzifədə deyil» deyə rədd
/// edirdi, POS həddi isə heç kimə dəyişdirilə bilmirdi. Vahid testlər in-memory portla
/// keçdiyi üçün heç nə görünmürdü.
/// </para>
///
/// <para>
/// İndi rol login və işçi siyahısı ilə EYNİ yoldan həll olunur: rol ifadəsi
/// <see cref="PositionSchemaResolver"/>-dən, fərdi vəzifə isə prioritet + iki bayraqla
/// (<see cref="SupabasePositionRepository.ResolveRole"/>). Vəzifəsiz işçi (INNER JOIN sətir
/// qaytarmır) və tanınmayan prioritet <c>null</c> verir — çağıran fail-closed rədd edir.
/// </para>
/// </summary>
public sealed class SupabasePosThresholdRoleLookup : TenantScopedRepositoryBase, IPosThresholdRoleLookup
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePosThresholdRoleLookup> _log;

    public SupabasePosThresholdRoleLookup(IConfigManager config, ILogger<SupabasePosThresholdRoleLookup> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<SystemRole?> GetRoleAsync(Guid employeeId, CancellationToken ct = default) =>
        GetRoleAsync(TenantScope.Root, employeeId, ct);

    public async Task<SystemRole?> GetRoleAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            var roleExpr = await PositionSchemaResolver
                .GetRoleColumnExpressionAsync(session.Connection, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(BuildRoleSql(roleExpr), session.Connection);
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            var raw = r.IsDBNull(0) ? string.Empty : r.GetString(0);
            try
            {
                return SupabasePositionRepository.ResolveRole(
                    raw,
                    r.IsDBNull(1) ? (short)-1 : r.GetInt16(1),
                    !r.IsDBNull(2) && r.GetBoolean(2),
                    !r.IsDBNull(3) && r.GetBoolean(3));
            }
            catch (NotSupportedException ex)
            {
                _log.LogCritical(ex,
                    "UNKNOWN_ROLE '{Code}' employee={Emp} — rol null qaytarılır (fail-closed). " +
                    "kompasos.positions sətrində `priority` 0..4 aralığında olmalıdır.",
                    raw, employeeId);
                return null;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçinin rolu oxunmadı: {EmployeeId}", employeeId);
            return null;
        }
    }

    /// <summary>
    /// <paramref name="roleExpr"/> <see cref="PositionSchemaResolver"/>-in qapalı siyahısından gəlir
    /// (istifadəçi girişi deyil); dəyərlər parametrdir. INNER JOIN QƏSDƏNDİR: vəzifəsiz işçini
    /// prioritet 4 (Satıcı) saymaq hədəf tərəfində sükutlu «icazə» olardı.
    /// WHERE-də tenant süzgəci: eyni ID başqa şirkətin sətrinə uyğun gəlməsin.
    /// </summary>
    internal static string BuildRoleSql(string roleExpr) =>
        $@"SELECT {roleExpr}, p.priority, p.is_camera_type, p.is_store_tier
             FROM kompasos.employees e
             JOIN kompasos.positions p ON p.id = e.position_id
            WHERE e.id = @id
              AND (@tenantId::uuid IS NULL OR e.tenant_id = @tenantId)";
}

// ─────────────────────────── SALES REVIEW ─────────────────────────── //

public sealed class SupabaseSalesReviewQueueRepository : TenantScopedRepositoryBase, ISalesReviewQueueRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSalesReviewQueueRepository> _log;
    private bool? _tableExists;

    public SupabaseSalesReviewQueueRepository(IConfigManager config, ILogger<SupabaseSalesReviewQueueRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='sales_transactions')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.sales_transactions cədvəli mövcud deyil.");
    }

    /// <summary>
    /// Oxu sorğusu.
    ///
    /// <para>
    /// <b>FAZA 6 / T-06 — MÖVCUD OLMAYAN CƏDVƏL DÜZƏLDİLDİ.</b> Sorğular
    /// <c>kompasos.sales_review_queue</c>-ya gedirdi; canlı sxemdə belə cədvəl YOXDUR —
    /// satış sətirləri <c>kompasos.sales_transactions</c>-dadır (17 sütun) və «baxış növbəsi»
    /// AYRI cədvəl deyil, həmin cədvəlin BİR SÜZGƏCİDİR. Nəticə: satış uyğunlaşdırma ekranı
    /// <see cref="NotSupportedException"/> ilə heç vaxt açılmırdı.
    /// </para>
    /// <para>
    /// Sütun xəritəsi: <c>transaction_id</c>→<c>id</c>,
    /// <c>suggested_employee_id</c>→<c>employee_id</c>, <c>erp_server_id</c>→<c>server_id</c>.
    /// <c>server_name</c> və <c>suggested_employee_name</c> canlıda saxlanmır — hər ikisi
    /// LEFT JOIN ilə mənbə cədvəllərindən gətirilir (denormallaşdırılmış kopya olsaydı,
    /// server adı dəyişdikdə növbədə köhnə ad qalardı).
    /// </para>
    /// <para>
    /// <c>transaction_date</c> canlıda <c>date</c>-dir; domen <c>DateTimeOffset</c> gözlədiyi
    /// üçün SQL-də açıq şəkildə <c>::timestamptz</c> cast olunur.
    /// </para>
    /// </summary>
    public const string SelectColumns = @"
        SELECT t.id, COALESCE(s.server_name, ''), t.one_c_seller_id, t.one_c_seller_name,
               t.one_c_store_code, t.one_c_document_id, t.gross_amount,
               t.transaction_date::timestamptz,
               t.confidence, t.match_reason, t.employee_id,
               COALESCE(TRIM(e.first_name || ' ' || e.last_name), ''), t.store_id
        FROM kompasos.sales_transactions t
        LEFT JOIN kompasos.erp_servers s ON s.id = t.server_id
        LEFT JOIN kompasos.employees  e ON e.id = t.employee_id";

    /// <summary>
    /// «Baxış növbəsi» tərifi: hələ bağlanmamış VƏ sistemin əmin olmadığı sətirlər.
    /// <c>EXACT_MATCH</c> sətirləri növbəyə DÜŞMÜR — onlar operator müdaxiləsi tələb etmir və
    /// domenin <see cref="MatchConfidence"/> enum-unda qarşılığı da yoxdur.
    /// </summary>
    public const string ReviewQueuePredicate =
        "t.matched_at IS NULL AND t.confidence IN ('UNASSIGNED', 'LOW_CONFIDENCE_MATCH')";

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<SalesReviewItem?> GetAsync(Guid transactionId, CancellationToken ct = default) =>
        GetAsync(TenantScope.Root, transactionId, ct);

    public async Task<SalesReviewItem?> GetAsync(TenantScope tenantScope, Guid transactionId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE t.id = @id AND " + ReviewQueuePredicate +
            " AND (@tenantId::uuid IS NULL OR t.tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = transactionId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<SalesReviewItem>> ListQueueAsync(Guid tenantId, Guid? serverId, int limit, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListQueueAsync(scope, serverId, limit, ct);
    }

    public async Task<IReadOnlyList<SalesReviewItem>> ListQueueAsync(TenantScope tenantScope, Guid? serverId, int limit, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<SalesReviewItem>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // Yalnız açıq növbə — şərt sabit literalla (qismən indekslə uyğunlaşır).
        var serverFilter = serverId.HasValue ? " AND t.server_id = @server" : "";
        await using var cmd = new NpgsqlCommand(
            SelectColumns +
            " WHERE " + ReviewQueuePredicate +
            " AND (@tenantId::uuid IS NULL OR t.tenant_id = @tenantId)" + serverFilter +
            " ORDER BY t.transaction_date LIMIT @limit", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        if (serverId.HasValue) cmd.Parameters.Add("@server", NpgsqlDbType.Uuid).Value = serverId.Value;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = limit;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<int> QueueSizeAsync(Guid tenantId, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return QueueSizeAsync(scope, ct);
    }

    public async Task<int> QueueSizeAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return 0;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT COUNT(*)::int FROM kompasos.sales_transactions t
              WHERE " + ReviewQueuePredicate + @"
                AND (@tenantId::uuid IS NULL OR t.tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        var val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return val is int i ? i : Convert.ToInt32(val);
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task AssignAsync(Guid transactionId, Guid employeeId, Guid? storeId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default) =>
        AssignAsync(TenantScope.Root, transactionId, employeeId, storeId, matchedBy, matchedAt, ct);

    public async Task AssignAsync(TenantScope tenantScope, Guid transactionId, Guid employeeId, Guid? storeId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — bağlama yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // Cross-tenant UPDATE fail-closed: WHERE tenant filtri əlavə edilir. Root scope üçün NULL sentinel filtri atır.
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.sales_transactions
              SET employee_id = @emp, store_id = COALESCE(@store, store_id),
                  confidence = 'MANUAL_MATCH', matched_by = @by, matched_at = @at
              WHERE id = @id
                AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = matchedBy;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = matchedAt;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = transactionId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task ConfirmAsync(Guid transactionId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default) =>
        ConfirmAsync(TenantScope.Root, transactionId, matchedBy, matchedAt, ct);

    public async Task ConfirmAsync(TenantScope tenantScope, Guid transactionId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — təsdiq yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.sales_transactions
              SET confidence = 'MANUAL_MATCH', matched_by = @by, matched_at = @at
              WHERE id = @id AND employee_id IS NOT NULL
                AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = matchedBy;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = matchedAt;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = transactionId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static SalesReviewItem Read(NpgsqlDataReader r) => new(
        TransactionId: r.GetGuid(0),
        ServerName: r.GetString(1),
        OneCSellerId: r.GetString(2),
        OneCSellerName: r.IsDBNull(3) ? null : r.GetString(3),
        OneCStoreCode: r.GetString(4),
        OneCDocumentId: r.GetString(5),
        GrossAmount: new Money(r.GetDecimal(6)),
        TransactionDate: r.GetFieldValue<DateTimeOffset>(7),
        Confidence: ParseConfidence(r.GetString(8)),
        MatchReason: r.IsDBNull(9) ? null : r.GetString(9),
        SuggestedEmployeeId: r.IsDBNull(10) ? (Guid?)null : r.GetGuid(10),
        SuggestedEmployeeName: r.GetString(11),
        StoreId: r.IsDBNull(12) ? (Guid?)null : r.GetGuid(12));

    /// <summary>
    /// Canlı <c>kompasos.match_confidence</c> enum-unun dörd dəyəri var:
    /// <c>EXACT_MATCH</c>, <c>LOW_CONFIDENCE_MATCH</c>, <c>MANUAL_MATCH</c>, <c>UNASSIGNED</c>.
    /// <c>EXACT_MATCH</c> BURADA gözlənilmir — <see cref="ReviewQueuePredicate"/> onu süzür
    /// (belə sətir operator müdaxiləsi tələb etmir). Yenə də gəlirsə bu, süzgəcin qırıldığını
    /// bildirir və sükutla «manual» sayılmamalıdır.
    /// </summary>
    private static MatchConfidence ParseConfidence(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        "UNASSIGNED" => MatchConfidence.Unassigned,
        "LOW_CONFIDENCE_MATCH" => MatchConfidence.LowConfidenceMatch,
        "MANUAL_MATCH" => MatchConfidence.ManualMatch,
        _ => throw new NotSupportedException($"Naməlum uyğunlaşma səviyyəsi DB-dən gəldi: {raw}"),
    };
}

// ─────────────────────────── SYNC CONFLICTS ─────────────────────────── //

public sealed class SupabaseSyncConflictRepository : TenantScopedRepositoryBase, ISyncConflictRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSyncConflictRepository> _log;
    private bool? _tableExists;

    public SupabaseSyncConflictRepository(IConfigManager config, ILogger<SupabaseSyncConflictRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='sync_conflicts')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.sync_conflicts cədvəli mövcud deyil.");
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<SyncConflict?> GetAsync(Guid conflictId, CancellationToken ct = default) =>
        GetAsync(TenantScope.Root, conflictId, ct);

    public async Task<SyncConflict?> GetAsync(TenantScope tenantScope, Guid conflictId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, table_name, record_id, local_version, remote_version, detected_at
              FROM kompasos.sync_conflicts
              WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = conflictId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<SyncConflict>> ListOpenAsync(Guid tenantId, int limit, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListOpenAsync(scope, limit, ct);
    }

    public async Task<IReadOnlyList<SyncConflict>> ListOpenAsync(TenantScope tenantScope, int limit, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<SyncConflict>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // Tenant filtri əvvəlcə (indexi effektiv istifadə etsin, sonra open filtri).
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, tenant_id, table_name, record_id, local_version, remote_version, detected_at
              FROM kompasos.sync_conflicts
              WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                AND resolved_at IS NULL
              ORDER BY detected_at LIMIT @limit", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = limit;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<int> OpenCountAsync(Guid tenantId, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return OpenCountAsync(scope, ct);
    }

    public async Task<int> OpenCountAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return 0;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT COUNT(*)::int FROM kompasos.sync_conflicts
              WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                AND resolved_at IS NULL", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<bool> ResolveAsync(Guid conflictId, ConflictResolution resolution,
        Guid resolvedBy, DateTimeOffset resolvedAt, string note, CancellationToken ct = default) =>
        ResolveAsync(TenantScope.Root, conflictId, resolution, resolvedBy, resolvedAt, note, ct);

    public async Task<bool> ResolveAsync(TenantScope tenantScope, Guid conflictId, ConflictResolution resolution,
        Guid resolvedBy, DateTimeOffset resolvedAt, string note, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — konflikt bağlana bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // Atomik CAS + tenant filtri əvvəlcə — cross-tenant konflikti bağlamağa cəhd fail-closed.
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.sync_conflicts
              SET resolved_at = @at, resolved_by = @by, resolution = @res, resolution_note = @note
              WHERE id = @id
                AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                AND resolved_at IS NULL", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = conflictId;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = resolvedAt;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = resolvedBy;
        cmd.Parameters.Add("@res", NpgsqlDbType.Text).Value = ResolutionToDb(resolution);
        cmd.Parameters.Add("@note", NpgsqlDbType.Text).Value = note;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        var rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return rows == 1;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<int> ApplyLocalVersionAsync(string tableName, string recordId,
        IReadOnlyDictionary<string, object?> localVersion, CancellationToken ct = default) =>
        ApplyLocalVersionAsync(TenantScope.Root, tableName, recordId, localVersion, ct);

    public Task<int> ApplyLocalVersionAsync(TenantScope tenantScope, string tableName, string recordId,
        IReadOnlyDictionary<string, object?> localVersion, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        // KRİTİK: dinamik cədvəl adı ilə UPDATE yazmaq üçün adın validasiyası mütləqdir
        // (identifier injection). Bu port hazırda YALNIZ SyncConflict.AuditCriticalTables
        // siyahısındakı cədvəllərə icazə verir — sabit siyahı, injection yoxdur.
        if (!SyncConflict.AuditCriticalTables.Contains(tableName))
            throw new NotSupportedException(
                $"«{tableName}» audit-kritik siyahısında deyil — yerli versiya avtomatik tətbiq edilə bilməz.");
        // append-only cədvələ yerli versiya yazmaq trigger tərəfindən bloklanır (SEC-007);
        // burada da açıq istisna atırıq ki, use case-in bunu erkən görməsi asan olsun.
        if (SyncConflict.AppendOnlyTables.Contains(tableName))
            throw new NotSupportedException(
                $"«{tableName}» append-only — yerli versiya tətbiq edilə bilməz (DB trigger də bloklayır).");
        // Real dinamik UPDATE — sxema-adaptiv, sütun adlarının hər biri
        // information_schema-dan kəşf edilib sabit siyahıdan filtr edilməlidir. Hazırda
        // aşağı-səviyyəli implementasiya boşluğudur — bu, TODO deyil, açıq etirafdır:
        // real dinamik dispatcher (SyncConflictApplier) növbəti iterasiyada gəlir.
        // İn-memory versiyada işlədilir; Supabase-də konservativ 0 qaytarır — çağıran use
        // case "hədəf sətir tapılmadı" istisna atır və HR manual düzəliş edir.
        _log.LogWarning(
            "sync_conflict.apply_local skipped tenant_table={Table} record={Record} — dinamik dispatcher qoşulmayıb",
            tableName, recordId);
        return Task.FromResult(0);
    }

    private static SyncConflict Read(NpgsqlDataReader r)
    {
        var local = ReadJsonMap(r, 4);
        var remote = ReadJsonMap(r, 5);
        return new SyncConflict(
            conflictId: r.GetGuid(0), tenantId: r.GetGuid(1),
            tableName: r.GetString(2), recordId: r.GetString(3),
            localVersion: local, remoteVersion: remote,
            detectedAt: r.GetFieldValue<DateTimeOffset>(6));
    }

    private static IReadOnlyDictionary<string, object?> ReadJsonMap(NpgsqlDataReader r, int ord)
    {
        if (r.IsDBNull(ord)) return new Dictionary<string, object?>();
        // JSONB → System.Text.Json.JsonDocument; sadə flat dict-ə çeviririk.
        var doc = r.GetFieldValue<System.Text.Json.JsonDocument>(ord);
        try
        {
            var map = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                    map[prop.Name] = prop.Value.ValueKind switch
                    {
                        System.Text.Json.JsonValueKind.Null => null,
                        System.Text.Json.JsonValueKind.True => true,
                        System.Text.Json.JsonValueKind.False => false,
                        System.Text.Json.JsonValueKind.Number => prop.Value.TryGetInt64(out var i) ? i : prop.Value.GetDouble(),
                        System.Text.Json.JsonValueKind.String => prop.Value.GetString(),
                        _ => prop.Value.GetRawText(),
                    };
            }
            return map;
        }
        finally { doc.Dispose(); }
    }

    private static string ResolutionToDb(ConflictResolution r) => r switch
    {
        ConflictResolution.KeptLocal => "KEPT_LOCAL",
        ConflictResolution.KeptRemote => "KEPT_REMOTE",
        ConflictResolution.Merged => "MERGED",
        _ => throw new ArgumentOutOfRangeException(nameof(r), r, "Naməlum həll variantı."),
    };
}

// ─────────────────────────── FINE BATCH QUERIES ─────────────────────────── //

/// <summary>Aylıq icmalın toplu sayğacları — <c>kompasos.fine_appeals</c>-da PENDING/EXPIRED.</summary>
public sealed class SupabaseFineBatchQueries : TenantScopedRepositoryBase, IFineBatchQueries
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFineBatchQueries> _log;

    public SupabaseFineBatchQueries(IConfigManager config, ILogger<SupabaseFineBatchQueries> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<int> UndecidedAppealCountAsync(Guid tenantId, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return UndecidedAppealCountAsync(scope, ct);
    }

    public async Task<int> UndecidedAppealCountAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return 0;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // fine_appeals.status IN ('PENDING', 'EXPIRED') sabit literal — qismən indekslə uyğunlaşır
            // (SupabaseFineRepository-də EXISTS eyni predikatla). Tenant süzgəci fines cədvəlindən;
            // Root scope halında (@tenantId::uuid IS NULL) süzgəc atılır (vendor cross-tenant icmalı).
            await using var cmd = new NpgsqlCommand(
                @"SELECT COUNT(*)::int FROM kompasos.fine_appeals fa
                  JOIN kompasos.fines f ON f.id = fa.fine_id
                  WHERE fa.status IN ('PENDING', 'EXPIRED')
                    AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)", session.Connection);
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "UndecidedAppealCount alınmadı: tenant={Tenant}",
                tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString());
            return 0;
        }
    }
}

// ─────────────────────────── OVERTIME ─────────────────────────── //

public sealed class SupabaseOvertimeLogRepository : TenantScopedRepositoryBase, IOvertimeLogRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseOvertimeLogRepository> _log;
    private bool? _tableExists;

    public SupabaseOvertimeLogRepository(IConfigManager config, ILogger<SupabaseOvertimeLogRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='overtime_log')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.overtime_log cədvəli mövcud deyil.");
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveAsync(OvertimeRecord record, CancellationToken ct = default) =>
        SaveAsync(
            TenantScope.FromTenantId(record.TenantId),
            record, ct);

    public async Task SaveAsync(TenantScope tenantScope, OvertimeRecord record, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, record.TenantId, "overtime.save");
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — overtime yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // (tenant, employee, work_date) UNIQUE — audit ikiqat sayı əngəlləyir.
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.overtime_log
                (tenant_id, employee_id, work_date, norm_hours, actual_hours, hours_over_norm, source)
              VALUES (@tenant, @emp, @date, @norm, @actual, @over, @source)
              ON CONFLICT (tenant_id, employee_id, work_date) DO UPDATE SET
                norm_hours = EXCLUDED.norm_hours,
                actual_hours = EXCLUDED.actual_hours,
                hours_over_norm = EXCLUDED.hours_over_norm,
                source = EXCLUDED.source", session.Connection);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = record.TenantId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = record.EmployeeId;
        cmd.Parameters.Add("@date", NpgsqlDbType.Date).Value = record.WorkDate;
        cmd.Parameters.Add("@norm", NpgsqlDbType.Numeric).Value = record.NormHours;
        cmd.Parameters.Add("@actual", NpgsqlDbType.Numeric).Value = record.ActualHours;
        cmd.Parameters.Add("@over", NpgsqlDbType.Numeric).Value = record.HoursOverNorm;
        cmd.Parameters.Add("@source", NpgsqlDbType.Text).Value = SourceToDb(record.Source);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<OvertimeRecord>> ListForPeriodAsync(Guid tenantId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListForPeriodAsync(scope, start, end, ct);
    }

    public async Task<IReadOnlyList<OvertimeRecord>> ListForPeriodAsync(TenantScope tenantScope, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<OvertimeRecord>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT tenant_id, employee_id, work_date, norm_hours, actual_hours, hours_over_norm, source
              FROM kompasos.overtime_log
              WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                AND work_date BETWEEN @start AND @end
              ORDER BY work_date", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = start;
        cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = end;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<OvertimeRecord>> ListForEmployeePeriodAsync(Guid tenantId, Guid employeeId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListForEmployeePeriodAsync(scope, employeeId, start, end, ct);
    }

    public async Task<IReadOnlyList<OvertimeRecord>> ListForEmployeePeriodAsync(TenantScope tenantScope, Guid employeeId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<OvertimeRecord>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT tenant_id, employee_id, work_date, norm_hours, actual_hours, hours_over_norm, source
              FROM kompasos.overtime_log
              WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                AND employee_id = @emp
                AND work_date BETWEEN @start AND @end
              ORDER BY work_date", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = start;
        cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = end;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    private static OvertimeRecord Read(NpgsqlDataReader r) => new(
        TenantId: r.GetGuid(0), EmployeeId: r.GetGuid(1), WorkDate: r.GetFieldValue<DateOnly>(2),
        NormHours: r.GetDecimal(3), ActualHours: r.GetDecimal(4), HoursOverNorm: r.GetDecimal(5),
        Source: SourceFromDb(r.GetString(6)));

    private static string SourceToDb(OvertimeSource s) => s switch
    {
        OvertimeSource.AutoAttendance => "AUTO_ATTENDANCE",
        OvertimeSource.ManualAdjustment => "MANUAL_ADJUSTMENT",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum overtime mənbəyi."),
    };

    private static OvertimeSource SourceFromDb(string s) => s.Trim().ToUpperInvariant() switch
    {
        "AUTO_ATTENDANCE" => OvertimeSource.AutoAttendance,
        "MANUAL_ADJUSTMENT" => OvertimeSource.ManualAdjustment,
        _ => throw new NotSupportedException($"Naməlum overtime mənbəyi DB-dən gəldi: {s}"),
    };
}

/// <summary><c>kompasos.attendance_records</c>-dan işlənmiş dövrləri
/// (check-in/check-out cütləri) span-lara çevirir. Bir gün üçün bir işçidə
/// birdən çox span ola bilər (nahar fasiləsi kəsimi).</summary>
public sealed class SupabaseWorkedHoursProvider : TenantScopedRepositoryBase, IWorkedHoursProvider
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseWorkedHoursProvider> _log;

    public SupabaseWorkedHoursProvider(IConfigManager config, ILogger<SupabaseWorkedHoursProvider> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<WorkedSpan>> SpansForAsync(Guid storeId, DateOnly workDate, CancellationToken ct = default) =>
        SpansForAsync(TenantScope.Root, storeId, workDate, ct);

    public async Task<IReadOnlyList<WorkedSpan>> SpansForAsync(TenantScope tenantScope, Guid storeId, DateOnly workDate, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<WorkedSpan>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // FAZA 6 — SXEM SÜRÜŞMƏSİ. Köhnə sorğu `check_in_at`, `check_out_at` və `status`
            // sütunlarını işlədirdi; canlı `kompasos.attendance_records`-da (21 sütun) BU ÜÇÜNÜN
            // DƏ ADI YOXDUR: gün `work_date`, vəziyyət `check_in_status`, İŞDƏN ÇIXIŞ ANI İSƏ
            // ÜMUMİYYƏTLƏ SAXLANMIR. Yəni işlənmiş saat bu cədvəldən HESABLANA BİLMƏZ —
            // sətir səhər təsdiqi vəziyyət maşınıdır, gün-uzunu span deyil.
            //
            // Ona görə sətirlər `IsMeasurable: false` ilə qaytarılır: `OvertimeTrackingUseCase:68`
            // belə sətri ATLAYIR, yəni UYDURMA saat üzərindən əlavə iş HESABLANMIR. Həqiqi
            // mənbə `attendance_events` (SessionStart/SessionEnd) olardı — o cədvəl də canlıda
            // yoxdur (bax K-03, PostgresAttendanceEventLogger).
            await using var cmd = new NpgsqlCommand(
                @"SELECT employee_id
                  FROM kompasos.attendance_records
                  WHERE store_id = @store
                    AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                    AND work_date = @date
                    AND check_in_status = 'VERIFIED'", session.Connection);
            cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = storeId;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            cmd.Parameters.Add("@date", NpgsqlDbType.Date).Value = workDate;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                list.Add(new WorkedSpan(r.GetGuid(0), workDate, 0m, IsMeasurable: false));

            if (list.Count > 0)
                _log.LogWarning(
                    "OVERTIME_SPANS_NOT_MEASURABLE store={StoreId} date={WorkDate} count={Count} — "
                    + "kompasos.attendance_records işdən çıxış anını saxlamır, əlavə iş saatı hesablanmır.",
                    storeId, workDate, list.Count);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşlənmiş saatlar alınmadı: store={StoreId} date={WorkDate}", storeId, workDate);
        }
        return list;
    }
}

// ─────────────────────────── REMINDERS ─────────────────────────── //

/// <summary>
/// <c>kompasos.payment_reminders_log</c> — <see cref="ReminderMessage.StageKey"/>
/// idempotentliyi. Sadə açar-dəyər cədvəli (Python <c>payment_reminders</c> köçürməsi).
///
/// <para>
/// ⚠️ <b>FAZA 6 / T-07 — CƏDVƏL CANLI SXEMDƏ YOXDUR VƏ QARŞILIĞI DA YOXDUR.</b>
/// Snapshot-da yalnız <c>kompasos.v_license_payment_reminders</c> <b>VIEW</b>-u var — view
/// «bu mərhələ göndərildi» faktını SAXLAYA BİLMƏZ, yəni idempotentlik jurnalını əvəz etmir.
/// Başqa cədvəl də bu semantikanı daşımır.
/// </para>
/// <para>
/// <b>Qərar: fail-loud, susma YOX.</b> <c>EnsureTableAsync</c> açıq
/// <see cref="NotSupportedException"/> atır. Alternativlər daha pisdir: <c>WasSentAsync</c>
/// sükutla <c>false</c> qaytarsaydı, hər planlayıcı turunda MÜŞTƏRİYƏ TƏKRAR ödəniş
/// xatırlatması gedərdi; <c>true</c> qaytarsaydı xatırlatma HEÇ VAXT getməzdi. İkisi də
/// səssiz olardı. İndi planlayıcı işi aydın səbəblə dayanır və jurnalda görünür.
/// </para>
/// </summary>
public sealed class SupabaseSentReminderLog : TenantScopedRepositoryBase, ISentReminderLog
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSentReminderLog> _log;
    private bool? _tableExists;

    public SupabaseSentReminderLog(IConfigManager config, ILogger<SupabaseSentReminderLog> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='payment_reminders_log')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException(
                "kompasos.payment_reminders_log cədvəli canlı sxemdə mövcud deyil (yalnız "
                + "v_license_payment_reminders VIEW-u var və o, göndəriş faktını saxlaya bilmir). "
                + "Ödəniş xatırlatmaları idempotentlik jurnalı olmadan icra edilə bilməz — "
                + "təkrar göndəriş riski var. DDL tətbiq edilməlidir (CLAUDE.md §7).");
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<bool> WasSentAsync(string stageKey, CancellationToken ct = default) =>
        WasSentAsync(TenantScope.Root, stageKey, ct);

    public async Task<bool> WasSentAsync(TenantScope tenantScope, string stageKey, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return false;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // Reminder planlayıcısı Master (vendor) səviyyəlidir — Root scope ilə qlobal
        // stage_key sətri oxunur. stage_key özü tenant kontekstini daşıyır (məs.
        // "billing.tenant-<id>.30d") — cross-tenant leakage stage_key naming ilə qorunur.
        await using var cmd = new NpgsqlCommand(
            "SELECT EXISTS(SELECT 1 FROM kompasos.payment_reminders_log WHERE stage_key = @k)", session.Connection);
        cmd.Parameters.Add("@k", NpgsqlDbType.Text).Value = stageKey;
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task MarkSentAsync(string stageKey, DateTimeOffset sentAt, CancellationToken ct = default) =>
        MarkSentAsync(TenantScope.Root, stageKey, sentAt, ct);

    public async Task MarkSentAsync(TenantScope tenantScope, string stageKey, DateTimeOffset sentAt, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — xatırlatma qeydi yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // Yenidən göndəriş olmasın deyə ON CONFLICT DO NOTHING (idempotent).
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.payment_reminders_log (stage_key, sent_at)
              VALUES (@k, @at) ON CONFLICT (stage_key) DO NOTHING", session.Connection);
        cmd.Parameters.Add("@k", NpgsqlDbType.Text).Value = stageKey;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = sentAt;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

// ─────────────────────────── EXECUTIVE DIGEST ─────────────────────────── //

public sealed class SupabaseExecutiveDigestRepository : TenantScopedRepositoryBase, IExecutiveDigestRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseExecutiveDigestRepository> _log;
    private bool? _tableExists;

    public SupabaseExecutiveDigestRepository(IConfigManager config, ILogger<SupabaseExecutiveDigestRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='executive_digest_config')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.executive_digest_config cədvəli mövcud deyil.");
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<ExecutiveDigestConfig>> ListForTenantAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ListForTenantAsync(scope, includeInactive, ct);
    }

    public async Task<IReadOnlyList<ExecutiveDigestConfig>> ListForTenantAsync(TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<ExecutiveDigestConfig>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        var filter = includeInactive ? "" : " AND is_active = TRUE";
        await using var cmd = new NpgsqlCommand(
            // FAZA 6 / C-16: sütunun adı `metrics` DEYİL, `metrics_included`-dir (text[]).
            @"SELECT id, tenant_id, recipient_role, frequency, metrics_included, created_by, last_sent_at, is_active
              FROM kompasos.executive_digest_config
              WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)" + filter, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<ExecutiveDigestConfig> SaveAsync(ExecutiveDigestConfig entry, CancellationToken ct = default) =>
        SaveAsync(
            TenantScope.FromTenantId(entry.TenantId),
            entry, ct);

    public async Task<ExecutiveDigestConfig> SaveAsync(TenantScope tenantScope, ExecutiveDigestConfig entry, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, entry.TenantId, "executive_digest.save");
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — digest konfiqurasiyası yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        var id = entry.Id ?? Guid.NewGuid();
        var metrics = new List<string>(entry.Metrics.Count);
        foreach (var m in entry.Metrics) metrics.Add(MetricToDb(m));
        await using var cmd = new NpgsqlCommand(
            // FAZA 6 / C-16: `metrics` → `metrics_included`. `deactivated_at` da göndərilir,
            // çünki `chk_executive_digest_deactivation` CHECK-i deaktiv sətirdə onun dolu
            // olmasını tələb edir — yalnız `is_active=FALSE` yazsaydıq `23514` alardıq.
            @"INSERT INTO kompasos.executive_digest_config
                (id, tenant_id, recipient_role, frequency, metrics_included, created_by,
                 last_sent_at, is_active, deactivated_at)
              VALUES (@id, @tenant, @role, @freq, @metrics, @createdBy, @lastSent, @active,
                      CASE WHEN @active THEN NULL ELSE now() END)
              ON CONFLICT (id) DO UPDATE SET
                recipient_role   = EXCLUDED.recipient_role,
                frequency        = EXCLUDED.frequency,
                metrics_included = EXCLUDED.metrics_included,
                last_sent_at     = EXCLUDED.last_sent_at,
                is_active        = EXCLUDED.is_active,
                deactivated_at   = CASE WHEN EXCLUDED.is_active THEN NULL
                                        ELSE COALESCE(executive_digest_config.deactivated_at, now()) END,
                updated_at       = now()", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = id;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = entry.TenantId;
        cmd.Parameters.Add("@role", NpgsqlDbType.Text).Value = entry.RecipientRole;
        cmd.Parameters.Add("@freq", NpgsqlDbType.Text).Value = FreqToDb(entry.Frequency);
        cmd.Parameters.Add("@metrics", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = metrics.ToArray();
        cmd.Parameters.Add("@createdBy", NpgsqlDbType.Uuid).Value = entry.CreatedBy;
        cmd.Parameters.Add("@lastSent", NpgsqlDbType.TimestampTz).Value = (object?)entry.LastSentAt ?? DBNull.Value;
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = entry.IsActive;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        entry.MarkSaved(id);
        return entry;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task DeactivateAsync(Guid tenantId, Guid configId, Guid changedBy, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return DeactivateAsync(scope, configId, changedBy, ct);
    }

    public async Task DeactivateAsync(TenantScope tenantScope, Guid configId, Guid changedBy, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — digest deaktivləşdirilə bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // `changed_by` sütunu ayrıca audit sütunudur (DB varsa yenilənir; yoxdursa
        // istifadə edilmir — burada konservativ olaraq yazmırıq. Real audit
        // `IAuditLog.WriteAsync` çağırışı ilə use case tərəfində gedir).
        await using var cmd = new NpgsqlCommand(
            // `deactivated_at` MƏCBURİDİR: `chk_executive_digest_deactivation` CHECK-i
            // «deaktiv sətrin vaxtı olmalıdır» deyir; yalnız `is_active=FALSE` yazmaq `23514`
            // atırdı, yəni deaktivləşdirmə heç vaxt baş tutmurdu.
            @"UPDATE kompasos.executive_digest_config
              SET is_active = FALSE, deactivated_at = COALESCE(deactivated_at, now()), updated_at = now()
              WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = configId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task MarkSentAsync(Guid tenantId, Guid configId, DateTimeOffset sentAt, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return MarkSentAsync(scope, configId, sentAt, ct);
    }

    public async Task MarkSentAsync(TenantScope tenantScope, Guid configId, DateTimeOffset sentAt, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — digest göndəriş qeydi yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.executive_digest_config
              SET last_sent_at = @at
              WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = configId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = sentAt;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static ExecutiveDigestConfig Read(NpgsqlDataReader r)
    {
        var metricsArr = r.IsDBNull(4) ? Array.Empty<string>() : r.GetFieldValue<string[]>(4);
        var metrics = new List<DigestMetric>(metricsArr.Length);
        foreach (var raw in metricsArr)
        {
            var m = MetricFromDb(raw);
            if (m.HasValue) metrics.Add(m.Value);
        }
        return new ExecutiveDigestConfig(
            id: r.GetGuid(0), tenantId: r.GetGuid(1), recipientRole: r.GetString(2),
            frequency: FreqFromDb(r.GetString(3)), metrics: metrics,
            createdBy: r.GetGuid(5),
            lastSentAt: r.IsDBNull(6) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(6),
            isActive: r.GetBoolean(7));
    }

    private static string FreqToDb(DigestFrequency f) => f switch
    {
        DigestFrequency.Daily => "DAILY",
        DigestFrequency.Weekly => "WEEKLY",
        DigestFrequency.Monthly => "MONTHLY",
        _ => throw new ArgumentOutOfRangeException(nameof(f), f, "Naməlum tezlik."),
    };

    private static DigestFrequency FreqFromDb(string s) => s.Trim().ToUpperInvariant() switch
    {
        "DAILY" => DigestFrequency.Daily,
        "WEEKLY" => DigestFrequency.Weekly,
        "MONTHLY" => DigestFrequency.Monthly,
        _ => throw new NotSupportedException($"Naməlum tezlik DB-dən gəldi: {s}"),
    };

    private static string MetricToDb(DigestMetric m) => m switch
    {
        DigestMetric.FineCount => "FINE_COUNT",
        DigestMetric.OvertimeHours => "OVERTIME_HOURS",
        DigestMetric.TurnoverRisk => "TURNOVER_RISK",
        DigestMetric.OpenExceptionCount => "OPEN_EXCEPTION_COUNT",
        DigestMetric.LateCheckInCount => "LATE_CHECK_IN_COUNT",
        _ => throw new ArgumentOutOfRangeException(nameof(m), m, "Naməlum digest metriki."),
    };

    private static DigestMetric? MetricFromDb(string s) => s.Trim().ToUpperInvariant() switch
    {
        "FINE_COUNT" => DigestMetric.FineCount,
        "OVERTIME_HOURS" => DigestMetric.OvertimeHours,
        "TURNOVER_RISK" => DigestMetric.TurnoverRisk,
        "OPEN_EXCEPTION_COUNT" => DigestMetric.OpenExceptionCount,
        "LATE_CHECK_IN_COUNT" => DigestMetric.LateCheckInCount,
        // Kataloqda olmayan köhnə açar — susqun atılır (Feature Toggle retroaktiv təsir etmir).
        _ => null,
    };
}

/// <summary>Digest metriklərinin AQREGAT dəyəri — hər metrik ayrı SQL sorğusuna çevrilir.
/// Xəta halında (cədvəl yoxdur, RLS blok) sıfır sətir qaytarılır, exception SIZMIR —
/// digest planlayıcısı bir metrik uğursuz olsa da qalanlarını göndərməlidir (fault tolerance).</summary>
public sealed class SupabaseDigestMetricProvider : TenantScopedRepositoryBase, IDigestMetricProvider
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseDigestMetricProvider> _log;

    public SupabaseDigestMetricProvider(IConfigManager config, ILogger<SupabaseDigestMetricProvider> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<string> MetricValueAsync(Guid tenantId, DigestMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return MetricValueAsync(scope, metric, start, end, ct);
    }

    public async Task<string> MetricValueAsync(TenantScope tenantScope, DigestMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return "0";
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // Hər aqreqat SQL-i tenant filter-ini `(@t::uuid IS NULL OR tenant_id = @t)` ilə
            // saxlayır — Root aktoru bütün tenantları toplu şəkildə görür (vendor icmalı).
            // ARALIQ YARI-AÇIQDIR: `>= @s AND < @e`, `BETWEEN` DEYİL.
            //
            // `BETWEEN` hər iki ucu daxil edir. Çağıranlar isə bitiş sərhədini XARİC
            // nəzərdə tutur: `MonthBounds` növbəti ayın 1-ni qaytarır, `DueWindow` isə
            // bugünkü tarixi. `BETWEEN` ilə həmin gün İKİ dövrə birdən düşürdü —
            // sentyabrın hesabatında oktyabrın 1-i, oktyabrın hesabatında da o.
            // Gündəlik digest-də isə bugünkü natamam gün həm bu gün, həm sabah sayılırdı.
            var sql = metric switch
            {
                DigestMetric.FineCount =>
                    @"SELECT COUNT(*)::int FROM kompasos.fines
                      WHERE (@t::uuid IS NULL OR tenant_id = @t) AND fine_date >= @s AND fine_date < @e",
                DigestMetric.OvertimeHours =>
                    @"SELECT COALESCE(SUM(hours_over_norm),0)::numeric FROM kompasos.overtime_log
                      WHERE (@t::uuid IS NULL OR tenant_id = @t) AND work_date >= @s AND work_date < @e",
                // FAZA 6 / T-08: `exception_records` canlıda yoxdur — cədvəlin adı `exceptions`.
                DigestMetric.OpenExceptionCount =>
                    @"SELECT COUNT(*)::int FROM kompasos.exceptions
                      WHERE (@t::uuid IS NULL OR tenant_id = @t)
                        AND created_at::date >= @s AND created_at::date < @e AND status='OPEN'",
                // FAZA 6: `attendance_records`-da `check_in_at` sütunu YOXDUR — gün
                // `work_date` (date) sütunundadır; `::date` cast-ı da artıqdır.
                DigestMetric.LateCheckInCount =>
                    @"SELECT COUNT(*)::int FROM kompasos.attendance_records
                      WHERE (@t::uuid IS NULL OR tenant_id = @t)
                        AND work_date >= @s AND work_date < @e AND is_late = TRUE",
                DigestMetric.TurnoverRisk =>
                    // Turnover riskini hesablamaq üçün ayrıca sxem lazımdır; hazırda konservativ 0.
                    // Bu port aqreqatı hesablamır — Python analytics servisi qaytarır. Boşluq açıq etiraf.
                    "SELECT 0::int",
                _ => throw new ArgumentOutOfRangeException(nameof(metric), metric, "Naməlum digest metriki."),
            };
            await using var cmd = new NpgsqlCommand(sql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            cmd.Parameters.Add("@s", NpgsqlDbType.Date).Value = start;
            cmd.Parameters.Add("@e", NpgsqlDbType.Date).Value = end;
            var val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return val?.ToString() ?? "0";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Digest metriki alınmadı: tenant={Tenant} metric={Metric}",
                tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString(), metric);
            return "0";
        }
    }
}

// ─────────────────────────── BENCHMARK ─────────────────────────── //

/// <summary>Filial-arası benchmark aqreqatları. Aktiv mağazalar <c>kompasos.stores</c>-dan,
/// metrik dəyərlər isə metrikə uyğun cədvəldən (fines, overtime_log, attendance ...) hesablanır.
/// Data OLMAYAN filial dict-də YOXDUR (sıfır DEYİL — CLAUDE.md şərh: "boş məlumat" ≠ "sıfır").</summary>
public sealed class SupabaseBenchmarkMetricProvider : TenantScopedRepositoryBase, IBenchmarkMetricProvider
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseBenchmarkMetricProvider> _log;

    public SupabaseBenchmarkMetricProvider(IConfigManager config, ILogger<SupabaseBenchmarkMetricProvider> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(Guid tenantId, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return ActiveStoresAsync(scope, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var map = new Dictionary<Guid, string>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return map;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(
                @"SELECT id, name FROM kompasos.stores
                  WHERE (@t::uuid IS NULL OR tenant_id = @t) AND is_active = TRUE
                  ORDER BY name", session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                map[r.GetGuid(0)] = r.GetString(1);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Aktiv mağazalar alınmadı: tenant={Tenant}",
                tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString());
        }
        return map;
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
        Guid tenantId, BenchmarkMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var scope = TenantScope.FromTenantId(tenantId);
        return MetricValuesAsync(scope, metric, start, end, ct);
    }

    public async Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
        TenantScope tenantScope, BenchmarkMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var map = new Dictionary<Guid, double>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return map;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // Hər aqreqat SQL-i tenant filter-ini `(@t::uuid IS NULL OR ... = @t)` ilə saxlayır —
            // Root aktoru bütün tenant-ların per-store aqreqatlarını görür (vendor analytics).
            // ARALIQ YARI-AÇIQDIR: `>= @s AND < @e`, `BETWEEN` DEYİL.
            //
            // `BETWEEN` hər iki ucu daxil edir. Çağıranlar isə bitiş sərhədini XARİC
            // nəzərdə tutur: `MonthBounds` növbəti ayın 1-ni qaytarır, `DueWindow` isə
            // bugünkü tarixi. `BETWEEN` ilə həmin gün İKİ dövrə birdən düşürdü —
            // sentyabrın hesabatında oktyabrın 1-i, oktyabrın hesabatında da o.
            // Gündəlik digest-də isə bugünkü natamam gün həm bu gün, həm sabah sayılırdı.
            var sql = metric switch
            {
                BenchmarkMetric.FineCount =>
                    @"SELECT store_id, COUNT(*)::float FROM kompasos.fines
                      WHERE (@t::uuid IS NULL OR tenant_id = @t)
                        AND store_id IS NOT NULL AND fine_date >= @s AND fine_date < @e
                      GROUP BY store_id",
                BenchmarkMetric.OvertimeHours =>
                    @"SELECT e.store_id, COALESCE(SUM(o.hours_over_norm),0)::float
                      FROM kompasos.overtime_log o JOIN kompasos.employees e ON e.id = o.employee_id
                      WHERE (@t::uuid IS NULL OR o.tenant_id = @t)
                        AND e.store_id IS NOT NULL AND o.work_date >= @s AND o.work_date < @e
                      GROUP BY e.store_id",
                BenchmarkMetric.AttendanceRate =>
                    // Sadə model: verified/total oranı — 0..1 arası. Empty dövr üçün sətir gəlmir.
                    // FAZA 6: status sütununun adı `check_in_status` (enum kompasos.check_in_status,
                    // dəyərləri NOT_STARTED/PENDING_VERIFICATION/VERIFIED/REJECTED), gün sütunu isə
                    // `work_date` — `status`/`check_in_at` adları canlıda YOXDUR.
                    @"SELECT store_id,
                             (SUM(CASE WHEN check_in_status = 'VERIFIED' THEN 1 ELSE 0 END)::float
                              / NULLIF(COUNT(*),0)::float)
                      FROM kompasos.attendance_records
                      WHERE (@t::uuid IS NULL OR tenant_id = @t)
                        AND store_id IS NOT NULL AND work_date >= @s AND work_date < @e
                      GROUP BY store_id",
                // FAZA 6 / T-09: `points_entries` canlıda yoxdur — cədvəl `points_ledger`,
                // xal sütunu isə `points` deyil, `delta_points`-dir.
                BenchmarkMetric.PointsBalance =>
                    @"SELECT e.store_id, COALESCE(SUM(p.delta_points),0)::float
                      FROM kompasos.points_ledger p JOIN kompasos.employees e ON e.id = p.employee_id
                      WHERE (@t::uuid IS NULL OR p.tenant_id = @t)
                        AND e.store_id IS NOT NULL AND p.created_at::date >= @s AND p.created_at::date < @e
                      GROUP BY e.store_id",
                BenchmarkMetric.TurnoverRisk =>
                    // Turnover riskini burada hesablamırıq — Python analytics servisi qaytarır.
                    // Boş dict qaytarmaq analytics use-case-in "məlumatı olmayan filial dict-də YOXDUR"
                    // qaydası ilə tam uyğundur.
                    "SELECT NULL::uuid, 0.0::float WHERE FALSE",
                BenchmarkMetric.AuditScore =>
                    "SELECT NULL::uuid, 0.0::float WHERE FALSE",
                _ => throw new ArgumentOutOfRangeException(nameof(metric), metric, "Naməlum benchmark metriki."),
            };
            await using var cmd = new NpgsqlCommand(sql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            cmd.Parameters.Add("@s", NpgsqlDbType.Date).Value = start;
            cmd.Parameters.Add("@e", NpgsqlDbType.Date).Value = end;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (r.IsDBNull(0) || r.IsDBNull(1)) continue;
                map[r.GetGuid(0)] = r.GetDouble(1);
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Benchmark metriki alınmadı: tenant={Tenant} metric={Metric}",
                tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString(), metric);
        }
        return map;
    }

    /// <summary>
    /// Bütün pəncərəni AY-AY BİR sorğuda qaytarır (port şərhinə bax: trend ekranı
    /// əvvəl hər ayı ayrıca soruşurdu və «Yenilə» ~6 saniyə çəkirdi).
    ///
    /// <para>
    /// SQL yuxarıdakı aylıq-olmayan variantın eynidir, üstəgəl
    /// <c>date_trunc('month', …)::date</c> həm <c>SELECT</c>-də, həm <c>GROUP BY</c>-da.
    /// Nisbət metriki (<c>AttendanceRate</c>) də düzgün qalır, çünki bölmə artıq
    /// qrup DAXİLİNDƏ aparılır.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyDictionary<(Guid StoreId, DateOnly Month), double>> MetricValuesByMonthAsync(
        TenantScope tenantScope, BenchmarkMetric metric, DateOnly start, DateOnly end,
        CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var map = new Dictionary<(Guid, DateOnly), double>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return map;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            var sql = metric switch
            {
                BenchmarkMetric.FineCount =>
                    @"SELECT store_id, date_trunc('month', fine_date)::date, COUNT(*)::float
                      FROM kompasos.fines
                      WHERE (@t::uuid IS NULL OR tenant_id = @t)
                        AND store_id IS NOT NULL AND fine_date >= @s AND fine_date < @e
                      GROUP BY store_id, 2",
                BenchmarkMetric.OvertimeHours =>
                    @"SELECT e.store_id, date_trunc('month', o.work_date)::date,
                             COALESCE(SUM(o.hours_over_norm),0)::float
                      FROM kompasos.overtime_log o JOIN kompasos.employees e ON e.id = o.employee_id
                      WHERE (@t::uuid IS NULL OR o.tenant_id = @t)
                        AND e.store_id IS NOT NULL AND o.work_date >= @s AND o.work_date < @e
                      GROUP BY e.store_id, 2",
                BenchmarkMetric.AttendanceRate =>
                    @"SELECT store_id, date_trunc('month', work_date)::date,
                             (SUM(CASE WHEN check_in_status = 'VERIFIED' THEN 1 ELSE 0 END)::float
                              / NULLIF(COUNT(*),0)::float)
                      FROM kompasos.attendance_records
                      WHERE (@t::uuid IS NULL OR tenant_id = @t)
                        AND store_id IS NOT NULL AND work_date >= @s AND work_date < @e
                      GROUP BY store_id, 2",
                BenchmarkMetric.PointsBalance =>
                    @"SELECT e.store_id, date_trunc('month', p.created_at::date)::date,  -- WHERE ilə EYNİ ifadə:
                             -- `created_at` timestamptz-dir, `date_trunc` onu sessiya saat
                             -- qurşağında kəsərdi və ay sərhədi WHERE-dən sürüşərdi.
                             COALESCE(SUM(p.delta_points),0)::float
                      FROM kompasos.points_ledger p JOIN kompasos.employees e ON e.id = p.employee_id
                      WHERE (@t::uuid IS NULL OR p.tenant_id = @t)
                        AND e.store_id IS NOT NULL
                        AND p.created_at::date >= @s AND p.created_at::date < @e
                      GROUP BY e.store_id, 2",
                // Aylıq-olmayan variantla eyni: mənbə burada deyil.
                BenchmarkMetric.TurnoverRisk or BenchmarkMetric.AuditScore =>
                    "SELECT NULL::uuid, NULL::date, 0.0::float WHERE FALSE",
                _ => throw new ArgumentOutOfRangeException(nameof(metric), metric, "Naməlum benchmark metriki."),
            };
            await using var cmd = new NpgsqlCommand(sql, session.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            cmd.Parameters.Add("@s", NpgsqlDbType.Date).Value = start;
            cmd.Parameters.Add("@e", NpgsqlDbType.Date).Value = end;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                if (r.IsDBNull(0) || r.IsDBNull(1) || r.IsDBNull(2)) continue;
                map[(r.GetGuid(0), DateOnly.FromDateTime(r.GetDateTime(1)))] = r.GetDouble(2);
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Aylıq benchmark metriki alınmadı: tenant={Tenant} metric={Metric}",
                tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString(), metric);
        }
        return map;
    }
}
