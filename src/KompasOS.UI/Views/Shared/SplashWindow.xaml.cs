using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Açılış splash pəncərəsi. <see cref="ShowAndFadeIn"/> pəncərəni göstərir və
/// fade-in animasiyası başladır. <see cref="FadeOutAndClose"/> MainWindow
/// render olduqdan sonra çağırılır — animasiya tamamlanınca özü Close()
/// çağırır.
/// </summary>
public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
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
