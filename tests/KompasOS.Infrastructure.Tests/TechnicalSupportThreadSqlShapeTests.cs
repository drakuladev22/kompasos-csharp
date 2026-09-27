using System;
using System.Text.RegularExpressions;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// İşçinin öz texniki dəstək yazışması (sağ-aşağı söhbət düyməsi, 2026-09-27) — port
/// BAŞQASININ yazışmasını heç vaxt qaytarmır və «oxundu» işarəsi yalnız öz müraciətinə yazılır.
/// </summary>
public class TechnicalSupportThreadSqlShapeTests
{
    private static string Flat(string sql) => Regex.Replace(sql, @"\s+", " ");

    [Fact]
    public void Every_ticket_query_is_bound_to_the_tenant_and_to_the_actor_as_opener()
    {
        foreach (var raw in new[]
                 {
                     SupabaseTechnicalSupportThreadSource.LatestTicketSql,
                     SupabaseTechnicalSupportThreadSource.CountUnreadSql,
                     SupabaseTechnicalSupportThreadSource.MarkReadSql,
                 })
        {
            var sql = Flat(raw);
            Assert.Contains("tenant_id = @t", sql, StringComparison.Ordinal);
            Assert.Contains("opened_by = @me", sql, StringComparison.Ordinal);
        }
    }

    /// <summary>Filial söhbəti (BRANCH) və daxili müraciət (INTERNAL) bu pəncərəyə düşmür.</summary>
    [Fact]
    public void Only_the_technical_channel_is_read()
    {
        Assert.Contains("'TECHNICAL'::kompasos.support_channel", SupabaseTechnicalSupportThreadSource.LatestTicketSql, StringComparison.Ordinal);
        Assert.Contains("'TECHNICAL'::kompasos.support_channel", SupabaseTechnicalSupportThreadSource.CountUnreadSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Oxunmamış = hazırlayıcının son «oxundu» anından SONRAKI cavabları; işarə server vaxtıdır
    /// (client saatı müqayisəni pozardı), silinmiş mesaj sayılmır.
    /// </summary>
    [Fact]
    public void Unread_counts_developer_replies_after_the_server_side_read_marker()
    {
        var count = Flat(SupabaseTechnicalSupportThreadSource.CountUnreadSql);
        Assert.Contains("m.is_from_developer = TRUE", count, StringComparison.Ordinal);
        Assert.Contains("m.is_deleted = false", count, StringComparison.Ordinal);
        Assert.Contains("m.created_at > COALESCE(t.customer_last_read_at", count, StringComparison.Ordinal);

        Assert.Contains("SET customer_last_read_at = now()", Flat(SupabaseTechnicalSupportThreadSource.MarkReadSql),
            StringComparison.Ordinal);
        Assert.Contains("m.is_deleted = false", Flat(SupabaseTechnicalSupportThreadSource.MessagesSql),
            StringComparison.Ordinal);
    }
}
