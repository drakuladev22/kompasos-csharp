using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Staffing;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC v2 Faza 6 — Python <c>staffing_pattern.py</c> köçürməsi. Tarixi-nümunə əsaslı kadr təklifi.
/// <para>
/// <b>1C-yə toxunmur:</b> yeganə mənbə KompasOS-un ÖZ davamiyyət tarixçəsidir
/// (<see cref="IStaffingHistoryProvider"/> → <c>attendance_records</c>). Tələb proqnozu DEYİL,
/// ona görə heç nə bloklamır, heç nəyi avtomatik təyin etmir, ekranda «zəif siqnal» yazılır.
/// </para>
/// <para>
/// <b>Niyə audit yazısı yoxdur:</b> <c>audit_logs</c> insan qərarlarının izidir; burada
/// heç bir iş obyekti dəyişmir, sətir tam törəmə məlumatdır (yenidən hesablana bilər).
/// </para>
/// <para>
/// <b>Niyə səlahiyyət yoxlaması yoxdur:</b> <c>RecalculateForStore</c> aktoru olmayan
/// planlaşdırılmış işdir; <c>SuggestionsFor</c> isə Shift Matrix ekranının məsləhət kartıdır —
/// matrisin öz görünmə scopinqi kimin nəyi gördüyünü təyin edir. İkinci qapı iki yerdə
/// saxlanan icazə məntiqi yaradardı.
/// </para>
/// </summary>
public sealed class StaffingPatternUseCase
{
    private const int DaysPerWeek = 7;

    private readonly IStaffingHistoryProvider _history;
    private readonly IStaffingPatternRepository _suggestions;
    private readonly IServerClock _clock;

    public StaffingPatternUseCase(
        IStaffingHistoryProvider history,
        IStaffingPatternRepository suggestions,
        IServerClock clock)
    {
        _history = history;
        _suggestions = suggestions;
        _clock = clock;
    }

    /// <summary>
    /// Son <paramref name="basedOnWeeks"/> həftənin davamiyyətindən həftə-günü ortalarını yazır.
    /// <para>
    /// <b>Pəncərə dünənlə bitir:</b> bugünkü iş günü hələ bitməyib və yarımçıq gün ortanı
    /// süni şəkildə aşağı çəkərdi.
    /// </para>
    /// <para>
    /// <b>Müşahidə olmayan gün ortaya sıfır kimi daxil edilmir:</b> bağlı bazar günü «0 işçi
    /// lazımdır» demək deyil — sadəcə məlumat yoxdur. Sıfırla doldursaydıq, admin bunu
    /// «işçi azaldın» siqnalı kimi oxuya bilərdi.
    /// </para>
    /// </summary>
    public async Task<StaffingPatternReport> RecalculateForStoreAsync(
        Guid tenantId, Guid storeId, int basedOnWeeks, CancellationToken ct = default)
    {
        if (basedOnWeeks <= 0)
            throw new ArgumentOutOfRangeException(nameof(basedOnWeeks),
                "Pəncərə həftə sayı müsbət olmalıdır.");

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new StaffingPatternReport(tenantId, storeId, basedOnWeeks,
                default, default, WeekdaysUpdated: 0, ObservedDays: 0);

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var until = today.AddDays(-1);
        var since = until.AddDays(-(basedOnWeeks * DaysPerWeek - 1));

        var scope = TenantScope.Create(tenantId);
        var observations = await _history.HeadcountByDayAsync(scope, storeId, since, until, ct).ConfigureAwait(false);
        var grouped = GroupByIsoWeekday(observations);
        var updated = 0;
        foreach (var (weekday, headcounts) in grouped)
        {
            var mean = RoundHalfUp(Mean(headcounts));
            var suggestion = new StaffingPatternSuggestion(
                tenantId, storeId, weekday, mean, campaignAdjustedHeadcount: null,
                basedOnWeeks, now);
            await _suggestions.SaveAsync(scope, suggestion, ct).ConfigureAwait(false);
            updated++;
        }

        return new StaffingPatternReport(tenantId, storeId, basedOnWeeks, since, until, updated, observations.Count);
    }

    public async Task<IReadOnlyList<StaffingPatternSuggestion>> SuggestionsForAsync(
        Guid tenantId, Guid storeId, CancellationToken ct = default)
    {
        var raw = await _suggestions.ListForStoreAsync(TenantScope.Create(tenantId), storeId, ct).ConfigureAwait(false);
        var sorted = new List<StaffingPatternSuggestion>(raw);
        sorted.Sort((a, b) => a.IsoWeekday.CompareTo(b.IsoWeekday));
        return sorted;
    }

    private static SortedDictionary<int, List<int>> GroupByIsoWeekday(IReadOnlyList<StoreDayHeadcount> obs)
    {
        // ISO həftə günü: 1 = Bazar ertəsi, 7 = Bazar (SQL EXTRACT(ISODOW) ilə eyni).
        var grouped = new SortedDictionary<int, List<int>>();
        foreach (var o in obs)
        {
            var dow = (int)o.WorkDate.DayOfWeek;      // 0=Sun..6=Sat
            var iso = dow == 0 ? 7 : dow;
            if (!grouped.TryGetValue(iso, out var list))
                grouped[iso] = list = new List<int>();
            list.Add(o.Headcount);
        }
        return grouped;
    }

    private static decimal Mean(List<int> values)
    {
        long sum = 0;
        foreach (var v in values) sum += v;
        return (decimal)sum / values.Count;
    }

    /// <summary>PostgreSQL NUMERIC(5,2) davranışı — Python-un banker yuvarlaqlaşdırmasından FƏRQLİ.</summary>
    private static decimal RoundHalfUp(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

public sealed record StaffingPatternReport(
    Guid TenantId, Guid StoreId, int BasedOnWeeks,
    DateOnly Since, DateOnly Until,
    int WeekdaysUpdated, int ObservedDays);
