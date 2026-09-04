using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Kompas positions cədvəlində rol sütununun adı tenant-ə/sxem versiyasına görə fərqlənə
/// bilər: `role_code`, `role`, ya `system_role`. Yeni sxemlərdə isə heç biri yoxdur —
/// rol FK (`role_id`) ilə ayrı `roles` cədvəlində saxlana bilər.
///
/// Bu helper `information_schema.columns` üzərində bir dəfə discovery edir və uyğun SQL
/// fraqmentini qaytarır. Cache proses-lokal — WPF host tək prosesdir.
///
/// <para>
/// <b>Senior review #2 fix (fallback-ın keşlənməsi):</b> əvvəl discovery-də `catch { }`
/// HƏR İSTİSNANI udurdu. Keçici şəbəkə kəsintisi də tutulurdu və nəticədə
/// <c>'SELLER'::text</c> fallback-ı STATIC sahəyə yazılırdı — yəni boot-dan sonrakı
/// 1 saniyəlik problem CEO-nu SATICI edir, bu da prosesin sonuna qədər qalırdı.
/// İndi YALNIZ <c>42P01</c> (undefined_table) həqiqi/qalıcı sxem faktı sayılır və
/// keşlənir; digər istisnalar yuxarı ötürülür və HEÇ NƏ keşlənmir — növbəti çağırış
/// yenidən cəhd edir.
/// </para>
/// <para>
/// <b>Senior review #3 fix (iki keş sahəsi arasında yarış):</b> əvvəl
/// <c>_cachedRoleColumnExpr</c> <c>_cachedPositionNameExpr</c>-dən ƏVVƏL yazılırdı, hər
/// ikisi non-volatile idi və fast-path lock-suz oxunurdu. Digər thread rol ifadəsini
/// dolu, position ad ifadəsini isə hələ <c>null</c> görüb SQL-ə qoya bilirdi →
/// <c>42601 syntax error</c>. İndi hər iki dəyər TƏK immutable
/// <see cref="PositionSchema"/> record-ında saxlanılır və <see cref="Volatile.Write"/> ilə
/// yazılır: ya hər ikisi görünür, ya heç biri.
/// </para>
/// </summary>
public static class PositionSchemaResolver
{
    /// <summary>Atomik keşlənən cüt — yarımçıq vəziyyət mümkün deyil.</summary>
    internal sealed record PositionSchema(string RoleColumnExpr, string PositionNameExpr);

    private static PositionSchema? _cached;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Rol sütunu tapılmayanda istifadə olunan fallback ifadəsi.</summary>
    internal const string RoleFallbackExpr = "'SELLER'::text";

    /// <summary>
    /// Positions rol sütunu üçün SQL ifadəsi (məsələn `UPPER(p.role_code)` və ya
    /// `'SELLER'::text` heç biri yoxdursa).
    /// </summary>
    public static async Task<string> GetRoleColumnExpressionAsync(NpgsqlConnection conn, CancellationToken ct = default) =>
        (await GetSchemaAsync(conn, ct).ConfigureAwait(false)).RoleColumnExpr;

    /// <summary>Positions vəzifə adı üçün SQL ifadəsi.</summary>
    public static async Task<string> GetPositionNameExpressionAsync(NpgsqlConnection conn, CancellationToken ct = default) =>
        (await GetSchemaAsync(conn, ct).ConfigureAwait(false)).PositionNameExpr;

    internal static async Task<PositionSchema> GetSchemaAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var cached = Volatile.Read(ref _cached);
        if (cached is not null) return cached;

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            cached = Volatile.Read(ref _cached);
            if (cached is not null) return cached;

            // İstisna buradan ötürülərsə keşə HEÇ NƏ yazılmır — növbəti çağırış təzədən cəhd edir.
            var cols = await DiscoverAsync(conn, ct).ConfigureAwait(false);
            var schema = BuildSchema(cols);
            Volatile.Write(ref _cached, schema);
            return schema;
        }
        finally { Gate.Release(); }
    }

    /// <summary>
    /// Sütun dəstindən SQL ifadələrini qurur — saf funksiya, test üçün ayrılıb.
    ///
    /// <para>
    /// <b>BUG FIX — HƏR KƏS «SATICI» OLURDU.</b> Canlı sxemdə (`--dump-employees` ilə
    /// təsdiqlənib) <c>kompasos.positions</c> sütunları belədir:
    /// <c>id, tenant_id, code, name_az, priority, is_system, is_camera_type, description,
    /// is_active, created_by, created_at, updated_at, is_store_tier</c> — yəni
    /// <c>role_code</c> / <c>role</c> / <c>system_role</c> sütunlarının HEÇ BİRİ YOXDUR.
    /// Rol <c>code</c>-dadır (<c>ROOT</c>, <c>CEO</c>, <c>ADMIN</c>, <c>HR_ADMIN</c>,
    /// <c>MAGAZA_MENECERI</c>, <c>KAMERA_NEZARETCISI</c>, <c>SATICI</c>), vəzifə adı isə
    /// <c>name_az</c>-da.
    /// </para>
    /// <para>
    /// Nəticə: axtarış heç nə tapmır → <see cref="RoleFallbackExpr"/> işə düşür →
    /// <c>COALESCE(..., 'SELLER')</c> ilə <b>CEO, Root, HR — hamısı Satıcı kimi login olurdu</b>.
    /// Satıcının naviqasiyası demək olar boşdur və bütün route-lar bağlıdır, ona görə bu,
    /// istifadəçiyə «bölmələr açılmır» kimi görünürdü. <c>RoleCodeParser</c> həmin kodları
    /// ONSUZ DA düzgün tanıyırdı — qırıq halqa yalnız bu sütun kəşfi idi.
    /// </para>
    /// <para>
    /// <b>Sıra:</b> <c>role_code</c> / <c>role</c> / <c>system_role</c> ƏVVƏLDƏ qalır —
    /// onlar rol üçün ADI İLƏ xüsusidir; <c>code</c> daha ümumi addır və yalnız onlar
    /// yoxdursa istifadə olunur. <c>code</c>-da rol olmayan bir dəyər dursa,
    /// <c>RoleCodeParser.TryParse</c> onu tanımayıb fail-closed davranır.
    /// </para>
    /// </summary>
    internal static PositionSchema BuildSchema(ISet<string> cols) => new(
        RoleColumnExpr: cols.Contains("role_code") ? "UPPER(p.role_code)"
            : cols.Contains("role") ? "UPPER(p.role)"
            : cols.Contains("system_role") ? "UPPER(p.system_role)"
            : cols.Contains("code") ? "UPPER(p.code)"
            : RoleFallbackExpr,
        PositionNameExpr: cols.Contains("title") ? "p.title"
            : cols.Contains("name") ? "p.name"
            : cols.Contains("display_name") ? "p.display_name"
            : cols.Contains("name_az") ? "p.name_az"
            : "NULL::text");

    /// <summary>
    /// Rol sütunu HƏQİQƏTƏN tapıldımı, yoxsa <see cref="RoleFallbackExpr"/>-ə düşüldü.
    /// <para>
    /// Fallback texniki olaraq «işləyir» (login sınmır), lakin BÜTÜN istifadəçiləri Satıcı
    /// edir — yəni səssiz, lakin tam funksional dağıntıdır. Çağıran tərəf bunu görüb
    /// xəbərdarlıq loglaya bilsin deyə ayrıca açılıb.
    /// </para>
    /// </summary>
    public static async Task<bool> IsRoleColumnResolvedAsync(NpgsqlConnection conn, CancellationToken ct = default) =>
        (await GetSchemaAsync(conn, ct).ConfigureAwait(false)).RoleColumnExpr != RoleFallbackExpr;

    private static async Task<HashSet<string>> DiscoverAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT column_name FROM information_schema.columns WHERE table_schema='kompasos' AND table_name='positions'",
                conn);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) set.Add(r.GetString(0));
        }
        catch (PostgresException px) when (px.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // 42P01 — cədvəl/view yoxdur. Bu QALICI sxem faktıdır (keçici deyil),
            // ona görə boş dəst → fallback qanunidir və keşlənə bilər.
            return set;
        }
        // Digər hər şey (bağlantı kəsilməsi, timeout, icazə xətası) YUXARI ötürülür:
        // keçici problemi «sxemada rol sütunu yoxdur» kimi qəbul edib prosesin sonuna
        // qədər hamını SATICI etmək qadağandır.
        return set;
    }

    /// <summary>Yalnız test üçün: proses-lokal keşi sıfırlayır.</summary>
    internal static void ResetCacheForTests() => Volatile.Write(ref _cached, null);

    /// <summary>Yalnız test üçün: keşi hazır dəyərlə doldurur (discovery-yə getmədən).</summary>
    internal static void SeedCacheForTests(PositionSchema schema) => Volatile.Write(ref _cached, schema);

    /// <summary>Yalnız test üçün: keşin cari vəziyyəti (null = hələ discovery olmayıb).</summary>
    internal static PositionSchema? CachedForTests => Volatile.Read(ref _cached);
}
