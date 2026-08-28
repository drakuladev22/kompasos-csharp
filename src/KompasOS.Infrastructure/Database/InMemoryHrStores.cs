using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Staffing;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Database;

// HR/Users cluster (Wave 2) in-memory fallback impl-ləri. Səbəb: use case-lər DI
// konteynerdə həmişə boot olmalıdır — real Supabase impl-i konfiqurasiya olunmayanda
// (kompasos.* cədvəlləri hələ tətbiq edilməmişsə) app minimal fallback ilə açılsın.
// Restart-da itir. Real impl-lər SupabasePositionRepository və s.-də.

/// <summary>
/// <c>kompasos.positions</c>-a yazacaq real impl yerinə in-memory.
/// <para>
/// <b>Niyə <c>ConcurrentDictionary</c>:</b> UI eyni anda bir neçə view-dan (rol siyahısı,
/// flag redaktoru) oxuyub yaza bilər. Şüursuz lock-lardansa BCL-in atomik CAS-ı.
/// </para>
/// </summary>
public sealed class InMemoryPositionRepository : IPositionRepository
{
    private readonly ConcurrentDictionary<Guid, Position> _byId = new();

    public Task<Position?> GetByIdAsync(Guid tenantId, Guid positionId, CancellationToken ct = default) =>
        Task.FromResult(_byId.TryGetValue(positionId, out var p) && MatchesTenant(p, tenantId) ? p : null);

    public Task<Position?> GetByCodeAsync(Guid? tenantId, string code, CancellationToken ct = default)
    {
        var norm = (code ?? string.Empty).Trim().ToUpperInvariant();
        foreach (var p in _byId.Values)
            if (p.Code == norm && MatchesTenant(p, tenantId))
                return Task.FromResult<Position?>(p);
        return Task.FromResult<Position?>(null);
    }

    public Task<IReadOnlyList<Position>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = new List<Position>();
        foreach (var p in _byId.Values)
            if (MatchesTenant(p, tenantId))
                list.Add(p);
        return Task.FromResult<IReadOnlyList<Position>>(list);
    }

    public Task SaveAsync(Position position, CancellationToken ct = default)
    {
        _byId[position.Id] = position;
        return Task.CompletedTask;
    }

    // Sistem rolları (TenantId = null) hər tenant üçün görünür — SPEC §3 defolt 7 rolu
    // hər müştəri arasında paylaşılır, tenant-per-tenant duplikatı yaradılmır.
    private static bool MatchesTenant(Position p, Guid? tenantId) =>
        p.TenantId is null || tenantId is null || p.TenantId == tenantId;
}

/// <summary>
/// <c>kompasos.employee_documents</c>-a yazacaq real impl yerinə in-memory.
/// <para>
/// <b>Fiziki DELETE yoxdur:</b> <see cref="EmployeeDocument.Deactivate"/> yeganə yol —
/// bu impl-də də «Save with IsActive=false» ilə model olur, sətir mapdan silinmir.
/// </para>
/// </summary>
public sealed class InMemoryEmployeeDocumentRepository : IEmployeeDocumentRepository
{
    private readonly ConcurrentDictionary<Guid, EmployeeDocument> _byId = new();

    public Task<EmployeeDocument?> GetByIdAsync(Guid tenantId, Guid documentId, CancellationToken ct = default) =>
        Task.FromResult(_byId.TryGetValue(documentId, out var d) && d.TenantId == tenantId ? d : null);

    public Task<IReadOnlyList<EmployeeDocument>> ListForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var list = new List<EmployeeDocument>();
        foreach (var d in _byId.Values)
            if (d.TenantId == tenantId && d.EmployeeId == employeeId)
                list.Add(d);
        return Task.FromResult<IReadOnlyList<EmployeeDocument>>(list);
    }

    public Task<IReadOnlyList<EmployeeDocument>> ListBlockingForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
    {
        var list = new List<EmployeeDocument>();
        foreach (var d in _byId.Values)
            if (d.TenantId == tenantId && d.EmployeeId == employeeId && d.IsActive && d.IsBlocking)
                list.Add(d);
        return Task.FromResult<IReadOnlyList<EmployeeDocument>>(list);
    }

    public Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(Guid tenantId, DateOnly asOf, int windowDays, CancellationToken ct = default)
    {
        // «Bitmə pəncərəsi» = [asOf, asOf + windowDays]. SƏRHƏD: müddətsiz sənəd (ExpiryDate=null)
        // bu siyahıda YOXDUR — xəbərdarlıq mənasız olardı.
        var threshold = asOf.AddDays(Math.Max(0, windowDays));
        var list = new List<EmployeeDocument>();
        foreach (var d in _byId.Values)
        {
            if (d.TenantId != tenantId || !d.IsActive || d.ExpiryDate is null) continue;
            var exp = d.ExpiryDate.Value;
            if (exp >= asOf && exp <= threshold) list.Add(d);
        }
        return Task.FromResult<IReadOnlyList<EmployeeDocument>>(list);
    }

    public Task SaveAsync(EmployeeDocument document, CancellationToken ct = default)
    {
        _byId[document.Id] = document;
        return Task.CompletedTask;
    }
}

/// <summary>
/// <c>kompasos.staffing_pattern_suggestions</c>-a yazacaq real impl yerinə in-memory.
/// <para>
/// <b>UPSERT semantikası:</b> (tenant, store, iso_weekday) unikaldır — eyni açarla
/// ikinci <see cref="SaveAsync"/> əvvəlkinin ÜZƏRİNƏ YAZILIR (yeni sətir DEYİL),
/// çünki suggestion həftə-günü üçün TƏK CARİ nəticədir (səhər hər çağırışdan sonra yenilənir).
/// </para>
/// </summary>
public sealed class InMemoryStaffingPatternRepository : IStaffingPatternRepository
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Store, int IsoWeekday), StaffingPatternSuggestion> _byKey = new();

    public Task SaveAsync(StaffingPatternSuggestion suggestion, CancellationToken ct = default)
    {
        _byKey[(suggestion.TenantId, suggestion.StoreId, suggestion.IsoWeekday)] = suggestion;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StaffingPatternSuggestion>> ListForStoreAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
    {
        var list = new List<StaffingPatternSuggestion>();
        foreach (var s in _byKey.Values)
            if (s.TenantId == tenantId && s.StoreId == storeId)
                list.Add(s);
        return Task.FromResult<IReadOnlyList<StaffingPatternSuggestion>>(list);
    }
}

/// <summary>
/// <c>attendance_records</c>-dan gün-gün oxuyacaq real impl yerinə boş provider.
/// <para>
/// <b>Niyə boş, "0" YOX:</b> müşahidə olmayan gün siyahıda OLMAMALIDIR — SPEC-in
/// «məlumat yoxdur ≠ 0 nəfər» qaydası (<see cref="StaffingPatternUseCase"/>-də təsvir olunub).
/// Boş siyahı fallback dördbucaqı: use case həftə-günü ortalamalarını hesablamır.
/// </para>
/// </summary>
public sealed class InMemoryStaffingHistoryProvider : IStaffingHistoryProvider
{
    public Task<IReadOnlyList<StoreDayHeadcount>> HeadcountByDayAsync(
        Guid tenantId, Guid storeId, DateOnly since, DateOnly until, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<StoreDayHeadcount>>(Array.Empty<StoreDayHeadcount>());
}

/// <summary>
/// <c>kompasos.backup_records</c>-dan oxuyacaq real impl yerinə in-memory.
/// <para>
/// Test/dev üçün əl ilə <see cref="Records"/>-a insert oluna bilər — sonra
/// <see cref="BackupAccessUseCase"/>-in «Bərpa nöqtəsi» ekranı işləyir.
/// </para>
/// </summary>
public sealed class InMemoryBackupCatalog : IBackupCatalog
{
    public List<BackupRecord> Records { get; } = new();

    public Task<IReadOnlyList<BackupRecord>> ListAvailableAsync(Guid tenantId, int limit, CancellationToken ct = default)
    {
        var list = new List<BackupRecord>();
        foreach (var r in Records)
        {
            if (r.TenantId != tenantId) continue;
            list.Add(r);
            if (list.Count >= limit) break;
        }
        return Task.FromResult<IReadOnlyList<BackupRecord>>(list);
    }
}

/// <summary>
/// <c>NightlyBackupService</c>-in yerinə keçici in-memory. Confirmation ifadəsi
/// burada YOXLANMIR (SPEC və interfeys şərhi kimi: son qapı real servisdədir).
/// <para>
/// Manual «İndi Nüsxə Yarat» sətir yaradır və <see cref="InMemoryBackupCatalog"/>-a
/// ötürülən <see cref="Records"/>-a əlavə edir — beləliklə iki impl bir prosesdə
/// eyni saxlama laylığını görür.
/// </para>
/// </summary>
public sealed class InMemoryBackupOperations : IBackupOperations
{
    private readonly InMemoryBackupCatalog _catalog;
    // FALLBACK: həqiqi mənbə system_limits.BACKUP_RETENTION_DAYS-dir; DI wire olunanadək 30.
    private const int DefaultRetentionDays = 30;

    public InMemoryBackupOperations(InMemoryBackupCatalog catalog) => _catalog = catalog;

    public Task<BackupRecord> CreateAsync(Guid tenantId, BackupType backupType, CancellationToken ct = default)
    {
        var record = new BackupRecord(
            id: Guid.NewGuid(),
            tenantId: tenantId,
            // In-memory olduğu üçün storage təsviri sətirlə imitasiya edilir.
            storageRef: $"mem://{tenantId:N}/{DateTimeOffset.UtcNow:yyyyMMddHHmmss}",
            sizeBytes: 0,
            checksum: "sha256:mem-placeholder",
            backupType: backupType,
            createdAt: DateTimeOffset.UtcNow,
            retentionDays: DefaultRetentionDays);
        _catalog.Records.Add(record);
        return Task.FromResult(record);
    }

    public Task RestoreAsync(BackupRecord record, string targetDsn, string confirmation, Guid actorId, CancellationToken ct = default)
    {
        // In-memory-də bərpa yalnız audit boruna simvoldur — real servis DSN-ə basıb DB restore edir.
        return Task.CompletedTask;
    }
}
