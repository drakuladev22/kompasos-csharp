using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FieldReports;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// #61 — <see cref="IFieldReportRepository"/>-nin Postgres implementasiyası.
///
/// <para>
/// <b>NİYƏ İNDİ YAZILDI:</b> portun <b>heç bir implementasiyası yox idi</b> —
/// <see cref="KompasOS.Core.Application.FieldReports.FieldReportUseCase"/> tam yazılmışdı,
/// aqreqat və checklist məntiqi testlərlə örtülmüşdü, cədvəllər canlı sxemdə vardı, lakin
/// nə anbar, nə DI qeydiyyatı, nə də ekran mövcud idi. Nəticədə <c>can_report_incident</c> və
/// <c>can_conduct_store_audit</c> bayraqları PRAKTİKADA heç nə etmirdi: mağaza auditi və
/// insident bildirişi ümumiyyətlə mümkün deyildi.
/// </para>
///
/// <para>
/// <b>CANLI SXEM</b> (00-base-schema.sql ilə təsdiqlənib):
/// <code>
/// kompasos.field_reports(
///     id uuid PK, tenant_id uuid NOT NULL, type text NOT NULL, category text NOT NULL,
///     store_id uuid NOT NULL, reported_by uuid NOT NULL, detail text NOT NULL,
///     photo_refs text[] NOT NULL DEFAULT '{}', status text NOT NULL DEFAULT 'SUBMITTED',
///     resolved_by uuid, resolved_at timestamptz, resolution_note text,
///     created_at, updated_at timestamptz NOT NULL DEFAULT now())
///
/// kompasos.field_report_checklist_items(
///     id uuid PK, tenant_id uuid NOT NULL, report_id uuid NOT NULL, position_no smallint NOT NULL,
///     item_text text NOT NULL, passed boolean, is_blocking boolean NOT NULL DEFAULT false,
///     photo_required boolean NOT NULL DEFAULT false, photo_ref text, note text, ...)
/// </code>
/// </para>
///
/// <para>
/// <b>Checklist bəndləri AYRICA sorğu ilə oxunur, JOIN ilə YOX:</b> JOIN valideyn sətri
/// bənd sayı qədər təkrarlayardı və <c>photo_refs</c> massivi hər sətirdə yenidən gələrdi.
/// Siyahı ekranında bəndlər lazım olmadığı üçün <see cref="ListAsync"/> onları HEÇ oxumur —
/// bu, audit hesabatları çoxalanda ekranın açılma vaxtını sabit saxlayır.
/// </para>
/// </summary>
public sealed class SupabaseFieldReportRepository : TenantScopedRepositoryBase, IFieldReportRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFieldReportRepository> _log;

    public SupabaseFieldReportRepository(IConfigManager config, ILogger<SupabaseFieldReportRepository> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: mərkəzi hovuz — per-repozitoriya NpgsqlDataSource Supabase pooler sessiya
        // limitini tükəndirirdi.
        return await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Tenant süzgəci — RLS-ə ƏLAVƏ qat. Root scope-da <c>NULL</c> göndərilir və SQL-dəki
    /// <c>(@t::uuid IS NULL OR ...)</c> şərti süzgəci söndürür; digər anbarlarda eyni naxış.
    /// </summary>
    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    // ─────────────────────────── SQL ───────────────────────────

    internal const string ReportColumns =
        @"SELECT r.id, r.tenant_id, r.type, r.category, r.store_id, r.reported_by, r.detail,
                 r.photo_refs, r.status, r.resolved_by, r.resolved_at, r.resolution_note,
                 r.created_at, r.updated_at
            FROM kompasos.field_reports r";

    internal const string ItemColumns =
        @"SELECT i.id, i.tenant_id, i.report_id, i.position_no, i.item_text, i.passed,
                 i.is_blocking, i.photo_required, i.photo_ref, i.note, i.created_at, i.updated_at
            FROM kompasos.field_report_checklist_items i";

    /// <summary>
    /// <c>type</c>, <c>category</c>, <c>store_id</c>, <c>reported_by</c>, <c>detail</c> və
    /// <c>created_at</c> <b>ON CONFLICT-də YENİLƏNMİR</b>: onlar hesabatın təqdim anındakı
    /// faktlarıdır. Sonradan yenidən yazılması «kim, harada, nə bildirdi» sualını
    /// saxtalaşdırardı (audit-kritik, CLAUDE.md).
    /// </summary>
    internal const string SaveReportSql =
        @"INSERT INTO kompasos.field_reports
              (id, tenant_id, type, category, store_id, reported_by, detail, photo_refs,
               status, resolved_by, resolved_at, resolution_note, created_at, updated_at)
          VALUES (@id, @tenantId, @type, @category, @storeId, @reportedBy, @detail, @photoRefs,
                  @status, @resolvedBy, @resolvedAt, @resolutionNote, @createdAt, @updatedAt)
          ON CONFLICT (id) DO UPDATE SET
              photo_refs      = EXCLUDED.photo_refs,
              status          = EXCLUDED.status,
              resolved_by     = EXCLUDED.resolved_by,
              resolved_at     = EXCLUDED.resolved_at,
              resolution_note = EXCLUDED.resolution_note,
              updated_at      = EXCLUDED.updated_at";

    /// <summary><c>item_text</c>/<c>position_no</c> də şablonun faktıdır — yenilənmir.</summary>
    internal const string SaveItemSql =
        @"INSERT INTO kompasos.field_report_checklist_items
              (id, tenant_id, report_id, position_no, item_text, passed, is_blocking,
               photo_required, photo_ref, note, created_at, updated_at)
          VALUES (@id, @tenantId, @reportId, @positionNo, @itemText, @passed, @isBlocking,
                  @photoRequired, @photoRef, @note, @createdAt, @updatedAt)
          ON CONFLICT (id) DO UPDATE SET
              passed     = EXCLUDED.passed,
              photo_ref  = EXCLUDED.photo_ref,
              note       = EXCLUDED.note,
              updated_at = EXCLUDED.updated_at";

    // ─────────────────────────── oxu ───────────────────────────

    public async Task<FieldReport?> GetByIdAsync(Guid tenantId, Guid reportId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        FieldReportRow? row = null;
        await using (var cmd = new NpgsqlCommand(
            ReportColumns + " WHERE r.id = @id AND (@t::uuid IS NULL OR r.tenant_id = @t)",
            session.Connection))
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = reportId;
            AddTenant(cmd, scope);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await r.ReadAsync(ct).ConfigureAwait(false)) row = ReadRow(r);
        }

        if (row is null) return null;

        var items = new List<FieldReportChecklistItem>();
        await using (var cmd = new NpgsqlCommand(
            ItemColumns + " WHERE i.report_id = @id AND (@t::uuid IS NULL OR i.tenant_id = @t)" +
            " ORDER BY i.position_no", session.Connection))
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = reportId;
            AddTenant(cmd, scope);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) items.Add(ReadItem(r));
        }

        return row.ToAggregate(items);
    }

    /// <summary>
    /// #61 — ekran siyahısı. Checklist bəndləri OXUNMUR (bax sinif başlığı).
    /// </summary>
    public async Task<IReadOnlyList<FieldReport>> ListAsync(
        Guid tenantId, Guid? storeId = null, bool openOnly = true, int limit = 200,
        CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            // Boş siyahı SƏSSİZ deyil: operator «hesabat yoxdur» görəndə səbəbin konfiqurasiya
            // olduğunu jurnaldan tapa bilməlidir.
            _log.LogWarning("FIELD_REPORT_LIST_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb.");
            return Array.Empty<FieldReport>();
        }

        // Limit sərhədi koda qoyulur: mənfi/nəhəng dəyər sorğunu sındırardı.
        var safeLimit = limit is > 0 and <= 1000 ? limit : 200;

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            ReportColumns +
            @" WHERE (@t::uuid IS NULL OR r.tenant_id = @t)
                 AND (@s::uuid IS NULL OR r.store_id = @s)
                 AND (@openOnly = false OR r.status IN ('SUBMITTED', 'IN_PROGRESS'))
               ORDER BY r.created_at DESC
               LIMIT " + safeLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
            session.Connection);
        AddTenant(cmd, scope);
        cmd.Parameters.Add("@s", NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;
        cmd.Parameters.Add("@openOnly", NpgsqlDbType.Boolean).Value = openOnly;

        var rows = new List<FieldReport>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            rows.Add(ReadRow(reader).ToAggregate(Array.Empty<FieldReportChecklistItem>()));
        return rows;
    }

    // ─────────────────────────── yazı ───────────────────────────

    public async Task SaveAsync(FieldReport report, CancellationToken ct = default)
    {
        if (report is null) throw new ArgumentNullException(nameof(report));

        var scope = Wave3ScopeHelper.ToScope(report.TenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — sahə hesabatı yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        // Hesabat və bəndləri BİR tranzaksiyada: yarımçıq yazılmış audit «hamısı keçdi»
        // görüntüsü verərdi (bəndlər yazılmasa `AuditScore` null qalır).
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var cmd = new NpgsqlCommand(SaveReportSql, session.Connection, tx))
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = report.Id;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = report.TenantId;
            cmd.Parameters.Add("@type", NpgsqlDbType.Text).Value = report.ReportType;
            cmd.Parameters.Add("@category", NpgsqlDbType.Text).Value = report.Category;
            cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = report.StoreId;
            cmd.Parameters.Add("@reportedBy", NpgsqlDbType.Uuid).Value = report.ReportedBy;
            cmd.Parameters.Add("@detail", NpgsqlDbType.Text).Value = report.Detail;
            cmd.Parameters.Add("@photoRefs", NpgsqlDbType.Array | NpgsqlDbType.Text).Value =
                System.Linq.Enumerable.ToArray(report.PhotoRefs);
            cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = ToDb(report.Status);
            cmd.Parameters.Add("@resolvedBy", NpgsqlDbType.Uuid).Value = (object?)report.ResolvedBy ?? DBNull.Value;
            cmd.Parameters.Add("@resolvedAt", NpgsqlDbType.TimestampTz).Value = (object?)report.ResolvedAt ?? DBNull.Value;
            cmd.Parameters.Add("@resolutionNote", NpgsqlDbType.Text).Value = (object?)report.ResolutionNote ?? DBNull.Value;
            cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = report.CreatedAt;
            cmd.Parameters.Add("@updatedAt", NpgsqlDbType.TimestampTz).Value = report.UpdatedAt;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var item in report.Items)
        {
            await using var cmd = new NpgsqlCommand(SaveItemSql, session.Connection, tx);
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = item.Id;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = item.TenantId;
            cmd.Parameters.Add("@reportId", NpgsqlDbType.Uuid).Value = item.ReportId;
            cmd.Parameters.Add("@positionNo", NpgsqlDbType.Smallint).Value = (short)item.PositionNo;
            cmd.Parameters.Add("@itemText", NpgsqlDbType.Text).Value = item.ItemText;
            cmd.Parameters.Add("@passed", NpgsqlDbType.Boolean).Value = (object?)item.Passed ?? DBNull.Value;
            cmd.Parameters.Add("@isBlocking", NpgsqlDbType.Boolean).Value = item.IsBlocking;
            cmd.Parameters.Add("@photoRequired", NpgsqlDbType.Boolean).Value = item.PhotoRequired;
            cmd.Parameters.Add("@photoRef", NpgsqlDbType.Text).Value = (object?)item.PhotoRef ?? DBNull.Value;
            cmd.Parameters.Add("@note", NpgsqlDbType.Text).Value = (object?)item.Note ?? DBNull.Value;
            cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = item.CreatedAt;
            cmd.Parameters.Add("@updatedAt", NpgsqlDbType.TimestampTz).Value = item.UpdatedAt;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    // ─────────────────────────── xəritələmə ───────────────────────────

    /// <summary>
    /// DB status sətri ↔ domen enum-u. <b>Naməlum dəyər SÜKUTLA <c>Submitted</c>-ə çevrilmir</b>
    /// — sxem genişlənsə hesabat «yeni gəlmiş» kimi görünər və bağlanmış iş yenidən növbəyə
    /// düşərdi. Açıq istisna sxem sürüşməsini dərhal göstərir.
    /// </summary>
    internal static FieldReportStatus FromDb(string raw) => raw?.Trim().ToUpperInvariant() switch
    {
        "SUBMITTED" => FieldReportStatus.Submitted,
        "IN_PROGRESS" => FieldReportStatus.InProgress,
        "RESOLVED" => FieldReportStatus.Resolved,
        "DISMISSED" => FieldReportStatus.Dismissed,
        _ => throw new InvalidOperationException(
            $"`field_reports.status` üçün naməlum dəyər: '{raw}'."),
    };

    internal static string ToDb(FieldReportStatus status) => status switch
    {
        FieldReportStatus.Submitted => "SUBMITTED",
        FieldReportStatus.InProgress => "IN_PROGRESS",
        FieldReportStatus.Resolved => "RESOLVED",
        FieldReportStatus.Dismissed => "DISMISSED",
        _ => throw new InvalidOperationException($"Naməlum status: {status}"),
    };

    private static FieldReportRow ReadRow(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        TenantId: r.GetGuid(1),
        ReportType: r.GetString(2),
        Category: r.GetString(3),
        StoreId: r.GetGuid(4),
        ReportedBy: r.GetGuid(5),
        Detail: r.GetString(6),
        PhotoRefs: r.IsDBNull(7) ? Array.Empty<string>() : r.GetFieldValue<string[]>(7),
        Status: FromDb(r.GetString(8)),
        ResolvedBy: r.IsDBNull(9) ? null : r.GetGuid(9),
        ResolvedAt: r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10),
        ResolutionNote: r.IsDBNull(11) ? null : r.GetString(11),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(12),
        UpdatedAt: r.GetFieldValue<DateTimeOffset>(13));

    private static FieldReportChecklistItem ReadItem(NpgsqlDataReader r) => new(
        itemId: r.GetGuid(0),
        tenantId: r.GetGuid(1),
        reportId: r.GetGuid(2),
        positionNo: r.GetInt16(3),
        itemText: r.GetString(4),
        createdAt: r.GetFieldValue<DateTimeOffset>(10).ToUniversalTime(),
        updatedAt: r.GetFieldValue<DateTimeOffset>(11).ToUniversalTime(),
        passed: r.IsDBNull(5) ? null : r.GetBoolean(5),
        isBlocking: !r.IsDBNull(6) && r.GetBoolean(6),
        photoRequired: !r.IsDBNull(7) && r.GetBoolean(7),
        photoRef: r.IsDBNull(8) ? null : r.GetString(8),
        note: r.IsDBNull(9) ? null : r.GetString(9));

    /// <summary>
    /// Oxunmuş xam sətir. Aqreqat birbaşa qurulmur, çünki bəndlər AYRICA sorğudan gəlir və
    /// <see cref="FieldReport"/> konstruktoru onları hazır tələb edir.
    /// </summary>
    private sealed record FieldReportRow(
        Guid Id, Guid TenantId, string ReportType, string Category, Guid StoreId,
        Guid ReportedBy, string Detail, string[] PhotoRefs, FieldReportStatus Status,
        Guid? ResolvedBy, DateTimeOffset? ResolvedAt, string? ResolutionNote,
        DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
    {
        public FieldReport ToAggregate(IReadOnlyList<FieldReportChecklistItem> items) => new(
            reportId: Id, tenantId: TenantId, reportType: ReportType, category: Category,
            storeId: StoreId, reportedBy: ReportedBy, detail: Detail,
            // Aqreqat UTC tələb edir; Npgsql `timestamptz`-i lokal ofsetlə qaytara bilər.
            createdAt: CreatedAt.ToUniversalTime(), updatedAt: UpdatedAt.ToUniversalTime(),
            photoRefs: PhotoRefs, status: Status, items: items,
            resolvedBy: ResolvedBy, resolvedAt: ResolvedAt?.ToUniversalTime(),
            resolutionNote: ResolutionNote);
    }
}
