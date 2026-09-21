using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// REDAKTƏ OLUNAN CƏDVƏL SÜTUNU YALNIZ-OXU XASSƏYƏ BAĞLANA BİLMƏZ — PROSESİ ÖLDÜRÜR.
///
/// <para>
/// <b>Baş vermiş hadisə (2026-09-21).</b> «Cihaz idarəetməsi» ekranı açılanda proqram
/// çökürdü:
/// </para>
/// <code>
/// System.InvalidOperationException: A TwoWay or OneWayToSource binding cannot work on
/// the read-only property 'HasPendingFingerprint' of type 'DeviceRowViewModel'.
/// </code>
///
/// <para>
/// <c>DataGridCheckBoxColumn.Binding</c> defolt olaraq <b>TwoWay</b>-dir (sütun redaktə
/// oluna bilən sayılır). Bağlanan xassə isə <c>{ get; }</c> idi. WPF bunu <b>layout</b>
/// mərhələsində aşkar edir və istisna render mesaj döngəsindən gəlir — <c>try/catch</c>
/// ilə tutula bilməz, birbaşa <c>DispatcherUnhandledException</c>-a çıxır və PROSES ÖLÜR.
/// </para>
///
/// <para>
/// <b>Niyə testlə tutulur, ekranı açmaqla yox:</b> sütun yalnız CƏDVƏLDƏ SƏTİR OLANDA
/// bağlanır. Boş reyestrdə ekran normal açılırdı — qüsur bazada ilk cihaz yarananadək
/// gizli qaldı və «indiyə qədər işləyirdi» görüntüsü verdi. Mətn skanı sətirdən asılı
/// deyil.
/// </para>
///
/// <para>
/// <b>Necə düzəldilir:</b> göstərici sütununa <c>Mode=OneWay</c> + <c>IsReadOnly="True"</c>
/// verilir; həqiqətən redaktə olunmalıdırsa xassə yazıla bilən edilir
/// (<c>[ObservableProperty]</c>).
/// </para>
/// </summary>
public class EditableGridColumnsBindToWritablePropertiesTests
{
    /// <summary>
    /// <c>&lt;DataGridCheckBoxColumn ... Binding="{Binding X[, ...]}" ...&gt;</c> —
    /// bir elementin bütün atributları (çox sətirli ola bilər).
    /// </summary>
    private static readonly Regex CheckBoxColumn = new(
        @"<DataGridCheckBoxColumn\b(?<attrs>[^>]*)/?>",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex BindingPath = new(
        @"Binding\s*=\s*""\{\s*Binding\s+(?:Path\s*=\s*)?(?<path>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled);

    [Fact]
    public void No_checkbox_column_binds_two_way_to_a_read_only_property()
    {
        var uiAssembly = typeof(KompasOS.UI.Services.ProductionRoutePolicies).Assembly;
        var problems = new List<string>();
        var scanned = 0;

        foreach (var xaml in Directory.EnumerateFiles(ViewsRoot(), "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(xaml, Encoding.UTF8);

            foreach (Match col in CheckBoxColumn.Matches(text))
            {
                var attrs = col.Groups["attrs"].Value;
                var path = BindingPath.Match(attrs);
                if (!path.Success) continue;

                scanned++;

                // Açıq şəkildə yalnız-oxu elan olunubsa problem yoxdur.
                if (attrs.Contains("Mode=OneWay", StringComparison.Ordinal)) continue;

                var name = path.Groups["path"].Value;
                if (IsWritableSomewhere(uiAssembly, name)) continue;

                problems.Add(
                    $"{Path.GetFileName(xaml)}:{LineOf(text, col.Index)} → «{name}» yazıla bilmir, "
                    + "sütun isə TwoWay-dir (defolt). `Mode=OneWay` + `IsReadOnly=\"True\"` əlavə edin.");
            }
        }

        Assert.True(problems.Count == 0,
            "TwoWay checkbox sütunu yalnız-oxu xassəyə bağlanıb — ekranda SƏTİR görünən "
            + "kimi proses ölür:" + Environment.NewLine + string.Join(Environment.NewLine, problems));

        // DÖŞƏMƏ: regex sınsa test sıfır sütun skan edib yaşıl qalardı.
        Assert.True(scanned >= 3, $"Yalnız {scanned} checkbox sütunu tapıldı — axtarış sınmış ola bilər.");
    }

    /// <summary>
    /// Ad UI yığınında HƏR HANSI tipdə yazıla bilən xassə kimi varmı.
    ///
    /// <para>
    /// Sətir tipi (<c>DataTemplate</c>-in <c>DataContext</c>-i) mətndən dəqiq çıxarıla
    /// bilmir, ona görə yoxlama ADA görədir. Bu, ehtiyatlı istiqamətdə səhv edir: eyni
    /// adlı yazıla bilən xassə başqa tipdə varsa sütun buraxılır. Məqsəd bütün səhvləri
    /// tapmaq deyil — məhz proqramı öldürən formanı bir daha buraxmamaqdır.
    /// </para>
    /// </summary>
    private static bool IsWritableSomewhere(Assembly uiAssembly, string propertyName) =>
        uiAssembly.GetTypes()
            .Select(t => t.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance))
            .Any(p => p is { CanWrite: true });

    private static int LineOf(string text, int index) => text.Take(index).Count(c => c == '\n') + 1;

    private static string ViewsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI", "Views");
    }
}
