using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <b>FAZA 6 / K-03 — «SİNXRONLAŞDI» YALANININ REGRESSİYASI.</b>
///
/// <para>
/// <b>Qüsur nə idi:</b> <c>PostgresAttendanceEventLogger.LogAsync</c> hədəf cədvəl
/// (<c>kompasos.attendance_events</c>, canlı sxemdə YOXDUR) tapılmadıqda istisna ATMIRDI —
/// INSERT sadəcə atlanırdı. <c>OfflineBufferDrainService</c> isə uğuru «istisna olmaması»
/// ilə ölçdüyü üçün sətri <c>MarkSyncedAsync</c> ilə silinmiş sayırdı. Nəticə: işçinin
/// giriş/çıxış hadisəsi nə DB-yə düşürdü, nə buferdə qalırdı — <b>sükutlu, geri dönməz
/// məlumat itkisi</b>. Ayın sonunda davamiyyət hesabatı boş olurdu.
/// </para>
/// <para>
/// Bu testlər drain-in müqaviləsini kilidləyir: <b>yazıla bilməyən hadisə buferdə QALIR</b>
/// və uğursuzluq görünən olur.
/// </para>
/// </summary>
public class OfflineBufferDrainNoSilentLossTests
{
    // ─────────────── test ikiqatları ───────────────

    private sealed class FakeBuffer : IOfflineBuffer
    {
        private readonly List<BufferedOperation> _pending = new();
        public readonly List<long> Synced = new();
        public readonly List<(long Id, string Error)> Failed = new();
        public readonly List<(Guid Tenant, string Type, string Payload)> Enqueued = new();

        public void Seed(BufferedOperation op) => _pending.Add(op);

        public Task<long> EnqueueAsync(Guid tenantId, string operationType, string payloadJson, CancellationToken ct = default)
        {
            Enqueued.Add((tenantId, operationType, payloadJson));
            return Task.FromResult((long)Enqueued.Count);
        }

        public Task<IReadOnlyList<BufferedOperation>> ListPendingAsync(int limit = 100, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BufferedOperation>>(_pending.Take(limit).ToList());

        public Task MarkSyncedAsync(long id, CancellationToken ct = default)
        {
            Synced.Add(id);
            _pending.RemoveAll(o => o.Id == id);
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(long id, string error, CancellationToken ct = default)
        {
            Failed.Add((id, error));
            return Task.CompletedTask;
        }

        public Task<OfflineBufferStats> GetStatsAsync(CancellationToken ct = default) =>
            Task.FromResult(new OfflineBufferStats(_pending.Count, Failed.Count, null));
    }

    /// <summary>
    /// Hədəf cədvəli olmayan logger-in davranışını təqlid edir: <see cref="LogAsync"/>
    /// SAKİT qayıdır (real impl-də hadisə buferə düşür), <see cref="ReplayAsync"/> isə
    /// UCADAN düşür.
    /// </summary>
    private sealed class TargetMissingLogger : IAttendanceEventLogger, IAttendanceEventReplayTarget
    {
        public int LogCalls;
        public int ReplayCalls;

        public Task LogAsync(AttendanceEvent evt, CancellationToken ct = default)
        {
            LogCalls++;
            return Task.CompletedTask;   // köhnə (qüsurlu) davranış: sükutla uğur
        }

        public Task ReplayAsync(AttendanceEvent evt, CancellationToken ct = default)
        {
            ReplayCalls++;
            throw new AttendanceEventTargetMissingException(PostgresAttendanceEventLogger.TargetMissingMessage);
        }
    }

    /// <summary>Hədəf cədvəl mövcud olan hal — hadisə həqiqətən yazılır.</summary>
    private sealed class WorkingLogger : IAttendanceEventLogger, IAttendanceEventReplayTarget
    {
        public int ReplayCalls;
        public Task LogAsync(AttendanceEvent evt, CancellationToken ct = default) => Task.CompletedTask;
        public Task ReplayAsync(AttendanceEvent evt, CancellationToken ct = default)
        {
            ReplayCalls++;
            return Task.CompletedTask;
        }
    }

    private static BufferedOperation SeedRow(long id = 1, int attempts = 0)
    {
        var evt = new AttendanceEvent(
            TenantId: Guid.NewGuid(),
            EmployeeId: Guid.NewGuid(),
            StoreId: null,
            Type: AttendanceEventType.SessionStart,
            OccurredAtUtc: DateTimeOffset.UtcNow);
        return new BufferedOperation(id, evt.TenantId, "attendance_event",
            JsonSerializer.Serialize(evt), DateTimeOffset.UtcNow, attempts, null);
    }

    private static OfflineBufferDrainService Build(IOfflineBuffer buffer, IAttendanceEventLogger logger) =>
        new(buffer, logger, NullLogger<OfflineBufferDrainService>.Instance);

    // ─────────────── testlər ───────────────

    /// <summary>
    /// ƏSAS REGRESSİYA: hədəf cədvəl yoxdursa sətir HEÇ VAXT «sinxronlaşdı» işarələnmir.
    /// </summary>
    [Fact]
    public async Task Unwritable_Event_Is_Never_Marked_Synced()
    {
        var buffer = new FakeBuffer();
        buffer.Seed(SeedRow());
        var drain = Build(buffer, new TargetMissingLogger());

        var synced = await drain.DrainOnceAsync();

        Assert.Equal(0, synced);
        Assert.Empty(buffer.Synced);
    }

    /// <summary>Uğursuzluq qeydə alınır — sətir buferdə qalır və səbəbi görünür.</summary>
    [Fact]
    public async Task Unwritable_Event_Is_Marked_Failed_With_A_Reason()
    {
        var buffer = new FakeBuffer();
        buffer.Seed(SeedRow(id: 42));
        var drain = Build(buffer, new TargetMissingLogger());

        await drain.DrainOnceAsync();

        var failure = Assert.Single(buffer.Failed);
        Assert.Equal(42, failure.Id);
        Assert.Contains("attendance_events", failure.Error, StringComparison.Ordinal);
    }

    /// <summary>
    /// Drain <c>LogAsync</c> ÇAĞIRMAMALIDIR: həmin metod uğursuzluqda hadisəni buferə
    /// YENİDƏN yazır — hər tur növbəni ikiqat artırardı.
    /// </summary>
    [Fact]
    public async Task Drain_Uses_The_Replay_Port_Not_LogAsync()
    {
        var buffer = new FakeBuffer();
        buffer.Seed(SeedRow());
        var logger = new TargetMissingLogger();

        await Build(buffer, logger).DrainOnceAsync();

        Assert.Equal(1, logger.ReplayCalls);
        Assert.Equal(0, logger.LogCalls);
        Assert.Empty(buffer.Enqueued);   // növbə böyümür
    }

    /// <summary>Hədəf mövcud olduqda normal axın pozulmur — sətir sinxronlaşır.</summary>
    [Fact]
    public async Task Writable_Event_Is_Marked_Synced()
    {
        var buffer = new FakeBuffer();
        buffer.Seed(SeedRow(id: 7));
        var logger = new WorkingLogger();

        var synced = await Build(buffer, logger).DrainOnceAsync();

        Assert.Equal(1, synced);
        Assert.Equal(new long[] { 7 }, buffer.Synced);
        Assert.Equal(1, logger.ReplayCalls);
        Assert.Empty(buffer.Failed);
    }

    /// <summary>
    /// Poison sətir (cəhd həddi keçib) növbəni bloklamır və SÜKUTLA silinmir —
    /// nə sinxron, nə də yeni uğursuzluq qeydi; sətir buferdə əl ilə araşdırılmaq üçün qalır.
    /// </summary>
    [Fact]
    public async Task Poison_Row_Is_Neither_Synced_Nor_Silently_Dropped()
    {
        var buffer = new FakeBuffer();
        buffer.Seed(SeedRow(id: 3, attempts: 10));
        var logger = new TargetMissingLogger();

        var synced = await Build(buffer, logger).DrainOnceAsync();

        Assert.Equal(0, synced);
        Assert.Empty(buffer.Synced);
        Assert.Equal(0, logger.ReplayCalls);   // təkrar cəhd edilmir
        Assert.Single(await buffer.ListPendingAsync());   // sətir YERİNDƏ qalır
    }

    /// <summary>Naməlum əməliyyat tipi də sükutla atılmır.</summary>
    [Fact]
    public async Task Unknown_Operation_Type_Is_Marked_Failed()
    {
        var buffer = new FakeBuffer();
        buffer.Seed(new BufferedOperation(9, Guid.NewGuid(), "naməlum_tip", "{}",
            DateTimeOffset.UtcNow, 0, null));

        await Build(buffer, new WorkingLogger()).DrainOnceAsync();

        Assert.Empty(buffer.Synced);
        Assert.Single(buffer.Failed);
    }
}
