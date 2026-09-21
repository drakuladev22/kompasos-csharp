using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Auth;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SİSTEM ROLLARININ İCAZƏ MATRİSİ KODDA VƏ MİQRASİYALARDA EYNİDİR.
///
/// <para>
/// <b>Nə sınmışdı:</b> «Açıq Sessiyalar» ekranı Root aktoru ilə belə
/// «<c>can_revoke_sessions</c> icazəsi tələb olunur» yazırdı. Kodda həmin flag
/// <c>R(Root, Ceo)</c>-dur, baza sxemi isə onu YALNIZ <c>ADMIN</c>-ə verirdi. Ölçüldükdə
/// fərq tək deyildi: 4 qrant çatışmır, 6 qrant artıq idi — o cümlədən anti-fraud
/// <c>can_approve_dual_control_override</c> Root/CEO-ya verilmişdi, halbuki cüt nəzarətin
/// mənası məhz odur ki, istəyən ilə təsdiqləyən fərqli olsun.
/// </para>
///
/// <para>
/// <b>Niyə heç bir mövcud test tutmadı:</b> <c>BaseSchemaMigrationContractTests</c> flag
/// SAYINI və rolların mövcudluğunu yoxlayır, MATRİSİ yox. Say düz olduğu üçün
/// («bir flag digəri ilə əvəzlənmişdi») hər şey yaşıl görünürdü.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı, real baza deyil:</b> sual «miqrasiyalar kodla eynidirmi», «canlı
/// baza nə vəziyyətdədir» deyil. Naxış <c>SqlMigrationRunnerTests</c> və
/// <c>RootCatalogSeedMigrationTests</c> ilə eynidir — bağlantısız işləyir.
/// </para>
/// </summary>
public sealed class PermissionMatrixContractTests
{
    /// <summary>
    /// Vəzifə KODU ↔ sistem ROLU. DB kodları Azərbaycancadır (<c>MAGAZA_MENECERI</c>),
    /// enum isə ingiliscə (<c>StoreManager</c>) — məhz bu uyğunsuzluq 009-da qüsur
    /// yaratmışdı: orada <c>'STORE_MANAGER'</c> yazılıb və <c>IN</c> heç nəyə uyğun
    /// gəlmədiyi üçün qrant SÜKUTLA düşməmişdi.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, SystemRole> PositionCodeToRole =
        new Dictionary<string, SystemRole>(StringComparer.Ordinal)
        {
            ["ROOT"] = SystemRole.Root,
            ["CEO"] = SystemRole.Ceo,
            ["ADMIN"] = SystemRole.Admin,
            ["HR_ADMIN"] = SystemRole.HrAdmin,
            ["MAGAZA_MENECERI"] = SystemRole.StoreManager,
            ["KAMERA_NEZARETCISI"] = SystemRole.CameraOperator,
            ["SATICI"] = SystemRole.Seller,
        };

    [Fact]
    public void Every_system_role_has_exactly_the_grants_the_code_catalog_declares()
    {
        var seeded = SeededMatrix();
        var problems = new List<string>();

        foreach (var (positionCode, role) in PositionCodeToRole)
        {
            var expected = PermissionCatalog.All
                .Where(p => p.DefaultRoles.Contains(role))
                .Select(p => p.DbKey)
                .ToHashSet(StringComparer.Ordinal);

            seeded.TryGetValue(positionCode, out var actual);
            actual ??= new HashSet<string>(StringComparer.Ordinal);

            foreach (var missing in expected.Except(actual).OrderBy(x => x, StringComparer.Ordinal))
                problems.Add($"{positionCode}: miqrasiyalarda ÇATIŞMIR — {missing}");
            foreach (var extra in actual.Except(expected).OrderBy(x => x, StringComparer.Ordinal))
                problems.Add($"{positionCode}: miqrasiyalarda ARTIQDIR — {extra}");
        }

        Assert.True(
            problems.Count == 0,
            "`PermissionCatalog` ilə miqrasiyaların qrant matrisi ayrılıb. CLAUDE.md §5: "
            + "hər qayda İKİ yerdədir və biri dəyişəndə digəri də dəyişməlidir."
            + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// Vəzifə kodlarının hamısı miqrasiyalarda HƏQİQƏTƏN mövcuddur.
    ///
    /// <para>
    /// 009-dakı qüsurun kök forması budur: <c>IN ('STORE_MANAGER', 'SELLER')</c> yazmaq
    /// xəta vermir, sadəcə sıfır sətrə uyğun gəlir. Uydurma kod yazılsa bu test sınır və
    /// qrantın sükutla itməsinin qarşısı alınır.
    /// </para>
    /// </summary>
    [Fact]
    public void No_migration_grants_to_a_position_code_that_does_not_exist()
    {
        var known = KnownPositionCodes();
        var used = ReferencedPositionCodes();

        var unknown = used.Except(known).OrderBy(x => x, StringComparer.Ordinal).ToList();

        Assert.True(
            unknown.Count == 0,
            "Bu vəzifə kodları qrant ifadələrində istifadə olunur, lakin `positions` seed-ində "
            + "YOXDUR — qrant sükutla düşməyəcək:"
            + Environment.NewLine + string.Join(", ", unknown));
    }

    /// <summary>Skanın özü sınıb boş nəticə verməməlidir.</summary>
    [Fact]
    public void The_scan_actually_finds_grants()
    {
        var total = SeededMatrix().Values.Sum(v => v.Count);
        Assert.True(total > 150, $"Yalnız {total} qrant tapıldı — regex sınmış ola bilər.");
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    /// <summary><c>WHERE … p.code = 'X'</c> forması.</summary>
    private static readonly Regex SingleGrant = new(
        @"SELECT p\.id, '(?<flag>[a-z_]+)', true\s+FROM kompasos\.positions p\s+"
        + @"WHERE p\.tenant_id IS NULL AND p\.code = '(?<code>[A-Z_]+)'",
        RegexOptions.Compiled);

    /// <summary><c>WHERE … p.code IN ('A', 'B')</c> forması — 009 məhz bunu işlədir.</summary>
    private static readonly Regex MultiGrant = new(
        @"SELECT p\.id, '(?<flag>[a-z_]+)', true\s+FROM kompasos\.positions p\s+"
        + @"WHERE p\.tenant_id IS NULL\s+AND p\.code IN \((?<codes>[^)]*)\)",
        RegexOptions.Compiled);

    /// <summary><c>VALUES ('CODE', 'flag')</c> forması — 014 bunu işlədir.</summary>
    private static readonly Regex ValuesGrant = new(
        @"\('(?<code>[A-Z_]+)',\s*'(?<flag>[a-z_]+)'\)",
        RegexOptions.Compiled);

    private static Dictionary<string, HashSet<string>> SeededMatrix()
    {
        var matrix = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        void Add(string code, string flag)
        {
            if (!matrix.TryGetValue(code, out var set))
                matrix[code] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(flag);
        }

        void Remove(string code, string flag)
        {
            if (matrix.TryGetValue(code, out var set)) set.Remove(flag);
        }

        foreach (var file in MigrationFiles())
        {
            var text = File.ReadAllText(file, Encoding.UTF8);

            foreach (Match m in SingleGrant.Matches(text))
                Add(m.Groups["code"].Value, m.Groups["flag"].Value);

            foreach (Match m in MultiGrant.Matches(text))
                foreach (Match c in Regex.Matches(m.Groups["codes"].Value, "'([A-Z_]+)'"))
                    Add(c.Groups[1].Value, m.Groups["flag"].Value);

            // 014 naxışı: INSERT bloku VERİFİR, DELETE bloku GERİ ALIR. Faylı iki yerə
            // bölüb hər bloku ayrı oxuyuruq — əks halda geri alınan qrant «verilmiş»
            // sayılardı və test yanlış yaşıl olardı.
            var deleteAt = text.IndexOf("DELETE FROM kompasos.position_permissions", StringComparison.Ordinal);
            if (deleteAt < 0) continue;

            var insertPart = text[..deleteAt];
            var deletePart = text[deleteAt..];

            if (insertPart.Contains("INSERT INTO kompasos.position_permissions", StringComparison.Ordinal))
                foreach (Match m in ValuesGrant.Matches(insertPart))
                    Add(m.Groups["code"].Value, m.Groups["flag"].Value);

            foreach (Match m in ValuesGrant.Matches(deletePart))
                Remove(m.Groups["code"].Value, m.Groups["flag"].Value);
        }

        return matrix;
    }

    private static HashSet<string> KnownPositionCodes()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in MigrationFiles())
        foreach (Match m in Regex.Matches(
                     File.ReadAllText(file, Encoding.UTF8),
                     @"INSERT INTO kompasos\.positions[^;]*?VALUES[^;]*?;",
                     RegexOptions.Singleline))
        foreach (Match c in Regex.Matches(m.Value, "'([A-Z_]{3,})'"))
            codes.Add(c.Groups[1].Value);
        return codes;
    }

    private static HashSet<string> ReferencedPositionCodes()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in MigrationFiles())
        {
            var text = File.ReadAllText(file, Encoding.UTF8);
            foreach (Match m in SingleGrant.Matches(text)) codes.Add(m.Groups["code"].Value);
            foreach (Match m in MultiGrant.Matches(text))
                foreach (Match c in Regex.Matches(m.Groups["codes"].Value, "'([A-Z_]+)'"))
                    codes.Add(c.Groups[1].Value);
        }
        return codes;
    }

    private static IEnumerable<string> MigrationFiles()
        => Directory.EnumerateFiles(
                Path.Combine(RepoRoot(), "installer", "migrations"), "*.sql")
            .OrderBy(f => f, StringComparer.Ordinal);

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }
}
