// ---------------------------------------------------------------------------
// SPEC bölmə 3 — Gündəlik Mağaza Tabeli aqreqatı (Store Manager-in əsas funksiyası).
// ---------------------------------------------------------------------------
// TABEL BOŞ BAŞLAMIR: sətirlər yalnız <c>Prefill()</c> ilə, davamiyyət qeydlərindən
// yaranır. Store Manager-in edə biləcəyi iki şey var: sətrə qeyd yazmaq
// (<c>Annotate()</c>) və tabeli təsdiqləmək (<c>Confirm()</c>). Əl ilə status
// dəyişdirmə QƏSDƏN yoxdur.
//
// UYĞUNSUZLUQ (MISMATCH) İKİ istiqamətdə: plan=iş, fakt=qeyd yox → ABSENT;
// plan=istirahət, fakt=işdə görünüb → UNPLANNED. <see cref="AutoAttendanceStatus.AnnualLeave"/>
// HEÇ VAXT uyğunsuzluq sayılmır (DEEP-GAP D1).
// ---------------------------------------------------------------------------
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Policies;

namespace KompasOS.Core.Domain.Attendance;

/// <summary>
/// Tabelin bir sətri — bir işçinin həmin günü. <see cref="ManagerNote"/> və
/// <see cref="AutoStatus"/>-dan başqa hər şey immutable-dır (record).
/// </summary>
public sealed class SheetLine
{
    public SheetLine(
        Guid EmployeeId,
        AutoAttendanceStatus AutoStatus,
        bool PlannedOff = false,
        int LateMinutes = 0,
        string? ManagerNote = null)
    {
        this.EmployeeId = EmployeeId;
        this.AutoStatus = AutoStatus;
        this.PlannedOff = PlannedOff;
        this.LateMinutes = LateMinutes;
        this.ManagerNote = ManagerNote;
    }

    public Guid EmployeeId { get; }
    public AutoAttendanceStatus AutoStatus { get; internal set; }
    public bool PlannedOff { get; }
    /// <summary>Gecikmə dəqiqəsi — yalnız <see cref="AutoAttendanceStatus.Late"/>-də mənalıdır.</summary>
    public int LateMinutes { get; }
    /// <summary>Menecerin bu sətrə əlavə etdiyi kontekst qeydi.</summary>
    public string? ManagerNote { get; internal set; }

    /// <summary>
    /// Plan ↔ fakt uyğunsuzluğu (bölmə 3). Hesablanmış xüsusiyyətdir, saxlanan
    /// bayraq DEYİL: <see cref="PlannedOff"/> və <see cref="AutoStatus"/>
    /// dəyişdikdə uyğunsuzluq da avtomatik yenilənir.
    /// </summary>
    public bool HasMismatch => PlannedOff
        ? AutoStatus == AutoAttendanceStatus.Unplanned
        : AutoStatus == AutoAttendanceStatus.Absent;
}

/// <summary>
/// <c>ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY</c> Root parametrinin daşıyıcısı.
/// Pəncərəni oxuyan use case bunu BİR dəfə <see cref="ISystemLimits"/>-dən qurur
/// və pəncərədəki BÜTÜN sətirlərə eyni dəyəri tətbiq edir.
/// </summary>
public readonly record struct AttendanceCountingPolicy(bool AnnualLeaveCountsAsWorked)
{
    /// <summary>Fallback dəyər — DB seed yoxsa <see cref="DefaultLimits"/>-dən oxunur.</summary>
    public static AttendanceCountingPolicy Defaults()
    {
        var raw = DefaultLimits.Get(SystemLimitKey.AnnualLeaveCountsAsWorkedDay) ?? "1";
        return new AttendanceCountingPolicy(raw != "0");
    }
}

/// <summary>
/// SPEC bölmə 3 — bir mağazanın bir gününə aid tabel (<c>daily_attendance_sheets</c>).
/// <para>
/// Aqreqat kök. Hadisələr <see cref="AggregateRoot.RecordEvent"/> ilə TOPLANIR,
/// use case save-dən SONRA <see cref="AggregateRoot.CollectEvents"/>-lə yayır.
/// </para>
/// </summary>
public sealed class DailyAttendanceSheet : AggregateRoot
{
    /// <summary>Təsdiqin geri açılma səbəbinin minimum uzunluğu — override standartı ilə eyni.</summary>
    public const int MinReopenReasonLength = 10;

    private readonly List<SheetLine> _lines = new();

    public DailyAttendanceSheet(
        Guid id,
        Guid tenantId,
        Guid storeId,
        DateOnly sheetDate,
        IEnumerable<SheetLine>? lines = null,
        bool isConfirmed = false,
        Guid? confirmedBy = null,
        DateTimeOffset? confirmedAt = null,
        string? managerNote = null)
    {
        Id = id;
        TenantId = tenantId;
        StoreId = storeId;
        SheetDate = sheetDate;
        if (lines is not null) _lines.AddRange(lines);
        IsConfirmed = isConfirmed;
        ConfirmedBy = confirmedBy;
        ConfirmedAt = confirmedAt;
        ManagerNote = managerNote;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid StoreId { get; }
    public DateOnly SheetDate { get; }

    public IReadOnlyList<SheetLine> Lines => _lines;

    public bool IsConfirmed { get; private set; }
    public Guid? ConfirmedBy { get; private set; }
    public DateTimeOffset? ConfirmedAt { get; private set; }
    public string? ManagerNote { get; private set; }

    // ----------------------------- ön-doldurma ------------------------------- //

    /// <summary>
    /// Avtomatik doldurma — Morning Check-in + Leave qeydlərindən. Təsdiqlənmiş
    /// tabel YENİDƏN doldurulmur (imzanı mənasız edərdi). Menecerin əvvəlki
    /// qeydləri İTMİR — köhnə <see cref="SheetLine.ManagerNote"/> yeni sətirlərə
    /// köçürülür.
    /// </summary>
    public void Prefill(IEnumerable<SheetLine> lines)
    {
        if (IsConfirmed)
            throw new InvalidOperationException("Təsdiqlənmiş tabel yenidən doldurula bilməz.");

        var existingNotes = new Dictionary<Guid, string?>();
        foreach (var line in _lines) existingNotes[line.EmployeeId] = line.ManagerNote;

        var fresh = new List<SheetLine>();
        foreach (var line in lines)
        {
            if (line.ManagerNote is null && existingNotes.TryGetValue(line.EmployeeId, out var prev))
                line.ManagerNote = prev;
            fresh.Add(line);
        }
        _lines.Clear();
        _lines.AddRange(fresh);
    }

    // -------------------------------- qeyd ----------------------------------- //

    /// <summary>Sətrə kontekst qeydi («PIN sistemi işləmirdi, şifahi təsdiq»).</summary>
    public void Annotate(Guid employeeId, string note)
    {
        RequireOpen();
        var cleaned = (note ?? string.Empty).Trim();
        foreach (var line in _lines)
        {
            if (line.EmployeeId == employeeId)
            {
                line.ManagerNote = string.IsNullOrEmpty(cleaned) ? null : cleaned;
                return;
            }
        }
        throw new InvalidOperationException(
            $"Bu işçi tabeldə yoxdur (EmployeeId={employeeId}).");
    }

    /// <summary>Bütün tabelə aid ümumi qeyd.</summary>
    public void SetManagerNote(string note)
    {
        RequireOpen();
        var cleaned = (note ?? string.Empty).Trim();
        ManagerNote = string.IsNullOrEmpty(cleaned) ? null : cleaned;
    }

    // ------------------------------- təsdiq ---------------------------------- //

    /// <summary>Store Manager tabeli təsdiqləyir.</summary>
    public void Confirm(Guid managerId, DateTimeOffset confirmedAt)
    {
        RequireOpen();
        if (_lines.Count == 0)
            throw new InvalidOperationException("Boş tabel təsdiqlənə bilməz — tabeldə heç bir işçi yoxdur.");
        if (confirmedAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("confirmedAt UTC olmalıdır.", nameof(confirmedAt));

        IsConfirmed = true;
        ConfirmedBy = managerId;
        ConfirmedAt = confirmedAt;

        RecordEvent(new DailyAttendanceSheetConfirmedEvent(
            Id, TenantId, StoreId, SheetDate, managerId, MismatchCount, confirmedAt));
    }

    /// <summary>
    /// Təsdiqlənmiş tabeli YENİDƏN AÇIR — İKİ ŞƏXS + MƏCBURİ SƏBƏB.
    /// <para>
    /// <c>ManualOverride</c> naxışı: <see cref="Interfaces.IPermissionService"/>-də
    /// <c>can_approve_dual_control_override</c> yoxlaması use case qatındadır;
    /// burada yalnız «eyni adam ola bilməz» invariantı yaşayır — ekranı yan keçən
    /// skript də ona tabe olmalıdır. Sətirlərə TOXUNULMUR.
    /// </para>
    /// </summary>
    /// <returns>Təsdiqi GERİ ALINAN şəxs (audit before-state üçün).</returns>
    public Guid? Reopen(Guid requestedBy, Guid approvedBy, string reason, DateTimeOffset now)
    {
        if (now.Offset != TimeSpan.Zero)
            throw new ArgumentException("now UTC olmalıdır.", nameof(now));
        if (!IsConfirmed)
            throw new InvalidOperationException("Yalnız təsdiqlənmiş tabel yenidən açıla bilər.");
        if (requestedBy == approvedBy)
            throw new InvalidOperationException(
                "Tabelin yenidən açılması ikinci şəxsin təsdiqini tələb edir.");

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReopenReasonLength)
            throw new InvalidOperationException(
                $"Açılış səbəbi minimum {MinReopenReasonLength} simvol olmalıdır.");

        var previousConfirmer = ConfirmedBy;
        IsConfirmed = false;
        ConfirmedBy = null;
        ConfirmedAt = null;

        RecordEvent(new DailyAttendanceSheetReopenedEvent(
            Id, TenantId, StoreId, SheetDate, requestedBy, approvedBy,
            previousConfirmer, cleaned, now));
        return previousConfirmer;
    }

    // ------------------------------ göstəricilər ------------------------------ //

    /// <summary>HR_Admin-ə xəbərdarlıq göstərilməsinin əsası.</summary>
    public int MismatchCount => _lines.Count(l => l.HasMismatch);

    public IReadOnlyList<SheetLine> MismatchedLines =>
        _lines.Where(l => l.HasMismatch).ToList();

    /// <summary>DEFOLT siyasətlə işlənilən gün sayır (fallback).</summary>
    public int WorkedCount => WorkedCountWith(AttendanceCountingPolicy.Defaults());

    public int WorkedCountWith(AttendanceCountingPolicy policy) =>
        _lines.Count(l => l.AutoStatus.CountsAsWorkedWith(policy.AnnualLeaveCountsAsWorked));

    // ------------------------------- köməkçi --------------------------------- //

    private void RequireOpen()
    {
        if (IsConfirmed)
            throw new InvalidOperationException("Təsdiqlənmiş tabel dəyişdirilə bilməz.");
    }
}

// --------------------------- Domen hadisələri ------------------------------ //

public sealed record DailyAttendanceSheetConfirmedEvent(
    Guid SheetId,
    Guid TenantId,
    Guid StoreId,
    DateOnly SheetDate,
    Guid ConfirmedBy,
    int MismatchCount,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record DailyAttendanceSheetReopenedEvent(
    Guid SheetId,
    Guid TenantId,
    Guid StoreId,
    DateOnly SheetDate,
    Guid RequestedBy,
    Guid ApprovedBy,
    Guid? PreviousConfirmedBy,
    string Reason,
    DateTimeOffset OccurredAt) : IDomainEvent;
