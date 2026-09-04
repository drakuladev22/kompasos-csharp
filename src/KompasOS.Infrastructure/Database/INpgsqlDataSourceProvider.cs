using System;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Y-15 / Y-20 — bütün Postgres bağlantı hovuzunun TƏK mənbəyi.
/// <para>
/// <b>Niyə mövcuddur:</b> əvvəl hər repozitoriya öz <see cref="NpgsqlDataSource"/>-unu
/// <c>NpgsqlDataSource</c> fabriki ilə ayrıca qururdu — 50-dən çox sinif, hər biri default
/// <c>Maximum Pool Size=100</c> ilə. Supabase pooler-inin sessiya limiti dolanda növbəti
/// <c>OpenConnectionAsync</c> hovuz taymautuna qədər (default 15 s) bloklanır və UI donur.
/// Python versiyasında bu problem yox idi, çünki orada TƏK mərkəzi
/// <c>connection.py</c> hovuzu vardı — bu interfeys həmin müqaviləni C#-a qaytarır.
/// </para>
/// <para>
/// <b>Y-20 (DB switch):</b> data source DSN-ə görə keşlənir. Konfiqurasiyadakı
/// <c>PostgresDsn</c> dəyişəndə (Cloud ↔ Private Server keçidi) provider YENİ hovuz qurur və
/// KÖHNƏSİNİ drain edir. Əvvəlki «hovuzu bir dəfə qur, bir daha yoxlama» naxışında bu baş
/// vermirdi: switch-dən sonra sağlamlıq yoxlaması KÖHNƏ bazaya gedirdi və operator keçidi
/// uğurlu sanırdı.
/// </para>
/// <para>
/// <b>Tenant semantikası DƏYİŞMİR:</b> provider yalnız <see cref="NpgsqlDataSource"/> (yəni
/// bağlantı hovuzu) paylaşır. <c>app.tenant_id</c> / <c>app.is_master</c> GUC-ları hər
/// bağlantı icarəsində <see cref="TenantScopedNpgsqlSession"/> tərəfindən AYRICA qurulur və
/// bağlantı hovuza qayıdanda Npgsql-in <c>DISCARD ALL</c>-u ilə sıfırlanır. Hovuzun
/// paylaşılması iki tenant-ın GUC-unu QARIŞDIRMIR.
/// </para>
/// </summary>
public interface INpgsqlDataSourceProvider : IAsyncDisposable
{
    /// <summary>
    /// Cari DSN üçün paylaşılan data source. Konfiqurasiya yoxdursa və ya
    /// <c>PostgresDsn</c> boşdursa <c>null</c> — çağıran öz domenində qərar verir
    /// (fallback və ya açıq istisna).
    /// </summary>
    Task<NpgsqlDataSource?> GetAsync(CancellationToken ct = default);

    /// <summary>
    /// <see cref="GetAsync"/> kimi, lakin DSN yoxdursa <see cref="InvalidOperationException"/>.
    /// Domen-spesifik mesaj lazım olan yerlərdə çağıran <see cref="GetAsync"/>-i işlədib
    /// öz istisnasını atmalıdır.
    /// </summary>
    Task<NpgsqlDataSource> RequireAsync(CancellationToken ct = default);

    /// <summary>
    /// DSN-in növbəti çağırışda konfiqurasiyadan YENİDƏN oxunmasını məcbur edir.
    /// DB switch icra edildikdən dərhal sonra çağırılmalıdır — TTL-in bitməsini gözləmədən.
    /// </summary>
    void Invalidate();

    /// <summary>
    /// <see cref="Invalidate"/> + dərhal yenidən qurma. DSN dəyişibsə köhnə hovuz drain olunur.
    /// DB switch axınında «yeni baza həqiqətən cavab verirmi» yoxlamasından ƏVVƏL çağırılır.
    /// </summary>
    Task<NpgsqlDataSource?> ReloadAsync(CancellationToken ct = default);

    /// <summary>Diaqnostika: hazırda neçə fiziki data source obyekti qurulub (0 və ya 1).</summary>
    int ActiveDataSourceCount { get; }
}
