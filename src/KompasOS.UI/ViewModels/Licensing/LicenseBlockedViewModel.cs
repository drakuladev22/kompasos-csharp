using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Licensing;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Licensing;

/// <summary>
/// Lisenziya bitdikdə/dayandırıldıqda göstərilən tam-ekran bloklama.
///
/// <para>
/// <b>Niyə ayrıca ekran, snackbar deyil:</b> bu, məlumat deyil, QAPIDIR. Snackbar bir neçə
/// saniyəyə itir və istifadəçi işləməyə davam edir — yəni bloklama olmur. Ayrıca marşrut isə
/// naviqasiyanı tutur və çıxış yolunu (ödəniş/əlaqə) açıq göstərir.
/// </para>
///
/// <para>
/// <b>Ekranda «keç» düyməsi YOXDUR</b> — olsaydı bloklama məsləhətə çevrilərdi. Yeganə yol
/// vəziyyəti YENİDƏN yoxlamaqdır: ödəniş edildikdən sonra vendor sətri yeniləyir və
/// «Yenidən yoxla» düyməsi dərhal buraxır (proqramı bağlamağa ehtiyac yoxdur).
/// </para>
/// </summary>
public partial class LicenseBlockedViewModel : ObservableObject
{
    private readonly ILicenseGate _gate;
    private readonly ILogger<LicenseBlockedViewModel> _log;

    [ObservableProperty] private string _title = "Lisenziya aktiv deyil";
    [ObservableProperty] private string _detail = string.Empty;
    [ObservableProperty] private string _hint = string.Empty;
    [ObservableProperty] private bool _isBusy;

    public LicenseBlockedViewModel(ILicenseGate gate, ILogger<LicenseBlockedViewModel> log)
    {
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        Apply();
        _gate.Changed += (_, _) => Apply();
    }

    private void Apply()
    {
        Detail = _gate.StatusText;
        Title = _gate.Current?.State switch
        {
            LicenseState.Blocked => "Lisenziya dayandırılıb",
            LicenseState.Expired => "Lisenziyanın müddəti bitib",
            _ => "Lisenziya aktiv deyil",
        };
        Hint = _gate.Current?.State == LicenseState.Blocked
            ? "Hesabınız təchizatçı tərəfindən dayandırılıb. Zəhmət olmasa təchizatçı ilə əlaqə saxlayın."
            : "Ödənişi tamamladıqdan sonra «Yenidən yoxla» düyməsini basın — proqramı bağlamağa ehtiyac yoxdur.";
    }

    [RelayCommand]
    private async Task RecheckAsync()
    {
        try
        {
            IsBusy = true;
            // KEŞ KEÇİLİR: bu, istifadəçinin ÖZ tələbidir. Keşli yol 15 dəqiqə köhnə
            // nəticə qaytarır — ödəniş edilsə belə düymə heç nə dəyişmirdi.
            await _gate.RefreshAsync(force: true);
            // Buraxılış qərarını BURADA vermirik: `App` `ILicenseGate.Changed`-ə abunədir və
            // `IsBlocked` false olan kimi istifadəçini geri qaytarır. İki yerdə qərar versək
            // ekran «keçdi» sanıb, naviqasiya isə bloklanmış qala bilərdi.
            _log.LogInformation("LICENSE_RECHECK_REQUESTED blocked={Blocked}", _gate.IsBlocked);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "LICENSE_RECHECK_FAILED");
            Detail = "Yoxlama alınmadı — şəbəkə/baza bağlantısını yoxlayın.";
        }
        finally { IsBusy = false; }
    }
}
