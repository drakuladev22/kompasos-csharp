using System;
using System.Collections.Generic;
using System.Text.Json;

namespace KompasOS.Core.Domain.Audit;

/// <summary>
/// SPEC bölmə 8, Faza 6.3 — audit_logs oxu-modeli.
/// <para>
/// <b>Ekranın birbaşa repo çağırması niyə pisdir:</b> səlahiyyət yoxlaması UI-da qalır və
/// başqa çağırış nöqtəsi (plugin, hesabat) onu yan keçə bilər. Ona görə use case-də
/// mərkəzləşdirilir və baxışın özü də audit-lənir (AUDIT_LOG_VIEWED sətri).
/// </para>
/// </summary>
public sealed record AuditEntry(
    long EntryId,
    DateTimeOffset OccurredAt,
    Guid? ActorId,
    string ActorName,
    string Action,
    string EntityType,
    string? EntityId,
    string? Reason,
    string? BeforeStateJson,
    string? AfterStateJson,
    string? MachineName,
    string? AppVersion)
{
    /// <summary>«Detalları aç» düyməsi göstərilməlidirmi.</summary>
    public bool HasStateDiff =>
        !string.IsNullOrEmpty(BeforeStateJson) || !string.IsNullOrEmpty(AfterStateJson);
}

/// <summary>
/// Ekranın süzgəc vəziyyəti. Hamısı istəyə bağlıdır; heç biri verilməyibsə son N sətir gəlir.
/// </summary>
public sealed record AuditFilter(
    string? Action = null,
    string? EntityType = null,
    Guid? ActorId = null,
    DateTimeOffset? Since = null,
    DateTimeOffset? Until = null,
    string Search = "",
    int Limit = 50,
    int Offset = 0)
{
    /// <summary>
    /// Həddi aşan Limit sükutla kəsilir — ekranın donmasının qarşısını alır.
    /// MaxPageSize səhifə ölçüsünün TAVANIDIR (Root parametri).
    /// </summary>
    public AuditFilter Normalized(int maxPageSize)
    {
        var limit = Math.Max(1, Math.Min(Limit, Math.Max(1, maxPageSize)));
        var offset = Math.Max(0, Offset);
        if (limit == Limit && offset == Offset) return this;
        return this with { Limit = limit, Offset = offset };
    }

    /// <summary>Audit sətrində yalnız süzgəc parametrləri yazılır, nəticə yox — sətir yüngül qalmalıdır.</summary>
    public string ToAuditStateJson(int resultCount)
    {
        var payload = new Dictionary<string, object?>
        {
            ["action"] = Action,
            ["entity_type"] = EntityType,
            ["actor_id"] = ActorId?.ToString(),
            ["since"] = Since?.ToString("O"),
            ["until"] = Until?.ToString("O"),
            ["search"] = string.IsNullOrEmpty(Search) ? null : Search,
            ["limit"] = Limit,
            ["offset"] = Offset,
            ["result_count"] = resultCount,
        };
        return JsonSerializer.Serialize(payload);
    }
}

/// <summary>Səhifələnmiş nəticə.</summary>
public sealed record AuditPage(
    IReadOnlyList<AuditEntry> Entries,
    int Total,
    AuditFilter Filters)
{
    public bool HasMore => Filters.Offset + Entries.Count < Total;
}
