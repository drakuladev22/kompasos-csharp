using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.UI.Services.Employees;

/// <summary>
/// <see cref="IEmployeeFormPort"/>-un istehsalat adapteri: mövcud use case-ləri və oxu
/// portlarını birləşdirir. BİZNES QAYDASI YOXDUR — hər qərar çağırılan use case-dədir.
/// </summary>
public sealed class EmployeeFormPort : IEmployeeFormPort
{
    private readonly UserManagementUseCase _users;
    private readonly PositionManagementUseCase _positions;
    private readonly IPositionRepository _positionRepository;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly IEmployeeDirectory _directory;
    private readonly ICurrentActorContext _actor;

    public EmployeeFormPort(
        UserManagementUseCase users,
        PositionManagementUseCase positions,
        IPositionRepository positionRepository,
        IBenchmarkMetricProvider stores,
        IEmployeeDirectory directory,
        ICurrentActorContext actor,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null)
    {
        _limits = limits;
        _users = users;
        _positions = positions;
        _positionRepository = positionRepository;
        _stores = stores;
        _directory = directory;
        _actor = actor;
    }

    private readonly KompasOS.Core.Domain.Policies.ISystemLimits? _limits;

    /// <summary>Limit portu yoxdursa fallback — forma yenə açılır, domen canlı siyasəti tətbiq edir.</summary>
    public async Task<PinPolicy> GetPinPolicyAsync(CancellationToken ct = default) =>
        _limits is null
            ? PinPolicy.Default
            : await PinPolicy.LoadAsync(_limits, _actor.ActingScope, ct).ConfigureAwait(false);

    /// <summary>
    /// Vəzifə kataloqu.
    ///
    /// <para>
    /// <b>Niyə iki yol var:</b> <see cref="PositionManagementUseCase.ListRolesAsync"/>
    /// <c>can_manage_positions</c> + Root/CEO tələb edir (rol REDAKTƏ ekranının qapısı).
    /// HR_Admin isə <c>can_manage_employees</c> daşıyır, amma <c>can_manage_positions</c>
    /// daşımır — yəni məhz işçi yaratmalı olan rol vəzifə siyahısını o yoldan OXUYA BİLMİR
    /// və forma «səlahiyyət yoxdur» ilə boş açılardı. Rədd olunduqda eyni oxu mənbəyinə
    /// (<see cref="IPositionRepository.ListForTenantAsync"/> — <c>ListRolesAsync</c> özü də
    /// onu çağırır) düşülür və EYNİ pillə süzgəci tətbiq olunur.
    /// </para>
    /// <para>
    /// Süzgəc yalnız GÖRÜNTÜDÜR: təyin etmə qapısı
    /// <c>UserManagementUseCase.AssertMayAssignPosition</c>-dadır və bu siyahını yan keçən
    /// çağırış da ondan keçir.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<PositionOption>> ListAssignablePositionsAsync(CancellationToken ct = default)
    {
        var (scope, actor) = Context();

        IReadOnlyList<Position> all;
        try
        {
            var roles = await _positions.ListRolesAsync(scope.TenantId, actor, ct).ConfigureAwait(true);
            all = roles.Select(r => r.Position).ToList();
        }
        catch (UnauthorizedAccessException)
        {
            all = await _positionRepository.ListForTenantAsync(scope, ct).ConfigureAwait(true);
        }

        var actorPosition = actor.Position;
        var isRootActor = actorPosition.EffectiveSystemRole == SystemRole.Root;

        return all
            .Where(p => p.IsActive)
            .Where(p => isRootActor || actorPosition.Outranks(p))
            .OrderBy(p => p.Priority)
            .ThenBy(p => p.NameAz, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new PositionOption(p))
            .ToList();
    }

    public async Task<IReadOnlyList<StoreOption>> ListStoresAsync(CancellationToken ct = default)
    {
        var (scope, _) = Context();
        var stores = await _stores.ActiveStoresAsync(scope, ct).ConfigureAwait(true);
        return stores
            .Select(kv => new StoreOption(kv.Key, kv.Value))
            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<EmployeeOption>> ListReferrersAsync(CancellationToken ct = default)
    {
        var (scope, _) = Context();
        var employees = await _directory.ListActiveAsync(scope, ct).ConfigureAwait(true);
        return employees
            .Select(e => new EmployeeOption(e.Id, e.FullName))
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<string> CreateEmployeeAsync(
        EmployeeDraft draft, string? initialPasswordHash, string? initialPinHash,
        CancellationToken ct = default)
    {
        var (scope, actor) = Context();
        var created = await _users
            .CreateEmployeeAsync(scope.TenantId, actor, draft, initialPasswordHash, initialPinHash, ct)
            .ConfigureAwait(true);
        return created.FullName;
    }

    /// <summary>
    /// Sessiya konteksti → (tenant scope, aktor). Boş kontekst SÜKUTLA keçmir: əks halda
    /// audit sətri <c>actor_id = 00000000-…</c> ilə yazılardı və «kim yaratdı» sualı
    /// cavabsız qalardı.
    /// <para>
    /// Aktor obyekti <see cref="Position.CreateSystemRole"/> + rol-defolt icazə çantası ilə
    /// sintez olunur (eyni naxış <c>UserManagementViewModel.SynthActor</c>-dadır) — use
    /// case-in <see cref="Employee.HasPermission"/> yoxlaması <see cref="PermissionCatalog"/>
    /// defoltlarına düşür.
    /// </para>
    /// </summary>
    private (TenantScope Scope, Employee Actor) Context()
    {
        var scope = _actor.CurrentScope;
        if (scope is null || scope.IsRoot)
            throw new InvalidOperationException(
                "İşçi konkret şirkətə yaradılır — vendor Root sessiyasında əvvəlcə şirkət seçilməlidir.");
        if (scope.TenantId == Guid.Empty)
            throw new InvalidOperationException("Şirkət konteksti təyin olunmayıb — yenidən daxil olun.");
        if (_actor.ActorId == Guid.Empty)
            throw new InvalidOperationException("Sessiya aktoru təyin olunmayıb — yenidən daxil olun.");

        var actor = Employee.ForAuthorization(_actor.ActorId, scope.TenantId, Position.CreateSystemRole(_actor.ActorRole));

        return (scope, actor);
    }
}
