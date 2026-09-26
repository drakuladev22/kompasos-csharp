using System;
using System.IO;
using System.Linq;
using System.Text;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Notifications;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Bildiriş emalçısının tutduğu HƏR hadisə DI-də qeydiyyatdadır (canlı QA, 2026-09-26).
///
/// <para>
/// Dispatcher emalçını <c>IEnumerable&lt;IDomainEventHandler&lt;T&gt;&gt;</c> ilə tapır. Sinif
/// interfeysi implement etsə də qeydiyyat unudulsa, hadisə yenə <c>DOMAIN_EVENT_NO_HANDLER</c>
/// kimi itər — məhz «bildirişlər heç yerə düşmür» qüsurunun özü. Qeydiyyat
/// <c>App.AddNotificationHandler&lt;T&gt;</c> ilə olur və tip çevrilməsi yalnız icrada
/// yoxlanır, ona görə hər iki istiqamət burada tutuşdurulur.
/// </para>
/// </summary>
public class EveryNotificationEventIsRegisteredTests
{
    [Fact]
    public void Every_handled_event_is_registered_and_every_registration_is_handled()
    {
        var handled = typeof(DomainEventNotifications).GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDomainEventHandler<>))
            .Select(i => i.GetGenericArguments()[0].FullName!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var app = File.ReadAllText(Path.Combine(UiSourceRoot(), "App.xaml.cs"), Encoding.UTF8);
        var registered = System.Text.RegularExpressions.Regex
            .Matches(app, @"AddNotificationHandler<([A-Za-z0-9_.]+)>\(services\)")
            .Select(m => m.Groups[1].Value)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(handled);
        Assert.Equal(handled, registered);
    }

    private static string UiSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "App.xaml.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
