using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Tasks;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Domen hadisələri «Bildirişlər»ə DÜŞÜR (canlı QA, 2026-09-26).
///
/// <para>
/// Əvvəl heç bir <c>IDomainEventHandler</c> yox idi — elan, tapşırıq, qərar, cərimə
/// hadisələri jurnalda <c>DOMAIN_EVENT_NO_HANDLER</c> kimi itirdi və zəng həmişə boş idi.
/// Burada hər hadisənin DOĞRU adama, doğru mətnlə getdiyi və getməməli olan halların
/// (aktor özü, nəşr olunmamış cərimə) sükutla keçildiyi yoxlanılır.
/// </para>
/// </summary>
public class DomainEventNotificationsTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Ceo = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Seller = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Manager = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Enza = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Genclik = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset T0 = new(2026, 9, 26, 12, 0, 0, TimeSpan.Zero);

    private sealed class Fixture
    {
        public RecordingWriter Writer { get; } = new();
        public Tasks Tasks { get; } = new();
        public Announcements Announcements { get; } = new();
        public Transfers Transfers { get; } = new();
        public InMemoryFineRepository Fines { get; } = new();

        public DomainEventNotifications Sut => new(
            Writer, Tasks, Announcements, Transfers, Fines, NullLogger<DomainEventNotifications>.Instance);
    }

    // ─── elan ───

    [Fact]
    public async Task A_company_wide_announcement_reaches_every_active_employee_but_its_author()
    {
        var f = new Fixture();
        var a = new Announcement(Guid.NewGuid(), Tenant, Ceo, "Bayram iş rejimi",
            "Sabah bütün filiallar 10:00-da açılır.", AnnouncementScope.All, Array.Empty<Guid>(), T0, T0);
        f.Announcements.Items[a.Id] = a;

        await f.Sut.HandleAsync(new AnnouncementBroadcastEvent(a.Id, Tenant, Ceo, AnnouncementScope.All, 0, T0));

        var bulk = Assert.Single(f.Writer.Bulk);
        Assert.Null(bulk.Stores);
        Assert.Equal(Ceo, bulk.Except);
        Assert.Contains("Bayram iş rejimi", bulk.Content.TitleAz, StringComparison.Ordinal);
        Assert.Contains("10:00", bulk.Content.BodyAz, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_store_announcement_reaches_only_those_stores()
    {
        var f = new Fixture();
        var a = new Announcement(Guid.NewGuid(), Tenant, Ceo, "Enza inventar",
            "Axşam inventar sayımı olacaq, hamı qalsın.", AnnouncementScope.StoreList, new[] { Enza }, T0, T0);
        f.Announcements.Items[a.Id] = a;

        await f.Sut.HandleAsync(new AnnouncementBroadcastEvent(a.Id, Tenant, Ceo, AnnouncementScope.StoreList, 1, T0));

        Assert.Equal(new[] { Enza }, Assert.Single(f.Writer.Bulk).Stores);
    }

    // ─── tapşırıq ───

    [Fact]
    public async Task An_assigned_task_notifies_the_assignee()
    {
        var f = new Fixture();
        var task = f.Tasks.Add(Manager, Seller, "Vitrini yenilə");

        await f.Sut.HandleAsync(new TaskAssignedEvent(task.Id, Tenant, Seller, Manager, task.Deadline, T0));

        var n = Assert.Single(f.Writer.Personal);
        Assert.Equal(Seller, n.Recipient);
        Assert.Contains("Vitrini yenilə", n.Content.BodyAz, StringComparison.Ordinal);
    }

    /// <summary>Menecer «avtomatik» seçəndə tapşırıq özünə düşür — özünə bildiriş göndərilmir.</summary>
    [Fact]
    public async Task A_task_you_gave_yourself_is_not_announced_to_you()
    {
        var f = new Fixture();
        var task = f.Tasks.Add(Manager, Manager, "Kassa zonasını təmizlə");

        await f.Sut.HandleAsync(new TaskAssignedEvent(task.Id, Tenant, Manager, Manager, task.Deadline, T0));

        Assert.Empty(f.Writer.Personal);
    }

    [Fact]
    public async Task Submitted_evidence_notifies_whoever_gave_the_task()
    {
        var f = new Fixture();
        var task = f.Tasks.Add(Manager, Seller, "Vitrini yenilə");

        await f.Sut.HandleAsync(new TaskEvidenceSubmittedEvent(task.Id, Tenant, Seller, 1, T0));

        Assert.Equal(Manager, Assert.Single(f.Writer.Personal).Recipient);
    }

    [Fact]
    public async Task A_rejection_tells_the_assignee_why()
    {
        var f = new Fixture();
        var task = f.Tasks.Add(Manager, Seller, "Vitrini yenilə");

        await f.Sut.HandleAsync(new TaskEvidenceReviewedEvent(task.Id, Tenant, Manager, false, "Şəkil bulanıqdır", T0));

        var n = Assert.Single(f.Writer.Personal);
        Assert.Equal(Seller, n.Recipient);
        Assert.Contains("Şəkil bulanıqdır", n.Content.BodyAz, StringComparison.Ordinal);
    }

    // ─── qərarlar ───

    [Fact]
    public async Task A_transfer_decision_reaches_the_employee_read_from_the_request()
    {
        var f = new Fixture();
        var req = new EmployeeTransferRequest(Guid.NewGuid(), Tenant, Seller, Enza, Genclik,
            "Evim Gəncliyə yaxındır, yol qısalır", Seller, T0);
        f.Transfers.Items[req.Id] = req;

        await f.Sut.HandleAsync(new TransferDecidedEvent(req.Id, Tenant, Manager, true, null, T0));

        var n = Assert.Single(f.Writer.Personal);
        Assert.Equal(Seller, n.Recipient);
        Assert.Contains("təsdiqləndi", n.Content.TitleAz, StringComparison.Ordinal);
    }

    // ─── cərimə ───

    [Fact]
    public async Task A_published_fine_tells_the_employee_the_amount_and_the_appeal_window()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new FinePublishedEvent(
            Guid.NewGuid(), Seller, Tenant, new Money(20m), 72, T0.AddHours(72), T0));

        var n = Assert.Single(f.Writer.Personal);
        Assert.Equal(Seller, n.Recipient);
        Assert.Contains(new Money(20m).ToString(), n.Content.TitleAz, StringComparison.Ordinal);
        Assert.Contains("72 saat", n.Content.BodyAz, StringComparison.Ordinal);
    }

    /// <summary>İcmalda silinən (heç vaxt nəşr olunmamış) cərimə işçiyə görünməyib — «ləğv
    /// edildi» bildirişi mövcud olmayan cəriməni açardı.</summary>
    [Fact]
    public async Task A_fine_discarded_in_review_is_never_announced()
    {
        var f = new Fixture();
        var fine = Fine.Issue(Guid.NewGuid(), Tenant, Seller, Enza, FineSource.AutoDelay, new Money(20m), T0,
            leaveRequestId: Guid.NewGuid());
        fine.DiscardInReview(Manager, T0.AddHours(1), "səhv yazılıb, gecikmə olmayıb");
        await ((IFineRepository)f.Fines).SaveAsync(TenantScope.Create(Tenant), fine);

        await f.Sut.HandleAsync(new FineReversedEvent(fine.Id, null, Manager, Money.Zero, Tenant, T0));

        Assert.Empty(f.Writer.Personal);
    }

    /// <summary>Fine.Publish hadisəsi — bildirişin mənbəyi. Əvvəl nəşr heç bir hadisə yaymırdı.</summary>
    [Fact]
    public void Publishing_a_fine_raises_the_event_the_notification_listens_to()
    {
        var fine = Fine.Issue(Guid.NewGuid(), Tenant, Seller, Enza, FineSource.AutoDelay, new Money(20m), T0,
            leaveRequestId: Guid.NewGuid());
        fine.CollectEvents();

        fine.Publish(Manager, T0.AddHours(1), appealWindowHours: 48);

        var e = Assert.IsType<FinePublishedEvent>(Assert.Single(fine.CollectEvents()));
        Assert.Equal(Seller, e.EmployeeId);
        Assert.Equal(48, e.AppealWindowHours);
        Assert.Equal(T0.AddHours(49), e.AppealWindowClosesAt);
    }

    // ─── yazan tərəfin SQL forması ───

    [Fact]
    public void The_bulk_insert_is_tenant_bound_and_targets_only_active_employees()
    {
        var sql = Regex.Replace(SupabaseNotificationWriter.InsertForActiveEmployeesSql, @"\s+", " ");

        Assert.Contains("FROM kompasos.employees e", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE e.tenant_id = @t", sql, StringComparison.Ordinal);
        Assert.Contains("AND e.is_active = TRUE", sql, StringComparison.Ordinal);
        Assert.Contains("(@allStores OR e.store_id = ANY(@stores))", sql, StringComparison.Ordinal);
        Assert.Contains("(@except::uuid IS NULL OR e.id <> @except)", sql, StringComparison.Ordinal);
        // created_at DB defoltudur — client vaxtı yazılmır (yalnız təkrar süzgəcində OXUNUR).
        Assert.DoesNotContain("created_at)", sql, StringComparison.Ordinal);
        Assert.DoesNotContain(", created_at", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Təsdiqləyən alıcılar canlı səlahiyyətdən, tenant daxilində, Root-suz və sorğu sahibi
    /// xaricində seçilir; mağaza pilləsi yalnız öz (və ya kamera təyinatı olan) filialı alır.
    /// </summary>
    [Fact]
    public void Approver_recipients_come_from_live_permissions_within_the_tenant_and_store_boundary()
    {
        var sql = Regex.Replace(SupabaseNotificationWriter.InsertForPermissionHoldersSql, @"\s+", " ");

        Assert.Contains("JOIN kompasos.v_effective_permissions ep ON ep.user_id = e.id AND ep.flag_code = @flag AND ep.is_granted", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE e.tenant_id = @t", sql, StringComparison.Ordinal);
        Assert.Contains("AND e.is_active = TRUE", sql, StringComparison.Ordinal);
        Assert.Contains("AND p.priority > 0", sql, StringComparison.Ordinal);
        Assert.Contains("(@subject::uuid IS NULL OR e.id <> @subject)", sql, StringComparison.Ordinal);
        Assert.Contains("p.is_store_tier OR p.is_camera_type OR p.priority >= 4", sql, StringComparison.Ordinal);
        Assert.Contains("kompasos.camera_operator_store_assignment", sql, StringComparison.Ordinal);
        Assert.Contains("WHERE s.id = @subject AND s.tenant_id = @t", sql, StringComparison.Ordinal);
    }

    /// <summary>Gündəlik bildiriş (ad günü) bir neçə kompüterdən yazılsa da alıcı başına bir dəfədir.</summary>
    [Fact]
    public void Daily_notifications_are_deduplicated_per_recipient_category_and_title()
    {
        foreach (var raw in new[] { SupabaseNotificationWriter.InsertOneSql, SupabaseNotificationWriter.InsertForActiveEmployeesSql })
        {
            var sql = Regex.Replace(raw, @"\s+", " ");
            Assert.Contains("@since::timestamptz IS NULL OR NOT EXISTS", sql, StringComparison.Ordinal);
            Assert.Contains("AND n.category = @category AND n.title_az = @title AND n.created_at >= @since", sql, StringComparison.Ordinal);
        }
    }

    // ─── sorğular → təsdiqləyənə (2026-09-27: «bütün bildirişlər işləməlidir») ───

    [Fact]
    public async Task An_annual_leave_request_reaches_whoever_can_decide_it_named_by_the_requester()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new Core.Domain.AnnualLeave.AnnualLeaveRequestedEvent(
            Guid.NewGuid(), Tenant, Seller, new DateOnly(2026, 10, 5), new DateOnly(2026, 10, 9), T0));

        var n = Assert.Single(f.Writer.Holders);
        Assert.Equal(Permission.CanManageLeaveBalances, n.Permission);
        Assert.Equal(Seller, n.Subject);
        Assert.Contains(NotificationContent.SubjectNameToken, n.Content.TitleAz, StringComparison.Ordinal);
        Assert.Contains("05.10.2026", n.Content.BodyAz, StringComparison.Ordinal);
        Assert.Empty(f.Writer.Personal);
    }

    [Fact]
    public async Task A_fine_appeal_reaches_the_appeal_deciders()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new FineAppealSubmittedEvent(
            Guid.NewGuid(), Guid.NewGuid(), Seller, "Kamera saatı geridə idi, gecikmə olmayıb", Tenant, T0));

        var n = Assert.Single(f.Writer.Holders);
        Assert.Equal(Permission.CanApproveLeaveAppeal, n.Permission);
        Assert.Equal(Seller, n.Subject);
        Assert.Contains("Kamera saatı", n.Content.BodyAz, StringComparison.Ordinal);
    }

    /// <summary>Kamera cavab vermədikdə qayıdışı ikili nəzarət sahibi təsdiqləyir — o, eskalasiya
    /// olunan filial üzrə xəbər tutmalıdır.</summary>
    [Fact]
    public async Task An_unanswered_return_escalates_to_dual_control_holders_of_that_store()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new Core.Domain.Leaves.LeaveVerificationTimeoutEscalatedEvent(
            Guid.NewGuid(), Tenant, Seller, Enza, 50, T0));

        var n = Assert.Single(f.Writer.Holders);
        Assert.Equal(Permission.CanApproveDualControlOverride, n.Permission);
        Assert.Equal(Enza, n.Store);
        Assert.Contains("50 dəq", n.Content.BodyAz, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Low_severity_exceptions_stay_in_the_inbox_high_ones_ring_the_bell()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new Core.Domain.Exceptions.ExceptionRaisedEvent(
            Guid.NewGuid(), Tenant, "RULE", Seller, Enza, Core.Domain.Exceptions.ExceptionSeverity.Medium, null, T0));
        Assert.Empty(f.Writer.Holders);

        await f.Sut.HandleAsync(new Core.Domain.Exceptions.ExceptionRaisedEvent(
            Guid.NewGuid(), Tenant, "RULE", Seller, Enza, Core.Domain.Exceptions.ExceptionSeverity.High, null, T0));
        Assert.Equal(Permission.CanViewExceptions, Assert.Single(f.Writer.Holders).Permission);
    }

    [Fact]
    public async Task A_small_time_override_does_not_ask_for_a_second_signature()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new Core.Domain.Leaves.ManualTimeOverrideEvent(
            Guid.NewGuid(), Tenant, Seller, Manager, T0, T0.AddMinutes(-3), -3, "saat fərqi", false, T0));

        Assert.Empty(f.Writer.Holders);
    }

    [Fact]
    public async Task An_unauthorized_absence_tells_the_employee_and_the_store_timekeeper()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new Core.Domain.Attendance.UnauthorizedAbsenceDetectedEvent(
            Guid.NewGuid(), Tenant, Seller, Enza, new DateOnly(2026, 9, 25), T0));

        Assert.Equal(Seller, Assert.Single(f.Writer.Personal).Recipient);
        var h = Assert.Single(f.Writer.Holders);
        Assert.Equal(Permission.CanFillDailyAttendance, h.Permission);
        Assert.Equal(Enza, h.Store);
    }

    // ─── etiraz qərarı ───

    /// <summary>Əvvəl rədd heç bir hadisə yaymırdı — işçi etirazının rədd edildiyini bilmirdi.</summary>
    [Fact]
    public async Task A_rejected_appeal_tells_the_employee_why()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new FineAppealDecidedEvent(Guid.NewGuid(), Guid.NewGuid(), Seller, Tenant, Manager,
            Approved: false, "Görüntüdə gecikmə aydın görünür", null, T0));

        var n = Assert.Single(f.Writer.Personal);
        Assert.Equal(Seller, n.Recipient);
        Assert.Contains("rədd", n.Content.TitleAz, StringComparison.Ordinal);
        Assert.Contains("Görüntüdə gecikmə", n.Content.BodyAz, StringComparison.Ordinal);
    }

    /// <summary>Etirazla ləğv — işçi etiraz qərarını alır; ikinci «ləğv edildi» zəngi təkrar olardı.</summary>
    [Fact]
    public async Task A_reversal_through_an_appeal_is_announced_once_by_the_appeal_decision()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new FineReversedEvent(Guid.NewGuid(), Guid.NewGuid(), Manager, Money.Zero, Tenant, T0));

        Assert.Empty(f.Writer.Personal);
    }

    [Fact]
    public void Deciding_an_appeal_raises_the_event_the_notification_listens_to()
    {
        var appeal = new FineAppeal(Guid.NewGuid(), Tenant, Guid.NewGuid(), Seller,
            "Kamera saatı geridə idi, gecikmə olmayıb", T0);
        appeal.CollectEvents();

        appeal.Reject(Manager, T0.AddHours(2), "Görüntüdə gecikmə aydın görünür");

        var e = Assert.IsType<FineAppealDecidedEvent>(Assert.Single(appeal.CollectEvents()));
        Assert.False(e.Approved);
        Assert.Equal(Seller, e.EmployeeId);
    }

    // ─── bayram ───

    [Fact]
    public async Task A_new_upcoming_holiday_reaches_everyone_but_the_person_who_added_it()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new HolidayAddedEvent(Tenant, new DateOnly(2026, 11, 9), "Dövlət Bayrağı Günü", Ceo, T0));

        var bulk = Assert.Single(f.Writer.Bulk);
        Assert.Null(bulk.Stores);
        Assert.Equal(Ceo, bulk.Except);
        Assert.Contains("Dövlət Bayrağı Günü", bulk.Content.TitleAz, StringComparison.Ordinal);
    }

    /// <summary>Keçmiş tarixin təqvimə əlavəsi arxiv düzəlişidir — xəbər deyil.</summary>
    [Fact]
    public async Task A_holiday_added_for_a_past_date_is_not_announced()
    {
        var f = new Fixture();

        await f.Sut.HandleAsync(new HolidayAddedEvent(Tenant, new DateOnly(2026, 3, 21), "Novruz", Ceo, T0));

        Assert.Empty(f.Writer.Bulk);
    }

    // ─── saxta portlar ───

    private sealed class RecordingWriter : INotificationWriter
    {
        public List<(Guid Recipient, NotificationContent Content, DateTimeOffset? Since)> Personal { get; } = new();
        public List<(IReadOnlyCollection<Guid>? Stores, Guid? Except, NotificationContent Content, DateTimeOffset? Since)> Bulk { get; } = new();
        public List<(Permission Permission, Guid? Subject, Guid? Store, NotificationContent Content)> Holders { get; } = new();

        public Task<int> WriteAsync(TenantScope scope, Guid recipientId, NotificationContent content,
            CancellationToken ct = default, DateTimeOffset? onceSince = null)
        {
            Assert.Equal(Tenant, scope.TenantId);
            Personal.Add((recipientId, content, onceSince));
            return Task.FromResult(1);
        }

        public Task<int> WriteToActiveEmployeesAsync(TenantScope scope, IReadOnlyCollection<Guid>? storeIds,
            Guid? exceptEmployeeId, NotificationContent content, CancellationToken ct = default,
            DateTimeOffset? onceSince = null)
        {
            Assert.Equal(Tenant, scope.TenantId);
            Bulk.Add((storeIds?.ToList(), exceptEmployeeId, content, onceSince));
            return Task.FromResult(1);
        }

        public Task<int> WriteToPermissionHoldersAsync(TenantScope scope, Permission permission,
            Guid? subjectEmployeeId, Guid? storeId, NotificationContent content, CancellationToken ct = default,
            DateTimeOffset? onceSince = null)
        {
            Assert.Equal(Tenant, scope.TenantId);
            Holders.Add((permission, subjectEmployeeId, storeId, content));
            return Task.FromResult(1);
        }
    }

    private sealed class Tasks : ITaskRepository
    {
        private readonly Dictionary<Guid, TaskItem> _items = new();

        public TaskItem Add(Guid assignedBy, Guid assignee, string title)
        {
            var t = new TaskItem(Guid.NewGuid(), Tenant, title, assignee, assignedBy, T0.AddDays(1), T0);
            _items[t.Id] = t;
            return t;
        }

        public Task<TaskItem?> GetByIdAsync(Guid tenantId, Guid taskId, CancellationToken ct = default) =>
            Task.FromResult(_items.TryGetValue(taskId, out var t) ? t : null);
        public Task<IReadOnlyList<TaskItem>> ListOverdueUnescalatedAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TaskItem>>(Array.Empty<TaskItem>());
        public Task SaveAsync(TaskItem task, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Announcements : IAnnouncementRepository
    {
        public Dictionary<Guid, Announcement> Items { get; } = new();

        public Task<Announcement?> GetByIdAsync(Guid tenantId, Guid announcementId, CancellationToken ct = default) =>
            Task.FromResult(Items.TryGetValue(announcementId, out var a) ? a : null);
        public Task<IReadOnlyList<Announcement>> ListActiveAsync(Guid tenantId, Guid? storeId, DateTimeOffset now,
            int visibilityDays, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(Items.Values.ToList());
        public Task SaveAsync(Announcement announcement, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<Announcement>> ListForManagementAsync(Guid tenantId, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(Items.Values.ToList());
        public Task<bool> SupportsDateRangeAsync(CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class Transfers : IEmployeeTransferRepository
    {
        public Dictionary<Guid, EmployeeTransferRequest> Items { get; } = new();

        public Task<EmployeeTransferRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default) =>
            Task.FromResult(Items.TryGetValue(requestId, out var r) ? r : null);
        public Task<EmployeeTransferRequest?> FindOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<EmployeeTransferRequest?>(null);
        public Task SaveAsync(EmployeeTransferRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }
}
