using System;

namespace KompasOS.Core.Domain.Compliance;

/// <summary>
/// SPEC Faza 7 (Python <c>document_compliance.py</c> köçürməsi) — bloklayıcı sənədin
/// AKTİV pəncərəsində müddət pozuntusu barədə tapıntı.
/// <para>
/// <b>Value object:</b> hesablama saf funksiyadır, hadisə yaymır — audit izini
/// <c>ShiftPlanning.apply_assignment</c>-ın <c>conflicts</c> after_state sahəsi daşıyır.
/// </para>
/// </summary>
public sealed record DocumentRuleFinding(
    string DocType,
    string? DocNumber,
    DateOnly ExpiryDate,
    DocumentFindingSeverity Severity,
    int DaysUntilExpiry)
{
    /// <summary>Bu tapıntı işçinin növbəyə TƏYİN OLUNMASINI hazırda maneə törədir?</summary>
    public bool IsBlockingNow => Severity == DocumentFindingSeverity.Expired;
}

/// <summary>Ciddilik pilləsi — «Expiring» xəbərdarlıq, «Expired» blok.</summary>
public enum DocumentFindingSeverity
{
    Expiring = 0,
    Expired = 1,
}

/// <summary>Bloklayıcı sənəd üçün immutabel snapshot — hesablama üçün istifadə olunur.</summary>
public sealed record BlockingDocumentSnapshot(
    string DocType,
    string? DocNumber,
    DateOnly? ExpiryDate);
