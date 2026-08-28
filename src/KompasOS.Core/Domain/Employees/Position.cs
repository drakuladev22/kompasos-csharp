using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Domain.Employees;

/// <summary>
/// Rol (vəzifə) aqreqatı — SPEC §3, Python <c>domain/entities/position.py</c> köçürməsi.
/// <para>
/// 7 defolt sistem rolu (<see cref="SystemRole"/>) və Root/CEO tərəfindən
/// yaradılan istənilən sayda custom rol. Hər rol sistem rolu semantikası ilə
/// bağlıdır (<see cref="EffectiveSystemRole"/>) və bu, hardlock/anti-fraud
/// qaydalarının custom rollara da tətbiqini təmin edir — belə ki, "custom rol
/// yaradıb qadağanı yan keçmək" yolu bağlanır.
/// </para>
/// <para>
/// <b>Anti-fraud işarələri (<see cref="IsCameraType"/>, <see cref="IsStoreTier"/>):</b>
/// custom rol prioritetinə görə ən yaxın sistem roluna düşür, amma
/// anti-fraud qadağası hərfi kod tanıyır — bu iki bool "camera-only" və
/// "store-tier" custom rollarını da qorumaya daxil edir (SPEC §3 SEC-001).
/// </para>
/// <para>
/// <b>Niyə AggregateRoot deyil:</b> Position hadisə yaymır — icazə dəyişikliyi
/// audit izini use case səviyyəsində yazır və Event Bus-a heç kim qulaq asmır.
/// </para>
/// </summary>
public sealed class Position
{
    private readonly HashSet<Permission> _grantedFlags = new();

    public Position(
        Guid id,
        string code,
        string nameAz,
        SystemRole effectiveSystemRole,
        Guid? tenantId = null,
        bool isSystem = false,
        bool isCameraType = false,
        bool isStoreTier = false,
        bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Rol kodu boş ola bilməz.", nameof(code));
        if (string.IsNullOrWhiteSpace(nameAz))
            throw new ArgumentException("Rol adı boş ola bilməz.", nameof(nameAz));

        Id = id;
        Code = code.Trim().ToUpperInvariant();
        NameAz = nameAz.Trim();
        EffectiveSystemRole = effectiveSystemRole;
        TenantId = tenantId;
        IsSystem = isSystem;
        IsCameraType = isCameraType;
        IsStoreTier = isStoreTier;
        IsActive = isActive;
    }

    public Guid Id { get; }
    public string Code { get; }
    public string NameAz { get; private set; }
    public SystemRole EffectiveSystemRole { get; private set; }
    public Guid? TenantId { get; }
    public bool IsSystem { get; }
    public bool IsCameraType { get; }
    public bool IsStoreTier { get; }
    public bool IsActive { get; private set; }

    /// <summary>Rol enum-un bütöv siyahı üzərindən ciddi iyerarxiya (Root=0 ... Seller=6).</summary>
    public int Priority => (int)EffectiveSystemRole;

    /// <summary>Bu rola verilmiş flag-lərin oxu-yönlü görüntüsü.</summary>
    public IReadOnlySet<Permission> GrantedFlags => _grantedFlags;

    /// <summary>Strict Hierarchy Guard — bərabər pillə <c>false</c> qaytarır.</summary>
    public bool Outranks(Position other)
    {
        if (other is null) throw new ArgumentNullException(nameof(other));
        return Priority < other.Priority;
    }

    /// <summary>
    /// Rola flag verir — SPEC §2.3 bütün qoruyucu qaydaları (hardlock, hədəf yoxlaması,
    /// anti-fraud kamera-only) <see cref="PermissionGuard"/>-a delegasiya olunur.
    /// </summary>
    public void Grant(Position actor, Guid actorId, Guid subjectId, Permission permission)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));

        var decision = PermissionGuard.CanGrant(
            actor.EffectiveSystemRole,
            actorId,
            EffectiveSystemRole,
            subjectId,
            permission);
        if (!decision.IsAllowed)
            throw new UnauthorizedAccessException(
                $"Flag verilə bilməz ({decision.ReasonCode}): {decision.Message}");

        // Kamera-only və store-tier custom rol qorumaları (SPEC §3 SEC-001):
        // custom rol öz "camera-type"/"store-tier" işarəsi ilə də sistem rolun
        // hərfi qadağasına düşməlidir.
        var descriptor = PermissionCatalog.ByPermission[permission];
        if (descriptor.IsCameraOnly && (IsStoreTier || EffectiveSystemRole == SystemRole.StoreManager
                                                    || EffectiveSystemRole == SystemRole.Seller))
        {
            throw new UnauthorizedAccessException(
                "Kamera-only flag store-tier rola verilə bilməz (SEC-001).");
        }

        _grantedFlags.Add(permission);
    }

    /// <summary>
    /// Rola verilmiş flag-i geri alır. VERMƏK qədər həssasdır — Strict Hierarchy Guard
    /// və mütləq ROOT_ONLY yoxlaması burada tətbiq olunur.
    /// </summary>
    public void Revoke(Position actor, Permission permission)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));
        AssertMayBeEditedBy(actor);
        AssertRootOnlyFlagAllowed(permission, actor);
        _grantedFlags.Remove(permission);
    }

    public bool HasFlag(Permission permission) => _grantedFlags.Contains(permission);

    /// <summary>Rol-un flag dəstinə kim toxuna bilər (SPEC §3 SEC-006).</summary>
    /// <exception cref="UnauthorizedAccessException">Aktor kifayət qədər yüksək pillədə deyilsə.</exception>
    public void AssertMayBeEditedBy(Position actor)
    {
        if (actor is null)
            throw new UnauthorizedAccessException(
                $"AKTOR KONTEKSTİ YOXDUR: '{Code}' rolunun icazələri aktor məlum olmadan dəyişdirilə bilməz.");

        if (actor.EffectiveSystemRole == SystemRole.Root)
            return;

        if (!actor.Outranks(this))
            throw new UnauthorizedAccessException(
                $"STRICT HIERARCHY GUARD: yalnız ciddi şəkildə aşağı pilləli rola toxunmaq olar " +
                $"(aktor={actor.Code}, hədəf={Code}).");
    }

    /// <summary>Mütləq ROOT_ONLY yoxlaması — iyerarxiyadan ayrı və ondan asılı deyil.</summary>
    /// <exception cref="UnauthorizedAccessException">Aktor Root deyilsə və ya hədəf rol Root deyilsə.</exception>
    public void AssertRootOnlyFlagAllowed(Permission permission, Position? actor)
    {
        var hardlock = PermissionCatalog.HardlockOf(permission);
        if (hardlock != HardlockLevel.RootOnly) return;

        var actorRole = actor?.EffectiveSystemRole;
        if (actorRole != SystemRole.Root)
            throw new UnauthorizedAccessException(
                $"HARDLOCK (ROOT_ONLY): '{PermissionCatalog.DbKey(permission)}' flag-inə yalnız Root toxuna bilər.");

        if (EffectiveSystemRole != SystemRole.Root)
            throw new UnauthorizedAccessException(
                $"HARDLOCK (ROOT_ONLY): '{PermissionCatalog.DbKey(permission)}' flag-i yalnız Root rolunda ola bilər " +
                $"— '{Code}' roluna əlavə edilə bilməz.");
    }

    public void Deactivate()
    {
        if (IsSystem)
            throw new InvalidOperationException($"Sistem rolu '{Code}' deaktiv edilə bilməz.");
        IsActive = false;
    }

    public override string ToString() => $"Position(code={Code}, priority={EffectiveSystemRole})";

    /// <summary>SPEC §3 defolt 7 sistem rolunun sabit adları.</summary>
    public static Position CreateSystemRole(SystemRole role, Guid? id = null) => new(
        id: id ?? Guid.NewGuid(),
        code: role.ToString().ToUpperInvariant(),
        nameAz: SystemRoleName(role),
        effectiveSystemRole: role,
        tenantId: null,
        isSystem: true,
        isCameraType: role == SystemRole.CameraOperator,
        isStoreTier: role == SystemRole.StoreManager || role == SystemRole.Seller,
        isActive: true);

    private static string SystemRoleName(SystemRole role) => role switch
    {
        SystemRole.Root => "Root",
        SystemRole.Ceo => "CEO",
        SystemRole.Admin => "Admin",
        SystemRole.HrAdmin => "HR Admin",
        SystemRole.StoreManager => "Mağaza Meneceri",
        SystemRole.CameraOperator => "Kamera Nəzarətçisi",
        SystemRole.Seller => "Satıcı",
        _ => role.ToString(),
    };
}
