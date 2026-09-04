using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.Tests;

/// <summary>
/// Tapşırıq axını testləri üçün paylaşılan qoşqular.
///
/// <para>
/// <b>Niyə ayrıca fayl:</b> səlahiyyət qapısının bərpası <c>TaskWorkflowUseCase</c>-ə iki
/// məcburi asılılıq əlavə etdi (<see cref="IPermissionService"/>, <see cref="IEmployeeDirectory"/>).
/// Üç test faylı eyni qoşqunu təkrar yazsaydı, qapının davranışı dəyişəndə biri sükutla
/// köhnə formada qalardı — <c>AlwaysAllowPermissions</c> faylının EYNİ əsaslandırması.
/// </para>
/// </summary>
internal sealed class TogglePermissions : IPermissionService
{
    private readonly HashSet<string> _granted;

    /// <param name="grantedKeys">
    /// Effektiv icazə açarları (<c>can_assign_tasks</c> və s.). Boş dəst = heç bir icazəsi
    /// olmayan aktor — canlıda bu, rol-defoltu boş VƏ ya fərdi DENY qoyulmuş hala uyğundur.
    /// </param>
    public TogglePermissions(params string[] grantedKeys) =>
        _granted = new HashSet<string>(grantedKeys ?? Array.Empty<string>(), StringComparer.Ordinal);

    public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
        => Task.FromResult(_granted.Contains(permissionKey));

    public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
        => Task.FromResult(false);

    public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
        => Task.CompletedTask;
}

/// <summary>
/// Filial heyəti qoşqusu. <see cref="IEmployeeDirectory.ListActiveByStoreAsync"/>-in defolt
/// implementasiyası QƏSDƏN istisna atır, ona görə qoşqu onu AÇIQ override edir — testlər
/// «port implement edilməyib» halını ayrıca (<see cref="PortlessDirectory"/>) yoxlayır.
/// </summary>
internal sealed class StoreStaffDirectory : IEmployeeDirectory
{
    private readonly Dictionary<Guid, List<EmployeeSummary>> _byStore = new();

    public StoreStaffDirectory Add(Guid storeId, Guid employeeId, SystemRole role, string name = "İşçi")
    {
        if (!_byStore.TryGetValue(storeId, out var list))
            _byStore[storeId] = list = new List<EmployeeSummary>();
        list.Add(new EmployeeSummary(employeeId, name, role, null, storeId));
        return this;
    }

    /// <summary>Filialı TANIYIR, amma heyəti boşdur — «menecer yoxdur» halı.</summary>
    public StoreStaffDirectory AddEmptyStore(Guid storeId)
    {
        if (!_byStore.ContainsKey(storeId)) _byStore[storeId] = new List<EmployeeSummary>();
        return this;
    }

    public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<EmployeeSummary>>(Array.Empty<EmployeeSummary>());

    public Task<IReadOnlyList<EmployeeSummary>> ListActiveByStoreAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<EmployeeSummary>>(
            _byStore.TryGetValue(storeId, out var list)
                ? list
                : Array.Empty<EmployeeSummary>());
}

/// <summary>
/// <see cref="IEmployeeDirectory.ListActiveByStoreAsync"/> portunu İMPLEMENT ETMƏYƏN adapter —
/// defolt implementasiyanın boş siyahı deyil, istisna atdığını təsdiqləmək üçün.
/// </summary>
internal sealed class PortlessDirectory : IEmployeeDirectory
{
    public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<EmployeeSummary>>(Array.Empty<EmployeeSummary>());
}
