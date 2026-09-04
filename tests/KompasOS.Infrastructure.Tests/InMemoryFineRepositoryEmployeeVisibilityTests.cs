using System;
using System.Linq;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <c>IFineRepository.ListVisibleForEmployeeAsync</c> müqaviləsinin qorunması — kiosk işçi
/// ana ekranının «Cərimələr» kartı bu portdan qidalanır.
/// <para>
/// Bu testlərin varlıq səbəbi: kart əvvəl UYDURMA data göstərirdi («1 cərimə · 25 ₼»).
/// Real mənbəyə keçid iki əks istiqamətli səhv riski gətirir — (a) icmalda olan cəriməni
/// vaxtından əvvəl göstərmək, (b) mövcud cəriməni gizlədib işçinin etiraz müddətini yandırmaq.
/// Aşağıdakı hallar hər ikisini kilidləyir.
/// </para>
/// </summary>
public class InMemoryFineRepositoryEmployeeVisibilityTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Employee = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OtherEmployee = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Store = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Reviewer = Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static Fine NewFine(Guid tenantId, Guid employeeId, decimal amount = 25m)
        => Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: tenantId,
            employeeId: employeeId,
            storeId: Store,
            source: FineSource.AutoDelay,
            amount: new Money(amount),
            issuedAt: DateTimeOffset.UtcNow.AddDays(-1),
            leaveRequestId: Guid.NewGuid());

    [Fact]
    public async Task PendingReview_fine_is_not_visible_to_employee()
    {
        var repo = new InMemoryFineRepository();
        var fine = NewFine(TenantA, Employee);   // Publish çağırılmır → PENDING_REVIEW
        await ((IFineRepository)repo).SaveAsync(TenantScope.Create(TenantA), fine);

        var visible = await repo.ListVisibleForEmployeeAsync(TenantScope.Create(TenantA), Employee);

        Assert.Equal(FineStatus.PendingReview, fine.Status);
        Assert.Empty(visible);
    }

    [Fact]
    public async Task Published_fine_is_visible_with_current_amount()
    {
        var repo = new InMemoryFineRepository();
        var fine = NewFine(TenantA, Employee, 25m);
        fine.Publish(Reviewer, DateTimeOffset.UtcNow.AddHours(-1));
        await ((IFineRepository)repo).SaveAsync(TenantScope.Create(TenantA), fine);

        var visible = await repo.ListVisibleForEmployeeAsync(TenantScope.Create(TenantA), Employee);

        var only = Assert.Single(visible);
        Assert.Equal(FineStatus.Published, only.Status);
        Assert.Equal(25m, only.Amount.Amount);
    }

    [Fact]
    public async Task Reversed_fine_stays_visible_but_amount_is_zero()
    {
        // Ləğv edilmiş cərimə SİYAHIDAN ÇIXARILMIR (dəyişməzlik qaydası: qeyd silinmir) —
        // işçi «etirazım qəbul olundu» nəticəsini görməlidir. Yalnız məbləği 0-a düşür.
        var repo = new InMemoryFineRepository();
        var fine = NewFine(TenantA, Employee, 25m);
        fine.Publish(Reviewer, DateTimeOffset.UtcNow.AddHours(-2));
        fine.Reverse(Reviewer, DateTimeOffset.UtcNow.AddHours(-1), "Kamera qeydi səhv oxunub.");
        await ((IFineRepository)repo).SaveAsync(TenantScope.Create(TenantA), fine);

        var visible = await repo.ListVisibleForEmployeeAsync(TenantScope.Create(TenantA), Employee);

        var only = Assert.Single(visible);
        Assert.Equal(FineStatus.Reversed, only.Status);
        Assert.Equal(0m, only.Amount.Amount);
        // Orijinal məbləğ sübut kimi qalır — göstərilən dəyər isə cari məbləğdir.
        Assert.Equal(25m, only.OriginalAmount.Amount);
    }

    [Fact]
    public async Task Reduced_fine_reports_reduced_amount_not_original()
    {
        var repo = new InMemoryFineRepository();
        var fine = NewFine(TenantA, Employee, 40m);
        fine.Publish(Reviewer, DateTimeOffset.UtcNow.AddHours(-2));
        fine.Reverse(Reviewer, DateTimeOffset.UtcNow.AddHours(-1), "Etiraz qismən qəbul olundu.",
            newAmount: new Money(15m));
        await ((IFineRepository)repo).SaveAsync(TenantScope.Create(TenantA), fine);

        var only = Assert.Single(
            await repo.ListVisibleForEmployeeAsync(TenantScope.Create(TenantA), Employee));

        Assert.Equal(FineStatus.Reduced, only.Status);
        Assert.Equal(15m, only.Amount.Amount);
    }

    [Fact]
    public async Task Another_employees_fine_does_not_leak()
    {
        var repo = new InMemoryFineRepository();
        var others = NewFine(TenantA, OtherEmployee);
        others.Publish(Reviewer, DateTimeOffset.UtcNow.AddHours(-1));
        await ((IFineRepository)repo).SaveAsync(TenantScope.Create(TenantA), others);

        var visible = await repo.ListVisibleForEmployeeAsync(TenantScope.Create(TenantA), Employee);

        Assert.Empty(visible);
    }

    [Fact]
    public async Task Another_tenants_fine_does_not_leak()
    {
        // Eyni employeeId-nin başqa tenant-də sətri olması nəzəri haldır, lakin tenant
        // süzgəci pozulsaydı məhz belə görünərdi — ona görə test bilərəkdən eyni ID işlədir.
        var repo = new InMemoryFineRepository();
        var foreign = NewFine(TenantB, Employee);
        foreign.Publish(Reviewer, DateTimeOffset.UtcNow.AddHours(-1));
        await ((IFineRepository)repo).SaveAsync(TenantScope.Create(TenantB), foreign);

        var visible = await repo.ListVisibleForEmployeeAsync(TenantScope.Create(TenantA), Employee);

        Assert.Empty(visible);
    }

    [Fact]
    public async Task Results_are_ordered_newest_published_first()
    {
        var repo = new InMemoryFineRepository();
        var older = NewFine(TenantA, Employee, 10m);
        older.Publish(Reviewer, DateTimeOffset.UtcNow.AddDays(-5));
        var newer = NewFine(TenantA, Employee, 20m);
        newer.Publish(Reviewer, DateTimeOffset.UtcNow.AddDays(-1));
        await ((IFineRepository)repo).SaveAsync(TenantScope.Create(TenantA), older);
        await ((IFineRepository)repo).SaveAsync(TenantScope.Create(TenantA), newer);

        var visible = await repo.ListVisibleForEmployeeAsync(TenantScope.Create(TenantA), Employee);

        Assert.Equal(new[] { 20m, 10m }, visible.Select(f => f.Amount.Amount).ToArray());
    }

    [Fact]
    public async Task Default_port_implementation_throws_instead_of_returning_empty_list()
    {
        // FAIL-SILENT QADAĞASI: portu implement etməyən adapter boş siyahı qaytarsaydı,
        // cəriməsi olan işçi «cərimə yoxdur» görərdi. Default impl QƏSDƏN istisna atır.
        IFineRepository stub = new PortlessFineRepo();

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            stub.ListVisibleForEmployeeAsync(TenantScope.Create(TenantA), Employee));
    }

    /// <summary>Yalnız köhnə metodları implement edən adapter — default interfeys
    /// implementasiyasının davranışını yoxlamaq üçün.</summary>
    private sealed class PortlessFineRepo : IFineRepository
    {
        public Task<Fine?> GetByIdAsync(Guid fineId, System.Threading.CancellationToken ct = default)
            => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid tenantId, Guid key, System.Threading.CancellationToken ct = default)
            => Task.FromResult<Fine?>(null);
        public Task<System.Collections.Generic.IReadOnlyList<Fine>> ListPendingReviewAsync(
            Guid tenantId, Guid storeId, System.Threading.CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, System.Threading.CancellationToken ct = default) => Task.CompletedTask;
    }
}
