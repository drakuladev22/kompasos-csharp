using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Auth;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// İstifadəçi mətnində TEXNİKİ İCAZƏ KODU görünmür (canlı QA, 2026-09-26).
///
/// <para>
/// «İstisna Qutusu» boş halda «(və ya `can_view_exceptions` icazəniz yoxdur)», HR-ın
/// ekranı «… «can_manage_positions» səlahiyyəti tələb olunur» yazırdı — 45 belə mətn var
/// idi. Menecer və HR bu kodlarla heç nə edə bilmir; kataloqda hər icazənin Azərbaycan
/// adı var və mətndə o işlənməlidir.
/// </para>
///
/// <para>
/// Yoxlanan: <c>KompasOS.UI</c>-dakı SƏTİR LİTERALLARI. Şərhlər, jurnal açarları və
/// <c>Diagnostics/</c> (QA alətləri — istifadəçiyə göstərilmir) kənardadır.
/// </para>
/// </summary>
public class NoPermissionCodeInUserTextTests
{
    private static readonly Regex StringLiteral = new(@"\$?@?""(?:[^""\\\n]|\\.)*""", RegexOptions.Compiled);

    [Fact]
    public void No_user_facing_string_shows_a_raw_permission_code()
    {
        var codes = PermissionCatalog.All.Select(d => d.DbKey).ToHashSet(StringComparer.Ordinal);
        var codePattern = new Regex(@"\bcan_[a-z_]+\b", RegexOptions.Compiled);
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(UiRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(UiRoot(), file);
            if (rel.StartsWith("obj", StringComparison.OrdinalIgnoreCase)
                || rel.StartsWith("bin", StringComparison.OrdinalIgnoreCase)
                || rel.StartsWith("Diagnostics", StringComparison.OrdinalIgnoreCase))
                continue;

            var lineNo = 0;
            foreach (var line in File.ReadLines(file, Encoding.UTF8))
            {
                lineNo++;
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                if (line.Contains("Log", StringComparison.Ordinal)
                    && Regex.IsMatch(line, @"\bLog(Warning|Error|Debug|Information|Critical|Trace)\b")) continue;

                foreach (Match lit in StringLiteral.Matches(line))
                    foreach (Match code in codePattern.Matches(lit.Value))
                        if (codes.Contains(code.Value))
                            offenders.Add($"{rel}:{lineNo} — {code.Value}");
            }
        }

        Assert.True(offenders.Count == 0,
            "İstifadəçi mətnində texniki icazə kodu var — kataloqdakı Azərbaycan adını işlədin:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    private static string UiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "App.xaml.cs")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
