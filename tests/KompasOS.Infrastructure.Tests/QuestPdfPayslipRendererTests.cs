using System;
using System.Threading.Tasks;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

public class QuestPdfPayslipRendererTests
{
    [Fact]
    public async Task ProducesValidPdfBytes()
    {
        var renderer = new QuestPdfPayslipRenderer();
        var data = new PayslipData(
            EmployeeId: Guid.NewGuid(),
            EmployeeName: "Aygun A.",
            Position: "Satıcı",
            Year: 2026, Month: 8,
            BaseSalary: 1000m, Bonus: 100m, Overtime: 20m, Deductions: 5m,
            Net: 1115m,
            LineItems: new PayslipLineItem[]
            {
                new("Baza", 1000m, false),
                new("Cərimə", 5m, true),
            });
        var bytes = await renderer.RenderAsync(data);
        Assert.NotEmpty(bytes);
        Assert.True(bytes.Length > 500, "PDF çox kiçikdir — render qüsuru ola bilər.");
        // PDF magic header: %PDF-
        Assert.Equal(0x25, bytes[0]); // %
        Assert.Equal(0x50, bytes[1]); // P
        Assert.Equal(0x44, bytes[2]); // D
        Assert.Equal(0x46, bytes[3]); // F
    }
}
