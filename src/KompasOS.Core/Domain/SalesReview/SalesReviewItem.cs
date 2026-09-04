using System;
using KompasOS.Core.Domain.ValueObjects;

namespace KompasOS.Core.Domain.SalesReview;

/// <summary>Uyğunlaşma sertiflik səviyyəsi — DB <c>CHECK</c> ilə eyni dəyərlər.</summary>
public enum MatchConfidence
{
    /// <summary>Sistem işçini müəyyən edə bilmədi — mütləq manual bağlama tələb edir.</summary>
    Unassigned = 0,
    /// <summary>Sistem təxmini uyğunluq tapdı, LAKİN inama əmin deyil.</summary>
    LowConfidenceMatch = 1,
    /// <summary>Manual olaraq işçiyə bağlanıb (reassign/confirm nəticəsi).</summary>
    ManualMatch = 2,

    /// <summary>
    /// FAZA 6 / Y-44 — 1C satıcı ID-si üzrə DƏQİQ uyğunluq (ad təxmini deyil).
    /// <para>
    /// DB enum-u (<c>kompasos.match_confidence</c>) bu dəyəri həmişə tanıyırdı
    /// (<c>EXACT_MATCH</c>); C# tərəfi isə onu daşımırdı, çünki sinxronizasiya yazılmamışdı.
    /// Nəticədə real sinxron gələndə oxucu naməlum dəyərlə qarşılaşardı.
    /// </para>
    /// </summary>
    ExactMatch = 3,
}

/// <summary>
/// SPEC bölmə 6, Faza 6.2 — «Şübhəli/Təyin olunmamış satış» növbə sətri
/// (Python <c>sales_review_queue.py</c> ilə uyğun value-object formu).
/// <para>
/// <b>Frozen record:</b> növbə sətri OXU-modelidir — dəyişiklik <see cref="Reassign"/>/<see cref="ConfirmMatch"/>
/// vasitəsilə YENİ nüsxə qaytarır (immutability, audit izini pozmasın).
/// </para>
/// </summary>
public sealed record SalesReviewItem(
    Guid TransactionId,
    string ServerName,
    string OneCSellerId,
    string? OneCSellerName,
    string OneCStoreCode,
    string OneCDocumentId,
    Money GrossAmount,
    DateTimeOffset TransactionDate,
    MatchConfidence Confidence,
    string? MatchReason,
    Guid? SuggestedEmployeeId,
    string SuggestedEmployeeName,
    Guid? StoreId)
{
    public bool IsUnassigned => Confidence == MatchConfidence.Unassigned;

    /// <summary>Ekran nişanı — «Təyin olunmayıb» / «Şübhəli uyğunlaşma».</summary>
    public string BadgeAz => IsUnassigned ? "Təyin olunmayıb" : "Şübhəli uyğunlaşma";

    /// <summary>Sətri BAŞQA işçiyə bağlayır — <see cref="Confidence"/> <see cref="MatchConfidence.ManualMatch"/> olur.
    /// Xal köçürməsi çağıran use case-in işidir (bax <see cref="UseCases.SalesReviewQueueUseCase.ReassignAsync"/>).</summary>
    public SalesReviewItem Reassign(Guid employeeId, string employeeName) =>
        this with
        {
            SuggestedEmployeeId = employeeId,
            SuggestedEmployeeName = employeeName,
            Confidence = MatchConfidence.ManualMatch,
        };

    /// <summary>Sistemin təxminini təsdiqləyir — işçi dəyişmir, yalnız <see cref="MatchConfidence.ManualMatch"/> olur.</summary>
    public SalesReviewItem ConfirmMatch()
    {
        if (SuggestedEmployeeId is null)
            throw new InvalidOperationException(
                "Təyin olunmamış sətir təsdiqlənə bilməz — işçi seçilməlidir.");
        return this with { Confidence = MatchConfidence.ManualMatch };
    }
}
