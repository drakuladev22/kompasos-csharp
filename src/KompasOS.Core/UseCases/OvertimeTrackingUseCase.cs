using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Overtime;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC v2 kompasos11.md Faza 6 — norma üstü iş saatlarının izlənməsi
/// (Python <c>overtime_tracking.py</c> köçürməsi).
/// <para>
/// <b>YAZMA ANI tabelin təsdiqi:</b> təsdiqdən əvvəl rəqəm hələ mübahisəlidir. Manual/planlaşdırılmış
/// çağırış <see cref="RecordForDayAsync"/>-dan gedir; oxu isə <see cref="OvertimeForPeriodAsync"/>-dur
/// (səlahiyyət yoxlanır).
/// </para>
/// <para>
/// <b>Həftəlik norma paylanır (SUM DEYİL, MAX):</b>
/// <c>daily_over = max(0, actual - daily_norm)</c>;
/// <c>weekly_share = max(0, week_over - already_attributed)</c>;
/// <c>overtime = max(daily_over, weekly_share)</c>. `max` (cəm yox) qəsdəndir — eyni saat iki sətirdə
/// hesablanmasın (bax Python modul başlığı).
/// </para>
/// </summary>
public sealed class OvertimeTrackingUseCase
{
    // ─────────────────────────────────────────────────────────────────────────
    // Y-33 — NORMALAR SİNİF SABİTİ DEYİL, ROOT PARAMETRİDİR.
    //
    // Əvvəl bu üç dəyər sinif sabiti idi və `ISystemLimits` asılılığı ÜMUMİYYƏTLƏ yox
    // idi: Root gündəlik normanı 7 saata endirəndə (qısaldılmış iş günü) kod hələ də
    // 8-dən sayırdı və HƏR İŞÇİDƏ GÜNDƏ 1 SAAT AŞIM İTİRDİ.
    //
    // Fallback dəyərləri artıq `DefaultLimits` cədvəlindən oxunur — əvvəl buradakı
    // `DefaultNotifyThresholdHours = 2m` həmin cədvəldəki `1.00` ilə ZİDD idi, yəni
    // «defolt» sualının iki cavabı var idi. Vahid mənbə: `DefaultLimits`
    // (o da Python `policies.py` DEFAULT_LIMITS-dən generasiya olunur).
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>Fallback — <c>DefaultLimits[OVERTIME_DAILY_NORM_HOURS]</c> (8.00).</summary>
    public static readonly decimal DefaultDailyNormHours =
        FallbackHours(SystemLimitKey.OvertimeDailyNormHours, 8m);

    /// <summary>Fallback — <c>DefaultLimits[OVERTIME_WEEKLY_NORM_HOURS]</c> (40.00).</summary>
    public static readonly decimal DefaultWeeklyNormHours =
        FallbackHours(SystemLimitKey.OvertimeWeeklyNormHours, 40m);

    /// <summary>Fallback — <c>DefaultLimits[OVERTIME_NOTIFY_THRESHOLD_HOURS]</c> (1.00).</summary>
    public static readonly decimal DefaultNotifyThresholdHours =
        FallbackHours(SystemLimitKey.OvertimeNotifyThresholdHours, 1m);

    private static decimal FallbackHours(SystemLimitKey key, decimal hardFallback) =>
        decimal.TryParse(DefaultLimits.Get(key), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
            ? v : hardFallback;

    private readonly IOvertimeLogRepository _log;
    private readonly IWorkedHoursProvider _worked;
    private readonly IOvertimeNotifier _notifier;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;
    private readonly ISystemLimits _limits;

    /// <param name="limits">
    /// <b>Y-33 — MƏCBURİDİR:</b> gündəlik/həftəlik norma və bildiriş həddi Root
    /// parametrləridir (<c>OVERTIME_*</c>). Opsional asılılıq «parametr təyin etdim, heç nə
    /// dəyişmədi» halını sükutla saxlayardı — bu isə birbaşa ödənilməyən aşım saatı deməkdir.
    /// </param>
    public OvertimeTrackingUseCase(
        IOvertimeLogRepository log, IWorkedHoursProvider worked,
        IOvertimeNotifier notifier, IPermissionService permissions,
        IServerClock clock, IAuditLog audit, ISystemLimits limits)
    {
        _log = log; _worked = worked; _notifier = notifier;
        _permissions = permissions; _clock = clock; _audit = audit;
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
    }

    /// <summary>Müsbət Root dəyəri, əks halda fallback. Sıfır/mənfi norma bütün iş vaxtını
    /// «aşım» sayardı — qüsurlu sətir hesabatı uydurma məbləğlə doldurmamalıdır.</summary>
    private async Task<decimal> LimitHoursAsync(
        TenantScope scope, SystemLimitKey key, decimal fallback, CancellationToken ct)
    {
        var value = await _limits.GetDecimalAsync(scope, key, ct).ConfigureAwait(false);
        return value > 0m ? value : fallback;
    }

    /// <summary>Bir mağazanın bir günü üçün aşımı hesablayır və UPSERT edir.
    /// İDEMPOTENTDİR: eyni tarixli təkrar çağırış öz keçmiş nəticəsini «artıq yazılmış»
    /// saymır (<c>except-self</c> filtri).</summary>
    public async Task<OvertimeDayReport> RecordForDayAsync(
        Guid tenantId, Guid storeId, DateOnly workDate,
        decimal? dailyNormHours = null,
        decimal? weeklyNormHours = null,
        decimal? notifyThresholdHours = null,
        CancellationToken ct = default)
    {
        // Y-33: açıq parametr yalnız ÇAĞIRANIN qəsdən verdiyi dəyərdir (məs. yenidən
        // hesablama/simulyasiya); verilmirsə tenant-ın Root parametri oxunur.
        var scope = TenantScope.Create(tenantId);
        var dailyNorm = dailyNormHours
            ?? await LimitHoursAsync(scope, SystemLimitKey.OvertimeDailyNormHours, DefaultDailyNormHours, ct).ConfigureAwait(false);
        var weeklyNorm = weeklyNormHours
            ?? await LimitHoursAsync(scope, SystemLimitKey.OvertimeWeeklyNormHours, DefaultWeeklyNormHours, ct).ConfigureAwait(false);
        var threshold = notifyThresholdHours
            ?? await LimitHoursAsync(scope, SystemLimitKey.OvertimeNotifyThresholdHours, DefaultNotifyThresholdHours, ct).ConfigureAwait(false);
        var (weekStart, weekEnd) = IsoWeekBounds(workDate);

        var records = new List<OvertimeRecord>();
        foreach (var span in await _worked.SpansForAsync(TenantScope.Create(tenantId), storeId, workDate, ct).ConfigureAwait(false))
        {
            if (!span.IsMeasurable) continue;

            var overtime = await HoursOverNormAsync(
                tenantId, span, dailyNorm, weeklyNorm, weekStart, weekEnd, ct).ConfigureAwait(false);

            var record = new OvertimeRecord(
                TenantId: tenantId,
                EmployeeId: span.EmployeeId,
                WorkDate: workDate,
                NormHours: dailyNorm,
                ActualHours: span.WorkedHours,
                HoursOverNorm: Round(overtime),
                Source: OvertimeSource.AutoAttendance);
            await _log.SaveAsync(TenantScope.Create(tenantId), record, ct).ConfigureAwait(false);
            records.Add(record);
        }

        var report = new OvertimeDayReport(tenantId, storeId, workDate, dailyNorm, weeklyNorm, records);
        var notified = await NotifyIfNeededAsync(report, threshold, ct).ConfigureAwait(false);
        return report with { Notified = notified };
    }

    public async Task<IReadOnlyList<OvertimeRecord>> OvertimeForPeriodAsync(
        Guid tenantId, Guid actorId, DateOnly start, DateOnly end,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanViewEmployeeReports, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("overtime.view.denied", actorId, auditScope, ct).ConfigureAwait(false);
            throw new UnauthorizedAccessException("«can_view_employee_reports» səlahiyyəti yoxdur.");
        }
        if (end < start) (start, end) = (end, start);
        return await _log.ListForPeriodAsync(TenantScope.Create(tenantId), start, end, ct).ConfigureAwait(false);
    }

    private async Task<decimal> HoursOverNormAsync(
        Guid tenantId, WorkedSpan span,
        decimal dailyNorm, decimal weeklyNorm,
        DateOnly weekStart, DateOnly weekEnd,
        CancellationToken ct)
    {
        var actual = span.WorkedHours;
        var dailyOver = Math.Max(0m, actual - dailyNorm);

        // HƏMİN GÜNÜN öz sətri kənarda saxlanılır (idempotentlik).
        var otherDays = (await _log.ListForEmployeePeriodAsync(TenantScope.Create(tenantId), span.EmployeeId, weekStart, weekEnd, ct).ConfigureAwait(false))
            .Where(r => r.WorkDate != span.WorkDate)
            .ToList();

        var weekActual = actual + otherDays.Sum(r => r.ActualHours);
        var alreadyAttributed = otherDays.Sum(r => r.HoursOverNorm);
        var weekOver = Math.Max(0m, weekActual - weeklyNorm);
        var weeklyShare = Math.Max(0m, weekOver - alreadyAttributed);

        return Math.Max(dailyOver, weeklyShare);
    }

    private async Task<bool> NotifyIfNeededAsync(OvertimeDayReport report, decimal threshold, CancellationToken ct)
    {
        var exceeded = report.Records.Where(r => r.HasOvertime && r.HoursOverNorm >= threshold).ToList();
        if (exceeded.Count == 0) return false;
        var total = Round(exceeded.Sum(r => r.HoursOverNorm));
        await _notifier.NotifyOvertimeExceededAsync(report.TenantId, report.StoreId, report.WorkDate,
            employeeCount: exceeded.Count, totalHours: total, ct).ConfigureAwait(false);
        return true;
    }

    private static decimal Round(decimal hours) => Math.Round(hours, 2, MidpointRounding.AwayFromZero);

    /// <summary>ISO həftə: Bazar ertəsi–Bazar (kompasos11.md §19 sərtləşdirilmiş konvensiyası).</summary>
    public static (DateOnly Start, DateOnly End) IsoWeekBounds(DateOnly day)
    {
        // DayOfWeek: Sunday=0, Monday=1,... — ISO-ya çevir (Monday=0..Sunday=6).
        var dow = day.DayOfWeek == DayOfWeek.Sunday ? 6 : (int)day.DayOfWeek - 1;
        var start = day.AddDays(-dow);
        return (start, start.AddDays(6));
    }
}

public sealed record OvertimeDayReport(
    Guid TenantId, Guid StoreId, DateOnly WorkDate,
    decimal DailyNormHours, decimal WeeklyNormHours,
    IReadOnlyList<OvertimeRecord> Records,
    bool Notified = false)
{
    public IEnumerable<OvertimeRecord> ExceededRecords => Records.Where(r => r.HasOvertime);
    public decimal TotalOverNorm => Records.Sum(r => r.HoursOverNorm);
}

/// <summary>Overtime log repository portu.
/// <remarks>Wave 10 B: köhnə imzalar [Obsolete] — TenantScope-a keç.</remarks></summary>
public interface IOvertimeLogRepository
{
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task SaveAsync(OvertimeRecord record, CancellationToken ct = default);
    Task SaveAsync(TenantScope tenantScope, OvertimeRecord record, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SaveAsync(record, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<OvertimeRecord>> ListForPeriodAsync(Guid tenantId, DateOnly start, DateOnly end, CancellationToken ct = default);
    Task<IReadOnlyList<OvertimeRecord>> ListForPeriodAsync(TenantScope tenantScope, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListForPeriodAsync(tenantScope?.TenantId ?? Guid.Empty, start, end, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<OvertimeRecord>> ListForEmployeePeriodAsync(Guid tenantId, Guid employeeId, DateOnly start, DateOnly end, CancellationToken ct = default);
    Task<IReadOnlyList<OvertimeRecord>> ListForEmployeePeriodAsync(TenantScope tenantScope, Guid employeeId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListForEmployeePeriodAsync(tenantScope?.TenantId ?? Guid.Empty, employeeId, start, end, ct);
#pragma warning restore CS0618
    }
}

/// <summary>Ölçülə bilən iş dövrü provayderi.
/// <remarks>Wave 10 B: köhnə imza [Obsolete] — TenantScope-a keç (bir mağaza müxtəlif
/// tenant-lərdə eyni id daşımasın deyə, RLS filtri lazımdır).</remarks></summary>
public interface IWorkedHoursProvider
{
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<WorkedSpan>> SpansForAsync(Guid storeId, DateOnly workDate, CancellationToken ct = default);
    Task<IReadOnlyList<WorkedSpan>> SpansForAsync(TenantScope tenantScope, Guid storeId, DateOnly workDate, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return SpansForAsync(storeId, workDate, ct);
#pragma warning restore CS0618
    }
}

public interface IOvertimeNotifier
{
    Task NotifyOvertimeExceededAsync(Guid tenantId, Guid storeId, DateOnly workDate,
        int employeeCount, decimal totalHours, CancellationToken ct = default);
}
