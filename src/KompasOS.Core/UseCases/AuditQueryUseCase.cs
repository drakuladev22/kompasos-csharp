using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 8, Faza 6.3 — Audit Log Viewer arxa tərəfi.
/// <para>
/// «Baxış özü də audit-lənir» qaydası: audit-ə çıxışı olan şəxs eyni zamanda ən çox
/// məlumat toplaya bilən şəxsdir; kimin nə vaxt hansı süzgəclə baxdığı sonradan
/// sual oluna bilər. Sətir yüngüldür — yalnız süzgəc parametrləri və nəticə sayı.
/// </para>
/// </summary>
public sealed class AuditQueryUseCase
{
    /// <summary>Səhifə tavanı — fallback (həqiqi mənbə system_limits.AUDIT_LOG_MAX_PAGE_SIZE).</summary>
    public const int DefaultMaxPageSize = 500;

    /// <summary>Ümumi defolt səhifə ölçüsü — fallback (system_limits.AUDIT_LOG_DEFAULT_PAGE_SIZE).</summary>
    public const int DefaultPageSize = 50;

    private readonly IAuditLogReader _reader;
    private readonly IAuditLog _audit;
    private readonly IServerClock _clock;
    private readonly IPermissionService _permissions;

    public AuditQueryUseCase(
        IAuditLogReader reader, IAuditLog audit,
        IServerClock clock, IPermissionService permissions)
    {
        _reader = reader;
        _audit = audit;
        _clock = clock;
        _permissions = permissions;
    }

    /// <summary>Süzülmüş audit səhifəsi qaytarır; baxış audit-lənir.</summary>
    public async Task<AuditQueryResult> SearchAsync(
        Guid actorId,
        AuditFilter? filters = null,
        int? maxPageSizeOverride = null,
        int? defaultPageSizeOverride = null,
        CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("audit.view.untrusted_clock", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            return new AuditQueryResult(AuditQueryOutcome.UntrustedClock, null);
        }

        if (!await _permissions.HasPermissionAsync(TenantScope.Root, actorId, PermissionCatalog.DbKey(Permission.CanViewAuditLogs), ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync("audit.view.denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            return new AuditQueryResult(AuditQueryOutcome.Denied, null);
        }

        var maxPage = maxPageSizeOverride ?? DefaultMaxPageSize;
        var defPage = defaultPageSizeOverride ?? DefaultPageSize;

        // HƏR SORĞUDA yenidən oxunur — Root tavanı endirən kimi növbəti səhifə yeni hədlə gəlməlidir.
        filters ??= new AuditFilter(Limit: defPage);
        var applied = filters.Normalized(maxPage);

        var (entries, total) = await _reader.QueryPageAsync(applied, ct).ConfigureAwait(false);

        await _audit.WriteAsync($"AUDIT_LOG_VIEWED:{applied.ToAuditStateJson(entries.Count)}", actorId, TenantScope.Root, ct).ConfigureAwait(false);

        return new AuditQueryResult(
            AuditQueryOutcome.Ok,
            new AuditPage(entries, total, applied));
    }

    /// <summary>Süzgəc dropdown-u üçün mövcud action adları — baxış hüququ eynidir.</summary>
    public async Task<IReadOnlyList<string>> AvailableActionsAsync(Guid actorId, CancellationToken ct = default)
    {
        if (!await _permissions.HasPermissionAsync(TenantScope.Root, actorId, PermissionCatalog.DbKey(Permission.CanViewAuditLogs), ct)
                .ConfigureAwait(false))
            return Array.Empty<string>();
        return await _reader.DistinctActionsAsync(ct).ConfigureAwait(false);
    }
}

public enum AuditQueryOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    Denied = 2,
}

public sealed record AuditQueryResult(AuditQueryOutcome Outcome, AuditPage? Page);

/// <summary>
/// audit_logs oxuma portu. Yazma portundan (<see cref="IAuditLog"/>) AYRIDIR:
/// yazma hər use case-də lazımdır, oxuma yalnız bir ekranda.
/// </summary>
public interface IAuditLogReader
{
    /// <summary>Bir sorğuda həm səhifə, həm ümumi say (PERF-5: iki gediş-gəliş bir birləşir).</summary>
    Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
        AuditFilter filters, CancellationToken cancellationToken = default);

    /// <summary>Dropdown-u doldurmaq üçün distinct action adları.</summary>
    Task<IReadOnlyList<string>> DistinctActionsAsync(CancellationToken cancellationToken = default);
}
