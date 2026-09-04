using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Integrations.OneC;

/// <summary>
/// FAZA 6 / Y-44 — 1C COM konnektoru (<c>V83.COMConnector</c>).
///
/// <para>
/// <b>Nə üçün lazımdır:</b> fayl rejimindəki (server olmayan) 1C bazalarında OData
/// interfeysi ÜMUMİYYƏTLƏ yoxdur — bağlantının yeganə yolu COM-dur.
/// </para>
///
/// <para>
/// <b>Niyə <c>dynamic</c> və gec bağlama:</b> <c>V83.COMConnector</c> tipi yalnız 1C
/// quraşdırılmış maşında qeydiyyatdadır. Ona compile-time istinad etsəydik, layihə 1C
/// olmayan hər maşında (CI daxil) QURULMAZDI və qalan iki konnektor da əlçatmaz olardı.
/// Gec bağlama ilə yoxluq RUNTIME-da aydın mesaja çevrilir.
/// </para>
///
/// <para>
/// <b>Yalnız Windows.</b> COM Windows-a bağlıdır; digər platformalarda tip qurula bilər,
/// lakin çağırış aydın istisna atır — sükutla boş siyahı QAYTARMIR (o, «satış yoxdur»
/// kimi oxunardı).
/// </para>
///
/// <para>
/// <b>Sorğu 1C-nin öz sorğu dilindədir</b> — COM-da OData yoxdur. Sənəd/rekvizit adları
/// yenə <c>document_mapping_json</c>-dan gəlir, ona görə fərqli konfiqurasiyalar üçün kod
/// dəyişmir.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ComOneCConnector : IOneCConnector
{
    private const string ProgId = "V83.COMConnector";

    private readonly ILogger<ComOneCConnector> _log;

    public ComOneCConnector(ILogger<ComOneCConnector> log)
        => _log = log ?? throw new ArgumentNullException(nameof(log));

    public string TypeCode => "Com";

    public Task<OneCConnectionTest> TestConnectionAsync(
        OneCServerConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var started = Stopwatch.GetTimestamp();

        try
        {
            var (connector, session) = Connect(connection);
            Release(session);
            Release(connector);
            return Task.FromResult(new OneCConnectionTest(
                true, "COM bağlantısı quruldu.", null, ElapsedMs(started)));
        }
        catch (ErpConnectionException ex)
        {
            return Task.FromResult(new OneCConnectionTest(
                false, ex.MessageAz, ex.Message, ElapsedMs(started)));
        }
        catch (ErpAuthenticationException ex)
        {
            return Task.FromResult(new OneCConnectionTest(
                false, "İstifadəçi adı və ya şifrə səhvdir.", ex.Message, ElapsedMs(started)));
        }
    }

    public Task<IReadOnlyList<OneCSaleRecord>> FetchSalesAsync(
        OneCServerConnection connection, SyncCursor cursor, int pageSize, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(cursor);

        var mapping = connection.Mapping;
        object? connector = null;
        object? session = null;

        try
        {
            (connector, session) = Connect(connection);

            // 1C sorğu dili. `>=` (`ge` ekvivalenti) — sərhəd saniyəsindəki sənədlər
            // itməsin deyə; təkrar DB-dəki UNIQUE ilə bloklanır (bax `SyncCursor`).
            var text =
                $"ВЫБРАТЬ ПЕРВЫЕ {pageSize.ToString(CultureInfo.InvariantCulture)}\n" +
                $"  Док.Ссылка КАК DocumentRef,\n" +
                $"  Док.Дата КАК DocumentDate,\n" +
                $"  Док.{mapping.SellerField} КАК SellerCode,\n" +
                $"  Док.{mapping.StoreField} КАК StoreCode,\n" +
                $"  Док.{mapping.AmountField} КАК GrossAmount\n" +
                $"ИЗ Документ.{mapping.EntityName} КАК Док\n" +
                "ГДЕ Док.Проведен = ИСТИНА\n" +
                (cursor.LastDocumentAt is null ? string.Empty : "  И Док.Дата >= &Начало\n") +
                "УПОРЯДОЧИТЬ ПО Док.Дата";

            dynamic query = ((dynamic)session!).NewObject("Запрос");
            query.Текст = text;
            if (cursor.LastDocumentAt is { } from)
                query.УстановитьПараметр("Начало", from.DateTime);

            dynamic selection = query.Выполнить().Выбрать();

            var records = new List<OneCSaleRecord>();
            while (selection.Следующий())
            {
                ct.ThrowIfCancellationRequested();

                var documentId = Convert.ToString(selection.DocumentRef, CultureInfo.InvariantCulture)?.Trim();
                if (string.IsNullOrWhiteSpace(documentId))
                {
                    // ID-siz sənəd təkrar qorunmasını sındırardı — atlanır, GÖRÜNƏN şəkildə.
                    _log.LogWarning(
                        "ERP_DOCUMENT_WITHOUT_ID server={Server} — COM sətri atlandı.",
                        connection.ServerName);
                    continue;
                }

                records.Add(new OneCSaleRecord(
                    DocumentId: documentId!,
                    DocumentAt: new DateTimeOffset(DateTime.SpecifyKind(
                        Convert.ToDateTime(selection.DocumentDate, CultureInfo.InvariantCulture),
                        DateTimeKind.Utc)),
                    SellerCode: OneCFieldReader.OptionalText(
                        Convert.ToString(selection.SellerCode, CultureInfo.InvariantCulture)),
                    SellerName: null,   // COM sorğusunda ad sahəsi ayrıca birləşmə tələb edir
                    StoreCode: OneCFieldReader.RequiredText(
                        Convert.ToString(selection.StoreCode, CultureInfo.InvariantCulture),
                        mapping.StoreField, documentId!),
                    GrossAmount: OneCFieldReader.ToDecimal(
                        Convert.ToString(selection.GrossAmount, CultureInfo.InvariantCulture), documentId!)));
            }

            return Task.FromResult<IReadOnlyList<OneCSaleRecord>>(records);
        }
        catch (Exception ex) when (ex is not ErpConnectionException
                                      and not ErpAuthenticationException
                                      and not ErpProtocolException
                                      and not OperationCanceledException)
        {
            // COM `HRESULT`-ları .NET-də ümumi istisnalara çevrilir — səbəbi burada
            // konkretləşdiririk ki, operator «xəta baş verdi» görməsin.
            throw new ErpConnectionException(
                $"1C COM sorğusu uğursuz oldu ({connection.ServerName}): {ex.Message}", ex);
        }
        finally
        {
            Release(session);
            Release(connector);
        }
    }

    private static (object Connector, object Session) Connect(OneCServerConnection connection)
    {
        var type = Type.GetTypeFromProgID(ProgId);
        if (type is null)
            throw new ErpConnectionException(
                $"«{ProgId}» bu maşında qeydiyyatda deyil — 1C platforması quraşdırılmalıdır " +
                "(COM rejimi yalnız 1C quraşdırılmış maşında işləyir).");

        object? connector;
        try
        {
            connector = Activator.CreateInstance(type);
        }
        catch (Exception ex)
        {
            throw new ErpConnectionException(
                $"«{ProgId}» obyekti yaradıla bilmədi — 1C quraşdırması zədəli ola bilər.", ex);
        }

        if (connector is null)
            throw new ErpConnectionException($"«{ProgId}» obyekti yaradıla bilmədi.");

        // Bağlantı sətri: fayl rejimi (`File=`) və ya server rejimi (`Srvr=;Ref=`).
        // `Host` boşdursa `Infobase` fayl yolu sayılır.
        var connectionString = string.IsNullOrWhiteSpace(connection.Host)
            ? $"File=\"{connection.Infobase}\";Usr=\"{connection.Username}\";Pwd=\"{connection.Password}\";"
            : $"Srvr=\"{connection.Host}\";Ref=\"{connection.Infobase}\";" +
              $"Usr=\"{connection.Username}\";Pwd=\"{connection.Password}\";";

        try
        {
            dynamic session = ((dynamic)connector).Connect(connectionString);
            return (connector, (object)session);
        }
        catch (Exception ex) when (ex.Message.Contains("парол", StringComparison.OrdinalIgnoreCase)
                                   || ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
                                   || ex.Message.Contains("аутентифик", StringComparison.OrdinalIgnoreCase))
        {
            Release(connector);
            throw new ErpAuthenticationException(
                $"1C COM autentifikasiyası rədd edildi: {ex.Message}");
        }
        catch (Exception ex)
        {
            Release(connector);
            throw new ErpConnectionException(
                $"1C bazasına COM ilə qoşulmaq mümkün olmadı ({connection.ServerName}): {ex.Message}", ex);
        }
    }

    /// <summary>
    /// COM obyektini buraxır. <b>Buraxmasaydıq</b> 1C sessiyası server tərəfində açıq
    /// qalar və lisenziya yuvası tutulardı — bir neçə dövrdən sonra «boş lisenziya yoxdur».
    /// </summary>
    private static void Release(object? comObject)
    {
        if (comObject is null) return;
        try
        {
            if (System.Runtime.InteropServices.Marshal.IsComObject(comObject))
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(comObject);
        }
        catch (Exception)
        {
            // Buraxma xətası əsas əməliyyatı POZMAMALIDIR — sənədlər onsuz da gətirilib.
        }
    }

    private static long ElapsedMs(long started)
        => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
