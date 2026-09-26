using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Database;

// Bu fayl use-case-lərin lazım gördüyü store interfeysləri üçün
// **in-memory fallback impl-ləri** saxlayır. Səbəb: WPF view-ları yeni
// use-case-ləri istifadə etsə, DI konteyneri konstruktorda impl tapmalıdır.
// Real Supabase impl-ləri yazılmadan əvvəl app boot etsin deyə bura düşdü.
// Hər sinif başlığında hansı SPEC cədvəlinə yazılacağı qeyd olunub — real impl
// bu şablon üzərindən yazılacaq.

/// <summary>
/// <c>kompasos.attendance_records</c>-a yazacaq real impl-in yerinə keçici in-memory.
/// Yalnız cari sessiyanın PENDING/VERIFIED keçidləri üçün — restart-da itir.
/// </summary>
public sealed class InMemoryAttendanceStore : IAttendanceStore
{
    private readonly ConcurrentDictionary<Guid, AttendanceRecord> _byId = new();

    public Task<Guid> CreatePendingAsync(Guid employeeId, DateTimeOffset serverTime, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        _byId[id] = new AttendanceRecord(id, employeeId, serverTime, "PENDING_VERIFICATION", null, null);
        return Task.FromResult(id);
    }

    /// <summary>
    /// Supabase impl-i ilə EYNİ idempotentlik şərti: yalnız <c>PENDING_VERIFICATION</c>
    /// sətri təsdiqlənir, təkrar çağırış <see cref="AttendanceVerifyResult.NotApplied"/> alır.
    /// <para>
    /// <b>Gecikmə həmişə <c>false</c>/<c>0</c>-dır:</b> bu fallback növbə cədvəlini bilmir
    /// (<c>is_late</c> DB tərəfdə növbə başlanğıcı + <c>LATE_TOLERANCE_MINUTES</c> ilə
    /// hesablanır). Uydurma gecikmə dəyəri yaratmaq offline rejimdə YANLIŞ pul kəsintisi
    /// demək olardı — ona görə bu impl heç vaxt işə gecikmə cəriməsi tetikləmir.
    /// </para>
    /// </summary>
    public Task<AttendanceVerifyResult> VerifyAsync(Guid attendanceId, Guid verifiedByOperatorId, CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(attendanceId, out var r) || r.Status != "PENDING_VERIFICATION")
            return Task.FromResult(AttendanceVerifyResult.NotApplied);

        _byId[attendanceId] = r with { Status = "VERIFIED", VerifiedBy = verifiedByOperatorId };
        return Task.FromResult(new AttendanceVerifyResult(
            Ok: true,
            TenantId: null,
            EmployeeId: r.EmployeeId,
            StoreId: null,
            IsLate: false,
            LateMinutes: 0));
    }

    public Task<bool> RejectAsync(Guid attendanceId, Guid rejectedByOperatorId, string reason, CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(attendanceId, out var r)) return Task.FromResult(false);
        _byId[attendanceId] = r with { Status = "REJECTED", VerifiedBy = rejectedByOperatorId, RejectReason = reason };
        return Task.FromResult(true);
    }

    /// <inheritdoc/>
    public Task<bool> RevertVerificationAsync(Guid attendanceId, Guid verifiedByOperatorId, CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(attendanceId, out var r) ||
            r.Status != "VERIFIED" || r.VerifiedBy != verifiedByOperatorId)
            return Task.FromResult(false);

        _byId[attendanceId] = r with { Status = "PENDING_VERIFICATION", VerifiedBy = null };
        return Task.FromResult(true);
    }

    private sealed record AttendanceRecord(Guid Id, Guid EmployeeId, DateTimeOffset ServerTime, string Status, Guid? VerifiedBy, string? RejectReason);
}

/// <summary><c>kompasos.leave_requests</c>-a yazacaq real impl yerinə in-memory.</summary>
public sealed class InMemoryPermissionFlowStore : IPermissionFlowStore
{
    private readonly ConcurrentDictionary<Guid, LeaveRequest> _byId = new();

    public Task<Guid> CreateAsync(LeaveRequest request, CancellationToken cancellationToken = default)
    {
        _byId[request.Id] = request;
        return Task.FromResult(request.Id);
    }

    public Task<bool> SetStatusAsync(Guid requestId, LeaveStatus status, Guid actorId, CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(requestId, out var r)) return Task.FromResult(false);
        _byId[requestId] = r with { Status = status };
        return Task.FromResult(true);
    }
}

/// <summary><c>kompasos.shifts</c>-a yazacaq real impl yerinə in-memory.</summary>
public sealed class InMemoryShiftStore : IShiftStore
{
    private readonly ConcurrentDictionary<Guid, ShiftRecord> _byId = new();

    public Task<Guid> StartAsync(Guid employeeId, Guid storeId, DateTimeOffset serverTime, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        _byId[id] = new ShiftRecord(id, employeeId, storeId, serverTime, null, null);
        return Task.FromResult(id);
    }

    public Task<bool> EndAsync(Guid shiftId, DateTimeOffset serverTime, string? handoffNote, CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(shiftId, out var r)) return Task.FromResult(false);
        _byId[shiftId] = r with { EndedAt = serverTime, HandoffNote = handoffNote };
        return Task.FromResult(true);
    }

    private sealed record ShiftRecord(Guid Id, Guid EmployeeId, Guid StoreId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string? HandoffNote);
}

// ─────────────────────────────────────────────────────────────────────────────
// SİLİNDİ: `InMemoryFineRuleStore` və `InMemoryEmployeeSalaryStore`.
//
// Onların implement etdiyi `IFineRuleStore` / `IEmployeeSalaryStore` portları və
// `FineCalculationUseCase` (maaşın faizi modeli) tamamilə silindi. Səbəb — üç
// müstəqil sübut:
//   1. Python mənbəyində `percent_of_salary` SIFIR dəfə keçir; orada
//      `catalogs.py` sabit `standard_amount: Money` saxlayır.
//   2. Canlı Supabase sxemində `kompasos.fine_types` sütunları:
//      (id, tenant_id, name_az, standard_amount, is_active, created_by, created_at)
//      — nə `code`, nə `percent_of_salary`, nə `deduct_from_bonus` var.
//      Maaş cədvəli isə sxemdə ÜMUMİYYƏTLƏ mövcud deyil (bu stub 1000 qaytarırdı).
//   3. `FineCalculationUseCase`-in production çağıranı sıfır idi.
//
// Doğru model artıq mövcud və qoşuludur: `FineTypeCatalogItem(StandardAmount)` +
// `CatalogManagementUseCase` + `SupabaseCatalogRepository`. Avtomatik gecikmə
// cəriməsi isə `LatenessFinePolicy` (dərəcə × gecikmə dəqiqəsi, hadisə tavanı ilə) hesablanır.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary><c>kompasos.attendance_records</c>-dan bulk query üçün in-memory (boş).</summary>
public sealed class InMemoryAttendanceQueryStore : IAttendanceQueryStore
{
    public Task<IReadOnlyList<AttendanceRow>> GetMonthlyAsync(Guid storeId, int year, int month, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AttendanceRow>>(Array.Empty<AttendanceRow>());
}

/// <summary>
/// <c>kompasos.devices</c>-a yazacaq real impl yerinə in-memory.
/// PENDING_APPROVAL → Admin təsdiqi flow-u bu impl-də saxlanılır.
/// </summary>
public sealed class InMemoryDeviceStore : IDeviceStore
{
    /// <summary>Aparat izi üzrə axtarış — qeydiyyatın idempotentliyi üçün.</summary>
    public Task<Guid?> FindIdByFingerprintAsync(
        string fingerprint, System.Threading.CancellationToken cancellationToken = default)
        => Task.FromResult<Guid?>(null);

    private readonly ConcurrentDictionary<Guid, DeviceRecord> _byId = new();

    public Task<int> CountActiveAsync(CancellationToken cancellationToken = default)
    {
        var count = 0;
        foreach (var d in _byId.Values) if (d.Status == "APPROVED") count++;
        return Task.FromResult(count);
    }

    public Task<Guid> CreatePendingAsync(string deviceUuid, string deviceName, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        _byId[id] = new DeviceRecord(id, deviceUuid, deviceName, "PENDING_APPROVAL", null);
        return Task.FromResult(id);
    }

    public Task<bool> ApproveAsync(Guid deviceId, Guid storeId, CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(deviceId, out var d)) return Task.FromResult(false);
        _byId[deviceId] = d with { Status = "APPROVED", StoreId = storeId };
        return Task.FromResult(true);
    }

    private sealed record DeviceRecord(Guid Id, string DeviceUuid, string DeviceName, string Status, Guid? StoreId);
}

/// <summary>
/// <c>kompasos.face_embedding_history</c>-dan async oxuyacaq real impl yerinə boş enumerable.
/// </summary>
public sealed class InMemoryEmbeddingStore : IEmbeddingStore
{
    public async IAsyncEnumerable<EmbeddingRow> EnumerateActiveAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }
}

/// <summary><c>kompasos.employee_behavior_baseline</c>-dan oxuyacaq real impl yerinə in-memory.</summary>
public sealed class InMemoryBehaviorStore : IBehaviorStore
{
    public Task<double[]?> GetBaselineAsync(Guid employeeId, CancellationToken cancellationToken = default)
        => Task.FromResult<double[]?>(null);
}

/// <summary>
/// Mərkəzi vendor DB-dəki <c>kompasos.app_versions</c>-a yazacaq real impl yerinə in-memory.
/// Real canary rollout Vendor DB üzərindən idarə olunur (§CSHARP-6 FAZA 3, hələ qoşulmayıb).
/// </summary>
public sealed class InMemoryAppVersionStore : IAppVersionStore
{
    private readonly ConcurrentDictionary<Guid, VersionRecord> _byId = new();

    public Task<Guid> CreateAsync(string versionTag, IReadOnlyCollection<Guid> targetTenants, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        _byId[id] = new VersionRecord(id, versionTag, targetTenants, false);
        return Task.FromResult(id);
    }

    public Task<bool> RollbackAsync(Guid versionId, CancellationToken cancellationToken = default)
    {
        if (!_byId.TryGetValue(versionId, out var v)) return Task.FromResult(false);
        _byId[versionId] = v with { IsRolledBack = true };
        return Task.FromResult(true);
    }

    private sealed record VersionRecord(Guid Id, string Tag, IReadOnlyCollection<Guid> TargetTenants, bool IsRolledBack);
}

/// <summary>
/// <c>kompasos.fines</c>-a yazacaq real impl yerinə in-memory. <see cref="FineIssuanceUseCase"/>
/// DI konteynerdə boot olsun deyə buradadır — real Supabase impl-i sonrakı iterasiyada
/// (SXEMA-ADAPTİV sorğu ilə, <see cref="SupabaseSystemLimits"/> tərzində).
/// <para>
/// Prosesdaxili idempotentlik: <see cref="Fine.IdempotencyKey"/> ilə eyni tenant üçün
/// ikinci yazı yeni yaradılış deyil, mövcud aqreqatın üzərinə yenilənir.
/// </para>
/// </summary>
public sealed class InMemoryFineRepository : IFineRepository
{
    private readonly ConcurrentDictionary<Guid, Fine> _byId = new();
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Key), Fine> _byIdem = new();

    public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_byId.TryGetValue(fineId, out var f) ? f : null);

    public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid idempotencyKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(_byIdem.TryGetValue((tenantId, idempotencyKey), out var f) ? f : null);

    public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default)
    {
        var list = new List<Fine>();
        foreach (var f in _byId.Values)
            if (f.TenantId == tenantId && f.StoreId == storeId && f.Status == FineStatus.PendingReview)
                list.Add(f);
        return Task.FromResult<IReadOnlyList<Fine>>(list);
    }

    /// <summary>Supabase adapteri ilə eyni semantika: AllStores → filial süzgəci yox,
    /// Root → tenant süzgəci yox.</summary>
    public Task<IReadOnlyList<Fine>> ListPendingReviewInScopeAsync(
        StoreScope storeScope, CancellationToken cancellationToken = default)
    {
        if (storeScope is null) throw new ArgumentNullException(nameof(storeScope));
        var all = storeScope.Category == StoreScopeCategory.AllStores;
        var list = new List<Fine>();
        foreach (var f in _byId.Values)
            if (f.Status == FineStatus.PendingReview
                && (storeScope.Tenant.IsRoot || f.TenantId == storeScope.Tenant.TenantId)
                && (all || storeScope.StoreIds.Contains(f.StoreId)))
                list.Add(f);
        list.Sort((a, b) => a.IssuedAt.CompareTo(b.IssuedAt));
        return Task.FromResult<IReadOnlyList<Fine>>(list);
    }

    /// <summary>
    /// İşçiyə görünən cərimələr — <see cref="Fine.IsVisibleToEmployee"/> ilə süzülür
    /// (PENDING_REVIEW xaricdə qalır). Tenant süzgəci Root scope halında atılır,
    /// Supabase adapteri ilə eyni semantika.
    /// </summary>
    public Task<IReadOnlyList<Fine>> ListVisibleForEmployeeAsync(
        TenantScope tenantScope,
        Guid employeeId,
        Guid? storeId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tenantScope);
        var list = new List<Fine>();
        foreach (var f in _byId.Values)
        {
            if (f.EmployeeId != employeeId) continue;
            if (!f.IsVisibleToEmployee) continue;
            if (!tenantScope.IsRoot && f.TenantId != tenantScope.TenantId) continue;
            if (storeId is Guid s && f.StoreId != s) continue;
            list.Add(f);
        }
        // Supabase adapteri `COALESCE(published_at, created_at) DESC` ilə sıralayır — burada
        // eyni açar yaddaşda təkrarlanır ki, testlər sıralamadan asılı ola bilsin.
        list.Sort((a, b) => (b.PublishedAt ?? b.IssuedAt).CompareTo(a.PublishedAt ?? a.IssuedAt));
        return Task.FromResult<IReadOnlyList<Fine>>(list);
    }

    public Task SaveAsync(Fine fine, CancellationToken cancellationToken = default)
    {
        _byId[fine.Id] = fine;
        if (fine.IdempotencyKey is Guid key)
            _byIdem[(fine.TenantId, key)] = fine;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Hadisələri LOG-a yazır, xaricə göndərmir — real handler-lər qoşulanadək əlaqələnmiş dispatcher.
/// <para>
/// CLAUDE.md §3: hadisələr <c>save</c>-dən SONRA çağırılır. Bu impl audit sətri yazmır —
/// hər UseCase artıq öz <c>IAuditLog</c>-una yazır; təkrar audit dublikat sətir yaradardı.
/// Yalnız diaqnostik izləmə üçün ILogger-a düşür.
/// </para>
/// </summary>
public sealed class LoggingDomainEventDispatcher : IDomainEventDispatcher
{
    private readonly ILogger<LoggingDomainEventDispatcher> _log;
    public LoggingDomainEventDispatcher(ILogger<LoggingDomainEventDispatcher> log) => _log = log;

    public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            _log.LogInformation("Domain event: {Type} at {OccurredAt}", e.GetType().Name, e.OccurredAt);
        }
        return Task.CompletedTask;
    }
}
