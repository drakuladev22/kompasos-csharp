using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Domain.Policies;

/// <summary>
/// Portu: <c>system_limits</c> cədvəlindən limit dəyərini tipləşmiş formada oxumaq.
/// Domen bu portu istifadə edir — DB-yə birbaşa müraciət etmir (CLAUDE.md §3).
/// </summary>
public interface ISystemLimits
{
    /// <summary>Mətn dəyəri qaytarır. Tapılmasa <see cref="DefaultLimits"/>-dən fallback.</summary>
    ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken cancellationToken = default);

    /// <summary>Tam ədəd oxu. Parse alınmasa fallback.</summary>
    ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken cancellationToken = default);

    /// <summary>Onluq (Decimal) oxu. Money hesablamaları üçün.</summary>
    ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken cancellationToken = default);

    /// <summary>Boolean oxu — "1"/"0", "true"/"false", "yes"/"no" qəbul olunur.</summary>
    ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken cancellationToken = default);
}

/// <summary>
/// DEFAULT_LIMITS-dən yalnız fallback oxu. Test/erkən-boot rejiminə uyğundur.
/// DB oxusu <c>SupabaseSystemLimits</c>-də edilir (Infrastructure).
/// </summary>
public sealed class DefaultOnlySystemLimits : ISystemLimits
{
    public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
        => new(DefaultLimits.Get(key) ?? string.Empty);

    public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
        => new(int.TryParse(DefaultLimits.Get(key), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0);

    public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
        => new(decimal.TryParse(DefaultLimits.Get(key), System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0m);

    public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        var raw = (DefaultLimits.Get(key) ?? string.Empty).Trim().ToLowerInvariant();
        return new(raw is "1" or "true" or "yes" or "on");
    }
}
