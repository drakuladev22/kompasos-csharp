using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// FAZA 6 / K-07 — <c>kompasos.config</c>-in AES-256-GCM açarı: <b>təsadüfi 32 bayt</b>,
/// diskdə YALNIZ Windows DPAPI ilə bükülmüş şəkildə.
///
/// <para>
/// <b>Nəyi əvəz edir:</b> açar əvvəl <c>PBKDF2("kompasos::" + MachineGuid, salt="kompasos-v1")</c>
/// ilə TÖRƏDİLİRDİ. <c>MachineGuid</c> reyestrdə (<c>HKLM\SOFTWARE\Microsoft\Cryptography</c>)
/// həmin maşındakı HƏR lokal istifadəçiyə oxunaqlıdır, salt və iterasiya sayı isə mənbə kodda.
/// Yəni aşağı səlahiyyətli istifadəçi config faylını + reyestr dəyərini götürüb açarı OFFLINE
/// hesablaya bilirdi → <c>PostgresDsn</c> (tenant DB kredensialları) və <c>HashPepper</c>
/// (PIN pepper-i) açıq mətnə çevrilirdi. Təsadüfi açarın belə bir «törətmə düsturu» yoxdur.
/// </para>
///
/// <para>
/// <b>Naxış <see cref="SecretCipher"/>-dən götürülüb</b> (təsadüfi açar → DPAPI zərfi → fayl,
/// yol üzrə keşlənmiş, yaratma yarışına qarşı tək qıfıl). Yeni üsul icad edilmir.
/// </para>
///
/// <para>
/// <b>Niyə <see cref="DataProtectionScope.CurrentUser"/>, <see cref="SecretCipher"/> isə
/// <see cref="DataProtectionScope.LocalMachine"/> işlədir:</b> K-07-nin təhlükə modeli məhz
/// «EYNİ maşındakı BAŞQA lokal istifadəçi»dir. <c>LocalMachine</c> əhatəsi həmin maşında kod
/// icra edən hər kəsə <c>Unprotect</c> imkanı verir — yəni bu konkret hücumu bağlamır.
/// Python da eyni ayrımı edir (<c>encryption.py::WindowsDpapiKeyProvider</c>): istifadəçi
/// əhatəli açar defoltdur, maşın əhatəsi isə YALNIZ paylaşılan bağlantı konfiqurasiyası üçün
/// AÇIQ seçimdir. <see cref="SecretCipher"/> DB-dəki per-tenant sirləri (ERP parolu, Telegram
/// token) açır — onlar mağaza PC-sinin İKİNCİ Windows hesabından da oxunmalıdır, ona görə
/// oradakı seçim doğru qalır.
/// </para>
///
/// <para>
/// <b>Fayl yeri — <c>%LOCALAPPDATA%\KompasOS\</c>, <c>%PROGRAMDATA%</c> DEYİL:</b> əhatə ilə
/// yerin uyğun olması Python-un sənədləşdirdiyi qaydadır. İstifadəçi profili qovluğunu Windows
/// onsuz da yalnız həmin hesaba açır — yəni DPAPI-dən ƏLAVƏ, ikinci müstəqil maneə yaranır və
/// bunun üçün nə ACL kodu, nə də əlavə NuGet asılılığı lazım gəlir. Config faylının ÖZÜ
/// paylaşılan <c>%PROGRAMDATA%</c>-da qalır (şifrəli olduğu üçün problem deyil).
/// </para>
///
/// <para>
/// <b>OXU yolunda açar YARADILMIR</b> (<see cref="TryLoad"/> vs <see cref="LoadOrCreate"/>) —
/// Python <c>ensure_machine_key</c> şərhindəki eyni qərar: blob itibsə (profil köçürüldü, disk
/// dəyişdi) oxuda təzə açar yaratmaq köhnə şifrəli faylı SÜKUTLA oxunmaz edərdi və istifadəçi
/// xəta əvəzinə «config yoxdur» görərdi.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ConfigMasterKey
{
    private const int KeySize = 32; // AES-256

    /// <summary>DPAPI <c>optionalEntropy</c> — blobu BU məqsədə bağlayır. Sirr deyil (binardadır),
    /// lakin eyni istifadəçi altında işləyən başqa proqramın blobu təsadüfən açmasının qarşısını alır.</summary>
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("kompasos::config::v2");

    private static readonly object KeyLoadLock = new();

    /// <remarks>Windows fayl yolları böyük/kiçik hərfə həssas deyil — <see cref="SecretCipher"/>
    /// ilə eyni müqayisəçi.</remarks>
    private static readonly ConcurrentDictionary<string, byte[]> KeyCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Standart yol: <c>%LOCALAPPDATA%\KompasOS\kompasos.config.key</c>.</summary>
    public static string DefaultKeyFilePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KompasOS",
            "kompasos.config.key");

    /// <summary>Açar faylı mövcuddurmu (yaratmadan).</summary>
    public static bool Exists(string keyFilePath) => File.Exists(Path.GetFullPath(keyFilePath));

    /// <summary>
    /// Mövcud açarı oxuyur. Fayl YOXDURSA <c>null</c> — yaratmır.
    /// Fayl var, lakin açıla bilmirsə (başqa Windows hesabı, zədələnmiş blob)
    /// <see cref="ConfigKeyUnavailableException"/> atılır — sükutla <c>null</c> QAYTARILMIR,
    /// çünki o halda çağıran «config yoxdur» qərarına gələrdi.
    /// </summary>
    public static byte[]? TryLoad(string keyFilePath)
    {
        var path = Path.GetFullPath(keyFilePath);
        if (KeyCache.TryGetValue(path, out var cached)) return cached;

        lock (KeyLoadLock)
        {
            if (KeyCache.TryGetValue(path, out cached)) return cached;
            if (!File.Exists(path)) return null;

            byte[] key;
            try
            {
                var wrapped = File.ReadAllBytes(path);
                key = ProtectedData.Unprotect(wrapped, Entropy, DataProtectionScope.CurrentUser);
            }
            catch (CryptographicException ex)
            {
                throw new ConfigKeyUnavailableException(
                    $"Konfiqurasiya açarı açıla bilmədi: '{path}'. Açar Windows DPAPI ilə CARİ " +
                    "istifadəçi hesabına bağlıdır — fayl başqa hesabda yaradılıbsa və ya profil " +
                    "köçürülübsə açılmır. Həll: proqramı konfiqurasiyanı quran hesabla işə salın, " +
                    "yaxud onboarding-i təkrarlayıb bağlantı parametrlərini yenidən daxil edin.", ex);
            }
            catch (IOException ex)
            {
                throw new ConfigKeyUnavailableException(
                    $"Konfiqurasiya açarı oxuna bilmədi: '{path}'.", ex);
            }

            if (key.Length != KeySize)
                throw new ConfigKeyUnavailableException(
                    $"Konfiqurasiya açarının uzunluğu uyğunsuzdur ({key.Length} bayt, gözlənilən {KeySize}): '{path}'.");

            KeyCache[path] = key;
            return key;
        }
    }

    /// <summary>
    /// Açarı oxuyur, yoxdursa YARADIR. YALNIZ yazı yolundan çağırılır
    /// (<c>ConfigManager.SaveAsync</c> və köhnə formatın miqrasiyası).
    /// </summary>
    public static byte[] LoadOrCreate(string keyFilePath)
    {
        var existing = TryLoad(keyFilePath);
        if (existing is not null) return existing;

        var path = Path.GetFullPath(keyFilePath);
        lock (KeyLoadLock)
        {
            // İkiqat yoxlama: qıfılı gözləyərkən başqa thread yaratmış ola bilər. Bu yoxlama
            // olmasaydı ikinci thread təzə açar yazıb birincinin şifrələdiyi faylı oxunmaz edərdi.
            if (KeyCache.TryGetValue(path, out var cached)) return cached;
            if (File.Exists(path))
            {
                var reread = ProtectedData.Unprotect(
                    File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
                KeyCache[path] = reread;
                return reread;
            }

            var key = RandomNumberGenerator.GetBytes(KeySize);
            var wrapped = ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, wrapped);

            // Keşə YALNIZ tam uğurdan sonra — yarımçıq açar keşlənsəydi sonrakı bütün
            // çağırışlar eyni səhvi təkrarlayardı (SecretCipher-dəki eyni qeyd).
            KeyCache[path] = key;
            return key;
        }
    }

    /// <summary>Test izolyasiyası üçün — prosesdaxili keşi təmizləyir.</summary>
    internal static void ResetCacheForTests() => KeyCache.Clear();
}

/// <summary>
/// Konfiqurasiya açarı mövcuddur, lakin BU hesabda açıla bilmir (və ya zədələnib).
/// <para>
/// <b>Niyə ayrıca tip:</b> «açar yoxdur» (təmiz quraşdırma → onboarding) ilə «açar var, amma
/// açılmır» (istifadəçi bağlantısını İTİRMİŞ kimi görünür) tamamilə fərqli hallardır. Vahid
/// <c>null</c> ilə qaytarılsaydı, ikinci hal sükutla birincinin ekranına düşərdi və istifadəçi
/// işlək quraşdırmasını yenidən qurmağa məcbur olardı.
/// </para>
/// </summary>
public sealed class ConfigKeyUnavailableException : Exception
{
    public ConfigKeyUnavailableException(string message, Exception? inner = null)
        : base(message, inner) { }
}
