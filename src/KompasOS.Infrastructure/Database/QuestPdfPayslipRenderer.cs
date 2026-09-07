using KompasOS.Core.Domain.ValueObjects;
using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.UseCases;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 5 — Payslip PDF QuestPDF ilə. Brend rəngləri Navy header + Amber accent
/// (dizayn sisteminə uyğun). Community license — kommersiya limiti 1M USD altında olduqda pulsuz.
/// </summary>
public sealed class QuestPdfPayslipRenderer : IPayslipRenderer
{
    static QuestPdfPayslipRenderer()
    {
        // SPEC — Community license (biz istehsalatda 1M USD-dan aşağı isək pulsuz)
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public Task<byte[]> RenderAsync(PayslipData data, CancellationToken cancellationToken = default)
    {
        var doc = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(30);
                page.DefaultTextStyle(t => t.FontSize(11).FontFamily("Segoe UI"));

                page.Header().PaddingBottom(10).Column(col =>
                {
                    col.Item().Text("KompasOS — Payslip").FontSize(20).SemiBold().FontColor("#0B1D3A");
                    col.Item().Text($"{data.EmployeeName} · {data.Position}").FontColor("#4A5568");
                    col.Item().Text($"Dövr: {data.Year}-{data.Month:D2}").FontColor("#4A5568");
                });

                page.Content().Column(col =>
                {
                    col.Spacing(12);

                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Text($"Baza maaş: {data.BaseSalary:N2} {CurrencyDisplay.Code}");
                        row.RelativeItem().Text($"Bonus: {data.Bonus:N2} {CurrencyDisplay.Code}");
                    });
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Text($"Overtime: {data.Overtime:N2} {CurrencyDisplay.Code}");
                        row.RelativeItem().Text($"Kəsintilər: {data.Deductions:N2} {CurrencyDisplay.Code}").FontColor("#B3261E");
                    });

                    col.Item().BorderTop(1).BorderColor("#E5E7EB").PaddingTop(8);
                    col.Item().Text($"NET: {data.Net:N2} {CurrencyDisplay.Code}").FontSize(16).SemiBold().FontColor("#0B1D3A");

                    if (data.LineItems.Count > 0)
                    {
                        col.Item().PaddingTop(12).Text("Təfərrüat").SemiBold();
                        col.Item().Table(t =>
                        {
                            t.ColumnsDefinition(cols =>
                            {
                                cols.RelativeColumn(3);
                                cols.RelativeColumn(1);
                            });
                            t.Header(h =>
                            {
                                h.Cell().Element(CellStyle).Text("Təsvir").SemiBold();
                                h.Cell().Element(CellStyle).AlignRight().Text("Məbləğ").SemiBold();
                            });
                            foreach (var item in data.LineItems)
                            {
                                t.Cell().Element(CellStyle).Text(item.Description);
                                t.Cell().Element(CellStyle).AlignRight()
                                    .Text($"{(item.IsDeduction ? "-" : "+")}{item.Amount:N2}")
                                    .FontColor(item.IsDeduction ? "#B3261E" : "#1E7A46");
                            }
                        });
                    }
                });

                page.Footer().AlignCenter().Text(t =>
                {
                    t.Span("KompasOS · yaradıldı ");
                    t.Span(DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm")).Bold();
                    t.Span(" UTC");
                });
            });
        });

        var bytes = doc.GeneratePdf();
        return Task.FromResult(bytes);

        static QuestPDF.Infrastructure.IContainer CellStyle(QuestPDF.Infrastructure.IContainer c)
            => c.BorderBottom(0.5f).BorderColor("#E5E7EB").PaddingVertical(4);
    }
}
