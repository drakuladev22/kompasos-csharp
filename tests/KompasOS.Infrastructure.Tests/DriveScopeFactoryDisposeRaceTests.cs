using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Y-19 — <see cref="DriveScopeFactory"/> bağlanma yarışı.
///
/// <para>
/// <b>Köhnə ardıcıllıq:</b> <c>Create</c> qapıdan KƏNARDA <c>_disposed</c> (volatile deyil)
/// yoxlayır → <c>_buildGate.Wait()</c> → <c>_scopes[tenantId] = built</c>. <c>Dispose()</c>
/// isə heç bir sinxronizasiya olmadan bayrağı qoyur, <c>_scopes</c>-i boşaldır,
/// <c>_sharedTransport</c>-u və <c>_buildGate</c>-i dispose edir. Nəticə iki yönlü idi:
/// (a) bağlanma anında quraşdırma sapı qapıda <see cref="ObjectDisposedException"/> alırdı,
/// (b) drain-dən SONRA <c>_scopes</c>-ə yazılan qraf heç vaxt bağlanmırdı — SQLite bağlantısı
/// və <c>HttpClient</c> sızırdı.
/// </para>
///
/// <para>
/// CLAUDE.md konkurrensiyanı «bilinən həssas sahə» elan edir: Python versiyasının çökmələri
/// məhz belə sinxronlaşdırılmamış paylaşılan vəziyyətdən gəlirdi.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DriveScopeFactoryDisposeRaceTests : IDisposable
{
    private readonly string _workDir;

    public DriveScopeFactoryDisposeRaceTests()
    {
        _workDir = Path.Combine(Path.GetTempPath(), "kompasos-drive-dispose-race", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workDir, recursive: true); } catch (IOException) { }
    }

    /// <summary>
    /// Bağlanma ilə eyni anda gedən <see cref="DriveScopeFactory.Create"/> çağırışları
    /// YALNIZ <see cref="ObjectDisposedException"/> ilə bitə bilər — başqa heç bir istisna
    /// növü (xüsusən <c>SemaphoreSlim</c>-in öz <see cref="ObjectDisposedException"/>-u
    /// kimi görünən daxili nasazlıq və ya <see cref="NullReferenceException"/>) qəbul edilmir.
    /// </summary>
    [Fact]
    public async Task Dispose_ile_paralel_Create_yalniz_ObjectDisposedException_verir()
    {
        // Yarış dar pəncərədir — bir neçə dövrə lazımdır ki, planlayıcı onu tutsun.
        for (var round = 0; round < 25; round++)
        {
            var factory = NewFactory();
            var unexpected = new ConcurrentBag<Exception>();
            var built = new ConcurrentBag<IDriveScope>();
            var start = new ManualResetEventSlim(false);

            var builders = Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            {
                start.Wait();
                var tenantId = Guid.NewGuid();
                try
                {
                    built.Add(factory.Create(TenantScope.Create(tenantId), tenantId));
                }
                catch (ObjectDisposedException)
                {
                    // GÖZLƏNİLƏN: fabrik bağlanıb, çağıran bunu AÇIQ görür.
                }
                catch (Exception ex)
                {
                    unexpected.Add(ex);
                }
            })).ToArray();

            var disposer = Task.Run(() =>
            {
                start.Wait();
                factory.Dispose();
            });

            start.Set();
            await Task.WhenAll(builders.Append(disposer));

            Assert.True(unexpected.IsEmpty,
                "Bağlanma yarışında gözlənilməyən istisna: " +
                string.Join(" | ", unexpected.Select(e => e.GetType().Name + ": " + e.Message)));

            // İkinci dəfə Dispose idempotent olmalıdır (DI konteyneri onu təkrar çağıra bilər).
            factory.Dispose();
        }
    }

    /// <summary>
    /// Dispose BİTDİKDƏN sonra heç bir yeni qraf qurula bilməz. Köhnə kodda quraşdırma sapı
    /// bayrağı görməyib qraf yarada bilirdi; həmin qrafın SQLite bağlantısını artıq heç kim
    /// bağlamırdı, çünki drain dövrəsi bitmişdi.
    /// </summary>
    [Fact]
    public void Dispose_dan_SONRA_Create_hemise_fail_closed()
    {
        var factory = NewFactory();
        var tenantId = Guid.NewGuid();
        var before = factory.Create(TenantScope.Create(tenantId), tenantId);
        Assert.NotNull(before);

        factory.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () => factory.Create(TenantScope.Create(tenantId), tenantId));
        Assert.Throws<ObjectDisposedException>(
            () => factory.Create(TenantScope.Create(Guid.NewGuid()), Guid.NewGuid()));
    }

    private DriveScopeFactory NewFactory() =>
        new(
            new StubConnectionRepository(),
            new StubOAuthProvider(),
            new StubLinkWriter(),
            new LogDriveQuotaNotifier(NullLogger<LogDriveQuotaNotifier>.Instance),
            new StubAmbient(),
            new StubConfig(),
            new ImageFileCache(NullLogger<ImageFileCache>.Instance, Path.Combine(_workDir, "cache")),
            new KompasOS.Infrastructure.Security.SecretCipher(Path.Combine(_workDir, "test.key")),
            NullLoggerFactory.Instance,
            new DriveOptions { DataDirectory = Path.Combine(_workDir, Guid.NewGuid().ToString("N")) });

    private sealed class StubAmbient : IAmbientTenantContext
    {
        public AmbientTenant? Current => null;
        public string UnavailableReasonAz => "test";
    }

    private sealed class StubConfig : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default) => Task.FromResult<KompasConfig?>(null);
    }

    private sealed class StubConnectionRepository : IDriveConnectionRepository
    {
        public Task<System.Collections.Generic.IReadOnlyList<DriveConnection>> ListAllAsync(TenantScope s, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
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
}
