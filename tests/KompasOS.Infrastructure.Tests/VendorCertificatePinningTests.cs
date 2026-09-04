using System;
using KompasOS.Infrastructure.Vendor;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Y-40 — vendor server sertifikat pinning FAIL-CLOSED olmalıdır.
///
/// <para>
/// Qüsur: <c>VENDOR_SERVER_CERT_PIN</c> env dəyişəni yoxdursa yalnız bir <c>LogWarning</c>
/// yazılır və klient pinning SÖNDÜRÜLMÜŞ halda qurulurdu. Production maşınında dəyişən
/// unudulsa MITM səthi açıq qalır və heç kim görmür (açılış xəbərdarlığı log axınında itir).
/// </para>
///
/// <para>
/// <b>Testlər prosesin env dəyişənlərini dəyişdiyi üçün EYNİ kolleksiyadadır</b> — paralel
/// qaçış bir-birinin dəyişənini silərdi.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
[Collection(nameof(VendorCertificatePinningTests))]
public sealed class VendorCertificatePinningTests : IDisposable
{
    private readonly string? _oldBase;
    private readonly string? _oldPin;
    private readonly string? _oldDisable;

    public VendorCertificatePinningTests()
    {
        _oldBase = Environment.GetEnvironmentVariable(MTlsVendorLicenseClient.ApiBaseEnvVar);
        _oldPin = Environment.GetEnvironmentVariable(MTlsVendorLicenseClient.ServerPinEnvVar);
        _oldDisable = Environment.GetEnvironmentVariable(MTlsVendorLicenseClient.PinDisableEnvVar);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ApiBaseEnvVar, _oldBase);
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ServerPinEnvVar, _oldPin);
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.PinDisableEnvVar, _oldDisable);
    }

    private static MTlsVendorLicenseClient Construct() =>
        new(NullLogger<MTlsVendorLicenseClient>.Instance, new NoopStateStore(), TimeSpan.FromDays(7));

    [Fact]
    public void A_missing_pin_refuses_to_construct_the_client()
    {
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ApiBaseEnvVar, "https://vendor.example.com/");
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ServerPinEnvVar, null);
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.PinDisableEnvVar, null);

        var ex = Assert.Throws<InvalidOperationException>(Construct);

        // Mesaj HƏM səbəbi, HƏM də iki mümkün çıxışı adı ilə deməlidir — «sükutla davam»
        // əvəzinə operator nə edəcəyini bilməlidir.
        Assert.Contains(MTlsVendorLicenseClient.ServerPinEnvVar, ex.Message, StringComparison.Ordinal);
        Assert.Contains(MTlsVendorLicenseClient.PinDisableEnvVar, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_pin_is_treated_the_same_as_a_missing_one()
    {
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ApiBaseEnvVar, "https://vendor.example.com/");
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ServerPinEnvVar, "   ");
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.PinDisableEnvVar, null);

        var ex = Assert.Throws<InvalidOperationException>(Construct);
        // Mesaj YOXLANILIR: pin qapısı keçilib sertifikat faylına çatsaydı istisna tipi eyni
        // olardı və test yanlış səbəbdən keçərdi.
        Assert.Contains(MTlsVendorLicenseClient.ServerPinEnvVar, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wrong_acknowledgement_value_does_not_open_the_door()
    {
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ApiBaseEnvVar, "https://vendor.example.com/");
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ServerPinEnvVar, null);
        // «true»/«1» kimi təsadüfi dəyər KİFAYƏT ETMİR — riskin qəbulu AÇIQ olmalıdır.
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.PinDisableEnvVar, "true");

        var ex = Assert.Throws<InvalidOperationException>(Construct);
        Assert.Contains(MTlsVendorLicenseClient.ServerPinEnvVar, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_explicit_acknowledgement_gets_past_the_pin_gate()
    {
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ApiBaseEnvVar, "https://vendor.example.com/");
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ServerPinEnvVar, null);
        Environment.SetEnvironmentVariable(
            MTlsVendorLicenseClient.PinDisableEnvVar, MTlsVendorLicenseClient.PinDisableAcknowledgement);

        // Pin qapısından KEÇİR, sonra client sertifikatına (pfx) çatır — həmin fayl test
        // maşınında yoxdur. Mesajın PIN-dən DEYİL, sertifikatdan bəhs etməsi qapının
        // keçildiyini sübut edir.
        var ex = Assert.Throws<InvalidOperationException>(Construct);
        Assert.Contains(MTlsVendorLicenseClient.CertificateFileName, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_grace_bound_of_zero_is_refused()
    {
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ApiBaseEnvVar, "https://vendor.example.com/");
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ServerPinEnvVar, "AABB");

        // Sıfır hədd bütün offline halları dərhal Expired edərdi — səhv istiqamətdə «sərt».
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MTlsVendorLicenseClient(
                NullLogger<MTlsVendorLicenseClient>.Instance, new NoopStateStore(), TimeSpan.Zero));
    }

    [Fact]
    public void A_missing_state_store_is_refused()
    {
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ApiBaseEnvVar, "https://vendor.example.com/");
        Environment.SetEnvironmentVariable(MTlsVendorLicenseClient.ServerPinEnvVar, "AABB");

        // Sayğac olmadan grace SONSUZ olardı — məhz Y-39-un qüsuru.
        Assert.Throws<ArgumentNullException>(() =>
            new MTlsVendorLicenseClient(
                NullLogger<MTlsVendorLicenseClient>.Instance, null!, TimeSpan.FromDays(7)));
    }

    private sealed class NoopStateStore : IVendorLicenseStateStore
    {
        public System.Threading.Tasks.Task<VendorLicenseOfflineState> ReadAsync(
            Guid tenantId, System.Threading.CancellationToken ct = default) =>
            System.Threading.Tasks.Task.FromResult(VendorLicenseOfflineState.Empty);

        public System.Threading.Tasks.Task<VendorLicenseOfflineState> RecordSuccessAsync(
            Guid tenantId, DateTimeOffset atUtc, System.Threading.CancellationToken ct = default) =>
            System.Threading.Tasks.Task.FromResult(VendorLicenseOfflineState.Empty);

        public System.Threading.Tasks.Task<VendorLicenseOfflineState> RecordUnreachableAsync(
            Guid tenantId, DateTimeOffset atUtc, System.Threading.CancellationToken ct = default) =>
            System.Threading.Tasks.Task.FromResult(new VendorLicenseOfflineState(null, atUtc, 1));
    }
}
