using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Support;
using System.Windows.Controls;

namespace KompasOS.UI.Views.Support;

/// <summary>
/// Filiallar-arası söhbət ekranı.
///
/// <para>
/// <b>Niyə <c>Unloaded</c> qoşqusu VAR — bu sətir dekorativ deyil.</b> ViewModel poll üçün
/// <c>DispatcherTimer</c> saxlayır; taymer aktiv olduğu müddətdə Dispatcher onu güclü
/// istinadla tutur və <c>Tick</c> lambdası ViewModel-i tutur. Naviqasiya köhnə view-u
/// dispose ETMİR (<c>NavigationService.SetCurrent</c> sadəcə <c>CurrentView</c>-u əvəzləyir),
/// View və ViewModel isə <c>AddTransient</c>-dir — yəni bu qoşqu olmasaydı hər
/// «filial söhbəti» naviqasiyası YENİ, heç vaxt dayanmayan bir poll döngəsi əlavə edərdi.
/// N naviqasiyadan sonra N paralel döngə eyni anda tiklənir, hər tik bir neçə Postgres
/// gedişi buraxır, bağlantı hovuzu (8) tükənir və nasazlıq <c>BRANCH_CHAT_POLL_FAILED</c>
/// sətrində SÜKUTLA udulur. Daha pisi: <c>SignOut</c>-dan sonra da işləyir — orfan taymer
/// login ekranı açıq ikən uydurma scope ilə sorğu göndərməyə davam edərdi.
/// </para>
///
/// <para>
/// Bu, KompasOS-un Python-dan C#-a köçürülmə SƏBƏBİ olan «dayandırılmayan arxa-fon döngəsi»
/// sinfinin eynisidir, ona görə qoşqu qardaş ekranlardakı hakim naxışla eynidir
/// (<c>DashboardBuilderView</c>, <c>CameraPickerView</c>, <c>KioskMainView</c>).
/// <c>Dispose</c> həm təkrar <c>Unloaded</c> atəşinə, həm də sonrakı yenidən-qoşulmaya
/// dözür (bax <see cref="InterBranchChatViewModel.Dispose"/>), ona görə burada əlavə
/// bayraq saxlamağa ehtiyac yoxdur.
/// </para>
/// </summary>
public partial class InterBranchChatView : UserControl
{
    public InterBranchChatView(InterBranchChatViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        this.LoadWhenAttached(() => vm.LoadAsync());
        Unloaded += (_, _) => vm.Dispose();
    }
}
