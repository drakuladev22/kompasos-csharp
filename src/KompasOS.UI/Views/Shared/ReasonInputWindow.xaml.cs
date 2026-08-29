using System.Windows;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Səbəb tələb edən qərarlar üçün (məsələn, cərimə rəddi — <c>Fine.MinReversalReasonLength</c>)
/// kiçik modal dialoq. Layihədə hələ <c>MaterialDesignThemes.DialogHost</c> istifadə olunmur —
/// mövcud konvensiya (<c>MessageBox.Show</c>) ilə eyni sadəlikdə saxlanılıb.
/// </summary>
public partial class ReasonInputWindow : Window
{
    private readonly int _minLength;

    public string? Reason { get; private set; }

    public ReasonInputWindow(string title, string message, int minLength)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        _minLength = minLength;
        Owner = Application.Current?.MainWindow;
    }

    private void Scrim_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        DialogResult = false;
    }

    private void ReasonBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => OkButton.IsEnabled = ReasonBox.Text.Trim().Length >= _minLength;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Reason = ReasonBox.Text.Trim();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Modal göstərir; ləğv edilərsə <c>null</c> qaytarır.</summary>
    public static string? Prompt(string title, string message, int minLength)
    {
        var win = new ReasonInputWindow(title, message, minLength);
        return win.ShowDialog() == true ? win.Reason : null;
    }
}
