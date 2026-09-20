using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.Tests;

/// <summary>
/// Köçürmə testləri üçün işçi anbarı qoşqusu.
///
/// <para>
/// <b>Niyə lazım oldu:</b> <c>EmployeeTransferUseCase</c> artıq <see cref="IEmployeeRepository"/>
/// tələb edir, çünki təsdiq işçinin <c>store_id</c>-sini HƏQİQƏTƏN dəyişməlidir. Əvvəl belə
/// asılılıq yox idi və məhz buna görə təsdiq heç nəyi köçürmürdü — sorğunun statusu
/// dəyişir, işçi köhnə filialda qalırdı.
/// </para>
/// <para>
/// Üç test faylı eyni qoşqunu işlədir; ayrı-ayrı kopyalar olsaydı biri yenilənib digərləri
/// köhnə qalar və testlər fərqli davranış yoxlayardı.
/// </para>
/// </summary>
public sealed class TransferStubEmployees : IEmployeeRepository
{
    private readonly ConcurrentDictionary<Guid, Employee> _byId = new();

    /// <summary>Yadda saxlanma sayı — köçürmənin FAKTİKİ yazıldığını sübut etmək üçün.</summary>
    public int SaveCount { get; private set; }

    public Employee Add(Guid tenantId, Guid employeeId, Guid storeId)
    {
        var e = new Employee(
            employeeId, tenantId,
            Position.CreateSystemRole(SystemRole.Seller),
            new EmployeeName("Test", "İşçi"),
            storeId: storeId, hasPin: true);
        _byId[employeeId] = e;
        return e;
    }

    /// <summary>Anbarda saxlanan nüsxə — testin təsdiqdən SONRA oxuduğu vəziyyət.</summary>
    public Employee? Find(Guid employeeId) => _byId.TryGetValue(employeeId, out var e) ? e : null;

    public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
        => Task.FromResult(_byId.TryGetValue(employeeId, out var e) ? e : null);

    public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken ct = default)
        => Task.FromResult<Employee?>(null);

    public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());

    public Task SaveAsync(Employee employee, CancellationToken ct = default)
    {
        SaveCount++;
        _byId[employee.Id] = employee;
        return Task.CompletedTask;
    }

    public Task UpdateCredentialsAsync(
        Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(
        Guid employeeId, CancellationToken ct = default)
        => Task.FromResult<(string?, int)>((null, 1));
}
