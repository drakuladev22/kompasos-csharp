using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Services.Kiosk;
using KompasOS.UI.ViewModels.MyDay;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using LeaveRequestAggregate = KompasOS.Core.Domain.Leaves.LeaveRequest;
using LeaveStatus = KompasOS.Core.Domain.Leaves.LeaveStatus;

namespace KompasOS.UI.Tests;

/// <summary>
/// «Şəxsi kabinet» fasilə axını — sahibin tələbi (2026-09-26): «Fasiləyə çıx» → PIN → üz →
/// növ → kiosk kimi fasilə ekranı + geri sayım → qayıdış PIN + üz ilə.
///
/// <para>
/// <b>Nə sınmışdı:</b> növ seçiləndən sonra ekran «eyni yerə qayıdırdı» — nəticə mətni
/// dərhal sonrakı yeniləmə ilə silinirdi, soyuma rəddi də görünmürdü. Üstəlik davamiyyət
/// hadisəsi soyuma yoxlanmamışdan ƏVVƏL yazılırdı. Bu testlər ekranın REAL
/// <see cref="MyDayViewModel"/> və REAL <see cref="LeaveVerificationUseCase"/> ilə
/// davranışını yoxlayır — yalnız modallar və portlar əvəz olunur.
/// </para>
/// </summary>
public class MyDayBreakFlowTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Store = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly Guid Employee = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
    private static readonly Guid SomeoneElse = Guid.Parse("cccccccc-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset T0 = new(2026, 9, 26, 9, 0, 0, TimeSpan.Zero);

    private const string OwnPin = "1234";
    private const string ForeignPin = "9999";

    // ───────────────────────── ÇIXIŞ ─────────────────────────

    [Fact]
    public async Task Break_start_asks_pin_then_face_then_type_and_opens_the_lock_screen()
    {
        var f = new Fixture();

        await f.Vm.StartBreakAsync();

        Assert.Equal(new[] { "pin", "face:Step1", "type", "lock" }, f.Steps);

        var leave = Assert.Single(f.Repo.All.Values);
        Assert.Equal(LeaveStatus.Outside, leave.Status);
        Assert.Equal(15, leave.AllowanceMinutes);

        Assert.Equal(new[] { AttendanceEventType.BreakStart }, f.Attendance.Types);

        var shown = Assert.Single(f.ShownLocks);
        Assert.Contains("15", shown.AllowanceText, StringComparison.Ordinal);
        Assert.False(shown.CanClose);
    }

    [Fact]
    public async Task Cooldown_refusal_is_shown_and_nothing_is_written()
    {
        var f = new Fixture();
        // Defolt ümumi soyuma 10 dəqiqədir (BREAK_COOLDOWN_MINUTES); son fasilə 2 dəq əvvəl bitib.
        f.Quotas.LastLeaveEnd = T0.AddMinutes(-2);

        await f.Vm.StartBreakAsync();

        Assert.Empty(f.Repo.All);
        Assert.Empty(f.ShownLocks);
        // Əvvəl BREAK_START soyuma yoxlanmamışdan ƏVVƏL yazılırdı — rədd olunan fasilə
        // jurnalda «çıxdı» kimi qalırdı.
        Assert.Empty(f.Attendance.Types);

        Assert.NotNull(f.Vm.StatusMessage);
        Assert.Contains("8 dəqiqə", f.Vm.StatusMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_the_pin_writes_nothing()
    {
        var f = new Fixture { Pin = null };

        await f.Vm.StartBreakAsync();

        Assert.Equal(new[] { "pin" }, f.Steps);
        Assert.Empty(f.Repo.All);
        Assert.Empty(f.Attendance.Types);
    }

    [Fact]
    public async Task Cancelling_the_type_writes_nothing_and_says_so()
    {
        var f = new Fixture { PickFirstType = false };

        await f.Vm.StartBreakAsync();

        Assert.Empty(f.Repo.All);
        Assert.Empty(f.Attendance.Types);
        Assert.Contains("seçilmədi", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Someone_elses_pin_does_not_open_a_break_in_my_name()
    {
        var f = new Fixture { Pin = ForeignPin };

        await f.Vm.StartBreakAsync();

        Assert.Empty(f.Repo.All);
        Assert.Contains("başqa işçiyə", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Face_refusal_at_start_opens_nothing()
    {
        var f = new Fixture();
        f.FaceRefusal[FaceGatePoint.Step1] = "Üz tanınmadı";

        await f.Vm.StartBreakAsync();

        Assert.Empty(f.Repo.All);
        Assert.Empty(f.ShownLocks);
        Assert.Equal("Üz tanınmadı", f.Vm.StatusMessage);
    }

    // ───────────────────────── QAYIDIŞ ─────────────────────────

    [Fact]
    public async Task Return_needs_pin_then_face_and_records_the_return()
    {
        var f = new Fixture();
        f.OnLockShown = async lockVm =>
        {
            f.Clock.Now = T0.AddMinutes(12);
            await lockVm.SubmitPinAsync(OwnPin);
        };

        await f.Vm.StartBreakAsync();

        Assert.Equal(new[] { "pin", "face:Step1", "type", "lock", "face:Step2" }, f.Steps);

        var shown = Assert.Single(f.ShownLocks);
        Assert.True(shown.IsCompleted);

        var leave = Assert.Single(f.Repo.All.Values);
        Assert.Equal(LeaveStatus.PendingReturnVerification, leave.Status);
        Assert.Equal(new[] { AttendanceEventType.BreakStart, AttendanceEventType.BreakEnd }, f.Attendance.Types);

        // Nəticə mətni yeniləmədən SONRA da qalır (əvvəl `LoadAsync` onu silirdi).
        Assert.Contains("Qayıdışınız qeyd olundu", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wrong_pin_keeps_the_break_screen_locked()
    {
        var f = new Fixture();
        BreakLockViewModel? seen = null;
        f.OnLockShown = async lockVm =>
        {
            seen = lockVm;
            await lockVm.SubmitPinAsync("0000");
        };

        await f.Vm.StartBreakAsync();

        Assert.NotNull(seen);
        Assert.False(seen!.CanClose);
        Assert.False(string.IsNullOrWhiteSpace(seen.Pad.StatusMessage));
        Assert.Equal(LeaveStatus.Outside, f.Repo.All.Values.Single().Status);
        Assert.DoesNotContain("face:Step2", f.Steps);
    }

    [Fact]
    public async Task Face_refusal_on_return_keeps_the_break_screen_locked()
    {
        var f = new Fixture();
        f.FaceRefusal[FaceGatePoint.Step2] = "Üz tanınmadı — kameraya düz baxın.";
        BreakLockViewModel? seen = null;
        f.OnLockShown = async lockVm =>
        {
            seen = lockVm;
            await lockVm.SubmitPinAsync(OwnPin);
        };

        await f.Vm.StartBreakAsync();

        Assert.False(seen!.CanClose);
        Assert.Equal("Üz tanınmadı — kameraya düz baxın.", seen.Pad.StatusMessage);
        Assert.Equal(LeaveStatus.Outside, f.Repo.All.Values.Single().Status);
        Assert.Equal(new[] { AttendanceEventType.BreakStart }, f.Attendance.Types);
    }

    [Fact]
    public async Task Session_end_closes_the_screen_without_recording_a_return()
    {
        var f = new Fixture();
        f.OnLockShown = _ =>
        {
            f.Lifecycle.RaiseEnded();
            return Task.CompletedTask;
        };

        await f.Vm.StartBreakAsync();

        var shown = Assert.Single(f.ShownLocks);
        Assert.True(shown.IsAborted);
        Assert.False(shown.IsCompleted);
        Assert.Equal(LeaveStatus.Outside, f.Repo.All.Values.Single().Status);
        Assert.Contains("açıq qalır", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    // ───────────────────────── BƏRPA ─────────────────────────

    [Fact]
    public async Task An_open_break_is_restored_on_load_without_asking_the_pin_again()
    {
        var f = new Fixture();
        await f.Leaves.OpenLeaveAsync(Tenant, Employee, Store, employeeIsInStore: true,
            leaveTypeId: StubLeaveTypeCatalog.OfMinutes(30));

        await f.Vm.LoadAsync();

        Assert.Equal(new[] { "lock" }, f.Steps);
        var shown = Assert.Single(f.ShownLocks);
        Assert.Contains("30", shown.AllowanceText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pressing_break_with_an_open_break_restores_it_instead_of_opening_another()
    {
        var f = new Fixture();
        await f.Leaves.OpenLeaveAsync(Tenant, Employee, Store, employeeIsInStore: true,
            leaveTypeId: StubLeaveTypeCatalog.OfMinutes(15));

        await f.Vm.StartBreakAsync();

        Assert.Equal(new[] { "lock" }, f.Steps);
        Assert.Single(f.Repo.All);
    }

    // ───────────────────────── GERİ SAYIM ─────────────────────────

    [Theory]
    [InlineData(10, "20:00", false)]
    [InlineData(30, "00:00", false)]
    [InlineData(31, "+01:00", true)]
    [InlineData(95, "+1:05:00", true)]
    public void Countdown_counts_down_and_then_shows_the_delay(int minutesIn, string expected, bool overdue)
    {
        var (text, isOverdue) = BreakLockViewModel.Describe(T0, 30, T0.AddMinutes(minutesIn));

        Assert.Equal(expected, text);
        Assert.Equal(overdue, isOverdue);
    }

    [Fact]
    public void Zero_allowance_is_overdue_from_the_first_second()
    {
        var (text, overdue) = BreakLockViewModel.Describe(T0, 0, T0.AddSeconds(5));

        Assert.Equal("+00:05", text);
        Assert.True(overdue);
    }

    // ═════════════════════════ QOŞQU ═════════════════════════

    private sealed class Fixture
    {
        public Fixture()
        {
            // xUnit async testə öz SynchronizationContext-ini qoyur və `Post` onda ASİNXRON
            // icra olunur. Prodda isə modal pəncərə öz mesaj dövrünü fırladır, yəni sessiya
            // bitəndə `Abort` ekran bağlanmazdan əvvəl işləyir. Kontekst olmadan kod
            // `Abort`-u birbaşa çağırır — ardıcıllıq prodda olduğu kimi determinist qalır.
            SynchronizationContext.SetSynchronizationContext(null);

            Catalog = new StubLeaveTypeCatalog();
            Leaves = new LeaveVerificationUseCase(
                Repo, Clock, new NoopDispatcher(), new NoopAudit(),
                new FineIssuanceUseCase(new StubFineRepo(), new NoopDispatcher(), Clock, new NoopAudit(), new AllowAllPermissions()),
                new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
                new AllowAllPermissions(), Quotas, Catalog);

            var services = new ServiceCollection();
            services.AddSingleton(Leaves);
            services.AddSingleton(new CatalogManagementUseCase(Catalog, new AllowAllPermissions(), new NoopAudit()));
            services.AddSingleton<ISessionLifecycle>(Lifecycle);
            services.AddSingleton<IServerClock>(Clock);
            var sp = services.BuildServiceProvider();

            var actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
            var tenantScope = TenantScope.ForTests(Tenant);
            actor.SetAuthenticatedActor(
                Employee, SystemRole.Seller, tenantScope, StoreScope.ForTests(tenantScope, Store));
#pragma warning restore CS0618

            Vm = new MyDayViewModel(
                sp, actor, Attendance,
                new EmployeeHomeDataLoader(sp, NullLogger<EmployeeHomeDataLoader>.Instance),
                new FakePinAuth(), new FakeConfig(),
                NullLogger<MyDayViewModel>.Instance)
            {
                PinPrompt = (_, _) => { Steps.Add("pin"); return Pin; },
                ChoicePrompt = (_, _, options) =>
                {
                    Steps.Add("type");
                    return PickFirstType ? options[0].Key : null;
                },
                FaceGate = (_, point) =>
                {
                    Steps.Add("face:" + point);
                    return Task.FromResult(FaceRefusal.TryGetValue(point, out var r) ? r : null);
                },
                ShowBreakLock = (lockVm, _) =>
                {
                    Steps.Add("lock");
                    ShownLocks.Add(lockVm);
                    // Prodda `ShowDialog` burada BLOKLAYIR və qayıdış pəncərənin içində baş
                    // verir. Testdə eyni ardıcıllıq sinxron təqlid olunur.
                    OnLockShown(lockVm).GetAwaiter().GetResult();
                },
            };
        }

        public string? Pin { get; set; } = OwnPin;
        public bool PickFirstType { get; set; } = true;
        public Dictionary<FaceGatePoint, string> FaceRefusal { get; } = new();
        public Func<BreakLockViewModel, Task> OnLockShown { get; set; } = _ => Task.CompletedTask;

        public List<string> Steps { get; } = new();
        public List<BreakLockViewModel> ShownLocks { get; } = new();

        public MutableClock Clock { get; } = new(T0);
        public InMemoryLeaveRepo Repo { get; } = new();
        public TestLeaveQuotas Quotas { get; } = TestLeaveQuotas.Unlimited;
        public StubLeaveTypeCatalog Catalog { get; }
        public FakeAttendance Attendance { get; } = new();
        public FakeLifecycle Lifecycle { get; } = new();
        public LeaveVerificationUseCase Leaves { get; }
        public MyDayViewModel Vm { get; }
    }

    internal sealed class InMemoryLeaveRepo : ILeaveRequestRepository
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
            => ListAwaitingVerificationAsync(t, stores, ct);
        public Task<IReadOnlyList<LeaveRequestAggregate>> ListAwaitingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> stores, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LeaveRequestAggregate>>(
                All.Values.Where(r => r.TenantId == t && r.Status == LeaveStatus.PendingReturnVerification).ToList());
        public Task SaveAsync(LeaveRequestAggregate r, CancellationToken ct = default)
        { All[r.Id] = r; return Task.CompletedTask; }
    }

    internal sealed class FakeAttendance : IAttendanceEventLogger
    {
        public List<AttendanceEventType> Types { get; } = new();
        public Task LogAsync(AttendanceEvent evt, CancellationToken ct = default)
        {
            Types.Add(evt.Type);
            return Task.CompletedTask;
        }
    }

    /// <summary>«1234» — aktorun öz PIN-i; «9999» — başqa işçinin; qalanı səhv.</summary>
    private sealed class FakePinAuth : IKioskPinAuthenticator
    {
        public Task<KioskAuthResult> AuthenticateAsync(Guid tenantId, Guid? storeId, string pin, CancellationToken ct = default)
            => Task.FromResult(pin switch
            {
                OwnPin => new KioskAuthResult(KioskAuthOutcome.Success, EmployeeId: Employee, TenantId: tenantId),
                ForeignPin => new KioskAuthResult(KioskAuthOutcome.Success, EmployeeId: SomeoneElse, TenantId: tenantId),
                _ => new KioskAuthResult(KioskAuthOutcome.InvalidPin, DiagnosticMessage: "PIN səhvdir."),
            });
    }

    internal sealed class FakeLifecycle : ISessionLifecycle
    {
        public bool HasActiveSession => true;
        public Task StartAsync(Guid tenantId, Guid employeeId, SessionProfile profile, CancellationToken ct = default)
            => Task.CompletedTask;
        public void NotifyActivity() { }
        public Task EndAsync(SessionEndReason reason, CancellationToken ct = default) => Task.CompletedTask;
        public event EventHandler<SessionEndedEventArgs>? SessionEnded;

        public void RaiseEnded() =>
            SessionEnded?.Invoke(this, new SessionEndedEventArgs(SessionEndReason.IdleTimeout, "idle"));
    }

    private sealed class FakeConfig : IConfigManager
    {
        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<KompasConfig?>(new KompasConfig(
                PostgresDsn: null, TenantSupabaseUrl: null, TenantSupabaseAnonKey: null,
                VendorSupabaseUrl: null, VendorSupabaseAnonKey: null,
                DeviceUuid: "pc-01", HashPepper: "p", HashPepperPrevious: null, TenantId: Tenant));
        public bool Exists => true;
        public string ConfigFilePath => "(test)";
        public Task WriteTenantIdAsync(Guid tenantId, CancellationToken ct = default) => Task.CompletedTask;
    }

    internal sealed class MutableClock : IServerClock
    {
        public MutableClock(DateTimeOffset now) => Now = now;
        public DateTimeOffset Now { get; set; }
        public Task<(DateTimeOffset, TimeTrustLevel)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }

    private sealed class StubFineRepo : IFineRepository
    {
#pragma warning disable CS0618
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine f, CancellationToken ct = default) => Task.CompletedTask;
#pragma warning restore CS0618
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
