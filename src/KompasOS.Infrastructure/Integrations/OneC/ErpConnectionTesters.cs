using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Integrations.OneC;

/// <summary>
/// SPEC bölmə 7 — <see cref="IErpConnectionTester"/> Strategy Pattern seçicisi.
/// <para>
/// <b>Niyə ayrı seçici sinif:</b> <see cref="ErpConnectionUseCase"/> yalnız
/// <see cref="IErpConnectionTester"/>-i tanıyır və <see cref="ErpServer.ConnectorType"/>-a görə
/// strateji seçim burada baş verir — use case DI konteynerinin daxili qurulmasını bilmir.
/// </para>
/// </summary>
public sealed class ErpConnectionTester : IErpConnectionTester
{
    private readonly HttpOneCConnectionTester _http;
    private readonly ComOneCConnectionTester _com;
    private readonly FileExchangeConnectionTester _file;

    public ErpConnectionTester(
        HttpOneCConnectionTester http,
        ComOneCConnectionTester com,
        FileExchangeConnectionTester file)
    {
        _http = http;
        _com = com;
        _file = file;
    }

    public Task<ErpConnectionTestResult> TestAsync(ErpServer draft, CancellationToken ct = default)
    {
        return draft.ConnectorType switch
        {
            ErpConnectorType.Http => _http.TestAsync(draft, ct),
            ErpConnectorType.Com => _com.TestAsync(draft, ct),
            ErpConnectorType.FileExchange => _file.TestAsync(draft, ct),
            _ => Task.FromResult(new ErpConnectionTestResult(
                Ok: false, Message: $"Naməlum connector tipi: {draft.ConnectorType}", Detail: null)),
        };
    }
}

/// <summary>
/// SPEC bölmə 7 — 1C HTTP servisinə (`.svc`) bağlantı testi.
/// <para>
/// <b>Niyə HEAD/POST deyil, GET:</b> 1C HTTP servisi HEAD-a çox vaxt 405 qaytarır və HEAD-in
/// «canlıdır» sübutu olmadığından GET-lə əsas endpoint-i sınayırıq. Cavab statusu 401/403
/// olsa belə server CANLIDIR — parol səhvi bağlantı problemi deyil, autentifikasiya problemidir.
/// </para>
/// </summary>
public sealed class HttpOneCConnectionTester : IErpConnectionTester
{
    /// <summary>
    /// <c>ERP_REQUEST_TIMEOUT_SECONDS</c> oxuna bilmədikdə istifadə olunan dəyər. Əvvəl bu,
    /// koda yazılmış 10 saniyə idi — Y-41: həmin açar canlı bazada VAR idi, heç kim OXUMURDU.
    /// </summary>
    public const double FallbackTimeoutSeconds = 10;

    /// <summary>Tavan: bağlantı testi istifadəçinin GÖZLƏDİYİ əməliyyatdır — Root paneldəki
    /// böyük dəyər sihirbazı dəqiqələrlə dondurmamalıdır.</summary>
    public const double MaxTimeoutSeconds = 120;

    private readonly HttpClient _client;
    private readonly ILogger<HttpOneCConnectionTester> _log;
    private readonly ISystemLimits? _limits;

    /// <summary>
    /// DI konteynerinin standart <c>AddHttpClient()</c> qeydiyyatı ilə uyumludur — UI qatı
    /// <c>services.AddHttpClient()</c> çağırdığından <see cref="HttpClient"/> transient kimi
    /// gəlir. Burada `IHttpClientFactory` istəməyimizin qarşısını almağın səbəbi: Infrastructure
    /// layihəsi `Microsoft.Extensions.Http` paketinə hələ istinad etmir və yalnız bu tester üçün
    /// paket əlavə etmək artıq yükdür.
    /// <para>
    /// <paramref name="limits"/> opsionaldır: qeydiyyatda olmasa test defolt taymautla işləyir
    /// və səbəb loglanır (sükutla köhnə davranışa qayıtmır).
    /// </para>
    /// </summary>
    public HttpOneCConnectionTester(
        HttpClient client, ILogger<HttpOneCConnectionTester> log, ISystemLimits? limits = null)
    {
        _client = client;
        _log = log;
        _limits = limits;
    }

    public async Task<ErpConnectionTestResult> TestAsync(ErpServer draft, CancellationToken ct = default)
    {
        var host = (draft.Host ?? string.Empty).Trim();
        if (host.Length == 0)
            return new ErpConnectionTestResult(false, "Host boşdur.");

        // URL qurma — 1C `http.svc` naxışı: `<host>[:port]/<infobase>/hs/`. Infobase boş qala bilməz
        // (aqreqat `_assert_activatable` bunu tələb edir) — burada bir daha yoxlayırıq.
        if (string.IsNullOrWhiteSpace(draft.Infobase))
            return new ErpConnectionTestResult(false, "Infobase boşdur — HTTP servisinin URL-i qurula bilməz.");

        var scheme = host.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                     host.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? string.Empty : "https://";
        var portPart = draft.Port > 0 ? $":{draft.Port}" : string.Empty;
        var url = $"{scheme}{host}{portPart}/{draft.Infobase.Trim('/')}/";

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return new ErpConnectionTestResult(false, $"URL qurulmadı: {url}");

        var timeout = await ReadTimeoutAsync(draft, ct).ConfigureAwait(false);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Lokal timeout — HttpClient.Timeout `SingletonHttpClient` üçün paylaşılan
            // dəyər olardı və digər çağırışları da qısaldardı; ona görə token-lə məhdudlaşdırırıq.
            // Dəyər `ERP_REQUEST_TIMEOUT_SECONDS`-dan gəlir (Y-41).
            cts.CancelAfter(timeout);
            using var resp = await _client.SendAsync(req, cts.Token).ConfigureAwait(false);
            var status = (int)resp.StatusCode;
            // 401/403 = «serverə çatdıq, autentifikasiya lazımdır» → bağlantı işləyir.
            var isReachable = status < 500;
            var message = isReachable
                ? $"HTTP {status} — server cavab verir."
                : $"HTTP {status} — server daxili xəta qaytardı.";
            return new ErpConnectionTestResult(isReachable, message, resp.ReasonPhrase);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Öz taymautumuz — «server cavab vermir» halının KONKRET adı, ümumi xəta deyil.
            _log.LogWarning("1C HTTP testi taymaut: {Url} ({Timeout}s)", url, timeout.TotalSeconds);
            return new ErpConnectionTestResult(
                false,
                $"Server {timeout.TotalSeconds:0.#} saniyə ərzində cavab vermədi — ünvanı, portu və şəbəkəni yoxlayın.",
                "http-timeout");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "1C HTTP testi uğursuz: {Url}", url);
            return new ErpConnectionTestResult(false, ex.Message, ex.GetType().Name);
        }
    }

    /// <summary>
    /// <c>ERP_REQUEST_TIMEOUT_SECONDS</c> — per-tenant oxunur (serverin öz tenant-i).
    /// Mənasız (≤ 0) və ya həddindən böyük dəyər sıxılır; hər iki hal loglanır.
    /// </summary>
    private async Task<TimeSpan> ReadTimeoutAsync(ErpServer draft, CancellationToken ct)
    {
        if (_limits is null)
        {
            _log.LogInformation(
                "ERP_TIMEOUT_LIMIT_NOT_WIRED — ISystemLimits ötürülməyib, {Fallback}s işlədilir.",
                FallbackTimeoutSeconds);
            return TimeSpan.FromSeconds(FallbackTimeoutSeconds);
        }

        var scope = draft.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(draft.TenantId);
        double seconds;
        try
        {
            seconds = (double)await _limits
                .GetDecimalAsync(scope, SystemLimitKey.ErpRequestTimeoutSeconds, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning("ERP_TIMEOUT_LIMIT_UNREADABLE error={ExType} — {Fallback}s işlədilir.",
                ex.GetType().Name, FallbackTimeoutSeconds);
            return TimeSpan.FromSeconds(FallbackTimeoutSeconds);
        }

        if (seconds <= 0)
        {
            _log.LogWarning("ERP_TIMEOUT_LIMIT_INVALID value={Value} — {Fallback}s işlədilir.",
                seconds, FallbackTimeoutSeconds);
            return TimeSpan.FromSeconds(FallbackTimeoutSeconds);
        }
        if (seconds > MaxTimeoutSeconds)
        {
            _log.LogWarning("ERP_TIMEOUT_LIMIT_CLAMPED requested={Value} applied={Max}", seconds, MaxTimeoutSeconds);
            return TimeSpan.FromSeconds(MaxTimeoutSeconds);
        }
        return TimeSpan.FromSeconds(seconds);
    }
}

/// <summary>
/// SPEC bölmə 7 — 1C COM (Windows COM avtomatlaşdırma) connector testi.
/// Python <c>infrastructure/erp/com_connector.py</c> (<c>_connect</c> + <c>test_connection</c>) portu.
/// <para>
/// <b>Axın (Python ilə eyni, hər addım AYRICA tutulur):</b>
/// platforma yoxlaması → <c>V83.COMConnector</c> COM tipinin tapılması →
/// obyektin yaradılması → <c>Connect(connectionString)</c>. Səbəblər tamamilə
/// fərqli olduğu üçün birləşdirilmir: komponent qeydiyyatdan keçməyib ≠
/// istifadəçi/şifrə səhvdir ≠ baza tapılmadı. Üçünü bir <c>catch</c>-də
/// birləşdirsək, sihirbaz «1C ilə əlaqə qurulmadı» deyər və istifadəçi hansı
/// sahəni düzəldəcəyini bilməz (1c.md tələb 3).
/// </para>
/// <para>
/// <b>Möhtəşəm deqradasiya:</b> heç bir yolda <c>throw</c> edilmir — <c>Ok=false</c>
/// + izahlı mesaj qaytarılır ki, bütün Test axını çökməsin və audit sətri yazılsın.
/// </para>
/// </summary>
public sealed class ComOneCConnectionTester : IErpConnectionTester
{
    private readonly ILogger<ComOneCConnectionTester> _log;

    /// <summary>Python <c>COM_CONNECTOR_PROG_ID</c> ilə eyni.</summary>
    private const string ComConnectorProgId = "V83.COMConnector";

    public ComOneCConnectionTester(ILogger<ComOneCConnectionTester> log) => _log = log;

    public Task<ErpConnectionTestResult> TestAsync(ErpServer draft, CancellationToken ct = default)
        => Task.Run(() => Test(draft), ct);

    private ErpConnectionTestResult Test(ErpServer draft)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new ErpConnectionTestResult(
                Ok: false,
                Message: "COM connector Windows-a xasdır və bu platformada dəstəklənmir.",
                Detail: "OS != Windows");
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        object? connector = null;
        object? connection = null;
        try
        {
            // 1) COM tipini tap — qeydiyyatdan keçməyibsə burada bilinir.
            var comType = Type.GetTypeFromProgID(ComConnectorProgId, throwOnError: false);
            if (comType is null)
            {
                _log.LogWarning("1C COM: '{ProgId}' qeydiyyatdan keçməyib.", ComConnectorProgId);
                return new ErpConnectionTestResult(
                    Ok: false,
                    Message: $"1C-nin COM komponenti («{ComConnectorProgId}») bu kompüterdə " +
                             "qeydiyyatdan keçməyib. 1C platformasını quraşdırın və ya HTTP/OData növünü seçin.",
                    Detail: "com-progid-not-registered");
            }

            // 2) COM obyektini yarat.
            try
            {
                connector = Activator.CreateInstance(comType);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "1C COM obyekti yaradıla bilmədi.");
                return new ErpConnectionTestResult(
                    Ok: false,
                    Message: $"«{ComConnectorProgId}» COM obyekti yaradıla bilmədi. " +
                             "1C platformasının bit dərinliyi (x86/x64) proqramla uyğun olmalıdır.",
                    Detail: $"com-create-failed:{ex.GetType().Name}");
            }

            if (connector is null)
            {
                return new ErpConnectionTestResult(
                    Ok: false,
                    Message: "COM konnektoru yaradılmadı (boş obyekt).",
                    Detail: "com-null-instance");
            }

            // 3) Bağlantı sətri — Python `ComConnectionSettings.connection_string()` ilə eyni.
            //    Dəyərlər dırnaq içindədir: server adında/qovluq yolunda boşluq ola bilər
            //    (`C:\Bazalar\Ticaret Bazasi`) — dırnaqsız sətir həmin halda kəsilərdi.
            var connectionString = BuildConnectionString(draft);

            // 4) Connect — autentifikasiya/baza xətaları burada üzə çıxır.
            try
            {
                connection = comType.InvokeMember(
                    "Connect",
                    System.Reflection.BindingFlags.InvokeMethod,
                    binder: null,
                    target: connector,
                    args: new object[] { connectionString });
            }
            catch (Exception ex)
            {
                var (ok, message, detail) = ClassifyConnectFailure(ex);
                _log.LogWarning(ex, "1C COM Connect nəticəsi: ok={Ok} server={Server} infobase={Infobase}",
                    ok, draft.Host, draft.Infobase);
                return new ErpConnectionTestResult(Ok: ok, Message: message, Detail: detail);
            }

            if (connection is null)
            {
                return new ErpConnectionTestResult(
                    Ok: false,
                    Message: "1C bazasına qoşulmaq mümkün olmadı — baza adını və istifadəçi hüquqlarını yoxlayın.",
                    Detail: "com-empty-connection");
            }

            sw.Stop();
            _log.LogInformation("1C COM bağlantısı uğurludur: server={Server} infobase={Infobase} {Ms}ms",
                draft.Host, draft.Infobase, sw.ElapsedMilliseconds);
            return new ErpConnectionTestResult(
                Ok: true,
                Message: $"Bağlantı uğurludur — 1C bazasına COM üzərindən qoşulundu ({sw.ElapsedMilliseconds} ms).",
                Detail: "com-ok");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "1C COM testi gözlənilməz xəta");
            return new ErpConnectionTestResult(
                Ok: false,
                Message: "COM bağlantı testi zamanı gözlənilməz xəta baş verdi. Log-a baxın.",
                Detail: ex.GetType().Name);
        }
        finally
        {
            // COM RCW-ları mütləq buraxılmalıdır — əks halda 1C prosesi asılı qalır.
            ReleaseCom(connection);
            ReleaseCom(connector);
        }
    }

    /// <summary>
    /// Python <c>ComConnectionSettings.connection_string()</c> portu.
    /// <para>
    /// <b>Şifrə QƏSDƏN boş göndərilir.</b> SEC-016-ya görə <see cref="ErpServer"/> aqreqatı
    /// plain-text sirr daşımır — <see cref="Domain.Security.SecretHandle"/> yalnız maskadır.
    /// Bu, HTTP tester-i ilə eyni memarlıq sərhədidir: orada da kredensial göndərilmir və
    /// <c>401/403</c> «serverə çatdıq» kimi qiymətləndirilir. Burada da autentifikasiya
    /// xətası COM komponentinin qeydiyyatda olduğunu VƏ server/bazanın həll olunduğunu
    /// sübut edir — yəni konfiqurasiya testi məhz bunu yoxlamalıdır.
    /// </para>
    /// </summary>
    private static string BuildConnectionString(ErpServer draft)
    {
        // Fayl rejimi: infobase boşdursa host birbaşa baza qovluğudur.
        var fileMode = string.IsNullOrWhiteSpace(draft.Infobase);
        var head = fileMode
            ? $"File=\"{draft.Host}\""
            : $"Srvr=\"{draft.Host}\";Ref=\"{draft.Infobase}\"";

        return $"{head};Usr=\"{draft.Username}\";Pwd=\"\"";
    }

    /// <summary>
    /// Python <c>_classify()</c> portu — COM xətasını istifadəçinin düzəldə biləcəyi
    /// konkret səbəbə çevirir.
    /// <para>
    /// <b>Autentifikasiya xətası UĞUR sayılır</b> (HTTP tester-in <c>401/403</c> qərarı ilə
    /// eyni): şifrə qəsdən göndərilmir, ona görə «şifrə yanlışdır» cavabı COM komponentinin
    /// qeydiyyatda olduğunu VƏ server/bazanın həll olunduğunu sübut edir — konfiqurasiya
    /// testinin yoxlamalı olduğu məhz budur.
    /// </para>
    /// </summary>
    private static (bool Ok, string Message, string Detail) ClassifyConnectFailure(Exception ex)
    {
        var text = (ex.Message ?? string.Empty).ToLowerInvariant();

        if (text.Contains("password") || text.Contains("пароль")
            || text.Contains("идентификаци") || text.Contains("authentication")
            || text.Contains("пользовател") || text.Contains("user name"))
        {
            return (true,
                "Konfiqurasiya düzgündür — COM komponenti və 1C bazası əlçatandır. " +
                "(Kredensiallar bu testdə yoxlanmır; sinxronizasiya zamanı istifadə olunacaq.)",
                "com-reachable-auth-required");
        }
        if (text.Contains("информационная база") || text.Contains("infobase")
            || text.Contains("не обнаружен") || text.Contains("not found"))
        {
            return (false, "1C bazası tapılmadı — server adını və baza adını (Ref) yoxlayın.",
                "com-infobase-not-found");
        }
        if (text.Contains("сервер") || text.Contains("server") || text.Contains("network")
            || text.Contains("сеть"))
        {
            return (false, "1C serverinə çatmaq mümkün olmadı — şəbəkəni və server adını yoxlayın.",
                "com-server-unreachable");
        }

        return (false, $"1C bazasına qoşulmaq mümkün olmadı: {ex.Message}",
            $"com-connect-failed:{ex.GetType().Name}");
    }

    private static void ReleaseCom(object? comObject)
    {
        if (comObject is null) return;
        try
        {
            if (OperatingSystem.IsWindows() &&
                System.Runtime.InteropServices.Marshal.IsComObject(comObject))
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(comObject);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[ComOneCConnectionTester.ReleaseCom] {ex}");
        }
    }
}

/// <summary>
/// SPEC bölmə 7 — 1C fayl mübadiləsi (paylaşılan qovluq üzərindən) testi.
/// <para>
/// <b>Yazı-oxu sınağı niyə var:</b> qovluğun MOVCUD olması kifayət deyil — real mübadilə
/// ora fayl yazmağı tələb edir. Sadəcə <see cref="Directory.Exists"/> qaytarsaq, read-only
/// share konfiqurasiyası bu qapını sükutla keçib sinxronizasiya vaxtı sərt xəta atardı.
/// Sınaq faylı dərhal silinir.
/// </para>
/// </summary>
public sealed class FileExchangeConnectionTester : IErpConnectionTester
{
    private readonly ILogger<FileExchangeConnectionTester> _log;

    public FileExchangeConnectionTester(ILogger<FileExchangeConnectionTester> log) => _log = log;

    public async Task<ErpConnectionTestResult> TestAsync(ErpServer draft, CancellationToken ct = default)
    {
        var path = (draft.Host ?? string.Empty).Trim();
        if (path.Length == 0)
            return new ErpConnectionTestResult(false, "Mübadilə qovluğu (host) boşdur.");

        if (!Directory.Exists(path))
            return new ErpConnectionTestResult(false, $"Qovluq tapılmadı: {path}");

        // Yazı sınağı: `.kompasos-ping-<guid>` faylı yaradılır, yazılır, silinir. Ada təsadüfi
        // suffiks əlavə edirik ki, iki paralel test bir-birini sındırmasın.
        var probe = Path.Combine(path, $".kompasos-ping-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllTextAsync(probe, "kompasos-erp-probe", ct).ConfigureAwait(false);
            return new ErpConnectionTestResult(true, $"Qovluq mövcuddur və yazıla bilir: {path}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Fayl mübadiləsi sınağı uğursuz: {Path}", path);
            return new ErpConnectionTestResult(false, ex.Message, ex.GetType().Name);
        }
        finally
        {
            try { if (File.Exists(probe)) File.Delete(probe); } catch { /* təmizləmənin özü uğursuzsa əsas nəticəni dəyişməmək. */ }
        }
    }
}
