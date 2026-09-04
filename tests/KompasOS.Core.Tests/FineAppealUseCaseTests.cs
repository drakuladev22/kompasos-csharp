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
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// K-18 — CƏRİMƏ ETİRAZI AXINI.
///
/// <para>
/// <b>Bu testlərin qoruduğu qüsur:</b> <see cref="FineAppeal"/> aqreqatı və
/// <see cref="Fine.MarkAppealOpened"/> domendə hazır idi, lakin onları çağıran HEÇ NƏ yox idi.
/// Nəticədə <c>Fine.HasOpenAppeal</c> daim <c>false</c> qalırdı və
/// <see cref="Fine.IsExportable"/>-in DÖRDÜNCÜ şərti (M-6) ölü koda çevrilirdi: işçi etiraz
/// edə bilmədən cərimə 72-ci saatda avtomatik ixraca (yəni pul kəsintisinə) düşürdü.
/// </para>
///
/// <para>
/// <b>Ən vacib test — <see cref="Submitting_an_appeal_keeps_the_fine_out_of_the_payroll_export"/>:</b>
/// <c>FineAppealUseCase.SubmitAsync</c>-dəki <c>fine.MarkAppealOpened()</c> sətri silinsə,
/// həmin test dərhal sınır (cərimə pəncərə bağlanan kimi yenidən ixrac oluna bilən olur).
/// </para>
/// </summary>
public class FineAppealUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Employee = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Hr = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Stranger = new("55555555-5555-5555-5555-555555555555");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private const string Reason = "Kameranın saatı səhv idi, mən vaxtında qayıtmışdım.";
    private const string Note = "Kamera qeydi yoxlandı, işçi haqlıdır.";

    // ═════════════════════════ İŞÇİ TƏRƏFİ ═════════════════════════

    /// <summary>
    /// AXINI SÜBUT EDƏN TEST. Etiraz göndərildikdən sonra 72 saatlıq pəncərə bağlansa BELƏ
    /// cərimə ixraca DÜŞMÜR — çünki qərarsız etiraz var.
    /// </summary>
    [Fact]
    public async Task Submitting_an_appeal_keeps_the_fine_out_of_the_payroll_export()
    {
        var f = new Fixture();
        var fine = f.PublishFine();

        // Etirazdan ƏVVƏL: pəncərə bağlananda cərimə ixraca hazırdır (bu, düzəlişin
        // olmadığı vəziyyətdir — məhz onu bağlayırıq).
        Assert.True(fine.IsExportable(T0.AddHours(100)));

        var submission = await f.UseCase.SubmitAsync(
            f.StoreScope, Tenant, Employee, fine.Id, Reason);

        Assert.Equal(AppealStatus.Pending, submission.Appeal.Status);
        Assert.True(submission.Fine.HasOpenAppeal);

        // Etirazdan SONRA: pəncərə bağlıdır, lakin qərar yoxdur → PUL KƏSİLMİR.
        Assert.False(submission.Fine.IsExportable(T0.AddHours(100)));
    }

    /// <summary>Etiraz sətri REAL saxlanılır — yalnız yaddaşda qalsaydı HR onu görməzdi.</summary>
    [Fact]
    public async Task A_submitted_appeal_is_persisted_and_reaches_the_HR_queue()
    {
        var f = new Fixture();
        var fine = f.PublishFine();

        await f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason);

        var queue = await f.UseCase.ListUndecidedAsync(Tenant, Hr);
        Assert.Single(queue);
        Assert.Equal(fine.Id, queue[0].FineId);
    }

    /// <summary>Sahiblik qapısı: başqasının cəriməsinə etiraz FAIL-CLOSED rədd olunur.</summary>
    [Fact]
    public async Task An_employee_cannot_appeal_someone_elses_fine()
    {
        var f = new Fixture();
        var fine = f.PublishFine();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            f.UseCase.SubmitAsync(f.StoreScope, Tenant, Stranger, fine.Id, Reason));

        Assert.Empty(f.Appeals.Saved);
    }

    /// <summary>72 saatlıq pəncərə bağlıdırsa etiraz qəbul edilmir.</summary>
    [Fact]
    public async Task An_appeal_after_the_window_closed_is_rejected()
    {
        var f = new Fixture(now: T0.AddHours(100));
        var fine = f.PublishFine();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason));
        Assert.Contains("müddəti bitib", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>İcmalda duran (PENDING_REVIEW) cəriməyə etiraz edilə bilməz — o, hələ
    /// işçiyə görünmür və ümumiyyətlə silinə bilər.</summary>
    [Fact]
    public async Task An_unpublished_fine_cannot_be_appealed()
    {
        var f = new Fixture();
        var fine = f.IssueFine();   // nəşr EDİLMİR

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason));
    }

    /// <summary>İkinci etiraz bloklanır (<c>fine_appeals.fine_id</c> DB-də də UNIQUE-dir).</summary>
    [Fact]
    public async Task A_second_appeal_for_the_same_fine_is_refused()
    {
        var f = new Fixture();
        var fine = f.PublishFine();
        await f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason));
        Assert.Single(f.Appeals.Saved);
    }

    // ═════════════════════════ HR TƏRƏFİ ═════════════════════════

    /// <summary>İcazə qapısı UI-da deyil, use case-dədir — ekranı yan keçən çağırış da bağlanır.</summary>
    [Fact]
    public async Task Deciding_an_appeal_requires_the_HR_permission()
    {
        var f = new Fixture(allowDecisions: false);
        var fine = f.PublishFine();
        var submission = await f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            f.UseCase.ApproveAsync(f.StoreScope, Tenant, Hr, submission.Appeal.Id, Note));

        // Fail-closed: cərimə TOXUNULMAYIB.
        Assert.Equal(FineStatus.Published, fine.Status);
    }

    /// <summary>Etiraz qəbul olundu → cərimə ləğv olunur və mübahisə bağlanır.</summary>
    [Fact]
    public async Task Approving_an_appeal_reverses_the_fine_and_closes_the_dispute()
    {
        var f = new Fixture();
        var fine = f.PublishFine();
        var submission = await f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason);

        var decision = await f.UseCase.ApproveAsync(
            f.StoreScope, Tenant, Hr, submission.Appeal.Id, Note);

        Assert.Equal(AppealStatus.Approved, decision.Appeal.Status);
        Assert.Equal(FineStatus.Reversed, decision.Fine.Status);
        Assert.True(decision.Fine.Amount.IsZero);
        Assert.False(decision.Fine.HasOpenAppeal);
    }

    /// <summary>Qismən qəbul — məbləğ azaldılır, orijinal qeyd silinmir.</summary>
    [Fact]
    public async Task Approving_with_a_smaller_amount_reduces_the_fine()
    {
        var f = new Fixture();
        var fine = f.PublishFine();
        var submission = await f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason);

        var decision = await f.UseCase.ApproveAsync(
            f.StoreScope, Tenant, Hr, submission.Appeal.Id, Note, new Money(10m));

        Assert.Equal(FineStatus.Reduced, decision.Fine.Status);
        Assert.Equal(10m, decision.Fine.Amount.Amount);
        Assert.Equal(50m, decision.Fine.OriginalAmount.Amount);
    }

    /// <summary>Rədd → cərimə qüvvədə qalır, LAKİN mübahisə bağlanır (ixrac kilidi açılır).</summary>
    [Fact]
    public async Task Rejecting_an_appeal_leaves_the_fine_in_force_but_unlocks_the_export()
    {
        var f = new Fixture();
        var fine = f.PublishFine();
        var submission = await f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason);

        var decision = await f.UseCase.RejectAsync(
            f.StoreScope, Tenant, Hr, submission.Appeal.Id, "Kamera qeydi işçini təkzib edir.");

        Assert.Equal(AppealStatus.Rejected, decision.Appeal.Status);
        Assert.Equal(FineStatus.Published, decision.Fine.Status);
        Assert.False(decision.Fine.HasOpenAppeal);
        Assert.True(decision.Fine.IsExportable(T0.AddHours(100)));
    }

    /// <summary>Vəzifə ayrılığı: işçi öz etirazına özü qərar verə bilməz (domen qaydası).</summary>
    [Fact]
    public async Task An_employee_cannot_decide_their_own_appeal()
    {
        var f = new Fixture();
        var fine = f.PublishFine();
        var submission = await f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason);

        await Assert.ThrowsAsync<DomainRuleException>(() =>
            f.UseCase.ApproveAsync(f.StoreScope, Tenant, Employee, submission.Appeal.Id, Note));
    }

    /// <summary>Server saatı təsdiqlənməyibsə pəncərə hesablana bilmir — axın bloklanır.</summary>
    [Fact]
    public async Task An_untrusted_clock_blocks_the_appeal_flow()
    {
        var f = new Fixture(trust: TimeTrustLevel.Untrusted);
        var fine = f.PublishFine();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            f.UseCase.SubmitAsync(f.StoreScope, Tenant, Employee, fine.Id, Reason));
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private sealed class Fixture
    {
        public Fixture(
            DateTimeOffset? now = null,
            TimeTrustLevel trust = TimeTrustLevel.ServerVerified,
            bool allowDecisions = true)
        {
            Now = now ?? T0;
            UseCase = new FineAppealUseCase(
                Fines, Appeals,
                allowDecisions ? AlwaysAllowPermissions.Instance : new DenyAllPermissions(),
                new FixedClock(Now, trust),
                new NoopDispatcher(),
                new NoopAudit());
        }

        public DateTimeOffset Now { get; }
        public FakeFineRepo Fines { get; } = new();
        public FakeAppealRepo Appeals { get; } = new();
        public FineAppealUseCase UseCase { get; }

#pragma warning disable CS0618 // test scope-u
        public StoreScope StoreScope { get; } =
            StoreScope.ForTests(TenantScope.ForTests(Tenant), Store);
#pragma warning restore CS0618

        /// <summary>Nəşr OLUNMAMIŞ cərimə (icmalda).</summary>
        public Fine IssueFine()
        {
            var fine = Fine.Issue(
                Guid.NewGuid(), Tenant, Employee, Store, FineSource.AutoDelay,
                new Money(50m), T0, leaveRequestId: Guid.NewGuid());
            Fines.Store[fine.Id] = fine;
            return fine;
        }

        /// <summary>Nəşr olunmuş cərimə — 72 saatlıq etiraz pəncərəsi T0-dan açılır.</summary>
        public Fine PublishFine()
        {
            var fine = IssueFine();
            fine.Publish(Hr, T0, appealWindowHours: 72);
            return fine;
        }
    }

    private sealed class FakeFineRepo : IFineRepository
    {
        public Dictionary<Guid, Fine> Store { get; } = new();
        public List<Guid> Saved { get; } = new();

        public Task<Fine?> GetByIdAsync(Guid fineId, CancellationToken ct = default)
            => Task.FromResult(Store.TryGetValue(fineId, out var f) ? f : null);

        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid key, CancellationToken ct = default)
            => Task.FromResult<Fine?>(null);

        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid tenantId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());

        public Task SaveAsync(Fine fine, CancellationToken ct = default)
        {
            Store[fine.Id] = fine;
            Saved.Add(fine.Id);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Yaddaşdakı <c>fine_appeals</c>. <c>fine_id</c> UNIQUE məhdudiyyəti QƏSDƏN
    /// modelləşdirilmir — use case onu onsuz da öncədən yoxlayır və testlərdən biri məhz
    /// həmin ön-yoxlamanı sınayır.
    /// </summary>
    private sealed class FakeAppealRepo : IFineAppealRepository
    {
        public Dictionary<Guid, FineAppeal> Saved { get; } = new();

        public Task<FineAppeal?> GetByFineAsync(TenantScope scope, Guid fineId, CancellationToken ct = default)
            => Task.FromResult(Saved.Values.FirstOrDefault(a => a.FineId == fineId));

        public Task<FineAppeal?> GetByIdAsync(TenantScope scope, Guid appealId, CancellationToken ct = default)
            => Task.FromResult(Saved.TryGetValue(appealId, out var a) ? a : null);

        public Task<IReadOnlyList<FineAppeal>> ListUndecidedAsync(TenantScope scope, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<FineAppeal>>(
                Saved.Values.Where(a => !a.Status.IsDecided()).ToList());

        public Task<IReadOnlyList<FineAppeal>> ListForEmployeeAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<FineAppeal>>(
                Saved.Values.Where(a => a.EmployeeId == employeeId).ToList());

        public Task SaveAsync(TenantScope scope, FineAppeal appeal, CancellationToken ct = default)
        {
            Saved[appeal.Id] = appeal;
            return Task.CompletedTask;
        }
    }

    private sealed class DenyAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string key, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        private readonly TimeTrustLevel _trust;
        public FixedClock(DateTimeOffset now, TimeTrustLevel trust) { _now = now; _trust = trust; }
        public Task<(DateTimeOffset, TimeTrustLevel)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((_now, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IDomainEvent e, CancellationToken ct = default) => Task.CompletedTask;
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> e, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subject, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
