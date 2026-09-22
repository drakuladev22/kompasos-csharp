using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Shifts;

// ─────────────────────────── İSTİSNALAR ─────────────────────────── //

/// <summary>
/// SPEC bölmə 3 — növbə planını dəyişdirmək səlahiyyəti yoxdur
/// (Python <c>shift_scheduling.ShiftPermissionError</c>).
/// </summary>
public class ShiftPermissionException : Exception
{
    public const string DefaultUserMessage = "Növbə planını dəyişdirmək səlahiyyətiniz yoxdur.";

    public ShiftPermissionException(string message, string? userMessage = null) : base(message)
        => UserMessage = userMessage ?? DefaultUserMessage;

    /// <summary>Ekranda göstərilən mətn — texniki <see cref="Exception.Message"/> log üçündür.</summary>
    public string UserMessage { get; }
}

/// <summary>
/// SPEC bölmə 3 — növbə dəyişmə sorğusu (və ya tarix aralığı) yararsızdır
/// (Python <c>shift_scheduling.ShiftRequestError</c>).
/// </summary>
public class ShiftRequestException : Exception
{
    public const string DefaultUserMessage = "Bu sorğu göndərilə bilmədi.";

    public ShiftRequestException(string message, string? userMessage = null) : base(message)
        => UserMessage = userMessage ?? DefaultUserMessage;

    public string UserMessage { get; }
}

/// <summary>Python <c>SwapNotFoundError</c> — <see cref="ShiftRequestException"/> alt növü.</summary>
public sealed class SwapNotFoundException : ShiftRequestException
{
    public SwapNotFoundException(Guid requestId)
        : base($"Növbə dəyişmə sorğusu tapılmadı: {requestId}", "Sorğu tapılmadı.") { }
}

// ─────────────────────────── NƏTİCƏ TİPLƏRİ ─────────────────────────── //

/// <summary>
/// SPEC bölmə 3 — dəyişikliyin mövcud iş axınları ilə toqquşması.
/// <para>
/// <b>BLOKLAYICI DEYİL</b> — admin dəyişikliyi yenə edə bilər. Bu, məlumatlı qərar üçün
/// xəbərdarlıqdır: susmaq daha pisdir, çünki nəticə cərimə hesabında üzə çıxardı.
/// </para>
/// <para>
/// <b>Niyə hər xəbərdarlıq növü üçün ayrı kanal yaradılmır:</b> #14 əmək qanunu, #17 sənəd
/// və #28 illik məzuniyyət xəbərdarlıqları HAMISI bu siyahıya düşür — ekran tərəfi dəyişmir,
/// audit izi dəyişmir (<c>conflicts</c> siyahısı onsuz da yazılırdı) və növbəti qayda yalnız
/// yeni <see cref="Kind"/> sətri əlavə edir.
/// </para>
/// </summary>
public sealed record ScheduleConflict(Guid EmployeeId, DateOnly ShiftDate, string Kind, string MessageAz);

/// <summary>
/// <see cref="ScheduleConflict.Kind"/> üçün SABİT sətirlər. Dəyərlər audit
/// <c>conflicts</c> siyahısına düşür və ekran süzgəci onlara baxır — DƏYİŞDİRİLMİR
/// (Python <c>ANNUAL_LEAVE_CONFLICT_KIND</c> / <c>LaborRuleKind</c> / <c>DocumentRuleKind</c>
/// dəyərləri ilə hərfən eynidir, əks halda köhnə audit sətirləri oxunmaz olardı).
/// </summary>
public static class ScheduleConflictKind
{
    /// <summary>İstirahət gününə çevrilən gündə işçinin açıq icazə sorğusu var.</summary>
    public const string OpenLeaveOnOffDay = "OPEN_LEAVE_ON_OFF_DAY";

    /// <summary>#28 — təsdiqlənmiş illik məzuniyyət günü İŞ günü kimi təyin edildi.</summary>
    public const string ApprovedAnnualLeaveOverlap = "APPROVED_ANNUAL_LEAVE_OVERLAP";

    /// <summary>#17 — diqqət tələb edən (bloklayıcı) sənəd bitib.</summary>
    public const string ExpiredBlockingDocument = "DOCUMENT_EXPIRED_BLOCKING";

    /// <summary>
    /// Filialda həmin gün planlaşdırılmış işçi sayı tələb olunandan AŞAĞI düşdü.
    /// <para>
    /// Digər növlər kimi BLOKLAYICI DEYİL — planlayıcı bilərəkdən aşağı düşə bilər
    /// (bayram, inventarizasiya). Xəbərdarlıq onun görmədən keçməsinin qarşısını alır.
    /// </para>
    /// </summary>
    public const string UnderstaffedStore = "UNDERSTAFFED_STORE";

    /// <summary>#14 — <see cref="LaborRuleKind"/> → audit sətri.</summary>
    public static string ForLabor(LaborRuleKind kind) => kind switch
    {
        LaborRuleKind.MinRest => "LABOR_MIN_REST",
        LaborRuleKind.MandatoryBreak => "LABOR_MANDATORY_BREAK",
        LaborRuleKind.MaxConsecutiveDays => "LABOR_MAX_CONSECUTIVE_DAYS",
        _ => "LABOR_UNKNOWN",
    };
}

/// <summary>Bir günün dəyişdirilməsinin nəticəsi (Python <c>ShiftChangeResult</c>).</summary>
public sealed class ShiftChangeResult
{
    public ShiftChangeResult(ShiftAssignment? assignment, IReadOnlyList<ScheduleConflict>? conflicts = null)
    {
        Assignment = assignment;
        Conflicts = conflicts ?? Array.Empty<ScheduleConflict>();
    }

    /// <summary>Yazılmış təyinat; <see cref="ShiftPlanningUseCase.ClearDayAsync"/> halında <c>null</c>.</summary>
    public ShiftAssignment? Assignment { get; }

    public IReadOnlyList<ScheduleConflict> Conflicts { get; }

    public bool HasConflicts => Conflicts.Count > 0;
}

// ─────────────────────────── USE CASE ─────────────────────────── //

/// <summary>
/// SPEC bölmə 3 — Interactive Shift Matrix, admin-kontrollu növbə planlaması
/// (Python <c>shift_scheduling.py::ShiftPlanningUseCase</c> köçürməsi).
/// <para>
/// <b>YEGANƏ YAZMA NÖQTƏSİ <see cref="ApplyAssignmentAsync"/>-dır:</b> həm admin redaktəsi,
/// həm təsdiqlənmiş Shift Swap oradan keçir. Bölmə 3 açıq tələb qoyur ki, swap matrisi
/// «admin-redaktə mexanizmi ilə eyni yeniləmə funksiyasından istifadə edərək» yeniləsin —
/// iki ayrı yazma yolu olsaydı, biri konflikt yoxlamasını edərdi, digəri etməzdi və hansının
/// hansı olduğu yalnız problem çıxanda üzə çıxardı.
/// </para>
/// <para>
/// <b>REDAKTƏ VS BAXIŞ AYRIDIR:</b> redaktə hüququ <see cref="Permission.CanManageShifts"/>-dədir;
/// baxış (<see cref="ViewMatrixAsync"/>) isə səlahiyyət tələb ETMİR, rola görə SCOPİNQ tətbiq edir —
/// işçi öz təqvimini görməlidir, ona planlama səlahiyyəti vermədən.
/// </para>
/// <para>
/// <b>XƏBƏRDARLIQ, BLOKLAMA YOX:</b> bu use case-də BÜTÜN qaydalar (açıq icazə, #14 əmək qanunu,
/// #17 sənəd, #28 illik məzuniyyət) məlumatlandırıcıdır. Biri bloklasaydı,
/// <see cref="ScheduleConflict"/>-in «BLOKLAYICI DEYİL» müqaviləsi ekranda yalan olardı; üstəlik
/// fövqəladə hal realdır (məzuniyyətdəki işçi ÖZ razılığı ilə çağırıla bilər) və sistem bunu
/// fiziki qadağan etsəydi, planlayıcı təyinatı kağızda edərdi — matris HƏQİQƏTDƏN AYRILARDI.
/// </para>
/// <para>
/// <b>MƏSLƏHƏTÇİLƏR İSTƏYƏ BAĞLIDIR (fail-open):</b> <paramref name="labor"/>,
/// <paramref name="documents"/>, <paramref name="annualLeave"/> <c>null</c> olduqda xəbərdarlıq
/// sadəcə üretilmir; təyinat AXINI DƏYİŞMİR, çünki bu qaydalar onsuz da bloklamır — susan qayda
/// admin-in işini dayandırmamalıdır.
/// </para>
/// </summary>
public sealed class ShiftPlanningUseCase
{
    private readonly IShiftPlanningRepository _shifts;
    private readonly ILeaveRequestRepository _leaveRequests;
    private readonly IPermissionService _permissions;
    private readonly IAuditLog _audit;
    private readonly IShiftConflictNotifier? _notifier;
    private readonly LaborComplianceUseCase? _labor;
    private readonly DocumentComplianceUseCase? _documents;
    private readonly IAnnualLeaveRepository? _annualLeave;
    private readonly IWorkModeScheduleReader? _schedules;

    /// <summary>
    /// Filial başına tələb olunan işçi sayı — İŞÇİ ÇATIŞMAZLIĞI xəbərdarlığının mənbəyi.
    ///
    /// <para>
    /// <b>Nə çatışmırdı:</b> növbə dəyişmə təsdiqlənəndə həmin gün istirahətə çevrilir və
    /// növbəni heç kim örtmür. Bu sinif məzuniyyət üst-üstə düşməsini, əmək qanununu və
    /// sənəd bitməsini görürdü — mağazanın BOŞ QALMASINI yox. Nəticədə bir günü təsdiqləyib
    /// filialı işçisiz qoymaq mümkün idi və heç bir yerdə siqnal çıxmırdı.
    /// </para>
    /// <para>
    /// <b>Opsionaldır</b> — digər məsləhətçi portlar (<c>_labor</c>, <c>_documents</c>) kimi:
    /// qoşulmayanda yalnız bu bir xəbərdarlıq hesablanmır, planlaşdırma işləməyə davam edir.
    /// Burada bu güzəşt təhlükəsizdir, çünki qayda BLOKLAYICI DEYİL (müqayisə üçün:
    /// <c>EmployeeTransferUseCase</c>-də işçi anbarı MƏCBURİDİR, çünki orada port
    /// əməliyyatın ÖZÜDÜR).
    /// </para>
    /// </summary>
    private readonly IStoreStaffingRepository? _staffing;

    public ShiftPlanningUseCase(
        IShiftPlanningRepository shifts,
        ILeaveRequestRepository leaveRequests,
        IPermissionService permissions,
        IAuditLog audit,
        IShiftConflictNotifier? notifier = null,
        LaborComplianceUseCase? labor = null,
        DocumentComplianceUseCase? documents = null,
        IAnnualLeaveRepository? annualLeave = null,
        IWorkModeScheduleReader? schedules = null,
        IStoreStaffingRepository? staffing = null)
    {
        _staffing = staffing;
        _shifts = shifts;
        _leaveRequests = leaveRequests;
        _permissions = permissions;
        _audit = audit;
        _notifier = notifier;
        _labor = labor;
        _documents = documents;
        _annualLeave = annualLeave;
        _schedules = schedules;
    }

    // ─────────────────────────── BAXIŞ ─────────────────────────── //

    /// <summary>
    /// Təqvim görünüşü — SCOPİNQ tətbiq olunur (bölmə 3 «CANLI GÖRÜNMƏ SCOPİNQİ»).
    /// <list type="bullet">
    ///   <item><see cref="Permission.CanManageShifts"/> → bütün şəbəkə (istəyə görə mağazaya süzülmüş)</item>
    ///   <item><see cref="Permission.CanFillDailyAttendance"/> → Store Manager, yalnız öz mağaza(lar)ı, YALNIZ-BAXIŞ</item>
    ///   <item>digərləri → yalnız ÖZ təqvimi</item>
    /// </list>
    /// <para>
    /// <b>Səlahiyyət yoxlaması burada YOXDUR, scoping var:</b> hər kəs nəyisə görür, sadəcə
    /// hərə öz dairəsini. Store Manager-in mağaza kəsimi <see cref="StoreScope"/>-dan gəlir —
    /// beləliklə «yalnız öz filialı» invariantı UI-dan asılı olmur.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<ShiftAssignment>> ViewMatrixAsync(
        StoreScope actorStoreScope,
        Guid tenantId,
        Guid actorId,
        DateOnly start,
        DateOnly end,
        Guid? storeId = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (end < start)
            throw new ShiftRequestException(
                "Bitmə tarixi başlanğıcdan əvvəl ola bilməz", "Tarix aralığı düzgün deyil.");

        var scope = TenantScope.Create(tenantId);

        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManageShifts, ct).ConfigureAwait(false))
        {
            // Planlayıcı bütün şəbəkəni görür. Açıq mağaza süzgəci verilibsə, scope onu əhatə
            // etməlidir — HR (AllStores) keçir, mağazaya bağlı aktor kənar mağazanı süzə bilməz.
            if (storeId is Guid requested)
            {
                actorStoreScope.Assert(requested, "shift.matrix.view");

                // FİLİALSIZ İŞÇİLƏR DƏ DAXİLDİR. Bu, GÖRÜNTÜ süzgəcidir: aktorun əhatəsi
                // onsuz da şəbəkə səviyyəlidir (yuxarıdakı `CanManageShifts` qolu).
                // Matrisin sətir siyahısı filialsız işçini göstərir, ona görə təyinat
                // sorğusu da onu GÖSTƏRMƏLİDİR — əks halda sətir var, plan yoxdur.
                return await _shifts
                    .ListRangeAsync(scope, start, end, new[] { requested }, null,
                        includeStorelessEmployees: true, ct)
                    .ConfigureAwait(false);
            }
            return await _shifts.ListRangeAsync(scope, start, end, null, null, ct: ct).ConfigureAwait(false);
        }

        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanFillDailyAttendance, ct).ConfigureAwait(false))
        {
            // Store Manager — yalnız öz filial(lar)ı, yalnız-baxış. AllStores kateqoriyası
            // (boş StoreIds) buraya düşmür: o, yuxarıdakı budaqda tutulur.
            var own = actorStoreScope.Category == StoreScopeCategory.AllStores
                ? null
                : new List<Guid>(actorStoreScope.StoreIds);
            return await _shifts.ListRangeAsync(scope, start, end, own, null, ct: ct).ConfigureAwait(false);
        }

        // Satıcı və digər personal — yalnız öz təqvimi.
        return await _shifts.ListRangeAsync(scope, start, end, null, new[] { actorId }, ct: ct).ConfigureAwait(false);
    }

    // ─────────────────────────── REDAKTƏ ─────────────────────────── //

    /// <summary>İş günü təyin edir (İş Rejimi şablonu ilə).</summary>
    public async Task<ShiftChangeResult> AssignWorkDayAsync(
        StoreScope actorStoreScope,
        Guid tenantId,
        Guid actorId,
        Guid employeeId,
        Guid employeeStoreId,
        DateOnly shiftDate,
        Guid workModeId,
        CancellationToken ct = default)
    {
        var scope = await RequireManageAsync(actorStoreScope, tenantId, actorId, employeeStoreId, "shift.assign_work_day", ct)
            .ConfigureAwait(false);
        return await ApplyAssignmentAsync(
            scope, actorId, employeeId, shiftDate,
            isOffDay: false, workModeId: workModeId, source: ShiftSource.AdminMatrix, ct: ct).ConfigureAwait(false);
    }

    /// <summary>İstirahət günü (off-day) təyin edir.</summary>
    public async Task<ShiftChangeResult> AssignOffDayAsync(
        StoreScope actorStoreScope,
        Guid tenantId,
        Guid actorId,
        Guid employeeId,
        Guid employeeStoreId,
        DateOnly shiftDate,
        CancellationToken ct = default)
    {
        var scope = await RequireManageAsync(actorStoreScope, tenantId, actorId, employeeStoreId, "shift.assign_off_day", ct)
            .ConfigureAwait(false);
        return await ApplyAssignmentAsync(
            scope, actorId, employeeId, shiftDate,
            isOffDay: true, workModeId: null, source: ShiftSource.AdminMatrix, ct: ct,
            employeeStoreId: employeeStoreId).ConfigureAwait(false);
    }

    /// <summary>
    /// Planı tamamilə silir — gün «planlaşdırılmamış» olur.
    /// <para>
    /// <b>DİQQƏT:</b> planlaşdırılmamış gün istirahət günü DEYİL. <c>IsOffDay</c> sorğusu
    /// <c>false</c> qaytarır, yəni həmin gün üçün check-in olmasa «İcazəsiz Qayıb» yazılacaq.
    /// Bu, repository qatındakı qəsdli seçimdir və burada təkrarlanır ki, ekranda xəbərdarlıq
    /// göstərilə bilsin.
    /// </para>
    /// </summary>
    public async Task<ShiftChangeResult> ClearDayAsync(
        StoreScope actorStoreScope,
        Guid tenantId,
        Guid actorId,
        Guid employeeId,
        Guid employeeStoreId,
        DateOnly shiftDate,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var scope = await RequireManageAsync(actorStoreScope, tenantId, actorId, employeeStoreId, "shift.clear_day", ct)
            .ConfigureAwait(false);

        var previous = await _shifts.GetAssignmentAsync(scope, employeeId, shiftDate, ct).ConfigureAwait(false);
        await _shifts.ClearAssignmentAsync(scope, employeeId, shiftDate, ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            $"shift.cleared:{employeeId}:{shiftDate:yyyy-MM-dd}:had_plan={previous is not null}",
            actorId, auditScope, ct).ConfigureAwait(false);

        return new ShiftChangeResult(assignment: null);
    }

    /// <summary>
    /// Bütün həftəni bir şablonla planlaşdırır (bölmə 3).
    /// </summary>
    /// <param name="offDayWeekdays">
    /// PYTHON SEMANTİKASI SAXLANILIR: 0 = Bazar ertəsi … 6 = Bazar (<c>date.weekday()</c>).
    /// .NET <see cref="DayOfWeek"/> Bazardan başladığı üçün daxildə çevrilir — çağıran tərəf
    /// Python testləri ilə eyni dəyərləri verə bilsin.
    /// </param>
    public async Task<IReadOnlyList<ShiftChangeResult>> AssignWeekAsync(
        StoreScope actorStoreScope,
        Guid tenantId,
        Guid actorId,
        Guid employeeId,
        Guid employeeStoreId,
        DateOnly weekStart,
        Guid workModeId,
        IReadOnlySet<int>? offDayWeekdays = null,
        CancellationToken ct = default)
    {
        // Qapı ƏVVƏLCƏ burada yoxlanılır: səlahiyyət yoxdursa həftənin BİR günü də yazılmasın
        // (qismən icra olunmuş həftə buraxmamaq üçün). Aşağıdakı Assign* çağırışları öz
        // qapılarını təkrar yoxlayır — Python-dakı ilə eyni ikiqat yoxlama.
        await RequireManageAsync(actorStoreScope, tenantId, actorId, employeeStoreId, "shift.assign_week", ct)
            .ConfigureAwait(false);

        var results = new List<ShiftChangeResult>(7);
        for (var offset = 0; offset < 7; offset++)
        {
            var day = weekStart.AddDays(offset);
            if (offDayWeekdays is not null && offDayWeekdays.Contains(PythonWeekday(day)))
            {
                results.Add(await AssignOffDayAsync(
                    actorStoreScope, tenantId, actorId, employeeId, employeeStoreId, day, ct).ConfigureAwait(false));
            }
            else
            {
                results.Add(await AssignWorkDayAsync(
                    actorStoreScope, tenantId, actorId, employeeId, employeeStoreId, day, workModeId, ct).ConfigureAwait(false));
            }
        }
        return results;
    }

    // ─────────────────── ORTAQ YENİLƏMƏ FUNKSİYASI ─────────────────── //

    /// <summary>
    /// Shift Matrix-in YEGANƏ yazma nöqtəsi.
    /// <para>
    /// <b>PUBLIC olması qəsdəndir:</b> <see cref="ShiftSwapUseCase"/> onu çağırır (bölmə 3
    /// «məntiq təkrarlanmır» tələbi). Səlahiyyət yoxlaması BURADA DEYİL, çağıranlardadır —
    /// swap axınında yoxlanılan flag <see cref="Permission.CanApproveShiftSwap"/>-dır,
    /// <see cref="Permission.CanManageShifts"/> deyil. Ona görə bu metodu birbaşa çağıran hər
    /// kəs əvvəlcə ÖZ qapısını yoxlamalıdır.
    /// </para>
    /// <para>
    /// Konfliktlər auditdən ƏVVƏL toplanır ki, audit sətri admin-in nə ilə xəbərdar edildiyini
    /// tam göstərsin — «xəbərdar edildi, buna baxmayaraq təyin etdi» faktı sübutlu qalsın.
    /// </para>
    /// </summary>
    /// <param name="employeeStoreId">
    /// İşçinin filialı — YALNIZ işçi çatışmazlığı xəbərdarlığı üçün. Opsionaldır, çünki
    /// təyinatın özü filialı tələb etmir (<c>shift_assignments</c> işçiyə bağlıdır) və
    /// bütün mövcud çağıranları dəyişmək lazım gəlmir. Verilməyəndə həmin bir xəbərdarlıq
    /// hesablanmır — «hansı filial?» sualının cavabı olmadan say da çıxarıla bilməz.
    /// </param>
    public async Task<ShiftChangeResult> ApplyAssignmentAsync(
        TenantScope tenantScope,
        Guid actorId,
        Guid employeeId,
        DateOnly shiftDate,
        bool isOffDay,
        Guid? workModeId,
        ShiftSource source,
        CancellationToken ct = default,
        Guid? employeeStoreId = null)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var previous = await _shifts.GetAssignmentAsync(tenantScope, employeeId, shiftDate, ct).ConfigureAwait(false);
        var assignment = new ShiftAssignment(
            assignmentId: previous?.AssignmentId ?? Guid.NewGuid(),
            tenantId: previous?.TenantId ?? tenantScope.TenantId,
            employeeId: employeeId,
            shiftDate: shiftDate,
            isOffDay: isOffDay,
            workModeId: workModeId,
            assignedBy: actorId,
            source: source);

        await _shifts.SaveAssignmentAsync(tenantScope, assignment, ct).ConfigureAwait(false);

        var conflicts = new List<ScheduleConflict>();
        conflicts.AddRange(await ReassessOpenWorkAsync(tenantScope, employeeId, shiftDate, isOffDay, ct).ConfigureAwait(false));
        // #14: əmək qanunu xəbərdarlıqları MÖVCUD siyahıya qoşulur (bax sinif başlığı).
        conflicts.AddRange(await LaborConflictsAsync(tenantScope, employeeId, shiftDate, isOffDay, workModeId, ct).ConfigureAwait(false));
        // #17: bloklayıcı sənəd bitibsə xəbərdarlıq — EYNİ kanal, EYNİ yer.
        conflicts.AddRange(await DocumentConflictsAsync(tenantScope, employeeId, shiftDate, ct).ConfigureAwait(false));
        // #28: təsdiqlənmiş illik məzuniyyət günü — EYNİ kanal, EYNİ yer.
        conflicts.AddRange(await AnnualLeaveConflictsAsync(tenantScope, employeeId, shiftDate, isOffDay, actorId, ct).ConfigureAwait(false));
        // Filialın həmin gün işçisiz qalması — EYNİ kanal, EYNİ yer.
        conflicts.AddRange(await StaffingConflictsAsync(tenantScope, employeeId, employeeStoreId, shiftDate, ct).ConfigureAwait(false));

        var kinds = new List<string>(conflicts.Count);
        foreach (var conflict in conflicts) kinds.Add(conflict.Kind);
        await _audit.WriteAsync(
            $"shift.assigned:{assignment.AssignmentId}:{shiftDate:yyyy-MM-dd}:off={isOffDay}:" +
            $"source={source}:had_previous={previous is not null}:conflicts={string.Join('|', kinds)}",
            actorId, tenantScope, ct).ConfigureAwait(false);

        return new ShiftChangeResult(assignment, conflicts);
    }

    // ─────────────────────────── KONFLİKT AŞKARLAMA ─────────────────────────── //

    /// <summary>
    /// FİLİAL HƏMİN GÜN İŞÇİSİZ QALIRMI?
    ///
    /// <para>
    /// Təyinat YAZILDIQDAN SONRA hesablanır — yəni say artıq YENİ vəziyyəti əks etdirir.
    /// Əvvəl hesablansaydı, planlayıcı «hələ 3 nəfər var» xəbərdarlığını görər, faktiki
    /// nəticə isə 2 olardı; xəbərdarlığın mənası məhz nəticəni göstərməkdir.
    /// </para>
    ///
    /// <para>
    /// <b>Tələb qoyulmayıbsa yoxlama da yoxdur.</b> Sətir yoxdursa və ya say <c>0</c>-dırsa
    /// xəbərdarlıq hesablanmır (bax <see cref="IStoreStaffingRepository"/>). Uydurma defolt
    /// yanlış siqnal yaradar və planlayıcı bütün xəbərdarlıqlara etinasız olardı.
    /// </para>
    ///
    /// <para>
    /// <b>Port xətası planlaşdırmanı DAYANDIRMIR.</b> Say oxunmasa təyinat artıq yazılıb —
    /// burada istisna atmaq çağırana «əməliyyat sındı» deyərdi, halbuki əsas iş uğurludur.
    /// Hal itmir: audit sətrinə düşən <c>conflicts</c> siyahısında bu növ olmaması ilə
    /// «yoxlanılmadı» halı «çatışmazlıq yoxdur» halından fərqlənmir — ona görə səbəb
    /// AYRICA audit sətri kimi yazılır.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyList<ScheduleConflict>> StaffingConflictsAsync(
        TenantScope tenantScope, Guid employeeId, Guid? employeeStoreId, DateOnly shiftDate,
        CancellationToken ct)
    {
        if (_staffing is null || employeeStoreId is not Guid storeId)
            return Array.Empty<ScheduleConflict>();

        int required;
        int planned;
        try
        {
            var value = await _staffing.GetAsync(tenantScope, storeId, ct).ConfigureAwait(false);
            if (value is not int r || r <= 0) return Array.Empty<ScheduleConflict>();
            required = r;

            var rows = await _shifts.ListRangeAsync(
                tenantScope, shiftDate, shiftDate, new[] { storeId }, null, ct: ct).ConfigureAwait(false);

            planned = 0;
            foreach (var row in rows)
                if (row.IsWorkingDay) planned++;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await _audit.WriteAsync(
                $"shift.staffing_check_failed:{storeId}:{shiftDate:yyyy-MM-dd}",
                employeeId, tenantScope, ct).ConfigureAwait(false);
            return Array.Empty<ScheduleConflict>();
        }

        if (planned >= required) return Array.Empty<ScheduleConflict>();

        return new[]
        {
            new ScheduleConflict(
                employeeId, shiftDate, ScheduleConflictKind.UnderstaffedStore,
                $"Filialda {shiftDate:dd.MM.yyyy} üçün {planned} işçi planlaşdırılıb, "
                + $"tələb olunan {required}-dir."),
        };
    }

    /// <summary>
    /// Həmin gün üçün açıq icazə sorğularını yenidən qiymətləndirir (bölmə 3).
    /// <para>
    /// Konkret təhlükə: işçinin BU GÜN açıq icazəsi var və admin həmin günü istirahət gününə
    /// çevirir. O zaman gecikmə hesablamasının istinad nöqtəsi (planlaşdırılmış başlanğıc) itir
    /// və cərimə səhv hesablana bilər. Dəyişikliyi BLOKLAMIRIQ — amma xəbərdarlığı qaytarırıq
    /// və bildiriş göndəririk ki, qərar məlumatlı olsun.
    /// </para>
    /// <para>
    /// <b>BİLDİRİŞ YALNIZ BURADA GÖNDƏRİLİR</b> (#14/#17/#28-dən fərqli olaraq): icazə konflikti
    /// ÜÇÜNCÜ tərəfi — icazəni təsdiqləyəcək operatoru — maraqlandırır. Digər xəbərdarlıqlar isə
    /// məhz həmin an ekran qarşısında dayanan admin üçündür və onları bildiriş kanalında
    /// təkrarlamaq kanalı hər növbə redaktəsində doldurardı.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyList<ScheduleConflict>> ReassessOpenWorkAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, bool isOffDay, CancellationToken ct)
    {
        var conflicts = new List<ScheduleConflict>();
        var open = await _leaveRequests.GetOpenForEmployeeAsync(tenantScope.TenantId, employeeId, ct).ConfigureAwait(false);

        if (isOffDay && open is not null && DateOnly.FromDateTime(open.RequestedTime.UtcDateTime) == shiftDate)
        {
            conflicts.Add(new ScheduleConflict(
                employeeId, shiftDate, ScheduleConflictKind.OpenLeaveOnOffDay,
                "Bu işçinin həmin gün üçün açıq icazə sorğusu var. Günü istirahət kimi " +
                "işarələmək gecikmə hesablamasının istinad nöqtəsini itirir — sorğunu əvvəlcə " +
                "bağlamaq tövsiyə olunur."));
        }

        if (_notifier is not null)
        {
            foreach (var conflict in conflicts)
                await _notifier.NotifyScheduleConflictAsync(
                    tenantScope.TenantId, conflict.MessageAz, ct).ConfigureAwait(false);
        }
        return conflicts;
    }

    /// <summary>
    /// #14 — əmək qanunu xəbərdarlıqlarını <see cref="ScheduleConflict"/>-ə çevirir.
    /// Məsləhətçi qoşulmayıbsa BOŞ SİYAHI (fail-open, bax sinif başlığı).
    /// </summary>
    private async Task<IReadOnlyList<ScheduleConflict>> LaborConflictsAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, bool isOffDay, Guid? workModeId,
        CancellationToken ct)
    {
        if (_labor is null) return Array.Empty<ScheduleConflict>();

        // İş rejimi → sabit saat aralığı. Oxuyucu qoşulmayıbsa cədvəl `null` gedir: qayda
        // mühərriki bu halda yalnız «ardıcıl iş günü» qaydasını qiymətləndirə bilir, digər
        // ikisi susur — fail-open zəncirinin davamı.
        ShiftSchedule? schedule = null;
        if (!isOffDay && workModeId is Guid modeId && _schedules is not null)
            schedule = await _schedules.GetScheduleAsync(tenantScope, modeId, ct).ConfigureAwait(false);

        var findings = await _labor.ReviewAsync(
            tenantScope.TenantId, employeeId, shiftDate, isOffDay, schedule, ct).ConfigureAwait(false);

        var conflicts = new List<ScheduleConflict>(findings.Count);
        foreach (var finding in findings)
            conflicts.Add(new ScheduleConflict(
                employeeId, finding.ShiftDate, ScheduleConflictKind.ForLabor(finding.Kind), finding.MessageAz));
        return conflicts;
    }

    /// <summary>
    /// #17 — bloklayıcı sənəd xəbərdarlıqlarını <see cref="ScheduleConflict"/>-ə çevirir.
    /// <para>
    /// <paramref name="shiftDate"/> YALNIZ YARLIQLAMA üçündür (bu konfliktin HANSI təyinatla
    /// birlikdə göstərildiyi) — qaydanın ÖZÜ HAZIRKI günə istinad edir, <c>shiftDate</c>-ə deyil.
    /// </para>
    /// <para>
    /// <b>YALNIZ BİTMİŞ SƏNƏD KONFLİKT DOĞURUR:</b> C# qiymətləndiricisi «bitməyə az qalıb»
    /// (<see cref="DocumentFindingSeverity.Expiring"/>) tapıntılarını da qaytarır, lakin Python
    /// portunda <c>ScheduleConflict</c>-ə YALNIZ <c>DOCUMENT_EXPIRED_BLOCKING</c> düşürdü.
    /// Süzgəc həmin davranışı hərfən saxlayır — «bitməyə 10 gün qalıb» xəbərdarlığı onsuz da
    /// gecəlik sənəd bildirişi ilə gedir və burada təkrarlansaydı kanalı səs-küyə çevirərdi.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyList<ScheduleConflict>> DocumentConflictsAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct)
    {
        if (_documents is null) return Array.Empty<ScheduleConflict>();

        var findings = await _documents.ReviewAsync(tenantScope.TenantId, employeeId, ct: ct).ConfigureAwait(false);
        var conflicts = new List<ScheduleConflict>();
        foreach (var finding in findings)
        {
            if (!finding.IsBlockingNow) continue;
            var numberSuffix = string.IsNullOrWhiteSpace(finding.DocNumber) ? string.Empty : $" (№{finding.DocNumber})";
            conflicts.Add(new ScheduleConflict(
                employeeId, shiftDate, ScheduleConflictKind.ExpiredBlockingDocument,
                $"Sənəd xəbərdarlığı: işçinin diqqət tələb edən «{finding.DocType}»{numberSuffix} sənədi " +
                $"{finding.ExpiryDate:yyyy-MM-dd} tarixində bitib. " +
                "Təyinat bloklanmadı — sistem heç nəyi dayandırmır, qərar sizindir."));
        }
        return conflicts;
    }

    /// <summary>
    /// #28 — təsdiqlənmiş illik məzuniyyət günü İŞ günü kimi təyin edildi.
    /// <para>
    /// <b>YALNIZ İŞ GÜNÜ XƏBƏRDARLIQ DOĞURUR</b> (<paramref name="isOffDay"/> halında siyahı
    /// boşdur). Səbəb: məzuniyyət gününü matrisdə istirahət kimi işarələmək planlayıcının DOĞRU
    /// reaksiyasıdır — orada xəbərdarlıq göstərmək adamı düzgün əməliyyata görə
    /// «cəzalandırardı». Zərər YALNIZ iş günü təyinatındadır: matris o günü gözləyir, işçi
    /// qanuni olaraq gəlmir, davamiyyət mühərriki isə «İcazəsiz Qayıb» yazır.
    /// </para>
    /// <para>
    /// Tək günlük aralıq (<c>start == end == shiftDate</c>) qəsdən mövcud
    /// <see cref="IAnnualLeaveRepository.FindOverlappingApprovedAsync"/> metodu ilə soruşulur —
    /// port-a ikinci, demək olar eyni sorğu qoymaq iki fərqli kəsişmə tərifinin yaranma riskidir.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyList<ScheduleConflict>> AnnualLeaveConflictsAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, bool isOffDay, Guid actorId,
        CancellationToken ct)
    {
        if (_annualLeave is null || isOffDay) return Array.Empty<ScheduleConflict>();

        var approved = await _annualLeave.FindOverlappingApprovedAsync(
            tenantScope.TenantId, employeeId, shiftDate, shiftDate, ct).ConfigureAwait(false);
        if (approved is null) return Array.Empty<ScheduleConflict>();

        await _audit.WriteAsync(
            $"shift.assigned_during_annual_leave:{employeeId}:{shiftDate:yyyy-MM-dd}:request={approved.Id}",
            actorId, tenantScope, ct).ConfigureAwait(false);

        return new[]
        {
            new ScheduleConflict(
                employeeId, shiftDate, ScheduleConflictKind.ApprovedAnnualLeaveOverlap,
                $"Bu işçinin həmin gün TƏSDİQLƏNMİŞ illik məzuniyyəti var " +
                $"({approved.StartDate:yyyy-MM-dd} – {approved.EndDate:yyyy-MM-dd}). " +
                "Təyinat bloklanmadı — qərar sizindir; lakin işçi gəlməzsə həmin gün " +
                "«İcazəsiz Qayıb» kimi yazılacaq. Ya günü istirahət kimi işarələyin, " +
                "ya da məzuniyyəti ləğv edin."),
        };
    }

    // ─────────────────────────── KÖMƏKÇİ ─────────────────────────── //

    /// <summary>
    /// Redaktə qapısı: <see cref="Permission.CanManageShifts"/> + mağaza sərhədi.
    /// İmtina auditə yazılır (Python <c>SHIFT_PERMISSION_DENIED</c> qeydi) və
    /// <see cref="ShiftPermissionException"/> atılır — fail-closed.
    /// </summary>
    private async Task<TenantScope> RequireManageAsync(
        StoreScope actorStoreScope, Guid tenantId, Guid actorId, Guid employeeStoreId,
        string operation, CancellationToken ct)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Mağaza sərhədi səlahiyyətdən ƏVVƏL: scope pozuntusu fail-closed atılır və heç bir
        // icazə sorğusu edilmir (AnnualLeaveUseCase ilə eyni sıralama).
        actorStoreScope.Assert(employeeStoreId, operation);

        var scope = TenantScope.Create(tenantId);
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanManageShifts, ct).ConfigureAwait(false))
            return scope;

        await _audit.WriteAsync($"{operation}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new ShiftPermissionException(
            $"«{PermissionCatalog.DbKey(Permission.CanManageShifts)}» səlahiyyəti yoxdur (actor={actorId})");
    }

    /// <summary>Python <c>date.weekday()</c> ekvivalenti: 0 = Bazar ertəsi … 6 = Bazar.</summary>
    private static int PythonWeekday(DateOnly day) => ((int)day.DayOfWeek + 6) % 7;
}

// ─────────────────────────── PORTLAR ─────────────────────────── //

/// <summary>
/// <c>shift_assignments</c> oxu/yazı portu (Python <c>ShiftRepository</c>-nin planlamaya aid hissəsi).
/// <para>
/// <b>Niyə <c>storeIds</c> siyahıdır, tək <c>storeId</c> deyil:</b> görünmə scopinqi
/// <see cref="StoreScope"/>-dan gəlir və Store Manager gələcəkdə bir neçə mağaza cluster-i
/// daşıya bilər — tək ID ilə port o halda yenidən yazılmalı olardı.
/// </para>
/// </summary>
public interface IShiftPlanningRepository
{
    /// <summary>Bir işçinin bir günü. Plan yoxdursa <c>null</c>.</summary>
    Task<ShiftAssignment?> GetAssignmentAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default);

    /// <summary>UPSERT — <c>(employee_id, shift_date)</c> unikaldır.</summary>
    Task SaveAssignmentAsync(TenantScope tenantScope, ShiftAssignment assignment, CancellationToken ct = default);

    /// <summary>Planı tamamilə silir (planlaşdırılmamış vəziyyətə qaytarır).</summary>
    Task ClearAssignmentAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly shiftDate, CancellationToken ct = default);

    /// <summary>
    /// Shift Matrix-in bir dövrü. <paramref name="storeIds"/>/<paramref name="employeeIds"/>
    /// <c>null</c> olduqda həmin süzgəc tətbiq olunmur.
    /// </summary>
    /// <param name="includeStorelessEmployees">
    /// <c>true</c> — mağaza süzgəci tətbiq olunanda FİLİALSIZ işçilərin təyinatları da
    /// qaytarılır.
    ///
    /// <para>
    /// <b>Nə sınmışdı (sahib bildirdi, 2026-09-22).</b> <c>shift_assignments</c>-də
    /// <c>store_id</c> YOXDUR — süzgəc <c>employees.store_id</c> üzərindən işləyir.
    /// Matrisin SƏTİR siyahısı isə filialsız işçiləri QƏSDƏN göstərir (filiala
    /// bağlanmamış CEO/HR hesabı). Nəticədə həmin işçinin sətri görünürdü, planı isə
    /// YOX: canlı bazada CEO-nun 21–27 sentyabr üçün ON təyinatı vardı və matris
    /// tamamilə boş görünürdü. İki süzgəc bir-birindən ayrı düşmüşdü.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə defolt <c>false</c>:</b> mağazaya bağlı rol üçün <paramref name="storeIds"/>
    /// TƏHLÜKƏSİZLİK əhatəsidir, görüntü süzgəci deyil. Orada genişlətmək Mağaza
    /// Menecerinə şəbəkə səviyyəli işçinin cədvəlini açardı. Bayraq YALNIZ planlayıcının
    /// (şəbəkə əhatəli aktor) seçdiyi mağaza süzgəcində qaldırılır.
    /// </para>
    /// </param>
    Task<IReadOnlyList<ShiftAssignment>> ListRangeAsync(
        TenantScope tenantScope,
        DateOnly start,
        DateOnly end,
        IReadOnlyCollection<Guid>? storeIds = null,
        IReadOnlyCollection<Guid>? employeeIds = null,
        bool includeStorelessEmployees = false,
        CancellationToken ct = default);
}

/// <summary>
/// Növbə dəyişikliyi konflikti barədə bildiriş portu — YALNIZ açıq icazə konflikti üçün
/// (bax <see cref="ShiftPlanningUseCase"/> daxilindəki əsaslandırma).
/// </summary>
public interface IShiftConflictNotifier
{
    /// <summary>
    /// Alıcı <c>null</c>-dır: bildiriş icazəni təsdiqləyəcək operator(lar)a yayımlanır —
    /// konkret şəxs təyinat anında məlum deyil.
    /// </summary>
    Task NotifyScheduleConflictAsync(Guid tenantId, string bodyAz, CancellationToken ct = default);
}

/// <summary>
/// İş Rejimi → sabit saat aralığı oxu portu. #14 qaydaları (minimum istirahət, məcburi fasilə)
/// yalnız sabit saatlı rejimlər üçün qiymətləndirilə bilir; rejim tapılmasa <c>null</c>.
/// </summary>
public interface IWorkModeScheduleReader
{
    Task<ShiftSchedule?> GetScheduleAsync(TenantScope tenantScope, Guid workModeId, CancellationToken ct = default);
}
