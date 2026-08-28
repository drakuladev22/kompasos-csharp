using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Developer;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 8, Faza 6, bənd 4 — anonimləşdirilmiş çökmə paneli və
/// mərkəzləşdirilmiş dəstək inbox-u (per-tenant threads, SLA tracking).
/// <para>
/// Bu qat OXU-MODELDİR: heç bir vəziyyət DƏYİŞMİR. Yalnız artıq yazılmış sətirlər
/// sıralanır, qruplaşdırılır və SLA hesablanır. Yazma tərəfi (crash reporting,
/// support messaging) burada təkrar YAZILMIR.
/// </para>
/// </summary>
public sealed class DeveloperConsoleUseCase
{
    /// <summary>Beş Root parametrinin fallback dəyərləri (real mənbə system_limits).</summary>
    public sealed record Thresholds(
        int FirstResponseSlaHours = 4,
        int ResolutionSlaHours = 24,
        double AtRiskRatio = 0.75,
        int WidespreadInstallations = 3,
        int DashboardTopLimit = 20);

    /// <summary>
    /// Çökmələri fingerprint üzrə qruplaşdırır və prioritetə görə sıralayır.
    /// <para>
    /// Sıralama açarı İKİ MƏRTƏBƏLİDİR: əvvəlcə təsirlənmiş quraşdırma sayı, sonra
    /// ümumi təkrar sayı. Yalnız təkrar sayına baxsaq bir mağazadakı 500 lokal
    /// çökmə, 20 mağazadakı 3 kod xətasını üstələyərdi.
    /// </para>
    /// </summary>
    public IReadOnlyList<CrashGroup> GroupCrashes(
        IEnumerable<CrashRecord> records, Thresholds? thresholds = null)
    {
        var t = thresholds ?? new Thresholds();
        var buckets = new Dictionary<string, List<CrashRecord>>();
        foreach (var r in records)
        {
            if (!buckets.TryGetValue(r.Fingerprint, out var list))
            {
                list = new List<CrashRecord>();
                buckets[r.Fingerprint] = list;
            }
            list.Add(r);
        }

        var groups = buckets.Select(kv =>
        {
            var items = kv.Value;
            return new CrashGroup(
                Fingerprint: kv.Key,
                ExceptionType: items[0].ExceptionType,
                Occurrences: items.Count,
                AffectedInstallations: items.Select(i => i.AnonymousTenantRef).Distinct().Count(),
                FirstSeen: items.Min(i => i.OccurredAt),
                LastSeen: items.Max(i => i.OccurredAt),
                AppVersions: items.Select(i => i.AppVersion).Distinct().OrderBy(v => v).ToArray(),
                WidespreadThreshold: t.WidespreadInstallations);
        }).ToList();

        groups.Sort((a, b) =>
        {
            var c = b.AffectedInstallations.CompareTo(a.AffectedInstallations);
            if (c != 0) return c;
            c = b.Occurrences.CompareTo(a.Occurrences);
            if (c != 0) return c;
            return b.LastSeen.CompareTo(a.LastSeen);
        });
        return groups;
    }

    /// <summary>Çökmə panelinin ilk N qrupu — Root parametrindən oxunur.</summary>
    public IReadOnlyList<CrashGroup> TopCrashes(
        IEnumerable<CrashRecord> records, Thresholds? thresholds = null, int? limitOverride = null)
    {
        var t = thresholds ?? new Thresholds();
        var groups = GroupCrashes(records, t);
        var limit = limitOverride ?? t.DashboardTopLimit;
        return groups.Take(limit).ToArray();
    }

    /// <summary>Kütləvi (widespread) qruplar — dərhal baxılmalıdır, siyahının başındadır.</summary>
    public IReadOnlyList<CrashGroup> WidespreadCrashes(IEnumerable<CrashGroup> groups) =>
        groups.Where(g => g.IsWidespread).ToArray();

    /// <summary>
    /// Dəstək inbox-u — SLA hesablanır və diqqət tələb edənlər əvvələ çəkilir.
    /// Adi tarix sıralaması SLA-sı pozulmuş müraciəti siyahının ortasında gizlədərdi.
    /// </summary>
    public IReadOnlyList<TicketView> BuildInbox(
        IEnumerable<TicketRecord> records, DateTimeOffset now, Thresholds? thresholds = null)
    {
        var t = thresholds ?? new Thresholds();
        var views = records.Select(r => new TicketView(
            Record: r,
            ResponseSla: ComputeSla(r.CreatedAt, r.FirstResponseAt, now, t.FirstResponseSlaHours, t.AtRiskRatio),
            ResolutionSla: ComputeSla(r.CreatedAt, r.ClosedAt, now, t.ResolutionSlaHours, t.AtRiskRatio),
            EvaluatedAt: now)).ToList();

        views.Sort((a, b) =>
        {
            var c = (a.NeedsAttention ? 0 : 1).CompareTo(b.NeedsAttention ? 0 : 1);
            if (c != 0) return c;
            return a.Record.CreatedAt.CompareTo(b.Record.CreatedAt);
        });
        return views;
    }

    /// <summary>
    /// Bağlanmış müraciət üçün «vaxtında bitdimi» FAKTİKİ vaxta görə cavablanır —
    /// sonradan now irəlilədikcə keçmiş nəticə dəyişməməlidir.
    /// </summary>
    private static SlaState ComputeSla(
        DateTimeOffset openedAt, DateTimeOffset? satisfiedAt,
        DateTimeOffset now, int targetHours, double atRiskRatio)
    {
        var deadline = openedAt.AddHours(targetHours);
        if (satisfiedAt is DateTimeOffset sat)
            return sat <= deadline ? SlaState.Met : SlaState.Breached;
        if (now > deadline) return SlaState.Breached;
        var warningPoint = openedAt.AddHours(targetHours * atRiskRatio);
        return now >= warningPoint ? SlaState.AtRisk : SlaState.OnTrack;
    }
}
