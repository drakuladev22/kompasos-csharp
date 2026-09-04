using System;

namespace KompasOS.Core.Domain.Leaves;

/// <summary>
/// Dəqiqə hesablamasının YUXARI yuvarlaqlaşdırılması — hədd yoxlamaları üçün.
/// <para>
/// <b>NİYƏ KƏSMƏ (<c>(int)</c>) TƏHLÜKƏLİDİR:</b> <c>(int)29.98</c> → <c>29</c>, yəni
/// 29 dəqiqə 59 saniyəlik override <c>29 >= 30</c> yoxlamasından KEÇMİR və dual-control
/// TƏLƏB OLUNMUR. Eyni şəkildə 44:59 gözləmə 45-dəqiqəlik eskalasiyanı işə salmır.
/// Hər iki halda kəsmə <b>nəzarətin əleyhinə</b> yuvarlaqlaşdırır: sərhəddə oturan operator
/// ikinci təsdiqi, sərhəddə qalan sorğu isə HR bildirişini yan keçir.
/// </para>
/// <para>
/// <b>Niyə tick-lərlə tam ədəd hesabı:</b> <c>Math.Ceiling(TotalMinutes)</c> float
/// yuvarlaqlaşdırma səsi ilə dəqiq 30:00-ı 31-ə qaldıra bilər. Tick-lər tam ədəddir —
/// <c>(ticks + 599999999) / 600000000</c> dəqiq riyazi tavandır.
/// </para>
/// </summary>
internal static class MinuteRounding
{
    /// <summary>Müsbət müddətin dəqiqə tavanı; sıfır/mənfi müddət → <c>0</c>.</summary>
    public static int CeilingMinutes(TimeSpan span)
    {
        var ticks = span.Ticks;
        if (ticks <= 0) return 0;

        var minutes = (ticks + TimeSpan.TicksPerMinute - 1) / TimeSpan.TicksPerMinute;
        // TimeSpan.MaxValue ~1.5e10 dəqiqədir — int-ə sığmır. Sıxışdırma real axında
        // baş vermir, amma daşma sükutla MƏNFİ dəqiqə verərdi (yoxlamanın tam əksi).
        return minutes > int.MaxValue ? int.MaxValue : (int)minutes;
    }

    /// <summary>Müddətin MÜTLƏQ qiymətinin dəqiqə tavanı (istiqamətdən asılı olmayan fərq).</summary>
    public static int AbsCeilingMinutes(TimeSpan span) =>
        CeilingMinutes(span < TimeSpan.Zero ? span.Negate() : span);
}
