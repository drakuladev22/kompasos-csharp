using System.Text.RegularExpressions;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Bildiriş qutusunun SQL forması — DB olmadan yoxlanılan invariantlar.
///
/// <para>
/// <c>kompasos.notifications.recipient_id</c> NULLABLE-dır və bu, iki fərqli məna daşıyır:
/// dolu → şəxsi bildiriş, <c>NULL</c> → tenant-in HAMISINA yayım. Hər iki sorğunun
/// düzgünlüyü məhz bu fərqdən asılıdır və hər iki səhv SÜKUTLA baş verir:
/// </para>
/// <list type="bullet">
///   <item>oxu sorğusu yayımı buraxsa → bayram/elan bildirişi HEÇ KİMƏ görünmür və bu,
///     istifadəçiyə «bildiriş yoxdur» kimi görünür;</item>
///   <item>«oxundu» sorğusu yayımı da işarələsə → bir nəfərin oxuması bütün şirkətin
///     bildirişini yox edər.</item>
/// </list>
/// </summary>
public class NotificationInboxSqlShapeTests
{
    [Fact]
    public void Reading_the_inbox_includes_broadcast_rows()
    {
        var sql = Normalize(SupabaseNotificationInbox.ListRecentSql);

        Assert.Contains("recipient_id = @me or recipient_id is null", sql);
    }

    [Fact]
    public void Marking_as_read_never_touches_broadcast_rows()
    {
        var sql = Normalize(SupabaseNotificationInbox.MarkPersonalReadSql);

        // Yalnız şəxsi sətirlər: `recipient_id = @me` şərti yayımı avtomatik kənarda saxlayır
        // (NULL heç bir dəyərə bərabər deyil), amma şərtin İTMƏSİ fəlakət olardı.
        Assert.Contains("recipient_id = @me", sql);
        Assert.DoesNotContain("recipient_id is null", sql);
    }

    /// <summary>Tenant süzgəci HƏR İKİ sorğuda MƏCBURİDİR — bir şirkətin bildirişi
    /// digərinin başlığında görünə bilməz.</summary>
    [Theory]
    [InlineData(nameof(SupabaseNotificationInbox.ListRecentSql))]
    [InlineData(nameof(SupabaseNotificationInbox.MarkPersonalReadSql))]
    public void Every_query_filters_by_tenant(string which)
    {
        var sql = Normalize(which == nameof(SupabaseNotificationInbox.ListRecentSql)
            ? SupabaseNotificationInbox.ListRecentSql
            : SupabaseNotificationInbox.MarkPersonalReadSql);

        Assert.Contains("tenant_id = @t", sql);
    }

    /// <summary>Yeni bildiriş ƏN ÜSTDƏ olmalıdır — qutu tarixçə deyil, son xəbərlərdir.</summary>
    [Fact]
    public void The_inbox_is_ordered_newest_first()
    {
        var sql = Normalize(SupabaseNotificationInbox.ListRecentSql);

        Assert.Contains("order by created_at desc", sql);
    }

    /// <summary>
    /// Sorğu 100% parametrizədir — istifadəçi id-si və ya tenant sətir kimi yapışdırılmır.
    /// </summary>
    [Theory]
    [InlineData(nameof(SupabaseNotificationInbox.ListRecentSql))]
    [InlineData(nameof(SupabaseNotificationInbox.MarkPersonalReadSql))]
    public void Queries_use_bound_parameters_only(string which)
    {
        var sql = which == nameof(SupabaseNotificationInbox.ListRecentSql)
            ? SupabaseNotificationInbox.ListRecentSql
            : SupabaseNotificationInbox.MarkPersonalReadSql;

        // String interpolasiyası və ya konkatenasiya izi: sabitdə `{` və ya `'` + `+`.
        Assert.DoesNotContain("{", sql);
        Assert.DoesNotContain("' +", sql);
    }

    private static string Normalize(string sql) =>
        Regex.Replace(sql, @"\s+", " ").Trim().ToLowerInvariant();
}
