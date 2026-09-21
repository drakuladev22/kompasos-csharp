using System;
using KompasOS.Core.Domain.Auth;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// «İŞÇİLƏR YALNIZ KİOSK EKRANINI GÖRSÜN» — qaydanın tək mənbəyi.
///
/// <para>
/// <b>Niyə tək mənbə lazım oldu:</b> qayda İKİ yerdə tətbiq olunur — girişdən sonrakı
/// marşrut (<c>LoginViewModel.RouteAfterLogin</c>) və shell kilidi
/// (<c>ShellViewModel.ApplyAuthState</c>). Əvvəl hər ikisində <c>is SystemRole.Seller</c>
/// AYRICA yazılmışdı. Birinə rol əlavə edib digərini unutmaq işçini yarımçıq vəziyyətdə
/// qoyardı: ya menyu görünür, açılan hər ekran isə kioskdur; ya da tərsinə — kiosk
/// açılmır, amma bütün admin bölmələri əlçatandır.
/// </para>
/// </summary>
public class KioskOnlyRolesTests
{
    /// <summary>Satıcı — məhsulun ilk gündən kiosk-yönlü rolu.</summary>
    [Fact]
    public void A_seller_only_sees_the_kiosk()
        => Assert.True(SystemRole.Seller.IsKioskOnly());

    /// <summary>
    /// <b>Mağaza Meneceri kiosk-yönlü DEYİL</b> — və bu, sınaqla öyrənilmiş qərardır.
    ///
    /// <para>
    /// Bir dəfə siyahıya salındı; <c>MenuRouteParityTests</c> dərhal göstərdi ki, onda
    /// menecerin ƏLÇATAN EKRANI QALMIR. Səbəb: onun 7 vəzifəsi (gündəlik tabel, tapşırıq
    /// təyini/təsdiqi, performans, insident, filial söhbəti, işçi hesabatları) kioskda
    /// YOXDUR. Menecer kassada duran işçi deyil, nəzarətçidir.
    /// </para>
    /// </summary>
    [Fact]
    public void A_store_manager_is_not_kiosk_only()
        => Assert.False(SystemRole.StoreManager.IsKioskOnly());

    /// <summary>
    /// <b>Kamera Nəzarətçisi KİOSK-YÖNLÜ DEYİL.</b> Onun iş yeri «Qayıdış Təsdiqi»
    /// növbəsidir; kioska salsaydıq həmin növbəyə ümumiyyətlə çata bilməzdi.
    /// </summary>
    [Fact]
    public void A_camera_operator_keeps_their_own_queue()
        => Assert.False(SystemRole.CameraOperator.IsKioskOnly());

    /// <summary>İdarəetmə pillələri admin panelini görür.</summary>
    [Theory]
    [InlineData(SystemRole.Root)]
    [InlineData(SystemRole.Ceo)]
    [InlineData(SystemRole.Admin)]
    [InlineData(SystemRole.HrAdmin)]
    public void Admin_tier_roles_are_not_kiosk_only(SystemRole role)
        => Assert.False(role.IsKioskOnly());

    /// <summary>
    /// Kiosk-yönlü rollar həm də mağaza-pilləlidir. Bu, təsadüf deyil: kiosk mağaza
    /// terminalıdır. Əks olsaydı (məs. HR kiosk-yönlü sayılsaydı) anti-fraud vəzifə
    /// ayrılığı ilə ziddiyyət yaranardı.
    /// </summary>
    /// <remarks>
    /// Tərs istiqamət DOĞRU DEYİL: hər mağaza-pilləli rol kiosk-yönlü deyil — Mağaza
    /// Meneceri məhz belədir.
    /// </remarks>
    [Fact]
    public void Every_kiosk_only_role_is_a_store_tier_role()
    {
        foreach (var role in Enum.GetValues<SystemRole>())
            if (role.IsKioskOnly())
                Assert.True(role.IsStoreTier(), role.ToString());
    }
}
