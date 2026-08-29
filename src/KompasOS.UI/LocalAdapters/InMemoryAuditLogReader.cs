using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.UseCases;

namespace KompasOS.UI.LocalAdapters;

/// <summary>
/// Müvəqqəti UI-tərəf stub — həqiqi <see cref="IAuditLogReader"/> implementasiyası
/// (audit_logs cədvəlini oxuyan Npgsql adapter) hələ Infrastructure qatına düşməyib.
/// Data agent sonrakı iterasiyada bunu SupabaseAuditLogReader ilə əvəz edir; DI qeydini
/// dəyişməklə keçid tamamlanır.
/// </summary>
public sealed class InMemoryAuditLogReader : IAuditLogReader
{
    private readonly List<AuditEntry> _entries = Seed();

    public Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
        AuditFilter filters, CancellationToken cancellationToken = default)
    {
        IEnumerable<AuditEntry> q = _entries;
        if (!string.IsNullOrWhiteSpace(filters.Action))
            q = q.Where(e => e.Action.Contains(filters.Action, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(filters.EntityType))
            q = q.Where(e => string.Equals(e.EntityType, filters.EntityType, StringComparison.OrdinalIgnoreCase));
        if (filters.ActorId is Guid aid)
            q = q.Where(e => e.ActorId == aid);
        if (filters.Since is DateTimeOffset since)
            q = q.Where(e => e.OccurredAt >= since);
        if (filters.Until is DateTimeOffset until)
            q = q.Where(e => e.OccurredAt <= until);
        if (!string.IsNullOrWhiteSpace(filters.Search))
        {
            var s = filters.Search;
            q = q.Where(e =>
                e.Action.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                (e.Reason ?? "").Contains(s, StringComparison.OrdinalIgnoreCase) ||
                (e.ActorName ?? "").Contains(s, StringComparison.OrdinalIgnoreCase));
        }
        var ordered = q.OrderByDescending(e => e.OccurredAt).ToList();
        var total = ordered.Count;
        var page = ordered.Skip(filters.Offset).Take(filters.Limit).ToList();
        return Task.FromResult<(IReadOnlyList<AuditEntry>, int)>((page, total));
    }

    public Task<IReadOnlyList<string>> DistinctActionsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(
            _entries.Select(e => e.Action).Distinct().OrderBy(a => a).ToList());

    private static List<AuditEntry> Seed()
    {
        var now = DateTimeOffset.UtcNow;
        var actor = Guid.NewGuid();
        return new List<AuditEntry>
        {
            new(1001, now.AddMinutes(-3), actor, "root@kompas", "AUDIT_LOG_VIEWED", "audit_logs", null, null, null, null, Environment.MachineName, "1.0.0"),
            new(1000, now.AddMinutes(-9), actor, "root@kompas", "root.set", "system_limits", "AUTO_LOGOUT_MIN", "Kiosk qərar", null, "30", Environment.MachineName, "1.0.0"),
            new(999, now.AddHours(-1), actor, "hr@kompas", "employee.updated", "employees", Guid.NewGuid().ToString(), null, null, null, Environment.MachineName, "1.0.0"),
        };
    }
}
