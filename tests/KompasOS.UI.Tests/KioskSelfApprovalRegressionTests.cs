using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using LeaveRequestAggregate = KompasOS.Core.Domain.Leaves.LeaveRequest;
using LeaveStatus = KompasOS.Core.Domain.Leaves.LeaveStatus;

namespace KompasOS.UI.Tests;

/// <summary>
/// K-15 — İŞÇİ ÖZ CHECK-IN-İNİ ÖZÜ TƏSDİQLƏYİRDİ (SEC-001 vəzifə ayrılığının pozuntusu).
///
/// <para>
/// <b>Qüsur:</b> <c>KioskMainView</c>-də «Kamera təsdiqi → TƏSDİQ» düyməsi
/// <c>KioskViewModel.SimulateVerified</c> əmrini çağırırdı və işçini bir kliklə
/// <see cref="WorkerState.OnDuty"/>-yə keçirirdi. Kamera operatoru tamamilə yan keçilirdi,
/// vəziyyət maşını isə mənasızlaşırdı. Üstəlik ekranın heç bir use case asılılığı yox idi —
/// DB-yə heç nə yazılmırdı.
/// </para>
///
/// <para>
/// <b>Testlərin ölçdüyü şey:</b> «bu ekranda işçinin öz təsdiqini verə biləcəyi HEÇ BİR yol
/// yoxdur». <see cref="No_command_on_the_screen_can_confirm_the_workers_own_return"/> əmr
/// adlarına bağlı deyil — EKRANDAKI BÜTÜN əmrləri icra edir və vəziyyətin dəyişmədiyini
/// yoxlayır, yəni gələcəkdə başqa adla əlavə ediləcək «təsdiq» düyməsi də tutulur.
/// </para>
/// </summary>
public class KioskSelfApprovalRegressionTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Employee = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid CameraOperator = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────────── struktur: silinmiş əmr geri qayıtmasın ───────────────────

    /// <summary>
    /// Öz-özünü təsdiqləyən əmr ARTIQ YOXDUR. Ad üzrə yoxlama qəsdəndir: qüsur məhz
    /// <c>SimulateVerified</c> adı ilə mövcud idi və eyni adın «müvəqqəti demo üçün»
    /// geri qaytarılması ən ehtimallı reqressiyadır.
    /// </summary>
    [Fact]
    public void The_simulate_verified_command_no_longer_exists()
    {
        var names = typeof(KioskViewModel)
            .GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Select(m => m.Name)
            .ToList();

        Assert.DoesNotContain(names, n => n.Contains("SimulateVerified", StringComparison.Ordinal));
    }

    /// <summary>XAML-də də qalıq binding olmamalıdır — silinmiş əmrə binding SÜKUTLA
    /// işləməyən düymə yaradır və qüsur «düzəldilmiş» görünərkən ekranda qalır.</summary>
    [Fact]
    public void The_kiosk_view_does_not_bind_a_self_approval_command()
    {
        var xaml = File.ReadAllText(FindKioskViewXaml());
        Assert.DoesNotContain("SimulateVerified", xaml, StringComparison.Ordinal);
    }

    // ─────────────────── davranış: təsdiq başqa şəxsdədir ───────────────────

    /// <summary>
    /// YÜKDAŞIYAN TEST. İşçi «Qayıtdım» deyəndən sonra ekrandakı BÜTÜN əmrlər icra olunur —
    /// heç biri onu <see cref="WorkerState.OnDuty"/>-yə qaytara bilmir.
    /// </summary>
    [Fact]
    public async Task No_command_on_the_screen_can_confirm_the_workers_own_return()
    {
        var f = new Fixture();
        await f.WorkerGoesOnLeaveAndClaimsReturn();

        Assert.Equal(WorkerState.OnLeave, f.Vm.State);
        Assert.True(f.Vm.IsAwaitingOperator);

        foreach (var command in EveryCommandOf(f.Vm))
        {
            command.Execute(null);
            await f.Drain();

            Assert.Equal(WorkerState.OnLeave, f.Vm.State);
            Assert.True(f.Vm.IsAwaitingOperator);
        }
    }

    /// <summary>
    /// Vəziyyəti YALNIZ kamera operatorunun təsdiqi dəyişir — və bu, ekranın DB-dən
    /// oxuduğu FAKTdır, istifadəçi kliki deyil.
    /// </summary>
    [Fact]
    public async Task Only_the_camera_operators_verification_puts_the_worker_back_on_duty()
    {
        var f = new Fixture();
        await f.WorkerGoesOnLeaveAndClaimsReturn();

        var open = f.Repo.All.Values.Single();
        var verified = await f.Leaves.VerifyReturnAsync(
            f.OperatorStoreScope, leaveStoreId: Store,
            tenantId: Tenant, leaveRequestId: open.Id, operatorId: CameraOperator);
        Assert.Equal(LeaveVerificationOutcome.Ok, verified.Outcome);

        await f.Vm.LoadAsync();

        Assert.Equal(WorkerState.OnDuty, f.Vm.State);
        Assert.False(f.Vm.IsAwaitingOperator);
    }

    // ─────────────────── davranış: ekran artıq skeleton deyil ───────────────────

    /// <summary>«İşə başladım» REAL davamiyyət sətri yazır — əvvəl yalnız enum çevrilirdi.</summary>
    [Fact]
    public async Task Starting_the_shift_writes_a_real_attendance_event()
    {
        var f = new Fixture();

        f.Vm.StartShiftCommand.Execute(null);
        await f.Drain();

        Assert.Contains(AttendanceEventType.SessionStart, f.Attendance.Written);
        Assert.Equal(WorkerState.OnDuty, f.Vm.State);
    }

    /// <summary>
    /// Davamiyyət yazısı DÜŞƏNDƏ şift AÇIQ SAYILMIR və səbəb ekranda görünür — uydurma
    /// «uğur» göstərmək işçini qeydə alınmamış iş günü ilə qoyardı.
    /// </summary>
    [Fact]
    public async Task A_failed_attendance_write_does_not_silently_open_the_shift()
    {
        var f = new Fixture();
        f.Attendance.FailOn.Add(AttendanceEventType.SessionStart);

        f.Vm.StartShiftCommand.Execute(null);
        await f.Drain();

        Assert.NotEqual(WorkerState.OnDuty, f.Vm.State);
        Assert.Contains("qeydə alınmadı", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>«İcazə istəyirəm» REAL <c>LeaveRequest</c> yaradır (STEP 1).</summary>
    [Fact]
    public async Task Requesting_leave_creates_a_real_leave_request()
    {
        var f = new Fixture();
        await f.StartShift();

        // Kataloqda 15 və 30 dəq var; ekran BİRİNCİNİ seçir.
        f.Vm.RequestLeaveCommand.Execute(null);
        await f.Drain();

        var created = Assert.Single(f.Repo.All.Values);
        Assert.Equal(LeaveStatus.Outside, created.Status);
        Assert.Equal(15, created.AllowanceMinutes);
        Assert.Equal(WorkerState.OnLeave, f.Vm.State);
    }

    /// <summary>
    /// ANTİ-FRAUD (tapıntı #21) — <b>işçi öz cərimə güzəştini ÖZÜ təyin edə bilməz.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> bu ekranda aktor işçinin ÖZÜDÜR, və o, «Neçə dəqiqəlik icazə
    /// istəyirsiniz? (rəqəm)» dialoquna istədiyi ədədi yazırdı. Həmin ədəd birbaşa
    /// <c>allowanceMinutes</c> kimi domenə gedirdi, yəni cərimə düsturunun
    /// («max(0, gecikmə) × 2 + istənilən») «istənilən» hissəsini işçi seçirdi: 300 yazan
    /// adam 5 saat cəriməsiz gəzirdi və audit sətri tamamilə normal görünürdü.
    /// </para>
    /// <para>
    /// <b>Bu test niyə vacibdir:</b> əvvəlki test məhz SƏHV davranışı kilidləyirdi
    /// (<c>PromptText → "30"</c> → <c>Assert.Equal(30, …)</c>) — yaşıl test qüsuru QORUYURDU.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Worker_Cannot_Choose_Their_Own_Fine_Grace_Minutes()
    {
        var f = new Fixture();
        await f.StartShift();

        // İşçi 300 dəqiqə «istəsə» belə: sərbəst mətn dialoqu artıq YOXDUR, seçim isə
        // yalnız kataloq sətirləri üzərindədir. İkinci növ (30 dəq) seçilir.
        f.Vm.PromptText = (_, _, _) => "300";
        f.Vm.PickChoice = (_, _, options) => options[1].Key;
        f.Vm.RequestLeaveCommand.Execute(null);
        await f.Drain();

        var created = Assert.Single(f.Repo.All.Values);
        Assert.Equal(30, created.AllowanceMinutes);
        Assert.NotEqual(300, created.AllowanceMinutes);
    }

    /// <summary>
    /// Kataloq boşdursa icazə AÇILMIR və səbəb ekranda görünür — «uydurma güzəşt» yolu
    /// bağlıdır (fail-loud, sükutla 0 və ya təsadüfi rəqəm DEYİL).
    /// </summary>
    [Fact]
    public async Task Empty_Leave_Type_Catalog_Blocks_The_Request_With_A_Visible_Reason()
    {
        var f = new Fixture();
        await f.StartShift();
        f.Catalog.SelectableMinutes = System.Array.Empty<int>();

        f.Vm.RequestLeaveCommand.Execute(null);
        await f.Drain();

        Assert.Empty(f.Repo.All);
        Assert.Contains("kataloqu boşdur", f.Vm.StatusMessage ?? string.Empty, System.StringComparison.OrdinalIgnoreCase);
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    /// <summary>Ekranın parametrsiz əmrləri — ad deyil, TİP üzrə tapılır.</summary>
    private static IEnumerable<ICommand> EveryCommandOf(object vm) =>
        vm.GetType()
          .GetProperties(BindingFlags.Public | BindingFlags.Instance)
          .Where(p => typeof(ICommand).IsAssignableFrom(p.PropertyType))
          .Select(p => (ICommand?)p.GetValue(vm))
          .Where(c => c is not null)!
          .Cast<ICommand>();

    private static string FindKioskViewXaml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views", "Kiosk", "KioskMainView.xaml");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("KioskMainView.xaml tapılmadı — test layihə kökündən işləməlidir.");
    }

    /// <summary>
    /// Ekran REAL <see cref="KioskViewModel"/>-dir və REAL
    /// <see cref="LeaveVerificationUseCase"/> ilə işləyir; yalnız portlar və WPF modalları
    /// əvəz olunur. Vəzifə ayrılığı məhz əsl kodda yoxlanılır.
    /// </summary>
    private sealed class Fixture
    {
        public Fixture()
        {
            var clock = new FixedClock(T0);
            Catalog = new StubLeaveTypeCatalog();
            Leaves = new LeaveVerificationUseCase(
                Repo, clock, new NoopDispatcher(), new NoopAudit(),
                new FineIssuanceUseCase(new StubFineRepo(), new NoopDispatcher(), clock, new NoopAudit(), new AllowAllPermissions()),
                new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
                new AllowAllPermissions(), TestLeaveQuotas.Unlimited, Catalog);

            var appeals = new FineAppealUseCase(
                new StubFineRepo(), new StubAppealRepo(), new AllowAllPermissions(),
                clock, new NoopDispatcher(), new NoopAudit());

            Actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
            var tenantScope = TenantScope.ForTests(Tenant);
            Actor.SetAuthenticatedActor(
                Employee, SystemRole.Seller, tenantScope, StoreScope.ForTests(tenantScope, Store));
            OperatorStoreScope = StoreScope.ForTests(tenantScope, Store);
#pragma warning restore CS0618

            Vm = new KioskViewModel(
                Attendance, Leaves, Repo, new StubFineRepo(), appeals, new FakeDirectory(),
                new FakeConfig(), Actor,
                new CatalogManagementUseCase(Catalog, new AllowAllPermissions(), new NoopAudit()),
                NullLogger<KioskViewModel>.Instance)
            {
                // Pəncərəsiz mühitdə modal açıla bilmir — YALNIZ dialoq nöqtələri əvəzlənir.
                PromptText = (_, _, _) => null,
                // Defolt: siyahıdakı BİRİNCİ növü seçir (kataloqda 15 dəq).
                PickChoice = (_, _, options) => options.Count > 0 ? options[0].Key : null,
                ConfirmEndShift = () => true,
            };
        }

        public StubLeaveTypeCatalog Catalog { get; }
        public InMemoryLeaveRepo Repo { get; } = new();
        public FakeAttendance Attendance { get; } = new();
        public LeaveVerificationUseCase Leaves { get; }
        public CurrentActorContext Actor { get; }
        public StoreScope OperatorStoreScope { get; }
        public KioskViewModel Vm { get; }

        /// <summary>Atəşlə-unut əmrlərin bitməsini gözləyir (əmrlər `Task` qaytarır,
        /// `ICommand.Execute` isə onu gözləmir).</summary>
        public async Task Drain()
        {
            for (var i = 0; i < 20; i++) await Task.Yield();
            await Task.Delay(20);
        }

        public async Task StartShift()
        {
            Vm.StartShiftCommand.Execute(null);
            await Drain();
        }

        public async Task WorkerGoesOnLeaveAndClaimsReturn()
        {
            await StartShift();

            Vm.PromptText = (_, _, _) => "30";
            Vm.RequestLeaveCommand.Execute(null);
            await Drain();
            Vm.PromptText = (_, _, _) => null;

            Vm.ClaimReturnCommand.Execute(null);
            await Drain();
        }
    }

    private sealed class FakeDirectory : IEmployeeDirectory
    {
#pragma warning disable CS0618
        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EmployeeSummary>>(new List<EmployeeSummary>
            {
                new(Employee, "İşçi Test", SystemRole.Seller, "Satıcı", Store),
            });
#pragma warning restore CS0618
    }

    private sealed class FakeConfig : IConfigManager
    {
        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<KompasConfig?>(new KompasConfig(
                PostgresDsn: null, TenantSupabaseUrl: null, TenantSupabaseAnonKey: null,
                VendorSupabaseUrl: null, VendorSupabaseAnonKey: null,
                DeviceUuid: "kiosk-01", HashPepper: "p", HashPepperPrevious: null, TenantId: Tenant));
        public bool Exists => true;
        public string ConfigFilePath => "(test)";
    }

    private sealed class FakeAttendance : IAttendanceEventLogger
    {
        public HashSet<AttendanceEventType> FailOn { get; } = new();
        public List<AttendanceEventType> Written { get; } = new();

        public Task LogAsync(AttendanceEvent evt, CancellationToken ct = default)
        {
            if (FailOn.Contains(evt.Type))
                return Task.FromException(new InvalidOperationException($"{evt.Type} yazılmadı"));
            Written.Add(evt.Type);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryLeaveRepo : ILeaveRequestRepository
    {
        public ConcurrentDictionary<Guid, LeaveRequestAggregate> All { get; } = new();

        public Task<LeaveRequestAggregate?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult(All.Values.FirstOrDefault(r => r.TenantId == t && r.EmployeeId == e && r.Status.IsOpen()));
        public Task<LeaveRequestAggregate?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => GetOpenForEmployeeAsync(t, e, ct);
        public Task<LeaveRequestAggregate?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<IReadOnlyList<LeaveRequestAggregate>> ListPendingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> stores, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LeaveRequestAggregate>>(Array.Empty<LeaveRequestAggregate>());
        public Task SaveAsync(LeaveRequestAggregate r, CancellationToken ct = default)
        { All[r.Id] = r; return Task.CompletedTask; }
    }

    /// <summary>Cərimə portu bu testlərdə mövzu deyil — boş, LAKİN <c>NotSupportedException</c>
    /// atmayan variant (ekranın «Cərimələrim» kartı ayrıca test olunur).</summary>
    private sealed class StubFineRepo : IFineRepository
    {
#pragma warning disable CS0618
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine f, CancellationToken ct = default) => Task.CompletedTask;
#pragma warning restore CS0618
        public Task<IReadOnlyList<Fine>> ListVisibleForEmployeeAsync(
            TenantScope scope, Guid employeeId, Guid? storeId = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
    }

    private sealed class StubAppealRepo : IFineAppealRepository
    {
        public Task<FineAppeal?> GetByFineAsync(TenantScope s, Guid f, CancellationToken ct = default)
            => Task.FromResult<FineAppeal?>(null);
        public Task<FineAppeal?> GetByIdAsync(TenantScope s, Guid a, CancellationToken ct = default)
            => Task.FromResult<FineAppeal?>(null);
        public Task<IReadOnlyList<FineAppeal>> ListUndecidedAsync(TenantScope s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<FineAppeal>>(Array.Empty<FineAppeal>());
        public Task<IReadOnlyList<FineAppeal>> ListForEmployeeAsync(TenantScope s, Guid e, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<FineAppeal>>(Array.Empty<FineAppeal>());
        public Task SaveAsync(TenantScope s, FineAppeal a, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public FixedClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset, TimeTrustLevel)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IDomainEvent e, CancellationToken ct = default) => Task.CompletedTask;
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> e, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class AllowAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }
}
