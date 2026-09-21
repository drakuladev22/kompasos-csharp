using System;
using System.Collections.Generic;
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

    /// <summary>
    /// #43 — cihaz idarəetməsinin icazə qapısı. Əvvəl bu UC-də səlahiyyət yoxlaması ÜMUMİYYƏTLƏ
    /// yox idi: onu çağıran ekran da olmadığı üçün nəzərə çarpmırdı. Ekran əlavə edildiyi anda
    /// qapısız UC istənilən authenticated aktora kassa PC-lərini bloklamağa imkan verərdi.
    /// </summary>
    private readonly IPermissionService _permissions;

    public DeviceRegistrationUseCase(
        IDeviceStore devices, IRootControlService root, IAuditLog audit,
        IPermissionService permissions)
    {
        _devices = devices;
        _root = root;
        _audit = audit;
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    /// <summary>
    /// Cihazı <c>PENDING_APPROVAL</c> statusunda reyestrə yazır.
    ///
    /// <para>
    /// <b>İDEMPOTENTDİR:</b> eyni aparat izi ilə sətir varsa yenisi YARADILMIR və
    /// <see cref="DeviceRegistrationOutcome.AlreadyRegistered"/> qaytarılır. Bu metod
    /// proqramın hər açılışında çağırılır (<c>DeviceSelfRegistrationWorker</c>), yəni
    /// təkrar yazı reyestri eyni maşının nüsxələri ilə doldurardı.
    /// </para>
    /// <para>
    /// Yoxlama lisenziya həddindən ƏVVƏLdir: artıq qeydiyyatlı maşın yenidən açılanda
    /// «lisenziya həddi doldu» cavabı almamalıdır — o, yeni cihaz DEYİL.
    /// </para>
    /// </summary>
    public async Task<DeviceRegistrationResult> RegisterAsync(string deviceUuid, string deviceName, CancellationToken ct = default)
    {
        var existing = await _devices.FindIdByFingerprintAsync(deviceUuid, ct).ConfigureAwait(false);
        if (existing is Guid known)
            return new DeviceRegistrationResult(DeviceRegistrationOutcome.AlreadyRegistered, known);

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

    /// <summary>
    /// Kirayəçinin cihaz reyestri (#43).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> qeydiyyat axını VARDI (<see cref="RegisterAsync"/>), təsdiq metodu
    /// VARDI, lakin heç bir ekran onları çağırmırdı və siyahını oxumaq üçün port ümumiyyətlə
    /// metod daşımırdı. Nəticədə yeni kassa PC-si <c>PENDING_APPROVAL</c>-da ilişib qalırdı və
    /// onu təsdiqləməyin YEGANƏ yolu bazaya əl ilə SQL yazmaq idi.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<DeviceListRow>> ListAsync(
        TenantScope scope, Guid actorId, CancellationToken ct = default)
    {
        await RequireDeviceAdminAsync(scope, actorId, ct).ConfigureAwait(false);
        return await _devices.ListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Cihazı bloklayır. Səbəb boş ola bilməz — audit sətri onsuz izahsız qalardı.</summary>
    public async Task<bool> BlockAsync(
        TenantScope scope, Guid actorId, Guid deviceId, string reason, CancellationToken ct = default)
    {
        await RequireDeviceAdminAsync(scope, actorId, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < MinBlockReasonLength)
            throw new ArgumentException(
                $"Blok səbəbi ən azı {MinBlockReasonLength} simvol olmalıdır — " +
                "cihazın niyə dayandırıldığı sonradan araşdırılır.", nameof(reason));

        var ok = await _devices.BlockAsync(deviceId, reason.Trim(), ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            ok ? $"device.blocked:{deviceId}" : $"device.block_failed:{deviceId}",
            actorId, scope, ct).ConfigureAwait(false);
        return ok;
    }

    /// <summary>Blokdan çıxarır.</summary>
    public async Task<bool> ReactivateAsync(
        TenantScope scope, Guid actorId, Guid deviceId, CancellationToken ct = default)
    {
        await RequireDeviceAdminAsync(scope, actorId, ct).ConfigureAwait(false);
        var ok = await _devices.ReactivateAsync(deviceId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            ok ? $"device.reactivated:{deviceId}" : $"device.reactivate_failed:{deviceId}",
            actorId, scope, ct).ConfigureAwait(false);
        return ok;
    }

    /// <summary>DEVICE-1 — dəyişmiş aparat izini qəbul edir.</summary>
    public async Task<bool> AcceptFingerprintAsync(
        TenantScope scope, Guid actorId, Guid deviceId, CancellationToken ct = default)
    {
        await RequireDeviceAdminAsync(scope, actorId, ct).ConfigureAwait(false);
        var ok = await _devices.AcceptFingerprintAsync(deviceId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            ok ? $"device.fingerprint_accepted:{deviceId}" : $"device.fingerprint_accept_failed:{deviceId}",
            actorId, scope, ct).ConfigureAwait(false);
        return ok;
    }

    /// <summary>
    /// Blok səbəbinin minimum uzunluğu — <b>Root parametri DEYİL</b>: human-erqonomikasıdır.
    /// Root onu 0-a endirsəydi, boş səbəblə bloklanan cihazın niyəsi əbədi itərdi.
    /// </summary>
    public const int MinBlockReasonLength = 10;

    /// <summary>
    /// «Görmək = səlahiyyət»: siyahı da, əməliyyat da EYNİ bayraq arxasındadır. Yalnız
    /// yazma yolunu qorusaydıq, icazəsiz aktor kassa PC-lərinin adlarını və filial
    /// bağlantısını oxuya bilərdi.
    /// </summary>
    private async Task RequireDeviceAdminAsync(TenantScope scope, Guid actorId, CancellationToken ct)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (!await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManageDevices, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException(
                "Cihaz idarəetməsi üçün `can_manage_devices` icazəsi tələb olunur.");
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

/// <summary>
/// Cihaz idarəetmə ekranının bir sətri (#43).
///
/// <para>
/// <b>Niyə aqreqat deyil, oxu-modelidir:</b> siyahı YALNIZ göstərmək üçündür və
/// <see cref="KompasOS.Core.Domain.Devices.RegisteredDevice"/> konstruktoru aktiv cihazın
/// filialsız ola bilməyəcəyini tələb edir. Bazada isə tarixi səbəblərdən belə sətir tapıla
/// bilər — aqreqat qursaydıq, siyahı BÜTÜNLÜKLƏ istisna ilə açılmazdı və admin heç bir
/// cihazı görə bilməzdi.
/// </para>
/// </summary>
public sealed record DeviceListRow(
    Guid Id,
    string ShortCode,
    string MachineName,
    string DeviceName,
    string DeviceType,
    string Status,
    Guid? StoreId,
    DateTimeOffset RegisteredAt,
    DateTimeOffset? LastSeenAt,
    string BlockReason,
    bool HasPendingFingerprint);

public interface IDeviceStore
{
    Task<int> CountActiveAsync(CancellationToken cancellationToken = default);
    Task<Guid> CreatePendingAsync(string deviceUuid, string deviceName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Bu aparat izi (<c>hardware_fingerprint</c>) ilə artıq qeydiyyatdan keçmiş cihazın
    /// id-si; yoxdursa <c>null</c>.
    ///
    /// <para>
    /// <b>Niyə lazımdır:</b> <see cref="CreatePendingAsync"/> HƏR çağırışda YENİ sətir
    /// yazır. Qeydiyyat proqramın açılışından çağırıldığı üçün idempotentlik olmasa hər
    /// başlatma reyestrə bir «gözləyən» cihaz əlavə edərdi və siyahı bir gündə onlarla
    /// eyni maşınla dolardı.
    /// </para>
    /// </summary>
    Task<Guid?> FindIdByFingerprintAsync(string fingerprint, CancellationToken cancellationToken = default);
    Task<bool> ApproveAsync(Guid deviceId, Guid storeId, CancellationToken cancellationToken = default);

    // ── #43 — idarəetmə səthi ────────────────────────────────────────────────
    //
    // Defolt implementasiya AÇIQ istisna atır (susmaqla «heç nə etmə» DEYİL): portu
    // dəstəkləməyən köhnə anbar ekranı SÜKUTLA boş göstərsəydi, admin «cihaz yoxdur»
    // nəticəsinə gələr və yeni kassa PC-sini gözlədərdi.

    /// <summary>Kirayəçinin bütün cihazları — status fərqi olmadan.</summary>
    Task<IReadOnlyList<DeviceListRow>> ListAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "Bu anbar cihaz siyahısını dəstəkləmir — `IDeviceStore.ListAsync` implementasiya olunmayıb.");

    /// <summary>Cihazı bloklayır. Səbəb MƏCBURİDİR — audit sətri onsuz mənasızdır.</summary>
    Task<bool> BlockAsync(Guid deviceId, string reason, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "Bu anbar cihaz bloklamasını dəstəkləmir — `IDeviceStore.BlockAsync` implementasiya olunmayıb.");

    /// <summary>
    /// Blokdan çıxarır. Filialı varsa <c>ACTIVE</c>, yoxsa yenidən <c>PENDING_APPROVAL</c> —
    /// DB CHECK-i (<c>status &lt;&gt; 'ACTIVE' OR store_id IS NOT NULL</c>) bunu tələb edir.
    /// </summary>
    Task<bool> ReactivateAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "Bu anbar cihazın bərpasını dəstəkləmir — `IDeviceStore.ReactivateAsync` implementasiya olunmayıb.");

    /// <summary>DEVICE-1 — müşahidə olunan yeni aparat izini qəbul edir.</summary>
    Task<bool> AcceptFingerprintAsync(Guid deviceId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "Bu anbar aparat izi qəbulunu dəstəkləmir — `IDeviceStore.AcceptFingerprintAsync` implementasiya olunmayıb.");
}
