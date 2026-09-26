using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Plugins;
using KompasOS.Core.Domain.Plugins;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace KompasOS.UI.ViewModels.Plugins;

/// <summary>
/// SPEC bölmə 1 — Plugin quraşdırma sihirbazı (Root ONLY, hardlock=ROOT_ONLY).
/// <para>
/// Üç addım — paket seçimi + hash → zip-dən manifest baxışı → imza yoxlanışı + Root
/// hərfi təsdiqi. «Bir kliklə həm quraşdırma, həm işə salma» yayınmasın deyə: use-case
/// PENDING_APPROVAL statusunda yazır, aktivləşdirmə ayrıca kliklə (mövcud PluginManagement
/// ekranında) gedir. Sihirbaz yalnız QURAŞDIRMANI icra edir.
/// </para>
/// <para>
/// <b>Real imza pre-flight:</b> Addım 3-də hələ Install-a getməzdən əvvəl
/// <see cref="IPluginSignatureVerifier"/> vasitəsilə vizual yoxlama aparılır — yaşıl badge
/// «İmza doğrulanıb» və ya qırmızı «İmza yalançıdır — YÜKLƏMƏ MÜMKÜN DEYİL». Bu, əsl qapı
/// deyil (use-case də təkrar yoxlayır — struktur zəmanət ikinci qat), lakin istifadəçiyə
/// açıq geribildiriş verir.
/// </para>
/// </summary>
public partial class PluginInstallWizardViewModel : ObservableObject
{
    private const string ManifestEntry = "plugin.manifest.json";
    private const string SignatureEntry = "plugin.signature.hex";
    private const int MinRootAckLength = 10;

    private readonly PluginManagementUseCase _useCase;
    private readonly IPluginSignatureVerifier _verifier;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<PluginInstallWizardViewModel> _log;

    [ObservableProperty] private int _currentStep;
    [ObservableProperty] private string? _packagePath;
    [ObservableProperty] private string? _packageSha256;
    [ObservableProperty] private string _manifestName = string.Empty;
    [ObservableProperty] private string _manifestVersion = string.Empty;
    [ObservableProperty] private string _manifestPublisher = string.Empty;
    [ObservableProperty] private string _manifestCapabilities = string.Empty;
    [ObservableProperty] private string _manifestDescription = string.Empty;
    [ObservableProperty] private string _signatureHex = string.Empty;
    [ObservableProperty] private bool _rootAcknowledged;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _installFinished;

    /// <summary>Manifest.json zip-dən oxundu?</summary>
    [ObservableProperty] private bool _manifestLoadedFromZip;

    /// <summary>Signature.hex zip-dən oxundu (auto-fill)?</summary>
    [ObservableProperty] private bool _signatureFromZip;

    /// <summary>Pre-flight nəticəsi: null = hələ yoxlanmayıb, true = keçdi, false = rədd edildi.</summary>
    [ObservableProperty] private bool? _preflightVerified;

    [ObservableProperty] private string? _preflightMessage;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranin sorgularinin getdiyi tenant.
    ///
    /// <para>
    /// <b>BUG FIX &#8212; evvel sabit <c>Guid.Empty</c> idi.</b> Yeni ekran login-den asili
    /// olmayaraq BOS GUID-li &#171;sirkete&#187; sorgu gonderirdi: oxu yollari hemise bos netice
    /// qaytarir, yazi yollari ise setri hec bir sirkete aid olmayan tenant altinda
    /// yaradirdi. Sehv istifadeciye xeta kimi YOX, &#171;melumat yoxdur&#187; kimi gorunurdu &#8212;
    /// ona gore uzun muddet nezerden qacdi.
    /// </para>
    /// <para>
    /// Indi deyer login-den gelen heqiqi scope-dan oxunur. Setter yalniz test/debug
    /// ucun saxlanilib (<c>CatalogManagementViewModel</c>-deki eyni naxis).
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    public PluginInstallWizardViewModel(
        PluginManagementUseCase useCase,
        IPluginSignatureVerifier verifier,
        ICurrentActorContext actor,
        ILogger<PluginInstallWizardViewModel> log)
    {
        _useCase = useCase;
        _verifier = verifier;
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
    private async Task PickPackageAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Plugin paketini seçin",
            Filter = "Plugin paketləri (*.zip;*.kompasos-plugin;*.kpp)|*.zip;*.kompasos-plugin;*.kpp|Bütün fayllar (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        PackagePath = dlg.FileName;
        StatusMessage = $"Paket seçildi: {Path.GetFileName(dlg.FileName)}. Hash hesablanır…";
        try
        {
            IsBusy = true;
            PackageSha256 = await ComputeSha256Async(dlg.FileName).ConfigureAwait(true);
            StatusMessage = $"Hash: {PackageSha256}";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SHA-256 hesablanmadı");
            PackageSha256 = null;
            StatusMessage = UserFacingError.Describe(ex, "Hash hesablanmadı");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void GoToManifest()
    {
        if (string.IsNullOrWhiteSpace(PackagePath) || !File.Exists(PackagePath))
        {
            StatusMessage = "Paket faylı seçilməyib.";
            return;
        }

        // Zip-dən plugin.manifest.json və (varsa) plugin.signature.hex çıxar.
        ManifestLoadedFromZip = false;
        SignatureFromZip = false;
        try
        {
            using var archive = ZipFile.OpenRead(PackagePath!);
            var manifestEntry = archive.Entries.FirstOrDefault(
                e => string.Equals(e.FullName, ManifestEntry, StringComparison.OrdinalIgnoreCase));
            if (manifestEntry is not null)
            {
                using var stream = manifestEntry.Open();
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var json = reader.ReadToEnd();
                if (TryParseManifest(json))
                    ManifestLoadedFromZip = true;
            }

            var sigEntry = archive.Entries.FirstOrDefault(
                e => string.Equals(e.FullName, SignatureEntry, StringComparison.OrdinalIgnoreCase));
            if (sigEntry is not null)
            {
                using var stream = sigEntry.Open();
                using var reader = new StreamReader(stream, Encoding.UTF8);
                SignatureHex = reader.ReadToEnd().Trim();
                SignatureFromZip = true;
            }
        }
        catch (InvalidDataException)
        {
            StatusMessage = "Fayl zip formatında deyil — manifest oxuna bilmədi. Sahələri əl ilə doldurun.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Zip oxunmadı");
            StatusMessage = $"Zip oxunmadı: {UserFacingError.Describe(ex)}. Sahələri əl ilə doldurun.";
        }

        // Ad hələ boşdursa fayl adından fallback ver.
        if (string.IsNullOrWhiteSpace(ManifestName))
            ManifestName = Path.GetFileNameWithoutExtension(PackagePath);

        CurrentStep = 1;
    }

    private bool TryParseManifest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("name", out var nameEl)) ManifestName = nameEl.GetString() ?? string.Empty;
            if (root.TryGetProperty("version", out var verEl)) ManifestVersion = verEl.GetString() ?? string.Empty;
            if (root.TryGetProperty("publisher", out var pubEl)) ManifestPublisher = pubEl.GetString() ?? string.Empty;
            if (root.TryGetProperty("description", out var descEl)) ManifestDescription = descEl.GetString() ?? string.Empty;
            if (root.TryGetProperty("capabilities", out var capEl) && capEl.ValueKind == JsonValueKind.Array)
            {
                var caps = capEl.EnumerateArray().Select(x => x.GetString() ?? string.Empty)
                    .Where(s => !string.IsNullOrWhiteSpace(s));
                ManifestCapabilities = string.Join(", ", caps);
            }
            return true;
        }
        catch (JsonException ex)
        {
            _log.LogWarning(ex, "plugin.manifest.json parse edilmədi");
            return false;
        }
    }

    [RelayCommand]
    private async Task GoToSignatureAsync()
    {
        if (string.IsNullOrWhiteSpace(ManifestName) || string.IsNullOrWhiteSpace(ManifestVersion) ||
            string.IsNullOrWhiteSpace(ManifestPublisher))
        {
            StatusMessage = "Manifest sahələri boş qala bilməz.";
            return;
        }
        CurrentStep = 2;
        // Signature zip-dən avtomatik gəlibsə dərhal pre-flight yoxlaması aparaq.
        if (SignatureFromZip && !string.IsNullOrWhiteSpace(SignatureHex))
            await VerifySignatureAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task VerifySignatureAsync()
    {
        PreflightVerified = null;
        PreflightMessage = "Yoxlanılır…";
        if (string.IsNullOrWhiteSpace(SignatureHex))
        {
            PreflightVerified = false;
            PreflightMessage = "İmza boşdur — imzasız paket rədd olunacaq.";
            return;
        }
        if (string.IsNullOrWhiteSpace(PackagePath) || !File.Exists(PackagePath))
        {
            PreflightVerified = false;
            PreflightMessage = "Paket tapılmadı.";
            return;
        }
        try
        {
            IsBusy = true;
            var manifest = BuildManifest();
            var result = await _verifier.VerifyAsync(PackagePath!, manifest, SignatureHex.Trim()).ConfigureAwait(true);
            PreflightVerified = result.Verified;
            PreflightMessage = result.Verified
                ? $"İmza doğrulanıb ({result.Reason})."
                : $"İmza YALANÇIDIR: {result.Reason}. YÜKLƏMƏ MÜMKÜN DEYİL.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Pre-flight imza yoxlaması uğursuz");
            PreflightVerified = false;
            PreflightMessage = UserFacingError.Describe(ex, "Yoxlama xətası");
        }
        finally { IsBusy = false; }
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
        if (PreflightVerified != true)
        {
            StatusMessage = "İmza pre-flight-dan keçmədi — «İmzanı yoxla» düyməsinə basın.";
            return;
        }
        if (!RootAcknowledged)
        {
            StatusMessage = "Root təsdiqi qutusu qeyd olunmalıdır.";
            return;
        }

        // Hərfi Root təsdiqi — ReasonInputWindow pattern-i (MinRejectReasonLength = 10 uyğunlaşdırılıb).
        var reason = ReasonInputWindow.Prompt(
            title: "Root təsdiqi",
            message: $"«{ManifestName} v{ManifestVersion}» plugin-i quraşdırırsınız. Root olaraq " +
                     $"məsuliyyəti qəbul etdiyinizi ən azı {MinRootAckLength} simvolla təsdiqləyin " +
                     "(məsələn: «TƏSDIQ EDIRƏM Root olaraq»).",
            minLength: MinRootAckLength,
            hint: "Təsdiq mətni");
        if (string.IsNullOrEmpty(reason)) return;

        try
        {
            IsBusy = true;
            var manifest = BuildManifest();
            var result = await _useCase.InstallAsync(
                ScopeTenantId, _actor.ActorId, PackagePath!, manifest, SignatureHex.Trim()).ConfigureAwait(true);
            HandleOutcome(result.Outcome);
            if (result.Outcome == PluginOutcome.Ok)
            {
                _log.LogInformation("Plugin quraşdırıldı: {Name} v{Version} (root_ack_length={Len})",
                    manifest.Name, manifest.Version, reason.Length);
                InstallFinished = true;
                CurrentStep = 3;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Plugin quraşdırma uğursuz");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void Reset()
    {
        PackagePath = null;
        PackageSha256 = null;
        ManifestName = string.Empty;
        ManifestVersion = string.Empty;
        ManifestPublisher = string.Empty;
        ManifestCapabilities = string.Empty;
        ManifestDescription = string.Empty;
        ManifestLoadedFromZip = false;
        SignatureHex = string.Empty;
        SignatureFromZip = false;
        PreflightVerified = null;
        PreflightMessage = null;
        RootAcknowledged = false;
        InstallFinished = false;
        CurrentStep = 0;
        StatusMessage = "Sihirbaz sıfırlandı.";
    }

    private PluginManifest BuildManifest() => new(
        Name: ManifestName.Trim(),
        Version: ManifestVersion.Trim(),
        Publisher: ManifestPublisher.Trim(),
        Capabilities: ParseCapabilities(ManifestCapabilities));

    private static string[] ParseCapabilities(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        return raw.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static async Task<string> ComputeSha256Async(string path)
    {
        await using var fs = File.OpenRead(path);
        using var sha = SHA256.Create();
        var bytes = await sha.ComputeHashAsync(fs).ConfigureAwait(false);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private void HandleOutcome(PluginOutcome outcome)
    {
        StatusMessage = outcome switch
        {
            PluginOutcome.Ok => "Plugin quraşdırıldı — indi Plugin İdarəetməsi ekranından təsdiqləyin.",
            PluginOutcome.NotAuthorized => "İcazə yoxdur — Root tələb olunur («Plugin-ləri idarə et», ROOT_ONLY).",
            PluginOutcome.UntrustedClock => "Server saatı etibarsız — quraşdırma dayandırıldı.",
            PluginOutcome.SignatureRejected => "İmza rədd edildi — paket bazaya yazılmadı.",
            PluginOutcome.InvalidInput => "Manifest və ya paket yolu yanlışdır.",
            PluginOutcome.NotFound => "Plugin tapılmadı.",
            _ => outcome.ToString(),
        };
    }
}
