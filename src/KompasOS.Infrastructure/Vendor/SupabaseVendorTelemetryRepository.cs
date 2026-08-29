using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// SPEC bölmə 8 — <see cref="IVendorTelemetryRepository"/>-nin vendor DB implementasiyası.
/// <para>
/// <b>PII qadağa mexanizmi (üç qat):</b>
/// (1) <b>API səthi:</b> port yalnız <see cref="VendorTelemetry"/> aqreqatı qəbul edir, o da
/// öz konstruktorunda employee_id/ad/telefon qəbul etmir (kompilyasiya-vaxtı təminatı).
/// (2) <b>SQL sətri:</b> INSERT sütun siyahısı SABITDIR və PII sahələri (employee_id, name, phone)
/// buraxılıb — əlavə etmək code review-də dərhal göze çarpır.
/// (3) <b>Runtime yoxlama:</b> <see cref="AssertNoPiiIn"/> extras JSONB-nin açarlarını qadağan
/// olunmuş siyahı ilə tutuşdurur, tapdıqda YAZI RƏDD OLUR.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SupabaseVendorTelemetryRepository : IVendorTelemetryRepository
{
    // Qadağan olunmuş açarlar SABİT SİYAHIDIR (CLAUDE.md §4 SQL — yalnız sabit siyahıdan).
    private static readonly string[] PiiForbiddenKeys =
    {
        "employee_id", "employeeid", "employee",
        "full_name", "fullname", "name",
        "phone", "phone_number", "phonenumber",
        "email",
        "pin", "pin_hash",
        "photo", "photo_url", "face_encoding",
    };

    private readonly VendorDataSource _dataSource;
    private readonly ILogger<SupabaseVendorTelemetryRepository> _log;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool? _tableExists;

    public SupabaseVendorTelemetryRepository(
        VendorDataSource dataSource, ILogger<SupabaseVendorTelemetryRepository> log)
    {
        _dataSource = dataSource;
        _log = log;
    }

    public async Task WriteAsync(VendorTelemetry telemetry, CancellationToken ct = default)
    {
        if (telemetry is null) throw new ArgumentNullException(nameof(telemetry));

        var extras = BuildExtras(telemetry);
        AssertNoPiiIn(extras);

        var src = await _dataSource.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);

        // NB: sütun siyahısı QƏSDƏN qısadır — PII sahələri yoxdur (qat 2).
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO vendor.tenant_telemetry
                (id, tenant_id, period_start, period_end,
                 daily_active_users, total_fines_issued, sync_conflicts, crash_count,
                 app_version, extras)
            VALUES
                (@id, @tenantId, @start, @end,
                 @dau, @fines, @conflicts, @crashes,
                 @version, @extras::jsonb)
            ON CONFLICT (id) DO NOTHING", conn);

        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = telemetry.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = telemetry.TenantId;
        cmd.Parameters.Add("@start", NpgsqlDbType.TimestampTz).Value = telemetry.PeriodStart;
        cmd.Parameters.Add("@end", NpgsqlDbType.TimestampTz).Value = telemetry.PeriodEnd;
        cmd.Parameters.Add("@dau", NpgsqlDbType.Integer).Value = telemetry.DailyActiveUsers;
        cmd.Parameters.Add("@fines", NpgsqlDbType.Integer).Value = telemetry.TotalFinesIssued;
        cmd.Parameters.Add("@conflicts", NpgsqlDbType.Integer).Value = telemetry.SyncConflicts;
        cmd.Parameters.Add("@crashes", NpgsqlDbType.Integer).Value = telemetry.CrashCount;
        cmd.Parameters.Add("@version", NpgsqlDbType.Text).Value = telemetry.AppVersion;
        cmd.Parameters.Add("@extras", NpgsqlDbType.Text).Value = JsonSerializer.Serialize(extras);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<VendorTelemetry>> QueryAsync(
        Guid tenantId, DateTimeOffset since, CancellationToken ct = default) =>
        QueryInternalAsync(tenantId, since, ct);

    public Task<IReadOnlyList<VendorTelemetry>> QueryAllTenantsAsync(
        DateTimeOffset since, CancellationToken ct = default) =>
        QueryInternalAsync(null, since, ct);

    // Tək icra yolu — WHERE-də tenant filtri şərti (tenantId null olsa buraxılır).
    // NB: `tenant_id = @t` şərti optional-dır, amma sabit sətir kimi tikilir (dinamik SQL fraqmenti
    // yalnız iki mümkün SABITDƏN seçilir — CLAUDE.md §4 SQL qaydası).
    private async Task<IReadOnlyList<VendorTelemetry>> QueryInternalAsync(
        Guid? tenantId, DateTimeOffset since, CancellationToken ct)
    {
        var src = await _dataSource.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);

        var sql = tenantId is null
            ? @"SELECT id, tenant_id, period_start, period_end,
                       daily_active_users, total_fines_issued, sync_conflicts, crash_count,
                       app_version
                FROM vendor.tenant_telemetry
                WHERE period_start >= @s
                ORDER BY tenant_id, period_start"
            : @"SELECT id, tenant_id, period_start, period_end,
                       daily_active_users, total_fines_issued, sync_conflicts, crash_count,
                       app_version
                FROM vendor.tenant_telemetry
                WHERE tenant_id = @t AND period_start >= @s
                ORDER BY period_start";

        await using var cmd = new NpgsqlCommand(sql, conn);
        if (tenantId is not null)
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId.Value;
        cmd.Parameters.Add("@s", NpgsqlDbType.TimestampTz).Value = since;

        var list = new List<VendorTelemetry>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new VendorTelemetry(
                telemetryId: r.GetGuid(0),
                tenantId: r.GetGuid(1),
                periodStart: r.GetFieldValue<DateTimeOffset>(2),
                periodEnd: r.GetFieldValue<DateTimeOffset>(3),
                dailyActiveUsers: r.GetInt32(4),
                totalFinesIssued: r.GetInt32(5),
                syncConflicts: r.GetInt32(6),
                crashCount: r.GetInt32(7),
                appVersion: r.GetString(8)));
        }
        return list;
    }

    private static Dictionary<string, object> BuildExtras(VendorTelemetry t) => new()
    {
        ["schema_version"] = 1,
    };

    /// <summary>Qadağan olunmuş açar varsa YAZI DAYANDIRILIR — snapshot vendor DB-yə düşmür.</summary>
    private static void AssertNoPiiIn(IReadOnlyDictionary<string, object> extras)
    {
        foreach (var key in extras.Keys)
        {
            var lower = key.ToLowerInvariant();
            foreach (var forbidden in PiiForbiddenKeys)
            {
                if (lower.Contains(forbidden, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        $"Telemetriya extras-də PII adlı açar aşkarlandı: «{key}» — vendor DB-yə " +
                        "PII göndərmək qəti QADAĞANDIR (SPEC bölmə 8).");
            }
        }
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_tableExists == true) return;
            await using var cmd = new NpgsqlCommand(
                @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                                  WHERE table_schema = 'vendor' AND table_name = 'tenant_telemetry')", conn);
            _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            if (_tableExists == false)
                throw new NotSupportedException(
                    "vendor.tenant_telemetry cədvəli mövcud deyil — vendor DB-ni ayrıca provisionn et (SPEC bölmə 8).");
        }
        finally { _initGate.Release(); }
    }
}
