namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC SEC-005 — PIN Argon2id hash-i pepper ilə. Hər sətir öz <c>pepper_version</c>-i saxlayır;
/// lazy migration: köhnə hash uğurlu doğrulamadan sonra yeni pepper-lə re-hash olunur.
/// </summary>
public interface IPinHasher
{
    /// <summary>PIN + cari pepper ilə Argon2id hash yaradır.</summary>
    string Hash(string pin);

    /// <summary>Verilmiş hash-i PIN + hər hansı bir pepper (cari və ya köhnə) ilə yoxlayır.</summary>
    bool Verify(string pin, string hash);

    /// <summary>Hash cari pepper-lə yaradılıb? False qayıdırsa re-hash lazımdır.</summary>
    bool IsUsingCurrentPepper(string hash);

    /// <summary>
    /// Timing-oracle qorunması: hesab tapılmadıqda (və ya PIN hash-i yoxdursa) çağırılır və
    /// <see cref="Verify"/> ilə EYNİ CPU işini görür. Nəticə atılır — məqsəd yalnız cavab
    /// müddətinin bərabərləşdirilməsidir ki, "belə istifadəçi yoxdur" halı vaxta görə
    /// "PIN səhvdir" halından ayırd edilə bilməsin (user enumeration).
    /// <para>
    /// Default impl heç nə etmir — test/in-memory hasher-lər override etməyə məcbur deyil;
    /// real <c>Argon2PinHasher</c> override edir.
    /// </para>
    /// </summary>
    void VerifyDummy(string pin) { }

    /// <summary>
    /// Pepper-i (varsa) ASYNC yükləyir. <see cref="Hash"/>/<see cref="Verify"/> sinxron
    /// olduğuna görə pepper onlardan ƏVVƏL bir dəfə yüklənməlidir — əks halda sinxron metod
    /// içində sync-over-async blok yaranır və UI thread donur (auth bug #1, Python-era freeze
    /// sinfi). Açılışda, həmçinin config yenicə yaradılan axınlarda (first-run sihirbazı)
    /// çağırılır; idempotentdir.
    /// <para>Default impl no-op — test/in-memory hasher-lər override etməyə məcbur deyil.</para>
    /// </summary>
    System.Threading.Tasks.Task PreloadAsync(System.Threading.CancellationToken cancellationToken = default)
        => System.Threading.Tasks.Task.CompletedTask;

    /// <summary>
    /// Pepper-i config-dən MƏCBURİ yenidən oxuyur — <see cref="PreloadAsync"/>-dan fərqli
    /// olaraq artıq yüklənmiş dəyəri ATLAMIR. Config YENİDƏN YAZILDIQDAN sonra çağırılır.
    ///
    /// <para>
    /// <b>Niyə lazımdır:</b> pepper proses ömrü boyu keşlənir. Quraşdırma axını config-i
    /// yenidən yazır və yeni pepper təyin edə bilər; keş yenilənməsə, o andan SONRA
    /// yaradılan hər hesab KÖHNƏ pepper ilə hash-lanır, login isə YENİSİ ilə yoxlayır —
    /// hesab yaranır, parol düzgün olur, giriş isə həmişə rədd edilir.
    /// </para>
    /// <para>Default impl no-op — test/in-memory hasher-lər override etməyə məcbur deyil.</para>
    /// </summary>
    System.Threading.Tasks.Task ReloadAsync(System.Threading.CancellationToken cancellationToken = default)
        => System.Threading.Tasks.Task.CompletedTask;
}
