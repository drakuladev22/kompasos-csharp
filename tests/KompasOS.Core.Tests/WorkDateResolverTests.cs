using System;
using KompasOS.Core.Domain.Attendance;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-26 — iş gününün təyini.
///
/// <para>
/// <b>Nə sınmışdı:</b> kod hər yerdə <c>DateOnly.FromDateTime(now.UtcDateTime)</c> yazırdı.
/// Bakı UTC+4-dür, yəni yerli 02:00 UTC-də ƏVVƏLKİ günün 22:00-udur — gecə yarısından sonra
/// işə başlayan hər kəsin qeydi səhv günə düşürdü. Gecə növbəsi (22:00–06:00) isə ümumiyyətlə
/// idarə olunmurdu: bir növbə iki iş gününə bölünürdü.
/// </para>
/// </summary>
public class WorkDateResolverTests
{
    /// <summary>Bakı UTC+4, DST yoxdur (2016-dan bəri) — hesablamalar sadə və determinist qalır.</summary>
    private static readonly TimeZoneInfo Baku = WorkDateResolver.TimeZoneFor("Asia/Baku");

    private static DateTimeOffset Utc(int y, int m, int d, int hh, int mm) =>
        new(y, m, d, hh, mm, 0, TimeSpan.Zero);

    // ─────────────── zona ───────────────

    /// <summary>
    /// ƏSAS REGRESSİYA: yerli 02:00 (6 mart) UTC-də 22:00 (5 mart)-dır. Köhnə kod 5 martı
    /// qaytarırdı — bir gün geri.
    /// </summary>
    [Fact]
    public void Local_midnight_hours_do_not_fall_back_to_the_previous_utc_day()
    {
        var moment = Utc(2026, 3, 5, 22, 0);   // = 6 mart 02:00 Bakı

        Assert.Equal(new DateOnly(2026, 3, 6), WorkDateResolver.Resolve(moment, Baku));
        // Köhnə (səhv) davranışın sənədləşdirilməsi:
        Assert.Equal(new DateOnly(2026, 3, 5), DateOnly.FromDateTime(moment.UtcDateTime));
    }

    [Fact]
    public void Ordinary_daytime_moment_resolves_to_the_local_calendar_day()
    {
        var moment = Utc(2026, 3, 6, 5, 0);    // = 09:00 Bakı
        Assert.Equal(new DateOnly(2026, 3, 6), WorkDateResolver.Resolve(moment, Baku));
    }

    [Fact]
    public void Unknown_timezone_is_rejected_loudly_not_silently_treated_as_utc()
    {
        Assert.Throws<ArgumentException>(() => WorkDateResolver.TimeZoneFor("Azerbaijan Standard Time"));
        Assert.Throws<ArgumentException>(() => WorkDateResolver.TimeZoneFor(""));
    }

    // ─────────────── gündüz növbəsi ───────────────

    [Fact]
    public void Day_shift_never_shifts_the_work_date()
    {
        var dayShift = new TimeRange(new TimeOnly(9, 0), new TimeOnly(18, 0));
        var moment = Utc(2026, 3, 6, 6, 30);   // = 10:30 Bakı

        Assert.Equal(new DateOnly(2026, 3, 6), WorkDateResolver.Resolve(moment, Baku, dayShift));
    }

    // ─────────────── gecə növbəsi ───────────────

    /// <summary>22:00–06:00 növbəsi: 01:00 anı DÜNƏN başlamış növbənin ortasıdır.</summary>
    [Fact]
    public void Overnight_shift_after_midnight_belongs_to_the_day_the_shift_started()
    {
        var night = new TimeRange(new TimeOnly(22, 0), new TimeOnly(6, 0));
        var moment = Utc(2026, 3, 5, 21, 0);   // = 6 mart 01:00 Bakı

        Assert.Equal(new DateOnly(2026, 3, 5), WorkDateResolver.Resolve(moment, Baku, night));
    }

    /// <summary>Növbənin ÖZ günündəki başlanğıcı (23:00) həmin günə aiddir.</summary>
    [Fact]
    public void Overnight_shift_before_midnight_belongs_to_the_same_day()
    {
        var night = new TimeRange(new TimeOnly(22, 0), new TimeOnly(6, 0));
        var moment = Utc(2026, 3, 5, 19, 0);   // = 5 mart 23:00 Bakı

        Assert.Equal(new DateOnly(2026, 3, 5), WorkDateResolver.Resolve(moment, Baku, night));
    }

    /// <summary>
    /// SƏRHƏD: növbənin bitmə anı (06:00) artıq ONA aid DEYİL (yarı-açıq aralıq) — əks halda
    /// 06:00-da başlayan gündüz növbəsi ilə üst-üstə düşər və nəticə qeyri-determinist olardı.
    /// </summary>
    [Fact]
    public void Moment_at_the_shift_end_belongs_to_the_new_day()
    {
        var night = new TimeRange(new TimeOnly(22, 0), new TimeOnly(6, 0));
        var moment = Utc(2026, 3, 6, 2, 0);    // = 6 mart 06:00 Bakı — növbənin bitməsi

        Assert.Equal(new DateOnly(2026, 3, 6), WorkDateResolver.Resolve(moment, Baku, night));
    }

    /// <summary>Növbədən KƏNAR an (məs. 12:00) təqvim gününə aiddir — geri sürüşmə YOXDUR.</summary>
    [Fact]
    public void Moment_outside_the_overnight_shift_uses_the_calendar_day()
    {
        var night = new TimeRange(new TimeOnly(22, 0), new TimeOnly(6, 0));
        var moment = Utc(2026, 3, 6, 8, 0);    // = 12:00 Bakı

        Assert.Equal(new DateOnly(2026, 3, 6), WorkDateResolver.Resolve(moment, Baku, night));
    }

    /// <summary>
    /// Növbə cədvəli MƏLUM DEYİLSƏ gecə fərziyyəsi edilmir — uydurma sürüşmə səhv günə
    /// yazmaqla eyni zərəri verərdi.
    /// </summary>
    [Fact]
    public void Without_a_shift_the_local_calendar_day_is_used()
    {
        var moment = Utc(2026, 3, 5, 21, 0);   // = 6 mart 01:00 Bakı

        Assert.Equal(new DateOnly(2026, 3, 6), WorkDateResolver.Resolve(moment, Baku, shift: null));
    }

    /// <summary>
    /// BÜTÜN GÜN boyu bir gecə növbəsi üçün iş günü DƏYİŞMİR — növbənin əvvəlindən sonuna
    /// qədər bütün anlar EYNİ günə yazılmalıdır (əks halda bir növbə iki günə bölünür).
    /// </summary>
    [Fact]
    public void Every_moment_of_one_overnight_shift_maps_to_the_same_work_date()
    {
        var night = new TimeRange(new TimeOnly(22, 0), new TimeOnly(6, 0));
        var expected = new DateOnly(2026, 3, 5);

        // 5 mart 22:00 Bakı = 18:00 UTC. Növbə 8 saatdır.
        var start = Utc(2026, 3, 5, 18, 0);
        for (var minutes = 0; minutes < 8 * 60; minutes += 15)
        {
            var moment = start.AddMinutes(minutes);
            Assert.Equal(expected, WorkDateResolver.Resolve(moment, Baku, night));
        }
    }

    /// <summary>Ofsetli (yerli) giriş də düzgün oxunur — daxildə zonaya çevrilir.</summary>
    [Fact]
    public void Input_offset_does_not_change_the_result()
    {
        var night = new TimeRange(new TimeOnly(22, 0), new TimeOnly(6, 0));
        var asUtc = Utc(2026, 3, 5, 21, 0);
        var asLocal = asUtc.ToOffset(TimeSpan.FromHours(4));

        Assert.Equal(
            WorkDateResolver.Resolve(asUtc, Baku, night),
            WorkDateResolver.Resolve(asLocal, Baku, night));
    }
}
