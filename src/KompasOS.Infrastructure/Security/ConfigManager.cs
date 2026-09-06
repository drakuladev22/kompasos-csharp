using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SPEC Faza 7 — <c>kompasos.config</c> AES-256-GCM ilə şifrəli.
/// Python-dakı Fernet-in modern autentifikasiyalı ekvivalenti.
/// </summary>
/// <remarks>
/// <para>
/// Fayl formatı (bayt sırası) — hər iki versiyada eyni:
///   [1 bayt versiya] [12 bayt nonce] [16 bayt tag] [şifrəli JSON]
/// </para>
/// <para>
/// <b>FAZA 6 / K-07 — AÇAR MƏNBƏYİ DƏYİŞDİ.</b>
/// <list type="bullet">
/// <item><b>v1 (KÖHNƏ, yalnız OXUNUR):</b> açar <c>PBKDF2(MachineGuid, salt="kompasos-v1")</c>
/// ilə törədilirdi. <c>MachineGuid</c> maşındakı hər lokal istifadəçiyə oxunaqlı olduğu üçün
/// aşağı səlahiyyətli istifadəçi <c>PostgresDsn</c> və <c>HashPepper</c>-i açıq mətnə çevirə
/// bilirdi.</item>
/// <item><b>v2 (YENİ, YAZILAN format):</b> açar təsadüfi 32 baytdır və diskdə yalnız Windows
/// DPAPI zərfində saxlanılır — bax <see cref="ConfigMasterKey"/>. Törətmə düsturu yoxdur.</item>
/// </list>
/// </para>
/// <para>
/// <b>MİQRASİYA — mövcud quraşdırma İŞLƏMƏYƏ DAVAM EDİR:</b> <see cref="LoadAsync"/> v1 faylını
/// köhnə açarla oxuyur, sonra DƏRHAL v2 formatında yenidən yazır. İstifadəçi heç nə etmir,
/// bağlantı parametrləri itmir. Miqrasiya yazısı uğursuz olarsa (fayl yalnız-oxu, disk dolu)
/// konfiqurasiya YENƏ də qaytarılır — proqram işləməyə davam edir və növbəti açılışda təkrar
/// cəhd olunur; hadisə CRITICAL səviyyəsində loglanır (sükutla ATLANMIR).
/// </para>
/// <para>
/// <b>Sükutlu boş nəticə YOXDUR:</b> fayl mövcud, lakin açıla bilmirsə istisna atılır. Əvvəlki
/// davranışın (və ya <c>null</c> qaytarmağın) nəticəsi «config yoxdur» → onboarding ekranı
/// olardı — yəni işlək quraşdırma sükutla «itmiş» kimi görünərdi.
/// </para>
/// <para>
/// <b>Platforma:</b> açar mənbəyi <see cref="ConfigMasterKey"/>-dir və o, Windows DPAPI-yə
/// bağlıdır. Sinif buna görə <c>windows</c> kimi işarələnib — layihə <c>net8.0</c>
/// (platformasız) hədəflədiyi üçün annotasiya olmadan hər çağırış CA1416 verirdi.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class ConfigManager : IConfigManager
{
    /// <summary>Köhnə, machine-key əsaslı format — YALNIZ oxunur, artıq yazılmır.</summary>
    internal const byte LegacyFormatVersion = 1;

    /// <summary>Cari format — açar <see cref="ConfigMasterKey"/>-dən (DPAPI).</summary>
    internal const byte FormatVersion = 2;

    private static readonly byte[] Salt = Encoding.UTF8.GetBytes("kompasos-v1");
    private const int Iterations = 200_000;
    private const int KeySize = 32; // AES-256

    private readonly string _legacyPassword;
    private readonly string _keyFilePath;
    private readonly ILogger<ConfigManager>? _log;

    /// <param name="configFilePath">Şifrəli config faylı (<c>%PROGRAMDATA%\KompasOS\kompasos.config</c>).</param>
    /// <param name="legacyMasterPassword">v1 faylını AÇMAQ üçün köhnə machine-key. Yeni yazılarda
    /// İSTİFADƏ OLUNMUR — yalnız miqrasiya girişidir.</param>
    /// <param name="keyFilePath">DPAPI açar faylı; <c>null</c> olduqda
    /// <see cref="ConfigMasterKey.DefaultKeyFilePath"/>.</param>
    public ConfigManager(
        string configFilePath,
        string legacyMasterPassword,
        string? keyFilePath = null,
        ILogger<ConfigManager>? log = null)
    {
        ConfigFilePath = configFilePath;
        _legacyPassword = legacyMasterPassword;
        _keyFilePath = keyFilePath ?? ConfigMasterKey.DefaultKeyFilePath;
        _log = log;
    }

    public string ConfigFilePath { get; }

    public bool Exists => File.Exists(ConfigFilePath);

    public async Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!Exists) return null;

        var blob = await File.ReadAllBytesAsync(ConfigFilePath, cancellationToken).ConfigureAwait(false);
        if (blob.Length < 1 + 12 + 16 + 1) throw new InvalidDataException("Config faylı zədələnib.");

        var version = blob[0];
        if (version is not (FormatVersion or LegacyFormatVersion))
            throw new InvalidDataException($"Config format versiyası uyğunsuzdur: {version}");

        var key = version == FormatVersion ? LoadCurrentKey() : DeriveKey(_legacyPassword);
        var config = Decrypt(blob, key);

        if (version == LegacyFormatVersion)
            await MigrateToCurrentFormatAsync(config, cancellationToken).ConfigureAwait(false);

        return config;
    }

    /// <summary>v2 açarı — fayl yoxdursa AÇIQ diaqnoz. Oxu yolunda açar YARADILMIR.</summary>
    private byte[] LoadCurrentKey()
    {
        var key = ConfigMasterKey.TryLoad(_keyFilePath);
        if (key is not null) return key;

        // Config v2-dir, deməli açar bir dəfə yaradılıb — indi yoxdursa silinib/köçürülüb.
        // Təzə açar yaratmaq faylı ƏBƏDİ oxunmaz edərdi (AES-GCM tag uyğunsuzluğu), ona görə
        // fail-loud: istifadəçi nəyin itdiyini və nə edəcəyini bilir.
        throw new ConfigKeyUnavailableException(
            $"Konfiqurasiya şifrəlidir, lakin açar faylı tapılmadı: '{_keyFilePath}'. " +
            $"Config faylı: '{ConfigFilePath}'. Açar bu Windows hesabına bağlıdır — proqramı " +
            "konfiqurasiyanı quran hesabla işə salın; açar həqiqətən itibsə onboarding-i " +
            "təkrarlayıb bağlantı parametrlərini yenidən daxil edin.");
    }

    private static KompasConfig? Decrypt(byte[] blob, byte[] key)
    {
        var nonce = new byte[12];
        Array.Copy(blob, 1, nonce, 0, 12);
        var tag = new byte[16];
        Array.Copy(blob, 13, tag, 0, 16);
        var ciphertext = new byte[blob.Length - 29];
        Array.Copy(blob, 29, ciphertext, 0, ciphertext.Length);

        var plaintext = new byte[ciphertext.Length];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
        }

        return JsonSerializer.Deserialize<KompasConfig>(Encoding.UTF8.GetString(plaintext));
    }

    /// <summary>
    /// v1 → v2 köçürməsi. Uğursuzluq faylın OXUNMASINI pozmur (konfiqurasiya artıq əldədir),
    /// lakin sükutla da keçmir — CRITICAL log yazılır və növbəti açılışda təkrar cəhd olunur.
    /// </summary>
    private async Task MigrateToCurrentFormatAsync(KompasConfig? config, CancellationToken ct)
    {
        if (config is null) return;
        try
        {
            await SaveAsync(config, ct).ConfigureAwait(false);
            _log?.LogWarning(
                "CONFIG_KEY_MIGRATED — kompasos.config machine-key (v1) formatından DPAPI (v2) " +
                "formatına köçürüldü. config={ConfigPath} key={KeyPath}",
                ConfigFilePath, _keyFilePath);
        }
        catch (Exception ex)
        {
            _log?.LogCritical(ex,
                "CONFIG_KEY_MIGRATION_FAILED — kompasos.config hələ də zəif machine-key (v1) " +
                "açarı ilə şifrəlidir. config={ConfigPath} key={KeyPath}",
                ConfigFilePath, _keyFilePath);
        }
    }

    /// <summary>
    /// <inheritdoc cref="IConfigManager.SaveTenantIdAsync"/>
    /// <para>
    /// Oxu-dəyiş-yaz: qalan sahələr (DSN, pepper, cihaz UUID) olduğu kimi qalır. Config
    /// hələ yoxdursa istisna atılır — sihirbaz tenant kimliyini «heç yerə» yazdığını
    /// sanmamalıdır; belə halda əvvəlcə <c>--onboard-config</c> işlədilməlidir.
    /// </para>
    /// </summary>
    public async Task SaveTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException("Boş GUID tenant kimliyi ola bilməz.", nameof(tenantId));

        var current = await LoadAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"kompasos.config yoxdur ({ConfigFilePath}) — tenant kimliyi yazıla bilmədi. " +
                "Əvvəlcə `KompasOS.UI.exe --onboard-config` ilə konfiqurasiya qurun.");

        await SaveAsync(current with { TenantId = tenantId }, cancellationToken).ConfigureAwait(false);
        _log?.LogInformation("CONFIG_TENANT_SAVED tenant={Tenant}", tenantId);
    }

    /// <summary>Onboarding/miqrasiya yazısı — HƏMİŞƏ cari (v2) formatda.</summary>
    public async Task SaveAsync(KompasConfig config, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(config);
        var plaintext = Encoding.UTF8.GetBytes(json);
        // Yazı yolu — burada açar YARADILA bilər (oxu yolundan fərqli olaraq).
        var key = ConfigMasterKey.LoadOrCreate(_keyFilePath);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        }

        var blob = new byte[1 + 12 + 16 + ciphertext.Length];
        blob[0] = FormatVersion;
        Array.Copy(nonce, 0, blob, 1, 12);
        Array.Copy(tag, 0, blob, 13, 16);
        Array.Copy(ciphertext, 0, blob, 29, ciphertext.Length);

        var dir = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await WriteAtomicAsync(ConfigFilePath, blob, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// ATOMİK yazı: müvəqqəti fayla yaz → flush → hədəfi əvəzlə.
    /// <para>
    /// <b>BUG FIX:</b> əvvəl <c>File.WriteAllBytesAsync</c> BİRBAŞA hədəf fayla yazırdı.
    /// Yazı ortasında enerji kəsilməsi/çökmə <c>kompasos.config</c>-i yarımçıq qoyurdu;
    /// növbəti açılışda <see cref="LoadAsync"/> <see cref="InvalidDataException"/> atır və
    /// tətbiq ÜMUMİYYƏTLƏ açılmır. İtən məlumat bərpa oluna bilməz: DSN və PIN pepper
    /// yalnız bu faylda saxlanılır. AES-GCM burada kömək etmir — o, korlanmanı AŞKARLAYIR,
    /// QARŞISINI ALMIR.
    /// </para>
    /// <para>
    /// <b>Niyə <c>File.Replace</c>:</b> NTFS-də tək əməliyyatdır — nəticə ya tam KÖHNƏ,
    /// ya tam YENİ fayldır, aralıq vəziyyət diskə düşmür. Backup nüsxəsi qəsdən yaradılır
    /// (<c>.bak</c>) ki, əvəzləmənin özü uğursuz olsa belə əlində işlək fayl qalsın.
    /// İlk yazıda (hədəf hələ yoxdur) <c>File.Replace</c> tətbiq olunmur — sadə
    /// <c>File.Move</c> onsuz da atomikdir.
    /// </para>
    /// <para>
    /// <b>Niyə <c>FileOptions.WriteThrough</c>:</b> əvəzləmədən ƏVVƏL məzmunun fiziki diskə
    /// düşməsinə zəmanət verir — əks halda metadata əməliyyatı (rename) məlumatı OS
    /// keşində qalmış faylı «tam» elan edə bilər.
    /// </para>
    /// </summary>
    private static async Task WriteAtomicAsync(string path, byte[] content, CancellationToken ct)
    {
        var tempPath = path + ".tmp";
        var backupPath = path + ".bak";

        try
        {
            await using (var stream = new FileStream(
                tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 4096, FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await stream.WriteAsync(content, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            if (File.Exists(path))
                File.Replace(tempPath, path, backupPath, ignoreMetadataErrors: true);
            else
                File.Move(tempPath, path);
        }
        finally
        {
            // Uğursuzluqda yarımçıq müvəqqəti fayl qalmasın — növbəti cəhdi çaşdırmasın.
            // Silinmə özü uğursuz olsa susdururuq: əsl xəta yuxarıdakı istisnadır.
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// KÖHNƏ (v1) açar törətməsi — <b>yalnız mövcud faylı AÇMAQ üçün</b> saxlanılır.
    /// Yeni yazılarda istifadə olunmur; silinsəydi mövcud quraşdırmaların config faylı
    /// oxunmaz olardı və istifadəçi bağlantı parametrlərini itirərdi (K-07 miqrasiya şərti).
    /// </summary>
    private static byte[] DeriveKey(string password)
    {
        using var kdf = new Rfc2898DeriveBytes(password, Salt, Iterations, HashAlgorithmName.SHA256);
        return kdf.GetBytes(KeySize);
    }
}
