using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.BreakGlass;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC v2 Faza 5.4 — <see cref="IBreakGlassRepository"/>-nin Postgres implementasiyası.
///
/// <para>
/// <b>NİYƏ İNDİ YAZILDI:</b> bu portun <b>heç bir produksiya implementasiyası yox idi</b> —
/// yalnız iki test double-ı vardı və <c>BreakGlassUseCase</c> DI-da ümumiyyətlə qeydiyyatdan
/// keçməmişdi. Yəni «bütün adminlər kilidlənəndə fövqəladə giriş» mexanizmi — CLAUDE.md-də
/// sadalanan funksiya — tam işləməz vəziyyətdə idi.
/// </para>
///
/// <para>
/// <b>CANLI SXEM</b> (schema-snapshot ilə təsdiqlənib):
/// <code>
/// kompasos.break_glass_grants(
///     id uuid PK DEFAULT gen_random_uuid(), tenant_id uuid NOT NULL,
///     requested_by uuid NOT NULL, approved_by uuid NULL, reason text NOT NULL,
///     status text NOT NULL DEFAULT 'PENDING_APPROVAL',
///     requested_at timestamptz NOT NULL DEFAULT now(), approval_expires_at timestamptz NOT NULL,
///     approved_at, expires_at, revoked_at timestamptz NULL, revoked_by uuid NULL,
///     vendor_synced_at timestamptz NULL)
///
/// kompasos.break_glass_trustees(
///     id uuid PK, tenant_id uuid NOT NULL, employee_id uuid NOT NULL,
///     designated_by uuid NOT NULL, designated_at timestamptz NOT NULL DEFAULT now(),
///     is_active boolean NOT NULL DEFAULT true, revoked_by uuid NULL, revoked_at timestamptz NULL)
/// </code>
/// </para>
///
/// <para>
/// <b>DB CHECK-ləri domenlə ÜST-ÜSTƏ DÜŞÜR</b> — hər ikisi eyni invariantı qoruyur, yəni
/// biri sınsa digəri tutur (defence-in-depth):
/// <list type="bullet">
/// <item><c>char_length(trim(reason)) >= 10</c> ↔ <see cref="BreakGlassGrant.MinReasonLength"/></item>
/// <item><c>approved_by &lt;&gt; requested_by</c> ↔ aqreqatın «təsdiqləyən sorğu verən ola bilməz» qaydası</item>
/// <item>status-a görə sahə uzlaşması (PENDING → approved_* NULL; ACTIVE/EXPIRED/REVOKED → dolu)</item>
/// <item><c>is_active XOR revoked_at</c> ↔ <see cref="BreakGlassTrustee"/> konstruktorundakı yoxlama</item>
/// </list>
/// </para>
/// </summary>
public sealed class SupabaseBreakGlassRepository : IBreakGlassRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseBreakGlassRepository> _log;

    public SupabaseBreakGlassRepository(IConfigManager config, ILogger<SupabaseBreakGlassRepository> log)
    {
        _config = config;
        _log = log;
    }

    // ─────────────────────────── SQL ───────────────────────────
    //
    // Sabit kimi ayrılıb ki, sütun müqaviləsi DB olmadan da test edilə bilsin
    // (`SupabaseFineRepository` ilə eyni naxış).

    internal const string GrantColumns =
        @"SELECT g.id, g.tenant_id, g.requested_by, g.reason, g.requested_at,
                 g.approval_expires_at, g.status, g.approved_by, g.approved_at,
                 g.expires_at, g.revoked_by, g.revoked_at, g.vendor_synced_at
            FROM kompasos.break_glass_grants g";

    internal const string TrusteeColumns =
        @"SELECT t.id, t.tenant_id, t.employee_id, t.designated_by, t.designated_at,
                 t.is_active, t.revoked_by, t.revoked_at
            FROM kompasos.break_glass_trustees t";

    /// <summary>
    /// Aqreqat sətri UPSERT edilir. <c>requested_by</c>, <c>reason</c>, <c>requested_at</c> və
    /// <c>approval_expires_at</c> <b>ON CONFLICT-də YENİLƏNMİR</b>: onlar sorğunun DƏYİŞMƏZ
    /// faktlarıdır — sonradan yenidən yazılması «kim, nə üçün, nə vaxt istədi» sualını
    /// saxtalaşdıra bilərdi (audit-kritik, CLAUDE.md).
    /// </summary>
    internal const string SaveGrantSql =
        @"INSERT INTO kompasos.break_glass_grants
              (id, tenant_id, requested_by, reason, requested_at, approval_expires_at,
               status, approved_by, approved_at, expires_at, revoked_by, revoked_at, vendor_synced_at)
          VALUES (@id, @tenantId, @requestedBy, @reason, @requestedAt, @approvalExpiresAt,
                  @status, @approvedBy, @approvedAt, @expiresAt, @revokedBy, @revokedAt, @vendorSyncedAt)
          ON CONFLICT (id) DO UPDATE SET
              status           = EXCLUDED.status,
              approved_by      = EXCLUDED.approved_by,
              approved_at      = EXCLUDED.approved_at,
              expires_at       = EXCLUDED.expires_at,
              revoked_by       = EXCLUDED.revoked_by,
              revoked_at       = EXCLUDED.revoked_at,
              vendor_synced_at = EXCLUDED.vendor_synced_at";

    /// <summary><c>designated_by</c>/<c>designated_at</c> də dəyişməz faktdır — yenilənmir.</summary>
    internal const string SaveTrusteeSql =
        @"INSERT INTO kompasos.break_glass_trustees
              (id, tenant_id, employee_id, designated_by, designated_at, is_active, revoked_by, revoked_at)
          VALUES (@id, @tenantId, @employeeId, @designatedBy, @designatedAt, @isActive, @revokedBy, @revokedAt)
          ON CONFLICT (id) DO UPDATE SET
              is_active  = EXCLUDED.is_active,
              revoked_by = EXCLUDED.revoked_by,
              revoked_at = EXCLUDED.revoked_at";

    // ─────────────────────────── oxu ───────────────────────────

    public async Task<BreakGlassTrustee?> FindActiveTrusteeAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            TrusteeColumns + " WHERE t.tenant_id = @tenantId AND t.employee_id = @employeeId AND t.is_active", conn);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadTrustee(r) : null;
    }

    /// <summary>
    /// Aylıq tavan sayğacı. <b>Yalnız TƏSDİQLƏNMİŞ</b> sorğular sayılır — rədd edilmiş və ya
    /// cavabsız qalmış sorğu tavanı yeməməlidir, əks halda işçi bir dəfə səhvən sorğu göndərib
    /// həqiqi böhran anında bloklanardı.
    /// <para>
    /// <c>ACTIVE</c>, <c>EXPIRED</c> və <c>REVOKED</c> üçü də «təsdiqlənmiş» sayılır: hər üçündə
    /// <c>approved_at</c> doludur, yəni səlahiyyət FAKTİKİ olaraq verilib.
    /// </para>
    /// <para>
    /// Ay sərhədi <c>approved_at</c>-a görədir, <c>requested_at</c>-a görə DEYİL — tavan
    /// verilmiş səlahiyyəti ölçür, göndərilmiş sorğunu yox.
    /// </para>
    /// </summary>
    public async Task<int> CountApprovedGrantsInMonthAsync(
        Guid tenantId, Guid employeeId, int year, int month, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return 0;

        var from = new DateTimeOffset(year, month, 1, 0, 0, 0, TimeSpan.Zero);
        var to = from.AddMonths(1);

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT COUNT(*) FROM kompasos.break_glass_grants
               WHERE tenant_id = @tenantId AND requested_by = @employeeId
                 AND approved_at IS NOT NULL
                 AND approved_at >= @from AND approved_at < @to", conn);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@from", NpgsqlDbType.TimestampTz).Value = from;
        cmd.Parameters.Add("@to", NpgsqlDbType.TimestampTz).Value = to;

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    /// <summary>
    /// #61 — ekran siyahısı. <c>openOnly</c> süzgəci STATUSA görədir; müddəti keçmiş, lakin
    /// planlayıcı hələ <c>EXPIRED</c>-ə çevirməmiş sətir də «açıq» görünür — bu QƏSDƏNdir:
    /// admin məhz belə ilişmiş sətri görüb ləğv etməlidir.
    /// </summary>
    public async Task<IReadOnlyList<BreakGlassGrant>> ListGrantsAsync(
        Guid tenantId, bool openOnly = true, int limit = 100, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<BreakGlassGrant>();

        // Limit sərhədi SQL-ə deyil, koda qoyulur: mənfi/nəhəng dəyər sorğunu sındırardı.
        var safeLimit = limit is > 0 and <= 500 ? limit : 100;

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            GrantColumns +
            @" WHERE g.tenant_id = @tenantId
                 AND (@openOnly = false OR g.status IN ('PENDING_APPROVAL', 'ACTIVE'))
               ORDER BY g.requested_at DESC
               LIMIT " + safeLimit.ToString(System.Globalization.CultureInfo.InvariantCulture), conn);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@openOnly", NpgsqlDbType.Boolean).Value = openOnly;

        var rows = new List<BreakGlassGrant>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) rows.Add(ReadGrant(reader));
        return rows;
    }

    public async Task<IReadOnlyList<BreakGlassTrustee>> ListTrusteesAsync(
        Guid tenantId, bool activeOnly = true, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return Array.Empty<BreakGlassTrustee>();

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            TrusteeColumns +
            @" WHERE t.tenant_id = @tenantId
                 AND (@activeOnly = false OR t.is_active)
               ORDER BY t.designated_at DESC", conn);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@activeOnly", NpgsqlDbType.Boolean).Value = activeOnly;

        var rows = new List<BreakGlassTrustee>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) rows.Add(ReadTrustee(reader));
        return rows;
    }

    public async Task<BreakGlassGrant?> GetGrantAsync(Guid tenantId, Guid grantId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            GrantColumns + " WHERE g.id = @id AND g.tenant_id = @tenantId", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = grantId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadGrant(r) : null;
    }

    /// <summary>
    /// <b>Vaxt yoxlaması SQL-də DƏ var</b> (<c>expires_at &gt; @now</c>), yalnız statusa
    /// güvənilmir: planlayıcı gecikib <c>ACTIVE</c> sətri <c>EXPIRED</c>-ə çevirməyibsə,
    /// müddəti keçmiş səlahiyyət qaytarılmamalıdır. Aqreqatın
    /// <see cref="BreakGlassGrant.IsEffectiveAt"/> metodu ikinci qatdır.
    /// </summary>
    public async Task<BreakGlassGrant?> FindActiveGrantAsync(
        Guid tenantId, Guid employeeId, DateTimeOffset now, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            GrantColumns +
            @" WHERE g.tenant_id = @tenantId AND g.requested_by = @employeeId
                 AND g.status = 'ACTIVE' AND g.expires_at IS NOT NULL AND g.expires_at > @now
               ORDER BY g.expires_at DESC
               LIMIT 1", conn);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@now", NpgsqlDbType.TimestampTz).Value = now;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadGrant(r) : null;
    }

    // ─────────────────────────── yazı ───────────────────────────

    public async Task SaveGrantAsync(BreakGlassGrant grant, CancellationToken ct = default)
    {
        if (grant is null) throw new ArgumentNullException(nameof(grant));

        // Fail-closed: konfiqurasiya yoxdursa SÜKUTLA return etmək «fövqəladə giriş verildi»
        // görünüşü yaradardı, halbuki heç nə saxlanılmayıb — bu, təhlükəsizlik yoludur.
        var src = await GetSourceAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — fövqəladə giriş sətri saxlanmadı.");

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SaveGrantSql, conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = grant.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = grant.TenantId;
        cmd.Parameters.Add("@requestedBy", NpgsqlDbType.Uuid).Value = grant.RequestedBy;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = grant.Reason;
        cmd.Parameters.Add("@requestedAt", NpgsqlDbType.TimestampTz).Value = grant.RequestedAt;
        cmd.Parameters.Add("@approvalExpiresAt", NpgsqlDbType.TimestampTz).Value = grant.ApprovalExpiresAt;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = ToDbStatus(grant.Status);
        AddNullableUuid(cmd, "@approvedBy", grant.ApprovedBy);
        AddNullableTime(cmd, "@approvedAt", grant.ApprovedAt);
        AddNullableTime(cmd, "@expiresAt", grant.ExpiresAt);
        AddNullableUuid(cmd, "@revokedBy", grant.RevokedBy);
        AddNullableTime(cmd, "@revokedAt", grant.RevokedAt);
        AddNullableTime(cmd, "@vendorSyncedAt", grant.VendorSyncedAt);

        var rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (rows == 0)
            throw new InvalidOperationException("Fövqəladə giriş sətri yazılmadı (0 sətir).");

        _log.LogInformation(
            "BREAK_GLASS_SAVED grant={Grant} tenant={Tenant} status={Status}",
            grant.Id, grant.TenantId, grant.Status);
    }

    public async Task SaveTrusteeAsync(BreakGlassTrustee trustee, CancellationToken ct = default)
    {
        if (trustee is null) throw new ArgumentNullException(nameof(trustee));

        var src = await GetSourceAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — ehtiyat-admin sətri saxlanmadı.");

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SaveTrusteeSql, conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = trustee.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = trustee.TenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = trustee.EmployeeId;
        cmd.Parameters.Add("@designatedBy", NpgsqlDbType.Uuid).Value = trustee.DesignatedBy;
        cmd.Parameters.Add("@designatedAt", NpgsqlDbType.TimestampTz).Value = trustee.DesignatedAt;
        cmd.Parameters.Add("@isActive", NpgsqlDbType.Boolean).Value = trustee.IsActive;
        AddNullableUuid(cmd, "@revokedBy", trustee.RevokedBy);
        AddNullableTime(cmd, "@revokedAt", trustee.RevokedAt);

        var rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (rows == 0)
            throw new InvalidOperationException("Ehtiyat-admin sətri yazılmadı (0 sətir).");
    }

    // ─────────────────────────── mapping ───────────────────────────

    /// <summary>
    /// Enum → DB mətn. <c>break_glass_grants.status</c> CHECK yalnız beş dəyəri qəbul edir;
    /// naməlum enum üzvü SÜKUTLA yazılmır — istisna atılır, əks halda CHECK pozuntusu
    /// anlaşılmaz SQL xətası kimi çıxardı.
    /// </summary>
    internal static string ToDbStatus(BreakGlassStatus status) => status switch
    {
        BreakGlassStatus.PendingApproval => "PENDING_APPROVAL",
        BreakGlassStatus.Active => "ACTIVE",
        BreakGlassStatus.Expired => "EXPIRED",
        BreakGlassStatus.Rejected => "REJECTED",
        BreakGlassStatus.Revoked => "REVOKED",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Naməlum fövqəladə giriş statusu."),
    };

    internal static BreakGlassStatus FromDbStatus(string raw) => raw switch
    {
        "PENDING_APPROVAL" => BreakGlassStatus.PendingApproval,
        "ACTIVE" => BreakGlassStatus.Active,
        "EXPIRED" => BreakGlassStatus.Expired,
        "REJECTED" => BreakGlassStatus.Rejected,
        "REVOKED" => BreakGlassStatus.Revoked,
        _ => throw new InvalidOperationException(
            $"`break_glass_grants.status` naməlum dəyər daşıyır: «{raw}». Sxem CHECK-i ilə kod uzlaşmır."),
    };

    /// <summary>Sütun sırası <see cref="GrantColumns"/> ilə bağlıdır — ikisi birlikdə dəyişdirilməlidir.</summary>
    private static BreakGlassGrant ReadGrant(NpgsqlDataReader r) => BreakGlassGrant.Reconstitute(
        grantId: r.GetGuid(0),
        tenantId: r.GetGuid(1),
        requestedBy: r.GetGuid(2),
        reason: r.GetString(3),
        requestedAt: Utc(r.GetFieldValue<DateTimeOffset>(4)),
        approvalExpiresAt: Utc(r.GetFieldValue<DateTimeOffset>(5)),
        status: FromDbStatus(r.GetString(6)),
        approvedBy: r.IsDBNull(7) ? null : r.GetGuid(7),
        approvedAt: r.IsDBNull(8) ? null : Utc(r.GetFieldValue<DateTimeOffset>(8)),
        expiresAt: r.IsDBNull(9) ? null : Utc(r.GetFieldValue<DateTimeOffset>(9)),
        revokedBy: r.IsDBNull(10) ? null : r.GetGuid(10),
        revokedAt: r.IsDBNull(11) ? null : Utc(r.GetFieldValue<DateTimeOffset>(11)),
        vendorSyncedAt: r.IsDBNull(12) ? null : Utc(r.GetFieldValue<DateTimeOffset>(12)));

    /// <summary>Sütun sırası <see cref="TrusteeColumns"/> ilə bağlıdır.</summary>
    private static BreakGlassTrustee ReadTrustee(NpgsqlDataReader r) => new(
        trusteeId: r.GetGuid(0),
        tenantId: r.GetGuid(1),
        employeeId: r.GetGuid(2),
        designatedBy: r.GetGuid(3),
        designatedAt: Utc(r.GetFieldValue<DateTimeOffset>(4)),
        isActive: r.GetBoolean(5),
        revokedBy: r.IsDBNull(6) ? null : r.GetGuid(6),
        revokedAt: r.IsDBNull(7) ? null : Utc(r.GetFieldValue<DateTimeOffset>(7)));

    /// <summary>
    /// Domen UTC ofset TƏLƏB EDİR (<c>RequireUtc</c>) — Npgsql isə `timestamptz`-i lokal
    /// ofsetlə qaytara bilər. Çevirmə olmasa bərpa `ArgumentException` ilə sınardı.
    /// </summary>
    private static DateTimeOffset Utc(DateTimeOffset value) => value.ToUniversalTime();

    private static void AddNullableUuid(NpgsqlCommand cmd, string name, Guid? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Uuid).Value = value.HasValue ? value.Value : DBNull.Value;

    private static void AddNullableTime(NpgsqlCommand cmd, string name, DateTimeOffset? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.TimestampTz).Value = value.HasValue ? value.Value : (object)DBNull.Value;

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
            {
                _log.LogWarning("Postgres DSN yoxdur — fövqəladə giriş repozitoriyası işləmir.");
                return null;
            }
        return src;
    }
}
