using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Backup;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 7 / Faza 5.1 — Özünə-xidmət ehtiyat nüsxə/bərpa qapısı
/// (Python <c>backup_access.py</c> köçürməsi).
/// <para>
/// <b>Niyə ayrı qat:</b> <c>NightlyBackupService</c> gecə planlayıcısı tərəfindən
/// insan aktoru olmadan da çağırılır — orada səlahiyyət yoxlaması OLMAMALIDIR.
/// GUI-dən gələn «Bərpa Et» düyməsi insan qərarıdır və <see cref="Permission.CanManageBackups"/>
/// tələb edir. Bu qapı infrastrukturun ÜSTÜNDƏ qurulur; servis toxunulmaz qalır.
/// </para>
/// <para>
/// <b>İki qat:</b> flag qatı (<see cref="Permission.CanManageBackups"/>) YETƏRLİDİR,
/// rol qatı (Root/CEO) DEFANS-İN-DEPTH üçün AÇIQ saxlanılır — CEO müştərinin ən yüksək
/// hesabıdır və <c>Root</c>-un köməyi olmadan öz backup-ını bərpa etməlidir.
/// </para>
/// <para>
/// <b>Təsdiq ifadəsi burada da keçir:</b> <c>Restore</c> <paramref name="confirmation"/>-ı
/// olduğu kimi servisə ötürür və onu ÖZÜ yoxlamır. İki yerdə yoxlamaq eyni qaydanın
/// iki nüsxəsini yaradardı; servisdəki yoxlama son qapıdır və hər çağırış yolunda işləyir.
/// </para>
/// </summary>
public sealed class BackupAccessUseCase
{
    /// <summary>FALLBACK — həqiqi mənbə <c>system_limits</c>: <c>BACKUP_HISTORY_PAGE_SIZE</c>.</summary>
    public const int DefaultHistoryLimit = 20;

    private readonly IBackupCatalog _catalog;
    private readonly IBackupOperations _operations;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public BackupAccessUseCase(
        IBackupCatalog catalog, IBackupOperations operations,
        IServerClock clock, IAuditLog audit)
    {
        _catalog = catalog;
        _operations = operations;
        _clock = clock;
        _audit = audit;
    }

    public async Task<IReadOnlyList<RestorePoint>> RestorePointsAsync(
        Guid tenantId, Employee actor, int limit = DefaultHistoryLimit, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        Require(actor, now);

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var records = await _catalog.ListAvailableAsync(TenantScope.Create(tenantId), limit, ct).ConfigureAwait(false);
        var points = new List<RestorePoint>(records.Count);
        foreach (var r in records)
        {
            var createdOn = DateOnly.FromDateTime(r.CreatedAt.UtcDateTime);
            points.Add(new RestorePoint(r, LabelFor(createdOn, today), r.IsExpiredOn(today)));
        }
        return points;
    }

    /// <summary>«İndi Nüsxə Yarat» — planlaşdırılmış gecə nüsxəsindən ƏLAVƏ.</summary>
    public async Task<BackupRecord> CreateNowAsync(
        Guid tenantId, Employee actor, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Untrusted clock — manual backup icra edilə bilməz.");
        Require(actor, now);

        var record = await _operations.CreateAsync(TenantScope.Create(tenantId), BackupType.Manual, ct).ConfigureAwait(false);
        await _audit.WriteAsync("backup.created_manually", actor.Id, auditScope, ct).ConfigureAwait(false);
        return record;
    }

    /// <summary>
    /// «Əvvəlki tarixə Bərpa Et» — audit sətri ƏMƏLİYYATDAN ƏVVƏL yazılır:
    /// bərpa uğursuz olsa belə «kim bu düyməni basdı?» sualı cavablanmalıdır.
    /// </summary>
    public async Task RestoreAsync(
        Guid tenantId, Employee actor, BackupRecord record,
        string targetDsn, string confirmation, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (record is null) throw new ArgumentNullException(nameof(record));
        if (string.IsNullOrWhiteSpace(targetDsn))
            throw new ArgumentException("Hədəf DSN boş ola bilməz.", nameof(targetDsn));

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Untrusted clock — restore icra edilə bilməz.");
        Require(actor, now);

        await _audit.WriteAsync("backup.restore_requested", actor.Id, auditScope, ct).ConfigureAwait(false);
        await _operations.RestoreAsync(TenantScope.Create(tenantId), record, targetDsn, confirmation, actor.Id, ct).ConfigureAwait(false);
        await _audit.WriteAsync("backup.restore_completed", actor.Id, auditScope, ct).ConfigureAwait(false);
    }

    private static void Require(Employee actor, DateTimeOffset now)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));
        if (!actor.HasPermission(Permission.CanManageBackups, now))
            throw new UnauthorizedAccessException(
                "«can_manage_backups» səlahiyyəti yoxdur.");
        var role = actor.Position.EffectiveSystemRole;
        if (role != SystemRole.Root && role != SystemRole.Ceo)
            throw new UnauthorizedAccessException(
                "Ehtiyat nüsxə/bərpa YALNIZ Root və ya CEO tərəfindən icra edilə bilər (SPEC bölmə 7).");
    }

    private static string LabelFor(DateOnly createdOn, DateOnly today)
    {
        var delta = today.DayNumber - createdOn.DayNumber;
        if (delta <= 0) return "Bu gün";
        if (delta == 1) return "Dünən";
        return $"{createdOn:dd.MM.yyyy} ({delta} gün əvvəl)";
    }
}

public sealed record RestorePoint(BackupRecord Record, string LabelAz, bool IsExpired)
{
    public double SizeMb => Math.Round(Record.SizeBytes / (1024.0 * 1024.0), 1);
}
