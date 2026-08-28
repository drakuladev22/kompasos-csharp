using System;

namespace KompasOS.Core.Domain.Licensing;

/// <summary>SPEC Faza 3.11 — <c>license_tenants</c> sətrindən HESABLANAN status.</summary>
public enum LicenseState
{
    Active = 0,
    Grace = 1,
    Expired = 2,
    Blocked = 3,
}

/// <summary>
/// SPEC Faza 3.11 — Lisenziya statusunun DƏYİŞMƏZ anlıq görüntüsü.
/// <para>
/// <b>Niyə AggregateRoot deyil:</b> heç bir mutasiya metodu yoxdur — <see cref="Evaluate"/>
/// hər dəfə DB sətrindən (<c>license_tenants</c>) YENİDƏN hesablanır. Statusu DƏYİŞƏN kod
/// bu tərəfdə HEÇ VAXT olmur (Python <c>license_status.py</c> başlığı: "BURADA 'AKTİVLƏŞDİR'
/// METODU YOXDUR, VƏ BU QƏSDƏNDİR" — tenant-ın aktiv/deaktiv statusunu YALNIZ Vendor
/// Developer Panel-i dəyişə bilər, müştəri tərəfi belə oxumaqla məhdudlaşır).
/// </para>
/// </summary>
public sealed class LicenseStatus
{
    private LicenseStatus(
        Guid tenantId, LicenseState state, DateTimeOffset expiresAt,
        DateTimeOffset graceExpiresAt, bool isBlockedByVendor, DateTimeOffset evaluatedAt)
    {
        TenantId = tenantId;
        State = state;
        ExpiresAt = expiresAt;
        GraceExpiresAt = graceExpiresAt;
        IsBlockedByVendor = isBlockedByVendor;
        EvaluatedAt = evaluatedAt;
    }

    public Guid TenantId { get; }
    public LicenseState State { get; }
    public DateTimeOffset ExpiresAt { get; }
    public DateTimeOffset GraceExpiresAt { get; }
    public bool IsBlockedByVendor { get; }
    public DateTimeOffset EvaluatedAt { get; }

    /// <summary>Ekran/kiosk bu statusla İŞLƏMƏYƏ davam edə bilər (Active və ya Grace).</summary>
    public bool IsUsable => State is LicenseState.Active or LicenseState.Grace;

    /// <summary>
    /// Xam DB sahələrindən (<c>license_tenants.expires_at</c>, <c>grace_days</c>,
    /// <c>is_blocked</c>) statusu hesablayır. <paramref name="graceDays"/> VENDOR-un
    /// təyin etdiyi dəyərdir (DB sətrindən gəlir) — Root parametri DEYİL, çünki Root öz
    /// lisenziya güzəştini uzada bilsəydi, güzəşt mexanizminin ÖZÜ mənasını itirərdi
    /// (eyni fəlsəfə: "aktivləşdir metodu yoxdur").
    /// </summary>
    public static LicenseStatus Evaluate(
        Guid tenantId, DateTimeOffset expiresAt, int graceDays, bool isBlockedByVendor,
        DateTimeOffset now)
    {
        RequireUtc(expiresAt, nameof(expiresAt));
        RequireUtc(now, nameof(now));
        if (graceDays < 0)
            throw new ArgumentOutOfRangeException(nameof(graceDays), "Güzəşt günləri mənfi ola bilməz.");

        var graceExpiresAt = expiresAt.AddDays(graceDays);
        LicenseState state;
        if (isBlockedByVendor)
            state = LicenseState.Blocked;
        else if (now <= expiresAt)
            state = LicenseState.Active;
        else if (now <= graceExpiresAt)
            state = LicenseState.Grace;
        else
            state = LicenseState.Expired;

        return new LicenseStatus(tenantId, state, expiresAt, graceExpiresAt, isBlockedByVendor, now);
    }

    /// <summary>Müsbət ədəd — lisenziyanın (əsas müddət) bitməsinə neçə gün qalıb. Bitibsə <c>0</c>.</summary>
    public int DaysUntilExpiry() =>
        Math.Max(0, (int)Math.Ceiling((ExpiresAt - EvaluatedAt).TotalDays));

    /// <summary>Yalnız <see cref="LicenseState.Grace"/> vəziyyətində mənalıdır.</summary>
    public int? OfflineGraceDaysLeft() =>
        State == LicenseState.Grace
            ? Math.Max(0, (int)Math.Ceiling((GraceExpiresAt - EvaluatedAt).TotalDays))
            : null;

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}
