using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SPEC Faza 7 — <c>kompasos.config</c> AES-256-GCM ilə şifrəli.
/// Python-dakı Fernet-in modern autentifikasiyalı ekvivalenti.
/// </summary>
/// <remarks>
/// Fayl formatı (bayt sırası):
///   [1 bayt versiya] [12 bayt nonce] [16 bayt tag] [şifrəli JSON]
/// Açar üçün <see cref="Rfc2898DeriveBytes"/> PBKDF2 istifadə edilir; salt sabit "kompasos-v1"
/// SPEC-dəki dəyişməz sabitdir. Master parolu sistem-tərəfindən (machine key) verilir —
/// istifadəçi yazmır (kiosk mühiti).
/// </remarks>
public sealed class ConfigManager : IConfigManager
{
    private const byte FormatVersion = 1;
    private static readonly byte[] Salt = Encoding.UTF8.GetBytes("kompasos-v1");
    private const int Iterations = 200_000;
    private const int KeySize = 32; // AES-256

    private readonly string _password;

    public ConfigManager(string configFilePath, string masterPassword)
    {
        ConfigFilePath = configFilePath;
        _password = masterPassword;
    }

    public string ConfigFilePath { get; }

    public bool Exists => File.Exists(ConfigFilePath);

    public async Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!Exists) return null;

        var blob = await File.ReadAllBytesAsync(ConfigFilePath, cancellationToken).ConfigureAwait(false);
        if (blob.Length < 1 + 12 + 16 + 1) throw new InvalidDataException("Config faylı zədələnib.");
        if (blob[0] != FormatVersion) throw new InvalidDataException($"Config format versiyası uyğunsuzdur: {blob[0]}");

        var nonce = new byte[12];
        Array.Copy(blob, 1, nonce, 0, 12);
        var tag = new byte[16];
        Array.Copy(blob, 13, tag, 0, 16);
        var ciphertext = new byte[blob.Length - 29];
        Array.Copy(blob, 29, ciphertext, 0, ciphertext.Length);

        var key = DeriveKey(_password);
        var plaintext = new byte[ciphertext.Length];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
        }

        var json = Encoding.UTF8.GetString(plaintext);
        return JsonSerializer.Deserialize<KompasConfig>(json);
    }

    /// <summary>Test/onboarding senariyoları üçün — SPEC-dəki formatda yazır.</summary>
    public async Task SaveAsync(KompasConfig config, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(config);
        var plaintext = Encoding.UTF8.GetBytes(json);
        var key = DeriveKey(_password);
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
        await File.WriteAllBytesAsync(ConfigFilePath, blob, cancellationToken).ConfigureAwait(false);
    }

    private static byte[] DeriveKey(string password)
    {
        using var kdf = new Rfc2898DeriveBytes(password, Salt, Iterations, HashAlgorithmName.SHA256);
        return kdf.GetBytes(KeySize);
    }
}
