using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;

namespace KompasOS.Core.Tests;

/// <summary>HR/Users cluster testləri üçün paylaşılan test-double-lar.</summary>
internal static class HrTestSupport
{
    public static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    public sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _time;
        private readonly TimeTrustLevel _trust;
        public FixedClock(DateTimeOffset time, TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        {
            _time = time;
            _trust = trust;
        }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_time, _trust));
    }

    public sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    public sealed class RecordingAudit : IAuditLog
    {
        public List<(string Action, Guid? Subject)> Entries { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Entries.Add((action, subjectId));
            return Task.CompletedTask;
        }
    }

    public static Employee MakeEmployee(SystemRole role, Guid? id = null, Guid? tenant = null, Guid? store = null)
    {
        var pos = Position.CreateSystemRole(role);
        return new Employee(
            employeeId: id ?? Guid.NewGuid(),
            tenantId: tenant ?? new Guid("11111111-1111-1111-1111-111111111111"),
            position: pos,
            name: new EmployeeName("Test", "İstifadəçi"),
            storeId: store,
            username: "u." + role.ToString().ToLowerInvariant(),
            hasPassword: true,
            hasPin: false);
    }
}
