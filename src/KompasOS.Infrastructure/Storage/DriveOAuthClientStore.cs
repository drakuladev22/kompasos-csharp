using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Storage;

/// <summary>
/// Google Cloud OAuth klient məlumatlarının təhlükəsiz mənbəyi.
///
/// <para>
/// <b>Bu dəyərlər HEÇ BİR mənbə faylında, XAML-də, testdə və ya commit olunmuş config-də
/// OLMUR</b> (CLAUDE.md qeyri-müzakirə qaydası). İki mənbə dəstəklənir, bu sıra ilə:
/// </para>
/// <list type="number">
/// <item><b>Mühit dəyişənləri</b> <c>KOMPASOS_GOOGLE_CLIENT_ID</c> /
/// <c>KOMPASOS_GOOGLE_CLIENT_SECRET</c> — CI, dev maşını və müştəri-özü-quraşdırır ssenarisi.</item>
/// <item><b>DPAPI ilə qorunan lokal fayl</b> <c>%PROGRAMDATA%\KompasOS\drive-oauth.json</c> —
/// <c>client_secret</c> orada <see cref="SecretCipher"/> ilə AES-256-GCM şifrəlidir və açar
/// Windows DPAPI (LocalMachine) altındadır, yəni fayl başqa maşına köçürülsə oxunmur.</item>
/// </list>
///
/// <para>
/// <b>Niyə tenant DB-sində deyil:</b> OAuth klienti TENANT-a deyil, TƏTBİQƏ aiddir — bir Google
/// Cloud layihəsi, hər tenant öz Google hesabı ilə razılıq verir. DB-yə yazsaydıq, hər tenant
/// üçün eyni dəyər təkrarlanar və tenant bazasına çıxışı olan hər kəs onu görərdi.
/// </para>
///
/// <para>
/// <b>Masaüstü tətbiqində <c>client_secret</c> ƏSLİNDƏ SİRR DEYİL</b> — .exe-ni açan onu görür
/// (Google özü bunu sənədləşdirir). Əsl müdafiə PKCE-dədir (bax <see cref="DriveOAuthFlow"/>).
/// Yenə də onu şifrəli saxlayırıq: sirr olmaması «hər kəs oxusun» demək deyil.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DriveOAuthClientStore : IDriveOAuthClientProvider
{
    public const string ClientIdEnvironmentVariable = "KOMPASOS_GOOGLE_CLIENT_ID";
    public const string ClientSecretEnvironmentVariable = "KOMPASOS_GOOGLE_CLIENT_SECRET";

    private readonly SecretCipher _cipher;
    private readonly ILogger<DriveOAuthClientStore> _log;
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DriveOAuthClient? _cached;

    public DriveOAuthClientStore(SecretCipher cipher, ILogger<DriveOAuthClientStore> log, string? filePath = null)
    {
        _cipher = cipher;
        _log = log;
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "KompasOS", "drive-oauth.json");
    }

    public async Task<DriveOAuthClient?> GetAsync(CancellationToken ct = default)
    {
        if (_cached is not null) return _cached;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cached is not null) return _cached;

            var envId = Environment.GetEnvironmentVariable(ClientIdEnvironmentVariable);
            var envSecret = Environment.GetEnvironmentVariable(ClientSecretEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(envId) && !string.IsNullOrWhiteSpace(envSecret))
            {
                _cached = new DriveOAuthClient(envId!.Trim(), envSecret!.Trim());
                _log.LogInformation("DRIVE_OAUTH_CLIENT_SOURCE source=environment");
                return _cached;
            }

            if (!File.Exists(_filePath))
            {
                // Sükutla «uğurlu» qayıtmırıq və istisna da atmırıq: bu, konfiqurasiya
                // OLMAMASIDIR, XƏTA deyil. Çağıran `null`-u görüb ekranda «Google Cloud tərəfi
                // qurulmayıb» mesajı göstərir.
                _log.LogWarning(
                    "DRIVE_OAUTH_CLIENT_MISSING path={Path} impact=Drive-hesabı-qoşula-bilməz", _filePath);
                return null;
            }

            var json = await File.ReadAllTextAsync(_filePath, ct).ConfigureAwait(false);
            var stored = JsonSerializer.Deserialize<StoredOAuthClient>(json);
            if (stored is null || string.IsNullOrWhiteSpace(stored.ClientId)
                || string.IsNullOrWhiteSpace(stored.ClientSecretEncrypted))
            {
                _log.LogError("DRIVE_OAUTH_CLIENT_INVALID path={Path}", _filePath);
                return null;
            }

            _cached = new DriveOAuthClient(stored.ClientId, _cipher.Decrypt(stored.ClientSecretEncrypted));
            _log.LogInformation("DRIVE_OAUTH_CLIENT_SOURCE source=protected_file");
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Root paneldən klient məlumatlarını yazır. <c>client_secret</c> DİSKƏ ŞİFRƏLİ düşür —
    /// açıq mətn heç vaxt fayla yazılmır.
    /// </summary>
    public async Task SaveAsync(string clientId, string clientSecret, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(clientId)) throw new ArgumentException("Client ID boş ola bilməz.", nameof(clientId));
        if (string.IsNullOrWhiteSpace(clientSecret)) throw new ArgumentException("Client secret boş ola bilməz.", nameof(clientSecret));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var payload = JsonSerializer.Serialize(new StoredOAuthClient
            {
                ClientId = clientId.Trim(),
                ClientSecretEncrypted = _cipher.Encrypt(clientSecret.Trim()),
            });

            // Atomik yazı: yarımçıq fayl heç vaxt «hazır konfiqurasiya» kimi oxunmasın.
            var temporary = _filePath + ".part";
            await File.WriteAllTextAsync(temporary, payload, ct).ConfigureAwait(false);
            File.Move(temporary, _filePath, overwrite: true);

            _cached = new DriveOAuthClient(clientId.Trim(), clientSecret.Trim());
            _log.LogWarning("DRIVE_OAUTH_CLIENT_SAVED path={Path}", _filePath);
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class StoredOAuthClient
    {
        [JsonPropertyName("client_id")]
        public string ClientId { get; set; } = string.Empty;

        /// <summary>AES-256-GCM + DPAPI ilə qorunmuş Base64. Ad QƏSDƏN «encrypted» daşıyır ki,
        /// faylı açan adam ora açıq mətn yazmağın səhv olduğunu dərhal görsün.</summary>
        [JsonPropertyName("client_secret_encrypted")]
        public string ClientSecretEncrypted { get; set; } = string.Empty;
    }
}
