namespace KompasOS.UI.Controls.HaulixShell;

/// <summary>
/// Haulix status ailəsi — 5 semantik vəziyyət: Aktiv/Diqqət/Problem/Gözləmə/Məlumat.
/// Adlar Azərbaycanca saxlanılır ki, XAML və domain rol-nişanları eyni sözlü olsun.
/// </summary>
public enum StatusKind
{
    Aktiv,
    Diqqət,
    Problem,
    Gözləmə,
    Məlumat
}

/// <summary>Trend istiqaməti — TrendBadge ox və rəngini seçmək üçün.</summary>
public enum TrendKind
{
    Up,
    Down,
    Flat
}
