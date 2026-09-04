#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC bölmə 3, 4 — Morning Check-in və Gündəlik Tabel aqreqatlarının repo portu.
/// <para>
/// Python-daki <c>AttendanceRepository</c>, <c>DailyAttendanceSheetRepository</c>
/// və <c>AttendanceFactProvider</c> portlarının birləşdirilmiş qarşılığı.
/// </para>
/// <para>
/// Sətir-kilidi (<see cref="GetForDayForUpdateAsync"/>) SEC-003 yarış halına qarşı:
/// <c>[Təsdiq]</c> və <c>[Rədd]</c> düymələri eyni sətrə yazır. Repo dəstəkləmirsə
/// implementasiya <see cref="GetForDayAsync"/>-a düşə bilər — sadəcə oxu ilə yazı
/// arasındakı pəncərə bağlanmır (davranış Python porta uyğundur).
/// </para>
/// </summary>
public interface IAttendanceRepository
{
    /// <summary>Bir işçinin bir günün qeydi (mövcud deyilsə <c>null</c>).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AttendanceRecord?> GetForDayAsync(Guid employeeId, DateOnly workDate, CancellationToken ct = default);

    /// <summary>
    /// Sətir-kilidli oxu — STEP C təsdiq/rədd axını üçün.
    /// Dəstəklənmirsə implementasiya <see cref="GetForDayAsync"/> nəticəsini qaytara bilər.
    /// </summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<AttendanceRecord?> GetForDayForUpdateAsync(Guid employeeId, DateOnly workDate, CancellationToken ct = default);

    /// <summary>Kamera Operatorunun görəcəyi 🟡 sətirlər (mağaza siyahısına görə).</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<AttendanceRecord>> ListPendingVerificationAsync(
        IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default);

    /// <summary>Tenant üzrə HƏMİN gündə gözlənilən BÜTÜN sətirlər — planlayıcı üçün.</summary>
    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task<IReadOnlyList<AttendanceRecord>> ListExpectedOnAsync(
        Guid tenantId, DateOnly workDate, CancellationToken ct = default);

    /// <remarks>Batch B refactor: bu metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    Task SaveAsync(AttendanceRecord record, CancellationToken ct = default);
}

/// <summary>
/// Gündəlik Tabel aqreqatı üçün oxu/yazı portu.
/// <para>
/// <b>Batch B tamamlandı:</b> hər metod <see cref="TenantScope"/>-u MƏCBURİ qəbul edir.
/// Dəyişiklik indi edildi, çünki port bu iterasiyaya qədər heç bir implementasiyaya və
/// heç bir çağırana malik deyildi — imzanı sonradan, onlarla çağıran yarandıqdan sonra
/// düzəltmək qat-qat bahalı olardı. Tabel audit-kritik sənəddir: mağaza id-si təsadüfən
/// başqa tenant-a aid ola bilər, ona görə scope opsional ola bilməz.
/// </para>
/// </summary>
public interface IDailyAttendanceSheetRepository
{
    Task<DailyAttendanceSheet?> GetForDayAsync(
        TenantScope tenantScope, Guid storeId, DateOnly sheetDate, CancellationToken ct = default);

    Task<IReadOnlyList<DailyAttendanceSheet>> ListUnconfirmedAsync(
        TenantScope tenantScope, DateOnly upToInclusive, CancellationToken ct = default);

    Task SaveAsync(TenantScope tenantScope, DailyAttendanceSheet sheet, CancellationToken ct = default);
}

/// <summary>
/// Tabelin ön-doldurma girişi. Python-daki <c>AttendanceFactProvider</c>-in qarşılığı.
/// Davamiyyət, icazə və növbə repo-larını birləşdirən ADAPTER kimi çıxış edir.
/// </summary>
public interface IAttendanceFactProvider
{
    Task<IReadOnlyList<AttendanceFact>> FactsForAsync(
        TenantScope tenantScope, Guid storeId, DateOnly sheetDate, CancellationToken ct = default);
}
