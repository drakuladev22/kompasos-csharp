using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// FİLİAL İŞÇİSİZ QALANDA XƏBƏRDARLIQ ÇIXIR.
///
/// <para>
/// <b>Nə çatışmırdı:</b> növbə dəyişmə sorğusu təsdiqlənəndə həmin gün işçinin planı
/// İSTİRAHƏTƏ çevrilir və növbəni HEÇ KİM örtmür. <see cref="ShiftPlanningUseCase"/>
/// yalnız məzuniyyət üst-üstə düşməsini, əmək qanununu və sənəd bitməsini görürdü —
/// mağazanın boş qalmasını YOX. Səbəb sadə idi: «bu filialda gündə ən azı neçə nəfər
/// olmalıdır» məlumatı bazada mövcud deyildi.
/// </para>
/// <para>
/// İndi tələb <c>store_staffing_requirements</c>-dədir və planlaşdırma onu mövcud
/// <see cref="ScheduleConflict"/> kanalına qoşur — ekran, audit və süzgəc dəyişmir.
/// Xəbərdarlıq BLOKLAYICI DEYİL (bayram/inventarizasiya realdır).
/// </para>
/// </summary>
public class StoreStaffingConflictTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-1111-2222-3333-444444444444");
    private static readonly Guid Store = new("bbbbbbbb-1111-2222-3333-444444444444");
    private static readonly Guid Actor = new("cccccccc-1111-2222-3333-444444444444");
    private static readonly Guid Emp = new("dddddddd-1111-2222-3333-444444444444");
    private static readonly DateOnly Day = new(2026, 4, 1);

    [Fact]
    public async Task Say_tələbdən_aşağı_düşəndə_XƏBƏRDARLIQ_çıxır()
    {
        // Tələb 3, faktiki planlaşdırılan 2.
        var uc = Build(required: 3, workingAfterChange: 2);

        var r = await uc.ApplyAssignmentAsync(
            TenantScope.Create(Tenant), Actor, Emp, Day,
            isOffDay: true, workModeId: null, source: ShiftSource.AdminMatrix,
            employeeStoreId: Store);

        var conflict = r.Conflicts.SingleOrDefault(c => c.Kind == ScheduleConflictKind.UnderstaffedStore);
        Assert.NotNull(conflict);
        // Mesaj HƏR İKİ rəqəmi daşımalıdır — «çatışmır» tək başına qərar verməyə imkan vermir.
        Assert.Contains("2", conflict!.MessageAz, StringComparison.Ordinal);
        Assert.Contains("3", conflict.MessageAz, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Say_tələbə_bərabərdirsə_xəbərdarlıq_YOXDUR()
    {
        // Sərhəd: «ən azı 3» → 3 kifayətdir. `<` deyil `<=` yazılsaydı hər normal gün
        // xəbərdarlıq verər və siqnal dəyərsizləşərdi.
        var uc = Build(required: 3, workingAfterChange: 3);

        var r = await uc.ApplyAssignmentAsync(
            TenantScope.Create(Tenant), Actor, Emp, Day,
            isOffDay: false, workModeId: Guid.NewGuid(), source: ShiftSource.AdminMatrix,
            employeeStoreId: Store);

        Assert.DoesNotContain(r.Conflicts, c => c.Kind == ScheduleConflictKind.UnderstaffedStore);
    }

    [Fact]
    public async Task Tələb_təyin_edilməyibsə_yoxlama_YOXDUR()
    {
        // Uydurma defolt yanlış siqnal yaradar və planlayıcı bütün xəbərdarlıqlara
        // etinasız olardı.
        var uc = Build(required: null, workingAfterChange: 0);

        var r = await uc.ApplyAssignmentAsync(
            TenantScope.Create(Tenant), Actor, Emp, Day,
            isOffDay: true, workModeId: null, source: ShiftSource.AdminMatrix,
            employeeStoreId: Store);

        Assert.DoesNotContain(r.Conflicts, c => c.Kind == ScheduleConflictKind.UnderstaffedStore);
    }

    [Fact]
    public async Task Tələb_sıfırdırsa_filial_yoxlamadan_ÇIXARILIB()
    {
        var uc = Build(required: 0, workingAfterChange: 0);

        var r = await uc.ApplyAssignmentAsync(
            TenantScope.Create(Tenant), Actor, Emp, Day,
            isOffDay: true, workModeId: null, source: ShiftSource.AdminMatrix,
            employeeStoreId: Store);

        Assert.DoesNotContain(r.Conflicts, c => c.Kind == ScheduleConflictKind.UnderstaffedStore);
    }

    [Fact]
    public async Task Filial_məlum_deyilsə_yoxlama_YOXDUR()
    {
        // «Hansı filial?» sualının cavabı olmadan say da çıxarıla bilməz. Uydurmaq əvəzinə
        // xəbərdarlıq hesablanmır.
        var uc = Build(required: 3, workingAfterChange: 0);

        var r = await uc.ApplyAssignmentAsync(
            TenantScope.Create(Tenant), Actor, Emp, Day,
            isOffDay: true, workModeId: null, source: ShiftSource.AdminMatrix,
            employeeStoreId: null);

        Assert.DoesNotContain(r.Conflicts, c => c.Kind == ScheduleConflictKind.UnderstaffedStore);
    }

    /// <summary>
    /// Port SINSA belə təyinat baş tutur. Təyinat artıq yazılıb — burada istisna atmaq
    /// çağırana «əməliyyat sındı» deyərdi, halbuki əsas iş uğurludur.
    /// </summary>
    [Fact]
    public async Task Port_xətası_təyinatı_DAYANDIRMIR()
    {
        var audit = new RecordingAudit();
        var uc = new ShiftPlanningUseCase(
            new StubShifts(0), new UnusedLeave(), new AllowAll(), audit,
            staffing: new ThrowingStaffing());

        var r = await uc.ApplyAssignmentAsync(
            TenantScope.Create(Tenant), Actor, Emp, Day,
            isOffDay: true, workModeId: null, source: ShiftSource.AdminMatrix,
            employeeStoreId: Store);

        Assert.NotNull(r.Assignment);
        Assert.DoesNotContain(r.Conflicts, c => c.Kind == ScheduleConflictKind.UnderstaffedStore);
        // «Yoxlanılmadı» halı «çatışmazlıq yoxdur» halından AYRILIR — ayrıca audit sətri.
        Assert.Contains(audit.Actions, a => a.StartsWith("shift.staffing_check_failed", StringComparison.Ordinal));
    }

    /// <summary>Port qoşulmayıbsa planlaşdırma normal işləyir (məsləhətçi port fail-open).</summary>
    [Fact]
    public async Task Port_qoşulmayıbsa_planlaşdırma_işləyir()
    {
        var uc = new ShiftPlanningUseCase(
            new StubShifts(0), new UnusedLeave(), new AllowAll(), new RecordingAudit());

        var r = await uc.ApplyAssignmentAsync(
            TenantScope.Create(Tenant), Actor, Emp, Day,
            isOffDay: true, workModeId: null, source: ShiftSource.AdminMatrix,
            employeeStoreId: Store);

        Assert.NotNull(r.Assignment);
        Assert.DoesNotContain(r.Conflicts, c => c.Kind == ScheduleConflictKind.UnderstaffedStore);
    }

    // ─────────────── qurulma ───────────────

    private static ShiftPlanningUseCase Build(int? required, int workingAfterChange) =>
        new(new StubShifts(workingAfterChange), new UnusedLeave(), new AllowAll(),
            new RecordingAudit(), staffing: new StubStaffing(required));

    private sealed class StubStaffing : IStoreStaffingRepository
    {
        private readonly int? _required;
        public StubStaffing(int? required) => _required = required;

        public Task<IReadOnlyDictionary<Guid, int>> ListAsync(TenantScope s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, int>>(
                _required is int n ? new Dictionary<Guid, int> { [Store] = n } : new Dictionary<Guid, int>());

        public Task<int?> GetAsync(TenantScope s, Guid storeId, CancellationToken ct = default)
            => Task.FromResult(_required);

        public Task SetAsync(TenantScope s, Guid storeId, int count, Guid actorId, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class ThrowingStaffing : IStoreStaffingRepository
    {
        public Task<IReadOnlyDictionary<Guid, int>> ListAsync(TenantScope s, CancellationToken ct = default)
            => throw new InvalidOperationException("cədvəl yoxdur");
        public Task<int?> GetAsync(TenantScope s, Guid storeId, CancellationToken ct = default)
            => throw new InvalidOperationException("cədvəl yoxdur");
        public Task SetAsync(TenantScope s, Guid storeId, int c, Guid a, CancellationToken ct = default)
            => throw new InvalidOperationException("cədvəl yoxdur");
    }

    /// <summary>Təyinatdan SONRAKI vəziyyəti təqlid edir — say testin verdiyi rəqəmdir.</summary>
    private sealed class StubShifts : IShiftPlanningRepository
    {
        private readonly int _workingCount;
        public StubShifts(int workingCount) => _workingCount = workingCount;

        public Task<IReadOnlyList<ShiftAssignment>> ListRangeAsync(
            TenantScope tenantScope, DateOnly start, DateOnly end,
            IReadOnlyCollection<Guid>? storeIds = null,
            IReadOnlyCollection<Guid>? employeeIds = null,
            bool includeStorelessEmployees = false,
            CancellationToken ct = default)
        {
            var rows = new List<ShiftAssignment>();
            for (var i = 0; i < _workingCount; i++)
                rows.Add(new ShiftAssignment(
                    Guid.NewGuid(), tenantScope.TenantId, Guid.NewGuid(), start,
                    isOffDay: false, workModeId: Guid.NewGuid()));
            return Task.FromResult<IReadOnlyList<ShiftAssignment>>(rows);
        }

        public Task<ShiftAssignment?> GetAssignmentAsync(
            TenantScope s, Guid e, DateOnly d, CancellationToken ct = default)
            => Task.FromResult<ShiftAssignment?>(null);

        public Task SaveAssignmentAsync(TenantScope s, ShiftAssignment a, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task ClearAssignmentAsync(TenantScope s, Guid e, DateOnly d, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class UnusedLeave : ILeaveRequestRepository
    {
        public Task<Domain.Leaves.LeaveRequest?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<Domain.Leaves.LeaveRequest?>(null);
        public Task<Domain.Leaves.LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<Domain.Leaves.LeaveRequest?>(null);
        public Task<Domain.Leaves.LeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult<Domain.Leaves.LeaveRequest?>(null);
        public Task<IReadOnlyList<Domain.Leaves.LeaveRequest>> ListPendingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Domain.Leaves.LeaveRequest>>(Array.Empty<Domain.Leaves.LeaveRequest>());
        public Task SaveAsync(Domain.Leaves.LeaveRequest r, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class AllowAll : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }
    }
}
