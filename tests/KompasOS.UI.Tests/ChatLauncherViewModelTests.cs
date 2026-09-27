using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Sağ-aşağı söhbət düyməsi (sahib, 2026-09-27: «bir yerdən həm texniki dəstəyə, həm
/// filiallar arası söhbətə, seçim edərək» + «chat qismində də mesaj gələndə səs»).
/// </summary>
public class ChatLauncherViewModelTests
{
    // ─── səs qərarı ───

    /// <summary>Proqram açılanda köhnə oxunmamışlar üçün səs «yeni» mənasını itirərdi.</summary>
    [Fact]
    public void The_first_look_is_silent()
    {
        Assert.False(ChatLauncherViewModel.ShouldRing(null, 3, null, 2, openMode: null));
    }

    [Fact]
    public void A_new_reply_or_branch_message_rings_while_the_panel_is_closed()
    {
        Assert.True(ChatLauncherViewModel.ShouldRing(0, 1, 0, 0, openMode: null));
        Assert.True(ChatLauncherViewModel.ShouldRing(0, 0, 2, 3, openMode: null));
        Assert.False(ChatLauncherViewModel.ShouldRing(1, 1, 2, 2, openMode: null));
    }

    /// <summary>Açıq tərəfin ViewModel-i səsi özü çalır — düymə təkrar etmir.</summary>
    [Fact]
    public void The_open_side_does_not_ring_twice_but_the_other_side_still_rings()
    {
        Assert.False(ChatLauncherViewModel.ShouldRing(0, 1, 0, 0, ChatLauncherMode.Technical));
        Assert.True(ChatLauncherViewModel.ShouldRing(0, 1, 0, 0, ChatLauncherMode.Branch));
        Assert.False(ChatLauncherViewModel.ShouldRing(0, 0, 0, 4, ChatLauncherMode.Branch));
    }

    // ─── görmək = səlahiyyət ───

    [Fact]
    public void Without_either_permission_the_button_is_not_shown()
    {
        Sta.Run(() =>
        {
            var (vm, _) = Build(new HashSet<Permission>());
            Assert.False(vm.IsAvailable);
            vm.ToggleCommand.Execute(null);
            Assert.False(vm.IsOpen);
        });
    }

    [Fact]
    public void With_both_permissions_the_panel_opens_on_the_choice()
    {
        Sta.Run(() =>
        {
            var (vm, factories) = Build(new HashSet<Permission> { Permission.CanContactSupport, Permission.CanUseBranchChat });

            vm.ToggleCommand.Execute(null);

            Assert.True(vm.IsOpen);
            Assert.Equal(ChatLauncherMode.Chooser, vm.Mode);
            Assert.Equal(0, factories.BranchCreated);
            Assert.False(vm.ShowsBack);
        });
    }

    /// <summary>Tək tərəf varsa seçim ekranı mənasızdır — birbaşa o açılır.</summary>
    [Fact]
    public void With_only_branch_chat_the_panel_goes_straight_to_it()
    {
        Sta.Run(() =>
        {
            var (vm, factories) = Build(new HashSet<Permission> { Permission.CanUseBranchChat });

            vm.ToggleCommand.Execute(null);

            Assert.Equal(ChatLauncherMode.Branch, vm.Mode);
            Assert.Equal(1, factories.BranchCreated);
            Assert.False(vm.CanUseTechnical);
        });
    }

    /// <summary>
    /// Çıxışda açıq qalmış söhbət DƏRHAL bağlanır və düymə itir — növbəti istifadəçi
    /// əvvəlkinin yazışmasını görməməlidir.
    /// </summary>
    [Fact]
    public void Signing_out_closes_the_open_side_and_hides_the_button()
    {
        Sta.Run(() =>
        {
            var (vm, factories) = Build(new HashSet<Permission> { Permission.CanUseBranchChat });
            vm.ToggleCommand.Execute(null);
            Assert.True(vm.IsOpen);

            factories.Actor.SignOut();

            Assert.False(vm.IsOpen);
            Assert.Null(vm.ActiveChat);
            Assert.False(vm.IsAvailable);
        });
    }

    // ─── qurğu ───

    private sealed class Factories
    {
        public CurrentActorContext Actor { get; } = new();
        public int BranchCreated { get; set; }
    }

    private static (ChatLauncherViewModel Vm, Factories Factories) Build(IReadOnlySet<Permission> granted)
    {
        var f = new Factories();
#pragma warning disable CS0618 // test scope-u
        var scope = TenantScope.ForTests(Guid.NewGuid());
        f.Actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.Seller, scope, StoreScope.ForTests(scope, Guid.NewGuid()));
#pragma warning restore CS0618
        // Rol defoltu yox — yalnız açıq verilənlər (sual «flag-ə baxırmı»dır).
        var denied = Enum.GetValues<Permission>().Where(p => !granted.Contains(p)).ToHashSet();
        f.Actor.SetOverrides(granted.ToHashSet(), denied);

        var vm = new ChatLauncherViewModel(
            f.Actor,
            new NoTechnicalThreads(),
            new NoBranchConversations(),
            technicalFactory: () => throw new InvalidOperationException("Bu testdə texniki tərəf açılmır."),
            branchFactory: () =>
            {
                f.BranchCreated++;
                return null!;
            },
            NullLogger<ChatLauncherViewModel>.Instance);
        return (vm, f);
    }

    private sealed class NoTechnicalThreads : ITechnicalSupportThreadSource
    {
        public Task<MyTechnicalThread?> GetLatestAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<MyTechnicalThread?>(null);
        public Task<int> CountUnreadRepliesAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult(0);
        public Task MarkRepliesReadAsync(TenantScope tenantScope, Guid ticketId, Guid employeeId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class NoBranchConversations : IBranchConversationSource
    {
        public Task<IReadOnlyList<BranchConversation>> ListForStoreAsync(TenantScope tenantScope, Guid storeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BranchConversation>>(Array.Empty<BranchConversation>());
        public Task<IReadOnlyList<BranchChatMessage>> MessagesAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<BranchChatMessage>>(Array.Empty<BranchChatMessage>());
        public Task MarkReadAsync(TenantScope tenantScope, Guid ticketId, Guid readerStoreId, DateTimeOffset at, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
