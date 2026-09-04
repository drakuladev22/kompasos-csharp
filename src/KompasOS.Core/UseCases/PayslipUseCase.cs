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

    /// <summary>Aylıq payslip PDF-ini qaytarır.
    /// <para>
    /// <b>Batch D — Wave 12 D6 StoreScope integration:</b> HR aktoru <see cref="StoreScope"/>
    /// və işçinin bağlı olduğu <paramref name="employeeStoreId"/> ötürür. Store Manager öz
    /// mağazasından kənar işçinin payslip-ini generasiya edə bilməz — kadr məlumatının
    /// mağaza sərhədini keçməsinin qarşısı alınır.
    /// </para></summary>
    public async Task<byte[]> RenderMonthlyAsync(
        StoreScope actorStoreScope,
        Guid employeeStoreId,
        Guid employeeId, int year, int month,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(employeeStoreId, "payslip.render");
        return await RenderMonthlyInternalAsync(actorStoreScope.Tenant, employeeId, year, month, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D6: StoreScope overload istifadə et — payslip mağaza sərhədi assertion tələb olunur.")]
    public Task<byte[]> RenderMonthlyAsync(Guid employeeId, int year, int month, CancellationToken ct = default) =>
        RenderMonthlyInternalAsync(TenantScope.Root, employeeId, year, month, ct);

    // Wave 7 audit tenant izolyasiyası: StoreScope overload-u üzərindən real tenant əlçatandır
    // (auditScope = actorStoreScope.Tenant). Köhnə [Obsolete] qəbul tenant daşımadığı üçün Root qalır.
    private async Task<byte[]> RenderMonthlyInternalAsync(TenantScope auditScope, Guid employeeId, int year, int month, CancellationToken ct)
    {
        var data = await _data.GetMonthlyAsync(employeeId, year, month, ct).ConfigureAwait(false);
        var pdf = await _renderer.RenderAsync(data, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"payslip.rendered:{year}-{month:D2}", employeeId, auditScope, ct).ConfigureAwait(false);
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
