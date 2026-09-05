using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Persistence;

/// <summary>
/// FAZA 6 / Y-48 — <c>kompasos.offline_buffer</c> cədvəlini boşaldan sync worker
/// (Python <c>erp/sync_worker.py</c> qarşılığı).
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>SupabaseOfflineBufferDrain.FlushAsync</c> yalnız
/// <c>flush_requested_at = now()</c> yazıb həmin işarəni oxuyacaq bir prosesə güvənirdi —
/// və o proses YOX İDİ. Nəticədə DB keçidi «N offline yazı sinxronlaşdırıla bilmədi» ilə
/// ƏBƏDİ dayanırdı: heç kim buferi boşaltmadığı üçün qalıq heç vaxt sıfıra düşmürdü.
/// </para>
///
/// <para>
/// <b>Diqqət — İKİ AYRI bufer:</b> bu servis Postgres-dəki <c>offline_buffer</c> CƏDVƏLİNİ
/// boşaldır. LOKAL SQLite faylını (<c>%ProgramData%\KompasOS\offline.db</c>)
/// <see cref="OfflineBufferDrainService"/> boşaldır. Biri digərini əvəz etmir: lokal bufer
/// şəbəkə düşəndə yazılır, Postgres buferi isə DB keçidinin «tam boşaltma» ön şərtidir.
/// </para>
///
/// <para>
/// <b>Cədvəl yoxdursa servis dayanır — bir dəfə bildirib:</b> <c>offline_buffer</c>
/// hələ canlı sxemə tətbiq edilməyib (<c>installer/migrations/003</c>). Servisin hər 2
/// dəqiqədə xəta atması logu doldurar və REAL problemləri gizlədərdi, ona görə
/// <c>PG_OFFLINE_BUFFER_TABLE_MISSING</c> proses ömründə YALNIZ BİR DƏFƏ yazılır. Cədvəlin
/// yoxluğu DB keçidi yolunda ayrıca, ucadan da bildirilir (<c>EnsureTableAsync</c>).
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PostgresOfflineBufferWorker : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    /// <summary>Bir turda emal olunan maksimum sətir.</summary>
    private const int BatchSize = 200;

    /// <summary>Bu qədər uğursuz cəhddən sonra sətir «poison» sayılır.</summary>
    private const int MaxAttempts = 10;

    private readonly IConfigManager _config;
    private readonly IAttendanceEventLogger _attendance;
    private readonly ILogger<PostgresOfflineBufferWorker> _log;

    private bool _tableMissingLogged;

    public PostgresOfflineBufferWorker(
        IConfigManager config,
        IAttendanceEventLogger attendance,
        ILogger<PostgresOfflineBufferWorker> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _attendance = attendance ?? throw new ArgumentNullException(nameof(attendance));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DrainOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "PG_OFFLINE_DRAIN_CYCLE_FAILED — növbəti turda təkrar cəhd.");
            }

            try { await Task.Delay(Interval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Bir boşaltma turu. Test/diaqnostika üçün ayrıca çağırıla bilər.
    /// <para>
    /// <b>Sətirlər «flush istənilmiş» olanlardan BAŞLAYIR:</b> DB keçidi gözləyən sətirlər
    /// növbənin başına keçir, çünki texniki fasilə açıqdır və gözləyən adam var.
    /// </para>
    /// </summary>
    /// <returns>Uğurla sinxronlaşdırılan sətir sayı.</returns>
    public async Task<int> DrainOnceAsync(CancellationToken ct = default)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return 0;

        await using var session = await src.OpenScopedAsync(TenantScope.Root, ct).ConfigureAwait(false);
        if (!await TableExistsAsync(session.Connection, ct).ConfigureAwait(false))
        {
            // BİR DƏFƏ. `_tableMissingLogged` sahəsi məhz bunun üçün qoyulmuşdu, lakin heç
            // vaxt oxunmurdu (CS0169) — yəni servis TAM sükutla dayanırdı və 003 miqrasiyasının
            // tətbiq edilmədiyi jurnalda heç bir izi qalmırdı. Hər turda loglamaq isə 2 dəqiqədən
            // bir jurnalı doldurardı; ona görə yalnız ilk tur bildirir.
            if (!_tableMissingLogged)
            {
                _tableMissingLogged = true;
                _log.LogInformation(
                    "PG_OFFLINE_BUFFER_TABLE_MISSING — `kompasos.offline_buffer` canlı sxemdə yoxdur, "
                    + "boşaltma dayandırıldı. Səbəb adətən tətbiq olunmamış miqrasiyadır: "
                    + "installer/migrations/003-db-switch-and-reminders.sql. Bu mesaj proses ömründə BİR DƏFƏ yazılır.");
            }

            return 0;
        }

        var pending = await LoadPendingAsync(session.Connection, ct).ConfigureAwait(false);
        if (pending.Count == 0) return 0;

        _log.LogInformation("PG_OFFLINE_DRAIN_START pending={Count}", pending.Count);

        var synced = 0;
        foreach (var row in pending)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var replayed = await ReplayAsync(row, ct).ConfigureAwait(false);
                if (replayed)
                {
                    await MarkSyncedAsync(session.Connection, row.Id, ct).ConfigureAwait(false);
                    synced++;
                }
                else
                {
                    // Naməlum tip — təkrar cəhd MƏNASIZDIR, lakin sətir SİLİNMİR: onu
                    // atmaq audit itkisi olardı. FAILED işarələnir və insan araşdırır.
                    await MarkFailedAsync(session.Connection, row.Id,
                        $"Naməlum əməliyyat tipi: {row.OperationType}", terminal: true, ct)
                        .ConfigureAwait(false);
                    _log.LogError(
                        "PG_OFFLINE_DRAIN_UNKNOWN_TYPE id={Id} type={Type} — sətir FAILED işarələndi.",
                        row.Id, row.OperationType);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var terminal = row.AttemptCount + 1 >= MaxAttempts;
                await MarkFailedAsync(session.Connection, row.Id, ex.Message, terminal, ct)
                    .ConfigureAwait(false);

                if (terminal)
                    _log.LogCritical(ex,
                        "PG_OFFLINE_DRAIN_POISON id={Id} type={Type} attempts={Attempts} — " +
                        "sətir əl ilə araşdırılmalıdır (audit itkisi riski).",
                        row.Id, row.OperationType, row.AttemptCount + 1);
                else
                    _log.LogWarning(ex,
                        "PG_OFFLINE_DRAIN_ITEM_FAILED id={Id} type={Type} attempt={Attempt} — tur dayandırılır.",
                        row.Id, row.OperationType, row.AttemptCount + 1);

                // Ardıcıllıq qorunur: şəbəkə hələ düşükdürsə qalan sətirləri döyəcləmirik.
                break;
            }
        }

        if (synced > 0)
            _log.LogInformation("PG_OFFLINE_DRAIN_DONE synced={Synced}/{Total}", synced, pending.Count);

        return synced;
    }

    /// <summary>
    /// Bir sətri yenidən icra edir. <c>false</c> = tip tanınmadı.
    /// <para>
    /// Əməliyyat tipləri LOKAL buferlə eynidir (<see cref="OfflineBufferDrainService"/>) —
    /// iki bufer eyni hadisələri daşıyır və iki fərqli lüğət saxlamaq onlardan birini
    /// sükutla köhnəldərdi.
    /// </para>
    /// </summary>
    private async Task<bool> ReplayAsync(BufferRow row, CancellationToken ct)
    {
        switch (row.OperationType)
        {
            case "attendance_event":
            {
                var evt = JsonSerializer.Deserialize<AttendanceEvent>(row.PayloadJson)
                    ?? throw new InvalidOperationException(
                        "attendance_event payload deserializasiya olunmadı.");

                // `LogAsync` DEYİL: o, uğursuzluqda hadisəni buferə YENİDƏN yazır və
                // istisna atmır — burada çağırılsaydı növbə hər turda ikiqat artardı və
                // uğur kimi qəbul edilib sətir SYNCED işarələnərdi (K-03 ilə eyni tələ).
                if (_attendance is IAttendanceEventReplayTarget replayTarget)
                {
                    await replayTarget.ReplayAsync(evt, ct).ConfigureAwait(false);
                    return true;
                }

                throw new NotSupportedException(
                    $"{_attendance.GetType().Name} `IAttendanceEventReplayTarget`-i implement etmir — " +
                    "təkrar icra sükutla «uğurlu» sayıla bilməz.");
            }

            default:
                return false;
        }
    }

    private static async Task<bool> TableExistsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'offline_buffer')", conn);
        return (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private async Task<IReadOnlyList<BufferRow>> LoadPendingAsync(
        NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, tenant_id, operation_type, payload::text, attempt_count
              FROM kompasos.offline_buffer
             WHERE sync_status = 'PENDING'
               AND attempt_count < @maxAttempts
             ORDER BY (flush_requested_at IS NULL), enqueued_at, id
             LIMIT @limit", conn);
        cmd.Parameters.Add("@maxAttempts", NpgsqlDbType.Integer).Value = MaxAttempts;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = BatchSize;

        var rows = new List<BufferRow>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            rows.Add(new BufferRow(r.GetInt64(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetInt32(4)));
        return rows;
    }

    private static async Task MarkSyncedAsync(NpgsqlConnection conn, long id, CancellationToken ct)
    {
        // `synced_at` CHECK ilə məcburidir (`sync_status <> 'SYNCED' OR synced_at IS NOT NULL`)
        // — ikisi birlikdə yazılır.
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.offline_buffer
               SET sync_status = 'SYNCED', synced_at = now(), last_error = NULL
             WHERE id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Bigint).Value = id;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task MarkFailedAsync(
        NpgsqlConnection conn, long id, string error, bool terminal, CancellationToken ct)
    {
        // Terminal olmayan uğursuzluq statusu PENDING saxlayır ki, növbəti tur onu
        // yenidən götürsün; terminal isə FAILED olur və növbənin başını bloklamır.
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.offline_buffer
               SET attempt_count = attempt_count + 1,
                   last_error    = @err,
                   sync_status   = CASE WHEN @terminal THEN 'FAILED' ELSE sync_status END
             WHERE id = @id", conn);
        cmd.Parameters.Add("@err", NpgsqlDbType.Text).Value =
            error.Length <= 500 ? error : error[..500];
        cmd.Parameters.Add("@terminal", NpgsqlDbType.Boolean).Value = terminal;
        cmd.Parameters.Add("@id", NpgsqlDbType.Bigint).Value = id;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private sealed record BufferRow(
        long Id, Guid TenantId, string OperationType, string PayloadJson, int AttemptCount);
}
