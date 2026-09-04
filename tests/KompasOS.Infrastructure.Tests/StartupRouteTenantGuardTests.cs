using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// REQRESSİYA — «login ekranı açılır, amma heç kim girə bilmir» çıxılmazı.
///
/// <para>
/// <b>BUG:</b> config-də <c>TenantId</c> olmadıqda iki komponent ƏKS qərar verirdi:
/// <list type="bullet">
/// <item><see cref="PostgresStartupRouteResolver"/> <c>@tenantId</c>-ni NULL göndərib
/// Root scope-a düşür, BÜTÜN tenant-lərdə ROOT/CEO sayır, sayı &gt; 0 tapıb
/// <see cref="StartupRoute.Login"/> qaytarırdı;</item>
/// <item><c>Argon2PasswordAuthenticator</c> isə eyni şəraitdə cross-tenant giriş riskinə
/// görə HƏR girişi fail-closed rədd edirdi.</item>
/// </list>
/// Nəticə: istifadəçi düzgün ad/parol yazır, hər dəfə rədd cavabı alırdı.
/// Canlı quraşdırmada məhz bu baş verirdi (<c>config.TenantId = NULL</c> təsdiqlənib).
/// </para>
///
/// <para>
/// Bu testlər DB TƏLƏB ETMİR: tenant yoxlaması bağlantı açılmazdan ƏVVƏL işləyir.
/// DSN qəsdən yararsız verilir — kod DB-yə getsəydi test bağlantı xətası ilə düşərdi,
/// yəni «erkən qayıdış» xüsusiyyəti də kilidlənmiş olur.
/// </para>
/// </summary>
public class StartupRouteTenantGuardTests
{
    /// <summary>Heç bir hosta qoşula bilməyən, lakin formatca düzgün DSN.</summary>
    private const string UnreachableDsn =
        "postgresql://user:pass@127.0.0.1:1/kompasos_test_unreachable";

    [Fact]
    public async Task No_Tenant_In_Config_Routes_To_Setup_Wizard_Not_Login()
    {
        var resolver = new PostgresStartupRouteResolver(
            new StubConfig(Config(tenantId: null)),
            NullLogger<PostgresStartupRouteResolver>.Instance);

        var route = await resolver.ResolveAsync();

        Assert.Equal(StartupRoute.SetupWizard, route);
    }

    [Fact]
    public async Task Missing_Config_Still_Routes_To_ConfigMissing()
    {
        // Tenant qapısı MÖVCUD davranışı üstələməməlidir — config ümumiyyətlə yoxdursa
        // cavab yenə `ConfigMissing`-dir (Recovery ekranına çıxış oradadır).
        var resolver = new PostgresStartupRouteResolver(
            new StubConfig(null),
            NullLogger<PostgresStartupRouteResolver>.Instance);

        Assert.Equal(StartupRoute.ConfigMissing, await resolver.ResolveAsync());
    }

    [Fact]
    public async Task Missing_Dsn_Still_Routes_To_ConfigMissing_Even_With_A_Tenant()
    {
        var resolver = new PostgresStartupRouteResolver(
            new StubConfig(Config(tenantId: Guid.NewGuid(), dsn: null)),
            NullLogger<PostgresStartupRouteResolver>.Instance);

        Assert.Equal(StartupRoute.ConfigMissing, await resolver.ResolveAsync());
    }

    [Fact]
    public async Task Tenant_Present_Proceeds_Past_The_Guard_To_The_Database()
    {
        // Tenant varsa qapı KEÇİRİR və kod DB-yə gedir. DSN əlçatmaz olduğu üçün
        // nəticə `SetupWizard` OLMAMALIDIR — əks halda qapı səhvən hər şeyi tutardı.
        var resolver = new PostgresStartupRouteResolver(
            new StubConfig(Config(tenantId: Guid.NewGuid())),
            NullLogger<PostgresStartupRouteResolver>.Instance);

        var route = await resolver.ResolveAsync();

        Assert.NotEqual(StartupRoute.SetupWizard, route);
    }

    // ─────────────── köməkçilər ───────────────

    private static KompasConfig Config(Guid? tenantId, string? dsn = UnreachableDsn) =>
        new(PostgresDsn: dsn,
            TenantSupabaseUrl: null,
            TenantSupabaseAnonKey: null,
            VendorSupabaseUrl: null,
            VendorSupabaseAnonKey: null,
            DeviceUuid: "test-device",
            HashPepper: null,
            HashPepperPrevious: null,
            TenantId: tenantId);

    private sealed class StubConfig : IConfigManager
    {
        private readonly KompasConfig? _cfg;
        public StubConfig(KompasConfig? cfg) => _cfg = cfg;
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_cfg);
        public bool Exists => _cfg is not null;
        public string ConfigFilePath => "(test)";
    }
}
