using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Branding;
using KompasOS.Core.Domain.Branding;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Branding;

/// <summary>
/// SPEC TENANT-1 Faza 2 — Şirkət kimliyi ekranı (loqo + vurğu rəngi + şirkət adı).
/// <para>
/// <b>Yalnız YAZMA icazə tələb edir:</b> oxumaq splash/başlıq üçün istifadə olunur;
/// <see cref="KompasOS.Core.Domain.Auth.Permission.CanManageSystemLimits"/> (ROOT_ONLY) yazma qapısıdır.
/// </para>
/// </summary>
public partial class TenantBrandingViewModel : ObservableObject
{
    private static readonly Regex HexRe = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    private readonly TenantBrandingUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<TenantBrandingViewModel> _log;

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

    [ObservableProperty] private string _companyName = string.Empty;
    [ObservableProperty] private string? _accentColor;
    [ObservableProperty] private byte[]? _logoBytes;
    [ObservableProperty] private ImageSource? _logoPreview;
    [ObservableProperty] private Brush _accentPreview = Brushes.Transparent;
    [ObservableProperty] private string _accessibilityWarning = string.Empty;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private DateTimeOffset? _lastUpdated;

    public TenantBrandingViewModel(
        TenantBrandingUseCase useCase,
        ICurrentActorContext actor,
        ILogger<TenantBrandingViewModel> log)
    {
        _useCase = useCase;
        _actor = actor;
        _log = log;
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            var branding = await _useCase.GetAsync(ScopeTenantId);
            CompanyName = branding.CompanyName;
            AccentColor = branding.AccentColor;
            LogoBytes = branding.LogoPng;
            RefreshPreview();
            LastUpdated = branding.UpdatedAtUtc;
            AccessibilityWarning = branding.AccessibilityWarning();
            StatusMessage = LastUpdated is null
                ? "Brendinq hələ təyin edilməyib — defolt göstərilir."
                : $"Son yeniləmə: {LastUpdated:dd.MM.yyyy HH:mm} UTC";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Brendinq yüklənmədi");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    partial void OnAccentColorChanged(string? value) => RefreshPreview();
    partial void OnLogoBytesChanged(byte[]? value) => RefreshPreview();

    private void RefreshPreview()
    {
        AccentPreview = !string.IsNullOrWhiteSpace(AccentColor) && HexRe.IsMatch(AccentColor!)
            ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(AccentColor!))
            : Brushes.Transparent;

        if (LogoBytes is { Length: > 0 })
        {
            try
            {
                using var ms = new MemoryStream(LogoBytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                LogoPreview = bmp;
            }
            catch { LogoPreview = null; }
        }
        else LogoPreview = null;
    }

    [RelayCommand]
    private void PickLogo()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Şirkət loqosu (PNG)",
            Filter = "PNG şəkil (*.png)|*.png",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dlg.FileName);
            if (bytes.Length > TenantBranding.MaxLogoBytes)
            {
                KompasDialog.Show(
                    $"Loqo {TenantBranding.MaxLogoBytes / 1024} KB-dan böyük ola bilməz.",
                    "Loqo çox böyükdür", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            LogoBytes = bytes;
            StatusMessage = $"Loqo seçildi: {Path.GetFileName(dlg.FileName)} ({bytes.Length / 1024} KB). Yaddaşa yazmaq üçün Saxla düyməsinə basın.";
        }
        catch (Exception ex)
        {
            KompasDialog.Show(UserFacingError.Describe(ex), "Loqo oxunmadı", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void ClearLogo()
    {
        LogoBytes = null;
        StatusMessage = "Loqo təmizləndi (yaddaşa yazmaq üçün Saxla düyməsinə basın).";
    }

    [RelayCommand]
    private void ClearAccent()
    {
        AccentColor = null;
        AccessibilityWarning = string.Empty;
        StatusMessage = "Vurğu rəngi təmizləndi (yaddaşa yazmaq üçün Saxla düyməsinə basın).";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!string.IsNullOrWhiteSpace(AccentColor) && !HexRe.IsMatch(AccentColor!))
        {
            KompasDialog.Show("Vurğu rəngi #RRGGBB formatında olmalıdır (məs. #DFFF4F).",
                "Rəng formatı", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            IsBusy = true;
            var result = await _useCase.UpdateAsync(
                tenantId: ScopeTenantId,
                actorId: _actor.ActorId,
                companyName: string.IsNullOrWhiteSpace(CompanyName) ? null : CompanyName,
                logoPng: LogoBytes,
                accentColor: string.IsNullOrWhiteSpace(AccentColor) ? null : AccentColor,
                clearLogo: LogoBytes is null,
                clearAccent: string.IsNullOrWhiteSpace(AccentColor));

            switch (result.Outcome)
            {
                case BrandingOutcome.Ok:
                    AccessibilityWarning = result.AccessibilityWarning;
                    LastUpdated = result.Branding?.UpdatedAtUtc;
                    StatusMessage = result.AccessibilityWarning.Length > 0
                        ? $"Yadda saxlandı. Xəbərdarlıq: {result.AccessibilityWarning}"
                        : "Yadda saxlandı.";
                    break;
                case BrandingOutcome.NotAuthorized:
                    StatusMessage = "Səlahiyyət yoxdur: brendinq yalnız Root icazəsi ilə yenilənir.";
                    break;
                case BrandingOutcome.UntrustedClock:
                    StatusMessage = "Server saatı etibarsızdır — dəyişiklik yazılmadı.";
                    break;
                case BrandingOutcome.InvalidInput:
                    StatusMessage = "Daxil edilən dəyər qəbul edilmədi (ad, loqo formatı və ya rəng).";
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Brendinq yazılmadı");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }
}
