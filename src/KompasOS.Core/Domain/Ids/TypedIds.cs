using System;

namespace KompasOS.Core.Domain.Ids;

/// <summary>
/// Python `TenantId`, `EmployeeId`, `StoreId`, `MachineIdentityHash` value-object-larının
/// C# strongly-typed struct qarşılıqları — reconciliation raportu #9 (Guid-ə yuvarlaqlaşma
/// compile-time izolasiyanı itirir).
///
/// **Backwards-compat:** hər tip Guid-dən/-ə implicit convert edir; mövcud UseCase-lər
/// dəyişmədən compile olur. Yeni kod bu tipləri istifadə etməklə tenantId/employeeId
/// qarışıqlığının qarşısını ala bilər (compile error).
/// </summary>
public readonly record struct TenantId(Guid Value)
{
    public static implicit operator Guid(TenantId id) => id.Value;
    public static implicit operator TenantId(Guid g) => new(g);
    public bool IsEmpty => Value == Guid.Empty;
    public override string ToString() => Value.ToString();
}

public readonly record struct EmployeeId(Guid Value)
{
    public static implicit operator Guid(EmployeeId id) => id.Value;
    public static implicit operator EmployeeId(Guid g) => new(g);
    public bool IsEmpty => Value == Guid.Empty;
    public override string ToString() => Value.ToString();
}

public readonly record struct StoreId(Guid Value)
{
    public static implicit operator Guid(StoreId id) => id.Value;
    public static implicit operator StoreId(Guid g) => new(g);
    public bool IsEmpty => Value == Guid.Empty;
    public override string ToString() => Value.ToString();
}

/// <summary>
/// SEC-05: terminal aparat kimliyinin heşi (SHA-256 hex, uppercase, 64 char).
/// XAM MachineGuid heç vaxt bu tipə salınmır — yalnız artıq heşlənmiş dəyər.
/// </summary>
public readonly record struct MachineIdentityHash(string Value)
{
    public static implicit operator string(MachineIdentityHash h) => h.Value;
    public static implicit operator MachineIdentityHash(string s) => new(s);
    public bool IsEmpty => string.IsNullOrEmpty(Value);
    public override string ToString() => Value;
}
