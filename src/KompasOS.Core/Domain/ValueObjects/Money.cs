using System;
using System.Globalization;

namespace KompasOS.Core.Domain.ValueObjects;

/// <summary>
/// AZN pul dəyəri — dəyişməz, cərimə/premiya/geri qaytarma üçün mənfi ola bilər.
/// <para>QAYDA: pul HEÇ VAXT <c>double</c>/<c>float</c> ilə təmsil olunmur;
/// <c>decimal</c> + açıq yuvarlaqlaşdırma. Python <c>Money</c> value object-inin köçürməsi.</para>
/// </summary>
public readonly struct Money : IEquatable<Money>, IComparable<Money>
{
    /// <summary>
    /// Göstərilən valyuta kodu — <see cref="CurrencyDisplay"/>-dan gəlir (#77).
    /// Əvvəl <c>const "AZN"</c> idi: müştəri başqa bazarda işləsəydi kod dəyişikliyi
    /// tələb olunardı və eyni sətri daşıyan digər dörd yer unudula bilərdi.
    /// </summary>
    public static string Currency => CurrencyDisplay.Code;
    public const int DecimalPlaces = 2;

    /// <summary>DB-dəki NUMERIC(10, 2) limiti.</summary>
    public static readonly decimal MaxAmount = 99_999_999.99m;

    public decimal Amount { get; }

    public Money(decimal amount)
    {
        if (Math.Abs(amount) > MaxAmount)
            throw new ArgumentOutOfRangeException(nameof(amount),
                $"Məbləğ {MaxAmount} {CurrencyDisplay.Code} limitini aşır: {amount}");
        // Mühasibatlıq konvensiyası: ROUND_HALF_UP (Python-un ROUND_HALF_EVEN-i deyil).
        Amount = Math.Round(amount, DecimalPlaces, MidpointRounding.AwayFromZero);
    }

    public static Money Zero => new(0m);
    public static Money FromMinorUnits(long qapiks) => new(qapiks / 100m);

    public static Money Parse(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) throw new ArgumentException("Boş məbləğ.", nameof(s));
        if (!decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v))
            throw new FormatException($"Yararsız məbləğ: '{s}'");
        return new Money(v);
    }

    public static bool TryParse(string? s, out Money value)
    {
        value = Zero;
        if (string.IsNullOrWhiteSpace(s)) return false;
        if (!decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return false;
        if (Math.Abs(v) > MaxAmount) return false;
        value = new Money(v);
        return true;
    }

    public bool IsZero => Amount == 0m;
    public bool IsPositive => Amount > 0m;
    public bool IsNegative => Amount < 0m;

    public Money Abs() => new(Math.Abs(Amount));
    public Money Negate() => new(-Amount);

    public static Money operator +(Money a, Money b) => new(a.Amount + b.Amount);
    public static Money operator -(Money a, Money b) => new(a.Amount - b.Amount);
    public static Money operator *(Money a, decimal factor) => new(a.Amount * factor);
    public static Money operator /(Money a, decimal divisor) => new(a.Amount / divisor);
    public static bool operator ==(Money a, Money b) => a.Amount == b.Amount;
    public static bool operator !=(Money a, Money b) => a.Amount != b.Amount;
    public static bool operator <(Money a, Money b) => a.Amount < b.Amount;
    public static bool operator >(Money a, Money b) => a.Amount > b.Amount;
    public static bool operator <=(Money a, Money b) => a.Amount <= b.Amount;
    public static bool operator >=(Money a, Money b) => a.Amount >= b.Amount;

    public int CompareTo(Money other) => Amount.CompareTo(other.Amount);
    public bool Equals(Money other) => Amount == other.Amount;
    public override bool Equals(object? obj) => obj is Money m && Equals(m);
    public override int GetHashCode() => Amount.GetHashCode();
    public override string ToString() => $"{Amount.ToString("F2", CultureInfo.InvariantCulture)} {Currency}";
    public string ToDbString() => Amount.ToString("F2", CultureInfo.InvariantCulture);
}
