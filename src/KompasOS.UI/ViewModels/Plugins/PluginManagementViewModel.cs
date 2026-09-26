using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Plugins;
using KompasOS.Core.Domain.Plugins;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Plugins;

/// <summary>
/// SPEC bölmə 1 — Plugin idarəetməsi (Root, can_manage_plugins / hardlock=ROOT_ONLY).
/// <para>
/// «Yeni plugin quraşdır» axını hazırda modal deyil — imzalı paketin fiziki yolu daxil edilir;
/// use-case imzasız paketi rədd edir (aggregate invariantı). İmza faylı workflow-u sonrakı iterasiyada
/// müstəqil sihirbaz kimi genişlənir.
/// </para>
/// <para>
/// PENDING_APPROVAL statusundakı plugin-lər əlahiddə vizual badge ilə göstərilir — ayrı «Təsdiqlə»
/// klikini tələb edir (bir kliklə həm quraşdırma, həm işə salma yayınmasın deyə).
/// </para>
/// </summary>
public partial class PluginManagementViewModel : ObservableObject
{
    private readonly PluginManagementUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<PluginManagementViewModel> _log;

    public ObservableCollection<PluginRowViewModel> Plugins { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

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

    public PluginManagementViewModel(
        PluginManagementUseCase useCase,
        ICurrentActorContext actor,
        ILogger<PluginManagementViewModel> log)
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
            StatusMessage = "Plugin siyahısı yüklənir…";
            var result = await _useCase.ListAsync(ScopeTenantId, _actor.ActorId);
            if (result.Outcome != PluginOutcome.Ok)
            {
                HandleOutcome(result.Outcome);
                return;
            }
            Plugins.Clear();
            // PENDING_APPROVAL yuxarıda — Root diqqətini oraya çəkir.
            foreach (var p in result.Plugins.OrderBy(p => p.Status).ThenBy(p => p.Manifest.Name))
                Plugins.Add(new PluginRowViewModel(p));
            var pending = result.Plugins.Count(p => p.Status == PluginStatus.PendingApproval);
            StatusMessage = pending > 0
                ? $"{result.Plugins.Count} plugin, {pending}-i təsdiq gözləyir."
                : $"{result.Plugins.Count} plugin qeydiyyatda.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Plugin siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task ApproveAsync(PluginRowViewModel row)
    {
        if (row is null) return;
        var confirm = KompasDialog.Show(
            $"«{row.Plugin.Manifest.Name} v{row.Plugin.Manifest.Version}» ({row.Plugin.Manifest.Publisher}) plugin-i icra üçün təsdiqlənsin?\n" +
            "Aktivləşdikdən sonra sandbox içərisində icra oluna biləcək.",
            "Plugin təsdiqi",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var result = await _useCase.ApproveAsync(ScopeTenantId, _actor.ActorId, row.Plugin.Id);
            HandleOutcome(result.Outcome, "Plugin təsdiqləndi.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Plugin təsdiqi uğursuz");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task DisableAsync(PluginRowViewModel row)
    {
        if (row is null) return;
        var confirm = KompasDialog.Show(
            $"«{row.Plugin.Manifest.Name}» plugin-i deaktiv edilsin? Kod diskdə qalır, amma icra olunmayacaq.",
            "Plugin-i söndür",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var result = await _useCase.DisableAsync(ScopeTenantId, _actor.ActorId, row.Plugin.Id);
            HandleOutcome(result.Outcome, "Plugin deaktiv edildi.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Plugin deaktivasiyası uğursuz");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RemoveAsync(PluginRowViewModel row)
    {
        if (row is null) return;
        var confirm = KompasDialog.Show(
            $"«{row.Plugin.Manifest.Name}» reyestrdən tamamilə silinsin?\n" +
            "Bu, geri qaytarılmır — yenidən quraşdırma tələb edir.",
            "Plugin-i sil",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            IsBusy = true;
            var result = await _useCase.RemoveAsync(ScopeTenantId, _actor.ActorId, row.Plugin.Id);
            HandleOutcome(result.Outcome, "Plugin silindi.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Plugin silinməsi uğursuz");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

        // STATUS SƏTRİ MƏCBURİ YENİLƏNİR. Əvvəl uğursuz nəticədə metod dərhal `return`
        // edirdi və status «…yüklənir…» sözündə İLİŞİB QALIRDI: ekran artıq yekun
        // vəziyyəti göstərirdi, alt zolaq isə hələ də yüklənmə iddia edirdi.
    private void HandleOutcome(PluginOutcome outcome, string? successMessage = null)
    {
        if (outcome != PluginOutcome.Ok)
            StatusMessage = "Plugin siyahısı yüklənmədi.";

        switch (outcome)
        {
            case PluginOutcome.Ok:
                if (!string.IsNullOrEmpty(successMessage)) StatusMessage = successMessage;
                break;
            case PluginOutcome.NotAuthorized:
                KompasDialog.Show("Yalnız Root plugin idarə edə bilər («Plugin-ləri idarə et», ROOT_ONLY).",
                    "İcazə yoxdur", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case PluginOutcome.UntrustedClock:
                KompasDialog.Show("Server saatı etibarlı deyil — əməliyyat dayandırıldı.",
                    "Saat problemi", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case PluginOutcome.SignatureRejected:
                KompasDialog.Show("Paketin imzası rədd edildi — quraşdırma baş tutmadı.",
                    "İmza etibarsız", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case PluginOutcome.InvalidInput:
                KompasDialog.Show("Plugin manifesti və ya yolu yanlışdır.",
                    "Yanlış giriş", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case PluginOutcome.NotFound:
                KompasDialog.Show("Plugin tapılmadı.", "Tapılmadı", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
        }
    }
}

public sealed class PluginRowViewModel
{
    public PluginRowViewModel(Plugin plugin) => Plugin = plugin;

    public Plugin Plugin { get; }
    public string DisplayName => $"{Plugin.Manifest.Name} v{Plugin.Manifest.Version}";
    public string Publisher => Plugin.Manifest.Publisher;
    public string Capabilities => Plugin.Manifest.Capabilities.Count > 0
        ? string.Join(", ", Plugin.Manifest.Capabilities)
        : "-";
    public string StatusAz => Plugin.Status switch
    {
        PluginStatus.PendingApproval => "Təsdiq gözləyir",
        PluginStatus.Approved => "Aktiv",
        PluginStatus.Disabled => "Deaktiv",
        _ => Plugin.Status.ToString(),
    };
    public string StatusToken => Plugin.Status switch
    {
        PluginStatus.Approved => "State.Success",
        PluginStatus.Disabled => "State.Danger",
        _ => "State.Warning",
    };
    public bool IsPending => Plugin.Status == PluginStatus.PendingApproval;
    public bool IsApproved => Plugin.Status == PluginStatus.Approved;
    /// <summary>
    /// Aggregate `Register` YALNIZ imza doğrulanmış paket üçün sətir yaradır (bax `Plugin.Register`).
    /// Sətir mövcuddursa deməli imza artıq yoxlanılıb — badge həmişə görünür.
    /// </summary>
    public bool SignatureVerified => true;
    public string DigestShort => Plugin.Digest.Length > 12 ? Plugin.Digest[..12] + "…" : Plugin.Digest;
    public string InstalledAtDisplay => Plugin.InstalledAtUtc.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
}
