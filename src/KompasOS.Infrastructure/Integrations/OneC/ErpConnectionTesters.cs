using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Erp;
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
    private readonly HttpClient _client;
    private readonly ILogger<HttpOneCConnectionTester> _log;

    /// <summary>
    /// DI konteynerinin standart <c>AddHttpClient()</c> qeydiyyatı ilə uyumludur — UI qatı
    /// <c>services.AddHttpClient()</c> çağırdığından <see cref="HttpClient"/> transient kimi
    /// gəlir. Burada `IHttpClientFactory` istəməyimizin qarşısını almağın səbəbi: Infrastructure
    /// layihəsi `Microsoft.Extensions.Http` paketinə hələ istinad etmir və yalnız bu tester üçün
    /// paket əlavə etmək artıq yükdür.
    /// </summary>
    public HttpOneCConnectionTester(HttpClient client, ILogger<HttpOneCConnectionTester> log)
    {
        _client = client;
        _log = log;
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

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // 10 saniyəlik lokal timeout — HttpClient.Timeout `SingletonHttpClient` üçün paylaşılan
            // dəyər olardı və digər çağırışları da qısaldardı; ona görə token-lə məhdudlaşdırırıq.
            cts.CancelAfter(TimeSpan.FromSeconds(10));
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
        catch (Exception ex)
        {
            _log.LogWarning(ex, "1C HTTP testi uğursuz: {Url}", url);
            return new ErpConnectionTestResult(false, ex.Message, ex.GetType().Name);
        }
    }
}

/// <summary>
/// SPEC bölmə 7 — 1C COM (Windows COM avtomatlaşdırma) connector testi.
/// <para>
/// <b>Skelet, deqradasiya ilə (ONNX naxışı):</b> COM interop-u sonrakı iterasiyada
/// (V8.Application.Connect). Hazırda platforma yoxlaması edir və <see cref="NotSupportedException"/>
/// atan Deyıl — «Windows-a xas» mesajı ilə <c>Ok=false</c> qaytarır ki, use case audit-i qeydə
/// alsın və istifadəçi hansı əskikliyi olduğunu görsün. `throw` etsək bütün Test axını çökərdi.
/// </para>
/// </summary>
public sealed class ComOneCConnectionTester : IErpConnectionTester
{
    private readonly ILogger<ComOneCConnectionTester> _log;

    public ComOneCConnectionTester(ILogger<ComOneCConnectionTester> log) => _log = log;

    public Task<ErpConnectionTestResult> TestAsync(ErpServer draft, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Task.FromResult(new ErpConnectionTestResult(
                Ok: false,
                Message: "COM connector Windows-a xasdır və bu platformada dəstəklənmir.",
                Detail: "OS != Windows"));
        }

        // TODO — COM avtomatlaşdırma pipeline-ı (V8.ComConnector) gələcək iterasiyada;
        // hardware/lisenziya asılılığı olduğu üçün ONNX ilə eyni «gözlənilir» mövqeyində.
        // «Möhtəşəm deqradasiya» — Ok=false + izahlı mesaj, exception yox.
        _log.LogInformation("1C COM tester çağırıldı ({Host}) — hələ tam impl deyil.", draft.Host);
        return Task.FromResult(new ErpConnectionTestResult(
            Ok: false,
            Message: "COM connector-un tam impl-i gələcək iterasiyada gəlir.",
            Detail: "not-implemented"));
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
