using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Sadə in-process dispatcher. Handler-lər DI-dən <see cref="IDomainEventHandler{T}"/> kimi
/// alınır. Bir handler istisna atsa digərləri hələ çağırılır, sonda cəm istisna qaytarılır —
/// use case bunu geri qaytarma qərarı üçün istifadə edə bilər.
/// </summary>
public sealed class InProcessDomainEventDispatcher : IDomainEventDispatcher
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<InProcessDomainEventDispatcher> _log;

    public InProcessDomainEventDispatcher(IServiceProvider sp, ILogger<InProcessDomainEventDispatcher> log)
    {
        _sp = sp;
        _log = log;
    }

    public async Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken cancellationToken = default)
    {
        if (events.Count == 0) return;
        // Senior review #34 fix: bir handler-in throw etməsi digər handler-ləri (xüsusilə
        // audit-i) BLOK ETMİR — hamısı çağırılır. Cəmi log-a yazılır AMMA yuxarıya
        // throw olunmur (əvvəl AggregateException throw idi → UseCase catch etməsə
        // istifadəçi "xəta" görürdü halbuki aggregate onsuz da save olunub və audit
        // də yazılıb). Real xəta yolu: `IDomainEventDispatchLog` növbəti iterasiyada.
        foreach (var evt in events)
        {
            var handlerInterface = typeof(IDomainEventHandler<>).MakeGenericType(evt.GetType());
            var enumerableType = typeof(IEnumerable<>).MakeGenericType(handlerInterface);
            if (_sp.GetService(enumerableType) is not System.Collections.IEnumerable handlers) continue;

            // DİQQƏT: MS.DI `IEnumerable<T>` üçün null yox, BOŞ enumerable qaytarır.
            // Hazırda layihədə `IDomainEventHandler<>` implement edən sinif YOXDUR və
            // heç biri DI-ə register olunmayıb — yəni bu dispatcher-in 62 çağırış yerinin
            // hamısı sükutla no-op idi (icazə təsdiqi, cərimə, audit hadisələri itirdi).
            // Ən azı görünən iz buraxaq ki, handler əlavə etməyi unutmaq səssiz qalmasın.
            var handlerCount = 0;
            foreach (var handler in handlers)
            {
                handlerCount++;
                try
                {
                    var task = (Task?)handlerInterface.GetMethod("HandleAsync")!
                        .Invoke(handler, new object[] { evt, cancellationToken });
                    if (task is not null) await task.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // Handler xətası audit-i və başqa handler-ləri bloklamır.
                    _log.LogError(ex, "DOMAIN_EVENT_HANDLER_FAILED event={Event} handler={Handler}",
                        evt.GetType().Name, handler.GetType().Name);
                }
            }

            if (handlerCount == 0)
            {
                // Qəsdən səssiz hadisə (bax `DomainEventNotifications.IntentionallySilent`) səs-küy
                // deyil, qərardır — Debug səviyyəsində qalır ki, həqiqi unudulmuş qeydiyyat görünsün.
                if (Notifications.DomainEventNotifications.IntentionallySilent.Contains(evt.GetType()))
                    _log.LogDebug("DOMAIN_EVENT_SILENT_BY_DESIGN event={Event}", evt.GetType().Name);
                else
                    _log.LogWarning(
                        "DOMAIN_EVENT_NO_HANDLER event={Event} — hadisə heç kim tərəfindən emal edilmədi (sükutla itdi).",
                        evt.GetType().Name);
            }
        }
    }
}

public interface IDomainEventHandler<in T> where T : IDomainEvent
{
    Task HandleAsync(T domainEvent, CancellationToken cancellationToken = default);
}
