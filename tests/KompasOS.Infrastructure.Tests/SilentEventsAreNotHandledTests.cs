using System.Linq;
using KompasOS.Core.Domain.Rewards;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Notifications;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// «Qəsdən səssiz» siyahısı ilə bildiriş emalçıları kəsişmir. Kəsişsəydi siyahı yalan olardı:
/// hadisə emal olunur, lakin «səssizdir» deyilir — gələcəkdə emalçı silinəndə itki xəbərdarlıqsız
/// qalardı (Debug səviyyəsində).
/// </summary>
public class SilentEventsAreNotHandledTests
{
    [Fact]
    public void Silent_list_and_handled_events_are_disjoint()
    {
        var handled = typeof(DomainEventNotifications).GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDomainEventHandler<>))
            .Select(i => i.GetGenericArguments()[0])
            .ToHashSet();

        Assert.NotEmpty(DomainEventNotifications.IntentionallySilent);
        Assert.Empty(DomainEventNotifications.IntentionallySilent.Where(handled.Contains));
    }

    [Fact]
    public void Reward_events_are_handled_not_silent()
    {
        Assert.DoesNotContain(typeof(RewardRequestedEvent), DomainEventNotifications.IntentionallySilent);
        Assert.Contains(typeof(IDomainEventHandler<RewardRequestedEvent>), typeof(DomainEventNotifications).GetInterfaces());
        Assert.Contains(typeof(IDomainEventHandler<RewardRedemptionDecidedEvent>), typeof(DomainEventNotifications).GetInterfaces());
    }
}
