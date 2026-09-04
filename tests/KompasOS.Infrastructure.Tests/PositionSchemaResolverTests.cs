using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Infrastructure.Database;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Senior review #2 və #3 reqressiyaları — <see cref="PositionSchemaResolver"/>.
/// <list type="bullet">
/// <item>#2 — <c>catch { }</c> HƏR istisnanı udurdu və keçici bağlantı problemində
///   <c>'SELLER'::text</c> fallback-ını STATIC keşə yazırdı → CEO prosesin sonuna qədər
///   SATICI qalırdı.</item>
/// <item>#3 — iki ayrı non-volatile keş sahəsi arasında yarış: rol ifadəsi position-ad
///   ifadəsindən ƏVVƏL yazılırdı, digər thread <c>null</c> oxuyub SQL-ə qoyurdu →
///   <c>42601 syntax error</c>.</item>
/// </list>
/// <para>Keş proses-lokal static-dir — hər test onu təmizləyir (<see cref="Dispose"/>).</para>
/// </summary>
public class PositionSchemaResolverTests : IDisposable
{
    public PositionSchemaResolverTests() => PositionSchemaResolver.ResetCacheForTests();

    public void Dispose() => PositionSchemaResolver.ResetCacheForTests();

    // ───────────────────── #2 — keçici xəta keşlənməməlidir ───────────────────── //

    /// <summary>
    /// BUG-IN ÖZÜ: bağlı olmayan/əlçatmaz bağlantı `catch { }`-ə düşürdü, boş sütun dəsti
    /// qaytarılırdı və `'SELLER'::text` STATIC sahəyə yazılırdı. İndi istisna yuxarı
    /// ötürülür və keşə HEÇ NƏ yazılmır.
    /// </summary>
    [Fact]
    public async Task Transient_Connection_Failure_Throws_And_Does_Not_Poison_Cache()
    {
        await using var conn = new NpgsqlConnection(
            "Host=127.0.0.1;Port=1;Database=kompasos_nope;Username=u;Password=p;Timeout=1");

        // Bağlantı açıq deyil → 42P01 DEYİL → udulmamalıdır.
        await Assert.ThrowsAnyAsync<Exception>(
            () => PositionSchemaResolver.GetRoleColumnExpressionAsync(conn));

        Assert.Null(PositionSchemaResolver.CachedForTests);
    }

    /// <summary>
    /// Uğursuz cəhddən sonra keş boş qaldığı üçün NÖVBƏTİ çağırış yenidən discovery-yə
    /// gedir (yəni bir dəfəlik şəbəkə problemi qalıcı downgrade yaratmır).
    /// </summary>
    [Fact]
    public async Task Failed_Discovery_Is_Retried_On_Next_Call()
    {
        await using var conn = new NpgsqlConnection(
            "Host=127.0.0.1;Port=1;Database=kompasos_nope;Username=u;Password=p;Timeout=1");

        await Assert.ThrowsAnyAsync<Exception>(() => PositionSchemaResolver.GetRoleColumnExpressionAsync(conn));
        await Assert.ThrowsAnyAsync<Exception>(() => PositionSchemaResolver.GetRoleColumnExpressionAsync(conn));

        Assert.Null(PositionSchemaResolver.CachedForTests);
    }

    /// <summary>Paralel çağırışların heç biri də keşi zəhərləməməlidir.</summary>
    [Fact]
    public async Task Concurrent_Failures_Never_Cache_Fallback()
    {
        var tasks = Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var conn = new NpgsqlConnection(
                "Host=127.0.0.1;Port=1;Database=kompasos_nope;Username=u;Password=p;Timeout=1");
            try { await PositionSchemaResolver.GetRoleColumnExpressionAsync(conn); }
            catch { /* gözlənilir */ }
        }).ToArray();

        await Task.WhenAll(tasks);

        Assert.Null(PositionSchemaResolver.CachedForTests);
    }

    // ───────────────────── #3 — atomik, tam-dolu keş ───────────────────── //

    /// <summary>
    /// Hər sütun kombinasiyası üçün HƏR İKİ ifadə eyni anda qurulur — yarımçıq
    /// (biri dolu, digəri <c>null</c>) vəziyyət struktur olaraq mümkün deyil.
    /// </summary>
    [Theory]
    [InlineData(new[] { "role_code", "title" }, "UPPER(p.role_code)", "p.title")]
    [InlineData(new[] { "role", "name" }, "UPPER(p.role)", "p.name")]
    [InlineData(new[] { "system_role", "display_name" }, "UPPER(p.system_role)", "p.display_name")]
    [InlineData(new[] { "role_code" }, "UPPER(p.role_code)", "NULL::text")]
    [InlineData(new[] { "title" }, "'SELLER'::text", "p.title")]
    [InlineData(new string[0], "'SELLER'::text", "NULL::text")]
    public void BuildSchema_Always_Populates_Both_Expressions(string[] cols, string expectedRole, string expectedName)
    {
        var schema = PositionSchemaResolver.BuildSchema(
            new HashSet<string>(cols, StringComparer.OrdinalIgnoreCase));

        Assert.Equal(expectedRole, schema.RoleColumnExpr);
        Assert.Equal(expectedName, schema.PositionNameExpr);
        Assert.False(string.IsNullOrWhiteSpace(schema.RoleColumnExpr));
        Assert.False(string.IsNullOrWhiteSpace(schema.PositionNameExpr));
    }

    /// <summary>Sütun adı prioriteti: role_code → role → system_role → code (əvvəlki davranış qorunur).</summary>
    [Fact]
    public void BuildSchema_Respects_Column_Priority()
    {
        var schema = PositionSchemaResolver.BuildSchema(
            new HashSet<string>(new[] { "role", "role_code", "system_role", "code", "name", "title", "name_az" },
                StringComparer.OrdinalIgnoreCase));

        Assert.Equal("UPPER(p.role_code)", schema.RoleColumnExpr);
        Assert.Equal("p.title", schema.PositionNameExpr);
    }

    /// <summary>
    /// REQRESSİYA — «HƏR KƏS SATICI» BUG-I.
    /// <para>
    /// Canlı sxem (<c>--dump-employees</c> ilə təsdiqlənib): <c>kompasos.positions</c>-da
    /// <c>role_code</c>/<c>role</c>/<c>system_role</c> YOXDUR; rol <c>code</c>-da, vəzifə adı
    /// <c>name_az</c>-dadır. Köhnə kod heç birini tanımayıb <c>'SELLER'::text</c>-ə düşürdü,
    /// yəni CEO/Root/HR — hamısı Satıcı kimi login olurdu və naviqasiya demək olar boş qalırdı
    /// («bölmələr açılmır» şikayətinin kök səbəbi).
    /// </para>
    /// </summary>
    [Fact]
    public void BuildSchema_Handles_The_Live_Positions_Schema()
    {
        var live = new HashSet<string>(
            new[]
            {
                "id", "tenant_id", "code", "name_az", "priority", "is_system",
                "is_camera_type", "description", "is_active", "created_by",
                "created_at", "updated_at", "is_store_tier",
            },
            StringComparer.OrdinalIgnoreCase);

        var schema = PositionSchemaResolver.BuildSchema(live);

        Assert.Equal("UPPER(p.code)", schema.RoleColumnExpr);
        Assert.Equal("p.name_az", schema.PositionNameExpr);
        Assert.NotEqual(PositionSchemaResolver.RoleFallbackExpr, schema.RoleColumnExpr);
    }

    /// <summary>
    /// Canlı sxemdəki HƏR rol kodu <see cref="RoleCodeParser"/> tərəfindən tanınmalıdır —
    /// əks halda sütun düzgün oxunsa belə rol fail-closed rədd edilər.
    /// </summary>
    [Theory]
    [InlineData("ROOT", SystemRole.Root)]
    [InlineData("CEO", SystemRole.Ceo)]
    [InlineData("ADMIN", SystemRole.Admin)]
    [InlineData("HR_ADMIN", SystemRole.HrAdmin)]
    [InlineData("MAGAZA_MENECERI", SystemRole.StoreManager)]
    [InlineData("KAMERA_NEZARETCISI", SystemRole.CameraOperator)]
    [InlineData("SATICI", SystemRole.Seller)]
    public void Live_Position_Codes_Are_All_Recognised(string code, SystemRole expected)
    {
        Assert.True(RoleCodeParser.TryParse(code, out var role), $"«{code}» tanınmadı.");
        Assert.Equal(expected, role);
    }

    /// <summary>
    /// Keş dolu olduqda fast-path bağlantıya ÜMUMİYYƏTLƏ toxunmur və hər iki ifadəni
    /// EYNİ snapshot-dan qaytarır — köhnə koddakı «rol dolu, ad hələ null» pəncərəsi
    /// artıq mövcud deyil (bağlantı əlçatmazdır; istisna atılsa test düşərdi).
    /// </summary>
    [Fact]
    public async Task Cached_FastPath_Returns_Both_Values_Without_Touching_Connection()
    {
        PositionSchemaResolver.SeedCacheForTests(
            new PositionSchemaResolver.PositionSchema("UPPER(p.role_code)", "p.title"));

        await using var conn = new NpgsqlConnection(
            "Host=127.0.0.1;Port=1;Database=kompasos_nope;Username=u;Password=p;Timeout=1");

        var roleExpr = await PositionSchemaResolver.GetRoleColumnExpressionAsync(conn);
        var nameExpr = await PositionSchemaResolver.GetPositionNameExpressionAsync(conn);

        Assert.Equal("UPPER(p.role_code)", roleExpr);
        Assert.Equal("p.title", nameExpr);
    }

    /// <summary>Paralel oxucuların hamısı eyni, tam-dolu cütü görür (yarım vəziyyət yoxdur).</summary>
    [Fact]
    public async Task Concurrent_Readers_Never_See_Half_Written_Cache()
    {
        PositionSchemaResolver.SeedCacheForTests(
            new PositionSchemaResolver.PositionSchema("UPPER(p.role)", "p.name"));

        var tasks = Enumerable.Range(0, 32).Select(async _ =>
        {
            await using var conn = new NpgsqlConnection(
                "Host=127.0.0.1;Port=1;Database=kompasos_nope;Username=u;Password=p;Timeout=1");
            var role = await PositionSchemaResolver.GetRoleColumnExpressionAsync(conn);
            var name = await PositionSchemaResolver.GetPositionNameExpressionAsync(conn);
            return (role, name);
        }).ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.All(results, r =>
        {
            Assert.Equal("UPPER(p.role)", r.role);
            Assert.Equal("p.name", r.name);
        });
    }
}
