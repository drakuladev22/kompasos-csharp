using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>Drive klientinin tənzimlənən hədləri — Root `system_limits` pəncərəsi.</summary>
public sealed record DriveApiOptions
{
    /// <summary>Access token bitməmişdən bu qədər əvvəl yenilənir — sorğunun ORTASINDA
    /// bitməsin deyə.</summary>
    public int TokenRefreshMarginSeconds { get; init; } = 60;

    /// <summary>HTTP taymautu. Mağazanın kanalı (ADSL, mobil modem, korporativ proxy) bu dəyərin
    /// doğru seçimini təyin edir — sabit ədəd zəif kanalda hər sübut şəklinin yüklənməsini
    /// uğursuz edərdi.</summary>
    public double RequestTimeoutSeconds { get; init; } = 60;

    /// <summary>Drive API istifadəçi başına ~100 sorğu/100 saniyə verir; 429/5xx-də eksponensial
    /// gözləmə ilə bu qədər dəfə təkrar cəhd olunur.</summary>
    public int MaxRetries { get; init; } = 4;
}

/// <summary>
/// Python `storage/drive_api.py` portu — Google Drive API v3 üçün minimal klient.
///
/// <para>
/// <b>Niyə <c>Google.Apis.Drive.v3</c> DEYİL:</b> rəsmi kitabxana özü ilə <c>Google.Apis.Core</c>,
/// <c>Google.Apis.Auth</c>, protobuf və daha bir neçə paket gətirir — imzalanmış Windows
/// <c>.exe</c> üçün bu, xeyli artıq yük və genişlənmiş tədarük zənciri səthi deməkdir. Bizə
/// lazım olan cəmi 8 REST çağırışıdır və <c>HttpClient</c> onsuz da BCL-dədir. Python versiyası
/// eyni qərarı eyni əsaslandırma ilə verib (bax `drive_api.py` başlığı) — port müqaviləni
/// təkrarlayır. Qərar dəyişdirilirsə, dəyişiklik <see cref="IDriveApi"/>-nin ARXASINDA qalır və
/// növbə/qovluq/kvota məntiqinə toxunmur.
/// </para>
///
/// <para>
/// <b>Token idarəsi:</b> yalnız <c>refresh_token</c> saxlanılır (DB-də AES-256-GCM ilə şifrəli).
/// Access token yaddaşda, bitmə vaxtı ilə birlikdə keşlənir. Yeniləmə <see cref="SemaphoreSlim"/>
/// ilə seriallaşdırılır — paralel yükləmələr eyni anda beş token sorğusu göndərməsin.
/// </para>
/// </summary>
public sealed class DriveApiClient : IDriveApi, IDisposable
{
    // `noqa`-nın C# qarşılığı yoxdur, lakin qeyd eynidir: bu, URL-dir, sirr DEYİL.
    internal const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    internal const string DriveApiBase = "https://www.googleapis.com/drive/v3";
    internal const string DriveUploadApiBase = "https://www.googleapis.com/upload/drive/v3";
    internal const string FolderMime = "application/vnd.google-apps.folder";

    /// <summary>Təkrar cəhd olunan HTTP statusları. Bunlar HTTP standart kodlarıdır, SİYASƏT
    /// deyil — ona görə konfiqurasiyaya çıxarılmır.</summary>
    private static readonly HashSet<int> RetryStatuses = new() { 429, 500, 502, 503, 504 };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly DriveOAuthClient _oauth;
    private readonly string _refreshToken;
    private readonly DriveApiOptions _options;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);

    private string? _accessToken;
    private long _expiresAtTicks;

    public DriveApiClient(
        DriveOAuthClient oauth,
        string refreshToken,
        ILogger log,
        DriveApiOptions? options = null,
        HttpClient? transport = null)
    {
        _oauth = oauth ?? throw new ArgumentNullException(nameof(oauth));
        _refreshToken = string.IsNullOrWhiteSpace(refreshToken)
            ? throw new ArgumentException("Refresh token boş ola bilməz.", nameof(refreshToken))
            : refreshToken;
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _options = options ?? new DriveApiOptions();
        _ownsHttp = transport is null;
        // Y-37: taymaut PAYLAŞILAN klientin `Timeout` sahəsi ilə qurula BİLMƏZ — o, bütün
        // tenant-lərin bütün çağırışlarına tətbiq olunardı və burada dəyişdirmək başqa
        // alt-sistemlərin sorğularını da kəsərdi. Ona görə taymaut SORĞU BAŞINA linked
        // `CancellationTokenSource` ilə tətbiq olunur (bax `WithTimeout`), öz klientimizdə isə
        // əlavə qat kimi `Timeout` da qoyulur.
        _http = transport ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds),
        };
    }

    /// <summary>
    /// Sorğu başına taymaut. <b>Çağıranın ləğvi ilə taymaut fərqləndirilə bilsin deyə</b>
    /// linked token istifadə olunur: çağıranın <c>ct</c>-si ləğv olunubsa istisna yuxarı
    /// qalxır, taymaut halında isə <see cref="DriveApiException"/>-a çevrilir (aşağıda).
    /// </summary>
    private CancellationTokenSource WithTimeout(CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(_options.RequestTimeoutSeconds));
        return cts;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
        _tokenGate.Dispose();
    }

    // ------------------------------- token ----------------------------------- //

    private async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        var cached = _accessToken;
        if (cached is not null && Stopwatch.GetTimestamp() < Interlocked.Read(ref _expiresAtTicks))
            return cached;

        await _tokenGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            cached = _accessToken;
            if (cached is not null && Stopwatch.GetTimestamp() < Interlocked.Read(ref _expiresAtTicks))
                return cached;

            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = _oauth.ClientId,
                ["client_secret"] = _oauth.ClientSecret,
                ["refresh_token"] = _refreshToken,
                ["grant_type"] = "refresh_token",
            });
            using var tokenCts = WithTimeout(ct);
            using var response = await _http.PostAsync(TokenEndpoint, form, tokenCts.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(tokenCts.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                // Cavab MƏTNİ LOGA YAZILMIR — orada sirr ola bilər. Yalnız status kodu.
                _log.LogError("DRIVE_TOKEN_REFRESH_FAILED status_code={StatusCode}", (int)response.StatusCode);

                // RAZILIQ LƏĞVİ AYRICA TANINIR: Google `invalid_grant` məhz refresh token geri
                // alındıqda qaytarır. Bu, təkrar cəhdlə keçən nasazlıq DEYİL — bağlantı REVOKED
                // işarələnməlidir, əks halda ekran «Aktiv» göstərməyə davam edər.
                if (IsRevokedGrant(body))
                    throw new DriveConsentRevokedException(
                        "Google razılığı geri alınıb (invalid_grant)",
                        new Dictionary<string, string> { ["status_code"] = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) });

                throw new DriveApiException(
                    $"Access token alınmadı (HTTP {(int)response.StatusCode})",
                    "Google Drive bağlantısı bərpa edilməlidir.")
                {
                    StatusCode = (int)response.StatusCode,
                };
            }

            using var doc = JsonDocument.Parse(body);
            var token = doc.RootElement.GetProperty("access_token").GetString()
                        ?? throw new DriveApiException("Google `access_token` göndərmədi");
            var expiresIn = doc.RootElement.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600;

            var lifetime = Math.Max(30, expiresIn - _options.TokenRefreshMarginSeconds);
            Interlocked.Exchange(
                ref _expiresAtTicks,
                Stopwatch.GetTimestamp() + (long)(lifetime * (double)Stopwatch.Frequency));
            _accessToken = token;
            return token;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    /// <summary>
    /// Cavab «razılıq geri alınıb» deyirmi. <b>Gövdə oxuna bilməsə <c>false</c> qaytarılır:</b>
    /// naməlum formatlı cavabı razılıq ləğvi saymaq bağlantını səhvən REVOKED edərdi və
    /// administrator İŞLƏYƏN hesabı yenidən qoşmağa məcbur olardı — yəni səhv istiqamətdə
    /// «təhlükəsiz». Şübhə halında adi <see cref="DriveApiException"/> daha az zərərlidir:
    /// o, təkrar cəhdlə keçir.
    /// </summary>
    private static bool IsRevokedGrant(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("error", out var err)
                   && err.ValueKind == JsonValueKind.String
                   && err.GetString() == DriveConsentRevokedException.OAuthRevokedErrorCode;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void InvalidateToken()
    {
        _accessToken = null;
        Interlocked.Exchange(ref _expiresAtTicks, 0);
    }

    // ------------------------------ sorğu ------------------------------------ //

    /// <summary>Token yeniləmə + 429/5xx üçün eksponensial təkrar cəhd.</summary>
    private async Task<HttpResponseMessage> SendAsync(
        Func<HttpRequestMessage> requestFactory, CancellationToken ct)
    {
        var lastError = "naməlum";
        for (var attempt = 0; attempt < Math.Max(1, _options.MaxRetries); attempt++)
        {
            var token = await GetAccessTokenAsync(ct).ConfigureAwait(false);
            var request = requestFactory();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            HttpResponseMessage response;
            using var attemptCts = WithTimeout(ct);
            try
            {
                response = await _http.SendAsync(request, attemptCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Taymaut — çağıranın ləğvi DEYİL. Cəhd sayılır və növbəti dövrəyə keçilir;
                // bütün cəhdlər tükənsə aşağıdakı `DriveApiException` atılır.
                lastError = $"taymaut ({_options.RequestTimeoutSeconds}s)";
                _log.LogWarning("DRIVE_API_TIMEOUT attempt={Attempt} timeout_seconds={Timeout}",
                    attempt + 1, _options.RequestTimeoutSeconds);
                continue;
            }
            finally
            {
                request.Dispose();
            }

            var status = (int)response.StatusCode;

            if (status == (int)HttpStatusCode.Unauthorized)
            {
                // Token vaxtından əvvəl etibarsız oldu — bir dəfə yenilə və təkrarla.
                response.Dispose();
                InvalidateToken();
                lastError = "401 — token etibarsızdır";
                continue;
            }

            if (RetryStatuses.Contains(status))
            {
                response.Dispose();
                var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                lastError = $"HTTP {status}";
                _log.LogWarning(
                    "DRIVE_API_RETRY status_code={StatusCode} attempt={Attempt} delay_seconds={Delay}",
                    status, attempt + 1, delay.TotalSeconds);
                await Task.Delay(delay, ct).ConfigureAwait(false);
                continue;
            }

            if (status >= 400)
            {
                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                response.Dispose();
                throw BuildError(status, body);
            }

            return response;
        }

        throw new DriveApiException($"Drive API cavab vermədi ({lastError})");
    }

    private static DriveApiException BuildError(int status, string body)
    {
        string reason;
        try
        {
            using var doc = JsonDocument.Parse(body);
            reason = doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object
                     && err.TryGetProperty("message", out var msg)
                ? msg.GetString() ?? Truncate(body)
                : Truncate(body);
        }
        catch (JsonException)
        {
            reason = Truncate(body);
        }

        var ctx = new Dictionary<string, string> { ["status_code"] = status.ToString(CultureInfo.InvariantCulture) };
        if (reason.Contains("quota", StringComparison.OrdinalIgnoreCase)
            || reason.Contains("storage", StringComparison.OrdinalIgnoreCase))
        {
            return new DriveQuotaExceededException($"Drive kvotası: {reason}", ctx) { StatusCode = status };
        }

        return new DriveApiException($"Drive API xətası (HTTP {status}): {reason}", context: ctx) { StatusCode = status };

        static string Truncate(string s) => s.Length > 200 ? s[..200] : s;
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return JsonDocument.Parse(body);
    }

    // ------------------------------ qovluqlar --------------------------------- //

    public async Task<string?> FindFolderAsync(string name, string? parentId, CancellationToken ct = default)
    {
        var escaped = name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
        var q = $"name = '{escaped}' and mimeType = '{FolderMime}' and trashed = false and " +
                (string.IsNullOrEmpty(parentId) ? "'root' in parents" : $"'{parentId}' in parents");

        var url = $"{DriveApiBase}/files?q={Uri.EscapeDataString(q)}&fields={Uri.EscapeDataString("files(id, name)")}&pageSize=1&spaces=drive";
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct).ConfigureAwait(false);
        using var doc = await ReadJsonAsync(response, ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("files", out var files) || files.GetArrayLength() == 0)
            return null;
        return files[0].GetProperty("id").GetString();
    }

    public async Task<string> CreateFolderAsync(string name, string? parentId, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object> { ["name"] = name, ["mimeType"] = FolderMime };
        if (!string.IsNullOrEmpty(parentId)) body["parents"] = new[] { parentId };
        var json = JsonSerializer.Serialize(body);

        using var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, $"{DriveApiBase}/files?fields=id")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            }, ct).ConfigureAwait(false);

        using var doc = await ReadJsonAsync(response, ct).ConfigureAwait(false);
        var folderId = doc.RootElement.GetProperty("id").GetString()!;
        _log.LogInformation("DRIVE_FOLDER_CREATED name={Name} folder_id={FolderId}", name, folderId);
        return folderId;
    }

    public async Task<string> EnsureFolderAsync(string name, string? parentId, CancellationToken ct = default)
    {
        var existing = await FindFolderAsync(name, parentId, ct).ConfigureAwait(false);
        return existing ?? await CreateFolderAsync(name, parentId, ct).ConfigureAwait(false);
    }

    // -------------------------------- fayllar --------------------------------- //

    public async Task<string> UploadFileAsync(
        string fileName, byte[] content, string parentId, string mimeType, CancellationToken ct = default)
    {
        var metadata = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = fileName,
            ["parents"] = new[] { parentId },
        });

        using var response = await SendAsync(
            () =>
            {
                // Multipart məzmun HƏR CƏHDDƏ yenidən qurulur: `HttpContent` bir dəfə oxunandan
                // sonra təkrar göndərilə bilmir və 429 retry-si «stream artıq oxunub» xətası ilə
                // çökərdi — məhz təkrar cəhdin lazım olduğu anda.
                var multipart = new MultipartContent("related");
                var metaPart = new StringContent(metadata, Encoding.UTF8);
                metaPart.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "UTF-8" };
                multipart.Add(metaPart);

                var filePart = new ByteArrayContent(content);
                filePart.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
                multipart.Add(filePart);

                return new HttpRequestMessage(HttpMethod.Post, $"{DriveUploadApiBase}/files?uploadType=multipart&fields=id")
                {
                    Content = multipart,
                };
            }, ct).ConfigureAwait(false);

        using var doc = await ReadJsonAsync(response, ct).ConfigureAwait(false);
        var fileId = doc.RootElement.GetProperty("id").GetString()!;
        _log.LogInformation(
            "DRIVE_FILE_UPLOADED file_id={FileId} bytes={Bytes} parent_id={ParentId}",
            fileId, content.Length, parentId);
        return fileId;
    }

    public async Task<byte[]> DownloadFileAsync(string fileId, CancellationToken ct = default)
    {
        using var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{DriveApiBase}/files/{Uri.EscapeDataString(fileId)}?alt=media"),
            ct).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteFileAsync(string fileId, CancellationToken ct = default)
    {
        try
        {
            using var response = await SendAsync(
                () => new HttpRequestMessage(HttpMethod.Delete, $"{DriveApiBase}/files/{Uri.EscapeDataString(fileId)}"),
                ct).ConfigureAwait(false);
            return true;
        }
        catch (DriveApiException ex) when (ex.StatusCode == (int)HttpStatusCode.NotFound)
        {
            // Artıq yoxdur — məqsədə çatılıb, XƏTA saymırıq.
            return false;
        }
    }

    // ------------------------------- paylaşım --------------------------------- //

    public async Task GrantReaderAsync(string fileId, string email, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["role"] = "reader",
            ["type"] = "user",
            ["emailAddress"] = email,
        });

        // `sendNotificationEmail=false`: bildirişi KompasOS özü göndərir (mövcud bildiriş
        // sistemi ilə, Azərbaycan dilində) — Google-un ingiliscə şablonu işçini çaşdırardı.
        var url = $"{DriveApiBase}/files/{Uri.EscapeDataString(fileId)}/permissions" +
                  "?sendNotificationEmail=false&fields=id";

        using var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            }, ct).ConfigureAwait(false);

        _log.LogInformation("DRIVE_PERMISSION_GRANTED file_id={FileId} role=reader", fileId);
    }

    public async Task<string> GetWebViewLinkAsync(string fileId, CancellationToken ct = default)
    {
        using var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{DriveApiBase}/files/{Uri.EscapeDataString(fileId)}?fields=webViewLink"),
            ct).ConfigureAwait(false);
        using var doc = await ReadJsonAsync(response, ct).ConfigureAwait(false);
        return doc.RootElement.TryGetProperty("webViewLink", out var link) ? link.GetString() ?? string.Empty : string.Empty;
    }

    // -------------------------------- kvota ----------------------------------- //

    public async Task<QuotaStatus> GetQuotaAsync(CancellationToken ct = default)
    {
        using var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{DriveApiBase}/about?fields=storageQuota"), ct).ConfigureAwait(false);
        using var doc = await ReadJsonAsync(response, ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("storageQuota", out var raw))
            return new QuotaStatus(0, null);

        var used = raw.TryGetProperty("usage", out var u) && long.TryParse(u.GetString(), out var usedValue) ? usedValue : 0L;
        long? total = raw.TryGetProperty("limit", out var l) && long.TryParse(l.GetString(), out var totalValue) ? totalValue : null;
        return new QuotaStatus(used, total);
    }

    public async Task<string> GetAccountEmailAsync(CancellationToken ct = default)
    {
        using var response = await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"{DriveApiBase}/about?fields={Uri.EscapeDataString("user(emailAddress)")}"),
            ct).ConfigureAwait(false);
        using var doc = await ReadJsonAsync(response, ct).ConfigureAwait(false);
        return doc.RootElement.TryGetProperty("user", out var user) && user.TryGetProperty("emailAddress", out var email)
            ? email.GetString() ?? string.Empty
            : string.Empty;
    }
}
