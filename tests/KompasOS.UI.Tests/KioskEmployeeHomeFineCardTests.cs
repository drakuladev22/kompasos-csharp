using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.UI.ViewModels.Kiosk;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Kiosk işçi ana ekranının «Cərimələr» və «İllik məzuniyyət» kartlarının PROYEKSİYASI.
/// <para>
/// Repozitoriya süzgəci ayrıca test olunur (Infrastructure.Tests); burada yoxlanılan —
/// VM-in gələn sətirləri ekran dəyərlərinə necə çevirməsidir. Kritik hallar: uydurma rəqəm
/// yaranmaması, etiraz sayğacının yalnız AÇIQ pəncərə üçün görünməsi, azaldılmış cərimənin
/// azaldılmış məbləği göstərməsi.
/// </para>
/// </summary>
public class KioskEmployeeHomeFineCardTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Employee = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Store = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Reviewer = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset Now = new(2026, 8, 30, 12, 0, 0, TimeSpan.Zero);

    private static Fine Published(decimal amount, DateTimeOffset publishedAt, int appealWindowHours = 72)
    {
        var f = Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: Tenant,
            employeeId: Employee,
            storeId: Store,
            source: FineSource.AutoDelay,
            amount: new Money(amount),
            issuedAt: publishedAt.AddDays(-1),
            leaveRequestId: Guid.NewGuid());
        f.Publish(Reviewer, publishedAt, appealWindowHours);
        return f;
    }

    [Fact]
    public void Empty_list_shows_zero_and_no_appeal_countdown()
    {
        var vm = new EmployeeHomeViewModel();

        vm.ApplyFines(Array.Empty<Fine>(), Now, timeTrusted: true);

        Assert.Equal(0, vm.FinesCount);
        Assert.Equal("0 ₼", vm.FinesTotalText);
        Assert.Null(vm.LatestFineNote);
        // ƏSAS: cərimə yoxdursa sayğac GÖRÜNMÜR. «Etiraz üçün 0 gün qalıb» mövcud olmayan
        // bir müddətin bitdiyini deyərdi.
        Assert.False(vm.HasAppealCountdown);
    }

    [Fact]
    public void PendingReview_fine_is_ignored_even_if_the_port_leaks_it()
    {
        // Müdafiənin ikinci qatı — port pozulsa belə icmaldakı cərimə ekrana çıxmır.
        var pending = Fine.Issue(
            fineId: Guid.NewGuid(), tenantId: Tenant, employeeId: Employee, storeId: Store,
            source: FineSource.AutoDelay, amount: new Money(25m),
            issuedAt: Now.AddDays(-1), leaveRequestId: Guid.NewGuid());
        var vm = new EmployeeHomeViewModel();

        vm.ApplyFines(new List<Fine> { pending }, Now, timeTrusted: true);

        Assert.Equal(FineStatus.PendingReview, pending.Status);
        Assert.Equal(0, vm.FinesCount);
        Assert.Equal("0 ₼", vm.FinesTotalText);
        Assert.Null(vm.LatestFineNote);
        Assert.False(vm.HasAppealCountdown);
    }

    [Fact]
    public void Published_fine_sets_amount_count_and_appeal_days()
    {
        // Pəncərə nəşrdən 72 saat sonra bağlanır; `Now` nəşrdən 24 saat sonradır → 48 saat
        // qalır → yuxarı yuvarlaqlaşdırma ilə 2 gün.
        var fine = Published(25m, Now.AddHours(-24));
        var vm = new EmployeeHomeViewModel();

        vm.ApplyFines(new List<Fine> { fine }, Now, timeTrusted: true);

        Assert.Equal(1, vm.FinesCount);
        Assert.Equal("25 ₼", vm.FinesTotalText);
        Assert.True(vm.HasAppealCountdown);
        Assert.Equal(2, vm.AppealDaysLeft);
        Assert.NotNull(vm.LatestFineNote);
    }

    [Fact]
    public void Appeal_countdown_is_hidden_when_window_already_closed()
    {
        // Nəşrdən 100 saat keçib, pəncərə 72 saatlıq idi → bağlıdır.
        var fine = Published(25m, Now.AddHours(-100));
        var vm = new EmployeeHomeViewModel();

        vm.ApplyFines(new List<Fine> { fine }, Now, timeTrusted: true);

        Assert.Equal(0, vm.AppealDaysLeft);
        Assert.False(vm.HasAppealCountdown);
        // Cərimə özü yenə görünür — yalnız etiraz hüququ bitib.
        Assert.Equal(1, vm.FinesCount);
    }

    [Fact]
    public void Partial_hours_round_up_so_the_last_day_is_never_shown_as_zero()
    {
        // 4 saat qalıb — «0 gün qalıb» işçini müddətin bitdiyinə inandırardı.
        var fine = Published(25m, Now.AddHours(-68));
        var vm = new EmployeeHomeViewModel();

        vm.ApplyFines(new List<Fine> { fine }, Now, timeTrusted: true);

        Assert.True(vm.HasAppealCountdown);
        Assert.Equal(1, vm.AppealDaysLeft);
    }

    [Fact]
    public void Reversed_fine_contributes_zero_to_the_total()
    {
        var fine = Published(25m, Now.AddHours(-10));
        fine.Reverse(Reviewer, Now.AddHours(-2), "Kamera qeydi səhv oxunub.");
        var vm = new EmployeeHomeViewModel();

        vm.ApplyFines(new List<Fine> { fine }, Now, timeTrusted: true);

        Assert.Equal(0, vm.FinesCount);
        Assert.Equal("0 ₼", vm.FinesTotalText);
        // Sətir yenə göstərilir ki, işçi etirazının nəticəsini görsün.
        Assert.Contains("ləğv edilib", vm.LatestFineNote);
    }

    [Fact]
    public void Reduced_fine_uses_reduced_amount_not_original()
    {
        var fine = Published(40m, Now.AddHours(-10));
        fine.Reverse(Reviewer, Now.AddHours(-2), "Etiraz qismən qəbul olundu.", newAmount: new Money(15m));
        var vm = new EmployeeHomeViewModel();

        vm.ApplyFines(new List<Fine> { fine }, Now, timeTrusted: true);

        Assert.Equal(1, vm.FinesCount);
        Assert.Equal("15 ₼", vm.FinesTotalText);
        Assert.Contains("azaldılıb", vm.LatestFineNote);
    }

    [Fact]
    public void Multiple_open_windows_show_the_soonest_deadline()
    {
        // 2 gün qalan cərimə ilə 1 gün qalan cərimə — işçinin İLK itirəcəyi hüquq göstərilir.
        var later = Published(10m, Now.AddHours(-24));   // 48 saat qalır
        var sooner = Published(20m, Now.AddHours(-60));  // 12 saat qalır
        var vm = new EmployeeHomeViewModel();

        vm.ApplyFines(new List<Fine> { later, sooner }, Now, timeTrusted: true);

        Assert.Equal(2, vm.FinesCount);
        Assert.Equal("30 ₼", vm.FinesTotalText);
        Assert.Equal(1, vm.AppealDaysLeft);
    }

    [Fact]
    public void Untrusted_server_time_hides_the_countdown_and_explains_why()
    {
        var fine = Published(25m, Now.AddHours(-24));
        var vm = new EmployeeHomeViewModel();

        vm.ApplyFines(new List<Fine> { fine }, Now, timeTrusted: false);

        Assert.False(vm.HasAppealCountdown);
        Assert.Equal(0, vm.AppealDaysLeft);
        Assert.False(string.IsNullOrWhiteSpace(vm.FinesStatus));
        // Cərimənin özü gizlədilmir — yalnız müddət sayğacı.
        Assert.Equal(1, vm.FinesCount);
    }

    [Fact]
    public void Missing_leave_balance_is_not_rendered_as_zero_days()
    {
        var vm = new EmployeeHomeViewModel();

        vm.ApplyAnnualLeave(null);

        Assert.Equal(0, vm.AnnualLeaveDaysAvailable);
        // Rəqəm 0-dır, LAKİN status mətni var — XAML rəqəm bloklarını gizlədir və səbəbi
        // göstərir. Boş status «0 gün qaldı» kimi oxunardı.
        Assert.False(string.IsNullOrWhiteSpace(vm.AnnualLeaveStatus));
    }

    [Fact]
    public void Present_leave_balance_fills_the_card_and_clears_the_status()
    {
        var vm = new EmployeeHomeViewModel();

        vm.ApplyAnnualLeave(new AnnualLeaveBalance(
            TenantId: Tenant, EmployeeId: Employee, Year: 2026,
            EntitledDays: 21m, CarriedOverDays: 9m, UsedDays: 8m));

        Assert.Equal(30, vm.AnnualLeaveDaysTotal);
        Assert.Equal(8, vm.AnnualLeaveDaysUsed);
        Assert.Equal(22, vm.AnnualLeaveDaysAvailable);
        Assert.Equal("", vm.AnnualLeaveStatus);
    }

    /// <summary>
    /// Canlı QA (2026-09-28, qa.satici): ay-ay hesablanan hüquq 5.58, istifadə 3, qalıq 2.58.
    /// Kart «3 gün» göstərirdi (yuvarlaqlaşdırma), HR «2.58» — 3 günlük sorğu təsdiqdə «balans
    /// çatmır» ilə düşərdi. İndi hər iki ekran götürülə bilən TAM günü göstərir və üçü toplanır.
    /// </summary>
    [Fact]
    public void A_fractional_balance_shows_the_whole_days_that_can_really_be_taken()
    {
        var vm = new EmployeeHomeViewModel();
        var balance = new AnnualLeaveBalance(
            TenantId: Tenant, EmployeeId: Employee, Year: 2026,
            EntitledDays: 5.58m, CarriedOverDays: 0m, UsedDays: 3m);

        vm.ApplyAnnualLeave(balance);

        Assert.Equal(2, vm.AnnualLeaveDaysAvailable);
        Assert.Equal(5, vm.AnnualLeaveDaysTotal);
        Assert.Equal(3, vm.AnnualLeaveDaysUsed);
        Assert.Equal("2 / 5 gün qalıb",
            new KompasOS.UI.ViewModels.Leaves.AnnualLeaveApprovalRow(
                new KompasOS.Core.Domain.AnnualLeave.AnnualLeaveRequest(
                    Guid.NewGuid(), Tenant, Employee, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3),
                    DateTimeOffset.UnixEpoch),
                "QA Satıcı", 2m, balance).BalanceText);
    }

    [Fact]
    public void Design_preview_data_is_not_used_by_default()
    {
        // Yeni VM heç bir uydurma dəyər DAŞIMIR — `LoadDesignPreviewData()` yalnız açıq
        // çağırışla işə düşür. Regressiya qapağı: kimsə onu yenidən `ShowHome()`-a qoysa,
        // bu test deyil, kod-review tutmalıdır — amma defolt vəziyyət burada kilidlənir.
        var vm = new EmployeeHomeViewModel();

        Assert.Equal(0, vm.FinesCount);
        Assert.Equal("0 ₼", vm.FinesTotalText);
        Assert.Equal(0, vm.PointsTotal);
        Assert.Empty(vm.Tasks);
        Assert.Empty(vm.Announcements);
    }
}
