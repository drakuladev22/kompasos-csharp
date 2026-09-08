using System.Windows.Controls;
using KompasOS.UI.ViewModels.Analytics;

namespace KompasOS.UI.Views.Analytics;

public partial class FraudConsoleView : UserControl
{
    public FraudConsoleView(FraudConsoleViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;

        // Cütlük hesablaması BAHALI sorğudur (aylıq giriş tarixçəsi) — QƏSDƏN avtomatik
        // işə düşmür; istifadəçi düymə ilə başladır.
    }
}
