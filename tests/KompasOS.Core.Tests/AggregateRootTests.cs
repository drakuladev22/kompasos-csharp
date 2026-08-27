using System;
using KompasOS.Core.Domain;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// CLAUDE.md §3 — AggregateRoot hadisələri RECORD edir, YAYMIR.
/// Save-dən sonra Collect + Dispatch — bu ardıcıllıq rollback halında
/// hadisənin "yayıldı-səhv oldu" tutarsızlığından qoruyur.
/// </summary>
public class AggregateRootTests
{
    private sealed record TestEvent(string Kind, DateTimeOffset OccurredAt) : IDomainEvent;

    private sealed class TestAggregate : AggregateRoot
    {
        public void Do(string kind) => RecordEvent(new TestEvent(kind, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void RecordEvent_DoesNotEmit_UntilCollected()
    {
        var a = new TestAggregate();
        a.Do("first");
        a.Do("second");
        // Hələ yayılmayıb — CollectEvents ilk çağırış qaytarır.
        var events = a.CollectEvents();
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public void Collect_SecondTime_ReturnsEmpty()
    {
        var a = new TestAggregate();
        a.Do("x");
        var first = a.CollectEvents();
        var second = a.CollectEvents();
        Assert.Single(first);
        Assert.Empty(second);
    }

    [Fact]
    public void NoEvents_CollectReturnsEmpty()
    {
        var a = new TestAggregate();
        Assert.Empty(a.CollectEvents());
    }
}
