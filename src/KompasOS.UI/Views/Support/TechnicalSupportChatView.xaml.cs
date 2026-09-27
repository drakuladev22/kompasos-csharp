using System.Windows.Controls;
using KompasOS.UI.ViewModels.Support;

namespace KompasOS.UI.Views.Support;

/// <summary>
/// Texniki dəstək yazışması — sağ-aşağı söhbət pəncərəsinin içində, <c>DataTemplate</c> ilə
/// yaranır (ömür qoşqusu: <see cref="ChatViewLifetime"/>).
/// </summary>
public partial class TechnicalSupportChatView : UserControl
{
    public TechnicalSupportChatView()
    {
        InitializeComponent();
        ChatViewLifetime.Attach<TechnicalSupportChatViewModel>(this, vm => vm.LoadAsync());
        ChatViewLifetime.ScrollToEndOnAdd(MessagesList, MessagesScroll);
    }
}
