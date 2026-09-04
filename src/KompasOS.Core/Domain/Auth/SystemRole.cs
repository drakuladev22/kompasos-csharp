namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 2 — 7 rol. Root təchizatçıdır (bizik), CEO müştəri sahibidir —
/// AYRI pillələrdir (ən tez-tez edilən səhv).
/// </summary>
public enum SystemRole
{
    Root = 0,
    Ceo = 1,
    Admin = 2,
    HrAdmin = 3,
    StoreManager = 4,
    CameraOperator = 5,
    Seller = 6
}

/// <summary>
/// Anti-fraud vəzifə ayrılığının iki rol-sinfi (Python <c>SystemRole.is_camera_type</c> və
/// <c>ANTI_FRAUD_FORBIDDEN_ROLES</c> qarşılığı).
///
/// <para>
/// <b>Niyə enum-un özündə deyil, extension kimi:</b> bunlar rolun kimliyi deyil, ona tətbiq
/// olunan İCAZƏ QAYDASIDIR. Custom vəzifələr eyni semantikanı <c>positions.is_store_tier</c>
/// sütunu ilə daşıyır və çağıran yer onu AYRICA ötürməlidir — yalnız sistem rolunu yoxlamaq
/// kifayət deyil (Python-dakı T6 dərsi: prioritet-3 custom rol <c>HR_ADMIN</c> kimi görünüb
/// anti-fraud qapısını yan keçirdi).
/// </para>
/// </summary>
public static class SystemRoleExtensions
{
    /// <summary>Kamera-tipli rol — cərimə YARADAN tərəf.</summary>
    public static bool IsCameraType(this SystemRole role) => role == SystemRole.CameraOperator;

    /// <summary>Mağaza-pilləli rol — anti-fraud flag-lərin heç vaxt verilmədiyi tərəf.</summary>
    public static bool IsStoreTier(this SystemRole role) =>
        role is SystemRole.StoreManager or SystemRole.Seller;
}
