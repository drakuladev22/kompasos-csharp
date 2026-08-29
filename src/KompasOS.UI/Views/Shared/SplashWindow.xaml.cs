using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Açılış splash pəncərəsi. Tema-uyğun splash PNG yükləyir; asset tapılmasa
/// fallback loqo + mətn göstərir. MainWindow render olduqdan sonra
/// <see cref="FadeOutAndClose"/> özü Close çağırır.
/// </summary>
public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadSplashArtwork();
    }

    private void LoadSplashArtwork()
    {
        // Fluent tema aşkarlanması: App resource-larından mövcud dictionary-ə
        // baxırıq. `Bg.PrimaryColor` işıqlı vs tünd səlahiyyəti göstərir —
        // parlaqlıq ~127-dən yuxarıdırsa dark asseti (üzərində açıq elementlər)
        // olmayacaq görkəm yaratmasın deyə light asset seçilir.
        var isDark = ResolveIsDarkTheme();
        var assetPath = isDark
            ? "pack://application:,,,/Assets/splash_dark.png"
            : "pack://application:,,,/Assets/splash_light.png";

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(assetPath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            SplashImage.Source = bmp;
        }
        catch
        {
            // Asset yoxdur/pozulub — fallback lockup-a keç.
            SplashImage.Visibility = Visibility.Collapsed;
            FallbackContent.Visibility = Visibility.Visible;
        }
    }

    private bool ResolveIsDarkTheme()
    {
        try
        {
            if (Application.Current is null) return true;
            if (Application.Current.TryFindResource("Bg.PrimaryColor") is Color c)
            {
                // Perceived luminance (Rec. 709). Aşağı = tünd tema.
                var lum = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
                return lum < 128;
            }
        }
        catch { /* fallback dark */ }
        return true;
    }

    public void UpdateStatus(string text)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => StatusText.Text = text));
            return;
        }
        StatusText.Text = text;
    }

    public void ShowAndFadeIn()
    {
        Show();
        if (Resources["FadeIn"] is Storyboard sb)
            sb.Begin(this);
    }

    public void FadeOutAndClose()
    {
        if (Resources["FadeOut"] is Storyboard sb)
        {
            sb.Completed += (_, _) => Close();
            sb.Begin(this);
        }
        else
        {
            Close();
        }
    }
}
