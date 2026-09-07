using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-28 — <see cref="AnnualLeaveEntitlementService"/> üçün paylaşılan test qoşquları.
/// <para>
/// Ayrıca fayldadır ki, <see cref="AnnualLeaveUseCase"/>-i quran hər test faylı eyni stub-ı
/// təkrar yazmasın — kopyalanmış stub-lardan biri yenilənməyəndə testlər səssizcə fərqli
/// siyasəti yoxlamağa başlayır.
/// </para>
/// </summary>
internal static class TestAnnualLeave
{
    /// <summary>
    /// Root parametrləri OXUNMAYAN halda: <see cref="DefaultLimits"/> dəyərləri
    /// (21 gün baza, 5 illik staj dövrü, WORKING_DAYS, ANNUAL accrual).
    /// </summary>
    public static ISystemLimits DefaultLimits() => new DefaultOnlySystemLimits();

    /// <param name="shifts">
    /// Shift Matrix — <c>WORKING_DAYS</c> rejimində istirahət günlərinin mənbəyi.
    /// Verilmədikdə <see cref="StubShiftMatrix"/>-in «həftəsonu istirahətdir» defoltu
    /// işləyir ki, matrisi yoxlamayan testlər eyni rəqəmi alsın.
    /// </param>
    public static AnnualLeaveEntitlementService Service(
        IAnnualLeaveRepository repo,
        ISystemLimits? limits = null,
        IEmployeeRepository? employees = null,
        IShiftPlanningRepository? shifts = null)
        => new(limits ?? DefaultLimits(), employees ?? new StubEmployees(), repo,
               shifts ?? new StubShiftMatrix());

    /// <summary>Test üçün istənilən limit dəyərini əvəz edən oxucu.</summary>
    internal sealed class OverrideLimits : ISystemLimits
    {
        private readonly Dictionary<SystemLimitKey, string> _values;
        private readonly ISystemLimits _fallback = new DefaultOnlySystemLimits();

        public OverrideLimits(params (SystemLimitKey Key, string Value)[] values)
        {
            _values = new Dictionary<SystemLimitKey, string>();
            foreach (var (k, v) in values) _values[k] = v;
        }

        private string? Raw(SystemLimitKey key) => _values.TryGetValue(key, out var v) ? v : null;

#pragma warning disable CS0618
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default)
            => Raw(key) is { } v ? new(v) : _fallback.GetStringAsync(key, ct);

        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default)
            => Raw(key) is { } v
                ? new(int.Parse(v, System.Globalization.CultureInfo.InvariantCulture))
                : _fallback.GetIntAsync(key, ct);

        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default)
            => Raw(key) is { } v
                ? new(decimal.Parse(v, System.Globalization.CultureInfo.InvariantCulture))
                : _fallback.GetDecimalAsync(key, ct);

        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default)
            => Raw(key) is { } v
                ? new(v.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "on")
                : _fallback.GetBoolAsync(key, ct);
#pragma warning restore CS0618
    }

    /// <summary>
    /// İşçi kataloqu qoşqusu. <see cref="Add"/> ilə işə qəbul tarixi verilə bilər —
    /// staj əlavəsi məhz ondan asılıdır.
    /// </summary>
    internal sealed class StubEmployees : IEmployeeRepository
    {
        private readonly ConcurrentDictionary<Guid, Employee> _byId = new();

        public Employee Add(Guid tenantId, Guid employeeId, DateOnly? hireDate)
        {
            var e = new Employee(
                employeeId, tenantId,
                Position.CreateSystemRole(SystemRole.Seller),
                new EmployeeName("Test", "İşçi"),
                storeId: Guid.NewGuid(), hasPin: true, hireDate: hireDate);
            _byId[employeeId] = e;
            return e;
        }

        public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult(_byId.TryGetValue(employeeId, out var e) ? e : null);
        public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken ct = default)
            => Task.FromResult<Employee?>(null);
        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());
        public Task SaveAsync(Employee employee, CancellationToken ct = default)
        { _byId[employee.Id] = employee; return Task.CompletedTask; }
        public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<(string?, int)>((null, 1));
    }
}
