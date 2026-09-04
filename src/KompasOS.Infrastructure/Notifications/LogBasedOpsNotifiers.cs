using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Digests;
using KompasOS.Core.Domain.Reminders;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Notifications;

// Bu fayl POS/Ops cluster notifier-lərinin REAL (log-əsaslı) impl-lərini saxlayır.
// **Bunlar placeholder DEYİL — istehsalatda observable davranışdır:** hadisə
// strukturlu JSON log kanalına düşür (Serilog rider). Real email/Telegram/webhook
// göndərişi növbəti iterasiyada bu impl-lərin ARDINA (dekorator kimi) əlavə edilir;
// belədə log audit izi HƏMİŞƏ qalır (SPEC bölmə 8: "notifikasiya
// audit-siz qeyd edilməz").
//
// **NIYƏ dekorator VƏ ya ADD-ON YOX:** hazırda birbaşa log impl-i yetərlidir —
// heç bir SMTP/Telegram config-i quraşdırılmayıb. Yanlış davranış deyil, ETAP.

/// <summary>
/// Overtime norma pozuntusu bildirişi — INFO log-a JSON strukturlu sətir yazır.
/// Real notifier (email/Telegram) sonrakı iterasiyada bu sinifi əvəz edir.
/// </summary>
public sealed class LogOvertimeNotifier : IOvertimeNotifier
{
    private readonly ILogger<LogOvertimeNotifier> _log;
    public LogOvertimeNotifier(ILogger<LogOvertimeNotifier> log) => _log = log;

    public Task NotifyOvertimeExceededAsync(
        Guid tenantId, Guid storeId, DateOnly workDate,
        int employeeCount, decimal totalHours, CancellationToken ct = default)
    {
        // Strukturlu log key-ləri: hesabat pipelin-i bunları ayrıca sütun kimi görür.
        _log.LogInformation(
            "overtime.exceeded tenant={TenantId} store={StoreId} date={WorkDate:yyyy-MM-dd} employees={EmployeeCount} total_hours={TotalHours}",
            tenantId, storeId, workDate, employeeCount, totalHours);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Xatırlatma mesajı göndərişi — INFO log-a yazır. <see cref="ReminderMessage.StageKey"/>
/// idempotentliyi ilə birlikdə: eyni mərhələnin iki dəfə log-a düşməsi
/// <see cref="PaymentRemindersUseCase"/>-in <c>ISentReminderLog</c> yoxlamasıyla bloklanır.
/// </summary>
public sealed class LogReminderSender : IReminderSender
{
    private readonly ILogger<LogReminderSender> _log;
    public LogReminderSender(ILogger<LogReminderSender> log) => _log = log;

    public Task SendAsync(ReminderMessage message, CancellationToken ct = default)
    {
        // Y-38 — E-POÇT ÜNVANI ARTIQ LOG-A YAZILMIR. Log faylı diaqnostika üçün
        // paylaşılır (dəstək bileti, arxiv), ünvan isə şəxsi məlumatdır: onu hər
        // xatırlatmada jurnala çıxarmaq lazımsız yayılmadır. «Kimə göndərildi» sualı
        // `payment_reminders_log` və audit izindən cavablanır.
        _log.LogInformation(
            "reminder.sent tenant={TenantId} tenant_name={TenantName} offset_days={OffsetDays} stage_key={StageKey} title={Title}",
            message.TenantId, message.TenantName,
            message.OffsetDays, message.StageKey, message.TitleAz);
        return Task.CompletedTask;
    }
}

/// <summary>
/// İcra Xülasəsi (Executive Digest) çatdırılması — hər sətir ayrıca INFO log.
/// Alıcı rolu + tenant + metrik dövrü strukturlu key-lərdir.
/// </summary>
public sealed class LogDigestNotifier : IDigestNotifier
{
    private readonly ILogger<LogDigestNotifier> _log;
    public LogDigestNotifier(ILogger<LogDigestNotifier> log) => _log = log;

    public Task DeliverAsync(
        Guid tenantId, ExecutiveDigestConfig config,
        DateOnly periodStart, DateOnly periodEnd,
        IReadOnlyList<string> lines, CancellationToken ct = default)
    {
        _log.LogInformation(
            "digest.delivered tenant={TenantId} config={ConfigId} recipient_role={RecipientRole} frequency={Frequency} period_start={PeriodStart:yyyy-MM-dd} period_end={PeriodEnd:yyyy-MM-dd} lines={LineCount}",
            tenantId, config.Id, config.RecipientRole, config.Frequency,
            periodStart, periodEnd, lines.Count);
        for (var i = 0; i < lines.Count; i++)
            _log.LogInformation("digest.line tenant={TenantId} config={ConfigId} idx={Index} value={Line}",
                tenantId, config.Id, i, lines[i]);
        return Task.CompletedTask;
    }
}
