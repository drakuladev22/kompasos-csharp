using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 6 — İKİ AYRI Excel hesabatı (davamiyyət + premiya/cərimə).
/// Python <c>reporting.py::MonthlyReportUseCase</c> köçürməsi.
/// <para>
/// <b>NİYƏ İKİ FAYL:</b> hüquqi tələb. FAYL 1 fiks maaş (cərimə ilə əlaqəsi yox), FAYL 2
/// premiya (cərimə buradan kəsilir). Birləşsəydi, mühasib cəriməni maaşdan çıxara bilərdi.
/// </para>
/// <para>
/// <b>LOCK MEXANİZMİ (HÜQUQİ):</b> cərimə FAYL 2-yə YALNIZ (a) 72 saat pəncərəsi bağlıdır,
/// (b) statusu REVERSED deyil, (c) əvvəllər export olunmayıb. Qayda <see cref="Fine.IsExportable"/>-də
/// yaşayır — burada təkrar yazılmır.
/// </para>
/// <para>
/// <b>ÜST-ÜSTƏ DÜŞƏN ARALIQ:</b> `Fine.ExportedPeriod` dolu sətir sükutla atılmır — sayılır
/// (<see cref="BonusPenaltySelection.AlreadyExportedCount"/>) və hazır cümləyə
/// (<see cref="BonusPenaltySelection.OverlapNoticeAz"/>) çevrilir.
/// </para>
/// </summary>
public sealed class ReportingUseCase
{
    private readonly IReportingLimits _limits;
    private readonly IAuditLog _audit;
    private readonly IServerClock _clock;

    public ReportingUseCase(IReportingLimits limits, IAuditLog audit, IServerClock clock)
    {
        _limits = limits;
        _audit = audit;
        _clock = clock;
    }

    // ─────────────── dövr seçimi ───────────────

    /// <summary>Tam ay seçimi — MAKSİMUM ARALIQ HƏDDİ TƏTBİQ OLUNMUR (qəsdən: tam-ay yolu qapı deyil).</summary>
    public ReportRange ResolveMonth(int year, int month) => ReportRange.ForMonth(year, month);

    /// <summary>İxtiyari aralıq — Root həddi ilə. Hədd aşıldıqda AYRI istisna atılır.</summary>
    public async Task<ReportRange> ResolveRangeAsync(
        Guid tenantId, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        var range = new ReportRange(start, end);
        var maximum = await _limits.GetMaxRangeDaysAsync(tenantId, ct).ConfigureAwait(false);
        if (range.DayCount > maximum)
            throw new ReportRangeTooLongException(range.DayCount, maximum);
        return range;
    }

    // ─────────────── FAYL 1 ───────────────

    public async Task<IReadOnlyList<MonthlyAttendanceRow>> BuildMonthlyAttendanceRowsAsync(
        Employee actor, IReadOnlyList<EmployeeAttendanceFacts> facts, CancellationToken ct = default)
    {
        await RequireExportPermissionAsync(actor, ct).ConfigureAwait(false);
        return facts.Select(f => new MonthlyAttendanceRow(
            f.EmployeeId, f.FullName, f.StoreName, f.PositionName,
            f.NormWorkDays, f.ActualWorkedDays, f.OffDays, f.UnauthorizedAbsences)).ToList();
    }

    // ─────────────── FAYL 2 ───────────────

    public async Task<BonusPenaltySelection> BuildBonusPenaltyAsync(
        Employee actor, IReadOnlyList<EmployeeSalesFacts> facts, IReadOnlyList<Fine> fines,
        CancellationToken ct = default)
    {
        await RequireExportPermissionAsync(actor, ct).ConfigureAwait(false);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        var included = new Dictionary<Guid, List<Fine>>();
        var deferred = new Dictionary<Guid, int>();
        var already = new Dictionary<Guid, int>();
        var alreadyPeriods = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var fine in fines)
        {
            if (fine.IsExportable(now))
            {
                if (!included.TryGetValue(fine.EmployeeId, out var list))
                    included[fine.EmployeeId] = list = new List<Fine>();
                list.Add(fine);
            }
            else if (fine.ExportedPeriod is not null)
            {
                already[fine.EmployeeId] = already.GetValueOrDefault(fine.EmployeeId) + 1;
                alreadyPeriods.Add(fine.ExportedPeriod);
            }
            else if (fine.IsAppealWindowOpen(now))
            {
                deferred[fine.EmployeeId] = deferred.GetValueOrDefault(fine.EmployeeId) + 1;
            }
        }

        var selection = new BonusPenaltySelection { AlreadyExportedPeriods = alreadyPeriods.ToList() };
        foreach (var fact in facts)
        {
            var employeeFines = included.GetValueOrDefault(fact.EmployeeId) ?? new List<Fine>();
            var total = employeeFines.Sum(f => f.Amount.Amount);
            selection.Rows.Add(new BonusPenaltyRow(
                fact.EmployeeId, fact.FullName, fact.StoreName,
                fact.GrossSales, fact.EarnedPoints,
                employeeFines.Count, total,
                OpenAppealCount: deferred.GetValueOrDefault(fact.EmployeeId),
                AlreadyExportedCount: already.GetValueOrDefault(fact.EmployeeId)));
            selection.IncludedFines.AddRange(employeeFines);
        }
        selection.DeferredFineCount = deferred.Values.Sum();
        selection.AlreadyExportedCount = already.Values.Sum();
        return selection;
    }

    /// <summary>
    /// Fayl UĞURLA yazıldıqdan SONRA çağırılır. Ayrı metoddur — fayl yazma uğursuz olarsa
    /// cərimələr işarələnməməlidir (əks halda həmin dövrdə heç vaxt tutulmazdılar).
    /// </summary>
    public async Task<int> MarkExportedAsync(
        BonusPenaltySelection selection, string periodKey, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        int marked = 0;
        foreach (var fine in selection.IncludedFines)
        {
            fine.MarkExported(periodKey, now);
            marked++;
        }
        await _audit.WriteAsync($"reporting.marked_exported:{periodKey}:{marked}", subjectId: null, TenantScope.Root, ct)
            .ConfigureAwait(false);
        return marked;
    }

    // ─────────────── köməkçilər ───────────────

    private static Task RequireExportPermissionAsync(Employee actor, CancellationToken ct)
    {
        if (!actor.HasPermission(Permission.CanExportReports, DateTimeOffset.UtcNow))
            throw new UnauthorizedAccessException(
                "Hesabat çıxarmaq üçün «can_export_reports» səlahiyyəti yoxdur.");
        return Task.CompletedTask;
    }
}

public sealed record EmployeeAttendanceFacts(
    Guid EmployeeId, string FullName, string StoreName, string PositionName,
    int NormWorkDays, int ActualWorkedDays, int OffDays, int UnauthorizedAbsences);

public sealed record EmployeeSalesFacts(
    Guid EmployeeId, string FullName, string StoreName,
    decimal GrossSales, int EarnedPoints);

/// <summary>
/// Hesablama nəticəsi. <see cref="IncludedFines"/> ayrıca qaytarılır ki, fayl UĞURLA
/// yazıldıqdan SONRA <see cref="Fine.MarkExported"/> çağırıla bilsin.
/// </summary>
public sealed class BonusPenaltySelection
{
    public List<BonusPenaltyRow> Rows { get; } = new();
    public List<Fine> IncludedFines { get; } = new();
    public int DeferredFineCount { get; set; }
    public int AlreadyExportedCount { get; set; }
    public IReadOnlyList<string> AlreadyExportedPeriods { get; set; } = Array.Empty<string>();

    /// <summary>Üst-üstə düşmə barədə hazır Az cümləsi (yoxdursa <c>null</c>).</summary>
    public string? OverlapNoticeAz()
    {
        if (AlreadyExportedCount <= 0) return null;
        return $"{AlreadyExportedCount} cərimə bu aralığa düşür, lakin artıq əvvəlki dövr(lər)də " +
               $"tutulub ({string.Join(", ", AlreadyExportedPeriods)}) — təkrar tutulmur.";
    }
}

public interface IReportingLimits
{
    Task<int> GetMaxRangeDaysAsync(Guid tenantId, CancellationToken ct = default);
}
