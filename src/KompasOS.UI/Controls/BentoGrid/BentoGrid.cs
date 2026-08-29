using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace KompasOS.UI.Controls.BentoGrid;

/// <summary>
/// Fluent 2 bento panel — məlumat-ağır dashboardlar üçün fərqli ölçülü kartları
/// 6-sütunlu (default) şəbəkəyə auto-flow ilə yerləşdirir. <see cref="IBentoCard"/>
/// implementasiya edən uşaqlar avtomatik olaraq öz <see cref="CardSize"/>-larına
/// uyğun row/column span alır; digərləri <see cref="RowProperty"/> /
/// <see cref="ColumnProperty"/> attached prop-ları ilə eksplisit yerləşdirilə bilər.
/// </summary>
public class BentoGrid : Panel
{
    public static readonly DependencyProperty ColumnsProperty =
        DependencyProperty.Register(nameof(Columns), typeof(int), typeof(BentoGrid),
            new FrameworkPropertyMetadata(6, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty CellSizeProperty =
        DependencyProperty.Register(nameof(CellSize), typeof(double), typeof(BentoGrid),
            new FrameworkPropertyMetadata(120.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty GapProperty =
        DependencyProperty.Register(nameof(Gap), typeof(double), typeof(BentoGrid),
            new FrameworkPropertyMetadata(8.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    public double CellSize
    {
        get => (double)GetValue(CellSizeProperty);
        set => SetValue(CellSizeProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    // ------- Attached properties -------

    public static readonly DependencyProperty RowProperty =
        DependencyProperty.RegisterAttached("Row", typeof(int), typeof(BentoGrid),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static void SetRow(UIElement element, int value) => element.SetValue(RowProperty, value);
    public static int GetRow(UIElement element) => (int)element.GetValue(RowProperty);

    public static readonly DependencyProperty ColumnProperty =
        DependencyProperty.RegisterAttached("Column", typeof(int), typeof(BentoGrid),
            new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static void SetColumn(UIElement element, int value) => element.SetValue(ColumnProperty, value);
    public static int GetColumn(UIElement element) => (int)element.GetValue(ColumnProperty);

    public static readonly DependencyProperty RowSpanProperty =
        DependencyProperty.RegisterAttached("RowSpan", typeof(int), typeof(BentoGrid),
            new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static void SetRowSpan(UIElement element, int value) => element.SetValue(RowSpanProperty, value);
    public static int GetRowSpan(UIElement element) => (int)element.GetValue(RowSpanProperty);

    public static readonly DependencyProperty ColumnSpanProperty =
        DependencyProperty.RegisterAttached("ColumnSpan", typeof(int), typeof(BentoGrid),
            new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static void SetColumnSpan(UIElement element, int value) => element.SetValue(ColumnSpanProperty, value);
    public static int GetColumnSpan(UIElement element) => (int)element.GetValue(ColumnSpanProperty);

    /// <summary>
    /// Bento sizing üçün shortcut — attached prop olsa <see cref="RowSpanProperty"/>/
    /// <see cref="ColumnSpanProperty"/>-i üstələyir. IBentoCard-dan da güclüdür (opt-in).
    /// </summary>
    public static readonly DependencyProperty CardSizeProperty =
        DependencyProperty.RegisterAttached("CardSize", typeof(CardSize?), typeof(BentoGrid),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static void SetCardSize(UIElement element, CardSize? value) => element.SetValue(CardSizeProperty, value);
    public static CardSize? GetCardSize(UIElement element) => (CardSize?)element.GetValue(CardSizeProperty);

    // ------- Layout state (test-visible) -------

    internal readonly Dictionary<UIElement, BentoSlot> LayoutMap = new();

    internal readonly struct BentoSlot
    {
        public BentoSlot(int row, int column, int rowSpan, int columnSpan)
        {
            Row = row;
            Column = column;
            RowSpan = rowSpan;
            ColumnSpan = columnSpan;
        }

        public int Row { get; }
        public int Column { get; }
        public int RowSpan { get; }
        public int ColumnSpan { get; }
    }

    private static (int RowSpan, int ColumnSpan) MapSize(CardSize size) => size switch
    {
        CardSize.Micro => (1, 1),
        CardSize.Small => (1, 1),
        CardSize.Medium => (1, 2),
        CardSize.Wide => (1, 3),
        CardSize.Large => (2, 2),
        CardSize.Hero => (2, 3),
        _ => (1, 1),
    };

    private (int RowSpan, int ColumnSpan) ResolveSpan(UIElement child)
    {
        var explicitCardSize = GetCardSize(child);
        if (explicitCardSize.HasValue) return MapSize(explicitCardSize.Value);
        if (child is IBentoCard bento) return MapSize(bento.Size);
        return (Math.Max(1, GetRowSpan(child)), Math.Max(1, GetColumnSpan(child)));
    }

    private void ComputeLayout()
    {
        LayoutMap.Clear();
        var columns = Math.Max(1, Columns);
        var occupied = new HashSet<(int Row, int Col)>();

        // Pass 1 — explicit placements.
        var deferred = new List<(UIElement Child, int RowSpan, int ColSpan)>();
        foreach (UIElement child in InternalChildren)
        {
            if (child == null) continue;
            var (rs, cs) = ResolveSpan(child);
            cs = Math.Min(cs, columns);
            var er = GetRow(child);
            var ec = GetColumn(child);
            if (er >= 0 && ec >= 0)
            {
                ec = Math.Min(ec, columns - cs);
                LayoutMap[child] = new BentoSlot(er, ec, rs, cs);
                MarkOccupied(occupied, er, ec, rs, cs);
            }
            else
            {
                deferred.Add((child, rs, cs));
            }
        }

        // Pass 2 — auto-flow.
        foreach (var (child, rs, cs) in deferred)
        {
            var (row, col) = FindNextSlot(occupied, columns, rs, cs);
            LayoutMap[child] = new BentoSlot(row, col, rs, cs);
            MarkOccupied(occupied, row, col, rs, cs);
        }
    }

    private static void MarkOccupied(HashSet<(int, int)> occupied, int row, int col, int rowSpan, int colSpan)
    {
        for (var r = row; r < row + rowSpan; r++)
            for (var c = col; c < col + colSpan; c++)
                occupied.Add((r, c));
    }

    private static (int Row, int Col) FindNextSlot(HashSet<(int, int)> occupied, int columns, int rowSpan, int colSpan)
    {
        for (var r = 0; r < 1000; r++)
        {
            for (var c = 0; c <= columns - colSpan; c++)
            {
                if (Fits(occupied, r, c, rowSpan, colSpan)) return (r, c);
            }
        }
        return (0, 0);
    }

    private static bool Fits(HashSet<(int, int)> occupied, int row, int col, int rowSpan, int colSpan)
    {
        for (var r = row; r < row + rowSpan; r++)
            for (var c = col; c < col + colSpan; c++)
                if (occupied.Contains((r, c))) return false;
        return true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        ComputeLayout();

        var columns = Math.Max(1, Columns);
        var gap = Math.Max(0, Gap);

        double cellW;
        if (double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width))
        {
            cellW = CellSize;
        }
        else
        {
            cellW = (availableSize.Width - (columns - 1) * gap) / columns;
            if (cellW <= 0) cellW = CellSize;
        }
        var cellH = CellSize;

        var maxRow = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child == null || !LayoutMap.TryGetValue(child, out var slot)) continue;
            var w = slot.ColumnSpan * cellW + (slot.ColumnSpan - 1) * gap;
            var h = slot.RowSpan * cellH + (slot.RowSpan - 1) * gap;
            child.Measure(new Size(Math.Max(0, w), Math.Max(0, h)));
            var bottom = slot.Row + slot.RowSpan;
            if (bottom > maxRow) maxRow = bottom;
        }

        var width = double.IsInfinity(availableSize.Width) ? columns * CellSize + (columns - 1) * gap : availableSize.Width;
        var height = maxRow * cellH + Math.Max(0, maxRow - 1) * gap;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = Math.Max(1, Columns);
        var gap = Math.Max(0, Gap);
        var cellW = (finalSize.Width - (columns - 1) * gap) / columns;
        if (cellW <= 0) cellW = CellSize;
        var cellH = CellSize;

        var maxRow = 0;
        foreach (UIElement child in InternalChildren)
        {
            if (child == null || !LayoutMap.TryGetValue(child, out var slot)) continue;
            var x = slot.Column * (cellW + gap);
            var y = slot.Row * (cellH + gap);
            var w = slot.ColumnSpan * cellW + (slot.ColumnSpan - 1) * gap;
            var h = slot.RowSpan * cellH + (slot.RowSpan - 1) * gap;
            child.Arrange(new Rect(x, y, Math.Max(0, w), Math.Max(0, h)));
            var bottom = slot.Row + slot.RowSpan;
            if (bottom > maxRow) maxRow = bottom;
        }

        var height = maxRow * cellH + Math.Max(0, maxRow - 1) * gap;
        return new Size(finalSize.Width, height);
    }
}
