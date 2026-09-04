using System.Collections.Generic;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Y-02 — bir AKTORUN effektiv icazə vəziyyəti: <b>DENY &gt; GRANT &gt; rol-defolt</b>.
///
/// <para>
/// <b>PROBLEM (Y-02):</b> <see cref="PermissionGuard.CanGrant"/> aktor tərəfini
/// <c>descriptor.DefaultRoles.Contains(actorRole)</c> ilə yoxlayırdı — yəni STATİK kataloqa.
/// Python <c>permission_guards._assert_actor_owns_flag</c> isə aktorun EFFEKTİV icazəsinə
/// (<c>actor.has_permission(code, now)</c>) baxır. Nəticə iki istiqamətdə də səhv idi:
/// fərdi <c>DENY</c> almış HR Admin yenə də flag verə bilirdi, fərdi <c>GRANT</c> almış
/// aktorun qanuni delegasiyası isə rədd edilirdi.
/// </para>
///
/// <para>
/// <b>Niyə ayrıca tip:</b> «rol-defoltu + override-lar» üçlüyü layihədə artıq ÜÇ dəfə
/// səhv birləşdirilib (<c>PermissionCatalog.DefaultsByRole</c> tək başına oxunub). Prioritet
/// qaydası burada BİR yerdə yaşayır və <see cref="PermissionGuard"/> onu təkrarlamır.
/// </para>
///
/// <para>
/// <b>Anti-fraud hardlock hər şeydən öncədir</b> — <c>Employee.HasPermission</c>
/// ilə eyni sıra: nə override, nə rol-defoltu anti-fraud flag-i
/// mağaza-pilləli aktorda AKTİV edə bilməz (SEC-001, CLAUDE.md qırmızı xətti).
/// </para>
/// </summary>
public sealed class EffectivePermissionSet
{
    private static readonly HashSet<Permission> None = new();

    private readonly SystemRole _role;
    private readonly bool _isStoreTierPosition;
    private readonly IReadOnlySet<Permission> _granted;
    private readonly IReadOnlySet<Permission> _denied;

    private EffectivePermissionSet(
        SystemRole role,
        bool isStoreTierPosition,
        IReadOnlySet<Permission> granted,
        IReadOnlySet<Permission> denied)
    {
        _role = role;
        _isStoreTierPosition = isStoreTierPosition;
        _granted = granted;
        _denied = denied;
    }

    /// <summary>Aktorun sistem rolu — hardlock/iyerarxiya qərarları üçün.</summary>
    public SystemRole Role => _role;

    /// <summary>
    /// Fərdi override olmadan, YALNIZ rol-defoltu.
    /// <para>
    /// Bu, tam məlumatın MÖVCUD OLMADIĞI yerlər üçündür (məs. <c>Position.Grant</c> —
    /// saf in-memory domen əməliyyatı, orada aktorun override cədvəli oxunmayıb). Override
    /// oxuya bilən hər yer <see cref="Create"/> istifadə ETMƏLİDİR.
    /// </para>
    /// </summary>
    public static EffectivePermissionSet FromRoleDefaults(SystemRole role)
        => new(role, isStoreTierPosition: false, None, None);

    /// <summary>
    /// Rol-defoltu + fərdi override-lar. <paramref name="denied"/> həmişə qazanır.
    /// </summary>
    /// <param name="isStoreTierPosition">
    /// Custom vəzifə açıq şəkildə «mağaza-pilləli» işarələnibsə <c>true</c> — Python T6 dərsi:
    /// prioritet-3 custom rol <c>HR_ADMIN</c> kimi görünüb anti-fraud qapısını yan keçirdi,
    /// ona görə bayraq AYRICA ötürülməlidir.
    /// </param>
    public static EffectivePermissionSet Create(
        SystemRole role,
        IReadOnlySet<Permission>? granted,
        IReadOnlySet<Permission>? denied,
        bool isStoreTierPosition = false)
        => new(role, isStoreTierPosition, granted ?? None, denied ?? None);

    /// <summary>
    /// Aktorda bu icazə HAZIRDA aktivdirmi.
    /// Sıra: anti-fraud hardlock → fərdi DENY → fərdi GRANT → rol-defoltu.
    /// </summary>
    public bool Has(Permission permission)
    {
        if (IsAntiFraudForbidden(permission)) return false;
        if (_denied.Contains(permission)) return false;
        if (_granted.Contains(permission)) return true;
        return PermissionGuard.HasDefault(_role, permission);
    }

    /// <summary>
    /// Anti-fraud flag mağaza-pilləli aktorda heç bir yolla effektiv ola bilməz.
    /// Naməlum flag <see cref="PermissionCatalog.IsAntiFraud"/> tərəfindən anti-fraud
    /// sayılır (fail-closed).
    /// </summary>
    private bool IsAntiFraudForbidden(Permission permission)
        => PermissionCatalog.IsAntiFraud(permission)
           && (_isStoreTierPosition || _role.IsStoreTier());
}
