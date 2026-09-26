using System;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Notifications;
using KompasOS.Core.Domain.Notifications;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Telegram;

/// <summary>
/// SPEC CHAT-1 Faza 3 — Telegram bot konfiqurasiyası (Root-only, can_manage_telegram_config).
/// <para>
/// <b>Plain-text token property olaraq saxlanmır:</b> istifadəçi PasswordBox-a yazır,
/// «Yadda saxla» anında <c>SecurePassword</c>-dan çıxarılıb use-case-ə ötürülür və unutlur.
/// </para>
/// <para>
/// Görünən <see cref="MaskedToken"/> yalnız `••••••••XXXX` — domendə mövcud olan
/// <see cref="SecretHandle"/>-in maskası.
/// </para>
/// </summary>
public partial class TelegramConfigViewModel : ObservableObject
{
    private readonly TelegramConfigUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<TelegramConfigViewModel> _log;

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

    /// <summary>Yalnız oxu — cari mövcud maskalı token. Boş isə «Qurulmayıb».</summary>
    [ObservableProperty] private string _maskedToken = string.Empty;
    [ObservableProperty] private string _chatId = string.Empty;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isConfigured;
    [ObservableProperty] private DateTimeOffset? _lastUpdatedAtUtc;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>UI-də PasswordBox-a bağlı SecureString. Boş qalarsa mövcud token dəyişməz.</summary>
    public SecureString? NewToken { get; set; }

    public TelegramConfigViewModel(
        TelegramConfigUseCase useCase,
        ICurrentActorContext actor,
        ILogger<TelegramConfigViewModel> log)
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
            StatusMessage = "Telegram konfiqurasiyası yüklənir…";
            var result = await _useCase.GetAsync(ScopeTenantId, _actor.ActorId);
            if (result.Outcome != TelegramConfigOutcome.Ok)
            {
                HandleOutcome(result.Outcome);
                return;
            }
            var cfg = result.Config!;
            IsConfigured = cfg.IsConfigured;
            MaskedToken = cfg.Token.IsConfigured ? cfg.Token.Mask : "Qurulmayıb";
            ChatId = cfg.ChatId;
            IsActive = cfg.IsActive;
            LastUpdatedAtUtc = cfg.UpdatedAtUtc;
            StatusMessage = cfg.IsConfigured
                ? (cfg.IsActive ? "Aktivdir — bildirişlər göndərilir." : "Konfiqurasiya var, amma DEAKTİVDİR.")
                : "Konfiqurasiya hələ qurulmayıb.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Telegram konfiqurasiyası yüklənmədi");
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task SaveAsync()
    {
        var tokenPlain = ConsumeSecureString(NewToken);
        try
        {
            IsBusy = true;

            if (!IsConfigured && string.IsNullOrEmpty(tokenPlain))
            {
                KompasDialog.Show(
                    "İlk konfiqurasiya üçün bot token daxil edilməlidir.",
                    "Token tələb olunur", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Token boşdursa, mövcud konfiqurasiya varsa yalnız IsActive-i dəyiş — SetActive
            // token-ə toxunmur. Beləliklə «bot müvəqqəti söndür/yandır» tək düymə ilə olur.
            if (string.IsNullOrEmpty(tokenPlain) && IsConfigured)
            {
                var toggle = await _useCase.SetActiveAsync(ScopeTenantId, _actor.ActorId, IsActive);
                HandleOutcome(toggle.Outcome);
                if (toggle.Outcome == TelegramConfigOutcome.Ok)
                    StatusMessage = IsActive ? "Bot aktivləşdirildi." : "Bot deaktiv edildi.";
                await LoadAsync();
                return;
            }

            var result = await _useCase.ReplaceAsync(ScopeTenantId, _actor.ActorId, tokenPlain!, ChatId, IsActive);
            HandleOutcome(result.Outcome);
            if (result.Outcome == TelegramConfigOutcome.Ok)
                StatusMessage = "Konfiqurasiya yeniləndi. Köhnə sətir arxivə düşdü.";
            await LoadAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Telegram konfiqurasiyası yadda saxlanmadı");
            KompasDialog.Show(UserFacingError.Describe(ex), "Xəta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            // Xatirədə plain-text-i qaldırma — SecureString-i sıfırla.
            NewToken?.Dispose();
            NewToken = null;
            IsBusy = false;
        }
    }

    private void HandleOutcome(TelegramConfigOutcome outcome)
    {
        switch (outcome)
        {
            case TelegramConfigOutcome.Ok: return;
            case TelegramConfigOutcome.NotAuthorized:
                KompasDialog.Show(
                    "Bu ekran yalnız Root üçündür («Telegram ayarlarını idarə et»).",
                    "İcazə yoxdur", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case TelegramConfigOutcome.UntrustedClock:
                KompasDialog.Show(
                    "Server saatı etibarlı deyil — əməliyyat dayandırıldı.",
                    "Saat problemi", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case TelegramConfigOutcome.InvalidInput:
                KompasDialog.Show(
                    $"Bot token minimum {TelegramConfig.MinTokenLength} simvol olmalıdır, chat ID boş ola bilməz.",
                    "Yanlış giriş", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            case TelegramConfigOutcome.NotConfigured:
                KompasDialog.Show(
                    "Konfiqurasiya yoxdur — əvvəlcə token/chat ID daxil edin.",
                    "Qurulmayıb", MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
        }
    }

    private static string? ConsumeSecureString(SecureString? secure)
    {
        if (secure is null || secure.Length == 0) return null;
        IntPtr bstr = IntPtr.Zero;
        try
        {
            bstr = Marshal.SecureStringToBSTR(secure);
            return Marshal.PtrToStringBSTR(bstr);
        }
        finally
        {
            if (bstr != IntPtr.Zero) Marshal.ZeroFreeBSTR(bstr);
        }
    }
}
