using System;
using System.Text;

namespace KompasOS.Core.Domain.Employees;

/// <summary>
/// Bildiriş/əlaqə üçün telefon nömrəsi — dəyişməz value object.
/// <para>
/// AZ nömrəsi bir neçə formatda yazıla bilər: "+994 50 123 45 67",
/// "0501234567", "994501234567". Ölkə kodu və sıfır prefiksi normallaşmadan
/// sonra fərqli qalır, ona görə müqayisə abunəçi hissəsinin son
/// <see cref="SignificantDigits"/> rəqəmi üzərində aparılır — Python
/// <c>_phone_digits</c>-in birbaşa ekvivalenti.
/// </para>
/// </summary>
public readonly record struct EmployeePhoneNumber
{
    /// <summary>AZ abunəçi rəqəm sayı (ölkə kodu və "0" trunk prefiksi istisna).</summary>
    public const int SignificantDigits = 9;

    /// <summary>Xam giriş — göstərilməsi üçün.</summary>
    public string Raw { get; }

    /// <summary>Yalnız rəqəmlərdən ibarət normal forma.</summary>
    public string Digits { get; }

    public EmployeePhoneNumber(string raw)
    {
        if (raw is null) throw new ArgumentNullException(nameof(raw));
        Raw = raw.Trim();
        if (Raw.Length == 0)
            throw new ArgumentException("Telefon nömrəsi boş ola bilməz.", nameof(raw));

        var sb = new StringBuilder(Raw.Length);
        foreach (var c in Raw)
        {
            if (c >= '0' && c <= '9') sb.Append(c);
        }
        Digits = sb.ToString();
        if (Digits.Length < SignificantDigits)
            throw new ArgumentException(
                $"Telefonun rəqəm sayı ən azı {SignificantDigits} olmalıdır: {raw}",
                nameof(raw));
    }

    /// <summary>Son 9 rəqəm — ölkə kodu/prefiks fərqindən asılı olmayan müqayisə açarı.</summary>
    public string CompareTail => Digits.Substring(Digits.Length - SignificantDigits);

    /// <summary>Ölkə kodu/prefiksdən asılı olmayan bərabərlik.</summary>
    public bool Matches(EmployeePhoneNumber other) => CompareTail == other.CompareTail;

    public override string ToString() => Raw;
}
