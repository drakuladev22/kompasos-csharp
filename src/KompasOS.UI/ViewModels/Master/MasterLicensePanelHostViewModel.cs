using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.UI.Services;

namespace KompasOS.UI.ViewModels.Master;

/// <summary>
/// SPEC bölmə 8 — Master License Panel host pəncərəsinin ViewModel-i.
/// <para>
/// <b>AYRI PƏNCƏRƏ:</b> MainWindow shell-inin daxilində yaşamır. Tenant Root pəncərəsinin
/// yanlışlıqla bu paneli görməsi ehtimalını sıfırlayır — müştəri kassa PC-sində belə "Master Panel"
/// tab-ı görünüşü qeyri-mümkündür (Master pəncərəsi ayrı sertifikat handshake-i ilə açılır).
/// </para>
/// </summary>
public partial class MasterLicensePanelHostViewModel : ObservableObject
{
    private readonly IMasterSession _session;

    /// <summary>Aktiv tab indeksi. 0=Tenants, 1=Telemetry, 2=KillSwitch, 3=Broadcasts.</summary>
    [ObservableProperty] private int _selectedTabIndex;

    public bool IsAuthenticated => _session.IsAuthenticated;

    public string ConnectionStatus => _session.IsAuthenticated
        ? $"Connected via cert: SHA256:{_session.CertificateThumbprint}"
        : "Master sertifikatı doğrulanmayıb — pəncərə açılmır.";

    public string MasterActorLabel => _session.MasterActorId is { } id
        ? $"Master aktoru: {id:N}"
        : "Aktor: —";

    public MasterLicensePanelHostViewModel(IMasterSession session)
    {
        _session = session;
    }

    [RelayCommand]
    private void SelectTab(string index)
    {
        if (int.TryParse(index, out var i)) SelectedTabIndex = i;
    }
}
