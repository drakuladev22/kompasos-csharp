using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Tests;

/// <summary>
/// <see cref="DailyAttendanceSheetUseCase"/> — Mağaza Menecerinin gündəlik iş axını.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> <see cref="DailyAttendanceSheet"/> aqreqatı bu iterasiyaya
/// qədər HEÇ VAXT çağırılmırdı — nə use case, nə repo, nə ekran mövcud idi. Yəni aqreqatın
/// invariantları (imzalanmış tabelin dəyişməzliyi, iki şəxs qaydası) test edilsə də, onların
/// REAL AXINDA tətbiq olunduğunu heç nə yoxlamırdı.
/// </para>
/// </summary>
public class DailyAttendanceSheetUseCaseTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid StoreId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ManagerId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid ApproverId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid WorkerA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid WorkerB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static readonly DateOnly Day = new(2026, 3, 17);

#pragma warning disable CS0618 // test scope-u
    private static TenantScope Scope => TenantScope.ForTests(TenantId);
#pragma warning restore CS0618

    // ─────────────────────────── açılış ───────────────────────────

    /// <summary>
    /// Ekranın açılması bazaya sətir YAZMAMALIDIR — əks halda HR-ın «neçə mağaza tabel
    /// imzalamayıb» hesabatı hər səhifə baxışını «tabel var» kimi sayardı.
    /// </summary>
    [Fact]
    public async Task Open_Does_Not_Persist_Anything()
    {
        var f = new Fixture();
        var sheet = await f.UseCase.OpenAsync(Scope, StoreId, Day);

        Assert.Equal(2, sheet.Lines.Count);
        Assert.Empty(f.Sheets.Saved);
    }

    /// <summary>Statuslar faktlardan çıxarılır — provayder onları hazır vermir.</summary>
    [Fact]
    public async Task Open_Derives_Status_From_Facts()
    {
        var f = new Fixture();
        var sheet = await f.UseCase.OpenAsync(Scope, StoreId, Day);

        Assert.Equal(AutoAttendanceStatus.Verified, sheet.Lines.Single(l => l.EmployeeId == WorkerA).AutoStatus);
        // WorkerB: plan «iş günü», heç bir qeyd yoxdur, gün bitib → GƏLMƏYİB (uyğunsuzluq).
        Assert.Equal(AutoAttendanceStatus.Absent, sheet.Lines.Single(l => l.EmployeeId == WorkerB).AutoStatus);
        Assert.Equal(1, sheet.MismatchCount);
    }

    /// <summary>
    /// Təsdiqlənmiş tabel yenidən doldurulmur — imzanın altındakı məzmun dəyişməməlidir.
    /// </summary>
    [Fact]
    public async Task Open_Does_Not_Refill_A_Confirmed_Sheet()
    {
        var f = new Fixture();
        var stored = new DailyAttendanceSheet(
            Guid.NewGuid(), TenantId, StoreId, Day,
            new[] { new SheetLine(WorkerA, AutoAttendanceStatus.OffDay) },
            isConfirmed: true, confirmedBy: ManagerId, confirmedAt: DateTimeOffset.UtcNow);
        f.Sheets.Store(stored);

        var sheet = await f.UseCase.OpenAsync(Scope, StoreId, Day);

        Assert.Single(sheet.Lines);
        Assert.Equal(AutoAttendanceStatus.OffDay, sheet.Lines[0].AutoStatus);
    }

    /// <summary>Tabel BİR şirkətin sənədidir — vendor Root sessiyası ilə açılmır.</summary>
    [Fact]
    public async Task Root_Scope_Cannot_Open_A_Sheet()
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.OpenAsync(TenantScope.Root, StoreId, Day));
    }

    // ─────────────────────────── səlahiyyət ───────────────────────────

    [Fact]
    public async Task Confirm_Requires_The_Fill_Permission()
    {
        var f = new Fixture();
        f.Permissions.Revoke(ManagerId, PermissionCatalog.DbKey(Permission.CanFillDailyAttendance));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day));
        Assert.Empty(f.Sheets.Saved);
    }

    [Fact]
    public async Task Annotate_Requires_The_Fill_Permission()
    {
        var f = new Fixture();
        f.Permissions.Revoke(ManagerId, PermissionCatalog.DbKey(Permission.CanFillDailyAttendance));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => f.UseCase.AnnotateAsync(Scope, ManagerId, StoreId, Day, WorkerA, "izah"));
    }

    // ─────────────────────────── təsdiq ───────────────────────────

    /// <summary>
    /// İmza vaxtı SERVER saatından götürülür — iş masasının saatını dəyişərək imza
    /// tarixini geriyə çəkmək mümkün olmamalıdır.
    /// </summary>
    [Fact]
    public async Task Confirm_Stamps_The_Server_Time_Not_The_Local_Clock()
    {
        var f = new Fixture();
        var serverNow = new DateTimeOffset(2026, 3, 17, 18, 30, 0, TimeSpan.Zero);
        f.Clock.Now = serverNow;

        var sheet = await f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day);

        Assert.True(sheet.IsConfirmed);
        Assert.Equal(serverNow, sheet.ConfirmedAt);
        Assert.Equal(ManagerId, sheet.ConfirmedBy);
    }

    [Fact]
    public async Task Confirm_Persists_And_Audits_And_Dispatches()
    {
        var f = new Fixture();
        await f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day);

        Assert.Single(f.Sheets.Saved);
        Assert.Contains("attendance_sheet.confirm", f.Audit.Actions);
        Assert.Contains(f.Events.Dispatched, e => e is DailyAttendanceSheetConfirmedEvent);
    }

    /// <summary>Boş tabelin imzalanması mənasızdır — aqreqat onu bloklayır.</summary>
    [Fact]
    public async Task Empty_Sheet_Cannot_Be_Confirmed()
    {
        var f = new Fixture();
        f.Facts.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day));
        Assert.Empty(f.Sheets.Saved);
    }

    /// <summary>Menecer qeydi imzadan SONRA dəyişdirilə bilməz.</summary>
    [Fact]
    public async Task Confirmed_Sheet_Rejects_Further_Notes()
    {
        var f = new Fixture();
        await f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.AnnotateAsync(Scope, ManagerId, StoreId, Day, WorkerA, "sonradan izah"));
    }

    // ─────────────────────────── geri açma ───────────────────────────

    [Fact]
    public async Task Reopen_Requires_The_Second_Person_To_Hold_Dual_Control()
    {
        var f = new Fixture();
        await f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day);
        f.Permissions.Revoke(ApproverId, PermissionCatalog.DbKey(Permission.CanApproveDualControlOverride));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => f.UseCase.ReopenAsync(
                Scope, ManagerId, ApproverId, StoreId, Day, "Səhv status düzəldilir"));
    }

    /// <summary>
    /// Eyni adamın hər iki flag-i daşıması «iki şəxs» qaydasını POZMAMALIDIR — səlahiyyət
    /// yoxlaması təkbaşına kifayət deyil, aqreqat kimliyi də müqayisə edir.
    /// </summary>
    [Fact]
    public async Task Reopen_Rejects_The_Same_Person_As_Both_Parties()
    {
        var f = new Fixture();
        f.Permissions.Grant(ManagerId, PermissionCatalog.DbKey(Permission.CanApproveDualControlOverride));
        await f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.ReopenAsync(
                Scope, ManagerId, ManagerId, StoreId, Day, "Səhv status düzəldilir"));
    }

    [Fact]
    public async Task Reopen_Requires_A_Substantive_Reason()
    {
        var f = new Fixture();
        await f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.ReopenAsync(Scope, ManagerId, ApproverId, StoreId, Day, "səhv"));
    }

    [Fact]
    public async Task Reopen_Clears_The_Signature_And_Audits()
    {
        var f = new Fixture();
        await f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day);

        var sheet = await f.UseCase.ReopenAsync(
            Scope, ManagerId, ApproverId, StoreId, Day, "Səhv status düzəldilir");

        Assert.False(sheet.IsConfirmed);
        Assert.Null(sheet.ConfirmedBy);
        Assert.Null(sheet.ConfirmedAt);
        Assert.Contains("attendance_sheet.reopen", f.Audit.Actions);
        Assert.Contains(f.Events.Dispatched, e => e is DailyAttendanceSheetReopenedEvent);
    }

    /// <summary>
    /// Geri açılan tabel CARİ faktlarla yenidən doldurulur — səhvin düzəldilməsi məhz
    /// bunun üçündür (məsələn check-in sonradan təsdiqlənib).
    /// </summary>
    [Fact]
    public async Task Reopen_Refills_From_Current_Facts()
    {
        var f = new Fixture();
        await f.UseCase.ConfirmAsync(Scope, ManagerId, StoreId, Day);

        // WorkerB-nin check-in-i sonradan təsdiqləndi.
        f.Facts.Replace(WorkerB, new AttendanceFact(
            WorkerB, PlannedOff: false, HasVerifiedCheckIn: true, DayIsOver: true));

        var sheet = await f.UseCase.ReopenAsync(
            Scope, ManagerId, ApproverId, StoreId, Day, "Check-in sonradan təsdiqləndi");

        Assert.Equal(AutoAttendanceStatus.Verified,
            sheet.Lines.Single(l => l.EmployeeId == WorkerB).AutoStatus);
        Assert.Equal(0, sheet.MismatchCount);
    }

    /// <summary>Təsdiqlənməmiş tabel geri açıla bilməz — geri alınacaq imza yoxdur.</summary>
    [Fact]
    public async Task Unconfirmed_Sheet_Cannot_Be_Reopened()
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.ReopenAsync(
                Scope, ManagerId, ApproverId, StoreId, Day, "Səhv status düzəldilir"));
    }

    // ─────────────────────────── qeydlər ───────────────────────────

    [Fact]
    public async Task Annotate_Persists_The_Note()
    {
        var f = new Fixture();
        var sheet = await f.UseCase.AnnotateAsync(
            Scope, ManagerId, StoreId, Day, WorkerB, "PIN cihazı işləmirdi, şifahi təsdiq");

        Assert.Equal("PIN cihazı işləmirdi, şifahi təsdiq",
            sheet.Lines.Single(l => l.EmployeeId == WorkerB).ManagerNote);
        Assert.Single(f.Sheets.Saved);
    }

    /// <summary>
    /// Qeyd yenidən doldurma zamanı İTMƏMƏLİDİR — menecer izahı yazdıqdan sonra səhifəni
    /// yeniləyəndə əməyi silinsəydi, ekran istifadəyə yararsız olardı.
    /// </summary>
    [Fact]
    public async Task Notes_Survive_A_Refill()
    {
        var f = new Fixture();
        await f.UseCase.AnnotateAsync(Scope, ManagerId, StoreId, Day, WorkerB, "Xəstəlik vərəqəsi gətirəcək");

        var reopened = await f.UseCase.OpenAsync(Scope, StoreId, Day);

        Assert.Equal("Xəstəlik vərəqəsi gətirəcək",
            reopened.Lines.Single(l => l.EmployeeId == WorkerB).ManagerNote);
    }

    // ═══════════════════════════ test qoşquları ═══════════════════════════

    private sealed class Fixture
    {
        public FakeSheetRepository Sheets { get; } = new();
        public FakeFactProvider Facts { get; } = new();
        public FakePermissionService Permissions { get; } = new();
        public FakeClock Clock { get; } = new();
        public FakeAuditLog Audit { get; } = new();
        public FakeDispatcher Events { get; } = new();
        public DailyAttendanceSheetUseCase UseCase { get; }

        public Fixture()
        {
            Permissions.Grant(ManagerId, PermissionCatalog.DbKey(Permission.CanFillDailyAttendance));
            Permissions.Grant(ApproverId, PermissionCatalog.DbKey(Permission.CanApproveDualControlOverride));
            UseCase = new DailyAttendanceSheetUseCase(Sheets, Facts, Permissions, Clock, Audit, Events);
        }
    }

    private sealed class FakeSheetRepository : IDailyAttendanceSheetRepository
    {
        private readonly Dictionary<(Guid, DateOnly), DailyAttendanceSheet> _rows = new();
        public List<DailyAttendanceSheet> Saved { get; } = new();

        public void Store(DailyAttendanceSheet sheet) => _rows[(sheet.StoreId, sheet.SheetDate)] = sheet;

        public Task<DailyAttendanceSheet?> GetForDayAsync(
            TenantScope tenantScope, Guid storeId, DateOnly sheetDate, CancellationToken ct = default) =>
            Task.FromResult(_rows.TryGetValue((storeId, sheetDate), out var s) ? s : null);

        public Task<IReadOnlyList<DailyAttendanceSheet>> ListUnconfirmedAsync(
            TenantScope tenantScope, DateOnly upToInclusive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DailyAttendanceSheet>>(
                _rows.Values.Where(s => !s.IsConfirmed && s.SheetDate <= upToInclusive).ToList());

        public Task SaveAsync(TenantScope tenantScope, DailyAttendanceSheet sheet, CancellationToken ct = default)
        {
            Store(sheet);
            Saved.Add(sheet);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeFactProvider : IAttendanceFactProvider
    {
        private readonly Dictionary<Guid, AttendanceFact> _facts = new()
        {
            [WorkerA] = new AttendanceFact(WorkerA, PlannedOff: false, HasVerifiedCheckIn: true, DayIsOver: true),
            [WorkerB] = new AttendanceFact(WorkerB, PlannedOff: false, DayIsOver: true),
        };

        public void Clear() => _facts.Clear();
        public void Replace(Guid employeeId, AttendanceFact fact) => _facts[employeeId] = fact;

        public Task<IReadOnlyList<AttendanceFact>> FactsForAsync(
            TenantScope tenantScope, Guid storeId, DateOnly sheetDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AttendanceFact>>(_facts.Values.ToList());
    }

    private sealed class FakePermissionService : IPermissionService
    {
        private readonly HashSet<(Guid, string)> _granted = new();

        public void Grant(Guid userId, string key) => _granted.Add((userId, key));
        public void Revoke(Guid userId, string key) => _granted.Remove((userId, key));

        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(_granted.Contains((userId, permissionKey)));

        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public DateTimeOffset Now { get; set; } = new(2026, 3, 17, 18, 0, 0, TimeSpan.Zero);
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }

    /// <summary>
    /// TAPINTI #20 — tabel qeydinin auditində aktor QEYDİ YAZAN olmalıdır, işçi yox.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>AnnotateAsync</c> audit sətrinin aktor sahəsinə
    /// <c>employeeId</c> yazırdı. Audit «kim etdi» sualına səhv cavab verirdi: qeydi yazan
    /// menecer izdən tamamilə çıxırdı, işçi isə özünün yazmadığı qeydin müəllifi kimi
    /// görünürdü. Qonşu <c>SetManagerNoteAsync</c> onsuz da düzgün idi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Annotate_Writes_The_Manager_As_The_Audit_Actor_Not_The_Employee()
    {
        var f = new Fixture();

        await f.UseCase.AnnotateAsync(Scope, ManagerId, StoreId, Day, WorkerA, "Həkim arayışı gətirib");

        var entry = Assert.Single(f.Audit.Entries, e => e.Action.StartsWith("attendance_sheet.annotate", StringComparison.Ordinal));
        Assert.Equal(ManagerId, entry.Actor);
        Assert.NotEqual(WorkerA, entry.Actor);

        // Hədəf itmir — action açarında qalır (port `entity_id`-ni QƏSDƏN NULL saxlayır).
        Assert.Contains(WorkerA.ToString(), entry.Action, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeAuditLog : IAuditLog
    {
        public List<string> Actions { get; } = new();

        /// <summary>
        /// Aktor da SAXLANILIR. Əvvəl bu qoşqu <c>subjectId</c>-ni atırdı və məhz buna görə
        /// «auditdə aktor kimi işçi yazılır» qüsuru testlərdə heç vaxt görünmürdü.
        /// </summary>
        public List<(string Action, Guid? Actor)> Entries { get; } = new();

        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Actions.Add(action);
            Entries.Add((action, subjectId));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDispatcher : IDomainEventDispatcher
    {
        public List<IDomainEvent> Dispatched { get; } = new();

        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
        {
            Dispatched.AddRange(events);
            return Task.CompletedTask;
        }
    }
}
