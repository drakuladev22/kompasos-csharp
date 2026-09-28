using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SPEC SEC-016 — Tenant DB-də saxlanılan sirlər (Telegram token, Webhook secret, ERP parolu)
/// üçün AES-256-GCM «per-secret» şifrələmə köməkçisi.
/// <para>
/// <b>Master açar necə əldə olunur:</b> Windows-da <see cref="ProtectedData"/> (DPAPI,
/// <see cref="DataProtectionScope.LocalMachine"/>) ilə qorunmuş «kompasos.secret.key»
/// faylı <c>%PROGRAMDATA%\KompasOS\</c>-də — ilk çağırışda 32 baytlıq təsadüfi açar yaradılır
/// və DPAPI ilə şifrələnib yazılır. Beləliklə açar HEÇ VAXT plain-text DB-də və ya config-də
/// olmur — CLAUDE.md tələbi «master key plaintext saxlanmır».
/// </para>
/// <para>
/// <b>Format (bayt):</b> [1 versiya] [12 nonce] [16 tag] [şifrəli utf-8].
/// <c>Encrypt</c> Base64 sətir qaytarır ki, <c>text</c> sütununda saxlana bilsin.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SecretCipher
{
    private const byte FormatVersion = 1;
    private const int KeySize = 32;

    /// <summary>
    /// Master açar keşi — <b>YOL ÜZRƏ</b> açarlanır.
    ///
    /// <para>
    /// <b>BUG FIX:</b> əvvəl keş sadə <c>static byte[]? _cachedKey</c> idi, açar yolu
    /// (<see cref="_keyFilePath"/>) isə NÜSXƏYƏ aid. Yəni fərqli açar faylı ilə qurulmuş iki
    /// <see cref="SecretCipher"/> eyni keşlənmiş açarı paylaşırdı: hansı nüsxə birinci
    /// yüklədisə, ikincisi öz faylına HEÇ BAXMADAN onun açarını işlədirdi
    /// (<c>LoadOrCreateKey</c> ilk sətirdə keşi qaytarırdı).
    /// </para>
    ///
    /// <para>
    /// <b>Nə vaxt partlayırdı:</b> (a) açar rotasiyası — köhnə və yeni açar eyni anda
    /// mövcud olanda sirr YANLIŞ açarla deşifrə edilməyə çalışılır; (b) test qaçışı —
    /// müvəqqəti açar faylı ilə qurulmuş nüsxə istehsalat keşini zəhərləyir (və ya əksinə),
    /// nəticədə real sirrlər oxunmaz görünür. Tətbiqdə faktiki olaraq bir yol var
    /// (<see cref="Default"/>), ona görə qüsur LATENT idi — lakin şifrələmə açarında
    /// «hazırda təsadüfən işləyir» qəbuledilməz əsasdır.
    /// </para>
    ///
    /// <para>
    /// <b>Keş niyə <c>static</c> QALIR:</b> yaratma yarışına qarşı. İki nüsxə eyni anda
    /// «fayl yoxdur» görüb hər biri təzə açar yazsaydı, ikincisi birincini ÜSTÜNDƏN YAZARDI
    /// və birinci açarla şifrələnmiş sirrlər əbədi oxunmaz qalardı. Aşağıdakı TƏK qıfıl
    /// (yola görə deyil, ümumi) məhz bunu bloklayır — açar yaratma nadir hadisədir, qıfılı
    /// zolaqlamağın mənası yoxdur.
    /// </para>
    /// </summary>
    private static readonly object KeyLoadLock = new();

    /// <remarks>Windows fayl yolları böyük/kiçik hərfə həssas deyil — eyni fayla iki fərqli
    /// yazılışla müraciət iki ayrı açar kimi keşlənməməlidir.</remarks>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> KeyCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _keyFilePath;

    public SecretCipher(string keyFilePath)
    {
        _keyFilePath = keyFilePath;
    }

    /// <summary>Standart yol: <c>%PROGRAMDATA%\KompasOS\kompasos.secret.key</c>.</summary>
    public static SecretCipher Default()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var dir = Path.Combine(programData, "KompasOS");
        Directory.CreateDirectory(dir);
        return new SecretCipher(Path.Combine(dir, "kompasos.secret.key"));
    }

    public string Encrypt(string plaintext)
    {
        if (plaintext is null) throw new ArgumentNullException(nameof(plaintext));
        var key = LoadOrCreateKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag);
        }
        var blob = new byte[1 + 12 + 16 + cipher.Length];
        blob[0] = FormatVersion;
        Array.Copy(nonce, 0, blob, 1, 12);
        Array.Copy(tag, 0, blob, 13, 16);
        Array.Copy(cipher, 0, blob, 29, cipher.Length);
        return Convert.ToBase64String(blob);
    }

    public string Decrypt(string cipherBase64)
    {
        if (cipherBase64 is null) throw new ArgumentNullException(nameof(cipherBase64));
        var blob = Convert.FromBase64String(cipherBase64);
        if (blob.Length < 1 + 12 + 16 + 1)
            throw new InvalidDataException("Sirr formatı zədələnib.");
        if (blob[0] != FormatVersion)
            throw new InvalidDataException($"Sirr formatı versiyası uyğunsuzdur: {blob[0]}.");
        var nonce = new byte[12];
        Array.Copy(blob, 1, nonce, 0, 12);
        var tag = new byte[16];
        Array.Copy(blob, 13, tag, 0, 16);
        var cipher = new byte[blob.Length - 29];
        Array.Copy(blob, 29, cipher, 0, cipher.Length);
        var plain = new byte[cipher.Length];
        WithAnyKey(key =>
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
        });
        return Encoding.UTF8.GetString(plain);
    }

    // ─────────────────────── AÇARIN KÖÇÜRÜLMƏSİ (2026-09-28) ───────────────────────
    //
    // Açar hər kompüterdə təsadüfi yaranırdı və kompüterdən çıxa bilmirdi — ikinci kompüter
    // bazadakı şifrəli sirləri (üz etalonu, Telegram, SMTP, Drive, 1C) aça bilmirdi. İndi açar
    // quraşdırma paketi (InstallBundle) və ehtiyat nüsxə ilə köçürülür. Bazaya HEÇ VAXT düşmür.
    //
    // Köçürülən açar mövcuddan fərqlidirsə, köhnəsi SİLİNMİR, «retired» faylı kimi saxlanılır və
    // deşifrə ona da baxır: bu kompüterin köhnə açarla yazdığı yerli məlumat (sübut növbəsi) və ya
    // bazaya yazdığı sirr oxunmaz qalmasın. Şifrələmə isə həmişə YENİ açarladır.

    /// <summary>Hazırkı açarın surəti — quraşdırma paketinə və ehtiyat nüsxəyə yazılır.</summary>
    public byte[] ExportKey() => (byte[])LoadOrCreateKey().Clone();

    /// <summary>
    /// Köçürülmüş açarı quraşdırır. Eynidirsə heç nə etmir; fərqlidirsə köhnəni təqaüdə çıxarır.
    /// </summary>
    public SecretKeyInstallOutcome InstallKey(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length != KeySize)
            throw new ArgumentException("Sirr açarının uzunluğu uyğunsuzdur.", nameof(key));

        var path = Path.GetFullPath(_keyFilePath);
        lock (KeyLoadLock)
        {
            byte[]? current = null;
            if (File.Exists(path))
            {
                current = ProtectedData.Unprotect(File.ReadAllBytes(path), optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
                if (CryptographicOperations.FixedTimeEquals(current, key))
                {
                    KeyCache[path] = current;
                    return SecretKeyInstallOutcome.AlreadyInstalled;
                }
                // Köhnə açar faylı OLDUĞU KİMİ (DPAPI-li) köçürülür — silinmir.
                File.Move(path, $"{path}.retired-{DateTime.UtcNow:yyyyMMddHHmmss}");
            }

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, ProtectedData.Protect(key, optionalEntropy: null, scope: DataProtectionScope.LocalMachine));
            KeyCache[path] = (byte[])key.Clone();
            RetiredCache.TryRemove(path, out _);
            return current is null ? SecretKeyInstallOutcome.Installed : SecretKeyInstallOutcome.ReplacedPreviousKept;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[][]> RetiredCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Təqaüdə çıxmış açarlar (ən yenisi əvvəl) — yalnız deşifrə üçün.</summary>
    private byte[][] RetiredKeys()
    {
        var path = Path.GetFullPath(_keyFilePath);
        return RetiredCache.GetOrAdd(path, p =>
        {
            var dir = Path.GetDirectoryName(p);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return Array.Empty<byte[]>();
            var keys = new System.Collections.Generic.List<byte[]>();
            foreach (var file in Directory.GetFiles(dir, Path.GetFileName(p) + ".retired-*")
                         .OrderByDescending(f => f, StringComparer.Ordinal))
            {
                try
                {
                    var k = ProtectedData.Unprotect(File.ReadAllBytes(file), optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
                    if (k.Length == KeySize) keys.Add(k);
                }
                catch (CryptographicException) { /* başqa maşının faylı — keçilir */ }
            }
            return keys.ToArray();
        });
    }

    /// <summary>Əvvəl hazırkı açar, alınmasa təqaüdə çıxmışlar. Heç biri açmasa İLK xəta atılır.</summary>
    private void WithAnyKey(Action<byte[]> decrypt)
    {
        try
        {
            decrypt(LoadOrCreateKey());
            return;
        }
        catch (CryptographicException first)
        {
            foreach (var retired in RetiredKeys())
            {
                try { decrypt(retired); return; }
                catch (CryptographicException) { /* növbəti */ }
            }
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }
    }

    /// <summary>
    /// İKİLİ məlumat üçün variant — sübut şəkillərinin lokal spool faylı (Drive yükləmə növbəsi).
    /// <para>
    /// <b>Niyə ayrıca metod, <see cref="Encrypt(string)"/> deyil:</b> şəkil megabaytlarla ikili
    /// baytdır; onu Base64 sətrinə çevirmək faylı ~33% şişirdər və hər oxunuşda iki dəfə köçürmə
    /// tələb edərdi. Format <see cref="Encrypt(string)"/> ilə EYNİDİR (versiya+nonce+tag+şifrə) —
    /// yalnız nəticə Base64-ə sarılmır.
    /// </para>
    /// <para>
    /// <b>AAD (<paramref name="context"/>):</b> şifrəli blob KONKRET sətrə bağlanır (məs.
    /// <c>evidence_upload:{entry_id}</c>). Spool faylı diskdə başqa bir sətrin altına köçürülsə,
    /// deşifrə mərhələsində uğursuz olur — sükutla «başqa şəklin baytı» Drive-a getmir.
    /// </para>
    /// </summary>
    public byte[] EncryptBytes(byte[] plaintext, string? context = null)
    {
        if (plaintext is null) throw new ArgumentNullException(nameof(plaintext));
        var key = LoadOrCreateKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[16];
        var aad = context is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(context);
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plaintext, cipher, tag, aad);
        }
        var blob = new byte[1 + 12 + 16 + cipher.Length];
        blob[0] = FormatVersion;
        Array.Copy(nonce, 0, blob, 1, 12);
        Array.Copy(tag, 0, blob, 13, 16);
        Array.Copy(cipher, 0, blob, 29, cipher.Length);
        return blob;
    }

    /// <summary>
    /// <see cref="EncryptBytes"/>-in əksi. Açar dəyişibsə və ya <paramref name="context"/> uyğun
    /// gəlmirsə <see cref="CryptographicException"/> atır — <b>zibil bayt QAYTARILMIR</b>, çünki
    /// belə bayt Drive-a «sübut şəkli» kimi yüklənərdi.
    /// </summary>
    public byte[] DecryptBytes(byte[] blob, string? context = null)
    {
        if (blob is null) throw new ArgumentNullException(nameof(blob));
        if (blob.Length < 1 + 12 + 16)
            throw new InvalidDataException("Şifrəli spool faylının formatı zədələnib.");
        if (blob[0] != FormatVersion)
            throw new InvalidDataException($"Şifrəli spool formatının versiyası uyğunsuzdur: {blob[0]}.");

        var nonce = new byte[12];
        Array.Copy(blob, 1, nonce, 0, 12);
        var tag = new byte[16];
        Array.Copy(blob, 13, tag, 0, 16);
        var cipher = new byte[blob.Length - 29];
        Array.Copy(blob, 29, cipher, 0, cipher.Length);

        var plain = new byte[cipher.Length];
        var aad = context is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(context);
        WithAnyKey(key =>
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain, aad);
        });
        return plain;
    }

    private byte[] LoadOrCreateKey()
    {
        // Keş açarı NORMALLAŞDIRILMIŞ tam yoldur — nisbi yol və «..\» keçidləri eyni faylı
        // fərqli sətirlərlə göstərib iki ayrı keş sətri yaratmasın.
        var cacheKey = Path.GetFullPath(_keyFilePath);

        if (KeyCache.TryGetValue(cacheKey, out var cached)) return cached;

        lock (KeyLoadLock)
        {
            // İkiqat yoxlama: qıfılı gözləyərkən başqa thread yükləmiş ola bilər.
            if (KeyCache.TryGetValue(cacheKey, out cached)) return cached;

            byte[] key;
            if (File.Exists(cacheKey))
            {
                var wrapped = File.ReadAllBytes(cacheKey);
                // DPAPI LocalMachine — açar yalnız bu maşında oxuna bilər (kiosk mühiti üçün doğru scope).
                key = System.Security.Cryptography.ProtectedData.Unprotect(
                    wrapped, optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
                if (key.Length != KeySize)
                    throw new InvalidDataException("Sirr master açarının uzunluğu uyğunsuzdur.");
            }
            else
            {
                key = RandomNumberGenerator.GetBytes(KeySize);
                var wrappedFresh = System.Security.Cryptography.ProtectedData.Protect(
                    key, optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
                var dir = Path.GetDirectoryName(cacheKey);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(cacheKey, wrappedFresh);
            }

            // Keşə YALNIZ tam uğurdan sonra yazılır — yarımçıq/yararsız açar keşlənsəydi,
            // sonrakı bütün çağırışlar da eyni səhvi təkrarlayardı.
            KeyCache[cacheKey] = key;
            return key;
        }
    }
}

public enum SecretKeyInstallOutcome
{
    /// <summary>Bu kompüterdə açar yox idi — köçürülən quraşdırıldı.</summary>
    Installed,

    /// <summary>Eyni açar artıq var idi.</summary>
    AlreadyInstalled,

    /// <summary>Fərqli açar var idi — o saxlanıldı (yalnız deşifrə üçün), yenisi əsas oldu.</summary>
    ReplacedPreviousKept,
}
