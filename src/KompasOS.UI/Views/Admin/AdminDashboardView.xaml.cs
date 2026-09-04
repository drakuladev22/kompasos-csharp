using System.Windows.Controls;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Admin;

public partial class AdminDashboardView : UserControl
{
    public AdminDashboardView(AdminDashboardViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        // `async (_, _) =>` YOX: o, gizli `async void`-dir və `LoadAsync` istisna atsa
        // prosesi öldürürdü (K-12). `LoadAsync` indi tam guard-lıdır — başladırıq,
        // gözləmirik; xəta ekranda `StatusMessage` kimi görünür.
        Loaded += (_, _) => _ = vm.LoadAsync();
    }
}
