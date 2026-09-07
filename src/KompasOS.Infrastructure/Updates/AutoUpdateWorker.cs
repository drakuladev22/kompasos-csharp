using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Updates;

/// <summary>
/// Avtomatik yeniləmənin TETİKLƏYİCİSİ — blocker #5 / #14.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="IAutoUpdateService"/> tam yazılmışdı (imza yoxlaması,
/// SHA-256, downgrade qorunması, staging, rollback — ~250 sətir), lakin bütün repoda onu
/// ÇAĞIRAN heç nə yox idi: nə worker, nə ViewModel, nə menyu düyməsi. DI-da qeydiyyat vardı,
/// resolve edən yox idi. Yəni yeni versiya müştəri maşınına HEÇ VAXT çatmırdı və sahibkar
/// hər buraxılışda hər mağazaya Setup.exe ilə əl ilə getməli idi — «satandan sonra kod
/// dəyişikliyi olmasın» tələbinin tam əksi.
/// </para>
///
/// <para>
/// <b>Niyə ayrıca worker, açılışda bir dəfə deyil:</b> kassa/kiosk maşını günlərlə
/// bağlanmadan işləyir. Yalnız açılışda yoxlasaydıq, buraxılış çıxandan sonra maşın yenidən
/// başladılana qədər — bəlkə həftələrlə — köhnə versiyada qalardı.
/// </para>
///
/// <para>
/// <b>Fail-closed DEYİL, fail-quiet:</b> yeniləmə yoxlaması biznes əməliyyatı deyil —
/// uğursuzluğu istifadəçinin işini dayandırmamalıdır. Ona görə hər tur öz istisnasını udur
/// və LOGLAYIR; worker ölmür (Python-dan gələn «arxa fon sapı heç vaxt ölməməlidir» dərsi).
/// Lakin uğursuzluq SÜKUTLA itmir — hər nəticə jurnalda səbəb kodu ilə görünür.
/// </para>
///
/// <para>
/// <b>Tətbiq anı:</b> <c>ApplyOnRestartAsync</c> yalnız faylı hazırlayır — işləyən proqram
/// öz <c>.exe</c>-sini əvəz edə bilməz. Dəyişiklik növbəti başlanğıcda qüvvəyə minir, yəni
/// istifadəçinin işi ORTASINDA kəsilmir.
/// </para>
/// </summary>
public sealed class AutoUpdateWorker : BackgroundService
{
    /// <summary>
    /// Yoxlama tezliyinin Root açarı. Kodda sabit deyil (CLAUDE.md §5) — bəzi müştərilər
    /// ölçülü kanalda işləyir və gündə bir dəfə yoxlamaq istəyir.
    /// </summary>
    public const string IntervalKey = "auto_update_check_interval_hours";

    /// <summary>Açar oxunmasa tətbiq olunan dəyər — <b>fallback</b>, həqiqi mənbə <c>system_limits</c>.</summary>
    public const double FallbackIntervalHours = 6;

    /// <summary>
    /// İlk yoxlamaya qədər gözləmə. Açılışda DB hovuzu, config və pepper paralel qurulur;
    /// dərhal soruşsaq yoxlama sırf «hələ hazır deyil» səbəbindən uğursuz olar.
    /// </summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Açar səhv yazılsa (məs. «0» və ya «999999») tətbiq olunan hüdudlar. Sıfır interval
    /// prosessoru yandıraraq DB-ni sorğu ilə doldurardı; həddindən artıq böyüyü isə
    /// yeniləməni praktiki olaraq söndürərdi — bu, açıq «söndür» düyməsinin işidir.
    /// </summary>
    private const double MinIntervalHours = 0.25;
    private const double MaxIntervalHours = 168;   // 7 gün

    private readonly IAutoUpdateService _updates;
    private readonly IRootControlService _limits;
    private readonly ILogger<AutoUpdateWorker> _log;

    public AutoUpdateWorker(
        IAutoUpdateService updates, IRootControlService limits, ILogger<AutoUpdateWorker> log)
    {
        _updates = updates ?? throw new ArgumentNullException(nameof(updates));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Şəbəkə, imza, disk — heç biri istifadəçinin işini dayandırmamalıdır.
                _log.LogWarning(ex, "auto_update.tick_failed — növbəti turda təkrar cəhd ediləcək.");
            }

            var wait = await ResolveIntervalAsync(stoppingToken).ConfigureAwait(false);
            try { await Task.Delay(wait, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>
    /// Bir tur: yoxla → (varsa) endir və doğrula → restart üçün hazırla.
    ///
    /// <para>
    /// <c>internal</c>-dir ki, test dövrəni GÖZLƏMƏDƏN bir turu çağıra bilsin — əks halda
    /// yeganə yoxlama yolu 2 dəqiqəlik başlanğıc gecikməsini gözləmək olardı.
    /// </para>
    /// </summary>
    internal async Task<AutoUpdateTickResult> RunOnceAsync(CancellationToken ct)
    {
        var check = await _updates.CheckForUpdatesAsync(ct).ConfigureAwait(false);
        if (!check.IsUpdateAvailable)
        {
            // Səbəb HƏMİŞƏ loglanır: «auto_update_enabled=false» ilə «up_to_date» tamamilə
            // fərqli hallardır və operator onları ayırd edə bilməlidir.
            _log.LogInformation("auto_update.no_action reason={Reason} current={Current}",
                check.Reason ?? "unknown", check.CurrentVersion ?? "?");
            return new AutoUpdateTickResult(false, check.Reason);
        }

        _log.LogInformation("auto_update.downloading current={Current} available={Available}",
            check.CurrentVersion, check.AvailableVersion);

        var prepared = await _updates.DownloadAndPrepareAsync(check, ct).ConfigureAwait(false);
        await _updates.ApplyOnRestartAsync(prepared, ct).ConfigureAwait(false);

        _log.LogInformation(
            "auto_update.staged version={Version} authenticode={Signed} — dəyişiklik növbəti başlanğıcda qüvvəyə minir.",
            prepared.Version, prepared.AuthenticodeVerified);

        return new AutoUpdateTickResult(true, prepared.Version);
    }

    /// <summary>
    /// Yoxlama intervalını Root açarından oxuyur. Açar yoxdursa/pozuqdursa fallback tətbiq
    /// olunur və SƏBƏB loglanır — sükutla defolta düşmək «niyə gündə bir dəfə yoxlamır?»
    /// sualını cavabsız qoyardı.
    /// </summary>
    private async Task<TimeSpan> ResolveIntervalAsync(CancellationToken ct)
    {
        try
        {
            var raw = await _limits.GetAsync(TenantScope.Root, IntervalKey, ct).ConfigureAwait(false);
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var hours))
                return TimeSpan.FromHours(Math.Clamp(hours, MinIntervalHours, MaxIntervalHours));

            _log.LogDebug("auto_update.interval_fallback reason=key_missing_or_unparsable key={Key}", IntervalKey);
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "auto_update.interval_fallback reason=read_failed");
        }

        return TimeSpan.FromHours(FallbackIntervalHours);
    }
}

/// <summary>Bir turun nəticəsi — testlər və diaqnostika üçün.</summary>
/// <param name="Staged">Yeni versiya endirilib restart üçün hazırlandı.</param>
/// <param name="Detail">Hazırlanıbsa versiya, əks halda atlanma səbəbi.</param>
internal sealed record AutoUpdateTickResult(bool Staged, string? Detail);
