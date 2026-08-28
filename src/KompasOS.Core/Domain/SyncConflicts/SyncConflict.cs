using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.SyncConflicts;

/// <summary>Konflikt həlli seçimi — DB <c>CHECK</c> ilə eyni dəyərlər.</summary>
public enum ConflictResolution
{
    /// <summary>Yerli (offline) versiya HƏDƏF sətrə yazılmalıdır (konflikt anında hədəfdə UZAQ versiya durur).</summary>
    KeptLocal = 0,
    /// <summary>Bulud versiyası saxlanılır — boş əməliyyat (hədəfdə onsuz da uzaq versiya durur).</summary>
    KeptRemote = 1,
    /// <summary>Birləşdirmə ƏL İLƏ aparılacaq — audit sətrində açıq qalan iş görünür.</summary>
    Merged = 2,
}

/// <summary>
/// SPEC bölmə 5 — offline sinxronizasiya konflikti (Python <c>sync_conflicts.py</c> köçürməsi).
/// <para>
/// <b>Konflikt anında hədəf sətirdə UZAQ (bulud) versiya durur</b> — offline yazı hədəfə heç
/// vaxt düşmür, çünki <c>OfflineSyncService._apply()</c> divergensiyanı görəndə DƏRHAL geri qayıdır.
/// Bu FAKT üç həll variantının mənasını təyin edir:
/// (KeptLocal → yerli faktiki yazılır; KeptRemote → boş əməliyyat; Merged → əl ilə).
/// </para>
/// <para>
/// <b>AUDIT-KRİTİK cədvəllər:</b> <c>leave_requests</c>, <c>fines</c>, <c>audit_logs</c> —
/// bölmə 5. Ekran onlarda XƏBƏRDARLIQ nişanı göstərir.
/// </para>
/// <para>
/// <b>APPEND-ONLY cədvəllər:</b> <c>audit_logs</c> — <see cref="ConflictResolution.KeptLocal"/>
/// tətbiq edilə BİLMƏZ (DB trigger-i də bloklayır, SEC-007).
/// </para>
/// </summary>
public sealed class SyncConflict : AggregateRoot
{
    /// <summary>Həll qeydinin minimum uzunluğu — «qərar səbəbini yazın».</summary>
    public const int MinNoteLength = 5;

    public static readonly IReadOnlySet<string> AuditCriticalTables =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "leave_requests", "fines", "audit_logs" };

    public static readonly IReadOnlySet<string> AppendOnlyTables =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "audit_logs" };

    public SyncConflict(
        Guid conflictId, Guid tenantId, string tableName, string recordId,
        IReadOnlyDictionary<string, object?> localVersion,
        IReadOnlyDictionary<string, object?> remoteVersion,
        DateTimeOffset detectedAt)
    {
        if (string.IsNullOrWhiteSpace(tableName))
            throw new ArgumentException("tableName boş ola bilməz.", nameof(tableName));
        if (string.IsNullOrWhiteSpace(recordId))
            throw new ArgumentException("recordId boş ola bilməz.", nameof(recordId));
        if (detectedAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("detectedAt UTC ofsetlə verilməlidir.", nameof(detectedAt));

        Id = conflictId; TenantId = tenantId;
        TableName = tableName; RecordId = recordId;
        LocalVersion = localVersion; RemoteVersion = remoteVersion;
        DetectedAt = detectedAt;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public string TableName { get; }
    public string RecordId { get; }
    public IReadOnlyDictionary<string, object?> LocalVersion { get; }
    public IReadOnlyDictionary<string, object?> RemoteVersion { get; }
    public DateTimeOffset DetectedAt { get; }

    public bool IsAuditCritical => AuditCriticalTables.Contains(TableName);
    public bool IsAppendOnly => AppendOnlyTables.Contains(TableName);

    /// <summary>Yalnız FƏRQLİ sahələr — ekran onları vurğulayır.</summary>
    public IReadOnlyList<string> DifferingFields()
    {
        var keys = new HashSet<string>(LocalVersion.Keys);
        keys.UnionWith(RemoteVersion.Keys);
        var result = new List<string>();
        foreach (var key in keys)
        {
            var l = LocalVersion.TryGetValue(key, out var lv) ? lv : null;
            var r = RemoteVersion.TryGetValue(key, out var rv) ? rv : null;
            if (!Equals(l, r)) result.Add(key);
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }
}

public static class ConflictResolutionExtensions
{
    /// <summary>Hədəf sətrə FAKTİKİ yazı lazımdırmı — YALNIZ <see cref="ConflictResolution.KeptLocal"/>.</summary>
    public static bool RequiresTargetWrite(this ConflictResolution r) => r == ConflictResolution.KeptLocal;

    /// <summary>Həlldən SONRA hədəf sətirdə DURAN versiya (audit izinin əsası).</summary>
    public static string StandingVersion(this ConflictResolution r) =>
        r == ConflictResolution.KeptLocal ? "LOCAL" : "REMOTE";

    public static string LabelAz(this ConflictResolution r) => r switch
    {
        ConflictResolution.KeptLocal => "Mağazadakı versiya saxlanıldı",
        ConflictResolution.KeptRemote => "Buluddakı versiya saxlanıldı",
        ConflictResolution.Merged => "Hər iki versiyadan birləşdirildi",
        _ => r.ToString(),
    };
}
