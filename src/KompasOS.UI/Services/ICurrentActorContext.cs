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
}

public sealed class CurrentActorContext : ICurrentActorContext
{
    public Guid ActorId { get; set; } = Guid.NewGuid();
    public SystemRole ActorRole { get; set; } = SystemRole.Root;
}
