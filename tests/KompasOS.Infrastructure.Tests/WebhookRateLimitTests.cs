using System;
using System.Reflection;
using KompasOS.Infrastructure.Integrations;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>SPEC V2 — webhook rate-limit-in per-minute sliding window işlədiyinin regressiyası.</summary>
public class WebhookRateLimitTests
{
    // WebhookRegistryService.RateWindow private-dir; testdə eyni məntiqi tətbiq etmək üçün ayrıca tələb yoxdur.
    // Rate-limitin BAŞDA HƏYATA KEÇMƏSİNİ (tapıntı: sonradan pozulmamışdır) reflection ilə yoxlayırıq.

    [Fact]
    public void RateWindowType_Exists_AndHasTryConsume()
    {
        var nested = typeof(WebhookRegistryService).GetNestedType("RateWindow", BindingFlags.NonPublic);
        Assert.NotNull(nested);
        var m = nested!.GetMethod("TryConsume", BindingFlags.Instance | BindingFlags.Public);
        Assert.NotNull(m);
    }

    [Fact]
    public void RateWindow_BlocksAfterLimit()
    {
        var nested = typeof(WebhookRegistryService).GetNestedType("RateWindow", BindingFlags.NonPublic)!;
        var m = nested.GetMethod("TryConsume", BindingFlags.Instance | BindingFlags.Public)!;
        var instance = Activator.CreateInstance(nested, nonPublic: true)!;

        // Limit=3: ilk 3 keçər, 4-cü bloklanmalıdır
        Assert.True((bool)m.Invoke(instance, new object[] { 3 })!);
        Assert.True((bool)m.Invoke(instance, new object[] { 3 })!);
        Assert.True((bool)m.Invoke(instance, new object[] { 3 })!);
        Assert.False((bool)m.Invoke(instance, new object[] { 3 })!);
    }
}
