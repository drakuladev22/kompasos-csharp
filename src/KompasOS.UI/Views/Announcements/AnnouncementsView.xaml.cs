using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Announcements;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Announcements;

public partial class AnnouncementsView : UserControl
{
    public AnnouncementsView(AnnouncementsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }
}
