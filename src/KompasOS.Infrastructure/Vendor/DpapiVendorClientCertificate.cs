using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// FAZA 6 / Y-63 — <see cref="IVendorClientCertificate"/>-in DPAPI implementasiyası.
///
/// <para>
/// Sertifikat <see cref="MTlsVendorLicenseClient"/>-in istifadə etdiyi EYNİ fayldadır
/// (<c>%ProgramData%\KompasOS\vendor-client.pfx</c>, DPAPI <c>LocalMachine</c> wrap-ində).
/// İki ayrı fayl saxlasaydıq, biri yenilənəndə digəri köhnə qalar və «lisenziya işləyir,
/// panel açılmır» kimi izahı çətin hal yaranardı.
/// </para>
///
/// <para>
/// <b>Aktor ID-si CN-dən oxunur.</b> Vendor sertifikatı <c>CN=&lt;master actor uuid&gt;</c>
/// formatında verilir; başqa yer (SAN, xüsusi OID) seçsəydik, sertifikat verən skript ilə
/// oxuyan kod arasında sənədləşməmiş razılaşma yaranardı. CN həm <c>openssl x509 -subject</c>
/// ilə göz ilə yoxlanan, həm də hər sertifikat alətində mövcud olan sahədir.
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DpapiVendorClientCertificate : IVendorClientCertificate
{
    private readonly ILogger<DpapiVendorClientCertificate> _log;
    private readonly string _path;

    public DpapiVendorClientCertificate(ILogger<DpapiVendorClientCertificate> log, string? path = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "KompasOS",
            MTlsVendorLicenseClient.CertificateFileName);
    }

    public Task<VendorClientIdentity?> ReadAsync(CancellationToken cancellationToken = default)
    {
        // Sertifikat yoxdursa bu, ADİ müştəri maşınıdır — xəta deyil.
        if (!File.Exists(_path)) return Task.FromResult<VendorClientIdentity?>(null);

        byte[] pfxBytes;
        try
        {
            var wrapped = File.ReadAllBytes(_path);
            pfxBytes = ProtectedData.Unprotect(wrapped, optionalEntropy: null, scope: DataProtectionScope.LocalMachine);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            // Sükutla `null` QAYTARMIRIQ: «sertifikat yoxdur» ilə «sertifikat açılmır»
            // tamamilə fərqli problemlərdir və ikincisi görünməz qalsaydı, vendor mühəndisi
            // panelin niyə açılmadığını tapa bilməzdi.
            throw new InvalidOperationException(
                $"Vendor sertifikatı oxunmadı: {_path}. DPAPI wrap-i bu MAŞINDA yaradılmalıdır "
                + "(LocalMachine scope) — başqa maşından kopyalanmış fayl açılmır.", ex);
        }

        using var cert = new X509Certificate2(
            pfxBytes,
            password: (string?)null,
            keyStorageFlags: X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.MachineKeySet);

        var cn = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        if (!Guid.TryParse(cn, out var actorId))
            throw new InvalidOperationException(
                $"Vendor sertifikatının CN-i Master aktor UUID-si deyil: «{cn}». "
                + "Sertifikat `CN=<master actor uuid>` ilə verilməlidir.");

        var thumbprint = MTlsVendorLicenseClient.ComputeSha256Thumbprint(cert);
        _log.LogInformation("VENDOR_CERT_READ actor={Actor} thumbprint={Thumb}", actorId, thumbprint);

        return Task.FromResult<VendorClientIdentity?>(new VendorClientIdentity(actorId, thumbprint));
    }
}
