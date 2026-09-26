using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Notifications;

/// <summary>
/// Domen hadisələrini «Bildirişlər» qutusuna çevirir.
///
/// <para>
/// <b>Niyə yazıldı (canlı QA, 2026-09-26):</b> layihədə <see cref="IDomainEventHandler{T}"/>
/// implementasiyası ÜMUMİYYƏTLƏ yox idi — elan, tapşırıq, məzuniyyət qərarı, köçürmə,
/// cərimə: hamısı jurnalda <c>DOMAIN_EVENT_NO_HANDLER</c> kimi itirdi, zəng isə həmişə
/// boş idi. Sahib: «bildirişlər qisminə düşməyib heç yerdə».
/// </para>
///
/// <para>
/// <b>Kim nə alır — prinsip: GÖZLƏYƏN adam.</b> Qərar gözləyən işçi (məzuniyyət, köçürmə,
/// növbə dəyişmə, sübut) qərarı; iş verilən adam tapşırığı; sübut göndərilən adam sübutu;
/// cəriməsi nəşr olunan işçi cəriməni və etiraz müddətini. Aktor ÖZÜNƏ bildiriş almır
/// (menecer özünə tapşırıq yazanda, məsələn).
/// </para>
///
/// <para>
/// <b>Qəsdən bildirilməyənlər:</b> <c>FineIssuedEvent</c> — cərimə o an hələ icmaldadır,
/// işçiyə demək təsdiqlənməmiş cəriməni açmaq olardı (bildiriş nəşr anındadır,
/// <see cref="FinePublishedEvent"/>). Fasilə açılışı/qayıdışı — kamera nəzarətçisi onsuz da
/// növbəyə baxır, hər fasilə üçün zəng səs-küy olardı.
/// </para>
///
/// <para>
/// <b>Xəta siyasəti:</b> bildiriş əlavədir. İstisna dispatcher-ə qalxır, o isə onu
/// <c>DOMAIN_EVENT_HANDLER_FAILED</c> kimi jurnala yazır — qərar geri qaytarılmır.
/// </para>
/// </summary>
public sealed class DomainEventNotifications :
    IDomainEventHandler<Core.Domain.Announcements.AnnouncementBroadcastEvent>,
    IDomainEventHandler<Core.Domain.Tasks.TaskAssignedEvent>,
    IDomainEventHandler<Core.Domain.Tasks.TaskEvidenceSubmittedEvent>,
    IDomainEventHandler<Core.Domain.Tasks.TaskEvidenceReviewedEvent>,
    IDomainEventHandler<Core.Domain.Tasks.TaskDeadlineEscalatedEvent>,
    IDomainEventHandler<Core.Domain.AnnualLeave.AnnualLeaveDecidedEvent>,
    IDomainEventHandler<Core.Domain.Shifts.ShiftSwapDecidedEvent>,
    IDomainEventHandler<Core.Domain.Employees.TransferDecidedEvent>,
    IDomainEventHandler<FinePublishedEvent>,
    IDomainEventHandler<FineReversedEvent>
{
    internal const string CategoryAnnouncement = "ANNOUNCEMENT";
    internal const string CategoryTask = "TASK";
    internal const string CategoryLeave = "LEAVE";
    internal const string CategoryShiftSwap = "SHIFT_SWAP";
    internal const string CategoryTransfer = "TRANSFER";
    internal const string CategoryFine = "FINE";

    /// <summary>Elan mətni zəngdə qısaldılır — tam mətn kabinetdəki elan kartındadır.</summary>
    internal const int AnnouncementPreviewLength = 160;

    private readonly INotificationWriter _writer;
    private readonly ITaskRepository _tasks;
    private readonly IAnnouncementRepository _announcements;
    private readonly IEmployeeTransferRepository _transfers;
    private readonly IFineRepository _fines;
    private readonly ILogger<DomainEventNotifications> _log;

    public DomainEventNotifications(
        INotificationWriter writer,
        ITaskRepository tasks,
        IAnnouncementRepository announcements,
        IEmployeeTransferRepository transfers,
        IFineRepository fines,
        ILogger<DomainEventNotifications> log)
    {
        _writer = writer;
        _tasks = tasks;
        _announcements = announcements;
        _transfers = transfers;
        _fines = fines;
        _log = log;
    }

    // ─────────────────────────── elan ───────────────────────────

    public async Task HandleAsync(Core.Domain.Announcements.AnnouncementBroadcastEvent e, CancellationToken ct = default)
    {
        var announcement = await _announcements.GetByIdAsync(e.TenantId, e.AnnouncementId, ct).ConfigureAwait(false);
        if (announcement is null)
        {
            _log.LogWarning("NOTIFY_ANNOUNCEMENT_NOT_FOUND id={Id}", e.AnnouncementId);
            return;
        }

        var stores = announcement.Scope == AnnouncementScope.All ? null : announcement.TargetStoreIds;
        var count = await _writer.WriteToActiveEmployeesAsync(
            TenantScope.Create(e.TenantId), stores, exceptEmployeeId: e.CreatedBy,
            Announcement(announcement.TitleAz, announcement.Message), ct).ConfigureAwait(false);
        _log.LogInformation("NOTIFY_ANNOUNCEMENT id={Id} recipients={Count}", e.AnnouncementId, count);
    }

    internal static NotificationContent Announcement(string title, string message)
    {
        var body = (message ?? string.Empty).Trim();
        if (body.Length > AnnouncementPreviewLength) body = body[..AnnouncementPreviewLength].TrimEnd() + "…";
        return new NotificationContent(CategoryAnnouncement, $"Yeni elan: {title}", body);
    }

    // ─────────────────────────── tapşırıq ───────────────────────────

    public async Task HandleAsync(Core.Domain.Tasks.TaskAssignedEvent e, CancellationToken ct = default)
    {
        if (e.AssigneeId == e.AssignedBy) return;
        var title = await TaskTitleAsync(e.TenantId, e.TaskId, ct).ConfigureAwait(false);
        await NotifyAsync(e.TenantId, e.AssigneeId, TaskAssigned(title, e.Deadline), ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(Core.Domain.Tasks.TaskEvidenceSubmittedEvent e, CancellationToken ct = default)
    {
        var task = await _tasks.GetByIdAsync(e.TenantId, e.TaskId, ct).ConfigureAwait(false);
        if (task is null || task.AssignedBy == e.AssigneeId) return;
        await NotifyAsync(e.TenantId, task.AssignedBy, EvidenceSubmitted(task.Title), ct).ConfigureAwait(false);
    }

    public async Task HandleAsync(Core.Domain.Tasks.TaskEvidenceReviewedEvent e, CancellationToken ct = default)
    {
        var task = await _tasks.GetByIdAsync(e.TenantId, e.TaskId, ct).ConfigureAwait(false);
        if (task is null || task.AssigneeId == e.ReviewerId) return;
        await NotifyAsync(e.TenantId, task.AssigneeId, EvidenceReviewed(task.Title, e.Approved, e.Reason), ct)
            .ConfigureAwait(false);
    }

    public async Task HandleAsync(Core.Domain.Tasks.TaskDeadlineEscalatedEvent e, CancellationToken ct = default)
    {
        var title = await TaskTitleAsync(e.TenantId, e.TaskId, ct).ConfigureAwait(false);
        await NotifyAsync(e.TenantId, e.AssigneeId, TaskOverdue(title, e.OverdueMinutes, forAssignee: true), ct)
            .ConfigureAwait(false);
        if (e.AssignedBy != e.AssigneeId)
            await NotifyAsync(e.TenantId, e.AssignedBy, TaskOverdue(title, e.OverdueMinutes, forAssignee: false), ct)
                .ConfigureAwait(false);
    }

    private async Task<string> TaskTitleAsync(Guid tenantId, Guid taskId, CancellationToken ct)
    {
        var task = await _tasks.GetByIdAsync(tenantId, taskId, ct).ConfigureAwait(false);
        return task?.Title ?? "Tapşırıq";
    }

    internal static NotificationContent TaskAssigned(string title, DateTimeOffset deadline) =>
        new(CategoryTask, "Sizə yeni tapşırıq verildi",
            $"«{title}» — son tarix {Local(deadline)}.");

    internal static NotificationContent EvidenceSubmitted(string title) =>
        new(CategoryTask, "Sübut təsdiqinizi gözləyir",
            $"«{title}» tapşırığı üzrə icraçı sübut göndərdi.");

    internal static NotificationContent EvidenceReviewed(string title, bool approved, string? reason) =>
        approved
            ? new(CategoryTask, "Tapşırığınız təsdiqləndi", $"«{title}» — sübutunuz qəbul edildi.")
            : new(CategoryTask, "Sübutunuz rədd edildi",
                $"«{title}» — səbəb: {Reason(reason)}. Sübutu yenidən göndərin.");

    internal static NotificationContent TaskOverdue(string title, int overdueMinutes, bool forAssignee) =>
        new(CategoryTask, "Tapşırığın vaxtı keçib",
            forAssignee
                ? $"«{title}» — son tarixdən {Duration(overdueMinutes)} keçib."
                : $"Verdiyiniz «{title}» tapşırığı {Duration(overdueMinutes)} gecikir.");

    // ─────────────────────────── qərarlar ───────────────────────────

    public Task HandleAsync(Core.Domain.AnnualLeave.AnnualLeaveDecidedEvent e, CancellationToken ct = default) =>
        e.EmployeeId == e.ApproverId
            ? Task.CompletedTask
            : NotifyAsync(e.TenantId, e.EmployeeId, AnnualLeaveDecided(e.Approved, e.Reason, e.DeductedDays), ct);

    public Task HandleAsync(Core.Domain.Shifts.ShiftSwapDecidedEvent e, CancellationToken ct = default) =>
        e.EmployeeId == e.ApproverId
            ? Task.CompletedTask
            : NotifyAsync(e.TenantId, e.EmployeeId, ShiftSwapDecided(e.Approved, e.Reason), ct);

    public async Task HandleAsync(Core.Domain.Employees.TransferDecidedEvent e, CancellationToken ct = default)
    {
        // Hadisə işçini daşımır — sorğudan oxunur.
        var request = await _transfers.GetByIdAsync(e.TenantId, e.RequestId, ct).ConfigureAwait(false);
        if (request is null || request.EmployeeId == e.ApproverId) return;
        await NotifyAsync(e.TenantId, request.EmployeeId, TransferDecided(e.Approved, e.Reason), ct).ConfigureAwait(false);
    }

    internal static NotificationContent AnnualLeaveDecided(bool approved, string? reason, decimal? deductedDays) =>
        approved
            ? new(CategoryLeave, "İllik məzuniyyətiniz təsdiqləndi",
                deductedDays is decimal d
                    ? $"Balansınızdan {d.ToString("0.#", CultureInfo.InvariantCulture)} gün çıxıldı."
                    : "Sorğunuz təsdiqləndi.")
            : new(CategoryLeave, "İllik məzuniyyət sorğunuz rədd edildi", $"Səbəb: {Reason(reason)}.");

    internal static NotificationContent ShiftSwapDecided(bool approved, string? reason) =>
        approved
            ? new(CategoryShiftSwap, "Növbə dəyişməniz təsdiqləndi", "Yeni növbə cədvəlinizə baxın.")
            : new(CategoryShiftSwap, "Növbə dəyişmə sorğunuz rədd edildi", $"Səbəb: {Reason(reason)}.");

    internal static NotificationContent TransferDecided(bool approved, string? reason) =>
        approved
            ? new(CategoryTransfer, "Köçürmə sorğunuz təsdiqləndi", "Yeni filialınız təyin olundu.")
            : new(CategoryTransfer, "Köçürmə sorğunuz rədd edildi", $"Səbəb: {Reason(reason)}.");

    // ─────────────────────────── cərimə ───────────────────────────

    public Task HandleAsync(FinePublishedEvent e, CancellationToken ct = default) =>
        NotifyAsync(e.TenantId, e.EmployeeId, FinePublished(e.Amount, e.AppealWindowHours, e.AppealWindowClosesAt), ct);

    public async Task HandleAsync(FineReversedEvent e, CancellationToken ct = default)
    {
        var fine = await _fines.GetByIdAsync(TenantScope.Create(e.TenantId), e.FineId, ct).ConfigureAwait(false);
        // İcmalda silinən cərimə (heç vaxt nəşr olunmayıb) işçiyə heç vaxt görünməyib —
        // «ləğv edildi» bildirişi mövcud olmayan cəriməni açardı.
        if (fine is null || fine.PublishedAt is null) return;
        await NotifyAsync(e.TenantId, fine.EmployeeId, FineReversed(e.NewAmount), ct).ConfigureAwait(false);
    }

    internal static NotificationContent FinePublished(Money amount, int appealHours, DateTimeOffset closesAt) =>
        new(CategoryFine, $"Sizə cərimə yazıldı: {amount}",
            $"Razı deyilsinizsə {appealHours} saat ərzində (son: {Local(closesAt)}) Şəxsi kabinetdən etiraz edə bilərsiniz.");

    internal static NotificationContent FineReversed(Money newAmount) =>
        newAmount.Amount == 0m
            ? new(CategoryFine, "Cəriməniz ləğv edildi", "Cərimə tam ləğv olundu.")
            : new(CategoryFine, "Cəriməniz azaldıldı", $"Yeni məbləğ: {newAmount}.");

    // ─────────────────────────── köməkçilər ───────────────────────────

    private Task NotifyAsync(Guid tenantId, Guid recipientId, NotificationContent content, CancellationToken ct) =>
        _writer.WriteAsync(TenantScope.Create(tenantId), recipientId, content, ct);

    /// <summary>Göstəriş vaxtı — istifadəçinin saat qurşağında (biznes qərarı deyil, mətn).</summary>
    private static string Local(DateTimeOffset at) =>
        at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string Reason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? "göstərilməyib" : reason.Trim();

    private static string Duration(int minutes) =>
        minutes >= 60 ? $"{minutes / 60} saat {minutes % 60} dəq" : $"{minutes} dəq";
}
