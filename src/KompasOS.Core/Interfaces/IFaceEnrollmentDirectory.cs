using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FaceControl;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatı vəziyyətinin OXU portu.
///
/// <para>
/// <b>Nə sınmışdı:</b> «kimin üzü qeydiyyatda deyil» sualına cavab verən heç bir oxu yolu
/// yox idi — nə aşkarlama qaydası, nə də admin ekranı bu siyahını ala bilməzdi.
/// </para>
/// </summary>
public interface IFaceEnrollmentDirectory
{
    /// <summary>
    /// Üzü QEYDİYYATA SALINMAMIŞ işçilər.
    ///
    /// <para>
    /// <paramref name="hiredBefore"/> verilirsə yalnız həmin tarixdən ƏVVƏL işə düşənlər
    /// qaytarılır — möhlət kəsimi SQL-də tətbiq olunur ki, aşkarlama qaydası bütün heyəti
    /// yaddaşa çəkib sonra 99%-ni atmasın.
    /// </para>
    ///
    /// <para>
    /// <b>Default impl <see cref="NotSupportedException"/> atır</b> — boş siyahı
    /// «hamının qeydiyyatı var» kimi oxunardı və üz nəzarətinin faktiki söndüyünü
    /// GİZLƏDƏRDİ. Məhz bu, Y-10-un ilk növbədə görünməz qalmasının səbəbi idi.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<UnenrolledEmployee>> ListUnenrolledAsync(
        TenantScope scope, DateOnly? hiredBefore = null, int limit = 500,
        CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IFaceEnrollmentDirectory.ListUnenrolledAsync` portunu implement " +
            "etmir — üz qeydiyyatı olmayan işçilər oxuna bilmir. Boş siyahı QAYTARILMIR: " +
            "o, «hamının qeydiyyatı var» kimi oxunardı.");

    /// <summary>
    /// Üzü QEYDİYYATDA OLAN işçilər (admin ekranının «qeydiyyatlı» tabı və yenidən-qeydiyyat).
    /// </summary>
    Task<IReadOnlyList<EnrolledEmployee>> ListEnrolledAsync(
        TenantScope scope, int limit = 500, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IFaceEnrollmentDirectory.ListEnrolledAsync` portunu implement etmir.");
}

/// <summary>Üzü qeydiyyatda olan işçi. <paramref name="EnrolledAt"/> köhnəlmə hesabının mənbəyidir.</summary>
public sealed record EnrolledEmployee(
    Guid EmployeeId,
    Guid StoreId,
    string FullName,
    DateTimeOffset EnrolledAt);
