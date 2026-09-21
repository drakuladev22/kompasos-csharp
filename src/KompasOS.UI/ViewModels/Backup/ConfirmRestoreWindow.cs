using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KompasOS.UI.ViewModels.Backup;

namespace KompasOS.UI.ViewModels.Backup;

/// <summary>
/// Bərpa təsdiqi üçün xüsusi modal — hərfi-hərf «MƏN BƏRPA ETMƏK İSTƏYİRƏM» tələb edir.
/// «Təsdiqlə» düyməsi yalnız daxil edilən mətn tam üst-üstə düşəndə aktivləşir; UC də
/// eyni yoxlamanı təkrar edir (defence-in-depth).
/// <para>
/// <b>Niyə ReasonInputWindow yetmir:</b> o modal yalnız minimum uzunluğu yoxlayır, bizə HƏRFİ
/// bərabərlik lazımdır — səhv basılış «istəyən yaz+ok» ilə silinməsin.
/// </para>
/// </summary>
internal static class ConfirmRestoreWindow
{
    public static string? Prompt(BackupRow row, string requiredPhrase)
    {
        var win = new Window
        {
            Title = "Bərpanı təsdiqlə",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
        };

        // ÇÖKMƏ DÜZƏLİŞİ (2026-09-21): burada `Owner = Application.Current?.MainWindow`
        // yazılırdı və «Bərpa et» düyməsində proqram ÇÖKÜRDÜ:
        //   System.ArgumentException: Cannot set Owner property to itself
        // Həmin anda `Application.MainWindow` elə yaradılmaqda olan pəncərənin ÖZÜ idi.
        // İstisna `AsyncRelayCommand`-in davamında dispatcher-ə çıxırdı, `Restore`-un
        // try/catch-i isə `Prompt`-u ƏHATƏ ETMİR (o, try-dan əvvəl çağırılır) — nəticədə
        // tutulmamış qalıb prosesi öldürürdü.
        //
        // `WindowOwnerHelper` məhz bunun üçün mövcuddur (self/görünürlük yoxlaması +
        // owner tapılmayanda ekran mərkəzinə düşmə). Bu fayl onu yan keçmişdi.
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(win);
        win.SetResourceReference(Control.BackgroundProperty, "Bg.Content");
        win.SetResourceReference(Control.ForegroundProperty, "Text.Primary");

        var stack = new StackPanel { Margin = new Thickness(24) };

        stack.Children.Add(new TextBlock
        {
            Text = $"«{row.LabelAz}» ({row.StorageRef}) nöqtəsindən BƏRPA edilir. Cari data ÜZƏRİNƏ yazılacaq.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });

        stack.Children.Add(new TextBlock
        {
            Text = $"Təsdiq üçün aşağıdakı ifadəni HƏRFİ-HƏRF daxil edin:",
            Margin = new Thickness(0, 0, 0, 4),
        });

        var phraseBox = new TextBlock
        {
            Text = requiredPhrase,
            FontFamily = new FontFamily("Consolas"),
            FontWeight = FontWeights.Bold,
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 12),
        };
        phraseBox.SetResourceReference(Control.BackgroundProperty, "Bg.Surface");
        stack.Children.Add(phraseBox);

        var input = new TextBox
        {
            AcceptsReturn = false,
            Padding = new Thickness(8),
        };
        stack.Children.Add(input);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
        };
        var cancel = new Button { Content = "Ləğv et", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(16, 6, 16, 6) };
        var ok = new Button { Content = "BƏRPA ET", IsEnabled = false, Padding = new Thickness(16, 6, 16, 6) };
        ok.SetResourceReference(Control.BackgroundProperty, "State.Danger");
        ok.SetResourceReference(Control.ForegroundProperty, "Bg.Card");
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        stack.Children.Add(buttons);

        win.Content = stack;

        string? result = null;
        input.TextChanged += (_, _) => ok.IsEnabled = input.Text == requiredPhrase;
        ok.Click += (_, _) => { result = input.Text; win.DialogResult = true; };
        cancel.Click += (_, _) => win.DialogResult = false;

        return win.ShowDialog() == true ? result : null;
    }
}
