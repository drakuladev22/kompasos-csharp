using System;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.UI.Services;

/// <summary>
/// Cari admin-tier istifadəçinin rolu/ID-si. Real admin-tier login axını (istifadəçi adı +
/// şifrə, SPEC §2) hələ UI-ya qoşulmayıb — <see cref="KompasOS.UI.ViewModels.RootControlViewModel"/>
/// da eyni səbəbdən <c>ActorRole</c>/<c>ActorId</c>-ni yerli sahə kimi saxlayır. Bu servis həmin
/// naxışın PAYLAŞILAN versiyasıdır: bir neçə ekran (sidebar naviqasiyası, Employees, Fines Review)
/// eyni "kim daxil olub" fərziyyəsini işlədir. Real login qoşulanda yalnız BURADA yenilənməlidir.
/// </summary>
public interface ICurrentActorContext
{
    Guid ActorId { get; set; }
    SystemRole ActorRole { get; set; }

    /// <summary>
    /// Cari aktorun tenant scope-u (SEC-008, Batch A).
    /// <para>
    /// <b>Niyə <see cref="TenantScope"/> tipi (Guid deyil):</b> UI ViewModel-lərin bir hissəsi
    /// hazırda <c>ScopeTenantId = Guid.Empty</c> ötürür — bu tap-me-later marker-lər Batch B
    /// refactor-unda repository-lərə keçirilməzdən əvvəl kontekstin STRUCTURAL doğrulanması
    /// üçün lazımdır. Get-only property qərar tam login axınında verilməlidir; ara-yolda
    /// mutasiya audit izini itirir.
    /// </para>
    /// </summary>
    TenantScope CurrentScope { get; }

    /// <summary>
    /// Cari aktorun mağaza scope-u (Batch D — Wave 8). Rola görə üç kateqoriya:
    /// <list type="bullet">
    ///   <item>HR_Admin/CEO/Root → <see cref="StoreScope.AllStores"/> (tenant içində bütün mağazalar).</item>
    ///   <item>Store Manager → <see cref="StoreScope.ForStores"/> (hazırda 1 mağaza; multi-store cluster gələcəkdə).</item>
    ///   <item>Camera Operator/Satıcı → <see cref="StoreScope.SingleStore"/> (kioskun bağlı olduğu tək mağaza).</item>
    /// </list>
    /// <b>Niyə <see cref="StoreScope"/> tipi (Guid? deyil):</b> "hamısı" (HR_Admin) və "hələ təyin
    /// olunmayıb" (login yoxdur) eyni <c>null</c> dəyəri ilə oxunmasın — audit-də ikisi tamam
    /// fərqli hadisələrdir. StoreScope tipi bu qərarı STRUCTURAL edir.
    /// </summary>
    StoreScope CurrentStoreScope { get; }
}

public sealed class CurrentActorContext : ICurrentActorContext
{
    public Guid ActorId { get; set; } = Guid.NewGuid();
    public SystemRole ActorRole { get; set; } = SystemRole.Root;

    // Real login qoşulana qədər dev bootstrap scope-u. ForTests factory Obsolete-dir —
    // production kodda istifadəsi warning verir, code-review üçün açıq siqnal olur.
#pragma warning disable CS0618 // yalnız dev bootstrap; Batch A çıxış müqaviləsi (§3.5)
    public TenantScope CurrentScope { get; } = TenantScope.ForTests(Guid.NewGuid());

    // Batch D dev bootstrap: default Root aktoru üçün AllStores keçir. Real login-də
    // ActorRole-a görə switch olunacaq (Store Manager üçün primary_store_id-dən ForStores;
    // Camera Operator üçün kiosk-bound store-dan SingleStore). Hazırda dev axını Root-la
    // gəlir, ona görə yalnız AllStores kifayət edir.
    public StoreScope CurrentStoreScope { get; }
#pragma warning restore CS0618

    public CurrentActorContext()
    {
#pragma warning disable CS0618
        CurrentStoreScope = StoreScope.AllStores(CurrentScope);
#pragma warning restore CS0618
    }
}
