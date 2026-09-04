using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.Tests;

/// <summary>
/// Səlahiyyəti OLAN aktoru modelləşdirən paylaşılan test qoşqusu.
///
/// <para>
/// <b>Niyə ayrıca sinif:</b> K-20 düzəlişi <see cref="KompasOS.Core.UseCases.AttendanceApprovalUseCase"/>-ə
/// məcburi <see cref="IPermissionService"/> asılılığı əlavə etdi. Mövcud testlərin böyük
/// hissəsi icazə YOXLAMASINI deyil, cərimə/mağaza-sərhədi məntiqini yoxlayır — onlar üçün
/// aktor həmişə səlahiyyətlidir. İcazəsiz hal ayrıca
/// <c>AttendanceApprovalPermissionTests</c>-də sınanır.
/// </para>
///
/// <para>
/// <b>Diqqət:</b> bu qoşqu YALNIZ testlərdədir. Produksiyada belə bir «hər şeyə icazə var»
/// implementasiyası olmamalıdır — ona görə sinif <c>internal</c>-dır və test layihəsindən
/// kənara çıxmır.
/// </para>
/// </summary>
internal sealed class AlwaysAllowPermissions : IPermissionService
{
    public static readonly AlwaysAllowPermissions Instance = new();

    private AlwaysAllowPermissions() { }

    public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
        => Task.FromResult(true);

    public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
        => Task.FromResult(true);

    public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
        => Task.CompletedTask;
}
