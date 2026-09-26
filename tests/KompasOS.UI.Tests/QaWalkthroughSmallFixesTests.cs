using System;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.ViewModels.Employees;
using KompasOS.UI.ViewModels.Stores;
using KompasOS.UI.ViewModels.Users;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Canlı QA gəzintisinin (2026-09-26) kiçik tapıntıları — hər biri görünən bir qüsur idi.
/// </summary>
public class QaWalkthroughSmallFixesTests
{
    private static EmployeeSummary Seller() =>
        new(Guid.NewGuid(), "QA Satıcı", SystemRole.Seller, "Satıcı", Guid.NewGuid());

    // ─── F10: İstifadəçi İdarəetməsi sətir düymələri ───

    [Fact]
    public void An_active_row_offers_the_active_actions_but_not_restore()
    {
        var row = new EmployeeRow(Seller(), isActive: true, canAct: true);

        Assert.True(row.ShowActiveActions);
        Assert.False(row.ShowReactivate);
    }

    [Fact]
    public void A_deactivated_row_offers_only_restore()
    {
        var row = new EmployeeRow(Seller(), isActive: false, canAct: true);

        Assert.False(row.ShowActiveActions);
        Assert.True(row.ShowReactivate);
    }

    /// <summary>Aktorun öz sətri / eyni-yuxarı pillə — heç bir düymə (əvvəl CEO öz sətrində
    /// «Deaktiv/Şifrə/Rol» görürdü).</summary>
    [Fact]
    public void A_row_the_actor_cannot_act_on_shows_no_actions()
    {
        var active = new EmployeeRow(Seller(), isActive: true, canAct: false);
        var inactive = new EmployeeRow(Seller(), isActive: false, canAct: false);

        Assert.False(active.ShowActiveActions);
        Assert.False(inactive.ShowReactivate);
    }

    // ─── F7: .NET parametr adı istifadəçi mətnində ───

    [Fact]
    public void The_argument_error_shown_to_the_user_has_no_parameter_name()
    {
        var ex = new ArgumentException("Saat qurşağı boş ola bilməz.", "timezone");

        var text = StoreManagementViewModel.WithoutParameterName(ex);

        Assert.Equal("Saat qurşağı boş ola bilməz.", text);
    }

    // ─── F3: PIN ipucu canlı siyasətdən ───

    [Fact]
    public void The_pin_hint_follows_the_live_policy()
    {
        var fixedLength = PinPolicy.From(5, 15, 4, 4);
        var range = PinPolicy.From(5, 15, 4, 6);

        Assert.Equal("Kiosk PIN-i (4 rəqəm)", EmployeeEditViewModel.DescribePin(fixedLength));
        Assert.Equal("Kiosk PIN-i (4–6 rəqəm)", EmployeeEditViewModel.DescribePin(range));
    }
}
