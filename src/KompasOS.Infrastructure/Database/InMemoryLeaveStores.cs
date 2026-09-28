using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="ILeaveRequestRepository"/> və <see cref="IAnnualLeaveRepository"/> üçün
/// RAM implementasiyaları.
/// <para>
/// <b>Niyə yaradıldı:</b> bu iki portun layihədə HEÇ BİR implementasiyası yox idi — nə
/// <c>InMemory*</c>, nə <c>Supabase*</c>. Nəticədə onlardan asılı olan
/// <c>LeaveVerificationUseCase</c> (cərimə yaradan 3-addımlı əsas axın) və
/// <c>AnnualLeaveUseCase</c> DI-yə ümumiyyətlə qeydiyyatdan keçə bilmirdi — yəni
/// KompasOS-un mərkəzi funksiyası tətbiqdə əlçatan deyildi.
/// </para>
/// <para>
/// <b>Məhdudiyyət:</b> RAM store prosesin ömrü ilə məhdudlaşır. Audit-kritik data
/// (CLAUDE.md: <c>leave_requests</c>) üçün Postgres impl-i tələb olunur — bu, mövcud
/// digər <c>InMemory*</c> store-lar ilə eyni müvəqqəti mövqedədir.
/// </para>
/// </summary>
public sealed class InMemoryLeaveRequestRepository : ILeaveRequestRepository
{
    private readonly ConcurrentDictionary<Guid, LeaveRequest> _byId = new();

    /// <summary>AÇIQ sayılan statuslar — Verified/Cancelled açıq deyil.</summary>
    private static bool IsOpen(LeaveStatus s) =>
        s is LeaveStatus.Outside or LeaveStatus.PendingReturnVerification or LeaveStatus.TimeoutEscalated;

    public Task<LeaveRequest?> GetOpenForEmployeeAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
        => Task.FromResult(_byId.Values.FirstOrDefault(r =>
            r.TenantId == tenantId && r.EmployeeId == employeeId && IsOpen(r.Status)));

    /// <summary>
    /// RAM store-da sətir kilidi yoxdur — <see cref="GetOpenForEmployeeAsync"/>-a düşür.
    /// Interfeys sənədi məhz bu deqradasiyanı icazəli sayır ("Repo dəstəkləmirsə … düşə bilər").
    /// Postgres impl-i <c>SELECT … FOR UPDATE</c> ilə SEC-003 yarışını bağlamalıdır.
    /// </summary>
    public Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(
        Guid tenantId, Guid employeeId, CancellationToken ct = default)
        => GetOpenForEmployeeAsync(tenantId, employeeId, ct);

    public Task<LeaveRequest?> GetByIdAsync(
        Guid tenantId, Guid leaveRequestId, CancellationToken ct = default)
        => Task.FromResult(
            _byId.TryGetValue(leaveRequestId, out var r) && r.TenantId == tenantId ? r : null);

    public Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
        Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
    {
        // storeIds boşdursa mağaza filtri tətbiq edilmir (AllStores scope-u) — çağıran
        // qat scope yoxlamasını onsuz da aparır.
        var all = storeIds is null || storeIds.Count == 0;
        IReadOnlyList<LeaveRequest> rows = _byId.Values
            .Where(r => r.TenantId == tenantId
                     && r.Status == LeaveStatus.PendingReturnVerification
                     && (all || storeIds!.Contains(r.StoreId)))
            .OrderBy(r => r.RequestedTime)
            .ToList();
        return Task.FromResult(rows);
    }

    /// <summary>
    /// Təsdiq növbəsi — 🟡 <see cref="LeaveStatus.PendingReturnVerification"/> VƏ
    /// ⚠️ <see cref="LeaveStatus.TimeoutEscalated"/> birlikdə.
    /// <para>
    /// Eskalasiya olunmuş sətirlərin daxil edilməsi QƏSDƏNDİR: domen 45 dəqiqədən sonra da
    /// təsdiqə icazə verir, onları gizlətmək işçini təsdiqlənməmiş icazə ilə əbədi asılı
    /// qoyardı (bax port sənədləşməsi).
    /// </para>
    /// </summary>
    public Task<IReadOnlyList<LeaveRequest>> ListAwaitingVerificationAsync(
        Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
    {
        var all = storeIds is null || storeIds.Count == 0;
        IReadOnlyList<LeaveRequest> rows = _byId.Values
            .Where(r => r.TenantId == tenantId
                     && (r.Status == LeaveStatus.PendingReturnVerification
                         || r.Status == LeaveStatus.TimeoutEscalated)
                     && (all || storeIds!.Contains(r.StoreId)))
            .OrderBy(r => r.RequestedTime)
            .ToList();
        return Task.FromResult(rows);
    }

    public Task SaveAsync(LeaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        _byId[request.Id] = request;
        return Task.CompletedTask;
    }
}

/// <summary>
/// <see cref="IAnnualLeaveRepository"/> RAM implementasiyası.
/// <para>
/// <b>Balans yarışı:</b> interfeys şərti UPDATE + rowcount semantikasını tələb edir
/// (iki paralel təsdiq eyni balansı «kifayətdir» deyə bilməsin). RAM-da bu,
/// balans lüğəti üzərində <c>lock</c> ilə atomik yoxla-və-çıx kimi təmin olunur —
/// Postgres impl-i eyni nəticəni şərti <c>UPDATE … WHERE remaining &gt;= @days</c> ilə verməlidir.
/// </para>
/// </summary>
public sealed class InMemoryAnnualLeaveRepository : IAnnualLeaveRepository
{
    private readonly ConcurrentDictionary<Guid, AnnualLeaveRequest> _byId = new();

    private readonly object _balanceLock = new();
    private readonly Dictionary<(Guid Tenant, Guid Employee, int Year), decimal> _balances = new();

    /// <summary>SPEC defoltu — işçi üçün illik məzuniyyət günü (balans sətri yoxdursa).</summary>
    private const decimal DefaultAnnualDays = 21m;

    public Task<AnnualLeaveRequest?> GetByIdAsync(
        Guid tenantId, Guid requestId, CancellationToken ct = default)
        => Task.FromResult(
            _byId.TryGetValue(requestId, out var r) && r.TenantId == tenantId ? r : null);

    public Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate,
        CancellationToken ct = default)
        // Üst-üstə düşmə: [a.Start, a.End] ilə [startDate, endDate] kəsişirsə.
        => Task.FromResult(_byId.Values.FirstOrDefault(r =>
            r.TenantId == tenantId &&
            r.EmployeeId == employeeId &&
            r.Status == AnnualLeaveStatus.Approved &&
            r.StartDate <= endDate &&
            startDate <= r.EndDate));

    public Task<AnnualLeaveRequest?> FindOverlappingPendingAsync(
        Guid tenantId, Guid employeeId, DateOnly startDate, DateOnly endDate,
        CancellationToken ct = default)
        => Task.FromResult(_byId.Values.FirstOrDefault(r =>
            r.TenantId == tenantId &&
            r.EmployeeId == employeeId &&
            r.Status == AnnualLeaveStatus.PendingApproval &&
            r.StartDate <= endDate &&
            startDate <= r.EndDate));

    public Task SaveAsync(AnnualLeaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        _byId[request.Id] = request;
        return Task.CompletedTask;
    }

    public Task<bool> ConsumeBalanceAsync(
        Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default)
    {
        if (days <= 0m) return Task.FromResult(true);

        lock (_balanceLock)
        {
            var key = (tenantId, employeeId, year);
            if (!_balances.TryGetValue(key, out var remaining))
                remaining = DefaultAnnualDays;

            // Şərti çıxma — kifayət etmirsə HEÇ NƏ dəyişmir (rowcount=0 ekvivalenti).
            if (remaining < days) return Task.FromResult(false);

            _balances[key] = remaining - days;
            return Task.FromResult(true);
        }
    }

    public Task RestoreBalanceAsync(
        Guid tenantId, Guid employeeId, int year, decimal days, CancellationToken ct = default)
    {
        if (days <= 0m) return Task.CompletedTask;

        lock (_balanceLock)
        {
            var key = (tenantId, employeeId, year);
            var remaining = _balances.TryGetValue(key, out var v) ? v : DefaultAnnualDays;
            _balances[key] = remaining + days;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Balansın oxunması. Bu RAM adapteri <see cref="DefaultAnnualDays"/> defoltu ilə işlədiyi
    /// üçün HEÇ VAXT <c>null</c> qaytarmır — Supabase adapterindən fərqli davranışdır və
    /// bilərəkdəndir: burada «sətir yoxdur» anlayışı mövcud deyil, `_balances` sadəcə hələ
    /// toxunulmamış olur. Ona görə bu tipi istehsalat qərarı üçün istifadə etmək OLMAZ.
    /// </summary>
    public Task<AnnualLeaveBalance?> GetBalanceAsync(
        Guid tenantId, Guid employeeId, int year, CancellationToken ct = default)
    {
        decimal remaining;
        lock (_balanceLock)
            remaining = _balances.TryGetValue((tenantId, employeeId, year), out var v) ? v : DefaultAnnualDays;

        // `_balances` yalnız QALAN günü saxlayır (entitled/used ayrıca deyil) — istifadə
        // olunmuş gün defoltdan geri hesablanır ki, kart «istifadə / ümumi» sətrini göstərə bilsin.
        var used = Math.Max(0m, DefaultAnnualDays - remaining);
        return Task.FromResult<AnnualLeaveBalance?>(new AnnualLeaveBalance(
            TenantId: tenantId,
            EmployeeId: employeeId,
            Year: year,
            EntitledDays: DefaultAnnualDays,
            CarriedOverDays: 0m,
            UsedDays: used));
    }
}
