using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>Brauzerdə açılacaq ünvan və onunla bağlı birdəfəlik sirlər.</summary>
public sealed record DriveAuthorizationRequest(string Url, string RedirectUri, string State, string CodeVerifier);

/// <summary>
/// Python `storage/oauth_flow.py` portu — Google Drive razılıq axını (masaüstü tətbiq naxışı).
///
/// <para>
/// <b>Niyə loopback, «kodu kopyala-yapışdır» deyil:</b> Google <c>urn:ietf:wg:oauth:2.0:oob</c>
/// axınını 2022-də QAPADIB — yeni klientlərdə ümumiyyətlə işləmir. Quraşdırılmış tətbiqlər üçün
/// yeganə dəstəklənən yol <c>http://127.0.0.1:{port}</c> üzərinə yönləndirmədir. Port SABİT
/// DEYİL (0 verilir, OS boş port seçir): sabit port seçsəydik, onu tutan başqa proqram
/// bağlantını tamamilə bloklayardı.
/// </para>
///
/// <para>
/// <b>Niyə PKCE, halbuki <c>client_secret</c> də var:</b> masaüstü tətbiqində secret ƏSLİNDƏ
/// sirr deyil — .exe-ni açan onu görür. Müdafiə PKCE-dədir: <c>code_verifier</c> yalnız cari
/// prosesin yaddaşındadır və hər axında yenidən yaradılır, ona görə loopback ünvanını dinləyən
/// yerli zərərli proses kodu tutsa belə onu token-ə dəyişə bilmir. <c>state</c> isə CSRF
/// üçündür.
/// </para>
///
/// <para>
/// <b><c>access_type=offline</c> + <c>prompt=consent</c> niyə məcburidir:</b> bizə
/// <c>refresh_token</c> lazımdır (şəkillər aylarla, istifadəçi olmadan yüklənir). Google onu
/// YALNIZ <c>access_type=offline</c> ilə verir və eyni hesab üçün TƏKRAR razılıqda ümumiyyətlə
/// GÖNDƏRMİR — <c>prompt=consent</c> olmasa hesabı ikinci dəfə qoşmaq «refresh_token gəlmədi»
/// xətası ilə bitərdi.
/// </para>
///
/// <para>
/// <b>Niyə <see cref="WaitForCodeAsync"/> async (Python-dakı <c>poll()</c> deyil):</b> Python
/// GUI sapını dondurmamaq üçün pollinq edirdi; C#-da <c>await</c> onsuz da sapı buraxır, yəni
/// WPF dispatcher-i bloklanmır və ayrıca taymer də lazım deyil.
/// </para>
/// </summary>
public sealed class DriveOAuthFlow : IDisposable
{
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";

    /// <summary>
    /// <c>drive.file</c> — tətbiqin ÖZ yaratdığı fayllar. Bütöv <c>drive</c> scope-u
    /// istifadəçinin BÜTÜN sənədlərinə giriş istəyərdi və Google-un yoxlama prosesindən keçmək
    /// tələb olunardı; sübut şəkilləri üçün bu, həm lazımsız, həm də müştəriyə izah edilə
    /// bilməyən bir səlahiyyət olardı. <c>userinfo.email</c> yalnız qoşulan hesabın ünvanını
    /// göstərmək üçündür.
    /// </summary>
    public static readonly string[] Scopes =
    {
        "https://www.googleapis.com/auth/drive.file",
        "https://www.googleapis.com/auth/userinfo.email",
    };

    /// <summary>Razılıq bu müddətdən çox çəkərsə axın ləğv edilir — açıq qalan lokal port
    /// müddətsiz dinləməməlidir. 5 dəqiqə Google hesabına ilk dəfə daxil olan (2FA, hesab
    /// seçimi) admin üçün az ola bilər, ona görə tənzimlənəndir.</summary>
    public static readonly TimeSpan DefaultFlowTimeout = TimeSpan.FromMinutes(5);

    private const string HtmlOk =
        "<html><head><meta charset='utf-8'><title>KompasOS</title></head>" +
        "<body style='font-family:sans-serif;text-align:center;padding-top:80px'>" +
        "<h2>Hesab qoşuldu</h2><p>Bu səhifəni bağlaya və KompasOS-a qayıda bilərsiniz.</p></body></html>";

    private const string HtmlFail =
        "<html><head><meta charset='utf-8'><title>KompasOS</title></head>" +
        "<body style='font-family:sans-serif;text-align:center;padding-top:80px'>" +
        "<h2>Bağlantı tamamlanmadı</h2><p>KompasOS-a qayıdıb yenidən cəhd edin.</p></body></html>";

    private readonly DriveOAuthClient _oauth;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly ILogger<DriveOAuthFlow> _log;
    private readonly TimeSpan _flowTimeout;

    private HttpListener? _listener;
    private DriveAuthorizationRequest? _request;

    public DriveOAuthFlow(
        DriveOAuthClient oauth,
        ILogger<DriveOAuthFlow> log,
        HttpClient? transport = null,
        TimeSpan? flowTimeout = null)
    {
        _oauth = oauth ?? throw new ArgumentNullException(nameof(oauth));
        _log = log;
        _ownsHttp = transport is null;
        _http = transport ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _flowTimeout = flowTimeout ?? DefaultFlowTimeout;
    }

    /// <summary>Lokal serveri qaldırır və razılıq ünvanını qaytarır.</summary>
    public DriveAuthorizationRequest Start()
    {
        if (_listener is not null)
            throw new DriveOAuthFlowException("Razılıq axını artıq başlayıb");

        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(64));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        var port = FreeLoopbackPort();
        var redirectUri = $"http://127.0.0.1:{port}/";

        var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();
        _listener = listener;

        var query = string.Join("&", new[]
        {
            $"client_id={Uri.EscapeDataString(_oauth.ClientId)}",
            $"redirect_uri={Uri.EscapeDataString(redirectUri.TrimEnd('/'))}",
            "response_type=code",
            $"scope={Uri.EscapeDataString(string.Join(" ", Scopes))}",
            $"code_challenge={challenge}",
            "code_challenge_method=S256",
            $"state={state}",
            // Bax sinif başlığı: `refresh_token` üçün hər ikisi məcburidir.
            "access_type=offline",
            "prompt=consent",
        });

        _request = new DriveAuthorizationRequest($"{AuthEndpoint}?{query}", redirectUri.TrimEnd('/'), state, verifier);
        _log.LogInformation("DRIVE_OAUTH_STARTED redirect_uri={RedirectUri}", _request.RedirectUri);
        return _request;
    }

    /// <summary>
    /// Sistem brauzerini açır — uğursuzluqda <c>false</c>. <b>Bu, fatal DEYİL:</b> ekran ünvanı
    /// mətn kimi göstərir və istifadəçi onu özü aça bilər. Brauzerin açılmaması bağlantını
    /// qeyri-mümkün etməməlidir.
    /// </summary>
    public bool OpenBrowser(DriveAuthorizationRequest request)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(request.Url) { UseShellExecute = true });
            return process is not null;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "DRIVE_OAUTH_BROWSER_FAILED");
            return false;
        }
    }

    /// <summary>
    /// Brauzerin geri qaytardığı kodu gözləyir. Vaxt bitsə və ya istifadəçi RƏDD etsə
    /// <see cref="DriveOAuthFlowException"/> atır — sükutla «hələ gözlə» saymaqdan fərqli olaraq,
    /// istifadəçiyə nə baş verdiyi deyilir.
    /// </summary>
    public async Task<string> WaitForCodeAsync(CancellationToken ct = default)
    {
        var listener = _listener ?? throw new DriveOAuthFlowException("Razılıq axını başlamayıb");
        var expectedState = _request!.State;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_flowTimeout);

        HttpListenerContext context;
        try
        {
            var contextTask = listener.GetContextAsync();
            var completed = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, timeoutCts.Token))
                .ConfigureAwait(false);
            if (completed != contextTask)
            {
                Cancel();
                throw new DriveOAuthFlowException(
                    "Razılıq axını vaxtında tamamlanmadı",
                    "Google razılığı vaxtında tamamlanmadı. Yenidən cəhd edin.");
            }
            context = await contextTask.ConfigureAwait(false);
        }
        catch (HttpListenerException ex)
        {
            Cancel();
            throw new DriveOAuthFlowException($"Lokal dinləyici bağlandı: {ex.Message}");
        }

        var code = context.Request.QueryString["code"] ?? string.Empty;
        var state = context.Request.QueryString["state"] ?? string.Empty;
        var error = context.Request.QueryString["error"] ?? string.Empty;

        var ok = code.Length > 0 && error.Length == 0 && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(expectedState));

        var body = Encoding.UTF8.GetBytes(ok ? HtmlOk : HtmlFail);
        context.Response.StatusCode = 200;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength64 = body.Length;
        await context.Response.OutputStream.WriteAsync(body, ct).ConfigureAwait(false);
        context.Response.Close();

        if (!ok)
        {
            var reason = error.Length > 0 ? error : "state_mismatch";
            Cancel();
            _log.LogWarning("DRIVE_OAUTH_DENIED error={Error}", reason);
            throw new DriveOAuthFlowException(
                $"Razılıq alınmadı: {reason}",
                reason == "access_denied"
                    ? "Google hesabına icazə verilmədi."
                    : "Razılıq cavabı yararsızdır. Yenidən cəhd edin.",
                new Dictionary<string, string> { ["error"] = reason });
        }

        return code;
    }

    /// <summary>Kodu <c>refresh_token</c>-ə dəyişir və hesabın e-poçtunu oxuyur.</summary>
    public async Task<DriveCredentials> ExchangeAsync(string code, CancellationToken ct = default)
    {
        var request = _request ?? throw new DriveOAuthFlowException("Razılıq axını başlamayıb");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _oauth.ClientId,
            ["client_secret"] = _oauth.ClientSecret,
            ["code"] = code,
            ["code_verifier"] = request.CodeVerifier,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = request.RedirectUri,
        });

        using var response = await _http.PostAsync(DriveApiClient.TokenEndpoint, form, ct).ConfigureAwait(false);
        var payload = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            // Cavab MƏTNİ LOGA YAZILMIR — orada token ola bilər (eyni qayda `DriveApiClient`-də).
            _log.LogError("DRIVE_OAUTH_EXCHANGE_FAILED status_code={StatusCode}", (int)response.StatusCode);
            throw new DriveOAuthFlowException(
                $"Kod token-ə dəyişilmədi (HTTP {(int)response.StatusCode})",
                "Google cavabı qəbul etmədi. Yenidən cəhd edin.");
        }

        using var doc = JsonDocument.Parse(payload);
        var refreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            // Bax sinif başlığı: `prompt=consent` olmadan bu hal təkrar qoşulmada baş verir və
            // səbəbi ekranda AÇIQ deyilməlidir.
            throw new DriveOAuthFlowException(
                "Google `refresh_token` göndərmədi",
                "Google uzunmüddətli icazə vermədi. Google hesabınızın təhlükəsizlik ayarlarından " +
                "KompasOS-un girişini ləğv edib yenidən cəhd edin.");
        }

        var accessToken = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        var email = await ReadAccountEmailAsync(accessToken, ct).ConfigureAwait(false);
        Cancel();
        _log.LogWarning("DRIVE_OAUTH_COMPLETED account={Account}", email);
        return new DriveCredentials(refreshToken!, email);
    }

    /// <summary>
    /// Qoşulan hesabın ünvanı — tapılmasa boş sətir. <b>Boş sətir axını DAYANDIRMIR:</b> e-poçt
    /// yalnız GÖSTƏRİŞ üçündür, bağlantı isə <c>refresh_token</c> ilə işləyir. Bunun üçün
    /// qoşulmanı rədd etmək istifadəçini kosmetik səbəbdən bloklamaq olardı.
    /// </summary>
    private async Task<string> ReadAccountEmailAsync(string? accessToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(accessToken)) return string.Empty;
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{DriveApiClient.DriveApiBase}/about?fields={Uri.EscapeDataString("user(emailAddress)")}");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return string.Empty;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return doc.RootElement.TryGetProperty("user", out var user)
                   && user.TryGetProperty("emailAddress", out var email)
                ? email.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            _log.LogWarning("DRIVE_OAUTH_EMAIL_UNAVAILABLE");
            return string.Empty;
        }
    }

    /// <summary>Dinləyicini bağlayır — port sərbəst buraxılır.</summary>
    public void Cancel()
    {
        if (_listener is null) return;
        try { _listener.Stop(); } catch (ObjectDisposedException) { }
        _listener.Close();
        _listener = null;
    }

    public void Dispose()
    {
        Cancel();
        if (_ownsHttp) _http.Dispose();
    }

    /// <summary>OS-dan boş loopback portu istəyir, sonra onu buraxır — <see cref="HttpListener"/>
    /// port 0-ı qəbul etmir, ona görə boş portu əvvəlcədən tapmalıyıq.</summary>
    private static int FreeLoopbackPort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
