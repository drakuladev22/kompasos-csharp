using System;

namespace KompasOS.Core.Domain.FaceControl;

/// <summary>
/// FAZA 6 / Y-10 — «üz qeydiyyatı üçün nə qədər vaxt qalıb?» cavabı.
/// </summary>
/// <param name="GraceDays">Root <c>FACE_ENROLLMENT_GRACE_DAYS</c> dəyəri.</param>
/// <param name="Deadline">
/// Son tarix. <c>null</c> = möhlət HESABLANMIR — ya işə qəbul tarixi bilinmir, ya da
/// möhlət 0/mənfidir. Uydurma başlanğıc nöqtəsi ekranda YALAN son tarix göstərərdi.
/// </param>
/// <param name="DaysLeft">Qalan gün. Mənfi dəyər gecikməni bildirir.</param>
public sealed record FaceEnrollmentGrace(int GraceDays, DateOnly? Deadline, int DaysLeft)
{
    /// <summary>
    /// Möhlət keçibmi. Son tarix hesablanmayıbsa <c>false</c> — «bilmirik» ilə «gecikib»
    /// eyni sayılsaydı, işə qəbul tarixi olmayan hər işçi səhvən siyahıya düşərdi.
    /// </summary>
    public bool IsOverdue => Deadline is not null && DaysLeft < 0;
}

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatı möhləti (saf funksiyalar).
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>FACE_ENROLLMENT_GRACE_DAYS</c> Root açarı
/// <c>SystemLimitKey</c> və <c>DefaultLimits</c>-dən başqa HEÇ BİR yerdə oxunmurdu.
/// Qeydiyyat ekranındakı «Sonra» düyməsi eyni pəncərəni hər girişdə yenidən çıxarır,
/// nə son tarix var, nə də kiminsə görəcəyi siyahı — işçi pəncərəni refleks olaraq
/// bağlamağı öyrənir və qapı öz məqsədini itirir.
/// </para>
///
/// <para>
/// <b>Niyə hesablama BURADA, ekranda deyil:</b> sayğacı ekranda yazsaydıq
/// (<c>hire_date + limit - bugün</c>), EYNİ qayda İKİ yerdə yaşayardı — biri «Sonra»
/// pəncərəsində, digəri <see cref="Exceptions.OverdueFaceEnrollmentRule"/>-da. Root dəyəri
/// dəyişəndə biri yenilənər, digəri köhnə qalardı: ekranda «3 gün qalıb» yazılarkən istisna
/// ARTIQ yaranmış olardı.
/// </para>
///
/// <para>
/// <b>Möhlətin bitməsi kiosk əməliyyatlarını BLOKLAMIR.</b> Qeydiyyat self-service DEYİL —
/// işçi öz üzünü özü qeydiyyata sala bilmir, admin lazımdır (və admin özü üçün də edə
/// bilməz). Bloklama işçini BAŞQASININ hərəkətsizliyinə görə cəzalandırardı və onun əlində
/// düzəldəcək vasitə olmazdı; praktiki nəticəsi isə səhər növbəsi açıla bilməyən mağazadır.
/// Möhlətin yeganə nəticəsi menecerin «İstisnalar» siyahısına düşən sətirdir.
/// </para>
/// </summary>
public static class FaceEnrollmentPolicy
{
    /// <summary>
    /// Möhlət mənzərəsi.
    /// <para>
    /// <paramref name="graceDays"/> 0 və ya mənfidirsə qayda SÖNÜR — hamını gecikmiş
    /// saymır. Root-un yazı səhvi bütün heyəti bir gecədə siyahıya doldurmamalıdır.
    /// </para>
    /// </summary>
    public static FaceEnrollmentGrace GraceFor(int graceDays, DateOnly? hireDate, DateOnly today)
    {
        if (hireDate is null || graceDays <= 0)
            return new FaceEnrollmentGrace(Math.Max(0, graceDays), null, 0);

        var deadline = hireDate.Value.AddDays(graceDays);
        return new FaceEnrollmentGrace(graceDays, deadline, deadline.DayNumber - today.DayNumber);
    }

    /// <summary>
    /// «Gecikmiş sayılmaq üçün işə qəbul tarixi bundan ƏVVƏL olmalıdır» kəsimi.
    /// Sorğu SQL-də bu kəsimlə süzülür ki, bütün heyət yaddaşa çəkilməsin.
    /// </summary>
    public static DateOnly OverdueCutoff(int graceDays, DateOnly today)
        => today.AddDays(-Math.Max(0, graceDays));
}

/// <summary>
/// Üzü QEYDİYYATA SALINMAMIŞ işçi — <see cref="Exceptions.OverdueFaceEnrollmentRule"/>-un
/// giriş faktı və üz idarəetmə ekranının sətri.
/// </summary>
public sealed record UnenrolledEmployee(
    Guid EmployeeId,
    Guid StoreId,
    string FullName,
    DateOnly? HireDate);
