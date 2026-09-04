using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace KompasOS.UI.ViewModels.Kiosk;

/// <summary>
/// Python `PinPadScreen` VM ekvivalenti. Növbə ilə işçilər PIN daxil edir. PIN 4 rəqəm
/// tamamlandıqda <see cref="PinCompleted"/> event fire olur — KioskShellViewModel
/// yoxlayır və Home ekrana keçir (uğur) və ya yeni cəhd üçün pad-i təmizləyir.
/// </summary>
public partial class KioskPinPadViewModel : ObservableObject
{
    [ObservableProperty] private string _storeName = "Mağaza";
    [ObservableProperty] private string _terminalName = "Kiosk Terminal";
    [ObservableProperty] private string? _statusMessage;

    private const int MaxPinLen = 4;
    [ObservableProperty] private string _pin = string.Empty;

    public string PinDotsDisplay => new string('●', Pin.Length) + new string('○', MaxPinLen - Pin.Length);

    partial void OnPinChanged(string value) => OnPropertyChanged(nameof(PinDotsDisplay));

    /// <summary>PIN 4 rəqəm tamamlandıqda fire olur. Payload — PIN mətni.</summary>
    public event EventHandler<string>? PinCompleted;

    [RelayCommand]
    private void AppendDigit(string digit)
    {
        if (Pin.Length >= MaxPinLen) return;
        Pin += digit;
        StatusMessage = null;
        if (Pin.Length == MaxPinLen)
        {
            var pinCopy = Pin;
            Pin = string.Empty;
            PinCompleted?.Invoke(this, pinCopy);
        }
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
