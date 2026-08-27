namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 2.2 — Strict Hierarchy Guard.
/// Aktor B işçisinə əməliyyat edə bilsin — `role(actor) &lt; role(B)` STRICT (bərabər DEYİL).
/// Horizontal sui-istifadəni bloklayır: ADMIN başqa ADMIN-ə toxuna bilməz.
/// </summary>
public static class RoleGuard
{
    /// <summary>Aktor hədəf-üzərində əməliyyat edə bilər?</summary>
    public static bool CanActOn(SystemRole actor, SystemRole target) => (int)actor < (int)target;

    /// <summary>Aktor öz-özünə (self) əməliyyat aparmağa cəhd edir?</summary>
    public static bool IsSelfEscalation(System.Guid actorId, System.Guid targetId) => actorId == targetId;
}
