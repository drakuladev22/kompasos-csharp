using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Persistence;

/// <summary>
/// #77 — <c>CURRENCY_CODE</c> parametrini <see cref="CurrencyDisplay"/>-a tətbiq edir.
///
/// <para>
/// <b>Niyə ayrıca işçi:</b> valyuta kodu <see cref="Money.ToString"/> kimi SİNXRON yollarda
/// lazımdır, oxu isə async-dır. Hər formatda DB-yə getmək (və ya <c>.Result</c> gözləmək)
/// Python versiyasını donduran naxışdır — ona görə dəyər fonda oxunub bir dəfə yazılır.
/// </para>
///
/// <para>
/// <b>Niyə dövrə ilə:</b> proqram açılanda hələ heç kim login olmayıb, yəni tenant məlum
/// deyil. İlk uğurlu oxunuşdan sonra dövrə DAYANIR — valyuta gün ərzində dəyişən dəyər deyil,
/// və dayanmayan dövrə hər tenant üçün lüzumsuz sorğu yaradardı.
/// </para>
///
/// <para>
/// <b>Uğursuzluq sükutlu deyil:</b> oxuna bilməyən hər hal loglanır. Səssiz keçilsəydi,
/// administrator paneldə kodu dəyişib heç nə baş vermədiyini izah edə bilməzdi.
/// </para>
/// </summary>
public sealed class CurrencyDisplayWorker : BackgroundService
{
    /// <summary>Açılışda gözləmə — DI/konfiqurasiya qurulsun.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);

    /// <summary>Tenant hələ məlum deyilsə (login gözlənilir) bu tezliklə təkrar yoxlanır.</summary>
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);

    private readonly ISystemLimits _limits;
    private readonly IAmbientTenantContext _ambient;
    private readonly ILogger<CurrencyDisplayWorker> _log;

    public CurrencyDisplayWorker(
        ISystemLimits limits,
        IAmbientTenantContext ambient,
        ILogger<CurrencyDisplayWorker> log)
    {
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(StartupDelay, stoppingToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (await TryApplyAsync(stoppingToken).ConfigureAwait(false)) return;

            try { await Task.Delay(RetryInterval, stoppingToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Bir cəhd. <c>true</c> → dəyər tətbiq olundu, dövrə dayana bilər.</summary>
    internal async Task<bool> TryApplyAsync(CancellationToken ct)
    {
        // Tenant məlum deyilsə (login gözlənilir) Root scope oxunur: defolt sətri onsuz da
        // `DefaultLimits`-dən gəlir, yəni səhv şirkətin dəyəri tətbiq olunmur.
        var scope = _ambient.Current?.Scope ?? TenantScope.Root;

        try
        {
            var raw = await _limits.GetStringAsync(scope, SystemLimitKey.CurrencyCode, ct)
                .ConfigureAwait(false);

            if (CurrencyDisplay.Configure(raw))
            {
                _log.LogInformation("CURRENCY_CODE_APPLIED code={Code}", CurrencyDisplay.Code);
                return true;
            }

            _log.LogWarning(
                "CURRENCY_CODE_INVALID value={Value} — ISO-4217 üç hərfli kod gözlənilir, " +
                "«{Fallback}» qalır.", raw, CurrencyDisplay.Code);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "CURRENCY_CODE_READ_FAILED — «{Fallback}» qalır.", CurrencyDisplay.Code);
            return false;
        }
    }
}
