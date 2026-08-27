using System.Collections.Generic;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Bir <see cref="Permission"/> flag-i haqqında SPEC-dən çıxarılan metadata.
/// <see cref="IsCameraOnly"/> flag-i SEC-001 (dual-control) tələbini kodlaşdırır —
/// bu tip flag-lər Store Manager/Seller-ə heç vaxt verilə bilməz.
/// </summary>
public sealed record PermissionDescriptor(
    Permission Permission,
    string DbKey,
    string DescriptionAz,
    HardlockLevel Hardlock,
    IReadOnlySet<SystemRole> DefaultRoles,
    bool IsCameraOnly = false);
