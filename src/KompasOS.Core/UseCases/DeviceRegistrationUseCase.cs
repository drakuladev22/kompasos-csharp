using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 6 FAZA 4 — cihaz qeydiyyatı.
/// UUID-əsaslı (IP-əsaslı DEYİL). Yeni cihaz PENDING_APPROVAL statusunda yaradılır;
/// Admin təsdiq etməmiş cihaz konfiqurasiya endirə bilmir.
/// </summary>
public sealed class DeviceRegistrationUseCase
{
    private readonly IDeviceStore _devices;
    private readonly IRootControlService _root;
    private readonly IAuditLog _audit;

    public DeviceRegistrationUseCase(IDeviceStore devices, IRootControlService root, IAuditLog audit)
    {
        _devices = devices;
        _root = root;
        _audit = audit;
    }

    public async Task<DeviceRegistrationResult> RegisterAsync(string deviceUuid, string deviceName, CancellationToken ct = default)
    {
        var maxRaw = await _root.GetAsync("max_devices_per_tenant", ct).ConfigureAwait(false);
        var max = int.TryParse(maxRaw, out var m) ? m : 10;
        var current = await _devices.CountActiveAsync(ct).ConfigureAwait(false);
        if (current >= max)
        {
            await _audit.WriteAsync("device.limit_reached", null, TenantScope.Root, ct).ConfigureAwait(false);
            return new DeviceRegistrationResult(DeviceRegistrationOutcome.LicenseCapExceeded, null);
        }

        var id = await _devices.CreatePendingAsync(deviceUuid, deviceName, ct).ConfigureAwait(false);
        await _audit.WriteAsync("device.registered_pending", null, TenantScope.Root, ct).ConfigureAwait(false);
        return new DeviceRegistrationResult(DeviceRegistrationOutcome.PendingApproval, id);
    }

    public async Task<bool> ApproveAsync(Guid deviceId, Guid adminId, Guid storeId, CancellationToken ct = default)
    {
        var ok = await _devices.ApproveAsync(deviceId, storeId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "device.approved" : "device.approve_failed", adminId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }
}

public enum DeviceRegistrationOutcome
{
    PendingApproval = 0,
    LicenseCapExceeded = 1,
    AlreadyRegistered = 2
}

public sealed record DeviceRegistrationResult(DeviceRegistrationOutcome Outcome, Guid? DeviceId);

public interface IDeviceStore
{
    Task<int> CountActiveAsync(CancellationToken cancellationToken = default);
    Task<Guid> CreatePendingAsync(string deviceUuid, string deviceName, CancellationToken cancellationToken = default);
    Task<bool> ApproveAsync(Guid deviceId, Guid storeId, CancellationToken cancellationToken = default);
}
