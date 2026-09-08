using System.Windows.Controls;
using KompasOS.UI.ViewModels.Payments;

namespace KompasOS.UI.Views.Payments;

/// <summary>
/// Ödənişlər ekranı. <c>PasswordBox.Password</c> DependencyProperty DEYİL, ona görə SMTP
/// parolu binding ilə deyil, burada — <see cref="SecureString"/> formasında — ViewModel-ə
/// ötürülür. Açıq mətn heç bir observable sahədə saxlanmır.
/// </summary>
public partial class PaymentsView : UserControl
{
    public PaymentsView(PaymentsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Siyahı şəbəkədən oxunur — konstruktor async iş görə bilməz.
        Loaded += (_, _) =>
        {
            if (vm.LoadCommand.CanExecute(null)) vm.LoadCommand.Execute(null);
        };
    }

    private void SmtpPasswordBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is PaymentsViewModel vm && sender is PasswordBox box)
            vm.NewSmtpPassword = box.SecurePassword;
    }
}
