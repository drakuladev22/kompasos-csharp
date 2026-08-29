using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 3, 5 / Faza 6 — İstifadəçi & Rol İdarəetməsi (Python <c>user_management.py</c> köçürməsi, kompakt).
/// <para>
/// <b>İyerarxiya qaydası buraya da tətbiq olunur:</b> Strict Hierarchy Guard yalnız icazə
/// dəyişikliyinə deyil, İŞÇİ üzərindəki hər idarəetmə əməliyyatına aiddir — HR_Admin CEO-nun
/// şifrəsini sıfırlaya bilməz, əks halda icazə iyerarxiyası şifrə sıfırlama yolu ilə yan
/// keçilərdi (aşağı rütbəli şəxs yuxarıdakının hesabını ələ keçirir).
/// </para>
/// <para>
/// <b>Deaktiv etmə ≠ silmə:</b> işçi silinmir — <see cref="Employee.Deactivate"/> soft-delete.
/// Cərimə/xal/audit sətirləri <c>employee_id</c>-yə bağlıdır; fiziki silmə keçmiş cərimənin
/// «kimə yazıldığı» sualını cavabsız qoyardı.
/// </para>
/// <para>
/// <b>Öz hesabını deaktiv etmə qadağandır:</b> sistemin son adminini itirmək riski.
/// </para>
/// </summary>
public sealed class UserManagementUseCase
{
    public const int MinStatusChangeReasonLength = 10;

    private readonly IEmployeeRepository _employees;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public UserManagementUseCase(
        IEmployeeRepository employees, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _employees = employees;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    public async Task<Employee> CreateEmployeeAsync(
        Guid tenantId, Employee actor, EmployeeDraft draft,
        string? initialPasswordHash = null, string? initialPinHash = null,
        CancellationToken ct = default)
    {
        if (draft is null) throw new ArgumentNullException(nameof(draft));
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Untrusted clock — işçi yaradıla bilməz.");
        RequirePermission(actor, Permission.CanManageEmployees, now);
        AssertMayAssignPosition(actor, draft.Position);

        var employee = new Employee(
            employeeId: draft.EmployeeId,
            tenantId: tenantId,
            position: draft.Position,
            name: draft.Name,
            storeId: draft.StoreId,
            username: draft.Username,
            notificationEmail: draft.NotificationEmail,
            hasPassword: initialPasswordHash is not null,
            hasPin: initialPinHash is not null,
            // Admin ilk şifrəni təyin edirsə, işçi onu DƏYİŞMƏLİDİR (SPEC bölmə 2).
            mustChangePassword: initialPasswordHash is not null,
            hireDate: draft.HireDate,
            dateOfBirth: draft.DateOfBirth,
            scheduledDeactivationDate: draft.ScheduledDeactivationDate,
            referredByEmployeeId: draft.ReferredByEmployeeId);

        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        if (initialPasswordHash is not null || initialPinHash is not null)
            await _employees.UpdateCredentialsAsync(
                employee.Id, initialPasswordHash, initialPinHash,
                employee.PinSecurity.PepperVersion, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(employee.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.created", actor.Id, TenantScope.Root, ct).ConfigureAwait(false);
        return employee;
    }

    public async Task<Employee> UpdateProfileAsync(
        Guid tenantId, Employee actor, Guid employeeId, EmployeeName name,
        string? notificationEmail, Guid? storeId, string? profilePhotoUrl,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanManageEmployees, now);

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        employee.ChangeName(name);
        employee.SetNotificationEmail(notificationEmail);
        employee.ChangeStore(storeId);
        if (profilePhotoUrl is not null)
        {
            // Property setter yoxdur — Employee-də başqa API ilə edilməlidir; profil URL yalnız yaradılışda dəyişir.
        }

        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.updated", actor.Id, TenantScope.Root, ct).ConfigureAwait(false);
        return employee;
    }

    /// <summary>Rol dəyişikliyi — anti-fraud override-ları avtomatik silir və audit-ə yazır.</summary>
    public async Task<Employee> ChangePositionAsync(
        Guid tenantId, Employee actor, Guid employeeId, Position newPosition,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanManageRoles, now);
        AssertMayAssignPosition(actor, newPosition);

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        var removed = employee.ChangePosition(newPosition);
        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.position_changed", actor.Id, TenantScope.Root, ct).ConfigureAwait(false);
        if (removed.Count > 0)
            await _audit.WriteAsync("employee.anti_fraud_overrides_revoked", actor.Id, TenantScope.Root, ct).ConfigureAwait(false);
        return employee;
    }

    /// <summary>
    /// Admin-vasitəçili şifrə sıfırlama. Yeni şifrə hash-i infra qatında hesablanır (SEC-016)
    /// və porta hazır ötürülür — bu use case yalnız «kim kimə» qaydasını qoruyur.
    /// </summary>
    public async Task ResetPasswordAsync(
        Guid tenantId, Employee actor, Guid employeeId, string newPasswordHash,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newPasswordHash))
            throw new ArgumentException("Şifrə hash-i boş ola bilməz.", nameof(newPasswordHash));

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanResetPassword, now);

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        // Admin təyin etdiyi şifrəni işçi ilk girişdə DƏYİŞMƏLİDİR.
        employee.MarkPasswordReset();
        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _employees.UpdateCredentialsAsync(
            employee.Id, newPasswordHash, pinHash: null,
            employee.PinSecurity.PepperVersion, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.password_reset", actor.Id, TenantScope.Root, ct).ConfigureAwait(false);
    }

    public async Task ResetPinAsync(
        Guid tenantId, Employee actor, Guid employeeId, string newPinHash,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newPinHash))
            throw new ArgumentException("PIN hash-i boş ola bilməz.", nameof(newPinHash));

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanResetPin, now);

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        employee.MarkPinSet();
        employee.RegisterSuccessfulPinAttempt(); // lockout təmizlənir
        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _employees.UpdateCredentialsAsync(
            employee.Id, passwordHash: null, pinHash: newPinHash,
            employee.PinSecurity.PepperVersion, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.pin_reset", actor.Id, TenantScope.Root, ct).ConfigureAwait(false);
    }

    public async Task<Employee> DeactivateAsync(
        Guid tenantId, Employee actor, Guid employeeId, string reason,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanManageEmployees, now);

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinStatusChangeReasonLength)
            throw new InvalidOperationException(
                $"Deaktivasiya səbəbi minimum {MinStatusChangeReasonLength} simvol olmalıdır.");

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);
        if (employee.Id == actor.Id)
            throw new InvalidOperationException(
                "İstifadəçi öz hesabını deaktiv edə bilməz — sistemin son adminini itirmək riski.");

        employee.Deactivate();
        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.deactivated", actor.Id, TenantScope.Root, ct).ConfigureAwait(false);
        return employee;
    }

    public async Task<Employee> ReactivateAsync(
        Guid tenantId, Employee actor, Guid employeeId, string reason,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanManageEmployees, now);

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinStatusChangeReasonLength)
            throw new InvalidOperationException(
                $"Bərpa səbəbi minimum {MinStatusChangeReasonLength} simvol olmalıdır.");

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        if (!employee.Activate())
        {
            // İdempotent: artıq aktiv hesabda heç nə dəyişmir, audit sətri də YAZILMIR.
            return employee;
        }

        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.reactivated", actor.Id, TenantScope.Root, ct).ConfigureAwait(false);
        return employee;
    }

    private async Task<Employee> Load(Guid tenantId, Guid employeeId, CancellationToken ct)
    {
        return await _employees.GetByIdAsync(tenantId, employeeId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("İşçi tapılmadı.");
    }

    private static void RequirePermission(Employee actor, Permission permission, DateTimeOffset now)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));
        if (!actor.HasPermission(permission, now))
            throw new UnauthorizedAccessException(
                $"«{PermissionCatalog.DbKey(permission)}» səlahiyyəti yoxdur.");
    }

    /// <summary>Strict Hierarchy + Self-Escalation Guard — HR_Admin CEO-nu idarə edə bilməz.</summary>
    private static void AssertMayManage(Employee actor, Employee subject)
    {
        // Self-escalation: aktoru öz-özünə tətbiq edə bilər (öz profilinə baxış Employee.Profile-də), lakin
        // aşağı rütbəli hesab yuxarıdakının hesabını ələ keçirməməlidir.
        if (actor.Id == subject.Id) return;
        if (actor.Position.EffectiveSystemRole == SystemRole.Root) return;
        if (!actor.Outranks(subject))
            throw new UnauthorizedAccessException(
                $"Strict Hierarchy Guard: aktor '{actor.Position.Code}' " +
                $"hədəf '{subject.Position.Code}' üzərində əməliyyat apara bilməz.");
    }

    private static void AssertMayAssignPosition(Employee actor, Position position)
    {
        if (actor.Position.EffectiveSystemRole == SystemRole.Root) return;
        if (!actor.Position.Outranks(position))
            throw new UnauthorizedAccessException(
                $"Aktor '{actor.Position.Code}' bu vəzifəni ('{position.Code}') təyin edə bilməz.");
    }
}

/// <summary>Yeni/redaktə olunan işçi forması — ekranın topladığı sahələr.</summary>
public sealed record EmployeeDraft(
    Guid EmployeeId,
    Position Position,
    EmployeeName Name,
    Guid? StoreId = null,
    string? Username = null,
    string? NotificationEmail = null,
    DateOnly? HireDate = null,
    DateOnly? DateOfBirth = null,
    DateOnly? ScheduledDeactivationDate = null,
    Guid? ReferredByEmployeeId = null);
