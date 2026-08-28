using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;

namespace KompasOS.Core.Domain.Dashboards;

/// <summary>
/// SPEC bölmə 6 — Panel Qurucusu widget-i. Python <c>dashboard_layout.py::DashboardWidget</c> köçürməsi.
/// <para><b>Görmək = səlahiyyətin olması:</b> <see cref="RequiredFlag"/> = <c>null</c> hamı görür.</para>
/// </summary>
public sealed record DashboardWidget(
    string Key,
    string TitleAz,
    string DescriptionAz,
    string? RequiredFlag = null,
    string? FeatureModule = null);

/// <summary>
/// Bir widget-in şəbəkədəki yeri (audit G-5). Saxlanma forması <c>"acar@setir,sutun,en"</c>.
/// Python <c>WidgetPlacement</c> köçürməsi.
/// </summary>
public sealed record WidgetPlacement(string Key, int Row, int Column, int Span)
{
    public string Encode() => $"{Key}{DashboardLayoutCatalog.PlacementSeparator}{Row},{Column},{Span}";

    public IEnumerable<(int Row, int Column)> Cells()
    {
        for (int i = 0; i < Span; i++) yield return (Row, Column + i);
    }
}

/// <summary>
/// SPEC bölmə 6 — düzülüş məntiqi. Katalog, kodlaşdırma və normallaşdırma.
/// <para>
/// <b>Saxlanmamış (null) vs boş ([]) düzülüş FƏRQLİDİR</b> — köhnə xətti sətir tam-enli sütuna
/// çevrilir (geriyə uyğunluq).
/// </para>
/// </summary>
public static class DashboardLayoutCatalog
{
    public const char PlacementSeparator = '@';
    public const int MinGridColumns = 1;
    public const int MaxGridColumns = 4;
    private const int PlacementParts = 3;

    /// <summary>
    /// Saxlanmış elementi <c>(açar, yerləşdirmə?)</c> cütünə ayırır. Yararsız format sadəcə
    /// <c>null</c> yerləşdirmə qaytarır — düzülüşü sındırmır.
    /// </summary>
    public static (string Key, (int Row, int Column, int Span)? Placement) SplitEntry(string raw)
    {
        var sep = raw.IndexOf(PlacementSeparator);
        if (sep < 0) return (raw.Trim(), null);
        var key = raw.Substring(0, sep).Trim();
        var suffix = raw.Substring(sep + 1);
        var parts = suffix.Split(',');
        if (parts.Length != PlacementParts) return (key, null);
        if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var row) ||
            !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var col) ||
            !int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var span))
            return (key, null);
        return (key, (row, col, span));
    }

    /// <summary>
    /// Xam yerləşdirmələri ÜST-ÜSTƏ DÜŞMƏYƏN şəbəkəyə çevirir. Ekranı çökdürmür — sadəcə yer
    /// tapır. Köhnə xətti element (yerləşdirməsi null) TAM ENLİ sətir alır.
    /// </summary>
    public static IReadOnlyList<WidgetPlacement> Normalize(
        IEnumerable<(string Key, (int Row, int Column, int Span)? Placement)> entries, int columns)
    {
        columns = Math.Max(MinGridColumns, Math.Min(MaxGridColumns, columns));
        var occupied = new HashSet<(int, int)>();
        var placed = new List<WidgetPlacement>();
        int index = 0;
        foreach (var (key, raw) in entries)
        {
            int row, col, span;
            if (raw is null) { row = index; col = 0; span = columns; }
            else { (row, col, span) = raw.Value; }
            col = Math.Max(0, Math.Min(columns - 1, col));
            span = Math.Max(1, Math.Min(columns - col, span));
            row = Math.Max(0, row);
            var candidate = new WidgetPlacement(key, row, col, span);
            if (candidate.Cells().Any(c => occupied.Contains(c)))
                candidate = FirstFreeSlot(key, span, columns, occupied);
            foreach (var c in candidate.Cells()) occupied.Add(c);
            placed.Add(candidate);
            index++;
        }
        return placed.OrderBy(p => p.Row).ThenBy(p => p.Column)
            .ToList().AsReadOnly();
    }

    private static WidgetPlacement FirstFreeSlot(string key, int span, int columns, HashSet<(int, int)> occupied)
    {
        int row = 0;
        while (true)
        {
            for (int col = 0; col <= columns - span; col++)
            {
                var candidate = new WidgetPlacement(key, row, col, span);
                if (!candidate.Cells().Any(c => occupied.Contains(c))) return candidate;
            }
            row++;
        }
    }
}

/// <summary>
/// Panel Qurucusunun hazır görünüşü — GUI oxuyur. Python <c>DashboardView</c> köçürməsi.
/// </summary>
public sealed class DashboardView
{
    public DashboardView(
        IReadOnlyList<DashboardWidget> available,
        IReadOnlyList<string> order,
        IReadOnlySet<string> visible,
        bool isDefault,
        IReadOnlyList<WidgetPlacement> placements,
        int columns)
    {
        Available = available;
        Order = order;
        Visible = visible;
        IsDefault = isDefault;
        Placements = placements;
        Columns = columns;
    }

    public IReadOnlyList<DashboardWidget> Available { get; }
    public IReadOnlyList<string> Order { get; }
    public IReadOnlySet<string> Visible { get; }
    public bool IsDefault { get; }
    public IReadOnlyList<WidgetPlacement> Placements { get; }
    public int Columns { get; }

    public IEnumerable<string> OrderedVisible() => Order.Where(Visible.Contains);
}
