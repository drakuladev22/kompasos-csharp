using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Isopoh.Cryptography.Argon2;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Backup;

/// <summary>
/// Nüsxə açarları: şirkətin RSA cütü, bərpa şifrəsi ilə qorunan gizli açar və hər nüsxənin
/// təsadüfi məlumat açarı.
///
/// <para>
/// <b>Niyə açıq-açar (hybrid), simmetrik açar deyil:</b> gecə nüsxəsini İNSANSIZ, istənilən
/// kompüter alır. Simmetrik açar həmin kompüterdə saxlanmalı olardı — oğurlanmış kompüter
/// bütün arxivi açardı. İndi nüsxə yaratmaq üçün yalnız AÇIQ açar lazımdır; açmaq üçün gizli
/// açar lazımdır və o, yalnız bərpa şifrəsi ilə açılır.
/// </para>
///
/// <para>
/// <b>Parametrlər Root parametri DEYİL</b> (CLAUDE.md §5 «üçüncü hal»): RSA-3072, Argon2id
/// (64 MiB, 3 keçid) və AES-256-GCM arxivin kriptoqrafik zəmanətidir. Onlar hər faylın
/// başlığına YAZILIR (<see cref="ProtectedPrivateKey"/>), yəni sonradan gücləndirilsələr də
/// köhnə fayllar açılmağa davam edir.
/// </para>
/// </summary>
public static class BackupKeyring
{
    public const int RsaKeySizeBits = 3072;
    public const int DataKeyBytes = 32;
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    /// <summary>Argon2id — <c>Argon2PasswordAuthenticator</c>-dakı işçi şifrəsi ilə eyni güc.</summary>
    internal const int Argon2MemoryKiB = 65536;
    internal const int Argon2Iterations = 3;
    internal const int Argon2Parallelism = 1;

    /// <summary>Yeni cüt: açıq açar (SPKI), şifrə ilə qorunan gizli açar və barmaq izi.</summary>
    public static (byte[] PublicKey, ProtectedPrivateKey PrivateKey, string Fingerprint) CreateKeyPair(string recoveryPassword)
    {
        using var rsa = RSA.Create(RsaKeySizeBits);
        var publicKey = rsa.ExportSubjectPublicKeyInfo();
        var privateKey = rsa.ExportPkcs8PrivateKey();
        try
        {
            return (publicKey, Protect(privateKey, recoveryPassword), Fingerprint(publicKey));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    /// <summary>Açıq açarın qısa izi — ekranda göstərilir və faylın hansı açarla bağlandığını deyir.</summary>
    public static string Fingerprint(byte[] publicKey) =>
        "sha256:" + Convert.ToHexString(SHA256.HashData(publicKey)).ToLowerInvariant()[..32];

    /// <summary>Eyni gizli açarı yeni şifrə ilə yenidən qoruyur (şifrə dəyişikliyi).</summary>
    public static ProtectedPrivateKey Reprotect(ProtectedPrivateKey current, string currentPassword, string newPassword)
    {
        var privateKey = UnprotectBytes(current, currentPassword);
        try { return Protect(privateKey, newPassword); }
        finally { CryptographicOperations.ZeroMemory(privateKey); }
    }

    /// <summary>Gizli açarı açır.</summary>
    /// <exception cref="BackupWrongPasswordException">Şifrə uyğun gəlmir.</exception>
    public static RSA OpenPrivateKey(ProtectedPrivateKey key, string recoveryPassword)
    {
        var bytes = UnprotectBytes(key, recoveryPassword);
        try
        {
            var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(bytes, out _);
            return rsa;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>Hər nüsxənin öz təsadüfi məlumat açarı.</summary>
    public static byte[] NewDataKey() => RandomNumberGenerator.GetBytes(DataKeyBytes);

    public static byte[] WrapDataKey(byte[] publicKey, byte[] dataKey)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(publicKey, out _);
        return rsa.Encrypt(dataKey, RSAEncryptionPadding.OaepSHA256);
    }

    public static byte[] UnwrapDataKey(RSA privateKey, byte[] wrapped)
    {
        try { return privateKey.Decrypt(wrapped, RSAEncryptionPadding.OaepSHA256); }
        catch (CryptographicException) { throw new BackupWrongPasswordException(); }
    }

    private static ProtectedPrivateKey Protect(byte[] privateKey, string recoveryPassword)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var kek = DeriveKey(recoveryPassword, salt, Argon2MemoryKiB, Argon2Iterations, Argon2Parallelism);
        try
        {
            var cipher = new byte[privateKey.Length];
            var tag = new byte[TagBytes];
            using var aes = new AesGcm(kek, TagBytes);
            aes.Encrypt(nonce, privateKey, cipher, tag);
            return new ProtectedPrivateKey("argon2id", Argon2MemoryKiB, Argon2Iterations, Argon2Parallelism,
                Convert.ToBase64String(salt), Convert.ToBase64String(nonce),
                Convert.ToBase64String(cipher), Convert.ToBase64String(tag));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    private static byte[] UnprotectBytes(ProtectedPrivateKey key, string recoveryPassword)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!string.Equals(key.Kdf, "argon2id", StringComparison.Ordinal))
            throw new BackupException($"Naməlum açar törətmə üsulu: {key.Kdf}");

        var kek = DeriveKey(recoveryPassword ?? string.Empty, Convert.FromBase64String(key.Salt),
            key.MemoryKiB, key.Iterations, key.Parallelism);
        try
        {
            var cipher = Convert.FromBase64String(key.Ciphertext);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(kek, TagBytes);
            aes.Decrypt(Convert.FromBase64String(key.Nonce), cipher, Convert.FromBase64String(key.Tag), plain);
            return plain;
        }
        catch (CryptographicException)
        {
            // AES-GCM etiketi uyğun gəlmir = şifrə səhvdir (və ya başlıq dəyişdirilib).
            throw new BackupWrongPasswordException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    // Quraşdırma paketi ilə EYNİ törətmə — bax Security.PasswordKdf.
    private static byte[] DeriveKey(string password, byte[] salt, int memoryKiB, int iterations, int parallelism) =>
        Security.PasswordKdf.Argon2id(password, salt, memoryKiB, iterations, parallelism, DataKeyBytes);
}

/// <summary>
/// Bərpa şifrəsi ilə qorunan gizli açar. Həm bazada (<c>backup_settings</c>), həm HƏR nüsxə
/// faylının başlığında saxlanır — baza itsə belə fayl + şifrə kifayətdir.
/// </summary>
public sealed record ProtectedPrivateKey(
    [property: JsonPropertyName("kdf")] string Kdf,
    [property: JsonPropertyName("memoryKiB")] int MemoryKiB,
    [property: JsonPropertyName("iterations")] int Iterations,
    [property: JsonPropertyName("parallelism")] int Parallelism,
    [property: JsonPropertyName("salt")] string Salt,
    [property: JsonPropertyName("nonce")] string Nonce,
    [property: JsonPropertyName("ciphertext")] string Ciphertext,
    [property: JsonPropertyName("tag")] string Tag)
{
    public string ToJson() => JsonSerializer.Serialize(this);

    public static ProtectedPrivateKey FromJson(string json) =>
        JsonSerializer.Deserialize<ProtectedPrivateKey>(json)
        ?? throw new BackupException("Qorunan açar oxuna bilmədi.");
}
