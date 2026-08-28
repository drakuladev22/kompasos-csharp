using System;
using System.IO;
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
    private static readonly object KeyLoadLock = new();
    private static byte[]? _cachedKey;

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
        var key = LoadOrCreateKey();
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Decrypt(nonce, cipher, tag, plain);
        }
        return Encoding.UTF8.GetString(plain);
    }

    private byte[] LoadOrCreateKey()
    {
        if (_cachedKey is not null) return _cachedKey;
        lock (KeyLoadLock)
        {
            if (_cachedKey is not null) return _cachedKey;
            if (File.Exists(_keyFilePath))
            {
                var wrapped = File.ReadAllBytes(_keyFilePath);
                // DPAPI LocalMachine — açar yalnız bu maşında oxuna bilər (kiosk mühiti üçün doğru scope).
                _cachedKey = System.Security.Cryptography.ProtectedData.Unprotect(
                    wrapped, optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
                if (_cachedKey.Length != KeySize)
                    throw new InvalidDataException("Sirr master açarının uzunluğu uyğunsuzdur.");
                return _cachedKey;
            }
            var fresh = RandomNumberGenerator.GetBytes(KeySize);
            var wrappedFresh = System.Security.Cryptography.ProtectedData.Protect(
                fresh, optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
            var dir = Path.GetDirectoryName(_keyFilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllBytes(_keyFilePath, wrappedFresh);
            _cachedKey = fresh;
            return _cachedKey;
        }
    }
}
