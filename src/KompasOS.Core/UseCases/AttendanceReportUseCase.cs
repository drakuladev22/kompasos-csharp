using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — Aylıq davamiyyət hesabatı. Excel export ClosedXML ilə,
/// PDF payslip QuestPDF ilə (Infrastructure-də impl).
/// </summary>
/// <summary>
/// <b>ƏVƏZLƏNİB (#26) — İSTEHSALAT KONTEYNERİNDƏ QEYDİYYATLI DEYİL.</b>
///
/// <para>
/// Aylıq davamiyyət ixracı REAL olaraq <c>MonthlyReportsViewModel.ExportAttendanceAsync</c>
/// ilə edilir və o, bu sinifdən ZƏNGİNDİR: dövr seçimi (tam ay / sərbəst aralıq), çoxlu
/// mağaza, ixrac qeydləri (<c>LoadExportNotesAsync</c>), «Saxla» dialoqu və
/// <c>IMonthlyReportWriter</c>-in sabit sütun müqaviləsi oradadır.
/// </para>
///
/// <para>
/// <b>Niyə buna İKİNCİ düymə YAZILMADI:</b> eyni ekranda iki «aylıq davamiyyət» faylı
/// olsaydı, hansının rəsmi sənəd olduğu bilinməz qalardı — mühasibatlıq üçün bu, real
/// mübahisə mənbəyidir. «Ölü use-case»in düzgün həlli həmişə ekran deyil.
/// </para>
///
/// <para>
/// <b>Niyə silinmədi:</b> <see cref="StoreScope"/> assertion-unun reqressiya testi buradadır
/// və Python paritetinin sənədidir.
/// </para>
/// </summary>
public sealed class AttendanceReportUseCase
{
    private readonly IAttendanceQueryStore _query;
    private readonly IReportExporter _exporter;

    public AttendanceReportUseCase(IAttendanceQueryStore query, IReportExporter exporter)
    {
        _query = query;
        _exporter = exporter;
    }

    /// <summary>
    /// Aylıq davamiyyət Excel hesabatını export edir.
    /// <para>
    /// <b>Batch D — Wave 13 D8 StoreScope integration:</b> Store Manager öz mağazasının aylıq
    /// hesabatını götürə bilər; HR/CEO/Root bütün mağazaları. <see cref="StoreScope.Assert"/>
    /// başqa mağaza üçün <see cref="StoreScopeViolationException"/> atır — hesabat export-u
    /// vasitəsi ilə cross-store leakage sızmasının qarşısı.
    /// </para>
    /// </summary>
    public async Task<byte[]> ExportMonthlyAsync(
        StoreScope actorStoreScope,
        Guid storeId, int year, int month, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(storeId, "attendance.export_monthly");
        return await ExportMonthlyInternalAsync(storeId, year, month, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D8: StoreScope overload istifadə et — hesabat export cross-store leakage-i bağlayır.")]
    public Task<byte[]> ExportMonthlyAsync(Guid storeId, int year, int month, CancellationToken ct = default) =>
        ExportMonthlyInternalAsync(storeId, year, month, ct);

    private async Task<byte[]> ExportMonthlyInternalAsync(Guid storeId, int year, int month, CancellationToken ct)
    {
        var rows = await _query.GetMonthlyAsync(storeId, year, month, ct).ConfigureAwait(false);
        return await _exporter.ToExcelAsync(rows, $"Attendance {year}-{month:D2}", ct).ConfigureAwait(false);
    }
}

public interface IAttendanceQueryStore
{
    Task<IReadOnlyList<AttendanceRow>> GetMonthlyAsync(Guid storeId, int year, int month, CancellationToken cancellationToken = default);
}

public interface IReportExporter
{
    Task<byte[]> ToExcelAsync<T>(IReadOnlyList<T> rows, string sheetName, CancellationToken cancellationToken = default);
}

public sealed record AttendanceRow(
    Guid EmployeeId,
    string EmployeeName,
    DateOnly Day,
    TimeOnly? CheckIn,
    TimeOnly? CheckOut,
    string Status);
