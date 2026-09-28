using System;

namespace KompasOS.Core.Domain.Rewards;

/// <summary>Hədiyyə sorğusunun vəziyyəti — DB <c>kompasos.redemption_status</c> ilə eyni.</summary>
public enum RedemptionStatus
{
    /// <summary>İşçi istədi — xal BLOKLANIB, hədiyyə ilə məşğul olan şəxsin qərarını gözləyir.</summary>
    Requested,

    /// <summary>Təsdiqləndi — hazırlanır. Xal bloklu qalır.</summary>
    Approved,

    /// <summary>Rədd edildi — xal işçiyə QAYTARILDI, stok bərpa olundu.</summary>
    Rejected,

    /// <summary>Göndərildi / təhvil verildi — son vəziyyət, xal xərclənib.</summary>
    Fulfilled,
}

public static class RedemptionStatusExtensions
{
    public static string ToDb(this RedemptionStatus s) => s switch
    {
        RedemptionStatus.Requested => "REQUESTED",
        RedemptionStatus.Approved => "APPROVED",
        RedemptionStatus.Rejected => "REJECTED",
        RedemptionStatus.Fulfilled => "FULFILLED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, null),
    };

    public static RedemptionStatus FromDb(string value) => value switch
    {
        "REQUESTED" => RedemptionStatus.Requested,
        "APPROVED" => RedemptionStatus.Approved,
        "REJECTED" => RedemptionStatus.Rejected,
        "FULFILLED" => RedemptionStatus.Fulfilled,
        _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Naməlum hədiyyə sorğusu vəziyyəti."),
    };

    /// <summary>İşçinin gördüyü mətn (sahib: «satıcıya sadəcə gözləyir düşsün, göndərilibsə göndərildi»).</summary>
    public static string ToAzLabel(this RedemptionStatus s) => s switch
    {
        RedemptionStatus.Requested => "Gözləyir",
        RedemptionStatus.Approved => "Təsdiqləndi — hazırlanır",
        RedemptionStatus.Rejected => "Rədd edildi",
        RedemptionStatus.Fulfilled => "Göndərildi",
        _ => s.ToString(),
    };

    /// <summary>Xal hələ də bu sorğuya bağlıdırmı (balansdan çıxılır).</summary>
    public static bool HoldsPoints(this RedemptionStatus s) => s is not RedemptionStatus.Rejected;
}

/// <summary>
/// Hədiyyə sorğusu — işçi xalını hədiyyəyə dəyişir (<c>kompasos.reward_redemptions</c>, SPEC bölmə 6).
///
/// <para>
/// <b>Xal sorğu anında BLOKLANIR, silinmir:</b> <c>points_ledger</c>-ə mənfi sətir yazılmır.
/// Balans = qazanılan − bloklanan (<see cref="RedemptionStatusExtensions.HoldsPoints"/>). Rədd
/// halında sadəcə vəziyyət dəyişir və xal öz-özünə geri qayıdır — iki yerdə hesab aparılmır.
/// </para>
///
/// <para>
/// <b>Vəzifə ayrılığı:</b> öz sorğusunu heç kim təsdiqləyə/göndərə bilməz (tapşırıq sübutundakı
/// «icraçı öz sübutunu təsdiqləyə bilməz» qaydası ilə eyni) — hədiyyə ilə məşğul olan şəxs də
/// xal qazana bilir və öz hədiyyəsini özü «göndərdi» deyə bilməməlidir.
/// </para>
/// </summary>
public sealed class RewardRedemption : AggregateRoot
{
    public const int MinRejectReasonLength = 10;

    private RewardRedemption(
        Guid id, Guid tenantId, Guid rewardId, Guid employeeId, int pointsSpent, string rewardName,
        RedemptionStatus status, DateTimeOffset createdAt, Guid? decidedBy, DateTimeOffset? decidedAt,
        string? decisionNote, DateTimeOffset? fulfilledAt)
    {
        Id = id;
        TenantId = tenantId;
        RewardId = rewardId;
        EmployeeId = employeeId;
        PointsSpent = pointsSpent;
        RewardName = rewardName;
        Status = status;
        CreatedAt = createdAt;
        DecidedBy = decidedBy;
        DecidedAt = decidedAt;
        DecisionNote = decisionNote;
        FulfilledAt = fulfilledAt;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid RewardId { get; }
    public Guid EmployeeId { get; }
    public int PointsSpent { get; }

    /// <summary>İstəndiyi andakı ad — kataloq sonradan dəyişsə də işçi nə istədiyini görür.</summary>
    public string RewardName { get; }

    public RedemptionStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public Guid? DecidedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }
    public DateTimeOffset? FulfilledAt { get; private set; }

    /// <summary>İşçinin yeni sorğusu. Balans və stok yoxlaması repozitoriyanın ATOMİK yazısındadır.</summary>
    public static RewardRedemption Request(Guid id, Reward reward, Guid employeeId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reward);
        if (!reward.IsAvailable) throw new InvalidOperationException("Bu hədiyyə hazırda istənilə bilməz.");
        if (employeeId == Guid.Empty) throw new ArgumentException("İşçi kimliyi boş ola bilməz.", nameof(employeeId));

        var r = new RewardRedemption(id, reward.TenantId, reward.Id, employeeId, reward.CostPoints, reward.Name,
            RedemptionStatus.Requested, now, null, null, null, null);
        r.RecordEvent(new RewardRequestedEvent(r.Id, r.TenantId, employeeId, reward.Name, reward.CostPoints, now));
        return r;
    }

    public static RewardRedemption Reconstitute(
        Guid id, Guid tenantId, Guid rewardId, Guid employeeId, int pointsSpent, string rewardName,
        RedemptionStatus status, DateTimeOffset createdAt, Guid? decidedBy, DateTimeOffset? decidedAt,
        string? decisionNote, DateTimeOffset? fulfilledAt) =>
        new(id, tenantId, rewardId, employeeId, pointsSpent, rewardName, status, createdAt,
            decidedBy, decidedAt, decisionNote, fulfilledAt);

    public void Approve(Guid actorId, DateTimeOffset now)
    {
        EnsureNotSelf(actorId);
        if (Status != RedemptionStatus.Requested)
            throw new InvalidOperationException("Yalnız gözləyən sorğu təsdiqlənə bilər.");
        Status = RedemptionStatus.Approved;
        DecidedBy = actorId;
        DecidedAt = now;
        RecordEvent(new RewardRedemptionDecidedEvent(Id, TenantId, EmployeeId, actorId, RewardName, Status, null, now));
    }

    /// <summary>Göndərildi. Gözləyən sorğu birbaşa göndərilə bilər — «təsdiq» ayrıca addım məcburi deyil.</summary>
    public void Fulfil(Guid actorId, DateTimeOffset now)
    {
        EnsureNotSelf(actorId);
        if (Status is not (RedemptionStatus.Requested or RedemptionStatus.Approved))
            throw new InvalidOperationException("Bu sorğu artıq bağlanıb.");
        Status = RedemptionStatus.Fulfilled;
        DecidedBy ??= actorId;
        DecidedAt ??= now;
        FulfilledAt = now;
        RecordEvent(new RewardRedemptionDecidedEvent(Id, TenantId, EmployeeId, actorId, RewardName, Status, null, now));
    }

    /// <summary>Rədd — xal geri qayıdır. Səbəb məcburidir (işçi niyə xalının qaytarıldığını bilməlidir).</summary>
    public void Reject(Guid actorId, DateTimeOffset now, string reason)
    {
        EnsureNotSelf(actorId);
        var note = (reason ?? string.Empty).Trim();
        if (note.Length < MinRejectReasonLength)
            throw new InvalidOperationException($"Rədd səbəbi ən azı {MinRejectReasonLength} simvol olmalıdır.");
        if (Status is not (RedemptionStatus.Requested or RedemptionStatus.Approved))
            throw new InvalidOperationException("Bu sorğu artıq bağlanıb.");
        Status = RedemptionStatus.Rejected;
        DecidedBy = actorId;
        DecidedAt = now;
        DecisionNote = note;
        RecordEvent(new RewardRedemptionDecidedEvent(Id, TenantId, EmployeeId, actorId, RewardName, Status, note, now));
    }

    private void EnsureNotSelf(Guid actorId)
    {
        if (actorId == EmployeeId)
            throw new SelfDecisionException("Öz hədiyyə sorğunuz barədə qərar verə bilməzsiniz.");
    }
}

public sealed class SelfDecisionException : InvalidOperationException
{
    public SelfDecisionException(string message) : base(message) { }
}

/// <summary>İşçi hədiyyə istədi — hədiyyə ilə məşğul olanlara (<c>can_fulfil_rewards</c>) bildiriş.</summary>
public sealed record RewardRequestedEvent(
    Guid RedemptionId, Guid TenantId, Guid EmployeeId, string RewardName, int Points,
    DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Sorğu barədə qərar — işçiyə bildiriş (təsdiq / göndərildi / rədd + səbəb).</summary>
public sealed record RewardRedemptionDecidedEvent(
    Guid RedemptionId, Guid TenantId, Guid EmployeeId, Guid ActorId, string RewardName,
    RedemptionStatus Status, string? Reason, DateTimeOffset OccurredAt) : IDomainEvent;
