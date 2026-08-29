using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using KompasOS.Core.UseCases;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 5 — Excel export. Reflection ilə <typeparamref name="T"/>-nin public property-lərini sütun kimi göstərir.
/// Böyük siyahılar üçün heç bir DataGrid yaradılmır (SPEC Faza 12 O(n²) dərsi).
/// </summary>
public sealed class ClosedXmlReportExporter : IReportExporter
{
    // PENTEST FIX D-1: CSV/Excel formula injection — istifadəçi girişi bu simvollarla
    // başlayırsa Excel açanda formula kimi qiymətləndirə bilər. OWASP-ın "prevent CSV
    // formula injection" tövsiyəsinə uyğun apostrof (') ilə force-text edirik.
    private static readonly char[] FormulaTriggers = { '=', '+', '-', '@', '\t', '\r' };

    public Task<byte[]> ToExcelAsync<T>(IReadOnlyList<T> rows, string sheetName, CancellationToken cancellationToken = default)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add(sheetName);
        var props = typeof(T).GetProperties(BindingFlags.Instance | BindingFlags.Public);
        for (var c = 0; c < props.Length; c++)
        {
            ws.Cell(1, c + 1).Value = props[c].Name;
            ws.Cell(1, c + 1).Style.Font.Bold = true;
        }
        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < props.Length; c++)
            {
                var v = props[c].GetValue(rows[r]);
                ws.Cell(r + 2, c + 1).Value = XLCellValue.FromObject(SanitizeForExcel(v));
            }
        }
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return Task.FromResult(ms.ToArray());
    }

    /// <summary>String dəyər formula trigger simvolu ilə başlayırsa apostrof qoy — Excel
    /// bunu literal mətn kimi göstərir, formula icra etmir.</summary>
    internal static object? SanitizeForExcel(object? v)
    {
        if (v is not string s || s.Length == 0) return v;
        var first = s[0];
        for (var i = 0; i < FormulaTriggers.Length; i++)
            if (first == FormulaTriggers[i]) return "'" + s;
        return s;
    }
}
