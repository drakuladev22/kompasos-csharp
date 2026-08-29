using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SyncConflicts;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 5 — offline sinxronizasiya konfliktlərinin manual həlli
/// (Python <c>sync_conflicts.py</c> köçürməsi).
/// <para>
/// <b>YAZI hüququdur (SEC-018):</b> qapı <see cref="Permission.CanResolveSyncConflicts"/> —
/// <c>can_view_employee_reports</c> DEYİL. Əvvəlki qapı Store Manager-ə DEFOLT verilirdi;
/// o, konflikt həlli adı altında bütün anti-fraud qatını yan keçə bilərdi. Yeni flag
/// <see cref="PermissionCatalog"/>-da <c>IsCameraOnly</c> işarəlidir və Store Manager-a
/// STRUKTUR olaraq verilə BİLMİR (CLAUDE.md §5).
/// </para>
/// <para>
/// <b>SIRA QƏSDƏNDİR:</b> ƏVVƏL konflikt SAHİBLƏNİR (resolve <c>resolved_at IS NULL</c> şərti
/// ilə), SONRA hədəf sətir yazılır. Yarış halında ikinci HR məlumata TOXUNMADAN geri qaytarılır.
/// </para>
/// </summary>
public sealed class SyncConflictsUseCase
{
    public const int DefaultInboxPageSize = 100;

    private readonly ISyncConflictRepository _repo;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public SyncConflictsUseCase(
        ISyncConflictRepository repo, IPermissionService permissions,
        IServerClock clock, IAuditLog audit)
    {
        _repo = repo; _permissions = permissions; _clock = clock; _audit = audit;
    }

    /// <summary>Həll gözləyən konfliktlər — audit-kritik olanlar əvvəldə.</summary>
    public async Task<IReadOnlyList<SyncConflict>> InboxAsync(
        Guid tenantId, Guid actorId, int? limit = null, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "sync_conflict.list", ct).ConfigureAwait(false);
        var items = await _repo.ListOpenAsync(scope, limit ?? DefaultInboxPageSize, ct).ConfigureAwait(false);
        return items
            .OrderByDescending(i => i.IsAuditCritical)
            .ThenBy(i => i.DetectedAt)
            .ToList();
    }

    public async Task<int> OpenCountAsync(Guid tenantId, Guid actorId, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "sync_conflict.count", ct).ConfigureAwait(false);
        return await _repo.OpenCountAsync(scope, ct).ConfigureAwait(false);
    }

    /// <summary>Konflikti bağlayır VƏ (KeptLocal halında) seçilmiş versiyanı hədəf sətrə TƏTBİQ EDİR.
    /// <para>
    /// <b>Batch D — Wave 12 D6 StoreScope integration:</b> <c>can_resolve_sync_conflicts</c>
    /// artıq CameraOnly-dir (Store Manager DAŞIYAMMIR — <see cref="PermissionCatalog"/>),
    /// amma scope check defense-in-depth ÜÇÜNCÜ qatdır: SEC-018 bir daha yoxlanır və
    /// gələcək çoxmağazalı sync konfliktləri üçün metod imzası hazırlanır. Konfliktin
    /// mağaza konteksti olmasa (<paramref name="conflictStoreId"/> null), yalnız tenant
    /// yoxlanır — audit əməliyyat siyahısındakı yer və dbTable ilə mağazanı təxmin edir.
    /// </para></summary>
    public async Task<ResolutionResult> ResolveAsync(
        StoreScope actorStoreScope,
        Guid? conflictStoreId,
        Guid tenantId, Guid actorId, Guid conflictId,
        ConflictResolution resolution, string note,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (conflictStoreId is Guid sid)
            actorStoreScope.Assert(sid, "sync_conflict.resolve");
        return await ResolveInternalAsync(tenantId, actorId, conflictId, resolution, note, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 12 D6: StoreScope overload istifadə et — konflikt həlli mağaza sərhədi assertion tələb olunur.")]
    public Task<ResolutionResult> ResolveAsync(
        Guid tenantId, Guid actorId, Guid conflictId,
        ConflictResolution resolution, string note,
        CancellationToken ct = default) =>
        ResolveInternalAsync(tenantId, actorId, conflictId, resolution, note, ct);

    private async Task<ResolutionResult> ResolveInternalAsync(
        Guid tenantId, Guid actorId, Guid conflictId,
        ConflictResolution resolution, string note,
        CancellationToken ct)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireAsync(scope, actorId, "sync_conflict.resolve", ct).ConfigureAwait(false);
        var cleaned = (note ?? string.Empty).Trim();
        if (cleaned.Length < SyncConflict.MinNoteLength)
            throw new ArgumentException(
                $"Həll qeydi minimum {SyncConflict.MinNoteLength} simvol olmalıdır.", nameof(note));

        var item = await _repo.GetAsync(scope, conflictId, ct).ConfigureAwait(false);
        if (item is null || item.TenantId != tenantId)
            throw new InvalidOperationException($"Konflikt qeydi tapılmadı: {conflictId}");

        // APPEND-ONLY YOXLAMASI HƏR ŞEYDƏN ƏVVƏLDİR: bağladıqdan sonra yazının mümkünsüzlüyünü
        // görsək, tranzaksiyanı boş yerə geri qaytarardıq.
        if (resolution.RequiresTargetWrite() && item.IsAppendOnly)
            throw new InvalidOperationException(
                $"'{item.TableName}' append-only cədvəldir — «{resolution.LabelAz()}» tətbiq edilə bilməz.");

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);

        // 1. SAHİBLƏNMƏ — `resolved_at IS NULL` şərti ilə. Hədəf yazısından ƏVVƏL olması qəsdəndir.
        var claimed = await _repo.ResolveAsync(scope, conflictId, resolution, actorId, now, cleaned, ct).ConfigureAwait(false);
        if (!claimed)
            throw new InvalidOperationException(
                $"Konflikt artıq bağlanıb — qərarı başqa istifadəçi yazıb: {conflictId}");

        // 2. TƏTBİQ — yalnız KeptLocal. Burada atılan istisna 1-ci addımı da geri qaytarır (eyni tranzaksiya).
        var written = 0;
        if (resolution.RequiresTargetWrite())
        {
            written = await _repo.ApplyLocalVersionAsync(scope, item.TableName, item.RecordId, item.LocalVersion, ct).ConfigureAwait(false);
            if (written == 0)
                throw new InvalidOperationException(
                    $"Yerli versiya hədəf sətrə yazılmadı — sətir tapılmadı və ya yazılası sütun qalmadı: {item.TableName}/{item.RecordId}");
        }

        await _audit.WriteAsync(
            $"sync_conflict.resolved:{item.TableName}:{item.RecordId}:{resolution.StandingVersion()}", actorId, TenantScope.Root, ct).ConfigureAwait(false);

        return new ResolutionResult(
            Item: item,
            Resolution: resolution,
            AppliedVersion: resolution.StandingVersion(),
            TargetRowsWritten: written,
            ManualCorrectionRequired: resolution == ConflictResolution.Merged);
    }

    private async Task RequireAsync(TenantScope scope, Guid actorId, string auditKey, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanResolveSyncConflicts, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"{auditKey}.denied", actorId, TenantScope.Root, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_resolve_sync_conflicts» səlahiyyəti yoxdur.");
    }
}

public sealed record ResolutionResult(
    SyncConflict Item, ConflictResolution Resolution,
    string AppliedVersion, int TargetRowsWritten, bool ManualCorrectionRequired);

/// <summary>Sync konflikt repository portu.
/// <remarks>Wave 10 B: köhnə imzalar [Obsolete] — TenantScope-a keç.</remarks></summary>
public interface ISyncConflictRepository
{
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<SyncConflict?> GetAsync(Guid conflictId, CancellationToken ct = default);
    Task<SyncConflict?> GetAsync(TenantScope tenantScope, Guid conflictId, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return GetAsync(conflictId, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<IReadOnlyList<SyncConflict>> ListOpenAsync(Guid tenantId, int limit, CancellationToken ct = default);
    Task<IReadOnlyList<SyncConflict>> ListOpenAsync(TenantScope tenantScope, int limit, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ListOpenAsync(tenantScope?.TenantId ?? Guid.Empty, limit, ct);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<int> OpenCountAsync(Guid tenantId, CancellationToken ct = default);
    Task<int> OpenCountAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return OpenCountAsync(tenantScope?.TenantId ?? Guid.Empty, ct);
#pragma warning restore CS0618
    }

    /// <summary>Konflikti bağlayır (<c>resolved_at IS NULL</c> şərti ilə sahiblənmə).
    /// <c>true</c> = bu çağırış konflikti bağladı; <c>false</c> = artıq bağlı idi.</summary>
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<bool> ResolveAsync(Guid conflictId, ConflictResolution resolution,
        Guid resolvedBy, DateTimeOffset resolvedAt, string note, CancellationToken ct = default);
    Task<bool> ResolveAsync(TenantScope tenantScope, Guid conflictId, ConflictResolution resolution,
        Guid resolvedBy, DateTimeOffset resolvedAt, string note, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ResolveAsync(conflictId, resolution, resolvedBy, resolvedAt, note, ct);
#pragma warning restore CS0618
    }

    /// <summary>Yerli versiyanı HƏDƏF sətrə yazır — yazılan sətir sayını qaytarır.
    /// <c>0</c> = hədəf sətir tapılmadı (çağıran istisna atır).</summary>
    [Obsolete("Wave 10 B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<int> ApplyLocalVersionAsync(string tableName, string recordId,
        IReadOnlyDictionary<string, object?> localVersion, CancellationToken ct = default);
    Task<int> ApplyLocalVersionAsync(TenantScope tenantScope, string tableName, string recordId,
        IReadOnlyDictionary<string, object?> localVersion, CancellationToken ct = default)
    {
#pragma warning disable CS0618
        return ApplyLocalVersionAsync(tableName, recordId, localVersion, ct);
#pragma warning restore CS0618
    }
}
