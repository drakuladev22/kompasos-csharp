using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Webhooks;
using KompasOS.Core.Domain.Webhooks;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Webhooks;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Webhooks;

/// <summary>
/// SPEC v2 Faza 12.2 — Webhook uc-nöqtə reyestri (Root, can_manage_webhooks / hardlock=ROOT_ONLY).
/// <para>
/// URL yoxlaması (HTTPS + SSRF blok) və hadisə adı normallaşması <see cref="Webhook"/>
/// aqreqatındadır — burada UI yalnız dəyəri toplayır və istisna mesajını istifadəçiyə göstərir.
/// </para>
/// <para>
/// <b>İmza açarı ekranda plain-text görünmür:</b> yaradılış zamanı bir dəfə register modalında
/// istifadəçidən alınır və dərhal use-case-ə ötürülür; sonra yalnız <see cref="SecretHandle"/>
/// maskası daşınır. «Yeni açar generasiya» aynı modal-ı yenidən açır.
/// </para>
/// </summary>
public partial class WebhookRegistryViewModel : ObservableObject
{
    private readonly WebhookRegistryUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<WebhookRegistryViewModel> _log;

    public ObservableCollection<WebhookRowViewModel> Webhooks { get; } = new();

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

    public WebhookRegistryViewModel(
        WebhookRegistryUseCase useCase,
        ICurrentActorContext actor,
        ILogger<WebhookRegistryViewModel> log)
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
            StatusMessage = "Webhook siyahısı yüklənir…";
            var result = await _useCase.ListAsync(ScopeTenantId, _actor.ActorId);
            if (result.Outcome != WebhookOutcome.Ok)
            {
                HandleOutcome(result.Outcome);
                return;
            }
            Webhooks.Clear();
            foreach (var w in result.Webhooks.OrderBy(w => w.EventType, StringComparer.Ordinal))
                Webhooks.Add(new WebhookRowViewModel(w));
            StatusMessage = result.Webhooks.Count > 0
                ? $"{result.Webhooks.Count} webhook qeydiyyatda."
                : "Hələ heç bir webhook qeydiyyatı yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Webhook siyahısı yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task RegisterAsync()
    {
        var draft = WebhookRegisterWindow.Prompt(regenerating: false, existingEvent: null, existingUrl: null);
        if (draft is null) return;

        try
        {
            IsBusy = true;
            var result = await _useCase.RegisterAsync(
                ScopeTenantId, _actor.ActorId, draft.EventType, draft.TargetUrl, draft.Secret);
            HandleOutcome(result.Outcome, "Webhook qeydə alındı. İmza açarını təhlükəsiz yerdə saxlayın — bir daha göstərilməyəcək.");
            await LoadAsync();
        }
        catch (InvalidOperationException domainEx)
        {
            KompasDialog.Show(domainEx.Message, "Yanlış giriş", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Webhook qeydə alınmadı");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RegenerateSecretAsync(WebhookRowViewModel row)
    {
        if (row is null) return;
        var draft = WebhookRegisterWindow.Prompt(
            regenerating: true, existingEvent: row.Webhook.EventType, existingUrl: row.Webhook.TargetUrl);
        if (draft is null) return;

        try
        {
            IsBusy = true;
            // «Yeni açar» = yeni webhook qeydiyyatı ilə eyni yoldur (aggregate-ə yeni sətir gəlir).
            // Köhnə sətri müstəqil olaraq deaktiv etmək istifadəçidən asılıdır — audit tarixi qorunur.
            var result = await _useCase.RegisterAsync(
                ScopeTenantId, _actor.ActorId, draft.EventType, draft.TargetUrl, draft.Secret);
            HandleOutcome(result.Outcome, "Yeni açarla yeni sətir yaradıldı. Köhnə sətri ayrıca deaktiv etməyi unutmayın.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Webhook açar yeniləməsi uğursuz");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ToggleActiveAsync(WebhookRowViewModel row)
    {
        if (row is null) return;
        try
        {
            IsBusy = true;
            var target = !row.Webhook.IsActive;
            var result = await _useCase.SetActiveAsync(ScopeTenantId, _actor.ActorId, row.Webhook.Id, target);
            HandleOutcome(result.Outcome, target ? "Webhook aktivləşdirildi." : "Webhook deaktiv edildi.");
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Webhook toggle uğursuz");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsBusy = false; }
    }

        // STATUS SƏTRİ MƏCBURİ YENİLƏNİR. Əvvəl uğursuz nəticədə metod dərhal `return`
        // edirdi və status «…yüklənir…» sözündə İLİŞİB QALIRDI: ekran artıq yekun
        // vəziyyəti göstərirdi, alt zolaq isə hələ də yüklənmə iddia edirdi.
    private void HandleOutcome(WebhookOutcome outcome, string? successMessage = null)
    {
        if (outcome != WebhookOutcome.Ok)
            StatusMessage = "Webhook siyahısı yüklənmədi.";

        switch (outcome)
        {
            case WebhookOutcome.Ok:
                if (!string.IsNullOrEmpty(successMessage)) StatusMessage = successMessage;
                break;
            case WebhookOutcome.NotAuthorized:
                KompasDialog.Show("Bu ekran yalnız Root üçündür («Webhook uc nöqtələrini idarə et», ROOT_ONLY).",
                    "İcazə yoxdur", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case WebhookOutcome.UntrustedClock:
                KompasDialog.Show("Server saatı etibarlı deyil — əməliyyat dayandırıldı.",
                    "Saat problemi", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case WebhookOutcome.InvalidInput:
                KompasDialog.Show("Daxil edilmiş dəyərlər aqreqat qaydalarına uyğun deyil (URL/imza/hadisə adı).",
                    "Yanlış giriş", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case WebhookOutcome.NotFound:
                KompasDialog.Show("Webhook tapılmadı.", "Tapılmadı", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
        }
    }
}

public sealed class WebhookRowViewModel
{
    public WebhookRowViewModel(Webhook webhook) => Webhook = webhook;

    public Webhook Webhook { get; }
    public string EventType => Webhook.EventType;
    public string TargetUrl => Webhook.TargetUrl;
    public string SecretMask => Webhook.Secret.Mask;
    public string StatusAz => Webhook.IsActive ? "Aktiv" : "Deaktiv";
    public string StatusToken => Webhook.IsActive ? "State.Success" : "State.Danger";
    public string ToggleLabel => Webhook.IsActive ? "Deaktiv et" : "Aktiv et";
    public string CreatedAtDisplay => Webhook.CreatedAtUtc.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
}

public sealed record WebhookDraft(string EventType, string TargetUrl, string Secret);
