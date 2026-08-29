using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using KompasOS.UI.Controls.BentoGrid;

namespace KompasOS.UI.Tests;

/// <summary>
/// Faza 8 — BentoGrid layout regressiya testləri.
/// <see cref="BentoGrid"/>-i STA thread-də renderlə, sonra ComputeLayout-un
/// yerləşdirdiyi (row, column, span) slotlarını yoxla.
/// </summary>
public class BentoGridLayoutTests
{
    [Fact]
    public void Layout_AutoFlow_PlacesChildrenLeftToRight() => Sta.Run(() =>
    {
        var grid = BuildGrid();
        var a = new Border();
        var b = new Border();
        grid.Children.Add(a);
        grid.Children.Add(b);

        Measure(grid);

        var slotA = GetSlot(grid, a);
        var slotB = GetSlot(grid, b);
        Assert.Equal((0, 0), (slotA.row, slotA.col));
        Assert.Equal((0, 1), (slotB.row, slotB.col));
    });

    [Fact]
    public void Layout_SkipsOccupiedCells() => Sta.Run(() =>
    {
        var grid = BuildGrid();
        // Explicit-placed 1×3 card at (0,0) → occupies columns 0,1,2 of row 0.
        var wide = new Border();
        BentoGrid.SetRow(wide, 0);
        BentoGrid.SetColumn(wide, 0);
        BentoGrid.SetCardSize(wide, CardSize.Wide);

        var small = new Border(); // 1×1 auto-flow → first free spot = (0,3).
        grid.Children.Add(wide);
        grid.Children.Add(small);

        Measure(grid);

        var wideSlot = GetSlot(grid, wide);
        var smallSlot = GetSlot(grid, small);
        Assert.Equal((0, 0, 1, 3), (wideSlot.row, wideSlot.col, wideSlot.rowSpan, wideSlot.colSpan));
        Assert.Equal((0, 3), (smallSlot.row, smallSlot.col));
    });

    [Fact]
    public void Layout_MediumCardTakesTwoColumns() => Sta.Run(() =>
    {
        var grid = BuildGrid();
        var medium = new Border();
        BentoGrid.SetCardSize(medium, CardSize.Medium);
        grid.Children.Add(medium);

        Measure(grid);

        var slot = GetSlot(grid, medium);
        Assert.Equal(1, slot.rowSpan);
        Assert.Equal(2, slot.colSpan);
    });

    [Fact]
    public void Layout_HeroCardTakesTwoRows_ThreeColumns() => Sta.Run(() =>
    {
        var grid = BuildGrid();
        var hero = new BentoCard { Size = CardSize.Hero };
        grid.Children.Add(hero);

        Measure(grid);

        var slot = GetSlot(grid, hero);
        Assert.Equal(2, slot.rowSpan);
        Assert.Equal(3, slot.colSpan);
    });

    [Fact]
    public void Layout_ExplicitRowColumn_OverridesAutoFlow() => Sta.Run(() =>
    {
        var grid = BuildGrid();
        // Explicit-placed small card at (2, 4) — sonra əlavə olunan auto card
        // ümumi ardıcıllıqda birinci slotdan başlayır, explicit-i itələmir.
        var pinned = new Border();
        BentoGrid.SetRow(pinned, 2);
        BentoGrid.SetColumn(pinned, 4);
        var floater = new Border();

        grid.Children.Add(pinned);
        grid.Children.Add(floater);

        Measure(grid);

        var pinnedSlot = GetSlot(grid, pinned);
        var floaterSlot = GetSlot(grid, floater);
        Assert.Equal((2, 4), (pinnedSlot.row, pinnedSlot.col));
        Assert.Equal((0, 0), (floaterSlot.row, floaterSlot.col));
    });

    // ---------- helpers ----------

    private static BentoGrid BuildGrid()
    {
        var g = new BentoGrid { Columns = 6, CellSize = 100, Gap = 8 };
        // Root olaraq ContentControl-a bağla ki, Measure/Arrange axını normal işləsin.
        var host = new ContentControl { Content = g, Width = 720, Height = 800 };
        host.Measure(new Size(720, 800));
        host.Arrange(new Rect(0, 0, 720, 800));
        return g;
    }

    private static void Measure(BentoGrid grid)
    {
        // Parent-in yenidən measure-u ilə BentoGrid.MeasureOverride tetiklenir.
        grid.Measure(new Size(720, double.PositiveInfinity));
        grid.Arrange(new Rect(0, 0, 720, grid.DesiredSize.Height));
    }

    private static (int row, int col, int rowSpan, int colSpan) GetSlot(BentoGrid grid, UIElement child)
    {
        var mapField = typeof(BentoGrid).GetField("LayoutMap", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var map = mapField.GetValue(grid)!;
        var indexer = map.GetType().GetProperty("Item")!;
        var slot = indexer.GetValue(map, new object[] { child })!;
        var t = slot.GetType();
        return (
            (int)t.GetProperty("Row")!.GetValue(slot)!,
            (int)t.GetProperty("Column")!.GetValue(slot)!,
            (int)t.GetProperty("RowSpan")!.GetValue(slot)!,
            (int)t.GetProperty("ColumnSpan")!.GetValue(slot)!
        );
    }
}
