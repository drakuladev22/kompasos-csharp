using System;

namespace KompasOS.Core.Domain.Devices;

/// <summary>SPEC — cihazın rolu (hansı ekranların açılacağı).</summary>
public enum DeviceType
{
    /// <summary>Mağazadakı toxunma ekranı — işçi giriş/çıxışı.</summary>
    Kiosk = 0,
    /// <summary>Ofis/mağaza idarə kompüteri — admin panelləri.</summary>
    AdminPc = 1,
    /// <summary>Kamera operatorunun iş yeri — təsdiq növbəsi.</summary>
    CameraOperator = 2,
}

/// <summary>SPEC — cihazın qeydiyyat vəziyyəti.</summary>
public enum DeviceStatus
{
    /// <summary>Qeydiyyat yaradılıb, admin təsdiqi gözlənilir. Tətbiq İŞLƏMİR.</summary>
    PendingApproval = 0,
    /// <summary>Təsdiqlənib və filiala təyin edilib. Tətbiq işləyir.</summary>
    Active = 1,
    /// <summary>Admin bloklayıb və ya passivlik həddi keçib. Tətbiq İŞLƏMİR.</summary>
    Blocked = 2,
}

public static class DeviceStatusExtensions
{
    public static bool AllowsOperation(this DeviceStatus s) => s == DeviceStatus.Active;
}

/// <summary>
/// Aparat kimliyinin hash-i — XAM seriya nömrələri SAXLANILMIR.
/// <para>
/// Xam dəyər (anakart seriyası, disk seriyası, machine GUID) saxlansaydı,
/// baza sızması müştərinin bütün avadanlıq inventarını verərdi. Hash müqayisə
/// üçün kifayətdir: «dəyişdimi» sualı, «nədir» sualı deyil.
/// </para>
/// </summary>
public readonly record struct DeviceFingerprint
{
    public const int HashLength = 32;

    public string Value { get; }

    public DeviceFingerprint(string value)
    {
        if (value is null || value.Length != HashLength)
            throw new ArgumentException(
                $"Fingerprint hash-i {HashLength} simvol olmalıdır, faktiki {value?.Length ?? 0}.",
                nameof(value));
        Value = value;
    }

    public override string ToString() => Value;
}
