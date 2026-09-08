using System;
using System.Windows;
using System.Windows.Controls;
using KompasOS.UI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// SPEC bölmə 7 — Yardım düyməsi. Hər əsas view-ın başlığında sağda göstərilir.
/// <para>
/// <b>Niyə self-contained:</b> hər ViewModel-ə <c>ShowHelpCommand</c> əlavə etmək əvəzinə,
/// düymə özü <see cref="TopicKey"/>-i istifadə edərək <see cref="IHelpTopicRegistry"/>-dən
/// mövzunu çəkir və popup açır. Bu 30+ view-un VM-lərinə identik boilerplate əlavə etməyi
/// aradan qaldırır. Registry <c>App.Services</c> DI konteynerindən resolve olunur.
/// </para>
/// </summary>
public partial class HelpButton : UserControl
{
    public static readonly DependencyProperty TopicKeyProperty =
        DependencyProperty.Register(nameof(TopicKey), typeof(string), typeof(HelpButton),
            new PropertyMetadata(string.Empty));

    /// <summary>Route açarı — <see cref="HelpTopicRegistry"/>-də qeyd olunmuş mətn.</summary>
    public string TopicKey
    {
        get => (string)GetValue(TopicKeyProperty);
        set => SetValue(TopicKeyProperty, value);
    }

    public HelpButton()
    {
        InitializeComponent();
    }

    private async void Help_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Application.Current is not App app) return;
            var registry = app.Services.GetService<IHelpTopicRegistry>();
            if (registry is null)
            {
                KompasDialog.Show(
                    "Yardım xidməti hələ konfiqurasiya edilməyib.",
                    "Yardım", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var topic = await registry.GetTopicAsync(TopicKey ?? string.Empty).ConfigureAwait(true);
            if (topic is null)
            {
                KompasDialog.Show(
                    $"Bu ekran üçün ({TopicKey}) yardım mətni tapılmadı.",
                    "Yardım", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var win = new HelpPopupWindow(topic);
            win.ShowDialog();
        }
        catch (Exception ex)
        {
            // PENTEST FIX F-1: ex.Message birbaşa dialoq-a atmaqla stack/DB izləri sızıntısı
            // riski. Yardım axını əsas iş axınını dayandırmamalıdır — sükutla sürüşürük;
            // texniki detal Trace-ə düşür.
            System.Diagnostics.Trace.WriteLine($"[HelpButton] {ex}");
            KompasDialog.Show("Yardım açıla bilmədi.", "Yardım",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
