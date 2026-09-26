using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.ViewModels;
using KompasOS.UI.ViewModels.Kiosk;
using KompasOS.UI.Views.Kiosk;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using IServerClock = KompasOS.Core.UseCases.IServerClock;

namespace KompasOS.UI.Tests;

/// <summary>
/// Kiosk terminalının qayıdış kilidində geri sayım (sahibin tələbi, 2026-09-26: «kioska da
/// geri sayım əlavə et»).
///
/// <para>
/// Kilid (<see cref="BreakPinDialog"/>) sayğacı YALNIZ icazə sətri açılıbsa göstərir və
/// başlanğıc/güzəşti həmin sətirdən alır — cərimə də məhz onlardan hesablanır. Burada
/// REAL <see cref="KioskShellViewModel"/> + REAL <see cref="LeaveVerificationUseCase"/>
/// işləyir; yalnız modal dialoq əvəz olunur və açılan anda hansı sayğacla açıldığı qeydə alınır.
/// </para>
/// </summary>
public class KioskBreakCountdownTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-0000-0000-0000-0000000000d1");
    private static readonly Guid Employee = Guid.Parse("22222222-0000-0000-0000-0000000000d1");
    private static readonly Guid Store = Guid.Parse("33333333-0000-0000-0000-0000000000d1");
    private static readonly DateTimeOffset T0 = new(2026, 9, 26, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    [Fact]
    public void The_return_lock_counts_down_the_opened_leave()
    {
        var f = new Fixture();

        f.Run(() =>
        {
            f.StartAndSignIn();
            f.RequestBreak();
        });

        var seen = Assert.Single(f.BreakEndCountdowns);
        Assert.NotNull(seen);
        Assert.Equal(T0, seen!.StartedAt);
        // Növ seçilməyib (kataloq yoxdur) → tenant-ın nahar müddəti (defolt) — SERVERİN həlli.
        Assert.Equal(f.ExpectedAllowance, seen.AllowanceMinutes);

        // Axın bitdikdən sonra sayğac təmizlənir — növbəti işçinin kilidinə sızmır.
        Assert.Null(f.ViewModel.CurrentBreakCountdown);
    }

    /// <summary>
    /// İcazə AÇILMAYIBSA (soyuma) sayğac göstərilmir — başlanğıc və güzəşt bəlli deyil,
    /// uydurma rəqəm göstərmək olmaz. Kilidin özü isə əvvəlki kimi açılır.
    /// </summary>
    [Fact]
    public void No_countdown_when_the_leave_was_refused()
    {
        var f = new Fixture();
        f.Quotas.LastLeaveEnd = T0.AddMinutes(-2);   // defolt ümumi soyuma 10 dəq

        f.Run(() =>
        {
            f.StartAndSignIn();
            f.RequestBreak();
        });

        var seen = Assert.Single(f.BreakEndCountdowns);
        Assert.Null(seen);
    }

    // ═════════════════════════ QOŞQU ═════════════════════════

    private sealed class Fixture
    {
        public Fixture()
        {
            var limits = new DefaultOnlySystemLimits();
            var catalog = new StubLeaveTypeCatalog();
            var leaves = new LeaveVerificationUseCase(
                Repo, Clock, new NoopDispatcher(), new NoopAudit(),
                new FineIssuanceUseCase(new NoFines(), new NoopDispatcher(), Clock, new NoopAudit(), new AllowAll()),
                limits, new AllowAll(), Quotas, catalog);

            ExpectedAllowance = ((ISystemLimits)limits)
                .GetIntAsync(TenantScope.Create(Tenant), SystemLimitKey.LunchBreakDurationMinutes)
                .GetAwaiter().GetResult();

            var services = new ServiceCollection();
            services.AddSingleton(leaves);
            services.AddSingleton<ISystemLimits>(limits);
            services.AddSingleton<IServerClock>(Clock);

            ViewModel = new KioskShellViewModel(
                services.BuildServiceProvider(), new MyDayBreakFlowTests.FakeAttendance(), new Auth(), new Config(),
                NullLogger<KioskShellViewModel>.Instance)
            {
                BreakEndRetryDelay = TimeSpan.FromMilliseconds(1),
            };

            ViewModel.CreatePinPadSurface = vm => { PinPad = vm; return null; };
            ViewModel.CreateHomeSurface = vm => { Home = vm; return null; };
            ViewModel.ShowPinPrompt = (mode, _, _, _) =>
            {
                if (mode == BreakPinDialogMode.BreakEnd)
                    BreakEndCountdowns.Add(ViewModel.CurrentBreakCountdown);
                return true;
            };
        }

        public int ExpectedAllowance { get; }
        public List<KioskShellViewModel.BreakCountdown?> BreakEndCountdowns { get; } = new();
        public MyDayBreakFlowTests.MutableClock Clock { get; } = new(T0);
        public MyDayBreakFlowTests.InMemoryLeaveRepo Repo { get; } = new();
        public TestLeaveQuotas Quotas { get; } = TestLeaveQuotas.Unlimited;
        public DispatcherLikeSynchronizationContext Context { get; } = new();
        public KioskShellViewModel ViewModel { get; }
        public KioskPinPadViewModel? PinPad { get; private set; }
        public EmployeeHomeViewModel? Home { get; private set; }

        public void Run(Action body)
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(Context);
            try
            {
                body();
                Context.Pump(TimeSpan.FromMilliseconds(300));
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        }

        public void StartAndSignIn()
        {
            ViewModel.StartOnPinPad();
            Assert.True(Context.PumpUntil(() => PinPad is not null, Patience), "PIN pad açılmadı.");

            foreach (var d in new[] { "1", "2", "3", "4" })
                PinPad!.AppendDigitCommand.Execute(d);
            Assert.True(Context.PumpUntil(() => Home is not null, Patience), "Ana ekran açılmadı.");
        }

        public void RequestBreak()
        {
            Home!.StartBreakCommand.Execute(null);
            Assert.True(Context.PumpUntil(() => BreakEndCountdowns.Count > 0, Patience), "Qayıdış kilidi açılmadı.");
            Context.Pump(TimeSpan.FromMilliseconds(300));
        }
    }

    private sealed class Auth : IKioskPinAuthenticator
    {
        public Task<KioskAuthResult> AuthenticateAsync(Guid tenantId, Guid? storeId, string pin, CancellationToken ct = default)
            => Task.FromResult(new KioskAuthResult(
                KioskAuthOutcome.Success, EmployeeId: Employee, TenantId: tenantId, StoreId: Store,
                Role: SystemRole.Seller, FullName: "Test İşçi", PositionName: "Satıcı"));
    }

    private sealed class Config : IConfigManager
    {
        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<KompasConfig?>(new KompasConfig(
                PostgresDsn: null, TenantSupabaseUrl: null, TenantSupabaseAnonKey: null,
                VendorSupabaseUrl: null, VendorSupabaseAnonKey: null,
                DeviceUuid: "kiosk-01", HashPepper: "pepper", HashPepperPrevious: null, TenantId: Tenant));
        public bool Exists => true;
        public string ConfigFilePath => "(test)";
    }

    private sealed class NoFines : KompasOS.Core.Interfaces.IFineRepository
    {
#pragma warning disable CS0618
        public Task<KompasOS.Core.Domain.Fines.Fine?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<KompasOS.Core.Domain.Fines.Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>>(Array.Empty<KompasOS.Core.Domain.Fines.Fine>());
        public Task SaveAsync(KompasOS.Core.Domain.Fines.Fine f, CancellationToken ct = default) => Task.CompletedTask;
#pragma warning restore CS0618
    }

    private sealed class NoopDispatcher : KompasOS.Core.Interfaces.IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<KompasOS.Core.Domain.IDomainEvent> e, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NoopAudit : KompasOS.Core.UseCases.IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class AllowAll : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }
}
