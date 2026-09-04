using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Infrastructure.Database;

// Aylıq hesabat fakt-mənbəyinin in-memory qarşılığı (Wave: reporting data source).
// Səbəb: `ReportingUseCase` DI konteynerdə HƏMİŞƏ boot olmalıdır — Postgres
// konfiqurasiya olunmayanda (və ya `kompasos.*` cədvəlləri hələ tətbiq edilməyəndə)
// hesabat ekranı boş, lakin İŞLƏK açılsın. Restart-da itir.
// Real impl: SupabaseMonthlyReportFactsProvider.

/// <summary>
/// <see cref="IMonthlyReportFactsProvider"/>-in yaddaş implementasiyası.
///
/// <para>
/// <b>NİYƏ HAZIR <c>EmployeeAttendanceFacts</c> SAXLAMIR, XAM SƏTİR SAXLAYIR:</b> hazır
/// faktlar saxlansaydı bu sinif yalnız bir lüğət olardı və tenant izolyasiyası, mağaza
/// süzgəci, aralıq sərhədləri — yəni SQL-in ƏSL riskli hissəsi — heç vaxt icra
/// olunmazdı. Xam sətirlər (işçi, növbə, davamiyyət, satış, xal, cərimə, düzəliş)
/// saxlanır və eyni süzgəclər burada C#-da təkrarlanır, beləliklə test
/// <see cref="SupabaseMonthlyReportFactsProvider"/>-dəki SQL-in DAVRANIŞINI yoxlayır.
/// </para>
///
/// <para>
/// <b>KONKURENTLİK:</b> siyahılar tək qapı (<c>_gate</c>) altında yazılır və oxunanda
/// snapshot götürülür. Python portunun sənədləşdirilmiş qəza sinfi məhz sinxronlaşdırılmamış
/// paylaşılan vəziyyət idi — burada UI seed edərkən fon işi oxuya bilər, ona görə
/// «yazıçı-oxucu eyni siyahını görür» halı struktur olaraq bağlanır.
/// </para>
///
/// <para>
/// <b>SIRALAMA SQL İLƏ EYNİDİR:</b> mağaza adı (adı olmayan SONDA), sonra soyad, sonra ad —
/// <c>ORDER BY s.name NULLS LAST, e.last_name, e.first_name</c>. Fərqli olsaydı, offline
/// çıxarılmış Excel ilə onlayn çıxarılmış Excel sətir-sətir tutuşdurula bilməzdi.
/// </para>
/// </summary>
public sealed class InMemoryMonthlyReportFactsProvider : IMonthlyReportFactsProvider
{
    private readonly object _gate = new();
    private readonly List<EmployeeRow> _employees = new();
    private readonly List<ShiftRow> _shifts = new();
    private readonly List<AttendanceRow> _attendance = new();
    private readonly List<SaleRow> _sales = new();
    private readonly List<PointsRow> _points = new();
    private readonly List<Fine> _fines = new();
    private readonly List<CorrectionRow> _corrections = new();

    // ─────────────── seed API ───────────────

    /// <summary>
    /// İşçi sətri. <paramref name="storeId"/> <c>null</c> ola bilər (sxemdə
    /// <c>employees.store_id</c> NULLABLE-dır) — belə işçi mağaza süzgəci VERİLƏNDƏ
    /// düşür, verilməyəndə qalır; SQL-dəki <c>e.store_id = ANY(@storeIds)</c> ilə eyni davranış.
    /// </summary>
    public void AddEmployee(
        Guid tenantId, Guid employeeId, string firstName, string lastName,
        Guid? storeId = null, string? storeName = null, string? positionName = null)
    {
        lock (_gate)
            _employees.Add(new EmployeeRow(tenantId, employeeId, firstName, lastName, storeId, storeName, positionName));
    }

    /// <summary>Shift Matrix planı — «norma iş günü» və «off-day» sayğaclarının mənbəyi.</summary>
    public void AddShiftAssignment(Guid employeeId, DateOnly shiftDate, bool isOffDay = false)
    {
        lock (_gate) _shifts.Add(new ShiftRow(employeeId, shiftDate, isOffDay));
    }

    /// <summary>Morning Check-in qeydi. «Faktiki işlənilən gün» YALNIZ
    /// <paramref name="verified"/> sətirlərdən sayılır (bölmə 6, FAYL 1).</summary>
    public void AddAttendance(Guid employeeId, DateOnly workDate, bool verified, bool unauthorizedAbsence = false)
    {
        lock (_gate) _attendance.Add(new AttendanceRow(employeeId, workDate, verified, unauthorizedAbsence));
    }

    public void AddSale(Guid employeeId, DateOnly transactionDate, decimal grossAmount)
    {
        lock (_gate) _sales.Add(new SaleRow(employeeId, transactionDate, grossAmount));
    }

    /// <summary><paramref name="isActive"/> <c>false</c> → <c>REVERSED</c>/<c>CORRECTED</c>
    /// xal: premiyaya GETMİR (SQL-dəki <c>pl.status = 'ACTIVE'</c> şərtinin qarşılığı).</summary>
    public void AddPoints(Guid employeeId, DateOnly createdOn, int deltaPoints, bool isActive = true)
    {
        lock (_gate) _points.Add(new PointsRow(employeeId, createdOn, deltaPoints, isActive));
    }

    /// <summary>Cərimə SÜZÜLMƏMİŞ saxlanılır — <see cref="Fine.IsExportable"/> domen
    /// qaydasıdır və bu sinifdə TƏKRARLANMIR (müqavilə şərhi).</summary>
    public void AddFine(Fine fine)
    {
        if (fine is null) throw new ArgumentNullException(nameof(fine));
        lock (_gate) _fines.Add(fine);
    }

    /// <summary>Audit-li əl düzəlişi — Excel «Qeyd» sütununun mənbəyi.</summary>
    public void AddExportCorrection(
        Guid tenantId, Guid employeeId, DateOnly targetDate, string field,
        string? oldValue, string? newValue, DateTimeOffset correctedAt)
    {
        lock (_gate)
            _corrections.Add(new CorrectionRow(tenantId, employeeId, targetDate, field, oldValue, newValue, correctedAt));
    }

    // ─────────────── FAYL 1 ───────────────

    public Task<IReadOnlyList<EmployeeAttendanceFacts>> LoadAttendanceFactsAsync(
        TenantScope tenantScope, ReportRange range, IReadOnlyCollection<Guid>? storeIds = null, CancellationToken ct = default)
    {
        MonthlyReportScope.AssertNotRoot(tenantScope, "report.attendance_facts");
        if (range is null) throw new ArgumentNullException(nameof(range));

        EmployeeRow[] employees;
        ShiftRow[] shifts;
        AttendanceRow[] attendance;
        lock (_gate)
        {
            employees = Visible(tenantScope, storeIds);
            shifts = _shifts.ToArray();
            attendance = _attendance.ToArray();
        }

        var facts = new List<EmployeeAttendanceFacts>(employees.Length);
        foreach (var e in employees)
        {
            var normDays = 0;
            var offDays = 0;
            foreach (var s in shifts)
            {
                if (s.EmployeeId != e.EmployeeId || !range.Contains(s.ShiftDate)) continue;
                if (s.IsOffDay) offDays++; else normDays++;
            }

            var worked = 0;
            var absences = 0;
            foreach (var a in attendance)
            {
                if (a.EmployeeId != e.EmployeeId || !range.Contains(a.WorkDate)) continue;
                if (a.Verified) worked++;
                // İki sayğac MÜSTƏQİLDİR (`else if` DEYİL): SQL-də də iki ayrı
                // `count(*) FILTER (...)` var. Bir qeyd həm təsdiqli, həm icazəsiz
                // qayıb işarəli ola bilməz, amma bunu BURADA fərz etmək sxemdə
                // olmayan invarianti kodda gizlətmək olardı.
                if (a.UnauthorizedAbsence) absences++;
            }

            facts.Add(new EmployeeAttendanceFacts(
                EmployeeId: e.EmployeeId,
                FullName: e.FullName,
                StoreName: e.StoreNameOrDash,
                PositionName: e.PositionNameOrDash,
                NormWorkDays: normDays,
                ActualWorkedDays: worked,
                OffDays: offDays,
                UnauthorizedAbsences: absences));
        }
        return Task.FromResult<IReadOnlyList<EmployeeAttendanceFacts>>(facts);
    }

    // ─────────────── FAYL 2 ───────────────

    public Task<IReadOnlyList<EmployeeSalesFacts>> LoadSalesFactsAsync(
        TenantScope tenantScope, ReportRange range, IReadOnlyCollection<Guid>? storeIds = null, CancellationToken ct = default)
    {
        MonthlyReportScope.AssertNotRoot(tenantScope, "report.sales_facts");
        if (range is null) throw new ArgumentNullException(nameof(range));

        EmployeeRow[] employees;
        SaleRow[] sales;
        PointsRow[] points;
        lock (_gate)
        {
            employees = Visible(tenantScope, storeIds);
            sales = _sales.ToArray();
            points = _points.ToArray();
        }

        var facts = new List<EmployeeSalesFacts>(employees.Length);
        foreach (var e in employees)
        {
            decimal gross = 0m;
            foreach (var s in sales)
                if (s.EmployeeId == e.EmployeeId && range.Contains(s.TransactionDate))
                    gross += s.GrossAmount;

            var earned = 0;
            foreach (var p in points)
                if (p.EmployeeId == e.EmployeeId && p.IsActive && range.Contains(p.CreatedOn))
                    earned += p.DeltaPoints;

            facts.Add(new EmployeeSalesFacts(
                EmployeeId: e.EmployeeId,
                FullName: e.FullName,
                StoreName: e.StoreNameOrDash,
                GrossSales: gross,
                EarnedPoints: earned));
        }
        return Task.FromResult<IReadOnlyList<EmployeeSalesFacts>>(facts);
    }

    /// <summary>
    /// Aralığa düşən BÜTÜN cərimələr — süzgəc YOXDUR (nə status, nə <c>exported_period</c>,
    /// nə etiraz pəncərəsi). Aralıq müqayisəsi <c>fine_date</c>-in qarşılığı olan
    /// <see cref="Fine.IssuedAt"/>-in TARİX hissəsi üzərindədir — SQL-dəki
    /// <c>f.fine_date BETWEEN …</c> ilə eyni sütun (<c>fine_date</c> yazılarkən
    /// <c>DateOnly.FromDateTime(IssuedAt.UtcDateTime)</c> kimi doldurulur, bax
    /// <see cref="SupabaseFineRepository"/>).
    /// </summary>
    public Task<IReadOnlyList<Fine>> LoadFinesForRangeAsync(
        TenantScope tenantScope, ReportRange range, IReadOnlyCollection<Guid>? storeIds = null, CancellationToken ct = default)
    {
        MonthlyReportScope.AssertNotRoot(tenantScope, "report.fines_for_range");
        if (range is null) throw new ArgumentNullException(nameof(range));

        Fine[] snapshot;
        lock (_gate) snapshot = _fines.ToArray();

        var list = new List<Fine>();
        foreach (var f in snapshot)
        {
            if (f.TenantId != tenantScope.TenantId) continue;
            if (storeIds is not null && !storeIds.Contains(f.StoreId)) continue;
            if (!range.Contains(DateOnly.FromDateTime(f.IssuedAt.UtcDateTime))) continue;
            list.Add(f);
        }
        list.Sort((a, b) => a.IssuedAt.CompareTo(b.IssuedAt));   // SQL: ORDER BY f.created_at
        return Task.FromResult<IReadOnlyList<Fine>>(list);
    }

    // ─────────────── «Qeyd» sütunu ───────────────

    /// <summary>
    /// <c>export_type</c> üzrə süzgəc YOXDUR — <see cref="SupabaseMonthlyReportFactsProvider"/>
    /// ilə eyni səbəb (iki yazıcı fərqli dəyər yazır; süzgəc qeydləri sükutla itirərdi).
    /// Mətn qurma qaydası da paylaşılır (<c>ExportNoteText</c>) ki, offline və onlayn yol
    /// eyni «Qeyd» versin.
    /// </summary>
    public Task<IReadOnlyDictionary<Guid, string>> LoadExportNotesAsync(
        TenantScope tenantScope, ReportRange range, CancellationToken ct = default)
    {
        MonthlyReportScope.AssertNotRoot(tenantScope, "report.export_notes");
        if (range is null) throw new ArgumentNullException(nameof(range));

        CorrectionRow[] snapshot;
        lock (_gate) snapshot = _corrections.ToArray();

        var parts = new Dictionary<Guid, List<string>>();
        foreach (var c in snapshot.OrderBy(c => c.CorrectedAt))
        {
            if (c.TenantId != tenantScope.TenantId) continue;
            if (!range.Contains(c.TargetDate)) continue;
            if (!parts.TryGetValue(c.EmployeeId, out var bucket))
                parts[c.EmployeeId] = bucket = new List<string>();
            bucket.Add(ExportNoteText.SummaryAz(c.Field, c.OldValue, c.NewValue));
        }

        var notes = new Dictionary<Guid, string>(parts.Count);
        foreach (var pair in parts)
            notes[pair.Key] = ExportNoteText.Join(pair.Value);
        return Task.FromResult<IReadOnlyDictionary<Guid, string>>(notes);
    }

    // ─────────────── köməkçilər ───────────────

    /// <summary>
    /// Tenant + mağaza süzgəci və SQL ilə eyni sıralama. <c>_gate</c> ALTINDA çağırılır —
    /// çağıran metodlar snapshot-u bir kilid daxilində götürür.
    /// </summary>
    private EmployeeRow[] Visible(TenantScope tenantScope, IReadOnlyCollection<Guid>? storeIds) =>
        _employees
            .Where(e => e.TenantId == tenantScope.TenantId)
            .Where(e => storeIds is null || (e.StoreId is Guid sid && storeIds.Contains(sid)))
            // `s.name NULLS LAST` qarşılığı: adı olmayan mağaza sona.
            .OrderBy(e => e.StoreName is null ? 1 : 0)
            .ThenBy(e => e.StoreName, StringComparer.Ordinal)
            .ThenBy(e => e.LastName, StringComparer.Ordinal)
            .ThenBy(e => e.FirstName, StringComparer.Ordinal)
            .ToArray();

    private sealed record EmployeeRow(
        Guid TenantId, Guid EmployeeId, string FirstName, string LastName,
        Guid? StoreId, string? StoreName, string? PositionName)
    {
        public string FullName => $"{FirstName} {LastName}";

        // SQL-dəki COALESCE(..., '—') qarşılığı — boş xana yerinə görünən tire,
        // «məlumat yoxdur» ilə «sütun unudulub» halları ayırd edilə bilsin.
        public string StoreNameOrDash => StoreName ?? "—";
        public string PositionNameOrDash => PositionName ?? "—";
    }

    private sealed record ShiftRow(Guid EmployeeId, DateOnly ShiftDate, bool IsOffDay);
    private sealed record AttendanceRow(Guid EmployeeId, DateOnly WorkDate, bool Verified, bool UnauthorizedAbsence);
    private sealed record SaleRow(Guid EmployeeId, DateOnly TransactionDate, decimal GrossAmount);
    private sealed record PointsRow(Guid EmployeeId, DateOnly CreatedOn, int DeltaPoints, bool IsActive);
    private sealed record CorrectionRow(
        Guid TenantId, Guid EmployeeId, DateOnly TargetDate, string Field,
        string? OldValue, string? NewValue, DateTimeOffset CorrectedAt);
}
