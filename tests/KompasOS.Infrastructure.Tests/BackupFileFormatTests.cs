using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Backup;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Ehtiyat nüsxə faylı (2026-09-27): yazılan fayl şifrə ilə açılır və manifestlə tam uyğun
/// gəlir; səhv şifrə, dəyişdirilmiş bayt, kəsilmiş və ya uzadılmış fayl SÜKUTLA keçmir.
/// </summary>
public sealed class BackupFileFormatTests : IDisposable
{
    private const string Password = "uzun-berpa-sifresi-2026";
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kompasos-backup-tests-" + Guid.NewGuid().ToString("N"));

    public BackupFileFormatTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task A_written_backup_opens_with_the_password_and_matches_its_manifest()
    {
        var (path, _) = await WriteAsync();

        using var key = BackupKeyring.OpenPrivateKey(ReadHeader(path).PrivateKey, Password);
        var check = TenantBackupService.VerifyFile(path, dataKey: null, key);

        Assert.True(check.Verification.IsIntact, string.Join("; ", check.Verification.Problems));
        Assert.Equal(2, check.Verification.TableCount);
        // Ünvan sahəsindəki sətir sonu və cüt dırnaq YAZI sərhədi deyil: 3 + 0 sətir.
        Assert.Equal(3, check.Verification.RowCount);
        Assert.Equal(new FileInfo(path).Length, check.FileSize);
    }

    [Fact]
    public async Task The_wrong_password_does_not_open_the_key()
    {
        var (path, _) = await WriteAsync();

        Assert.Throws<BackupWrongPasswordException>(() => BackupKeyring.OpenPrivateKey(ReadHeader(path).PrivateKey, "sehv-sifre-123456"));
    }

    /// <summary>Başlıqdakı şirkət ID-si dəyişdirilsə, bütün parçalar açılmır (başlıq AAD-dədir).</summary>
    [Fact]
    public async Task Editing_the_readable_header_breaks_decryption()
    {
        var (path, dataKey) = await WriteAsync();
        var bytes = File.ReadAllBytes(path);
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        var at = text.IndexOf(Tenant.ToString("D"), StringComparison.Ordinal);
        bytes[at] = (byte)(bytes[at] == (byte)'1' ? '2' : '1');
        File.WriteAllBytes(path, bytes);

        Assert.Throws<BackupException>(() => TenantBackupService.VerifyFile(path, dataKey, privateKey: null));
    }

    [Fact]
    public async Task A_flipped_byte_in_the_body_is_detected()
    {
        var (path, dataKey) = await WriteAsync();
        var bytes = File.ReadAllBytes(path);
        bytes[^40] ^= 0x5A;
        File.WriteAllBytes(path, bytes);

        Assert.Throws<BackupException>(() => TenantBackupService.VerifyFile(path, dataKey, privateKey: null));
    }

    /// <summary>Kəsilmiş fayl (kopya yarımçıq qalıb) «son parça yoxdur» ilə dayanır.</summary>
    [Fact]
    public async Task A_truncated_file_is_rejected()
    {
        var (path, dataKey) = await WriteAsync();
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, bytes[..^25]);

        Assert.Throws<BackupException>(() => TenantBackupService.VerifyFile(path, dataKey, privateKey: null));
    }

    [Fact]
    public async Task Data_appended_after_the_final_chunk_is_rejected()
    {
        var (path, dataKey) = await WriteAsync();
        await File.AppendAllTextAsync(path, "artiq");

        Assert.Throws<BackupException>(() => TenantBackupService.VerifyFile(path, dataKey, privateKey: null));
    }

    /// <summary>Şifrə dəyişəndə EYNİ gizli açar qalır — yeni şifrə köhnə faylın açarını da açır.</summary>
    [Fact]
    public async Task After_a_password_change_the_new_password_opens_old_files()
    {
        var (path, _) = await WriteAsync();
        var header = ReadHeader(path);
        var reprotected = BackupKeyring.Reprotect(header.PrivateKey, Password, "yeni-berpa-sifresi-2027");

        using var key = BackupKeyring.OpenPrivateKey(reprotected, "yeni-berpa-sifresi-2027");
        Assert.True(TenantBackupService.VerifyFile(path, dataKey: null, key).Verification.IsIntact);
    }

    [Fact]
    public void Keyring_round_trips_the_data_key()
    {
        var (publicKey, privateKey, fingerprint) = BackupKeyring.CreateKeyPair(Password);
        var dataKey = BackupKeyring.NewDataKey();

        var wrapped = BackupKeyring.WrapDataKey(publicKey, dataKey);
        using var rsa = BackupKeyring.OpenPrivateKey(privateKey, Password);

        Assert.Equal(dataKey, BackupKeyring.UnwrapDataKey(rsa, wrapped));
        Assert.StartsWith("sha256:", fingerprint, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_is_not_a_backup_is_rejected_with_a_clear_message()
    {
        var path = Path.Combine(_dir, "bos.kbak");
        File.WriteAllText(path, "bu nüsxə deyil, sadəcə adi mətn faylıdır");

        var ex = Assert.Throws<BackupException>(() => TenantBackupService.VerifyFile(path, new byte[32], privateKey: null));
        Assert.Contains("ehtiyat nüsxəsi deyil", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Pepper nüsxəyə düşür (2026-09-28): konteynerin içində, məlumat açarı ilə şifrəli. Yoxlama
    /// onu tanıyır («manifestdə olmayan yazı» saymır), bərpa isə null/"" fərqini qoruyur.
    /// </summary>
    [Fact]
    public async Task The_pepper_travels_inside_the_encrypted_container()
    {
        var (path, dataKey) = await WriteAsync(new BackupSecrets("pepper-A", ""));

        var check = TenantBackupService.VerifyFile(path, dataKey, privateKey: null);
        Assert.True(check.Verification.IsIntact, string.Join("; ", check.Verification.Problems));
        Assert.Equal(TenantBackupService.SecretsEntry, check.Manifest!.SecretsEntry);

        // Başlıq açıq mətndir — pepper orada OLMAMALIDIR.
        var raw = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Assert.DoesNotContain("pepper-A", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("pepper-A", new BackupSecrets("pepper-A", "").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_backup_without_secrets_still_verifies()
    {
        var (path, dataKey) = await WriteAsync(secrets: null);

        var check = TenantBackupService.VerifyFile(path, dataKey, privateKey: null);
        Assert.True(check.Verification.IsIntact);
        Assert.Null(check.Manifest!.SecretsEntry);
    }

    [Fact]
    public async Task Restore_opens_the_data_key_only_with_the_recovery_password()
    {
        var (path, dataKey) = await WriteAsync();

        Assert.Equal(dataKey, TenantRestoreService.OpenDataKey(path, Password));
        Assert.Throws<BackupWrongPasswordException>(() => TenantRestoreService.OpenDataKey(path, "sehv-sifre-123456"));
    }

    // ─── yazıcı ───

    private async Task<(string Path, byte[] DataKey)> WriteAsync(BackupSecrets? secrets = null)
    {
        var (publicKey, privateKey, fingerprint) = BackupKeyring.CreateKeyPair(Password);
        var dataKey = BackupKeyring.NewDataKey();
        var header = new BackupFileHeader(
            BackupFileHeader.FormatName, Tenant, DateTimeOffset.UtcNow, "Manual", "test", fingerprint,
            // Kiçik parça ölçüsü — fayl bir neçə parçaya bölünsün (parça sərhədi də sınansın).
            ChunkSize: 64,
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(4)),
            Convert.ToBase64String(BackupKeyring.WrapDataKey(publicKey, dataKey)),
            privateKey);

        var path = Path.Combine(_dir, $"test-{Guid.NewGuid():N}.kbak");
        await TenantBackupService.WriteBackupFileAsync(path, header, dataKey,
            (container, _) => Task.FromResult(new List<ManifestTable>
            {
                TenantBackupService.WriteCsvEntry(container, "employees", new[] { "id", "address" },
                    "id,address\n1,\"Nizami 5\nmənzil 3\"\n2,\"\"\"Gənclik\"\" m/s\"\n3,\n"),
                TenantBackupService.WriteCsvEntry(container, "fines", new[] { "id" }, "id\n"),
            }),
            tables => new BackupManifest(BackupManifest.FormatName, 1, Tenant, header.CreatedAtUtc, "test",
                new[] { "00-base-schema.sql" }, tables, new[] { "permission_flags" }),
            CancellationToken.None,
            secrets);
        return (path, dataKey);
    }

    private static BackupFileHeader ReadHeader(string path)
    {
        using var file = File.OpenRead(path);
        return BackupFileFormat.ReadHeader(file).Header;
    }
}
