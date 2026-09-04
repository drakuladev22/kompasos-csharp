using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.UI.Views.Shared;

/// <summary>Maskalı kredensial dialoqunun hansı sirri topladığı.</summary>
public enum SecretKind
{
    /// <summary>Kiosk PIN-i — YALNIZ rəqəm (PIN-pad başqa simvol daxil edə bilmir).</summary>
    Pin,

    /// <summary>Admin-tier müvəqqəti şifrə — <see cref="PasswordPolicy"/> tələbləri.</summary>
    Password,
}

/// <summary>
/// <see cref="SecretInputWindow"/>-un SAF (WPF-siz) yoxlama qatı — ayrıca sinifdir ki,
/// pəncərə qurmadan test oluna bilsin.
///
/// <para>
/// <b>Qərar burada VERİLMİR, yalnız GÖSTƏRİLİR.</b> Həddlər və mürəkkəblik qaydaları
/// domendəndir (<see cref="PinPolicy"/>, <see cref="PasswordPolicy"/>) — bu sinif onları
/// çağırır və nəticəni istifadəçiyə göstərilən mətnə çevirir. Real qapı yenə də domendə
/// və use case-lərdədir; bu, sadəcə birinci (dərhal cavab verən) süzgəcdir.
/// </para>
///
/// <para>
/// <b>Y-57 — niyə lazım oldu.</b> Yeni PIN və yeni müvəqqəti şifrə əvvəl ümumi
/// <c>ReasonInputWindow</c>-dan, maskasız <c>TextBox</c>-dan toplanırdı və yeganə yoxlama
/// «uzunluq &gt;= minLength» idi. Nəticədə <c>«abcd»</c> tam qanuni PIN sayılırdı —
/// kiosk PIN-pad-ı isə yalnız rəqəm göndərir, yəni işçi öz terminalına HEÇ VAXT daxil
/// ola bilmirdi və səbəb heç yerdə görünmürdü.
/// </para>
/// </summary>
public static class SecretInputRules
{
    private static readonly Regex DigitsOnly = new(@"^\d+$", RegexOptions.Compiled);

    /// <summary>Sahəyə yazılan mətn parçası bu növ üçün qəbul edilirmi (klaviatura süzgəci).</summary>
    public static bool IsAcceptableInput(SecretKind kind, string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return kind != SecretKind.Pin || DigitsOnly.IsMatch(text);
    }

    /// <summary>Sahənin maksimum uzunluğu; <c>0</c> = limitsiz.</summary>
    public static int MaxLength(SecretKind kind)
        => kind == SecretKind.Pin ? PinPolicy.Default.MaxPinLength : 0;

    /// <summary>Sahənin altında daim görünən qayda mətni.</summary>
    public static string RuleHint(SecretKind kind) => kind switch
    {
        SecretKind.Pin =>
            $"PIN yalnız rəqəmlərdən ibarətdir ({PinPolicy.Default.MinPinLength}–" +
            $"{PinPolicy.Default.MaxPinLength} rəqəm). Kiosk PIN-pad-ı hərf göndərə bilmir.",
        _ =>
            $"Şifrə ən azı {PasswordPolicy.Default.MinLength} simvol olmalı, böyük və kiçik " +
            "hərf, rəqəm və xüsusi simvol daşımalıdır.",
    };

    /// <summary>Sahə etiketi.</summary>
    public static string PrimaryLabel(SecretKind kind)
        => kind == SecretKind.Pin ? "Yeni PIN" : "Yeni müvəqqəti şifrə";

    /// <summary>
    /// Problemi istifadəçi dilində qaytarır; <c>null</c> = qəbul edilir.
    /// Boş sahə üçün mətn qaytarılmır (hələ yazılmayıb — səhv deyil), lakin
    /// <see cref="IsAcceptable"/> onu da rədd edir.
    /// </summary>
    public static string? Describe(SecretKind kind, string? secret, string? confirm)
    {
        var value = secret ?? string.Empty;
        var repeat = confirm ?? string.Empty;

        if (value.Length == 0) return null;

        if (kind == SecretKind.Pin)
        {
            var policy = PinPolicy.Default;
            if (!DigitsOnly.IsMatch(value))
                return "PIN yalnız rəqəmlərdən ibarət ola bilər.";
            if (value.Length < policy.MinPinLength || value.Length > policy.MaxPinLength)
                return $"PIN {policy.MinPinLength}–{policy.MaxPinLength} rəqəm olmalıdır.";
        }
        else
        {
            var problems = PasswordPolicy.Default.Validate(value);
            if (problems.Count > 0) return PasswordPolicy.Describe(problems);
        }

        if (repeat.Length > 0 && !string.Equals(value, repeat, System.StringComparison.Ordinal))
            return "Təkrar sahəsi uyğun gəlmir.";

        return null;
    }

    /// <summary>«Təsdiqlə» düyməsinin açıq olub-olmaması.</summary>
    public static bool IsAcceptable(SecretKind kind, string? secret, string? confirm)
    {
        var value = secret ?? string.Empty;
        if (value.Length == 0) return false;
        if (!string.Equals(value, confirm ?? string.Empty, System.StringComparison.Ordinal)) return false;
        return Describe(kind, value, confirm) is null;
    }
}
