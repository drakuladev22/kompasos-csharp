using System;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Database;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / SSENARİ 2 — <b>Filial C, A↔B danışığını GÖRMÜR</b> (canlı Postgres).
///
/// <para>
/// Bu, TENANT təcridi DEYİL — eyni şirkətin daxilində FİLİAL səviyyəli təcriddir və
/// 009 miqrasiyasının <c>current_actor_store_id()</c> əsaslı siyasəti ilə təmin olunur.
/// Mövcud <c>RlsIntegrationTests</c> yalnız cross-tenant halını yoxlayır; bu qapı fərqlidir.
/// </para>
///
/// <para>
/// <b>Sorğular XAMDIR</b> — tətbiqin heç bir süzgəcindən keçmir. Repozitoriya vasitəsilə
/// oxusaydıq, sıfır nəticə həm RLS-dən, həm də C# tərəfdəki <c>WHERE</c>-dən gələ bilərdi
/// və test hansının işlədiyini AYIRD EDƏ BİLMƏZDİ.
/// </para>
///
/// <para>
/// <b>Bu testin SÜBUT ETMƏDİYİ iki şey</b> (dürüstlük üçün açıq yazılır):
/// <list type="bullet">
///   <item>
///     <c>rls_test</c> mühiti tək rol altında qurulur, ona görə
///     <c>current_actor_store_id()</c>-in <c>SECURITY DEFINER</c> olmasının ZƏRURƏTİNİ
///     göstərmir — sahib rol öz cədvəlini onsuz da oxuyur.
///   </item>
///   <item>
///     <c>channel</c> burada <c>text</c>-dir, ENUM deyil — yəni enum/cast uyğunsuzluğu
///     (42883) sinfi əhatə olunmur.
///   </item>
/// </list>
/// Hər ikisi yalnız real <c>kompasos</c> sxemi üzərində, iki rolla qaçan testlə bağlana
/// bilər; o isə CI-yə «bütün miqrasiyaları tətbiq et + <c>kompasos_app</c> rolunu yarat»
/// addımı əlavə olunmadan HEÇ YERDƏ qaçmazdı (ölü test). Ayrıca iş kimi qeyd olunur.
/// </para>
/// </summary>
[Trait("Requires", "Postgres")]
[Collection("BranchRls")]
public class BranchChatRlsIsolationTests
{
    private const string CountBranchTickets =
        "SELECT count(*) FROM rls_test.support_tickets WHERE channel = 'BRANCH'";

    private static async Task<NpgsqlDataSource?> ReadyAsync()
    {
        if (string.IsNullOrWhiteSpace(RlsTestFixture.Dsn)) return null;

        var source = RlsTestFixture.CreateDataSource();
        await RlsTestFixture.ApplySchemaAsync(source).ConfigureAwait(false);
        await BranchRlsFixture.ApplyAsync(source).ConfigureAwait(false);
        await BranchRlsFixture.ResetAsync(source).ConfigureAwait(false);
        await BranchRlsFixture.SeedAsync(source).ConfigureAwait(false);

        // SEED SANITY: aktor assert-lərindən ƏVVƏL sətirlərin həqiqətən mövcud olduğunu
        // sübut edirik. Onsuz «hamı 0 görür» halı «təcrid işləyir» kimi oxunardı.
        await using (var root = await RlsTestFixture.OpenRootAsync(source).ConfigureAwait(false))
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM rls_test.support_tickets", root.Connection);
            Assert.Equal(2L, (long)(await cmd.ExecuteScalarAsync().ConfigureAwait(false))!);
        }

        return source;
    }

    [Fact]
    public async Task Uc_filialin_gorunusu_EYNI_seed_uzerinde_ferqlenir()
    {
        var source = await ReadyAsync();
        if (source is null) return;
        await using var _ = source;

        var a = await BranchRlsFixture.CountAsync(source, BranchRlsFixture.EmpA, CountBranchTickets);
        var b = await BranchRlsFixture.CountAsync(source, BranchRlsFixture.EmpB, CountBranchTickets);
        var c = await BranchRlsFixture.CountAsync(source, BranchRlsFixture.EmpC, CountBranchTickets);

        // MÜSBƏT NƏZARƏT eyni assert-in içindədir: «hamı 0» halı dərhal qırmızıdır.
        // Yalnız `c == 0` yoxlasaydıq, siyasət HƏR ŞEYİ bağlasa da test yaşıl qalardı.
        Assert.Equal((1L, 1L, 0L), (a, b, c));
    }

    [Fact]
    public async Task Filial_C_bileti_ID_ile_istese_de_gormur()
    {
        var source = await ReadyAsync();
        if (source is null) return;
        await using var _ = source;

        var seen = await BranchRlsFixture.CountAsync(
            source, BranchRlsFixture.EmpC,
            "SELECT count(*) FROM rls_test.support_tickets WHERE id = @id",
            BranchRlsFixture.TicketAb);

        Assert.Equal(0L, seen);
    }

    [Fact]
    public async Task Filial_C_mesajlari_da_gormur()
    {
        var source = await ReadyAsync();
        if (source is null) return;
        await using var _ = source;

        const string sql = "SELECT count(*) FROM rls_test.support_messages WHERE ticket_id = @id";

        var seenByC = await BranchRlsFixture.CountAsync(source, BranchRlsFixture.EmpC, sql, BranchRlsFixture.TicketAb);
        var seenByA = await BranchRlsFixture.CountAsync(source, BranchRlsFixture.EmpA, sql, BranchRlsFixture.TicketAb);

        // 009 iddia edir ki, mesaj görünürlüyü BİLETDƏN miras alınır (siyasət-içi alt-sorğuya
        // hədəf cədvəlin öz siyasəti tətbiq olunur). Bu, sınanmamış fərziyyə idi — burada
        // sınanır: C sıfır, A isə hər iki mesajı görür.
        Assert.Equal((0L, 2L), (seenByC, seenByA));
    }

    [Fact]
    public async Task Danisiga_qosulan_ucuncu_filial_GORMEYE_baslayir()
    {
        var source = await ReadyAsync();
        if (source is null) return;
        await using var _ = source;

        var before = await BranchRlsFixture.CountAsync(source, BranchRlsFixture.EmpC, CountBranchTickets);

        await using (var root = await RlsTestFixture.OpenRootAsync(source).ConfigureAwait(false))
        {
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO rls_test.support_participants (tenant_id, ticket_id, store_id) " +
                "VALUES (@t, @tk, @s)", root.Connection);
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = BranchRlsFixture.Tenant;
            cmd.Parameters.Add("@tk", NpgsqlDbType.Uuid).Value = BranchRlsFixture.TicketAb;
            cmd.Parameters.Add("@s", NpgsqlDbType.Uuid).Value = BranchRlsFixture.StoreC;
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        var after = await BranchRlsFixture.CountAsync(source, BranchRlsFixture.EmpC, CountBranchTickets);

        // Bu keçid sıfırın SƏBƏBİNİ qaydaya bağlayır: «heç nə işləmir» halında hər iki
        // dəyər 0 qalardı və test qırmızı olardı.
        Assert.Equal((0L, 1L), (before, after));
    }

    [Fact]
    public async Task App_user_id_qurulmasa_BRANCH_bagli_qalir()
    {
        var source = await ReadyAsync();
        if (source is null) return;
        await using var _ = source;

        // FAIL-CLOSED müqaviləsi: aktor naməlumdursa filial danışığı görünmür.
        AmbientDbActor.Clear();
        await using var session = await RlsTestFixture.OpenScopeAsync(source, BranchRlsFixture.Tenant)
            .ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(CountBranchTickets, session.Connection);

        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync().ConfigureAwait(false))!);
    }

    [Fact]
    public async Task TEXNIKI_kanal_filial_darligindan_TESIRLENMIR()
    {
        var source = await ReadyAsync();
        if (source is null) return;
        await using var _ = source;

        // 009 bunu AÇIQ vəd edir. Qapı olmasa, kimsə sınıq testi «hər kanalı daralt» deyə
        // «düzəldib» mövcud texniki dəstək qutusunu sükutla söndürərdi.
        var seen = await BranchRlsFixture.CountAsync(
            source, BranchRlsFixture.EmpC,
            "SELECT count(*) FROM rls_test.support_tickets WHERE channel = 'TECHNICAL'");

        Assert.Equal(1L, seen);
    }

    [Fact]
    public async Task Master_scope_A_ile_B_sohbetini_gorur()
    {
        var source = await ReadyAsync();
        if (source is null) return;
        await using var _ = source;

        // 008-in vendor qolu qorunur: Root cross-tenant dəstək masası üçün hər şeyi görür.
        await using var root = await RlsTestFixture.OpenRootAsync(source).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(CountBranchTickets, root.Connection);

        Assert.Equal(1L, (long)(await cmd.ExecuteScalarAsync().ConfigureAwait(false))!);
    }
}

/// <summary>
/// Paralellik SÖNDÜRÜLÜR: <see cref="AmbientDbActor"/> statikdir və eyni anda iki test
/// onu dəyişsə, nəticələr bir-birini korlayar.
/// </summary>
[CollectionDefinition("BranchRls", DisableParallelization = true)]
public sealed class BranchRlsCollection { }
