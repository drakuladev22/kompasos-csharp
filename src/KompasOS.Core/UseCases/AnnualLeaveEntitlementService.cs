using System;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Application.Shifts;   // IShiftPlanningRepository — Shift Matrix portu

namespace KompasOS.Core.Application.AnnualLeave;

/// <summary>
/// FAZA 6 / Y-28 — illik məzuniyyət hüququnun HESABLANMASI.
///
/// <para>
/// <b>Nə sınmışdı:</b> on <c>ANNUAL_LEAVE_*</c> Root parametrindən yalnız BİRİ
/// (<c>ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY</c>) oxunurdu. Baza haqq, staj əlavəsi, köçürmə
/// tavanı, «istifadə et ya itir» son tarixi, accrual ritmi/dərəcəsi və gün-sayma rejimi
/// heç bir kod tərəfindən oxunmurdu — Root panelində dəyişdirilməsi HEÇ NƏYƏ təsir etmirdi.
/// Bu sinif həmin doqquz parametri oxuyub <see cref="AnnualLeavePolicy"/>-yə ötürən yeganə
/// yerdir.
/// </para>
///
/// <para>
/// <b>Niyə ayrıca sinif, <see cref="AnnualLeaveUseCase"/>-in içi deyil:</b> use case bir
/// SORĞUnun vəziyyət keçidini idarə edir (submit/approve/reject/cancel); hüquq isə işçinin
/// İLLİK vəziyyətidir və sorğudan asılı olmadan lazımdır — kiosk balans kartı, HR icmalı və
/// il dönümü provisioning-i eyni hesablamanı istəyir. Use case-in içinə qoysaydıq, balans
/// göstərmək üçün sorğu vəziyyət maşınını çağırmaq lazım gələrdi.
/// </para>
/// </summary>
public sealed class AnnualLeaveEntitlementService
{
    private readonly ISystemLimits _limits;
    private readonly IEmployeeRepository _employees;
    private readonly IAnnualLeaveRepository _repo;
    private readonly IShiftPlanningRepository _shifts;
    private readonly IHolidayCalendar? _holidays;

    /// <param name="holidays">
    /// Rəsmi bayram təqvimi. <b>Opsionaldır və bu, bilərəkdən seçimdir</b> — digər
    /// asılılıqlardan fərqli olaraq (bax <see cref="AnnualLeaveUseCase"/> ctor şərhi)
    /// təqvimin YOXLUĞU hesablamanı SƏHV etmir, yalnız işçiyə bir az az əlverişli edir.
    /// Məcburi etsəydik, təqvim portu olmayan hər quraşdırmada məzuniyyət təsdiqi TAM
    /// dayanardı — qoruma öz istifadəçisini cəzalandırardı.
    /// </param>
    /// <param name="shifts">
    /// Shift Matrix — <c>WORKING_DAYS</c> rejimində istirahət günlərinin YEGANƏ mənbəyi.
    /// <b>Bayram təqvimindən fərqli olaraq MƏCBURİDİR:</b> təqvimin yoxluğu sayı yalnız bir
    /// az dəqiqsizləşdirir, matrisin yoxluğu isə onu tamamilə səhv edir (hər gün iş günü
    /// sayılardı). Səssiz şənbə/bazar fərziyyəsi qəsdən BURAXILMIR — pərakəndədə həftəsonu
    /// iş günüdür.
    /// </param>
    public AnnualLeaveEntitlementService(
        ISystemLimits limits, IEmployeeRepository employees, IAnnualLeaveRepository repo,
        IShiftPlanningRepository shifts,
        IHolidayCalendar? holidays = null)
    {
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _shifts = shifts ?? throw new ArgumentNullException(nameof(shifts));
        _holidays = holidays;
    }

    /// <summary>
    /// İşçinin <paramref name="year"/> ili üçün tam hüquq mənzərəsi.
    /// </summary>
    /// <param name="asOf">
    /// Hesablama anı — staj və accrual bu tarixə görə ölçülür. Keçmiş il üçün çağırılanda
    /// ilin son günü verilməlidir ki, tam il hesablansın.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// İşçi tapılmasa atılır — «baza haqq» qaytarmaq səssizcə YANLIŞ rəqəm verərdi
    /// (staj əlavəsi olan işçi az, olmayan çox alardı) və heç kim səhvi görməzdi.
    /// </exception>
    public async Task<AnnualLeaveEntitlement> ComputeAsync(
        TenantScope scope, Guid tenantId, Guid employeeId, int year, DateOnly asOf,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var employee = await _employees.GetByIdAsync(tenantId, employeeId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"İllik məzuniyyət hüququ hesablana bilmir: {employeeId} işçisi tapılmadı.");

        var settings = await LoadAsync(scope, ct).ConfigureAwait(false);

        // İşə qəbul tarixi bilinmirsə staj əlavəsi HESABLANMIR — naməlum tarixi «bu gün»
        // saymaq işçini 0 stajlı, «çox köhnə» saymaq isə maksimum bonuslu göstərərdi.
        // Hər ikisi uydurmadır; parametr oxunmayan hal kimi baza haqda qalırıq.
        var hireDate = employee.HireDate;

        // `asOf, asOf` DEYİL, `null`: köhnə forma «bu gün işə düşüb» mənasını verirdi və
        // proporsional bölgü əlavə olunandan sonra naməlum tarixli işçiyə cəmi bir neçə
        // gün haqq yazardı. `null` açıq şəkildə «məlum deyil» deməkdir.
        var entitled = AnnualLeavePolicy.EntitlementFor(
            settings.BaseDays, hireDate, asOf,
            settings.SeniorityPeriodYears, settings.SeniorityBonusDays, settings.SeniorityBonusMaxDays);

        var accrued = AnnualLeavePolicy.AccruedByDate(
            entitled, settings.AccrualPeriod, settings.AccrualRateDaysPerPeriod, year, asOf);

        var balance = await _repo.GetBalanceAsync(tenantId, employeeId, year, ct).ConfigureAwait(false);
        var carried = balance?.CarriedOverDays ?? 0m;
        var used = balance?.UsedDays ?? 0m;

        var deadline = AnnualLeavePolicy.CarryoverDeadline(
            year, settings.CarryoverDeadlineMonth, settings.CarryoverDeadlineDay);
        var carryUsable = AnnualLeavePolicy.CarryoverStillUsable(asOf, deadline);

        return new AnnualLeaveEntitlement(
            TenantId: tenantId,
            EmployeeId: employeeId,
            Year: year,
            AsOf: asOf,
            HireDate: hireDate,
            EntitledDays: entitled,
            AccruedDays: accrued,
            CarriedOverDays: carried,
            UsedDays: used,
            CarryoverCapDays: settings.CarryoverMaxDays,
            CarryoverDeadline: deadline,
            CarryoverStillUsable: carryUsable,
            AccrualPeriod: settings.AccrualPeriod,
            DayCountMode: settings.DayCountMode,
            BalanceRowExists: balance is not null);
    }

    /// <summary>
    /// İl dönümündə növbəti ilə KÖÇÜRÜLƏCƏK gün sayı: <paramref name="year"/> ilinin
    /// istifadə edilməmiş qalığı, <c>ANNUAL_LEAVE_CARRYOVER_MAX_DAYS</c> tavanı ilə kəsilmiş.
    /// <para>
    /// Balans sətri yoxdursa 0 qaytarılır — «hüquq yazılmayıb» ilə «hamısını istifadə edib»
    /// köçürmə baxımından eyni nəticə verir (köçürüləsi qalıq yoxdur), ona görə burada
    /// fərqləndirmə tələb olunmur.
    /// </para>
    /// </summary>
    public async Task<decimal> ComputeCarryOverAsync(
        TenantScope scope, Guid tenantId, Guid employeeId, int year, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var balance = await _repo.GetBalanceAsync(tenantId, employeeId, year, ct).ConfigureAwait(false);
        if (balance is null) return 0m;

        var cap = await _limits.GetDecimalAsync(scope, SystemLimitKey.AnnualLeaveCarryoverMaxDays, ct)
            .ConfigureAwait(false);

        // `RemainingDays` DEYİL: o, əvvəlki ildən gələn köçürməni də daşıyır və nəticədə
        // yanmalı günlər ildən-ilə dolanırdı (bax `OwnYearRemaining` şərhinə).
        var ownRemaining = AnnualLeavePolicy.OwnYearRemaining(
            balance.EntitledDays, balance.CarriedOverDays, balance.UsedDays);

        return AnnualLeavePolicy.CarryOver(ownRemaining, cap);
    }

    /// <summary>
    /// SPEC <c>expire_carryover</c> — son tarix keçibsə istifadə edilməmiş köçürməni yandırır.
    ///
    /// <para>
    /// <b>Son tarix hələ gəlməyibsə heç nə etmir</b> (0 qaytarır): erkən yandırma işçinin
    /// hüququnu vaxtından əvvəl silərdi. Son tarixin ÖZÜ daxildir — «31 martadək» 31 martı
    /// əhatə edir (<see cref="AnnualLeavePolicy.CarryoverStillUsable"/> ilə eyni qayda).
    /// </para>
    /// </summary>
    /// <returns>Köçürməsi kəsilən sətir sayı.</returns>
    public async Task<int> ExpireCarryoverAsync(
        TenantScope scope, Guid tenantId, int year, DateOnly asOf, CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var settings = await LoadAsync(scope, ct).ConfigureAwait(false);
        var deadline = AnnualLeavePolicy.CarryoverDeadline(
            year, settings.CarryoverDeadlineMonth, settings.CarryoverDeadlineDay);

        if (AnnualLeavePolicy.CarryoverStillUsable(asOf, deadline)) return 0;

        return await _repo.ExpireCarryoverAsync(tenantId, year, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// FAZA 6 — BALANS SƏTRİNİ AÇIR: haqq + əvvəlki ildən köçürmə.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <see cref="ComputeCarryOverAsync"/> hesablayırdı, lakin nəticəni
    /// HEÇ KİM yazmırdı — yəni il dönümündə istifadə edilməmiş günlər növbəti ilə
    /// KEÇMİRDİ. Əslində daha pisi: yeni ildə balans sətri ümümiyyətlə yaranmırdı və
    /// hər təsdiq «balans çatmır» ilə düşürdü.
    /// </para>
    ///
    /// <para>
    /// <b>Yalnız YOX olan sətri açır</b> — mövcud sətrin üstünə yazmır (repository
    /// <c>ON CONFLICT DO NOTHING</c> ilə). Bu, həm təkrar içranı təhlükəsiz edir, həm də
    /// HR-in əl ilə etdiyi düzəlişi qoruyur.
    /// </para>
    ///
    /// <para>
    /// <b>Yeni işçi üçün də işləyir:</b> il ortasında işə düşənin əvvəlki ildə sətri
    /// olmur → köçürmə 0, haqq isə stajına görə hesablanır.
    /// </para>
    /// </summary>
    /// <param name="asOf">
    /// Haqqın hesablandığı an. Cari il üçün ilin SON günü verilməlidir: haqq bütöv ilə
    /// aiddir, accrual isə ayrıca <see cref="ComputeAsync"/>-də dövr-dövr açılır.
    /// </param>
    public async Task<AnnualLeaveProvisionResult> ProvisionYearAsync(
        TenantScope scope, Guid tenantId, Guid employeeId, int year, DateOnly? hireDate,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var settings = await LoadAsync(scope, ct).ConfigureAwait(false);
        var asOf = new DateOnly(year, 12, 31);

        // Bax `ComputeAsync` — naməlum tarix `null` kimi ötürülür, uydurma gün kimi yox.
        var entitled = AnnualLeavePolicy.EntitlementFor(
            settings.BaseDays, hireDate, asOf,
            settings.SeniorityPeriodYears, settings.SeniorityBonusDays, settings.SeniorityBonusMaxDays);

        // Köçürmə ƏVVƏLKİ ilin qalığındandır. Sətir yoxdursa 0 — yeni işçi halı.
        var carried = await ComputeCarryOverAsync(scope, tenantId, employeeId, year - 1, ct)
            .ConfigureAwait(false);

        var created = await _repo
            .ProvisionBalanceAsync(tenantId, employeeId, year, entitled, carried, ct)
            .ConfigureAwait(false);

        return new AnnualLeaveProvisionResult(employeeId, year, entitled, carried, created);
    }

    /// <summary>
    /// Sorğu aralığının balansdan ÇIXILACAQ gün sayı — <c>ANNUAL_LEAVE_DAY_COUNT_MODE</c>-a görə.
    /// <see cref="AnnualLeaveUseCase"/> təsdiq anında bunu istifadə edir.
    ///
    /// <para>
    /// <b>Niyə <paramref name="employeeId"/> lazımdır:</b> <c>WORKING_DAYS</c> rejimində
    /// istirahət günləri HƏMİN İŞÇİNİN Shift Matrix sətirlərindən gəlir — mağazada hər
    /// kəsin istirahət günü fərqlidir. Əvvəl bu parametr yox idi və metod şənbə/bazarı
    /// sabit kodla istirahət sayırdı.
    /// </para>
    /// <para>
    /// <b>Matris BİR sorğuda oxunur</b> (<c>ListRangeAsync</c>), gün-gün yox: 21 günlük
    /// məzuniyyət 21 ayrı sorğu deməkdir və təsdiq ekranı hər sətir üçün bunu çağırır.
    /// </para>
    /// </summary>
    public async Task<decimal> CountDeductibleDaysAsync(
        TenantScope scope, Guid employeeId, DateOnly startDate, DateOnly endDate,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var raw = await _limits.GetStringAsync(scope, SystemLimitKey.AnnualLeaveDayCountMode, ct)
            .ConfigureAwait(false);
        var mode = AnnualLeavePolicy.ParseDayCountMode(raw);

        // Təqvim rejimində nə bayram, nə matris sorğusu lazımdır — hər gün onsuz da sayılır.
        if (mode == LeaveDayCountMode.CalendarDays)
            return AnnualLeavePolicy.CountLeaveDays(
                startDate, endDate, mode, null, EmptyDays);

        IReadOnlySet<DateOnly>? holidays = null;
        if (_holidays is not null)
        {
            try
            {
                holidays = await _holidays
                    .HolidaysBetweenAsync(scope, startDate, endDate, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Təqvim oxunmasa hesablama DAYANMIR: bayramsız say işçiyə bir az az
                // əlverişlidir, lakin məzuniyyət təsdiqinin tam dayanmasından yaxşıdır.
                holidays = null;
            }
        }

        // Matris oxunuşu isə UDULMUR: istisna yuxarı buraxılır. «Boş dəst» fərz etsək hər
        // gün iş günü sayılar və işçinin balansından səssizcə artıq gün silinərdi —
        // audit-kritik rəqəmi təxminlə doldurmuruq.
        var assignments = await _shifts
            .ListRangeAsync(scope, startDate, endDate, null, new[] { employeeId }, ct: ct)
            .ConfigureAwait(false);

        var offDays = new HashSet<DateOnly>();
        foreach (var a in assignments)
            if (a.IsOffDay) offDays.Add(a.ShiftDate);

        return AnnualLeavePolicy.CountLeaveDays(startDate, endDate, mode, holidays, offDays);
    }

    /// <summary>
    /// ÇOX SƏTİR ÜÇÜN çıxılacaq gün sayı — BİR bayram + BİR matris sorğusu ilə.
    ///
    /// <para>
    /// <b>Nə sınmışdı (QA düymə auditi ilə ölçüldü, 2026-09-22).</b> «İllik Məzuniyyət
    /// Təsdiqi» ekranının «Yenilə» düyməsi <b>6 saniyəyə bitmirdi</b>. Səbəb tək sətirlik
    /// <see cref="CountDeductibleDaysAsync"/>-in DÖNGÜDƏ çağırılması idi: hər sorğu sətri
    /// üçün ayrıca bayram təqvimi VƏ ayrıca növbə matrisi oxunurdu, üstəgəl balans —
    /// yəni sətir başına ÜÇ gediş-gəliş.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə bu, adi «yavaşlıq» deyil.</b> Supabase pooler-i SESSİYA rejimindədir və
    /// <c>pool_size = 15</c> (CLAUDE.md §7). Bir ekranın açılışı sətir sayı qədər bağlantı
    /// tsikli yaradırsa, çox-mağazalı şəbəkədə növbə gözləyən istifadəçilər
    /// <c>XX000 (EMAXCONNSESSION)</c> alır — yəni yavaşlıq bir yerdə, sınma başqa yerdə
    /// görünür. Eyni mülahizə ilə trend ekranında da tək <c>GROUP BY</c> seçilmişdi.
    /// </para>
    ///
    /// <para>
    /// <b>Sorğu sayı:</b> sətir sayından ASILI DEYİL — bayram təqvimi bütün sətirlərin
    /// BİRLƏŞMİŞ tarix aralığı üçün bir dəfə, növbə matrisi isə bütün işçi ID-ləri ilə
    /// bir dəfə oxunur (<c>ListRangeAsync</c> onsuz da massiv qəbul edir). Təqvim
    /// rejimində heç bir sorğu getmir.
    /// </para>
    ///
    /// <para>
    /// <b>Nəticə tək sətirlik metodla EYNİDİR:</b> hesablama yenə
    /// <see cref="AnnualLeavePolicy.CountLeaveDays"/>-dədir, dəyişən yalnız faktların
    /// TOPLANMA üsuludur. Matris oxunuşunun istisnası burada da UDULMUR.
    /// </para>
    ///
    /// <para>
    /// <b>Açar ARALIQDIR, işçi deyil (canlı QA, 2026-09-28).</b> Nəticə əvvəl işçi ID-si ilə
    /// açarlanırdı — bir işçinin bir neçə gözləyən sorğusu olanda sonuncunun sayı hamısının
    /// üstünə yazılırdı: qa.satici-nin 28.09 (1 gün) sorğusu HR ekranında «2 gün» görünürdü,
    /// çünki növbəti sorğusu iki günlük idi.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyDictionary<(Guid EmployeeId, DateOnly StartDate, DateOnly EndDate), decimal>> CountDeductibleDaysBatchAsync(
        TenantScope scope,
        IReadOnlyList<(Guid EmployeeId, DateOnly StartDate, DateOnly EndDate)> spans,
        CancellationToken ct = default)
    {
        if (scope is null) throw new ArgumentNullException(nameof(scope));
        if (spans is null) throw new ArgumentNullException(nameof(spans));

        var result = new Dictionary<(Guid EmployeeId, DateOnly StartDate, DateOnly EndDate), decimal>(spans.Count);
        if (spans.Count == 0) return result;

        var raw = await _limits.GetStringAsync(scope, SystemLimitKey.AnnualLeaveDayCountMode, ct)
            .ConfigureAwait(false);
        var mode = AnnualLeavePolicy.ParseDayCountMode(raw);

        // Təqvim rejimi: hər gün sayılır, yəni nə bayram, nə matris lazımdır — SIFIR sorğu.
        if (mode == LeaveDayCountMode.CalendarDays)
        {
            foreach (var s in spans)
                result[s] = AnnualLeavePolicy.CountLeaveDays(
                    s.StartDate, s.EndDate, mode, null, EmptyDays);
            return result;
        }

        DateOnly from = spans[0].StartDate, to = spans[0].EndDate;
        foreach (var s in spans)
        {
            if (s.StartDate < from) from = s.StartDate;
            if (s.EndDate > to) to = s.EndDate;
        }

        var employeeIds = new HashSet<Guid>();
        foreach (var s in spans) employeeIds.Add(s.EmployeeId);

        IReadOnlySet<DateOnly>? holidays = null;
        if (_holidays is not null)
        {
            try
            {
                holidays = await _holidays.HolidaysBetweenAsync(scope, from, to, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Tək sətirlik metodla EYNİ qərar: təqvim oxunmasa hesablama dayanmır.
                holidays = null;
            }
        }

        // Matris oxunuşu UDULMUR — «boş dəst» fərz etsək hər gün iş günü sayılar və
        // işçinin balansından səssizcə artıq gün silinərdi.
        var assignments = await _shifts
            .ListRangeAsync(scope, from, to, null, employeeIds.ToArray(), ct: ct)
            .ConfigureAwait(false);

        var offByEmployee = new Dictionary<Guid, HashSet<DateOnly>>();
        foreach (var a in assignments)
        {
            if (!a.IsOffDay) continue;
            if (!offByEmployee.TryGetValue(a.EmployeeId, out var set))
                offByEmployee[a.EmployeeId] = set = new HashSet<DateOnly>();
            set.Add(a.ShiftDate);
        }

        foreach (var s in spans)
        {
            var offDays = offByEmployee.TryGetValue(s.EmployeeId, out var set)
                ? (IReadOnlySet<DateOnly>)set
                : EmptyDays;

            result[s] = AnnualLeavePolicy.CountLeaveDays(
                s.StartDate, s.EndDate, mode, holidays, offDays);
        }

        return result;
    }

    /// <summary>Təqvim rejimi üçün boş dəst — istirahət anlayışı orada yoxdur.</summary>
    private static readonly IReadOnlySet<DateOnly> EmptyDays = new HashSet<DateOnly>();

    /// <summary>Doqquz Root parametrinin BİR yerdən oxunması.</summary>
    internal async Task<AnnualLeaveSettings> LoadAsync(TenantScope scope, CancellationToken ct)
    {
        var baseDays = await _limits.GetDecimalAsync(scope, SystemLimitKey.AnnualLeaveBaseEntitlementDays, ct).ConfigureAwait(false);
        var periodYears = await _limits.GetIntAsync(scope, SystemLimitKey.AnnualLeaveSeniorityPeriodYears, ct).ConfigureAwait(false);
        var bonusDays = await _limits.GetDecimalAsync(scope, SystemLimitKey.AnnualLeaveSeniorityBonusDays, ct).ConfigureAwait(false);
        var bonusMax = await _limits.GetDecimalAsync(scope, SystemLimitKey.AnnualLeaveSeniorityBonusMaxDays, ct).ConfigureAwait(false);
        var carryMax = await _limits.GetDecimalAsync(scope, SystemLimitKey.AnnualLeaveCarryoverMaxDays, ct).ConfigureAwait(false);
        var deadlineMonth = await _limits.GetIntAsync(scope, SystemLimitKey.AnnualLeaveCarryoverDeadlineMonth, ct).ConfigureAwait(false);
        var deadlineDay = await _limits.GetIntAsync(scope, SystemLimitKey.AnnualLeaveCarryoverDeadlineDay, ct).ConfigureAwait(false);
        var periodRaw = await _limits.GetStringAsync(scope, SystemLimitKey.AnnualLeaveAccrualPeriod, ct).ConfigureAwait(false);
        var rate = await _limits.GetDecimalAsync(scope, SystemLimitKey.AnnualLeaveAccrualRateDaysPerPeriod, ct).ConfigureAwait(false);
        var modeRaw = await _limits.GetStringAsync(scope, SystemLimitKey.AnnualLeaveDayCountMode, ct).ConfigureAwait(false);

        // Baza haqq 0-dırsa fallback-a düşürük: burada 0 «limitsiz» sentineli DEYİL, çünki
        // «illik məzuniyyət hüququ yoxdur» real siyasət deyil — dəyər sadəcə yazılmayıb.
        if (baseDays <= 0m) baseDays = DefaultDecimal(SystemLimitKey.AnnualLeaveBaseEntitlementDays);

        return new AnnualLeaveSettings(
            baseDays, periodYears, bonusDays, bonusMax, carryMax,
            deadlineMonth, deadlineDay,
            AnnualLeavePolicy.ParsePeriod(periodRaw), rate,
            AnnualLeavePolicy.ParseDayCountMode(modeRaw));
    }

    private static decimal DefaultDecimal(SystemLimitKey key)
        => decimal.TryParse(DefaultLimits.Get(key), System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0m;
}

/// <summary>Oxunmuş <c>ANNUAL_LEAVE_*</c> parametrləri (daxili daşıyıcı).</summary>
internal sealed record AnnualLeaveSettings(
    decimal BaseDays,
    int SeniorityPeriodYears,
    decimal SeniorityBonusDays,
    decimal SeniorityBonusMaxDays,
    decimal CarryoverMaxDays,
    int CarryoverDeadlineMonth,
    int CarryoverDeadlineDay,
    AccrualPeriod AccrualPeriod,
    decimal AccrualRateDaysPerPeriod,
    LeaveDayCountMode DayCountMode);

/// <summary>
/// Bir işçi üçün balans provisioning-inin nəticəsi.
/// </summary>
/// <param name="Created">
/// <c>true</c> — sətir YENİ açıldı; <c>false</c> — artıq vardı və TOXUNULMADI.
/// </param>
public sealed record AnnualLeaveProvisionResult(
    Guid EmployeeId, int Year, decimal EntitledDays, decimal CarriedOverDays, bool Created);

/// <summary>
/// İşçinin bir il üçün hüquq mənzərəsi — GÖSTƏRMƏ və qərar üçün, aqreqat deyil.
/// </summary>
public sealed record AnnualLeaveEntitlement(
    Guid TenantId,
    Guid EmployeeId,
    int Year,
    DateOnly AsOf,
    DateOnly? HireDate,
    decimal EntitledDays,
    decimal AccruedDays,
    decimal CarriedOverDays,
    decimal UsedDays,
    decimal CarryoverCapDays,
    DateOnly CarryoverDeadline,
    bool CarryoverStillUsable,
    AccrualPeriod AccrualPeriod,
    LeaveDayCountMode DayCountMode,
    bool BalanceRowExists)
{
    /// <summary>Ümumi hüquq — illik haqq + keçirilmiş günlər.</summary>
    public decimal TotalDays => EntitledDays + CarriedOverDays;

    /// <summary>Qalan gün (ilin sonuna). Mənfi olmur.</summary>
    public decimal RemainingDays => Math.Max(0m, TotalDays - UsedDays);

    /// <summary>
    /// İNDİ istifadə edilə bilən gün — <see cref="RemainingDays"/>-dən fərqlidir.
    /// <para>
    /// Aylıq/rüblük accrual-da işçi ilin əvvəlində hələ bütün haqqını QAZANMAYIB; köçürülmüş
    /// günlər isə son tarixdən sonra YANIR. Bu ikisini nəzərə almasaydıq, iyunda 21 gün
    /// təsdiq edib ilin sonunda mənfi balans alardıq.
    /// </para>
    /// </summary>
    public decimal AvailableNowDays
    {
        get
        {
            var pool = AccruedDays + (CarryoverStillUsable ? CarriedOverDays : 0m);
            return Math.Max(0m, pool - UsedDays);
        }
    }
}
