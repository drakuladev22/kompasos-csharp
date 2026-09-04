using System;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// «Yaxınlaşan ad günləri» — İL SƏRHƏDİ və 29 fevral halları.
///
/// <para>
/// <b>Niyə bu testlər var:</b> ad günü sorğusunun yeganə çətin yeri dekabr→yanvar keçididir.
/// Sadə <c>BETWEEN</c> ilə yazılsaydı, 28 dekabrda 3 yanvar ad günü İTƏRDİ və bunu heç bir
/// istifadəçi «xəta» kimi bildirməzdi — sadəcə heç nə görünməzdi.
/// </para>
/// </summary>
public class BirthdayCalendarTests
{
    // ─────────────────── İL SƏRHƏDİ ─────────────────── //

    [Fact]
    public void Dekabrin_Sonunda_Yanvar_Ad_Gunu_Penceredeye_Dusur()
    {
        var today = new DateOnly(2026, 12, 28);
        var window = BirthdayCalendar.WindowFor(today, lookaheadDays: 14);

        Assert.True(window.WrapsYear, "28 dekabr + 14 gün yanvara keçir — pəncərə dolanmalıdır.");
        // 3 yanvar (103) pəncərənin İKİNCİ qolundadır.
        Assert.True(BirthdayCalendar.IsInWindow(window, month: 1, day: 3));
        // 30 dekabr (1230) BİRİNCİ qolundadır.
        Assert.True(BirthdayCalendar.IsInWindow(window, month: 12, day: 30));
    }

    [Fact]
    public void Dekabrin_Sonunda_Fevral_Ad_Gunu_Penceredeye_Dusmur()
    {
        var today = new DateOnly(2026, 12, 28);
        var window = BirthdayCalendar.WindowFor(today, lookaheadDays: 14);

        // Dolanan pəncərə «hər şeyi qəbul edən» şərtə çevrilməməlidir.
        Assert.False(BirthdayCalendar.IsInWindow(window, month: 2, day: 14));
        Assert.False(BirthdayCalendar.IsInWindow(window, month: 12, day: 1));
    }

    [Fact]
    public void Il_Serhedinde_Gun_Ferqi_Duzgun_Sayilir()
    {
        var today = new DateOnly(2026, 12, 28);

        // 3 yanvar 2027 — 6 gün sonra. İl nəzərə alınmasaydı mənfi rəqəm çıxardı.
        Assert.Equal(6, BirthdayCalendar.DaysUntil(today, month: 1, day: 3));
        Assert.Equal(new DateOnly(2027, 1, 3), BirthdayCalendar.NextOccurrence(today, 1, 3));
    }

    [Fact]
    public void Bu_Gunun_Ozu_Sifir_Gun_Verir()
    {
        var today = new DateOnly(2026, 8, 30);
        Assert.Equal(0, BirthdayCalendar.DaysUntil(today, month: 8, day: 30));
    }

    [Fact]
    public void Bu_Il_Kecmis_Ad_Gunu_Gelen_Ile_Kecir()
    {
        var today = new DateOnly(2026, 8, 30);
        Assert.Equal(new DateOnly(2027, 3, 14), BirthdayCalendar.NextOccurrence(today, 3, 14));
    }

    // ─────────────────── 29 FEVRAL ─────────────────── //

    [Fact]
    public void Uzun_Olmayan_Ilde_29_Fevral_28_ne_Cekilir_Marta_Surusmur()
    {
        // 2027 uzun il DEYİL.
        var today = new DateOnly(2027, 2, 1);
        var next = BirthdayCalendar.NextOccurrence(today, month: 2, day: 29);

        Assert.Equal(new DateOnly(2027, 2, 28), next);
        Assert.Equal(2, next.Month); // marta sürüşməyib
    }

    [Fact]
    public void Uzun_Ilde_29_Fevral_Oz_Gunundedir()
    {
        var today = new DateOnly(2028, 2, 1); // 2028 uzun ildir
        Assert.Equal(new DateOnly(2028, 2, 29), BirthdayCalendar.NextOccurrence(today, 2, 29));
    }

    // ─────────────────── PƏNCƏRƏ HƏDLƏRİ ─────────────────── //

    [Fact]
    public void Sifir_Gunluk_Pencere_Yalniz_Bu_Gunu_Tutur()
    {
        var today = new DateOnly(2026, 5, 10);
        var window = BirthdayCalendar.WindowFor(today, lookaheadDays: 0);

        Assert.False(window.WrapsYear);
        Assert.True(BirthdayCalendar.IsInWindow(window, 5, 10));
        Assert.False(BirthdayCalendar.IsInWindow(window, 5, 11));
    }

    [Fact]
    public void Bir_Ildan_Boyuk_Pencere_Butun_Ile_Beraberlesir()
    {
        var window = BirthdayCalendar.WindowFor(new DateOnly(2026, 8, 30), lookaheadDays: 400);

        // «Bir dəfədən çox dolanan» aralıq YARANMIR — şərt sadə və deterministik qalır.
        Assert.False(window.WrapsYear);
        Assert.True(BirthdayCalendar.IsInWindow(window, 1, 1));
        Assert.True(BirthdayCalendar.IsInWindow(window, 12, 31));
    }

    [Fact]
    public void Menfi_Pencere_Sifir_Kimi_Oxunur()
    {
        var today = new DateOnly(2026, 5, 10);
        var window = BirthdayCalendar.WindowFor(today, lookaheadDays: -5);

        Assert.Equal(BirthdayCalendar.MonthDayKey(5, 10), window.FromMonthDay);
        Assert.Equal(BirthdayCalendar.MonthDayKey(5, 10), window.ToMonthDay);
    }

    [Fact]
    public void Ay_Gun_Acari_Ay_Gun_Sirasi_Ile_Eynidir()
    {
        // Açar monoton olmasaydı `BETWEEN` şərti səhv nəticə verərdi.
        Assert.True(BirthdayCalendar.MonthDayKey(1, 31) < BirthdayCalendar.MonthDayKey(2, 1));
        Assert.True(BirthdayCalendar.MonthDayKey(12, 1) > BirthdayCalendar.MonthDayKey(11, 30));
        Assert.Equal(103, BirthdayCalendar.MonthDayKey(1, 3));
        Assert.Equal(1228, BirthdayCalendar.MonthDayKey(12, 28));
    }

    [Fact]
    public void Pozulmus_Ay_Acir_Istisna_Atir()
    {
        var today = new DateOnly(2026, 5, 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => BirthdayCalendar.NextOccurrence(today, 13, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BirthdayCalendar.NextOccurrence(today, 1, 0));
    }
}
