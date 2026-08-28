using System;

namespace KompasOS.Core.Domain.Reminders;

/// <summary>Bir müştərinin ödəniş vəziyyəti — Master Lisenziya Panelindəki sətrin mənbəyi.</summary>
public sealed record TenantBilling(
    string TenantId, string TenantName, string ContactEmail, DateOnly? ExpiresOn)
{
    public int? DaysUntilExpiry(DateOnly today) =>
        ExpiresOn is null ? (int?)null : ExpiresOn.Value.DayNumber - today.DayNumber;
}

/// <summary>
/// SPEC bölmə 8 — Master Lisenziya Panelinin ödəniş xatırlatması
/// (Python <c>payment_reminders.py</c> köçürməsi).
/// <para>
/// <b>SABİT CƏDVƏL — HƏR GÜN DEYİL:</b> <c>T-7, T-3, T-1, T+1, T+7</c>. Gündəlik xatırlatma
/// müştərini süzgəcə salmağa məcbur edirdi (bax Python modul başlığı).
/// </para>
/// <para>
/// <b>İDEMPOTENTLIK ACARI — <see cref="StageKey"/>:</b> «tenant + mərhələ» birləşməsi;
/// planlayıcı yenidən başlasa da eyni mərhələ İKİNCİ DƏFƏ göndərilmir.
/// </para>
/// </summary>
public sealed record ReminderMessage(
    string TenantId, string TenantName, string ContactEmail,
    int OffsetDays, string TitleAz, string BodyAz)
{
    /// <summary>Müddət ARTIQ bitibmi (müsbət offset = SONRA).</summary>
    public bool IsOverdue => OffsetDays > 0;

    /// <summary>İdempotentlik açarı — «tenant + mərhələ». Format: <c>tenantId:±N</c>.</summary>
    public string StageKey => $"{TenantId}:{OffsetDays:+#;-#;+0}";
}
