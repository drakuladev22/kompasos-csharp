using System;

namespace KompasOS.UI.Services;

/// <summary>
/// SPEC bölmə 8 — Master License Panel-ə giriş edən aktorun sessiya kontekstidir.
/// <para>
/// <b>Niyə <see cref="ICurrentActorContext"/>-dən AYRI:</b> tenant Root aktoru ilə Master aktoru
/// MÜQAVILƏN fərqlidir (bax <c>IMasterAuthGuard</c>). Eyni servisdə saxlanılsa Master aktor ID-si
/// təsadüfən tenant scope-lu yoxlamalarda istifadə oluna bilərdi. Ayrı servis mərz-qırılmasını
/// struktur şəkildə təmin edir.
/// </para>
/// </summary>
public interface IMasterSession
{
    /// <summary>Master sertifikatının doğrulandıqdan sonra qazanılan aktor ID-si.</summary>
    Guid? MasterActorId { get; }

    /// <summary>SHA-256 thumbprint (UI-də "SHA256:XXXX" göstərmək üçün).</summary>
    string? CertificateThumbprint { get; }

    /// <summary>mTLS bağlantısı canlı və doğrulanıbdır?</summary>
    bool IsAuthenticated { get; }

    void SignIn(Guid masterActorId, string certificateThumbprint);
    void SignOut();
}

/// <summary>
/// Baseline stub. Real mTLS handshake Infrastructure-də (Wave 5+) qoşulanadək UI Master pəncərəsi
/// yalnız <see cref="IsAuthenticated"/> true-yə qoyulduqdan sonra açıla bilər — açar yeri budur.
/// </summary>
public sealed class InMemoryMasterSession : IMasterSession
{
    public Guid? MasterActorId { get; private set; }
    public string? CertificateThumbprint { get; private set; }
    public bool IsAuthenticated => MasterActorId.HasValue;

    public void SignIn(Guid masterActorId, string certificateThumbprint)
    {
        if (masterActorId == Guid.Empty)
            throw new ArgumentException("Master aktor ID-si boş ola bilməz.", nameof(masterActorId));
        if (string.IsNullOrWhiteSpace(certificateThumbprint))
            throw new ArgumentException("Sertifikat thumbprint-i boş ola bilməz.", nameof(certificateThumbprint));
        MasterActorId = masterActorId;
        CertificateThumbprint = certificateThumbprint;
    }

    public void SignOut()
    {
        MasterActorId = null;
        CertificateThumbprint = null;
    }
}
