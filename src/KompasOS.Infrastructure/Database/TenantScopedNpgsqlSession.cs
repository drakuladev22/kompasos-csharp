using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 5/7/8 — <c>current_tenant_id()</c> RLS funksiyasının qidalandığı GUC-ları
/// (<c>app.tenant_id</c> və <c>app.is_master</c>) hər açılan Postgres bağlantısında qurur.
/// Wrapper Wave 7 Batch C-nin giriş nöqtəsidir; Batch B mini-wave-ləri Supabase adapter-lərini
/// <see cref="OpenAsync(NpgsqlDataSource, TenantScope, CancellationToken)"/>-a keçirəcək.
/// <para>
/// <b>Niyə <c>set_config(..., false)</c> (SET LOCAL DEYİL):</b> <c>SET LOCAL</c> yalnız
/// AÇIQ tranzaksiya daxilində işləyir və parametr-bind qəbul etmir — tenant UUID-si
/// <c>ToString()</c>-lə interpolate olunardı ki, bu da 100% parametrized SQL qaydasını (§4)
/// pozar. <c>set_config('app.tenant_id', @tenantId, ...)</c> forması parametr yerinə tam
/// dəstəkləyir və dəyəri qorumadan escape edir. Python versiyası (SEC-008 müqaviləsi,
/// <c>src/infrastructure/persistence/connection.py:654-680</c>) də eyni funksiyanı çağırır —
/// C# port müqaviləni bir-bir təkrarlayır.
/// </para>
/// <para>
/// <b>PENTEST FIX B-1 (2026-08-29):</b> əvvəlki impl <c>is_local=true</c> istifadə edirdi.
/// AÇIQ tranzaksiya olmadan, hər Postgres statement öz implicit tranzaksiyasında icra
/// olunur, ona görə <c>set_config(..., true)</c> yalnız SELECT-in özü üçün effektiv idi:
/// növbəti <c>ExecuteReaderAsync</c> çağırışı GUC-u ARTIQ görmürdü — RLS policy-si effektiv
/// söndürülmüş olurdu. Fix: <c>is_local=false</c> (session-scoped). Pool-a qayıdanda Npgsql
/// default <c>DISCARD ALL</c> göndərir və GUC növbəti icarəyə leak etmir (aşağıdakı Dispose
/// açıqlamasına bax).
/// </para>
/// <para>
/// <b>Niyə <c>app.is_master</c> AYRICA sentinel (tenant_id NULL yerinə):</b> Root scope
/// <c>set_config('app.tenant_id', NULL, ...)</c> ötürsə RLS policy-si
/// <c>tenant_id = current_tenant_id()</c> ilə NULL müqayisə edir (nəticə həmişə UNKNOWN,
/// fail-closed → SIFIR sətir görünür). Bu Master aktoru üçün YANLIŞ davranışdır: vendor
/// cross-tenant əməliyyat etməlidir (analytics, canary rollout). BOOLEAN
/// <c>current_is_master()</c> ikinci qapıdır: RLS <c>USING (tenant_id = current_tenant_id()
/// OR current_is_master())</c> yazılır və Master üçün explicit "hər tenant görünür" siqnalı
/// verilir. Sükutla NULL "hər şey görünsün" mənası daşımasın deyə bu ayırım məcburidir.
/// </para>
/// <para>
/// <b>Niyə Dispose-da bağlantı sadəcə buraxılır:</b> <see cref="NpgsqlDataSource"/>-un pool
/// idarəçisi bağlantını hovuza qaytaranda default olaraq <c>DISCARD ALL</c> göndərir və
/// bütün session-səviyyəli GUC-lar sıfırlanır — yəni <c>app.tenant_id</c> növbəti icarəyə
/// LEAK etmir. Əl ilə <c>RESET app.tenant_id</c> çağırmağa ehtiyac yoxdur; artıq işlədilmiş
/// olsaydı hovuzun avtomatik reset-i ilə iki dəfə eyni işi görmüş olardıq.
/// </para>
/// </summary>
public sealed class TenantScopedNpgsqlSession : IAsyncDisposable
{
    private readonly NpgsqlConnection _conn;
    private readonly TenantScope _scope;

    /// <summary>Aktiv Postgres bağlantısı. Wrapper-in ömrü içində istifadə oluna bilər.</summary>
    public NpgsqlConnection Connection => _conn;

    /// <summary>Bu bağlantı hansı tenant kontekstində açılıb (audit/diagnostika üçün).</summary>
    public TenantScope Scope => _scope;

    /// <summary>
    /// <summary>
    /// Sessiyanın <c>search_path</c>-ı — GUC-larla EYNİ çağırışda qurulur.
    ///
    /// <para>
    /// <b>NƏ SINMIŞDI:</b> köhnə (Python dövrü) quraşdırıcı ilə qurulmuş bazalarda
    /// <c>kompasos.license_tenants</c> üzərində onlarla seed trigger-i var və onların
    /// funksiyalarında <c>SET search_path</c> BƏNDİ YOXDUR — gövdə isə cədvəllərə SXEMSİZ
    /// müraciət edir (<c>INSERT INTO system_limits ...</c>). Supabase pooler-də sessiyanın
    /// defolt <c>search_path</c>-ı <c>"$user", public</c>-dir, yəni <c>kompasos</c> ORADA
    /// YOXDUR. Nəticədə İlk-Quraşdırma sihirbazı tenant sətrini yazmağa çalışanda trigger
    /// atəşlənir və bütün əməliyyat <c>42P01: relation "system_limits" does not exist</c>
    /// ilə dayanır — müştəri ilk hesabını ümumiyyətlə yarada bilmir.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə düzəliş KOD tərəfindədir, DB-də deyil:</b> problemi DB-də həll etmək üçün
    /// həmin funksiyaların HƏR BİRİNƏ <c>SET search_path</c> əlavə etmək lazımdır — onlar
    /// isə bu repoda yaradılmayıb (köhnə quraşdırıcının qalığıdır) və hər müştəri bazasında
    /// fərqli dəstdə ola bilər. Sessiya səviyyəsindəki bir sətir onların HAMISINI eyni anda
    /// düzəldir və yeni quraşdırmalara heç bir zərər vermir.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə təhlükəsizdir:</b> tətbiqin ÖZ SQL-i 100% sxem-kvalifikasiyalıdır
    /// (<c>kompasos.*</c> / <c>vendor.*</c>), yəni <c>search_path</c>-dan ASILI DEYİL —
    /// bu dəyişiklik yalnız sxemsiz yazılmış KÖHNƏ funksiyaların həllini dəyişir.
    /// <c>kompasos</c> qəsdən <c>public</c>-dən ÖNCƏ gəlir: eyni adlı cədvəl hər iki sxemdə
    /// varsa, tətbiqin nəzərdə tutduğu <c>kompasos</c> qalib gəlir.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə <c>set_config(..., false)</c>, niyə <c>SET</c> DEYİL:</b> qonşu GUC-larla
    /// eyni çağırışa girsin deyə — bir gediş, bir sıra. Pool-a qayıdanda Npgsql
    /// <c>DISCARD ALL</c> göndərir, ona görə dəyər növbəti icarəyə sızmır.
    /// </para>
    /// </summary>
    internal const string SearchPathFragment =
        "       set_config('search_path', 'kompasos, public', false)";

    /// Verilmiş <paramref name="scope"/> ilə bağlantı açır və <c>app.tenant_id</c>,
    /// <c>app.is_master</c>, <c>app.user_id</c> GUC-larını qurur. Uğursuzluq halında
    /// bağlantı geri buraxılır.
    ///
    /// <para>
    /// <b><c>app.user_id</c> niyə əlavə olundu:</b> sxem onu gözləyir
    /// (<c>kompasos.current_actor_id()</c>, <c>current_actor_store_id()</c> və filiallar arası
    /// danışığın RLS siyasəti), lakin heç bir kod onu YAZMIRDI. Nəticədə həmin siyasət
    /// fail-closed işləyər və BRANCH söhbətləri heç kimə görünməzdi — xətasız, sükutla.
    /// Mənbə <see cref="AmbientDbActor"/>-dur; orada niyə ambient olduğu izah olunub.
    /// </para>
    /// </summary>
    public static async Task<TenantScopedNpgsqlSession> OpenAsync(
        NpgsqlDataSource source,
        TenantScope scope,
        CancellationToken ct = default)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (scope is null) throw new ArgumentNullException(nameof(scope));

        var conn = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            if (scope.IsRoot)
            {
                // Root: tenant_id NULL, is_master TRUE — vendor cross-tenant kanalı.
                // NULL parametri Npgsql-də DBNull.Value kimi ötürülür; set_config text imzası
                // NULL qəbul edir və nəticədə current_setting-də boş sətir görünür (helper
                // current_tenant_id() bunu NULLIF ilə həqiqi NULL-a çevirir).
                await using var cmd = new NpgsqlCommand(
                    // PENTEST FIX B-1: is_local=false → GUC session-scoped (subsequent queries görür).
                    // Pool-a return-də Npgsql DISCARD ALL göndərir, GUC növbəti icarəyə leak etmir.
                    "SELECT set_config('app.tenant_id', @tenantId, false), " +
                    "       set_config('app.is_master', 'true', false), " +
                    "       set_config('app.user_id', @userId, false), " +
                    SearchPathFragment,
                    conn);
                cmd.Parameters.AddWithValue("@tenantId", DBNull.Value);
                cmd.Parameters.AddWithValue("@userId", ActorParam());
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await using var cmd = new NpgsqlCommand(
                    // PENTEST FIX B-1: is_local=false → GUC session-scoped (subsequent queries görür).
                    "SELECT set_config('app.tenant_id', @tenantId, false), " +
                    "       set_config('app.is_master', 'false', false), " +
                    "       set_config('app.user_id', @userId, false), " +
                    SearchPathFragment,
                    conn);
                cmd.Parameters.AddWithValue("@tenantId", scope.TenantId.ToString());
                cmd.Parameters.AddWithValue("@userId", ActorParam());
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            return new TenantScopedNpgsqlSession(conn, scope);
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Aktor yoxdursa BOŞ SƏTİR yazılır, <c>NULL</c> deyil: <c>current_actor_id()</c> hər
    /// ikisini eyni cür (NULL) şərh edir, boş sətir isə `DISCARD ALL`-dan sonra qalan köhnə
    /// dəyəri də üzərinə yazır — yəni hovuzdan gələn bağlantı əvvəlki icarənin aktorunu
    /// miras ala bilmir.
    /// </summary>
    private static object ActorParam()
    {
        var actor = AmbientDbActor.Current;
        return actor == Guid.Empty ? string.Empty : actor.ToString();
    }

    private TenantScopedNpgsqlSession(NpgsqlConnection conn, TenantScope scope)
    {
        _conn = conn;
        _scope = scope;
    }

    public async ValueTask DisposeAsync() => await _conn.DisposeAsync().ConfigureAwait(false);
}
