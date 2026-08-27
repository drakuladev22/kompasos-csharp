using System;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Attendance;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// SPEC Faza 3 — İşçi Ana Ekranı ViewModel-i. 5-vəziyyət dövrəsini vizual olaraq göstərir.
/// </summary>
public partial class KioskViewModel : ObservableObject
{
    [ObservableProperty] private WorkerState _state = WorkerState.Available;
    [ObservableProperty] private string _employeeName = "İşçi hələ giriş etməyib";
    [ObservableProperty] private string? _statusMessage;

    public string StateLabelAz => State switch
    {
        WorkerState.Available => "Mövcud — İşə başlaya bilərsiniz",
        WorkerState.CheckingIn => "Yoxlanılır — Kamera Operatoru gözlənilir",
        WorkerState.OnDuty => "🟢 Mağazada — Şift aktivdir",
        WorkerState.OnLeave => "🟡 İcazədə",
        WorkerState.Unavailable => "🔴 Əlçatan deyil",
        _ => "?"
    };

    public Brush StateBrush => State switch
    {
        WorkerState.Available => new SolidColorBrush(Color.FromRgb(0x3F, 0xBF, 0x6E)),  // success
        WorkerState.CheckingIn => new SolidColorBrush(Color.FromRgb(0xF0, 0xB4, 0x29)), // warning
        WorkerState.OnDuty => new SolidColorBrush(Color.FromRgb(0x2D, 0xD4, 0xBF)),     // mint
        WorkerState.OnLeave => new SolidColorBrush(Color.FromRgb(0x6B, 0xA6, 0xE8)),    // info
        WorkerState.Unavailable => new SolidColorBrush(Color.FromRgb(0xEF, 0x5A, 0x5A)), // danger
        _ => Brushes.Gray
    };

    partial void OnStateChanged(WorkerState value)
    {
        OnPropertyChanged(nameof(StateLabelAz));
        OnPropertyChanged(nameof(StateBrush));
    }

    [RelayCommand]
    private void StartCheckIn()
    {
        if (WorkerStateMachine.TryTransition(State, WorkerEvent.CheckInStarted, out var next))
        {
            State = next;
            StatusMessage = "STEP A: server vaxtı yoxlanılır… (bu skeleton məlumatı göstərir)";
        }
        else StatusMessage = "Cari vəziyyətdən Check-in mümkün deyil.";
    }

    [RelayCommand]
    private void SimulateVerified()
    {
        if (WorkerStateMachine.TryTransition(State, WorkerEvent.CheckInVerified, out var next))
        {
            State = next;
            StatusMessage = "STEP C uğurlu — Şift aktivdir.";
        }
    }

    [RelayCommand]
    private void EndShift()
    {
        // Kritik əməliyyat: şift bağlamaq geri qaytarıla bilməz — istifadəçidən təsdiq alınır.
        var confirm = MessageBox.Show(
            "Şifti sonlandırmaq istədiyinizə əminsiniz? Bu əməliyyat geri qaytarıla bilməz.",
            "Şifti sonlandır",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        if (WorkerStateMachine.TryTransition(State, WorkerEvent.ShiftEnded, out var next))
        {
            State = next;
            StatusMessage = "Şift bağlandı.";
        }
        else
        {
            StatusMessage = "Cari vəziyyətdən şift bağlanıla bilməz.";
        }
    }
}
