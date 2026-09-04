using System;

namespace KompasOS.Core.Domain.ShiftHandoff;

/// <summary>
/// SPEC v2 Faza 5.3 — Növbə təhvili qeydi (Python <c>shift_handoff.py</c> köçürməsi).
/// <para>
/// <b>Qeyd işçiyə deyil, mağazanın növbə sırasına aiddir:</b> yazan və oxuyan fərqli işçilərdir;
/// ona görə <c>AttendanceRecord</c>-un sahəsi deyil, ayrıca aqreqatdır.
/// </para>
/// <para>
/// <b>«Silindi» yox, «qəbul edildi» ilə terminaldır:</b> təhvil-qəbul iki tərəfli faktdır;
/// silinsəydi, «mən xəbərdar edilməmişdim» mübahisəsində sübut qalmazdı (mövzu tez-tez kassa
/// vəziyyətidir — pul). Köhnəlmə <see cref="IsVisibleAt"/> pəncərəsi ilə həll olunur, sətir qalır.
/// </para>
/// <para>
/// <b>Öz qeydini özü qəbul edə bilməz:</b> təhvil-qəbulun bütün mənası iki şəxsdir. Eyni işçi
/// növbəni həm bağlayıb həm açırsa, qeyd pəncərədə qalır və növbəti FƏRQLİ işçi onu qəbul edir.
/// </para>
/// </summary>
public sealed class ShiftHandoffNote : AggregateRoot
{
    /// <summary>DB CHECK: <c>char_length(trim(note)) &gt;= 1</c>. Yuxarı hədd BURADA YOX —
    /// Root parametridir (<c>SHIFT_HANDOFF_NOTE_MAX_CHARS</c>) və çağırandan gəlir.</summary>
    public const int MinNoteLength = 1;

    public ShiftHandoffNote(
        Guid noteId, Guid tenantId, Guid storeId, Guid authorEmployeeId,
        string note, DateOnly workDate, DateTimeOffset createdAt, int maxLength,
        Guid? acknowledgedBy = null, DateTimeOffset? acknowledgedAt = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        var cleaned = (note ?? string.Empty).Trim();
        if (cleaned.Length < MinNoteLength)
            throw new InvalidOperationException("Təhvil qeydi boş ola bilməz.");
        // Hədd çağırandan gəlir — sinifdə sabit tavan `system_limits`-in mənasını itirərdi.
        if (cleaned.Length > maxLength)
            throw new InvalidOperationException(
                $"Təhvil qeydi maksimum {maxLength} simvol ola bilər (hazırkı: {cleaned.Length}).");
        if (acknowledgedAt is DateTimeOffset aat) RequireUtc(aat, nameof(acknowledgedAt));
        // DB `chk_handoff_ack` güzgüsü: qəbul cütü ya birlikdə dolu, ya birlikdə boş.
        if ((acknowledgedBy is null) != (acknowledgedAt is null))
            throw new InvalidOperationException(
                "Təhvil qəbulu natamamdır — kim və nə vaxt birlikdə yazılır.");

        Id = noteId;
        TenantId = tenantId;
        StoreId = storeId;
        AuthorEmployeeId = authorEmployeeId;
        Note = cleaned;
        WorkDate = workDate;
        CreatedAt = createdAt;
        AcknowledgedBy = acknowledgedBy;
        AcknowledgedAt = acknowledgedAt;
    }

    /// <summary>HİDRASİYA konstruktoru — <c>maxLength</c> YOXLANILMIR. Bax
    /// <see cref="Reconstitute"/> başlığı.</summary>
    private ShiftHandoffNote(
        Guid noteId, Guid tenantId, Guid storeId, Guid authorEmployeeId,
        string note, DateOnly workDate, DateTimeOffset createdAt,
        Guid? acknowledgedBy, DateTimeOffset? acknowledgedAt)
    {
        Id = noteId;
        TenantId = tenantId;
        StoreId = storeId;
        AuthorEmployeeId = authorEmployeeId;
        Note = note ?? string.Empty;
        WorkDate = workDate;
        CreatedAt = createdAt;
        AcknowledgedBy = acknowledgedBy;
        AcknowledgedAt = acknowledgedAt;
    }

    /// <summary>
    /// DB sətrindən BƏRPA.
    /// <para>
    /// <b><c>maxLength</c> QƏSDƏN yoxlanılmır:</b> yuxarı hədd Root parametridir
    /// (<c>SHIFT_HANDOFF_NOTE_MAX_CHARS</c>) və AZALDILA bilər. Bərpa onu tətbiq etsəydi,
    /// həddi kiçildən bir konfiqurasiya dəyişikliyi ARTIQ yazılmış qeydləri oxunmaz edərdi —
    /// yəni növbəti işçi kassa vəziyyəti barədə xəbərdarlığı görməzdi. Hədd YAZMA qaydasıdır
    /// və ictimai konstruktorda qalır.
    /// </para>
    /// </summary>
    public static ShiftHandoffNote Reconstitute(
        Guid noteId, Guid tenantId, Guid storeId, Guid authorEmployeeId,
        string note, DateOnly workDate, DateTimeOffset createdAt,
        Guid? acknowledgedBy, DateTimeOffset? acknowledgedAt) =>
        new(noteId, tenantId, storeId, authorEmployeeId, note, workDate, createdAt,
            acknowledgedBy, acknowledgedAt);

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid StoreId { get; }
    public Guid AuthorEmployeeId { get; }
    public string Note { get; }
    public DateOnly WorkDate { get; }
    public DateTimeOffset CreatedAt { get; }
    public Guid? AcknowledgedBy { get; private set; }
    public DateTimeOffset? AcknowledgedAt { get; private set; }

    public bool IsAcknowledged => AcknowledgedAt is not null;

    /// <summary>Qeyd bu anda növbəti işçiyə göstərilirmi.
    /// <paramref name="visibilityHours"/> Root parametridir (<c>SHIFT_HANDOFF_VISIBILITY_HOURS</c>) —
    /// hər oxunuşda yenidən tətbiq olunur, yəni Root həddi dəyişəndə köhnə qeydlər dərhal yeni qaydaya tabe olur.</summary>
    public bool IsVisibleAt(DateTimeOffset moment, int visibilityHours)
    {
        RequireUtc(moment, nameof(moment));
        if (IsAcknowledged) return false;
        var ageHours = (moment - CreatedAt).TotalHours;
        return ageHours >= 0 && ageHours <= visibilityHours;
    }

    /// <summary>Növbəti işçi qeydi gördü və qəbul etdi. Öz qeydini özü qəbul edə bilməz.</summary>
    public void Acknowledge(Guid employeeId, DateTimeOffset acknowledgedAt)
    {
        RequireUtc(acknowledgedAt, nameof(acknowledgedAt));
        if (IsAcknowledged)
            throw new InvalidOperationException("Təhvil qeydi artıq qəbul edilib.");
        if (employeeId == AuthorEmployeeId)
            throw new InvalidOperationException("İşçi öz təhvil qeydini özü qəbul edə bilməz.");
        AcknowledgedBy = employeeId;
        AcknowledgedAt = acknowledgedAt;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}
