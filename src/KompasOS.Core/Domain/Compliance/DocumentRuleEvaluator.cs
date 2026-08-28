using System.Collections.Generic;

namespace KompasOS.Core.Domain.Compliance;

/// <summary>
/// SPEC Faza 7 — Python <c>domain/document_rules.py</c> köçürməsi. İstinad tarixinə
/// görə aktiv-bloklayıcı sənədlərin vəziyyətini qiymətləndirən SAF funksiya.
/// <para>
/// <b>Niyə saf funksiya, aqreqat deyil:</b> heç nə mutasiya etmir, hadisə yaymır —
/// nəticə <c>ShiftPlanning</c> ekranında məsləhət kartıdır və planı bloklamır
/// (fail-open, susan qayda admin işini dayandırmamalıdır).
/// </para>
/// </summary>
public static class DocumentRuleEvaluator
{
    /// <summary>
    /// Xəbərdarlıq eşiyi — bitmə tarixinə bu qədər gün qalanda «Expiring» tapıntısı yaranır.
    /// FALLBACK-dır (həqiqi mənbə <c>system_limits</c>: <c>DOCUMENT_EXPIRY_WARNING_DAYS</c>).
    /// </summary>
    public const int DefaultExpiryWarningDays = 14;

    public static IReadOnlyList<DocumentRuleFinding> Evaluate(
        DateOnly referenceDate,
        IReadOnlyList<BlockingDocumentSnapshot> blockingDocuments,
        int expiryWarningDays = DefaultExpiryWarningDays)
    {
        var findings = new List<DocumentRuleFinding>();
        foreach (var doc in blockingDocuments)
        {
            if (doc.ExpiryDate is not { } expiry) continue;
            var days = expiry.DayNumber - referenceDate.DayNumber;
            if (days < 0)
                findings.Add(new DocumentRuleFinding(doc.DocType, doc.DocNumber, expiry, DocumentFindingSeverity.Expired, days));
            else if (days <= expiryWarningDays)
                findings.Add(new DocumentRuleFinding(doc.DocType, doc.DocNumber, expiry, DocumentFindingSeverity.Expiring, days));
        }
        return findings;
    }
}
