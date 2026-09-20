using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Isopoh.Cryptography.Argon2;
using Isopoh.Cryptography.SecureArray;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SPEC SEC-005 — PIN Argon2id + pepper. Parametrlər OWASP tövsiyəsinin altındadır çünki
/// PIN cəmi 4-8 rəqəmdir; brute-force müdafiəsi RATE-LIMIT (lockout) ilə birlikdə işləyir.
///
/// Format: <c>$argon2id$v=19$m=65536,t=3,p=1$<salt>$<hash></c> — Isopoh formatı.
/// Pepper hash-ə DAXİL EDİLMİR — hash-lənən mətn <c>pin + pepper</c>-dir.
/// </summary>
public sealed class Argon2PinHasher : IPinHasher
{
    private const int TimeCost = 3;
    private const int MemoryCost = 65536;
    private const int Parallelism = 1;

    private readonly IConfigManager _config;
    private readonly ILogger<Argon2PinHasher> _log;

    /// <summary>
    /// BUG FIX (auth #1): əvvəl <c>_pepper</c> və <c>_pepperPrevious</c> AYRI-AYRI sahələrə,
    /// volatile-siz yazılırdı. Thread B <c>_pepper is not null</c> yoxlamasını keçib dərhal
    /// Verify-ə düşə bilirdi — halbuki <c>_pepperPrevious</c> hələ yazılmamışdı. Nəticə: pepper
    /// rotasiyasından sonra KÖHNƏ pepper ilə hash-lənmiş DÜZGÜN PIN səhv sayılırdı (yalnız
    /// yarış anında — reproduce edilməsi çətin bug). İndi hər iki dəyər TƏK immutable
    /// snapshot-dır və yalnız <see cref="Volatile.Write"/>/<see cref="Volatile.Read"/> ilə
    /// ötürülür — ya tam görünür, ya heç görünmür; yarımçıq vəziyyət mümkün deyil.
    /// </summary>
    private sealed record PepperSet(string Current, string? Previous);

    private PepperSet? _peppers;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    /// <summary>
    /// Timing-oracle qorunması üçün stub hash. Sabit kimi yazılmır — runtime-da REAL
    /// <see cref="Argon2.Hash(string,int,int,int,Argon2Type)"/> ilə generasiya olunur ki,
    /// parse xətası ilə dərhal throw edib "hesab yoxdur" cavabını sürətləndirməsin
    /// (bax auth bug #6 — parol yolundakı eyni problem).
    /// </summary>
    private static readonly Lazy<string> DummyHash = new(
        () => Argon2.Hash("kompasos-pin-timing-stub-" + Guid.NewGuid().ToString("N"),
            timeCost: TimeCost, memoryCost: MemoryCost, parallelism: Parallelism,
            type: Argon2Type.HybridAddressing),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public Argon2PinHasher(IConfigManager config, ILogger<Argon2PinHasher> log)
    {
        _config = config;
        _log = log;
    }

    /// <summary>Pepper yüklənibmi? (diaqnostika/startup yoxlaması üçün).</summary>
    public bool IsLoaded => Volatile.Read(ref _peppers) is not null;

    /// <summary>
    /// Pepper preload açılışda BİR DƏFƏ çağırılmalıdır (App.OnStartup).
    ///
    /// BUG FIX (auth #1): əvvəl <c>EnsureLoaded()</c> lazy fallback kimi
    /// <c>_config.LoadAsync().GetAwaiter().GetResult()</c> + <c>_initGate.Wait()</c> edirdi —
    /// yəni sinxron <see cref="IPinHasher.Verify"/> içində sync-over-async blok. UI thread-dən
    /// çağırılanda bu, tam olaraq CLAUDE.md-də göstərilən Python-era freeze/deadlock bug
    /// sinfidir. İndi sinxron yükləmə YOXDUR: yüklənməyibsə aydın istisna atılır.
    /// </summary>
    public async Task PreloadAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _peppers) is not null) return;
        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _peppers) is not null) return;
            var cfg = await _config.LoadAsync(cancellationToken).ConfigureAwait(false);
            LoadFromConfig(cfg);
        }
        finally { _initGate.Release(); }
    }

    /// <summary>
    /// Pepper-i config-dən MƏCBURİ yenidən oxuyur — <see cref="PreloadAsync"/>-dan fərqli
    /// olaraq artıq yüklənmiş dəyəri ATLAMIR.
    ///
    /// <para>
    /// <b>NƏ SINMIŞDI — ilk hesab HEÇ VAXT login ola bilmirdi.</b> <c>PreloadAsync</c>
    /// idempotentdir: pepper bir dəfə keşlənəndən sonra proses ömrü boyu dəyişmir.
    /// Quraşdırma axını isə məhz config-i YENİDƏN YAZIR:
    /// </para>
    /// <list type="number">
    ///   <item>proqram açılır → hasher config-dəki pepper <c>P</c>-ni keşləyir;</item>
    ///   <item>operator Bərpa ekranından DSN tətbiq edir → <c>HashPepperFactory</c> yeni
    ///         pepper <c>P2</c> yaza bilər (config yox idi / oxunmadı);</item>
    ///   <item>sihirbaz CEO yaradır → hash <b>köhnə</b> <c>P</c> ilə hesablanır;</item>
    ///   <item>login pepper-i config-dən oxuyur (<c>P2</c>) → yoxlama SINIR.</item>
    /// </list>
    ///
    /// <para>
    /// Nəticə: hesab yaranır, parol düzgün yazılır, giriş isə <c>BAD_PASSWORD</c> verir və
    /// beş cəhddən sonra hesab kilidlənir. Səbəb heç yerdə görünmür — nə yaratma, nə login
    /// xəta atır; sadəcə iki müxtəlif sətir hash-lanır. Sihirbazı təkrar açmaq da kömək
    /// etmir, çünki o, «sistem artıq qurulub» deyib atlanır.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə ayrıca metod, niyə <c>PreloadAsync</c>-in özü məcburi edilmədi:</b> preload
    /// açılışda HƏR sorğu yolundan çağırıla bilir (bax <c>SupabaseFirstRunSetupStores</c>) —
    /// onu məcburi yükləməyə çevirsək, hər çağırış config faylını diskdən oxuyar və
    /// DPAPI deşifrəsini təkrarlayardı. Yenidən oxu YALNIZ config dəyişəndə lazımdır,
    /// o da tək bir yerdə baş verir (<c>OnboardingConfigService.ApplyAsync</c>).
    /// </para>
    /// </summary>
    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        await _initGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cfg = await _config.LoadAsync(cancellationToken).ConfigureAwait(false);
            LoadFromConfig(cfg);
        }
        finally { _initGate.Release(); }
    }

    private void LoadFromConfig(Core.Interfaces.KompasConfig? cfg)
    {
        var current = cfg?.HashPepper ?? string.Empty;
        var previous = cfg?.HashPepperPrevious;
        if (string.IsNullOrEmpty(current))
        {
            // 4-rəqəm PIN + salt yalnız 10⁴ kombinasiyadır — pepper olmadan offline
            // brute-force bir neçə saniyəyə çevrilir. Dev-də KOMPASOS_DEV_PEPPER_OK=1
            // env-i qoyulmalıdır ki, açıq seçim olsun; production-da boş pepper qəbul olunmur.
            var devBypass = Environment.GetEnvironmentVariable("KOMPASOS_DEV_PEPPER_OK");
            if (string.IsNullOrEmpty(devBypass))
            {
                _log.LogCritical("KOMPASOS_HASH_PEPPER boşdur — production-da qəbul edilmir (SEC-005).");
                throw new InvalidOperationException(
                    "PIN hash pepper təyin olunmayıb (SEC-005). Config-də HashPepper ver, ya da dev-də KOMPASOS_DEV_PEPPER_OK=1 env-i qoy.");
            }
            _log.LogWarning("KOMPASOS_DEV_PEPPER_OK aktivdir — pepper-siz zəif konfiqurasiya (yalnız dev).");
        }

        // Tək atomik publish — yarımçıq vəziyyət (current yazılıb, previous yox) mümkün deyil.
        Volatile.Write(ref _peppers, new PepperSet(current, previous));
    }

    private PepperSet RequireLoaded()
    {
        var p = Volatile.Read(ref _peppers);
        if (p is null)
        {
            // Sükutla sinxron bloklamaq YOX — səhv DI/startup sırası aydın xəta ilə görünsün.
            _log.LogCritical("PIN hasher pepper yüklənməyib — PreloadAsync açılışda çağırılmayıb (SEC-005).");
            throw new InvalidOperationException(
                "PIN hash pepper yüklənməyib. Açılışda Argon2PinHasher.PreloadAsync() çağırılmalıdır (SEC-005).");
        }
        return p;
    }

    public string Hash(string pin)
    {
        var p = RequireLoaded();
        return Argon2.Hash(pin + p.Current, timeCost: TimeCost, memoryCost: MemoryCost,
            parallelism: Parallelism, type: Argon2Type.HybridAddressing);
    }

    public bool Verify(string pin, string hash)
    {
        var p = RequireLoaded();

        // BUG FIX (auth #1, timing oracle): əvvəl kod belə idi —
        //   if (Argon2.Verify(cari)) return true;          // DÜZGÜN PIN → 1 hesablama (~150ms)
        //   if (prev != null && Argon2.Verify(köhnə)) ...   // SƏHV PIN  → 2 hesablama (~300ms)
        // Yəni cavab müddəti PIN-in düzgünlüyünü açıq şəkildə sızdırırdı. İndi previous
        // pepper konfiqurasiya olunubsa HƏR İKİ yolda EYNİ sayda Argon2 hesablanır
        // (short-circuit olmayan `|` operatoru qəsdən seçilib).
        //
        // SEC-005 MİQRASİYASI: `is null` — `IsNullOrEmpty` YOX. `""` «əvvəlki pepper boş idi»
        // deməkdir (pepper-siz dövrdə `--seed-root`/`--provision-tenant` ilə yazılmış PIN
        // hash-ları) və HƏQİQİ fallback tələb edir; `null` isə «əvvəlki pepper yoxdur».
        // Bax: HashPepperFactory.Decide.
        var okCurrent = SafeVerify(hash, pin + p.Current);
        if (p.Previous is null) return okCurrent;
        var okPrevious = SafeVerify(hash, pin + p.Previous);
        return okCurrent | okPrevious;
    }

    /// <summary>
    /// BUG FIX (auth #2): hesab tapılmadıqda use case Verify-i ÜMUMİYYƏTLƏ çağırmırdı (~1ms),
    /// mövcud hesabda isə çağırırdı (~150ms) — mövcud/olmayan hesab vaxta görə ayırd edilirdi
    /// (user enumeration). Bu metod real Verify ilə eyni sayda Argon2 hesablaması aparır,
    /// nəticəni atır.
    /// </summary>
    public void VerifyDummy(string pin)
    {
        var p = RequireLoaded();
        var stub = DummyHash.Value;
        var burn = SafeVerify(stub, pin + p.Current);
        // Şərt `Verify` ilə HƏRFƏN eyni olmalıdır (`is null`, `IsNullOrEmpty` yox) — əks halda
        // `Previous == ""` halında real yol 2, dummy yol 1 Argon2 hesablayır və hesabın
        // mövcudluğu yenidən vaxta görə sızır (auth bug #2-nin təkrarı).
        if (p.Previous is not null)
            burn |= SafeVerify(stub, pin + p.Previous);
        GC.KeepAlive(burn);
    }

    private int _argon2Invocations;

    /// <summary>
    /// Bu instansiyada aparılmış Argon2 hesablamalarının SAYI — timing-oracle invariantını
    /// yoxlamaq üçün.
    ///
    /// <para>
    /// <b>Niyə sayğac, divar saatı deyil:</b> invariant «düzgün və səhv PIN EYNİ SAYDA
    /// hesablama aparır»dır. Onu vaxt ölçməklə yoxlayan test CPU yükündən asılı olur və
    /// paralel test icrasında təsadüfi sınırdı — nəticədə «testlər qırmızıdır, deməli kod
    /// sınıb» siqnalı zəifləyirdi. Sayğac eyni invariantı ölçmədən, determinist yoxlayır.
    /// </para>
    ///
    /// <para>
    /// <c>internal</c>-dır və produksiya məntiqinə təsir etmir; artım <see cref="Interlocked"/>
    /// ilədir, çünki eyni hasher paralel sorğulardan çağırıla bilər.
    /// </para>
    /// </summary>
    internal int Argon2Invocations => Volatile.Read(ref _argon2Invocations);

    private bool SafeVerify(string hash, string candidate)
    {
        Interlocked.Increment(ref _argon2Invocations);
        try
        {
            return Argon2.Verify(hash, candidate);
        }
        catch (Exception ex)
        {
            // Zədələnmiş/format-xarici hash — false, amma log-a düşsün.
            _log.LogWarning(ex, "Argon2 PIN verify uğursuz — hash formatı problemi.");
            return false;
        }
    }

    [Obsolete("Senior review #25: bu metod həmişə true qaytarır və çağırılmır. Rehash qərarı " +
              "Verify chain-də çıxarılır (cari vs previous pepper) — bu metod semantik olaraq " +
              "ifadə edə bilmir. Silinməli və ya real impl əlavə olunmalı.")]
    public bool IsUsingCurrentPepper(string hash) => true;
}
