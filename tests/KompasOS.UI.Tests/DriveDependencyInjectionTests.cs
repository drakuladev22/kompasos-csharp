using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using KompasOS.Infrastructure.Storage;
using KompasOS.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Tests;

/// <summary>
/// Drive DI qrafının HƏQİQƏTƏN həll olunduğunu yoxlayır.
///
/// <para>
/// <b>Niyə bu test var:</b> qeydiyyat sətri kompilyasiya olunur, lakin konteyner obyekti
/// YALNIZ ilk <c>GetRequiredService</c> anında qurmağa çalışır. Məhz bu boşluqda gizlənən
/// canlı qüsur tapıldı: <c>AddSingleton&lt;SecretCipher&gt;()</c> — sinifin yeganə konstruktoru
/// <c>string keyFilePath</c> aldığı üçün konteyner onu həll edə bilmirdi və ilk resolve
/// <c>InvalidOperationException</c> atırdı. Qüsur illərlə görünməmişdi, çünki <c>SecretCipher</c>
/// yalnız lazy şəkildə istənilirdi. Bu test həmin sinfi bağlayır.
/// </para>
///
/// <para>
/// Test MƏHZ <see cref="DriveServiceRegistration.AddDriveIntegration"/>-i çağırır — yəni
/// istehsalatda işlədilən EYNİ qeydiyyatı, onun surətini yox.
/// </para>
/// </summary>
public class DriveDependencyInjectionTests : IDisposable
{
    private readonly string _workDir;

    public DriveDependencyInjectionTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "kompasos-drive-di", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Every_drive_service_resolves_from_the_production_registration()
    {
        using var provider = BuildProvider();

        Assert.NotNull(provider.GetRequiredService<IAmbientTenantContext>());
        Assert.NotNull(provider.GetRequiredService<IDriveOAuthClientProvider>());
        Assert.NotNull(provider.GetRequiredService<IDriveConnectionRepository>());
        Assert.NotNull(provider.GetRequiredService<IUploadOwnerLinkWriter>());
        Assert.NotNull(provider.GetRequiredService<IReportRecipientDirectory>());
        Assert.NotNull(provider.GetRequiredService<IDriveQuotaNotifier>());
        Assert.NotNull(provider.GetRequiredService<ImageFileCache>());
        Assert.NotNull(provider.GetRequiredService<IDriveScopeFactory>());
    }

    [Fact]
    public void SecretCipher_resolves_from_the_container()
    {
        // Regressiya: `AddSingleton<SecretCipher>()` (parametrsiz) burada çökürdü.
        using var provider = BuildProvider();
        Assert.NotNull(provider.GetRequiredService<SecretCipher>());
    }

    [Fact]
    public void Concrete_factory_and_its_interface_are_the_same_instance()
    {
        using var provider = BuildProvider();

        // `MonthlyFineReportPublisher` KONKRET `DriveProviderFactory` tələb edir, yəni interfeys
        // qeydiyyatı ayrı nüsxə yaratsaydı, hesabat başqa (boş) keşlə işləyərdi.
        var concrete = provider.GetRequiredService<DriveScopeFactory>();
        var abstraction = provider.GetRequiredService<IDriveScopeFactory>();
        Assert.Same(concrete, abstraction);
    }

    [Fact]
    public void The_background_drain_service_is_registered_as_a_hosted_service()
    {
        using var provider = BuildProvider();

        var hosted = provider.GetServices<IHostedService>().ToList();
        Assert.Contains(hosted, s => s is EvidenceUploadDrainService);
    }

    [Fact]
    public async Task Drain_service_stays_idle_without_a_session_instead_of_crashing_at_startup()
    {
        using var provider = BuildProvider();
        var service = provider.GetServices<IHostedService>().OfType<EvidenceUploadDrainService>().Single();

        // Proses açılışında hələ login olunmayıb. Servis çökməməli, sadəcə dövrəni ötürməlidir.
        var report = await service.DrainOnceAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Null(report);
    }

    [Fact]
    public void Report_viewmodel_resolves_with_its_drive_dependencies()
    {
        using var provider = BuildProvider();

        // VM konstruktoruna üç yeni asılılıq əlavə edildi — konteyner onları doldura bilməsə
        // ekran açılışda çökərdi (build vaxtı bu görünmür).
        Assert.NotNull(provider.GetRequiredService<KompasOS.UI.ViewModels.Reports.MonthlyReportsViewModel>());
    }

    /// <summary>
    /// İstehsalat qeydiyyatı + Drive-dan KƏNAR ön şərtlər. Ön şərtlər burada verilir, çünki
    /// <see cref="DriveServiceRegistration"/> onları QƏSDƏN qeydiyyata almır (iki mənbə
    /// yaranmasın).
    /// </summary>
    private ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        // Ön şərtlər — App.xaml.cs-də Drive blokundan ƏVVƏL qeydiyyatdadır.
        services.AddSingleton<IConfigManager>(new StubConfigManager());
        services.AddSingleton(_ => new SecretCipher(Path.Combine(_workDir, "test.key")));
        services.AddSingleton<ICurrentActorContext, CurrentActorContext>();

        services.AddDriveIntegration();

        // `MonthlyReportsViewModel` üçün Drive-dan kənar asılılıqlar bu testin mövzusu deyil —
        // yalnız VM-in Drive portlarını ala bildiyini yoxlayırıq.
        services.AddSingleton(_ => (KompasOS.Core.UseCases.ReportingUseCase)null!);
        services.AddSingleton(_ => (IMonthlyReportFactsProvider)null!);
        services.AddSingleton(_ => (IMonthlyReportWriter)null!);
        services.AddSingleton(_ => (IFineRepository)null!);
        services.AddSingleton(_ => (KompasOS.Core.UseCases.IBenchmarkMetricProvider)null!);
        services.AddSingleton(_ => (KompasOS.Core.Interfaces.IStoreRepository)null!);
        // Root (vendor) sessiyasında hesabatın ŞİRKƏT seçicisinin mənbəyi. VM-ə əlavə olundu
        // ki, vendor öz PC-sindən müştəri şirkətinin aylıq hesabatını çıxara bilsin —
        // əvvəl Root sessiya bu ekranda tamamilə bağlı idi.
        services.AddSingleton(_ => (KompasOS.Core.Interfaces.IRootControlTenantDirectory)null!);
        services.AddTransient<KompasOS.UI.ViewModels.Reports.MonthlyReportsViewModel>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            // Qeydiyyat səhvləri RESOLVE anında yox, QURULUŞ anında üzə çıxsın.
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    private sealed class StubConfigManager : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<KompasConfig?>(null);
    }
}
