using System;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using KompasOS.Core.Domain.Auth;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Kiosk;

namespace KompasOS.UI.ViewModels.MyDay;

/// <summary>
/// «Şəxsi kabinet» FASİLƏ EKRANI — işçi fasilədə olduğu müddətdə proqramı örtən kilid.
///
/// <para>
/// <b>Niyə yarandı (sahibin tələbi, 2026-09-26):</b> əvvəl «Fasiləyə çıx» yalnız sətir
/// yazıb eyni ekrana qayıdırdı — işçi fasilədə olduğunu, nə qədər vaxtı qaldığını görmürdü,
/// kompüter isə açıq qalırdı. Kiosk terminalında olduğu kimi fasilə boyu ekran kilidlənir,
/// qalan vaxt geri sayılır və qayıdış YALNIZ PIN + üz təsdiqi ilə mümkündür.
/// </para>
///
/// <para>
/// <b>Kilid NƏYİ bağlayır:</b> KompasOS pəncərəsini. Əməliyyat sistemi əlçatan qalır
/// (<c>Topmost</c> yoxdur — <c>KioskDoesNotHijackTheDesktopTests</c> qapısı): tətbiq bayrağı
/// Ctrl+Alt+Del-i bloklaya bilmir, yalnız maşını donmuş göstərir.
/// </para>
///
/// <para>
/// <b>Qayıdış məntiqi burada YAZILMIR</b> — <see cref="MyDayViewModel"/>-dən ötürülən
/// çağırışdır. Bu sinif yalnız ekranın vəziyyətidir (geri sayım, PIN pad, səhv mətni); PIN
/// yoxlaması, üz qapısı və qayıdış qeydi fasiləni AÇAN tərəfdə qalır ki, iki axın eyni
/// qaydaları iki yerdə yaşatmasın.
/// </para>
/// </summary>
public partial class BreakLockViewModel : ObservableObject
{
    private readonly Func<string, Task<BreakReturnAttempt>> _tryReturn;
    private readonly DateTimeOffset _startedAt;
    private readonly int _allowanceMinutes;

    /// <param name="startedAt">
    /// İcazənin SERVER vaxtı ilə açılış anı (<c>LeaveRequest.RequestedTime</c>). Geri sayım
    /// bundan hesablanır — cərimə də məhz bu andan hesablandığı üçün ekran başqa rəqəm
    /// göstərməməlidir.
    /// </param>
    /// <param name="allowanceMinutes">
    /// SERVER-in həll etdiyi güzəşt (<c>LeaveRequest.AllowanceMinutes</c>), seçim
    /// siyahısındakı rəqəm yox — Root «güzəşt yoxdur» seçibsə 0-dır və ekran bunu
    /// dərhal gecikmə kimi göstərməlidir.
    /// </param>
    /// <param name="tryReturn">
    /// PIN-i alıb qayıdışı icra edən çağırış. Nəticə ekranın bağlanıb-bağlanmayacağını deyir.
    /// </param>
    public BreakLockViewModel(
        string employeeName,
        string breakLabel,
        DateTimeOffset startedAt,
        int allowanceMinutes,
        PinPolicy pinPolicy,
        Func<string, Task<BreakReturnAttempt>> tryReturn,
        string? notice = null)
    {
        _tryReturn = tryReturn ?? throw new ArgumentNullException(nameof(tryReturn));
        _startedAt = startedAt.ToUniversalTime();
        _allowanceMinutes = Math.Max(0, allowanceMinutes);

        EmployeeName = string.IsNullOrWhiteSpace(employeeName) ? "—" : employeeName;
        BreakLabel = string.IsNullOrWhiteSpace(breakLabel) ? "Fasilə" : breakLabel;
        Notice = string.IsNullOrWhiteSpace(notice) ? null : notice.Trim();
        StartedAtText = FormatClock(_startedAt);
        DueAtText = FormatClock(_startedAt.AddMinutes(_allowanceMinutes));
        AllowanceText = _allowanceMinutes > 0 ? $"{_allowanceMinutes} dəq" : "güzəşt yoxdur";

        Pad = new KioskPinPadViewModel
        {
            Policy = pinPolicy ?? PinPolicy.Default,
            StoreName = string.Empty,
            TerminalName = string.Empty,
        };

        // `async (_, pin) => …` YAZILMIR — o, `async void`-dir və sızan istisna prosesi
        // öldürərdi. `SubmitPinAsync` öz istisnasını özü tutur.
        Pad.PinCompleted += (_, pin) => _ = SubmitPinAsync(pin);

        Tick(DateTimeOffset.UtcNow);
    }

    /// <summary>PIN pad-in özü — kiosk giriş ekranı ilə EYNİ görünüş modeli (uzunluq siyasəti daxil).</summary>
    public KioskPinPadViewModel Pad { get; }

    public string EmployeeName { get; }
    public string BreakLabel { get; }
    public string StartedAtText { get; }
    public string DueAtText { get; }
    public string AllowanceText { get; }

    /// <summary>İcazə açılarkən çıxan xəbərdarlıq (gündəlik/aylıq hədd aşılıb və s.).</summary>
    public string? Notice { get; }

    [ObservableProperty] private string _countdownText = "00:00";
    [ObservableProperty] private string _countdownCaption = "qalıb";
    [ObservableProperty] private bool _isOverdue;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _busyText;

    /// <summary>Qayıdış uğurla qeydə alındı — ekran bağlana bilər.</summary>
    public bool IsCompleted { get; private set; }

    /// <summary>
    /// Ekran qayıdışsız bağlanır (sessiya bitdi). İcazə bazada 🔵 qalır və işçi yenidən
    /// girəndə ekran eyni geri sayımla bərpa olunur.
    /// </summary>
    public bool IsAborted { get; private set; }

    /// <summary>Qayıdışın nəticə mətni — ekran bağlandıqdan sonra kabinetdə göstərilir.</summary>
    public string? ResultMessage { get; private set; }

    /// <summary>Pəncərə yalnız bu hadisə ilə bağlanır — Alt+F4 və s. qəbul edilmir.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Pəncərə bağlana bilərmi — yalnız qayıdışdan və ya sessiya bitəndən sonra.</summary>
    public bool CanClose => IsCompleted || IsAborted;

    /// <summary>
    /// Geri sayımı yeniləyir. <paramref name="now"/> server vaxtına YAXINLAŞDIRILMIŞ andır
    /// (pəncərənin taymeri yerli saata açılış anındakı server fərqini əlavə edir).
    /// </summary>
    public void Tick(DateTimeOffset now)
    {
        var (text, overdue) = Describe(_startedAt, _allowanceMinutes, now);
        CountdownText = text;
        IsOverdue = overdue;
        CountdownCaption = overdue ? "gecikmə — cərimə hesablanır" : "qalıb";
    }

    /// <summary>
    /// Saf funksiya: qalan vaxt və ya gecikmə.
    ///
    /// <para>
    /// <b>Gecikmə «+» işarəsi ilə göstərilir</b>, sıfırda dayanmır: cərimə
    /// <c>max(0, gecikmə) × 2 + istənilən</c> düsturu ilə gecikmənin HƏR dəqiqəsinə görə
    /// artır, yəni işçi «00:00» görüb tələsməməli olduğunu düşünməməlidir.
    /// </para>
    ///
    /// <para>
    /// Kəsr saniyə ATILIR (59.8 s → «00:59»): yuxarı yuvarlaqlaşdırma «00:60» kimi mümkün
    /// olmayan mətn yarada bilərdi, taymer isə onsuz da hər saniyə yeniləyir.
    /// </para>
    /// </summary>
    public static (string Text, bool IsOverdue) Describe(
        DateTimeOffset startedAt, int allowanceMinutes, DateTimeOffset now)
    {
        var due = startedAt.AddMinutes(Math.Max(0, allowanceMinutes));
        var delta = due - now;

        if (delta >= TimeSpan.Zero)
            return (FormatSpan(delta), false);

        return ("+" + FormatSpan(-delta), true);
    }

    private static string FormatSpan(TimeSpan span)
    {
        var total = (long)Math.Floor(span.TotalSeconds);
        var hours = total / 3600;
        var minutes = (total % 3600) / 60;
        var seconds = total % 60;
        return hours > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", hours, minutes, seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minutes, seconds);
    }

    private static string FormatClock(DateTimeOffset utc) =>
        utc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// Sessiya fasilə vaxtı bitdi (hərəkətsizlik və ya uzaqdan ləğv) — ekran QAYIDIŞSIZ
    /// bağlanır. Qayıdışı burada yazmaq olmaz: PIN və üz təsdiqi olmayıb.
    /// </summary>
    public void Abort(string reason)
    {
        if (CanClose) return;
        IsAborted = true;
        ResultMessage = reason;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// PIN pad-dən gələn PIN. <b>İstisna SIZMIR</b> — hadisə işləyicisindən çağırılır və
    /// oradan çıxan istisnanı heç kim tutmazdı.
    /// </summary>
    internal async Task SubmitPinAsync(string pin)
    {
        if (IsBusy || CanClose) return;

        try
        {
            IsBusy = true;
            BusyText = "PIN və üz yoxlanılır…";
            Pad.StatusMessage = null;

            var attempt = await _tryReturn(pin).ConfigureAwait(true);
            if (attempt.Released)
            {
                IsCompleted = true;
                ResultMessage = attempt.Message;
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            Pad.ShowError(attempt.Message ?? "Qayıdış təsdiqlənmədi — yenidən cəhd edin.");
        }
        catch (Exception ex)
        {
            Pad.ShowError(UserFacingError.Describe(ex, "Qayıdış təsdiqlənmədi — yenidən cəhd edin"));
        }
        finally
        {
            IsBusy = false;
            BusyText = null;
        }
    }
}

/// <summary>
/// Qayıdış cəhdinin nəticəsi.
/// <para>
/// <see cref="Released"/> = ekran bağlanır. <c>false</c> halında <see cref="Message"/> kilid
/// ekranında göstərilir və işçi yenidən cəhd edir (səhv PIN, üz tanınmadı, server saatı).
/// </para>
/// </summary>
public sealed record BreakReturnAttempt(bool Released, string? Message)
{
    public static BreakReturnAttempt Stay(string message) => new(false, message);
    public static BreakReturnAttempt Release(string message) => new(true, message);
}
