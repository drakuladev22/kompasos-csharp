using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Plugins;
using KompasOS.Core.Domain.Plugins;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace KompasOS.UI.ViewModels.Plugins;

/// <summary>
/// SPEC bölmə 1 — Plugin quraşdırma sihirbazı (Root ONLY, hardlock=ROOT_ONLY).
/// <para>
/// Üç addım — paket seçimi → manifest baxışı → imza yoxlanışı + Root təsdiqi.
/// «Bir kliklə həm quraşdırma, həm işə salma» yayınmasın deyə: use-case
/// PENDING_APPROVAL statusunda yazır, aktivləşdirmə ayrıca kliklə (mövcud PluginManagement
/// ekranında) gedir. Sihirbaz yalnız QURAŞDIRMANI icra edir.
/// </para>
/// </summary>
public partial class PluginInstallWizardViewModel : ObservableObject
{
    private readonly PluginManagementUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<PluginInstallWizardViewModel> _log;

    [ObservableProperty] private int _currentStep;
    [ObservableProperty] private string? _packagePath;
    [ObservableProperty] private string _manifestName = string.Empty;
    [ObservableProperty] private string _manifestVersion = string.Empty;
    [ObservableProperty] private string _manifestPublisher = string.Empty;
    [ObservableProperty] private string _manifestCapabilities = string.Empty;
    [ObservableProperty] private string _signatureHex = string.Empty;
    [ObservableProperty] private bool _rootAcknowledged;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _installFinished;

    public Guid ScopeTenantId { get; set; } = Guid.Empty;

    public PluginInstallWizardViewModel(
        PluginManagementUseCase useCase,
        ICurrentActorContext actor,
        ILogger<PluginInstallWizardViewModel> log)
    {
        _useCase = useCase;
        _actor = actor;
        _log = log;
    }

    public bool IsStep0 => CurrentStep == 0;
    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStep0));
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(IsStep3));
    }

    [RelayCommand]
    private void PickPackage()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Plugin paketini seçin",
            Filter = "Plugin paketləri (*.kpp;*.zip)|*.kpp;*.zip|Bütün fayllar (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        PackagePath = dlg.FileName;
        StatusMessage = $"Paket seçildi: {Path.GetFileName(dlg.FileName)}";
    }

    [RelayCommand]
    private void GoToManifest()
    {
        if (string.IsNullOrWhiteSpace(PackagePath) || !File.Exists(PackagePath))
        {
            StatusMessage = "Paket faylı seçilməyib.";
            return;
        }
        // Real manifest oxuma alt-sistemi Infrastructure-a bağlanacaq — hazırda yerdə boşdur.
        // İstifadəçi əl ilə daxil edir; imza yoxlanışı use-case-də əsl qapıdır.
        if (string.IsNullOrWhiteSpace(ManifestName))
            ManifestName = Path.GetFileNameWithoutExtension(PackagePath);
        CurrentStep = 1;
    }

    [RelayCommand]
    private void GoToSignature()
    {
        if (string.IsNullOrWhiteSpace(ManifestName) || string.IsNullOrWhiteSpace(ManifestVersion) ||
            string.IsNullOrWhiteSpace(ManifestPublisher))
        {
            StatusMessage = "Manifest sahələri boş qala bilməz.";
            return;
        }
        CurrentStep = 2;
    }

    [RelayCommand]
    private void GoBack()
    {
        if (CurrentStep > 0) CurrentStep--;
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (string.IsNullOrWhiteSpace(SignatureHex))
        {
            StatusMessage = "İmza sətri boşdur — imzasız paket rədd olunacaq.";
            return;
        }
        if (!RootAcknowledged)
        {
            StatusMessage = "Root təsdiqi qutusu qeyd olunmalıdır.";
            return;
        }
        var confirm = MessageBox.Show(
            $"«{ManifestName} v{ManifestVersion}» plugin-i quraşdırılsın?\n\n" +
            "İmza yoxlanışından keçəcək və PENDING_APPROVAL statusunda yazılacaq.\n" +
            "Aktivləşdirmə ayrıca — Plugin İdarəetməsi ekranından — gedir.",
            "Plugin quraşdır",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var manifest = new PluginManifest(
                Name: ManifestName.Trim(),
                Version: ManifestVersion.Trim(),
                Publisher: ManifestPublisher.Trim(),
                Capabilities: ParseCapabilities(ManifestCapabilities));

            var result = await _useCase.InstallAsync(
                ScopeTenantId, _actor.ActorId, PackagePath!, manifest, SignatureHex.Trim());
            HandleOutcome(result.Outcome);
            if (result.Outcome == PluginOutcome.Ok)
            {
                InstallFinished = true;
                CurrentStep = 3;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Plugin quraşdırma uğursuz");
            StatusMessage = $"Xəta: {ex.Message}";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Reset()
    {
        PackagePath = null;
        ManifestName = string.Empty;
        ManifestVersion = string.Empty;
        ManifestPublisher = string.Empty;
        ManifestCapabilities = string.Empty;
        SignatureHex = string.Empty;
        RootAcknowledged = false;
        InstallFinished = false;
        CurrentStep = 0;
        StatusMessage = "Sihirbaz sıfırlandı.";
    }

    private static string[] ParseCapabilities(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        return raw.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private void HandleOutcome(PluginOutcome outcome)
    {
        StatusMessage = outcome switch
        {
            PluginOutcome.Ok => "Plugin quraşdırıldı — indi Plugin İdarəetməsi ekranından təsdiqləyin.",
            PluginOutcome.NotAuthorized => "İcazə yoxdur — Root tələb olunur (can_manage_plugins, ROOT_ONLY).",
            PluginOutcome.UntrustedClock => "Server saatı etibarsız — quraşdırma dayandırıldı.",
            PluginOutcome.SignatureRejected => "İmza rədd edildi — paket bazaya yazılmadı.",
            PluginOutcome.InvalidInput => "Manifest və ya paket yolu yanlışdır.",
            PluginOutcome.NotFound => "Plugin tapılmadı.",
            _ => outcome.ToString(),
        };
    }
}
