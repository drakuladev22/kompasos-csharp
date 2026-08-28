using System.Windows.Controls;
using System.Windows.Input;
using KompasOS.UI.ViewModels;

namespace KompasOS.UI.Views.Login;

public partial class LoginView : UserControl
{
    public LoginView(LoginViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += async (_, _) => await vm.InitializeAsync();
    }

    // Niyə XAML KeyBinding əvəzinə code-behind PreviewKeyDown:
    // ComboBox (işçi seçimi) fokusda ikən öz type-ahead məntiqi ilə rəqəm
    // klavişlərini `KeyDown`-da UDA BİLİR — KeyBinding klaviş bubble-lənəndə
    // tətbiq olunduğu üçün ora çatmır. `PreviewKeyDown` UserControl-dan aşağıya
    // TUNNEL edir, ona görə ComboBox-dan ƏVVƏL bizim əlimizə çatır.
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (DataContext is not LoginViewModel vm) { base.OnPreviewKeyDown(e); return; }

        // Rəqəm (adi sətir və numpad, hər ikisi) → PIN-ə əlavə et.
        var digit = KeyToDigit(e.Key);
        if (digit is not null && vm.AppendDigitCommand.CanExecute(digit))
        {
            vm.AppendDigitCommand.Execute(digit);
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Back:
            case Key.Delete:
            case Key.Decimal:            // Numpad-dəki `.` — bəzi klaviaturalarda silmə üçün istifadə olunur
                if (vm.BackspaceCommand.CanExecute(null))
                {
                    vm.BackspaceCommand.Execute(null);
                    e.Handled = true;
                }
                return;

            case Key.Enter:  // Key.Return eyni dəyərdir (6) — ayrıca case olsa CS0152 verir
                if (vm.SubmitCommand.CanExecute(null))
                {
                    vm.SubmitCommand.Execute(null);
                    e.Handled = true;
                }
                return;

            case Key.Escape:
                if (vm.ClearPinCommand.CanExecute(null))
                {
                    vm.ClearPinCommand.Execute(null);
                    e.Handled = true;
                }
                return;
        }

        base.OnPreviewKeyDown(e);
    }

    // Adi rəqəm sətri (D0-D9) və numpad (NumPad0-NumPad9) — hər ikisi eyni.
    private static string? KeyToDigit(Key key) => key switch
    {
        Key.D0 or Key.NumPad0 => "0",
        Key.D1 or Key.NumPad1 => "1",
        Key.D2 or Key.NumPad2 => "2",
        Key.D3 or Key.NumPad3 => "3",
        Key.D4 or Key.NumPad4 => "4",
        Key.D5 or Key.NumPad5 => "5",
        Key.D6 or Key.NumPad6 => "6",
        Key.D7 or Key.NumPad7 => "7",
        Key.D8 or Key.NumPad8 => "8",
        Key.D9 or Key.NumPad9 => "9",
        _ => null,
    };
}
