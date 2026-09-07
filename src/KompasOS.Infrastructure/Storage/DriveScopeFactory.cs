using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>Bütün Drive alt-sistemi üçün toplu tənzimləmə — DI-dan bir obyekt kimi ötürülür.</summary>
public sealed record DriveOptions
{
    public DriveApiOptions Api { get; init; } = new();
    public EvidenceImageOptions Image { get; init; } = new();
    public EvidenceQueueOptions Queue { get; init; } = new();
    public DriveQuotaOptions Quota { get; init; } = new();

    /// <summary>Bir yükləmə dövrəsində emal olunan maksimum element.</summary>
    public int BatchSize { get; init; } = 20;

    /// <summary>
    /// Növbə faylının və spool qovluğunun kökü. <c>null</c> → <c>%PROGRAMDATA%\KompasOS</c>.
    /// <para>
    /// Testlər üçün MƏCBURİDİR: əks halda test qaçışı istehsalat data qovluğuna yazar və
    /// maşındakı real növbə ilə qarışardı.
    /// </para>
    /// </summary>
    public string? DataDirectory { get; init; }
}

/// <summary>
/// <see cref="IDriveScopeFactory"/>-nin implementasiyası — per-tenant Drive qrafının
/// KOMPOZİSİYA KÖKÜ.
///
/// <para>
/// <b>Problem:</b> <see cref="DriveProviderFactory"/>, <see cref="EvidenceUploadWorker"/>,
/// <see cref="DriveQuotaMonitor"/> və <see cref="SqliteEvidenceUploadQueue"/> konstruktorda
/// <see cref="TenantScope"/> + <c>tenantId</c> alır — bunlar runtime datasıdır, yəni
/// <c>AddSingleton</c> ilə qurula bilməz. <see cref="MonthlyFineReportPublisher"/> isə KONKRET
/// <see cref="DriveProviderFactory"/> tələb edir (hesabat qovluğu mağaza ağacından ayrıdır və
/// <c>GetActiveInternalsAsync</c> yalnız konkret tipdədir), yəni zəncir tamamilə per-tenant-dır.
/// </para>
///
/// <para>
/// <b>Həll:</b> bu sinif singleton kimi qeydiyyatdan keçir; tenant-siz asılılıqları
/// konstruktorda alır, tenant-dan asılı hissəni <see cref="Create"/> anında qurur və tenant
/// başına KEŞLƏYİR.
/// </para>
///
/// <para>
/// <b>Niyə keş məcburidir (performans deyil, DÜZGÜNLÜK məsələsi):</b> hər çağırışda yeni
/// <see cref="SqliteEvidenceUploadQueue"/> yaratsaydıq, EYNİ SQLite faylı üçün bir neçə
/// «tək-yazıcı» semaforu olardı — yəni tək-yazıcı intizamı proses DAXİLİNDƏ pozulardı və
/// yalnız SQLite-ın öz kilidinə qalardıq. Üstəlik hər yeni <see cref="DriveApiClient"/> öz
/// access token-ini ayrıca yeniləyər və köhnəsi sahibsiz qalardı (<c>HttpClient</c> sızması).
/// </para>
///
/// <para>
/// <b>Konkurrensiya:</b> keş <see cref="ConcurrentDictionary{TKey,TValue}"/>-dədir, quraşdırma
/// isə <see cref="SemaphoreSlim"/> ilə seriallaşdırılır — <c>GetOrAdd</c> fabrik-delegatı
/// paralel iki dəfə işlədə bilər və atılan nüsxə açıq SQLite bağlantısı daşıyardı.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DriveScopeFactory : IDriveScopeFactory, IDisposable
{
    private readonly IDriveConnectionRepository _connections;
    private readonly IDriveOAuthClientProvider _oauth;
    private readonly IUploadOwnerLinkWriter _linkWriter;
    private readonly IDriveQuotaNotifier _notifier;
    private readonly IAmbientTenantContext _ambient;
    private readonly IConfigManager _config;
    private readonly ImageFileCache _imageCache;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<DriveScopeFactory> _log;
    private readonly DriveOptions _options;
    private readonly Security.SecretCipher _cipher;

    /// <summary>
    /// Y-41 — Drive hədlərinin CANLI mənbəyi. <c>null</c> olduqda (test/erkən-boot)
    /// <see cref="DriveOptions.Api"/> defoltları qalır; bu hal <see cref="Create"/>-də loglanır
    /// ki, «Root paneldəki dəyər niyə tətbiq olunmur» sualı cavabsız qalmasın.
    /// </summary>
    private readonly Core.Domain.Policies.ISystemLimits? _limits;

    /// <summary>
    /// BÜTÜN tenant-lər üçün ORTAQ HTTP klienti. Hər <see cref="DriveApiClient"/>-in öz klientini
    /// yaratması socket tükənməsinə (SNAT port exhaustion) aparan klassik .NET qüsurudur; token
    /// isə onsuz da sorğu başına <c>Authorization</c> başlığındadır, yəni klient paylaşıla bilər.
    /// </summary>
    private readonly HttpClient _sharedTransport;

    private readonly ConcurrentDictionary<Guid, DriveScope> _scopes = new();
    private readonly SemaphoreSlim _buildGate = new(1, 1);

    /// <summary>
    /// Y-19 FIX — <c>volatile</c>. Əvvəl adi <c>bool</c> idi: <see cref="Create"/> onu qapıdan
    /// KƏNARDA oxuyurdu, <see cref="Dispose"/> isə qapıdan kənarda yazırdı. Yaddaş modeli
    /// baxımından bağlanma sapının yazısı quraşdırma sapına heç vaxt görünməyə bilərdi —
    /// nəticədə <c>Dispose()</c>-dan SONRA <c>_scopes</c>-ə yeni qraf yazılırdı və həmin qrafın
    /// SQLite bağlantısı ilə <c>HttpClient</c>-i heç kim bağlamırdı (klassik «sızma + sonradan
    /// ObjectDisposedException» naxışı).
    /// </summary>
    private volatile bool _disposed;

    public DriveScopeFactory(
        IDriveConnectionRepository connections,
        IDriveOAuthClientProvider oauth,
        IUploadOwnerLinkWriter linkWriter,
        IDriveQuotaNotifier notifier,
        IAmbientTenantContext ambient,
        IConfigManager config,
        ImageFileCache imageCache,
        Security.SecretCipher cipher,
        ILoggerFactory loggerFactory,
        DriveOptions? options = null,
        Core.Domain.Policies.ISystemLimits? limits = null)
    {
        _connections = connections;
        _oauth = oauth;
        _linkWriter = linkWriter;
        _notifier = notifier;
        _ambient = ambient;
        _config = config;
        _imageCache = imageCache;
        _cipher = cipher;
        _loggerFactory = loggerFactory;
        _log = loggerFactory.CreateLogger<DriveScopeFactory>();
        _options = options ?? new DriveOptions();
        _limits = limits;
        _sharedTransport = new HttpClient
        {
            // Y-37/Y-41: PAYLAŞILAN klientdə SABİT taymaut qoymaq olmaz — o, `system_limits`-dən
            // gələn per-tenant dəyəri üstələyər və Root paneldəki tənzimləməni yenidən ölü
            // edərdi. Faktiki taymaut sorğu başına `DriveApiClient.WithTimeout` ilə tətbiq olunur;
            // burada yalnız «heç vaxt bitməyən sorğu» olmaması üçün mütləq tavan saxlanılır.
            Timeout = TimeSpan.FromSeconds(SystemLimitsDriveApiOptions.MaxRequestTimeoutSeconds),
        };
    }

    public IDriveScope Create(TenantScope scope, Guid tenantId)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Drive qrafı tenant-siz qurula bilməz.", nameof(tenantId));
        if (scope.IsRoot)
            // Root scope ilə yükləmə faylı SƏHV hesaba yazardı — açıq xəta sükutlu səhvdən üstündür.
            throw new ArgumentException(
                "Root (cross-tenant) scope ilə Drive qrafı qurula bilməz — sübut həmişə bir tenant-in hesabına gedir.",
                nameof(scope));
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_scopes.TryGetValue(tenantId, out var cached)) return cached;

        _buildGate.Wait();
        try
        {
            // Y-19 FIX: qapı ALTINDA təkrar yoxlama. Qapıda gözlədiyimiz müddətdə `Dispose()`
            // işləyib bitmiş ola bilər — yuxarıdakı yoxlama artıq köhnəlib. Bu sətir olmadan
            // aşağıdakı `_scopes[tenantId] = built` dispose-dan SONRA yazardı: sahibsiz SQLite
            // bağlantısı və `HttpClient` (artıq dispose olunmuş `_sharedTransport`) qalardı.
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_scopes.TryGetValue(tenantId, out cached)) return cached;

            // Növbə faylı BÜTÜN tenant-lər üçün ORTAQDIR (sətirlər `tenant_id` ilə süzülür) —
            // Python versiyasındakı ilə eyni: fayl DATA QOVLUĞUNA bağlıdır, tenant-a yox.
            var dataDir = _options.DataDirectory ?? System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KompasOS");

            var queue = new SqliteEvidenceUploadQueue(
                tenantId,
                _loggerFactory.CreateLogger<SqliteEvidenceUploadQueue>(),
                _cipher,
                dbPath: System.IO.Path.Combine(dataDir, "evidence_uploads.db"),
                spoolDirectory: System.IO.Path.Combine(dataDir, "evidence_spool"),
                options: _options.Queue,
                // #54 — hədd növbənin GİRİŞİNDƏ də canlı olmalıdır: fayl növbəyə düşəndən
                // sonra rədd edilsəydi, o, hər 10 dəqiqədən bir eyni cavabla təkrar cəhd
                // olunardı və heç vaxt təmizlənməzdi.
                maxUploadBytesResolver: _limits is null ? null : ct =>
                    new ValueTask<int>(SystemLimitsUploadLimit.LoadAsync(
                        _limits, scope,
                        _loggerFactory.CreateLogger<SqliteEvidenceUploadQueue>(), ct)));

            var providers = new DriveProviderFactory(
                _connections,
                _oauth,
                _imageCache,
                scope,
                tenantId,
                _loggerFactory,
                // Qovluq keşi POSTGRES-dədir, yaddaşda yox: eyni tenant-ın bir neçə mağaza PC-si
                // var və hər biri Drive-da eyni qovluğu axtarardı.
                folderCacheFactory: _ => new PostgresDriveFolderCache(_config, scope, tenantId),
                apiOptions: _options.Api,
                imageOptions: _options.Image,
                sharedTransport: _sharedTransport,
                // Hədlər DB-dən ASYNC oxunur; `Create` sinxrondur, ona görə burada yalnız
                // delegat ötürülür və oxu ilk provider qurulanda baş verir (sync-over-async YOX).
                apiOptionsResolver: _limits is null ? null : ct =>
                    new ValueTask<DriveApiOptions>(SystemLimitsDriveApiOptions.LoadAsync(
                        _limits, scope, _loggerFactory.CreateLogger<DriveApiClient>(), ct)),
                maxUploadBytesResolver: _limits is null ? null : ct =>
                    new ValueTask<int>(SystemLimitsUploadLimit.LoadAsync(
                        _limits, scope,
                        _loggerFactory.CreateLogger<GoogleDriveStorageProvider>(), ct)));

            var worker = new EvidenceUploadWorker(
                queue, providers, scope, tenantId,
                _loggerFactory.CreateLogger<EvidenceUploadWorker>(),
                _linkWriter,
                _options.BatchSize);

            var monitor = new DriveQuotaMonitor(
                _connections, providers, _notifier, scope, tenantId,
                _loggerFactory.CreateLogger<DriveQuotaMonitor>(),
                _options.Quota);

            var publisher = new MonthlyFineReportPublisher(
                providers, _connections, _loggerFactory.CreateLogger<MonthlyFineReportPublisher>());

            var built = new DriveScope(scope, tenantId, queue, providers, publisher, worker, monitor);
            _scopes[tenantId] = built;
            _log.LogInformation("DRIVE_SCOPE_CREATED tenant={Tenant} limits_source={Source}",
                tenantId, _limits is null ? "defaults" : "system_limits");
            if (_limits is null)
                // Səssiz uğursuzluq deyil: administrator Root paneldə DRIVE_* dəyərlərini
                // dəyişəndə heç nə baş vermədiyini jurnalda görməlidir.
                _log.LogWarning(
                    "DRIVE_LIMITS_NOT_WIRED tenant={Tenant} — ISystemLimits ötürülməyib, " +
                    "DRIVE_REQUEST_TIMEOUT_SECONDS/DRIVE_MAX_RETRIES/MAX_UPLOAD_SIZE_BYTES tətbiq olunmur.",
                    tenantId);
            return built;
        }
        finally
        {
            _buildGate.Release();
        }
    }

    public IDriveScope? CreateForCurrentTenant()
    {
        var current = _ambient.Current;
        // `null` istisna DEYİL — login olunmamış və ya Root sessiya normal haldır. Səbəbi
        // ÇAĞIRAN loglayır (`IAmbientTenantContext.UnavailableReasonAz`), çünki fabrik hər
        // dövrədə eyni sətri təkrarlasaydı jurnal oxunmaz olardı.
        return current is null ? null : Create(current.Scope, current.TenantId);
    }

    /// <summary>
    /// Y-19 FIX — bağlanma <see cref="Create"/> ilə EYNİ qapıdan keçir.
    /// <para>
    /// Əvvəl bayraq qoyulur, <c>_scopes</c> boşaldılır, sonra <c>_sharedTransport</c> və
    /// <c>_buildGate</c> dispose olunurdu — heç biri quraşdırma sapı ilə sinxronlaşdırılmadan.
    /// Nəticə iki yönlü yarış idi: (a) quraşdırma sapı artıq dispose olunmuş
    /// <c>_sharedTransport</c>-u yeni qrafa verirdi, (b) drain-dən SONRA <c>_scopes</c>-ə
    /// yazılan qraf heç vaxt bağlanmırdı.
    /// </para>
    /// <para>
    /// <b>Niyə <c>_buildGate</c> dispose OLUNMUR:</b> <see cref="SemaphoreSlim.AvailableWaitHandle"/>
    /// heç vaxt oxunmadığı üçün semafor əməliyyat sistemi resursu tutmur — dispose etmək heç nə
    /// azad etmir, ancaq qapıda gözləyən paralel <see cref="Create"/> çağırışına
    /// <see cref="ObjectDisposedException"/> atdırır (yəni Y-19-un elə özünü təkrarlayır).
    /// </para>
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;

        _buildGate.Wait();
        try
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var key in _scopes.Keys)
                if (_scopes.TryRemove(key, out var scope)) scope.DisposeOwned();

            // Qapı altında bağlanır: bu andan sonra heç bir `Create` bu klienti yeni qrafa
            // verə bilməz, çünki qapıya girən ilk iş `_disposed` yoxlamasıdır.
            _sharedTransport.Dispose();
        }
        finally
        {
            _buildGate.Release();
        }
    }

    /// <summary>
    /// Qurulmuş qraf. <see cref="IDisposable"/>-i QƏSDƏN AÇIQ ETMİR — obyekt fabrikə məxsusdur
    /// və tenant başına paylaşılır; çağıran onu <c>using</c>-ə salsaydı, başqa istifadəçilərin
    /// altından SQLite bağlantısını bağlayardı.
    /// </summary>
    private sealed class DriveScope : IDriveScope
    {
        private readonly SqliteEvidenceUploadQueue _queue;
        private readonly DriveProviderFactory _providers;
        private readonly EvidenceUploadWorker _worker;
        private readonly DriveQuotaMonitor _monitor;

        public DriveScope(
            TenantScope scope, Guid tenantId,
            SqliteEvidenceUploadQueue queue, DriveProviderFactory providers,
            IMonthlyFineReportPublisher reports, EvidenceUploadWorker worker, DriveQuotaMonitor monitor)
        {
            Scope = scope;
            TenantId = tenantId;
            _queue = queue;
            _providers = providers;
            Reports = reports;
            _worker = worker;
            _monitor = monitor;
        }

        public TenantScope Scope { get; }
        public Guid TenantId { get; }
        public IEvidenceUploadQueue Queue => _queue;
        public IDriveProviderFactory Providers => _providers;
        public IMonthlyFineReportPublisher Reports { get; }

        public Task<UploadRunReport> RunUploadCycleAsync(DateTimeOffset nowUtc, CancellationToken ct = default) =>
            _worker.RunOnceAsync(nowUtc, ct);

        public Task<QuotaCheckResult> CheckQuotaAsync(DateTimeOffset nowUtc, CancellationToken ct = default) =>
            _monitor.CheckAsync(nowUtc, ct);

        internal void DisposeOwned()
        {
            _providers.Dispose();
            _queue.Dispose();
        }
    }
}
