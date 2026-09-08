using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// STRUKTUR QAPISI — Windows-un öz <c>MessageBox</c>-u istifadə olunmur.
///
/// <para>
/// <b>Nə sınmışdı (görüntü):</b> proqram 107 yerdə sistem <c>MessageBox</c>-unu açırdı. O,
/// tətbiqin qaranlıq Liquid Glass səthinin ortasında açıq boz, sistem şriftli, kvadrat
/// düymələri olan YAD bir pəncərədir; mövzu (light/dark) və brend rəngi ona təsir etmir.
/// Üstəlik mətnləri Azərbaycanca olsa da düymələri sistem dilindədir — «OK/Cancel» ilə
/// «Bəli/Xeyr» eyni axında qarışırdı.
/// </para>
///
/// <para>
/// <b>Niyə TEST:</b> əvəzləmə birdəfəlikdir, geri sürüşmə isə asandır — yeni ekran yazan
/// hər kəs refleks olaraq <c>MessageBox.Show</c> yazır və nə build, nə runtime etiraz edir.
/// Fərq yalnız GÖZLƏ görünür, ona görə avtomatik yoxlama lazımdır.
/// </para>
///
/// <para>
/// Doğru yol: <c>KompasDialog.Show(...)</c> — imzası eynidir
/// (<see cref="System.Windows.MessageBoxResult"/> qaytarır), ona görə keçid mexanikidir.
/// </para>
/// </summary>
public class NoNativeMessageBoxTests
{
    /// <summary>
    /// Yoxlanan fayl sayının aşağı həddi — skan sınıb sıfır fayl tapsaydı test sükutla
    /// mənasızlaşardı (ən təhlükəli yalançı təhlükəsizlik).
    /// </summary>
    private const int MinimumFilesScanned = 100;

    /// <summary>
    /// <c>KompasDialog</c>-un ÖZÜ istisnadır: sinif başlığı əvəz etdiyi tipi adla izah edir.
    /// </summary>
    private static readonly string[] AllowedFiles = { "KompasDialog.xaml.cs" };

    /// <summary>Çağırışı tutur; şərh və sənəd mətnindəki adları YOX (onlar izahdır).</summary>
    private static readonly Regex Call =
        new(@"(?<![\w.])(?:System\.Windows\.)?MessageBox\.Show\s*\(", RegexOptions.Compiled);

    [Fact]
    public void Sistem_MessageBox_u_istifadə_olunmur()
    {
        var offenders = new List<string>();
        var scanned = 0;

        foreach (var file in Directory.EnumerateFiles(UiRoot(), "*.cs", SearchOption.AllDirectories))
        {
            if (IsGenerated(file)) continue;

            var name = Path.GetFileName(file);
            if (AllowedFiles.Contains(name, StringComparer.Ordinal)) continue;

            scanned++;
            var lines = File.ReadAllLines(file, Encoding.UTF8);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];

                // Şərh sətri: `MessageBox.Show` adı orada izah kimi keçə bilər.
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)
                    || trimmed.StartsWith("///", StringComparison.Ordinal)
                    || trimmed.StartsWith("*", StringComparison.Ordinal))
                {
                    continue;
                }

                if (Call.IsMatch(line))
                    offenders.Add($"{name}:{i + 1}: {trimmed}");
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Bu sətirlər Windows-un öz MessageBox-unu açır — dizayn sistemindən kənar, "
            + "mövzuya tabe olmayan pəncərə. `KompasDialog.Show(...)` istifadə edin "
            + "(imza eynidir):" + Environment.NewLine
            + string.Join(Environment.NewLine, offenders));

        Assert.True(
            scanned >= MinimumFilesScanned,
            $"Yalnız {scanned} fayl skan edildi — gözlənilən ən azı {MinimumFilesScanned}. "
            + "Skanın özü sınmış ola bilər.");
    }

    private static bool IsGenerated(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.EndsWith(".g.cs", StringComparison.Ordinal)
        || path.EndsWith(".g.i.cs", StringComparison.Ordinal);

    private static string UiRoot() => Path.Combine(RepoRoot(), "src", "KompasOS.UI");

    /// <summary>Test bin qovluğundan repo kökünə qalxır — sabit yol CI-də tapılmazdı.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
