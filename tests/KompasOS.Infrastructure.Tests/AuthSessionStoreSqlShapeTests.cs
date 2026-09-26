using System;
using System.Linq;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-06 — <see cref="SupabaseAuthSessionStore"/>-un SQL forması.
///
/// <para>
/// <b>Niyə bu test:</b> FAZA 4 auditinin ən çox təkrarlanan qüsur sinfi «canlı sxemdə
/// olmayan sütun adı» idi (14 blok). Belə səhv kompilyasiya olunur, testlər susur və
/// yalnız istifadəçi həmin ekranı açanda <c>42703</c> kimi üzə çıxır. Sessiya yolunda bu,
/// «heç kim daxil ola bilmir» deməkdir — ona görə sütun adları burada kilidlənir.
/// </para>
///
/// <para>
/// Canlı sxem (schema-snapshot, <c>kompasos.auth_sessions</c>, 14 sütun):
/// <c>id, tenant_id, user_id, token_hash, context, issued_at, expires_at, last_seen_at,
/// absolute_expiry, revoked_at, revoked_by, revocation_reason, machine_name, ip_address</c>.
/// </para>
/// </summary>
public class AuthSessionStoreSqlShapeTests
{
    private static readonly string[] LiveColumns =
    {
        "id", "tenant_id", "user_id", "token_hash", "context",
        "issued_at", "expires_at", "last_seen_at", "absolute_expiry",
        "revoked_at", "revoked_by", "revocation_reason", "machine_name", "ip_address",
    };

    [Fact]
    public void Insert_uses_only_columns_that_exist_in_the_live_schema()
    {
        var sql = SupabaseAuthSessionStore.UpsertSql;
        var open = sql.IndexOf('(', sql.IndexOf("kompasos.auth_sessions", StringComparison.Ordinal));
        var close = sql.IndexOf(')', open);
        var columns = sql[(open + 1)..close]
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.NotEmpty(columns);
        foreach (var column in columns)
            Assert.Contains(column, LiveColumns);
    }

    /// <summary>
    /// Hər oxu MƏCBURİ <c>tenant_id</c> filtri daşımalıdır. RLS birinci qapıdır, bu SQL
    /// filtri isə ikinci — RLS policy-si tətbiq olunmamış bazada belə sessiya sətirləri
    /// kirayəçilər arasında görünməməlidir.
    /// </summary>
    [Fact]
    public void Every_read_filters_by_tenant()
    {
        Assert.Contains("tenant_id = @tenantId", SupabaseAuthSessionStore.SelectByTokenHashSql, StringComparison.Ordinal);
        Assert.Contains("tenant_id = @tenantId", SupabaseAuthSessionStore.SelectByIdSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>tenant_id</c> və <c>issued_at</c> <c>DO UPDATE</c> siyahısında OLMAMALIDIR:
    /// birincisi sessiyanı başqa kirayəçiyə köçürər (cross-tenant oğurluq vektoru),
    /// ikincisi mütləq müddətin başlanğıcını irəli sürüb tavanı mənasız edər.
    /// </summary>
    [Fact]
    public void Upsert_never_rewrites_tenant_or_issue_time()
    {
        var sql = SupabaseAuthSessionStore.UpsertSql;
        var doUpdate = sql[sql.IndexOf("DO UPDATE", StringComparison.Ordinal)..];

        Assert.DoesNotContain("tenant_id", doUpdate, StringComparison.Ordinal);
        Assert.DoesNotContain("issued_at", doUpdate, StringComparison.Ordinal);
        Assert.DoesNotContain("token_hash", doUpdate, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ləğv birtərəflidir: fon «toxunma» yazısı ləğvdən əvvəl oxunmuş sətri sonra yazsa
    /// belə <c>revoked_at</c> NULL-a QAYITMAMALIDIR — əks halda «Sessiyanı dayandır»
    /// qərarı sükutla silinərdi (2026-09-26).
    /// </summary>
    [Fact]
    public void Upsert_never_un_revokes_a_session()
    {
        var sql = SupabaseAuthSessionStore.UpsertSql;
        var doUpdate = sql[sql.IndexOf("DO UPDATE", StringComparison.Ordinal)..];

        Assert.Contains("COALESCE(cur.revoked_at, EXCLUDED.revoked_at)", doUpdate, StringComparison.Ordinal);
        Assert.Contains("COALESCE(cur.revoked_by, EXCLUDED.revoked_by)", doUpdate, StringComparison.Ordinal);
        Assert.DoesNotContain("revoked_at        = EXCLUDED.revoked_at", doUpdate, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>ip_address</c> canlı sxemdə <c>inet</c>-dir. Açıq cast olmasa parametr <c>text</c>
    /// kimi gedər və hər sessiya yazısı <c>42804</c> ilə sınardı.
    /// </summary>
    [Fact]
    public void Inet_column_is_cast_explicitly()
    {
        Assert.Contains("@ipAddress::inet", SupabaseAuthSessionStore.UpsertSql, StringComparison.Ordinal);
        Assert.Contains("ip_address::text", SupabaseAuthSessionStore.SelectColumns, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>context</c> CHECK-i MƏTN dəyərləri gözləyir (SPEC §17b: ADMIN_PANEL /
    /// CAMERA_DASHBOARD / KIOSK). Enum-un ədədi dəyərini yazsaydıq hər sessiya
    /// <c>23514</c> ilə sınardı.
    /// </summary>
    [Theory]
    [InlineData(SessionContext.AdminPanel, "ADMIN_PANEL")]
    [InlineData(SessionContext.CameraDashboard, "CAMERA_DASHBOARD")]
    [InlineData(SessionContext.Kiosk, "KIOSK")]
    public void Context_round_trips_through_the_db_labels(SessionContext context, string dbLabel)
    {
        Assert.Equal(dbLabel, SupabaseAuthSessionStore.ContextToDb(context));
        Assert.Equal(context, SupabaseAuthSessionStore.ContextFromDb(dbLabel));
    }

    /// <summary>Naməlum etiket SÜKUTLA bir dəyərə düşməməlidir — səhv sütun/miqrasiya görünsün.</summary>
    [Fact]
    public void Unknown_context_label_is_rejected_loudly()
    {
        Assert.Throws<NotSupportedException>(() => SupabaseAuthSessionStore.ContextFromDb("PANEL"));
    }

    /// <summary>Oxu sütunlarının SIRASI reader ordinal-larına bağlıdır — sayı kilidlənir.</summary>
    [Fact]
    public void Select_projects_all_fourteen_columns()
    {
        var select = SupabaseAuthSessionStore.SelectColumns;
        var body = select[(select.IndexOf("SELECT", StringComparison.Ordinal) + 6)..
                          select.IndexOf("FROM", StringComparison.Ordinal)];
        var count = body.Split(',', StringSplitOptions.RemoveEmptyEntries).Length;

        Assert.Equal(LiveColumns.Length, count);
    }
}
