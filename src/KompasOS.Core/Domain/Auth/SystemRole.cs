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

    /// <summary>
    /// YALNIZ kiosk ekranını görən rol — admin paneli, yan menyu və başlıq ümumiyyətlə
    /// render olunmur.
    ///
    /// <para>
    /// <b>Niyə burada, ekranlarda deyil:</b> qayda İKİ yerdə tətbiq olunur — girişdən
    /// sonrakı marşrut (<c>LoginViewModel.RouteAfterLogin</c>) və shell kilidi
    /// (<c>ShellViewModel.ApplyAuthState</c>). Əvvəl hər ikisində
    /// <c>role is SystemRole.Seller</c> AYRICA yazılmışdı; birinə rol əlavə edib
    /// digərini unutmaq işçini «menyusu var, amma açdığı hər ekran kiosk» vəziyyətində
    /// qoyardı. İndi mənbə TƏKDİR.
    /// </para>
    ///
    /// <para>
    /// <b>Kamera Nəzarətçisi QƏSDƏN kənardadır:</b> onun yeganə vəzifəsi qayıdışları
    /// təsdiqləməkdir və iş yeri «Qayıdış Təsdiqi» növbəsidir. Kioska salsaydıq həmin
    /// növbəyə ümumiyyətlə çata bilməzdi.
    /// </para>
    ///
    /// <para>
    /// <b>Mağaza Meneceri də QƏSDƏN kənardadır.</b> Bir dəfə siyahıya salındı, lakin
    /// testlər dərhal göstərdi ki, onda menecerin ƏLÇATAN EKRANI QALMIR
    /// (<c>MenuRouteParityTests</c>). Səbəb aydındır: onun 7 vəzifəsi var — gündəlik
    /// tabel, tapşırıq təyini və təsdiqi, performans qiymətləndirməsi, insident
    /// bildirişi, filial söhbəti, işçi hesabatları. Bunların heç biri kioskda yoxdur.
    /// Menecer kassada duran işçi deyil, nəzarətçidir; onun giriş ekranı gündəlik
    /// tabeldir (bax <c>LoginViewModel.RouteAfterLogin</c>).
    /// </para>
    /// </summary>
    public static bool IsKioskOnly(this SystemRole role) =>
        role is SystemRole.Seller;
}
