using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Texniki dəstək söhbəti — öz mesajı serverin cavabını GÖZLƏMƏDƏN görünür.
///
/// <para>
/// <b>Canlı ölçü (2026-09-28, qa.satici, real baza):</b> göndəriş Sinqapurdakı bazaya ~10 ardıcıl
/// gediş-gəlişdir və 6–10 s çəkdi. Mesaj bu müddətdə siyahıda yox idi, mətn qutuda qalırdı —
/// işçi «getmədi» deyib təkrar basardı. Testdə yazma portu əl ilə saxlanılır ki, «göndəriş
/// davam edir» anı ölçülə bilsin.
/// </para>
/// </summary>
public class ChatShowsTheMessageBeforeTheServerAnswersTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task The_message_is_on_screen_while_the_server_is_still_writing()
    {
        var tickets = new GatedTickets();
        var vm = Build(tickets);
        vm.Draft = "Kassa donur";

        var send = vm.SendAsync();

        var pending = Assert.Single(vm.Messages);
        Assert.True(pending.IsPending);
        Assert.Equal("Kassa donur", pending.Body);
        Assert.Equal("göndərilir…", pending.TimeDisplay);
        Assert.Equal(string.Empty, vm.Draft);

        tickets.Gate.SetResult();
        await send;
        Assert.DoesNotContain(vm.Messages, m => m.IsPending);
    }

    [Fact]
    public async Task A_failed_send_takes_the_bubble_back_and_returns_the_text()
    {
        var tickets = new GatedTickets();
        var vm = Build(tickets);
        vm.Draft = "Kassa donur";

        var send = vm.SendAsync();
        tickets.Gate.SetException(new InvalidOperationException("bağlantı kəsildi"));
        await send;

        Assert.Empty(vm.Messages);
        Assert.Equal("Kassa donur", vm.Draft);
        Assert.StartsWith("Mesaj göndərilmədi", vm.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Text_typed_while_waiting_is_not_overwritten_by_a_failure()
    {
        var tickets = new GatedTickets();
        var vm = Build(tickets);
        vm.Draft = "birinci";

        var send = vm.SendAsync();
        vm.Draft = "ikinci, yazılmaqda";
        tickets.Gate.SetException(new InvalidOperationException("bağlantı kəsildi"));
        await send;

        Assert.Equal("ikinci, yazılmaqda", vm.Draft);
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private static TechnicalSupportChatViewModel Build(GatedTickets tickets) =>
        new(new NoThreads(),
            new SupportChatUseCase(tickets, new NoopThrottle(), new StaticClock(), new AllowPerms(), new NoopAudit()),
            new FakeActor(),
            NullLogger<TechnicalSupportChatViewModel>.Instance);

    /// <summary>Mesaj yazısı <see cref="Gate"/> açılana qədər «davam edir».</summary>
    private sealed class GatedTickets : ISupportTicketRepository
    {
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Guid?> FindOpenTicketAsync(Guid t, SupportChannel c, Guid by, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task<Guid?> FindOpenBranchTicketAsync(Guid t, Guid f, Guid to, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task OpenTicketAsync(Guid tid, Guid t, Guid by, string subject, SupportChannel c, bool urgent,
            DateTimeOffset at, Guid? from, Guid? to, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
            Guid? addedBy, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
        public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult<SupportThread?>(null);
        public Task AppendMessageAsync(TenantScope s, Guid mid, Guid tid, Guid? sender, string body,
            bool fromDev, bool fromTg, DateTimeOffset at, CancellationToken ct = default) => Gate.Task;
        public Task SetStatusAsync(TenantScope s, Guid ticketId, SupportTicketStatus status,
            DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;
        public Task RaiseUrgencyAsync(TenantScope s, Guid ticketId, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordTelegramDeliveryAsync(TenantScope s, Guid messageId, string reference,
            DateTimeOffset sentAt, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoThreads : ITechnicalSupportThreadSource
    {
        public Task<MyTechnicalThread?> GetLatestAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<MyTechnicalThread?>(null);
        public Task<int> CountUnreadRepliesAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult(0);
        public Task MarkRepliesReadAsync(TenantScope tenantScope, Guid ticketId, Guid employeeId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeActor : ICurrentActorContext
    {
        public Guid ActorId { get; set; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
        public SystemRole ActorRole { get; set; } = SystemRole.Seller;
        public TenantScope CurrentScope { get; } = TenantScope.Create(Tenant);
        public TenantScope ActingScope => CurrentScope;
        public StoreScope CurrentStoreScope => StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;
        public event EventHandler? AuthChanged { add { } remove { } }
        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => true;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }

    private sealed class StaticClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 9, 28, 6, 35, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopThrottle : ISupportThrottleRepository
    {
        public Task<DateTimeOffset?> LockoutUntilAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult<DateTimeOffset?>(null);
        public Task RegisterMessageAsync(Guid t, Guid e, DateTimeOffset at, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class AllowPerms : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
