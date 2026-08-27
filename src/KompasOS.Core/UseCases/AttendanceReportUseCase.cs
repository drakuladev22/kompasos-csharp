using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — Aylıq davamiyyət hesabatı. Excel export ClosedXML ilə,
/// PDF payslip QuestPDF ilə (Infrastructure-də impl).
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

    public async Task<byte[]> ExportMonthlyAsync(Guid storeId, int year, int month, CancellationToken ct = default)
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
