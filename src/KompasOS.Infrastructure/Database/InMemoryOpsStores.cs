using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.Domain.Campaigns;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.Digests;
using KompasOS.Core.Domain.Overtime;
using KompasOS.Core.Domain.PosThresholds;
using KompasOS.Core.Domain.SalesReview;
using KompasOS.Core.Domain.SyncConflicts;
using KompasOS.Core.UseCases;

namespace KompasOS.Infrastructure.Database;

// Bu fayl POS/Ops/Analytics cluster üçün **in-memory fallback impl-ləri** saxlayır.
// Real Supabase impl-ləri Supabase*Repository fayllarındadır. Bunlar DI konteynerdə
// DSN olmadan da app boot etsin deyə hazırdır və test-lərdə deterministik simulyasiya
// üçün istifadə edilir (ConcurrentDictionary → thread-safe read/write).

// ─────────────────────────── CATALOG ─────────────────────────── //

/// <summary><c>kompasos.catalog_items</c> — üç kataloqun in-memory fallback-ı.
/// Soft-delete: <see cref="WorkMode.Deactivate"/> və s. IsActive-i yalançı edir,
/// SİLMİR — audit izini pozmasın (bax <see cref="CatalogManagementUseCase"/> başlığı).</summary>
public sealed class InMemoryCatalogRepository : ICatalogRepository
{
    private readonly ConcurrentDictionary<Guid, WorkMode> _workModes = new();
    private readonly ConcurrentDictionary<Guid, FineTypeCatalogItem> _fineTypes = new();
    private readonly ConcurrentDictionary<Guid, LeaveTypeCatalogItem> _leaveTypes = new();

    public Task<WorkMode?> GetWorkModeAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_workModes.TryGetValue(id, out var v) ? v : null);

    public Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var list = new List<WorkMode>();
        foreach (var v in _workModes.Values)
            if (v.TenantId == tenantId && (includeInactive || v.IsActive))
                list.Add(v);
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return Task.FromResult<IReadOnlyList<WorkMode>>(list);
    }

    public Task SaveWorkModeAsync(WorkMode entry, CancellationToken ct = default)
    {
        _workModes[entry.Id] = entry;
        return Task.CompletedTask;
    }

    public Task<FineTypeCatalogItem?> GetFineTypeAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_fineTypes.TryGetValue(id, out var v) ? v : null);

    public Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var list = new List<FineTypeCatalogItem>();
        foreach (var v in _fineTypes.Values)
            if (v.TenantId == tenantId && (includeInactive || v.IsActive))
                list.Add(v);
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return Task.FromResult<IReadOnlyList<FineTypeCatalogItem>>(list);
    }

    public Task SaveFineTypeAsync(FineTypeCatalogItem entry, CancellationToken ct = default)
    {
        _fineTypes[entry.Id] = entry;
        return Task.CompletedTask;
    }

    public Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_leaveTypes.TryGetValue(id, out var v) ? v : null);

    public Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var list = new List<LeaveTypeCatalogItem>();
        foreach (var v in _leaveTypes.Values)
            if (v.TenantId == tenantId && (includeInactive || v.IsActive))
                list.Add(v);
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return Task.FromResult<IReadOnlyList<LeaveTypeCatalogItem>>(list);
    }

    public Task SaveLeaveTypeAsync(LeaveTypeCatalogItem entry, CancellationToken ct = default)
    {
        _leaveTypes[entry.Id] = entry;
        return Task.CompletedTask;
    }
}

// ─────────────────────────── CAMPAIGN PERIOD ─────────────────────────── //

/// <summary><c>kompasos.campaign_periods</c> — promosyon dövrləri in-memory.</summary>
public sealed class InMemoryCampaignPeriodRepository : ICampaignPeriodRepository
{
    private readonly ConcurrentDictionary<Guid, CampaignPeriod> _byId = new();

    public Task<CampaignPeriod?> GetAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_byId.TryGetValue(id, out var v) ? v : null);

    public Task<IReadOnlyList<CampaignPeriod>> ListAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var list = new List<CampaignPeriod>();
        foreach (var v in _byId.Values)
            if (v.TenantId == tenantId && (includeInactive || v.IsActive))
                list.Add(v);
        list.Sort((a, b) => b.StartDate.CompareTo(a.StartDate));
        return Task.FromResult<IReadOnlyList<CampaignPeriod>>(list);
    }

    public Task SaveAsync(CampaignPeriod period, CancellationToken ct = default)
    {
        _byId[period.Id] = period;
        return Task.CompletedTask;
    }
}

// ─────────────────────────── POS THRESHOLD ─────────────────────────── //

/// <summary><c>kompasos.pos_permission_thresholds</c> — tenant+employee kompozit açar
/// (bir işçiyə bir aktiv siyasət). Deaktiv sətir də saxlanır (audit izi).</summary>
public sealed class InMemoryPosThresholdRepository : IPosThresholdRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Employee), PosPermissionThreshold> _byKey = new();

    public Task<PosPermissionThreshold?> GetForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
        Task.FromResult(_byKey.TryGetValue((tenantId, employeeId), out var v) ? v : null);

    public Task SaveAsync(PosPermissionThreshold threshold, CancellationToken ct = default)
    {
        _byKey[(threshold.TenantId, threshold.EmployeeId)] = threshold;
        return Task.CompletedTask;
    }
}

/// <summary>Rol lookup — test-lərdə deterministik. Real impl <see cref="SupabasePosThresholdRoleLookup"/>
/// <c>kompasos.employees.role</c>-a baxır.</summary>
public sealed class InMemoryPosThresholdRoleLookup : IPosThresholdRoleLookup
{
    private readonly ConcurrentDictionary<Guid, SystemRole> _roles = new();

    public void Set(Guid employeeId, SystemRole role) => _roles[employeeId] = role;

    public Task<SystemRole?> GetRoleAsync(Guid employeeId, CancellationToken ct = default) =>
        Task.FromResult<SystemRole?>(_roles.TryGetValue(employeeId, out var r) ? r : null);
}

// ─────────────────────────── SALES REVIEW ─────────────────────────── //

/// <summary><c>kompasos.sales_review_queue</c> — offline uyğunlaşdırılmamış satışlar.
/// Frozen record: <see cref="SalesReviewItem"/> immutable — dəyişiklik YENİ record.</summary>
public sealed class InMemorySalesReviewQueueRepository : ISalesReviewQueueRepository
{
    private readonly ConcurrentDictionary<Guid, QueueRow> _byTx = new();

    public Task<SalesReviewItem?> GetAsync(Guid transactionId, CancellationToken ct = default) =>
        Task.FromResult(_byTx.TryGetValue(transactionId, out var row) ? row.Item : null);

    public Task<IReadOnlyList<SalesReviewItem>> ListQueueAsync(Guid tenantId, Guid? serverId, int limit, CancellationToken ct = default)
    {
        var list = new List<SalesReviewItem>();
        foreach (var row in _byTx.Values)
        {
            if (row.MatchedAt is not null) continue; // yalnız açıq növbə
            // tenant süzgəci: bu in-memory versiyada TransactionId biryönlü açardır — filtri
            // simulyasiya etmək üçün row.TenantId istifadə olunur (aşağıda saxlanılır).
            if (row.TenantId != tenantId) continue;
            list.Add(row.Item);
            if (list.Count >= limit) break;
        }
        list.Sort((a, b) => a.TransactionDate.CompareTo(b.TransactionDate));
        return Task.FromResult<IReadOnlyList<SalesReviewItem>>(list);
    }

    public Task<int> QueueSizeAsync(Guid tenantId, CancellationToken ct = default)
    {
        var count = 0;
        foreach (var row in _byTx.Values)
            if (row.TenantId == tenantId && row.MatchedAt is null) count++;
        return Task.FromResult(count);
    }

    public Task AssignAsync(Guid transactionId, Guid employeeId, Guid? storeId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default)
    {
        if (!_byTx.TryGetValue(transactionId, out var row)) return Task.CompletedTask;
        var reassigned = row.Item.Reassign(employeeId, row.Item.SuggestedEmployeeName);
        _byTx[transactionId] = row with { Item = reassigned with { StoreId = storeId ?? row.Item.StoreId }, MatchedAt = matchedAt, MatchedBy = matchedBy };
        return Task.CompletedTask;
    }

    public Task ConfirmAsync(Guid transactionId, Guid matchedBy, DateTimeOffset matchedAt, CancellationToken ct = default)
    {
        if (!_byTx.TryGetValue(transactionId, out var row)) return Task.CompletedTask;
        _byTx[transactionId] = row with { Item = row.Item.ConfirmMatch(), MatchedAt = matchedAt, MatchedBy = matchedBy };
        return Task.CompletedTask;
    }

    /// <summary>Test-lərin sətir əlavə etməsi üçün — real DB-də ETL bunu 1C sync-dən yığır.</summary>
    public void Seed(Guid tenantId, SalesReviewItem item) =>
        _byTx[item.TransactionId] = new QueueRow(tenantId, item, null, null);

    private sealed record QueueRow(Guid TenantId, SalesReviewItem Item, DateTimeOffset? MatchedAt, Guid? MatchedBy);
}

/// <summary>Xal düzəlişi — log-only. Real impl <see cref="SalesPointsUseCase"/>-ə bağlanır.</summary>
public sealed class InMemorySalesPointsAdjuster : ISalesPointsAdjuster
{
    public record TransferRecord(
        Guid TenantId, Guid TransactionId, Guid? FromEmployeeId, Guid ToEmployeeId,
        Guid StoreId, decimal GrossAmount, Guid ActorId, string Reason);

    private readonly ConcurrentQueue<TransferRecord> _transfers = new();
    public IReadOnlyCollection<TransferRecord> Transfers => _transfers.ToArray();

    public Task TransferForTransactionAsync(
        Guid tenantId, Guid transactionId,
        Guid? fromEmployeeId, Guid toEmployeeId,
        Guid storeId, decimal grossAmount,
        Guid actorId, string reason,
        CancellationToken ct = default)
    {
        _transfers.Enqueue(new TransferRecord(tenantId, transactionId, fromEmployeeId, toEmployeeId, storeId, grossAmount, actorId, reason));
        return Task.CompletedTask;
    }
}

// ─────────────────────────── SYNC CONFLICTS ─────────────────────────── //

/// <summary><c>kompasos.sync_conflicts</c> — açıq (resolved_at IS NULL) sətirlər.
/// APPEND-ONLY: konflikt həll olunduqda sətir SİLİNMİR, sadəcə resolved_at qeyd edilir.</summary>
public sealed class InMemorySyncConflictRepository : ISyncConflictRepository
{
    private readonly ConcurrentDictionary<Guid, ConflictRow> _byId = new();
    // Hədəf yazı simulyasiyası — real DB-də ApplyLocalVersion CRUD çağırışına çevrilir.
    private readonly ConcurrentDictionary<(string Table, string Id), IReadOnlyDictionary<string, object?>> _targets = new();

    public Task<SyncConflict?> GetAsync(Guid conflictId, CancellationToken ct = default) =>
        Task.FromResult(_byId.TryGetValue(conflictId, out var row) ? row.Conflict : null);

    public Task<IReadOnlyList<SyncConflict>> ListOpenAsync(Guid tenantId, int limit, CancellationToken ct = default)
    {
        var list = new List<SyncConflict>();
        foreach (var row in _byId.Values)
        {
            if (row.ResolvedAt is not null) continue;
            if (row.Conflict.TenantId != tenantId) continue;
            list.Add(row.Conflict);
            if (list.Count >= limit) break;
        }
        list.Sort((a, b) => a.DetectedAt.CompareTo(b.DetectedAt));
        return Task.FromResult<IReadOnlyList<SyncConflict>>(list);
    }

    public Task<int> OpenCountAsync(Guid tenantId, CancellationToken ct = default)
    {
        var count = 0;
        foreach (var row in _byId.Values)
            if (row.ResolvedAt is null && row.Conflict.TenantId == tenantId) count++;
        return Task.FromResult(count);
    }

    public Task<bool> ResolveAsync(Guid conflictId, ConflictResolution resolution,
        Guid resolvedBy, DateTimeOffset resolvedAt, string note, CancellationToken ct = default)
    {
        // Atomik sahiblənmə: yalnız hələ açıqsa bağlanır (real DB-də
        // `UPDATE ... WHERE resolved_at IS NULL RETURNING 1` — burada CAS ilə eyni məna).
        if (!_byId.TryGetValue(conflictId, out var row)) return Task.FromResult(false);
        if (row.ResolvedAt is not null) return Task.FromResult(false);
        var claimed = row with { ResolvedAt = resolvedAt, ResolvedBy = resolvedBy, Resolution = resolution, Note = note };
        var won = _byId.TryUpdate(conflictId, claimed, row);
        return Task.FromResult(won);
    }

    public Task<int> ApplyLocalVersionAsync(string tableName, string recordId,
        IReadOnlyDictionary<string, object?> localVersion, CancellationToken ct = default)
    {
        var key = (tableName, recordId);
        if (!_targets.ContainsKey(key)) return Task.FromResult(0);
        _targets[key] = localVersion;
        return Task.FromResult(1);
    }

    /// <summary>Test-lərin konflikt əlavə etməsi üçün.</summary>
    public void Seed(SyncConflict conflict) =>
        _byId[conflict.Id] = new ConflictRow(conflict, null, null, null, null);

    /// <summary>Test-lərin hədəf sətri "mövcud" simulyasiyası — ApplyLocalVersion 1 qaytarsın deyə.</summary>
    public void SeedTargetRow(string tableName, string recordId, IReadOnlyDictionary<string, object?> remote) =>
        _targets[(tableName, recordId)] = remote;

    private sealed record ConflictRow(
        SyncConflict Conflict,
        DateTimeOffset? ResolvedAt,
        Guid? ResolvedBy,
        ConflictResolution? Resolution,
        string? Note);
}

// ─────────────────────────── FINE BATCH QUERIES ─────────────────────────── //

/// <summary>Fine icmalı üçün toplu sayğaclar — in-memory sadə sayğac.
/// Test-lər <see cref="Set"/> ilə mock dəyər yerləşdirir; DI real işdə
/// <see cref="SupabaseFineBatchQueries"/> istifadə edir.</summary>
public sealed class InMemoryFineBatchQueries : IFineBatchQueries
{
    private readonly ConcurrentDictionary<Guid, int> _undecidedByTenant = new();

    public void Set(Guid tenantId, int count) => _undecidedByTenant[tenantId] = count;

    public Task<int> UndecidedAppealCountAsync(Guid tenantId, CancellationToken ct = default) =>
        Task.FromResult(_undecidedByTenant.TryGetValue(tenantId, out var c) ? c : 0);
}

// ─────────────────────────── OVERTIME ─────────────────────────── //

/// <summary><c>kompasos.overtime_log</c> — bir işçi-gün üçün TƏK sətir (UNIQUE),
/// UPSERT ilə yenilənir. Bu in-memory versiya (TenantId, EmployeeId, WorkDate) kompozit
/// açarla eyni davranışı təqlid edir.</summary>
public sealed class InMemoryOvertimeLogRepository : IOvertimeLogRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Employee, DateOnly Date), OvertimeRecord> _byKey = new();

    public Task SaveAsync(OvertimeRecord record, CancellationToken ct = default)
    {
        _byKey[(record.TenantId, record.EmployeeId, record.WorkDate)] = record;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<OvertimeRecord>> ListForPeriodAsync(Guid tenantId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var list = new List<OvertimeRecord>();
        foreach (var v in _byKey.Values)
            if (v.TenantId == tenantId && v.WorkDate >= start && v.WorkDate <= end)
                list.Add(v);
        list.Sort((a, b) => a.WorkDate.CompareTo(b.WorkDate));
        return Task.FromResult<IReadOnlyList<OvertimeRecord>>(list);
    }

    public Task<IReadOnlyList<OvertimeRecord>> ListForEmployeePeriodAsync(Guid tenantId, Guid employeeId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var list = new List<OvertimeRecord>();
        foreach (var v in _byKey.Values)
            if (v.TenantId == tenantId && v.EmployeeId == employeeId && v.WorkDate >= start && v.WorkDate <= end)
                list.Add(v);
        list.Sort((a, b) => a.WorkDate.CompareTo(b.WorkDate));
        return Task.FromResult<IReadOnlyList<OvertimeRecord>>(list);
    }
}

/// <summary>Ölçülə bilən iş dövrü provayderi — attendance-dan hesablanır. In-memory
/// versiyası test-lərin <see cref="Seed"/> ilə əvvəldən qoyduğu span-ları qaytarır.</summary>
public sealed class InMemoryWorkedHoursProvider : IWorkedHoursProvider
{
    private readonly ConcurrentDictionary<(Guid Store, DateOnly Date), List<WorkedSpan>> _byKey = new();

    public void Seed(Guid storeId, DateOnly workDate, WorkedSpan span)
    {
        var list = _byKey.GetOrAdd((storeId, workDate), _ => new List<WorkedSpan>());
        lock (list) list.Add(span);
    }

    public Task<IReadOnlyList<WorkedSpan>> SpansForAsync(Guid storeId, DateOnly workDate, CancellationToken ct = default)
    {
        if (!_byKey.TryGetValue((storeId, workDate), out var list))
            return Task.FromResult<IReadOnlyList<WorkedSpan>>(Array.Empty<WorkedSpan>());
        lock (list) return Task.FromResult<IReadOnlyList<WorkedSpan>>(list.ToArray());
    }
}

// ─────────────────────────── REMINDERS ─────────────────────────── //

/// <summary>Göndərilmiş xatırlatma mərhələləri — <see cref="ReminderMessage.StageKey"/>
/// idempotentliyi (planlayıcı restart-ında ikinci göndəriş baş verməsin).</summary>
public sealed class InMemorySentReminderLog : ISentReminderLog
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _sent = new();

    public Task<bool> WasSentAsync(string stageKey, CancellationToken ct = default) =>
        Task.FromResult(_sent.ContainsKey(stageKey));

    public Task MarkSentAsync(string stageKey, DateTimeOffset sentAt, CancellationToken ct = default)
    {
        _sent[stageKey] = sentAt;
        return Task.CompletedTask;
    }
}

// ─────────────────────────── EXECUTIVE DIGEST ─────────────────────────── //

/// <summary><c>kompasos.executive_digest_config</c> — tenant başına konfiqurasiyalar.
/// Deaktivasiya = <see cref="ExecutiveDigestConfig.Deactivate"/> (silmə yox — audit).</summary>
public sealed class InMemoryExecutiveDigestRepository : IExecutiveDigestRepository
{
    private readonly ConcurrentDictionary<Guid, ExecutiveDigestConfig> _byId = new();

    public Task<IReadOnlyList<ExecutiveDigestConfig>> ListForTenantAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
    {
        var list = new List<ExecutiveDigestConfig>();
        foreach (var v in _byId.Values)
            if (v.TenantId == tenantId && (includeInactive || v.IsActive))
                list.Add(v);
        return Task.FromResult<IReadOnlyList<ExecutiveDigestConfig>>(list);
    }

    public Task<ExecutiveDigestConfig> SaveAsync(ExecutiveDigestConfig entry, CancellationToken ct = default)
    {
        var id = entry.Id ?? Guid.NewGuid();
        entry.MarkSaved(id);
        _byId[id] = entry;
        return Task.FromResult(entry);
    }

    public Task DeactivateAsync(Guid tenantId, Guid configId, Guid changedBy, CancellationToken ct = default)
    {
        if (_byId.TryGetValue(configId, out var v) && v.TenantId == tenantId)
            v.Deactivate();
        return Task.CompletedTask;
    }

    public Task MarkSentAsync(Guid tenantId, Guid configId, DateTimeOffset sentAt, CancellationToken ct = default)
    {
        if (_byId.TryGetValue(configId, out var v) && v.TenantId == tenantId)
            v.MarkSent(sentAt);
        return Task.CompletedTask;
    }
}

/// <summary>Metrik dəyəri təchizatçısı — in-memory test-lər üçün sabit dəyər lookup-u.</summary>
public sealed class InMemoryDigestMetricProvider : IDigestMetricProvider
{
    private readonly ConcurrentDictionary<(Guid Tenant, DigestMetric Metric), string> _values = new();

    public void Set(Guid tenantId, DigestMetric metric, string value) =>
        _values[(tenantId, metric)] = value;

    public Task<string> MetricValueAsync(Guid tenantId, DigestMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default) =>
        Task.FromResult(_values.TryGetValue((tenantId, metric), out var v) ? v : "0");
}

// ─────────────────────────── BENCHMARK ─────────────────────────── //

/// <summary>Benchmark metrikləri — test-lərdə <see cref="SeedStore"/>/<see cref="SeedMetric"/>
/// ilə deterministik dəyər. Real <see cref="SupabaseBenchmarkMetricProvider"/> Postgres
/// aqreqatları ilə hesablayır.</summary>
public sealed class InMemoryBenchmarkMetricProvider : IBenchmarkMetricProvider
{
    private readonly ConcurrentDictionary<Guid, Dictionary<Guid, string>> _stores = new();
    private readonly ConcurrentDictionary<(Guid Tenant, BenchmarkMetric Metric, DateOnly Start, DateOnly End), Dictionary<Guid, double>> _metrics = new();

    public void SeedStore(Guid tenantId, Guid storeId, string name)
    {
        var map = _stores.GetOrAdd(tenantId, _ => new Dictionary<Guid, string>());
        lock (map) map[storeId] = name;
    }

    public void SeedMetric(Guid tenantId, BenchmarkMetric metric, DateOnly start, DateOnly end, IReadOnlyDictionary<Guid, double> values)
    {
        _metrics[(tenantId, metric, start, end)] = new Dictionary<Guid, double>(values);
    }

    public Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(Guid tenantId, CancellationToken ct = default)
    {
        if (!_stores.TryGetValue(tenantId, out var map))
            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
        lock (map) return Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>(map));
    }

    public Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
        Guid tenantId, BenchmarkMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        if (!_metrics.TryGetValue((tenantId, metric, start, end), out var map))
            return Task.FromResult<IReadOnlyDictionary<Guid, double>>(new Dictionary<Guid, double>());
        return Task.FromResult<IReadOnlyDictionary<Guid, double>>(new Dictionary<Guid, double>(map));
    }
}
