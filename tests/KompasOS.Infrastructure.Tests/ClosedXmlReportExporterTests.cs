using System.Collections.Generic;
using System.Threading.Tasks;
using ClosedXML.Excel;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

public class ClosedXmlReportExporterTests
{
    private sealed record Sample(string Name, int Age, decimal Score);

    [Fact]
    public async Task ProducesReadableWorkbook()
    {
        var rows = new List<Sample>
        {
            new("Ali", 30, 92.5m),
            new("Aygun", 25, 88m)
        };
        var exporter = new ClosedXmlReportExporter();
        var bytes = await exporter.ToExcelAsync(rows, "Test", default);
        Assert.NotEmpty(bytes);

        using var ms = new System.IO.MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet(1);
        Assert.Equal("Name", ws.Cell(1, 1).GetString());
        Assert.Equal("Age", ws.Cell(1, 2).GetString());
        Assert.Equal("Score", ws.Cell(1, 3).GetString());
        Assert.Equal("Ali", ws.Cell(2, 1).GetString());
        Assert.Equal(30, ws.Cell(2, 2).GetValue<int>());
        Assert.Equal(92.5m, ws.Cell(2, 3).GetValue<decimal>());
    }
}
