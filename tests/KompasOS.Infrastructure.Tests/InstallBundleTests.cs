using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Security;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Quraşdırma paketi + sirr açarının köçürülməsi + yeni-pepper qapısı (2026-09-28).
///
/// <para>
/// <b>Niyə:</b> hər kompüter öz pepper-ini və öz sirr açarını yaradırdı — ikinci kompüterdə birincinin
/// parolları yoxlanmırdı, bazadakı şifrəli sirlər (üz etalonu, Telegram, SMTP, Drive, 1C) açılmırdı,
/// üz nəzarəti isə sükutla sönürdü. Paket kompüterləri eyni açarlara gətirir; açar bazaya düşmür.
/// </para>
/// </summary>
// Sirr açarı DPAPI-yə söykənir (SecretCipher) — DriveStorageTests ilə eyni işarə.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class InstallBundleTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kompasos-bundle-" + Guid.NewGuid().ToString("N"));
    private static readonly Guid Tenant = Guid.Parse("e3209df2-7ca9-4be2-aea0-fabde4459474");
    private const string Dsn = "postgresql://postgres.abc:Gizli-Parol-77@db.example.com:5432/postgres";

    public InstallBundleTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static InstallBundleContent Content(byte[]? key = null) =>
        new(Dsn, Tenant, "pepper-A", "", key ?? RandomNumberGenerator.GetBytes(32));

    // ─────────────── format ───────────────

    [Fact]
    public void A_sealed_bundle_opens_with_its_code_and_keeps_every_value()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var code = InstallBundle.GenerateCode();

        var opened = InstallBundle.Open(InstallBundle.Seal(Content(key), code, DateTimeOffset.UtcNow, "PC-1"), code);

        Assert.Equal(Dsn, opened.PostgresDsn);
        Assert.Equal(Tenant, opened.TenantId);
        Assert.Equal("pepper-A", opened.HashPepper);
        Assert.Equal(string.Empty, opened.HashPepperPrevious);   // null ilə "" fərqi qorunur
        Assert.Equal(key, opened.SecretKey);
        Assert.Equal("PC-1", opened.CreatedOn);
    }

    [Fact]
    public void The_code_is_twenty_readable_characters_and_forgives_case_and_dashes()
    {
        var code = InstallBundle.GenerateCode();
        Assert.Matches("^[A-Z2-9]{4}(-[A-Z2-9]{4}){4}$", code);
        Assert.DoesNotContain(code, c => "0O1IL".Contains(c));

        var bundle = InstallBundle.Seal(Content(), code, DateTimeOffset.UtcNow, "PC-1");
        Assert.Equal(Tenant, InstallBundle.Open(bundle, code.Replace("-", " ").ToLowerInvariant()).TenantId);
    }

    [Fact]
    public void A_wrong_code_does_not_open_the_bundle()
    {
        var bundle = InstallBundle.Seal(Content(), InstallBundle.GenerateCode(), DateTimeOffset.UtcNow, "PC-1");

        Assert.Throws<InstallBundleWrongCodeException>(() => InstallBundle.Open(bundle, InstallBundle.GenerateCode()));
    }

    [Fact]
    public void Nothing_secret_is_readable_in_the_file()
    {
        var bundle = InstallBundle.Seal(Content(), InstallBundle.GenerateCode(), DateTimeOffset.UtcNow, "PC-1");
        var text = Encoding.UTF8.GetString(bundle);

        Assert.DoesNotContain("Gizli-Parol-77", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pepper-A", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pepper-A", Content().ToString(), StringComparison.Ordinal);
    }

    /// <summary>Başlıq AES-GCM-in AAD-idir — dəyişdirilmiş başlıqla paket açılmır.</summary>
    [Fact]
    public void A_tampered_header_is_rejected()
    {
        var code = InstallBundle.GenerateCode();
        var text = Encoding.UTF8.GetString(InstallBundle.Seal(Content(), code, DateTimeOffset.UtcNow, "PC-1"));

        var tampered = Encoding.UTF8.GetBytes(text.Replace("\"createdOn\":\"PC-1\"", "\"createdOn\":\"PC-X\"", StringComparison.Ordinal));

        Assert.Throws<InstallBundleWrongCodeException>(() => InstallBundle.Open(tampered, code));
    }

    /// <summary>KDF-i zəiflədən başlıq Argon2-yə çatmadan rədd edilir.</summary>
    [Fact]
    public void A_weakened_kdf_is_refused()
    {
        var code = InstallBundle.GenerateCode();
        var text = Encoding.UTF8.GetString(InstallBundle.Seal(Content(), code, DateTimeOffset.UtcNow, "PC-1"));

        var weak = Encoding.UTF8.GetBytes(text.Replace("\"memoryKiB\":65536", "\"memoryKiB\":8", StringComparison.Ordinal));

        Assert.Throws<InstallBundleFormatException>(() => InstallBundle.Open(weak, code));
    }

    [Fact]
    public void A_file_that_is_not_a_bundle_is_named_as_such()
    {
        var ex = Assert.Throws<InstallBundleFormatException>(() =>
            InstallBundle.Open(Encoding.UTF8.GetBytes("salam dünya"), InstallBundle.GenerateCode()));
        Assert.Contains("quraşdırma paketi deyil", ex.Message, StringComparison.Ordinal);
    }

    // ─────────────── sirr açarının köçürülməsi ───────────────

    [Fact]
    public void An_installed_key_decrypts_secrets_written_on_the_other_computer()
    {
        var pc1 = new SecretCipher(Path.Combine(_dir, "pc1.key"));
        var pc2 = new SecretCipher(Path.Combine(_dir, "pc2.key"));
        var telegramToken = pc1.Encrypt("bot-token-123");

        Assert.Equal(SecretKeyInstallOutcome.Installed, pc2.InstallKey(pc1.ExportKey()));

        Assert.Equal("bot-token-123", pc2.Decrypt(telegramToken));
        Assert.Equal(SecretKeyInstallOutcome.AlreadyInstalled, pc2.InstallKey(pc1.ExportKey()));
    }

    /// <summary>
    /// Fərqli köhnə açar SİLİNMİR — bu kompüterin köhnə açarla yazdığı yerli məlumat (sübut növbəsi)
    /// və sirlər oxunmaz qalmasın. Şifrələmə isə yeni açarladır.
    /// </summary>
    [Fact]
    public void A_replaced_key_is_kept_for_reading_old_secrets()
    {
        var pc1 = new SecretCipher(Path.Combine(_dir, "a.key"));
        var pc2 = new SecretCipher(Path.Combine(_dir, "b.key"));
        var writtenWithOldKey = pc2.Encrypt("köhnə sirr");
        var oldBlob = pc2.EncryptBytes(new byte[] { 1, 2, 3 }, "evidence_upload:1");

        Assert.Equal(SecretKeyInstallOutcome.ReplacedPreviousKept, pc2.InstallKey(pc1.ExportKey()));

        Assert.Equal("köhnə sirr", pc2.Decrypt(writtenWithOldKey));
        Assert.Equal(new byte[] { 1, 2, 3 }, pc2.DecryptBytes(oldBlob, "evidence_upload:1"));
        Assert.Equal("yeni", pc1.Decrypt(pc2.Encrypt("yeni")));
        Assert.Single(Directory.GetFiles(_dir, "b.key.retired-*"));
    }

    // ─────────────── onboarding: paket və yeni-pepper qapısı ───────────────

    private OnboardingConfigService Service(string name, out ConfigManager mgr, out SecretCipher cipher,
        Func<string, Guid?, CancellationToken, Task<bool>>? credentials = null)
    {
        mgr = new ConfigManager(Path.Combine(_dir, name + ".config"), "legacy", Path.Combine(_dir, name + ".cfgkey"));
        cipher = new SecretCipher(Path.Combine(_dir, name + ".secret.key"));
        return new OnboardingConfigService(mgr, cipher: cipher, existingCredentials: credentials);
    }

    /// <summary>İki kompüter: birincidə paket yaradılır, ikinci onu qəbul edir — açarlar EYNİ olur.</summary>
    [Fact]
    public async Task A_second_computer_set_up_from_a_bundle_shares_the_same_keys()
    {
        var pc1 = Service("pc1", out var cfg1, out var cipher1);
        await pc1.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn, TenantId: Tenant));
        var faceSecret = cipher1.Encrypt("üz-etalonu");
        var code = InstallBundle.GenerateCode();
        var bundle = await pc1.CreateInstallBundleAsync(code);

        var pc2 = Service("pc2", out var cfg2, out var cipher2, credentials: (_, _, _) => Task.FromResult(true));
        var r = await pc2.ApplyInstallBundleAsync(bundle, code);

        Assert.True(r.Saved, r.MessageAz);
        var a = (await cfg1.LoadAsync())!;
        var b = (await cfg2.LoadAsync())!;
        Assert.Equal(a.HashPepper, b.HashPepper);
        Assert.Equal(a.HashPepperPrevious, b.HashPepperPrevious);
        Assert.Equal(Dsn, b.PostgresDsn);
        Assert.Equal(Tenant, b.TenantId);
        Assert.Equal("üz-etalonu", cipher2.Decrypt(faceSecret));
        Assert.DoesNotContain(r.Details, d => d.Contains(a.HashPepper!, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_wrong_code_is_an_answer_not_a_crash_and_writes_nothing()
    {
        var pc1 = Service("pc1", out _, out _);
        await pc1.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn, TenantId: Tenant));
        var bundle = await pc1.CreateInstallBundleAsync(InstallBundle.GenerateCode());

        var pc2 = Service("pc2", out var cfg2, out _);
        var r = await pc2.ApplyInstallBundleAsync(bundle, InstallBundle.GenerateCode());

        Assert.False(r.Saved);
        Assert.Contains("Kod bu paketi açmır", r.MessageAz, StringComparison.Ordinal);
        Assert.False(cfg2.Exists);
    }

    /// <summary>
    /// ƏSAS QAPI: şirkətin hesabları var, bu kompüterdə pepper yoxdur → yeni pepper YARADILMIR və
    /// config yazılmır. Əvvəl yaradılırdı və bütün girişlər sükutla sınırdı.
    /// </summary>
    [Fact]
    public async Task A_new_pepper_is_refused_when_the_company_already_has_accounts()
    {
        var svc = Service("pc2", out var cfg, out _, credentials: (_, _, _) => Task.FromResult(true));

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn, TenantId: Tenant));

        Assert.False(r.Saved);
        Assert.False(r.PepperGenerated);
        Assert.Contains("Quraşdırma paketi", r.MessageAz, StringComparison.Ordinal);
        Assert.False(cfg.Exists);
    }

    [Fact]
    public async Task A_fresh_company_still_gets_a_new_pepper()
    {
        var svc = Service("pc1", out _, out _, credentials: (_, _, _) => Task.FromResult(false));

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn, TenantId: Tenant));

        Assert.True(r.Saved);
        Assert.True(r.PepperGenerated);
    }

    /// <summary>Hesabları yoxlaya bilmədiksə pepper yaradılmır — geri qaytarıla bilməyən addım.</summary>
    [Fact]
    public async Task When_accounts_cannot_be_checked_no_pepper_is_created()
    {
        var svc = Service("pc2", out var cfg, out _,
            credentials: (_, _, _) => Task.FromException<bool>(new TimeoutException("baza cavab vermir")));

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn, TenantId: Tenant));

        Assert.False(r.Saved);
        Assert.False(cfg.Exists);
    }

    [Fact]
    public async Task The_emergency_flag_creates_a_pepper_on_purpose()
    {
        var svc = Service("pc2", out _, out _, credentials: (_, _, _) => Task.FromResult(true));

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn, TenantId: Tenant, ForceNewPepper: true));

        Assert.True(r.Saved);
        Assert.True(r.PepperGenerated);
    }

    /// <summary>Mövcud pepper-i olan kompüter DSN-i yeniləyəndə qapı ümumiyyətlə soruşulmur.</summary>
    [Fact]
    public async Task A_computer_that_already_has_a_pepper_is_not_asked()
    {
        var calls = 0;
        var svc = Service("pc1", out _, out _, credentials: (_, _, _) => { calls++; return Task.FromResult(true); });
        await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn, TenantId: Tenant, ForceNewPepper: true));
        calls = 0;

        var r = await svc.ApplyAsync(new OnboardingRequest(PostgresDsn: Dsn + "?x=1"));

        Assert.True(r.Saved);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void The_account_check_looks_only_at_the_company_and_real_credentials()
    {
        Assert.Contains("(@t::uuid IS NULL OR tenant_id = @t)", OnboardingConfigService.HasCredentialsSql, StringComparison.Ordinal);
        Assert.Contains("password_hash IS NOT NULL OR pin_hash IS NOT NULL", OnboardingConfigService.HasCredentialsSql, StringComparison.Ordinal);
    }

    [Fact]
    public void The_onboarding_request_never_prints_the_dsn()
    {
        var text = new OnboardingRequest(PostgresDsn: Dsn, SecretKey: new byte[32]).ToString();
        Assert.DoesNotContain("Gizli-Parol-77", text, StringComparison.Ordinal);
    }
}
