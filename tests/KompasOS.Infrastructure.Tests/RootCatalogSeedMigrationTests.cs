using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KompasOS.Core.Domain.RootControl;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// `013-seed-root-catalog.sql` KODDAKI KATALOQLA EYNİ QALIR.
///
/// <para>
/// <b>Nə üçün bu test var:</b> seed faylı <see cref="RootControlCatalog"/>-dan
/// generasiya olunub, lakin bazaya tətbiq olunan artefakt FAYLDIR. Kodda yeni parametr
/// əlavə edən şəxs faylı yeniləməsə, sürüşmə HEÇ BİR yerdə görünməzdi: proqram işləyər
/// (dəyər <c>DefaultLimits</c>-dən gələr), Root paneli parametri göstərər, bazada isə
/// sətir olmazdı — yəni operator dəyəri dəyişəndə... dəyişərdi, amma yeni tenant
/// onu heç vaxt almazdı. Bu, aylar sonra yaradılan tenant-da üzə çıxan qüsur növüdür.
/// </para>
///
/// <para>
/// <b>Niyə mətn skanı, real baza deyil:</b> sual «fayl kataloqla eynidirmi», «baza nə
/// vəziyyətdədir» deyil. Naxış <c>SqlMigrationRunnerTests.Real_miqrasiya_qovlugu…</c>
/// və <c>EveryRouteViewIsConstructibleTests</c> ilə eynidir — bağlantısız işləyir.
/// </para>
/// </summary>
public sealed class RootCatalogSeedMigrationTests
{
    /// <summary>
    /// Bir <c>VALUES</c> sətri:
    /// <c>('KEY', 'value', 'TYPE', 'min'|NULL, 'max'|NULL, 'izah')</c>.
    /// Sətirdaxili apostrof SQL qaydası ilə ikiqatdır (<c>''</c>), ona görə
    /// <c>(?:[^']|'')*</c> naxışı işlədilir.
    /// </summary>
    private static readonly Regex RowPattern = new(
        @"^\s{8}\('(?<key>[^']*)', '(?<value>(?:[^']|'')*)', '(?<type>[^']*)', "
        + @"(?<min>NULL|'(?:[^']|'')*'), (?<max>NULL|'(?:[^']|'')*'), "
        + @"'(?:[^']|'')*'\),?$",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// Kataloqa 013-den SONRA elave olunmus, ona gore ayrica fayl ile seed edilen acarlar.
    ///
    /// <para>
    /// <c>013</c> tetbiq olunub ve <c>schema_migrations</c>-da CEKSUMU var — fayli
    /// redakte etsek qosucu onu tekrar icra ETMIR, yeni setir hec bir bazaya catmaz.
    /// Deyer yenilenmeleri ucun <see cref="DefaultChangedByALaterMigration"/> var;
    /// bu siyahi ise TAM YENI acarlar ucundur.
    /// </para>
    ///
    /// <para>
    /// Her setir onu getiren miqrasiya adi ile yazilir. Siyahiya acar elave etmek
    /// TEK BASINA kifayet deyil — hemin miqrasiya faylini da yazmaq lazimdir, cunki
    /// <see cref="Every_new_key_is_actually_seeded_by_its_migration"/> faylin icinde
    /// acari axtarir.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, string> SeededByALaterMigration =
        new(StringComparer.Ordinal)
        {
            // Girisde uz qapisi — Root panelinden acilib-sondurulur (2026-09-21).
            ["FACE_GATE_ON_LOGIN_ENABLED"] = "018-face-gate-on-login.sql",
            // Yeni bildiris sesi — Root panelinden sondurulur (2026-09-27).
            ["NOTIFICATION_SOUND_ENABLED"] = "025-notification-sound.sql",
            // Ehtiyat nusxe muhərriki bu iki acari oxuyur — Root panelində görünməlidir (2026-09-27).
            ["BACKUP_MIN_RETENTION_DAYS"] = "026-backup-settings.sql",
            ["BACKUP_DUMP_TIMEOUT_SECONDS"] = "026-backup-settings.sql",
            // Satis xali derecesi -- Root paneline 2026-09-28-de cixdi (evvel hec kim oxumurdu).
            ["SALES_POINTS_CURRENCY_PER_POINT"] = "027-kpi-rewards.sql",
        };

    /// <summary>
    /// Sonraki miqrasiya ile gelen her acar HEQIQETEN hemin fayldadir.
    ///
    /// <para>
    /// Bu test olmasaydi <see cref="SeededByALaterMigration"/> siyahisi «istisna»
    /// deyil, DELIK olardi: acari siyahiya yazib miqrasiyani unutmaq yuxaridaki
    /// testi susdurar, bazada ise setir yaranmazdi — yeni tenant onu hec vaxt almazdi.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_new_key_is_actually_seeded_by_its_migration()
    {
        var problems = new List<string>();

        foreach (var (key, file) in SeededByALaterMigration)
        {
            var path = Path.Combine(RepoRoot(), "installer", "migrations", file);
            if (!File.Exists(path)) { problems.Add($"{key}: «{file}» fayli yoxdur"); continue; }

            var text = File.ReadAllText(path, Encoding.UTF8);
            if (!text.Contains($"'{key}'", StringComparison.Ordinal))
                problems.Add($"{key}: «{file}» faylinda hemin acar yazilmir");
            if (!text.Contains("ON CONFLICT (tenant_id, limit_key) DO NOTHING", StringComparison.Ordinal))
                problems.Add($"{key}: «{file}» mevcud deyerin uzerine yaza biler");
        }

        Assert.True(problems.Count == 0,
            "Sonraki miqrasiya ile gelen acarlar:"
            + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void The_seed_migration_covers_exactly_the_root_catalog()
    {
        var seeded = ParseSeed();
        var catalog = RootControlCatalog.All
            .Select(p => p.Key)
            .Where(k => !SeededByALaterMigration.ContainsKey(k))
            .ToHashSet(StringComparer.Ordinal);

        var missing = catalog.Except(seeded.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var extra = seeded.Keys.Except(catalog).OrderBy(k => k, StringComparer.Ordinal).ToList();

        Assert.True(
            missing.Count == 0 && extra.Count == 0,
            "013-seed-root-catalog.sql RootControlCatalog ilə uyğun deyil — faylı yenidən "
            + "generasiya edin (bax faylın başlığı)."
            + Environment.NewLine + "Faylda ÇATIŞMIR: " + Join(missing)
            + Environment.NewLine + "Faylda ARTIQDIR: " + Join(extra));
    }

    /// <summary>
    /// Yalnız açar deyil, DƏYƏR də eyni olmalıdır: defolt, tip və min/max. Açarı köçürüb
    /// dəyəri köhnə saxlamaq ən sakit sürüşmə formasıdır — baza bir rəqəm, kod başqasını
    /// bilərdi və heç bir yerdə xəta çıxmazdı.
    /// </summary>
    /// <summary>
    /// Defoltu SONRAKI miqrasiya dəyişmiş açarlar.
    ///
    /// <para>
    /// <c>013</c> artıq tətbiq olunub və <c>schema_migrations</c>-da ÇEKSUMU var — faylı
    /// redaktə etsək qoşucu onu təkrar icra ETMİR, yəni dəyişiklik heç bir bazaya çatmaz.
    /// Ona görə dəyər yeniləmələri ayrıca fayl ilə gəlir və bu test həmin açarları
    /// 013-ün MƏTNİ ilə tutuşdurmamalıdır: orada qəsdən KÖHNƏ rəqəm qalır.
    /// </para>
    ///
    /// <para>
    /// Siyahı QISA qalmalıdır. Hər sətir bir «kod ilə 013 razı deyil» halıdır və onu
    /// gətirən miqrasiya adı ilə yazılır ki, izi itməsin.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> DefaultChangedByALaterMigration = new(StringComparer.Ordinal)
    {
        // 017-idle-timeout-15-minutes.sql — 30 → 15 dəqiqə (sahibin qərarı, 2026-09-21).
        "ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES",
    };

    [Fact]
    public void Every_seeded_row_carries_the_same_default_and_bounds_as_the_catalog()
    {
        var seeded = ParseSeed();
        var problems = new List<string>();

        foreach (var p in RootControlCatalog.All)
        {
            if (!seeded.TryGetValue(p.Key, out var row)) continue;   // yuxarıdakı test tutur
            if (DefaultChangedByALaterMigration.Contains(p.Key)) continue;

            if (row.Value != p.DefaultRaw)
                problems.Add($"{p.Key}: defolt kod={p.DefaultRaw} fayl={row.Value}");
            if (row.Min != p.MinValue)
                problems.Add($"{p.Key}: min kod={p.MinValue ?? "NULL"} fayl={row.Min ?? "NULL"}");
            if (row.Max != p.MaxValue)
                problems.Add($"{p.Key}: max kod={p.MaxValue ?? "NULL"} fayl={row.Max ?? "NULL"}");

            var expectedType = ExpectedValueType(p.Type);
            if (row.Type != expectedType)
                problems.Add($"{p.Key}: tip kod={expectedType} fayl={row.Type}");
        }

        Assert.True(problems.Count == 0,
            "Seed faylı ilə kataloq arasında dəyər fərqi:"
            + Environment.NewLine + string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// <c>system_limits_value_type_check</c> yalnız dörd dəyər qəbul edir. Beşincisini
    /// yazsaydıq, miqrasiya canlı bazada CHECK pozuntusu ilə dayanardı — və bu, yalnız
    /// tətbiq anında görünərdi.
    /// </summary>
    [Fact]
    public void No_row_uses_a_value_type_the_table_check_would_reject()
    {
        var allowed = new[] { "INTEGER", "DECIMAL", "BOOLEAN", "TEXT" };
        var offenders = ParseSeed()
            .Where(kv => !allowed.Contains(kv.Value.Type, StringComparer.Ordinal))
            .Select(kv => $"{kv.Key} => {kv.Value.Type}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "system_limits.value_type yalnız INTEGER/DECIMAL/BOOLEAN/TEXT qəbul edir:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// Skanın özü sınıb boş nəticə verməməlidir — sıfır sətir tapılsaydı birinci test
    /// «hamısı çatışmır» deyib doğru səbəbi gizlədərdi.
    /// </summary>
    [Fact]
    public void The_scan_actually_finds_rows()
        => Assert.True(ParseSeed().Count > 100, $"Yalnız {ParseSeed().Count} sətir tapıldı — regex sınıb ola bilər.");

    /// <summary>
    /// Mövcud sətir ÜZƏRİNƏ YAZILMIR: operatorun Root paneldən seçdiyi dəyər faylın
    /// təkrar icrasında itməməlidir. Bu bənd silinsə, hər yenidən tətbiq sahibkarın
    /// bütün seçimlərini sükutla defolta qaytarardı.
    /// </summary>
    [Fact]
    public void The_seed_never_overwrites_an_existing_value()
        => Assert.Contains("ON CONFLICT (tenant_id, limit_key) DO NOTHING", SeedText(), StringComparison.Ordinal);

    /// <summary>
    /// Hər funksiyada <c>SET search_path</c> bəndi olmalıdır — Supabase pooler-də defolt
    /// <c>search_path</c> <c>"$user", public</c>-dir və sxemsiz müraciət
    /// <c>42P01</c> verərdi. Eyni qayda <c>BaseSchemaMigrationContractTests</c>-dədir.
    /// </summary>
    [Fact]
    public void Every_function_pins_its_search_path()
    {
        var text = SeedText();
        var functions = Regex.Matches(text, @"CREATE OR REPLACE FUNCTION\s+(?<name>[\w\.]+)\s*\(");

        Assert.NotEmpty(functions);
        foreach (Match f in functions)
        {
            var tail = text[f.Index..];
            var body = tail[..Math.Min(tail.Length, 400)];
            Assert.True(
                body.Contains("SET search_path", StringComparison.Ordinal),
                $"«{f.Groups["name"].Value}» funksiyasında `SET search_path` yoxdur.");
        }
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static string ExpectedValueType(RootParamType type) => type switch
    {
        RootParamType.Int => "INTEGER",
        RootParamType.Decimal => "DECIMAL",
        RootParamType.Bool => "BOOLEAN",
        _ => "TEXT",
    };

    private static string Join(IEnumerable<string> keys)
    {
        var list = keys.ToList();
        return list.Count == 0 ? "(yoxdur)" : string.Join(", ", list);
    }

    private static Dictionary<string, (string Value, string Type, string? Min, string? Max)> ParseSeed()
    {
        var rows = new Dictionary<string, (string, string, string?, string?)>(StringComparer.Ordinal);
        foreach (Match m in RowPattern.Matches(SeedText()))
        {
            rows[Unquote(m.Groups["key"].Value)!] = (
                Unquote(m.Groups["value"].Value)!,
                m.Groups["type"].Value,
                UnquoteNullable(m.Groups["min"].Value),
                UnquoteNullable(m.Groups["max"].Value));
        }
        return rows;
    }

    private static string? Unquote(string raw) => raw.Replace("''", "'");

    private static string? UnquoteNullable(string raw)
        => raw == "NULL" ? null : Unquote(raw.Trim('\''));

    private static string SeedText()
        => File.ReadAllText(
            Path.Combine(RepoRoot(), "installer", "migrations", "013-seed-root-catalog.sql"),
            Encoding.UTF8);

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }
}
