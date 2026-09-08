using System;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// REQRESSİYA QAPISI — təqvim günü → <see cref="DateTimeOffset"/> çevrilməsi.
///
/// <para>
/// <b>Nə sınmışdı:</b> iki ekranda (Söhbət Arxivi, Dəstək Qutusu) eyni sətir yazılmışdı:
/// <c>new DateTimeOffset(picked.Date, TimeSpan.Zero)</c>. <c>DatePicker.SelectedDate</c> və
/// <c>DateTime.Today</c> <c>Kind = Local</c> qaytarır, konstruktor isə Local tarixin
/// ofsetinin verilən ofsetlə uyğun olmasını tələb edir — Bakıda (+04:00) dərhal
/// <c>ArgumentException</c>. Operator tarix seçən kimi ekran «yüklənmədi» verirdi.
/// </para>
///
/// <para>
/// <b>Niyə bu test lazımdır:</b> qüsur YALNIZ istifadəçi tarix seçəndə üzə çıxırdı, yəni
/// arxivdə dərhal (defolt pəncərə var), qutuda isə gec — orada tarix defolt boşdur. Bir
/// nüsxə görünən, digəri gizli qalmışdı.
/// </para>
/// </summary>
public class CalendarDayTests
{
    [Fact]
    public void Yerli_kind_ile_tarix_ISTISNA_atmir()
    {
        // Məhz sınan hal: DatePicker Local qaytarır.
        var local = DateTime.SpecifyKind(new DateTime(2026, 3, 31), DateTimeKind.Local);

        var result = CalendarDay.ToUtcDayStart(local);

        Assert.NotNull(result);
        Assert.Equal(TimeSpan.Zero, result!.Value.Offset);
    }

    [Fact]
    public void Utc_ve_teyin_olunmamis_kind_de_qebul_olunur()
    {
        foreach (var kind in new[] { DateTimeKind.Utc, DateTimeKind.Unspecified })
        {
            var d = DateTime.SpecifyKind(new DateTime(2026, 3, 31), kind);
            var result = CalendarDay.ToUtcDayStart(d);
            Assert.Equal(new DateTimeOffset(2026, 3, 31, 0, 0, 0, TimeSpan.Zero), result);
        }
    }

    [Fact]
    public void Gun_SURUSMUR()
    {
        // Yerli saat qurşağına görə çevirsəydik, gecə yarısına yaxın seçim başqa günə
        // düşərdi və süzgəc bir günü səhv tərəfə atardı.
        var local = DateTime.SpecifyKind(new DateTime(2026, 1, 1), DateTimeKind.Local);

        var result = CalendarDay.ToUtcDayStart(local);

        Assert.Equal(2026, result!.Value.Year);
        Assert.Equal(1, result.Value.Month);
        Assert.Equal(1, result.Value.Day);
        Assert.Equal(0, result.Value.Hour);
    }

    [Fact]
    public void Bos_secim_suzgec_yaratmir()
    {
        Assert.Null(CalendarDay.ToUtcDayStart(null));
    }

    [Fact]
    public void Bugunden_geriye_hesablanan_defolt_pencere_de_isleyir()
    {
        // Arxivin defolt pəncərəsi məhz belə qurulur: DateTime.Today.AddDays(-retention).
        var start = DateTime.Today.AddDays(-730);

        var result = CalendarDay.ToUtcDayStart(start);

        Assert.NotNull(result);
        Assert.Equal(start.Day, result!.Value.Day);
    }
}
