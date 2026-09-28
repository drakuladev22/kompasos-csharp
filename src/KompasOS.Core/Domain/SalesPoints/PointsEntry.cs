using System;
using KompasOS.Core.Domain.ValueObjects;

namespace KompasOS.Core.Domain.SalesPoints;

/// <summary>SPEC bölmə 6 — <c>points_ledger.status</c> DB enum-u ilə eyni.
/// «REVERSED»/«CORRECTED» statusları əlavə olunur, orijinal sətir SİLİNMİR (cərimə modeli ilə eyni).</summary>
public enum PointsEntryStatus
{
    Active = 0,
    Corrected = 1,
    Reversed = 2,
}

public static class PointsEntryStatusExtensions
{
    /// <summary>Balansa daxil olurmu. Yalnız Reversed çıxarılır; Corrected artıq düzəldilmiş dəyərlə sayılır.
    /// Etiraz gözləyən sətir də sayılır (işçini qərardan əvvəl cəzalandırmaq düzgün deyil).</summary>
    public static bool CountsTowardBalance(this PointsEntryStatus s) => s != PointsEntryStatus.Reversed;
}

/// <summary>SPEC bölmə 6 — <c>points_appeals.status</c> DB enum-u.</summary>
public enum PointsAppealStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    /// <summary>72 saatlıq pəncərə qərarsız bağlandı. QƏRAR HƏLƏ MÜMKÜNDÜR (M-6).</summary>
    Expired = 3,
}

public static class PointsAppealStatusExtensions
{
    /// <summary>Qərar verildimi. <c>Expired</c> BURADA <c>false</c>-dur (M-6):
    /// pəncərənin bağlanması qərarı əvəz etmir.</summary>
    public static bool IsDecided(this PointsAppealStatus s) =>
        s is PointsAppealStatus.Approved or PointsAppealStatus.Rejected;
}

/// <summary>SPEC — ERP satış-uyğunluğu güvəni.</summary>
public enum MatchConfidence
{
    Unassigned = 0,
    LowConfidenceMatch = 1,
    HighConfidenceMatch = 2,
    ExactMatch = 3,
}

public static class MatchConfidenceExtensions
{
    /// <summary>Xal qazandırırmı — yalnız <c>Unassigned</c> qazandırmır (bölmə 6).</summary>
    public static bool AwardsPoints(this MatchConfidence c) => c != MatchConfidence.Unassigned;
}

/// <summary>Yararsız xal dəyəri istisnası (mənfi/sıfır).</summary>
public sealed class InvalidPointsException : InvalidOperationException
{
    public InvalidPointsException(string message) : base(message) { }
}

/// <summary>
/// SPEC bölmə 6 — <c>points_ledger</c> sətri (Python <c>sales_points.py</c> köçürməsi, kompakt).
/// <para>
/// <b>Cərimə modeli ilə eynilik:</b> hər iki halda işçinin pulundan söhbət gedir (biri kəsinti,
/// biri mükafat) və «sükutla düzəltmək» etibar problemidir. Ona görə fiziki UPDATE yoxdur —
/// <see cref="Correct"/> orijinal dəyəri saxlayır, <see cref="Reverse"/> sətri REVERSED işarələyir.
/// </para>
/// <para>
/// <b>M-6: EXPIRED etiraz da qərara bağlana bilər:</b> <see cref="RejectDispute"/>, <see cref="Correct"/>,
/// <see cref="Reverse"/> <see cref="HasUndecidedDispute"/>-ə baxır — Expired daxil — çünki pəncərənin
/// bağlanması idarəçinin cavab vermə borcunu ləğv etmir.
/// </para>
/// </summary>
public sealed class PointsEntry : AggregateRoot
{
    public const int MinReasonLength = 10;
    /// <summary>Fallback — həqiqi mənbə <c>system_limits.SALES_POINTS_DISPUTE_WINDOW_HOURS</c>.
    /// <para>
    /// <b>Y-32:</b> həmin parametri artıq <c>SalesPointsUseCase.ResolveDisputeWindowHoursAsync</c>
    /// OXUYUR və dəyəri sətrin özünə (<see cref="DisputeWindowHours"/>) yazır. Bu sabit yalnız
    /// iki halda dövrəyə düşür: (a) tenant sətri yoxdur/qüsurludur, (b) sətir
    /// <see cref="Reconstitute"/> ilə bərpa olunur və çağıran pəncərəni ötürmür.
    /// </para></summary>
    public const int DefaultDisputeWindowHours = 72;

    public PointsEntry(
        Guid entryId, Guid tenantId, Guid employeeId, Guid storeId,
        int points, DateTimeOffset awardedAt,
        MatchConfidence confidence = MatchConfidence.ExactMatch,
        Guid? salesTransactionId = null, Money? grossAmount = null,
        int disputeWindowHours = DefaultDisputeWindowHours)
    {
        RequireUtc(awardedAt, nameof(awardedAt));
        if (points <= 0)
            throw new InvalidPointsException(
                "Xal sətri müsbət olmalıdır — düzəliş `Correct` ilə edilir, sıfır/mənfi sətir yaradılmır.");
        if (!confidence.AwardsPoints())
            throw new InvalidOperationException(
                $"«{confidence}» uyğunlaşması xal qazandırmır — sətir yaradılmamalıdır.");

        Id = entryId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        StoreId = storeId;
        Confidence = confidence;
        SalesTransactionId = salesTransactionId;
        GrossAmount = grossAmount;
        AwardedAt = awardedAt;
        DisputeWindowHours = disputeWindowHours;
        Status = PointsEntryStatus.Active;
        OriginalPoints = points;
        Points = points;
    }

    /// <summary>HİDRASİYA konstruktoru — <c>points &gt; 0</c> və «uyğunlaşma xal qazandırır»
    /// yoxlamaları TƏTBİQ OLUNMUR. Bax <see cref="Reconstitute"/> başlığı.</summary>
    private PointsEntry(
        Guid entryId, Guid tenantId, Guid employeeId, Guid storeId,
        MatchConfidence confidence, Guid? salesTransactionId, Money? grossAmount,
        DateTimeOffset awardedAt, int disputeWindowHours, int points)
    {
        Id = entryId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        StoreId = storeId;
        Confidence = confidence;
        SalesTransactionId = salesTransactionId;
        GrossAmount = grossAmount;
        AwardedAt = awardedAt;
        DisputeWindowHours = disputeWindowHours;
        Status = PointsEntryStatus.Active;
        OriginalPoints = points;
        Points = points;
    }

    /// <summary>
    /// <c>points_ledger</c> sətrindən BƏRPA (Python <c>PostgresSalesPointsRepository._hydrate</c>
    /// köçürməsi — o da <c>__init__</c>-i qəsdən yan keçir).
    /// <para>
    /// <b>Yaratma yoxlamaları YAN KEÇİLİR</b> (<c>points &gt; 0</c>, «uyğunlaşma xal qazandırır»):
    /// <c>REVERSED</c> sətri də oxunmalıdır və düzəldilmiş sətrin dəyəri sıfıra enə bilər.
    /// Yoxlamalar YAZMA yolunda qalır.
    /// </para>
    /// <para>
    /// <b>Sxemdə OLMAYAN sahələr üçün dəyər UYDURULMUR, Python ilə EYNİ defolt işlədilir:</b>
    /// <c>points_ledger</c>-də <c>confidence</c>, <c>gross_amount</c> və pəncərə uzunluğu
    /// sütunları yoxdur — Python <c>EXACT_MATCH</c> / <c>None</c> / <c>72</c> qoyur, bu port da
    /// eynisini edir ki, iki tərəf eyni bazadan eyni obyekti bərpa etsin.
    /// <c>store_id</c> isə <c>sales_transactions</c>-dan JOIN ilə gəlir və satış sətri
    /// olmayanda <see cref="Guid.Empty"/> qalır (Python-da <c>None</c>).
    /// </para>
    /// <para>
    /// <b>Y-32 QALIQ (data-sync üçün):</b> <paramref name="disputeWindowHours"/> parametri
    /// MÖVCUDDUR, lakin <c>points_ledger</c>-də uyğun sütun olmadığı üçün repository onu
    /// ötürə bilmir və bərpa olunan sətir <see cref="DefaultDisputeWindowHours"/> alır.
    /// Yəni AWARD anında dondurulan tenant pəncərəsi DB round-trip-də itir. Tam həll üçün
    /// <c>points_ledger.dispute_window_hours</c> sütunu (miqrasiya) və mapper-in həmin
    /// dəyəri ötürməsi lazımdır — o iş Infrastructure qatındadır. Pəncərənin BURADA cari
    /// Root dəyəri ilə yenidən hesablanması QƏSDƏN edilmir: bu, artıq verilmiş xalın etiraz
    /// müddətini geriyə dönüb QISALDA bilərdi.
    /// </para>
    /// </summary>
    public static PointsEntry Reconstitute(
        Guid entryId, Guid tenantId, Guid employeeId, Guid storeId,
        int points, DateTimeOffset awardedAt, PointsEntryStatus status,
        Guid? salesTransactionId = null, Money? grossAmount = null,
        MatchConfidence confidence = MatchConfidence.ExactMatch,
        int disputeWindowHours = DefaultDisputeWindowHours,
        PointsAppealStatus? appealStatus = null, string? disputeReason = null,
        DateTimeOffset? disputedAt = null, Guid? decidedBy = null,
        DateTimeOffset? decidedAt = null, string? decisionReason = null,
        string? ledgerReason = null)
    {
        var entry = new PointsEntry(
            entryId, tenantId, employeeId, storeId, confidence,
            salesTransactionId, grossAmount, awardedAt, disputeWindowHours, points);
        entry.Status = status;
        entry.AppealStatus = appealStatus;
        entry.DisputeReason = disputeReason;
        entry.DisputedAt = disputedAt;
        entry.DecidedBy = decidedBy;
        entry.DecidedAt = decidedAt;
        entry.DecisionReason = decisionReason;
        entry.LedgerReason = ledgerReason;
        return entry;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid StoreId { get; }
    public MatchConfidence Confidence { get; }
    public Guid? SalesTransactionId { get; }
    public Money? GrossAmount { get; }
    public DateTimeOffset AwardedAt { get; }
    public int DisputeWindowHours { get; }

    public PointsEntryStatus Status { get; private set; }
    /// <summary>İlk verilmiş dəyər — DƏYİŞMİR (audit üçün).</summary>
    public int OriginalPoints { get; }
    public int Points { get; private set; }

    public PointsAppealStatus? AppealStatus { get; private set; }
    public string? DisputeReason { get; private set; }
    public DateTimeOffset? DisputedAt { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public string? DecisionReason { get; private set; }

    /// <summary>
    /// Ledger sətrinin <c>reason</c> sütunu — yalnız OXU üçün (bərpa zamanı dolur). Aylıq satış
    /// xalını (<see cref="MonthlySalesPoints.ReasonPrefix"/>) əl ilə verilmiş xaldan ayırmaq üçün
    /// lazımdır: ikisinin də satış əməliyyatı yoxdur.
    /// </summary>
    public string? LedgerReason { get; private set; }

    public DateTimeOffset DisputeWindowClosesAt => AwardedAt.AddHours(DisputeWindowHours);
    public bool IsDisputeWindowOpen(DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        return now < DisputeWindowClosesAt;
    }

    /// <summary>Balansa daxil olan xal — REVERSED sıfır sayılır.</summary>
    public int EffectivePoints => Status.CountsTowardBalance() ? Points : 0;

    /// <summary>Qərar gözləyən VƏ pəncərəsi hələ bağlanmamış etiraz — ikinci etirazı bloklamaq üçün.</summary>
    public bool HasOpenDispute => AppealStatus == PointsAppealStatus.Pending;

    /// <summary>Qərarı hələ verilməmiş etiraz — Pending VƏ YA Expired (M-6).</summary>
    public bool HasUndecidedDispute =>
        AppealStatus is PointsAppealStatus value && !value.IsDecided();

    // ─────────────────────────── ETİRAZ ─────────────────────────── //

    /// <summary>İşçi 72 saat ərzində etiraz göndərir. Ledger STATUSU DƏYİŞMİR (günahsızlıq prezumpsiyası).</summary>
    public void OpenDispute(string reason, DateTimeOffset disputedAt)
    {
        RequireUtc(disputedAt, nameof(disputedAt));
        if (Status != PointsEntryStatus.Active)
            throw new InvalidOperationException(
                $"Yalnız qüvvədə olan xal sətrinə etiraz edilə bilər, cari status: {Status}.");
        if (HasOpenDispute)
            throw new InvalidOperationException("Bu qeyd üzrə etiraz artıq göndərilib.");
        if (!IsDisputeWindowOpen(disputedAt))
            throw new InvalidOperationException(
                $"{DisputeWindowHours} saatlıq etiraz pəncərəsi bağlanıb.");

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReasonLength)
            throw new InvalidOperationException(
                $"Etiraz səbəbi minimum {MinReasonLength} simvol olmalıdır.");

        AppealStatus = PointsAppealStatus.Pending;
        DisputeReason = cleaned;
        DisputedAt = disputedAt;
    }

    /// <summary>Cavabsız qalmış etirazı EXPIRED işarələyir (planlaşdırılmış iş).
    /// Ledger sətri toxunulmur; qərar hələ mümkündür (M-6).</summary>
    public bool ExpireDispute(DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (!HasOpenDispute) return false;
        if (IsDisputeWindowOpen(now)) return false;   // pəncərə hələ açıq
        AppealStatus = PointsAppealStatus.Expired;
        return true;
    }

    /// <summary>Etiraz qəbul olunur, xal DÜZƏLDİLİR. Sıfır <see cref="Reverse"/> yolu ilə edilir.</summary>
    public void Correct(int newPoints, Guid decidedBy, DateTimeOffset decidedAt, string reason)
    {
        RequireUtc(decidedAt, nameof(decidedAt));
        RequireDecidable();
        if (newPoints < 0) throw new InvalidPointsException("Düzəldilmiş xal mənfi ola bilməz.");
        if (newPoints == 0)
            throw new InvalidOperationException(
                "Sıfır xal `Correct` ilə deyil, `Reverse` ilə qeyd olunur.");

        var cleaned = CleanReason(reason);
        Status = PointsEntryStatus.Corrected;
        if (HasUndecidedDispute) AppealStatus = PointsAppealStatus.Approved;   // Expired daxil (M-6)
        Points = newPoints;
        DecidedBy = decidedBy;
        DecidedAt = decidedAt;
        DecisionReason = cleaned;
    }

    /// <summary>Xal TAM ləğv olunur — sətir silinmir, REVERSED olur. Points DƏYİŞMİR (audit üçün).</summary>
    public void Reverse(Guid decidedBy, DateTimeOffset decidedAt, string reason)
    {
        RequireUtc(decidedAt, nameof(decidedAt));
        RequireDecidable();
        var cleaned = CleanReason(reason);
        Status = PointsEntryStatus.Reversed;
        if (HasUndecidedDispute) AppealStatus = PointsAppealStatus.Approved;
        DecidedBy = decidedBy;
        DecidedAt = decidedAt;
        DecisionReason = cleaned;
    }

    /// <summary>Etiraz rədd olunur — xal sətri olduğu kimi qalır. Expired etirazı da rədd oluna bilər (M-6).</summary>
    public void RejectDispute(Guid decidedBy, DateTimeOffset decidedAt, string reason)
    {
        RequireUtc(decidedAt, nameof(decidedAt));
        if (!HasUndecidedDispute)
            throw new InvalidOperationException("Bu sətir üzrə qərar gözləyən etiraz yoxdur.");
        var cleaned = CleanReason(reason);
        AppealStatus = PointsAppealStatus.Rejected;
        DecidedBy = decidedBy;
        DecidedAt = decidedAt;
        DecisionReason = cleaned;
    }

    private void RequireDecidable()
    {
        if (Status is PointsEntryStatus.Reversed or PointsEntryStatus.Corrected)
            throw new InvalidOperationException(
                $"Bu sətir üzrə qərar artıq verilib: {Status}.");
    }

    private static string CleanReason(string reason)
    {
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReasonLength)
            throw new InvalidOperationException(
                $"Qərar səbəbi minimum {MinReasonLength} simvol olmalıdır.");
        return cleaned;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}
