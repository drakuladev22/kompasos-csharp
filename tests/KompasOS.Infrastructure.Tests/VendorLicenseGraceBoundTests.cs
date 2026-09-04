using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Infrastructure.Security;
using KompasOS.Infrastructure.Vendor;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Y-39 — offline grace-in BİTMƏ HƏDDİ.
///
/// <para>
/// Qüsur: <c>MTlsVendorLicenseClient</c> hər şəbəkə xətasında <c>Grace</c> qaytarırdı və
/// «nə vaxtdan bəri əlçatmazdır» heç yerdə saxlanılmırdı. Vendor API əbədi əlçatmaz olsa
/// (DNS bloku) tətbiq SONSUZ Grace-də işləyirdi — lisenziya tətbiqi faktiki söndürülürdü.
/// </para>
///
/// <para>
/// Bu testlər sayğacın davamlılığını, saat manipulyasiyasına davamlılığını və həddin
/// <c>system_limits</c>-dən sıxılmış oxunuşunu kilidləyir.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class VendorLicenseGraceBoundTests : IDisposable
{
    private readonly string _dir;

    public VendorLicenseGraceBoundTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "kompasos-license-state", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private EncryptedLicenseStateStore NewStore(string? fileName = null) =>
        new(new SecretCipher(Path.Combine(_dir, "test.key")),
            NullLogger<EncryptedLicenseStateStore>.Instance,
            Path.Combine(_dir, fileName ?? "license-state.dat"));

    // ───────────────────────── sayğac ─────────────────────────

    [Fact]
    public async Task The_first_unreachable_call_anchors_the_grace_window()
    {
        using var store = NewStore();
        var tenant = Guid.NewGuid();
        var t0 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

        var first = await store.RecordUnreachableAsync(tenant, t0);
        var later = await store.RecordUnreachableAsync(tenant, t0.AddHours(30));

        Assert.Equal(t0, first.FirstUnreachableUtc);
        // Lövbər İRƏLİ SÜRÜŞMÜR — əks halda hər cəhd grace-i sıfırlayar və hədd heç vaxt dolmazdı.
        Assert.Equal(t0, later.FirstUnreachableUtc);
        Assert.Equal(2, later.ConsecutiveFailures);
        Assert.Equal(TimeSpan.FromHours(30), later.OfflineFor(t0.AddHours(30)));
    }

    [Fact]
    public async Task A_successful_call_resets_the_window()
    {
        using var store = NewStore();
        var tenant = Guid.NewGuid();
        var t0 = DateTimeOffset.UtcNow;

        await store.RecordUnreachableAsync(tenant, t0);
        var after = await store.RecordSuccessAsync(tenant, t0.AddMinutes(5));

        Assert.Null(after.FirstUnreachableUtc);
        Assert.Equal(0, after.ConsecutiveFailures);
        Assert.Equal(TimeSpan.Zero, after.OfflineFor(t0.AddDays(30)));
    }

    [Fact]
    public async Task The_window_survives_a_restart()
    {
        var tenant = Guid.NewGuid();
        var t0 = new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

        using (var first = NewStore())
            await first.RecordUnreachableAsync(tenant, t0);

        // Yeni nüsxə = proses restartı. Vəziyyət RAM-da olsaydı, tətbiqi yenidən başlatmaq
        // grace-i sıfırlamağın hazır resepti olardı.
        using var second = NewStore();
        var state = await second.ReadAsync(tenant);
        Assert.Equal(t0, state.FirstUnreachableUtc);
    }

    [Fact]
    public async Task Moving_the_clock_backwards_does_not_extend_the_window()
    {
        using var store = NewStore();
        var tenant = Guid.NewGuid();
        var t0 = new DateTimeOffset(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

        await store.RecordUnreachableAsync(tenant, t0);
        var rolledBack = await store.RecordUnreachableAsync(tenant, t0.AddDays(-10));

        Assert.Equal(t0, rolledBack.FirstUnreachableUtc);
        // Mənfi müddət sıfıra sıxılır — «mənfi offline» hesablamanı sükutla Grace-ə çevirərdi.
        Assert.Equal(TimeSpan.Zero, rolledBack.OfflineFor(t0.AddDays(-10)));
    }

    [Fact]
    public async Task Tenants_do_not_share_a_window()
    {
        using var store = NewStore();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var t0 = DateTimeOffset.UtcNow;

        await store.RecordUnreachableAsync(a, t0);

        Assert.Null((await store.ReadAsync(b)).FirstUnreachableUtc);
        Assert.NotNull((await store.ReadAsync(a)).FirstUnreachableUtc);
    }

    [Fact]
    public async Task The_state_file_is_not_readable_plaintext()
    {
        using var store = NewStore();
        var tenant = Guid.NewGuid();
        await store.RecordUnreachableAsync(tenant, DateTimeOffset.UtcNow);

        var raw = await File.ReadAllTextAsync(Path.Combine(_dir, "license-state.dat"));

        // Açıq JSON olsaydı istifadəçi lövbəri notepad-lə irəli çəkib grace-i uzada bilərdi.
        Assert.DoesNotContain("FirstUnreachableUtc", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(tenant.ToString("D"), raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_tampered_state_file_is_rejected_not_trusted()
    {
        var path = Path.Combine(_dir, "license-state.dat");
        using var store = NewStore();
        var tenant = Guid.NewGuid();
        await store.RecordUnreachableAsync(tenant, DateTimeOffset.UtcNow);

        await File.WriteAllTextAsync(path, "əl gəzdirilmiş məzmun");

        // Deşifrə alınmır → vəziyyət etibarsızdır və sıfırdan qurulur (səbəb loglanır).
        // Vacib olan: pozulmuş fayl SAXTA lövbər kimi QƏBUL EDİLMİR.
        var state = await store.ReadAsync(tenant);
        Assert.Null(state.FirstUnreachableUtc);
    }

    // ───────────────────────── hədd (system_limits) ─────────────────────────

    [Fact]
    public async Task The_grace_bound_comes_from_system_limits()
    {
        var grace = await MTlsVendorLicenseClient.ResolveOfflineGraceAsync(
            NullLogger.Instance, new FakeLimits(min: 7, max: 14, wanted: 10), TenantScope.Root, CancellationToken.None);

        Assert.Equal(TimeSpan.FromDays(10), grace);
    }

    [Theory]
    // İstənilən dəyər sərhədlərdən kənardırsa SIXILIR: «99999 gün» praktiki olaraq sonsuz
    // grace, «0» isə ilk kəsintidə tam blokdur.
    [InlineData(99999, 14)]
    [InlineData(1, 7)]
    [InlineData(0, 7)]
    public async Task An_out_of_range_grace_value_is_clamped(int wanted, int expectedDays)
    {
        var grace = await MTlsVendorLicenseClient.ResolveOfflineGraceAsync(
            NullLogger.Instance, new FakeLimits(min: 7, max: 14, wanted: wanted), TenantScope.Root, CancellationToken.None);

        Assert.Equal(TimeSpan.FromDays(expectedDays), grace);
    }

    [Fact]
    public async Task Nonsense_bounds_fall_back_to_the_defaults_instead_of_blocking_everything()
    {
        // min=max=0 → bütün offline sessiyalar dərhal Expired olardı.
        var grace = await MTlsVendorLicenseClient.ResolveOfflineGraceAsync(
            NullLogger.Instance, new FakeLimits(min: 0, max: 0, wanted: 0), TenantScope.Root, CancellationToken.None);

        Assert.True(grace > TimeSpan.Zero);
    }

    private sealed class FakeLimits : ISystemLimits
    {
        private readonly int _min, _max, _wanted;
        public FakeLimits(int min, int max, int wanted) => (_min, _max, _wanted) = (min, max, wanted);

#pragma warning disable CS0618
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default) => new(string.Empty);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) => new(0m);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) => new(false);

        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) => new(key switch
        {
            SystemLimitKey.LicenseMinOfflineGraceDays => _min,
            SystemLimitKey.LicenseMaxOfflineGraceDays => _max,
            SystemLimitKey.LicenseDefaultOfflineGraceDays => _wanted,
            _ => 0,
        });
#pragma warning restore CS0618
    }
}
