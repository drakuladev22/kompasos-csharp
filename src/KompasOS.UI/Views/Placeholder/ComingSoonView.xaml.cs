using System.Windows.Controls;

namespace KompasOS.UI.Views.Placeholder;

public partial class ComingSoonView : UserControl
{
    public ComingSoonView() { InitializeComponent(); }
}

/// <summary>Konkret placeholder-lər ilə DI-a qeydiyyat.</summary>
public sealed class KioskPlaceholderView : ComingSoonView
{
    public KioskPlaceholderView() { DataContext = new PlaceholderContext("İşçi Ekranı", "5-vəziyyət dövrəsi, Morning Check-in stepper, chat widget bura qurulacaq."); }
}
public sealed class AdminPlaceholderView : ComingSoonView
{
    public AdminPlaceholderView() { DataContext = new PlaceholderContext("İdarəetmə Paneli", "İşçi idarəetmə, permission ekranları, hesabatlar."); }
}
public sealed class RootPlaceholderView : ComingSoonView
{
    public RootPlaceholderView() { DataContext = new PlaceholderContext("Root İdarəetmə Mərkəzi", "23 parametrin 4 tab-lı redaktoru — indi bu ekranı qurmağa keçirik."); }
}
public sealed class RecoveryPlaceholderView : ComingSoonView
{
    public RecoveryPlaceholderView() { DataContext = new PlaceholderContext("Bərpa Ekranı", "Ctrl+Shift+K ilə açıldınız. Config məlumatı, bağlantı testi, cədvəl yoxlaması buradadır."); }
}

public sealed record PlaceholderContext(string TitleAz, string SubtitleAz);
