using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Fail-open InMemory stub — `IEmployeeRepository` üçün. UserManagementUseCase,
/// PerformanceReviewsUseCase, DashboardLayoutUseCase və BulkOperationsUseCase-in
/// DI qurulmasını təmin edir; real Supabase impl növbəti iterasiyada.
/// </summary>
/// <remarks>
/// Real Postgres impl-ə keçəndə bu sinif silinməli, DI qeydiyyatı
/// <c>SupabaseEmployeeRepository</c>-yə keçirilməlidir.
/// </remarks>
public sealed class InMemoryEmployeeRepository : IEmployeeRepository
{
    private readonly ConcurrentDictionary<Guid, Employee> _byId = new();
    private readonly ConcurrentDictionary<(Guid password, string username), Guid> _byUsername = new();
    private readonly ConcurrentDictionary<Guid, (string? password, string? pin, int pepper)> _creds = new();

    public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken = default)
        => Task.FromResult(_byId.TryGetValue(employeeId, out var e) && e.TenantId == tenantId ? e : null);

    public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken cancellationToken = default)
    {
        if (_byUsername.TryGetValue((tenantId, username), out var id) && _byId.TryGetValue(id, out var e))
            return Task.FromResult<Employee?>(e);
        return Task.FromResult<Employee?>(null);
    }

    public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<Employee> result = _byId.Values
            .Where(e => e.TenantId == tenantId && e.StoreId == storeId && e.IsActive)
            .ToList();
        return Task.FromResult(result);
    }

    public Task SaveAsync(Employee employee, CancellationToken cancellationToken = default)
    {
        _byId[employee.Id] = employee;
        if (!string.IsNullOrWhiteSpace(employee.Username))
            _byUsername[(employee.TenantId, employee.Username!)] = employee.Id;
        return Task.CompletedTask;
    }

    public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken cancellationToken = default)
    {
        _creds.AddOrUpdate(employeeId,
            (passwordHash, pinHash, pepperVersion),
            (_, cur) => (passwordHash ?? cur.password, pinHash ?? cur.pin, pepperVersion));
        return Task.CompletedTask;
    }

    public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken cancellationToken = default)
        => Task.FromResult(_creds.TryGetValue(employeeId, out var c) ? (c.password, c.pepper) : (null, 1));
}
