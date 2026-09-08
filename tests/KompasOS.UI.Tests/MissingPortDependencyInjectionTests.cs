using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Tests;

/// <summary>
/// <c>IVendorAuditLog</c> və <c>IEmployeeCompensationStore</c> Core-da elan olunmuşdu və
/// use case-ləri DI-da qeydiyyatlı idi, LAKİN portun nə implementasiyası, nə də qeydiyyatı
/// var idi. Nəticə: <see cref="MasterLicensePanelUseCase"/> (Master lisenziya panelinin DÖRD
/// ekranı) və <see cref="BulkOperationsUseCase"/> ilk resolve anında
/// <c>InvalidOperationException: Unable to resolve service…</c> ilə çökürdü.
///
/// <para>
/// <b>Niyə <see cref="DriveDependencyInjectionTests"/> ilə eyni naxış:</b> qeydiyyat sətri
/// kompilyasiya olunur — boşluq YALNIZ konteyner qurulanda görünür. <c>ValidateOnBuild</c>
/// həmin anı testə gətirir.
/// </para>
/// </summary>
public class MissingPortDependencyInjectionTests
{
    [Fact]
    public void MasterLicensePanelUseCase_konteynerden_hell_olunur()
    {
        using var provider = BuildProvider();
        Assert.NotNull(provider.GetRequiredService<MasterLicensePanelUseCase>());
    }

    [Fact]
    public void Vendor_audit_portu_REAL_adapterə_baglanir_InMemory_e_yox()
    {
        // Audit izinin proses bağlananda itməsi qəbuledilməzdir — bu port heç vaxt
        // in-memory stub-a qaytarılmamalıdır.
        using var provider = BuildProvider();
        Assert.IsType<SupabaseVendorAuditLog>(provider.GetRequiredService<IVendorAuditLog>());
    }

    [Fact]
    public void BulkOperationsUseCase_konteynerden_hell_olunur()
    {
        // Maaş cədvəli olmasa da use case QURULMALIDIR — `Transfer` və `RoleChange`
        // toplu əməliyyatları ondan asılıdır (bax UnavailableEmployeeCompensationStore).
        using var provider = BuildProvider();
        Assert.NotNull(provider.GetRequiredService<BulkOperationsUseCase>());
    }

    [Fact]
    public void Kompensasiya_portu_aciq_imtina_edən_adapterə_baglanir()
    {
        using var provider = BuildProvider();
        Assert.IsType<UnavailableEmployeeCompensationStore>(
            provider.GetRequiredService<IEmployeeCompensationStore>());
    }

    /// <summary>
    /// İki use case-in qrafı. YENİ qeydiyyatlar (App.xaml.cs-dəki eyni cüt) REALDIR;
    /// mövzu ilə əlaqəsi olmayan portlar null-cast stub-larla doldurulur —
    /// <see cref="DriveDependencyInjectionTests"/>-dəki eyni üsul.
    /// </summary>
    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfigManager>(new StubConfigManager());

        // ─── App.xaml.cs-dəki YENİ qeydiyyatlar (bu testin mövzusu) ───
        services.AddSingleton<IVendorAuditLog, SupabaseVendorAuditLog>();
        services.AddSingleton<IEmployeeCompensationStore, UnavailableEmployeeCompensationStore>();

        // ─── Qraf üçün mövzudan kənar asılılıqlar ───
        services.AddSingleton(_ => (IVendorSubscriptionRepository)null!);
        services.AddSingleton(_ => (IMasterAuthGuard)null!);
        services.AddSingleton(_ => (IServerClock)null!);
        services.AddSingleton(_ => (IDomainEventDispatcher)null!);
        services.AddSingleton(_ => (IAuditLog)null!);
        services.AddSingleton(_ => (IEmployeeRepository)null!);
        // #61 — `BulkOperationsUseCase` artıq `can_perform_bulk_operations` bayrağını yoxlayır.
        // Digər portlar `null!` kimi qeyd olunur (qraf üçün mövzudan kənardır), lakin bu use-case
        // konstruktorda `ArgumentNullException` atır — icazə portu heç vaxt boş ola bilməz.
        services.AddSingleton<IPermissionService>(new StubPermissions());

        services.AddSingleton<MasterLicensePanelUseCase>();
        services.AddSingleton<BulkOperationsUseCase>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    /// <summary>Qraf yoxlaması üçün minimal qoşqu — qərar vermir, sadəcə <c>null</c> deyil.</summary>
    private sealed class StubPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class StubConfigManager : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<KompasConfig?>(null);
    }
}
