using System.Windows.Controls;

namespace KompasOS.UI.Views.Support;

/// <summary>
/// Sağ-aşağı söhbət düyməsi. <c>DataContext</c> (<c>ChatLauncherViewModel</c>, tək nüsxə)
/// <c>App.WireChatLauncher</c>-da təyin olunur — shell ilə birlikdə yaşayır.
/// </summary>
public partial class ChatLauncherView : UserControl
{
    public ChatLauncherView() => InitializeComponent();
}
