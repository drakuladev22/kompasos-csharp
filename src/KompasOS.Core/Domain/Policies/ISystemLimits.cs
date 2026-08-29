using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Domain.Policies;

/// <summary>
/// Portu: <c>system_limits</c> cədvəlindən limit dəyərini tipləşmiş formada oxumaq.
/// Domen bu portu istifadə edir — DB-yə birbaşa müraciət etmir (CLAUDE.md §3).
/// <remarks>
/// <b>Wave 7 tenant izolyasiyası:</b> <c>system_limits</c> per-tenant-dır (SPEC L353 RLS policy).
/// Köhnə tenant-siz <c>GetXAsync(key, ct)</c> imzaları başqa tenant-ın Root konfiqurasiyasını
/// sızdıra bilər (bax <c>docs/TENANT_ISOLATION_ANALYSIS.md</c> §2.2). Yeni çağırılar
/// <see cref="GetStringAsync(TenantScope, SystemLimitKey, CancellationToken)"/> və qardaş
/// overload-lara köçürülməlidir; keş açarı da <c>(tenantId, key)</c> cütünə çevrilir ki, iki
/// tenant-ın eyni açar üçün fərqli dəyərləri toqquşmasın.
/// </remarks>
/// </summary>
public interface ISystemLimits
{
    /// <summary>Mətn dəyəri qaytarır. Tapılmasa <see cref="DefaultLimits"/>-dən fallback.</summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken cancellationToken = default);

    /// <summary>Tam ədəd oxu. Parse alınmasa fallback.</summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken cancellationToken = default);

    /// <summary>Onluq (Decimal) oxu. Money hesablamaları üçün.</summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken cancellationToken = default);

    /// <summary>Boolean oxu — "1"/"0", "true"/"false", "yes"/"no" qəbul olunur.</summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu mətn oxu. Adi scope halında SQL-ə <c>AND tenant_id = @tenantId</c>
    /// əlavə olunur; Root scope halında filter atılır (vendor cross-tenant baxış üçün).
    /// <para>
    /// <b>Default impl:</b> köhnə tenant-siz metoda düşür — test/in-memory adapter-ləri
    /// override etməyə məcbur DEYİL. Real Postgres adapter-i (<c>SupabaseSystemLimits</c>)
    /// override edir və <c>tenant_id</c> filter/keş açarı fərqləndirməsini tətbiq edir.
    /// </para>
    /// </summary>
    ValueTask<string> GetStringAsync(TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GetStringAsync(key, cancellationToken);
#pragma warning restore CS0618
    }

    /// <inheritdoc cref="GetStringAsync(TenantScope, SystemLimitKey, CancellationToken)"/>
    ValueTask<int> GetIntAsync(TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GetIntAsync(key, cancellationToken);
#pragma warning restore CS0618
    }

    /// <inheritdoc cref="GetStringAsync(TenantScope, SystemLimitKey, CancellationToken)"/>
    ValueTask<decimal> GetDecimalAsync(TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GetDecimalAsync(key, cancellationToken);
#pragma warning restore CS0618
    }

    /// <inheritdoc cref="GetStringAsync(TenantScope, SystemLimitKey, CancellationToken)"/>
    ValueTask<bool> GetBoolAsync(TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GetBoolAsync(key, cancellationToken);
#pragma warning restore CS0618
    }
}

/// <summary>
/// DEFAULT_LIMITS-dən yalnız fallback oxu. Test/erkən-boot rejiminə uyğundur.
/// DB oxusu <c>SupabaseSystemLimits</c>-də edilir (Infrastructure).
/// </summary>
public sealed class DefaultOnlySystemLimits : ISystemLimits
{
    // Wave 7: bu adapter yalnız fallback (test/erkən-boot) üçündür — tenant filter tətbiq etmir,
    // çünki fallback dəyərlərində tenant ayrımı yoxdur. Obsolete impl-lər saxlanılır ki, köhnə
    // çağırışlar (bootstrap loglama, testlər) də düşə bilsin — özünə Obsolete atributu vurulur
    // ki, "bu tip Wave 7 sonrası TenantScope overload-larından da istifadə edir" siqnalı qorunsun.
    [Obsolete("Wave 7: tenant scope məcburidir — ISystemLimits.GetStringAsync(TenantScope, ...) istifadə et")]
    public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
        => new(DefaultLimits.Get(key) ?? string.Empty);

    [Obsolete("Wave 7: tenant scope məcburidir — ISystemLimits.GetIntAsync(TenantScope, ...) istifadə et")]
    public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
        => new(int.TryParse(DefaultLimits.Get(key), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0);

    [Obsolete("Wave 7: tenant scope məcburidir — ISystemLimits.GetDecimalAsync(TenantScope, ...) istifadə et")]
    public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
        => new(decimal.TryParse(DefaultLimits.Get(key), System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0m);

    [Obsolete("Wave 7: tenant scope məcburidir — ISystemLimits.GetBoolAsync(TenantScope, ...) istifadə et")]
    public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken cancellationToken = default)
    {
        var raw = (DefaultLimits.Get(key) ?? string.Empty).Trim().ToLowerInvariant();
        return new(raw is "1" or "true" or "yes" or "on");
    }
}
