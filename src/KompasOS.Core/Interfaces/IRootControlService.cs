using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.RootControl;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 6 — Root Control Center. Yalnız <see cref="Permission.CanManageSystemLimits"/>
/// icazəsi olan aktor (yəni yalnız Root) dəyərləri dəyişə bilər.
/// <remarks>
/// <b>Wave 7 tenant izolyasiyası:</b> <c>system_limits</c> per-tenant-dır (SPEC L353 RLS policy).
/// Köhnə <c>GetAsync(key, ...)</c> imzası başqa tenant-ın Root konfiqurasiyasını sızdıra bilər
/// (bax <c>docs/TENANT_ISOLATION_ANALYSIS.md</c> §2.2). Yeni çağırılar
/// <see cref="GetAsync(TenantScope, string, CancellationToken)"/>-a köçürülməlidir.
/// </remarks>
/// </summary>
public interface IRootControlService
{
    /// <summary>
    /// Wave 7-dən əvvəlki tenant-siz oxu — cross-tenant leakage riski var. Backwards-compat üçün saxlanılır.
    /// </summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu oxu. Root scope halında (vendor cross-tenant analytics) tenant filter atılır.
    /// <para>
    /// <b>Default impl:</b> köhnə metoda düşür ki, test/in-memory impl-lər override etməyə məcbur olmasın.
    /// Real Postgres adapter-i (<c>SupabaseRootControlService</c>) override edir və
    /// <c>WHERE key = @k AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c> tətbiq edir.
    /// </para>
    /// </summary>
    Task<string?> GetAsync(TenantScope tenantScope, string key, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GetAsync(key, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>
    /// Bir neçə açarın dəyəri BİR oxu ilə — Root panelinin şirkət yükləməsi üçün.
    /// <para>
    /// <b>Niyə var (canlı QA, 2026-10-03):</b> panel ~130 parametrin hər birini ayrıca
    /// <see cref="GetAsync(TenantScope, string, CancellationToken)"/> ilə ARDICIL oxuyurdu —
    /// hər çağırış yeni bağlantı + şəbəkə gediş-gəlişi; uzaq pooler-lə ~20 s «Yüklənir».
    /// </para>
    /// <para>
    /// <b>Default impl</b> köhnə tək-açar yoluna düşür ki, test/in-memory adapter-ləri override
    /// etməyə məcbur olmasın; real Postgres adapter-i tək sorğu ilə override edir. Lüğətdə
    /// olmayan açar = bazada sətir yoxdur (çağıran defolta düşür).
    /// </para>
    /// </summary>
    async Task<IReadOnlyDictionary<string, string?>> GetManyAsync(
        TenantScope tenantScope, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in keys)
            values[key] = await GetAsync(tenantScope, key, cancellationToken).ConfigureAwait(false);
        return values;
    }

    /// <remarks>Batch B refactor: metod TenantScope parametrini məcburi qəbul edəcək.</remarks>
    [Obsolete("Tenant scope məcburidir — SetAsync(TenantScope, ...) overload-una keç.")]
    Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tenant-scope-lu yazı.
    /// <para>
    /// <b>NİYƏ TENANT MƏCBURİDİR:</b> <c>system_limits</c>-in birincil açarı
    /// <c>(tenant_id, limit_key)</c>-dir — hər şirkətin ÖZ dəyəri var. Tenant-siz yazı
    /// ya səhv şirkətin parametrini dəyişər, ya da NOT NULL pozuntusu verər. Vendor bir
    /// PC-dən bir neçə şirkət idarə etdiyi üçün «hansı şirkət?» sualı təxmin edilə bilməz.
    /// </para>
    /// <para>
    /// <b>Default impl:</b> köhnə tenant-siz metoda düşür ki, test/in-memory adapter-ləri
    /// override etməyə məcbur olmasın. Real Postgres adapter-i
    /// (<c>SupabaseRootControlService</c>) override edir və Root scope ilə çağırışı
    /// AÇIQ istisna ilə rədd edir.
    /// </para>
    /// </summary>
    Task<bool> SetAsync(TenantScope tenantScope, string key, string rawValue,
                        Guid actorId, SystemRole actorRole, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return SetAsync(key, rawValue, actorId, actorRole, cancellationToken);
#pragma warning restore CS0618
    }
}
