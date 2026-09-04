using System;

namespace KompasOS.Core.Domain.Leaves;

/// <summary>
/// SPEC bölmə 4 — <c>[Vaxtı Əllə Təyin Et]</c> qeydi (Python <c>ManualOverride</c> köçürməsi).
/// <para>
/// M-5 üç sonluq: <see cref="Approve"/>, <see cref="Reject"/> (insan «yox»),
/// <see cref="ExpireAsRejected"/> (timeout — heç kim baxmadı → sükutla təsdiq YOX,
/// LƏĞV; orijinal vaxt qüvvədə qalır, fail-closed).
/// </para>
/// <para>
/// <b>İdempotent OLMAYAN üç dəst:</b> operator öz override-ını özü təsdiqləyə/rədd edə
/// bilməz (vəzifə ayrılığı); rədd edilmiş override dirildilə bilməz; təsdiq gözləyən
/// override <see cref="IsEffective"/>-də HEÇ NƏYƏ təsir etmir (M-5 fail-closed).
/// </para>
/// </summary>
public sealed class ManualOverride
{
    /// <summary>Rədd səbəbi minimum uzunluğu — <c>Root parametri deyil</c>, insan-erqonomikası.</summary>
    public const int MinReasonLength = 10;

    public ManualOverride(
        Guid operatorId,
        DateTimeOffset systemTime,
        DateTimeOffset overriddenTime,
        string reason,
        int deltaMinutes,
        bool requiresDualControl)
    {
        RequireUtc(systemTime, nameof(systemTime));
        RequireUtc(overriddenTime, nameof(overriddenTime));
        OperatorId = operatorId;
        SystemTime = systemTime;
        OverriddenTime = overriddenTime;
        Reason = reason;
        DeltaMinutes = deltaMinutes;
        RequiresDualControl = requiresDualControl;
    }

    public Guid OperatorId { get; }
    public DateTimeOffset SystemTime { get; }
    public DateTimeOffset OverriddenTime { get; }
    public string Reason { get; }
    public int DeltaMinutes { get; }
    public bool RequiresDualControl { get; }

    public Guid? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    /// <summary>`RejectedBy is null`, lakin `RejectedAt` doludursa — qərarı İNSAN deyil,
    /// timeout verib (planlaşdırılmış iş). Fərq iki fərqli status yaratmadan `RejectedBy`
    /// dolu/boş olması ilə görünür (M-5 DB enum-unu genişləndirməkdən üstündür).</summary>
    public Guid? RejectedBy { get; private set; }
    public DateTimeOffset? RejectedAt { get; private set; }
    public string? RejectionReason { get; private set; }

    public bool IsRejected => RejectedAt is not null;
    public bool IsPendingApproval => RequiresDualControl && ApprovedBy is null && !IsRejected;

    /// <summary>Vaxt hesablamasında NƏZƏRƏ ALINIRMI. Fail-closed: təsdiq gözləyən düzəliş —
    /// nə cəriməyə, nə ekran vaxtına təsir edir (M-5).</summary>
    public bool IsEffective => !IsRejected && !IsPendingApproval;

    public void Approve(Guid approverId, DateTimeOffset approvedAt)
    {
        RequireUtc(approvedAt, nameof(approvedAt));
        if (approverId == OperatorId)
            throw new InvalidOperationException(
                "Operator öz override-ını özü təsdiqləyə bilməz (vəzifə ayrılığı).");
        if (IsRejected)
            throw new InvalidOperationException(
                "Rədd edilmiş və ya müddəti bitmiş vaxt düzəlişi təsdiqlənə bilməz.");
        if (ApprovedBy is not null)
            throw new InvalidOperationException("Bu vaxt düzəlişi artıq təsdiqlənib.");
        ApprovedBy = approverId;
        ApprovedAt = approvedAt;
    }

    /// <summary>İnsan tərəfindən rədd — səbəb məcburidir.</summary>
    public void Reject(Guid approverId, DateTimeOffset rejectedAt, string reason)
    {
        if (approverId == OperatorId)
            throw new InvalidOperationException(
                "Operator öz vaxt düzəlişini özü rədd edə bilməz (vəzifə ayrılığı).");
        if (!IsPendingApproval)
            throw new InvalidOperationException(
                "Yalnız ikinci təsdiq gözləyən vaxt düzəlişi rədd edilə bilər.");
        WriteRejection(approverId, rejectedAt, reason);
    }

    /// <summary>Timeout — qərarı heç kim vermədi. `RejectedBy = null`.</summary>
    public void ExpireAsRejected(DateTimeOffset now, int waitingMinutes, int timeoutMinutes)
    {
        WriteRejection(null, now,
            $"Təsdiq müddəti bitdi ({waitingMinutes} dəqiqə, hədd {timeoutMinutes}) — " +
            "sorğu avtomatik ləğv olundu, orijinal vaxt qüvvədə qaldı.");
    }

    /// <summary>Neçə dəqiqədir ikinci təsdiq gözləyir (timeout ölçüsü).</summary>
    /// <remarks>
    /// BUG FIX: əvvəl <c>(int)</c> KƏSİRDİ — timeout həddi 60 dəqiqə olduqda 59:59 gözləmə
    /// <c>59</c> sayılıb <see cref="LeaveRequest.ExpireOverride"/>-dan düşürdü və gözləyən
    /// düzəliş bir dövr də «asılı» qalırdı. Tavan yuvarlaqlaşdırma fail-closed istiqamətdədir:
    /// təsdiqsiz düzəliş vaxtında LƏĞV olunur, orijinal vaxt qüvvədə qalır (bax MinuteRounding).
    /// </remarks>
    public int WaitingMinutes(DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        return MinuteRounding.CeilingMinutes(now - SystemTime);
    }

    /// <summary>
    /// K-16 — <c>manual_time_overrides</c> sətrindən BƏRPA.
    /// <para>
    /// <b>Vəziyyət maşınından KEÇMİR:</b> <see cref="Approve"/>/<see cref="Reject"/> təkrar
    /// icra edilsəydi hər oxunuşda «operator öz override-ını özü təsdiqləyə bilməz» kimi
    /// qaydalar yenidən yoxlanardı və keçmişdə yazılmış sətir bugünkü qaydaya görə oxuna
    /// bilməzdi. Naxış <c>Fine.Reconstitute</c> / <c>LeaveRequest.Reconstitute</c> ilə eynidir.
    /// </para>
    /// <para>
    /// <b>Niyə bu metod indi lazım oldu:</b> C# tərəfdə override HEÇ VAXT DB-yə yazılmırdı və
    /// oxunmurdu — <c>LeaveRequest.Reconstitute</c> <c>Override</c>-ı <c>null</c> qoyurdu.
    /// Nəticədə 30+ dəqiqəlik düzəliş tətbiq ediləndən sonra proqram sətri yenidən oxuyanda
    /// «gözləyən override yoxdur» görürdü: ikinci təsdiq FİZİKİ OLARAQ mümkün deyildi və
    /// operator təkrar cəhd də edə bilmirdi (<c>RequireNoPendingOverride</c> yalnız yaddaşda
    /// işləyirdi). Bax K-16.
    /// </para>
    /// </summary>
    /// <param name="rejectedBy"><c>null</c> + dolu <paramref name="rejectedAt"/> = qərarı
    /// İNSAN deyil, timeout verib (M-5).</param>
    public static ManualOverride Reconstitute(
        Guid operatorId,
        DateTimeOffset systemTime,
        DateTimeOffset overriddenTime,
        string reason,
        int deltaMinutes,
        bool requiresDualControl,
        Guid? approvedBy,
        DateTimeOffset? approvedAt,
        Guid? rejectedBy,
        DateTimeOffset? rejectedAt,
        string? rejectionReason)
    {
        var over = new ManualOverride(
            operatorId, systemTime, overriddenTime, reason, deltaMinutes, requiresDualControl)
        {
            ApprovedBy = approvedBy,
            ApprovedAt = approvedAt,
            RejectedBy = rejectedBy,
            RejectedAt = rejectedAt,
            RejectionReason = rejectionReason,
        };
        return over;
    }

    private void WriteRejection(Guid? rejectedBy, DateTimeOffset rejectedAt, string reason)
    {
        RequireUtc(rejectedAt, nameof(rejectedAt));
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinReasonLength)
            throw new InvalidOperationException(
                $"Rədd səbəbi minimum {MinReasonLength} simvol olmalıdır.");
        RejectedBy = rejectedBy;
        RejectedAt = rejectedAt;
        RejectionReason = cleaned;
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}
