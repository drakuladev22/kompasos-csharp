using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.Tests;

/// <summary>
/// Yan menyudakı ikon adlarının etibarlılığı.
///
/// <para>
/// <b>NİYƏ AYRICA TEST:</b> <see cref="XamlIconKindValidityTests"/> yalnız <c>.xaml</c>
/// fayllarını tarayır. Menyu elementlərinin ikonu isə C# SƏTRİDİR
/// (<c>new NavItem("route", "Ad", "IconAdı")</c>) və həmin taramaya DÜŞMÜR — yəni səhv
/// yazılmış ad yalnız istifadəçi menyunu açanda üzə çıxardı. Layihədə eyni sinif səhv
/// (4 yanlış <c>PackIconKind</c> adı) artıq 4 ekranı sındırmışdı.
/// </para>
/// </summary>
public class NavItemIconKindValidityTests
{
    private static readonly Regex NavItemCtor =
        new(@"new\s+NavItem\(\s*""(?<route>[^""]*)""\s*,\s*""(?<title>[^""]*)""\s*,\s*""(?<icon>[^""]*)""",
            RegexOptions.Compiled);

    private static string ShellViewModelPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI", "ViewModels", "ShellViewModel.cs");
    }

    private static IReadOnlyList<(string Route, string Icon)> NavItems()
    {
        var source = File.ReadAllText(ShellViewModelPath());
        return NavItemCtor.Matches(source)
            .Select(m => (m.Groups["route"].Value, m.Groups["icon"].Value))
            .ToList();
    }

    /// <summary>Tarama boş qayıtsa test yalan yerə «keçərdi» — say yoxlanılır.</summary>
    [Fact]
    public void Scan_Finds_The_Navigation_Items()
    {
        var items = NavItems();
        Assert.True(items.Count >= 20,
            $"ShellViewModel-də cəmi {items.Count} NavItem tapıldı — regex sınıb ola bilər.");
    }

    [Fact]
    public void Every_Navigation_Icon_Is_A_Real_PackIconKind()
    {
        var invalid = NavItems()
            .Where(i => !Enum.TryParse<PackIconKind>(i.Icon, ignoreCase: false, out _))
            .Select(i => $"{i.Route} → «{i.Icon}»")
            .ToList();

        Assert.True(invalid.Count == 0,
            "Yan menyuda mövcud olmayan ikon adı var:\n  " + string.Join("\n  ", invalid));
    }

    /// <summary>Eyni marşrut iki dəfə əlavə olunsa menyuda təkrar sətir görünərdi.</summary>
    [Fact]
    public void Navigation_Routes_Are_Unique()
    {
        var duplicates = NavItems()
            .GroupBy(i => i.Route, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.True(duplicates.Count == 0,
            "Təkrarlanan menyu marşrutu: " + string.Join(", ", duplicates));
    }
}
