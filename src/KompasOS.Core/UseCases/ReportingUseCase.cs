using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.Domain.ValueObjects;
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
    private readonly IFineRepository _fines;

    /// <param name="fines"><b>Məcburi asılılıq</b> (opsional <c>null</c> DEYİL):
    /// <see cref="MarkExportedAsync"/> ixrac işarəsini DB-yə yazır. Opsional olsaydı,
    /// qoşulmayan qurulmada işarələmə sükutla yaddaşda qalar və növbəti ay eyni cərimələr
    /// yenidən tutulardı — heç bir xəta vermədən.</param>
    public ReportingUseCase(IReportingLimits limits, IAuditLog audit, IServerClock clock, IFineRepository fines)
    {
        _limits = limits;
        _audit = audit;
        _clock = clock;
        _fines = fines ?? throw new ArgumentNullException(nameof(fines));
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

    /// <param name="sharePolicy">Sahibkar payı bölgüsü. <c>null</c> → tenant-in Root
    /// parametrindən (<c>FINE_OWNER_SHARE_PERCENT</c>) oxunur. Testlər və çağıranlar
    /// açıq siyasət ötürə bilər.</param>
    public async Task<BonusPenaltySelection> BuildBonusPenaltyAsync(
        Employee actor, IReadOnlyList<EmployeeSalesFacts> facts, IReadOnlyList<Fine> fines,
        FineSharePolicy? sharePolicy = null,
        CancellationToken ct = default)
    {
        await RequireExportPermissionAsync(actor, ct).ConfigureAwait(false);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        // Siyasət ötürülməyibsə tenant-in Root parametrindən oxunur. Actor-un tenant-i
        // istifadə olunur — hesabat onsuz da yalnız öz tenant-inin faktları üzərində qurulur.
        var share = sharePolicy ?? await LoadSharePolicyAsync(actor.TenantId, ct).ConfigureAwait(false);

        var included = new Dictionary<Guid, List<Fine>>();
        var deferred = new Dictionary<Guid, int>();
        var already = new Dictionary<Guid, int>();

        // MÜBAHİSƏLİ (etirazı qərarsız qalmış) cərimələr. Əvvəl bu sinif zəncirin HEÇ BİR
        // budağına düşmürdü: `IsExportable` `HasOpenAppeal`-də kəsir, `ExportedPeriod` NULL,
        // `IsAppealWindowOpen` isə pəncərə bitdiyi üçün false. Nəticədə cərimə hesabatdan
        // İZSİZ yox olurdu — nə tutulur, nə sayılır, nə də xəbərdarlıq verilir. Mühasib
        // faylda «Bağlı» görür, halbuki HR-də qərar gözləyən pul var.
        var disputed = new Dictionary<Guid, int>();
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
            else if (fine.HasOpenAppeal)
            {
                disputed[fine.EmployeeId] = disputed.GetValueOrDefault(fine.EmployeeId) + 1;
            }

            // Zəncirin sonunda `else` QƏSDƏN yoxdur: `Reversed` (0 AZN) sətirlər üçün
            // sayğac mənasızdır və altlıq onları onsuz da adlandırır.
        }

        var selection = new BonusPenaltySelection
        {
            AlreadyExportedPeriods = alreadyPeriods.ToList(),
            SharePolicy = share,
        };
        foreach (var fact in facts)
        {
            var employeeFines = included.GetValueOrDefault(fact.EmployeeId) ?? new List<Fine>();
            var total = new Money(employeeFines.Sum(f => f.Amount.Amount));

            // Bölgü SƏTİR CƏMİ üzərində aparılır, cərimə-cərimə YOX: hər cəriməni ayrıca
            // yuvarlaqlaşdırıb sonra toplasaq, 5 cəriməli sətirdə pay cəmi sətir cəmindən
            // 0.02 AZN sürüşə bilərdi və `SUM(K:K)+SUM(L:L) = SUM(G:G)` pozulardı.
            var ownerShare = share.OwnerShareOf(total);
            var remainder = total - ownerShare;

            selection.Rows.Add(new BonusPenaltyRow(
                fact.EmployeeId, fact.FullName, fact.StoreName,
                fact.GrossSales, fact.EarnedPoints,
                employeeFines.Count, total.Amount,
                OpenAppealCount: deferred.GetValueOrDefault(fact.EmployeeId),
                AlreadyExportedCount: already.GetValueOrDefault(fact.EmployeeId),
                OwnerSharePercent: share.OwnerSharePercent,
                OwnerShareAmount: ownerShare.Amount,
                RemainderAmount: remainder.Amount,
                DisputedFineCount: disputed.GetValueOrDefault(fact.EmployeeId)));
            selection.IncludedFines.AddRange(employeeFines);
        }
        selection.DeferredFineCount = deferred.Values.Sum();
        selection.AlreadyExportedCount = already.Values.Sum();
        selection.DisputedFineCount = disputed.Values.Sum();
        return selection;
    }

    /// <summary>
    /// Tenant-in <c>FINE_OWNER_SHARE_PERCENT</c> dəyərini siyasətə çevirir.
    /// UI-a da açıqdır: Root paneli və hesabat ekranı cari bölgünü göstərə bilsin.
    /// </summary>
    public async Task<FineSharePolicy> LoadSharePolicyAsync(Guid tenantId, CancellationToken ct = default)
    {
        var percent = await _limits.GetFineOwnerSharePercentAsync(tenantId, ct).ConfigureAwait(false);
        return FineSharePolicy.From(percent);
    }

    /// <summary>
    /// Fayl UĞURLA yazıldıqdan SONRA çağırılır. Ayrı metoddur — fayl yazma uğursuz olarsa
    /// cərimələr işarələnməməlidir (əks halda həmin dövrdə heç vaxt tutulmazdılar).
    ///
    /// <para>
    /// <b>BUG FIX — «İŞARƏLƏNDİ» YALNIZ YADDAŞDA İDİ:</b> əvvəl bu metod
    /// <see cref="Fine.MarkExported"/>-u çağırıb audit sətri yazır, LAKİN aqreqatı
    /// repozitoriyaya SAXLAMIRDI. Yəni <c>exported_period</c> obyekt zibilə gedənə qədər
    /// yaşayır, DB isə cəriməni hələ də «tutulmamış» görürdü — növbəti ayın hesabatı EYNİ
    /// cərimələri yenidən daxil edərdi (İKİQAT TUTMA), üstəlik audit-də «işarələndi» yazısı
    /// dururdu. Metodun adı ilə etdiyi iş uyğunsuz idi.
    /// </para>
    ///
    /// <para>
    /// <b>NİYƏ UI-DA YOX, BURADA:</b> saxlama çağıran tərəfə buraxılsaydı, hər yeni çağırış
    /// yeri (planlaşdırılmış işçi, Drive-a aylıq göndəriş, CLI ixracı) onu unuda bilərdi və
    /// unutma HEÇ BİR xəta vermədən ikiqat tutmaya çevrilərdi.
    /// </para>
    ///
    /// <para>
    /// <b>SIRA:</b> əvvəl DB-yə yazılır, sonra audit. Tərs olsaydı audit «tutuldu» deyər,
    /// DB isə yox — audit yalan olardı. Uğursuz sətirlər UDULMUR:
    /// <see cref="MarkExportedResult.NotPersisted"/>-də sayılır və çağıran onları
    /// istifadəçiyə göstərməlidir (həmin cərimələr növbəti hesabatda yenidən görünəcək —
    /// bu, təhlükəsiz istiqamətdir: ikiqat tutmadansa təkrar namizədlik).
    /// </para>
    /// </summary>
    /// <remarks>Wave 7 audit tenant izolyasiyası: <paramref name="tenantId"/> əlavə edildi —
    /// ixrac audit sətri əvvəl Root ilə (<c>tenant_id = NULL</c>) yazılırdı.</remarks>
    public async Task<MarkExportedResult> MarkExportedAsync(
        Guid tenantId, BonusPenaltySelection selection, string periodKey, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        var persisted = 0;
        var notPersisted = new List<Guid>();

        foreach (var fine in selection.IncludedFines)
        {
            try
            {
                // Aqreqat qaydası: `MarkExported` ixrac edilə bilməyən cəriməni rədd edir.
                // Bura yalnız `IsExportable` keçmiş sətirlər gəlir, lakin qapı ikinci qat olaraq qalır.
                // İşarələmə DƏ try-ın içindədir: yoxsa bir problemli sətir dövrəni yarıda kəsər və
                // ondan sonrakı cərimələr nə işarələnər, nə də hesabatda görünərdi.
                fine.MarkExported(periodKey, now);
                await _fines.SaveAsync(scope, fine, ct).ConfigureAwait(false);
                persisted++;
            }
            catch (Exception)
            {
                // Sükutla udulmur — sətir sayılır və nəticədə qaytarılır. İstisna yuxarı atsaydıq,
                // ondan ƏVVƏLKİ cərimələr artıq saxlanılmış, sonrakılar isə heç işlənməmiş
                // olardı və hansının hansı olduğu bilinməzdi.
                //
                // TƏHLÜKƏSİZ İSTİQAMƏT: yazılmayan cərimə DB-də `exported_period IS NULL` qalır,
                // yəni növbəti hesabatda YENİDƏN namizəd olur. İkiqat tutmadansa təkrar namizədlik
                // seçilir — birincisi işçinin cibindən pul aparır, ikincisi yalnız təkrar baxış tələb edir.
                notPersisted.Add(fine.Id);
            }
        }

        await _audit.WriteAsync(
            $"reporting.marked_exported:{periodKey}:{persisted}/{selection.IncludedFines.Count}" +
            (notPersisted.Count > 0 ? $":not_persisted={notPersisted.Count}" : string.Empty),
            subjectId: null, scope, ct).ConfigureAwait(false);

        return new MarkExportedResult(persisted, notPersisted);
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

    /// <summary>
    /// Etirazı QƏRARSIZ qalmış cərimələr — bu hesabatda tutulmur, LAKİN yox da olmur.
    /// Sıfırdan böyükdürsə <see cref="OverlapNoticeAz"/> bunu ayrıca cümlə ilə deyir.
    /// </summary>
    public int DisputedFineCount { get; set; }
    public IReadOnlyList<string> AlreadyExportedPeriods { get; set; } = Array.Empty<string>();

    /// <summary>Bu hesabatda tətbiq olunmuş sahibkar payı bölgüsü — Excel altlığında
    /// göstərilir ki, faylı açan faizin nə olduğunu sənədin ÖZÜNDƏN görsün.</summary>
    public FineSharePolicy SharePolicy { get; set; } = FineSharePolicy.Disabled;

    /// <summary>Bütün işçilər üzrə sahibkar hesabına köçən yekun məbləğ.</summary>
    public decimal TotalOwnerShare => Rows.Sum(r => r.OwnerShareAmount);

    /// <summary>Bütün işçilər üzrə cərimələrin TAM yekunu (bölünməmiş).</summary>
    public decimal TotalFineAmount => Rows.Sum(r => r.TotalFineAmount);

    /// <summary>Üst-üstə düşmə barədə hazır Az cümləsi (yoxdursa <c>null</c>).</summary>
    public string? OverlapNoticeAz()
    {
        var parts = new List<string>();

        if (AlreadyExportedCount > 0)
            parts.Add($"{AlreadyExportedCount} cərimə bu aralığa düşür, lakin artıq əvvəlki dövr(lər)də " +
                      $"tutulub ({string.Join(", ", AlreadyExportedPeriods)}) — təkrar tutulmur.");

        // Mübahisəli sətirlər hesabatda GÖRÜNMƏLİDİR. Əvvəl onlar sükutla düşürdü və
        // mühasib «hamısı bağlıdır» qənaətinə gəlirdi — halbuki HR-də qərar gözləyən pul var.
        if (DisputedFineCount > 0)
            parts.Add($"{DisputedFineCount} cərimənin etirazı hələ qərarsızdır — bu hesabata " +
                      "DAXİL EDİLMİR və qərardan sonrakı dövrdə tutulacaq.");

        return parts.Count == 0 ? null : string.Join(" ", parts);
    }
}

/// <summary>
/// <see cref="ReportingUseCase.MarkExportedAsync"/> nəticəsi.
/// <para>
/// <b>NİYƏ SADƏCƏ <c>int</c> DEYİL:</b> köhnə imza yalnız «neçəsi işarələndi» qaytarırdı və
/// bazaya yazılmayan sətirlər görünmürdü. İstifadəçi «120 cərimə tutuldu» mesajını görüb
/// faylı mühasibə göndərərdi, halbuki bir neçəsi növbəti ay TƏKRAR görünəcəkdi.
/// </para>
/// </summary>
/// <param name="Persisted">DB-yə uğurla yazılmış cərimə sayı.</param>
/// <param name="NotPersisted">Yazılmayan cərimələrin ID-ləri — həmin sətirlər növbəti
/// hesabatda yenidən namizəd olacaq (təhlükəsiz istiqamət, lakin istifadəçiyə deyilməlidir).</param>
public sealed record MarkExportedResult(int Persisted, IReadOnlyList<Guid> NotPersisted)
{
    public bool IsComplete => NotPersisted.Count == 0;

    /// <summary>Natamam nəticə üçün hazır Az cümləsi (tam uğurda <c>null</c>).</summary>
    public string? WarningAz() => IsComplete
        ? null
        : $"{NotPersisted.Count} cərimənin ixrac işarəsi bazaya yazılmadı — həmin cərimələr " +
          "növbəti hesabatda YENİDƏN görünəcək. Log-a baxın.";
}

public interface IReportingLimits
{
    Task<int> GetMaxRangeDaysAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// <c>FINE_OWNER_SHARE_PERCENT</c> (0–100). Cərimə məbləğinin sahibkar hesabına
    /// köçən faizi — YALNIZ hesabat sütunlarını doldurur, heç bir pul hərəkətini
    /// dəyişmir (bax <see cref="FineSharePolicy"/>).
    /// <para>
    /// <b>Defolt implementasiya 0 qaytarır</b> — test/in-memory adapter-ləri override
    /// etməyə məcbur deyil. 0 burada FAIL-SILENT DEYİL, tam legitim biznes dəyəridir:
    /// «bölgü təyin edilməyib» halında hesabat payı 0, qalığı tam məbləğ göstərir və
    /// heç bir məlumat itmir. Real adapter (<c>SystemLimitsReportingLimits</c>) override edir.
    /// </para>
    /// </summary>
    Task<decimal> GetFineOwnerSharePercentAsync(Guid tenantId, CancellationToken ct = default)
        => Task.FromResult(0m);
}
