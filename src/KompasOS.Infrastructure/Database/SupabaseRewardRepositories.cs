using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Rewards;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Hədiyyə kataloqu → <c>kompasos.rewards</c>.
/// <para>
/// <b>Upsert <c>tenant_id</c> şərti ilə:</b> <c>ON CONFLICT (id) DO UPDATE ... WHERE
/// rewards.tenant_id = EXCLUDED.tenant_id</c> — başqa şirkətin sətrinin ID-si ilə gələn yazı
/// heç nəyi dəyişmir (RLS-dən əvvəl ikinci qat).
/// </para>
/// </summary>
public sealed class SupabaseRewardCatalogRepository : TenantScopedRepositoryBase, IRewardCatalogRepository
{
    private readonly IConfigManager _config;

    public SupabaseRewardCatalogRepository(IConfigManager config)
        => _config = config ?? throw new ArgumentNullException(nameof(config));

    internal const string ListSql = @"
        SELECT rw.id, rw.tenant_id, rw.name_az, rw.cost_points, rw.stock, rw.is_active, rw.created_at
          FROM kompasos.rewards rw
         WHERE (@t::uuid IS NULL OR rw.tenant_id = @t)
           AND (@all OR rw.is_active)
         ORDER BY rw.is_active DESC, rw.cost_points, rw.name_az";

    internal const string GetSql = @"
        SELECT rw.id, rw.tenant_id, rw.name_az, rw.cost_points, rw.stock, rw.is_active, rw.created_at
          FROM kompasos.rewards rw
         WHERE rw.id = @id
           AND (@t::uuid IS NULL OR rw.tenant_id = @t)";

    internal const string UpsertSql = @"
        INSERT INTO kompasos.rewards (id, tenant_id, name_az, cost_points, stock, is_active)
        VALUES (@id, @tenant, @name, @cost, @stock, @active)
        ON CONFLICT (id) DO UPDATE
           SET name_az     = EXCLUDED.name_az,
               cost_points = EXCLUDED.cost_points,
               stock       = EXCLUDED.stock,
               is_active   = EXCLUDED.is_active
         WHERE kompasos.rewards.tenant_id = EXCLUDED.tenant_id";

    public async Task<IReadOnlyList<Reward>> ListAsync(TenantScope scope, bool includeInactive, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListSql, session.Connection);
        cmd.Parameters.Add("@all", NpgsqlDbType.Boolean).Value = includeInactive;
        RewardSql.AddTenant(cmd, scope);

        var list = new List<Reward>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    public async Task<Reward?> GetAsync(TenantScope scope, Guid rewardId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(GetSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = rewardId;
        RewardSql.AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    public async Task SaveAsync(TenantScope scope, Reward reward, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reward);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, reward.TenantId, "reward.save");
        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpsertSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = reward.Id;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = reward.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = reward.Name;
        cmd.Parameters.Add("@cost", NpgsqlDbType.Integer).Value = reward.CostPoints;
        cmd.Parameters.Add("@stock", NpgsqlDbType.Integer).Value = reward.Stock is { } s ? s : DBNull.Value;
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = reward.IsActive;
        if (await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 0)
            // Konflikt başqa şirkətin sətri ilə oldu — sükutla «yadda saxlandı» deyilmir.
            throw new InvalidOperationException("Hədiyyə yadda saxlanmadı — sətir bu şirkətə aid deyil.");
    }

    private static Reward Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt32(3),
        r.IsDBNull(4) ? null : r.GetInt32(4), r.GetBoolean(5),
        r.GetFieldValue<DateTimeOffset>(6).ToUniversalTime());

    private async Task<NpgsqlDataSource> SourceAsync(CancellationToken ct)
        => await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
           ?? throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — hədiyyə kataloqu oxuna bilmədi.");
}

/// <summary>
/// Hədiyyə sorğuları → <c>kompasos.reward_redemptions</c>.
///
/// <para>
/// <b>Sorğu yazısı TƏK tranzaksiyadır:</b> işçi üzrə <c>pg_advisory_xact_lock</c> → hədiyyə
/// sətri <c>FOR UPDATE</c> → balans → stok azalması → INSERT. İşçi kilidi olmasaydı iki paralel
/// klik eyni balansı oxuyub eyni xalı iki hədiyyəyə xərcləyərdi; hədiyyə kilidi olmasaydı son
/// stok iki işçiyə verilərdi. Kilid tranzaksiya ilə açılır — unudulub qalmır.
/// </para>
///
/// <para>
/// <b>Rədd stoku eyni ifadədə qaytarır</b> (verilən-dəyişdirən CTE): vəziyyət dəyişikliyi ilə stok
/// bərpası arasında pəncərə yoxdur.
/// </para>
/// </summary>
public sealed class SupabaseRewardRedemptionRepository : TenantScopedRepositoryBase, IRewardRedemptionRepository
{
    private readonly IConfigManager _config;

    public SupabaseRewardRedemptionRepository(IConfigManager config)
        => _config = config ?? throw new ArgumentNullException(nameof(config));

    /// <summary>
    /// İndi xərclənə bilən xal = qazanılan (ləğv olunmamış ledger, BÜTÜN tarixçə) − bloklanan
    /// (rədd olunmamış sorğular). Kumulyativdir: sahibin qaydası «götürməsə xal qalır, yeni ayın
    /// xalı üstünə gəlir». <see cref="SupabasePointsEntryRepository.CardSummarySql"/> ilə EYNİ
    /// qaydadır — kart nə göstərirsə sorğu onu yoxlayır.
    /// </summary>
    internal const string AvailablePointsSql = @"
        SELECT GREATEST(
            (SELECT COALESCE(SUM(l.delta_points), 0)
               FROM kompasos.points_ledger l
              WHERE l.employee_id = @employee
                AND l.status <> 'REVERSED'
                AND (@t::uuid IS NULL OR l.tenant_id = @t))
          - (SELECT COALESCE(SUM(rr.points_spent), 0)
               FROM kompasos.reward_redemptions rr
              WHERE rr.employee_id = @employee
                AND rr.status IN ('REQUESTED', 'APPROVED', 'FULFILLED')
                AND (@t::uuid IS NULL OR rr.tenant_id = @t)),
            0)::int";

    internal const string EmployeeLockSql = "SELECT pg_advisory_xact_lock(hashtext('reward_redemption:' || @employee::text))";

    internal const string LockRewardSql = @"
        SELECT rw.is_active, rw.stock, rw.cost_points
          FROM kompasos.rewards rw
         WHERE rw.id = @reward
           AND rw.tenant_id = @tenant
           FOR UPDATE";

    internal const string TakeStockSql = @"
        UPDATE kompasos.rewards SET stock = stock - 1
         WHERE id = @reward AND tenant_id = @tenant AND stock IS NOT NULL";

    /// <summary><c>created_at</c> yazılmır — sütunun <c>DEFAULT now()</c>-u server vaxtıdır (TIME-1).</summary>
    internal const string InsertSql = @"
        INSERT INTO kompasos.reward_redemptions
            (id, tenant_id, reward_id, employee_id, points_spent, status, reward_name_snapshot)
        VALUES (@id, @tenant, @reward, @employee, @points, 'REQUESTED'::kompasos.redemption_status, @name)";

    private const string SelectColumns = @"
        SELECT rr.id, rr.tenant_id, rr.reward_id, rr.employee_id, rr.points_spent,
               COALESCE(rr.reward_name_snapshot, rw.name_az, '—'),
               rr.status::text, rr.created_at, rr.approved_by, rr.approved_at,
               rr.decision_note, rr.fulfilled_at";

    internal const string ListForEmployeeSql = SelectColumns + @"
          FROM kompasos.reward_redemptions rr
          LEFT JOIN kompasos.rewards rw ON rw.id = rr.reward_id
         WHERE rr.employee_id = @employee
           AND (@t::uuid IS NULL OR rr.tenant_id = @t)
         ORDER BY rr.created_at DESC
         LIMIT @limit";

    private const string QueueFrom = @",
               COALESCE(TRIM(e.first_name || ' ' || e.last_name), ''), e.store_id, s.name
          FROM kompasos.reward_redemptions rr
          LEFT JOIN kompasos.rewards rw ON rw.id = rr.reward_id
          JOIN kompasos.employees e ON e.id = rr.employee_id
          LEFT JOIN kompasos.stores s ON s.id = e.store_id";

    /// <summary>Növbə KÖHNƏDƏN yeniyə: ilk istəyən ilk alır.</summary>
    internal const string ListOpenSql = SelectColumns + QueueFrom + @"
         WHERE rr.status IN ('REQUESTED', 'APPROVED')
           AND (@t::uuid IS NULL OR rr.tenant_id = @t)
         ORDER BY rr.created_at
         LIMIT @limit";

    internal const string GetSql = SelectColumns + QueueFrom + @"
         WHERE rr.id = @id
           AND (@t::uuid IS NULL OR rr.tenant_id = @t)";

    /// <summary>
    /// Şərti keçid + (rədd halında) stok bərpası — bir ifadədə. <c>@expected</c> köhnə vəziyyətdir:
    /// başqası qabaqlayıbsa <c>upd</c> boş qalır, stok da toxunulmur.
    /// </summary>
    internal const string DecideSql = @"
        WITH upd AS (
            UPDATE kompasos.reward_redemptions rr
               SET status        = @status::kompasos.redemption_status,
                   approved_by   = @by,
                   approved_at   = @decidedAt,
                   decision_note = @note,
                   fulfilled_at  = @fulfilledAt
             WHERE rr.id = @id
               AND rr.tenant_id = @tenant
               AND rr.status = @expected::kompasos.redemption_status
            RETURNING rr.reward_id
        ),
        restock AS (
            UPDATE kompasos.rewards rw
               SET stock = rw.stock + 1
              FROM upd
             WHERE @restock
               AND rw.id = upd.reward_id
               AND rw.stock IS NOT NULL
            RETURNING rw.id
        )
        SELECT (SELECT count(*) FROM upd)::int";

    public async Task<RedemptionInsertOutcome> TryInsertAsync(
        TenantScope scope, RewardRedemption redemption, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(redemption);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, redemption.TenantId, "reward.request");

        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var lockCmd = new NpgsqlCommand(EmployeeLockSql, session.Connection, tx))
        {
            lockCmd.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = redemption.EmployeeId;
            await lockCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        bool active;
        int? stock;
        int cost;
        await using (var rewardCmd = new NpgsqlCommand(LockRewardSql, session.Connection, tx))
        {
            rewardCmd.Parameters.Add("@reward", NpgsqlDbType.Uuid).Value = redemption.RewardId;
            rewardCmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = redemption.TenantId;
            await using var r = await rewardCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return RedemptionInsertOutcome.Unavailable;
            active = r.GetBoolean(0);
            stock = r.IsDBNull(1) ? null : r.GetInt32(1);
            cost = r.GetInt32(2);
        }

        // Qiymət ekran açılandan sonra dəyişibsə köhnə qiymətlə yazılmır — işçi yenilənmiş
        // siyahıda yeni qiyməti görüb yenidən seçməlidir.
        if (!active || stock is <= 0 || cost != redemption.PointsSpent)
            return RedemptionInsertOutcome.Unavailable;

        int available;
        await using (var balanceCmd = new NpgsqlCommand(AvailablePointsSql, session.Connection, tx))
        {
            balanceCmd.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = redemption.EmployeeId;
            RewardSql.AddTenant(balanceCmd, scope);
            available = Convert.ToInt32(await balanceCmd.ExecuteScalarAsync(ct).ConfigureAwait(false),
                System.Globalization.CultureInfo.InvariantCulture);
        }
        if (available < redemption.PointsSpent) return RedemptionInsertOutcome.InsufficientPoints;

        await using (var stockCmd = new NpgsqlCommand(TakeStockSql, session.Connection, tx))
        {
            stockCmd.Parameters.Add("@reward", NpgsqlDbType.Uuid).Value = redemption.RewardId;
            stockCmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = redemption.TenantId;
            await stockCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var insert = new NpgsqlCommand(InsertSql, session.Connection, tx))
        {
            insert.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = redemption.Id;
            insert.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = redemption.TenantId;
            insert.Parameters.Add("@reward", NpgsqlDbType.Uuid).Value = redemption.RewardId;
            insert.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = redemption.EmployeeId;
            insert.Parameters.Add("@points", NpgsqlDbType.Integer).Value = redemption.PointsSpent;
            insert.Parameters.Add("@name", NpgsqlDbType.Text).Value = redemption.RewardName;
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return RedemptionInsertOutcome.Inserted;
    }

    public async Task<RedemptionQueueRow?> GetAsync(TenantScope scope, Guid redemptionId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(GetSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = redemptionId;
        RewardSql.AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRow(r) : null;
    }

    public async Task<IReadOnlyList<RewardRedemption>> ListForEmployeeAsync(
        TenantScope scope, Guid employeeId, int limit, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListForEmployeeSql, session.Connection);
        cmd.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = RewardSql.SafeLimit(limit);
        RewardSql.AddTenant(cmd, scope);

        var list = new List<RewardRedemption>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadRedemption(r));
        return list;
    }

    public async Task<IReadOnlyList<RedemptionQueueRow>> ListOpenAsync(TenantScope scope, int limit, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListOpenSql, session.Connection);
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = RewardSql.SafeLimit(limit);
        RewardSql.AddTenant(cmd, scope);

        var list = new List<RedemptionQueueRow>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadRow(r));
        return list;
    }

    public async Task<bool> TryMarkDecidedAsync(
        TenantScope scope, RewardRedemption redemption, RedemptionStatus expectedPrevious, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(redemption);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, redemption.TenantId, "reward.decide");

        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(DecideSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = redemption.Id;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = redemption.TenantId;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = redemption.Status.ToDb();
        cmd.Parameters.Add("@expected", NpgsqlDbType.Text).Value = expectedPrevious.ToDb();
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = redemption.DecidedBy is { } by ? by : DBNull.Value;
        cmd.Parameters.Add("@decidedAt", NpgsqlDbType.TimestampTz).Value =
            redemption.DecidedAt is { } at ? at.ToUniversalTime() : DBNull.Value;
        cmd.Parameters.Add("@note", NpgsqlDbType.Text).Value = (object?)redemption.DecisionNote ?? DBNull.Value;
        cmd.Parameters.Add("@fulfilledAt", NpgsqlDbType.TimestampTz).Value =
            redemption.FulfilledAt is { } f ? f.ToUniversalTime() : DBNull.Value;
        cmd.Parameters.Add("@restock", NpgsqlDbType.Boolean).Value = redemption.Status == RedemptionStatus.Rejected;
        var changed = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture);
        return changed == 1;
    }

    public async Task<int> AvailablePointsAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(scope);
        var src = await SourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(AvailablePointsSql, session.Connection);
        cmd.Parameters.Add("@employee", NpgsqlDbType.Uuid).Value = employeeId;
        RewardSql.AddTenant(cmd, scope);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static RewardRedemption ReadRedemption(NpgsqlDataReader r) => RewardRedemption.Reconstitute(
        id: r.GetGuid(0),
        tenantId: r.GetGuid(1),
        rewardId: r.GetGuid(2),
        employeeId: r.GetGuid(3),
        pointsSpent: r.GetInt32(4),
        rewardName: r.GetString(5),
        status: RedemptionStatusExtensions.FromDb(r.GetString(6)),
        createdAt: r.GetFieldValue<DateTimeOffset>(7).ToUniversalTime(),
        decidedBy: r.IsDBNull(8) ? null : r.GetGuid(8),
        decidedAt: r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9).ToUniversalTime(),
        decisionNote: r.IsDBNull(10) ? null : r.GetString(10),
        fulfilledAt: r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11).ToUniversalTime());

    private static RedemptionQueueRow ReadRow(NpgsqlDataReader r) => new(
        ReadRedemption(r),
        EmployeeName: r.GetString(12),
        StoreId: r.IsDBNull(13) ? null : r.GetGuid(13),
        StoreName: r.IsDBNull(14) ? null : r.GetString(14));

    private async Task<NpgsqlDataSource> SourceAsync(CancellationToken ct)
        => await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false)
           ?? throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — hədiyyə sorğuları oxuna bilmədi.");
}

/// <summary>Hədiyyə/xal repozitoriyalarının ortaq kiçik köməkçiləri.</summary>
internal static class RewardSql
{
    /// <summary>Root scope → <c>NULL</c> (süzgəc yoxdur), adi scope → şirkət kimliyi.</summary>
    public static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = scope.IsRoot ? DBNull.Value : scope.TenantId;

    /// <summary>Sərhədsiz sorğu ekranı bloklaya bilər — çağıranın həddi sıxılır.</summary>
    public static int SafeLimit(int limit) => limit is > 0 and <= 500 ? limit : 50;
}
