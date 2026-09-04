using System;
using System.Collections.Generic;
using System.Globalization;
using KompasOS.Core.Domain.FaceControl;

namespace KompasOS.Core.Domain.Exceptions;

/// <summary>
/// FAZA 6 / Y-10 — <see cref="OverdueFaceEnrollmentRule"/>-un giriş faktları.
/// </summary>
/// <param name="AsOf">Qiymətləndirmə günü.</param>
/// <param name="GraceDays"><c>FACE_ENROLLMENT_GRACE_DAYS</c>. 0/mənfi = qayda sönür.</param>
/// <param name="Unenrolled">
/// Üzü qeydiyyata salınmamış işçilər. Siyahı SQL-də möhlət kəsimi ilə süzülmüş gəlir
/// (<see cref="FaceEnrollmentPolicy.OverdueCutoff"/>) — qayda onu yenidən yoxlayır ki,
/// süzgəcsiz bir çağırış bütün heyəti tapıntıya çevirməsin.
/// </param>
public sealed record OverdueFaceEnrollmentFacts(
    DateOnly AsOf,
    int GraceDays,
    IReadOnlyList<UnenrolledEmployee> Unenrolled);

/// <summary>
/// FAZA 6 / Y-10 — «üz qeydiyyatı aparılmayıb» aşkarlama qaydası (Python
/// <c>OverdueFaceEnrollmentRule</c> portu).
///
/// <para>
/// <b>Nə sınmışdı:</b> qeydiyyatın APARILMADIĞI faktı heç bir ekranda görünmürdü.
/// Mövcud «köhnəlmiş qeydiyyat» siyahısı yalnız KÖHNƏLMİŞləri tapır — «heç vaxt olmamış»
/// qeydiyyatı yox. Nəticədə üz qapısı qeydiyyatsız işçi üçün əbədi açıq qalırdı və bunu
/// kimsə görmürdü.
/// </para>
///
/// <para>
/// <b>Niyə bloklama seçilmədi</b> — bax <see cref="FaceEnrollmentPolicy"/> şərhi: qeydiyyat
/// self-service deyil, bloklama işçini başqasının hərəkətsizliyinə görə cəzalandırardı.
/// </para>
///
/// <para>
/// <b>İlk icrada siyahı UZUN ola bilər — və bu doğrudur.</b> Face Control modulu sonradan
/// qoşulmuş kirayəçidə heç kim qeydiyyatda olmaya bilər, yəni ilk gecə bütün heyət siyahıya
/// düşər. Bu, səhv deyil — vəziyyətin özü elədir. Sətir sayı
/// <c>EXCEPTION_MAX_FINDINGS_PER_RULE</c> ilə onsuz da məhdudlaşır. Süni «modul nə vaxt
/// qoşuldu?» tarixi UYDURULMADI: belə bir sütun yoxdur və onu təxmin etmək siyahını
/// SÜKUTLA natamam edərdi.
/// </para>
/// </summary>
public sealed class OverdueFaceEnrollmentRule : IExceptionRule<OverdueFaceEnrollmentFacts>
{
    public const string SourceCode = "FACE_ENROLLMENT_OVERDUE";

    public string Source => SourceCode;
    public string TitleAz => "Üz qeydiyyatı aparılmayıb";

    public IReadOnlyList<ExceptionFinding> Evaluate(OverdueFaceEnrollmentFacts facts)
    {
        if (facts is null) throw new ArgumentNullException(nameof(facts));

        // Mənasız möhlət qaydanı SÖNDÜRÜR, hamını istisnaya salmır — Root-un yazı səhvi
        // bütün heyəti bir gecədə siyahıya doldurmamalıdır.
        if (facts.GraceDays <= 0) return Array.Empty<ExceptionFinding>();

        var findings = new List<ExceptionFinding>();
        foreach (var employee in facts.Unenrolled)
        {
            // İşə qəbul tarixi bilinmirsə möhlət də HESABLANMIR — «bilmirik»i «gecikib»
            // saymaq bütün tarixsiz sətirləri səhvən siyahıya salardı.
            var grace = FaceEnrollmentPolicy.GraceFor(facts.GraceDays, employee.HireDate, facts.AsOf);
            if (!grace.IsOverdue) continue;

            var waitingDays = facts.AsOf.DayNumber - employee.HireDate!.Value.DayNumber;

            findings.Add(new ExceptionFinding(
                EmployeeId: employee.EmployeeId,
                StoreId: employee.StoreId,
                Detail:
                    $"{employee.FullName} {waitingDays} gündür işdədir, üzü isə hələ qeydiyyata " +
                    $"salınmayıb (möhlət: {facts.GraceDays} gün). Qeydiyyat işçinin ÖZÜ tərəfindən " +
                    "aparıla bilməz — admin ilə görüş təyin edilməlidir.",
                Severity: ExceptionSeverity.Medium,
                // Açar «işçi + gün»dür: problem HƏLL OLUNANA qədər hər gecə bir dəfə görünür.
                // Tək açar (yalnız işçi) seçilsəydi istisna BİR dəfə yaranar və nəzərdən
                // keçirildikdən sonra susardı — halbuki qeydiyyat hələ də aparılmayıb.
                DedupeKey: $"{employee.EmployeeId}:{facts.AsOf:yyyy-MM-dd}",
                Context: new Dictionary<string, object>
                {
                    ["hire_date"] = employee.HireDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["waiting_days"] = waitingDays,
                    ["grace_days"] = facts.GraceDays,
                }));
        }

        return findings;
    }
}
