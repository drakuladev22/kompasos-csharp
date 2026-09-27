using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.UI.ViewModels.Kiosk;

/// <summary>
/// Python `PinPadScreen` VM ekvivalenti. Növbə ilə işçilər PIN daxil edir. PIN 4 rəqəm
/// tamamlandıqda <see cref="PinCompleted"/> event fire olur — «Şəxsi kabinet»in fasilə kilidi
/// (BreakLockViewModel) yoxlayır: uğurda kilid açılır, uğursuzluqda pad yeni cəhd üçün təmizlənir.
/// </summary>
public partial class KioskPinPadViewModel : ObservableObject
{
    [ObservableProperty] private string _storeName = "Mağaza";
    [ObservableProperty] private string _terminalName = "Kiosk Terminal";
    [ObservableProperty] private string? _statusMessage;

    /// <summary>
    /// PIN uzunluğu siyasəti — Root parametrlərindən gəlir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> burada <c>private const int MaxPinLen = 4;</c> var idi. HR ekranı
    /// isə <c>PinPolicy</c>-yə görə 4–8 rəqəmli PIN yaratmağa İCAZƏ VERİRDİ. Nəticədə 6
    /// rəqəmli PIN alan işçi kioskda giriş edə BİLMİRDİ: pad 4-cü rəqəmdən sonra avtomatik
    /// göndərirdi və PIN həmişə səhv çıxırdı. Yəni bu, konfiqurasiya boşluğundan əlavə,
    /// işçini işə buraxmayan canlı nasazlıq idi.
    /// </para>
    /// <para>
    /// Defolt <see cref="PinPolicy.Default"/>-dur: siyasət yüklənməmiş pad (məs. bootstrap
    /// anı) əvvəlki davranışdan pis olmamalıdır.
    /// </para>
    /// </summary>
    public PinPolicy Policy
    {
        get => _policy;
        set
        {
            _policy = value ?? PinPolicy.Default;
            OnPropertyChanged(nameof(PinDotsDisplay));
            OnPropertyChanged(nameof(CanSubmit));
        }
    }

    private PinPolicy _policy = PinPolicy.Default;

    [ObservableProperty] private string _pin = string.Empty;

    /// <summary>
    /// Nöqtə göstəricisi. Maksimum uzunluq dəyişkən olduğu üçün boş dairələr də dəyişkəndir.
    /// </summary>
    public string PinDotsDisplay =>
        new string('●', Pin.Length) + new string('○', Math.Max(0, _policy.MaxPinLength - Pin.Length));

    /// <summary>Minimum uzunluğa çatıbmı — «Təsdiq» düyməsi bununla aktivləşir.</summary>
    public bool CanSubmit => Pin.Length >= _policy.MinPinLength;

    partial void OnPinChanged(string value)
    {
        OnPropertyChanged(nameof(PinDotsDisplay));
        OnPropertyChanged(nameof(CanSubmit));
        SubmitCommand.NotifyCanExecuteChanged();
    }

    /// <summary>PIN tamamlandıqda fire olur. Payload — PIN mətni.</summary>
    public event EventHandler<string>? PinCompleted;

    [RelayCommand]
    private void AppendDigit(string digit)
    {
        if (Pin.Length >= _policy.MaxPinLength) return;
        Pin += digit;
        StatusMessage = null;

        // MAKSİMUM uzunluğa çatanda avtomatik göndərilir — daha rəqəm yazmaq mümkün deyil,
        // ona görə əlavə klik istəmək mənasız gözləmədir. Aralıq uzunluqlarda isə işçi
        // «Təsdiq» düyməsinə basır: pad onun PIN-inin neçə rəqəm olduğunu BİLMİR.
        if (Pin.Length == _policy.MaxPinLength) Submit();
    }

    /// <summary>
    /// PIN-i göndərir. <see cref="CanSubmit"/> yalnız minimum uzunluğa çatanda doğrudur —
    /// qısa PIN-i göndərmək onsuz da uğursuz cəhd sayğacını artırardı.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private void Submit()
    {
        if (!CanSubmit) return;
        var pinCopy = Pin;
        Pin = string.Empty;
        PinCompleted?.Invoke(this, pinCopy);
    }

    [RelayCommand]
    private void Backspace()
    {
        if (Pin.Length == 0) return;
        Pin = Pin[..^1];
        StatusMessage = null;
    }

    [RelayCommand]
    private void Clear()
    {
        Pin = string.Empty;
        StatusMessage = null;
    }

    public void ShowInvalidPin() => StatusMessage = "PIN səhvdir. Yenidən cəhd et.";
    public void ShowLocked(int minutes) => StatusMessage = $"Hesab {minutes} dəqiqə kilidli.";
    public void ShowError(string message) => StatusMessage = message;
}
