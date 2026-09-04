using System;
using System.Windows.Controls;
using System.Windows.Input;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Login;

/// <summary>
/// Python `AdminLoginScreen` (group_a_entry.py) ekvivalenti — username + parol.
/// PasswordBox.Password DP olmadığı üçün ViewModel-ə əl ilə ötürülür.
/// </summary>
public partial class LoginView : UserControl
{
    private readonly LoginViewModel _vm;

    public LoginView(LoginViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        try
        {
            // TƏHLÜKƏSİZLİK FIX: VM.Password təmizlənir, amma PasswordBox öz mətnini
            // saxlayır (Password DP deyil, binding yoxdur). LoginView + LoginViewModel
            // singleton olduğu üçün logout-dan sonra login-ə qayıdanda əvvəlki istifadəçinin
            // parolu qutuda qalır və göndərilə bilirdi. Qutu burada məcburi təmizlənir.
            PasswordBox.Clear();
            await _vm.InitializeAsync().ConfigureAwait(true);
            UsernameBox?.Focus();
        }
        catch (Exception ex)
        {
            // async void — istisna handle olunmasa proses çökür.
            System.Diagnostics.Trace.WriteLine($"[LoginView.OnLoaded] {ex}");
        }
    }

    private void PasswordBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm && sender is PasswordBox pb)
            vm.Password = pb.Password;
    }

    private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        // Enter → submit (IsDefault Button-un işi de var, amma PasswordBox fokusda
        // olduqda IsDefault bəzən işləmir — bu ekstra qorunmadır).
        if (e.Key == Key.Enter && DataContext is LoginViewModel vm)
        {
            if (vm.SubmitCommand.CanExecute(null))
            {
                vm.SubmitCommand.Execute(null);
                e.Handled = true;
            }
        }
    }
}
