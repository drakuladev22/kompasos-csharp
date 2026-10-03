using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// TƏTBİQ OLUNMAMIŞ MİQRASİYA ROOT-A GÖRÜNÜR (2026-10-03).
///
/// <para>
/// <b>Nə sınmışdı:</b> yeniləmə yeni SQL faylını qovluğa qoyur, bazaya isə tətbiq etmir.
/// 027 tətbiq olunmayanda üç yeni ekran heç kimdə (CEO-da da) görünmürdü və proqram bunun
/// səbəbini heç yerdə demirdi.
/// </para>
///
/// <para>
/// <b>Zolaq yalnız Root-dadır</b> — «görmək = səlahiyyət»: düymə Root panelindədir
/// (<c>RouteAccessPolicy.RootOnly</c>). CEO üçün yoxlama bazaya sorğu da göndərmir.
/// </para>
/// </summary>
public sealed class PendingMigrationsBannerTests
{
    [Fact]
    public void Root_sees_the_pending_migration_by_name() => Sta.Run(() =>
    {
        var status = new FakeStatus("027-kpi-rewards.sql");
        var (shell, actor) = BuildShell(status);

        Authenticate(actor, SystemRole.Root);

        Assert.True(shell.HasPendingMigrations);
        Assert.Contains("027-kpi-rewards.sql", shell.PendingMigrationsText, StringComparison.Ordinal);
        Assert.Equal(1, status.RefreshCalls);
    });

    [Fact]
    public void Ceo_sees_no_banner_and_triggers_no_check() => Sta.Run(() =>
    {
        var status = new FakeStatus("027-kpi-rewards.sql");
        var (shell, actor) = BuildShell(status);

        Authenticate(actor, SystemRole.Ceo);

        Assert.False(shell.HasPendingMigrations);
        Assert.Equal(0, status.RefreshCalls);
    });

    /// <summary>Tətbiqdən sonra zolaq ÖZÜ yox olur — köhnəlmiş «gözləyir» qalmır.</summary>
    [Fact]
    public void Applying_the_migrations_removes_the_banner() => Sta.Run(() =>
    {
        var status = new FakeStatus("027-kpi-rewards.sql");
        var (shell, actor) = BuildShell(status);
        Authenticate(actor, SystemRole.Root);
        Assert.True(shell.HasPendingMigrations);

        status.Set();

        Assert.False(shell.HasPendingMigrations);
    });

    /// <summary>Yeniləmə sessiya ərzində gəlsə də zolaq görünür.</summary>
    [Fact]
    public void A_migration_found_later_shows_the_banner() => Sta.Run(() =>
    {
        var status = new FakeStatus();
        var (shell, actor) = BuildShell(status);
        Authenticate(actor, SystemRole.Root);
        Assert.False(shell.HasPendingMigrations);

        status.Set("028-x.sql");

        Assert.True(shell.HasPendingMigrations);
    });

    [Fact]
    public void Signing_out_hides_the_banner() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell(new FakeStatus("027-kpi-rewards.sql"));
        Authenticate(actor, SystemRole.Root);

        actor.SignOut();

        Assert.False(shell.HasPendingMigrations);
    });

    /// <summary>
    /// Köhnə bazada onlarla fayl gözləyə bilər — zolaq bir sətirdir, siyahı qısaldılır, lakin
    /// SAY itmir.
    /// </summary>
    [Fact]
    public void A_long_list_is_shortened_but_keeps_the_count() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell(new FakeStatus("023-a.sql", "024-b.sql", "025-c.sql", "026-d.sql", "027-e.sql"));
        Authenticate(actor, SystemRole.Root);

        var text = shell.PendingMigrationsText;
        Assert.Contains("5", text, StringComparison.Ordinal);
        Assert.Contains("023-a.sql", text, StringComparison.Ordinal);
        Assert.Contains("025-c.sql", text, StringComparison.Ordinal);
        Assert.DoesNotContain("027-e.sql", text, StringComparison.Ordinal);
        Assert.Contains("daha 2", text, StringComparison.Ordinal);
    });

    [Fact]
    public void Without_the_status_service_there_is_no_banner() => Sta.Run(() =>
    {
        var (shell, actor) = BuildShell(status: null);

        Authenticate(actor, SystemRole.Root);

        Assert.False(shell.HasPendingMigrations);
    });

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static void Authenticate(CurrentActorContext actor, SystemRole role)
    {
#pragma warning disable CS0618 // test scope-u
        var tenant = TenantScope.ForTests(Guid.NewGuid());
        actor.SetAuthenticatedActor(Guid.NewGuid(), role, tenant, StoreScope.AllStores(tenant));
#pragma warning restore CS0618
    }

    private static (ShellViewModel shell, CurrentActorContext actor) BuildShell(ISchemaMigrationStatus? status)
    {
        var services = new ServiceCollection();
        var actor = new CurrentActorContext();

        services.AddSingleton<ICurrentActorContext>(actor);
        services.AddSingleton(actor);
        services.AddSingleton(new SnackbarMessageQueue(TimeSpan.FromSeconds(1)));
        services.AddTransient<StubView>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        if (status is not null) services.AddSingleton(status);
        services.AddSingleton<ShellViewModel>();

        return (services.BuildServiceProvider().GetRequiredService<ShellViewModel>(), actor);
    }

    private sealed class FakeStatus : ISchemaMigrationStatus
    {
        public FakeStatus(params string[] pending) => Pending = pending;

        public IReadOnlyList<string> Pending { get; private set; }
        public int RefreshCalls { get; private set; }
        public event EventHandler? Changed;

        public Task RefreshAsync(CancellationToken ct = default)
        {
            RefreshCalls++;
            return Task.CompletedTask;
        }

        public void Set(params string[] pending)
        {
            Pending = pending;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class StubView : UserControl { }
}
