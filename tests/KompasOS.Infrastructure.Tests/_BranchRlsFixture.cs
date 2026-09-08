using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Database;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FİLİALLAR ARASI RLS testlərinin quraşdırması — <see cref="RlsTestFixture"/>-ın davamı.
///
/// <para>
/// <b>ƏSAS QƏRAR — siyasət mətni ƏL İLƏ KÖÇÜRÜLMÜR.</b> Predikat
/// <c>installer/migrations/009-support-branch-channel.sql</c> faylından ÇIXARILIR və yalnız
/// mühit adları əvəzlənir (<c>kompasos.</c> → <c>rls_test.</c>). Əgər siyasəti bura
/// kopyalasaydıq, test 009-un KEÇMİŞDƏKİ halını yoxlayardı: miqrasiya dəyişəndə test yaşıl
/// qalar, məhsul isə sınardı — yəni qapı öz mövzusunu itirərdi.
/// </para>
///
/// <para>
/// Çıxarış tapılmasa və ya birdən çox uyğunluq olsa <see cref="InvalidOperationException"/>
/// atılır. Sükutlu keçid YOXDUR: «siyasəti tapa bilmədim, ona görə yoxlamadım» ən pis cavabdır.
/// </para>
/// </summary>
public static class BranchRlsFixture
{
    /// <summary>Bir tenant, üç filial — ssenari CROSS-TENANT deyil, FİLİAL təcridi haqqındadır.</summary>
    public static readonly Guid Tenant = RlsTestFixture.TenantA;

    public static readonly Guid StoreA = new("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid StoreB = new("bbbbbbbb-0000-0000-0000-000000000002");
    public static readonly Guid StoreC = new("cccccccc-0000-0000-0000-000000000003");

    public static readonly Guid EmpA = new("aaaaaaaa-1111-0000-0000-000000000001");
    public static readonly Guid EmpB = new("bbbbbbbb-1111-0000-0000-000000000002");
    public static readonly Guid EmpC = new("cccccccc-1111-0000-0000-000000000003");

    /// <summary>A↔B danışığı — testlərin əsas hədəfi.</summary>
    public static readonly Guid TicketAb = new("11111111-2222-0000-0000-00000000000a");

    /// <summary>C-nin açdığı TEXNİKİ bilet — nəzarət sətri (filial daralması ona toxunmamalıdır).</summary>
    public static readonly Guid TicketTech = new("11111111-2222-0000-0000-00000000000b");

    /// <summary>
    /// 009-un cədvəl formasının MİNİMALI. Enum əvəzinə <c>text</c> işlədilir — bu, testin
    /// SÜBUT ETMƏDİYİ şeydir və şüurlu güzəştdir (bax sinif şərhindəki «əhatə olunmayan»).
    /// </summary>
    private const string SchemaSql = @"
CREATE TABLE IF NOT EXISTS rls_test.stores (id uuid PRIMARY KEY);

CREATE TABLE IF NOT EXISTS rls_test.employees (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    store_id uuid
);

CREATE TABLE IF NOT EXISTS rls_test.support_tickets (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    channel text NOT NULL,
    opened_by uuid,
    from_store_id uuid,
    to_store_id uuid
);

CREATE TABLE IF NOT EXISTS rls_test.support_messages (
    id uuid PRIMARY KEY,
    ticket_id uuid NOT NULL,
    body text NOT NULL
);

CREATE TABLE IF NOT EXISTS rls_test.support_participants (
    tenant_id uuid NOT NULL,
    ticket_id uuid NOT NULL,
    store_id uuid NOT NULL,
    PRIMARY KEY (ticket_id, store_id)
);

-- 009-dakı köməkçilərin GÖVDƏSİ ilə eyni: app.user_id → işçi → filial.
CREATE OR REPLACE FUNCTION rls_test.current_actor_id() RETURNS uuid AS $$
DECLARE v_raw text := current_setting('app.user_id', TRUE);
BEGIN
    IF v_raw IS NULL OR v_raw = '' THEN RETURN NULL; END IF;
    RETURN v_raw::uuid;
EXCEPTION WHEN invalid_text_representation THEN RETURN NULL;
END;
$$ LANGUAGE plpgsql STABLE;

CREATE OR REPLACE FUNCTION rls_test.current_actor_store_id() RETURNS uuid AS $$
DECLARE
    v_actor uuid := rls_test.current_actor_id();
    v_store uuid;
BEGIN
    IF v_actor IS NULL THEN RETURN NULL; END IF;
    SELECT e.store_id INTO v_store FROM rls_test.employees e WHERE e.id = v_actor;
    RETURN v_store;
END;
$$ LANGUAGE plpgsql STABLE SECURITY DEFINER;

ALTER TABLE rls_test.support_tickets      ENABLE ROW LEVEL SECURITY;
ALTER TABLE rls_test.support_tickets      FORCE  ROW LEVEL SECURITY;
ALTER TABLE rls_test.support_messages     ENABLE ROW LEVEL SECURITY;
ALTER TABLE rls_test.support_messages     FORCE  ROW LEVEL SECURITY;
ALTER TABLE rls_test.support_participants ENABLE ROW LEVEL SECURITY;
ALTER TABLE rls_test.support_participants FORCE  ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON rls_test.support_participants;
CREATE POLICY tenant_isolation ON rls_test.support_participants FOR ALL TO public
  USING (rls_test.current_is_master() OR tenant_id = rls_test.current_tenant_id())
  WITH CHECK (rls_test.current_is_master() OR tenant_id = rls_test.current_tenant_id());
";

    /// <summary>Sxem + 009-dan çıxarılmış siyasətlər. İdempotent.</summary>
    public static async Task ApplyAsync(NpgsqlDataSource source)
    {
        // Superuser altında bu testlər heç nə sübut etmir — dərhal dayan.
        await RlsTestFixture.EnsureRoleIsSubjectToRlsAsync(source).ConfigureAwait(false);

        var sql = SchemaSql
                  + PolicyFromMigration("support_tickets")
                  + PolicyFromMigration("support_messages");

        await using var conn = await source.OpenConnectionAsync().ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 009-dan bir cədvəlin siyasətini çıxarır və <c>rls_test</c> mühitinə uyğunlaşdırır.
    /// </summary>
    public static string PolicyFromMigration(string table)
    {
        var migration = File.ReadAllText(MigrationPath(), Encoding.UTF8);

        var pattern = @"CREATE POLICY tenant_isolation ON kompasos\." + Regex.Escape(table) + @"\b.*?;";
        var matches = Regex.Matches(migration, pattern, RegexOptions.Singleline);

        if (matches.Count != 1)
        {
            throw new InvalidOperationException(
                $"009 miqrasiyasında `kompasos.{table}` üçün DƏQİQ bir `CREATE POLICY tenant_isolation` "
                + $"gözlənilirdi, {matches.Count} tapıldı. Test siyasəti fayldan götürür; tapa "
                + "bilmirsə YOXLAMAMALI deyil, DAYANMALIDIR.");
        }

        var policy = matches[0].Value;

        // Yalnız MÜHİT adları dəyişir — predikatın MƏNTİQİ toxunulmur.
        // Enum cast-ı əvvəl atılır: test cədvəlində `channel` sadə `text`-dir.
        policy = policy.Replace("::kompasos.support_channel", string.Empty, StringComparison.Ordinal);
        policy = policy.Replace("public.current_is_master()", "rls_test.current_is_master()", StringComparison.Ordinal);
        policy = policy.Replace("kompasos.", "rls_test.", StringComparison.Ordinal);

        return $"\nDROP POLICY IF EXISTS tenant_isolation ON rls_test.{table};\n{policy}\n";
    }

    private static string MigrationPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "installer", "migrations",
                                         "009-support-branch-channel.sql")))
        {
            dir = dir.Parent;
        }

        if (dir is null)
            throw new FileNotFoundException("009-support-branch-channel.sql tapılmadı.");

        return Path.Combine(dir.FullName, "installer", "migrations", "009-support-branch-channel.sql");
    }

    /// <summary>Bütün test sətirlərini silir (master scope — FORCE RLS səbəbi ilə).</summary>
    public static async Task ResetAsync(NpgsqlDataSource source)
    {
        await using var session = await RlsTestFixture.OpenRootAsync(source).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"DELETE FROM rls_test.support_participants;
              DELETE FROM rls_test.support_messages;
              DELETE FROM rls_test.support_tickets;
              DELETE FROM rls_test.employees;
              DELETE FROM rls_test.stores;", session.Connection);
        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Üç filial, üç işçi, iki bilet. Master scope altından yazılır — FORCE RLS aktivdir.
    /// </summary>
    public static async Task SeedAsync(NpgsqlDataSource source)
    {
        await using var session = await RlsTestFixture.OpenRootAsync(source).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO rls_test.stores (id) VALUES (@sa), (@sb), (@sc);

            INSERT INTO rls_test.employees (id, tenant_id, store_id) VALUES
                (@ea, @t, @sa), (@eb, @t, @sb), (@ec, @t, @sc);

            -- A → B filiallar arası danışıq (iki mesajla).
            INSERT INTO rls_test.support_tickets (id, tenant_id, channel, opened_by, from_store_id, to_store_id)
            VALUES (@tab, @t, 'BRANCH', @ea, @sa, @sb);

            INSERT INTO rls_test.support_participants (tenant_id, ticket_id, store_id)
            VALUES (@t, @tab, @sa), (@t, @tab, @sb);

            INSERT INTO rls_test.support_messages (id, ticket_id, body) VALUES
                (gen_random_uuid(), @tab, 'Mal ötürülməsi barədə'),
                (gen_random_uuid(), @tab, 'Sabah göndəririk');

            -- NƏZARƏT SƏTRİ: C-nin açdığı TEXNİKİ bilet. Filial daralması ona toxunmamalıdır.
            INSERT INTO rls_test.support_tickets (id, tenant_id, channel, opened_by, from_store_id, to_store_id)
            VALUES (@ttech, @t, 'TECHNICAL', @ec, NULL, NULL);", session.Connection);

        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = Tenant;
        cmd.Parameters.Add("@sa", NpgsqlDbType.Uuid).Value = StoreA;
        cmd.Parameters.Add("@sb", NpgsqlDbType.Uuid).Value = StoreB;
        cmd.Parameters.Add("@sc", NpgsqlDbType.Uuid).Value = StoreC;
        cmd.Parameters.Add("@ea", NpgsqlDbType.Uuid).Value = EmpA;
        cmd.Parameters.Add("@eb", NpgsqlDbType.Uuid).Value = EmpB;
        cmd.Parameters.Add("@ec", NpgsqlDbType.Uuid).Value = EmpC;
        cmd.Parameters.Add("@tab", NpgsqlDbType.Uuid).Value = TicketAb;
        cmd.Parameters.Add("@ttech", NpgsqlDbType.Uuid).Value = TicketTech;

        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Aktoru təyin edir və blok bitəndə MÜTLƏQ təmizləyir.
    ///
    /// <para>
    /// <see cref="AmbientDbActor"/> statikdir — sızsa, növbəti test əvvəlkinin görünürlüyünü
    /// miras alar və nəticələr mənasızlaşar. <c>using</c> ilə işlədilir.
    /// </para>
    /// </summary>
    public static ActorScope As(Guid actorId) => new(actorId);

    public readonly struct ActorScope : IDisposable
    {
        public ActorScope(Guid actorId) => AmbientDbActor.Set(actorId);
        public void Dispose() => AmbientDbActor.Clear();
    }

    /// <summary>Verilmiş aktorun gözü ilə XAM sayğac — tətbiqin heç bir süzgəcindən keçmir.</summary>
    public static async Task<long> CountAsync(
        NpgsqlDataSource source, Guid actorId, string sql, Guid? param = null)
    {
        using (As(actorId))
        {
            await using var session = await RlsTestFixture.OpenScopeAsync(source, Tenant).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(sql, session.Connection);
            if (param is Guid p) cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = p;
            return (long)(await cmd.ExecuteScalarAsync().ConfigureAwait(false))!;
        }
    }
}
