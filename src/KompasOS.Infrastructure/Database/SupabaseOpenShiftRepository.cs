using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.OpenShifts;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 6 — <see cref="IOpenShiftRepository"/> → <c>kompasos.open_shift_postings</c>.
/// <para>
/// Kiosk «Açıq növbələr» kartı bu adapterdən qidalanır.
/// </para>
/// <para>
/// <b>«İlk basan qazanır» yarışının HƏQİQİ qapağı burdadır:</b> <see cref="TryClaimAsync"/>
/// şərti <c>UPDATE ... WHERE status = 'OPEN'</c> + rowcount-dur. Aqreqatdakı
/// <see cref="OpenShiftPosting.Claim"/> yalnız artıq qazanılmış nəticəni obyektə yazır —
/// iki paralel sorğunu ayıran şey DB sətrinin kilididir, tətbiq tərəfindəki heç bir kilid deyil
/// (çox-terminallı quraşdırmada proses daxilindəki <c>lock</c> heç nə qorumur).
/// </para>
/// <para>
/// <b><c>status</c> Postgres enum-u DEYİL</b>, <c>text</c> + CHECK-dir
/// (<c>open_shift_postings_status_check</c>) — ona görə cast yazılmır, sadə mətn müqayisəsi gedir.
/// </para>
/// </summary>
public sealed class SupabaseOpenShiftRepository : TenantScopedRepositoryBase, IOpenShiftRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseOpenShiftRepository> _log;

    public SupabaseOpenShiftRepository(IConfigManager config, ILogger<SupabaseOpenShiftRepository> log)
    {
        _config = config;
        _log = log;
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

    internal const string SelectColumns = @"
        SELECT p.id, p.tenant_id, p.store_id, p.shift_date, p.work_mode_id,
               p.status, p.posted_by, p.claimed_by, p.claimed_at,
               p.cancelled_by, p.cancelled_at, p.cancel_reason, p.created_at
        FROM kompasos.open_shift_postings p";

    /// <summary>Kiosk «Açıq növbələr» kartının sorğusu — forması testlə kilidlənir
    /// (tenant + mağaza massivi + tarix sərhədi, yalnız <c>OPEN</c>).</summary>
    internal static readonly string ListOpenSql = SelectColumns + @"
        WHERE p.store_id = ANY(@stores)
          AND p.shift_date >= @from
          AND p.status = 'OPEN'
          AND (@t::uuid IS NULL OR p.tenant_id = @t)
        ORDER BY p.shift_date, p.created_at";

    public async Task<OpenShiftPosting?> GetByIdAsync(
        Guid tenantId, Guid postingId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE p.id = @id AND (@t::uuid IS NULL OR p.tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = postingId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadPosting(r) : null;
    }

    /// <summary><c>uq_open_shift_one_open_per_slot</c> qismən unikal indeksinin sorğu güzgüsü —
    /// yazmadan ƏVVƏL eyni slotda açıq elan olub-olmadığını yoxlayır. Yarışın qapağı indeksin
    /// ÖZÜDÜR; bu metod yalnız istifadəçiyə mənalı mesaj vermək üçündür.</summary>
    public async Task<OpenShiftPosting?> FindOpenBySlotAsync(
        Guid tenantId, OpenShiftSlot slot, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE p.store_id = @store
                                 AND p.shift_date = @date
                                 AND p.work_mode_id = @mode
                                 AND p.status = 'OPEN'
                                 AND (@t::uuid IS NULL OR p.tenant_id = @t)
                               LIMIT 1", session.Connection);
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = slot.StoreId;
        cmd.Parameters.Add("@date", NpgsqlDbType.Date).Value = slot.ShiftDate;
        cmd.Parameters.Add("@mode", NpgsqlDbType.Uuid).Value = slot.WorkModeId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadPosting(r) : null;
    }

    /// <summary>
    /// Bazardakı açıq elanlar — <c>idx_open_shift_postings_open</c> qismən indeksinin dəqiq forması
    /// (<c>tenant_id, store_id, shift_date</c> + <c>status = 'OPEN'</c>).
    /// <para>
    /// <b>Mağaza siyahısı MƏCBURİDİR:</b> boş siyahı gələrsə sorğu ÜMUMİYYƏTLƏ göndərilmir və
    /// boş nəticə qayıdır — <c>store_id = ANY('{}')</c> heç nə qaytarardı, lakin süzgəci
    /// «hamısı» kimi oxumaq işçiyə başqa şəhərin növbəsini göstərərdi.
    /// </para>
    /// <para>
    /// <c>= ANY(@stores)</c> massiv PARAMETRİDİR — <c>IN (...)</c> siyahısı sətir birləşdirməklə
    /// qurulsaydı, bu, layihədə qadağan olunmuş dinamik SQL olardı.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<OpenShiftPosting>> ListOpenAsync(
        Guid tenantId, IReadOnlyCollection<Guid> storeIds, DateOnly fromDate, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var list = new List<OpenShiftPosting>();
        if (storeIds is null || storeIds.Count == 0) return list;

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            // Kiosk kartı bu istisnanı tutub SƏBƏBİ göstərir. Boş siyahı «açıq növbə yoxdur»
            // kimi oxunardı və işçi növbəni götürmək imkanını itirərdi.
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — açıq növbələr oxuna bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListOpenSql, session.Connection);
        cmd.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = storeIds.ToArray();
        cmd.Parameters.Add("@from", NpgsqlDbType.Date).Value = fromDate;
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadPosting(r));
        return list;
    }

    /// <summary>
    /// Şərti UPDATE — YARIŞIN QALİBİNİ DB seçir. <c>WHERE status = 'OPEN'</c> olmasaydı iki
    /// paralel çağırış eyni elanı «tuta» bilər və hər ikisi uğur qaytarardı; rowcount = 0
    /// uduzan tərəfin cavabıdır.
    /// <para>
    /// <c>uq_open_shift_one_claim_per_employee_day</c> ikinci qatdır: eyni işçi eyni günə iki
    /// növbə tuta bilməz. Pozuntu <c>23505</c> ilə YUXARI ÖTÜRÜLÜR (udulmur) — səbəb
    /// «başqası qabaqladı» deyil, «sən artıq o gün üçün növbə götürmüsən»dir və bu iki halı
    /// eyni <c>false</c>-a yığmaq istifadəçiyə yanlış izah verərdi.
    /// </para>
    /// </summary>
    public async Task<bool> TryClaimAsync(
        Guid tenantId, Guid postingId, Guid employeeId, DateTimeOffset claimedAt,
        CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — açıq növbə tutula bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        // `posted_by <> @e` — «elanı açan onu özü tuta bilməz» qaydasının İKİNCİ qatı
        // (CLAUDE.md §5: hər qayda iki yerdə). ƏSAS qapı use-case-dədir və orada rədd
        // ayrıca `SelfClaimForbidden` kodu ilə izah olunur; burada rowcount=0 «başqası
        // qabaqladı» ilə qarışardı, ona görə bu sətir yalnız yarış müdafiəsidir.
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.open_shift_postings
               SET status     = 'CLAIMED',
                   claimed_by = @e,
                   claimed_at = @at,
                   updated_at = now()
             WHERE id = @id
               AND status = 'OPEN'
               AND (posted_by IS NULL OR posted_by <> @e)
               AND (@t::uuid IS NULL OR tenant_id = @t)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = postingId;
        cmd.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = claimedAt;
        AddTenant(cmd, scope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected == 0)
            _log.LogInformation(
                "OPEN_SHIFT_CLAIM_LOST posting={Posting} emp={Emp} — elan artıq açıq deyil.",
                postingId, employeeId);
        return affected > 0;
    }

    /// <summary>
    /// <c>INSERT ... ON CONFLICT (id) DO UPDATE</c>. <c>store_id</c>/<c>shift_date</c>/
    /// <c>work_mode_id</c> (yəni SLOT) yenilənmir: slotu dəyişmək YENİ elandır — köhnəsinə
    /// baxmış işçilər başqa növbəyə yönləndirilmiş olardı.
    /// </summary>
    public async Task SaveAsync(OpenShiftPosting posting, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(posting);
        var scope = Wave3ScopeHelper.ToScope(posting.TenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, posting.TenantId, "open_shift.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — açıq növbə elanı yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.open_shift_postings
                (id, tenant_id, store_id, shift_date, work_mode_id, status,
                 posted_by, claimed_by, claimed_at, cancelled_by, cancelled_at,
                 cancel_reason, created_at, updated_at)
            VALUES
                (@id, @t, @store, @date, @mode, @status,
                 @postedBy, @claimedBy, @claimedAt, @cancelledBy, @cancelledAt,
                 @cancelReason, @createdAt, now())
            ON CONFLICT (id) DO UPDATE SET
                status        = EXCLUDED.status,
                claimed_by    = EXCLUDED.claimed_by,
                claimed_at    = EXCLUDED.claimed_at,
                cancelled_by  = EXCLUDED.cancelled_by,
                cancelled_at  = EXCLUDED.cancelled_at,
                cancel_reason = EXCLUDED.cancel_reason,
                updated_at    = now()", session.Connection);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = posting.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = posting.TenantId;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = posting.Slot.StoreId;
        cmd.Parameters.Add("@date", NpgsqlDbType.Date).Value = posting.Slot.ShiftDate;
        cmd.Parameters.Add("@mode", NpgsqlDbType.Uuid).Value = posting.Slot.WorkModeId;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(posting.Status);
        cmd.Parameters.Add("@postedBy", NpgsqlDbType.Uuid).Value = (object?)posting.PostedBy ?? DBNull.Value;
        cmd.Parameters.Add("@claimedBy", NpgsqlDbType.Uuid).Value = (object?)posting.ClaimedBy ?? DBNull.Value;
        cmd.Parameters.Add("@claimedAt", NpgsqlDbType.TimestampTz).Value = (object?)posting.ClaimedAt ?? DBNull.Value;
        cmd.Parameters.Add("@cancelledBy", NpgsqlDbType.Uuid).Value = (object?)posting.CancelledBy ?? DBNull.Value;
        cmd.Parameters.Add("@cancelledAt", NpgsqlDbType.TimestampTz).Value = (object?)posting.CancelledAt ?? DBNull.Value;
        cmd.Parameters.Add("@cancelReason", NpgsqlDbType.Text).Value = (object?)posting.CancelReason ?? DBNull.Value;
        cmd.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = posting.CreatedAt;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Tarixi KEÇMİŞ açıq elanlar (planlaşdırılmış bağlama işi üçün).
    /// Bugünkü slot səhər hələ tutula bilər — ona görə şərt <c>&lt;</c>-dir, <c>&lt;=</c> deyil
    /// (<see cref="OpenShiftPosting.Expire"/> ilə eyni sərhəd).</summary>
    public async Task<IReadOnlyList<OpenShiftPosting>> ListExpiredOpenAsync(
        Guid tenantId, DateTimeOffset now, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var list = new List<OpenShiftPosting>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + @" WHERE p.status = 'OPEN'
                                 AND p.shift_date < @today
                                 AND (@t::uuid IS NULL OR p.tenant_id = @t)
                               ORDER BY p.shift_date", session.Connection);
        cmd.Parameters.Add("@today", NpgsqlDbType.Date).Value = DateOnly.FromDateTime(now.UtcDateTime);
        AddTenant(cmd, scope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadPosting(r));
        return list;
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    private static OpenShiftPosting ReadPosting(NpgsqlDataReader r) =>
        OpenShiftPosting.Reconstitute(
            postingId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            slot: new OpenShiftSlot(r.GetGuid(2), r.GetFieldValue<DateOnly>(3), r.GetGuid(4)),
            postedBy: r.IsDBNull(6) ? null : r.GetGuid(6),
            createdAt: r.GetFieldValue<DateTimeOffset>(12).ToUniversalTime(),
            status: StatusFromDb(r.GetString(5)),
            claimedBy: r.IsDBNull(7) ? null : r.GetGuid(7),
            claimedAt: r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8).ToUniversalTime(),
            cancelledBy: r.IsDBNull(9) ? null : r.GetGuid(9),
            cancelledAt: r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10).ToUniversalTime(),
            cancelReason: r.IsDBNull(11) ? null : r.GetString(11));

    private static string StatusToDb(OpenShiftStatus s) => s switch
    {
        OpenShiftStatus.Open => "OPEN",
        OpenShiftStatus.Claimed => "CLAIMED",
        OpenShiftStatus.Cancelled => "CANCELLED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum açıq növbə statusu."),
    };

    private static OpenShiftStatus StatusFromDb(string s) => s switch
    {
        "OPEN" => OpenShiftStatus.Open,
        "CLAIMED" => OpenShiftStatus.Claimed,
        "CANCELLED" => OpenShiftStatus.Cancelled,
        _ => throw new NotSupportedException($"Naməlum açıq növbə statusu DB-dən gəldi: {s}"),
    };
}
