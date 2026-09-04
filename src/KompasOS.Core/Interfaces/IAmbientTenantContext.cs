using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>Aktiv sessiyanın tenant konteksti.</summary>
public sealed record AmbientTenant(TenantScope Scope, Guid TenantId);

/// <summary>
/// Arxa-fon xidmətlərinin «hazırda hansı tenant aktivdir?» sualına cavab verən port.
///
/// <para>
/// <b>Niyə Core-da, <c>ICurrentActorContext</c>-i birbaşa istifadə etmək əvəzinə:</b>
/// <c>ICurrentActorContext</c> <c>KompasOS.UI</c>-dədir və Infrastructure ondan asılı OLA
/// BİLMƏZ (qat sırası: UI → Infrastructure → Core). Bu port Core-dadır, adapteri isə UI-da —
/// yəni <c>EvidenceUploadDrainService</c> kimi Infrastructure servisləri sessiyanı UI-ya
/// bağlanmadan oxuya bilir. Konsol host və ya test də öz adapterini verə bilər.
/// </para>
///
/// <para>
/// <b>Niyə «səbəb» sahəsi var:</b> <see cref="Current"/> <c>null</c> qaytaranda arxa-fon
/// xidməti sükutla dayanmamalıdır — jurnalda NİYƏ dayandığı yazılmalıdır. «Login olunmayıb»
/// ilə «bu sessiya Root cross-tenant rejimindədir» tamamilə fərqli hallardır və operatorun
/// görəcəyi addım da fərqlidir.
/// </para>
/// </summary>
public interface IAmbientTenantContext
{
    /// <summary>
    /// Aktiv tenant, yoxdursa <c>null</c>.
    /// <para>
    /// <b>Root (cross-tenant) sessiya da <c>null</c> qaytarır.</b> Sübut şəkli HƏMİŞƏ bir
    /// tenant-in Drive hesabına gedir; Root scope ilə yükləmə faylı SƏHV hesaba yazardı və
    /// <c>fines</c> sətrindəki istinad işləməz hala düşərdi.
    /// </para>
    /// </summary>
    AmbientTenant? Current { get; }

    /// <summary><see cref="Current"/> <c>null</c> olduqda AÇIQ səbəb (Azərbaycanca).</summary>
    string UnavailableReasonAz { get; }
}
