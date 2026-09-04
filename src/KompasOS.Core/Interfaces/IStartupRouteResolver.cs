using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Python `_resolve_startup_route(context)` ekvivalenti (app.py:5619).
/// Splash-dan sonra hansı ekranın açılacağını üç haldan biri ilə həll edir:
/// sxem tətbiq olunmayıb, ilk quraşdırma sihirbazı, yoxsa adi giriş.
/// </summary>
/// <remarks>
/// Bir üçüncü hal (SchemaMissing) qəsdən ayrılıb — əvvəllər C# port belə hallar
/// üçün sükutla Login-ə düşürdü və istifadəçi "istifadəçi adı yanlışdır" mesajını
/// alırdı, halbuki səbəb quraşdırılmamış cədvəllər idi (SQLSTATE 42P01).
/// </remarks>
public interface IStartupRouteResolver
{
    /// <summary>Config + DB vəziyyətinə əsasən hansı ekranın açılmasını qaytarır.</summary>
    Task<StartupRoute> ResolveAsync(CancellationToken cancellationToken = default);
}

public enum StartupRoute
{
    /// <summary>Cədvəllər yoxdur (42P01) — sihirbaz da işləyə bilməz, fatal error göstər.</summary>
    SchemaMissing = 0,
    /// <summary>Tenant-də aktiv ROOT/CEO yoxdur — FirstRunSetupWizard aç.</summary>
    SetupWizard = 1,
    /// <summary>Ən azı bir ROOT/CEO admin var — Login ekranı aç.</summary>
    Login = 2,
    /// <summary>Config yoxdur — Onboarding recovery ekranı (DSN daxil edilməlidir).</summary>
    ConfigMissing = 3,
}
