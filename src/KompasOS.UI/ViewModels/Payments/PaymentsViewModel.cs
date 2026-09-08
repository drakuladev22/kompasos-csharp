using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Notifications;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Reminders;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Payments;

/// <summary>
/// ÖDƏNİŞLƏR — lisenziya ödəniş vəziyyəti və xatırlatma kanalı (#17, #30, #31).
///
/// <para>
/// <b>Nə sınmışdı:</b> ödəniş axınının HƏR halqası ayrı-ayrılıqda yazılmışdı — görünüş
/// (<c>v_license_payment_reminders</c>), mərhələ məntiqi
/// (<see cref="PaymentRemindersUseCase"/>), idempotentlik jurnalı və göndərici zənciri —
/// lakin onları BİRLƏŞDİRƏN nə ekran, nə də planlayıcı vardı. Nəticədə sahibkar «kimin
/// ödənişi gecikib?» sualını proqramdan SORUŞA BİLMİRDİ və heç bir müştəri xatırlatma
/// almırdı.
/// </para>
///
/// <para>
/// <b>Ekran «göndər» düyməsini GİZLƏTMİR, İZAH EDİR:</b> zəncir hazır deyilsə (miqrasiya
/// tətbiq edilməyib) düymə basılanda açıq səbəb yazılır. Düyməni gizlətsəydik, operator
/// niyə xatırlatma getmədiyini heç vaxt öyrənməzdi.
/// </para>
///
/// <para>
/// <b>SMTP paroluna gəldikdə — ekranda yalnız «quraşdırılıb» faktı var.</b> Açıq mətn
/// yalnız <c>PasswordBox</c>-da yaşayır və yadda saxlama anında BİR DƏFƏ oxunur
/// (<c>TelegramConfigViewModel</c> ilə eyni naxış).
/// </para>
/// </summary>
public partial class PaymentsViewModel : ObservableObject
{
    private readonly ITenantBillingSource _billing;
    private readonly PaymentRemindersUseCase _reminders;
    private readonly ISmtpSettingsSource _smtp;
    private readonly ISmtpTestSender _smtpTest;
    private readonly ISystemLimits _limits;
    private readonly IServerClock _clock;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<PaymentsViewModel> _log;

    public ObservableCollection<BillingRowViewModel> Rows { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Aktiv xatırlatma cədvəli — planlayıcının işlətdiyi EYNİ dəyər.</summary>
    [ObservableProperty] private string _offsetSummary = "—";

    // ── SMTP forması ──────────────────────────────────────────────────────
    [ObservableProperty] private string _smtpHost = string.Empty;
    [ObservableProperty] private string _smtpPort = SmtpSettings.DefaultSubmissionPort.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] private bool _smtpUseStartTls = true;
    [ObservableProperty] private string _smtpFromAddress = string.Empty;
    [ObservableProperty] private string _smtpFromName = string.Empty;
    [ObservableProperty] private string _smtpUsername = string.Empty;
    [ObservableProperty] private bool _smtpIsActive;
    [ObservableProperty] private string _smtpPasswordState = "Parol qurulmayıb.";
    [ObservableProperty] private string _testAddress = string.Empty;
    [ObservableProperty] private string? _smtpStatusMessage;

    /// <summary>
    /// <c>PasswordBox</c>-a bağlı açıq mətn. Boş qalarsa mövcud parol TOXUNULMUR — operator
    /// yalnız portu dəyişmək üçün parolu yenidən yazmağa məcbur olmamalıdır.
    /// </summary>
    public SecureString? NewSmtpPassword { get; set; }

    public PaymentsViewModel(
        ITenantBillingSource billing,
        PaymentRemindersUseCase reminders,
        ISmtpSettingsSource smtp,
        ISmtpTestSender smtpTest,
        ISystemLimits limits,
        IServerClock clock,
        ICurrentActorContext actor,
        ILogger<PaymentsViewModel> log)
    {
        _billing = billing ?? throw new ArgumentNullException(nameof(billing));
        _reminders = reminders ?? throw new ArgumentNullException(nameof(reminders));
        _smtp = smtp ?? throw new ArgumentNullException(nameof(smtp));
        _smtpTest = smtpTest ?? throw new ArgumentNullException(nameof(smtpTest));
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Ödəniş vəziyyəti yüklənir…";

            var offsets = await LoadOffsetsAsync().ConfigureAwait(true);
            OffsetSummary = string.Join(", ", offsets.OrderBy(o => o)
                .Select(o => o.ToString("+#;-#;0", CultureInfo.InvariantCulture)));

            var (now, _) = await _clock.NowAsync().ConfigureAwait(true);
            var today = DateOnly.FromDateTime(now.UtcDateTime);

            var tenants = await _billing.ListAsync(_actor.CurrentScope).ConfigureAwait(true);

            Rows.Clear();
            foreach (var b in tenants)
                Rows.Add(new BillingRowViewModel(b, today, offsets));

            var dueToday = Rows.Count(r => r.DueToday);
            StatusMessage = Rows.Count == 0
                ? "Ödəniş sətri yoxdur."
                : $"{Rows.Count} müştəri — bugün {dueToday} xatırlatma düşür.";
        }
        catch (NotSupportedException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "PAYMENTS_LOAD_FAILED");
            StatusMessage = "Ödəniş siyahısı yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }

        await LoadSmtpAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Xatırlatma cədvəli. Limit oxunmasa DEFOLT göstərilir — boş cədvəl «heç vaxt
    /// xatırlatma getmir» kimi oxunardı və bu, faktla uyğun olmazdı.
    /// </summary>
    private async Task<IReadOnlyList<int>> LoadOffsetsAsync()
    {
        try
        {
            var raw = await _limits
                .GetStringAsync(TenantScope.Root, SystemLimitKey.LicensePaymentReminderOffsetDays)
                .ConfigureAwait(true);
            return PaymentRemindersUseCase.ParseOffsets(raw);
        }
        catch (Exception)
        {
            return PaymentRemindersUseCase.DefaultOffsetDays;
        }
    }

    /// <summary>
    /// Xatırlatmaları DƏRHAL işə salır.
    ///
    /// <para>
    /// <b>İdempotentlik jurnalı qoruyucudur:</b> düyməyə iki dəfə basmaq eyni mərhələni
    /// İKİNCİ DƏFƏ göndərmir — <c>payment_reminders_log</c> onu bloklayır. Ona görə burada
    /// əlavə «əminsiniz?» dialoquna ehtiyac yoxdur.
    /// </para>
    /// </summary>
    [RelayCommand]
    public async Task RunRemindersAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Xatırlatmalar göndərilir…";

            var (now, _) = await _clock.NowAsync().ConfigureAwait(true);
            var tenants = await _billing.ListAsync(_actor.CurrentScope).ConfigureAwait(true);
            var run = await _reminders.RunAsync(tenants, now).ConfigureAwait(true);

            StatusMessage =
                $"Göndərildi: {run.SentCount} · artıq göndərilmişdi: {run.SkippedAlreadySent} · " +
                $"uğursuz: {run.Failed.Count}";

            if (run.Failed.Count > 0)
                _log.LogWarning("REMINDER_MANUAL_RUN_PARTIAL failed={Failed}", run.Failed.Count);
        }
        catch (NotSupportedException ex)
        {
            // Sxem hazır deyil — səbəb OLDUĞU KİMİ göstərilir, çünki həlli operatordadır
            // (miqrasiyanı tətbiq etmək).
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "REMINDER_MANUAL_RUN_FAILED");
            StatusMessage = "Xatırlatmalar göndərilmədi — jurnala baxın.";
        }
        finally
        {
            IsBusy = false;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    // ─────────────────────────── SMTP ───────────────────────────

    [RelayCommand]
    public async Task LoadSmtpAsync()
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot)
        {
            SmtpStatusMessage = "E-poçt quraşdırması bir şirkətə aiddir — Root sessiyasında açılmır.";
            return;
        }

        try
        {
            var settings = await _smtp.GetAsync(scope).ConfigureAwait(true);
            if (settings is null)
            {
                SmtpStatusMessage = "E-poçt kanalı hələ qurulmayıb.";
                return;
            }

            SmtpHost = settings.Host;
            SmtpPort = settings.Port.ToString(CultureInfo.InvariantCulture);
            SmtpUseStartTls = settings.UseStartTls;
            SmtpFromAddress = settings.FromAddress;
            SmtpFromName = settings.FromName ?? string.Empty;
            SmtpUsername = settings.Username ?? string.Empty;
            SmtpIsActive = settings.IsActive;
            SmtpPasswordState = settings.PasswordConfigured
                ? "Parol qurulub (dəyişmək üçün yenisini yazın)."
                : "Parol qurulmayıb.";
            SmtpStatusMessage = settings.IsUsable
                ? "E-poçt kanalı aktivdir."
                : "E-poçt kanalı söndürülüb və ya natamamdır.";
        }
        catch (NotSupportedException ex)
        {
            SmtpStatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SMTP_LOAD_FAILED");
            SmtpStatusMessage = "E-poçt ayarı yüklənmədi — jurnala baxın.";
        }
    }

    [RelayCommand]
    public async Task SaveSmtpAsync()
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot)
        {
            SmtpStatusMessage = "E-poçt quraşdırması bir şirkətə aiddir — Root sessiyasında yazılmır.";
            return;
        }

        if (!int.TryParse(SmtpPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
        {
            SmtpStatusMessage = "Port rəqəm olmalıdır.";
            return;
        }

        var password = ConsumeSecureString(NewSmtpPassword);
        try
        {
            IsBusy = true;
            var (now, _) = await _clock.NowAsync().ConfigureAwait(true);

            var settings = new SmtpSettings(
                TenantId: scope.TenantId,
                Host: SmtpHost,
                Port: port,
                UseStartTls: SmtpUseStartTls,
                FromAddress: SmtpFromAddress,
                FromName: string.IsNullOrWhiteSpace(SmtpFromName) ? null : SmtpFromName,
                Username: string.IsNullOrWhiteSpace(SmtpUsername) ? null : SmtpUsername,
                // Yazma yolunda bu bayraq oxunmur (parol ayrıca gedir) — mövcud vəziyyət
                // saxlanılır ki, record tam qurulsun.
                PasswordConfigured: true,
                IsActive: SmtpIsActive,
                UpdatedBy: _actor.ActorId,
                UpdatedAt: now);

            await _smtp.SaveAsync(scope, settings, password, _actor.ActorId, now).ConfigureAwait(true);
            SmtpStatusMessage = "E-poçt ayarı yadda saxlanıldı.";
        }
        catch (NotSupportedException ex)
        {
            SmtpStatusMessage = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            // Domen/validasiya səbəbi istifadəçiyə OLDUĞU KİMİ göstərilir — mesaj onun
            // düzəldəcəyi sahəni adlandırır.
            SmtpStatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SMTP_SAVE_FAILED");
            SmtpStatusMessage = "E-poçt ayarı yazılmadı — jurnala baxın.";
        }
        finally
        {
            // Açıq mətni yaddaşda saxlama.
            NewSmtpPassword?.Dispose();
            NewSmtpPassword = null;
            IsBusy = false;
            await LoadSmtpAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public async Task SendTestAsync()
    {
        var scope = _actor.ActingScope;
        if (scope.IsRoot)
        {
            SmtpStatusMessage = "Test məktubu bir şirkətin ayarı ilə göndərilir — Root sessiyasında açılmır.";
            return;
        }

        if (string.IsNullOrWhiteSpace(TestAddress))
        {
            SmtpStatusMessage = "Test üçün alıcı ünvanı yazın.";
            return;
        }

        try
        {
            IsBusy = true;
            SmtpStatusMessage = "Test məktubu göndərilir…";
            await _smtpTest.SendTestAsync(scope, TestAddress.Trim()).ConfigureAwait(true);
            SmtpStatusMessage = "Test məktubu göndərildi — poçt qutusunu yoxlayın.";
        }
        catch (Exception ex)
        {
            // SƏBƏB GİZLƏDİLMİR: testin yeganə məqsədi səhvin nə olduğunu göstərməkdir.
            _log.LogWarning(ex, "SMTP_TEST_FAILED");
            SmtpStatusMessage = UserFacingError.Describe(ex, "Test məktubu göndərilmədi");
        }
        finally { IsBusy = false; }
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

/// <summary>Ödənişlər cədvəlinin bir sətri — hesablamalar domendən gəlir, burada yalnız görüntü.</summary>
public sealed class BillingRowViewModel
{
    public BillingRowViewModel(TenantBilling billing, DateOnly today, IReadOnlyList<int> offsets)
    {
        TenantName = billing.TenantName;
        ContactEmail = billing.ContactEmail;
        NextPaymentText = billing.ExpiresOn?.ToString("dd.MM.yyyy", CultureInfo.CurrentCulture) ?? "—";

        var daysLeft = billing.DaysUntilExpiry(today);
        DaysLeftText = daysLeft is null
            ? "—"
            : daysLeft.Value >= 0
                ? $"{daysLeft.Value} gün qalıb"
                : $"{-daysLeft.Value} gün gecikib";

        IsOverdue = daysLeft is < 0;

        // Bugünkü mərhələ EYNİ funksiyadan hesablanır (planlayıcı ilə eyni cavab).
        var message = PaymentRemindersUseCase.BuildMessage(billing, today, offsets);
        DueToday = message is not null;
        StageText = message is null ? "—" : message.TitleAz;
    }

    public string TenantName { get; }
    public string ContactEmail { get; }
    public string NextPaymentText { get; }
    public string DaysLeftText { get; }
    public bool IsOverdue { get; }
    public bool DueToday { get; }
    public string StageText { get; }
    public string DueTodayText => DueToday ? "Bəli" : "—";
}
