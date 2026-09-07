using KompasOS.Core.Domain.ValueObjects;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;

namespace KompasOS.Infrastructure.Reporting;

/// <summary>
/// <see cref="IMonthlyReportWriter"/>-in ClosedXML implementasiyası — Python
/// <c>ExcelReportWriter</c>-in sütun-sütun köçürməsi.
///
/// <para>
/// <b>NİYƏ AYRI SİNİF, <see cref="ClosedXmlReportExporter"/> GENİŞLƏNDİRİLMİR:</b>
/// o, reflection ilə İXTİYARİ <c>T</c>-nin property adlarını sütun kimi yazır — sütun
/// başlıqları KOD ADLARIDIR (<c>TotalFineAmount</c>), sırası isə property sırasıdır.
/// Aylıq hesabat isə hüquqi sənəddir: başlıq mətni, sütun SIRASI və pul formatının
/// bağlı olduğu hərflər (D, G) MÜQAVİLƏDİR — property adını dəyişən bir refactor
/// mühasibin <c>SUM(G:G)</c> düsturunu sükutla sındıra bilməz.
/// </para>
/// </summary>
public sealed class ClosedXmlMonthlyReportWriter : IMonthlyReportWriter
{
    /// <summary>Hər iki faylın SONUNCU «əsas» sütunu. Ayrıca sabitdir ki, iki başlıq
    /// siyahısında mətn fərqlənməsin («Qeyd» ↔ «Qeydlər» kimi sürüşmə auditdə
    /// çaşqınlıq yaradardı) — Python <c>NOTE_HEADER</c> ilə eyni.</summary>
    public const string NoteHeader = "Qeyd";

    /// <summary>FAYL 1 sütunları — bölmə 6-dakı ardıcıllıqla.</summary>
    public static readonly string[] AttendanceHeaders =
    {
        "İşçi ID", "Ad Soyad", "Mağaza", "Vəzifə",
        "Norma İş Günləri", "Faktiki İşlənilən Gün Sayı", "Off-Day Sayı", "İcazəsiz Qayıb",
        NoteHeader,
    };

    /// <summary>
    /// FAYL 2 sütunları. İLK DOQQUZU Python ilə HƏRF-HƏRF EYNİDİR və sırası
    /// DƏYİŞDİRİLMƏZDİR — pul formatı D və G hərflərinə bağlıdır, mühasibin hazır
    /// düsturları və 1C idxal şablonları həmin hərfləri gözləyir.
    /// <para>
    /// Sahibkar payı üç sütunu (J, K, L) SONA əlavə edilib. Ortaya salınsaydı mövcud
    /// hər şey bir sütun sürüşərdi və heç bir xəta verilmədən köhnə düsturlar səhv
    /// sütunu cəmləməyə başlayardı.
    /// </para>
    /// </summary>
    public static readonly string[] BonusPenaltyHeaders =
    {
        "İşçi ID",                                      // A
        "Ad Soyad",                                     // B
        "Mağaza",                                       // C
        "Brutto Satış Məbləği",                         // D  ← pul
        "Qazanılan Satış Xalları",                      // E
        "Təsdiqlənmiş Cərimə Sayı",                     // F
        "Premiyadan Tutulacaq Yekun Cərimə Məbləği",    // G  ← pul (TAM məbləğ)
        "Etiraz Pəncərəsi",                             // H
        NoteHeader,                                     // I
        "Sahibkar Payı (%)",                            // J
        "Sahibkar Payına Köçən Məbləğ",                 // K  ← pul
        "Qalan Məbləğ",                                 // L  ← pul
    };

    /// <summary>
    /// Pul sütununun format maskası. Valyuta <see cref="CurrencyDisplay"/>-dan gəlir (#77) —
    /// əvvəl maskada sabit «AZN» vardı və hesabat ekranın göstərdiyi valyutadan fərqlənə
    /// bilərdi.
    ///
    /// <para>
    /// <b>Dəyər hələ də MASKADADIR, mətndə yox:</b> xanaya «12.50 AZN» sətri yazılsaydı
    /// Excel-in <c>SUM()</c> funksiyası sükutla sıfır qaytarardı.
    /// </para>
    /// </summary>
    private static string MoneyFormat => "#,##0.00\" " + CurrencyDisplay.Code + "\"";
    private const string PercentFormat = "0.##\"%\"";
    private const string HeaderFillHex = "#0B1D3A";
    private const double MinColumnWidth = 12d;
    private const double MaxColumnWidth = 46d;

    /// <summary>Altlıq bloku = boş sətir + izah sətri. Avtofiltr aralığından KƏNARDA
    /// qalmalıdır, əks halda süzgəc izah sətrini də gizlədə bilər.</summary>
    private const int FooterRowCount = 2;

    public string AttendanceFileName(ReportRange period) => $"Davamiyyet_{period.Key}.xlsx";
    public string BonusPenaltyFileName(ReportRange period) => $"Premiya_Cerime_{period.Key}.xlsx";

    // ───────────────────────────── FAYL 1 ─────────────────────────────

    public Task<byte[]> WriteAttendanceAsync(
        IReadOnlyList<MonthlyAttendanceRow> rows,
        ReportRange period,
        IReadOnlyDictionary<Guid, string>? notes = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Davamiyyət");
        WriteHeaders(ws, AttendanceHeaders);

        var r = 2;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            ws.Cell(r, 1).Value = row.EmployeeId.ToString();
            ws.Cell(r, 2).Value = Text(row.FullName);
            ws.Cell(r, 3).Value = Text(row.StoreName);
            ws.Cell(r, 4).Value = Text(row.PositionName);
            ws.Cell(r, 5).Value = row.NormWorkDays;
            ws.Cell(r, 6).Value = row.ActualWorkedDays;
            ws.Cell(r, 7).Value = row.OffDays;
            ws.Cell(r, 8).Value = row.UnauthorizedAbsences;
            ws.Cell(r, 9).Value = Text(NoteFor(notes, row.EmployeeId));
            r++;
        }

        AddPeriodNote(ws, AttendanceHeaders.Length,
            $"{period.LabelAz} — yalnız fiks maaş uçotu üçün. Cərimə məlumatı bu faylda YOXDUR.");
        Finalize(ws, AttendanceHeaders.Length);
        return Task.FromResult(ToBytes(wb));
    }

    // ───────────────────────────── FAYL 2 ─────────────────────────────

    public Task<byte[]> WriteBonusPenaltyAsync(
        BonusPenaltySelection selection,
        ReportRange period,
        IReadOnlyDictionary<Guid, string>? notes = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Premiya və Cərimə");
        WriteHeaders(ws, BonusPenaltyHeaders);

        var r = 2;
        foreach (var row in selection.Rows)
        {
            ct.ThrowIfCancellationRequested();
            ws.Cell(r, 1).Value = row.EmployeeId.ToString();
            ws.Cell(r, 2).Value = Text(row.FullName);
            ws.Cell(r, 3).Value = Text(row.StoreName);
            ws.Cell(r, 4).Value = row.GrossSales;
            ws.Cell(r, 5).Value = row.EarnedPoints;
            ws.Cell(r, 6).Value = row.ConfirmedFineCount;
            ws.Cell(r, 7).Value = row.TotalFineAmount;
            // Python ilə eyni mətn: açıq pəncərə varsa neçəsinin gözlədiyi YAZILIR —
            // «Açıq» tək sözü mühasibə neçə cərimənin gələcək aya keçdiyini demirdi.
            //
            // MÜBAHİSƏLİ sətir ayrıca yazılır: əvvəl `HasDeferredFines` false olduğu üçün
            // etirazı qərarsız qalmış cərimə daşıyan işçiyə «Bağlı» yazılırdı — yəni fayl
            // mühasibə YALAN deyirdi.
            ws.Cell(r, 8).Value = row.HasDeferredFines
                ? $"{row.OpenAppealCount} cərimə gözləyir"
                : row.HasDisputedFines
                    ? $"{row.DisputedFineCount} etiraz qərar gözləyir"
                    : "Bağlı";
            ws.Cell(r, 9).Value = Text(NoteFor(notes, row.EmployeeId));
            ws.Cell(r, 10).Value = row.OwnerSharePercent;
            ws.Cell(r, 11).Value = row.OwnerShareAmount;
            ws.Cell(r, 12).Value = row.RemainderAmount;
            r++;
        }

        var lastDataRow = r - 1;
        if (lastDataRow >= 2)
        {
            // Pul sütunları: D (brutto satış), G (TAM cərimə), K (sahibkar payı), L (qalıq).
            foreach (var column in new[] { 4, 7, 11, 12 })
                ws.Range(2, column, lastDataRow, column).Style.NumberFormat.Format = MoneyFormat;
            ws.Range(2, 10, lastDataRow, 10).Style.NumberFormat.Format = PercentFormat;
        }

        AddPeriodNote(ws, BonusPenaltyHeaders.Length, BuildBonusPenaltyNote(selection, period));
        Finalize(ws, BonusPenaltyHeaders.Length);
        return Task.FromResult(ToBytes(wb));
    }

    /// <summary>
    /// Altlıq mətni. İlk cümlə Python ilə eynidir (hüquqi xəbərdarlıq — cərimə maaşdan
    /// deyil premiyadan tutulur). Sahibkar payı və üst-üstə düşən dövr cümlələri
    /// yalnız AKTUAL olduqda əlavə olunur: həmişə yazılsaydı, «0%» sətri hər faylda
    /// görünüb parametrin təsadüfən sıfırlandığını gizlədərdi.
    /// </summary>
    private static string BuildBonusPenaltyNote(BonusPenaltySelection selection, ReportRange period)
    {
        var note =
            $"{period.LabelAz} — cərimələr ƏSAS MAAŞDAN DEYİL, aylıq PREMİYADAN kəsilir. " +
            "Etiraz pəncərəsi açıq olan və ləğv edilmiş cərimələr bu fayla DAXİL EDİLMƏYİB.";

        var share = selection.SharePolicy;
        if (share.IsConfigured)
        {
            var p = share.OwnerSharePercent.ToString("0.##", CultureInfo.InvariantCulture);
            var owner = selection.TotalOwnerShare.ToString("N2", CultureInfo.InvariantCulture);
            var total = selection.TotalFineAmount.ToString("N2", CultureInfo.InvariantCulture);
            note +=
                $" | Sahibkar payı {p}%: cəmi {total} {CurrencyDisplay.Code} cərimədən " +
                $"{owner} {CurrencyDisplay.Code} sahibkar hesabına " +
                "köçür (J/K/L sütunları). Bu bölgü işçidən tutulan məbləği DƏYİŞMİR — " +
                "G sütunu tam məbləğdir, K + L = G.";
        }

        var overlap = selection.OverlapNoticeAz();
        if (overlap is not null) note += " | " + overlap;
        return note;
    }

    // ───────────────────────────── köməkçilər ─────────────────────────────

    /// <summary>Formula-injection müdafiəsi — <see cref="ClosedXmlReportExporter"/> ilə
    /// EYNİ qaydadan istifadə edir ki, iki ixrac yolunda iki fərqli davranış olmasın.
    /// İşçi adı «=cmd|…» ilə başlaya bilər (ad sahəsi sərbəst mətndir).</summary>
    private static string Text(string? value) =>
        ClosedXmlReportExporter.SanitizeForExcel(value ?? string.Empty) as string ?? string.Empty;

    private static string NoteFor(IReadOnlyDictionary<Guid, string>? notes, Guid employeeId) =>
        notes is not null && notes.TryGetValue(employeeId, out var n) ? n : string.Empty;

    private static void WriteHeaders(IXLWorksheet ws, string[] headers)
    {
        for (var c = 0; c < headers.Length; c++)
            ws.Cell(1, c + 1).Value = headers[c];

        var range = ws.Range(1, 1, 1, headers.Length);
        range.Style.Fill.BackgroundColor = XLColor.FromHtml(HeaderFillHex);
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Font.Bold = true;
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Alignment.WrapText = true;

        // Başlıq sətri sürüşməsin — 400 işçilik faylda mühasib aşağı sürüşəndə
        // hansı sütuna baxdığını itirməsin.
        ws.SheetView.FreezeRows(1);
    }

    /// <summary>Faylın ALTINA izah sətri — YUXARI DEYİL. Yuxarıda olsaydı
    /// <c>SUM()</c> və filtr aralıqları bir sətir sürüşərdi və mühasibin adi
    /// Excel vərdişləri pozulardı.</summary>
    private static void AddPeriodNote(IXLWorksheet ws, int columnCount, string note)
    {
        var lastUsed = ws.LastRowUsed();
        var noteRow = (lastUsed?.RowNumber() ?? 1) + 2;   // bir boş sətir buraxılır
        ws.Cell(noteRow, 1).Value = note;
        ws.Range(noteRow, 1, noteRow, columnCount).Merge();
        ws.Cell(noteRow, 1).Style.Font.Italic = true;
    }

    private static void Finalize(IXLWorksheet ws, int columnCount)
    {
        // Python-dakı min/max sıxışdırması ilə eyni: dar sütun başlığı kəsir,
        // 46-dan geniş sütun isə faylı ekrana sığmaz edir.
        ws.Columns(1, columnCount).AdjustToContents(MinColumnWidth, MaxColumnWidth);

        var lastRow = ws.LastRowUsed()?.RowNumber() ?? 1;
        var dataRows = Math.Max(lastRow - FooterRowCount, 1);
        ws.Range(1, 1, dataRows, columnCount).SetAutoFilter();
    }

    private static byte[] ToBytes(XLWorkbook wb)
    {
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }
}
