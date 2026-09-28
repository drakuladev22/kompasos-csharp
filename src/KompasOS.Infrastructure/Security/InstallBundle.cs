using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// QURAŞDIRMA PAKETİ — şirkətin ikinci (üçüncü…) kompüterini birinci ilə EYNİ açarlarla qurmaq.
///
/// <para>
/// <b>Niyə var (canlı QA, 2026-09-28):</b> hər kompüter öz config-ində öz pepper-ini və öz sirr
/// açarını (<see cref="SecretCipher"/>, DPAPI) yaradırdı. Nəticədə ikinci kompüterdə: birincidə
/// yaradılmış parol/PIN-lər yoxlanmırdı, bazadakı şifrəli sirlər (üz etalonu, Telegram, SMTP,
/// Drive, 1C) açılmırdı. Kompüterləri bir-birinə bağlayan yol ümumiyyətlə yox idi.
/// </para>
///
/// <para>
/// <b>Niyə paket, niyə açar bazada DEYİL:</b> sirr açarının bütün mənası bazanın oğurlanmış
/// nüsxəsində sirləri açılmaz saxlamaqdır. Açarı bazaya (hətta DSN parolu ilə sarılmış) qoymaq bu
/// zəmanəti zəiflədərdi və parol dəyişəndə kompüterlər açarı itirərdi. Paket isə yalnız bir dəfə,
/// əl ilə, kodla daşınır — açar heç vaxt bazaya düşmür.
/// </para>
///
/// <para>
/// <b>Format:</b> birinci sətir <see cref="Magic"/>, ikinci sətir açıq JSON başlıq (KDF
/// parametrləri, duz, nonce, yaradılma anı), üçüncü sətir Base64(şifrə + etiket). Başlıq AES-GCM-in
/// əlavə məlumatıdır (AAD): onun bir baytı dəyişsə paket açılmır — KDF-i zəiflədən saxta başlıq
/// qəbul edilmir. Açar Argon2id(kod) ilə törədilir; kod 20 simvoldur (~100 bit), yəni paket
/// messencerlə göndərilsə belə kodsuz açılmır.
/// </para>
/// </summary>
public static class InstallBundle
{
    public const string Magic = "KOMPASOS-INSTALL-1";
    public const string FileExtension = ".kinstall";

    /// <summary>Oxunaqlı əlifba — 0/O və 1/I/L qarışmasın (kod telefonla deyilə bilər).</summary>
    private const string CodeAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    private const int CodeLength = 20;
    private const int KeyBytes = 32;
    private const int SaltBytes = 16;
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    /// <summary>Birdəfəlik kod: «XXXX-XXXX-XXXX-XXXX-XXXX».</summary>
    public static string GenerateCode()
    {
        var chars = new char[CodeLength];
        for (var i = 0; i < CodeLength; i++)
            chars[i] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
        var raw = new string(chars);
        return string.Join("-", Enumerable.Range(0, CodeLength / 4).Select(g => raw.Substring(g * 4, 4)));
    }

    /// <summary>Kod necə yazılsa da (kiçik hərf, boşluq, tire) eyni açarı verir.</summary>
    internal static string NormalizeCode(string code) =>
        new string((code ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static byte[] Seal(InstallBundleContent content, string code, DateTimeOffset createdAtUtc, string createdOn)
    {
        ArgumentNullException.ThrowIfNull(content);
        var normalized = NormalizeCode(code);
        if (normalized.Length < CodeLength)
            throw new ArgumentException("Kod çox qısadır.", nameof(code));

        var header = new InstallBundleHeader(
            "argon2id", PasswordKdf.MemoryKiB, PasswordKdf.Iterations, PasswordKdf.Parallelism,
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(SaltBytes)),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(NonceBytes)),
            createdAtUtc.ToUniversalTime(), createdOn);
        var headerJson = JsonSerializer.Serialize(header);

        var plain = JsonSerializer.SerializeToUtf8Bytes(new InstallBundlePayload(
            content.PostgresDsn, content.TenantId, content.HashPepper, content.HashPepperPrevious,
            Convert.ToBase64String(content.SecretKey)));
        var key = PasswordKdf.Argon2id(normalized, Convert.FromBase64String(header.Salt),
            header.MemoryKiB, header.Iterations, header.Parallelism, KeyBytes);
        try
        {
            var cipher = new byte[plain.Length];
            var tag = new byte[TagBytes];
            using (var aes = new AesGcm(key, TagBytes))
                aes.Encrypt(Convert.FromBase64String(header.Nonce), plain, cipher, tag, Encoding.UTF8.GetBytes(headerJson));

            var body = new byte[cipher.Length + TagBytes];
            cipher.CopyTo(body, 0);
            tag.CopyTo(body, cipher.Length);
            return Encoding.UTF8.GetBytes($"{Magic}\n{headerJson}\n{Convert.ToBase64String(body)}\n");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <exception cref="InstallBundleWrongCodeException">Kod paketi açmır (və ya paket dəyişdirilib).</exception>
    /// <exception cref="InstallBundleFormatException">Fayl quraşdırma paketi deyil və ya zədəlidir.</exception>
    public static InstallBundleContent Open(byte[] file, string code)
    {
        ArgumentNullException.ThrowIfNull(file);
        var lines = Encoding.UTF8.GetString(file).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r')).ToArray();
        if (lines.Length < 3 || lines[0] != Magic)
            throw new InstallBundleFormatException("Bu fayl KompasOS quraşdırma paketi deyil.");

        InstallBundleHeader header;
        byte[] body;
        try
        {
            header = JsonSerializer.Deserialize<InstallBundleHeader>(lines[1])
                     ?? throw new InstallBundleFormatException("Paketin başlığı oxunmadı.");
            body = Convert.FromBase64String(lines[2]);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new InstallBundleFormatException("Paket zədəlidir.");
        }

        // Başlıq AAD-dir, lakin parametrləri açar törətməzdən ƏVVƏL yoxlayırıq: zəiflədilmiş
        // (m=8 KiB) başlıq AAD-dən keçməsə də, ona görə Argon2 işlətmək lazım deyil; həddən artıq
        // böyük dəyərlər isə yaddaşı tükədə bilərdi.
        if (header.Kdf != "argon2id" || header.MemoryKiB < PasswordKdf.MemoryKiB || header.MemoryKiB > 1 << 20
            || header.Iterations < PasswordKdf.Iterations || header.Iterations > 10
            || header.Parallelism is < 1 or > 8 || body.Length <= TagBytes)
            throw new InstallBundleFormatException("Paketin parametrləri qəbul edilmir.");

        var key = PasswordKdf.Argon2id(NormalizeCode(code), Convert.FromBase64String(header.Salt),
            header.MemoryKiB, header.Iterations, header.Parallelism, KeyBytes);
        var plain = new byte[body.Length - TagBytes];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(Convert.FromBase64String(header.Nonce), body.AsSpan(0, plain.Length),
                body.AsSpan(plain.Length), plain, Encoding.UTF8.GetBytes(lines[1]));
        }
        catch (CryptographicException)
        {
            throw new InstallBundleWrongCodeException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        try
        {
            var payload = JsonSerializer.Deserialize<InstallBundlePayload>(plain)
                          ?? throw new InstallBundleFormatException("Paketin məzmunu oxunmadı.");
            var secretKey = Convert.FromBase64String(payload.SecretKey);
            if (string.IsNullOrWhiteSpace(payload.PostgresDsn) || payload.TenantId == Guid.Empty
                || string.IsNullOrEmpty(payload.HashPepper) || secretKey.Length != KeyBytes)
                throw new InstallBundleFormatException("Paket natamamdır.");
            return new InstallBundleContent(payload.PostgresDsn, payload.TenantId, payload.HashPepper,
                payload.HashPepperPrevious, secretKey, header.CreatedAtUtc, header.CreatedOn);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private sealed record InstallBundleHeader(
        [property: JsonPropertyName("kdf")] string Kdf,
        [property: JsonPropertyName("memoryKiB")] int MemoryKiB,
        [property: JsonPropertyName("iterations")] int Iterations,
        [property: JsonPropertyName("parallelism")] int Parallelism,
        [property: JsonPropertyName("salt")] string Salt,
        [property: JsonPropertyName("nonce")] string Nonce,
        [property: JsonPropertyName("createdAtUtc")] DateTimeOffset CreatedAtUtc,
        [property: JsonPropertyName("createdOn")] string CreatedOn);

    private sealed record InstallBundlePayload(
        [property: JsonPropertyName("dsn")] string PostgresDsn,
        [property: JsonPropertyName("tenantId")] Guid TenantId,
        [property: JsonPropertyName("hashPepper")] string HashPepper,
        [property: JsonPropertyName("hashPepperPrevious")] string? HashPepperPrevious,
        [property: JsonPropertyName("secretKey")] string SecretKey)
    {
        public override string ToString() => "InstallBundlePayload(gizli)";
    }
}

/// <summary>
/// Paketin açılmış məzmunu. <b>Hər sahə sirdir</b> — record DEYİL, çünki avtomatik
/// <c>ToString</c> DSN parolunu və pepper-i jurnala çıxarardı.
/// </summary>
public sealed class InstallBundleContent
{
    public InstallBundleContent(string postgresDsn, Guid tenantId, string hashPepper, string? hashPepperPrevious,
        byte[] secretKey, DateTimeOffset createdAtUtc = default, string? createdOn = null)
    {
        PostgresDsn = postgresDsn;
        TenantId = tenantId;
        HashPepper = hashPepper;
        HashPepperPrevious = hashPepperPrevious;
        SecretKey = secretKey;
        CreatedAtUtc = createdAtUtc;
        CreatedOn = createdOn;
    }

    public string PostgresDsn { get; }
    public Guid TenantId { get; }
    public string HashPepper { get; }

    /// <summary><c>null</c> ilə <c>""</c> fərqi qorunur («pepper-siz dövrün hash-ları»).</summary>
    public string? HashPepperPrevious { get; }

    public byte[] SecretKey { get; }
    public DateTimeOffset CreatedAtUtc { get; }

    /// <summary>Paketi yaradan kompüterin adı — yalnız operatora «haradan gəlib» demək üçün.</summary>
    public string? CreatedOn { get; }

    public override string ToString() => "InstallBundleContent(gizli)";
}

public class InstallBundleFormatException : Exception
{
    public InstallBundleFormatException(string message) : base(message) { }
}

public sealed class InstallBundleWrongCodeException : Exception
{
    public InstallBundleWrongCodeException() : base("Kod bu paketi açmır.") { }
}
