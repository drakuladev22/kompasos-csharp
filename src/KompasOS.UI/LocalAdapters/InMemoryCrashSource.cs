using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Developer;

namespace KompasOS.UI.LocalAdapters;

/// <summary>
/// crash_reports oxu portu — həqiqi impl (mərkəzi vendor DB-dən çəkmə) Infrastructure qatına
/// hələ düşməyib. Bu UI-tərəf adapter dəyər göstərmək üçün örnək sətirlər verir; data agent
/// SupabaseCrashSource yazdıqda DI qeydini dəyişməklə tam işə düşür.
/// </summary>
public interface ICrashSource
{
    Task<IReadOnlyList<CrashRecord>> RecentAsync(int lookbackDays = 7, CancellationToken ct = default);
}

public sealed class InMemoryCrashSource : ICrashSource
{
    public Task<IReadOnlyList<CrashRecord>> RecentAsync(int lookbackDays = 7, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var records = new List<CrashRecord>
        {
            new("fp-a1", "NullReferenceException", "1.0.3", "tenant-anon-01", now.AddHours(-2)),
            new("fp-a1", "NullReferenceException", "1.0.3", "tenant-anon-02", now.AddHours(-4)),
            new("fp-a1", "NullReferenceException", "1.0.3", "tenant-anon-03", now.AddHours(-8)),
            new("fp-a1", "NullReferenceException", "1.0.3", "tenant-anon-04", now.AddHours(-11)),
            new("fp-b2", "TimeoutException", "1.0.3", "tenant-anon-02", now.AddHours(-9)),
            new("fp-b2", "TimeoutException", "1.0.3", "tenant-anon-02", now.AddDays(-1)),
            new("fp-c3", "InvalidOperationException", "1.0.2", "tenant-anon-05", now.AddDays(-2)),
        };
        return Task.FromResult<IReadOnlyList<CrashRecord>>(records);
    }
}
