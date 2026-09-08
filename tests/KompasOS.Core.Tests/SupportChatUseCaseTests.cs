using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class SupportChatUseCaseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Actor = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Denies_When_No_Contact_Support_Permission()
    {
        var (uc, _, _) = Build(allow: false);
        var r = await uc.SendAsync(Tenant, Actor, "Hello there");
        Assert.Equal(SupportChatOutcome.Denied, r.Outcome);
    }

    [Fact]
    public async Task Open_Ticket_Reused_When_Present_And_Message_Appended()
    {
        var (uc, tickets, _) = Build(allow: true);
        var existing = Guid.NewGuid();
        tickets.Existing[(Tenant, SupportChannel.Technical, Actor)] = existing;
        var r = await uc.SendAsync(Tenant, Actor, "Salam kömək lazımdır");
        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        Assert.Contains(tickets.AppendedMessages, m => m.TicketId == existing);
        Assert.Empty(tickets.OpenedTickets);
    }

    [Fact]
    public async Task New_Ticket_Opened_When_No_Open_Ticket()
    {
        var (uc, tickets, _) = Build(allow: true);
        var r = await uc.SendAsync(Tenant, Actor, "Yeni sual var burada");
        Assert.Equal(SupportChatOutcome.Ok, r.Outcome);
        Assert.Single(tickets.OpenedTickets);
    }

    [Fact]
    public async Task Rate_Limit_Blocks_Send_And_Prevents_Ticket_Creation()
    {
        var (uc, tickets, throttle) = Build(allow: true);
        throttle.LockedUntil = T0.AddMinutes(5);
        var r = await uc.SendAsync(Tenant, Actor, "Salam sual var burada");
        Assert.Equal(SupportChatOutcome.RateLimited, r.Outcome);
        Assert.Equal(T0.AddMinutes(5), r.LockedUntil);
        Assert.Empty(tickets.OpenedTickets);
        Assert.Empty(tickets.AppendedMessages);
        Assert.Equal(0, throttle.RegisterCount);
    }

    [Fact]
    public async Task Throttle_Counter_Only_Increments_On_Success()
    {
        var (uc, _, throttle) = Build(allow: true);
        await uc.SendAsync(Tenant, Actor, "x"); // qısa — invalid body, throttle sayğacı toxunmasın
        Assert.Equal(0, throttle.RegisterCount);
        await uc.SendAsync(Tenant, Actor, "Uzun mesaj var burada");
        Assert.Equal(1, throttle.RegisterCount);
    }

    [Fact]
    public async Task Sending_On_Non_Open_Thread_Reopens_It()
    {
        var (uc, tickets, _) = Build(allow: true);
        var tid = Guid.NewGuid();
        tickets.Existing[(Tenant, SupportChannel.Technical, Actor)] = tid;
        tickets.Threads[tid] = new SupportThread(tid, "s", SupportTicketStatus.Waiting, T0,
            new List<SupportMessage>(), SupportChannel.Technical, OpenedBy: Actor);
        await uc.SendAsync(Tenant, Actor, "Cavab yazıram indi");
        Assert.Contains(tickets.StatusChanges, s => s.Status == SupportTicketStatus.Open);
    }

    [Fact]
    public async Task Set_Status_On_Closed_To_Non_Open_Returns_InvalidState()
    {
        var (uc, tickets, _) = Build(allow: true);
        var tid = Guid.NewGuid();
        tickets.Threads[tid] = new SupportThread(tid, "s", SupportTicketStatus.Closed, T0,
            new List<SupportMessage>(), SupportChannel.Technical);
        var r = await uc.SetStatusAsync(Tenant, Actor, tid, SupportTicketStatus.Waiting);
        Assert.Equal(SupportChatOutcome.InvalidState, r.Outcome);
    }

    [Fact]
    public async Task Set_Status_Audited_When_Changed()
    {
        var (uc, tickets, _) = Build(allow: true, out StubAudit audit);
        var tid = Guid.NewGuid();
        tickets.Threads[tid] = new SupportThread(tid, "s", SupportTicketStatus.Open, T0,
            new List<SupportMessage>(), SupportChannel.Technical);
        await uc.SetStatusAsync(Tenant, Actor, tid, SupportTicketStatus.Resolved);
        Assert.Contains(audit.Written, w => w.Action.StartsWith("SUPPORT_TICKET_Resolved"));
    }

    // --------------- test infrastruktur ---------------

    private static (SupportChatUseCase, StubTicketRepo, StubThrottle) Build(bool allow)
    {
        return Build(allow, out _);
    }

    private static (SupportChatUseCase, StubTicketRepo, StubThrottle) Build(bool allow, out StubAudit audit)
    {
        var tickets = new StubTicketRepo();
        var throttle = new StubThrottle();
        audit = new StubAudit();
        var uc = new SupportChatUseCase(tickets, throttle, new StubClock(T0), new StubPerms(allow), audit);
        return (uc, tickets, throttle);
    }

    private sealed class StubTicketRepo : ISupportTicketRepository
    {
        public Dictionary<(Guid, SupportChannel, Guid), Guid> Existing { get; } = new();
        public Dictionary<Guid, SupportThread> Threads { get; } = new();
        public List<(Guid TicketId, string Subject)> OpenedTickets { get; } = new();
        public List<(Guid TicketId, Guid? SenderId)> AppendedMessages { get; } = new();
        public List<(Guid TicketId, SupportTicketStatus Status)> StatusChanges { get; } = new();
        public List<(Guid MessageId, string Reference, DateTimeOffset SentAt)> TelegramDeliveries { get; } = new();

        public Task RecordTelegramDeliveryAsync(TenantScope tenantScope, Guid messageId, string reference, DateTimeOffset sentAt, CancellationToken ct = default)
        {
            TelegramDeliveries.Add((messageId, reference, sentAt));
            return Task.CompletedTask;
        }

        public Task<Guid?> FindOpenTicketAsync(Guid t, SupportChannel c, Guid by, CancellationToken ct = default) =>
            Task.FromResult(Existing.TryGetValue((t, c, by), out var id) ? id : (Guid?)null);

        public Task OpenTicketAsync(Guid tid, Guid t, Guid by, string subject, SupportChannel c, bool urgent, DateTimeOffset at,
            Guid? fromStoreId, Guid? toStoreId, CancellationToken ct = default)
        {
            OpenedTickets.Add((tid, subject));
            Threads[tid] = new SupportThread(tid, subject, SupportTicketStatus.Open, at,
                new List<SupportMessage>(), c, OpenedBy: by, IsUrgent: urgent,
                FromStoreId: fromStoreId, ToStoreId: toStoreId);
            return Task.CompletedTask;
        }

        public Task<Guid?> FindOpenBranchTicketAsync(Guid tenantId, Guid fromStoreId, Guid toStoreId, CancellationToken ct = default)
            => Task.FromResult<Guid?>(null);

        public Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
            Guid? addedBy, DateTimeOffset at, CancellationToken ct = default) => Task.CompletedTask;

        public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default) =>
            Task.FromResult(Threads.TryGetValue(ticketId, out var th) ? th : null);

        public Task AppendMessageAsync(TenantScope tenantScope, Guid mid, Guid tid, Guid? sender, string body, bool fromDev, bool fromTg, DateTimeOffset at, CancellationToken ct = default)
        {
            AppendedMessages.Add((tid, sender));
            return Task.CompletedTask;
        }

        public Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default)
        {
            StatusChanges.Add((ticketId, status));
            if (Threads.TryGetValue(ticketId, out var th))
                Threads[ticketId] = th with { Status = status };
            return Task.CompletedTask;
        }

        public Task RaiseUrgencyAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubThrottle : ISupportThrottleRepository
    {
        public DateTimeOffset? LockedUntil { get; set; }
        public int RegisterCount { get; private set; }
        public Task<DateTimeOffset?> LockoutUntilAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult(LockedUntil);
        public Task RegisterMessageAsync(Guid t, Guid e, DateTimeOffset at, CancellationToken ct = default)
        { RegisterCount++; return Task.CompletedTask; }
    }

    private sealed class StubClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        public StubClock(DateTimeOffset t) => _t = t;
        public Task<(DateTimeOffset, TimeTrustLevel)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, TimeTrustLevel.ServerVerified));
    }

    private sealed class StubPerms : IPermissionService
    {
        private readonly bool _allow;
        public StubPerms(bool a) => _allow = a;
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(_allow);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubAudit : IAuditLog
    {
        public List<(string Action, Guid? Subject)> Written { get; } = new();
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default)
        { Written.Add((a, s)); return Task.CompletedTask; }
    }
}
