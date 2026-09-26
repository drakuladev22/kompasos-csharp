using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Tests;

/// <summary>
/// Sabit rol cədvəli — <see cref="IPosThresholdRoleLookup"/> test köməkçisi.
///
/// <para>
/// Manual cərimə yolu 2026-09-26-dan STRICT HIERARCHY tələb edir (operator yalnız özündən
/// aşağı pilləyə cərimə yazır) və rol portu olmadan fail-closed-dur. Cərimə mövzusu
/// olmayan testlər üçün <see cref="OperatorOver"/> tipik vəziyyəti qurur: operator kamera
/// nəzarətçisidir, qalan hər kəs satıcıdır.
/// </para>
/// </summary>
internal sealed class FixedRoles : IPosThresholdRoleLookup
{
    private readonly Dictionary<Guid, SystemRole> _roles = new();
    private readonly SystemRole? _default;

    public FixedRoles(SystemRole? defaultRole = SystemRole.Seller) => _default = defaultRole;

    public static FixedRoles OperatorOver(Guid operatorId) =>
        new FixedRoles(SystemRole.Seller).With(operatorId, SystemRole.CameraOperator);

    public FixedRoles With(Guid employeeId, SystemRole role)
    {
        _roles[employeeId] = role;
        return this;
    }

    public Task<SystemRole?> GetRoleAsync(Guid employeeId, CancellationToken ct = default) =>
        Task.FromResult(_roles.TryGetValue(employeeId, out var r) ? r : _default);

    public Task<SystemRole?> GetRoleAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default) =>
        GetRoleAsync(employeeId, ct);
}
