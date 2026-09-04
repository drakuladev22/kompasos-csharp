using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// İşçi aqreqatı üçün repository portu — Python <c>domain/interfaces/ports.EmployeeRepository</c>-nin ekvivalenti.
/// <para>
/// <b>Sirrlər aqreqatda saxlanılmır</b> — <see cref="UpdateCredentialsAsync"/> hash-ləri
/// AYRICA yazır (SPEC SEC-016). <see cref="SaveAsync"/> yalnız profil sahələrini yazır.
/// </para>
/// <remarks>
/// <b>Batch B refactor:</b> hazırkı <c>Guid tenantId</c> parametrləri
/// <see cref="KompasOS.Core.Domain.Auth.TenantScope"/> ilə əvəz olunacaq və
/// <c>UpdateCredentialsAsync</c>, <c>GetPasswordHashAsync</c> kimi tenant-siz metodlar da
/// scope parametrini məcburi qəbul edəcək (SEC-008 ikinci qat).
/// </remarks>
/// </summary>
public interface IEmployeeRepository
{
    /// <summary>İşçini id-yə görə tapır (tenant scope daxilində). Tapılmasa <c>null</c>.</summary>
    /// <remarks>Batch B refactor: <c>Guid tenantId</c> → <c>TenantScope scope</c>.</remarks>
    Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken = default);

    /// <summary>Admin girişi üçün — istifadəçi adına görə tapır. Tapılmasa <c>null</c>.</summary>
    /// <remarks>Batch B refactor: <c>Guid tenantId</c> → <c>TenantScope scope</c>.</remarks>
    Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken cancellationToken = default);

    /// <summary>
    /// Verilmiş mağazadakı kiosk PIN namizədləri (aktiv və PIN-i olan işçilər).
    /// Kamera Nəzarətçisi bu siyahıya düşməməlidir (SPEC §2).
    /// </summary>
    /// <remarks>Batch B refactor: <c>Guid tenantId</c> → <c>TenantScope scope</c>.</remarks>
    Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken cancellationToken = default);

    /// <summary>İşçinin profil sahələrini yazır (sirr sahələrini toxumur).</summary>
    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək — aqreqatın <c>TenantId</c>-si ilə tutuşdurma repository-də.</remarks>
    Task SaveAsync(Employee employee, CancellationToken cancellationToken = default);

    /// <summary>
    /// Y-11 — YENİ işçini profil + sirr ilə BİR ƏMƏLİYYATDA yaradır.
    ///
    /// <para>
    /// <b>Niyə <see cref="SaveAsync"/> + <see cref="UpdateCredentialsAsync"/> kifayət etmir:</b>
    /// canlı sxemdə <c>kompasos.employees</c> üzərində <c>chk_employee_auth</c> CHECK-i var —
    /// <c>pin_hash IS NOT NULL OR (username IS NOT NULL AND password_hash IS NOT NULL)</c>.
    /// Sirrsiz <c>INSERT</c> (yəni «əvvəl profil, sonra hash») həmişə <c>23514</c> ilə çökür,
    /// hash-i əvvəl yazmaq isə mümkün deyil, çünki sətir hələ yoxdur. Ona görə yaradılış
    /// ATOMAR olmalıdır. Sirr yenə də aqreqatda SAXLANMIR (SPEC SEC-016) — hash-lər ayrıca
    /// parametrlə gəlir və <see cref="Employee"/>-yə heç vaxt yazılmır.
    /// </para>
    ///
    /// <para>
    /// <b>Defolt implementasiya</b> köhnə iki-addımlı davranışı saxlayır ki, in-memory və test
    /// adapterləri dəyişməsin; CHECK yalnız həqiqi Postgres adapterində mövcuddur və o,
    /// bu metodu override edir.
    /// </para>
    /// </summary>
    Task CreateAsync(
        Employee employee,
        string? passwordHash,
        string? pinHash,
        int pepperVersion,
        CancellationToken cancellationToken = default)
    {
        return CreateFallbackAsync(this, employee, passwordHash, pinHash, pepperVersion, cancellationToken);

        static async Task CreateFallbackAsync(
            IEmployeeRepository self, Employee employee, string? passwordHash, string? pinHash,
            int pepperVersion, CancellationToken ct)
        {
            await self.SaveAsync(employee, ct).ConfigureAwait(false);
            if (passwordHash is not null || pinHash is not null)
                await self.UpdateCredentialsAsync(employee.Id, passwordHash, pinHash, pepperVersion, ct)
                    .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Şifrə/PIN hash-lərini yazır. Sirr sahələri aqreqatdan AYRICA yazılır ki,
    /// təsadüfən log-a və ya DTO-ya düşməsin (SPEC SEC-016).
    /// Verilməyən parametrlər (<c>null</c>) toxunulmaz qalır.
    /// </summary>
    /// <remarks>Batch B refactor: <c>employeeId</c>-yə əlavə <c>TenantScope scope</c> tələb olunacaq — cross-tenant credential yazımı üçün fail-closed guard.</remarks>
    Task UpdateCredentialsAsync(
        Guid employeeId,
        string? passwordHash,
        string? pinHash,
        int pepperVersion,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Y-11 — kredensial yazısının tenant-scope-lu variantı (SEC-008 ikinci qat).
    /// <para>
    /// Sətir PK ilə seçilsə də, filtrə <c>tenant_id</c> əlavə edilir: kirayəçilər arasında
    /// köçürülmüş və ya test məlumatından qalmış eyni <c>employee_id</c> halında HR-in
    /// yanlış sətrin şifrəsini sıfırlaması mümkün olmasın.
    /// </para>
    /// <para><b>Defolt implementasiya</b> köhnə tenant-siz imzaya düşür — mövcud test/in-memory
    /// adapterləri toxunulmadan qalır; Postgres adapteri override edir.</para>
    /// </summary>
    Task UpdateCredentialsAsync(
        TenantScope tenantScope,
        Guid employeeId,
        string? passwordHash,
        string? pinHash,
        int pepperVersion,
        CancellationToken cancellationToken = default)
    {
        return UpdateCredentialsAsync(employeeId, passwordHash, pinHash, pepperVersion, cancellationToken);
    }

    /// <summary>Admin girişi üçün stored hash-i qaytarır (tapılmasa <c>null</c>).</summary>
    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken cancellationToken = default);

    /// <summary>Y-11 — <see cref="GetPasswordHashAsync(Guid, CancellationToken)"/>-in tenant-scope-lu variantı.</summary>
    Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken cancellationToken = default)
    {
        return GetPasswordHashAsync(employeeId, cancellationToken);
    }
}
