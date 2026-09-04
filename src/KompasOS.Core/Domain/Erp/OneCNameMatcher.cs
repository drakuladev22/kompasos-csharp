using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace KompasOS.Core.Domain.Erp;

/// <summary>
/// FAZA 6 / Y-44 — 1C satıcı adının işçi adına oxşarlığı (Python <c>matching.py</c> portu).
///
/// <para>
/// <b>Niyə fallback QƏSDƏN «kor» deyil:</b> ad müqayisəsi iki tələ daşıyır və hər ikisi
/// PULA çevrilir:
/// <list type="bullet">
///   <item><b>Transliterasiya:</b> 1C-də «Aliyev Elvin», bizdə «Əliyev Elvin» — eyni adamdır,
///   lakin bayt-bayt fərqlidir. Normalizasiya olmasa hər satış əl ilə təyin edilməli olardı.</item>
///   <item><b>Qohum adlar:</b> «Əliyev Elvin» ↔ «Əliyev Elnur» — FƏRQLİ adamlardır. Səhv
///   uyğunlaşma bir işçinin satışını digərinin premiyasına yazır.</item>
/// </list>
/// Ona görə normalizasiya tətbiq olunur, lakin hədd yüksəkdir və ən yaxşı İKİ namizəd
/// bir-birinə çox yaxındırsa nəticə QƏBUL EDİLMİR — seçim insana buraxılır.
/// «Bəlkə budur» deyib təxmin etmək, boş buraxmaqdan bahalıdır.
/// </para>
/// </summary>
public static class OneCNameMatcher
{
    /// <summary>
    /// Azərbaycan diakritiklərinin sadə latın qarşılığı.
    ///
    /// <para>
    /// <c>ə → a</c> (<c>e</c> YOX): 1C bazalarına adlar demək olar həmişə pasport/rus
    /// sənədləşməsindən gəlir və orada «Əliyev» = «Алиев» = «Aliyev»-dir. <c>e</c> seçilsəydi
    /// ən geniş yayılmış soyad qrupu (Ə ilə başlayanlar) heç vaxt uyğunlaşmazdı. «Eliyev»
    /// kimi nadir yazılış isə cəmi bir simvol fərqi yaradır və oxşarlıq həddini keçir.
    /// </para>
    /// <para>
    /// <b>KİRİL QƏSDƏN YOXDUR:</b> yarımçıq kiril xəritəsi adların bir qismini çevirib bir
    /// qismini çevirməzdi və nəticə proqnozlaşdırılmaz olardı. Tam kiril mətn uyğunlaşmır →
    /// sətir «Şübhəli uyğunlaşma» növbəsinə düşür, yəni səhv təyinat yox, insan yoxlaması olur.
    /// </para>
    /// </summary>
    private static readonly Dictionary<char, char> Transliteration = new()
    {
        ['ə'] = 'a',
        ['ı'] = 'i',
        ['ş'] = 's',
        ['ç'] = 'c',
        ['ğ'] = 'g',
        ['ö'] = 'o',
        ['ü'] = 'u',
    };

    /// <summary>
    /// Adı müqayisəyə hazır formaya salır: kiçik hərf → transliterasiya → yalnız hərf/rəqəm
    /// → sözlər əlifba sırası ilə.
    /// <para>
    /// <b>Söz sırasının sıralanması</b> «Ad Soyad» ↔ «Soyad Ad» fərqini aradan qaldırır:
    /// 1C-də hansı sıranın işlədildiyi konfiqurasiyadan asılıdır və bunu təxmin etmək olmaz.
    /// </para>
    /// </summary>
    public static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;

        var lowered = name.Trim().ToLower(CultureInfo.InvariantCulture);

        var translated = new StringBuilder(lowered.Length);
        foreach (var ch in lowered)
            translated.Append(Transliteration.TryGetValue(ch, out var mapped) ? mapped : ch);

        var words = translated.ToString()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()))
            .Where(w => w.Length > 0)
            .OrderBy(w => w, StringComparer.Ordinal);

        return string.Join(' ', words);
    }

    /// <summary>0.0–1.0 arası oxşarlıq (normalizasiyadan SONRA).</summary>
    public static double Similarity(string? left, string? right)
    {
        var a = Normalize(left);
        var b = Normalize(right);
        if (a.Length == 0 || b.Length == 0) return 0.0;
        if (string.Equals(a, b, StringComparison.Ordinal)) return 1.0;
        return RatcliffObershelp(a, b);
    }

    /// <summary>
    /// Ratcliff/Obershelp oxşarlığı — Python <c>difflib.SequenceMatcher.ratio()</c>-nun eyni
    /// alqoritmi: <c>2 × uyğun_simvol / ümumi_uzunluq</c>.
    ///
    /// <para>
    /// <b>Niyə Levenshtein deyil:</b> etalon Python idi və hədd (<c>0.87</c>) məhz bu
    /// metrikaya görə kalibrlənib. Başqa metrikaya keçsəydik eyni hədd tamamilə başqa
    /// davranış verərdi — bir gün bütün adlar uyğunlaşar, ya heç biri uyğunlaşmazdı.
    /// </para>
    /// <para>
    /// Python-un «autojunk» evristikası burada TƏTBİQ EDİLMİR, çünki o yalnız 200+ elementli
    /// ardıcıllıqlarda işə düşür — ad heç vaxt o uzunluqda olmur, yəni nəticə eynidir.
    /// </para>
    /// </summary>
    internal static double RatcliffObershelp(string a, string b)
    {
        var total = a.Length + b.Length;
        if (total == 0) return 1.0;
        return 2.0 * MatchingCharacters(a.AsSpan(), b.AsSpan()) / total;
    }

    private static int MatchingCharacters(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        if (a.IsEmpty || b.IsEmpty) return 0;

        var (aStart, bStart, length) = LongestCommonBlock(a, b);
        if (length == 0) return 0;

        return length
            + MatchingCharacters(a[..aStart], b[..bStart])
            + MatchingCharacters(a[(aStart + length)..], b[(bStart + length)..]);
    }

    /// <summary>
    /// Ən uzun ORTAQ ARDICIL blok. Bərabər uzunluqda birdən çox blok varsa ƏN ERKƏNİ
    /// seçilir — difflib də belə edir və seçim nəticəyə təsir edir (fərqli bölünmə fərqli
    /// alt-uyğunluqlar verir).
    /// </summary>
    private static (int AStart, int BStart, int Length) LongestCommonBlock(
        ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        var best = (AStart: 0, BStart: 0, Length: 0);

        // Sətir başına yalnız bir sıra saxlanılır — adlar qısadır, lakin bu forma
        // O(|a|) yaddaşla işləyir və uzun mətndə də təhlükəsizdir.
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];

        for (var i = 0; i < a.Length; i++)
        {
            Array.Clear(current);
            for (var j = 0; j < b.Length; j++)
            {
                if (a[i] != b[j]) continue;

                var run = previous[j] + 1;
                current[j + 1] = run;
                if (run > best.Length)
                    best = (i - run + 1, j - run + 1, run);
            }
            (previous, current) = (current, previous);
        }

        return best;
    }
}
