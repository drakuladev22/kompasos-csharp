using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Npgsql;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Y-15 / Y-20 — mərkəzi Postgres bağlantı hovuzunun reqressiya testləri.
///
/// <para>
/// <b>Niyə bu paket var (CLAUDE.md «bilinən həssas sahə»):</b> Python versiyası çökmə və
/// donma səbəbindən tərk edildi. C# port-unda hər repozitoriya öz
/// <c>NpgsqlDataSource</c>-unu qururdu — 91 çağırış nöqtəsi, hər biri Npgsql-in defolt
/// <c>Maximum Pool Size=100</c> ilə. Supabase pooler-inin sessiya kvotası dolan kimi növbəti
/// <c>OpenConnectionAsync</c> hovuz taymautuna qədər bloklanır və istifadəçi «proqram
/// get-gedə yavaşlayır, sonra donur» görür. Python-da bu problem yox idi, çünki orada TƏK
/// mərkəzi <c>connection.py</c> hovuzu vardı.
/// </para>
/// </summary>
// CI: `Integration tests (Postgres RLS)` iş axını Linux-da MƏHZ bu trait-i süzür.
// Şərt: sinif BOŞ Postgres-də işləməlidir — lazım olan cədvəlləri ÖZÜ qurur və
// `kompasos.*` production sxemasına dəymir. Sxemə ehtiyacı olanlar
// `Requires=KompasosSchema` daşıyır və bu job-da süzülür.
[Trait("Requires", "Postgres")]
public sealed class CentralConnectionPoolTests
{
    private const string DsnA = "Host=alpha.example.invalid;Port=5432;Database=kompas_a;Username=u;Password=p";
    private const string DsnB = "Host=beta.example.invalid;Port=5432;Database=kompas_b;Username=u;Password=p";

    // ================= (a) eyni DSN → TƏK data source ================= //

    [Fact]
    public async Task Eyni_DSN_ucun_hemise_EYNI_data_source_qaytarilir()
    {
        var config = new MutableConfig(DsnA);
        await using var provider = new NpgsqlDataSourceProvider(config);

        var first = await provider.GetAsync();
        var second = await provider.GetAsync();
        var third = await provider.ReloadAsync();

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Same(first, third);
        Assert.Equal(1, provider.ActiveDataSourceCount);
    }

    [Fact]
    public async Task Paralel_50_cagiris_da_TEK_data_source_qurur()
    {
        var config = new MutableConfig(DsnA);
        await using var provider = new NpgsqlDataSourceProvider(config);

        // «Soyuq start»da 50 repozitoriya eyni anda bağlantı istəyir — bu, tətbiqin açılış
        // anıdır və məhz orada köhnə kod 50 ayrı hovuz qururdu.
        var results = new ConcurrentBag<NpgsqlDataSource?>();
        await Task.WhenAll(Enumerable.Range(0, 50).Select(async _ =>
            results.Add(await provider.GetAsync())));

        Assert.Equal(50, results.Count);
        Assert.Single(results.Distinct());
        Assert.Equal(1, provider.ActiveDataSourceCount);
        // Konfiqurasiya faylı 50 dəfə yox, BİR dəfə oxundu — `ConfigManager.LoadAsync` hər
        // çağırışda diskdən oxuyub AES-GCM açır, yəni sorğu başına oxu yeni bir yavaşlama olardı.
        Assert.Equal(1, config.LoadCount);
    }

    [Fact]
    public async Task Butun_repozitoriyalar_eyni_IConfigManager_ile_EYNI_provideri_gorur()
    {
        var config = new MutableConfig(DsnA);

        // `For(...)` repozitoriyaların ARTIQ sahib olduğu config obyektindən çıxış edir —
        // 53 konstruktoru dəyişmədən bütün ağac eyni hovuza bağlanır.
        var fromRepoA = NpgsqlDataSourceProvider.For(config);
        var fromRepoB = NpgsqlDataSourceProvider.For(config);
        Assert.Same(fromRepoA, fromRepoB);
        Assert.Same(await fromRepoA.GetAsync(), await fromRepoB.GetAsync());

        // Ayrı config (ayrı quraşdırma / ayrı test) ayrı hovuz alır — qlobal `static` sızma yoxdur.
        var other = NpgsqlDataSourceProvider.For(new MutableConfig(DsnA));
        Assert.NotSame(fromRepoA, other);

        await fromRepoA.DisposeAsync();
        await other.DisposeAsync();
    }

    // ================= (b) DSN dəyişdi → yenisi qurulur, köhnəsi drain ================= //

    [Fact]
    public async Task DSN_deyisende_YENI_hovuz_qurulur_ve_KOHNESI_drain_olunur()
    {
        var config = new MutableConfig(DsnA);
        await using var provider = new NpgsqlDataSourceProvider(config);

        var beforeSwitch = await provider.GetAsync();
        Assert.NotNull(beforeSwitch);
        Assert.Contains("alpha.example.invalid", beforeSwitch!.ConnectionString);

        config.Dsn = DsnB;
        var afterSwitch = await provider.ReloadAsync();

        // 1) Yeni hovuz YENİ bazaya baxır.
        Assert.NotNull(afterSwitch);
        Assert.NotSame(beforeSwitch, afterSwitch);
        Assert.Contains("beta.example.invalid", afterSwitch!.ConnectionString);

        // 2) Köhnə hovuz DRAIN olunub — bu, Y-20-nin özüdür. Drain edilməsəydi köhnə bazaya
        //    açıq bağlantılar qalar, `HealthCheckAsync` KÖHNƏ bazanı yoxlayar və operator
        //    switch-i uğurlu sanardı.
        await Assert.ThrowsAsync<ObjectDisposedException>(
            async () => await beforeSwitch.OpenConnectionAsync());

        Assert.Equal(1, provider.ActiveDataSourceCount);
    }

    [Fact]
    public async Task DSN_deyismeyibse_hovuz_ZORLA_yeniden_qurulmur()
    {
        var config = new MutableConfig(DsnA);
        await using var provider = new NpgsqlDataSourceProvider(config);

        var first = await provider.GetAsync();
        var second = await provider.ReloadAsync();

        // DB switch axını `ReloadAsync` çağırır. DSN dəyişməyibsə (məsələn switch ləğv olunub)
        // hovuzu yıxmaq bütün açıq bağlantıları qopardardı — heç bir səbəb olmadan.
        Assert.Same(first, second);
        Assert.Equal(1, provider.ActiveDataSourceCount);
        // Konfiqurasiya HƏQİQƏTƏN yenidən oxundu (yəni «eynidir» qərarı köhnə keşdən deyil,
        // faktiki müqayisədən gəldi) — əks halda test Y-20-ni yalandan yaşıl göstərərdi.
        Assert.True(config.LoadCount >= 2);
    }

    [Fact]
    public async Task Konfiqurasiya_yoxdursa_null_qayidir_RequireAsync_ise_aciq_xeta_atir()
    {
        var config = new MutableConfig(null);
        await using var provider = new NpgsqlDataSourceProvider(config);

        Assert.Null(await provider.GetAsync());
        Assert.Equal(0, provider.ActiveDataSourceCount);

        // Sükutlu uğursuzluq yoxdur: DSN olmayanda «boş nəticə» qaytarmaq bağlantı
        // nasazlığını «məlumat yoxdur» kimi göstərərdi.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await provider.RequireAsync());
        Assert.Contains("PostgresDsn", ex.Message);
    }

    [Fact]
    public async Task Config_oxusu_muveqqeti_sinsa_movcud_hovuz_saxlanilir()
    {
        var config = new MutableConfig(DsnA);
        await using var provider = new NpgsqlDataSourceProvider(config);
        var working = await provider.GetAsync();

        config.ThrowOnLoad = new IOException("config faylı kilidlidir");
        var afterFailure = await provider.ReloadAsync();

        // Fayl kilidi kimi keçici xəta bütün tətbiqi söndürməməlidir; hovuz qalır və növbəti
        // cəhddə yenilənir. (Xəbərdarlıq loglanır — sükutla keçmir.)
        Assert.Same(working, afterFailure);
    }

    [Fact]
    public async Task Dispose_olunmus_provider_evezine_For_yeni_nusxe_qaytarir()
    {
        var config = new MutableConfig(DsnA);
        var first = NpgsqlDataSourceProvider.For(config);
        await first.DisposeAsync();

        var second = NpgsqlDataSourceProvider.For(config);
        Assert.NotSame(first, second);
        Assert.NotNull(await second.GetAsync());
        await second.DisposeAsync();
    }

    // ================= hovuz ölçüsü və log təhlükəsizliyi ================= //

    [Fact]
    public void Hovuz_heddi_tetbiq_olunur_amma_operatorun_deyeri_ustundur()
    {
        var applied = new NpgsqlConnectionStringBuilder(
            NpgsqlDataSourceProvider.ApplyPoolLimits(DsnA));
        Assert.Equal(NpgsqlDataSourceProvider.DefaultMaxPoolSize, applied.MaxPoolSize);

        var explicitDsn = DsnA + ";Maximum Pool Size=25";
        var kept = new NpgsqlConnectionStringBuilder(
            NpgsqlDataSourceProvider.ApplyPoolLimits(explicitDsn));
        Assert.Equal(25, kept.MaxPoolSize);
    }

    [Fact]
    public void Log_ucun_DSN_tesviri_parolu_SIZDIRMIR()
    {
        var redacted = NpgsqlDataSourceProvider.Redact(
            "Host=h.example.invalid;Database=d;Username=admin;Password=SUPER-SECRET-42");

        Assert.DoesNotContain("SUPER-SECRET-42", redacted);
        Assert.DoesNotContain("admin", redacted);
        Assert.Contains("h.example.invalid", redacted);
    }

    // ================= Y-15 sürüşməsinə qarşı struktur qapısı ================= //

    /// <summary>
    /// Y-15 triyajda AKTİV ŞƏKİLDƏ PİSLƏŞİRDİ: 85 → 89 çağırış, çünki hər yeni repozitoriya
    /// naxışı kopyalayırdı və heç nə buna mane olmurdu. Bu test həmin qapını qoyur.
    /// </summary>
    [Fact]
    public void Yalniz_merkezi_provider_ve_vendor_qapisi_NpgsqlDataSource_qura_biler()
    {
        var allowed = new[] { "NpgsqlDataSourceProvider.cs", "VendorDataSource.cs" };
        var offenders = new List<string>();
        var pattern = new Regex(@"NpgsqlDataSource\.Create\s*\(", RegexOptions.Compiled);

        foreach (var path in Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            if (allowed.Contains(Path.GetFileName(path), StringComparer.Ordinal)) continue;
            if (pattern.IsMatch(File.ReadAllText(path))) offenders.Add(Path.GetFileName(path));
        }

        Assert.True(offenders.Count == 0,
            "Bu fayllar öz bağlantı hovuzunu qurur (Y-15 qayıdıb). Mərkəzi " +
            "NpgsqlDataSourceProvider.For(_config) istifadə et:\n  " +
            string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Y-20: <see cref="Npgsql.NpgsqlDataSource"/> sahəsini «bir dəfə qur, bir daha toxunma»
    /// (<c>??=</c>) naxışı ilə saxlamaq DB switch-i sükutla yalan edir.
    /// </summary>
    [Fact]
    public void Hec_bir_sinif_data_source_sahesini_birdefelik_keslemir()
    {
        var pattern = new Regex(@"_\w*[Ss]ource\s*\?\?=\s*", RegexOptions.Compiled);
        var offenders = new List<string>();

        foreach (var path in Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;
            var text = File.ReadAllText(path);
            if (!text.Contains("NpgsqlDataSource")) continue;
            if (pattern.IsMatch(text)) offenders.Add(Path.GetFileName(path));
        }

        Assert.True(offenders.Count == 0,
            "«bir dəfə qur, bir daha yoxlama» naxışı DB switch-dən sonra KÖHNƏ bazaya bağlı " +
            "qalır (Y-20):\n  " + string.Join("\n  ", offenders));
    }

    // ================= (c) tenant semantikası ================= //

    /// <summary>
    /// Mərkəzi hovuz BAĞLANTINI paylaşır, <c>app.tenant_id</c> GUC-unu YOX. Bu testin sualı:
    /// hovuz paylaşıldıqdan sonra tenant konteksti hələ də hər icarədə YENİDƏN qurulurmu?
    /// <para>
    /// Real Postgres tələb olunur (<c>KOMPASOS_TEST_PG_DSN</c>) — <c>set_config</c> /
    /// <c>current_setting</c> semantikası yalnız həqiqi runtime-da yoxlanıla bilər. DSN
    /// yoxdursa test erkən qayıdır (mövcud <see cref="RlsIntegrationTests"/> ilə eyni opt-in
    /// naxışı).
    /// </para>
    /// </summary>
    [Fact]
    public async Task OpenScopedAsync_paylasilan_hovuzda_HER_icarede_tenant_GUC_unu_yeniden_qurur()
    {
        var dsn = Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");
        if (string.IsNullOrWhiteSpace(dsn)) return;

        var config = new MutableConfig(dsn);
        await using var provider = new NpgsqlDataSourceProvider(config);
        var source = await provider.RequireAsync();

        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        // Hovuz ölçüsünü kiçik tutmaq üçün ARDICIL gedirik: məqsəd məhz EYNİ fiziki
        // bağlantının təkrar icarəyə verilməsini təmin etməkdir — GUC sızacaqsa, orada sızar.
        for (var i = 0; i < 8; i++)
        {
            var expected = i % 2 == 0 ? tenantA : tenantB;
            await using var session = await source.OpenScopedAsync(TenantScope.Create(expected));
            await using var cmd = new NpgsqlCommand(
                "SELECT current_setting('app.tenant_id', true), current_setting('app.is_master', true)",
                session.Connection);
            await using var r = await cmd.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync());

            Assert.Equal(expected.ToString(), r.GetString(0));
            Assert.Equal("false", r.GetString(1));
        }

        // Root scope AYRICA sentineldir: tenant_id boş, is_master true.
        await using (var rootSession = await source.OpenScopedAsync(TenantScope.Root))
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT current_setting('app.tenant_id', true), current_setting('app.is_master', true)",
                rootSession.Connection);
            await using var r = await cmd.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync());
            Assert.True(r.IsDBNull(0) || string.IsNullOrEmpty(r.GetString(0)));
            Assert.Equal("true", r.GetString(1));
        }
    }

    /// <summary>
    /// Yuxarıdakı test canlı Postgres tələb edir və CI-də çox vaxt ATLANIR — ona görə hovuzun
    /// paylaşılmasının tenant izolyasiyasını poza BİLMƏYƏCƏYİ struktur olaraq da sübut olunur.
    /// <para>
    /// İki şərt kifayətdir: (1) <see cref="TenantScopedNpgsqlSession"/>-də heç bir <c>static</c>
    /// və heç bir dəyişən sahə yoxdur — yəni bir bağlantının tenant konteksti başqasına
    /// keçirilə bilməz; (2) GUC quran <c>set_config</c> hər iki qolda ŞƏRTSİZ icra olunur —
    /// «bu bağlantıda artıq qurulub, keçək» kimi bir keş yolu yoxdur.
    /// </para>
    /// </summary>
    [Fact]
    public void Tenant_konteksti_heç_bir_yerdə_keşlənmir_deyə_hovuz_paylaşmaq_təhlükəsizdir()
    {
        var type = typeof(TenantScopedNpgsqlSession);

        // `const` (IsLiteral) KƏNARDA saxlanılır — o, sahə deyil, kompilyasiya-zamanı
        // sabitdir: dəyəri IL-ə birbaşa yazılır, run-time-da yaddaşda yeri yoxdur və
        // heç bir halda tenant konteksti DAŞIYA BİLMƏZ. Yoxlamanın əsl hədəfi paylaşılan
        // DƏYİŞKƏN vəziyyətdir; `static readonly` hələ də QADAĞANDIR, çünki dəyişkən
        // obyektə (siyahı, lüğət, bağlantı) istinad tuta bilər.
        //
        // Carve-out `SearchPathFragment` üçün əlavə olundu: sessiyanın `search_path`
        // SQL fraqmenti sabit mətndir və iki scope qolunda təkrarlanmasın deyə bir yerdə
        // saxlanılır (bax həmin sabitin şərhi — köhnə, sxemsiz DB trigger-ləri).
        var statics = type.GetFields(System.Reflection.BindingFlags.Static |
                                     System.Reflection.BindingFlags.Public |
                                     System.Reflection.BindingFlags.NonPublic)
                          .Where(f => !f.IsLiteral)
                          .ToList();
        Assert.True(statics.Count == 0,
            "TenantScopedNpgsqlSession-də sabit OLMAYAN static sahə var — paylaşılan hovuzda bu, " +
            "bir tenant-ın kontekstini digərinə sızdıra bilər: " +
            string.Join(", ", statics.Select(f => f.Name)));

        var mutable = type.GetFields(System.Reflection.BindingFlags.Instance |
                                     System.Reflection.BindingFlags.Public |
                                     System.Reflection.BindingFlags.NonPublic)
                          .Where(f => !f.IsInitOnly).ToList();
        Assert.True(mutable.Count == 0,
            "TenantScopedNpgsqlSession-də dəyişən sahə var: " + string.Join(", ", mutable.Select(f => f.Name)));

        var src = File.ReadAllText(Path.Combine(SourceRoot(),
            "KompasOS.Infrastructure", "Database", "TenantScopedNpgsqlSession.cs"));

        // Root və tenant qolları — hər ikisi FAKTİKİ SQL-də set_config göndərir (şərh sətirləri
        // deyil: axtarılan mətn icra olunan literal-ın özüdür, parametr adı ilə birlikdə).
        Assert.Equal(2, Regex.Matches(src, @"set_config\('app\.tenant_id', @tenantId, false\)").Count);
        Assert.Equal(2, Regex.Matches(src, @"set_config\('app\.is_master', '(true|false)', false\)").Count);

        // `is_local` HƏMİŞƏ false olmalıdır: `true` yalnız açıq tranzaksiya daxilində davam edir,
        // əks halda GUC növbəti sorğuda itir və RLS effektiv söndürülür (PENTEST FIX B-1).
        Assert.DoesNotContain("set_config('app.tenant_id', @tenantId, true)", src);
    }

    private static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "KompasOS.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src");
    }

    private sealed class MutableConfig : IConfigManager
    {
        private int _loadCount;

        public MutableConfig(string? dsn) => Dsn = dsn;

        public string? Dsn { get; set; }
        public Exception? ThrowOnLoad { get; set; }
        public int LoadCount => Volatile.Read(ref _loadCount);

        public bool Exists => true;
        public string ConfigFilePath => "(test)";

        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _loadCount);
            if (ThrowOnLoad is not null) throw ThrowOnLoad;
            return Task.FromResult<KompasConfig?>(new KompasConfig(
                PostgresDsn: Dsn,
                TenantSupabaseUrl: null,
                TenantSupabaseAnonKey: null,
                VendorSupabaseUrl: null,
                VendorSupabaseAnonKey: null,
                DeviceUuid: "test-device"));
        }
    }
}
