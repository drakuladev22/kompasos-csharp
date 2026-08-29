using System;
using System.Windows;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Master;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Views.Master;

/// <summary>
/// SPEC bölmə 8 — Master License Panel host pəncərəsi. Konstruktor Master sessiyasını yoxlayır və
/// autentifikasiya yoxdursa <see cref="InvalidOperationException"/> atır — pəncərənin çərçivəsiz
/// təsadüfən açılması qeyri-mümkündür.
/// </summary>
public partial class MasterLicensePanelHostWindow : Window
{
    private readonly IServiceProvider _services;

    public MasterLicensePanelHostWindow(
        MasterLicensePanelHostViewModel vm,
        IMasterSession session,
        IServiceProvider services,
        TenantSubscriptionListView tenantList,
        VendorTelemetryDashboardView telemetry,
        UpdateBroadcastView broadcast)
    {
        if (!session.IsAuthenticated)
            throw new InvalidOperationException(
                "Master License Panel açıla bilmir — mTLS sertifikatı doğrulanmayıb. " +
                "IMasterSession.SignIn() Infrastructure handshake-i tamamlayanadək bu pəncərə açılmır.");

        InitializeComponent();
        DataContext = vm;
        _services = services;

        TenantListHost.Content = tenantList;
        TelemetryHost.Content = telemetry;
        BroadcastHost.Content = broadcast;
    }

    private void OpenKillSwitchWizard_Click(object sender, RoutedEventArgs e)
    {
        var wizard = _services.GetRequiredService<KillSwitchOrderWizardWindow>();
        wizard.Owner = this;
        wizard.ShowDialog();
    }
}
