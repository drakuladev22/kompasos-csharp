using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 5 FAZA 5 — İşçi öz-payslip görünüşü.
/// PDF şablonu <see cref="IPayslipRenderer"/> ilə (Infrastructure/QuestPDF impl).
/// Root parametri <c>employee_can_view_own_payslip</c> visibility-i idarə edir.
/// </summary>
public sealed class PayslipUseCase
{
    private readonly IPayslipDataStore _data;
    private readonly IPayslipRenderer _renderer;
    private readonly IAuditLog _audit;

    public PayslipUseCase(IPayslipDataStore data, IPayslipRenderer renderer, IAuditLog audit)
    {
        _data = data;
        _renderer = renderer;
        _audit = audit;
    }

    public async Task<byte[]> RenderMonthlyAsync(Guid employeeId, int year, int month, CancellationToken ct = default)
    {
        var data = await _data.GetMonthlyAsync(employeeId, year, month, ct).ConfigureAwait(false);
        var pdf = await _renderer.RenderAsync(data, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"payslip.rendered:{year}-{month:D2}", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return pdf;
    }
}

public sealed record PayslipData(
    Guid EmployeeId,
    string EmployeeName,
    string Position,
    int Year,
    int Month,
    decimal BaseSalary,
    decimal Bonus,
    decimal Overtime,
    decimal Deductions,
    decimal Net,
    IReadOnlyList<PayslipLineItem> LineItems);

public sealed record PayslipLineItem(string Description, decimal Amount, bool IsDeduction);

public interface IPayslipDataStore
{
    Task<PayslipData> GetMonthlyAsync(Guid employeeId, int year, int month, CancellationToken cancellationToken = default);
}

public interface IPayslipRenderer
{
    Task<byte[]> RenderAsync(PayslipData data, CancellationToken cancellationToken = default);
}
