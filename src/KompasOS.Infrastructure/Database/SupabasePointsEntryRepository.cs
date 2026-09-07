using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 6 — <see cref="IPointsEntryRepository"/> → <c>kompasos.points_ledger</c>
/// (+ <c>points_appeals</c>, <c>rewards</c>, <c>reward_redemptions</c>).
/// <para>
/// Kiosk «Xal Balansım» kartı <see cref="GetCardSummaryAsync"/>-dən qidalanır.
/// </para>
/// <para>
/// <b>Ledger APPEND-ONLY-dır:</b> fiziki UPDATE yalnız status/düzəliş sahələrinə toxunur,
/// sətir SİLİNMİR (bölmə 6). Balans «bütün sətirlərin cəmi» deyil, CARİ DÖVRÜN cəmidir —
/// 6 aylıq sıfırlanma məhz belə işləyir (<see cref="PointsPeriod"/>).
/// </para>
/// <para>
/// <b>Sxemdə olmayan sahələr (<c>confidence</c>, <c>gross_amount</c>, etiraz pəncərəsi)
/// UYDURULMUR</b> — <see cref="PointsEntry.Reconstitute"/> Python <c>_hydrate</c> ilə eyni
/// defoltları qoyur, ona görə hər iki port eyni bazadan eyni obyekti bərpa edir.
/// </para>
/// </summary>
public sealed class SupabasePointsEntryRepository : TenantScopedRepositoryBase, IPointsEntryRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePointsEntryRepository> _log;

    public SupabasePointsEntryRepository(IConfigManager config, ILogger<SupabasePointsEntryRepository> log)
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

    /// <summary><c>store_id</c> <c>sales_transactions</c>-dan gəlir — <c>points_ledger</c>-də belə
    /// sütun YOXDUR və əlavə edilmir: xal həmişə bir satışdan doğur, mağaza isə satışın faktıdır
    /// (Python <c>PostgresSalesPointsRepository._SELECT</c> ilə eyni JOIN).</summary>
    internal const string SelectColumns = @"
        SELECT l.id, l.tenant_id, l.employee_id, l.delta_points, l.reason,
               l.source_transaction_id, l.period_start, l.status::text,
               l.corrected_by, l.corrected_at, l.created_at,
               a.status::text   AS appeal_status,
               a.reason         AS appeal_reason,
               a.created_at     AS appeal_created_at,
               a.decision_note  AS appeal_decision_note,
               a.decided_at     AS appeal_decided_at,
               s.store_id       AS store_id
        FROM kompasos.points_ledger l
        LEFT JOIN kompasos.points_appeals a ON a.ledger_id = l.id
        LEFT JOIN kompasos.sales_transactions s ON s.id = l.source_transaction_id";

    /// <summary>
    /// Kart üçün TƏK aqreqat sorğu: qazanılan (cari dövr) − bloklanmış (mükafat sorğuları),
    /// bu ayın deltası və «növbəti mükafat»ın qiyməti.
    /// <para>
    /// <b>Bir sorğu, üç rəqəm:</b> ayrı-ayrı sorğular üç gediş-gəliş və ARALARINDA yazılan
    /// yeni sətirdən doğan tutarsızlıq demək olardı (balans bir andan, delta başqa andan).
    /// </para>
    /// <para>
    /// <b><c>GREATEST(..., 0)</c> Python-un «held &gt; earned» məhdudlaşdırmasının güzgüsüdür:</b>
    /// kataloq qiyməti sorğu göndərildikdən SONRA qalxsa bloklanmış cəm qazanılandan çox
    /// görünə bilər. Mənfi balans göstərmək əvəzinə 0-a məhdudlaşdırılır.
    /// </para>
    /// <para>
    /// <b>«Növbəti mükafat» = balansı hələ ÇATMAYAN ən UCUZ mükafat</b>; hamısı əlçatandırsa
    /// ən BAHALI (<c>COALESCE(MIN(...), MAX(...))</c>) — ölçən 100% dolu görünsün. Kataloq
    /// boşdursa hər iki alt-sorğu <c>NULL</c> verir və nəticə <c>null</c> qalır: sıfır
    /// YAZILMIR, çünki «0 xal qalıb» mövcud olmayan hədəfin tutulduğunu deyərdi.
    /// </para>
    /// <para>
    /// <b>Ay sərhədləri UTC-dir</b> və C# tərəfdə <paramref name="monthStart"/>-dan törəyir —
    /// SQL-də <c>+ INTERVAL '1 month'</c> yazılsaydı sərhəd sessiya saat qurşağından asılı olardı
    /// və eyni işçi iki terminalda fərqli «bu ay» rəqəmi görə bilərdi.
    /// </para>
    /// </summary>
    public async Task<PointsCardSummary> GetCardSummaryAsync(
        TenantScope tenantScope, Guid employeeId,
        DateOnly periodStart, DateOnly monthStart,
        CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — xal balansı oxuna bilmədi.");

        var monthStartUtc = new DateTimeOffset(monthStart.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var nextMonthUtc = monthStartUtc.AddMonths(1);

        // Dövrün sonu ÇAĞIRANDAN gəlmir — `periodStart`-dan törəyir, belədə port imzası
        // sabit qalır və «dövr» anlayışının yeganə mənbəyi `PointsPeriod` olur.
        var period = KompasOS.Core.Domain.SalesPoints.PointsPeriod.Containing(periodStart);
        var periodStartUtc = new DateTimeOffset(period.Start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var periodEndUtc = new DateTimeOffset(period.End.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(CardSummarySql, session.Connection);
        cmd.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@periodStart", NpgsqlDbType.Date).Value = periodStart;
        cmd.Parameters.Add("@periodStartUtc", NpgsqlDbType.TimestampTz).Value = periodStartUtc;
        cmd.Parameters.Add("@periodEndUtc", NpgsqlDbType.TimestampTz).Value = periodEndUtc;
        cmd.Parameters.Add("@monthStart", NpgsqlDbType.TimestampTz).Value = monthStartUtc;
        cmd.Parameters.Add("@nextMonth", NpgsqlDbType.TimestampTz).Value = nextMonthUtc;
        AddTenant(cmd, tenantScope);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
            // `CROSS JOIN` üzərindəki aqreqat sorğu HƏMİŞƏ bir sətir qaytarır; sətir yoxdursa
            // sorğunun forması pozulub — sükutla sıfır göstərməkdənsə açıq deyilir.
            throw new InvalidOperationException(
                "Xal balansı sorğusu sətir qaytarmadı — sorğu forması gözlənilməzdir.");

        return new PointsCardSummary(
            AvailablePoints: r.GetInt32(0),
            MonthlyDelta: r.GetInt32(1),
            NextRewardCost: r.IsDBNull(2) ? null : r.GetInt32(2));
    }

    /// <summary>
    /// K-17 — işçinin CARİ DÖVRDƏKİ öz xal sətirləri («Xal detalı» üçün).
    /// <para>
    /// <b>Mövcud <see cref="SelectColumns"/> və <c>ReadEntry</c> təkrar işlədilir</b> — ayrıca
    /// sorğu/mapper yazmaq iki yerdə saxlanılan sütun sırası demək olardı və biri dəyişəndə
    /// digəri sükutla səhv sahəni oxuyardı.
    /// </para>
    /// <para>
    /// <c>ORDER BY created_at DESC</c>: işçi ən əvvəl SON dəyişikliyi görməlidir — «bu xal
    /// haradan gəldi?» sualı adətən sonuncu sətrə aiddir.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<PointsEntry>> ListForEmployeeAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly periodStart, int limit,
        CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — xal detalı oxuna bilmədi.");

        // Sərhədsiz sorğu kiosk ekranını bloklaya bilər; çağıranın verdiyi hədd sıxılır.
        var safeLimit = limit is > 0 and <= 200 ? limit : 50;

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListForEmployeeSql, session.Connection);
        cmd.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@periodStart", NpgsqlDbType.Date).Value = periodStart;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = safeLimit;
        AddTenant(cmd, tenantScope);

        var rows = new List<PointsEntry>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) rows.Add(ReadEntry(r));
        return rows;
    }

    internal const string ListForEmployeeSql = SelectColumns + @"
         WHERE l.employee_id = @employee
           AND l.period_start = @periodStart
           AND (@t::uuid IS NULL OR l.tenant_id = @t)
         ORDER BY l.created_at DESC
         LIMIT @limit";

    /// <summary><c>::int</c> cast-ları QƏSDƏNDİR: <c>SUM(integer)</c> Postgres-də
    /// <c>bigint</c> qaytarır və oxu tərəfi <c>GetInt32</c> ilə tip xətası verərdi.
    ///
    /// <para>
    /// <b><c>held</c> CTE-si CARİ DÖVRƏ süzülür.</b> Əvvəl süzgəc yox idi, halbuki
    /// <c>earned</c> <c>period_start = @periodStart</c> ilə süzülürdü. <c>FULFILLED</c>
    /// terminal statusdur və sətir əbədi qalır, yəni köhnə dövrlərdə xərclənmiş xallar hər
    /// yeni dövrdə yenidən çıxılırdı: 6 aylıq sıfırlanmadan sonra işçinin balansı
    /// <c>GREATEST(earned - held, 0)</c> səbəbindən 0-da ilişirdi və mükafat sistemi
    /// köhnə istifadəçilər üçün ölürdü. Aralıq YARI-AÇIQdır — <c>PointsPeriod</c>-un
    /// <c>[Start, End)</c> müqaviləsi ilə eyni.
    /// </para>
    /// </summary>
    internal const string CardSummarySql = @"
        WITH ledger AS (
            SELECT
                COALESCE(SUM(l.delta_points) FILTER (WHERE l.period_start = @periodStart), 0) AS earned,
                COALESCE(SUM(l.delta_points) FILTER (
                    WHERE l.created_at >= @monthStart AND l.created_at < @nextMonth), 0) AS monthly
              FROM kompasos.points_ledger l
             WHERE l.employee_id = @employee
               AND l.status <> 'REVERSED'
               AND (@t::uuid IS NULL OR l.tenant_id = @t)
        ),
        held AS (
            SELECT COALESCE(SUM(rr.points_spent), 0) AS held
              FROM kompasos.reward_redemptions rr
             WHERE rr.employee_id = @employee
               AND rr.status IN ('REQUESTED', 'APPROVED', 'FULFILLED')
               AND rr.created_at >= @periodStartUtc
               AND rr.created_at <  @periodEndUtc
               AND (@t::uuid IS NULL OR rr.tenant_id = @t)
        ),
        balance AS (
            SELECT GREATEST(l.earned - h.held, 0)::int AS available,
                   l.monthly::int                      AS monthly
              FROM ledger l CROSS JOIN held h
        )
        SELECT b.available,
               b.monthly,
               COALESCE(
                   (SELECT MIN(rw.cost_points) FROM kompasos.rewards rw
                     WHERE rw.is_active
                       AND rw.cost_points > b.available
                       AND (@t::uuid IS NULL OR rw.tenant_id = @t)),
                   (SELECT MAX(rw.cost_points) FROM kompasos.rewards rw
                     WHERE rw.is_active
                       AND (@t::uuid IS NULL OR rw.tenant_id = @t))
               ) AS next_reward_cost
          FROM balance b";

    public async Task<PointsEntry?> GetByIdAsync(Guid tenantId, Guid entryId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE l.id = @id AND (@t::uuid IS NULL OR l.tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = entryId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadEntry(r) : null;
    }

    /// <summary>
    /// Ledger sətri + (varsa) etiraz sətri BİR tranzaksiyada.
    /// <para>
    /// <c>period_start</c> <see cref="PointsPeriod.Containing"/> ilə xalın VERİLDİYİ gündən
    /// hesablanır, <c>now()</c>-dan yox: gec yazılan sətir öz dövrünə düşməlidir, əks halda
    /// 1 iyul gecəsi yazılan iyun xalı yeni dövrə sürüşərdi.
    /// </para>
    /// <para>
    /// <c>delta_points</c> və <c>created_at</c> ON CONFLICT-də YENİLƏNMİR — orijinal əməliyyat
    /// qeydi dəyişməzdir (bölmə 6); düzəliş yalnız <c>status</c>/<c>corrected_*</c> üzərindən gedir.
    /// </para>
    /// </summary>
    public async Task SaveAsync(PointsEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var scope = Wave3ScopeHelper.ToScope(entry.TenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, entry.TenantId, "points_entry.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — xal sətri yazıla bilmədi.");

        var periodStart = PointsPeriod.Containing(DateOnly.FromDateTime(entry.AwardedAt.UtcDateTime)).Start;

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var ledger = new NpgsqlCommand(@"
            INSERT INTO kompasos.points_ledger
                (id, tenant_id, employee_id, delta_points, reason, source_transaction_id,
                 period_start, status, corrected_by, corrected_at, created_at)
            VALUES
                (@id, @t, @e, @points, @reason, @tx,
                 @period, @status::kompasos.points_entry_status, @correctedBy, @correctedAt, @createdAt)
            ON CONFLICT (id) DO UPDATE SET
                delta_points = EXCLUDED.delta_points,
                status       = EXCLUDED.status,
                corrected_by = EXCLUDED.corrected_by,
                corrected_at = EXCLUDED.corrected_at", session.Connection, tx))
        {
            ledger.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = entry.Id;
            ledger.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = entry.TenantId;
            ledger.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = entry.EmployeeId;
            ledger.Parameters.Add("@points", NpgsqlDbType.Integer).Value = entry.Points;
            ledger.Parameters.Add("@reason", NpgsqlDbType.Text).Value =
                entry.DecisionReason ?? $"Satış xalı ({entry.Confidence})";
            ledger.Parameters.Add("@tx", NpgsqlDbType.Uuid).Value =
                (object?)entry.SalesTransactionId ?? DBNull.Value;
            ledger.Parameters.Add("@period", NpgsqlDbType.Date).Value = periodStart;
            ledger.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(entry.Status);
            ledger.Parameters.Add("@correctedBy", NpgsqlDbType.Uuid).Value =
                (object?)entry.DecidedBy ?? DBNull.Value;
            ledger.Parameters.Add("@correctedAt", NpgsqlDbType.TimestampTz).Value =
                (object?)entry.DecidedAt ?? DBNull.Value;
            ledger.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = entry.AwardedAt;
            await ledger.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Etiraz sətri YALNIZ etiraz AÇILDIQDA yaranır — «etirazsız» hal üçün boş sətir
        // yazmaq etiraz saylarını yalanlaşdırardı (Python `_save_appeal` ilə eyni qapı).
        if (entry.AppealStatus is PointsAppealStatus appealStatus && entry.DisputedAt is DateTimeOffset disputedAt)
        {
            await using var appeal = new NpgsqlCommand(@"
                INSERT INTO kompasos.points_appeals
                    (id, tenant_id, ledger_id, employee_id, reason, status,
                     window_closes_at, decided_by, decision_note, decided_at, created_at)
                VALUES
                    (gen_random_uuid(), @t, @ledger, @e, @reason, @status::kompasos.appeal_status,
                     @closesAt, @decidedBy, @note, @decidedAt, @createdAt)
                ON CONFLICT (ledger_id) DO UPDATE SET
                    status        = EXCLUDED.status,
                    decided_by    = EXCLUDED.decided_by,
                    decision_note = EXCLUDED.decision_note,
                    decided_at    = EXCLUDED.decided_at", session.Connection, tx);
            appeal.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = entry.TenantId;
            appeal.Parameters.Add("@ledger", NpgsqlDbType.Uuid).Value = entry.Id;
            appeal.Parameters.Add("@e", NpgsqlDbType.Uuid).Value = entry.EmployeeId;
            appeal.Parameters.Add("@reason", NpgsqlDbType.Text).Value = entry.DisputeReason ?? string.Empty;
            appeal.Parameters.Add("@status", NpgsqlDbType.Text).Value = AppealStatusToDb(appealStatus);
            appeal.Parameters.Add("@closesAt", NpgsqlDbType.TimestampTz).Value = entry.DisputeWindowClosesAt;
            appeal.Parameters.Add("@decidedBy", NpgsqlDbType.Uuid).Value = (object?)entry.DecidedBy ?? DBNull.Value;
            appeal.Parameters.Add("@note", NpgsqlDbType.Text).Value = (object?)entry.DecisionReason ?? DBNull.Value;
            appeal.Parameters.Add("@decidedAt", NpgsqlDbType.TimestampTz).Value = (object?)entry.DecidedAt ?? DBNull.Value;
            appeal.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = disputedAt;
            await appeal.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    /// <summary><c>store_id</c> NULL ola bilər (satış sətri silinib və ya xal əl ilə verilib) —
    /// domendə sahə <see cref="Guid"/>-dir, ona görə <see cref="Guid.Empty"/> qoyulur.
    /// Uydurma mağaza SEÇİLMİR.</summary>
    private static PointsEntry ReadEntry(NpgsqlDataReader r) =>
        PointsEntry.Reconstitute(
            entryId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            employeeId: r.GetGuid(2),
            storeId: r.IsDBNull(16) ? Guid.Empty : r.GetGuid(16),
            points: r.GetInt32(3),
            awardedAt: r.GetFieldValue<DateTimeOffset>(10).ToUniversalTime(),
            status: StatusFromDb(r.GetString(7)),
            salesTransactionId: r.IsDBNull(5) ? null : r.GetGuid(5),
            appealStatus: r.IsDBNull(11) ? null : AppealStatusFromDb(r.GetString(11)),
            disputeReason: r.IsDBNull(12) ? null : r.GetString(12),
            disputedAt: r.IsDBNull(13) ? null : r.GetFieldValue<DateTimeOffset>(13).ToUniversalTime(),
            decidedBy: r.IsDBNull(8) ? null : r.GetGuid(8),
            // Python ilə eyni sıra: ledger düzəlişi varsa o, yoxdursa etiraz qərarının anı.
            decidedAt: r.IsDBNull(9)
                ? (r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15).ToUniversalTime())
                : r.GetFieldValue<DateTimeOffset>(9).ToUniversalTime(),
            decisionReason: r.IsDBNull(14) ? null : r.GetString(14));

    private static string StatusToDb(PointsEntryStatus s) => s switch
    {
        PointsEntryStatus.Active => "ACTIVE",
        PointsEntryStatus.Corrected => "CORRECTED",
        PointsEntryStatus.Reversed => "REVERSED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum xal statusu."),
    };

    private static PointsEntryStatus StatusFromDb(string s) => s switch
    {
        "ACTIVE" => PointsEntryStatus.Active,
        "CORRECTED" => PointsEntryStatus.Corrected,
        "REVERSED" => PointsEntryStatus.Reversed,
        _ => throw new NotSupportedException($"Naməlum xal statusu DB-dən gəldi: {s}"),
    };

    private static string AppealStatusToDb(PointsAppealStatus s) => s switch
    {
        PointsAppealStatus.Pending => "PENDING",
        PointsAppealStatus.Approved => "APPROVED",
        PointsAppealStatus.Rejected => "REJECTED",
        PointsAppealStatus.Expired => "EXPIRED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum xal etirazı statusu."),
    };

    private static PointsAppealStatus AppealStatusFromDb(string s) => s switch
    {
        "PENDING" => PointsAppealStatus.Pending,
        "APPROVED" => PointsAppealStatus.Approved,
        "REJECTED" => PointsAppealStatus.Rejected,
        "EXPIRED" => PointsAppealStatus.Expired,
        _ => throw new NotSupportedException($"Naməlum xal etirazı statusu DB-dən gəldi: {s}"),
    };
}
