using System;

namespace KompasOS.Core.Domain.Attendance;

/// <summary>
/// Gün ərzində saat aralığı — İş Rejimi şablonu (<c>work_modes</c>).
/// Python <c>domain/value_objects/scheduling.py :: TimeRange</c> portu.
/// <para>
/// <b>Gecə növbəsi (22:00–06:00) DƏSTƏKLƏNİR:</b> <see cref="End"/> ≤ <see cref="Start"/>
/// olduqda aralıq NÖVBƏTİ təqvim gününə keçir və <see cref="IsOvernight"/> <c>true</c> olur.
/// Bu tipin bütün mənası budur — <see cref="WorkDateResolver"/> gecə növbəsində iş gününü
/// məhz <see cref="Covers"/> ilə təyin edir.
/// </para>
/// <para>
/// <b>NİYƏ <c>record struct</c> DEYİL, SİNİFDİR:</b> struct-un <c>default</c> dəyəri
/// (00:00–00:00) konstruktor yoxlamasını YAN KEÇƏRDİ və «başlanğıc = bitmə» qadağan olunmuş
/// halı sükutla sistemə buraxardı. Yararsız aralıq isə növbənin heç vaxt «əhatə etməməsi»
/// deməkdir, yəni gecikmə səhv günə yazılardı.
/// </para>
/// <para>
/// <b>VAXT ZONASI AÇIQ VERİLİR:</b> mağazalar <c>Asia/Baku</c> zonasındadır, serverlər isə
/// UTC-də işləyir. Zonanı gizli şəkildə maşının yerli saatından götürmək (<c>DateTime.Today</c>
/// naxışı) birbaşa yanlış <c>Delay</c>, yəni yanlış cərimə məbləği verərdi.
/// </para>
/// </summary>
public sealed record TimeRange
{
    /// <param name="start">Növbənin başlanğıc saatı (mağazanın yerli zonasında).</param>
    /// <param name="end">Bitmə saatı. <paramref name="end"/> ≤ <paramref name="start"/> olduqda
    /// aralıq gecə növbəsi kimi oxunur.</param>
    /// <exception cref="ArgumentException">Başlanğıc və bitmə eynidirsə — belə aralıq nə sıfır
    /// uzunluqlu, nə də 24 saatlıq kimi birmənalı oxuna bilər, ona görə qəbul EDİLMİR
    /// (Python <c>InvalidScheduleError</c> qarşılığı).</exception>
    public TimeRange(TimeOnly start, TimeOnly end)
    {
        if (start == end)
        {
            throw new ArgumentException(
                "İş rejiminin başlanğıc və bitmə saatı eyni ola bilməz.", nameof(end));
        }

        Start = start;
        End = end;
    }

    public TimeOnly Start { get; }

    public TimeOnly End { get; }

    /// <summary>Aralıq gecəyarıdan keçirmi (22:00–06:00 kimi).</summary>
    public bool IsOvernight => End <= Start;

    /// <summary>Növbənin uzunluğu — gecə növbəsində gecəyarını keçərək hesablanır.</summary>
    public TimeSpan Duration
    {
        get
        {
            var span = End.ToTimeSpan() - Start.ToTimeSpan();
            if (span <= TimeSpan.Zero) span += TimeSpan.FromDays(1);
            return span;
        }
    }

    /// <summary>Verilmiş iş günü üçün növbənin başlanğıc anı (zonalı).</summary>
    public DateTimeOffset StartOn(DateOnly day, TimeZoneInfo timeZone)
        => ToOffset(day, Start, timeZone);

    /// <summary>
    /// Bitmə anı — gecə növbəsində NÖVBƏTİ təqvim gününə düşür.
    /// <para>
    /// Gün sürüşməsi YALNIZ burada olur; <see cref="Covers"/> onu təkrar hesablamır, sadəcə
    /// çağırır — iki yerdə saxlanılsaydı biri yenilənməyəndə səssiz uyğunsuzluq yaranardı.
    /// </para>
    /// </summary>
    public DateTimeOffset EndOn(DateOnly day, TimeZoneInfo timeZone)
        => ToOffset(IsOvernight ? day.AddDays(1) : day, End, timeZone);

    /// <summary>
    /// <paramref name="moment"/> <paramref name="day"/> üçün planlaşdırılmış növbənin
    /// İÇİNDƏDİRMİ. Aralıq YARI-AÇIQdır: <c>[StartOn(day), EndOn(day))</c>.
    /// <para>
    /// Bitmə anının özü DAXİL DEYİL — əks halda ardıcıl iki növbənin toxunduğu anda
    /// (06:00 gecə növbəsinin sonu = gündüz növbəsinin başlanğıcı) hər ikisi «əhatə edir»
    /// deyərdi və iş günü təyini qeyri-deterministik olardı.
    /// </para>
    /// </summary>
    public bool Covers(DateOnly day, DateTimeOffset moment, TimeZoneInfo timeZone)
    {
        var start = StartOn(day, timeZone);
        var end = EndOn(day, timeZone);
        return moment >= start && moment < end;
    }

    /// <summary>«22:00–06:00» — ekran üçün.</summary>
    public string FormatAz() => $"{Start:HH\\:mm}–{End:HH\\:mm}";

    public override string ToString() => FormatAz();

    /// <summary>
    /// Yerli tarix+saatı zonalı ana çevirir.
    /// <para>
    /// <c>GetUtcOffset</c> DST keçidlərini nəzərə alır. Yaz keçidində MÖVCUD OLMAYAN yerli
    /// saat (məs. saat irəli çəkiləndə 02:30) üçün .NET standart ofseti qaytarır — istisna
    /// ATMIRIQ, çünki növbə cədvəlindəki bir saatlıq boşluq işçinin iş gününü təyin edə
    /// bilməmək (və beləliklə tabelin ümumiyyətlə yazılmaması) üçün əsas deyil.
    /// Azərbaycan 2016-dan bəri DST tətbiq etmir; yoxlama digər zonalar üçündür.
    /// </para>
    /// </summary>
    private static DateTimeOffset ToOffset(DateOnly day, TimeOnly time, TimeZoneInfo timeZone)
    {
        if (timeZone is null) throw new ArgumentNullException(nameof(timeZone));

        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, timeZone.GetUtcOffset(local));
    }
}
