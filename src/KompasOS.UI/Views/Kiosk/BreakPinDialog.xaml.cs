using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.UI.Views.Kiosk;

/// <summary>
/// Fasilə (BreakStart) və qayıdış (BreakEnd) üçün modal PIN dialoq.
///
/// <see cref="Mode"/>:
///   - BreakStart — istifadəçi fasiləyə çıxır; PIN düz olsa attendance_events-ə BREAK_START
///     yazılır, dialoq bağlanır və lock overlay açıq qalır
///   - BreakEnd — istifadəçi qayıdır; PIN düz olsa BREAK_END yazılır və home ekran bərpa olur
///
/// Owner window Ctrl+Shift+Q qısayolu ilə mağaza menecerinin override-i alır (kod BreakPinDialog
/// tərəfindən blocked deyil — Owner-in InputBindings qatı işləyir).
/// </summary>
public partial class BreakPinDialog : Window
{
    /// <summary>Yoxlayıcı — daxil edilmiş PIN düzgündürsə <c>true</c> qaytarır.</summary>
    public Func<string, bool>? VerifyPin { get; set; }

    /// <summary>Uğurlu təsdiqdən sonra əldə edilmiş PIN — bəzi hallarda audit-ə lazımdır.</summary>
    public string? ConfirmedPin { get; private set; }

    public BreakPinDialogMode Mode { get; }

    /// <summary>
    /// PIN uzunluğu siyasəti — <c>PIN_MIN_LENGTH</c> / <c>PIN_MAX_LENGTH</c> Root
    /// parametrlərindən gəlir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> burada da <c>const int MaxPinLen = 4</c> var idi (kiosk pad-i
    /// ilə eyni qüsur). Fasilə təsdiqi 4 rəqəmdən sonra avtomatik göndərirdi, yəni 6
    /// rəqəmli PIN daşıyan işçi fasiləyə çıxa/qayıda BİLMİRDİ.
    /// </para>
    /// <para>
    /// Dialoq statik <c>Prompt</c> ilə açıldığı üçün siyasət property olaraq verilir;
    /// verilməzsə <see cref="PinPolicy.Default"/> işləyir.
    /// </para>
    /// </summary>
    public PinPolicy Policy
    {
        get => _policy;
        set { _policy = value ?? PinPolicy.Default; RefreshDots(); }
    }

    private PinPolicy _policy = PinPolicy.Default;
    private string _pin = string.Empty;
    private int _attempts;
    /// <summary>
    /// Cəhd sayı — <c>PIN_MAX_FAILED_ATTEMPTS</c> Root parametrindən (#80).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> burada <c>const int MaxAttempts = 3</c> vardı və Root-un
    /// «PIN kilidlənmə cəhd sayı» parametri (defolt 5) ilə ZİDD idi: fasilə dialoqu
    /// 3-cü cəhddə bağlanır, hesab isə hələ kilidlənmirdi — işçi «niyə fasiləyə çıxa
    /// bilmirəm?» sualı ilə qalırdı, sistem isə heç bir kilid göstərmirdi.
    /// </para>
    /// </summary>
    private int MaxAttempts => Policy.MaxFailedAttempts;

    public BreakPinDialog(BreakPinDialogMode mode, string title, string subtitle, bool allowCancel)
    {
        InitializeComponent();
        Mode = mode;
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        CancelButton.Visibility = allowCancel ? Visibility.Visible : Visibility.Collapsed;
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
    }

    private System.Windows.Threading.DispatcherTimer? _countdownTimer;

    /// <summary>
    /// Qayıdış kilidində fasilənin geri sayımını göstərir (sahibin tələbi, 2026-09-26).
    ///
    /// <para>
    /// <b>Hesab «Şəxsi kabinet» fasilə ekranı ilə EYNİ funksiyadır</b>
    /// (<see cref="KompasOS.UI.ViewModels.MyDay.BreakLockViewModel.Describe"/>): kiosk və
    /// kabinet eyni fasiləni fərqli rəqəmlə göstərməməlidir. Başlanğıc və güzəşt SERVERİN
    /// yazdığı icazə sətrindəndir — cərimə də məhz onlardan hesablanır.
    /// </para>
    /// </summary>
    /// <param name="now">Server vaxtına yaxınlaşdırılmış «indi» — yalnız görüntü üçün.</param>
    public void ShowCountdown(DateTimeOffset startedAt, int allowanceMinutes, Func<DateTimeOffset> now)
    {
        ArgumentNullException.ThrowIfNull(now);
        var start = startedAt.ToUniversalTime();
        var allowance = Math.Max(0, allowanceMinutes);

        void Refresh()
        {
            var (text, overdue) = KompasOS.UI.ViewModels.MyDay.BreakLockViewModel.Describe(start, allowance, now());
            CountdownText.Text = text;
            CountdownText.SetResourceReference(
                System.Windows.Controls.TextBlock.ForegroundProperty, overdue ? "State.Danger" : "Text.Primary");
            CountdownCaption.Text = overdue
                ? "gecikmə — cərimə hesablanır"
                : $"qalıb · qayıdış {start.AddMinutes(allowance).ToLocalTime():HH:mm}";
        }

        Refresh();
        CountdownPanel.Visibility = Visibility.Visible;

        _countdownTimer?.Stop();
        _countdownTimer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _countdownTimer.Tick += (_, _) => Refresh();
        _countdownTimer.Start();
        Closed += (_, _) => _countdownTimer?.Stop();
    }

    private void Digit_Click(object sender, RoutedEventArgs e)
    {
        if (_pin.Length >= _policy.MaxPinLength) return;
        _pin += (string)((Button)sender).Tag;
        RefreshDots();
        if (_pin.Length == _policy.MaxPinLength) TrySubmit();
    }

    private void Backspace_Click(object sender, RoutedEventArgs e)
    {
        if (_pin.Length == 0) return;
        _pin = _pin[..^1];
        RefreshDots();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _pin = string.Empty;
        RefreshDots();
        ErrorText.Text = string.Empty;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void TrySubmit()
    {
        var verify = VerifyPin;
        if (verify is null) { ErrorText.Text = "PIN yoxlayıcı təyin olunmayıb."; return; }

        if (verify(_pin))
        {
            ConfirmedPin = _pin;
            DialogResult = true;
            Close();
            return;
        }

        _attempts++;
        ErrorText.Text = _attempts >= MaxAttempts
            ? "PIN səhvdir — mağaza menecerinə müraciət et."
            : $"PIN səhvdir. Yenidən cəhd et. ({MaxAttempts - _attempts} qalıb)";
        _pin = string.Empty;
        RefreshDots();
    }

    private void RefreshDots()
    {
        PinDots.Text = new string('●', _pin.Length)
                     + new string('○', System.Math.Max(0, _policy.MaxPinLength - _pin.Length));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // Klaviatura ilə daxiletmə (fiziki keyboard və numpad)
        if (e.Key is >= Key.D0 and <= Key.D9)
        {
            AppendDigit((e.Key - Key.D0).ToString());
            e.Handled = true;
        }
        else if (e.Key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            AppendDigit((e.Key - Key.NumPad0).ToString());
            e.Handled = true;
        }
        else if (e.Key is Key.Back)
        {
            Backspace_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key is Key.Escape && CancelButton.Visibility == Visibility.Visible)
        {
            Cancel_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else
        {
            base.OnPreviewKeyDown(e);
        }
    }

    private void AppendDigit(string digit)
    {
        if (_pin.Length >= _policy.MaxPinLength) return;
        _pin += digit;
        RefreshDots();
        if (_pin.Length == _policy.MaxPinLength) TrySubmit();
    }
}

public enum BreakPinDialogMode
{
    BreakStart,
    BreakEnd,
    Logout,
}
