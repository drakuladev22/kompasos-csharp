namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 2.3 və 2.4 — icazə vermə/geri alma qaydaları.
/// Bu, App-səviyyəli qapıdır; DB-də paralel olaraq `enforce_permission_hardlock()` trigger-i işləyir.
/// İkitərəfli müdafiə mütləq lazımdır: burada uğur qaytarsaq belə, DB rədd edə bilər (etibarlı çıxış).
/// </summary>
public static class PermissionGuard
{
    /// <summary>
    /// Aktor hədəfə permission verə bilər?
    /// Aşağıdakı bütün şərtlər ödənməlidir:
    /// <list type="number">
    /// <item>Aktor öz-özünə vermir (Self-Escalation Guard).</item>
    /// <item>Aktor hədəfdən STRICT yuxarı pillədədir (RoleGuard.CanActOn).</item>
    /// <item>Aktor həmin flag-i verməyə uyğun hardlock səviyyəsindədir.</item>
    /// <item>Kamera-only flag Store Manager/Seller-ə verilə bilməz (SEC-001).</item>
    /// </list>
    /// </summary>
    public static GrantDecision CanGrant(
        SystemRole actorRole,
        System.Guid actorId,
        SystemRole targetRole,
        System.Guid targetId,
        Permission permission)
    {
        if (RoleGuard.IsSelfEscalation(actorId, targetId))
            return GrantDecision.Denied("SelfEscalation", "Aktor öz-özünə flag verə bilməz.");

        if (!RoleGuard.CanActOn(actorRole, targetRole))
            return GrantDecision.Denied("Hierarchy", "Aktor hədəfdən strict yuxarı pillədə deyil.");

        var descriptor = PermissionCatalog.ByPermission[permission];

        // Hardlock (aktor tərəfi): kim verə bilər?
        switch (descriptor.Hardlock)
        {
            case HardlockLevel.RootOnly:
                if (actorRole != SystemRole.Root)
                    return GrantDecision.Denied("RootOnly", "Yalnız Root verə bilər (CEO belə bacarmır).");
                break;
            case HardlockLevel.RootCeo:
                if (actorRole != SystemRole.Root && actorRole != SystemRole.Ceo)
                    return GrantDecision.Denied("RootCeo", "Yalnız Root və CEO verə bilər.");
                break;
            case HardlockLevel.Delegable:
            case HardlockLevel.None:
                if (actorRole != SystemRole.Root && !descriptor.DefaultRoles.Contains(actorRole))
                    return GrantDecision.Denied("NotInDefaults", "Aktor bu flag-in defolt sahibi deyil; Delegable üçün Root override lazımdır.");
                break;
        }

        // Hardlock (hədəf tərəfi): kim tuta bilər?
        if (descriptor.Hardlock == HardlockLevel.RootOnly && targetRole != SystemRole.Root)
            return GrantDecision.Denied("RootOnlyTarget", "ROOT_ONLY flag yalnız Root tərəfindən tutula bilər.");
        if (descriptor.Hardlock == HardlockLevel.RootCeo &&
            targetRole != SystemRole.Root && targetRole != SystemRole.Ceo)
            return GrantDecision.Denied("RootCeoTarget", "ROOT_CEO flag yalnız Root və CEO tərəfindən tutula bilər.");

        // Kamera-only anti-fraud: Store Manager və Seller-ə heç vaxt.
        if (descriptor.IsCameraOnly &&
            (targetRole == SystemRole.StoreManager || targetRole == SystemRole.Seller))
        {
            return GrantDecision.Denied("CameraOnly", "Kamera-only flag Store Manager/Seller-ə verilə bilməz.");
        }

        return GrantDecision.Allowed;
    }

    /// <summary>Rol-un defolt flag dəstində müəyyən flag var?</summary>
    public static bool HasDefault(SystemRole role, Permission permission)
        => PermissionCatalog.DefaultsByRole[role].Contains(permission);
}

public sealed record GrantDecision(bool IsAllowed, string ReasonCode, string Message)
{
    public static readonly GrantDecision Allowed = new(true, "Allowed", string.Empty);
    public static GrantDecision Denied(string code, string message) => new(false, code, message);
}
