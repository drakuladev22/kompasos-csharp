using System;

namespace KompasOS.UI.Services;

/// <summary>
/// <see cref="System.Windows.Controls.DatePicker"/>-dən gələn TƏQVİM GÜNÜNÜ sorğu üçün
/// <see cref="DateTimeOffset"/>-ə çevirir.
///
/// <para>
/// <b>Nə sınmışdı:</b> birbaşa <c>new DateTimeOffset(picked.Date, TimeSpan.Zero)</c>
/// yazılmışdı. <c>DatePicker.SelectedDate</c> və <c>DateTime.Today</c>
/// <see cref="DateTimeKind.Local"/> qaytarır, konstruktor isə <c>Local</c> tarixin ofsetinin
/// verilən ofsetə UYĞUN olmasını tələb edir — Bakıda (+04:00) bu, dərhal
/// <see cref="ArgumentException"/> atır. Nəticədə operator tarix seçən kimi ekran
/// «yüklənmədi» verirdi; ekranın özündə isə heç bir SQL problemi yox idi.
/// </para>
///
/// <para>
/// <b>Niyə ortaq köməkçi:</b> eyni sətir Söhbət Arxivində və Dəstək Qutusunda TƏKRARLANMIŞDI
/// və ikisi də eyni qüsuru daşıyırdı. İkinci nüsxə yalnız ona görə görünmürdü ki, həmin
/// ekranda tarix defolt olaraq boş idi.
/// </para>
///
/// <para>
/// <b>Semantika:</b> istifadəçi TƏQVİM GÜNÜ seçir, an yox. Ona görə gün UTC gün-başlanğıcı
/// kimi şərh olunur — yerli saat qurşağına görə sürüşdürsək, gecə yarısına yaxın yazılan
/// müraciətlər süzgəcin yanlış tərəfinə düşərdi.
/// </para>
/// </summary>
public static class CalendarDay
{
    /// <summary>Seçilmiş günün UTC başlanğıcı. <c>null</c> → <c>null</c> (süzgəc yoxdur).</summary>
    public static DateTimeOffset? ToUtcDayStart(DateTime? picked) =>
        picked is DateTime d
            ? new DateTimeOffset(d.Year, d.Month, d.Day, 0, 0, 0, TimeSpan.Zero)
            : null;
}
