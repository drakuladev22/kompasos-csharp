using System;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.UI.ViewModels.Kiosk;
using KompasOS.UI.ViewModels.Leaves;

namespace KompasOS.UI.Tests;

/// <summary>
/// Canlı QA (2026-09-28): (1) işçi illik məzuniyyət sorğusunu göndərəndən sonra kartda heç nə
/// dəyişmirdi və sorğunu təkrarlayırdı; (2) HR ekranında bir həftə əvvəlki sorğu «gözləyir»
/// kimi adi sətir görünürdü.
/// </summary>
public class LeaveCardsShowPendingAndStaleTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Employee = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void Pending_request_is_visible_on_the_card_and_clears_when_gone()
    {
        var vm = new EmployeeHomeViewModel();
        var request = new AnnualLeaveRequest(Guid.NewGuid(), Tenant, Employee, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3),
            new DateTimeOffset(2026, 9, 28, 8, 0, 0, TimeSpan.Zero));

        vm.ApplyAnnualLeavePending(request);
        Assert.Equal("Gözləyən sorğu: 02.11.2026 – 03.11.2026 (HR təsdiqini gözləyir)", vm.AnnualLeavePendingText);

        vm.ApplyAnnualLeavePending(null);
        Assert.Equal("", vm.AnnualLeavePendingText);
    }

    [Fact]
    public void Past_dated_pending_request_is_marked_on_the_hr_screen()
    {
        var request = new AnnualLeaveRequest(Guid.NewGuid(), Tenant, Employee, new DateOnly(2026, 9, 21), new DateOnly(2026, 9, 21),
            new DateTimeOffset(2026, 9, 20, 8, 0, 0, TimeSpan.Zero));

        var stale = new AnnualLeaveApprovalRow(request, "İşçi", 1m, null) { StartsInPast = true };
        var fresh = new AnnualLeaveApprovalRow(request, "İşçi", 1m, null);

        Assert.EndsWith("· keçib", stale.RangeLabel, StringComparison.Ordinal);
        Assert.Equal(fresh.Range, fresh.RangeLabel);
    }
}
