using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Integrations;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Integrations.OneC;

/// <summary>
/// FAZA 6 / Y-44 — 1C fayl mübadiləsi konnektoru (CSV ixracı).
///
/// <para>
/// <b>Nə üçün lazımdır:</b> bir çox 1C quraşdırması OData interfeysini açmır (təhlükəsizlik
/// siyasəti və ya lisenziya). Onlarda mübadilə şəbəkə qovluğuna atılan CSV ilə gedir.
/// </para>
///
/// <para>
/// <b>Fayllar DƏYİŞMƏ VAXTINA görə köhnədən yeniyə oxunur və səhifə dolduqda dayanılır:</b>
/// ilk sinxronizasiyada qovluqda illik arxiv ola bilər. Hamısını bir dəfəyə oxusaydıq
/// yaddaş şişər və dövr saatlarla sürərdi.
/// </para>
///
/// <para>
/// <b>Fayl SİLİNMİR və KÖÇÜRÜLMÜR.</b> Oxu yalnız oxudur: mübadilə qovluğu çox vaxt 1C-nin
/// öz arxividir və onu dəyişmək başqa sistemləri sındıra bilər. Təkrar oxunan sənəd
/// kursor + DB-dəki <c>UNIQUE</c> ilə onsuz da bloklanır.
/// </para>
/// </summary>
public sealed class FileExchangeConnector : IOneCConnector
{
    private readonly ILogger<FileExchangeConnector> _log;

    public FileExchangeConnector(ILogger<FileExchangeConnector> log)
        => _log = log ?? throw new ArgumentNullException(nameof(log));

    public string TypeCode => "File";

    /// <summary>
    /// <c>Host</c> sahəsi bu konnektorda QOVLUQ yoludur — sihirbazda «Server ünvanı»
    /// etiketi fayl rejimində «Mübadilə qovluğu» kimi göstərilir.
    /// </summary>
    private static string FolderOf(OneCServerConnection c) => c.Host;

    /// <summary><c>Infobase</c> sahəsi fayl şablonudur (məs. <c>sales_*.csv</c>).</summary>
    private static string PatternOf(OneCServerConnection c)
        => string.IsNullOrWhiteSpace(c.Infobase) ? "*.csv" : c.Infobase;

    public Task<OneCConnectionTest> TestConnectionAsync(
        OneCServerConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var started = Stopwatch.GetTimestamp();
        var folder = FolderOf(connection);

        try
        {
            if (!Directory.Exists(folder))
                return Task.FromResult(new OneCConnectionTest(false,
                    $"«{folder}» qovluğu tapılmadı.", null, ElapsedMs(started)));

            var files = Directory.EnumerateFiles(folder, PatternOf(connection)).Take(1).ToList();
            if (files.Count == 0)
                // Qovluq var, fayl yoxdur — bu XƏTA DEYİL, lakin sükutla «uğurlu» demək də
                // operatoru yanıldardı: şablon səhv ola bilər.
                return Task.FromResult(new OneCConnectionTest(true,
                    $"Qovluq oxunur, lakin «{PatternOf(connection)}» şablonuna uyğun fayl yoxdur.",
                    null, ElapsedMs(started)));

            return Task.FromResult(new OneCConnectionTest(true,
                "Qovluq oxunur, fayllar tapıldı.", null, ElapsedMs(started)));
        }
        catch (UnauthorizedAccessException ex)
        {
            return Task.FromResult(new OneCConnectionTest(false,
                $"«{folder}» qovluğunu oxumaq icazəsi yoxdur.", ex.Message, ElapsedMs(started)));
        }
        catch (IOException ex)
        {
            return Task.FromResult(new OneCConnectionTest(false,
                $"«{folder}» qovluğu oxunmadı.", ex.Message, ElapsedMs(started)));
        }
    }

    public Task<IReadOnlyList<OneCSaleRecord>> FetchSalesAsync(
        OneCServerConnection connection, SyncCursor cursor, int pageSize, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(cursor);

        var folder = FolderOf(connection);
        if (!Directory.Exists(folder))
            throw new ErpConnectionException($"«{folder}» mübadilə qovluğu tapılmadı.");

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(folder, PatternOf(connection))
                .OrderBy(File.GetLastWriteTimeUtc)
                .ToList();
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ErpConnectionException(
                $"«{folder}» qovluğunu oxumaq icazəsi yoxdur.", ex);
        }

        var records = new List<OneCSaleRecord>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (records.Count >= pageSize) break;

            foreach (var record in ReadFile(file, connection))
            {
                records.Add(record);
                if (records.Count >= pageSize) break;
            }
        }

        // Sıralama sənəd VAXTINA görədir: fayl dəyişmə vaxtı sənəd vaxtı ilə eyni deyil
        // (bir fayl bir neçə günün sənədini daşıya bilər) və kursor sənəd vaxtı ilə irəliləyir.
        records.Sort((x, y) => x.DocumentAt.CompareTo(y.DocumentAt));
        return Task.FromResult<IReadOnlyList<OneCSaleRecord>>(records);
    }

    private IEnumerable<OneCSaleRecord> ReadFile(string path, OneCServerConnection connection)
    {
        var mapping = connection.Mapping;
        var fileName = Path.GetFileName(path);

        string[] lines;
        try
        {
            // Kodlaşdırma AVTOMATİK aşkarlanır (BOM), yoxdursa UTF-8. 1C-nin köhnə ixracı
            // windows-1251 ola bilər — o halda oxu simvol pozuntusu verir, lakin sətir
            // strukturunu saxlayır və səbəb aşağıdakı sahə xətasında görünür.
            lines = File.ReadAllLines(path, Encoding.UTF8);
        }
        catch (IOException ex)
        {
            throw new ErpConnectionException($"«{fileName}» faylı oxuna bilmədi.", ex);
        }

        if (lines.Length < 2) yield break;   // yalnız başlıq (və ya boş)

        var delimiter = DetectDelimiter(lines[0]);
        var header = SplitCsv(lines[0], delimiter);

        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;

            var cells = SplitCsv(lines[i], delimiter);
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var c = 0; c < header.Length && c < cells.Length; c++)
                row[header[c].Trim()] = cells[c];

            // Sənəd ID sütunu YOXDURSA fayl adı + sətir nömrəsindən sabit açar qurulur.
            // Təsadüfi ID vermək olmazdı: hər oxuda yeni ID yaranar və idempotentlik
            // (UNIQUE) İŞLƏMƏZDİ — eyni satış hər dövrdə təkrar xal qazandırardı.
            var documentId = row.TryGetValue(mapping.DocumentIdField, out var id) && !string.IsNullOrWhiteSpace(id)
                ? id.Trim()
                : $"{fileName}#{i}";

            yield return new OneCSaleRecord(
                DocumentId: documentId,
                DocumentAt: OneCFieldReader.ToDateTime(
                    Get(row, mapping.DateField), documentId, mapping.DateFormats),
                SellerCode: OneCFieldReader.OptionalText(Get(row, mapping.SellerField)),
                SellerName: mapping.SellerNameField is null
                    ? null
                    : OneCFieldReader.OptionalText(Get(row, mapping.SellerNameField)),
                StoreCode: OneCFieldReader.RequiredText(
                    Get(row, mapping.StoreField), mapping.StoreField, documentId),
                GrossAmount: OneCFieldReader.ToDecimal(Get(row, mapping.AmountField), documentId));
        }
    }

    private static string? Get(IReadOnlyDictionary<string, string> row, string column)
        => row.TryGetValue(column, out var value) ? value : null;

    /// <summary>
    /// Ayırıcını başlıq sətrindən tapır. 1C ixracı regional parametrə görə <c>;</c> və ya
    /// <c>,</c> yazır — səhv ayırıcı bütün sətri TƏK sütuna çevirər və «sahə boşdur» xətası
    /// verərdi, halbuki fayl tam düzgündür.
    /// </summary>
    internal static char DetectDelimiter(string headerLine)
    {
        var semicolons = headerLine.Count(c => c == ';');
        var commas = headerLine.Count(c => c == ',');
        var tabs = headerLine.Count(c => c == '\t');

        if (tabs > semicolons && tabs > commas) return '\t';
        return semicolons >= commas ? ';' : ',';
    }

    /// <summary>
    /// CSV sətrini bölür — dırnaq içindəki ayırıcıya toxunmur.
    /// <para>
    /// Sadə <c>Split</c> «Əliyev, Elvin» kimi dırnaqlanmış adı iki sütuna parçalayardı və
    /// bütün sonrakı sütunlar sürüşərdi (məbləğ tarixin yerinə düşərdi).
    /// </para>
    /// </summary>
    internal static string[] SplitCsv(string line, char delimiter)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                // İkiqat dırnaq = qaçırılmış dırnaq simvolu.
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (ch == delimiter && !inQuotes)
            {
                cells.Add(current.ToString());
                current.Clear();
            }
            else current.Append(ch);
        }

        cells.Add(current.ToString());
        return cells.Select(c => c.Trim()).ToArray();
    }

    private static long ElapsedMs(long started)
        => (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
