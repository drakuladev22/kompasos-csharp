using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.UseCases;

namespace KompasOS.UI.Services.Employees;

/// <summary>
/// «Yeni işçi» formasının məlumat qapısı.
///
/// <para>
/// <b>Niyə ayrıca port:</b> forma ÜÇ ayrı mənbədən oxuyur (vəzifə kataloqu, filial siyahısı,
/// mövcud işçilər) və BİR use case-ə yazır. Bunları ViewModel-in içinə yığmaq onu WPF-siz
/// sınamağı qeyri-mümkün edərdi (<c>UserManagementUseCase</c> repo+saat+audit tələb edir).
/// Port bütün aktor sintezini və tenant scope-unu adapterdə saxlayır — ViewModel yalnız
/// SAHƏLƏRİ toplayır.
/// </para>
///
/// <para>
/// <b>Səlahiyyət burada YOXLANMIR.</b> «can_manage_employees», iyerarxiya (kim hansı vəzifəni
/// təyin edə bilər) və etibarsız saat qorunması
/// <see cref="UserManagementUseCase.CreateEmployeeAsync"/>-dədir. Bu port yalnız oradan gələn
/// istisnanı ötürür.
/// </para>
/// </summary>
public interface IEmployeeFormPort
{
    /// <summary>
    /// Aktorun TƏYİN EDƏ BİLDİYİ vəzifələr. Süzgəc qapı deyil, qapının GÖRÜNTÜSÜDÜR —
    /// əsl qapı <c>AssertMayAssignPosition</c>-dadır.
    /// </summary>
    Task<IReadOnlyList<PositionOption>> ListAssignablePositionsAsync(CancellationToken ct = default);

    /// <summary>Aktiv filiallar — sərbəst mətn yerinə siyahı.</summary>
    Task<IReadOnlyList<StoreOption>> ListStoresAsync(CancellationToken ct = default);

    /// <summary>«Kim dəvət edib» sahəsi üçün mövcud aktiv işçilər (opsional sahə).</summary>
    Task<IReadOnlyList<EmployeeOption>> ListReferrersAsync(CancellationToken ct = default);

    /// <summary>
    /// Şirkətin CANLI PIN siyasəti (Root parametrləri <c>PIN_MIN_LENGTH</c>/<c>PIN_MAX_LENGTH</c>).
    /// <para>
    /// Forma əvvəl kod fallback-ını (<see cref="PinPolicy.Default"/>, 4–8) göstərirdi və onunla
    /// yoxlayırdı, domen isə canlı siyasətlə (4–4) rədd edirdi: etiket «4–8», xəta «4–4»
    /// (canlı QA, 2026-09-26). Defolt implementasiya fallback-dır — yalnız test adapterləri üçün.
    /// </para>
    /// </summary>
    Task<PinPolicy> GetPinPolicyAsync(CancellationToken ct = default) => Task.FromResult(PinPolicy.Default);

    /// <summary>
    /// İşçini yaradır və yaradılan işçinin tam adını qaytarır.
    /// <para>
    /// <b>Yalnız HASH qəbul edir</b> — açıq mətn PIN/şifrə bu sərhədi keçmir.
    /// </para>
    /// </summary>
    Task<string> CreateEmployeeAsync(
        EmployeeDraft draft, string? initialPasswordHash, string? initialPinHash,
        CancellationToken ct = default);
}

/// <summary>Vəzifə seçimi — <see cref="Position"/> obyekti draft-a olduğu kimi keçir.</summary>
public sealed record PositionOption(Position Position)
{
    public Guid Id => Position.Id;
    public string Label => Position.NameAz;

    /// <summary>Sistem rolu / custom rol fərqi seçicidə görünsün.</summary>
    public string Kind => Position.IsSystem ? "Sistem rolu" : "Custom rol";

    public override string ToString() => Label;
}

/// <summary>Filial seçimi (<c>employees.store_id</c>).</summary>
public sealed record StoreOption(Guid Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>İşçi seçimi — hazırda yalnız «kim dəvət edib» sahəsi üçün.</summary>
public sealed record EmployeeOption(Guid Id, string Name)
{
    public override string ToString() => Name;
}
