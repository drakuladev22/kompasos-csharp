using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="IEmployeeCompensationStore"/>-un QƏSDƏN İMTİNA EDƏN implementasiyası —
/// maaş saxlayan cədvəl canlı sxemdə MÖVCUD DEYİL.
///
/// <para>
/// <b>Araşdırmanın nəticəsi (schema-snapshot.json + Python mənbəyi):</b>
/// <list type="bullet">
///   <item>Sxemdə nə <c>salaries</c>, nə <c>compensation</c>, nə <c>payroll</c>, nə
///   <c>wages</c>, nə də <c>employee_contracts</c> adlı cədvəl var; <c>kompasos.employees</c>-in
///   34 sütunu arasında maaş sütunu yoxdur. Tapılan yeganə uyğunluqlar
///   <c>vendor.tenant_payments</c> (lisenziya ödənişi — İŞÇİ maaşı deyil) və
///   <c>kompasos.saga_instances.compensation_outcome</c> (saga kompensasiyası — omonim).</item>
///   <item>Python tərəfdə <c>src/application/use_cases/bulk_operations.py</c> CSV İŞÇİ İDXALIDIR;
///   nə orada, nə də <c>src/infrastructure/persistence/</c>-də bir dənə də «maaş» yazısı yoxdur.
///   Yəni bu, Python-dan köçürülməmiş, C# tərəfdə yeni əlavə edilmiş axındır.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Niyə portu SİLMƏK əvəzinə bu adapter:</b> <c>UpdateMonthlyAsync</c> ÖLÜ KOD DEYİL —
/// <see cref="BulkOperationsUseCase"/> onu <c>BulkOperationType.SalaryChange</c> sətri üçün
/// HƏQİQƏTƏN çağırır. Lakin port qeydiyyatdan keçmədikcə BÜTÜN <see cref="BulkOperationsUseCase"/>
/// həll olunmur, yəni işləyən <c>Transfer</c> və <c>RoleChange</c> toplu əməliyyatları da ölür.
/// Bir icra edilə bilməyən əməliyyat növünə görə use case-in hamısını itirmək yanlış mübadilədir.
/// </para>
///
/// <para>
/// <b>Davranış:</b> çağırılanda <see cref="NotSupportedException"/> atır. Bu, fail-silent DEYİL —
/// əksinə, sükutu qadağan edir: <see cref="BulkOperationsUseCase"/>-in sətir-sətir
/// <c>catch</c> bloku yalnız <c>InvalidOperationException</c>/<c>UnauthorizedAccessException</c>/
/// <c>ArgumentException</c> tutur, ona görə <see cref="NotSupportedException"/> YUXARIYA çıxır və
/// «maaş dəyişdi» kimi YALAN nəticə qaytarılmır.
/// </para>
///
/// <para>
/// <b>Silinmə şərti:</b> maaş cədvəli miqrasiya ilə əlavə edildikdən sonra bu sinif real
/// <c>Supabase…</c> adapteri ilə əvəz olunmalıdır — DI-dakı sətri dəyişmək kifayətdir.
/// </para>
/// </summary>
public sealed class UnavailableEmployeeCompensationStore : IEmployeeCompensationStore
{
    /// <summary>İstifadəçiyə göstərilən səbəb — test bunu kilidləyir.</summary>
    public const string Reason =
        "Toplu maaş dəyişikliyi icra oluna bilmədi: verilənlər bazasında maaş/kompensasiya " +
        "cədvəli yoxdur (sxem miqrasiyası tələb olunur). Köçürmə və rol dəyişikliyi " +
        "toplu əməliyyatları işləyir.";

    private readonly ILogger<UnavailableEmployeeCompensationStore> _log;

    public UnavailableEmployeeCompensationStore(ILogger<UnavailableEmployeeCompensationStore> log) => _log = log;

    /// <inheritdoc />
    public Task UpdateMonthlyAsync(Guid employeeId, Money newSalary, CancellationToken cancellationToken = default)
    {
        _log.LogError(
            "Maaş dəyişikliyi rədd edildi (cədvəl yoxdur): employee={EmployeeId} yeni_mebleg={Amount} AZN",
            employeeId, newSalary.Amount);
        throw new NotSupportedException(Reason);
    }
}
