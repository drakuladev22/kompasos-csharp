using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// PEPPER KEŞİ — config yenidən yazılandan sonra YENİLƏNİR.
///
/// <para>
/// <b>Nə sınmışdı — ilk quraşdırmanın TAM blokeri.</b> Pepper proses ömrü boyu keşlənir
/// (<c>PreloadAsync</c> idempotentdir). Quraşdırma axını isə config-i məhz yenidən yazır:
/// </para>
/// <list type="number">
///   <item>proqram açılır → hasher pepper <c>P</c>-ni keşləyir;</item>
///   <item>operator DSN tətbiq edir → config yenidən yazılır, pepper <c>P2</c> olur;</item>
///   <item>sihirbaz CEO yaradır → hash <b>köhnə</b> <c>P</c> ilə hesablanır;</item>
///   <item>login pepper-i config-dən oxuyur (<c>P2</c>) → <c>BAD_PASSWORD</c>.</item>
/// </list>
///
/// <para>
/// Nəticə: hesab yaranır, parol düzgün yazılır, giriş isə həmişə rədd edilir və beş
/// cəhddən sonra hesab kilidlənir. Nə yaratma, nə login xəta atır — sadəcə İKİ MÜXTƏLİF
/// sətir hash-lanır. Sihirbazı təkrar açmaq da kömək etmir («sistem artıq qurulub»).
/// Canlı jurnalda məhz belə göründü: <c>LOGIN_FAILED reason=BAD_PASSWORD</c> ×5 →
/// <c>PIN_TERMINAL_LOCKED</c>.
/// </para>
/// </summary>
public sealed class PepperReloadAfterOnboardingTests : IDisposable
{
    private readonly string _dir;
    private readonly string _configPath;
    private readonly string _keyPath;

    public PepperReloadAfterOnboardingTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "kompasos-pepper-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _configPath = Path.Combine(_dir, "kompasos.config");
        _keyPath = Path.Combine(_dir, "kompasos.key");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Pepper_deyisdikden_sonra_YENIDEN_oxunur()
    {
        var cfg = new MutablePepperConfig("PEPPER-BIR");
        var hasher = new Argon2PinHasher(cfg, NullLogger<Argon2PinHasher>.Instance);
        await hasher.PreloadAsync();

        // Config dəyişir — quraşdırma axınının etdiyi şey.
        cfg.Pepper = "PEPPER-IKI";

        // Preload İDEMPOTENTDİR: təkrar çağırış köhnə dəyəri saxlayır (bu, QƏSDƏNDİR).
        await hasher.PreloadAsync();
        var hashWithStale = hasher.Hash("Parol123!");

        // Reload MƏCBURİDİR.
        await hasher.ReloadAsync();
        var hashWithFresh = hasher.Hash("Parol123!");

        // Köhnə pepper ilə qurulmuş hash yeni pepper-lə AÇILMIR — sınığın mahiyyəti budur.
        Assert.False(hasher.Verify("Parol123!", hashWithStale),
            "Köhnə pepper ilə hash-lanmış parol yeni pepper altında keçməməlidir — "
            + "test qoşqusu sınığı təkrar istehsal etmir.");

        // Yeni pepper ilə qurulmuş hash isə açılır.
        Assert.True(hasher.Verify("Parol123!", hashWithFresh));
    }

    [Fact]
    public async Task Reload_preloaddan_FERQLI_olaraq_kesi_atlamir()
    {
        // Struktur zəmanət: `PreloadAsync` ucuz olmalıdır (hər sorğu yolundan çağırılır),
        // `ReloadAsync` isə həmişə oxumalıdır. İkisi eyni davransaydı, ya performans
        // itərdi, ya da qüsur geri qayıdardı.
        var cfg = new MutablePepperConfig("A");
        var hasher = new Argon2PinHasher(cfg, NullLogger<Argon2PinHasher>.Instance);

        await hasher.PreloadAsync();
        var readsAfterPreload = cfg.LoadCount;

        await hasher.PreloadAsync();
        Assert.Equal(readsAfterPreload, cfg.LoadCount);   // atladı

        await hasher.ReloadAsync();
        Assert.Equal(readsAfterPreload + 1, cfg.LoadCount); // atlamadı
    }

    [Fact]
    public async Task Onboarding_pepperi_YENILEYIR()
    {
        // Uçdan-uca: `ApplyAsync` config yazandan sonra hasher-i yeniləməlidir.
        // Bu qoşqu olmasa, düzəliş kodda qalar, çağıran isə onu heç vaxt işlətməzdi.
        var mgr = new ConfigManager(_configPath, "test-legacy", _keyPath);
        var hasher = new CountingHasher();

        var svc = new OnboardingConfigService(mgr, null, null, null, null, hasher);
        await svc.ApplyAsync(new OnboardingRequest(
            PostgresDsn: "postgresql://u:p@127.0.0.1:1/postgres", TenantId: Guid.NewGuid()));

        Assert.True(hasher.ReloadCalls > 0,
            "OnboardingConfigService config yazdıqdan sonra pepper keşini YENİLƏMİR — "
            + "bu andan sonra yaradılan hesablar login ola bilməyəcək.");
    }

    // ─────────────────────────── qoşqu ───────────────────────────

    private sealed class MutablePepperConfig : IConfigManager
    {
        public string Pepper { get; set; }
        public int LoadCount { get; private set; }

        public MutablePepperConfig(string pepper) => Pepper = pepper;

        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default)
        {
            LoadCount++;
            return Task.FromResult<KompasConfig?>(
                new KompasConfig("postgresql://u:p@h:5432/db", null, null, null, null, "dev",
                    HashPepper: Pepper));
        }

        public bool Exists => true;
        public string ConfigFilePath => "(test)";
    }

    private sealed class CountingHasher : IPinHasher
    {
        public int ReloadCalls { get; private set; }

        public string Hash(string pin) => "h:" + pin;
        public bool Verify(string pin, string hash) => hash == "h:" + pin;
        public bool IsUsingCurrentPepper(string hash) => true;

        public Task ReloadAsync(CancellationToken ct = default)
        {
            ReloadCalls++;
            return Task.CompletedTask;
        }
    }
}
