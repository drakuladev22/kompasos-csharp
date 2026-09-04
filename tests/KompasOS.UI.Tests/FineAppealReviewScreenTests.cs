using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using IServerClock = KompasOS.Core.UseCases.IServerClock;

namespace KompasOS.UI.Tests;

/// <summary>
/// K-18 (HR tərəfi) — «Cərimə İcmalı» ekranı HƏMİŞƏ BOŞ NÖVBƏYƏ baxırdı.
///
/// <para>
/// <b>Qüsur:</b> etiraz göndərən UI yox idi, HR-ın baxış növbəsi də yox idi — yəni
/// <c>fine_appeals</c> cədvəli C# tərəfdən heç vaxt nə yazılır, nə oxunurdu. İşçinin
/// etirazı heç yerə düşmürdü və cərimə 72-ci saatda avtomatik ixraca gedirdi.
/// </para>
///
/// <para>
/// <b>Testlərin ölçdüyü şey:</b> etiraz növbəsi ekranda GÖRÜNÜR, qərar use case-ə gedir və
/// «görmək = səlahiyyət» qapısı işləyir — <c>can_approve_leave_appeal</c> flag-ı olmayan
/// aktor üçün sətirlər ÜMUMİYYƏTLƏ oxunmur (deaktiv halda göstərilmir).
/// </para>
/// </summary>
public class FineAppealReviewScreenTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Employee = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Hr = new("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private const string Reason = "Kameranın saatı səhv idi, mən vaxtında qayıtmışdım.";

    /// <summary>Göndərilmiş etiraz HR-ın ekranında GÖRÜNÜR — əvvəl növbə həmişə boş idi.</summary>
    [Fact]
    public async Task A_submitted_appeal_appears_on_the_HR_review_screen()
    {
        var f = new Fixture();
        await f.EmployeeSubmitsAnAppeal();

        await f.Vm.LoadAsync();

        var row = Assert.Single(f.Vm.Appeals);
        Assert.Equal("İşçi Test", row.EmployeeName);
        Assert.Contains("vaxtında qayıtmışdım", row.Reason, StringComparison.Ordinal);
        Assert.Equal("50.00 AZN", row.AmountText);
        Assert.Contains("işçi etirazı", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// «GÖRMƏK = SƏLAHİYYƏT»: <c>can_approve_leave_appeal</c> olmayan aktor üçün etiraz
    /// növbəsi OXUNMUR da — boş kolleksiya render ediləcək sətir olmaması deməkdir.
    /// </summary>
    [Fact]
    public async Task Without_the_appeal_permission_the_queue_is_not_populated()
    {
        var f = new Fixture(denyAppealReview: true);
        await f.EmployeeSubmitsAnAppeal();

        await f.Vm.LoadAsync();

        Assert.False(f.Vm.CanReviewAppeals);
        Assert.Empty(f.Vm.Appeals);
        Assert.False(f.Vm.ApproveAppealCommand.CanExecute(null));
        Assert.False(f.Vm.RejectAppealCommand.CanExecute(null));
    }

    /// <summary>
    /// Etiraz portu qoşulmayıbsa növbə BOŞ GÖSTƏRİLMİR — səbəb ekrana çıxır. Boş siyahı
    /// fail-silent olardı: HR növbəni boş sanar, işçinin etirazı isə cavabsız qalıb
    /// 72-ci saatda pul kəsintisinə çevrilərdi.
    /// </summary>
    [Fact]
    public async Task An_unsupported_appeal_port_is_surfaced_not_swallowed()
    {
        var f = new Fixture(unsupportedAppealPort: true);

        await f.Vm.LoadAsync();

        Assert.Empty(f.Vm.Appeals);
        Assert.Contains("implement edilməyib", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private sealed class Fixture
    {
        public Fixture(bool denyAppealReview = false, bool unsupportedAppealPort = false)
        {
            var clock = new FixedClock(T0);
            IFineAppealRepository appealRepo = unsupportedAppealPort
                ? new UnsupportedAppealRepo()
                : Appeals;

            AppealsUseCase = new FineAppealUseCase(
                Fines, appealRepo, new AllowAllPermissions(), clock,
                new NoopDispatcher(), new NoopAudit());

            var actor = new CurrentActorContext();
#pragma warning disable CS0618 // test scope-u
            var tenantScope = TenantScope.ForTests(Tenant);
            actor.SetAuthenticatedActor(Hr, SystemRole.HrAdmin, tenantScope, StoreScope.AllStores(tenantScope));
            StoreScope = StoreScope.ForTests(tenantScope, Store);
#pragma warning restore CS0618

            if (denyAppealReview)
                actor.SetOverrides(
                    new HashSet<Permission>(),
                    new HashSet<Permission> { Permission.CanApproveLeaveAppeal });

            Vm = new FinesReviewViewModel(
                Fines, new FakeDirectory(), null!, AppealsUseCase, actor,
                NullLogger<FinesReviewViewModel>.Instance);
        }

        public FakeFineRepo Fines { get; } = new();
        public FakeAppealRepo Appeals { get; } = new();
        public FineAppealUseCase AppealsUseCase { get; }
        public StoreScope StoreScope { get; }
        public FinesReviewViewModel Vm { get; }

        public async Task EmployeeSubmitsAnAppeal()
        {
            var fine = Fine.Issue(
                Guid.NewGuid(), Tenant, Employee, Store, FineSource.AutoDelay,
                new Money(50m), T0, leaveRequestId: Guid.NewGuid());
            fine.Publish(Hr, T0, appealWindowHours: 72);
            Fines.Store[fine.Id] = fine;

            await AppealsUseCase.SubmitAsync(StoreScope, Tenant, Employee, fine.Id, Reason);
        }
    }

    private sealed class FakeDirectory : IEmployeeDirectory
    {
#pragma warning disable CS0618
        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EmployeeSummary>>(new List<EmployeeSummary>
            {
                new(Employee, "İşçi Test", SystemRole.Seller, "Satıcı", Store),
                new(Hr, "HR Test", SystemRole.HrAdmin, "HR", Store),
            });
#pragma warning restore CS0618
    }

    private sealed class FakeFineRepo : IFineRepository
    {
        public Dictionary<Guid, Fine> Store { get; } = new();
#pragma warning disable CS0618
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Store.TryGetValue(id, out var f) ? f : null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default)
            => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine f, CancellationToken ct = default)
        { Store[f.Id] = f; return Task.CompletedTask; }
#pragma warning restore CS0618
    }

    private sealed class FakeAppealRepo : IFineAppealRepository
    {
        public Dictionary<Guid, FineAppeal> Saved { get; } = new();

        public Task<FineAppeal?> GetByFineAsync(TenantScope s, Guid fineId, CancellationToken ct = default)
            => Task.FromResult(Saved.Values.FirstOrDefault(a => a.FineId == fineId));
        public Task<FineAppeal?> GetByIdAsync(TenantScope s, Guid id, CancellationToken ct = default)
            => Task.FromResult(Saved.TryGetValue(id, out var a) ? a : null);
        public Task<IReadOnlyList<FineAppeal>> ListUndecidedAsync(TenantScope s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<FineAppeal>>(
                Saved.Values.Where(a => !a.Status.IsDecided()).ToList());
        public Task<IReadOnlyList<FineAppeal>> ListForEmployeeAsync(TenantScope s, Guid e, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<FineAppeal>>(
                Saved.Values.Where(a => a.EmployeeId == e).ToList());
        public Task SaveAsync(TenantScope s, FineAppeal a, CancellationToken ct = default)
        { Saved[a.Id] = a; return Task.CompletedTask; }
    }

    /// <summary>Portu implement etməyən adapter — defolt <c>NotSupportedException</c> davranışı.</summary>
    private sealed class UnsupportedAppealRepo : IFineAppealRepository { }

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
