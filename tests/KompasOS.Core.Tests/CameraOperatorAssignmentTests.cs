using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// KAMERA NƏZARƏTÇİSİNƏ FİLİAL TƏYİNATI — BACKLOG-1-in qapıları.
///
/// <para>
/// <b>Niyə bu testlər var.</b> QA (2026-09-22) ölçdü ki, zəncirin dörd pilləsindən üçü
/// hazır idi (DB cədvəli + RLS, <see cref="Employee.AssignStore"/>, repozitoriya OXUsu),
/// lakin YAZI yolu ümumiyyətlə yox idi — cədvəl bütün <c>src/</c> boyu yalnız bir dəfə,
/// o da <c>SELECT</c>-də keçirdi. <see cref="Employee.CanSeeStore"/> fail-closed olduğuna
/// görə nəticə «hər nəzarətçi boş ekran görür» idi və bunu proqramın içindən düzəltmək
/// mümkün deyildi. Testlər həm qapını, həm də fail-closed davranışın QORUNDUĞUNU kilidləyir.
/// </para>
/// </summary>
public sealed class CameraOperatorAssignmentTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-2222-4222-8222-aaaaaaaaaaaa");
    private static readonly Guid Actor = new("11111111-2222-4222-8222-111111111111");
    private static readonly Guid Operator = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid StoreA = new("33333333-2222-4222-8222-333333333333");
    private static readonly Guid StoreB = new("44444444-2222-4222-8222-444444444444");
    private static readonly Guid StoreC = new("55555555-2222-4222-8222-555555555555");

    private const string ManageKey = "can_manage_employees";

    private static TenantScope Scope => TenantScope.Create(Tenant);

    // ─────────────────────────── QAPI ───────────────────────────

    [Fact]
    public async Task Without_Flag_Is_Denied_And_Nothing_Is_Written()
    {
        var repo = new Repo(CameraEmployee());
        var uc = new CameraOperatorAssignmentUseCase(repo, new TogglePermissions(), new Audit());

        var r = await uc.ReplaceAsync(Scope, Actor, Operator, new[] { StoreA });

        Assert.Equal(CameraAssignmentOutcome.PermissionDenied, r.Outcome);
        Assert.Null(repo.LastWrittenStores);   // port ÇAĞIRILMIR
    }

    [Fact]
    public async Task Denial_Is_Audited()
    {
        var audit = new Audit();
        var uc = new CameraOperatorAssignmentUseCase(new Repo(CameraEmployee()), new TogglePermissions(), audit);

        await uc.ReplaceAsync(Scope, Actor, Operator, new[] { StoreA });

        Assert.Contains("camera.stores.denied", audit.Keys);
    }

    /// <summary>
    /// Mağaza Meneceri bu bayrağı DAŞIMIR — və daşımamalıdır: öz filialına baxan
    /// nəzarətçini çıxara bilsəydi, öz üzərindəki nəzarəti söndürərdi.
    /// </summary>
    [Fact]
    public void StoreManager_Does_Not_Hold_The_Manage_Flag_By_Default()
    {
        var descriptor = PermissionCatalog.ByPermission[Permission.CanManageEmployees];
        Assert.DoesNotContain(SystemRole.StoreManager, descriptor.DefaultRoles);
        Assert.DoesNotContain(SystemRole.Seller, descriptor.DefaultRoles);
    }

    // ─────────────────────────── DAVRANIŞ ───────────────────────────

    [Fact]
    public async Task With_Flag_Replaces_The_Whole_Set()
    {
        var repo = new Repo(CameraEmployee());
        var uc = new CameraOperatorAssignmentUseCase(repo, new TogglePermissions(ManageKey), new Audit());

        var r = await uc.ReplaceAsync(Scope, Actor, Operator, new[] { StoreA, StoreB });

        Assert.Equal(CameraAssignmentOutcome.Ok, r.Outcome);
        Assert.Equal(new[] { StoreA, StoreB }, repo.LastWrittenStores);
        Assert.Equal(Actor, repo.LastAssignedBy);
    }

    /// <summary>
    /// BOŞ DƏST qanunidir və «hamısı» demək DEYİL — bütün əhatəni geri almaqdır.
    /// Boş dəsti «dəyişiklik yoxdur» kimi udsaydıq, işdən ayrılan nəzarətçinin girişi
    /// açıq qalardı.
    /// </summary>
    [Fact]
    public async Task Empty_Set_Revokes_Everything()
    {
        var repo = new Repo(CameraEmployee());
        var uc = new CameraOperatorAssignmentUseCase(repo, new TogglePermissions(ManageKey), new Audit());

        var r = await uc.ReplaceAsync(Scope, Actor, Operator, Array.Empty<Guid>());

        Assert.Equal(CameraAssignmentOutcome.Ok, r.Outcome);
        Assert.NotNull(repo.LastWrittenStores);
        Assert.Empty(repo.LastWrittenStores!);
    }

    [Fact]
    public async Task Duplicate_Stores_Are_Collapsed()
    {
        var repo = new Repo(CameraEmployee());
        var uc = new CameraOperatorAssignmentUseCase(repo, new TogglePermissions(ManageKey), new Audit());

        await uc.ReplaceAsync(Scope, Actor, Operator, new[] { StoreA, StoreA, StoreB });

        Assert.Equal(new[] { StoreA, StoreB }, repo.LastWrittenStores);
    }

    /// <summary>
    /// Kamera OLMAYAN rola təyinat yazılmır — qayda domendədir
    /// (<see cref="Employee.AssignStore"/>) və use-case onu nəticəyə çevirir,
    /// istisnanı ekrana BURAXMIR.
    /// </summary>
    [Fact]
    public async Task Non_Camera_Target_Is_Rejected_Without_Writing()
    {
        var repo = new Repo(SellerEmployee());
        var uc = new CameraOperatorAssignmentUseCase(repo, new TogglePermissions(ManageKey), new Audit());

        var r = await uc.ReplaceAsync(Scope, Actor, Operator, new[] { StoreA });

        Assert.Equal(CameraAssignmentOutcome.NotCameraOperator, r.Outcome);
        Assert.Null(repo.LastWrittenStores);
    }

    [Fact]
    public async Task Missing_Target_Is_NotFound()
    {
        var repo = new Repo(employee: null);
        var uc = new CameraOperatorAssignmentUseCase(repo, new TogglePermissions(ManageKey), new Audit());

        var r = await uc.ReplaceAsync(Scope, Actor, Operator, new[] { StoreA });

        Assert.Equal(CameraAssignmentOutcome.NotFound, r.Outcome);
        Assert.Null(repo.LastWrittenStores);
    }

    // ─────────────────── FAIL-CLOSED DOMEN ZƏMANƏTİ ─────────────────── //

    /// <summary>
    /// Təyinat YOXDURSA nəzarətçi HEÇ NƏ görmür; təyin olunanı görür, olunmayanı YOX.
    /// Bu, yazı yolunun bütün mənasıdır — qayda sınsaydı, təyinat yazmaq mənasız olardı.
    /// </summary>
    [Fact]
    public void CanSeeStore_Is_Fail_Closed_And_Honours_Assignments()
    {
        var op = CameraEmployee();
        Assert.False(op.CanSeeStore(StoreA));   // təyinatsız → heç nə

        op.AssignStore(StoreA);
        op.AssignStore(StoreB);

        Assert.True(op.CanSeeStore(StoreA));
        Assert.True(op.CanSeeStore(StoreB));
        Assert.False(op.CanSeeStore(StoreC));   // təyin olunmayan GÖRÜNMÜR
    }

    // ─────────────────────────── KÖMƏKÇİLƏR ───────────────────────────

    private static Employee CameraEmployee() => MakeEmployee(SystemRole.CameraOperator);

    private static Employee SellerEmployee() => MakeEmployee(SystemRole.Seller);

    private static Employee MakeEmployee(SystemRole role) =>
        new(Operator, Tenant, Position.CreateSystemRole(role),
            // `hasPin` MƏCBURİDİR: `Employee` ən azı bir autentifikasiya vasitəsi tələb edir.
            new EmployeeName("Qa", role.ToString()), storeId: StoreA, hasPin: true);

    private sealed class Repo : IEmployeeRepository
    {
        private readonly Employee? _employee;
        public Repo(Employee? employee) => _employee = employee;

        public Guid[]? LastWrittenStores { get; private set; }
        public Guid LastAssignedBy { get; private set; }

        public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult(_employee);

        public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken ct = default)
            => Task.FromResult<Employee?>(null);

        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Employee>>(Array.Empty<Employee>());

        public Task SaveAsync(Employee employee, CancellationToken ct = default) => Task.CompletedTask;

        public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<(string?, int)>((null, 1));

        public Task ReplaceCameraStoreAssignmentsAsync(
            TenantScope tenantScope, Guid operatorId, IReadOnlyCollection<Guid> storeIds,
            Guid assignedBy, CancellationToken ct = default)
        {
            LastWrittenStores = storeIds.ToArray();
            LastAssignedBy = assignedBy;
            return Task.CompletedTask;
        }
    }

    private sealed class Audit : IAuditLog
    {
        public List<string> Keys { get; } = new();

        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Keys.Add(action);
            return Task.CompletedTask;
        }
    }
}
