using System;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Vendor mTLS klient sertifikatından çıxarılmış Master kimliyi.
/// </summary>
/// <param name="ActorId">
/// Sertifikatın <c>CN</c>-indən oxunmuş Master aktor ID-si. <c>vendor.master_actors.id</c>
/// ilə eyni dəyərdir — <see cref="IMasterAuthGuard"/> məhz onu yoxlayır.
/// </param>
/// <param name="Sha256Thumbprint">
/// Sertifikatın SHA-256 thumbprint-i (böyük hərfli hex). UI-də «SHA256:XXXX» kimi göstərilir
/// və audit izində sessiyanı KONKRET sertifikata bağlayır.
/// </param>
public sealed record VendorClientIdentity(Guid ActorId, string Sha256Thumbprint);

/// <summary>
/// FAZA 6 / Y-63 — vendor klient sertifikatını oxuyan port.
///
/// <para>
/// <b>Nə üçün lazım oldu:</b> Master License Panel-in 5 ekranı yazılmışdı, lakin açıla
/// bilmirdi — <see cref="IMasterSession.SignIn"/>-in produksiyada HEÇ BİR çağıranı yox idi.
/// Panel isə qəsdən <c>IMasterSession.IsAuthenticated</c> olmadan açılmır. Yəni çatışmayan
/// halqa məhz sertifikatdan kimliyin çıxarılması idi.
/// </para>
///
/// <para>
/// <b>Niyə port (birbaşa <c>X509Certificate2</c> deyil):</b> sertifikat DPAPI ilə
/// wrap-lanmış PFX-dir və oxunuşu Windows-a bağlıdır. Core qatı platformadan asılı olmamalıdır;
/// həm də test bu portu əvəz edərək «sertifikat var / yoxdur / səhv formatdadır» hallarını
/// canlı sertifikat olmadan yoxlaya bilir.
/// </para>
///
/// <para>
/// <b>Bu port SƏLAHİYYƏT VERMİR</b> — yalnız «sertifikat kimi iddia edir» sualına cavab verir.
/// Həmin iddianın doğruluğu <see cref="IMasterAuthGuard"/> tərəfindən vendor DB-də yoxlanılır.
/// İki addımın ayrı saxlanması qəsdəndir: sertifikat faylını əldə edən biri avtomatik Master
/// olmur — aktor vendor tərəfdə də qeydiyyatda olmalı və ləğv edilməmiş olmalıdır.
/// </para>
/// </summary>
public interface IVendorClientCertificate
{
    /// <summary>
    /// Sertifikatı oxuyur. Sertifikat YOXDURSA <c>null</c> qaytarır (bu, adi müştəri
    /// maşınında normal haldır — vendor sertifikatı yalnız vendor iş stansiyasında olur).
    /// Sertifikat VAR, lakin oxuna bilmirsə (zədəli, DPAPI açılmır, CN GUID deyil)
    /// <see cref="InvalidOperationException"/> atılır — sükutla <c>null</c> qaytarmaq
    /// «sertifikat yoxdur» ilə «sertifikat sınıqdır» hallarını qarışdırardı və vendor
    /// mühəndisi problemi tapa bilməzdi.
    /// </summary>
    Task<VendorClientIdentity?> ReadAsync(CancellationToken cancellationToken = default);
}
