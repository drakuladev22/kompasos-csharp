using System;
using System.Security.Cryptography;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SEC-005 — Argon2id pepper-inin TÖRƏDİLMƏSİ və pepper-siz quraşdırmadan peppered
/// quraşdırmaya təhlükəsiz keçid qərarı.
/// </summary>
/// <remarks>
/// <para>
/// <b>Niyə ayrıca sinif:</b> pepper-in nə vaxt yaradılacağı təhlükəsizlik qərarıdır, config
/// faylının yazılma texnikası deyil. Onboarding kodunun içində inline yazılsaydı, qərar
/// yalnız həmin CLI rejimi ilə birlikdə sınana bilərdi — halbuki səhv qərarın qiyməti
/// BÜTÜN hesabların kilidlənməsidir. Burada saf funksiya kimi durur və birbaşa test olunur.
/// </para>
/// <para>
/// <b>Niyə <see cref="ConfigManager"/>-in <c>SaveAsync</c>-ində deyil:</b> <c>SaveAsync</c>
/// v1→v2 format miqrasiyasında da çağırılır (<c>ConfigManager.LoadAsync</c> içindən). Orada
/// pepper törətmək o deməkdir ki, sadəcə config-i OXUMAQ təhlükəsizlik vəziyyətini sükutla
/// dəyişir — yəni yan təsir gözlənilməz yerdə baş verir. Qərar açıq çağırış yeri tələb edir.
/// </para>
/// </remarks>
public static class HashPepperFactory
{
    /// <summary>
    /// Pepper entropiyası. 32 bayt seçilib çünki pepper Argon2-yə DAXİL EDİLƏN sətrin
    /// bir hissəsidir (<c>pin + pepper</c>) — açar deyil, ona görə uzunluq açar ölçüsünə
    /// bağlı deyil; 256 bit hər halda brute-force hüdudundan kənardır.
    /// </summary>
    public const int PepperByteLength = 32;

    /// <summary>
    /// Yeni təsadüfi pepper (Base64). <see cref="RandomNumberGenerator"/> istifadə olunur,
    /// <c>Random</c> YOX — <c>Random</c> proqnozlaşdırıla bilən toxumdan işləyir və pepper
    /// proqnozlaşdırılırsa o, pepper olmaqdan çıxır.
    /// </summary>
    public static string Generate() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(PepperByteLength));

    /// <summary>
    /// Config yazılmazdan ƏVVƏL pepper cütünü müəyyən edir.
    /// </summary>
    /// <param name="currentPepper">Mövcud config-dəki <c>HashPepper</c> (yoxdursa null/boş).</param>
    /// <param name="previousPepper">Mövcud config-dəki <c>HashPepperPrevious</c>.</param>
    /// <param name="configAlreadyExisted">
    /// Bu yazıdan ƏVVƏL disk üzərində oxuna bilən config var idimi. Bu bayraq həlledicidir:
    /// config var idisə, DB-də ARTIQ hash-lanmış hesablar ola bilər.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>Qayda 1 — mövcud pepper HEÇ VAXT sükutla dəyişdirilmir.</b> Rotasiya ayrıca,
    /// qəsdən edilən əməliyyatdır; onboarding-in yan təsiri kimi baş verməsi bütün mövcud
    /// hash-ları bir anda etibarsız edərdi.
    /// </para>
    /// <para>
    /// <b>Qayda 2 — pepper-siz dövrün hash-ları qorunur.</b> Config artıq var idisə, mövcud
    /// <c>password_hash</c>/<c>pin_hash</c> dəyərləri <c>parol + ""</c> şəklində hesablanıb.
    /// Yeni pepper təyin edib <c>Previous</c>-u <c>null</c> qoysaydıq, həmin hesabların
    /// HAMISI (ROOT/CEO daxil) növbəti girişdə rədd edilərdi. Ona görə <c>Previous</c>
    /// AÇIQ ŞƏKİLDƏ boş sətirdir: verifikatorlar üçün bu «əvvəlki pepper boş idi» deməkdir,
    /// «əvvəlki pepper yoxdur» deyil — bu iki halın fərqi
    /// <see cref="Argon2PinHasher"/> və <see cref="Argon2PasswordAuthenticator"/>-da
    /// <c>is null</c> yoxlaması ilə saxlanılır (<c>IsNullOrEmpty</c> onları qarışdırırdı).
    /// </para>
    /// <para>
    /// <b>Qayda 3 — təmiz quraşdırmada geriyə yol lazım deyil.</b> Config ilk dəfə yazılırsa
    /// hələ heç bir hesab yoxdur, deməli <c>Previous</c> <c>null</c> qalır və heç bir
    /// əlavə Argon2 hesablaması aparılmır.
    /// </para>
    /// </remarks>
    public static PepperDecision Decide(string? currentPepper, string? previousPepper, bool configAlreadyExisted)
    {
        if (!string.IsNullOrWhiteSpace(currentPepper))
            return new PepperDecision(currentPepper, previousPepper, Generated: false);

        // Pepper-siz dövrün hash-ları üçün geriyə uyğunluq YALNIZ config artıq var idisə
        // lazımdır. Qeyd: `currentPepper` boş ikən `previousPepper`-in dolu olması yarımçıq
        // rotasiya deməkdir və praktikada mümkün deyil (config-i yazan yeganə yol bu
        // metoddan keçir); belə halda da düzgün cavab "" -dir, çünki mövcud hash-lar
        // BOŞ pepper ilə yoxlanan sonuncu vəziyyətdən qalıb.
        return new PepperDecision(
            Generate(),
            configAlreadyExisted ? string.Empty : null,
            Generated: true);
    }
}

/// <summary>
/// <see cref="HashPepperFactory.Decide"/> nəticəsi.
/// </summary>
/// <param name="Pepper">Config-ə yazılacaq <c>HashPepper</c>.</param>
/// <param name="Previous">Config-ə yazılacaq <c>HashPepperPrevious</c>.</param>
/// <param name="Generated">
/// Yeni pepper törədildimi. Çağıran bunu LOGLAYIR — lakin yalnız faktı, DƏYƏRİ yox
/// (kompasos-security §2: sirrlər loglara yazılmır).
/// </param>
public sealed record PepperDecision(string Pepper, string? Previous, bool Generated);
