using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC — commit-dən SONRA çağırılır. Handler-lər sinxron və ya asinxron ola bilər;
/// dispatcher bir handler-in atdığı istisnanı digərlərinin çağırılmasına maneə etməməlidir,
/// amma nəticədə TOPLANMIŞ istisnaları use case-ə buraxmalıdır — audit qeydi kimi məcburi
/// hadisə susdurulmasın.
/// </summary>
public interface IDomainEventDispatcher
{
    Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken cancellationToken = default);
}
