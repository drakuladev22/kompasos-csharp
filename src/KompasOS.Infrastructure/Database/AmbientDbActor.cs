using System;
using System.Threading;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Sessiyanı açan İŞÇİNİN id-si — <c>app.user_id</c> GUC-unun mənbəyi.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="TenantScopedNpgsqlSession"/> yalnız <c>app.tenant_id</c> və
/// <c>app.is_master</c> qururdu. <c>app.user_id</c> isə HEÇ VAXT yazılmırdı, halbuki sxem onu
/// gözləyir: <c>kompasos.current_actor_id()</c> / <c>current_actor_store_id()</c> köməkçiləri
/// və filiallar arası danışığın RLS siyasəti məhz bu GUC-a baxır. Nəticədə 009 miqrasiyası
/// tətbiq olunan kimi BRANCH söhbətləri <b>heç kimə görünməzdi</b> — nə göndərənə, nə qarşı
/// filiala. Siyasət fail-closed olduğu üçün heç bir xəta da atılmazdı: ekran sadəcə boş
/// qalardı və səbəbi görünməzdi.
/// </para>
///
/// <para>
/// <b>Niyə statik ambient dəyər, parametr DEYİL:</b> <c>OpenScopedAsync</c> onlarla
/// repozitoriyadan çağırılır və heç birinin aktor id-si yoxdur — onu ötürmək üçün bütün
/// zəncir boyu imza dəyişmək lazım gələrdi. Bu, masaüstü tətbiqidir: prosesdə eyni anda
/// YALNIZ BİR istifadəçi giriş edir, yəni «aktiv aktor» həqiqətən ambient anlayışdır.
/// Eyni mülahizə <c>IAmbientTenantContext</c> üçün də verilmişdi.
/// </para>
///
/// <para>
/// <b>Təhlükəsizlik:</b> bu dəyər RLS-i GENİŞLƏNDİRMİR — yalnız daraldır. <c>app.tenant_id</c>
/// və <c>app.is_master</c> olduğu kimi qalır; <c>app.user_id</c> əlavə şərtdir (hansı filialın
/// danışığını görürsən). Boş qalması halında davranış bugünkü ilə eynidir: BRANCH sətirləri
/// buraxılmır.
/// </para>
/// </summary>
public static class AmbientDbActor
{
    /// <summary>
    /// Boxed <see cref="Guid"/> və ya <c>null</c>.
    ///
    /// <para>
    /// <b>Niyə <see cref="object"/>, sadəcə <c>static Guid</c> deyil:</b> <see cref="Guid"/>
    /// 16 baytdır və .NET onun oxunuşuna/yazılışına atomiklik ZƏMANƏTİ VERMİR — login
    /// anında başqa sapın oxuduğu dəyər «yarısı köhnə, yarısı yeni» ola bilərdi. Belə cırıq
    /// id heç bir işçiyə uyğun gəlməz və RLS sətirləri sükutla kəsərdi. İstinad yazılışı isə
    /// atomikdir, ona görə bu formada yarış-şərti struktur olaraq mümkün deyil (Python
    /// versiyasını qeyri-sabit edən sinif səhvlərdən biri məhz bu idi).
    /// </para>
    /// </summary>
    private static object? _current;

    /// <summary>
    /// Giriş edən işçi. <see cref="Guid.Empty"/> = autentifikasiya olunmayıb (GUC boş yazılır).
    /// </summary>
    public static Guid Current => Volatile.Read(ref _current) is Guid g ? g : Guid.Empty;

    /// <summary>
    /// Login/logout anında çağırılır. <b>Logout-da MÜTLƏQ təmizlənməlidir</b> — əks halda
    /// növbəti istifadəçi əvvəlkinin filial görünürlüyünü miras alardı.
    /// </summary>
    public static void Set(Guid actorId) =>
        Volatile.Write(ref _current, actorId == Guid.Empty ? null : actorId);

    /// <summary>Çıxışda çağırılır.</summary>
    public static void Clear() => Volatile.Write(ref _current, null);
}
