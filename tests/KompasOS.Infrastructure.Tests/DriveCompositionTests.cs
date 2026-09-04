using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Per-tenant Drive qrafının kompozisiyası — <see cref="DriveScopeFactory"/> və
/// <see cref="EvidenceUploadDrainService"/>-in tenant tapma davranışı.
///
/// <para>
/// Bu testlərin əsas sualı: <b>aktiv tenant olmayanda sistem SÜKUTLA dayanırmı?</b> Cavab
/// «xeyr» olmalıdır — dövrə ötürülür, lakin səbəb jurnala düşür və sübut şəkilləri növbədə
/// gözləyir.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DriveCompositionTests : IDisposable
{
    private readonly string _workDir;

    public DriveCompositionTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "kompasos-drive-composition", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    // ========================= DriveScopeFactory ========================= //

    [Fact]
    public void Create_returns_the_same_graph_for_the_same_tenant()
    {
        var tenantId = Guid.NewGuid();
        using var factory = NewFactory(new FakeAmbient(tenantId));

        var first = factory.Create(TenantScope.Create(tenantId), tenantId);
        var second = factory.Create(TenantScope.Create(tenantId), tenantId);

        // Keş DÜZGÜNLÜK məsələsidir: ikinci nüsxə eyni SQLite faylı üçün ikinci «tək-yazıcı»
        // semaforu və ikinci HTTP klienti yaradardı.
        Assert.Same(first, second);
        Assert.Same(first.Queue, second.Queue);
    }

    [Fact]
    public void Create_builds_separate_graphs_for_separate_tenants()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        using var factory = NewFactory(new FakeAmbient(a));

        var first = factory.Create(TenantScope.Create(a), a);
        var second = factory.Create(TenantScope.Create(b), b);

        Assert.NotSame(first, second);
        Assert.Equal(a, first.TenantId);
        Assert.Equal(b, second.TenantId);
    }

    [Fact]
    public void Create_refuses_a_root_cross_tenant_scope()
    {
        using var factory = NewFactory(new FakeAmbient(null));

        // Root scope ilə yükləmə sübutu SƏHV hesaba yazardı — açıq xəta sükutlu səhvdən üstündür.
        var ex = Assert.Throws<ArgumentException>(
            () => factory.Create(TenantScope.Root, Guid.NewGuid()));
        Assert.Contains("Root", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Create_refuses_an_empty_tenant_id()
    {
        var tenantId = Guid.NewGuid();
        using var factory = NewFactory(new FakeAmbient(tenantId));

        Assert.Throws<ArgumentException>(
            () => factory.Create(TenantScope.Create(tenantId), Guid.Empty));
    }

    [Fact]
    public void CreateForCurrentTenant_returns_null_when_no_session_is_active()
    {
        using var factory = NewFactory(new FakeAmbient(null));

        // `null` istisna DEYİL — login olunmamış vəziyyət normal haldır.
        Assert.Null(factory.CreateForCurrentTenant());
    }

    [Fact]
    public void CreateForCurrentTenant_builds_the_graph_once_the_session_has_a_tenant()
    {
        var ambient = new FakeAmbient(null);
        using var factory = NewFactory(ambient);

        Assert.Null(factory.CreateForCurrentTenant());

        // Login baş verdi — ayrıca «hadisəyə abunə ol» mexanizmi olmadan növbəti çağırış işləyir.
        var tenantId = Guid.NewGuid();
        ambient.SetTenant(tenantId);

        var scope = factory.CreateForCurrentTenant();
        Assert.NotNull(scope);
        Assert.Equal(tenantId, scope!.TenantId);
    }

    // ====================== EvidenceUploadDrainService ==================== //

    [Fact]
    public async Task Drain_skips_the_cycle_and_reports_null_when_there_is_no_tenant()
    {
        var ambient = new FakeAmbient(null);
        var service = new EvidenceUploadDrainService(
            new FakeScopeFactory(null), ambient, NullLogger<EvidenceUploadDrainService>.Instance);

        var report = await service.DrainOnceAsync(DateTimeOffset.UtcNow);

        // `null` = dövrə ötürüldü. Servis DAYANMIR — növbəti turda yenidən cəhd edir.
        Assert.Null(report);
    }

    [Fact]
    public async Task Drain_runs_the_cycle_once_a_tenant_becomes_available()
    {
        var tenantId = Guid.NewGuid();
        var scope = new RecordingScope(tenantId);
        var factory = new FakeScopeFactory(scope);
        var service = new EvidenceUploadDrainService(
            factory, new FakeAmbient(tenantId), NullLogger<EvidenceUploadDrainService>.Instance);

        var report = await service.DrainOnceAsync(DateTimeOffset.UtcNow);

        Assert.NotNull(report);
        Assert.Equal(1, scope.CycleCount);
    }

    [Fact]
    public async Task Drain_does_not_swallow_a_cycle_failure()
    {
        var tenantId = Guid.NewGuid();
        var scope = new RecordingScope(tenantId) { ThrowOnCycle = true };
        var service = new EvidenceUploadDrainService(
            new FakeScopeFactory(scope), new FakeAmbient(tenantId),
            NullLogger<EvidenceUploadDrainService>.Instance);

        // `DrainOnceAsync` istisnanı UDMUR — onu `ExecuteAsync`-dəki tur-səviyyəli tutucu
        // loglayır. Udulsaydı, diaqnostika ekranı da «hər şey qaydasındadır» göstərərdi.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.DrainOnceAsync(DateTimeOffset.UtcNow));
    }

    // ========================== köməkçilər =============================== //

    private DriveScopeFactory NewFactory(FakeAmbient ambient) =>
        new(
            new StubConnectionRepository(),
            new StubOAuthProvider(),
            new StubLinkWriter(),
            new LogDriveQuotaNotifier(NullLogger<LogDriveQuotaNotifier>.Instance),
            ambient,
            new StubConfigManager(),
            new ImageFileCache(NullLogger<ImageFileCache>.Instance, Path.Combine(_workDir, "cache")),
            // Açar faylı müvəqqəti qovluqdadır. DPAPI YALNIZ şifrələmə/deşifrə anında işə düşür —
            // bu testlər fayl yazmır, yəni maşının açar anbarına toxunulmur.
            new KompasOS.Infrastructure.Security.SecretCipher(Path.Combine(_workDir, "test.key")),
            NullLoggerFactory.Instance,
            new DriveOptions { DataDirectory = Path.Combine(_workDir, "data") });

    private sealed class FakeAmbient : IAmbientTenantContext
    {
        private Guid? _tenantId;
        public FakeAmbient(Guid? tenantId) => _tenantId = tenantId;

        public void SetTenant(Guid tenantId) => _tenantId = tenantId;

        public AmbientTenant? Current =>
            _tenantId is Guid id ? new AmbientTenant(TenantScope.Create(id), id) : null;

        public string UnavailableReasonAz =>
            _tenantId is null ? "Sessiya açılmayıb — istifadəçi hələ daxil olmayıb." : string.Empty;
    }

    private sealed class FakeScopeFactory : IDriveScopeFactory
    {
        private readonly IDriveScope? _scope;
        public FakeScopeFactory(IDriveScope? scope) => _scope = scope;

        public IDriveScope Create(TenantScope scope, Guid tenantId) =>
            _scope ?? throw new InvalidOperationException("qraf yoxdur");

        public IDriveScope? CreateForCurrentTenant() => _scope;
    }

    private sealed class RecordingScope : IDriveScope
    {
        public RecordingScope(Guid tenantId)
        {
            TenantId = tenantId;
            Scope = TenantScope.Create(tenantId);
        }

        public int CycleCount { get; private set; }
        public bool ThrowOnCycle { get; init; }

        public TenantScope Scope { get; }
        public Guid TenantId { get; }
        public IEvidenceUploadQueue Queue => throw new NotSupportedException();
        public IDriveProviderFactory Providers => throw new NotSupportedException();
        public IMonthlyFineReportPublisher Reports => throw new NotSupportedException();

        public Task<UploadRunReport> RunUploadCycleAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
        {
            if (ThrowOnCycle) throw new InvalidOperationException("baza əlçatmazdır");
            CycleCount++;
            return Task.FromResult(new UploadRunReport());
        }

        public Task<QuotaCheckResult> CheckQuotaAsync(DateTimeOffset nowUtc, CancellationToken ct = default) =>
            Task.FromResult(new QuotaCheckResult());
    }

    /// <summary>Qraf QURULUŞUNU yoxlayan testlər üçün — heç bir metod çağırılmır.</summary>
    private sealed class StubConnectionRepository : IDriveConnectionRepository
    {
        public Task<IReadOnlyList<DriveConnection>> ListAllAsync(TenantScope s, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DriveConnection?> GetAsync(TenantScope s, Guid t, Guid c, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DriveConnection?> GetActiveAsync(TenantScope s, Guid t, CancellationToken ct = default) => Task.FromResult<DriveConnection?>(null);
        public Task<DriveConnection> RequireActiveAsync(TenantScope s, Guid t, CancellationToken ct = default) => throw new NoActiveDriveConnectionException();
        public Task<DriveConnection> ConnectAsync(TenantScope s, Guid t, string e, string r, Guid? by, DateTimeOffset n, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetRefreshTokenAsync(TenantScope s, Guid t, Guid c, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateQuotaAsync(TenantScope s, Guid t, Guid c, QuotaStatus q, DateTimeOffset n, bool m, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> MarkRevokedAsync(TenantScope s, Guid t, Guid c, DateTimeOffset n, CancellationToken ct = default) => Task.FromResult(false);
        public Task MarkQuotaWarningSentAsync(TenantScope s, Guid t, Guid c, DateTimeOffset n, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetRootFolderAsync(TenantScope s, Guid t, Guid c, string f, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordErrorAsync(TenantScope s, Guid t, Guid c, string m, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubOAuthProvider : IDriveOAuthClientProvider
    {
        public Task<DriveOAuthClient?> GetAsync(CancellationToken ct = default) =>
            Task.FromResult<DriveOAuthClient?>(null);
    }

    private sealed class StubLinkWriter : IUploadOwnerLinkWriter
    {
        public Task WriteAsync(TenantScope s, Guid t, UploadOwnerType ot, string oid, StorageReference r, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class StubConfigManager : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default) => Task.FromResult<KompasConfig?>(null);
    }
}
