using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>Master paneli açma cəhdinin nəticəsi.</summary>
public enum MasterPanelOutcome
{
    /// <summary>Sertifikat doğrulandı, sessiya quruldu — panel açıla bilər.</summary>
    Authorized = 0,

    /// <summary>Bu maşında vendor sertifikatı yoxdur (adi müştəri PC-si).</summary>
    NoCertificate = 1,

    /// <summary>Sertifikat var, lakin aktor vendor bazasında Master deyil (və ya ləğv edilib).</summary>
    NotAMasterActor = 2,

    /// <summary>Sertifikat və ya vendor bazası oxuna bilmədi — səbəb <see cref="MasterPanelAccess.ReasonAz"/>-dədir.</summary>
    Unavailable = 3,
}

public sealed record MasterPanelAccess(MasterPanelOutcome Outcome, string ReasonAz)
{
    public bool IsAuthorized => Outcome == MasterPanelOutcome.Authorized;
}

/// <summary>
/// FAZA 6 / Y-63 — Master License Panel-in ÇATIŞMAYAN halqası.
///
/// <para>
/// <b>Nə sınmışdı:</b> panelin 5 ekranı (host pəncərəsi, kirayəçi abunələri, vendor
/// telemetriyası, kill-switch sihirbazı, yayım) tam yazılmışdı və DI-da qeydiyyatdan
/// keçirdi, LAKİN <see cref="IMasterSession.SignIn"/>-in produksiyada heç bir çağıranı yox
/// idi. Panel isə (düzgün olaraq) autentifikasiya olunmamış halda açılmağı rədd edir —
/// nəticədə pəncərə heç vaxt açıla bilmirdi.
/// </para>
///
/// <para>
/// <b>Niyə menyu elementi DEYİL.</b> Panel qəsdən tenant shell-inin XARİCİNDƏDİR: müştəri
/// kassa PC-sində «Master Panel» adlı bir bənd görünməməlidir — nə aktiv, nə sönük. Görünən
/// bənd özü də informasiyadır («deməli belə bir panel var»). Ona görə giriş nöqtəsi
/// <c>--master</c> əmr sətri açarıdır: vendor iş stansiyasında proqram onunla başladılır,
/// müştəri maşınında isə belə bir səth ümumiyyətlə mövcud deyil.
/// </para>
///
/// <para>
/// <b>İKİ ADDIMLI icazə (qəsdən):</b>
/// <list type="number">
/// <item><see cref="IVendorClientCertificate"/> — sertifikat KİM olduğunu İDDİA edir.</item>
/// <item><see cref="IMasterAuthGuard"/> — vendor bazası həmin iddianı TƏSDİQ edir
///       (aktor qeydiyyatdadır, ləğv edilməyib, aktiv sertifikatı var).</item>
/// </list>
/// Yalnız birincisi olsaydı, sertifikat faylını əldə edən hər kəs Master olardı; yalnız
/// ikincisi olsaydı, aktor ID-sini haradan götürəcəyimiz məlum olmazdı.
/// </para>
/// </summary>
public interface IMasterPanelLauncher
{
    /// <summary>
    /// Sertifikatı oxuyur, vendor bazasında təsdiqləyir və uğurlu halda
    /// <see cref="IMasterSession"/>-i qurur. Pəncərəni AÇMIR — açılış qərarı çağırandadır
    /// (test host-unda pəncərə yaratmaq mümkün deyil).
    /// </summary>
    Task<MasterPanelAccess> AuthorizeAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IMasterPanelLauncher"/>
public sealed class MasterPanelLauncher : IMasterPanelLauncher
{
    private readonly IVendorClientCertificate _certificate;
    private readonly IMasterAuthGuard _guard;
    private readonly IMasterSession _session;
    private readonly ILogger<MasterPanelLauncher> _log;

    public MasterPanelLauncher(
        IVendorClientCertificate certificate,
        IMasterAuthGuard guard,
        IMasterSession session,
        ILogger<MasterPanelLauncher> log)
    {
        _certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<MasterPanelAccess> AuthorizeAsync(CancellationToken cancellationToken = default)
    {
        VendorClientIdentity? identity;
        try
        {
            identity = await _certificate.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "MASTER_PANEL_CERT_UNREADABLE");
            return new MasterPanelAccess(MasterPanelOutcome.Unavailable,
                $"Vendor sertifikatı oxunmadı: {ex.Message}");
        }

        if (identity is null)
        {
            _log.LogInformation("MASTER_PANEL_NO_CERT — bu maşında vendor sertifikatı yoxdur.");
            return new MasterPanelAccess(MasterPanelOutcome.NoCertificate,
                "Bu maşında vendor sertifikatı yoxdur — Master panel yalnız vendor iş stansiyasında açılır.");
        }

        bool isMaster;
        try
        {
            isMaster = await _guard.IsMasterActorAsync(identity.ActorId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // FAIL-CLOSED: vendor bazası əlçatmazdırsa panel AÇILMIR. «Baza cavab vermir,
            // deməli buraxaq» qərarı kill-switch səlahiyyətini şəbəkə kəsintisinə bağlayardı.
            _log.LogError(ex, "MASTER_PANEL_GUARD_UNAVAILABLE actor={Actor}", identity.ActorId);
            return new MasterPanelAccess(MasterPanelOutcome.Unavailable,
                "Vendor bazası əlçatmazdır — Master səlahiyyəti təsdiqlənə bilmədi, panel açılmadı.");
        }

        if (!isMaster)
        {
            _log.LogWarning("MASTER_PANEL_DENIED actor={Actor} thumbprint={Thumb}",
                identity.ActorId, identity.Sha256Thumbprint);
            return new MasterPanelAccess(MasterPanelOutcome.NotAMasterActor,
                "Bu sertifikat Master aktoruna aid deyil (və ya ləğv edilib).");
        }

        _session.SignIn(identity.ActorId, identity.Sha256Thumbprint);
        _log.LogInformation("MASTER_PANEL_AUTHORIZED actor={Actor}", identity.ActorId);
        return new MasterPanelAccess(MasterPanelOutcome.Authorized, "Master sessiyası quruldu.");
    }
}
