using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Python `storage/connections.py::DriveProviderFactory` portu — bağlantı → hazır provider.
///
/// <para>
/// Provider-lər bağlantı ID-sinə görə keşlənir: hər cərimə üçün yeni HTTP klienti və token
/// yeniləməsi lazımsız yükdür. <b>OXUMA üçün ARXİVLƏNMİŞ bağlantının provider-i də yaradıla
/// bilir</b> — köhnə şəkillər açılmalıdır. YAZMA isə yalnız <see cref="GetActiveAsync"/>
/// üzərindən gedir.
/// </para>
///
/// <para>
/// <b>Konkurrensiya:</b> keş <see cref="ConcurrentDictionary{TKey,TValue}"/>-dədir, lakin
/// QURAŞDIRMA <see cref="SemaphoreSlim"/> ilə seriallaşdırılır — əks halda eyni bağlantı üçün
/// paralel iki çağırış iki HTTP klienti və iki token yeniləməsi yaradardı (birincisi dərhal
/// sahibsiz qalır, yəni sızan <c>HttpClient</c>).
/// </para>
/// </summary>
public sealed class DriveProviderFactory : IDriveProviderFactory, IDisposable
{
    private readonly IDriveConnectionRepository _repository;
    private readonly IDriveOAuthClientProvider _oauthProvider;
    private readonly ImageFileCache _cache;
    private readonly Func<Guid, IDriveFolderCache> _folderCacheFactory;
    private readonly StoreNameResolver _storeNames;
    private readonly TenantScope _scope;
    private readonly Guid _tenantId;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<DriveProviderFactory> _log;
    private readonly DriveApiOptions _apiOptions;
    private readonly Func<CancellationToken, ValueTask<DriveApiOptions>>? _apiOptionsResolver;

    /// <summary>
    /// #54 — <c>MAX_UPLOAD_SIZE_BYTES</c>-in CANLI mənbəyi. <c>null</c> olduqda konstruktorda
    /// verilmiş <see cref="EvidenceImageOptions.MaxUploadBytes"/> qalır (test/erkən-boot yolu).
    /// </summary>
    private readonly Func<CancellationToken, ValueTask<int>>? _maxUploadBytesResolver;
    private EvidenceImageOptions? _resolvedImageOptions;
    private DriveApiOptions? _resolvedApiOptions;
    private readonly EvidenceImageOptions _imageOptions;
    private readonly HttpClient? _sharedTransport;

    private readonly ConcurrentDictionary<Guid, CachedProvider> _providers = new();
    private readonly SemaphoreSlim _buildGate = new(1, 1);

    private sealed record CachedProvider(GoogleDriveStorageProvider Provider, DriveApiClient Api, DriveFolderResolver Folders);

    public DriveProviderFactory(
        IDriveConnectionRepository repository,
        IDriveOAuthClientProvider oauthProvider,
        ImageFileCache cache,
        TenantScope scope,
        Guid tenantId,
        ILoggerFactory loggerFactory,
        Func<Guid, IDriveFolderCache>? folderCacheFactory = null,
        StoreNameResolver? storeNames = null,
        DriveApiOptions? apiOptions = null,
        EvidenceImageOptions? imageOptions = null,
        HttpClient? sharedTransport = null,
        Func<CancellationToken, ValueTask<DriveApiOptions>>? apiOptionsResolver = null,
        Func<CancellationToken, ValueTask<int>>? maxUploadBytesResolver = null)
    {
        _maxUploadBytesResolver = maxUploadBytesResolver;
        _repository = repository;
        _oauthProvider = oauthProvider;
        _cache = cache;
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _tenantId = tenantId;
        _loggerFactory = loggerFactory;
        _log = loggerFactory.CreateLogger<DriveProviderFactory>();
        _folderCacheFactory = folderCacheFactory ?? (_ => new InMemoryDriveFolderCache());
        _storeNames = storeNames ?? new StoreNameResolver();
        _apiOptions = apiOptions ?? new DriveApiOptions();
        _imageOptions = imageOptions ?? new EvidenceImageOptions();
        _sharedTransport = sharedTransport;
        _apiOptionsResolver = apiOptionsResolver;
    }

    /// <summary>
    /// Y-41 — <c>system_limits</c>-dən gələn hədlər. Resolver YOXDURSA konstruktorda verilmiş
    /// dəyərlər qalır (test/erkən-boot yolu).
    ///
    /// <para>
    /// <b>Niyə burada, konstruktorda yox:</b> hədlər DB-dən gəlir, yəni oxu ASYNC-dır;
    /// <see cref="DriveScopeFactory.Create"/> isə sinxrondur. Konstruktorda <c>.Result</c>
    /// gözləmək köhnə Python versiyasını donduran naxışın eynisidir. Ona görə oxu ilk
    /// ASYNC nöqtədə — burada, onsuz da <see cref="_buildGate"/> altında — bir dəfə edilir.
    /// </para>
    ///
    /// <para>
    /// <b>Bir dəfə oxunur:</b> hədlərin dəyişməsi provider-lərin yenidən qurulmasını tələb edir
    /// (<see cref="Invalidate"/>) — hər sorğuda DB-yə getmək hər sübut şəkli üçün əlavə
    /// round-trip olardı.
    /// </para>
    /// </summary>
    private async ValueTask<DriveApiOptions> ResolveApiOptionsAsync(CancellationToken ct)
    {
        if (_resolvedApiOptions is not null) return _resolvedApiOptions;
        if (_apiOptionsResolver is null) return _resolvedApiOptions = _apiOptions;

        var loaded = await _apiOptionsResolver(ct).ConfigureAwait(false);
        _resolvedApiOptions = loaded ?? _apiOptions;
        _log.LogInformation(
            "DRIVE_API_OPTIONS_LOADED timeout_seconds={Timeout} max_retries={Retries} token_margin_seconds={Margin}",
            _resolvedApiOptions.RequestTimeoutSeconds, _resolvedApiOptions.MaxRetries,
            _resolvedApiOptions.TokenRefreshMarginSeconds);
        return _resolvedApiOptions;
    }

    /// <summary>
    /// Yükləmə həddini <c>system_limits</c>-dən qurulmuş şəkil hədlərindən verir (#54).
    ///
    /// <para>
    /// <b>Niyə public:</b> <see cref="MonthlyFineReportPublisher"/> validasiyanı ÖZÜ çağırır
    /// (hesabat qovluğu mağaza ağacından ayrıdır) və eyni həddi tətbiq etməlidir — əks halda
    /// «hesabat üçün yumşaq qayda» yaranardı.
    /// </para>
    /// </summary>
    public async ValueTask<int> ResolveMaxUploadBytesAsync(CancellationToken ct = default) =>
        (await ResolveImageOptionsAsync(ct).ConfigureAwait(false)).MaxUploadBytes;

    /// <summary>Şəkil hədləri — API hədləri ilə EYNİ naxış: bir dəfə oxunur və keşlənir.</summary>
    private async ValueTask<EvidenceImageOptions> ResolveImageOptionsAsync(CancellationToken ct)
    {
        if (_resolvedImageOptions is not null) return _resolvedImageOptions;
        if (_maxUploadBytesResolver is null) return _resolvedImageOptions = _imageOptions;

        var bytes = await _maxUploadBytesResolver(ct).ConfigureAwait(false);
        _resolvedImageOptions = _imageOptions with { MaxUploadBytes = bytes };
        _log.LogInformation("DRIVE_IMAGE_OPTIONS_LOADED max_upload_bytes={Bytes}", bytes);
        return _resolvedImageOptions;
    }

    public async Task<IEvidenceStorageProvider> ForConnectionAsync(Guid connectionId, CancellationToken ct = default)
    {
        if (_providers.TryGetValue(connectionId, out var cached)) return cached.Provider;

        await _buildGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_providers.TryGetValue(connectionId, out cached)) return cached.Provider;

            var connection = await _repository.GetAsync(_scope, _tenantId, connectionId, ct).ConfigureAwait(false)
                ?? throw new StorageException(
                    "Drive bağlantısı tapılmadı",
                    context: new Dictionary<string, string> { ["connection_id"] = connectionId.ToString() });

            var oauth = await _oauthProvider.GetAsync(ct).ConfigureAwait(false)
                ?? throw new StorageException(
                    "Google OAuth klient məlumatları konfiqurasiya olunmayıb",
                    "Google Cloud tərəfi qurulmayıb — administrator OAuth client ID/secret təyin etməlidir.");

            var refreshToken = await _repository
                .GetRefreshTokenAsync(_scope, _tenantId, connectionId, ct)
                .ConfigureAwait(false);

            var apiOptions = await ResolveApiOptionsAsync(ct).ConfigureAwait(false);
            var api = new DriveApiClient(
                oauth, refreshToken, _loggerFactory.CreateLogger<DriveApiClient>(), apiOptions, _sharedTransport);

            var folders = new DriveFolderResolver(
                api,
                _folderCacheFactory(connectionId),
                connectionId,
                _loggerFactory.CreateLogger<DriveFolderResolver>(),
                connection.RootFolderId);

            var provider = new GoogleDriveStorageProvider(
                api, folders, _cache, connectionId,
                _loggerFactory.CreateLogger<GoogleDriveStorageProvider>(),
                _storeNames, await ResolveImageOptionsAsync(ct).ConfigureAwait(false));

            _providers[connectionId] = new CachedProvider(provider, api, folders);
            return provider;
        }
        finally
        {
            _buildGate.Release();
        }
    }

    public async Task<IEvidenceStorageProvider> GetActiveAsync(CancellationToken ct = default)
    {
        var active = await _repository.RequireActiveAsync(_scope, _tenantId, ct).ConfigureAwait(false);
        return await ForConnectionAsync(active.Id, ct).ConfigureAwait(false);
    }

    /// <summary>Aylıq hesabat üçün aktiv bağlantının qovluq həlledicisi — hesabat qovluğu
    /// mağaza qovluqlarından AYRI ağacdadır.</summary>
    internal async Task<(DriveApiClient Api, DriveFolderResolver Folders, Guid ConnectionId)> GetActiveInternalsAsync(
        CancellationToken ct = default)
    {
        var active = await _repository.RequireActiveAsync(_scope, _tenantId, ct).ConfigureAwait(false);
        await ForConnectionAsync(active.Id, ct).ConfigureAwait(false);
        var cached = _providers[active.Id];
        return (cached.Api, cached.Folders, active.Id);
    }

    public void Invalidate(Guid connectionId)
    {
        if (!_providers.TryRemove(connectionId, out var cached)) return;
        // HTTP klienti ilə birlikdə keşlənmiş access token da atılır — ləğv edilmiş razılıqdan
        // sonra köhnə tokenlə növbəti sorğu göndərmək mənasız gecikmə olardı.
        cached.Api.Dispose();
        _log.LogInformation("DRIVE_PROVIDER_INVALIDATED connection_id={ConnectionId}", connectionId);
    }

    public void Dispose()
    {
        foreach (var key in _providers.Keys)
            if (_providers.TryRemove(key, out var cached)) cached.Api.Dispose();
        _buildGate.Dispose();
    }
}
