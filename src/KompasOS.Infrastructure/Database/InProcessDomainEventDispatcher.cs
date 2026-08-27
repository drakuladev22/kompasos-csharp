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
        List<Exception>? errors = null;
        foreach (var evt in events)
        {
            var handlerInterface = typeof(IDomainEventHandler<>).MakeGenericType(evt.GetType());
            var enumerableType = typeof(IEnumerable<>).MakeGenericType(handlerInterface);
            if (_sp.GetService(enumerableType) is not System.Collections.IEnumerable handlers) continue;
            foreach (var handler in handlers)
            {
                try
                {
                    var task = (Task?)handlerInterface.GetMethod("HandleAsync")!
                        .Invoke(handler, new object[] { evt, cancellationToken });
                    if (task is not null) await task.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "Domain event handler xəta: {Event}, handler={Handler}",
                        evt.GetType().Name, handler.GetType().Name);
                    (errors ??= new()).Add(ex);
                }
            }
        }
        if (errors is not null) throw new AggregateException(errors);
    }
}

public interface IDomainEventHandler<in T> where T : IDomainEvent
{
    Task HandleAsync(T domainEvent, CancellationToken cancellationToken = default);
}
