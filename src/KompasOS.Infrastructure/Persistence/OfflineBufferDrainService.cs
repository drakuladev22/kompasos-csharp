using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Persistence;

/// <summary>
/// Lokal SQLite offline buferini (<see cref="IOfflineBuffer"/>) arxa fonda Postgres-ə boşaldan
/// hosted service.
///
/// <para>
/// <b>Niyə yaradıldı:</b> <c>PostgresAttendanceEventLogger</c> şəbəkə kəsiləndə davamiyyət
/// hadisələrini <c>%ProgramData%\KompasOS\offline.db</c> faylına yazırdı, LAKIN
/// <c>IOfflineBuffer.ListPendingAsync</c>/<c>MarkSyncedAsync</c> layihədə HEÇ YERDƏN
/// çağırılmırdı. Yəni şəbəkə qayıtdıqdan sonra bu yazılar HEÇ VAXT sinxronlaşmırdı —
/// işçinin 09:00 girişi həmişəlik itirdi.
/// </para>
///
/// <para>
/// <b>Diqqət — ayrı buferlər:</b> <c>IOfflineBufferDrain</c> (DbSwitch axını) Postgres-dəki
/// <c>kompasos.offline_buffer</c> CƏDVƏLİNİ oxuyur və DB düşəndə işə yaramır. Bu servis isə
/// LOKAL SQLite faylını boşaldır — ikisi fərqli qatlardır və biri digərini əvəz etmir.
/// </para>
///
/// <para>
/// <b>Poison-sətir qorunması:</b> <see cref="MaxAttempts"/> dəfə uğursuz olan yazı
/// <c>MarkFailedAsync</c> ilə işarələnir və növbənin başını bloklamasın deyə hər turda
/// yenidən götürülmür (repo `attempt_count` süzgəci tətbiq edir). Belə sətirlər CRITICAL
/// log-a düşür — audit itkisi səssiz qalmır.
/// </para>
///
/// <para>
/// <b>FAZA 6 / K-03 — «SİNXRONLAŞDI» YALANI BAĞLANDI.</b> Əvvəl <c>ReplayAsync</c>
/// <see cref="IAttendanceEventLogger.LogAsync"/> çağırırdı; həmin metod hədəf cədvəl
/// olmadıqda istisna ATMIRDI, ona görə burada <c>MarkSyncedAsync</c> işə düşürdü və
/// buferdəki hadisə heç yerə yazılmadan SİLİNMİŞ sayılırdı. İndi drain
/// <see cref="IAttendanceEventReplayTarget"/> yolunu seçir: o, buferə təkrar yazmır
/// (növbəni ikiqat artırmasın) və yazıla bilmirsə istisna atır — sətir buferdə QALIR,
/// <see cref="MaxAttempts"/>-dən sonra isə CRITICAL «poison» kimi görünür.
/// </para>
/// </summary>
public sealed class OfflineBufferDrainService : BackgroundService
{
    private readonly IOfflineBuffer _buffer;
    private readonly IAttendanceEventLogger _attendance;
    private readonly ILogger<OfflineBufferDrainService> _log;

    /// <summary>Turlar arası gözləmə — kiosk terminalında şəbəkə tez-tez qısa müddətə düşür.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    /// <summary>İlk turdan əvvəl gözləmə — açılışda DI/config qurulmasını gözləyirik.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);

    /// <summary>Bir turda emal olunan maksimum yazı.</summary>
    private const int BatchSize = 100;

    /// <summary>Bu qədər uğursuz cəhddən sonra sətir "poison" sayılır.</summary>
    private const int MaxAttempts = 10;

    public OfflineBufferDrainService(
        IOfflineBuffer buffer,
        IAttendanceEventLogger attendance,
        ILogger<OfflineBufferDrainService> log)
    {
        _buffer = buffer;
        _attendance = attendance;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false);
        }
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
                // Bir turun uğursuzluğu servisi dayandırmamalıdır — növbəti turda təkrar cəhd.
                _log.LogError(ex, "OFFLINE_DRAIN_CYCLE_FAILED — növbəti turda təkrar cəhd ediləcək.");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Bir drain turu. Test/diaqnostika üçün ayrıca çağırıla bilər.</summary>
    public async Task<int> DrainOnceAsync(CancellationToken ct = default)
    {
        var pending = await _buffer.ListPendingAsync(BatchSize, ct).ConfigureAwait(false);
        if (pending.Count == 0) return 0;

        _log.LogInformation("OFFLINE_DRAIN_START pending={Count}", pending.Count);

        var synced = 0;
        foreach (var op in pending)
        {
            if (ct.IsCancellationRequested) break;

            // Poison sətir — növbəni bloklamasın.
            if (op.AttemptCount >= MaxAttempts)
            {
                _log.LogCritical(
                    "OFFLINE_DRAIN_POISON id={Id} type={Type} tenant={Tenant} attempts={Attempts} lastError={Error} — " +
                    "bu yazı əl ilə araşdırılmalıdır (audit itkisi riski).",
                    op.Id, op.OperationType, op.TenantId, op.AttemptCount, op.LastError);
                continue;
            }

            try
            {
                var replayed = await ReplayAsync(op, ct).ConfigureAwait(false);
                if (replayed)
                {
                    await _buffer.MarkSyncedAsync(op.Id, ct).ConfigureAwait(false);
                    synced++;
                }
                else
                {
                    // Naməlum əməliyyat tipi — təkrar cəhd mənasızdır, amma sükutla atmırıq.
                    await _buffer.MarkFailedAsync(op.Id,
                        $"Naməlum əməliyyat tipi: {op.OperationType}", ct).ConfigureAwait(false);
                    _log.LogError("OFFLINE_DRAIN_UNKNOWN_TYPE id={Id} type={Type}", op.Id, op.OperationType);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Şəbəkə hələ düşükdürsə burada dayanırıq — qalan sətirlər növbəti turda
                // ardıcıllığı qorumaqla götürülür (order-of-arrival tələbi).
                await _buffer.MarkFailedAsync(op.Id, ex.Message, ct).ConfigureAwait(false);
                _log.LogWarning(ex,
                    "OFFLINE_DRAIN_ITEM_FAILED id={Id} type={Type} attempt={Attempt} — tur dayandırılır.",
                    op.Id, op.OperationType, op.AttemptCount + 1);
                break;
            }
        }

        if (synced > 0)
            _log.LogInformation("OFFLINE_DRAIN_DONE synced={Synced}/{Total}", synced, pending.Count);

        return synced;
    }

    /// <summary>
    /// Bir buferlənmiş əməliyyatı yenidən icra edir.
    /// <c>false</c> = əməliyyat tipi tanınmadı (təkrar cəhd faydasızdır).
    /// İstisna = uğursuzluq — sətir buferdə QALIR (növbəti turda təkrar cəhd olunur).
    /// </summary>
    private async Task<bool> ReplayAsync(BufferedOperation op, CancellationToken ct)
    {
        switch (op.OperationType)
        {
            case "attendance_event":
            {
                var evt = JsonSerializer.Deserialize<AttendanceEvent>(op.PayloadJson)
                    ?? throw new InvalidOperationException("attendance_event payload deserializasiya olunmadı.");

                // K-03: `LogAsync` DEYİL. Həmin metod uğursuzluqda hadisəni buferə YENİDƏN
                // yazır və istisna atmır — burada çağırılsaydı, hər tur növbəni ikiqat
                // artırar, üstəlik uğur kimi qəbul edilib `MarkSyncedAsync` işə düşərdi.
                if (_attendance is IAttendanceEventReplayTarget replayTarget)
                {
                    await replayTarget.ReplayAsync(evt, ct).ConfigureAwait(false);
                    return true;
                }

                // Test/in-memory adapterləri dar portu implement etməyə məcbur deyil.
                // Bu qolda uğuru istisna olmaması ilə ölçürük.
                await _attendance.LogAsync(evt, ct).ConfigureAwait(false);
                return true;
            }

            default:
                return false;
        }
    }
}
