using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Integrations;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Integrations.OneC;

/// <summary>
/// FAZA 6 / Y-44 — 1C:Enterprise 8.3 OData (HTTP) konnektoru.
///
/// <para>
/// <b>Nə sınmışdı:</b> bu sinif bir log yazıb <c>Task.CompletedTask</c> qaytarırdı — «1C
/// sinxron başladı» yazılır, HEÇ NƏ baş vermirdi. İndi sənədlər ƏSLİNDƏ gətirilir.
/// </para>
///
/// <para>
/// <b>Niyə yalnız <c>Posted eq true</c>:</b> 1C-də sənəd yazıla bilər, amma «keçirilmiş»
/// olmaya bilər — yəni uçota düşməyib, hələ layihədir. Keçirilməmiş sənədə görə işçiyə
/// satış xalı vermək, sonra sənəd silinəndə xalı geri almaq lazım gələrdi; xal etirazı
/// mexanizmi bunun üçün nəzərdə tutulmayıb. Filtr MƏNBƏDƏ tətbiq olunur.
/// </para>
///
/// <para>
/// <b>Retry siyasəti:</b> 5xx və 429 üçün eksponensial gözləmə ilə təkrar; 401/403 üçün
/// təkrar YOXDUR — credential dəyişmir və 1C ardıcıl uğursuz girişlərdə istifadəçini
/// BLOKLAYA bilər, yəni təkrar cəhd vəziyyəti pisləşdirər.
/// </para>
/// </summary>
public sealed class HttpOneCConnector : IOneCConnector, IDisposable
{
    /// <summary>1C OData-nın sabit yolu — konfiqurasiyadan asılı DEYİL.</summary>
    public const string ODataPath = "odata/standard.odata";

    private static readonly HttpStatusCode[] RetryStatuses =
    {
        HttpStatusCode.RequestTimeout,
        HttpStatusCode.TooManyRequests,
        HttpStatusCode.InternalServerError,
        HttpStatusCode.BadGateway,
        HttpStatusCode.ServiceUnavailable,
        HttpStatusCode.GatewayTimeout,
    };

    private const int MaxRetries = 3;

    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly ILogger<HttpOneCConnector> _log;

    public HttpOneCConnector(ILogger<HttpOneCConnector> log, HttpClient? http = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _ownsClient = http is null;
    }

    public string TypeCode => "Http";

    public async Task<OneCConnectionTest> TestConnectionAsync(
        OneCServerConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var started = Stopwatch.GetTimestamp();

        try
        {
            // BİR sətir istənir: test bağlantını yoxlayır, məlumat çəkmir.
            var query = new Dictionary<string, string>
            {
                ["$top"] = "1",
                ["$format"] = "json",
                ["$select"] = connection.Mapping.SelectedFields(),
            };
            await RequestAsync(connection, connection.Mapping.EntityName, query, ct).ConfigureAwait(false);

            return new OneCConnectionTest(true, "Bağlantı uğurludur.", null, ElapsedMs(started));
        }
        catch (ErpAuthenticationException ex)
        {
            return new OneCConnectionTest(false,
                "İstifadəçi adı və ya şifrə səhvdir.", ex.Message, ElapsedMs(started));
        }
        catch (ErpConnectionException ex)
        {
            return new OneCConnectionTest(false, ex.MessageAz, ex.Message, ElapsedMs(started));
        }
        catch (ErpProtocolException ex)
        {
            return new OneCConnectionTest(false,
                "Server cavab verdi, lakin sənəd/rekvizit adları uyğun gəlmir — sənəd " +
                "xəritələməsini yoxlayın.", ex.Message, ElapsedMs(started));
        }
    }

    public async Task<IReadOnlyList<OneCSaleRecord>> FetchSalesAsync(
        OneCServerConnection connection, SyncCursor cursor, int pageSize, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(cursor);

        var mapping = connection.Mapping;
        var filters = new List<string> { "Posted eq true" };

        // `ge` (>=) — `gt` DEYİL: sərhəd saniyəsindəki sənədlər itməsin (bax `SyncCursor`).
        // Təkrar gələn sənəd DB-dəki UNIQUE ilə onsuz da bloklanır.
        if (cursor.LastDocumentAt is { } last)
            filters.Add($"{mapping.DateField} ge datetime'{ODataDateTime(last)}'");

        var query = new Dictionary<string, string>
        {
            ["$format"] = "json",
            ["$top"] = pageSize.ToString(CultureInfo.InvariantCulture),
            ["$orderby"] = $"{mapping.DateField} asc",
            ["$select"] = mapping.SelectedFields(),
            ["$filter"] = string.Join(" and ", filters),
        };

        using var payload = await RequestAsync(connection, mapping.EntityName, query, ct).ConfigureAwait(false);

        if (!payload.RootElement.TryGetProperty("value", out var rows) ||
            rows.ValueKind != JsonValueKind.Array)
            throw new ErpProtocolException(
                "1C cavabında `value` massivi yoxdur — sorğu OData sənədinə düşmədi.");

        var records = new List<OneCSaleRecord>(rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            var record = ToRecord(row, mapping, connection);
            if (record is not null) records.Add(record);
        }
        return records;
    }

    private OneCSaleRecord? ToRecord(
        JsonElement row, OneCDocumentMapping mapping, OneCServerConnection connection)
    {
        var documentId = Text(row, mapping.DocumentIdField);
        if (string.IsNullOrWhiteSpace(documentId))
        {
            // Sənəd ID-siz gəlirsə emal etmək TƏHLÜKƏLİDİR: təkrar qorunması
            // (`UNIQUE (server_id, one_c_document_id)`) işləməzdi və eyni satış iki dəfə
            // xal qazandırardı. Atlanır, lakin GÖRÜNƏN şəkildə.
            _log.LogWarning(
                "ERP_DOCUMENT_WITHOUT_ID server={Server} entity={Entity} — sənəd atlandı.",
                connection.ServerName, mapping.EntityName);
            return null;
        }

        return new OneCSaleRecord(
            DocumentId: documentId!,
            DocumentAt: OneCFieldReader.ToDateTime(Text(row, mapping.DateField), documentId!),
            SellerCode: OneCFieldReader.OptionalText(Text(row, mapping.SellerField)),
            SellerName: mapping.SellerNameField is null
                ? null
                : OneCFieldReader.OptionalText(Text(row, mapping.SellerNameField)),
            StoreCode: OneCFieldReader.RequiredText(
                Text(row, mapping.StoreField), mapping.StoreField, documentId!),
            GrossAmount: OneCFieldReader.ToDecimal(Text(row, mapping.AmountField), documentId!));
    }

    private static string? Text(JsonElement row, string property)
    {
        if (!row.TryGetProperty(property, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => value.GetRawText(),
        };
    }

    private async Task<JsonDocument> RequestAsync(
        OneCServerConnection connection, string entity, IReadOnlyDictionary<string, string> query,
        CancellationToken ct)
    {
        var url = BuildUrl(connection, entity, query);
        var lastError = string.Empty;

        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            HttpResponseMessage response;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(
                    $"{connection.Username}:{connection.Password}")));

            try
            {
                response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new ErpConnectionException(
                    $"1C serveri vaxtında cavab vermədi ({connection.Host}).", ex);
            }
            catch (HttpRequestException ex)
            {
                throw new ErpConnectionException(
                    $"1C serverinə qoşulmaq mümkün olmadı ({connection.Host}).", ex);
            }

            using (response)
            {
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    // Təkrar cəhd MƏNASIZDIR — credential dəyişmir. Üstəlik 1C ardıcıl
                    // uğursuz girişlərdə istifadəçini bloklaya bilər.
                    throw new ErpAuthenticationException(
                        $"1C autentifikasiyası rədd edildi (HTTP {(int)response.StatusCode}).");

                if (RetryStatuses.Contains(response.StatusCode) && attempt < MaxRetries - 1)
                {
                    lastError = $"HTTP {(int)response.StatusCode}";
                    var delay = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                    _log.LogWarning(
                        "ERP_REQUEST_RETRY server={Server} status={Status} attempt={Attempt} delay={Delay}",
                        connection.ServerName, (int)response.StatusCode, attempt + 1, delay);
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                    throw new ErpConnectionException(
                        $"1C sorğusu uğursuz oldu (HTTP {(int)response.StatusCode}).");

                var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                try
                {
                    return JsonDocument.Parse(body);
                }
                catch (JsonException ex)
                {
                    // 1C xəta səhifəsini HTML kimi qaytara bilər — «JSON deyil» mesajı
                    // operatoru heç yerə aparmır, ona görə səbəb açıq yazılır.
                    throw new ErpProtocolException(
                        "1C cavabı JSON deyil — OData interfeysi aktivdirmi? " + ex.Message);
                }
            }
        }

        throw new ErpConnectionException(
            $"1C serveri {MaxRetries} cəhddən sonra cavab vermədi ({lastError}).");
    }

    internal static string BuildUrl(
        OneCServerConnection connection, string entity, IReadOnlyDictionary<string, string> query)
    {
        var scheme = connection.UseHttps ? "https" : "http";
        var infobase = Uri.EscapeDataString(connection.Infobase);
        var builder = new StringBuilder(
            $"{scheme}://{connection.Host}:{connection.Port}/{infobase}/{ODataPath}");

        if (!string.IsNullOrWhiteSpace(entity)) builder.Append('/').Append(entity);

        if (query.Count > 0)
        {
            builder.Append('?');
            builder.Append(string.Join('&', query.Select(kv =>
                $"{HttpUtility.UrlEncode(kv.Key)}={HttpUtility.UrlEncode(kv.Value)}")));
        }

        return builder.ToString();
    }

    /// <summary>
    /// 1C OData v3 <c>datetime'…'</c> literalı — SAAT QURŞAĞI OLMADAN.
    /// <para>
    /// 1C sənəd tarixlərini server saatı ilə, qurşaq məlumatı olmadan saxlayır. UTC-yə
    /// çevrilmiş dəyər göndərsək sərhəd sənədləri SÜRÜŞƏRDİ, ona görə kursor da server
    /// saatı ilə saxlanılır və olduğu kimi qaytarılır.
    /// </para>
    /// </summary>
    internal static string ODataDateTime(DateTimeOffset moment)
        => moment.DateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    private static long ElapsedMs(long started)
        => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
    }
}

/// <summary>Şəbəkə/əlçatanlıq xətası — TƏKRAR cəhd mənalıdır.</summary>
public sealed class ErpConnectionException : Exception
{
    public ErpConnectionException(string messageAz, Exception? inner = null)
        : base(messageAz, inner) => MessageAz = messageAz;

    /// <summary>Operatora göstərilən səbəb — ümumi «xəta baş verdi» DEYİL.</summary>
    public string MessageAz { get; }
}

/// <summary>
/// Autentifikasiya rədd edildi — təkrar cəhd MƏNASIZDIR və zərərlidir
/// (1C ardıcıl uğursuz girişlərdə istifadəçini bloklaya bilər).
/// </summary>
public sealed class ErpAuthenticationException : Exception
{
    public ErpAuthenticationException(string message) : base(message) { }
}
