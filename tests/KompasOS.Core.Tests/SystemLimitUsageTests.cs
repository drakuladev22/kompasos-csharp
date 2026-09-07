using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Policies;

namespace KompasOS.Core.Tests;

/// <summary>
/// K-21 — <see cref="SystemLimitUsage.Wired"/> siyahısının REALLIQLA uyğunluğu.
///
/// <para>
/// <b>NİYƏ BU TEST VAR:</b> 235 Root parametrindən yalnız 43-ü hər hansı kod tərəfindən
/// oxunur. Qalanları Root panelində görünür, dəyişdirilir, bazaya yazılır — və heç nə baş
/// vermir, heç bir xəta da verilmir. İstifadəçi «gecikmə tolerantlığını dəyişdim» deyə
/// bilər, halbuki həmin dəyər heç yerdə oxunmur.
/// </para>
///
/// <para>
/// Siyahı ƏL İLƏ saxlanılsaydı, bir neçə həftədən sonra yalan danışardı. Bu test onu
/// mexaniki skanla, HƏR İKİ İSTİQAMƏTDƏ yoxlayır: siyahıdakı hər açar həqiqətən oxunmalıdır
/// və oxunan hər açar siyahıda olmalıdır.
/// </para>
/// </summary>
public class SystemLimitUsageTests
{
    /// <summary>
    /// Tərif faylları skandan XARİC edilir: onlar açarı yalnız ELAN edir/ADLANDIRIR,
    /// dəyəri OXUMUR. Onları saysaydıq, hər açar «qoşulmuş» görünərdi və test mənasını
    /// itirərdi.
    /// </summary>
    private static readonly string[] DefinitionFiles =
    {
        "SystemLimitKey.cs", "DefaultLimits.cs", "SystemLimitUsage.cs",
    };

    private static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src");
    }

    /// <summary>
    /// Mənbə ağacında HƏQİQƏTƏN istifadə olunan açarlar.
    ///
    /// <para>
    /// <b>İKİ mexanizm axtarılır.</b> Əksər açarlar C#-da <c>SystemLimitKey.X</c> kimi
    /// oxunur, LAKİN bəziləri xam SQL-in içində MƏTN açarı kimi işlədilir — məsələn
    /// <c>SupabaseAttendanceStores.VerifyAsync</c> tolerantlığı
    /// <c>sl.limit_key = 'LATE_TOLERANCE_MINUTES'</c> ilə oxuyur. Yalnız enum axtarsaydıq,
    /// belə açar «artıq oxunmur» kimi görünərdi və siyahıdan silinməyə məcbur edilərdi —
    /// nəticədə Root panelindən də düşərdi, halbuki o, real işləyən parametrdir.
    /// </para>
    /// <para>
    /// Sual «kod bunu oxuyurmu», «NECƏ oxuyur» deyil.
    /// </para>
    /// </summary>
    private static HashSet<SystemLimitKey> ScanActualUsage()
    {
        var used = new HashSet<SystemLimitKey>();
        var pattern = new Regex(@"SystemLimitKey\.(?<key>[A-Za-z][A-Za-z0-9]*)", RegexOptions.Compiled);

        // DB mətn açarı → enum. Xam SQL/mətn istifadəsini tutmaq üçün.
        var textToKey = Enum.GetValues<SystemLimitKey>()
            .ToDictionary(k => k.ToDbKey(), k => k, StringComparer.Ordinal);

        foreach (var path in Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            if (DefinitionFiles.Contains(Path.GetFileName(path), StringComparer.Ordinal)) continue;

            var text = File.ReadAllText(path);

            foreach (Match m in pattern.Matches(text))
            {
                if (Enum.TryParse<SystemLimitKey>(m.Groups["key"].Value, out var key))
                    used.Add(key);
            }

            // Mətn açarı: `'LATE_TOLERANCE_MINUTES'` və ya `"LATE_TOLERANCE_MINUTES"`.
            // Sadə `Contains` kifayətdir — açarlar SCREAMING_SNAKE_CASE-dir və başqa
            // kontekstdə təsadüfən rast gəlinməsi praktiki olaraq mümkün deyil.
            foreach (var (dbKey, key) in textToKey)
            {
                if (used.Contains(key)) continue;
                if (text.Contains($"'{dbKey}'", StringComparison.Ordinal)
                    || text.Contains($"\"{dbKey}\"", StringComparison.Ordinal))
                    used.Add(key);
            }
        }
        return used;
    }

    /// <summary>Skan boş qayıtsa test yalan yerə keçərdi.</summary>
    [Fact]
    public void The_scan_finds_something()
    {
        Assert.True(ScanActualUsage().Count >= 20,
            "Skan çox az açar tapdı — regex və ya qovluq yolu sınıb ola bilər.");
    }

    /// <summary>
    /// Siyahıda olan, lakin ARTIQ oxunmayan açar — funksiya silinib/dəyişib, siyahı isə
    /// köhnəlib. Belə açar UI-da «işləyir» kimi göstərilər və istifadəçini aldadar.
    /// </summary>
    [Fact]
    public void No_listed_key_is_actually_unused()
    {
        var actual = ScanActualUsage();
        var stale = SystemLimitUsage.Wired.Where(k => !actual.Contains(k)).ToList();

        Assert.True(stale.Count == 0,
            "SystemLimitUsage.Wired siyahısında artıq oxunmayan açar var:\n  " +
            string.Join("\n  ", stale));
    }

    /// <summary>
    /// Oxunan, lakin siyahıda OLMAYAN açar — yeni funksiya qoşulub, siyahı yenilənməyib.
    /// Belə açar UI-da «hələ qoşulmayıb» kimi göstərilər, halbuki işləyir.
    /// </summary>
    [Fact]
    public void No_used_key_is_missing_from_the_list()
    {
        var actual = ScanActualUsage();
        var missing = actual.Where(k => !SystemLimitUsage.Wired.Contains(k)).ToList();

        Assert.True(missing.Count == 0,
            "Kod bu açarları oxuyur, lakin SystemLimitUsage.Wired-də yoxdur:\n  " +
            string.Join("\n  ", missing));
    }

    /// <summary>
    /// İstifadəçinin bizə etibar etdiyi cərimə parametrləri MÜTLƏQ qoşulu olmalıdır —
    /// onlar birbaşa pul hesablamasına təsir edir və quraşdırma təlimatında adları çəkilir.
    /// </summary>
    [Theory]
    [InlineData(SystemLimitKey.DelayFineRatePerMinute)]
    [InlineData(SystemLimitKey.LateArrivalFineRatePerMinute)]
    [InlineData(SystemLimitKey.FineOwnerSharePercent)]
    [InlineData(SystemLimitKey.LeaveAllowanceSource)]
    [InlineData(SystemLimitKey.LeaveAllowanceFixedMinutes)]
    public void Money_affecting_parameters_are_wired(SystemLimitKey key) =>
        Assert.True(SystemLimitUsage.IsWired(key), $"{key} qoşulu OLMALIDIR — pula təsir edir.");

    [Fact]
    public void The_text_key_lookup_agrees_with_the_enum_lookup()
    {
        foreach (var key in SystemLimitUsage.Wired)
            Assert.True(SystemLimitUsage.IsWired(SystemLimitKeys.ToDbKey(key)));
    }
}
