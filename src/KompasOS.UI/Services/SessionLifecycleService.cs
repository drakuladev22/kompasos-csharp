using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>Sessiyanın niyə bitdiyi — istifadəçiyə göstərilən mesajı bu təyin edir.</summary>
public enum SessionEndReason
{
    /// <summary>İstifadəçi özü çıxdı.</summary>
    UserSignOut = 0,

    /// <summary>Hərəkətsizlik pəncərəsi doldu (ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES).</summary>
    IdleTimeout = 1,

    /// <summary>Mütləq tavan doldu (ADMIN_PANEL_SESSION_ABSOLUTE_TIMEOUT_HOURS).</summary>
    AbsoluteTimeout = 2,

    /// <summary>Sessiya serverdə ləğv edildi (uzaqdan çıxarılma, admin müdaxiləsi).</summary>
    RevokedRemotely = 3,

    /// <summary>
    /// Proqram pəncərəsi bağlandı. Bazada <c>revocation_reason</c> kimi yazılır ki, «Açıq
    /// sessiyalar» tarixçəsində bağlanma istifadəçinin öz çıxışından ayrılsın.
    /// </summary>
    AppClosed = 4,
}

public sealed class SessionEndedEventArgs : EventArgs
{
    public SessionEndedEventArgs(SessionEndReason reason, string messageAz)
    {
        Reason = reason;
        MessageAz = messageAz;
    }

    public SessionEndReason Reason { get; }

    /// <summary>İstifadəçiyə göstərilən hazır mətn.</summary>
    public string MessageAz { get; }
}

/// <summary>
/// FAZA 6 / Y-06 — admin/kamera sessiyasının ÖMRÜNÜ idarə edən UI xidməti.
/// <para>
/// <see cref="ISessionManager"/> sessiyanı SAXLAYIR; bu xidmət isə onu İŞLƏDİR — login-də
/// yaradır, aktivliyi ötürür, müddəti gözləyir və bitəndə xəbər verir.
/// </para>
/// </summary>
public interface ISessionLifecycle
{
    bool HasActiveSession { get; }

    /// <summary>Uğurlu login-dən SONRA çağırılır — sessiya yaradılır və sayğac başlayır.</summary>
    Task StartAsync(Guid tenantId, Guid employeeId, SessionProfile profile, CancellationToken ct = default);

    /// <summary>İstifadəçi aktivliyi (klik, klaviatura). Ucuz olmalıdır — hər input-da çağırılır.</summary>
    void NotifyActivity();

    /// <summary>Çıxış — sessiya serverdə LƏĞV edilir (uzaqdan da görünsün deyə).</summary>
    Task EndAsync(SessionEndReason reason, CancellationToken ct = default);

    /// <summary>Sessiya bitdi (müddət və ya uzaqdan ləğv). UI bunu tutub çıxış etməlidir.</summary>
    event EventHandler<SessionEndedEventArgs>? SessionEnded;

    /// <summary>
    /// Bu proqramın AKTİV sessiyasının bazadakı ID-si (<c>auth_sessions.id</c>). «Açıq
    /// sessiyalar» ekranı öz sətrini «siz» kimi işarələyir. Sessiya yoxdursa <c>null</c>.
    /// </summary>
    Guid? CurrentSessionId => null;

    /// <summary>
    /// Növbəti taymer addımını GÖZLƏMƏDƏN server yoxlaması. «Sessiyanı dayandır»dan sonra
    /// çağırılır: dayandırılan sətir BU proqramındırsa çıxış dərhal baş verir, 60 saniyə
    /// sonra yox. Defolt heç nə etmir (test qoşquları üçün).
    /// </summary>
    Task CheckNowAsync() => Task.CompletedTask;
}

/// <summary>
/// <see cref="ISessionLifecycle"/>-in tətbiqi.
///
/// <para>
/// <b>NİYƏ MÜDDƏT YERLİ, MONOTON SAYĞACLA ÖLÇÜLÜR.</b> Müddəti yalnız serverdən soruşsaydıq,
/// şəbəkə kəsiləndə heç bir hədd tətbiq olunmazdı — yəni «internet yoxdur» admin panelini
/// əbədi açıq saxlamağın resepti olardı. <see cref="Environment.TickCount64"/> isə
/// MONOTONDUR: sistem saatını geri çevirmək onu dəyişmir, deməli «saatı 3 saat geri sal,
/// sessiya təzələnsin» hücumu işləmir. Serverdən gələn dəyərlər (mütləq tavan, idle
/// pəncərəsi) sadəcə MÜDDƏTdir — an deyil — ona görə monoton sayğacla ölçülməsi düzgündür.
/// </para>
///
/// <para>
/// <b>Server yoxlaması nəyə lazımdır:</b> UZAQDAN ləğvi tutmaq (işdən çıxarılan işçinin
/// açıq qalmış paneli). Dövri <c>CheckAsync</c> iki növ cavabı AYIRIR:
/// <list type="bullet">
///   <item><b>Qəti</b> (sətir ləğv olunub / server müddəti bitib) — çıxış DƏRHAL, ilk
///         yoxlamada.</item>
///   <item><b>Naməlum</b> (sətir oxunmadı, saat təsdiqlənmədi) — keçici şəbəkə halı ola bilər,
///         ona görə <see cref="ConsecutiveFailuresBeforeSignOut"/> ardıcıl cəhddən sonra.</item>
/// </list>
/// Əvvəl ikisi eyni sayılırdı və «Sessiyanı dayandır» ~3–4 dəqiqə sonra işə düşürdü —
/// operator isə «sessiya bitmir» görürdü (2026-09-26, jurnal: <c>revoked=true … attempt=1/3</c>).
/// </para>
///
/// <para>
/// <b>Konkurrensiya (Python-da qeyri-sabitliyin mənbəyi olan sahə):</b> taymer geri çağırışı
/// <see cref="Interlocked"/> qapısı ilə ÖRTÜŞMƏYƏ buraxılmır; <c>async void</c> YOXDUR —
/// geri çağırış <c>async Task</c>-a bağlanır və bütün istisnalar tutulur. Vəziyyət
/// sahələri <c>volatile</c>/<see cref="Interlocked"/> ilə oxunub yazılır.
/// </para>
/// </summary>
public sealed class SessionLifecycleService : ISessionLifecycle, IDisposable
{
    /// <summary>Yoxlama addımı. 60 s — 30 dəqiqəlik idle pəncərəsi üçün kifayət qədər dəqiq.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Serverə «hələ buradayam» siqnalı bundan tez göndərilmir — hər klikdə DB-yə yazmaq
    /// idle pəncərəsinin dəqiqliyinə heç nə əlavə etmir, yükü isə çoxaldır.
    /// </summary>
    public static readonly TimeSpan TouchThrottle = TimeSpan.FromMinutes(1);

    /// <summary>Uzaqdan ləğv qərarı üçün tələb olunan ARDICIL uğursuz yoxlama sayı.</summary>
    public const int ConsecutiveFailuresBeforeSignOut = 3;

    private readonly ISessionManager _sessions;
    private readonly ILogger<SessionLifecycleService> _log;
    private readonly Func<long> _monotonicMs;

    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private Timer? _timer;
    private int _tickGate;          // 0 = boş, 1 = icra olunur
    private int _disposed;

    private volatile string? _token;
    // Qutulanmış Guid: UI thread-i oxuyur, taymer/login thread-i yazır. `Guid?` 17 baytlıq
    // struktur olduğundan oxu-yazı ATOMİK deyil (yarımçıq dəyər görünə bilərdi); istinad
    // isə atomik oxunur.
    private volatile object? _sessionId;
    private long _startedAtMs;
    private long _lastActivityMs;
    private long _lastTouchMs;
    private TimeSpan _idleTimeout;
    private TimeSpan _absoluteTimeout;
    private int _consecutiveFailures;

    public SessionLifecycleService(
        ISessionManager sessions,
        ILogger<SessionLifecycleService> log,
        Func<long>? monotonicMs = null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        // Test bunu əvəz edir — real vaxt gözləmədən müddət keçidini yoxlamaq üçün.
        _monotonicMs = monotonicMs ?? (() => Environment.TickCount64);
    }

    public event EventHandler<SessionEndedEventArgs>? SessionEnded;

    public bool HasActiveSession => _token is not null;

    public Guid? CurrentSessionId => _token is null ? null : _sessionId as Guid?;

    public Task CheckNowAsync() => TickAsync();

    public async Task StartAsync(
        Guid tenantId, Guid employeeId, SessionProfile profile, CancellationToken ct = default)
    {
        var issued = await _sessions.IssueAsync(tenantId, employeeId, profile, cancellationToken: ct)
            .ConfigureAwait(false);

        await _stateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _monotonicMs();
            _token = issued.Token;
            _sessionId = issued.SessionId;
            _startedAtMs = now;
            _lastActivityMs = now;
            _lastTouchMs = now;
            _idleTimeout = issued.IdleTimeout;
            _absoluteTimeout = issued.AbsoluteExpiryUtc - issued.IssuedAtUtc;
            Interlocked.Exchange(ref _consecutiveFailures, 0);

            _timer?.Dispose();
            _timer = new Timer(_ => _ = TickAsync(), null, PollInterval, PollInterval);
        }
        finally
        {
            _stateGate.Release();
        }

        _log.LogInformation(
            "SESSION_LIFECYCLE_STARTED emp={Emp} profile={Profile} idle={Idle} absolute={Absolute}",
            employeeId, profile, _idleTimeout, _absoluteTimeout);
    }

    public void NotifyActivity()
    {
        // Sessiya yoxdursa heç nə etmirik — login ekranındakı klikləri saymaq mənasızdır.
        if (_token is null) return;
        Interlocked.Exchange(ref _lastActivityMs, _monotonicMs());
    }

    public async Task EndAsync(SessionEndReason reason, CancellationToken ct = default)
    {
        string? token;
        await _stateGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            token = _token;
            _token = null;
            _sessionId = null;
            _timer?.Dispose();
            _timer = null;
        }
        finally
        {
            _stateGate.Release();
        }

        if (token is null) return;

        try
        {
            await _sessions.RevokeAsync(token, reason.ToString(), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Yerli çıxış HƏR HALDA baş verir — serverdə ləğv edilə bilməməsi istifadəçini
            // proqramın içində saxlamaq üçün səbəb deyil. Sətir server tərəfdə öz müddəti
            // ilə onsuz da sönəcək; hadisə isə jurnalda görünür.
            _log.LogWarning(ex, "SESSION_REVOKE_FAILED reason={Reason}", reason);
        }
    }

    /// <summary>
    /// Taymer addımı. <b>Heç vaxt istisna buraxmır</b> — buraxsaydı, o,
    /// <c>TaskScheduler.UnobservedTaskException</c>-a düşərdi və proses sükutla ölərdi.
    /// <para>
    /// <c>internal</c>-dır ki, testlər 60 saniyə GÖZLƏMƏDƏN addımı işə sala bilsin —
    /// müddət keçidi monoton sayğac vasitəsilə simulyasiya olunur.
    /// </para>
    /// </summary>
    internal async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _tickGate, 1) == 1) return;   // örtüşmə qorunması
        try
        {
            var token = _token;
            if (token is null) return;

            var now = _monotonicMs();

            // 1) MÜTLƏQ TAVAN — yerli, monoton, şəbəkədən asılı deyil.
            if (_absoluteTimeout > TimeSpan.Zero &&
                now - Volatile.Read(ref _startedAtMs) >= (long)_absoluteTimeout.TotalMilliseconds)
            {
                await EndAndNotifyAsync(SessionEndReason.AbsoluteTimeout,
                    "Sessiyanın maksimum müddəti bitdi — yenidən daxil olun.").ConfigureAwait(false);
                return;
            }

            // 2) HƏRƏKƏTSİZLİK — kamera panelində idle YOXDUR (TimeSpan.Zero), o hal atlanır.
            if (_idleTimeout > TimeSpan.Zero &&
                now - Volatile.Read(ref _lastActivityMs) >= (long)_idleTimeout.TotalMilliseconds)
            {
                await EndAndNotifyAsync(SessionEndReason.IdleTimeout,
                    "Uzun müddət hərəkətsizlik səbəbindən çıxış edildi.").ConfigureAwait(false);
                return;
            }

            // 3) Aktivlik varsa serverə «hələ buradayam» (throttle ilə).
            if (_idleTimeout > TimeSpan.Zero &&
                Volatile.Read(ref _lastActivityMs) > Volatile.Read(ref _lastTouchMs) &&
                now - Volatile.Read(ref _lastTouchMs) >= (long)TouchThrottle.TotalMilliseconds)
            {
                Interlocked.Exchange(ref _lastTouchMs, now);
                await _sessions.TouchAsync(token).ConfigureAwait(false);
            }

            // 4) UZAQDAN ləğv yoxlaması.
            var check = await _sessions.CheckAsync(token).ConfigureAwait(false);
            if (check == SessionCheck.Valid)
            {
                Interlocked.Exchange(ref _consecutiveFailures, 0);
                return;
            }

            // QƏTİ cavab — gözləmə yoxdur. «Ləğv olunub» şəbəkə xətası deyil: baza sətri
            // oxudu və onun dayandırıldığını gördü. 3-cəhd qaydası burada yalnız operatorun
            // qərarını dəqiqələrlə gecikdirərdi.
            if (check == SessionCheck.Revoked)
            {
                await EndAndNotifyAsync(SessionEndReason.RevokedRemotely,
                    "Sessiyanız dayandırıldı — yenidən daxil olun.").ConfigureAwait(false);
                return;
            }
            if (check == SessionCheck.Expired)
            {
                await EndAndNotifyAsync(SessionEndReason.RevokedRemotely,
                    "Sessiyanın müddəti bitdi — yenidən daxil olun.").ConfigureAwait(false);
                return;
            }

            var failures = Interlocked.Increment(ref _consecutiveFailures);
            _log.LogWarning("SESSION_VALIDATE_FAILED attempt={Attempt}/{Max}",
                failures, ConsecutiveFailuresBeforeSignOut);

            if (failures >= ConsecutiveFailuresBeforeSignOut)
                await EndAndNotifyAsync(SessionEndReason.RevokedRemotely,
                    "Sessiya artıq etibarlı deyil — yenidən daxil olun.").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "SESSION_TICK_FAILED — sessiya yoxlaması addımı sındı.");
        }
        finally
        {
            Interlocked.Exchange(ref _tickGate, 0);
        }
    }

    private async Task EndAndNotifyAsync(SessionEndReason reason, string messageAz)
    {
        await EndAsync(reason).ConfigureAwait(false);
        _log.LogInformation("SESSION_ENDED reason={Reason}", reason);
        SessionEnded?.Invoke(this, new SessionEndedEventArgs(reason, messageAz));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _timer?.Dispose();
        _timer = null;
        _stateGate.Dispose();
    }
}
