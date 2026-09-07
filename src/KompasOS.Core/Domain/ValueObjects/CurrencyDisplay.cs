using System;
using System.Threading;

namespace KompasOS.Core.Domain.ValueObjects;

/// <summary>
/// #77 — göstərilən valyuta kodunun TƏK mənbəyi.
///
/// <para>
/// <b>Problem:</b> «AZN» sətri beş müstəqil yerdə sabit yazılmışdı — <see cref="Money"/>,
/// payslip PDF-i, aylıq Excel hesabatının format maskası, hesabat ekranının yekun sətri və
/// istisna mətnləri. Başqa bazarda işləyən müştəri üçün onu dəyişmək beş faylı redaktə edib
/// yenidən build etmək demək idi; birini unutmaq isə eyni ekranda İKİ fərqli valyuta
/// göstərərdi.
/// </para>
///
/// <para>
/// <b>Niyə <c>ISystemLimits</c>-dən BİRBAŞA oxunmur:</b> <see cref="Money.ToString"/> sinxron
/// və allokasiyasızdır — hər məbləğ formatı üçün DB sorğusu (async) etmək mümkün deyil, və
/// <c>.Result</c> gözləmək Python versiyasını donduran naxışın eynisidir. Ona görə dəyər
/// açılışda BİR dəfə oxunub buraya yazılır (<see cref="Configure"/>), oxu isə kilidsizdir.
/// </para>
///
/// <para>
/// <b>Niyə statik vəziyyət qəbul edilir:</b> valyuta QURAŞDIRMA səviyyəsindədir — bir kassa
/// PC-si eyni anda iki bazarın pulunu göstərmir. Tenant-a görə dəyişmə ehtiyacı yaransa,
/// <see cref="Configure"/> tenant dəyişəndə yenidən çağırılır.
/// </para>
/// </summary>
public static class CurrencyDisplay
{
    /// <summary>Fallback — <c>system_limits.CURRENCY_CODE</c> oxunmadıqda bu qalır.</summary>
    public const string DefaultCode = "AZN";

    private static string _code = DefaultCode;

    /// <summary>Cari valyuta kodu (ISO-4217, məs. <c>AZN</c>, <c>TRY</c>, <c>USD</c>).</summary>
    public static string Code => Volatile.Read(ref _code);

    /// <summary>
    /// Kodu tətbiq edir. <b>Yararsız dəyər sükutla qəbul edilmir</b> — boş və ya səhv uzunluqlu
    /// sətir bütün məbləğlərin yanındakı valyutanı itirərdi, yəni «50» rəqəmi nə olduğu bilinməz
    /// qalardı. Belə halda köhnə dəyər saxlanılır və <c>false</c> qaytarılır.
    /// </summary>
    /// <returns>Dəyər tətbiq olundusa <c>true</c>.</returns>
    public static bool Configure(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;

        var trimmed = code.Trim().ToUpperInvariant();
        // ISO-4217 kodu MƏHZ üç hərfdir. Uzunluq yoxlaması olmasaydı, paneldə səhvən yazılmış
        // «50 AZN nağd» kimi bir sətir hər məbləğin yanına düşərdi.
        if (trimmed.Length != 3) return false;
        foreach (var ch in trimmed)
        {
            if (ch is < 'A' or > 'Z') return false;
        }

        Volatile.Write(ref _code, trimmed);
        return true;
    }

    /// <summary>Testlər üçün başlanğıc vəziyyətə qaytarır.</summary>
    public static void ResetToDefault() => Volatile.Write(ref _code, DefaultCode);
}
