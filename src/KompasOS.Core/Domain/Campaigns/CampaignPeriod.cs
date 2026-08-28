using System;

namespace KompasOS.Core.Domain.Campaigns;

/// <summary>
/// SPEC v2 Faza 6.4 — Promosyon dövr aqreqatı (Python <c>campaign_periods.py</c> köçürməsi).
/// <para>
/// <b>NİYƏ SAGA DEYİL:</b> hər əməliyyat TƏK aqreqata (bir <c>campaign_periods</c> sətrinə)
/// toxunur — audit ilə birlikdə eyni tranzaksiyadadır. Uğursuzluqda rollback tam bərpadır.
/// </para>
/// <para>
/// <b>TARİX YOXLAMASI İKİ YERDƏDİR:</b> <c>end_date &gt;= start_date</c> DB CHECK-idir
/// (<c>chk_campaign_period_dates</c>) və burada da yoxlanılır — CLAUDE.md §5-in
/// «hər qayda iki yerdə» prinsipinin adi tətbiqi.
/// </para>
/// </summary>
public sealed class CampaignPeriod : AggregateRoot
{
    /// <summary>Adın minimum uzunluğu — DB <c>CHECK (char_length(trim(name)) &gt;= 2)</c> güzgüsü.</summary>
    public const int MinNameLength = 2;

    public CampaignPeriod(Guid id, Guid tenantId, string name, DateOnly startDate, DateOnly endDate,
        Guid createdBy, DateTimeOffset createdAt, bool isActive = true)
    {
        var cleaned = (name ?? string.Empty).Trim();
        if (cleaned.Length < MinNameLength)
            throw new ArgumentException($"Kampaniya adı ən azı {MinNameLength} simvol olmalıdır.", nameof(name));
        if (endDate < startDate)
            throw new ArgumentException("Bitmə tarixi başlanğıcdan əvvəl ola bilməz.", nameof(endDate));
        if (createdAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("createdAt UTC ofsetlə verilməlidir.", nameof(createdAt));
        Id = id; TenantId = tenantId; Name = cleaned;
        StartDate = startDate; EndDate = endDate;
        CreatedBy = createdBy; CreatedAt = createdAt; IsActive = isActive;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string Name { get; }
    public DateOnly StartDate { get; }
    public DateOnly EndDate { get; }
    public Guid CreatedBy { get; }
    public DateTimeOffset CreatedAt { get; }
    public bool IsActive { get; private set; }

    /// <summary>Soft-delete — köhnə kampaniya keçmiş nümunənin HİSSƏSİDİR
    /// (bax <c>domain/value_objects/executive_digest.py</c> ilə eyni fəlsəfə).</summary>
    public void Deactivate() => IsActive = false;
}
