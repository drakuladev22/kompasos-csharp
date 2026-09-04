using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Developer;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.LocalAdapters;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Developer;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// Y-59 — K-12 ilə eyni naxışın ikinci (və layihədə yeganə qalan) qorunmayan nöqtəsi:
/// <see cref="DeveloperConsoleViewModel.LoadAsync"/> guard-sız idi və view onu gizli
/// <c>async void</c> ilə çağırırdı.
///
/// <para>
/// Buradakı əlavə şərt <b>fail-closed</b>-dur: səlahiyyət sorğusu cavab vermirsə, ekran
/// «icazə var» kimi davranmamalıdır — Developer Console Root-a xas təhlükəli əməliyyatlar
/// açır.
/// </para>
/// </summary>
public class DeveloperConsoleLoadTests
{
    [Fact]
    public async Task A_failing_permission_check_closes_the_screen_instead_of_crashing()
    {
        var f = new Fixture();
        f.Permissions.Failure = new TimeoutException("səlahiyyət servisi cavab vermir");

        await f.ViewModel.LoadAsync();

        Assert.Contains("Səlahiyyət yoxlanmadı", f.ViewModel.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        // FAIL-CLOSED: crash siyahısı YÜKLƏNMİR.
        Assert.Empty(f.ViewModel.Groups);
        Assert.Equal(0, f.Crashes.Calls);
    }

    [Fact]
    public async Task Without_the_permission_the_screen_stays_empty()
    {
        var f = new Fixture();

        await f.ViewModel.LoadAsync();

        Assert.Contains("İcazə yoxdur", f.ViewModel.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(0, f.Crashes.Calls);
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private sealed class Fixture
    {
        public FakePermissions Permissions { get; } = new();
        public FakeCrashSource Crashes { get; } = new();
        public DeveloperConsoleViewModel ViewModel { get; }

        public Fixture()
        {
            ViewModel = new DeveloperConsoleViewModel(
                new DeveloperConsoleUseCase(), Crashes, Permissions, new NoopAudit(),
                new FakeActor(), NullLogger<DeveloperConsoleViewModel>.Instance);
        }
    }

    private sealed class FakePermissions : IPermissionService
    {
        public Exception? Failure { get; set; }

        public Task<bool> HasPermissionAsync(Guid userId, string key, CancellationToken ct = default) =>
            Failure is not null ? Task.FromException<bool>(Failure) : Task.FromResult(false);

        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string key, CancellationToken ct = default) =>
            Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string key, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string key, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeCrashSource : ICrashSource
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<CrashRecord>> RecentAsync(int lookbackDays = 7, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<CrashRecord>>(Array.Empty<CrashRecord>());
        }
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeActor : ICurrentActorContext
    {
        public Guid ActorId { get; set; } = Guid.Parse("44444444-4444-4444-4444-444444444444");
        public SystemRole ActorRole { get; set; } = SystemRole.Root;
#pragma warning disable CS0618 // test scope-u
        public TenantScope CurrentScope { get; } = TenantScope.ForTests(
            Guid.Parse("11111111-1111-1111-1111-111111111111"));
#pragma warning restore CS0618
        public StoreScope CurrentStoreScope => StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => false;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }
}
