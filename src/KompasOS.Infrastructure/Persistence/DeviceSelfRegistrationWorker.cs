using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Persistence;

/// <summary>
/// Bu maşını cihaz reyestrinə <c>PENDING_APPROVAL</c> statusunda yazır.
///
/// <para>
/// <b>Nə sınmışdı:</b> «Cihaz İdarəetməsi» ekranı HƏMİŞƏ boş idi — «Qeydiyyatdan keçmiş
/// cihaz yoxdur». Bütün zəncir hazır idi: <c>SupabaseDeviceStore</c> real SQL ilə,
/// təsdiq/blok/bərpa əməliyyatları, ekran, <c>can_manage_devices</c> icazəsi. Yalnız bir
/// şey çatmırdı — <see cref="DeviceRegistrationUseCase.RegisterAsync"/>-i çağıran KİMSƏ
/// yox idi (bütün <c>src/</c> ağacında sıfır çağırış). Cədvəl heç vaxt dolmurdu, ekran isə
/// haqlı olaraq boş görünürdü. Jurnalda <c>SESSION_ISSUED … device=(yoxdur)</c> də bunu
/// təsdiqləyirdi.
/// </para>
///
/// <para>
/// <b>Niyə hosted service, ekran deyil:</b> qeydiyyat istifadəçi əməliyyatı deyil —
/// maşının özü haqqında faktdır və hər açılışda avtomatik baş verməlidir. Ekrana
/// bağlasaydıq, kiosk terminalı heç vaxt reyestrə düşməzdi (orada admin ekranı açılmır).
/// </para>
///
/// <para>
/// <b>Təsdiq AVTOMATİK DEYİL.</b> Cihaz <c>PENDING_APPROVAL</c> ilə yazılır; onu admin
/// «Cihaz İdarəetməsi» ekranından filiala bağlayıb təsdiqləyir. Avtomatik <c>ACTIVE</c>
/// etsəydik, lisenziya sayğacı istənilən maşın açılan kimi dolardı və cihaz nəzarəti
/// mənasını itirərdi.
/// </para>
///
/// <para>
/// <b>Uğursuzluq proqramı DAYANDIRMIR.</b> Config hələ yoxdursa (ilk quraşdırma), şəbəkə
/// yoxdursa və ya lisenziya həddi dolubsa — səbəb loglanır və tətbiq normal işləməyə davam
/// edir. Cihaz reyestri işləməyəndə proqramın qalanını bloklamaq müştərini tamamilə
/// dayandırardı.
/// </para>
/// </summary>
public sealed class DeviceSelfRegistrationWorker : BackgroundService
{
    private readonly DeviceRegistrationUseCase _devices;
    private readonly IConfigManager _config;
    private readonly ILogger<DeviceSelfRegistrationWorker> _log;

    /// <summary>
    /// Başlanğıc gecikməsi: DB hovuzu və config oxunuşu ilə yarışmamaq üçün. Qeydiyyat
    /// təcili deyil — admin onu onsuz da əl ilə təsdiqləyir.
    /// </summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(10);

    public DeviceSelfRegistrationWorker(
        DeviceRegistrationUseCase devices,
        IConfigManager config,
        ILogger<DeviceSelfRegistrationWorker> log)
    {
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return; }

        try
        {
            var cfg = await _config.LoadAsync().ConfigureAwait(false);
            var fingerprint = cfg?.DeviceUuid;
            if (string.IsNullOrWhiteSpace(fingerprint))
            {
                // İlk quraşdırma tamamlanmayıb — cihaz kimliyi hələ yoxdur. Bu, xəta deyil.
                _log.LogInformation(
                    "DEVICE_SELF_REGISTER_SKIPPED — config-də DeviceUuid yoxdur (quraşdırma tamamlanmayıb).");
                return;
            }

            var result = await _devices
                .RegisterAsync(fingerprint, Environment.MachineName, stoppingToken)
                .ConfigureAwait(false);

            switch (result.Outcome)
            {
                case DeviceRegistrationOutcome.PendingApproval:
                    _log.LogInformation(
                        "DEVICE_SELF_REGISTERED id={Id} machine={Machine} — admin təsdiqi gözlənilir.",
                        result.DeviceId, Environment.MachineName);
                    break;

                case DeviceRegistrationOutcome.AlreadyRegistered:
                    _log.LogInformation(
                        "DEVICE_ALREADY_REGISTERED id={Id} — yeni sətir yazılmadı.", result.DeviceId);
                    break;

                case DeviceRegistrationOutcome.LicenseCapExceeded:
                    // Sükutla buraxılmır: admin niyə yeni kassanın görünmədiyini bilməlidir.
                    _log.LogWarning(
                        "DEVICE_LIMIT_REACHED machine={Machine} — `max_devices_per_tenant` doludur. "
                        + "Köhnə cihazı bloklayın və ya həddi Root panelindən artırın.",
                        Environment.MachineName);
                    break;
            }
        }
        catch (Exception ex)
        {
            // Reyestr işləməsə də proqram işləməlidir — bax sinif şərhi.
            _log.LogWarning(ex, "DEVICE_SELF_REGISTER_FAILED — cihaz reyestrə yazılmadı.");
        }
    }
}
