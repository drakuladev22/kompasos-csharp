using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Developer;

/// <summary>SPEC bölmə 8 Faza 6 — bir çökmə sətri (crash_reports).</summary>
public sealed record CrashRecord(
    string Fingerprint,
    string ExceptionType,
    string AppVersion,
    string AnonymousTenantRef,
    DateTimeOffset OccurredAt,
    string OsVersion = "");

/// <summary>Tezliyə görə qruplaşdırılmış çökmə (bölmə 8).</summary>
public sealed record CrashGroup(
    string Fingerprint,
    string ExceptionType,
    int Occurrences,
    int AffectedInstallations,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    IReadOnlyList<string> AppVersions,
    int WidespreadThreshold)
{
    /// <summary>
    /// Bir neçə quraşdırmada təkrarlanırmı — tək quraşdırma çox vaxt lokal problem,
    /// bir neçəsi isə KOD problemi (prioritetləşdirmənin əsası).
    /// </summary>
    public bool IsWidespread => AffectedInstallations >= WidespreadThreshold;

    /// <summary>Yalnız SON versiyada görünürmü — yeni buraxılışın gətirdiyi regresiya.</summary>
    public bool IsRegression => AppVersions.Count == 1;

    public string SummaryAz =>
        $"{ExceptionType} — {Occurrences} dəfə, {AffectedInstallations} quraşdırmada";
}

/// <summary>Bir müraciət sətri + sayğaclar.</summary>
public sealed record TicketRecord(
    string TicketId,
    string TenantName,
    string Subject,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FirstResponseAt = null,
    DateTimeOffset? ClosedAt = null,
    int MessageCount = 0,
    DateTimeOffset? LastMessageAt = null,
    /// <summary>
    /// Müraciətin bağlı olduğu filial. TEXNİKİ/DAXİLİ kanalda bu, müraciəti AÇAN işçinin
    /// filialıdır; FİLİALLAR ARASI kanalda isə danışığı başladan filial.
    /// <c>null</c> = mərkəzi ofis (işçinin <c>store_id</c>-si boşdur).
    /// </summary>
    Guid? StoreId = null,
    string StoreName = "");

/// <summary>SLA vəziyyəti — bağlı və açıq müraciətlər üçün fərqli mənada.</summary>
public enum SlaState
{
    OnTrack = 0,
    /// <summary>Hədəfin son 25%-i (Root parametri) — hələ pozulmayıb.</summary>
    AtRisk = 1,
    Breached = 2,
    /// <summary>Bağlanıb və hədəf pozulmayıb.</summary>
    Met = 3,
}

public static class SlaStateExtensions
{
    public static bool NeedsAttention(this SlaState s) => s is SlaState.AtRisk or SlaState.Breached;
    public static string LabelAz(this SlaState s) => s switch
    {
        SlaState.OnTrack => "Vaxtında",
        SlaState.AtRisk => "Risk altında",
        SlaState.Breached => "SLA pozulub",
        SlaState.Met => "Yerinə yetirildi",
        _ => s.ToString(),
    };
}

/// <summary>İnbox sətri — SLA vəziyyəti hesablanmış.</summary>
public sealed record TicketView(
    TicketRecord Record,
    SlaState ResponseSla,
    SlaState ResolutionSla,
    DateTimeOffset EvaluatedAt)
{
    public bool NeedsAttention => ResponseSla.NeedsAttention() || ResolutionSla.NeedsAttention();
    public bool IsAwaitingFirstReply => Record.FirstResponseAt is null && Record.ClosedAt is null;

    /// <summary>
    /// AÇIQ müraciətdə sayğac İŞLƏYİR — ölçü <see cref="EvaluatedAt"/>-a qədərdir.
    /// BAĞLANMIŞ müraciətdə isə bağlanma anına qədər — sonradan vaxt keçdikcə şişməməlidir.
    /// </summary>
    public double AgeHours
    {
        get
        {
            var end = Record.ClosedAt ?? EvaluatedAt;
            return Math.Max(0.0, (end - Record.CreatedAt).TotalHours);
        }
    }
}
