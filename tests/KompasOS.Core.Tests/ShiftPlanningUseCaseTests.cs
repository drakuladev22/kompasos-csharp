#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
// `KompasOS.Core.UseCases` ad fəzasında da `LeaveRequest` (oxu-modeli) var — aqreqatı seçirik.
using LeaveRequest = KompasOS.Core.Domain.Leaves.LeaveRequest;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 3 — <see cref="ShiftPlanningUseCase"/> invariantları (Python
/// <c>shift_scheduling.py</c> köçürməsinin qayda-qayda yoxlanması):
/// <list type="bullet">
///   <item>görünmə scopinqi: HR şəbəkə, Store Manager öz filialı, işçi öz təqvimi</item>
///   <item>redaktə <c>can_manage_shifts</c> tələb edir — yoxdursa fail-closed</item>
///   <item>konfliktlər BLOKLAMIR: təyinat yenə yazılır, xəbərdarlıq nəticədə qayıdır</item>
///   <item>təsdiqlənmiş illik məzuniyyət YALNIZ iş günü təyinatında xəbərdarlıq doğurur</item>
///   <item>təyinat yenidən yazılanda <c>AssignmentId</c> qorunur (audit «köhnə/yeni» cütü)</item>
/// </list>
/// </summary>
public class ShiftPlanningUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherEmp = new("22222222-2222-2222-2222-2222222222aa");
    private static readonly Guid Hr = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Store = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid OtherStore = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid WorkMode = new("66666666-6666-6666-6666-666666666666");
    private static readonly DateOnly Day = new(2026, 4, 6);              // Bazar ertəsi
    private static readonly DateTimeOffset T0 = new(2026, 4, 1, 9, 0, 0, TimeSpan.Zero);

    private static TenantScope Scope => TenantScope.ForTests(Tenant);
    private static StoreScope HrScope => StoreScope.AllStores(Scope);
    private static StoreScope StoreManagerScope => StoreScope.ForStores(Scope, new[] { Store });

    // ─────────────────────────── GÖRÜNMƏ SCOPİNQİ ─────────────────────────── //

    [Fact]
    public async Task ViewMatrix_End_Before_Start_Rejected()
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<ShiftRequestException>(() =>
            f.Planning.ViewMatrixAsync(HrScope, Tenant, Hr, Day, Day.AddDays(-1)));
    }

    [Fact]
    public async Task ViewMatrix_Planner_Sees_Whole_Network()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);
        f.Shifts.SeedEmployeeStore(Emp, Store);
        f.Shifts.SeedEmployeeStore(OtherEmp, OtherStore);
        await f.SeedWorkDayAsync(Emp);
        await f.SeedWorkDayAsync(OtherEmp);

        var rows = await f.Planning.ViewMatrixAsync(HrScope, Tenant, Hr, Day, Day);

        Assert.Equal(2, rows.Count);
    }

    // ─────── filialsız işçi: sətir görünür, plan da görünməlidir ───────
    //
    // NƏ SINMIŞDI (sahib bildirdi, 2026-09-22 — «növbə matrisi yenə işləmir»).
    // `shift_assignments`-də `store_id` YOXDUR; mağaza süzgəci `employees.store_id`
    // üzərindən işləyir. Matrisin SƏTİR siyahısı isə filialsız işçini QƏSDƏN göstərir
    // (filiala bağlanmamış CEO/HR hesabı). Nəticədə sətir vardı, plan yox idi.
    //
    // Canlı bazada ölçüldü: CEO-nun 21–27 sentyabr üçün 7 təyinatı vardı və həmin
    // həftədə matris TAMAMİLƏ boş görünürdü (köhnə süzgəclə 0, yenisi ilə 7).

    [Fact]
    public async Task ViewMatrix_With_Store_Filter_Includes_Employees_Without_A_Store()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);
        f.Shifts.SeedEmployeeStore(Emp, Store);
        // `OtherEmp` üçün mağaza QEYD EDİLMİR — filialsız işçi (CEO/HR hesabı).
        await f.SeedWorkDayAsync(Emp);
        await f.SeedWorkDayAsync(OtherEmp);

        var rows = await f.Planning.ViewMatrixAsync(HrScope, Tenant, Hr, Day, Day, Store);

        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.EmployeeId == OtherEmp);
    }

    /// <summary>
    /// ƏHATƏ GENİŞLƏNMİR: mağazaya bağlı rol üçün mağaza süzgəci TƏHLÜKƏSİZLİK
    /// sərhədidir, görüntü süzgəci deyil — filialsız işçinin cədvəli ona açılmır.
    /// </summary>
    [Fact]
    public async Task A_store_bound_actor_does_not_see_employees_without_a_store()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanFillDailyAttendance);
        f.Shifts.SeedEmployeeStore(Emp, Store);
        await f.SeedWorkDayAsync(Emp);
        await f.SeedWorkDayAsync(OtherEmp);   // filialsız

        var rows = await f.Planning.ViewMatrixAsync(StoreManagerScope, Tenant, Hr, Day, Day);

        Assert.Single(rows);
        Assert.Equal(Emp, rows[0].EmployeeId);
    }

    [Fact]
    public async Task ViewMatrix_StoreManager_Sees_Only_Own_Store()
    {
        var f = new Fixture();
        // Store Manager `can_manage_shifts` DAŞIMIR — yalnız `can_fill_daily_attendance`.
        f.Permissions.Grant(Hr, Permission.CanFillDailyAttendance);
        f.Shifts.SeedEmployeeStore(Emp, Store);
        f.Shifts.SeedEmployeeStore(OtherEmp, OtherStore);
        await f.SeedWorkDayAsync(Emp);
        await f.SeedWorkDayAsync(OtherEmp);

        var rows = await f.Planning.ViewMatrixAsync(StoreManagerScope, Tenant, Hr, Day, Day);

        Assert.Single(rows);
        Assert.Equal(Emp, rows[0].EmployeeId);
    }

    [Fact]
    public async Task ViewMatrix_Employee_Sees_Only_Own_Calendar()
    {
        var f = new Fixture();   // heç bir flag verilmir
        await f.SeedWorkDayAsync(Emp);
        await f.SeedWorkDayAsync(OtherEmp);

        var rows = await f.Planning.ViewMatrixAsync(
            StoreScope.SingleStore(Scope, Store), Tenant, Emp, Day, Day);

        Assert.Single(rows);
        Assert.Equal(Emp, rows[0].EmployeeId);
    }

    // ─────────────────────────── REDAKTƏ QAPISI ─────────────────────────── //

    [Fact]
    public async Task AssignWorkDay_Without_ManageShifts_Is_Denied()
    {
        var f = new Fixture();   // flag verilmir

        await Assert.ThrowsAsync<ShiftPermissionException>(() =>
            f.Planning.AssignWorkDayAsync(HrScope, Tenant, Hr, Emp, Store, Day, WorkMode));

        // Fail-closed: heç bir sətir yazılmadı.
        Assert.Null(await f.Shifts.GetAssignmentAsync(Scope, Emp, Day));
    }

    [Fact]
    public async Task AssignWorkDay_Outside_StoreScope_Is_Denied()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            f.Planning.AssignWorkDayAsync(StoreManagerScope, Tenant, Hr, Emp, OtherStore, Day, WorkMode));

        Assert.Equal("shift.assign_work_day", ex.Operation);
        Assert.Null(await f.Shifts.GetAssignmentAsync(Scope, Emp, Day));
    }

    // ─────────────────────────── TƏYİNAT ─────────────────────────── //

    [Fact]
    public async Task AssignWorkDay_Writes_Row_With_AdminMatrix_Source()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);

        var result = await f.Planning.AssignWorkDayAsync(HrScope, Tenant, Hr, Emp, Store, Day, WorkMode);

        Assert.NotNull(result.Assignment);
        Assert.False(result.HasConflicts);
        Assert.False(result.Assignment!.IsOffDay);
        Assert.Equal(WorkMode, result.Assignment.WorkModeId);
        Assert.Equal(ShiftSource.AdminMatrix, result.Assignment.Source);
        Assert.Equal(Hr, result.Assignment.AssignedBy);
    }

    [Fact]
    public async Task Reassign_Keeps_AssignmentId_So_Audit_Pairs_Old_And_New()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);

        var first = await f.Planning.AssignWorkDayAsync(HrScope, Tenant, Hr, Emp, Store, Day, WorkMode);
        var second = await f.Planning.AssignOffDayAsync(HrScope, Tenant, Hr, Emp, Store, Day);

        Assert.Equal(first.Assignment!.AssignmentId, second.Assignment!.AssignmentId);
        Assert.True(second.Assignment.IsOffDay);
        Assert.Null(second.Assignment.WorkModeId);
    }

    [Fact]
    public async Task ClearDay_Removes_Plan_And_Returns_Null_Assignment()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);
        await f.Planning.AssignWorkDayAsync(HrScope, Tenant, Hr, Emp, Store, Day, WorkMode);

        var result = await f.Planning.ClearDayAsync(HrScope, Tenant, Hr, Emp, Store, Day);

        Assert.Null(result.Assignment);
        Assert.False(result.HasConflicts);
        // Planlaşdırılmamış gün istirahət günü DEYİL — sətir sadəcə yoxdur.
        Assert.Null(await f.Shifts.GetAssignmentAsync(Scope, Emp, Day));
    }

    [Fact]
    public async Task AssignWeek_OffDayWeekdays_Uses_Python_Monday_Zero_Semantics()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);

        // Day = 2026-04-06 Bazar ertəsi. {5, 6} = Şənbə + Bazar.
        var results = await f.Planning.AssignWeekAsync(
            HrScope, Tenant, Hr, Emp, Store, Day, WorkMode,
            offDayWeekdays: new HashSet<int> { 5, 6 });

        Assert.Equal(7, results.Count);
        for (var i = 0; i < 5; i++)
            Assert.False(results[i].Assignment!.IsOffDay);      // B.e – Cümə
        Assert.True(results[5].Assignment!.IsOffDay);           // Şənbə
        Assert.True(results[6].Assignment!.IsOffDay);           // Bazar
    }

    // ─────────────────────────── KONFLİKT: AÇIQ İCAZƏ ─────────────────────────── //

    [Fact]
    public async Task OffDay_On_Day_With_Open_Leave_Warns_But_Does_Not_Block()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);
        f.LeaveRequests.Open = LeaveRequest.Open(
            Guid.NewGuid(), Tenant, Emp, Store,
            requestedTime: new DateTimeOffset(Day, new TimeOnly(11, 0), TimeSpan.Zero),
            employeeIsInStore: true);

        var result = await f.Planning.AssignOffDayAsync(HrScope, Tenant, Hr, Emp, Store, Day);

        Assert.True(result.HasConflicts);
        Assert.Equal(ScheduleConflictKind.OpenLeaveOnOffDay, result.Conflicts[0].Kind);
        // BLOKLAMIR: sətir yenə yazıldı.
        Assert.NotNull(result.Assignment);
        Assert.NotNull(await f.Shifts.GetAssignmentAsync(Scope, Emp, Day));
        // Üçüncü tərəf (icazəni təsdiqləyəcək operator) xəbərdar edilir.
        Assert.Single(f.Notifier.Sent);
    }

    [Fact]
    public async Task WorkDay_On_Day_With_Open_Leave_Produces_No_Conflict()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);
        f.LeaveRequests.Open = LeaveRequest.Open(
            Guid.NewGuid(), Tenant, Emp, Store,
            requestedTime: new DateTimeOffset(Day, new TimeOnly(11, 0), TimeSpan.Zero),
            employeeIsInStore: true);

        // Qayda YALNIZ istirahət gününə çevirmə halındadır — iş günü istinad nöqtəsini itirmir.
        var result = await f.Planning.AssignWorkDayAsync(HrScope, Tenant, Hr, Emp, Store, Day, WorkMode);

        Assert.False(result.HasConflicts);
        Assert.Empty(f.Notifier.Sent);
    }

    // ─────────────────────────── KONFLİKT: İLLİK MƏZUNİYYƏT (#28) ─────────────── //

    [Fact]
    public async Task WorkDay_During_Approved_AnnualLeave_Warns_But_Does_Not_Block()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);
        f.AnnualLeave.SetApproved(Emp, Day.AddDays(-2), Day.AddDays(3));

        var result = await f.Planning.AssignWorkDayAsync(HrScope, Tenant, Hr, Emp, Store, Day, WorkMode);

        Assert.True(result.HasConflicts);
        Assert.Contains(result.Conflicts, c => c.Kind == ScheduleConflictKind.ApprovedAnnualLeaveOverlap);
        Assert.NotNull(result.Assignment);
        // BİLDİRİŞ GÖNDƏRİLMİR — bu, ekran qarşısındakı planlayıcı üçündür.
        Assert.Empty(f.Notifier.Sent);
    }

    [Fact]
    public async Task OffDay_During_Approved_AnnualLeave_Produces_No_Conflict()
    {
        var f = new Fixture();
        f.Permissions.Grant(Hr, Permission.CanManageShifts);
        f.AnnualLeave.SetApproved(Emp, Day.AddDays(-2), Day.AddDays(3));

        // Məzuniyyət gününü istirahət kimi işarələmək planlayıcının DOĞRU reaksiyasıdır —
        // orada xəbərdarlıq göstərmək adamı düzgün əməliyyata görə «cəzalandırardı».
        var result = await f.Planning.AssignOffDayAsync(HrScope, Tenant, Hr, Emp, Store, Day);

        Assert.False(result.HasConflicts);
    }

    [Fact]
    public async Task AnnualLeave_Repository_Not_Wired_Fails_Open()
    {
        var f = new Fixture(wireAnnualLeave: false);
        f.Permissions.Grant(Hr, Permission.CanManageShifts);

        var result = await f.Planning.AssignWorkDayAsync(HrScope, Tenant, Hr, Emp, Store, Day, WorkMode);

        Assert.False(result.HasConflicts);
        Assert.NotNull(result.Assignment);
    }

    // ─────────────────────────── KONFLİKT: SƏNƏD (#17) ─────────────────────────── //

    [Fact]
    public async Task Expired_Blocking_Document_Warns_But_Does_Not_Block()
    {
        var f = new Fixture(wireDocuments: true);
        f.Permissions.Grant(Hr, Permission.CanManageShifts);
        f.Documents.Add(Emp, "SANITAR_KITABCA", expiry: DateOnly.FromDateTime(T0.UtcDateTime).AddDays(-3));

        var result = await f.Planning.AssignWorkDayAsync(HrScope, Tenant, Hr, Emp, Store, Day, WorkMode);

        Assert.Contains(result.Conflicts, c => c.Kind == ScheduleConflictKind.ExpiredBlockingDocument);
        Assert.NotNull(result.Assignment);
    }

    [Fact]
    public async Task Soon_Expiring_Document_Does_Not_Become_ScheduleConflict()
    {
        var f = new Fixture(wireDocuments: true);
        f.Permissions.Grant(Hr, Permission.CanManageShifts);
        // Hələ bitməyib — Python portunda YALNIZ bitmiş sənəd `ScheduleConflict` doğururdu.
        f.Documents.Add(Emp, "SANITAR_KITABCA", expiry: DateOnly.FromDateTime(T0.UtcDateTime).AddDays(3));

        var result = await f.Planning.AssignWorkDayAsync(HrScope, Tenant, Hr, Emp, Store, Day, WorkMode);

        Assert.DoesNotContain(result.Conflicts, c => c.Kind == ScheduleConflictKind.ExpiredBlockingDocument);
    }

    // ─────────────────────────── FIXTURE + FAKE-LƏR ─────────────────────────── //

    private sealed class Fixture
    {
        public Fixture(bool wireAnnualLeave = true, bool wireDocuments = false)
        {
            Documents = new FakeDocumentRepository();
            var documentAdvisor = wireDocuments
                ? new DocumentComplianceUseCase(Documents, Clock)
                : null;

            Planning = new ShiftPlanningUseCase(
                Shifts, LeaveRequests, Permissions, Audit, Notifier,
                labor: null,
                documents: documentAdvisor,
                annualLeave: wireAnnualLeave ? AnnualLeave : null,
                schedules: null);
        }

        public FakeShiftPlanningRepository Shifts { get; } = new();
        public FakeLeaveRequestRepository LeaveRequests { get; } = new();
        public FakePermissionService Permissions { get; } = new();
        public FakeAuditLog Audit { get; } = new();
        public FakeConflictNotifier Notifier { get; } = new();
        public FakeAnnualLeaveRepository AnnualLeave { get; } = new();
        public FakeDocumentRepository Documents { get; }
        public FakeClock Clock { get; } = new(T0);
        public ShiftPlanningUseCase Planning { get; }

        /// <summary>Səlahiyyət qapısını yan keçib birbaşa matrisə sətir yazır (baxış testləri üçün).</summary>
        public Task SeedWorkDayAsync(Guid employeeId) =>
            Planning.ApplyAssignmentAsync(
                Scope, Hr, employeeId, Day, isOffDay: false, workModeId: WorkMode, source: ShiftSource.AdminMatrix);
    }

    internal sealed class FakeShiftPlanningRepository : IShiftPlanningRepository
    {
        private readonly Dictionary<(Guid, Guid, DateOnly), ShiftAssignment> _rows = new();
        private readonly Dictionary<Guid, Guid> _stores = new();

        public void SeedEmployeeStore(Guid employeeId, Guid storeId) => _stores[employeeId] = storeId;

        public Task<ShiftAssignment?> GetAssignmentAsync(
            TenantScope scope, Guid employeeId, DateOnly day, CancellationToken ct = default) =>
            Task.FromResult(_rows.TryGetValue((scope.TenantId, employeeId, day), out var r) ? r : null);

        public Task SaveAssignmentAsync(TenantScope scope, ShiftAssignment a, CancellationToken ct = default)
        {
            _rows[(a.TenantId, a.EmployeeId, a.ShiftDate)] = a;
            return Task.CompletedTask;
        }

        public Task ClearAssignmentAsync(
            TenantScope scope, Guid employeeId, DateOnly day, CancellationToken ct = default)
        {
            _rows.Remove((scope.TenantId, employeeId, day));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ShiftAssignment>> ListRangeAsync(
            TenantScope scope, DateOnly start, DateOnly end,
            IReadOnlyCollection<Guid>? storeIds = null, IReadOnlyCollection<Guid>? employeeIds = null,
            bool includeStorelessEmployees = false,
            CancellationToken ct = default)
        {
            var q = _rows.Values.Where(r => r.TenantId == scope.TenantId && r.ShiftDate >= start && r.ShiftDate <= end);
            if (employeeIds is { Count: > 0 }) q = q.Where(r => employeeIds.Contains(r.EmployeeId));
            if (storeIds is { Count: > 0 })
            {
                // Qoşqu SQL-in semantikasını təkrarlayır: mağaza süzgəci işçinin
                // mağazasına baxır, filialsız işçi isə YALNIZ bayraq qalxanda qalır.
                q = q.Where(r => _stores.TryGetValue(r.EmployeeId, out var s)
                    ? storeIds.Contains(s)
                    : includeStorelessEmployees);
            }
            return Task.FromResult<IReadOnlyList<ShiftAssignment>>(q.OrderBy(r => r.EmployeeId).ToList());
        }
    }

    internal sealed class FakeLeaveRequestRepository : ILeaveRequestRepository
    {
        public LeaveRequest? Open { get; set; }

        public Task<LeaveRequest?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult(Open);
        public Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult(Open);
        public Task<LeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult<LeaveRequest?>(null);
        public Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LeaveRequest>>(new List<LeaveRequest>());
        public Task SaveAsync(LeaveRequest r, CancellationToken ct = default) => Task.CompletedTask;
    }

    internal sealed class FakePermissionService : IPermissionService
    {
        private readonly HashSet<(Guid, string)> _granted = new();

        public void Grant(Guid userId, Permission permission) =>
            _granted.Add((userId, PermissionCatalog.DbKey(permission)));

        public Task<bool> HasPermissionAsync(Guid userId, string key, CancellationToken ct = default) =>
            Task.FromResult(_granted.Contains((userId, key)));
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    internal sealed class FakeAuditLog : IAuditLog
    {
        public ConcurrentQueue<string> Entries { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Entries.Enqueue(action);
            return Task.CompletedTask;
        }
    }

    internal sealed class FakeConflictNotifier : IShiftConflictNotifier
    {
        public List<string> Sent { get; } = new();
        public Task NotifyScheduleConflictAsync(Guid tenantId, string bodyAz, CancellationToken ct = default)
        {
            Sent.Add(bodyAz);
            return Task.CompletedTask;
        }
    }

    internal sealed class FakeAnnualLeaveRepository : IAnnualLeaveRepository
    {
        private readonly Dictionary<Guid, AnnualLeaveRequest> _approved = new();

        public void SetApproved(Guid employeeId, DateOnly start, DateOnly end)
        {
            var request = new AnnualLeaveRequest(Guid.NewGuid(), Tenant, employeeId, start, end, T0);
            request.Approve(Hr, T0.AddHours(1), 0m);
            _approved[employeeId] = request;
        }

        public Task<AnnualLeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult<AnnualLeaveRequest?>(null);

        public Task<AnnualLeaveRequest?> FindOverlappingApprovedAsync(
            Guid t, Guid employeeId, DateOnly start, DateOnly end, CancellationToken ct = default)
        {
            if (!_approved.TryGetValue(employeeId, out var r)) return Task.FromResult<AnnualLeaveRequest?>(null);
            var overlaps = r.StartDate <= end && start <= r.EndDate;
            return Task.FromResult(overlaps ? r : null);
        }

        public Task SaveAsync(AnnualLeaveRequest r, CancellationToken ct = default) => Task.CompletedTask;
        // Bu qoşqu sorğu SAXLAMIR — qərar yolu bu testlərdə sınanmır.
        public Task<bool> TryMarkDecidedAsync(
            Guid t, AnnualLeaveRequest r, AnnualLeaveStatus expected, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<bool> ConsumeBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default) => Task.FromResult(true);
        public Task RestoreBalanceAsync(Guid t, Guid e, int y, decimal d, CancellationToken ct = default) => Task.CompletedTask;
    }

    internal sealed class FakeDocumentRepository : IEmployeeDocumentRepository
    {
        private readonly List<EmployeeDocument> _docs = new();

        public void Add(Guid employeeId, string docType, DateOnly expiry) =>
            _docs.Add(new EmployeeDocument(
                Guid.NewGuid(), Tenant, employeeId, docType, docNumber: "A-1", fileRef: null,
                expiryDate: expiry, isBlocking: true, uploadedBy: Hr, createdAt: T0, updatedAt: T0));

        public Task<EmployeeDocument?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult<EmployeeDocument?>(null);
        public Task<IReadOnlyList<EmployeeDocument>> ListForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeDocument>>(_docs.Where(d => d.EmployeeId == e).ToList());
        public Task<IReadOnlyList<EmployeeDocument>> ListBlockingForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeDocument>>(_docs.Where(d => d.EmployeeId == e && d.IsBlocking).ToList());
        public Task<IReadOnlyList<EmployeeDocument>> ListExpiringAsync(Guid t, DateOnly asOf, int windowDays, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeDocument>>(new List<EmployeeDocument>());
        public Task SaveAsync(EmployeeDocument d, CancellationToken ct = default) => Task.CompletedTask;
    }

    internal sealed class FakeClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public FakeClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }
}
