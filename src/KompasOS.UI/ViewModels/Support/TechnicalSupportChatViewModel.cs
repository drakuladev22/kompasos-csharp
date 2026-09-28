using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Support;

/// <summary>
/// İŞÇİNİN TEXNİKİ DƏSTƏK YAZIŞMASI — sağ-aşağı söhbət düyməsinin «Texniki dəstək» tərəfi.
///
/// <para>
/// <b>Niyə yazıldı (sahib, 2026-09-27):</b> «bu saytlarda sağ aşağıda olur, support tərzi
/// sadə ikon basanda açılır ... bir yerdən həm texniki dəstəyə, həm filiallar arası söhbətə».
/// İşçi tərəfdə texniki müraciət üçün ekran ümumiyyətlə yox idi — hazırlayıcının Telegram-dan
/// yazdığı cavab proqramda heç yerdə görünmürdü.
/// </para>
///
/// <para>
/// <b>Yazma <see cref="SupportChatUseCase.SendAsync"/>-dəndir</b> (icazə, sürət həddi,
/// Telegram itələməsi, bağlanmış müraciətdə yenisini açmaq) — burada heç biri təkrarlanmır.
/// Oxu <see cref="ITechnicalSupportThreadSource"/>-dandır və yalnız aktorun ÖZ müraciətinə baxır.
/// </para>
///
/// <para>
/// <b>Ömür qaydası <see cref="InterBranchChatViewModel"/> ilə eynidir</b> (orada ölçülüb
/// sənədləşdirilib): poll <see cref="DispatcherTimer"/>-dədir (UI sapı — kolleksiyaya
/// marshalling-siz yazılır), view <c>Unloaded</c>-də <see cref="Dispose"/> çağırır, təkrar
/// qoşulmada <see cref="LoadAsync"/> ömrü bərpa edir. Dayandırılmayan arxa-fon döngəsi
/// Python versiyasını qeyri-sabit edən sinifdir.
/// </para>
/// </summary>
public partial class TechnicalSupportChatViewModel : ObservableObject, IDisposable
{
    /// <summary>Root oxunmasa istifadə olunan aralıq — söhbət ekranı ilə eyni.</summary>
    public const int FallbackPollSeconds = InterBranchChatViewModel.FallbackPollSeconds;

    private readonly ITechnicalSupportThreadSource _threads;
    private readonly SupportChatUseCase _chat;
    private readonly ICurrentActorContext _actor;
    private readonly ISystemLimits? _limits;
    private readonly IChatSoundPlayer? _sound;
    private readonly ILogger<TechnicalSupportChatViewModel> _log;
    private readonly DispatcherTimer _poll;

    private bool _soundEnabled = true;
    private bool _polling;
    private bool _disposed;
    private CancellationTokenSource _lifetime = new();

    /// <summary>
    /// Əvvəlki yükləmədə hazırlayıcının mesaj sayı. <c>null</c> — hələ yüklənməyib (ilk
    /// yükləmə səssizdir: pəncərəni açan adam onsuz da yazışmaya baxır).
    /// </summary>
    private int? _lastDeveloperCount;

    private Guid? _ticketId;

    public ObservableCollection<TechnicalMessageRow> Messages { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string _draft = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private bool _isBusy;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private bool _isClosedThread;
    [ObservableProperty] private string _subject = string.Empty;

    public TechnicalSupportChatViewModel(
        ITechnicalSupportThreadSource threads,
        SupportChatUseCase chat,
        ICurrentActorContext actor,
        ILogger<TechnicalSupportChatViewModel> log,
        ISystemLimits? limits = null,
        IChatSoundPlayer? sound = null)
    {
        _threads = threads ?? throw new ArgumentNullException(nameof(threads));
        _chat = chat ?? throw new ArgumentNullException(nameof(chat));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _limits = limits;
        _sound = sound;

        _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(FallbackPollSeconds) };
        _poll.Tick += async (_, _) => await PollAsync().ConfigureAwait(true);
    }

    private CancellationToken LifetimeToken =>
        _disposed ? new CancellationToken(canceled: true) : _lifetime.Token;

    [RelayCommand]
    public async Task LoadAsync()
    {
        Rearm();
        var scope = _actor.ActingScope;
        if (scope.IsRoot)
        {
            // Vendor Root sessiyasının «öz» müraciəti yoxdur — dəstək növbəsi ayrı ekrandadır.
            _poll.Stop();
            Messages.Clear();
            LoadFailed = true;
            StatusMessage = "Texniki dəstək yazışması şirkət işçiləri üçündür.";
            return;
        }

        IsBusy = true;
        LoadFailed = false;
        try
        {
            var ct = LifetimeToken;
            await ApplyLimitsAsync(scope, ct).ConfigureAwait(true);
            await RefreshAsync(scope, ct).ConfigureAwait(true);
            _poll.Start();
        }
        catch (OperationCanceledException)
        {
            // Pəncərə yükləmə yarımçıq ikən bağlandı.
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TECH_SUPPORT_LOAD_FAILED");
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Yazışma yüklənmədi");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanSend() => !IsBusy && !string.IsNullOrWhiteSpace(Draft);

    [RelayCommand(CanExecute = nameof(CanSend))]
    public async Task SendAsync()
    {
        var body = Draft.Trim();
        if (body.Length == 0) return;
        var scope = _actor.ActingScope;
        if (scope.IsRoot) return;

        IsBusy = true;
        StatusMessage = "Göndərilir…";

        // Öz mesajı GÖNDƏRİŞİ GÖZLƏMƏDƏN görünür. Canlı ölçü (2026-09-28, real hesab): göndəriş
        // Sinqapurdakı bazaya ~10 ardıcıl gediş-gəlişdir və 6–10 s çəkdi; bu müddətdə mesaj
        // siyahıda yox, mətn isə qutuda qalırdı — işçi «getmədi» deyib təkrar basardı. Əvvəlki
        // düzəliş sətri serverin cavabından SONRA əlavə edirdi, yəni gecikməni gizlətmirdi.
        // Uğursuzluqda sətir geri çəkilir və mətn qutuya qayıdır — heç nə itmir.
        var pending = new TechnicalMessageRow(
            Guid.NewGuid(), _ticketId ?? Guid.Empty, body, DateTimeOffset.UtcNow, IsMine: true, IsPending: true);
        Messages.Add(pending);
        Draft = string.Empty;
        try
        {
            var result = await _chat.SendAsync(
                scope.TenantId, _actor.ActorId, body, SupportChannel.Technical, ct: LifetimeToken)
                .ConfigureAwait(true);

            StatusMessage = result.Outcome == SupportChatOutcome.Ok
                ? "Göndərildi. Cavab gələndə burada görünəcək."
                : InterBranchChatViewModel.DescribeOutcome(result.Outcome);
            if (result.Outcome != SupportChatOutcome.Ok)
            {
                Retract(pending, body);
                return;
            }

            await RefreshAsync(scope, LifetimeToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Pəncərə bağlandı.
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TECH_SUPPORT_SEND_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Mesaj göndərilmədi");
            Retract(pending, body);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Göndərilməyən mesajın müvəqqəti sətrini çıxarır və mətni qutuya qaytarır — istifadəçi
    /// bu arada yeni mətn yazmağa başlayıbsa, onun üstünə yazılmır.
    /// </summary>
    private void Retract(TechnicalMessageRow pending, string body)
    {
        Messages.Remove(pending);
        if (string.IsNullOrEmpty(Draft)) Draft = body;
    }

    private async Task PollAsync()
    {
        if (_disposed || _polling || IsBusy) return;
        var scope = _actor.ActingScope;
        if (scope.IsRoot) { _poll.Stop(); return; }

        _polling = true;
        try
        {
            await RefreshAsync(scope, LifetimeToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Pəncərə bağlandı — taymer onsuz da dayandırılıb.
        }
        catch (Exception ex)
        {
            // Poll xətası pəncərəni bağlamır — növbəti tik yenidən cəhd edir.
            _log.LogDebug(ex, "TECH_SUPPORT_POLL_FAILED");
        }
        finally
        {
            _polling = false;
        }
    }

    /// <summary>
    /// Yazışmanı oxuyur, YENİ hazırlayıcı cavabında səs çalır və cavabları oxunmuş sayır
    /// (pəncərə açıqdır — istifadəçi onları görür).
    /// </summary>
    private async Task RefreshAsync(TenantScope scope, CancellationToken ct)
    {
        var thread = await _threads.GetLatestAsync(scope, _actor.ActorId, ct).ConfigureAwait(true);
        if (thread is null)
        {
            _ticketId = null;
            Messages.Clear();
            Subject = string.Empty;
            IsClosedThread = false;
            _lastDeveloperCount = 0;
            return;
        }

        _ticketId = thread.TicketId;
        Subject = thread.Subject;
        IsClosedThread = thread.IsClosed;
        MergeMessages(thread);

        var developerCount = thread.Messages.Count(m => m.IsFromDeveloper);
        if (_lastDeveloperCount is int previous && developerCount > previous && _soundEnabled)
            _sound?.PlayNewMessage();
        _lastDeveloperCount = developerCount;

        if (developerCount > 0)
            await _threads.MarkRepliesReadAsync(scope, thread.TicketId, _actor.ActorId, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// Yalnız YENİ mesajlar əlavə olunur — kolleksiya hər tikdə yenidən qurulsaydı sürüşdürmə
    /// mövqeyi itərdi (filial söhbətində ölçülmüş qüsur). Başqa müraciətə keçid (bağlanmış →
    /// yeni) isə siyahını sıfırdan qurur.
    /// </summary>
    private void MergeMessages(MyTechnicalThread thread)
    {
        if (Messages.Count > 0 && Messages[0].TicketId != thread.TicketId) Messages.Clear();
        // Müvəqqəti (göndərişdən dərhal sonra əlavə olunmuş) sətirlər serverinki gələndə çıxır.
        for (var i = Messages.Count - 1; i >= 0; i--)
            if (Messages[i].IsPending) Messages.RemoveAt(i);
        var known = Messages.Select(m => m.MessageId).ToHashSet();
        foreach (var m in thread.Messages.Where(m => !known.Contains(m.MessageId)))
            Messages.Add(new TechnicalMessageRow(m.MessageId, thread.TicketId, m.Body, m.CreatedAt, !m.IsFromDeveloper));
    }

    private async Task ApplyLimitsAsync(TenantScope scope, CancellationToken ct)
    {
        var seconds = FallbackPollSeconds;
        try
        {
            if (_limits is not null)
            {
                var value = await _limits.GetIntAsync(scope, SystemLimitKey.ChatPollIntervalSeconds, ct)
                    .ConfigureAwait(true);
                if (value > 0) seconds = value;
                _soundEnabled = await _limits.GetBoolAsync(scope, SystemLimitKey.ChatNotificationSoundEnabled, ct)
                    .ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "TECH_SUPPORT_LIMITS_FALLBACK");
        }
        _poll.Interval = TimeSpan.FromSeconds(seconds);
    }

    private void Rearm()
    {
        if (!_disposed) return;
        _lifetime = new CancellationTokenSource();
        _disposed = false;
    }

    /// <summary>«Pəncərədən ayrıldı» — bax <see cref="InterBranchChatViewModel.Dispose"/> (təkrar çağırışa dözür).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _poll.Stop();
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Texniki dəstək yazışmasında bir mesaj.</summary>
/// <param name="IsMine">İşçinin öz mesajı (sağda); əks halda hazırlayıcının cavabı (solda).</param>
/// <param name="IsPending">Göndərişdən dərhal sonra göstərilən müvəqqəti sətir — növbəti
/// yükləmədə serverin sətri ilə əvəzlənir.</param>
public sealed record TechnicalMessageRow(
    Guid MessageId, Guid TicketId, string Body, DateTimeOffset CreatedAt, bool IsMine, bool IsPending = false)
{
    public string SenderLabel => IsMine ? "Siz" : "Texniki dəstək";

    /// <summary>Müvəqqəti sətirdə vaxt YOXDUR — server hələ qəbul etməyib; «göndərilir…» yazılır.</summary>
    public string TimeDisplay => IsPending ? "göndərilir…" : CreatedAt.ToLocalTime().ToString("dd.MM HH:mm");
}
