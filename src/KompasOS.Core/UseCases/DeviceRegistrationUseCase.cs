using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

// Batch D — Wave 12 D6: cihaz təsdiqi mağaza sərhədini pozmamalıdır (Store Manager
// öz mağazasından kənar kioskun təsdiqinə vaxt/koordinat açmasın). Register-in özündə
// storeId hələ olmadığından scope check Approve-a düşür — orada admin mağazanı bağlayır.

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
        var maxRaw = await _root.GetAsync(TenantScope.Root, "max_devices_per_tenant", ct).ConfigureAwait(false);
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

    /// <summary>Pending cihazı təsdiqlədib müəyyən mağazaya bağlayır.
    /// <para>
    /// <b>Batch D — Wave 12 D6 StoreScope integration:</b> admin scope-u və hədəf
    /// <paramref name="storeId"/> yoxlanır. Store Manager öz mağazasından kənar kioskun
    /// təsdiqinə keçə bilməz (fail-closed). HR_Admin/CEO AllStores keçir.
    /// </para></summary>
    public async Task<bool> ApproveAsync(
        StoreScope actorStoreScope,
        Guid deviceId, Guid adminId, Guid storeId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(storeId, "device.approve");
        return await ApproveInternalAsync(actorStoreScope.Tenant, deviceId, adminId, storeId, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D6: StoreScope overload istifadə et — cihaz təsdiqi mağaza sərhədi assertion tələb olunur.")]
    public Task<bool> ApproveAsync(Guid deviceId, Guid adminId, Guid storeId, CancellationToken ct = default) =>
        ApproveInternalAsync(TenantScope.Root, deviceId, adminId, storeId, ct);

    // Wave 7 audit tenant izolyasiyası: StoreScope overload-u üzərindən real tenant əlçatandır
    // (auditScope = actorStoreScope.Tenant). Köhnə [Obsolete] qəbul tenant daşımadığı üçün Root qalır.
    private async Task<bool> ApproveInternalAsync(TenantScope auditScope, Guid deviceId, Guid adminId, Guid storeId, CancellationToken ct)
    {
        var ok = await _devices.ApproveAsync(deviceId, storeId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "device.approved" : "device.approve_failed", adminId, auditScope, ct).ConfigureAwait(false);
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
