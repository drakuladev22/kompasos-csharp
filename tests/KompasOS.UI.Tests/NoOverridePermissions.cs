using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.UI.Tests;

/// <summary>
/// Fərdi override-ı OLMAYAN istifadəçini modelləşdirən test qoşqusu.
///
/// <para>
/// <b>Niyə lazım oldu:</b> K-14 düzəlişi <c>LoginViewModel</c>-ə məcburi
/// <see cref="IPermissionService"/> asılılığı əlavə etdi — login-dən sonra fərdi
/// GRANT/DENY dəsti yüklənir və <c>ICurrentActorContext.SetOverrides</c>-ə verilir.
/// Naviqasiya/auth guard testlərinin əksəriyyəti override ilə maraqlanmır; onlar üçün
/// «heç bir override yoxdur» ən sadə və dürüst modeldir.
/// </para>
///
/// <para>
/// <b>Diqqət:</b> bu qoşqu istisna ATMIR. Login-in fail-closed davranışını (override
/// oxusu alınmayanda sessiya açılmır) yoxlayan testlər AYRICA, atan qoşqu ilə yazılıb —
/// bax <c>LoginOverrideLoadingTests</c>.
/// </para>
/// </summary>
internal sealed class NoOverridePermissions : IPermissionService
{
    public static readonly NoOverridePermissions Instance = new();

    private NoOverridePermissions() { }

    public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
        => Task.FromResult(false);

    public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
        => Task.FromResult(false);

    public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task<PermissionOverrideSet> ListOverridesAsync(
        TenantScope tenantScope, Guid userId, CancellationToken ct = default)
        => Task.FromResult(PermissionOverrideSet.Empty);
}
