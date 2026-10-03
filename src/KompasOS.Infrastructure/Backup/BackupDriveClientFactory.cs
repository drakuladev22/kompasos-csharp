using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Backup;

/// <summary>Bir şirkətin Drive bağlantısı üçün qısaömürlü klient — bax <see cref="BackupDriveClientFactory"/>.</summary>
public interface IBackupDriveClientFactory
{
    Task<(BackupDriveAvailability Availability, string? AccountEmail)> ProbeAsync(TenantScope scope, CancellationToken ct);

    /// <returns>Aktiv bağlantı yoxdursa və ya OAuth qurulmayıbsa <c>null</c>.</returns>
    Task<BackupDriveClientLease?> ForActiveAsync(TenantScope scope, CancellationToken ct);

    /// <returns>Bağlantı tapılmırsa, ləğv olunubsa və ya OAuth yoxdursa <c>null</c>.</returns>
    Task<BackupDriveClientLease?> ForConnectionAsync(TenantScope scope, Guid connectionId, CancellationToken ct);
}

/// <summary>Klient + onun bağlantısı; işdən sonra atılır (HTTP klienti ilə birlikdə).</summary>
public sealed class BackupDriveClientLease : IDisposable
{
    private readonly IDisposable? _owner;

    public BackupDriveClientLease(IDriveApi api, Guid connectionId, string? rootFolderId, IDisposable? owner = null)
    {
        Api = api ?? throw new ArgumentNullException(nameof(api));
        ConnectionId = connectionId;
        RootFolderId = rootFolderId;
        _owner = owner;
    }

    public IDriveApi Api { get; }
    public Guid ConnectionId { get; }
    public string? RootFolderId { get; }

    public void Dispose() => _owner?.Dispose();
}

/// <summary>
/// Ehtiyat nüsxə üçün Drive klienti.
/// <para>
/// <b>Niyə mövcud <c>DriveProviderFactory</c> deyil:</b> o, QURAŞDIRMANIN tək şirkətinə bağlıdır
/// (config-dəki tenant), gecə işçisi isə bazadakı BÜTÜN şirkətləri gəzir. Burada hər çağırış
/// verilən şirkətin bağlantısından klient qurur; sübut-şəkli keşi və qovluq həlledicisi lazım deyil.
/// </para>
/// <para>
/// <b>Arxivlənmiş bağlantı da qurulur</b> (<see cref="ForConnectionAsync"/>): hesab dəyişəndə köhnə
/// nüsxələr köhnə hesabdan silinməlidir; razılıq geri alınmayıbsa onun tokeni hələ işləyir.
/// </para>
/// </summary>
public sealed class BackupDriveClientFactory : IBackupDriveClientFactory
{
    private readonly IDriveConnectionRepository _connections;
    private readonly IDriveOAuthClientProvider _oauth;
    private readonly ILoggerFactory _loggers;
    private readonly ISystemLimits? _limits;

    public BackupDriveClientFactory(
        IDriveConnectionRepository connections, IDriveOAuthClientProvider oauth, ILoggerFactory loggers, ISystemLimits? limits = null)
    {
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _oauth = oauth ?? throw new ArgumentNullException(nameof(oauth));
        _loggers = loggers ?? throw new ArgumentNullException(nameof(loggers));
        _limits = limits;
    }

    public async Task<(BackupDriveAvailability Availability, string? AccountEmail)> ProbeAsync(TenantScope scope, CancellationToken ct)
    {
        if (await _oauth.GetAsync(ct).ConfigureAwait(false) is null) return (BackupDriveAvailability.NotConfigured, null);
        var active = await _connections.GetActiveAsync(scope, scope.TenantId, ct).ConfigureAwait(false);
        return active is null ? (BackupDriveAvailability.NoConnection, null) : (BackupDriveAvailability.Ready, active.GoogleAccountEmail);
    }

    public async Task<BackupDriveClientLease?> ForActiveAsync(TenantScope scope, CancellationToken ct)
    {
        var oauth = await _oauth.GetAsync(ct).ConfigureAwait(false);
        if (oauth is null) return null;
        var active = await _connections.GetActiveAsync(scope, scope.TenantId, ct).ConfigureAwait(false);
        return active is null ? null : await BuildAsync(scope, active, oauth, ct).ConfigureAwait(false);
    }

    public async Task<BackupDriveClientLease?> ForConnectionAsync(TenantScope scope, Guid connectionId, CancellationToken ct)
    {
        var oauth = await _oauth.GetAsync(ct).ConfigureAwait(false);
        if (oauth is null) return null;
        var connection = await _connections.GetAsync(scope, scope.TenantId, connectionId, ct).ConfigureAwait(false);
        if (connection is null || connection.Status == DriveConnectionStatus.Revoked) return null;
        return await BuildAsync(scope, connection, oauth, ct).ConfigureAwait(false);
    }

    private async Task<BackupDriveClientLease> BuildAsync(
        TenantScope scope, DriveConnection connection, DriveOAuthClient oauth, CancellationToken ct)
    {
        var token = await _connections.GetRefreshTokenAsync(scope, scope.TenantId, connection.Id, ct).ConfigureAwait(false);
        var logger = _loggers.CreateLogger<DriveApiClient>();
        var options = _limits is null
            ? new DriveApiOptions()
            : await SystemLimitsDriveApiOptions.LoadAsync(_limits, scope, logger, ct).ConfigureAwait(false);
        var api = new DriveApiClient(oauth, token, logger, options);
        return new BackupDriveClientLease(api, connection.Id, connection.RootFolderId, api);
    }
}
