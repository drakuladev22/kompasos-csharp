using System;
using System.Collections.Generic;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.UI.Services;

/// <summary>
/// SPEC Faza 4 — ekranlar arasında keçidi idarə edir.
/// İki üsul: (a) tip-ilə (compile-time güvən), (b) route ilə (XAML-den çağrı üçün rahat).
///
/// **Wave 15 (NavigationRegistry):** hər route qeydiyyatı zamanı icazə tələbi metadatası
/// verilə bilər. <see cref="NavigateTo(string)"/> icazə pozuntusunda snackbar göstərir və
/// naviqasiyanı ləğv edir — Kompas "görmək = səlahiyyət" prinsipinin runtime tərəfi.
/// </summary>
public interface INavigationService
{
    UserControl? CurrentView { get; }
    string? CurrentRoute { get; }
    event EventHandler? Navigated;

    void NavigateTo<TView>() where TView : UserControl;
    void NavigateTo(string route);

    /// <summary>Route qeydiyyat (mövcud). İcazə metadatası verilmirsə hər autentikasiya olunmuş
    /// aktor keçə bilir.</summary>
    void Register(string route, Type viewType);

    /// <summary>Rol/icazə metadatası ilə route qeydiyyat. Ən azı bir şərt (rol siyahısı,
    /// hər hansı icazə flag, ya heç biri) təmin olunmalıdır.</summary>
    void Register(string route, Type viewType, RouteAccessPolicy policy);

    /// <summary>Verilmiş route cari aktora görə görünə bilirmi? Sidebar/menu üçün.</summary>
    bool IsRouteVisible(string route);

    /// <summary>Cari aktor üçün görünən bütün route-lar (menu qurmaq üçün).</summary>
    IReadOnlyList<string> VisibleRoutes();
}

/// <summary>
/// Route-a giriş şərtləri. Boş dəst = ümumi giriş (sadəcə auth tələb olunur).
/// Rol siyahısı VƏ icazə siyahısı təyin edilibsə - **hər hansı biri** kifayətdir (OR).
/// <para>
/// <see cref="RequiresAllStores"/> isə rol/icazədən ƏLAVƏ şərtdir (AND): ekranın use-case-i
/// yalnız bütün filialları görən aktora işləyirsə, filiala bağlı rol onu flag-i olsa belə
/// görməməlidir — əks halda menyu açar, use-case isə «texniki xəta» ilə dayanar
/// (canlı QA, 2026-10-04, «Müqayisə» ekranı).
/// </para>
/// </summary>
public sealed record RouteAccessPolicy(
    IReadOnlyCollection<SystemRole>? AllowedRoles = null,
    IReadOnlyCollection<Permission>? AnyOfPermissions = null,
    bool PreAuthAllowed = false,
    bool RequiresAllStores = false)
{
    public static readonly RouteAccessPolicy AuthenticatedOnly = new();
    public static readonly RouteAccessPolicy PreAuth = new(PreAuthAllowed: true);
    public static RouteAccessPolicy RootOnly() => new(new[] { SystemRole.Root });
    public static RouteAccessPolicy RootCeo() => new(new[] { SystemRole.Root, SystemRole.Ceo });
    public static RouteAccessPolicy AnyOf(params Permission[] perms) => new(AnyOfPermissions: perms);
}
