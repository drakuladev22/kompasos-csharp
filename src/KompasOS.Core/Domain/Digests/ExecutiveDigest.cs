using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Digests;

/// <summary>Xülasə tezliyi — planlayıcının dəstəklədiyi cədvəllər.</summary>
public enum DigestFrequency
{
    Daily = 0,
    Weekly = 1,
    /// <summary>Value-object-də var, planlayıcı hələ dəstəkləmir — <c>_due_window</c>-də həmişə <c>null</c>.</summary>
    Monthly = 2,
}

public static class DigestFrequencyExtensions
{
    public static string LabelAz(this DigestFrequency f) => f switch
    {
        DigestFrequency.Daily => "Gündəlik",
        DigestFrequency.Weekly => "Həftəlik",
        DigestFrequency.Monthly => "Aylıq",
        _ => f.ToString(),
    };
    public static bool IsScheduled(this DigestFrequency f) => f is DigestFrequency.Daily or DigestFrequency.Weekly;
}

/// <summary>Xülasə metrikləri — kataloq açarları.</summary>
public enum DigestMetric
{
    FineCount = 0,
    OvertimeHours = 1,
    TurnoverRisk = 2,
    OpenExceptionCount = 3,
    LateCheckInCount = 4,
}

/// <summary>
/// SPEC kompas1.md Faza 6 — İcra Xülasəsi konfiqurasiyası
/// (Python <c>domain/value_objects/executive_digest.py</c> köçürməsi).
/// <para>
/// <b>İKİ HƏQİQƏT MƏNBƏYİ:</b> <c>system_limits</c> = SİYASƏT (metrik kataloqu, defolt tezlik);
/// bu aqreqat = FAKTİKİ SEÇİM + <see cref="LastSentAt"/> VƏZİYYƏTİ. Metrik kataloqu daralanda
/// mövcud sətir DƏYİŞMİR — çıxarılmış açar sadəcə SÜKUTLA atılır (Feature Toggle retroaktiv
/// təsir etmir prinsipi).
/// </para>
/// </summary>
public sealed class ExecutiveDigestConfig : AggregateRoot
{
    public ExecutiveDigestConfig(
        Guid? id, Guid tenantId, string recipientRole,
        DigestFrequency frequency, IReadOnlyList<DigestMetric> metrics,
        Guid createdBy, DateTimeOffset? lastSentAt = null, bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(recipientRole))
            throw new ArgumentException("recipientRole boş ola bilməz.", nameof(recipientRole));
        Id = id;
        TenantId = tenantId;
        RecipientRole = recipientRole;
        Frequency = frequency;
        Metrics = metrics.Distinct().ToList();
        CreatedBy = createdBy;
        LastSentAt = lastSentAt;
        IsActive = isActive;
    }

    public Guid? Id { get; private set; }
    public Guid TenantId { get; }
    public string RecipientRole { get; }
    public DigestFrequency Frequency { get; }
    public IReadOnlyList<DigestMetric> Metrics { get; }
    public Guid CreatedBy { get; }
    public DateTimeOffset? LastSentAt { get; private set; }
    public bool IsActive { get; private set; }

    public void MarkSaved(Guid id) => Id ??= id;
    public void MarkSent(DateTimeOffset at) => LastSentAt = at;
    public void Deactivate() => IsActive = false;
}
