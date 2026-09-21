using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using MaterialDesignThemes.Wpf;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// «ÇIXIŞ» HƏR HALDA GİRİŞ EKRANINA APARIR — server cavab verməsə də.
///
/// <para>
/// <b>Nə sınmışdı (sahib bildirdi, 2026-09-22).</b> «Çıxış» basılırdı, ekran olduğu kimi
/// qalırdı. <c>ShellViewModel.SignOutAsync</c> əvvəlcə <c>ISessionLifecycle.EndAsync</c>-i
/// GÖZLƏYİRDİ, o isə şəbəkə çağırışıdır və ÖZ taymautu yoxdur. Bağlantı asılsa (pooler
/// dolu, şəbəkə kəsilib) <c>await</c> heç vaxt qayıtmır — deməli yerli çıxışı edən
/// <c>finally</c> də işləmir. Düymə «ölü» görünür, halbuki kod düzgündür: sadəcə
/// gözləmənin sonu yoxdur.
/// </para>
///
/// <para>
/// <b>Niyə taymaut, niyə «əvvəlcə yerli çıxış» deyil.</b> Sıra qəsdəndir: əvvəl yerli
/// təmizləsək <c>IAmbientTenantContext</c> boşalır və sessiya manageri serverdəki sətri
/// TAPA BİLMİR — yəni uzaqdan görünən sessiya açıq qalardı. Ona görə sıra saxlanılır,
/// gözləməyə isə hədd qoyulur.
/// </para>
/// </summary>
public class SignOutAlwaysReachesTheLoginScreenTests
{
    [Fact]
    public void A_hanging_server_revoke_does_not_trap_the_user_inside_the_app() => Sta.Run(async () =>
    {
            var nav = new RecordingNavigation();
            var actor = new FakeActor();
            var vm = new ShellViewModel(nav, actor, new SnackbarMessageQueue(), new HangingSessions());

            await vm.SignOutCommand.ExecuteAsync(null);

            Assert.True(actor.SignedOut, "Yerli çıxış baş vermədi — istifadəçi proqramın içində qaldı.");
            Assert.Equal("login", nav.LastRoute);
    });

    [Fact]
    public void A_failing_server_revoke_still_reaches_the_login_screen() => Sta.Run(async () =>
    {
            var nav = new RecordingNavigation();
            var actor = new FakeActor();
            var vm = new ShellViewModel(nav, actor, new SnackbarMessageQueue(), new ThrowingSessions());

            await vm.SignOutCommand.ExecuteAsync(null);

            Assert.True(actor.SignedOut);
            Assert.Equal("login", nav.LastRoute);
    });

    /// <summary>Sessiya servisi ümumiyyətlə qoşulmayıbsa da çıxış işləməlidir.</summary>
    [Fact]
    public void Sign_out_works_without_a_session_service() => Sta.Run(async () =>
    {
            var nav = new RecordingNavigation();
            var actor = new FakeActor();
            var vm = new ShellViewModel(nav, actor, new SnackbarMessageQueue());

            await vm.SignOutCommand.ExecuteAsync(null);

            Assert.True(actor.SignedOut);
            Assert.Equal("login", nav.LastRoute);
    });

    /// <summary>
    /// Ləğv çağırışı ÇAĞIRILIR və ləğv edilə bilən olur — hədd onu sükutla atlamır.
    /// Bu olmasa «taymaut qoyduq» deyib serverdəki sətri açıq qoyardıq.
    /// </summary>
    [Fact]
    public void The_server_revoke_is_attempted_with_a_cancellable_token() => Sta.Run(async () =>
    {
            var sessions = new HangingSessions();
            var vm = new ShellViewModel(
                new RecordingNavigation(), new FakeActor(), new SnackbarMessageQueue(), sessions);

            await vm.SignOutCommand.ExecuteAsync(null);

            Assert.Equal(SessionEndReason.UserSignOut, sessions.SeenReason);
            Assert.True(sessions.TokenWasCancellable, "Ləğvə ləğv-edilə-bilən token ötürülmür — hədd təsirsizdir.");
    });

    // ── qoşqular ────────────────────────────────────────────────────────────

    /// <summary>Heç vaxt öz-özünə bitmir; yalnız token ləğv olunanda qayıdır.</summary>
    private sealed class HangingSessions : ISessionLifecycle
    {
        public SessionEndReason? SeenReason { get; private set; }
        public bool TokenWasCancellable { get; private set; }
        public bool HasActiveSession => true;

        public event EventHandler<SessionEndedEventArgs>? SessionEnded { add { } remove { } }

        public Task StartAsync(Guid tenantId, Guid employeeId, SessionProfile profile, CancellationToken ct = default)
            => Task.CompletedTask;

        public void NotifyActivity() { }

        public async Task EndAsync(SessionEndReason reason, CancellationToken ct = default)
        {
            SeenReason = reason;
            TokenWasCancellable = ct.CanBeCanceled;
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }
    }

    private sealed class ThrowingSessions : ISessionLifecycle
    {
        public bool HasActiveSession => true;
        public event EventHandler<SessionEndedEventArgs>? SessionEnded { add { } remove { } }

        public Task StartAsync(Guid tenantId, Guid employeeId, SessionProfile profile, CancellationToken ct = default)
            => Task.CompletedTask;

        public void NotifyActivity() { }

        public Task EndAsync(SessionEndReason reason, CancellationToken ct = default)
            => throw new InvalidOperationException("şəbəkə yoxdur");
    }

    private sealed class RecordingNavigation : INavigationService
    {
        public string? LastRoute { get; private set; }
        public UserControl? CurrentView => null;
        public string? CurrentRoute => LastRoute;

        public event EventHandler? Navigated { add { } remove { } }

        public void Register(string route, Type viewType) { }
        public void Register(string route, Type viewType, RouteAccessPolicy policy) { }
        public void NavigateTo<TView>() where TView : UserControl { }
        public void NavigateTo(string route) => LastRoute = route;
        public bool IsRouteVisible(string route) => true;
        public IReadOnlyList<string> VisibleRoutes() => Array.Empty<string>();
    }

    private sealed class FakeActor : ICurrentActorContext
    {
        public bool SignedOut { get; private set; }

        public Guid ActorId { get; set; } = Guid.Parse("44444444-4444-4444-4444-444444444444");
        public SystemRole ActorRole { get; set; } = SystemRole.Admin;
#pragma warning disable CS0618 // test scope-u
        public TenantScope CurrentScope { get; } = TenantScope.ForTests(
            Guid.Parse("11111111-1111-1111-1111-111111111111"));
#pragma warning restore CS0618
        public StoreScope CurrentStoreScope => StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => !SignedOut;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() => SignedOut = true;
        public bool HasPermission(Permission permission) => true;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }
}
