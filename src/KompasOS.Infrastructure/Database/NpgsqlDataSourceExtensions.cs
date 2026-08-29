using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="NpgsqlDataSource"/> üçün tenant-aware bağlantı açma extension-ı.
/// <para>
/// <b>Niyə ayrı extension:</b> Batch B refactor-u zamanı hər Supabase adapter
/// <c>await source.OpenConnectionAsync(ct)</c> çağırışını
/// <c>await using var session = await source.OpenScopedAsync(scope, ct)</c>-a mexaniki
/// dəyişəcək. Extension imzası cari koda minimal invaziya ilə oturur və "tenant-siz
/// bağlantı" ilə "tenant-scoped bağlantı" arasında Roslyn-oxunan siqnal verir
/// (kod-review-də silinmiş <c>OpenConnectionAsync</c> çağırışı görünəndə diqqət cəlb edir).
/// </para>
/// </summary>
public static class NpgsqlDataSourceExtensions
{
    /// <summary>
    /// Tenant scope ilə əlaqə aç — bağlantıda <c>app.tenant_id</c> və <c>app.is_master</c>
    /// GUC-ları qurulur (bax <see cref="TenantScopedNpgsqlSession"/>).
    /// </summary>
    public static Task<TenantScopedNpgsqlSession> OpenScopedAsync(
        this NpgsqlDataSource source,
        TenantScope scope,
        CancellationToken ct = default) =>
        TenantScopedNpgsqlSession.OpenAsync(source, scope, ct);
}
