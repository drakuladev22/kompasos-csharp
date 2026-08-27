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
