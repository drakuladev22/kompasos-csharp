using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Aylıq satış xalı mənbəyi — 1C satışları (<c>sales_transactions</c>) + artıq verilmiş aylıq
/// xallar (<c>points_ledger</c>).
///
/// <para>
/// <b>Hansı satış sayılır:</b> işçiyə bağlanmış VƏ «Şübhəli satışlar» növbəsində OLMAYAN sənəd
/// (<see cref="SupabaseSalesReviewQueueRepository.ReviewQueuePredicate"/>-in inkarı). Aşağı əminlikli
/// uyğunlaşma operator təsdiqləyənə qədər xal vermir — səhv satıcıya yazılmış sənəd başqasının
/// hədiyyəsinə çevrilməsin. Növbədə təsdiqlənən kimi cəmə düşür, növbəti təsdiq onu delta ilə yazır.
/// </para>
///
/// <para>
/// <b>Ay sərhədi TARİXLƏ</b> (<c>transaction_date</c> — 1C sənədinin öz günü) və yarı-açıqdır:
/// <c>[ayın 1-i, növbəti ayın 1-i)</c>. Saat qurşağı sualı yoxdur, çünki sütun <c>date</c>-dir.
/// </para>
///
/// <para>
/// <b>Artıq verilmiş xal</b> səbəb başlığı ilə tapılır (<see cref="MonthlySalesPoints.ReasonPrefix"/>).
/// <c>LIKE</c> yazılmır: <c>left(reason, length(@prefix)) = @prefix</c> — başlıqdakı simvol heç vaxt
/// joker kimi oxunmur.
/// </para>
/// </summary>
public sealed class SupabaseMonthlySalesPointsSource : TenantScopedRepositoryBase, IMonthlySalesPointsSource
{
    private readonly IConfigManager _config;

    public SupabaseMonthlySalesPointsSource(IConfigManager config)
        => _config = config ?? throw new ArgumentNullException(nameof(config));

    /// <summary>Xal verən satış — işçiyə bağlı və baxış növbəsindən çıxmış.</summary>
    internal const string CountsForPoints =
        "st.employee_id IS NOT NULL AND NOT (st.matched_at IS NULL AND st.confidence IN ('UNASSIGNED', 'LOW_CONFIDENCE_MATCH'))";

    internal const string ListSql = @"
        WITH sales AS (
            SELECT st.employee_id, SUM(st.gross_amount) AS total, COUNT(*)::int AS n
              FROM kompasos.sales_transactions st
             WHERE (@t::uuid IS NULL OR st.tenant_id = @t)
               AND st.transaction_date >= @from AND st.transaction_date < @to
               AND " + CountsForPoints + @"
             GROUP BY st.employee_id
        ),
        awarded AS (
            SELECT l.employee_id, SUM(l.delta_points)::int AS pts
              FROM kompasos.points_ledger l
             WHERE (@t::uuid IS NULL OR l.tenant_id = @t)
               AND l.period_start = @from
               AND l.status <> 'REVERSED'
               AND left(l.reason, length(@prefix)) = @prefix
             GROUP BY l.employee_id
        ),
        ids AS (
            SELECT employee_id FROM sales
            UNION
            SELECT employee_id FROM awarded
        )
        SELECT e.id,
               COALESCE(TRIM(e.first_name || ' ' || e.last_name), ''),
               e.store_id, s.name,
               COALESCE(sa.total, 0), COALESCE(sa.n, 0), COALESCE(aw.pts, 0)
          FROM ids
          JOIN kompasos.employees e ON e.id = ids.employee_id
          LEFT JOIN kompasos.stores s ON s.id = e.store_id
          LEFT JOIN sales   sa ON sa.employee_id = ids.employee_id
          LEFT JOIN awarded aw ON aw.employee_id = ids.employee_id
         WHERE (@t::uuid IS NULL OR e.tenant_id = @t)";

    internal const string ReviewQueueSql = @"
        SELECT COUNT(*)::int, COALESCE(SUM(st.gross_amount), 0)
          FROM kompasos.sales_transactions st
         WHERE (@t::uuid IS NULL OR st.tenant_id = @t)
           AND st.transaction_date >= @from AND st.transaction_date < @to
           AND NOT (" + CountsForPoints + ")";

    /// <summary>İşçi+ay üzrə kilid — iki təsdiqləyən eyni anda eyni işçiyə yazmasın.</summary>
    internal const string AwardLockSql =
        "SELECT pg_advisory_xact_lock(hashtext('sales_month:' || @employee::text || ':' || @prefix))";

    internal const string AlreadyAwardedSql = @"
        SELECT COALESCE(SUM(l.delta_points), 0)::int
          FROM kompasos.points_ledger l
         WHERE l.tenant_id = @tenant
           AND l.employee_id = @employee
           AND l.period_start = @from
           AND l.status <> 'REVERSED'
           AND left(l.reason, length(@prefix)) = @prefix";

    /// <summary><c>created_at</c> yazılmır — <c>DEFAULT now()</c> server vaxtıdır (TIME-1).</summary>
    internal const string InsertSql = @"
        INSERT INTO kompasos.points_ledger
            (tenant_id, employee_id, delta_points, reason, source_transaction_id, period_start, status)
        VALUES (@tenant, @employee, @points, @reason, NULL, @from, 'ACTIVE'::kompasos.points_entry_status)";

    public async Task<MonthlySalesSnapshot> ListAsync(TenantScope scope, DateOnly monthStart, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        var from = MonthlySalesPoints.MonthStart(monthStart);
        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);

        var rows = new List<MonthlySalesRow>();
        await using (var cmd = new NpgsqlCommand(ListSql, session.Connection))
        {
            AddMonth(cmd, from);
            cmd.Parameters.Add("@prefix", NpgsqlDbType.Text).Value = MonthlySalesPoints.ReasonPrefix(from);
            RewardSql.AddTenant(cmd, scope);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                rows.Add(new MonthlySalesRow(
                    EmployeeId: r.GetGuid(0),
                    EmployeeName: r.GetString(1),
                    StoreId: r.IsDBNull(2) ? null : r.GetGuid(2),
                    StoreName: r.IsDBNull(3) ? null : r.GetString(3),
                    SalesTotal: r.GetDecimal(4),
                    Transactions: r.GetInt32(5),
                    AlreadyAwarded: r.GetInt32(6)));
            }
        }

        await using var queue = new NpgsqlCommand(ReviewQueueSql, session.Connection);
        AddMonth(queue, from);
        RewardSql.AddTenant(queue, scope);
        await using var q = await queue.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await q.ReadAsync(ct).ConfigureAwait(false);
        return new MonthlySalesSnapshot(rows, q.GetInt32(0), q.GetDecimal(1));
    }

    public async Task<bool> TryAwardAsync(
        TenantScope scope, Guid employeeId, DateOnly monthStart, int points,
        int expectedAlreadyAwarded, string reason, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        if (scope.IsRoot)
            // Yazı konkret şirkətə aiddir; Root scope-da hansı şirkətə yazıldığı bilinməzdi.
            throw new InvalidOperationException("Aylıq xal yalnız konkret şirkət kontekstində yazıla bilər.");
        if (points <= 0) throw new ArgumentOutOfRangeException(nameof(points), points, "Xal müsbət olmalıdır.");
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var from = MonthlySalesPoints.MonthStart(monthStart);
        var prefix = MonthlySalesPoints.ReasonPrefix(from);
        if (!reason.StartsWith(prefix, StringComparison.Ordinal))
            // Başlıqsız sətir növbəti təsdiqdə «artıq verilmiş» sayılmazdı → xal iki dəfə yazılardı.
            throw new ArgumentException("Səbəb ayın başlığı ilə başlamalıdır.", nameof(reason));

        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var lockCmd = new NpgsqlCommand(AwardLockSql, session.Connection, tx))
        {
            lockCmd.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = employeeId;
            lockCmd.Parameters.Add("@prefix", NpgsqlDbType.Text).Value = prefix;
            await lockCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        int already;
        await using (var check = new NpgsqlCommand(AlreadyAwardedSql, session.Connection, tx))
        {
            check.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = scope.TenantId;
            check.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = employeeId;
            check.Parameters.Add("@from", NpgsqlDbType.Date).Value = from;
            check.Parameters.Add("@prefix", NpgsqlDbType.Text).Value = prefix;
            already = Convert.ToInt32(await check.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }
        if (already != expectedAlreadyAwarded) return false;   // başqası qabaqladı — tranzaksiya geri qayıdır

        await using (var insert = new NpgsqlCommand(InsertSql, session.Connection, tx))
        {
            insert.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = scope.TenantId;
            insert.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = employeeId;
            insert.Parameters.Add("@points", NpgsqlDbType.Integer).Value = points;
            insert.Parameters.Add("@reason", NpgsqlDbType.Text).Value = reason;
            insert.Parameters.Add("@from", NpgsqlDbType.Date).Value = from;
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    private static void AddMonth(NpgsqlCommand cmd, DateOnly from)
    {
        cmd.Parameters.Add("@from", NpgsqlDbType.Date).Value = from;
        cmd.Parameters.Add("@to", NpgsqlDbType.Date).Value = from.AddMonths(1);
    }

    private async Task<NpgsqlDataSource> SourceAsync(CancellationToken ct)
        => await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
           ?? throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — aylıq satış oxuna bilmədi.");
}
