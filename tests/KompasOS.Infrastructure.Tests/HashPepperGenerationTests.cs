using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Isopoh.Cryptography.Argon2;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SEC-005 — pepper generasiyası və pepper-siz → peppered keçidin regresiya sipəri.
///
/// TAPILAN QÜSUR (2026-09-05): `HashPepper` sahəsini OXUYAN kod var idi, YARADAN yox idi.
/// Təmiz maşında sahə həmişə boş qalırdı → `Argon2PinHasher.PreloadAsync` açılışda fail
/// edirdi → PIN girişi və Kiosk rejimi tamamilə işləmirdi.
///
/// KEÇİDİN TƏHLÜKƏSİ: mövcud quraşdırmada hash-lar `parol + ""` şəklindədir. Pepper təyin
/// edib geriyə uyğunluq saxlanmasaydı, ROOT/CEO daxil BÜTÜN hesablar bir anda kilidlənərdi.
/// Aşağıdakı testlər məhz bunun qarşısını alır.
/// </summary>
public sealed class HashPepperGenerationTests
{
    // ── Generate() ───────────────────────────────────────────────────────────

    [Fact]
    public void Generate_ProducesRequestedEntropy()
    {
        var pepper = HashPepperFactory.Generate();
        var raw = Convert.FromBase64String(pepper);
        Assert.Equal(HashPepperFactory.PepperByteLength, raw.Length);
    }

    [Fact]
    public void Generate_IsUniquePerCall()
    {
        // Sabit/proqnozlaşdırıla bilən pepper pepper olmaqdan çıxır. 200 çağırışda
        // təkrar olarsa CSPRNG əvəzinə determinist mənbə işlədilib deməkdir.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 200; i++)
            Assert.True(seen.Add(HashPepperFactory.Generate()), "Generate() təkrarlanan dəyər qaytardı.");
    }

    // ── Decide(): mövcud pepper toxunulmazdır ────────────────────────────────

    [Fact]
    public void Decide_ExistingPepper_IsNeverRotatedSilently()
    {
        // Sükutlu rotasiya mövcud bütün hash-ları etibarsız edərdi — onboarding-in
        // yan təsiri kimi baş verməsi qadağandır.
        var d = HashPepperFactory.Decide("mövcud-pepper", "köhnə-pepper", configAlreadyExisted: true);

        Assert.False(d.Generated);
        Assert.Equal("mövcud-pepper", d.Pepper);
        Assert.Equal("köhnə-pepper", d.Previous);
    }

    // ── Decide(): təmiz quraşdırma ───────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Decide_FreshInstall_GeneratesPepperWithoutBackwardCompatibility(string? current)
    {
        // Config ilk dəfə yazılır → hələ heç bir hesab yoxdur → geriyə yol lazım deyil.
        // `Previous` null qalmalıdır ki, hər verify-də lazımsız ikinci Argon2 aparılmasın.
        var d = HashPepperFactory.Decide(current, null, configAlreadyExisted: false);

        Assert.True(d.Generated);
        Assert.False(string.IsNullOrWhiteSpace(d.Pepper));
        Assert.Null(d.Previous);
    }

    // ── Decide(): mövcud quraşdırmanın miqrasiyası ───────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Decide_ExistingInstall_SetsEmptyPreviousSoOldHashesStillVerify(string? current)
    {
        // KRİTİK: `Previous` MÜTLƏQ "" olmalıdır, `null` YOX. Bu iki dəyər verifikatorlarda
        // fərqli mənalıdır və `null` seçilsəydi pepper-siz dövrün hash-ları rədd edilərdi.
        var d = HashPepperFactory.Decide(current, null, configAlreadyExisted: true);

        Assert.True(d.Generated);
        Assert.False(string.IsNullOrWhiteSpace(d.Pepper));
        Assert.NotNull(d.Previous);
        Assert.Equal(string.Empty, d.Previous);
    }

    // ── Lockout sipəri: PIN yolu ─────────────────────────────────────────────

    [Fact]
    public async Task PinHashedWithoutPepper_StillVerifies_AfterPepperIsGenerated()
    {
        // 1) Pepper-siz dövr: `--seed-root` PIN-i `pin + ""` kimi hash-layırdı.
        var legacyHash = Argon2.Hash("1234", timeCost: 3, memoryCost: 65536, parallelism: 1,
            type: Argon2Type.HybridAddressing);

        // 2) Onboarding pepper təyin edir (config artıq var idi).
        var d = HashPepperFactory.Decide(null, null, configAlreadyExisted: true);

        // 3) Root köhnə PIN-i ilə HƏLƏ DƏ girə bilməlidir.
        var hasher = await LoadedHasherAsync(d.Pepper, d.Previous);
        Assert.True(hasher.Verify("1234", legacyHash), "Pepper-siz dövrün PIN-i miqrasiyadan sonra rədd edildi — Root kilidləndi.");
        Assert.False(hasher.Verify("9999", legacyHash));
    }

    [Fact]
    public async Task FreshInstall_DoesNotAcceptUnpepperedPin()
    {
        // Əks tərəf: təmiz quraşdırmada (`Previous == null`) peppersiz hash QƏBUL OLUNMAMALIDIR —
        // əks halda "" fallback-i hər quraşdırmada həmişəlik açıq qalardı.
        var legacyHash = Argon2.Hash("1234", timeCost: 3, memoryCost: 65536, parallelism: 1,
            type: Argon2Type.HybridAddressing);

        var d = HashPepperFactory.Decide(null, null, configAlreadyExisted: false);
        var hasher = await LoadedHasherAsync(d.Pepper, d.Previous);

        Assert.False(hasher.Verify("1234", legacyHash));
    }

    // ── Timing invariantı `Previous == ""` halında da qorunur ────────────────

    [Fact]
    public async Task EmptyPreviousPepper_KeepsVerifyAndVerifyDummyArgon2CountEqual()
    {
        // `VerifyDummy` `Verify` ilə EYNİ sayda Argon2 aparmalıdır, əks halda hesabın
        // mövcudluğu cavab müddətindən oxunur (auth bug #2). `IsNullOrEmpty` işlədilsəydi
        // `Previous == ""` halında real yol 2, dummy yol 1 hesablama edərdi.
        var verifyHasher = await LoadedHasherAsync("yeni-pepper", string.Empty);
        var dummyHasher = await LoadedHasherAsync("yeni-pepper", string.Empty);

        var hash = verifyHasher.Hash("1234");
        var beforeVerify = verifyHasher.Argon2Invocations;
        verifyHasher.Verify("9999", hash);
        var verifyCost = verifyHasher.Argon2Invocations - beforeVerify;

        var beforeDummy = dummyHasher.Argon2Invocations;
        dummyHasher.VerifyDummy("9999");
        var dummyCost = dummyHasher.Argon2Invocations - beforeDummy;

        Assert.Equal(2, verifyCost);
        Assert.Equal(verifyCost, dummyCost);
    }

    [Fact]
    public async Task NullPreviousPepper_CostsOnlyOneArgon2()
    {
        // Təmiz quraşdırmada əlavə hesablama olmamalıdır — `null` həqiqətən "yoxdur" deməkdir.
        var hasher = await LoadedHasherAsync("yeni-pepper", null);
        var hash = hasher.Hash("1234");

        var before = hasher.Argon2Invocations;
        hasher.Verify("9999", hash);
        Assert.Equal(1, hasher.Argon2Invocations - before);
    }

    // ── Köməkçilər ───────────────────────────────────────────────────────────

    private static async Task<Argon2PinHasher> LoadedHasherAsync(string pepper, string? previous)
    {
        var hasher = new Argon2PinHasher(
            new PepperConfig(pepper, previous), NullLogger<Argon2PinHasher>.Instance);
        await hasher.PreloadAsync();
        return hasher;
    }

    private sealed class PepperConfig : IConfigManager
    {
        private readonly KompasConfig _cfg;
        public PepperConfig(string? pepper, string? previous)
            => _cfg = new KompasConfig(null, null, null, null, null, "test-device", pepper, previous, null);
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<KompasConfig?>(_cfg);
        public bool Exists => true;
        public string ConfigFilePath => "(test)";
    }
}
