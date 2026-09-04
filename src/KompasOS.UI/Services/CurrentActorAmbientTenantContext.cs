using System;
using KompasOS.Core.Interfaces;

namespace KompasOS.UI.Services;

/// <summary>
/// <see cref="IAmbientTenantContext"/>-in WPF adapteri — sessiyanı
/// <see cref="ICurrentActorContext"/>-dən oxuyur.
///
/// <para>
/// <b>Niyə adapter lazımdır:</b> <see cref="ICurrentActorContext"/> <c>KompasOS.UI</c>-dədir və
/// Infrastructure ondan asılı OLA BİLMƏZ (qat sırası: UI → Infrastructure → Core). Port Core-da
/// elan edilib, tərcümə isə buradadır — beləliklə <c>EvidenceUploadDrainService</c> kimi
/// arxa-fon xidmətləri UI tipinə toxunmadan aktiv tenant-i görür.
/// </para>
///
/// <para>
/// <b>Üç hal QƏSDƏN ayrılır</b> — hər birinin operator addımı fərqlidir və ümumi «tenant yoxdur»
/// mesajı onları gizlədərdi: (1) login olunmayıb, (2) sessiya Root cross-tenant rejimindədir,
/// (3) scope boş tenant ID daşıyır (dev bootstrap).
/// </para>
/// </summary>
public sealed class CurrentActorAmbientTenantContext : IAmbientTenantContext
{
    private readonly ICurrentActorContext _actor;

    public CurrentActorAmbientTenantContext(ICurrentActorContext actor) => _actor = actor;

    /// <para>
    /// <b>Y-21 — sessiya BİR atomik surətlə oxunur.</b> Əvvəl <c>IsAuthenticated</c> və
    /// <c>CurrentScope</c> İKİ AYRI oxunuş idi və bu getter arxa fon drain sapından
    /// (<c>EvidenceUploadDrainService</c>) çağırılır. İki oxunuşun arasına <c>SignOut()</c>
    /// düşsəydi, <c>IsAuthenticated</c> hələ <c>true</c> görünür, <c>CurrentScope</c> isə
    /// artıq NÖVBƏTİ (fantom) tenant olurdu → mövcud olmayan şirkət üçün DriveScope qurulub
    /// keşdə əbədi qalırdı, üstəlik açıq SQLite bağlantısı ilə.
    /// </para>
    public AmbientTenant? Current
    {
        get
        {
            var session = _actor.Snapshot;
            if (!session.IsAuthenticated) return null;

            var scope = session.Scope;
            // Root scope-da tenant_id NULL-dır və `TenantId` oxunuşu mənasızdır: sübut şəkli
            // HƏMİŞƏ bir tenant-in Drive hesabına gedir, cross-tenant yükləmə faylı SƏHV hesaba
            // yazardı və `fines` sətrindəki istinad işləməz hala düşərdi.
            if (scope.IsRoot) return null;
            if (scope.TenantId == Guid.Empty) return null;

            return new AmbientTenant(scope, scope.TenantId);
        }
    }

    public string UnavailableReasonAz
    {
        get
        {
            // Səbəb mətni də EYNİ surətdən çıxarılır — əks halda «tenant yoxdur» deyib
            // «səbəb yoxdur» qaytara bilərdik (iki fərqli ana aid iki cavab).
            var session = _actor.Snapshot;
            if (!session.IsAuthenticated)
                return "Sessiya açılmayıb — istifadəçi hələ daxil olmayıb.";

            var scope = session.Scope;
            if (scope.IsRoot)
                return "Sessiya Root (cross-tenant) rejimindədir — Drive yükləmələri yalnız " +
                       "konkret şirkət kontekstində aparılır.";
            if (scope.TenantId == Guid.Empty)
                return "Sessiyanın şirkət (tenant) ID-si təyin edilməyib.";

            return string.Empty;
        }
    }
}
