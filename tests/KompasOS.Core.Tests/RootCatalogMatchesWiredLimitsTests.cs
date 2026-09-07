using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.RootControl;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// STRUKTUR QAPISI — Root paneli ilə kodun oxuduğu parametrlər HƏR İKİ İSTİQAMƏTDƏ
/// üst-üstə düşməlidir.
///
/// <para>
/// <b>Nə sınmışdı:</b> panel 27 düymə göstərirdi, onlardan <b>yalnız 8-i işləyirdi</b>.
/// Qalanları ya heç kimin oxumadığı açara yazırdı (<c>shift_start_time</c>,
/// <c>google_drive_enabled</c>, <c>face_quality_threshold</c>), ya da kodun oxuduğundan
/// FƏRQLİ ADLA — panel <c>pin_max_attempts</c> yazırdı, kod isə
/// <c>PIN_MAX_FAILED_ATTEMPTS</c> oxuyurdu. Eyni zamanda kodun oxuduğu 78 parametr
/// paneldə ümumiyyətlə yox idi.
/// </para>
/// <para>
/// <b>Niyə TEST, sənəd deyil:</b> bu qüsur sinfi «kimsə diqqətli olsun» ilə bağlanmır —
/// o, artıq bir dəfə yaranıb və heç bir xəbərdarlıq vermədən aylarla yaşayıb. Yeganə
/// dayanıqlı həll build-i sındırmaqdır: yeni parametr oxuyan kod onu paneldə açmağa
/// MƏCBUR olur, silinən oxu isə ölü düyməni arxada qoya bilmir.
/// </para>
/// </summary>
public class RootCatalogMatchesWiredLimitsTests
{
    /// <summary>
    /// <c>SystemLimitKey</c> enum üzvünün DB mətn açarı. Kataloq mətn açarları ilə işlədiyi
    /// üçün müqayisə həmin müstəvidə aparılır.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, SystemLimitKey> TextToKey =
        Enum.GetValues<SystemLimitKey>()
            .ToDictionary(k => k.ToDbKey(), k => k, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Kataloqdan KƏNARDA idarə olunan, lakin <c>ISystemLimits</c> ilə oxunmayan açarlar
    /// (öz ekranı olanlar) — bax <see cref="RootControlCatalog.ManagedElsewhere"/>.
    /// </summary>
    private static bool IsManagedElsewhere(string key)
        => RootControlCatalog.ManagedElsewhere.ContainsKey(key);

    /// <summary>
    /// <c>IRootControlService</c> ilə birbaşa mətn açarı kimi oxunanlar — <c>SystemLimitKey</c>
    /// enum-unda yoxdurlar, ona görə <c>Wired</c> siyahısı onları daşıya bilmir.
    ///
    /// <para>
    /// <b>Siyahı BURADA TƏKRARLANMIR.</b> Əvvəl testin öz nüsxəsi vardı və o, mənbədəki
    /// <see cref="RootControlCatalog.ReadViaRootControlService"/> ilə asanlıqla
    /// fərqlənə bilərdi: yeni açar mənbəyə əlavə olunanda test onu «saxta düymə» sayıb
    /// build-i sındırırdı, tərsinə halda isə saxta düyməni buraxardı. İki siyahını
    /// sinxron saxlamaq insan yaddaşına söykənirdi — indi mənbə TƏKDİR.
    /// </para>
    /// </summary>
    private static IReadOnlySet<string> ReadViaRootControlService =>
        RootControlCatalog.ReadViaRootControlService;

    /// <summary>
    /// HƏR panel düyməsi kodun HƏQİQƏTƏN oxuduğu açara yazmalıdır — saxta düymə olmamalıdır.
    /// </summary>
    [Fact]
    public void Every_catalog_entry_is_actually_read_by_the_code()
    {
        var wiredText = SystemLimitUsage.Wired
            .Select(k => k.ToDbKey())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var fake = RootControlCatalog.All
            .Select(p => p.Key)
            .Where(k => !wiredText.Contains(k) && !ReadViaRootControlService.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(fake.Count == 0,
            "Root panelində SAXTA düymə var — operator onu dəyişir, heç bir kod oxumur:" +
            Environment.NewLine + string.Join(Environment.NewLine, fake) +
            Environment.NewLine +
            "Ya həmin açarı oxuyan kod yaz və `SystemLimitUsage.Wired`-ə əlavə et, " +
            "ya da düyməni kataloqdan SİL.");
    }

    /// <summary>
    /// Kodun oxuduğu HƏR parametr paneldə görünməlidir — əks halda onu dəyişmək üçün
    /// bazaya əl ilə SQL yazmaq lazım gəlir.
    /// </summary>
    [Fact]
    public void Every_wired_limit_is_visible_in_the_root_panel()
    {
        var catalogKeys = RootControlCatalog.All
            .Select(p => p.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var hidden = SystemLimitUsage.Wired
            .Select(k => k.ToDbKey())
            .Where(k => !catalogKeys.Contains(k) && !IsManagedElsewhere(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(hidden.Count == 0,
            "Kod bu parametrləri oxuyur, lakin Root panelində GÖRÜNMÜR — onları dəyişmək " +
            "üçün bazaya əl ilə müdaxilə lazım gələcək:" +
            Environment.NewLine + string.Join(Environment.NewLine, hidden) +
            Environment.NewLine +
            "Ya `RootControlCatalog`-a əlavə et, ya da `ManagedElsewhere`-ə səbəbi ilə yaz.");
    }

    /// <summary>
    /// Hər kataloq açarı <see cref="SystemLimitKey"/> enum-unda mövcud olmalıdır
    /// (<see cref="ReadViaRootControlService"/> istisnaları xaric) — yazma yolu
    /// <c>value_type</c> sütununu məhz oradan doldurur.
    /// </summary>
    [Fact]
    public void Every_catalog_key_exists_in_the_limit_enum()
    {
        var unknown = RootControlCatalog.All
            .Select(p => p.Key)
            .Where(k => !TextToKey.ContainsKey(k) && !ReadViaRootControlService.Contains(k))
            .ToList();

        Assert.True(unknown.Count == 0,
            "Kataloqda `SystemLimitKey` enum-unda olmayan açar var: " + string.Join(", ", unknown));
    }

    /// <summary>
    /// Kataloqdakı defolt dəyər <see cref="DefaultLimits"/> ilə eyni olmalıdır.
    /// <para>
    /// İki fərqli defolt olsaydı, «Defolta qaytar» düyməsi kodun işlətdiyindən BAŞQA dəyər
    /// yazardı və davranış paneldə göründüyündən fərqlənərdi.
    /// </para>
    /// </summary>
    [Fact]
    public void Catalog_defaults_agree_with_the_code_defaults()
    {
        var mismatches = new List<string>();

        foreach (var p in RootControlCatalog.All)
        {
            if (!TextToKey.TryGetValue(p.Key, out var key)) continue;   // enum-dan kənar açar
            if (!DefaultLimits.Values.TryGetValue(key, out var codeDefault)) continue;

            if (!SameNumberOrText(p.DefaultRaw, codeDefault))
                mismatches.Add($"{p.Key}: kataloq='{p.DefaultRaw}', kod='{codeDefault}'");
        }

        Assert.True(mismatches.Count == 0,
            "Kataloq və kod defoltları fərqlidir:" + Environment.NewLine +
            string.Join(Environment.NewLine, mismatches));
    }

    /// <summary>Hər parametrin öz defolt dəyəri ÖZ validasiyasından keçməlidir.</summary>
    [Fact]
    public void Every_default_passes_its_own_validation()
    {
        var broken = RootControlCatalog.All
            .Select(p => (p.Key, Error: p.Validate(p.DefaultRaw)))
            .Where(x => x.Error is not null)
            .Select(x => $"{x.Key}: {x.Error}")
            .ToList();

        Assert.True(broken.Count == 0,
            "Defolt dəyər öz min/max hüdudundan kənardadır:" + Environment.NewLine +
            string.Join(Environment.NewLine, broken));
    }

    /// <summary>Hər parametr bir qrupa aiddir və başlığı boş deyil — ekran üçün minimum.</summary>
    [Fact]
    public void Every_parameter_has_a_title_and_a_category()
    {
        foreach (var p in RootControlCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.TitleAz), $"{p.Key}: başlıq boşdur.");
            Assert.True(Enum.IsDefined(p.Category), $"{p.Key}: naməlum qrup.");
        }
    }

    /// <summary>Açarlar TƏKRARLANMAMALIDIR — iki sətir eyni açara yazsaydı, ikincisi birincini üstələyərdi.</summary>
    [Fact]
    public void Catalog_keys_are_unique()
    {
        var dupes = RootControlCatalog.All
            .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.True(dupes.Count == 0, "Təkrarlanan açar: " + string.Join(", ", dupes));
    }

    /// <summary>«0.00» ilə «0» eyni dəyərdir — mətn müqayisəsi yalançı fərq verərdi.</summary>
    private static bool SameNumberOrText(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;

        return decimal.TryParse(a, System.Globalization.NumberStyles.Number,
                   System.Globalization.CultureInfo.InvariantCulture, out var da)
            && decimal.TryParse(b, System.Globalization.NumberStyles.Number,
                   System.Globalization.CultureInfo.InvariantCulture, out var db)
            && da == db;
    }
}
