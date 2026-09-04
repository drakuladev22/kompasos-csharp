using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC bölmə 2 — admin-tier şifrə siyasəti ("güclü şifrə").
/// Python <c>infrastructure/security/hashing.py:256 PasswordPolicy</c> portu.
/// <para>
/// Həqiqi mənbə <c>system_limits.PASSWORD_MIN_LENGTH</c>-dir (Root dəyişə bilər);
/// buradakı <see cref="Default"/> yalnız fallback-dır — Python-dakı
/// <c>FALLBACK_MIN_PASSWORD_LENGTH</c> ilə eyni (8).
/// </para>
/// <para>
/// <b>Azərbaycan hərfləri:</b> böyük/kiçik hərf yoxlamaları Python-dakı regex-lərin
/// birbaşa portudur — <c>Ə Ö Ü Ğ I İ Ş Ç</c> və kiçik qarşılıqları daxildir, əks halda
/// yalnız Azərbaycan hərflərindən ibarət şifrə "böyük hərf yoxdur" kimi rədd edilirdi.
/// </para>
/// </summary>
public sealed record PasswordPolicy(
    int MinLength = 8,
    bool RequireUpper = true,
    bool RequireLower = true,
    bool RequireDigit = true,
    bool RequireSymbol = true)
{
    /// <summary>Python <c>FALLBACK_MIN_PASSWORD_LENGTH</c> = 8 ilə eyni defolt.</summary>
    public static readonly PasswordPolicy Default = new();

    private static readonly Regex UpperRx = new(@"[A-ZƏÖÜĞIİŞÇ]", RegexOptions.Compiled);
    private static readonly Regex LowerRx = new(@"[a-zəöüğıişç]", RegexOptions.Compiled);
    private static readonly Regex DigitRx = new(@"\d", RegexOptions.Compiled);
    private static readonly Regex SymbolRx = new(@"[^\w\s]", RegexOptions.Compiled);

    /// <summary>
    /// Siyasət pozuntularının siyahısı. Boş siyahı = şifrə qəbul edilir.
    /// Python <c>validate()</c>-in eyni mətnləri (istifadəçiyə göstərilir).
    /// </summary>
    public IReadOnlyList<string> Validate(string? password)
    {
        var problems = new List<string>();
        var value = password ?? string.Empty;

        if (value.Length < MinLength)
            problems.Add($"minimum {MinLength} simvol olmalıdır");
        if (RequireUpper && !UpperRx.IsMatch(value))
            problems.Add("ən azı bir böyük hərf olmalıdır");
        if (RequireLower && !LowerRx.IsMatch(value))
            problems.Add("ən azı bir kiçik hərf olmalıdır");
        if (RequireDigit && !DigitRx.IsMatch(value))
            problems.Add("ən azı bir rəqəm olmalıdır");
        if (RequireSymbol && !SymbolRx.IsMatch(value))
            problems.Add("ən azı bir xüsusi simvol olmalıdır");
        if (value.Trim() != value)
            problems.Add("əvvəlində/sonunda boşluq ola bilməz");

        return problems;
    }

    /// <summary>Pozuntuları istifadəçiyə göstərilən tək mətnə çevirir.</summary>
    public static string Describe(IReadOnlyList<string> problems)
        => "Şifrə tələblərə cavab vermir: " + string.Join(", ", problems);
}
