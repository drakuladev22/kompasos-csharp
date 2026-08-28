using System;

namespace KompasOS.Core.Domain.PosThresholds;

/// <summary>
/// SPEC Faza 4 — POS Səlahiyyət Siyasəti aqreqatı (Python <c>pos_threshold.py</c> köçürməsi).
/// <para>
/// <b>YALNIZ sənədləşdirmə/siyasət qeydi:</b> KompasOS-un öz kassa ekranı yoxdur, bu aqreqat
/// heç bir POS əməliyyatını yoxlamır, 1C-yə bağlı deyil. HR/audit «bu işçiyə hansı endirim
/// səlahiyyəti verilib?» sualının cavabıdır.
/// </para>
/// <para>
/// <b>İKİ AYRI HƏDD:</b>
/// (1) <see cref="MaxDiscountHardCeiling"/> — SXEM sərhədi (DB CHECK 0–100), Root-dan DƏYİŞMİR;
/// (2) <c>ceiling_pct</c> — Root siyasəti (<c>system_limits.POS_MAX_DISCOUNT_PCT_CEILING</c>) —
/// YALNIZ <see cref="SetThreshold"/>-da yoxlanır, BƏRPA zamanı yox (dünənki qeydlər geriyə dönük
/// pozulmasın — Feature Toggle retroaktiv təsir etmir prinsipi).
/// </para>
/// </summary>
public sealed class PosPermissionThreshold : AggregateRoot
{
    /// <summary>SXEM sərhədi (migrations/018) — Root-dan dəyişmir.</summary>
    public const decimal MaxDiscountHardCeiling = 100m;
    public const decimal MinDiscountPct = 0m;
    /// <summary>Fallback — həqiqi mənbə <c>system_limits.POS_MAX_DISCOUNT_PCT_CEILING</c>.</summary>
    public const decimal DefaultDiscountCeiling = 100m;

    public PosPermissionThreshold(
        Guid thresholdId, Guid tenantId, Guid employeeId,
        decimal maxDiscountPct, bool canVoid, bool canRefund,
        string? note, Guid? updatedBy,
        DateTimeOffset createdAt, DateTimeOffset updatedAt,
        bool isActive = true,
        DateTimeOffset? deactivatedAt = null, Guid? deactivatedBy = null)
    {
        RequireUtc(createdAt, nameof(createdAt));
        RequireUtc(updatedAt, nameof(updatedAt));
        RequireHardBounds(maxDiscountPct);
        // chk_pos_threshold_deactivation güzgüsü.
        if (!isActive && (deactivatedAt is null || deactivatedBy is null))
            throw new InvalidOperationException(
                "Geri alınmış POS həddi deaktivasiya anını və şəxsini tələb edir.");
        if (deactivatedAt is DateTimeOffset dat) RequireUtc(dat, nameof(deactivatedAt));

        Id = thresholdId;
        TenantId = tenantId;
        EmployeeId = employeeId;
        MaxDiscountPct = maxDiscountPct;
        CanVoid = canVoid;
        CanRefund = canRefund;
        Note = note;
        UpdatedBy = updatedBy;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        IsActive = isActive;
        DeactivatedAt = deactivatedAt;
        DeactivatedBy = deactivatedBy;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public decimal MaxDiscountPct { get; private set; }
    public bool CanVoid { get; private set; }
    public bool CanRefund { get; private set; }
    public string? Note { get; private set; }
    public Guid? UpdatedBy { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public bool IsActive { get; private set; }
    public DateTimeOffset? DeactivatedAt { get; private set; }
    public Guid? DeactivatedBy { get; private set; }

    /// <summary>Həddi təyin edir/yeniləyir və (əvvəllər geri alınıbsa) YENİDƏN AKTİVLƏŞDİRİR.
    /// Root <paramref name="ceilingPct"/>-si SXEM sərhədini keçə bilməz — <c>min()</c> ən sərti seçir.</summary>
    public void SetThreshold(
        decimal maxDiscountPct, bool canVoid, bool canRefund,
        string? note, Guid updatedBy, DateTimeOffset now,
        decimal ceilingPct = DefaultDiscountCeiling)
    {
        RequireUtc(now, nameof(now));
        RequireHardBounds(maxDiscountPct);
        var effectiveCeiling = Math.Min(ceilingPct, MaxDiscountHardCeiling);
        if (maxDiscountPct > effectiveCeiling)
            throw new InvalidOperationException(
                $"Endirim faizi Root həddini ({effectiveCeiling}%) aşır.");

        MaxDiscountPct = maxDiscountPct;
        CanVoid = canVoid;
        CanRefund = canRefund;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        UpdatedBy = updatedBy;
        UpdatedAt = now;
        IsActive = true;
        DeactivatedAt = null;
        DeactivatedBy = null;
    }

    /// <summary>Səlahiyyəti geri alır — soft delete. Fiziki DELETE YOXDUR (audit).</summary>
    public void Revoke(Guid deactivatedBy, DateTimeOffset now)
    {
        RequireUtc(now, nameof(now));
        if (!IsActive)
            throw new InvalidOperationException("Bu POS səlahiyyəti artıq geri alınıb.");
        IsActive = false;
        DeactivatedAt = now;
        DeactivatedBy = deactivatedBy;
        UpdatedAt = now;
        UpdatedBy = deactivatedBy;
    }

    private static void RequireHardBounds(decimal maxDiscountPct)
    {
        if (maxDiscountPct < MinDiscountPct || maxDiscountPct > MaxDiscountHardCeiling)
            throw new InvalidOperationException(
                $"Endirim faizi {MinDiscountPct}–{MaxDiscountHardCeiling} arasında olmalıdır.");
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}
