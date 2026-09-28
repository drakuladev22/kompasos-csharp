using System;
using System.Collections.Frozen;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Exceptions;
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
/// boş idi. Sahib: «bildirişlər qisminə düşməyib heç yerdə». 2026-09-27: «bütün
/// bildirişlər işləməlidir» — sorğular təsdiqləyənə, bayram hamıya, etiraz qərarı işçiyə.
/// </para>
///
/// <para>
/// <b>Kim nə alır — prinsip: GÖZLƏYƏN adam.</b>
/// <list type="bullet">
///   <item><b>Qərar gözləyən işçi</b> qərarı alır (məzuniyyət, köçürmə, növbə dəyişmə,
///   sübut, etiraz, səhər girişinin rəddi).</item>
///   <item><b>Qərar verə bilən adam</b> sorğunu alır (məzuniyyət/köçürmə/növbə/etiraz
///   sorğusu, kamera cavab vermədikdə qayıdış eskalasiyası). Alıcılar canlı səlahiyyətdəndir,
///   rol adından yox — bax <see cref="INotificationWriter.WriteToPermissionHoldersAsync"/>.</item>
///   <item><b>Hamı</b> — elan, bayram, yeniliklər (müəllif özündən başqa).</item>
/// </list>
/// Aktor ÖZÜNƏ bildiriş almır (menecer özünə tapşırıq yazanda, məsələn).
/// </para>
///
/// <para>
/// <b>Qəsdən bildirilməyənlər:</b> <c>FineIssuedEvent</c> — cərimə o an hələ icmaldadır,
/// işçiyə demək təsdiqlənməmiş cəriməni açmaq olardı (bildiriş nəşr anındadır,
/// <see cref="FinePublishedEvent"/>). Fasilə açılışı/qayıdışı və səhər girişi sorğusu —
/// kamera nəzarətçisi onsuz da canlı növbəyə baxır, hər fasilə üçün zəng səs-küy olardı
/// (kamera CAVAB VERMƏYƏNDƏ isə eskalasiya bildirişi gedir). Aşağı/orta ciddiyyətli istisnalar —
/// gündəlik qayda onları hər işçi üçün yaradır, zəng istisna qutusunun dublikatına çevrilərdi.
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
    IDomainEventHandler<Core.Domain.AnnualLeave.AnnualLeaveRequestedEvent>,
    IDomainEventHandler<Core.Domain.AnnualLeave.AnnualLeaveDecidedEvent>,
    IDomainEventHandler<Core.Domain.AnnualLeave.AnnualLeaveCancelledEvent>,
    IDomainEventHandler<Core.Domain.Shifts.ShiftSwapRequestedEvent>,
    IDomainEventHandler<Core.Domain.Shifts.ShiftSwapDecidedEvent>,
    IDomainEventHandler<Core.Domain.Employees.TransferRequestedEvent>,
    IDomainEventHandler<Core.Domain.Employees.TransferDecidedEvent>,
    IDomainEventHandler<FinePublishedEvent>,
    IDomainEventHandler<FineReversedEvent>,
    IDomainEventHandler<FineAppealSubmittedEvent>,
    IDomainEventHandler<FineAppealDecidedEvent>,
    IDomainEventHandler<Core.Domain.Leaves.LeaveVerificationTimeoutEscalatedEvent>,
    IDomainEventHandler<Core.Domain.Leaves.ManualTimeOverrideEvent>,
    IDomainEventHandler<Core.Domain.Attendance.MorningCheckInRejectedEvent>,
    IDomainEventHandler<Core.Domain.Attendance.UnauthorizedAbsenceDetectedEvent>,
    IDomainEventHandler<ExceptionRaisedEvent>,
    IDomainEventHandler<Core.Domain.BreakGlass.BreakGlassRequestedEvent>,
    IDomainEventHandler<Core.Domain.OpenShifts.OpenShiftPostedEvent>,
    IDomainEventHandler<Core.Domain.OpenShifts.OpenShiftClaimedEvent>,
    IDomainEventHandler<Core.Domain.Performance.PerformanceReviewRecordedEvent>,
    IDomainEventHandler<Core.Domain.WhatsNew.WhatsNewPublishedEvent>,
    IDomainEventHandler<HolidayAddedEvent>,
    IDomainEventHandler<Core.Domain.Rewards.RewardRequestedEvent>,
    IDomainEventHandler<Core.Domain.Rewards.RewardRedemptionDecidedEvent>,
    IDomainEventHandler<Core.Domain.SalesPoints.MonthlySalesPointsAwardedEvent>
{
    internal const string CategoryAnnouncement = "ANNOUNCEMENT";
    internal const string CategoryTask = "TASK";
    internal const string CategoryLeave = "LEAVE";
    internal const string CategoryShiftSwap = "SHIFT_SWAP";
    internal const string CategoryTransfer = "TRANSFER";
    internal const string CategoryFine = "FINE";
    internal const string CategoryAttendance = "ATTENDANCE";
    internal const string CategoryException = "EXCEPTION";
    internal const string CategorySecurity = "SECURITY";
    internal const string CategoryShift = "SHIFT";
    internal const string CategoryPerformance = "PERFORMANCE";
    internal const string CategoryWhatsNew = "WHATS_NEW";
    internal const string CategoryHoliday = "HOLIDAY";
    internal const string CategoryBirthday = "BIRTHDAY";
    internal const string CategoryReward = "REWARD";

    /// <summary>
    /// QƏSDƏN bildirilməyən hadisələr (səbəbi sinif başlığında: cərimə icmalda, fasilə axını kamera
    /// növbəsində görünür). Dispatcher bunlar üçün <c>DOMAIN_EVENT_NO_HANDLER</c> XƏBƏRDARLIĞI
    /// yazmır — canlı QA (2026-09-28) jurnalında hər fasilə üç xəbərdarlıq yaradırdı və həqiqi
    /// «emalçı qeydiyyatı unudulub» siqnalı bu səs-küyün içində itirdi. Siyahı bağlıdır: yeni
    /// hadisə bura yalnız «işçiyə/təsdiqləyənə demək səhv olardı» qərarı ilə düşür.
    /// </summary>
    internal static readonly System.Collections.Frozen.FrozenSet<Type> IntentionallySilent = new[]
    {
        typeof(FineIssuedEvent),
        typeof(Core.Domain.Leaves.LeaveRequestedEvent),
        typeof(Core.Domain.Leaves.LeaveReturnClaimedEvent),
        typeof(Core.Domain.Leaves.LeaveVerifiedEvent),
        typeof(Core.Domain.Attendance.MorningCheckInRequestedEvent),
    }.ToFrozenSet(System.Collections.Generic.EqualityComparer<Type>.Default);

    /// <summary>Elan mətni zəngdə qısaldılır — tam mətn kabinetdəki elan kartındadır.</summary>
    internal const int AnnouncementPreviewLength = 160;

    /// <summary>İşçinin mətni (səbəb, izah) zəngdə qısaldılır — tam mətn müvafiq ekrandadır.</summary>
    internal const int ReasonPreviewLength = 120;

    private const string Subject = NotificationContent.SubjectNameToken;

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

    internal static NotificationContent Announcement(string title, string message) =>
        new(CategoryAnnouncement, $"Yeni elan: {title}", Preview(message, AnnouncementPreviewLength));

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

    // ─────────────────────────── sorğular → təsdiqləyənə ───────────────────────────

    public Task HandleAsync(Core.Domain.AnnualLeave.AnnualLeaveRequestedEvent e, CancellationToken ct = default) =>
        NotifyApproversAsync(e.TenantId, Permission.CanManageLeaveBalances, e.EmployeeId, storeId: null,
            AnnualLeaveRequested(e.StartDate, e.EndDate), ct);

    public Task HandleAsync(Core.Domain.Shifts.ShiftSwapRequestedEvent e, CancellationToken ct = default) =>
        NotifyApproversAsync(e.TenantId, Permission.CanApproveShiftSwap, e.EmployeeId, storeId: null,
            ShiftSwapRequested(e.TargetDate, e.Reason), ct);

    /// <summary>Filial köçürmənin GETDİYİ filialdır — sorğu işçinin hazırkı filialında qərarlaşır.</summary>
    public Task HandleAsync(Core.Domain.Employees.TransferRequestedEvent e, CancellationToken ct = default) =>
        NotifyApproversAsync(e.TenantId, Permission.CanApproveTransferRequest, e.EmployeeId, e.FromStoreId,
            TransferRequested(e.Reason), ct);

    public Task HandleAsync(FineAppealSubmittedEvent e, CancellationToken ct = default) =>
        NotifyApproversAsync(e.TenantId, Permission.CanApproveLeaveAppeal, e.EmployeeId, storeId: null,
            AppealSubmitted(e.Reason), ct);

    /// <summary>
    /// Kamera nəzarətçisi qayıdışı vaxtında təsdiqləmədi — işçinin icazəsi açıq qalır (nə yeni
    /// icazə aça, nə şifti bağlaya bilir). Eskalasiyadan sonra qərarı ikili nəzarət sahibi verir
    /// (<c>LeaveVerificationUseCase</c> → <c>allowTimeoutOverride</c>), ona görə bildiriş ona gedir.
    /// </summary>
    public Task HandleAsync(Core.Domain.Leaves.LeaveVerificationTimeoutEscalatedEvent e, CancellationToken ct = default) =>
        NotifyApproversAsync(e.TenantId, Permission.CanApproveDualControlOverride, e.EmployeeId, e.StoreId,
            ReturnVerificationEscalated(e.WaitingMinutes), ct);

    /// <summary>Böyük vaxt düzəlişi ikinci imza gözləyir — yalnız həmin halda bildirilir.</summary>
    public Task HandleAsync(Core.Domain.Leaves.ManualTimeOverrideEvent e, CancellationToken ct = default) =>
        e.RequiresDualControl
            ? NotifyApproversAsync(e.TenantId, Permission.CanApproveDualControlOverride, e.EmployeeId, storeId: null,
                DualControlRequested(e.DeltaMinutes), ct)
            : Task.CompletedTask;

    /// <summary>
    /// Yalnız YÜKSƏK və KRİTİK ciddiyyət: gündəlik qaydalar aşağı ciddiyyətli tapıntını hər
    /// işçi üçün yaradır — hamısı zəngə düşsəydi zəng istisna qutusunun dublikatı olardı.
    /// </summary>
    public Task HandleAsync(ExceptionRaisedEvent e, CancellationToken ct = default) =>
        e.Severity >= ExceptionSeverity.High
            ? NotifyApproversAsync(e.TenantId, Permission.CanViewExceptions, e.EmployeeId, e.StoreId,
                ExceptionRaised(e.Severity), ct)
            : Task.CompletedTask;

    public Task HandleAsync(Core.Domain.BreakGlass.BreakGlassRequestedEvent e, CancellationToken ct = default) =>
        NotifyApproversAsync(e.TenantId, Permission.CanApproveBreakGlass, e.RequestedBy, storeId: null,
            BreakGlassRequested(e.Reason, e.ApprovalExpiresAt), ct);

    public Task HandleAsync(Core.Domain.OpenShifts.OpenShiftClaimedEvent e, CancellationToken ct = default) =>
        NotifyApproversAsync(e.TenantId, Permission.CanManageShifts, e.EmployeeId, e.StoreId,
            OpenShiftClaimed(e.ShiftDate), ct);

    internal static NotificationContent AnnualLeaveRequested(DateOnly start, DateOnly end) =>
        new(CategoryLeave, $"İllik məzuniyyət sorğusu: {Subject}",
            $"{Day(start)} – {Day(end)}. Qərar üçün «İllik Məzuniyyət» bölməsinə keçin.");

    internal static NotificationContent ShiftSwapRequested(DateOnly targetDate, string reason) =>
        new(CategoryShiftSwap, $"Növbə dəyişmə sorğusu: {Subject}",
            $"{Day(targetDate)} — səbəb: {Preview(reason, ReasonPreviewLength)}. «Növbə Dəyişmə» bölməsinə baxın.");

    internal static NotificationContent TransferRequested(string reason) =>
        new(CategoryTransfer, $"Filial köçürmə sorğusu: {Subject}",
            $"Səbəb: {Preview(reason, ReasonPreviewLength)}. «Filial Köçürməsi» bölməsinə baxın.");

    internal static NotificationContent AppealSubmitted(string reason) =>
        new(CategoryFine, $"Cəriməyə etiraz: {Subject}",
            $"Səbəb: {Preview(reason, ReasonPreviewLength)}. «Cərimə İcmalı» bölməsində qərar verin.");

    internal static NotificationContent ReturnVerificationEscalated(int waitingMinutes) =>
        new(CategoryAttendance, $"Qayıdış təsdiq gözləyir: {Subject}",
            $"Kamera nəzarətçisi {Duration(waitingMinutes)} ərzində təsdiqləmədi. «Qayıdış Təsdiqi» bölməsindən siz təsdiqləyə bilərsiniz.");

    internal static NotificationContent DualControlRequested(int deltaMinutes) =>
        new(CategoryAttendance, $"Vaxt düzəlişi ikinci təsdiq gözləyir: {Subject}",
            $"Qayıdış vaxtı {Duration(Math.Abs(deltaMinutes))} dəyişdirilib. «Qayıdış Təsdiqi» bölməsinə baxın.");

    internal static NotificationContent ExceptionRaised(ExceptionSeverity severity) =>
        new(CategoryException,
            severity == ExceptionSeverity.Critical ? $"Kritik hal: {Subject}" : $"Diqqət tələb edən hal: {Subject}",
            "Ətraflı məlumat «İstisna Qutusu» bölməsindədir.");

    internal static NotificationContent BreakGlassRequested(string reason, DateTimeOffset expiresAt) =>
        new(CategorySecurity, $"Fövqəladə giriş sorğusu: {Subject}",
            $"Səbəb: {Preview(reason, ReasonPreviewLength)}. Təsdiq müddəti: {Local(expiresAt)}. «Fövqəladə Giriş» bölməsinə baxın.",
            IsCritical: true);

    internal static NotificationContent OpenShiftClaimed(DateOnly shiftDate) =>
        new(CategoryShift, $"Açıq növbə götürüldü: {Subject}", $"{Day(shiftDate)} növbəsi artıq boş deyil.");

    // ─────────────────────────── qərarlar → işçiyə ───────────────────────────

    public Task HandleAsync(Core.Domain.AnnualLeave.AnnualLeaveDecidedEvent e, CancellationToken ct = default) =>
        e.EmployeeId == e.ApproverId
            ? Task.CompletedTask
            : NotifyAsync(e.TenantId, e.EmployeeId, AnnualLeaveDecided(e.Approved, e.Reason, e.DeductedDays), ct);

    public Task HandleAsync(Core.Domain.AnnualLeave.AnnualLeaveCancelledEvent e, CancellationToken ct = default) =>
        e.EmployeeId == e.CancelledBy
            ? Task.CompletedTask
            : NotifyAsync(e.TenantId, e.EmployeeId, AnnualLeaveCancelled(e.RestoredDays), ct);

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

    public Task HandleAsync(Core.Domain.Attendance.MorningCheckInRejectedEvent e, CancellationToken ct = default) =>
        NotifyAsync(e.TenantId, e.EmployeeId, MorningCheckInRejected(e.Reason), ct);

    /// <summary>
    /// İşçi özü (səhvdirsə dərhal deyə bilsin) VƏ filialın tabelini dolduran şəxs (menecer) alır.
    /// </summary>
    public async Task HandleAsync(Core.Domain.Attendance.UnauthorizedAbsenceDetectedEvent e, CancellationToken ct = default)
    {
        await NotifyAsync(e.TenantId, e.EmployeeId, UnauthorizedAbsence(e.WorkDate), ct).ConfigureAwait(false);
        await NotifyApproversAsync(e.TenantId, Permission.CanFillDailyAttendance, e.EmployeeId, e.StoreId,
            UnauthorizedAbsenceForManager(e.WorkDate), ct).ConfigureAwait(false);
    }

    public Task HandleAsync(Core.Domain.Performance.PerformanceReviewRecordedEvent e, CancellationToken ct = default) =>
        e.EmployeeId == e.ReviewerId
            ? Task.CompletedTask
            : NotifyAsync(e.TenantId, e.EmployeeId, PerformanceReviewed(e.Period, e.OverallScore), ct);

    internal static NotificationContent AnnualLeaveDecided(bool approved, string? reason, decimal? deductedDays) =>
        approved
            ? new(CategoryLeave, "İllik məzuniyyətiniz təsdiqləndi",
                deductedDays is decimal d
                    ? $"Balansınızdan {Days(d)} gün çıxıldı."
                    : "Sorğunuz təsdiqləndi.")
            : new(CategoryLeave, "İllik məzuniyyət sorğunuz rədd edildi", $"Səbəb: {Reason(reason)}.");

    internal static NotificationContent AnnualLeaveCancelled(decimal restoredDays) =>
        new(CategoryLeave, "İllik məzuniyyətiniz ləğv edildi",
            restoredDays > 0m ? $"Balansınıza {Days(restoredDays)} gün qaytarıldı." : "Məzuniyyət qeydi ləğv olundu.");

    internal static NotificationContent ShiftSwapDecided(bool approved, string? reason) =>
        approved
            ? new(CategoryShiftSwap, "Növbə dəyişməniz təsdiqləndi", "Yeni növbə cədvəlinizə baxın.")
            : new(CategoryShiftSwap, "Növbə dəyişmə sorğunuz rədd edildi", $"Səbəb: {Reason(reason)}.");

    internal static NotificationContent TransferDecided(bool approved, string? reason) =>
        approved
            ? new(CategoryTransfer, "Köçürmə sorğunuz təsdiqləndi", "Yeni filialınız təyin olundu.")
            : new(CategoryTransfer, "Köçürmə sorğunuz rədd edildi", $"Səbəb: {Reason(reason)}.");

    internal static NotificationContent MorningCheckInRejected(string reason) =>
        new(CategoryAttendance, "Səhər girişiniz rədd edildi", $"Səbəb: {Reason(reason)}. Meneceriniz və ya HR ilə əlaqə saxlayın.");

    internal static NotificationContent UnauthorizedAbsence(DateOnly workDate) =>
        new(CategoryAttendance, "İcazəsiz qayıb qeydə alındı",
            $"{Day(workDate)} planlı iş gününüz üçün giriş qeydə alınmayıb. Səhvdirsə meneceriniz və ya HR ilə əlaqə saxlayın.");

    internal static NotificationContent UnauthorizedAbsenceForManager(DateOnly workDate) =>
        new(CategoryAttendance, $"İcazəsiz qayıb: {Subject}",
            $"{Day(workDate)} planlı iş günü üçün giriş qeydə alınmayıb. «Gündəlik Tabel» bölməsinə baxın.");

    internal static NotificationContent PerformanceReviewed(string period, decimal score) =>
        new(CategoryPerformance, "Performans qiymətləndirməniz hazırdır",
            $"Dövr: {period}. Ümumi bal: {score.ToString("0.##", CultureInfo.InvariantCulture)}.");

    // ─────────────────────────── cərimə ───────────────────────────

    public Task HandleAsync(FinePublishedEvent e, CancellationToken ct = default) =>
        NotifyAsync(e.TenantId, e.EmployeeId, FinePublished(e.Amount, e.AppealWindowHours, e.AppealWindowClosesAt), ct);

    public async Task HandleAsync(FineReversedEvent e, CancellationToken ct = default)
    {
        // Etiraz yolu ilə dəyişən cərimə barədə işçi ETİRAZ QƏRARI bildirişini alır
        // (<see cref="FineAppealDecidedEvent"/>) — ikinci «ləğv edildi» zəngi eyni xəbəri təkrarlardı.
        if (e.AppealId is not null) return;
        var fine = await _fines.GetByIdAsync(TenantScope.Create(e.TenantId), e.FineId, ct).ConfigureAwait(false);
        // İcmalda silinən cərimə (heç vaxt nəşr olunmayıb) işçiyə heç vaxt görünməyib —
        // «ləğv edildi» bildirişi mövcud olmayan cəriməni açardı.
        if (fine is null || fine.PublishedAt is null) return;
        await NotifyAsync(e.TenantId, fine.EmployeeId, FineReversed(e.NewAmount), ct).ConfigureAwait(false);
    }

    public Task HandleAsync(FineAppealDecidedEvent e, CancellationToken ct = default) =>
        NotifyAsync(e.TenantId, e.EmployeeId, AppealDecided(e.Approved, e.Note, e.NewAmount), ct);

    internal static NotificationContent FinePublished(Money amount, int appealHours, DateTimeOffset closesAt) =>
        new(CategoryFine, $"Sizə cərimə yazıldı: {amount}",
            $"Razı deyilsinizsə {appealHours} saat ərzində (son: {Local(closesAt)}) Şəxsi kabinetdən etiraz edə bilərsiniz.");

    internal static NotificationContent FineReversed(Money newAmount) =>
        newAmount.Amount == 0m
            ? new(CategoryFine, "Cəriməniz ləğv edildi", "Cərimə tam ləğv olundu.")
            : new(CategoryFine, "Cəriməniz azaldıldı", $"Yeni məbləğ: {newAmount}.");

    internal static NotificationContent AppealDecided(bool approved, string note, Money? newAmount) =>
        approved
            ? new(CategoryFine, "Etirazınız qəbul edildi",
                newAmount is Money m && m.Amount > 0m
                    ? $"Cərimə azaldıldı, yeni məbləğ: {m}. İzah: {Reason(note)}."
                    : $"Cərimə ləğv olundu. İzah: {Reason(note)}.")
            : new(CategoryFine, "Etirazınız rədd edildi", $"Cərimə qüvvədə qalır. Səbəb: {Reason(note)}.");

    // ─────────────────────────── xal və hədiyyə ───────────────────────────
    //
    // Sahibin təsviri (2026-09-28): «götürdükdən sonra CEO-ya və ya kim bu hədiyyə sistemi ilə
    // məşğuldursa ona bildiriş düşsün; satıcıya sadəcə «gözləyir», göndərilibsə «göndərildi»».
    // Alıcılar rol adından deyil, canlı `can_fulfil_rewards` səlahiyyətindən gəlir — Root flag-i
    // başqasına verəndə bildiriş də avtomatik ona gedir.

    public Task HandleAsync(Core.Domain.Rewards.RewardRequestedEvent e, CancellationToken ct = default) =>
        NotifyApproversAsync(e.TenantId, Permission.CanFulfilRewards, e.EmployeeId, storeId: null,
            RewardRequested(e.RewardName, e.Points), ct);

    public Task HandleAsync(Core.Domain.Rewards.RewardRedemptionDecidedEvent e, CancellationToken ct = default) =>
        NotifyAsync(e.TenantId, e.EmployeeId, RewardDecided(e.RewardName, e.Status, e.Reason), ct);

    public Task HandleAsync(Core.Domain.SalesPoints.MonthlySalesPointsAwardedEvent e, CancellationToken ct = default) =>
        NotifyAsync(e.TenantId, e.EmployeeId, MonthlyPointsAwarded(e.MonthStart, e.Points), ct);

    internal static NotificationContent RewardRequested(string rewardName, int points) =>
        new(CategoryReward, $"Hədiyyə sorğusu: {Subject}",
            $"«{Preview(rewardName, ReasonPreviewLength)}» ({points} xal). «Hədiyyə Sorğuları» bölməsinə keçin.");

    /// <summary>
    /// «Təsdiqləndi» ayrıca bildirilir: işçi «Gözləyir»dən sonra nəyinsə baş verdiyini bilməlidir,
    /// amma hədiyyə hələ yoldadır — mətn bunu «Göndərildi» ilə qarışdırmır.
    /// </summary>
    internal static NotificationContent RewardDecided(string rewardName, Core.Domain.Rewards.RedemptionStatus status, string? reason)
    {
        var name = Preview(rewardName, ReasonPreviewLength);
        return status switch
        {
            Core.Domain.Rewards.RedemptionStatus.Fulfilled =>
                new(CategoryReward, "Hədiyyəniz göndərildi", $"«{name}» göndərildi."),
            Core.Domain.Rewards.RedemptionStatus.Approved =>
                new(CategoryReward, "Hədiyyə sorğunuz təsdiqləndi", $"«{name}» hazırlanır — göndəriləndə xəbər veriləcək."),
            Core.Domain.Rewards.RedemptionStatus.Rejected =>
                new(CategoryReward, "Hədiyyə sorğunuz rədd edildi",
                    $"«{name}». Səbəb: {Reason(reason)}. Xallarınız geri qaytarıldı."),
            _ => new(CategoryReward, "Hədiyyə sorğunuz", $"«{name}» — vəziyyət dəyişdi."),
        };
    }

    internal static NotificationContent MonthlyPointsAwarded(DateOnly monthStart, int points) =>
        new(CategoryReward, $"+{points} xal",
            $"{Core.Domain.SalesPoints.MonthlySalesPoints.MonthLabel(monthStart)} satışlarınız üçün xal yazıldı. "
            + "Hədiyyə seçmək üçün Şəxsi kabinetə baxın.");

    // ─────────────────────────── hamıya ───────────────────────────

    public async Task HandleAsync(Core.Domain.OpenShifts.OpenShiftPostedEvent e, CancellationToken ct = default)
    {
        var count = await _writer.WriteToActiveEmployeesAsync(
            TenantScope.Create(e.TenantId), new[] { e.StoreId }, exceptEmployeeId: e.PostedBy,
            OpenShiftPosted(e.ShiftDate), ct).ConfigureAwait(false);
        _log.LogInformation("NOTIFY_OPEN_SHIFT id={Id} recipients={Count}", e.PostingId, count);
    }

    public async Task HandleAsync(Core.Domain.WhatsNew.WhatsNewPublishedEvent e, CancellationToken ct = default)
    {
        var count = await _writer.WriteToActiveEmployeesAsync(
            TenantScope.Create(e.TenantId), storeIds: null, exceptEmployeeId: e.PublishedBy,
            WhatsNewPublished(e.VersionLabel), ct).ConfigureAwait(false);
        _log.LogInformation("NOTIFY_WHATS_NEW id={Id} recipients={Count}", e.EntryId, count);
    }

    /// <summary>
    /// Keçmiş tarixə əlavə (arxivin düzəldilməsi) xəbər deyil — yalnız bu gün və ya gələcək.
    /// «Bu gün» hadisənin SERVER vaxtının yerli təqvim günüdür (use-case onu
    /// <see cref="IServerClock"/>-dan götürür).
    /// </summary>
    public async Task HandleAsync(HolidayAddedEvent e, CancellationToken ct = default)
    {
        if (e.Date < DateOnly.FromDateTime(e.OccurredAt.ToLocalTime().DateTime)) return;
        var count = await _writer.WriteToActiveEmployeesAsync(
            TenantScope.Create(e.TenantId), storeIds: null, exceptEmployeeId: e.AddedBy,
            HolidayAdded(e.TitleAz, e.Date), ct).ConfigureAwait(false);
        _log.LogInformation("NOTIFY_HOLIDAY_ADDED date={Date} recipients={Count}", e.Date, count);
    }

    internal static NotificationContent OpenShiftPosted(DateOnly shiftDate) =>
        new(CategoryShift, $"Açıq növbə: {Day(shiftDate)}",
            "Filialınızda boş növbə var — Şəxsi kabinetdən götürə bilərsiniz.");

    internal static NotificationContent WhatsNewPublished(string versionLabel) =>
        new(CategoryWhatsNew, $"Yeniliklər: {versionLabel}", "Proqramda nəyin dəyişdiyini «Yeniliklər» bölməsində oxuyun.");

    internal static NotificationContent HolidayAdded(string title, DateOnly date) =>
        new(CategoryHoliday, $"Bayram günü: {title}", $"{Day(date)} bayram günü kimi təqvimə əlavə olundu.");

    internal static NotificationContent HolidayTomorrow(string title, DateOnly date) =>
        new(CategoryHoliday, $"Sabah bayramdır: {title}", $"{Day(date)} — {title}. Bayramınız mübarək!");

    internal static NotificationContent BirthdayForCelebrant(string fullName) =>
        new(CategoryBirthday, "Ad gününüz mübarək!", $"Hörmətli {fullName}, sizi ad gününüz münasibətilə təbrik edirik!");

    internal static NotificationContent BirthdayForColleagues(string fullName) =>
        new(CategoryBirthday, $"Bu gün ad günüdür: {fullName}", "Həmkarınızı təbrik etməyi unutmayın!");

    // ─────────────────────────── köməkçilər ───────────────────────────

    private Task NotifyAsync(Guid tenantId, Guid recipientId, NotificationContent content, CancellationToken ct) =>
        _writer.WriteAsync(TenantScope.Create(tenantId), recipientId, content, ct);

    private async Task NotifyApproversAsync(
        Guid tenantId, Permission permission, Guid? subjectEmployeeId, Guid? storeId,
        NotificationContent content, CancellationToken ct)
    {
        var count = await _writer.WriteToPermissionHoldersAsync(
            TenantScope.Create(tenantId), permission, subjectEmployeeId, storeId, content, ct).ConfigureAwait(false);
        // Sıfır alıcı adətən konfiqurasiya boşluğudur (flag heç kimdə yoxdur) — sorğu kimsəsiz qalır.
        if (count == 0)
            _log.LogWarning("NOTIFY_NO_APPROVER permission={Permission} category={Category}", permission, content.Category);
    }

    /// <summary>Göstəriş vaxtı — istifadəçinin saat qurşağında (biznes qərarı deyil, mətn).</summary>
    private static string Local(DateTimeOffset at) =>
        at.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string Day(DateOnly date) => date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private static string Days(decimal days) => days.ToString("0.#", CultureInfo.InvariantCulture);

    private static string Reason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? "göstərilməyib" : Preview(reason, ReasonPreviewLength);

    private static string Preview(string? text, int max)
    {
        var body = (text ?? string.Empty).Trim();
        return body.Length > max ? body[..max].TrimEnd() + "…" : body;
    }

    private static string Duration(int minutes) =>
        minutes >= 60 ? $"{minutes / 60} saat {minutes % 60} dəq" : $"{minutes} dəq";
}
