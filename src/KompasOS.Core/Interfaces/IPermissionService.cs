using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 2 — 64 `can_*` flag-i, 4-pilləli hardlock, strict iyerarxiya.
/// <remarks>
/// <b>Wave 8 B3 refactor:</b> köhnə imzalar [Obsolete] — bütün metodlar
/// <see cref="TenantScope"/> parametrini məcburi qəbul edir; <c>v_effective_permissions</c>
/// və <c>user_permission_overrides</c> sorğularına tenant filter əlavə edilib
/// (bax TENANT_ISOLATION_ANALYSIS §2.2). Default impl-lər köhnə metoda düşür ki,
/// in-memory adapterlər override etməyə məcbur olmasın.
/// </remarks>
/// </summary>
public interface IPermissionService
{
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken cancellationToken = default);

    /// <summary>Tenant-scope-lu HasPermission — Root scope halında istifadəçi cross-tenant
    /// icazə görə bilər (vendor tərəfindən audit); adi scope halında yalnız öz tenant-ında.</summary>
    Task<bool> HasPermissionAsync(TenantScope tenantScope, Guid userId, string permissionKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return HasPermissionAsync(userId, permissionKey, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>
    /// K-14 — bir istifadəçinin FƏRDİ override-larını (GRANT/DENY) oxuyur.
    ///
    /// <para>
    /// <b>Niyə bu metod lazım oldu:</b> UI qatı fərdi icazələri
    /// <c>ICurrentActorContext.SetOverrides</c> ilə saxlayır, LAKİN həmin metodun
    /// produksiyada HEÇ BİR çağıranı yox idi — çünki override dəstini oxuyan port
    /// ümumiyyətlə mövcud deyildi (yalnız tək-tək <see cref="HasPermissionAsync(TenantScope, Guid, string, CancellationToken)"/>
    /// vardı). Nəticədə menyu və route qapıları YALNIZ rol-defoltuna görə qərar verirdi:
    /// fərdi <c>DENY</c> tətbiq olunmurdu, fərdi <c>GRANT</c> isə görünmürdü.
    /// </para>
    ///
    /// <para>
    /// <b>Defolt implementasiya boş dəst qaytarır</b> — in-memory/test adapterləri override
    /// etməyə məcbur deyil. Produksiya adapteri (<c>SupabasePermissionService</c>) bunu
    /// MÜTLƏQ override edir; ayrıca test həmin faktı yoxlayır ki, boş defolt sükutla
    /// produksiyaya sızmasın.
    /// </para>
    /// </summary>
    Task<PermissionOverrideSet> ListOverridesAsync(
        TenantScope tenantScope, Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(PermissionOverrideSet.Empty);

    /// <summary>
    /// BİR istifadəçinin EFFEKTİV icazə dəsti — «bu adam hansı bölmələri görür?»
    /// sualının BAZADAN gələn cavabı.
    ///
    /// <para>
    /// <b>Niyə lazım oldu.</b> UI-ın icazə qərarı iki mənbədən yığılırdı: rol-defoltu
    /// KODDAN (<see cref="PermissionCatalog.DefaultsByRole"/>) və fərdi override BAZADAN.
    /// Yəni əsl matris — <c>position_permissions</c> — heç vaxt oxunmurdu. Operator
    /// vəzifəyə icazə əlavə edəndə (və ya götürəndə) proqram bunu GÖRMÜRDÜ; dəyişiklik
    /// yalnız növbəti buraxılışla, kod yenilənəndə gəlirdi. Bu metod həmin boşluğu
    /// bağlayır: <c>kompasos.v_effective_permissions</c> onsuz da vəzifə matrisini və
    /// override-ları birləşdirir, biz sadəcə onu OXUYURUQ.
    /// </para>
    ///
    /// <para>
    /// <b>Qaytarılan dəyər:</b> verilmiş (<c>is_granted</c>) flag-lər. Boş dəst LEGİTİM
    /// cavabdır — «bu vəzifəyə heç nə verilməyib». <c>null</c> isə BAŞQA şey deməkdir:
    /// «bu adapter sualı cavablandıra bilmir» (yalnız-yaddaş test qoşquları). Çağıran
    /// <c>null</c> halında köhnə davranışa — rol-defoltuna — qayıtmalıdır, çünki test
    /// qoşqusunu produksiya qaydası ilə cəzalandırmaq bütün naviqasiya testlərini
    /// mənasız yerə sındırardı.
    /// </para>
    ///
    /// <para>
    /// <b>Xəta UDULMUR.</b> Produksiya adapteri bağlantı yoxdursa və ya istifadəçi
    /// görünüşdə TAPILMASA istisna atır — çağıran login-i rədd edir. Boş dəst qaytarmaq
    /// «heç bir icazəsi yoxdur» ilə «cavab ala bilmədim»-i eyniləşdirərdi və istifadəçi
    /// səbəbi görünməyən boş proqrama düşərdi.
    /// </para>
    /// </summary>
    Task<IReadOnlySet<Permission>?> ListEffectiveAsync(
        TenantScope tenantScope, Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlySet<Permission>?>(null);

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default);

    Task<bool> CanGrantAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return CanGrantAsync(actorId, targetId, permissionKey, cancellationToken);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default);

    Task GrantPermissionAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return GrantPermissionAsync(actorId, targetId, permissionKey, cancellationToken);
#pragma warning restore CS0618
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default);

    Task RevokePermissionAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
#pragma warning disable CS0618
        return RevokePermissionAsync(actorId, targetId, permissionKey, cancellationToken);
#pragma warning restore CS0618
    }

    /// <summary>
    /// Fərdi override-ı SİLİR — istifadəçi rol defoltuna QAYIDIR (#25).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> həm <c>Grant</c>, həm <c>Revoke</c> upsert-dir — biri
    /// <c>GRANT</c>, digəri <c>DENY</c> sətri yaradır. Sətri SİLƏN, yəni «rol defoltuna
    /// qaytaran» yol ÜMUMİYYƏTLƏ yox idi: bir dəfə fərdi qərar verilən flag əbədi
    /// fərdi qalırdı. Rol defoltu sonradan dəyişsə (məs. yeni icazə əlavə olunsa),
    /// həmin istifadəçi onu HEÇ VAXT almırdı. Domen metodu (<c>Employee.RemoveOverride</c>)
    /// vardı, lakin heç yerdən çağırılmırdı.
    /// </para>
    ///
    /// <para>
    /// <b>Default: DƏSTƏKLƏNMİR.</b> Yalnız-oxu adapterlər sükutla «silindi» deməməlidir —
    /// çağıran icazənin geri qaytarıldığını sanardı.
    /// </para>
    /// </summary>
    Task ResetPermissionToRoleDefaultAsync(
        TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "Bu icazə adapteri override silməyi dəstəkləmir (yalnız-oxu).");
}

/// <summary>
/// Bir istifadəçinin FƏRDİ icazə override-ları — rol-defoltunun ÜZƏRİNDƏ tətbiq olunur.
///
/// <para>
/// <b>Prioritet:</b> <see cref="Denied"/> &gt; <see cref="Granted"/> &gt; rol-defoltu.
/// «Qadağan» həmişə qazanır: eyni flag hər iki dəstdə görünsə (korlanmış sətir),
/// nəticə QADAĞANdır — təhlükəsizlik qərarında şübhə həmişə məhdudlaşdırma xeyrinə həll olunur.
/// </para>
///
/// <para>
/// Müddəti bitmiş (<c>expires_at</c> keçmiş) override-lar buraya DÜŞMÜR — onları
/// süzmək adapterin işidir, çünki «indi» anlayışı server saatına aiddir.
/// </para>
/// </summary>
public sealed record PermissionOverrideSet(
    IReadOnlySet<Permission> Granted,
    IReadOnlySet<Permission> Denied)
{
    public static readonly PermissionOverrideSet Empty = new(
        new HashSet<Permission>(), new HashSet<Permission>());

    /// <summary>Heç bir fərdi override yoxdur — çağıran «yalnız rol-defoltu» deyə bilər.</summary>
    public bool IsEmpty => Granted.Count == 0 && Denied.Count == 0;
}
