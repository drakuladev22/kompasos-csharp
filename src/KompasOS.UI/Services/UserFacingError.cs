using System;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;

namespace KompasOS.UI.Services;

/// <summary>
/// İstisnanı EKRANDA göstərilə bilən mətnə çevirir.
///
/// <para>
/// <b>Nə sınmışdı:</b> 12 ViewModel <c>StatusMessage = $"Xəta: {ex.Message}"</c> yazırdı.
/// Npgsql istisnası düşəndə istifadəçi bunu görürdü:
/// <c>Xəta: 23503: insert or update on table "audit_logs" violates foreign key constraint
/// "audit_logs_actor_id_fkey"</c> — üstəlik ardınca <c>DETAIL:</c> sətri. Bu, skrinşot
/// qaçışında Audit və Benchmark ekranlarında AÇIQ göründü.
/// </para>
///
/// <para>
/// <b>İki fərqli problem, ona görə düzəliş də lazımdır:</b>
/// (1) <b>sızma</b> — cədvəl və məhdudiyyət adları sxemin daxili quruluşudur, ekranda
/// olmamalıdır (CLAUDE.md §5 ruhu: daxili detal istifadəçiyə çıxmır);
/// (2) <b>faydasızlıq</b> — «violates foreign key constraint» ifadəsi mağaza menecerinə
/// heç nə demir, onun edəcəyi addımı göstərmir.
/// </para>
///
/// <para>
/// <b>Ayırd etmə qaydası:</b> ÖZ kodumuzun atdığı istisnaların mətni ELƏ İSTİFADƏÇİ
/// MESAJIDIR (Azərbaycanca yazılıb, nə etməli olduğunu deyir) — o, olduğu kimi göstərilir.
/// İnfrastruktur istisnaları (verilənlər bazası, şəbəkə, fayl) isə İngiliscə texniki
/// mətndir — onlar ümumi sətirlə əvəzlənir və detal yalnız jurnala düşür.
/// </para>
///
/// <para>
/// <b>Niyə əlavə olaraq hərf yoxlaması var:</b> <see cref="InvalidOperationException"/>
/// həm bizim (Azərbaycanca), həm də BCL/Npgsql tərəfindən (İngiliscə) atılır — tək tip
/// yoxlaması onları ayıra bilmir. Azərbaycan əlifbasına xas hərf (ə, ı, ş, ğ, ç, ö, ü)
/// mesajın BİZİM yazdığımızın praktik göstəricisidir. Səhv istiqamət təhlükəsizdir:
/// tanımadığımız mətn ümumi sətirlə əvəzlənir, yəni sızma yox, yalnız az detal olur.
/// </para>
/// </summary>
public static class UserFacingError
{
    /// <summary>
    /// Texniki istisna üçün göstərilən ümumi mətn. Səbəb jurnaldadır — mesaj bunu AÇIQ
    /// deyir ki, istifadəçi dəstəyə nə verəcəyini bilsin.
    /// </summary>
    public const string TechnicalFallbackAz = "Əməliyyat tamamlanmadı — texniki xəta. Detal jurnaldadır.";

    /// <summary>
    /// Azərbaycan əlifbasına xas hərflər — mesajın bizim yazdığımızın göstəricisi.
    /// Böyük/kiçik variantlar ayrıca sadalanır: <c>ToLower</c> mədəniyyətdən asılıdır və
    /// invariant rejimdə «İ» gözlənilməz nəticə verir.
    /// </summary>
    private const string AzerbaijaniLetters = "əƏıIşŞğĞçÇöÖüÜ";

    /// <summary>
    /// İstisnanı ekran mətninə çevirir. <paramref name="prefixAz"/> verilibsə mətnin
    /// əvvəlinə qoyulur (məs. «Kampaniyalar yüklənmədi»).
    /// </summary>
    public static string Describe(Exception? ex, string? prefixAz = null)
    {
        var body = Body(ex);
        return string.IsNullOrWhiteSpace(prefixAz) ? body : $"{prefixAz} — {body}";
    }

    /// <summary>
    /// Bağlantı hovuzu dolub — İSTİFADƏÇİ ÜÇÜN mənalı ayrıca hal.
    ///
    /// <para>
    /// <b>Niyə xüsusi mətn.</b> Ümumi «texniki xəta» burada yanlış yönləndirir: bu, nasazlıq
    /// deyil, KEÇİCİ tıxacdır və düzgün reaksiya sadəcə bir az sonra təkrar cəhddir.
    /// Pooler <b>sessiya rejimindədir</b> (<c>pool_size = 15</c>) və çox mağazalı işdə bu
    /// hal müntəzəm görünəcək — QA qaçışında da ölçüldü.
    /// </para>
    /// </summary>
    public const string ConnectionLimitAz =
        "Bağlantı limiti doldu — bir neçə saniyədən sonra yenidən cəhd edin. "
        + "Təkrarlanarsa administrator baza bağlantı rejimini artırmalıdır.";

    /// <summary>Pooler-in tükənmə imzası (Supabase/PgBouncer sessiya rejimi).</summary>
    private static bool IsConnectionLimit(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            var text = current.Message;
            if (string.IsNullOrEmpty(text)) continue;
            if (text.Contains("EMAXCONNSESSION", StringComparison.Ordinal)
                || text.Contains("max clients reached", StringComparison.OrdinalIgnoreCase)
                || text.Contains("too many clients", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string Body(Exception? ex)
    {
        if (ex is null) return TechnicalFallbackAz;
        if (IsConnectionLimit(ex)) return ConnectionLimitAz;
        if (IsTechnical(ex)) return TechnicalFallbackAz;

        var message = ex.Message?.Trim();
        if (string.IsNullOrEmpty(message)) return TechnicalFallbackAz;

        // Çox sətirli mətn status zolağını dağıdır (Npgsql `DETAIL:` sətrini məhz belə
        // əlavə edir) — ilk sətir kifayətdir.
        var firstLine = message.Split('\n', '\r').FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(firstLine)) return TechnicalFallbackAz;

        return firstLine.Any(AzerbaijaniLetters.Contains) ? firstLine : TechnicalFallbackAz;
    }

    /// <summary>
    /// İnfrastruktur istisnasıdırmı — daxili istisnalar da yoxlanılır, çünki repozitoriyalar
    /// Npgsql xətasını tez-tez <see cref="InvalidOperationException"/> içinə sarır.
    /// </summary>
    private static bool IsTechnical(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is DbException
                or IOException
                or HttpRequestException
                or SocketException
                or TimeoutException
                or OperationCanceledException
                or OutOfMemoryException)
            {
                return true;
            }

            // Npgsql tipləri `DbException`-dan törəyir, lakin gələcək sürücü dəyişikliyinə
            // qarşı ad sahəsi də yoxlanılır — sızmanın qarşısını almaq ucuzdur.
            var ns = current.GetType().Namespace;
            if (ns is not null &&
                (ns.StartsWith("Npgsql", StringComparison.Ordinal)
                 || ns.StartsWith("System.Data", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }
}
