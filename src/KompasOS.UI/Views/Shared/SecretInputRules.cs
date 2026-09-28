using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;

namespace KompasOS.UI.Views.Shared;

/// <summary>Maskalı kredensial dialoqunun hansı sirri topladığı.</summary>
public enum SecretKind
{
    /// <summary>Kiosk PIN-i — YALNIZ rəqəm (PIN-pad başqa simvol daxil edə bilmir).</summary>
    Pin,

    /// <summary>Admin-tier müvəqqəti şifrə — <see cref="PasswordPolicy"/> tələbləri.</summary>
    Password,

    /// <summary>
    /// MÖVCUD PIN-in yoxlanması (məs. fasiləyə çıxış) — tək sahə, təkrar YOXDUR.
    /// <para>
    /// Əvvəl bu yolda <see cref="Pin"/> işlədilirdi və işçi «Yeni PIN» + «Təkrar daxil edin»
    /// görürdü (canlı QA, 2026-09-26) — sanki PIN-ini dəyişirdi. Uzunluq qaydası da burada
    /// tətbiq EDİLMİR: yeni PIN siyasəti mövcud PIN-in doğruluğunu təyin etmir, onu domen
    /// hash ilə yoxlayır; burada yalnız «rəqəmdir və boş deyil».
    /// </para>
    /// </summary>
    PinCheck,

    /// <summary>
    /// YENİ ehtiyat nüsxə bərpa şifrəsi — iki sahə, <see cref="BackupRecoveryPasswordPolicy"/>.
    /// Mürəkkəblik qaydası (böyük/kiçik hərf) TƏLƏB EDİLMİR: uzun ifadə qısa mürəkkəb şifrədən
    /// güclüdür və yadda qalır — bu şifrə itsə nüsxələr heç vaxt açılmır.
    /// </summary>
    RecoveryPassword,

    /// <summary>MÖVCUD bərpa şifrəsi (nüsxəni yoxlamaq, şifrəni dəyişmək) — tək sahə.</summary>
    RecoveryPasswordCheck,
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
        return !IsPin(kind) || DigitsOnly.IsMatch(text);
    }

    /// <summary>Sahənin maksimum uzunluğu; <c>0</c> = limitsiz.</summary>
    /// <remarks><paramref name="policy"/> — şirkətin CANLI PIN siyasəti; verilməsə kod fallback-ı
    /// (<see cref="PinPolicy.Default"/>). Fallback «4–8» göstərirdi, canlı siyasət isə «4–4»
    /// ola bilər (canlı QA, 2026-09-26) — çağıran bacarırsa canlı siyasəti ötürməlidir.</remarks>
    public static int MaxLength(SecretKind kind, PinPolicy? policy = null)
        => IsPin(kind) ? (policy ?? PinPolicy.Default).MaxPinLength : 0;

    /// <summary>Tək sahəlidirmi — təkrar sahəsi gizlədilir və tələb olunmur.</summary>
    public static bool IsSingleField(SecretKind kind) =>
        kind is SecretKind.PinCheck or SecretKind.RecoveryPasswordCheck;

    private static bool IsPin(SecretKind kind) => kind is SecretKind.Pin or SecretKind.PinCheck;

    /// <summary>Sahənin altında daim görünən qayda mətni.</summary>
    public static string RuleHint(SecretKind kind, PinPolicy? policy = null) => kind switch
    {
        SecretKind.Pin =>
            $"PIN yalnız rəqəmlərdən ibarətdir ({LengthText(policy ?? PinPolicy.Default)}). " +
            "Kiosk PIN-pad-ı hərf göndərə bilmir.",
        SecretKind.PinCheck => "Giriş üçün istifadə etdiyiniz PIN.",
        SecretKind.RecoveryPassword =>
            $"Ən azı {BackupRecoveryPasswordPolicy.MinLength} simvol. Bu şifrə İTSƏ nüsxələri HEÇ KİM aça bilməz — " +
            "onu təhlükəsiz yerdə saxlayın.",
        SecretKind.RecoveryPasswordCheck => "Ehtiyat nüsxə quraşdırılanda təyin edilmiş bərpa şifrəsi.",
        _ =>
            $"Şifrə ən azı {PasswordPolicy.Default.MinLength} simvol olmalı, böyük və kiçik " +
            "hərf, rəqəm və xüsusi simvol daşımalıdır.",
    };

    /// <summary>Sahə etiketi.</summary>
    public static string PrimaryLabel(SecretKind kind) => kind switch
    {
        SecretKind.Pin => "Yeni PIN",
        SecretKind.PinCheck => "PIN",
        SecretKind.RecoveryPassword => "Yeni bərpa şifrəsi",
        SecretKind.RecoveryPasswordCheck => "Bərpa şifrəsi",
        _ => "Yeni müvəqqəti şifrə",
    };

    /// <summary>
    /// Problemi istifadəçi dilində qaytarır; <c>null</c> = qəbul edilir.
    /// Boş sahə üçün mətn qaytarılmır (hələ yazılmayıb — səhv deyil), lakin
    /// <see cref="IsAcceptable"/> onu da rədd edir.
    /// </summary>
    private static string LengthText(PinPolicy p) =>
        p.MinPinLength == p.MaxPinLength
            ? $"{p.MinPinLength} rəqəm"
            : $"{p.MinPinLength}–{p.MaxPinLength} rəqəm";

    public static string? Describe(SecretKind kind, string? secret, string? confirm, PinPolicy? pinPolicy = null)
    {
        var value = secret ?? string.Empty;
        var repeat = confirm ?? string.Empty;

        if (value.Length == 0) return null;

        if (kind == SecretKind.PinCheck)
            return DigitsOnly.IsMatch(value) ? null : "PIN yalnız rəqəmlərdən ibarət ola bilər.";

        // Mövcud bərpa şifrəsi burada qiymətləndirilmir — onu yalnız açarın özü yoxlayır.
        if (kind == SecretKind.RecoveryPasswordCheck) return null;

        if (kind == SecretKind.Pin)
        {
            var policy = pinPolicy ?? PinPolicy.Default;
            if (!DigitsOnly.IsMatch(value))
                return "PIN yalnız rəqəmlərdən ibarət ola bilər.";
            if (value.Length < policy.MinPinLength || value.Length > policy.MaxPinLength)
                return $"PIN {LengthText(policy)} olmalıdır.";
        }
        else if (kind == SecretKind.RecoveryPassword)
        {
            if (BackupRecoveryPasswordPolicy.Describe(value) is { } problem) return problem;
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
    public static bool IsAcceptable(SecretKind kind, string? secret, string? confirm, PinPolicy? pinPolicy = null)
    {
        var value = secret ?? string.Empty;
        if (value.Length == 0) return false;
        if (!IsSingleField(kind)
            && !string.Equals(value, confirm ?? string.Empty, System.StringComparison.Ordinal)) return false;
        return Describe(kind, value, confirm, pinPolicy) is null;
    }
}
