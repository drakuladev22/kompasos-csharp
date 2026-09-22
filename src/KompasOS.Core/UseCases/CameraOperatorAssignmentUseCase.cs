using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// KAMERA NƏZARƏTÇİSİNƏ FİLİAL TƏYİNATI (SPEC §4 çox-mağazalı).
///
/// <para>
/// <b>Niyə bu use-case var (QA ilə ölçüldü, 2026-09-22).</b> Zəncirin dörd pilləsindən
/// üçü hazır idi — DB cədvəli + RLS, domen metodu
/// (<see cref="Employee.AssignStore"/>) və repozitoriya OXUsu — lakin YAZI yolu ümumiyyətlə
/// yox idi. <see cref="Employee.CanSeeStore"/> defolt-təhlükəsiz olduğuna görə nəticə bu idi:
/// hər quraşdırmada hər kamera nəzarətçisi BOŞ ekran görürdü və bunu proqramın içindən
/// düzəltmək mümkün deyildi. <c>AssignStore()</c> isə çağıranı olmayan ölü kod idi.
/// </para>
///
/// <para>
/// <b>Niyə <c>can_manage_employees</c>, yeni bayraq DEYİL:</b> nəzarətçinin hansı filiallara
/// baxması işçi konfiqurasiyasıdır və mövcud bayraq məhz bunu ifadə edir (CLAUDE.md §5 —
/// yeni sabit/bayraq yazmazdan əvvəl mövcudu axtar). Həmin bayraq <b>Mağaza Menecerində
/// YOXDUR</b> və bu, təsadüf deyil: filial meneceri öz filialına baxan nəzarətçini çıxara
/// bilsəydi, öz üzərindəki nəzarəti söndürərdi — vəzifə ayrılığının eyni məntiqi.
/// </para>
/// </summary>
public sealed class CameraOperatorAssignmentUseCase
{
    private readonly IEmployeeRepository _employees;
    private readonly IPermissionService _permissions;
    private readonly IAuditLog _audit;

    private static readonly string ManageKey =
        PermissionCatalog.DbKey(Permission.CanManageEmployees);

    public CameraOperatorAssignmentUseCase(
        IEmployeeRepository employees, IPermissionService permissions, IAuditLog audit)
    {
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
    }

    /// <summary>
    /// Nəzarətçinin filial dəstini TAM əvəz edir.
    ///
    /// <para>
    /// <b>Boş dəst qanunidir</b> — «bütün əhatəni geri al» deməkdir, «hamısı» YOX.
    /// </para>
    /// </summary>
    public async Task<CameraAssignmentResult> ReplaceAsync(
        TenantScope tenantScope, Guid actorId, Guid operatorId,
        IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        if (storeIds is null) throw new ArgumentNullException(nameof(storeIds));

        if (!await _permissions.HasPermissionAsync(tenantScope, actorId, ManageKey, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("camera.stores.denied", actorId, tenantScope, ct).ConfigureAwait(false);
            return CameraAssignmentResult.Denied;
        }

        var target = await _employees.GetByIdAsync(tenantScope.TenantId, operatorId, ct).ConfigureAwait(false);
        if (target is null)
            return new CameraAssignmentResult(CameraAssignmentOutcome.NotFound, Array.Empty<Guid>());

        // ROL QAYDASI DOMENDƏDİR — burada təkrar yazılmır, aqreqata TƏTBİQ edilir.
        // `AssignStore` kamera olmayan rolda istisna atır; onu tutub nəticəyə çeviririk ki,
        // ekran istifadəçiyə səbəbi göstərə bilsin (istisna UI-a qədər qalxmasın).
        var distinct = storeIds.Distinct().ToArray();
        try
        {
            foreach (var storeId in distinct)
                target.AssignStore(storeId);
        }
        catch (InvalidOperationException)
        {
            return new CameraAssignmentResult(CameraAssignmentOutcome.NotCameraOperator, Array.Empty<Guid>());
        }

        await _employees
            .ReplaceCameraStoreAssignmentsAsync(tenantScope, operatorId, distinct, actorId, ct)
            .ConfigureAwait(false);

        // Audit YAZIDAN SONRA: uğursuz yazıdan sonra «təyin edildi» izi qalsaydı, sonrakı
        // araşdırma mövcud olmayan təyinatı axtarardı. Audit istisnası UDULMUR (CLAUDE.md §5).
        await _audit.WriteAsync("camera.stores.assigned", actorId, tenantScope, ct).ConfigureAwait(false);

        return new CameraAssignmentResult(CameraAssignmentOutcome.Ok, distinct);
    }
}

public enum CameraAssignmentOutcome
{
    Ok = 0,
    PermissionDenied = 1,
    NotFound = 2,

    /// <summary>Hədəf kamera nəzarətçisi deyil — filial təyinatı yalnız o rol üçündür.</summary>
    NotCameraOperator = 3,
}

public sealed record CameraAssignmentResult(
    CameraAssignmentOutcome Outcome, IReadOnlyList<Guid> StoreIds)
{
    public static CameraAssignmentResult Denied { get; } =
        new(CameraAssignmentOutcome.PermissionDenied, Array.Empty<Guid>());
}
