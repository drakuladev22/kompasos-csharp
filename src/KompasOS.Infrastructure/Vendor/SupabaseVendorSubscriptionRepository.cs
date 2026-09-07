using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// SPEC bölmə 8 — <see cref="IVendorSubscriptionRepository"/>-nin MƏRKƏZİ vendor Postgres/Supabase
/// DB üzərində implementasiyası. Bu DB tenant DB-sindən AYRIDIR (SPEC-in şəffaflıq maddəsi:
/// müştəri Root-u vendor DB-yə heç bir şəkildə çata bilməməlidir).
/// <para>
/// <b>License key niyə şifrələnir:</b> vendor DB-yə fiziki access qazanan operator əl ilə
/// kill-switch atlamaq üçün license_key-i başqa maşına köçürməməlidir. AES-256-GCM per-secret
/// açar <see cref="SecretCipher"/>-in DPAPI wrap-i ilə qorunur — vendor infrastruktur-DB-si də bu
/// açardan istifadə edir (LocalMachine scope, vendor serverində qurulur).
/// </para>
/// <para>
/// <b>TIME-1:</b> <c>created_at</c>/<c>updated_at</c> DB tərəfindəki
/// <c>enforce_server_created_at</c> trigger-i ilə server vaxtı olur — client dəyəri (varsa)
/// override edilir.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SupabaseVendorSubscriptionRepository : IVendorSubscriptionRepository
{
    private readonly VendorDataSource _dataSource;
    private readonly SecretCipher _cipher;
    private readonly ILogger<SupabaseVendorSubscriptionRepository> _log;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool? _subscriptionsTableExists;
    private bool? _killSwitchTableExists;
    private bool? _broadcastsTableExists;

    public SupabaseVendorSubscriptionRepository(
        VendorDataSource dataSource, SecretCipher cipher,
        ILogger<SupabaseVendorSubscriptionRepository> log)
    {
        _dataSource = dataSource;
        _cipher = cipher;
        _log = log;
    }

    public async Task<IReadOnlyList<TenantSubscription>> ListAllAsync(CancellationToken ct = default)
    {
        var src = await _dataSource.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureSubscriptionsTableAsync(conn, ct).ConfigureAwait(false);

        var list = new List<TenantSubscription>();
        await using var cmd = new NpgsqlCommand(SubscriptionSelect + " ORDER BY activation_date", conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadSubscription(r));
        return list;
    }

    public async Task<TenantSubscription?> GetAsync(Guid tenantId, CancellationToken ct = default)
    {
        var src = await _dataSource.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureSubscriptionsTableAsync(conn, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(SubscriptionSelect + " WHERE tenant_id = @t", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadSubscription(r) : null;
    }

    public async Task SaveAsync(TenantSubscription subscription, CancellationToken ct = default)
    {
        if (subscription is null) throw new ArgumentNullException(nameof(subscription));
        var src = await _dataSource.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureSubscriptionsTableAsync(conn, ct).ConfigureAwait(false);

        // License key AES-256-GCM ilə şifrələnir — DB-də plain-text görünmür.
        var encryptedKey = _cipher.Encrypt(subscription.LicenseKey);

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO vendor.tenant_subscriptions
                (id, tenant_id, license_key_encrypted, activation_date, next_check_at,
                 grace_days, status, last_change_reason, last_changed_by, last_changed_at,
                 killed_at, killed_reason)
            VALUES
                (@id, @tenantId, @key, @activation, @nextCheck,
                 @grace, @status, @reason, @changedBy, @changedAt,
                 @killedAt, @killedReason)
            ON CONFLICT (id) DO UPDATE SET
                next_check_at      = EXCLUDED.next_check_at,
                grace_days         = EXCLUDED.grace_days,
                status             = EXCLUDED.status,
                last_change_reason = EXCLUDED.last_change_reason,
                last_changed_by    = EXCLUDED.last_changed_by,
                last_changed_at    = EXCLUDED.last_changed_at,
                killed_at          = EXCLUDED.killed_at,
                killed_reason      = EXCLUDED.killed_reason", conn);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = subscription.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = subscription.TenantId;
        cmd.Parameters.Add("@key", NpgsqlDbType.Text).Value = encryptedKey;
        cmd.Parameters.Add("@activation", NpgsqlDbType.TimestampTz).Value = subscription.ActivationDate;
        cmd.Parameters.Add("@nextCheck", NpgsqlDbType.TimestampTz).Value = subscription.NextCheckAt;
        cmd.Parameters.Add("@grace", NpgsqlDbType.Integer).Value = subscription.GraceDays;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(subscription.Status);
        AddNullableText(cmd, "@reason", subscription.LastChangeReason);
        AddNullableGuid(cmd, "@changedBy", subscription.LastChangedBy);
        AddNullableTimestamp(cmd, "@changedAt", subscription.LastChangedAt);

        var killed = subscription.Status == TenantSubscriptionStatus.KillSwitched;
        AddNullableTimestamp(cmd, "@killedAt", killed ? subscription.LastChangedAt : null);
        AddNullableText(cmd, "@killedReason", killed ? subscription.LastChangeReason : null);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<KillSwitchOrder?> GetKillSwitchOrderAsync(Guid orderId, CancellationToken ct = default)
    {
        var src = await _dataSource.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureKillSwitchTableAsync(conn, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(KillSwitchSelect + " WHERE id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = orderId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadKillSwitch(r) : null;
    }

    public async Task SaveKillSwitchOrderAsync(KillSwitchOrder order, CancellationToken ct = default)
    {
        if (order is null) throw new ArgumentNullException(nameof(order));
        var src = await _dataSource.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureKillSwitchTableAsync(conn, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO vendor.kill_switch_orders
                (id, tenant_id, master_actor_id, ordered_at, effective_at,
                 reason, data_export_url, status, audit_sealed, audit_sealed_at, executed_at)
            VALUES
                (@id, @tenantId, @actor, @ordered, @effective,
                 @reason, @export, @status, @sealed, @sealedAt, @executedAt)
            ON CONFLICT (id) DO UPDATE SET
                status          = EXCLUDED.status,
                audit_sealed    = EXCLUDED.audit_sealed,
                audit_sealed_at = EXCLUDED.audit_sealed_at,
                executed_at     = EXCLUDED.executed_at", conn);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = order.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = order.TenantId;
        cmd.Parameters.Add("@actor", NpgsqlDbType.Uuid).Value = order.MasterActorId;
        cmd.Parameters.Add("@ordered", NpgsqlDbType.TimestampTz).Value = order.OrderedAt;
        cmd.Parameters.Add("@effective", NpgsqlDbType.TimestampTz).Value = order.EffectiveAt;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = order.Reason;
        cmd.Parameters.Add("@export", NpgsqlDbType.Text).Value = order.DataExportUrl;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = order.Status.ToString();
        cmd.Parameters.Add("@sealed", NpgsqlDbType.Boolean).Value = order.AuditSealed;
        AddNullableTimestamp(cmd, "@sealedAt", order.AuditSealedAt);
        AddNullableTimestamp(cmd, "@executedAt", order.ExecutedAt);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SaveUpdateBroadcastAsync(UpdateBroadcast broadcast, CancellationToken ct = default)
    {
        if (broadcast is null) throw new ArgumentNullException(nameof(broadcast));
        var src = await _dataSource.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureBroadcastsTableAsync(conn, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO vendor.update_broadcasts
                (id, tenant_id, target_version, issued_at, force_restart_at, issued_by, acknowledged_at)
            VALUES
                (@id, @tenantId, @version, @issued, @restart, @by, @ack)
            ON CONFLICT (id) DO UPDATE SET
                acknowledged_at = EXCLUDED.acknowledged_at", conn);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = broadcast.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = broadcast.TenantId;
        cmd.Parameters.Add("@version", NpgsqlDbType.Text).Value = broadcast.TargetVersion;
        cmd.Parameters.Add("@issued", NpgsqlDbType.TimestampTz).Value = broadcast.IssuedAt;
        cmd.Parameters.Add("@restart", NpgsqlDbType.TimestampTz).Value = broadcast.ForceRestartAt;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = broadcast.IssuedBy;
        AddNullableTimestamp(cmd, "@ack", broadcast.AcknowledgedAt);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private const string SubscriptionSelect = @"
        SELECT id, tenant_id, license_key_encrypted, activation_date, next_check_at,
               grace_days, status, last_change_reason, last_changed_by, last_changed_at
        FROM vendor.tenant_subscriptions";

    private const string KillSwitchSelect = @"
        SELECT id, tenant_id, master_actor_id, ordered_at, effective_at,
               reason, data_export_url, status, audit_sealed, audit_sealed_at, executed_at
        FROM vendor.kill_switch_orders";

    private TenantSubscription ReadSubscription(NpgsqlDataReader r)
    {
        var encryptedKey = r.GetString(2);
        var licenseKey = _cipher.Decrypt(encryptedKey);
        var status = StatusFromDb(r.GetString(6));

        // #45 — ÖLDÜRÜLMÜŞ MÜŞTƏRİ «AKTİV» GÖRÜNÜRDÜ.
        //
        // Əvvəl aqreqat HƏMİŞƏ `Active` ilə qurulur, sonra `SetStatus` ilə düzəldilirdi.
        // Lakin `SetStatus` `KillSwitched`-ə keçidi QADAĞAN edir (kill-switch yalnız öz
        // əmri ilə verilir), ona görə həmin sətir `Active` qalırdı: panel öldürülmüş
        // müştərini «aktiv» göstərir, növbəti yazma isə statusu SÜKUTLA ACTIVE-ə qaytarırdı.
        //
        // Həll: konstruktora DB-dəki statusu OLDUĞU KİMİ veririk. Konstruktor status
        // parametrini qəbul edir və keçid qaydası tətbiq etmir — o, yükləmə yoludur,
        // qərar yolu deyil.
        var sub = new TenantSubscription(
            subscriptionId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            licenseKey: licenseKey,
            activationDate: r.GetFieldValue<DateTimeOffset>(3),
            nextCheckAt: r.GetFieldValue<DateTimeOffset>(4),
            graceDays: r.GetInt32(5),
            status: status);

        // Səbəb/aktor/vaxt sahələri yalnız statusu DƏYİŞMƏDƏN doldurulur —
        // `SetStatus` çağırsaydıq keçid qaydası yenidən işə düşərdi.
        if (status != TenantSubscriptionStatus.Active && status != TenantSubscriptionStatus.KillSwitched)
        {
            var reason = r.IsDBNull(7) ? "Vendor DB reload" : r.GetString(7);
            var changedBy = r.IsDBNull(8) ? Guid.Empty : r.GetGuid(8);
            var changedAt = r.IsDBNull(9) ? DateTimeOffset.UtcNow : r.GetFieldValue<DateTimeOffset>(9);
            var padded = reason.Length >= TenantSubscription.MinReasonLength
                ? reason
                : reason.PadRight(TenantSubscription.MinReasonLength, '.');
            sub.SetStatus(status, changedBy, changedAt, padded);
        }
        return sub;
    }

    private static KillSwitchOrder ReadKillSwitch(NpgsqlDataReader r)
    {
        var order = new KillSwitchOrder(
            orderId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            masterActorId: r.GetGuid(2),
            orderedAt: r.GetFieldValue<DateTimeOffset>(3),
            effectiveAt: r.GetFieldValue<DateTimeOffset>(4),
            reason: r.GetString(5),
            dataExportUrl: r.GetString(6));

        if (!r.IsDBNull(8) && r.GetBoolean(8) && !r.IsDBNull(9))
            order.MarkAuditSealed(r.GetFieldValue<DateTimeOffset>(9));
        return order;
    }

    private async Task EnsureSubscriptionsTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_subscriptionsTableExists == true) return;
        _subscriptionsTableExists = await TableExistsAsync(conn, "vendor", "tenant_subscriptions", ct).ConfigureAwait(false);
        if (_subscriptionsTableExists == false)
            throw new NotSupportedException(
                "vendor.tenant_subscriptions cədvəli mövcud deyil — vendor DB-ni ayrıca provisionn et (SPEC bölmə 8).");
    }

    private async Task EnsureKillSwitchTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_killSwitchTableExists == true) return;
        _killSwitchTableExists = await TableExistsAsync(conn, "vendor", "kill_switch_orders", ct).ConfigureAwait(false);
        if (_killSwitchTableExists == false)
            throw new NotSupportedException(
                "vendor.kill_switch_orders cədvəli mövcud deyil — vendor DB-ni ayrıca provisionn et (SPEC bölmə 8).");
    }

    private async Task EnsureBroadcastsTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_broadcastsTableExists == true) return;
        _broadcastsTableExists = await TableExistsAsync(conn, "vendor", "update_broadcasts", ct).ConfigureAwait(false);
        if (_broadcastsTableExists == false)
            throw new NotSupportedException(
                "vendor.update_broadcasts cədvəli mövcud deyil — vendor DB-ni ayrıca provisionn et (SPEC bölmə 8).");
    }

    private static async Task<bool> TableExistsAsync(NpgsqlConnection conn, string schema, string table, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = @s AND table_name = @t)", conn);
        cmd.Parameters.Add("@s", NpgsqlDbType.Text).Value = schema;
        cmd.Parameters.Add("@t", NpgsqlDbType.Text).Value = table;
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private static string StatusToDb(TenantSubscriptionStatus s) => s switch
    {
        TenantSubscriptionStatus.Active => "ACTIVE",
        TenantSubscriptionStatus.Grace => "GRACE",
        TenantSubscriptionStatus.Expired => "EXPIRED",
        TenantSubscriptionStatus.Blocked => "BLOCKED",
        TenantSubscriptionStatus.KillSwitched => "KILL_SWITCHED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum subscription statusu."),
    };

    private static TenantSubscriptionStatus StatusFromDb(string s) => s switch
    {
        "ACTIVE" => TenantSubscriptionStatus.Active,
        "GRACE" => TenantSubscriptionStatus.Grace,
        "EXPIRED" => TenantSubscriptionStatus.Expired,
        "BLOCKED" => TenantSubscriptionStatus.Blocked,
        "KILL_SWITCHED" => TenantSubscriptionStatus.KillSwitched,
        _ => throw new NotSupportedException($"Naməlum subscription statusu DB-dən gəldi: {s}"),
    };

    private static void AddNullableGuid(NpgsqlCommand cmd, string name, Guid? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Uuid).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableText(NpgsqlCommand cmd, string name, string? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.Text).Value = (object?)value ?? DBNull.Value;

    private static void AddNullableTimestamp(NpgsqlCommand cmd, string name, DateTimeOffset? value) =>
        cmd.Parameters.Add(name, NpgsqlDbType.TimestampTz).Value = (object?)value ?? DBNull.Value;
}
