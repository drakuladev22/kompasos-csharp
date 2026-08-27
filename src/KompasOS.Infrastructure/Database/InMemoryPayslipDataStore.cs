using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.UseCases;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Real impl <c>kompasos.payroll_snapshots</c>-dan oxuyacaq — hazırda demo data.
/// </summary>
public sealed class InMemoryPayslipDataStore : IPayslipDataStore
{
    public Task<PayslipData> GetMonthlyAsync(Guid employeeId, int year, int month, CancellationToken cancellationToken = default)
    {
        var data = new PayslipData(
            EmployeeId: employeeId,
            EmployeeName: "Test İşçi",
            Position: "Satıcı",
            Year: year,
            Month: month,
            BaseSalary: 800m,
            Bonus: 120m,
            Overtime: 45m,
            Deductions: 32m,
            Net: 800m + 120m + 45m - 32m,
            LineItems: new PayslipLineItem[]
            {
                new("Baza maaş", 800m, IsDeduction: false),
                new("Aylıq bonus", 120m, IsDeduction: false),
                new("Overtime (3.5 saat)", 45m, IsDeduction: false),
                new("Gecikmə cəriməsi ×2", 32m, IsDeduction: true),
            });
        return Task.FromResult(data);
    }
}
