using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Isopoh.Cryptography.Argon2;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using OtpNet;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// AUTH/KRİPTO bug fix regresiya sipəri (2026-08-31 senior review).
/// Real DB tələb etmir.
///
/// #1 — Argon2PinHasher: pozulmuş double-checked locking, sync-over-async, timing oracle.
/// #4 — Argon2PasswordAuthenticator: TenantId yoxdursa cross-tenant login (fail-closed olmalıdır).
/// #5 — parol yolunda previous-pepper zənciri yox idi (rotasiya bütün login-ləri sındırırdı).
/// #6 — əl ilə yazılmış dummy hash parse olunmurdu → enumeration oracle.
/// #7 — TOTP replay: eyni kod 90 saniyəlik pəncərədə təkrar işlədilə bilirdi.
/// </summary>
public sealed class AuthCryptoRegressionTests
{
    // ── #1: pepper preload məcburidir — sinxron Verify heç vaxt bloklamır ─────

    [Fact]
    public void PinHasher_Verify_ThrowsWhenNotPreloaded_InsteadOfBlockingSynchronously()
    {
        // Fix-dən əvvəl bu çağırış `_config.LoadAsync().GetAwaiter().GetResult()` edirdi —
        // UI thread-də deadlock/freeze riski (Python-era bug sinfi). İndi aydın istisna.
        var hasher = new Argon2PinHasher(
            new NeverCompletingConfig(), NullLogger<Argon2PinHasher>.Instance);

        var sw = Stopwatch.StartNew();
        var ex = Assert.Throws<InvalidOperationException>(() => hasher.Verify("1234", "irrelevant"));
        sw.Stop();

        Assert.Contains("PreloadAsync", ex.Message, StringComparison.OrdinalIgnoreCase);
        // NeverCompletingConfig heç vaxt qayıtmır — köhnə kod burada ilişib qalardı.
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Verify bloklandı: {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void PinHasher_Hash_ThrowsWhenNotPreloaded()
    {
        var hasher = new Argon2PinHasher(
            new NeverCompletingConfig(), NullLogger<Argon2PinHasher>.Instance);
        Assert.Throws<InvalidOperationException>(() => hasher.Hash("1234"));
    }

    [Fact]
    public async Task PinHasher_AfterPreload_HashAndVerifyRoundTrip()
    {
        var hasher = await LoadedHasherAsync("pepper-CURRENT", null);
        var hash = hasher.Hash("1234");

        Assert.True(hasher.Verify("1234", hash));
        Assert.False(hasher.Verify("9999", hash));
    }

    [Fact]
    public async Task PinHasher_AcceptsHashMadeWithPreviousPepper()
    {
        // Rotasiya: köhnə pepper ilə yaradılmış hash cari pepper altında da qəbul olunmalıdır.
        var old = await LoadedHasherAsync("pepper-OLD", null);
        var oldHash = old.Hash("1234");

        var rotated = await LoadedHasherAsync("pepper-NEW", "pepper-OLD");
        Assert.True(rotated.Verify("1234", oldHash));
        Assert.False(rotated.Verify("4321", oldHash));
    }

    /// <summary>
    /// #1 timing oracle: previous pepper konfiqurasiya olunubsa DÜZGÜN və SƏHV PIN eyni sayda
    /// (2) Argon2 hesablaması aparmalıdır. Fix-dən əvvəl düzgün PIN short-circuit ilə 1 dəfə,
    /// səhv PIN 2 dəfə hesablayırdı → ~150ms vs ~300ms açıq oracle.
    /// </summary>
    [Fact]
    public async Task PinHasher_WithPreviousPepper_SpendsSameArgon2WorkForCorrectAndWrongPin()
    {
        var rotated = await LoadedHasherAsync("pepper-NEW", "pepper-OLD");
        var currentHash = rotated.Hash("1234"); // cari pepper ilə

        // ÖLÇMƏ DEYİL, SAYĞAC. Əvvəl bu test divar saatı ilə işləyirdi
        // (`correct >= single * 1.5`) və tam solution icrasında üç test layihəsi paralel
        // getdiyi üçün CPU yüklənir, ölçü şişir və test TƏSADÜFİ sınırdı. Belə test
        // «qırmızıdır, deməli kod sınıb» siqnalını zəiflədir — invariantın özü isə
        // vaxt DEYİL, hesablama SAYIdır: düzgün və səhv PIN eyni sayda Argon2 aparmalıdır.
        var before = rotated.Argon2Invocations;
        Assert.True(rotated.Verify("1234", currentHash));
        var correctCalls = rotated.Argon2Invocations - before;

        before = rotated.Argon2Invocations;
        Assert.False(rotated.Verify("9999", currentHash));
        var wrongCalls = rotated.Argon2Invocations - before;

        // Əsas assertion: DÜZGÜN PIN də iki hesablama aparır (short-circuit YOXDUR).
        Assert.Equal(2, correctCalls);
        Assert.Equal(2, wrongCalls);
    }

    /// <summary>
    /// #1 atomik publish: əvvəl `_pepper` və `_pepperPrevious` ayrı-ayrı yazılırdı, ona görə
    /// başqa thread `_pepper` təyin olunmuş, `_pepperPrevious` hələ null vəziyyəti görə bilirdi
    /// — və köhnə pepper ilə hash-lənmiş DÜZGÜN PIN səhv sayılırdı. İndi tək immutable snapshot
    /// Volatile.Write ilə publish olunur: müşahidəçi ya heç nə görür (istisna), ya HƏR İKİSİNİ.
    /// </summary>
    [Fact]
    public async Task PinHasher_ConcurrentPreload_NeverExposesHalfPublishedPepper()
    {
        var old = await LoadedHasherAsync("pepper-OLD", null);
        var oldHash = old.Hash("1234");

        var hasher = new Argon2PinHasher(
            new SlowConfig("pepper-NEW", "pepper-OLD", TimeSpan.FromMilliseconds(150)),
            NullLogger<Argon2PinHasher>.Instance);

        var results = new ConcurrentBag<bool>();
        var readers = new Task[3];
        for (var i = 0; i < readers.Length; i++)
        {
            readers[i] = Task.Run(() =>
            {
                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        // Yüklənibsə nəticə qeyd olunur; yüklənməyibsə istisna → yenidən cəhd.
                        results.Add(hasher.Verify("1234", oldHash));
                        return;
                    }
                    catch (InvalidOperationException)
                    {
                        Thread.Sleep(5);
                    }
                }

                // Son müddət bitəndə oxucu ƏVVƏL SÜKUTLA çıxırdı; testin yeganə əlaməti
                // «gözlənilən 3, alınan 2» olurdu və səbəb görünmürdü. İndi ucadan deyilir.
                throw new TimeoutException(
                    "Oxucu 30 saniyə ərzində preload-un bitdiyini görmədi — ya `PreloadAsync` ilişib, "
                    + "ya da maşın o qədər yüklüdür ki, nəticə etibarsızdır.");
            });
        }

        await hasher.PreloadAsync();
        await Task.WhenAll(readers);

        Assert.Equal(readers.Length, results.Count);
        Assert.All(results, ok => Assert.True(ok,
            "Yarımçıq publish görünüb: previous pepper hələ görünməmiş düzgün PIN rədd edildi."));
    }

    /// <summary>
    /// Preload idempotent və TƏKRAR CƏHD edilə biləndir: first-run sihirbazı config-i
    /// açılışdan SONRA yaradır — startup preload-u uğursuz olsa belə, config gələndə
    /// ikinci çağırış işləməlidir (əks halda sihirbaz PIN hash edə bilməzdi).
    /// </summary>
    [Fact]
    public async Task PinHasher_PreloadRetriesSuccessfully_AfterConfigAppears()
    {
        var cfg = new MutableConfig(null); // hələ config yoxdur
        var hasher = new Argon2PinHasher(cfg, NullLogger<Argon2PinHasher>.Instance);

        // Pepper-siz config production-da rədd olunur (SEC-005). Dev bypass env-i qoyulubsa
        // istisna atılmır — o halda yalnız "hələ yüklənməyib" iddiasını yoxlamırıq.
        var devBypass = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KOMPASOS_DEV_PEPPER_OK"));
        if (!devBypass)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => hasher.PreloadAsync());
            Assert.False(hasher.IsLoaded);
        }

        cfg.Current = new KompasConfig(null, null, null, null, null, "test-device", "pepper-LATE");
        await hasher.PreloadAsync();

        Assert.True(hasher.IsLoaded);
        Assert.True(hasher.Verify("1234", hasher.Hash("1234")));
    }

    [Fact]
    public async Task PinHasher_VerifyDummy_DoesRealArgon2Work()
    {
        // DİVAR SAATI YOX, SAYĞAC. Əvvəl bu test `dummy >= real * 0.5` yoxlayırdı və iki
        // qüsuru var idi:
        //   1) `real` ölçüsünün İÇİNDƏ `hasher.Hash(...)` da çağırılırdı — yəni 2 Argon2
        //      hesablaması 1 Argon2 ilə müqayisə olunurdu; nisbət onsuz da ~0.49 çıxırdı,
        //      yəni hədd ilə yan-yana. Test "keçirdi" çünki maşın boş idi, invariantı
        //      düzgün ifadə etdiyi üçün yox.
        //   2) Paralel test icrasında CPU yükü artanda nisbət aşağı düşüb testi təsadüfən
        //      sındırırdı (Argon2-ağır yeni test sinfi əlavə olunanda məhz bu baş verdi).
        // Həqiqi invariant: dummy yol real yol qədər Argon2 hesablaması aparır. Sayğac bunu
        // ölçmədən, determinist yoxlayır — bax `Argon2PinHasher.Argon2Invocations` şərhi.
        var hasher = await LoadedHasherAsync("pepper-CURRENT", null);
        var hash = hasher.Hash("1234");

        var beforeReal = hasher.Argon2Invocations;
        hasher.Verify("1234", hash);
        var realCost = hasher.Argon2Invocations - beforeReal;

        var beforeDummy = hasher.Argon2Invocations;
        hasher.VerifyDummy("1234");
        var dummyCost = hasher.Argon2Invocations - beforeDummy;

        Assert.True(realCost > 0, "Verify heç bir Argon2 hesablaması aparmadı.");
        Assert.Equal(realCost, dummyCost);
    }

    // ── #6: dummy hash REAL Argon2 hash-dır (parse olunur, throw etmir) ──────

    [Fact]
    public void PasswordAuthenticator_TimingStubHash_IsRealParseableArgon2Hash()
    {
        var stub = Argon2PasswordAuthenticator.TimingStubHash;

        Assert.StartsWith("$argon2id$", stub, StringComparison.Ordinal);
        // Fix-dən əvvəl əl ilə yazılmış sabit burada ATIRDI → catch → ~1ms cavab → enumeration.
        var ok = Argon2.Verify(stub, "hansısa-parol");
        Assert.False(ok);
    }

    [Fact]
    public void PasswordAuthenticator_TimingStubHash_CostsRealWork()
    {
        var stub = Argon2PasswordAuthenticator.TimingStubHash;
        _ = Argon2.Verify(stub, "warmup");
        var elapsed = Measure(() => Argon2.Verify(stub, "yanlış-parol"));

        // Parse olunmayan sabit ~0ms-də throw edirdi; real hash onlarla ms sürür.
        Assert.True(elapsed >= 10, $"Stub verify həddən ucuzdur ({elapsed}ms) — parse olunmur?");
    }

    // ── #4: TenantId yoxdursa login FAIL-CLOSED ─────────────────────────────

    [Fact]
    public async Task PasswordAuthenticator_FailsClosed_WhenTenantIdMissing()
    {
        var throttle = new CountingThrottle();
        var auth = new Argon2PasswordAuthenticator(
            new FakeConfig(Dsn, tenantId: null),
            throttle,
            NullLogger<Argon2PasswordAuthenticator>.Instance);

        var r = await auth.LoginAsync("root", "hansısa-parol");

        // Fix-dən əvvəl SQL filtri sönür və B tenant-ın admini A terminalından girə bilirdi.
        Assert.Equal(PasswordLoginOutcome.Error, r.Outcome);
        Assert.Contains("təşkilat", r.DiagnosticMessage ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Null(r.EmployeeId);
        // DB-yə və throttle-a heç vaxt çatmır — erkən, şərtsiz rədd.
        Assert.Equal(0, throttle.Checks);
    }

    [Fact]
    public async Task PasswordAuthenticator_WithTenantId_GetsPastTheTenantGate()
    {
        // Müsbət kontrol: tenant varsa axın davam edir (DB əlçatmaz olduğu üçün Error qayıdır,
        // amma tenant qapısı ilə əlaqəsi yoxdur — throttle çağırılıb).
        var throttle = new CountingThrottle();
        var auth = new Argon2PasswordAuthenticator(
            new FakeConfig(Dsn, tenantId: Guid.NewGuid()),
            throttle,
            NullLogger<Argon2PasswordAuthenticator>.Instance);

        var r = await auth.LoginAsync("root", "hansısa-parol");

        Assert.Equal(1, throttle.Checks);
        Assert.DoesNotContain("təşkilat", r.DiagnosticMessage ?? "", StringComparison.OrdinalIgnoreCase);
    }

    // ── #7: TOTP replay ──────────────────────────────────────────────────────

    [Fact]
    public void Totp_SameCodeCannotBeUsedTwiceForSameEmployee()
    {
        var secret = NewSecret(out var bytes);
        var code = new Totp(bytes, step: 30, mode: OtpHashMode.Sha1, totpSize: 6).ComputeTotp();
        var verifier = new TotpVerifier();
        var emp = Guid.NewGuid();

        Assert.True(verifier.Verify(emp, secret, code));
        // Fix-dən əvvəl bu da true idi — kod 90 saniyəlik pəncərədə təkrar işləyirdi.
        Assert.False(verifier.Verify(emp, secret, code));
        Assert.False(verifier.Verify(emp, secret, code));
    }

    [Fact]
    public void Totp_ReplayCacheIsPerEmployee_NotGlobal()
    {
        var secret = NewSecret(out var bytes);
        var code = new Totp(bytes, step: 30, mode: OtpHashMode.Sha1, totpSize: 6).ComputeTotp();
        var verifier = new TotpVerifier();

        Assert.True(verifier.Verify(Guid.NewGuid(), secret, code));
        Assert.True(verifier.Verify(Guid.NewGuid(), secret, code));
    }

    [Fact]
    public void Totp_ConcurrentUseOfSameCode_OnlyOneWins()
    {
        var secret = NewSecret(out var bytes);
        var code = new Totp(bytes, step: 30, mode: OtpHashMode.Sha1, totpSize: 6).ComputeTotp();
        var verifier = new TotpVerifier();
        var emp = Guid.NewGuid();

        var wins = 0;
        Parallel.For(0, 16, _ =>
        {
            if (verifier.Verify(emp, secret, code)) Interlocked.Increment(ref wins);
        });

        Assert.Equal(1, wins);
    }

    [Fact]
    public void Totp_WrongCodeIsRejected_AndDoesNotPoisonCache()
    {
        var secret = NewSecret(out var bytes);
        var verifier = new TotpVerifier();
        var emp = Guid.NewGuid();

        Assert.False(verifier.Verify(emp, secret, "000000"));
        var code = new Totp(bytes, step: 30, mode: OtpHashMode.Sha1, totpSize: 6).ComputeTotp();
        Assert.True(verifier.Verify(emp, secret, code));
    }

    // ── köməkçilər ───────────────────────────────────────────────────────────

    private const string Dsn = "Host=127.0.0.1;Port=1;Username=u;Password=p;Database=d";

    private static string NewSecret(out byte[] bytes)
    {
        bytes = KeyGeneration.GenerateRandomKey(20);
        return Base32Encoding.ToString(bytes);
    }

    private static async Task<Argon2PinHasher> LoadedHasherAsync(string pepper, string? previous)
    {
        var h = new Argon2PinHasher(
            new FakeConfig(null, null, pepper, previous), NullLogger<Argon2PinHasher>.Instance);
        await h.PreloadAsync();
        return h;
    }

    private static double Measure(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private sealed class FakeConfig : IConfigManager
    {
        private readonly KompasConfig _cfg;
        public FakeConfig(string? dsn, Guid? tenantId, string? pepper = "test-pepper", string? pepperPrev = null)
            => _cfg = new KompasConfig(dsn, null, null, null, null, "test-device", pepper, pepperPrev, tenantId);
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<KompasConfig?>(_cfg);
        public bool Exists => true;
        public string ConfigFilePath => "(test)";
    }

    private sealed class MutableConfig : IConfigManager
    {
        public KompasConfig? Current;
        public MutableConfig(KompasConfig? initial) => Current = initial;
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Current);
        public bool Exists => Current is not null;
        public string ConfigFilePath => "(test)";
    }

    /// <summary>Heç vaxt tamamlanmayan LoadAsync — sync-over-async fallback qayıtsaydı test ilişərdi.</summary>
    private sealed class NeverCompletingConfig : IConfigManager
    {
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
            => new TaskCompletionSource<KompasConfig?>().Task;
        public bool Exists => true;
        public string ConfigFilePath => "(test)";
    }

    private sealed class SlowConfig : IConfigManager
    {
        private readonly KompasConfig _cfg;
        private readonly TimeSpan _delay;
        public SlowConfig(string pepper, string? prev, TimeSpan delay)
        {
            _cfg = new KompasConfig(null, null, null, null, null, "test-device", pepper, prev, null);
            _delay = delay;
        }
        public async Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(_delay, cancellationToken).ConfigureAwait(false);
            return _cfg;
        }
        public bool Exists => true;
        public string ConfigFilePath => "(test)";
    }

    private sealed class CountingThrottle : IPinThrottle
    {
        public int Checks;
        public Task<PinThrottleState> CheckAsync(Guid tenantId, string machineHash, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Checks);
            return Task.FromResult(new PinThrottleState(false, 0, null));
        }
        public Task RegisterAttemptAsync(Guid tenantId, string machineHash, bool success, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
