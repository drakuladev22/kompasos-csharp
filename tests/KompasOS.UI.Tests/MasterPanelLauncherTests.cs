using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 6 / Y-63 — Master License Panel-in giriş nöqtəsi.
///
/// <para>
/// <b>Nə sınmışdı:</b> panelin 5 ekranı yazılmışdı və DI-da qeydiyyatdaydı, lakin
/// <c>IMasterSession.SignIn</c>-in produksiyada HEÇ BİR çağıranı yox idi — panel isə
/// autentifikasiya olunmamış halda açılmağı (düzgün olaraq) rədd edir. Nəticədə pəncərə
/// heç vaxt açıla bilmirdi. Üstəlik <c>IMasterAuthGuard</c> DI-da boş whitelist-li
/// in-memory stub-a bağlı idi: o, HƏMİŞƏ <c>false</c> qaytarırdı.
/// </para>
///
/// <para>
/// Bu testlər İKİ ADDIMLI icazənin hər qolunu kilidləyir: sertifikat İDDİA edir, vendor
/// bazası TƏSDİQ edir; hər hansı qol sınarsa panel AÇILMIR.
/// </para>
/// </summary>
public class MasterPanelLauncherTests
{
    private static readonly Guid MasterActor = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
    private const string Thumbprint = "AABBCCDDEEFF00112233445566778899AABBCCDDEEFF001122334455667788AA";

    private static MasterPanelLauncher Make(
        IVendorClientCertificate cert, IMasterAuthGuard guard, out FakeMasterSession session)
    {
        session = new FakeMasterSession();
        return new MasterPanelLauncher(cert, guard, session, NullLogger<MasterPanelLauncher>.Instance);
    }

    [Fact]
    public async Task Valid_certificate_of_a_registered_master_signs_in()
    {
        var launcher = Make(
            new FakeCertificate(new VendorClientIdentity(MasterActor, Thumbprint)),
            new FakeGuard(isMaster: true), out var session);

        var access = await launcher.AuthorizeAsync();

        Assert.True(access.IsAuthorized);
        Assert.Equal(MasterActor, session.SignedInActor);
        Assert.Equal(Thumbprint, session.SignedInThumbprint);
    }

    /// <summary>Adi müştəri maşını — sertifikat yoxdur. Bu, XƏTA deyil, normal haldır.</summary>
    [Fact]
    public async Task Missing_certificate_reports_no_certificate_and_does_not_sign_in()
    {
        var launcher = Make(new FakeCertificate(null), new FakeGuard(isMaster: true), out var session);

        var access = await launcher.AuthorizeAsync();

        Assert.Equal(MasterPanelOutcome.NoCertificate, access.Outcome);
        Assert.Null(session.SignedInActor);
    }

    /// <summary>
    /// Sertifikat faylını əldə edən avtomatik Master OLMUR — vendor bazası son sözü deyir.
    /// </summary>
    [Fact]
    public async Task Certificate_alone_is_not_enough_when_actor_is_not_a_master()
    {
        var launcher = Make(
            new FakeCertificate(new VendorClientIdentity(MasterActor, Thumbprint)),
            new FakeGuard(isMaster: false), out var session);

        var access = await launcher.AuthorizeAsync();

        Assert.Equal(MasterPanelOutcome.NotAMasterActor, access.Outcome);
        Assert.Null(session.SignedInActor);
    }

    /// <summary>
    /// FAIL-CLOSED: vendor bazası əlçatmazdırsa panel AÇILMIR. «Baza cavab vermir, deməli
    /// buraxaq» qərarı kill-switch səlahiyyətini şəbəkə kəsintisinə bağlayardı.
    /// </summary>
    [Fact]
    public async Task Unreachable_vendor_database_denies_access()
    {
        var launcher = Make(
            new FakeCertificate(new VendorClientIdentity(MasterActor, Thumbprint)),
            new ThrowingGuard(), out var session);

        var access = await launcher.AuthorizeAsync();

        Assert.Equal(MasterPanelOutcome.Unavailable, access.Outcome);
        Assert.Null(session.SignedInActor);
    }

    /// <summary>
    /// «Sertifikat yoxdur» ilə «sertifikat sınıqdır» AYIRD edilir — ikincisi görünməz
    /// qalsaydı, vendor mühəndisi panelin niyə açılmadığını tapa bilməzdi.
    /// </summary>
    [Fact]
    public async Task Broken_certificate_is_reported_as_unavailable_not_as_missing()
    {
        var launcher = Make(new ThrowingCertificate(), new FakeGuard(isMaster: true), out var session);

        var access = await launcher.AuthorizeAsync();

        Assert.Equal(MasterPanelOutcome.Unavailable, access.Outcome);
        Assert.Contains("sertifikat", access.ReasonAz, StringComparison.OrdinalIgnoreCase);
        Assert.Null(session.SignedInActor);
    }

    /// <summary>Rədd edilən hər halda SƏBƏB mətni olmalıdır — istifadəçi «heç nə olmadı» görməməlidir.</summary>
    [Fact]
    public async Task Every_denial_carries_a_human_readable_reason()
    {
        var cases = new (IVendorClientCertificate Cert, IMasterAuthGuard Guard)[]
        {
            (new FakeCertificate(null), new FakeGuard(true)),
            (new FakeCertificate(new VendorClientIdentity(MasterActor, Thumbprint)), new FakeGuard(false)),
            (new FakeCertificate(new VendorClientIdentity(MasterActor, Thumbprint)), new ThrowingGuard()),
            (new ThrowingCertificate(), new FakeGuard(true)),
        };

        foreach (var (cert, guard) in cases)
        {
            var launcher = Make(cert, guard, out _);
            var access = await launcher.AuthorizeAsync();

            Assert.False(access.IsAuthorized);
            Assert.False(string.IsNullOrWhiteSpace(access.ReasonAz));
        }
    }

    // ─────────────────────────── qoşqular ─────────────────────────── //

    private sealed class FakeCertificate : IVendorClientCertificate
    {
        private readonly VendorClientIdentity? _identity;
        public FakeCertificate(VendorClientIdentity? identity) => _identity = identity;
        public Task<VendorClientIdentity?> ReadAsync(CancellationToken ct = default)
            => Task.FromResult(_identity);
    }

    private sealed class ThrowingCertificate : IVendorClientCertificate
    {
        public Task<VendorClientIdentity?> ReadAsync(CancellationToken ct = default)
            => throw new InvalidOperationException("Vendor sertifikatı oxunmadı: DPAPI wrap-i açılmır.");
    }

    private sealed class FakeGuard : IMasterAuthGuard
    {
        private readonly bool _isMaster;
        public FakeGuard(bool isMaster) => _isMaster = isMaster;
        public Task<bool> IsMasterActorAsync(Guid actorId, CancellationToken ct = default)
            => Task.FromResult(_isMaster);
    }

    private sealed class ThrowingGuard : IMasterAuthGuard
    {
        public Task<bool> IsMasterActorAsync(Guid actorId, CancellationToken ct = default)
            => throw new IOException("vendor DB əlçatmazdır");
    }

    private sealed class FakeMasterSession : IMasterSession
    {
        public Guid? SignedInActor { get; private set; }
        public string? SignedInThumbprint { get; private set; }

        public Guid? MasterActorId => SignedInActor;
        public string? CertificateThumbprint => SignedInThumbprint;
        public bool IsAuthenticated => SignedInActor.HasValue;

        public void SignIn(Guid masterActorId, string certificateThumbprint)
        {
            SignedInActor = masterActorId;
            SignedInThumbprint = certificateThumbprint;
        }

        public void SignOut()
        {
            SignedInActor = null;
            SignedInThumbprint = null;
        }
    }
}
