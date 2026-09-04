using System;
using System.Collections.Generic;
using KompasOS.Core.Interfaces;
using KompasOS.UI.ViewModels.Reports;

namespace KompasOS.UI.Tests;

/// <summary>
/// «Drive-a göndər» addımının YEKUN MƏTNİ.
///
/// <para>
/// Yoxlanılan qayda: <b>qismən uğur sükutla «uğurlu» sayılmır</b>. Hesabatı ala bilməyən
/// işçilər — istər Drive icazəsi verilmədiyi üçün, istərsə də e-poçtu qeydə alınmadığı üçün —
/// mətndə ADI İLƏ görünməlidir. «Hesabat göndərildi» yazıb bu iki halı gizlətmək məhz bu
/// layihədə onlarla yerdə düzəldilmiş fail-silent qüsur sinfidir.
/// </para>
/// </summary>
public class MonthlyReportDriveStatusTests
{
    [Fact]
    public void Names_the_addresses_that_could_not_be_granted_access()
    {
        var publication = new MonthlyFineReportPublication(
            FileId: "fil_1", FolderId: "fld_1", WebViewLink: "https://drive.example/1",
            SharedCount: 3,
            FailedRecipients: new Dictionary<string, string>
            {
                ["pis@example.com"] = "ünvan Google hesabı deyil",
            });
        var recipients = new ReportRecipients(new[] { "a@example.com" }, Array.Empty<string>());

        var text = MonthlyReportsViewModel.BuildDriveStatus(publication, recipients);

        Assert.Contains("3 işçi ilə paylaşıldı", text, StringComparison.Ordinal);
        Assert.Contains("pis@example.com", text, StringComparison.Ordinal);
        Assert.Contains("AÇA BİLMƏYƏCƏK", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Names_the_employees_who_have_no_notification_email()
    {
        var publication = new MonthlyFineReportPublication(
            "fil_1", "fld_1", "https://drive.example/1", SharedCount: 2,
            FailedRecipients: new Dictionary<string, string>());
        var recipients = new ReportRecipients(
            new[] { "a@example.com", "b@example.com" },
            new[] { "Ayan Məmmədova", "Elçin Quliyev" });

        var text = MonthlyReportsViewModel.BuildDriveStatus(publication, recipients);

        Assert.Contains("2 işçinin bildiriş e-poçtu qeydə alınmayıb", text, StringComparison.Ordinal);
        Assert.Contains("Ayan Məmmədova", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Clean_run_mentions_neither_failures_nor_missing_addresses()
    {
        var publication = new MonthlyFineReportPublication(
            "fil_1", "fld_1", "https://drive.example/1", SharedCount: 12,
            FailedRecipients: new Dictionary<string, string>());
        var recipients = new ReportRecipients(new[] { "a@example.com" }, Array.Empty<string>());

        var text = MonthlyReportsViewModel.BuildDriveStatus(publication, recipients);

        Assert.Contains("12 işçi ilə paylaşıldı", text, StringComparison.Ordinal);
        Assert.DoesNotContain("icazə verilmədi", text, StringComparison.Ordinal);
        Assert.DoesNotContain("qeydə alınmayıb", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_failure_lists_are_truncated_but_the_total_count_stays_exact()
    {
        var failures = new Dictionary<string, string>();
        for (var i = 0; i < 9; i++) failures[$"isci{i}@example.com"] = "ünvan tapılmadı";

        var publication = new MonthlyFineReportPublication(
            "fil_1", "fld_1", "https://drive.example/1", SharedCount: 1, FailedRecipients: failures);
        var recipients = new ReportRecipients(new[] { "a@example.com" }, Array.Empty<string>());

        var text = MonthlyReportsViewModel.BuildDriveStatus(publication, recipients);

        // Siyahı qısaldılır (mətn oxunaqlı qalsın), LAKİN SAY dəqiqdir — operator neçə işçinin
        // faylı ala bilmədiyini dəqiq bilməlidir.
        Assert.Contains("9 ünvana icazə verilmədi", text, StringComparison.Ordinal);
        Assert.Contains("…", text, StringComparison.Ordinal);
    }
}
