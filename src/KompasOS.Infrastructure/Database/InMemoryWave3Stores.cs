using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Analytics;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.Domain.Dashboards;
using KompasOS.Core.Domain.FaceControl;
using KompasOS.Core.Domain.Performance;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;

namespace KompasOS.Infrastructure.Database;

// Bu fayl Wave 3 use-case-lərinin lazım gördüyü portların **in-memory fallback**
// impl-lərini saxlayır. Səbəb: WPF/DI konteyneri DSN olmadan da (bootstrap fazası,
// onboard flow) boot etsin deyə hər portun mütləq bir default implementasiyası
// olmalıdır. Real Supabase impl-ləri SupabaseWave3Repositories.cs-də.
// Bütün siniflər ConcurrentDictionary / SemaphoreSlim ilə thread-safe-dir — sinxron
// kontekstdən çağırılsalar belə birdən çox iş axını (JobRunner + UI) eyni instansiyanı
// paylaşır.

// ─────────────────────────── SCHEDULED JOBS ─────────────────────────── //

/// <summary>
/// <c>kompasos.scheduled_jobs</c> icarəsinin in-memory ekvivalenti. `AcquireAsync`
/// atomikdir (kilid altında check-and-insert), real DB-nin `INSERT ... ON CONFLICT
/// DO NOTHING` naxışı ilə eyni yarış-təhlükəsizliyi verir — testdə tək process olsa da,
/// eyni process-də iki JobRunner instansiyası eyni slotu QOŞMA götürə bilməz.
/// </summary>
public sealed class InMemoryScheduledJobRepository : IScheduledJobRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, string Key, DateTimeOffset Slot), Lease> _leases = new();
    private readonly object _gate = new();

    private sealed class Lease
    {
        public string InstanceId = string.Empty;
        public int Attempts;
        public DateTimeOffset LeasedUntil;
        public bool Succeeded;
        public bool Failed;
        public string? Detail;
    }

    public Task<bool> AcquireAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
        string instanceId, DateTimeOffset now, DateTimeOffset leasedUntil, int maxAttempts,
        CancellationToken ct = default)
    {
        // Kilid altda: (a) tamamlanmış slot — yox; (b) canlı icarə — yox; (c) cəhd tavanı — yox.
        lock (_gate)
        {
            var key = (tenantId, jobKey, scheduledFor);
            if (_leases.TryGetValue(key, out var lease))
            {
                if (lease.Succeeded) return Task.FromResult(false);
                if (lease.Attempts >= maxAttempts) return Task.FromResult(false);
                if (lease.LeasedUntil > now && lease.InstanceId != instanceId) return Task.FromResult(false);
                lease.InstanceId = instanceId;
                lease.LeasedUntil = leasedUntil;
                lease.Attempts++;
                lease.Failed = false;
                return Task.FromResult(true);
            }
            _leases[key] = new Lease { InstanceId = instanceId, LeasedUntil = leasedUntil, Attempts = 1 };
            return Task.FromResult(true);
        }
    }

    public Task<bool> MarkSucceededAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
        string instanceId, DateTimeOffset finishedAt, string? resultDetail, CancellationToken ct = default)
    {
        if (!_leases.TryGetValue((tenantId, jobKey, scheduledFor), out var lease)) return Task.FromResult(false);
        if (lease.InstanceId != instanceId) return Task.FromResult(false);
        lease.Succeeded = true;
        lease.Detail = resultDetail;
        return Task.FromResult(true);
    }

    public Task<bool> MarkFailedAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
        string instanceId, DateTimeOffset finishedAt, string error, CancellationToken ct = default)
    {
        if (!_leases.TryGetValue((tenantId, jobKey, scheduledFor), out var lease)) return Task.FromResult(false);
        if (lease.InstanceId != instanceId) return Task.FromResult(false);
        lease.Failed = true;
        lease.Detail = error;
        return Task.FromResult(true);
    }
}

/// <summary>Root parametrləri əvəzinə sadə defaults — Supabase impl <c>ISystemLimits</c>-dən oxuyur.</summary>
public sealed class InMemoryJobRunnerLimits : IJobRunnerLimits
{
    public Task<JobRunnerSettings> LoadAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(new JobRunnerSettings(NightlyHour: 3, LeaseMinutes: 15, MaxAttempts: 3, PollIntervalMinutes: 5));
}

// ─────────────────────────── AUDIT LOG READER ─────────────────────────── //

/// <summary>
/// <c>kompasos.audit_logs</c> oxu portunun in-memory versiyası. Yazma tərəfi
/// (<see cref="Core.UseCases.IAuditLog"/>) AYRICADIR — bu port yalnız Audit Viewer üçün.
/// </summary>
public sealed class InMemoryAuditLogReader : IAuditLogReader
{
    private readonly List<AuditEntry> _entries = new();
    private readonly object _gate = new();

    /// <summary>Test/dev üçün: hər hansı yazı portu bir AuditEntry yaradıb bura əlavə etsə,
    /// oxu portu onu görəcək. Prod-da bu Supabase impl-i ilə əvəzlənir.</summary>
    public void Append(AuditEntry entry)
    {
        lock (_gate) _entries.Add(entry);
    }

    public Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
        AuditFilter filters, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var query = _entries.AsEnumerable();
            if (!string.IsNullOrEmpty(filters.Action))
                query = query.Where(e => string.Equals(e.Action, filters.Action, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(filters.EntityType))
                query = query.Where(e => string.Equals(e.EntityType, filters.EntityType, StringComparison.OrdinalIgnoreCase));
            if (filters.ActorId.HasValue)
                query = query.Where(e => e.ActorId == filters.ActorId);
            if (filters.Since.HasValue)
                query = query.Where(e => e.OccurredAt >= filters.Since.Value);
            if (filters.Until.HasValue)
                query = query.Where(e => e.OccurredAt <= filters.Until.Value);
            if (!string.IsNullOrEmpty(filters.Search))
            {
                var s = filters.Search;
                query = query.Where(e =>
                    (e.ActorName ?? string.Empty).Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (e.Action ?? string.Empty).Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (e.Reason ?? string.Empty).Contains(s, StringComparison.OrdinalIgnoreCase));
            }
            var ordered = query.OrderByDescending(e => e.OccurredAt).ToList();
            var total = ordered.Count;
            var page = ordered.Skip(filters.Offset).Take(filters.Limit).ToList();
            return Task.FromResult<(IReadOnlyList<AuditEntry>, int)>((page, total));
        }
    }

    public Task<IReadOnlyList<string>> DistinctActionsAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var actions = _entries.Select(e => e.Action).Where(a => !string.IsNullOrEmpty(a))
                .Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal).ToList();
            return Task.FromResult<IReadOnlyList<string>>(actions);
        }
    }
}

// ─────────────────────────── SUPPORT ─────────────────────────── //

/// <summary>
/// <c>kompasos.support_tickets</c> + <c>kompasos.support_messages</c> in-memory ekvivalenti.
/// Yaddaşda tək aqreqat kimi saxlanır: tapılan thread mesajlarıyla birlikdə qayıdır.
/// </summary>
public sealed class InMemorySupportTicketRepository : ISupportTicketRepository
{
    /// <summary>
    /// Çatdırılma izləri — mesaj id-si → (istinad, vaxt). Ayrıca lüğətdir, çünki
    /// <see cref="SupportMessage"/> record-dur və sahəni yerində dəyişmək olmur.
    /// </summary>
    public ConcurrentDictionary<Guid, (string Reference, DateTimeOffset SentAt)> TelegramDeliveries { get; } = new();

    private sealed class TicketRow
    {
        public Guid TicketId;
        public Guid TenantId;
        public Guid OpenedBy;
        public string Subject = string.Empty;
        public SupportChannel Channel;
        public bool Urgent;
        public DateTimeOffset CreatedAt;
        public SupportTicketStatus Status = SupportTicketStatus.Open;
        public DateTimeOffset UpdatedAt;
        public List<SupportMessage> Messages = new();
        public Guid? FromStoreId;
        public Guid? ToStoreId;
    }

    private readonly ConcurrentDictionary<Guid, TicketRow> _tickets = new();

    public Task<Guid?> FindOpenTicketAsync(Guid tenantId, SupportChannel channel, Guid openedBy, CancellationToken ct = default)
    {
        // «Açıq»: Closed olmayan hər status (Resolved da etiraz pəncərəsi üçün açıq sayılır).
        var found = _tickets.Values
            .Where(t => t.TenantId == tenantId && t.OpenedBy == openedBy
                        && t.Channel == channel && t.Status.IsOpen())
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefault();
        return Task.FromResult(found?.TicketId);
    }

    public Task OpenTicketAsync(Guid ticketId, Guid tenantId, Guid openedBy, string subject,
        SupportChannel channel, bool urgent, DateTimeOffset createdAt,
        Guid? fromStoreId, Guid? toStoreId, CancellationToken ct = default)
    {
        _tickets[ticketId] = new TicketRow
        {
            FromStoreId = fromStoreId,
            ToStoreId = toStoreId,
            TicketId = ticketId, TenantId = tenantId, OpenedBy = openedBy,
            Subject = subject, Channel = channel, Urgent = urgent,
            CreatedAt = createdAt, UpdatedAt = createdAt, Status = SupportTicketStatus.Open,
        };
        return Task.CompletedTask;
    }

    public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default)
    {
        if (!_tickets.TryGetValue(ticketId, out var row)) return Task.FromResult<SupportThread?>(null);
        var thread = new SupportThread(
            TicketId: row.TicketId, Subject: row.Subject, Status: row.Status,
            CreatedAt: row.CreatedAt, Messages: row.Messages.OrderBy(m => m.CreatedAt).ToList(),
            Channel: row.Channel, OpenedBy: row.OpenedBy, IsUrgent: row.Urgent);
        return Task.FromResult<SupportThread?>(thread);
    }

    public Task AppendMessageAsync(TenantScope tenantScope, Guid messageId, Guid ticketId, Guid? senderId, string body,
        bool isFromDeveloper, bool fromTelegram, DateTimeOffset createdAt, CancellationToken ct = default)
    {
        if (!_tickets.TryGetValue(ticketId, out var row))
            throw new InvalidOperationException($"Müraciət tapılmadı: {ticketId}.");
        row.Messages.Add(new SupportMessage(messageId, ticketId, body, createdAt, isFromDeveloper,
            SenderId: senderId, FromTelegram: fromTelegram));
        row.UpdatedAt = createdAt;
        return Task.CompletedTask;
    }

    public Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default)
    {
        if (_tickets.TryGetValue(ticketId, out var row))
        {
            row.Status = status;
            row.UpdatedAt = at;
        }
        return Task.CompletedTask;
    }

    public Task RaiseUrgencyAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default)
    {
        if (_tickets.TryGetValue(ticketId, out var row)) row.Urgent = true;
        return Task.CompletedTask;
    }

    /// <summary>İstiqamətsiz: (A,B) və (B,A) eyni danışıqdır.</summary>
    public Task<Guid?> FindOpenBranchTicketAsync(
        Guid tenantId, Guid fromStoreId, Guid toStoreId, CancellationToken ct = default)
    {
        var found = _tickets.Values
            .Where(t => t.TenantId == tenantId
                        && t.Channel == SupportChannel.Branch
                        && t.Status.IsOpen()
                        && ((t.FromStoreId == fromStoreId && t.ToStoreId == toStoreId)
                         || (t.FromStoreId == toStoreId && t.ToStoreId == fromStoreId)))
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefault();
        return Task.FromResult(found?.TicketId);
    }

    /// <summary>Dəst — təkrar əlavə sükutla keçilir (unikal indeksin in-memory qarşılığı).</summary>
    public ConcurrentDictionary<Guid, HashSet<Guid>> Participants { get; } = new();

    public Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
        Guid? addedBy, DateTimeOffset at, CancellationToken ct = default)
    {
        var set = Participants.GetOrAdd(ticketId, _ => new HashSet<Guid>());
        lock (set)
        {
            foreach (var s in storeIds ?? Array.Empty<Guid>()) set.Add(s);
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// İzi lüğətdə saxlayır ki, testlər «Telegram-a getdi» faktını yoxlaya bilsin. Sükutlu
    /// no-op olsaydı, körpünün işlədiyini sübut edən yeganə yol real Telegram olardı.
    /// </summary>
    public Task RecordTelegramDeliveryAsync(
        TenantScope tenantScope, Guid messageId, string reference, DateTimeOffset sentAt, CancellationToken ct = default)
    {
        TelegramDeliveries[messageId] = (reference, sentAt);
        return Task.CompletedTask;
    }
}

/// <summary>Sürət-həddi sayğacının in-memory versiyası. Real DB trigger-inin əvəzinə
/// sadə sliding pəncərə: son N dəqiqədəki mesaj sayı hədddən çoxdursa lockout.</summary>
public sealed class InMemorySupportThrottleRepository : ISupportThrottleRepository
{
    private const int MaxMessagesPerMinute = 5;
    private const int LockoutMinutes = 10;

    private readonly ConcurrentDictionary<(Guid Tenant, Guid Employee), List<DateTimeOffset>> _sent = new();
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Employee), DateTimeOffset> _lockUntil = new();

    public Task<DateTimeOffset?> LockoutUntilAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        if (_lockUntil.TryGetValue((tenantId, employeeId), out var until))
            return Task.FromResult<DateTimeOffset?>(until);
        return Task.FromResult<DateTimeOffset?>(null);
    }

    public Task RegisterMessageAsync(Guid tenantId, Guid employeeId, DateTimeOffset at, CancellationToken ct = default)
    {
        var list = _sent.GetOrAdd((tenantId, employeeId), _ => new List<DateTimeOffset>());
        lock (list)
        {
            var minuteAgo = at.AddMinutes(-1);
            list.RemoveAll(t => t < minuteAgo);
            list.Add(at);
            if (list.Count > MaxMessagesPerMinute)
                _lockUntil[(tenantId, employeeId)] = at.AddMinutes(LockoutMinutes);
        }
        return Task.CompletedTask;
    }
}

// ─────────────────────────── REPORTING ─────────────────────────── //

/// <summary>Root hədləri əvəzinə sadə defaults — 366 gün (bir il).</summary>
public sealed class InMemoryReportingLimits : IReportingLimits
{
    public Task<int> GetMaxRangeDaysAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(366);
}

// ─────────────────────────── PERFORMANCE REVIEWS ─────────────────────────── //

public sealed class InMemoryPerformanceReviewRepository : IPerformanceReviewRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Employee, string Period), PerformanceReview> _byKey = new();

    public Task<PerformanceReview?> GetAsync(Guid tenantId, Guid employeeId, string period, CancellationToken ct = default) =>
        Task.FromResult(_byKey.TryGetValue((tenantId, employeeId, period), out var v) ? v : null);

    public Task SaveAsync(PerformanceReview review, CancellationToken ct = default)
    {
        _byKey[(review.TenantId, review.EmployeeId, review.Period)] = review;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PerformanceReview>> ListForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var list = _byKey.Values
            .Where(r => r.TenantId == tenantId && r.EmployeeId == employeeId)
            .OrderByDescending(r => r.Period, StringComparer.Ordinal)
            .ToList();
        return Task.FromResult<IReadOnlyList<PerformanceReview>>(list);
    }
}

/// <summary>KPI kataloqunun fallback-ı — Root <c>PERFORMANCE_REVIEW_KPI_CATALOG</c>-u yoxdursa
/// dörd universal KPI istifadə edilir (SPEC Faza 8 nümunəsi).</summary>
public sealed class InMemoryKpiCatalogProvider : IKpiCatalogProvider
{
    private static readonly IReadOnlyList<KpiDefinition> _default = new List<KpiDefinition>
    {
        new("QUALITY", "İş keyfiyyəti"),
        new("PUNCTUALITY", "Punktuallıq"),
        new("TEAMWORK", "Komanda işi"),
        new("INITIATIVE", "Təşəbbüs"),
    };
    public Task<IReadOnlyList<KpiDefinition>> GetKpiCatalogAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_default);
}

/// <summary>Bildiriş kanalı bağlı olmadıqda no-op — audit yenə use case-də yazılır.</summary>
public sealed class NoOpPerformanceReviewNotifier : IPerformanceReviewNotifier
{
    public Task NotifyReviewRecordedAsync(Guid tenantId, Guid employeeId, string period, CancellationToken ct = default) =>
        Task.CompletedTask;
}

// ─────────────────────────── ATTRITION RISK ─────────────────────────── //

public sealed class InMemoryAttritionSignalProvider : IAttritionSignalProvider
{
    private readonly ConcurrentDictionary<Guid, List<EmployeeAttritionSignals>> _byTenant = new();

    /// <summary>Test-hook: siqnal siyahısı əvvəlcədən doldurulur.</summary>
    public void Seed(Guid tenantId, IEnumerable<EmployeeAttritionSignals> signals)
    {
        _byTenant[tenantId] = new List<EmployeeAttritionSignals>(signals);
    }

    public Task<IReadOnlyList<EmployeeAttritionSignals>> ListSignalsAsync(
        Guid tenantId, int windowMonths, DateOnly asOf, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<EmployeeAttritionSignals>>(
            _byTenant.TryGetValue(tenantId, out var list) ? list : new List<EmployeeAttritionSignals>());
}

public sealed class InMemoryAttritionRiskScoreRepository : IAttritionRiskScoreRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Employee), AttritionRiskScore> _latest = new();

    public Task<AttritionRiskScore?> GetLatestForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
        Task.FromResult(_latest.TryGetValue((tenantId, employeeId), out var v) ? v : null);

    public Task SaveAsync(AttritionRiskScore score, CancellationToken ct = default)
    {
        _latest[(score.TenantId, score.EmployeeId)] = score;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AttritionRiskScore>> ListLatestForTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = _latest.Values.Where(v => v.TenantId == tenantId).ToList();
        return Task.FromResult<IReadOnlyList<AttritionRiskScore>>(list);
    }
}

/// <summary>Real bildiriş kanalı qoşulmayıbsa no-op — use case orderi qorumaq üçün onsuz da
/// iki AYRI metod çağırır (bax <see cref="IAttritionRiskNotifier"/>).</summary>
public sealed class NoOpAttritionRiskNotifier : IAttritionRiskNotifier
{
    public Task NotifyStoreManagerAsync(Guid tenantId, Guid storeId, Guid employeeId,
        AttritionScoreResult result, CancellationToken ct = default) => Task.CompletedTask;
    public Task NotifyHrAdminBroadcastAsync(Guid tenantId, Guid employeeId,
        AttritionScoreResult result, CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class InMemoryAttritionRiskLimits : IAttritionRiskLimits
{
    private static readonly AttritionWeights _weights = new(
        FineTrendWeight: 10, AttendanceViolationWeight: 15, NewHireRiskPoints: 20,
        NewHireThresholdMonths: 6, LeaveUsageWeight: 15, WindowMonths: 6, HighRiskThreshold: 60);

    public Task<AttritionWeights> GetWeightsAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_weights);

    public Task<int> GetMonthlyLeaveMinutesLimitAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(480);   // 8 saat/ay defolt
}

// ─────────────────────────── BEHAVIOR BASELINE ─────────────────────────── //

public sealed class InMemoryBehaviorBaselineRepository : IBehaviorBaselineRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Employee), BehaviorBaseline> _latest = new();

    public Task SaveAsync(BehaviorBaseline baseline, CancellationToken ct = default)
    {
        _latest[(baseline.TenantId, baseline.EmployeeId)] = baseline;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<BehaviorBaseline>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = _latest.Values.Where(v => v.TenantId == tenantId).ToList();
        return Task.FromResult<IReadOnlyList<BehaviorBaseline>>(list);
    }
}

public sealed class InMemoryCheckInHistoryReader : ICheckInHistoryReader
{
    private readonly List<CheckInObservation> _observations = new();
    private readonly object _gate = new();

    public void Seed(IEnumerable<CheckInObservation> items)
    {
        lock (_gate) { _observations.Clear(); _observations.AddRange(items); }
    }

    public Task<IReadOnlyList<CheckInObservation>> ListCheckInsAsync(
        Guid tenantId, DateOnly since, DateOnly until, CancellationToken ct = default)
    {
        lock (_gate)
        {
            // Tenant süzgəci yoxdur — in-memory: bütün müşahidələri qaytarır (test data-driven).
            var result = _observations
                .Where(o => DateOnly.FromDateTime(o.CheckedInAtUtc.UtcDateTime) >= since
                         && DateOnly.FromDateTime(o.CheckedInAtUtc.UtcDateTime) <= until)
                .ToList();
            return Task.FromResult<IReadOnlyList<CheckInObservation>>(result);
        }
    }
}

public sealed class InMemoryBehaviorBaselineLimits : IBehaviorBaselineLimits
{
    public Task<int> GetWindowDaysAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(30);
}

// ─────────────────────────── PAIR CORRELATION ─────────────────────────── //

public sealed class InMemoryPairCheckInHistoryReader : IPairCheckInHistoryReader
{
    private readonly List<EmployeeDailyCheckIn> _items = new();
    private readonly object _gate = new();

    public void Seed(IEnumerable<EmployeeDailyCheckIn> items)
    {
        lock (_gate) { _items.Clear(); _items.AddRange(items); }
    }

    public Task<IReadOnlyList<EmployeeDailyCheckIn>> ListCheckInsAsync(
        Guid tenantId, DateOnly since, DateOnly until, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var result = _items.Where(i => i.LocalDay >= since && i.LocalDay <= until).ToList();
            return Task.FromResult<IReadOnlyList<EmployeeDailyCheckIn>>(result);
        }
    }
}

public sealed class InMemoryPairCorrelationLimits : IPairCorrelationLimits
{
    private static readonly PairCorrelationSettings _defaults = new(
        CorrelationThresholdPercent: 70, MinSharedDays: 10, SyncMinutes: 5, WindowDays: 30);
    public Task<PairCorrelationSettings> LoadAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_defaults);
}

// ─────────────────────────── LABOR COMPLIANCE ─────────────────────────── //

public sealed class InMemoryLaborShiftReader : ILaborShiftReader
{
    private readonly List<StoredShift> _shifts = new();
    private readonly object _gate = new();

    public void Seed(IEnumerable<StoredShift> items)
    {
        lock (_gate) { _shifts.Clear(); _shifts.AddRange(items); }
    }

    public Task<IReadOnlyList<StoredShift>> ListRangeAsync(Guid tenantId, Guid employeeId,
        DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        lock (_gate)
        {
            var result = _shifts
                .Where(s => s.EmployeeId == employeeId && s.ShiftDate >= start && s.ShiftDate <= end)
                .ToList();
            return Task.FromResult<IReadOnlyList<StoredShift>>(result);
        }
    }
}

public sealed class InMemoryLaborLimitsProvider : ILaborLimitsProvider
{
    private static readonly LaborLimits _defaults = LaborLimits.Sanitize(
        minRestHours: 11, mandatoryBreakMinutes: 30, breakRequiredAfterHours: 6, maxConsecutiveWorkDays: 6);
    public Task<LaborLimits> LoadAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_defaults);
}

// ─────────────────────────── FACE DUPLICATES ─────────────────────────── //

public sealed class InMemoryFaceProfileReader : IFaceProfileReader
{
    private readonly ConcurrentDictionary<Guid, List<FaceProfileSnapshot>> _byTenant = new();

    public void Seed(Guid tenantId, IEnumerable<FaceProfileSnapshot> profiles) =>
        _byTenant[tenantId] = new List<FaceProfileSnapshot>(profiles);

    public Task<IReadOnlyList<FaceProfileSnapshot>> ListAllProfilesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<FaceProfileSnapshot>>(
            _byTenant.TryGetValue(tenantId, out var list) ? list : new List<FaceProfileSnapshot>());
}

// ─────────────────────────── EXPORT CORRECTION ─────────────────────────── //

public sealed class InMemoryExportCorrectionRepository : IExportCorrectionRepository
{
    private readonly List<ExportCorrection> _entries = new();
    private readonly object _gate = new();

    public Task SaveAsync(ExportCorrection entry, CancellationToken cancellationToken = default)
    {
        lock (_gate) _entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ExportCorrection>> ListForRangeAsync(Guid tenantId, string exportType,
        DateOnly start, DateOnly end, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var list = _entries
                .Where(c => c.TenantId == tenantId && c.ExportType == exportType
                         && c.TargetDate >= start && c.TargetDate <= end)
                .ToList();
            return Task.FromResult<IReadOnlyList<ExportCorrection>>(list);
        }
    }
}

// ─────────────────────────── DASHBOARD LAYOUT ─────────────────────────── //

public sealed class InMemoryDashboardLayoutStore : IDashboardLayoutStore
{
    // `null` = heç vaxt qurulmayıb (defolt). Boş siyahı = tam gizli.
    private readonly ConcurrentDictionary<Guid, IReadOnlyList<string>> _byEmployee = new();

    public Task<IReadOnlyList<string>?> LoadAsync(Guid employeeId, CancellationToken ct = default) =>
        Task.FromResult(_byEmployee.TryGetValue(employeeId, out var v) ? v : null);

    public Task SaveAsync(Guid employeeId, IReadOnlyList<string> layout, CancellationToken ct = default)
    {
        _byEmployee[employeeId] = new List<string>(layout);
        return Task.CompletedTask;
    }
}

/// <summary>Kataloq DB-də saxlanmır — kod tərəfindəki modul kataloqundan gəlir.
/// Real quraşdırmada eyni siyahı, tenant-ın modul-flag-larına görə süzülür.</summary>
public sealed class InMemoryDashboardCatalogProvider : IDashboardCatalogProvider
{
    private static readonly IReadOnlyList<DashboardWidget> _catalog = new List<DashboardWidget>
    {
        new("attendance_today", "Bugünkü davamiyyət", "İşçilərin bugünkü giriş/çıxış vəziyyəti", null, "attendance"),
        new("fines_pending", "Nəşr gözləyən cərimələr", "Pending Review statusunda olan cərimələr", "can_review_fines", "fines"),
        new("kpi_summary", "KPI xülasəsi", "Aktiv KPI göstəriciləri", null, "reports"),
        new("alerts_high_risk", "Yüksək risk siqnalları", "Attrition + davranış anomaliyaları", "can_view_analytics", "analytics"),
    };
    public Task<IReadOnlyList<DashboardWidget>> GetCatalogAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_catalog);
}

public sealed class InMemoryDashboardLayoutLimits : IDashboardLayoutLimits
{
    public Task<int> GetGridColumnsAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(DashboardLayoutCatalog.MaxGridColumns);
}
