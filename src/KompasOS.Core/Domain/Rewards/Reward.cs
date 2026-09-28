using System;

namespace KompasOS.Core.Domain.Rewards;

/// <summary>
/// Hədiyyə kataloqunun bir sətri (<c>kompasos.rewards</c>) — işçinin satış xalını dəyişə
/// biləcəyi hədiyyə.
///
/// <para>
/// <b>Kim idarə edir:</b> <c>can_manage_rewards</c> sahibi (sahibin qərarı 2026-09-28: «hədiyyə
/// əlavə etmək üçün Root təyin etsin kim əlavə etsin, kim yox»). Defolt CEO; Root flag matrisində
/// istənilən vəzifəyə açıb-bağlaya bilər.
/// </para>
///
/// <para>
/// <b>Silinmir, passivləşdirilir:</b> keçmiş sorğular kataloq sətrinə FK ilə bağlıdır və
/// hədiyyənin adı sorğuda ayrıca da saxlanılır (<c>reward_name_snapshot</c>) — kataloq dəyişsə
/// belə işçi nə istədiyini görür.
/// </para>
/// </summary>
public sealed class Reward
{
    public const int MaxNameLength = 120;

    public Reward(Guid id, Guid tenantId, string name, int costPoints, int? stock, bool isActive, DateTimeOffset createdAt)
    {
        if (id == Guid.Empty) throw new ArgumentException("Hədiyyə kimliyi boş ola bilməz.", nameof(id));
        if (tenantId == Guid.Empty) throw new ArgumentException("Şirkət kimliyi boş ola bilməz.", nameof(tenantId));
        Id = id;
        TenantId = tenantId;
        CreatedAt = createdAt;
        IsActive = isActive;
        Change(name, costPoints, stock);
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string Name { get; private set; } = string.Empty;

    /// <summary>Hədiyyənin qiyməti (xal). Həmişə müsbət — DB-də də <c>CHECK (cost_points &gt; 0)</c>.</summary>
    public int CostPoints { get; private set; }

    /// <summary>Qalan say. <c>null</c> = hədsiz (məs. «bir günlük əlavə istirahət»).</summary>
    public int? Stock { get; private set; }

    public bool IsActive { get; private set; }
    public DateTimeOffset CreatedAt { get; }

    /// <summary>İşçi bu hədiyyəni indi istəyə bilərmi (aktiv və stok bitməyib).</summary>
    public bool IsAvailable => IsActive && Stock is null or > 0;

    public void Change(string name, int costPoints, int? stock)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0) throw new InvalidRewardException("Hədiyyənin adı boş ola bilməz.");
        if (trimmed.Length > MaxNameLength) throw new InvalidRewardException($"Hədiyyənin adı {MaxNameLength} simvoldan uzun ola bilməz.");
        if (costPoints <= 0) throw new InvalidRewardException("Hədiyyənin xal qiyməti müsbət olmalıdır.");
        if (stock is < 0) throw new InvalidRewardException("Stok mənfi ola bilməz.");
        Name = trimmed;
        CostPoints = costPoints;
        Stock = stock;
    }

    public void SetActive(bool active) => IsActive = active;
}

public sealed class InvalidRewardException : InvalidOperationException
{
    public InvalidRewardException(string message) : base(message) { }
}
