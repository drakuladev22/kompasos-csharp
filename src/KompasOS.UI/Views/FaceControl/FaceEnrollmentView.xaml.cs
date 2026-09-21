using System.Windows.Controls;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.FaceControl;

namespace KompasOS.UI.Views.FaceControl;

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatı idarəetmə ekranı.
/// <para>
/// Yükləmə <c>LoadWhenAttached</c> ilədir (Y-65): birbaşa <c>Loaded += async</c> gizli
/// <c>async void</c> yaradır və tutulmamış istisna prosesi öldürür.
/// </para>
/// </summary>
public partial class FaceEnrollmentView : UserControl
{
    public FaceEnrollmentView(FaceEnrollmentViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());

        // Canlı önbaxış EKRANLA BİRLİKDƏ yaşayır.
        //
        // `Unloaded`-da dayandırmaq MƏCBURİDİR: dövrə hər 150 ms-də kamerada kadr
        // istəyir və ekran bağlandıqdan sonra da işləsəydi, kamera əbədi tutulu qalar,
        // digər ekranların (üz qapısı, kiosk yoxlaması) kadr istəyi taymauta düşərdi.
        Loaded += (_, _) => vm.StartPreview();
        Unloaded += (_, _) => vm.StopPreview();
    }
}
