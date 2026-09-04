using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Reports;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Reporting;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// «Premiya və Cərimə» / «Davamiyyət» Excel yazıcısı — Python <c>ExcelReportWriter</c>
/// köçürməsinin sütun MÜQAVİLƏSİNİ qoruyur.
/// <para>
/// Bu testlərin əsas məqsədi kosmetik deyil: mühasibin <c>SUM(G:G)</c> düsturları,
/// 1C idxal şablonları və pul formatının bağlı olduğu D/G hərfləri sənədin
/// müqaviləsidir. Sütun sırasını dəyişən bir refactor xəta VERMƏDƏN səhv rəqəmlərə
/// gətirər — bu testlər həmin sürüşməni tutur.
/// </para>
/// </summary>
public class MonthlyReportWriterTests
{
    private static readonly Guid Emp = Guid.NewGuid();
    private static readonly ReportRange August = ReportRange.ForMonth(2026, 8);

    // ─────────────── sütun müqaviləsi ───────────────

    [Fact]
    public void BonusPenalty_First_Nine_Headers_Match_Python_Exactly()
    {
        // Python `BONUS_PENALTY_HEADERS` ilə hərf-hərf eyni olmalıdır. Sahibkar payı
        // sütunları SONA əlavə edilib — bu doqquzunun sırası DƏYİŞMƏZDİR.
        var expected = new[]
        {
            "İşçi ID",
            "Ad Soyad",
            "Mağaza",
            "Brutto Satış Məbləği",
            "Qazanılan Satış Xalları",
            "Təsdiqlənmiş Cərimə Sayı",
            "Premiyadan Tutulacaq Yekun Cərimə Məbləği",
            "Etiraz Pəncərəsi",
            "Qeyd",
        };
        Assert.Equal(expected, ClosedXmlMonthlyReportWriter.BonusPenaltyHeaders.Take(9));
    }

    [Fact]
    public void BonusPenalty_Share_Columns_Are_Appended_At_The_End()
    {
        var headers = ClosedXmlMonthlyReportWriter.BonusPenaltyHeaders;
        Assert.Equal(12, headers.Length);
        Assert.Equal("Sahibkar Payı (%)", headers[9]);              // J
        Assert.Equal("Sahibkar Payına Köçən Məbləğ", headers[10]);  // K
        Assert.Equal("Qalan Məbləğ", headers[11]);                  // L
    }

    [Fact]
    public void Attendance_Headers_Match_Python_Exactly()
    {
        var expected = new[]
        {
            "İşçi ID", "Ad Soyad", "Mağaza", "Vəzifə",
            "Norma İş Günləri", "Faktiki İşlənilən Gün Sayı", "Off-Day Sayı", "İcazəsiz Qayıb",
            "Qeyd",
        };
        Assert.Equal(expected, ClosedXmlMonthlyReportWriter.AttendanceHeaders);
    }

    // ─────────────── məzmun ───────────────

    [Fact]
    public async Task BonusPenalty_Writes_Amounts_As_Numbers_Not_Text()
    {
        // «12.50 AZN» MƏTNİ olsaydı mühasibin SUM()-u sükutla sıfır qaytarardı.
        var ws = await BuildBonusPenaltySheet(Row(total: 100m, ownerPercent: 70m, owner: 70m, remainder: 30m));

        Assert.Equal(XLDataType.Number, ws.Cell(2, 4).DataType);    // D brutto satış
        Assert.Equal(XLDataType.Number, ws.Cell(2, 7).DataType);    // G tam cərimə
        Assert.Equal(XLDataType.Number, ws.Cell(2, 11).DataType);   // K sahibkar payı
        Assert.Equal(XLDataType.Number, ws.Cell(2, 12).DataType);   // L qalıq
    }

    [Fact]
    public async Task BonusPenalty_Money_Columns_Carry_The_AZN_Format_Mask()
    {
        var ws = await BuildBonusPenaltySheet(Row(total: 100m, ownerPercent: 70m, owner: 70m, remainder: 30m));

        foreach (var column in new[] { 4, 7, 11, 12 })
            Assert.Equal("#,##0.00\" AZN\"", ws.Cell(2, column).Style.NumberFormat.Format);
    }

    [Fact]
    public async Task BonusPenalty_Row_Values_Land_In_The_Contracted_Columns()
    {
        var ws = await BuildBonusPenaltySheet(Row(total: 100m, ownerPercent: 70m, owner: 70m, remainder: 30m));

        Assert.Equal(Emp.ToString(), ws.Cell(2, 1).GetString());
        Assert.Equal("Ali Vəliyev", ws.Cell(2, 2).GetString());
        Assert.Equal("Mağaza 1", ws.Cell(2, 3).GetString());
        Assert.Equal(5000m, ws.Cell(2, 4).GetValue<decimal>());
        Assert.Equal(12, ws.Cell(2, 5).GetValue<int>());
        Assert.Equal(2, ws.Cell(2, 6).GetValue<int>());
        Assert.Equal(100m, ws.Cell(2, 7).GetValue<decimal>());
        Assert.Equal("Bağlı", ws.Cell(2, 8).GetString());
        Assert.Equal(70m, ws.Cell(2, 10).GetValue<decimal>());
        Assert.Equal(70m, ws.Cell(2, 11).GetValue<decimal>());
        Assert.Equal(30m, ws.Cell(2, 12).GetValue<decimal>());
    }

    [Fact]
    public async Task Open_Appeal_Window_Shows_How_Many_Fines_Are_Waiting()
    {
        var row = new BonusPenaltyRow(Emp, "Ali Vəliyev", "Mağaza 1", 5000m, 12, 0, 0m,
            OpenAppealCount: 3);
        var ws = await BuildBonusPenaltySheet(row);

        // «Açıq» tək sözü mühasibə neçə cərimənin gələcək aya keçdiyini demirdi.
        Assert.Equal("3 cərimə gözləyir", ws.Cell(2, 8).GetString());
    }

    [Fact]
    public async Task Footer_Note_Carries_The_Legal_Warning_And_The_Share_Explanation()
    {
        var selection = Selection(FineSharePolicy.From(70m),
            Row(total: 100m, ownerPercent: 70m, owner: 70m, remainder: 30m));
        var ws = await Sheet(selection);

        var note = ws.Cell(ws.LastRowUsed()!.RowNumber(), 1).GetString();
        Assert.Contains("Avqust 2026", note);                       // LabelAz
        Assert.Contains("ƏSAS MAAŞDAN DEYİL", note);                // hüquqi xəbərdarlıq
        Assert.Contains("PREMİYADAN", note);
        Assert.Contains("Sahibkar payı 70%", note);
        Assert.Contains("K + L = G", note);
    }

    [Fact]
    public async Task Footer_Note_Omits_The_Share_Sentence_When_Percent_Is_Zero()
    {
        // Həmişə yazılsaydı «0%» sətri hər faylda görünüb parametrin təsadüfən
        // sıfırlandığını gizlədərdi.
        var selection = Selection(FineSharePolicy.Disabled,
            Row(total: 100m, ownerPercent: 0m, owner: 0m, remainder: 100m));
        var ws = await Sheet(selection);

        var note = ws.Cell(ws.LastRowUsed()!.RowNumber(), 1).GetString();
        Assert.DoesNotContain("Sahibkar payı", note);
        Assert.Contains("PREMİYADAN", note);
    }

    [Fact]
    public async Task Footer_Note_Appends_The_Overlap_Warning()
    {
        var selection = Selection(FineSharePolicy.Disabled,
            Row(total: 0m, ownerPercent: 0m, owner: 0m, remainder: 0m));
        selection.AlreadyExportedCount = 2;
        selection.AlreadyExportedPeriods = new[] { "2026-07" };

        var ws = await Sheet(selection);
        var note = ws.Cell(ws.LastRowUsed()!.RowNumber(), 1).GetString();
        Assert.Contains("təkrar tutulmur", note);
    }

    [Fact]
    public async Task Note_Column_Is_Filled_From_The_Audited_Corrections_Map()
    {
        var selection = Selection(FineSharePolicy.Disabled,
            Row(total: 0m, ownerPercent: 0m, owner: 0m, remainder: 0m));
        var notes = new Dictionary<Guid, string> { [Emp] = "Vaxt düzəlişi #114" };

        var ws = await Sheet(selection, notes);
        Assert.Equal("Vaxt düzəlişi #114", ws.Cell(2, 9).GetString());
    }

    [Fact]
    public async Task Missing_Note_Leaves_The_Cell_Empty_Not_Missing()
    {
        var ws = await BuildBonusPenaltySheet(Row(total: 0m, ownerPercent: 0m, owner: 0m, remainder: 0m));
        Assert.Equal(string.Empty, ws.Cell(2, 9).GetString());
    }

    // ─────────────── formatlaşdırma və təhlükəsizlik ───────────────

    [Fact]
    public async Task Employee_Name_Starting_With_Equals_Is_Neutralised()
    {
        // Ad sahəsi sərbəst mətndir — «=cmd|…» Excel-də formula kimi işə düşə bilər.
        var row = new BonusPenaltyRow(Emp, "=HYPERLINK(\"http://x\")", "Mağaza 1", 0m, 0, 0, 0m);
        var ws = await BuildBonusPenaltySheet(row);
        var cell = ws.Cell(2, 2);

        // `SanitizeForExcel` apostrof qoyur; ClosedXML onu XANAYA yazmır, əvəzinə
        // xananı «quote prefix» ilə MƏTN kimi işarələyir (Excel-in öz mexanizmi).
        // Ona görə yoxlama görünən mətnə deyil, NƏTİCƏYƏ baxır: formula İCRA OLUNMUR.
        Assert.False(cell.HasFormula);
        Assert.Equal(XLDataType.Text, cell.DataType);
        Assert.True(cell.Style.IncludeQuotePrefix);
        Assert.Equal("=HYPERLINK(\"http://x\")", cell.GetString());
    }

    [Fact]
    public async Task Header_Row_Is_Frozen_So_Columns_Stay_Identifiable()
    {
        var ws = await BuildBonusPenaltySheet(Row(total: 0m, ownerPercent: 0m, owner: 0m, remainder: 0m));
        Assert.Equal(1, ws.SheetView.SplitRow);
    }

    [Fact]
    public async Task Sheet_Titles_Match_The_Specification()
    {
        var bonus = await Sheet(Selection(FineSharePolicy.Disabled));
        Assert.Equal("Premiya və Cərimə", bonus.Name);

        var writer = new ClosedXmlMonthlyReportWriter();
        var bytes = await writer.WriteAttendanceAsync(Array.Empty<MonthlyAttendanceRow>(), August);
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        Assert.Equal("Davamiyyət", wb.Worksheet(1).Name);
    }

    [Fact]
    public void File_Names_Use_Latin_Letters_And_Carry_The_Period_Key()
    {
        var writer = new ClosedXmlMonthlyReportWriter();
        Assert.Equal("Premiya_Cerime_2026-08.xlsx", writer.BonusPenaltyFileName(August));
        Assert.Equal("Davamiyyet_2026-08.xlsx", writer.AttendanceFileName(August));

        // Xüsusi aralıq — açar alt xətlə birləşir, fayl adı hələ də Latındır.
        var custom = new ReportRange(new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 15));
        Assert.Equal("Premiya_Cerime_2026-08-01_2026-08-15.xlsx", writer.BonusPenaltyFileName(custom));
    }

    [Fact]
    public async Task Empty_Report_Still_Produces_A_Valid_File_With_Headers()
    {
        // Cəriməsiz ay normal haldır — boş fayl yenə də açılmalı və başlıqları olmalıdır.
        var ws = await Sheet(Selection(FineSharePolicy.Disabled));
        Assert.Equal("İşçi ID", ws.Cell(1, 1).GetString());
        Assert.Equal("Qalan Məbləğ", ws.Cell(1, 12).GetString());
    }

    [Fact]
    public void Custom_Range_Label_Uses_Azerbaijani_Date_Format()
    {
        var custom = new ReportRange(new DateOnly(2026, 8, 1), new DateOnly(2026, 8, 15));
        Assert.Equal("01.08.2026 – 15.08.2026", custom.LabelAz);
        Assert.Equal("Avqust 2026", August.LabelAz);
    }

    // ─────────────── köməkçilər ───────────────

    private static BonusPenaltyRow Row(decimal total, decimal ownerPercent, decimal owner, decimal remainder)
        => new(Emp, "Ali Vəliyev", "Mağaza 1", 5000m, 12, 2, total,
               OpenAppealCount: 0, AlreadyExportedCount: 0,
               OwnerSharePercent: ownerPercent, OwnerShareAmount: owner, RemainderAmount: remainder);

    private static BonusPenaltySelection Selection(FineSharePolicy policy, params BonusPenaltyRow[] rows)
    {
        var selection = new BonusPenaltySelection { SharePolicy = policy };
        selection.Rows.AddRange(rows);
        return selection;
    }

    private static Task<IXLWorksheet> BuildBonusPenaltySheet(BonusPenaltyRow row)
        => Sheet(Selection(FineSharePolicy.From(row.OwnerSharePercent), row));

    private static async Task<IXLWorksheet> Sheet(
        BonusPenaltySelection selection, IReadOnlyDictionary<Guid, string>? notes = null)
    {
        var writer = new ClosedXmlMonthlyReportWriter();
        var bytes = await writer.WriteBonusPenaltyAsync(selection, August, notes);
        // `XLWorkbook` axını oxuduqdan sonra vərəq obyekti yaddaşda qalır — `using`
        // burada QOYULMUR, çünki testlər qaytarılan vərəqi sonradan sorğulayır.
        var wb = new XLWorkbook(new MemoryStream(bytes));
        return wb.Worksheet(1);
    }
}
