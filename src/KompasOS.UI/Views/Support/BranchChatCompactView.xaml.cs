using System.Windows.Controls;
using KompasOS.UI.ViewModels.Support;

namespace KompasOS.UI.Views.Support;

/// <summary>
/// Filiallar arası söhbətin dar görünüşü — sağ-aşağı söhbət pəncərəsinin içində,
/// <c>DataTemplate</c> ilə yaranır (ömür qoşqusu: <see cref="ChatViewLifetime"/>).
/// </summary>
public partial class BranchChatCompactView : UserControl
{
    public BranchChatCompactView()
    {
        InitializeComponent();
        ChatViewLifetime.Attach<InterBranchChatViewModel>(this, vm => vm.LoadAsync());
        ChatViewLifetime.ScrollToEndOnAdd(MessagesList, MessagesScroll);
    }
}
