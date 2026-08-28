using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// İşçi aqreqatı üçün repository portu — Python <c>domain/interfaces/ports.EmployeeRepository</c>-nin ekvivalenti.
/// <para>
/// <b>Sirrlər aqreqatda saxlanılmır</b> — <see cref="UpdateCredentialsAsync"/> hash-ləri
/// AYRICA yazır (SPEC SEC-016). <see cref="SaveAsync"/> yalnız profil sahələrini yazır.
/// </para>
/// </summary>
public interface IEmployeeRepository
{
    /// <summary>İşçini id-yə görə tapır (tenant scope daxilində). Tapılmasa <c>null</c>.</summary>
    Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken = default);

    /// <summary>Admin girişi üçün — istifadəçi adına görə tapır. Tapılmasa <c>null</c>.</summary>
    Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken cancellationToken = default);

    /// <summary>
    /// Verilmiş mağazadakı kiosk PIN namizədləri (aktiv və PIN-i olan işçilər).
    /// Kamera Nəzarətçisi bu siyahıya düşməməlidir (SPEC §2).
    /// </summary>
    Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default);

    /// <summary>İşçinin profil sahələrini yazır (sirr sahələrini toxumur).</summary>
    Task SaveAsync(Employee employee, CancellationToken cancellationToken = default);

    /// <summary>
    /// Şifrə/PIN hash-lərini yazır. Sirr sahələri aqreqatdan AYRICA yazılır ki,
    /// təsadüfən log-a və ya DTO-ya düşməsin (SPEC SEC-016).
    /// Verilməyən parametrlər (<c>null</c>) toxunulmaz qalır.
    /// </summary>
    Task UpdateCredentialsAsync(
        Guid employeeId,
        string? passwordHash,
        string? pinHash,
        int pepperVersion,
        CancellationToken cancellationToken = default);

    /// <summary>Admin girişi üçün stored hash-i qaytarır (tapılmasa <c>null</c>).</summary>
    Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken cancellationToken = default);
}
