using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.UI.Services.Employees;

/// <summary>
/// «Yeni işçi» modalını açan qapı.
/// <para>
/// <b>Niyə interfeys:</b> <c>EmployeesListViewModel</c> birbaşa <c>Window</c> yaratsaydı,
/// siyahı ekranının davranışı (ləğv → yenilənmə YOXDUR, uğur → yenilənmə VAR, xəta →
/// görünən mətn) yalnız əl ilə yoxlanardı. Bu sərhəd sayəsində həmin davranış WPF-siz
/// sınanır.
/// </para>
/// </summary>
public interface IEmployeeFormLauncher
{
    /// <summary>Modalı açır. Yaradılan işçinin tam adını qaytarır; ləğv edilibsə <c>null</c>.</summary>
    Task<string?> ShowCreateAsync(CancellationToken ct = default);
}
