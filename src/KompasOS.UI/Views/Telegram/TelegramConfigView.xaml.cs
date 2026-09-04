using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Telegram;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Telegram;

/// <summary>
/// PasswordBox məzmununu ViewModel-in <see cref="TelegramConfigViewModel.NewToken"/> sahəsinə
/// SecureString kimi keçirir — plain-text heç vaxt string property olaraq saxlanmır.
/// </summary>
public partial class TelegramConfigView : UserControl
{
    public TelegramConfigView(TelegramConfigViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
    }

    private void NewTokenBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is TelegramConfigViewModel vm && sender is PasswordBox box)
            vm.NewToken = box.SecurePassword;
    }
}
