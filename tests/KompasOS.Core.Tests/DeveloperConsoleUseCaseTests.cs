using System;
using System.Linq;
using KompasOS.Core.Domain.Developer;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 8 — çökmə paneli qruplaşdırması və SLA hesablaması.</summary>
public class DeveloperConsoleUseCaseTests
{
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DeveloperConsoleUseCase Uc = new();

    [Fact]
    public void Crash_Grouping_Prefers_Wider_Impact_Over_Higher_Frequency()
    {
        var records = new[]
        {
            new CrashRecord("fp-lokal", "NRE", "1.0", "tenant-A", T0),
            new CrashRecord("fp-lokal", "NRE", "1.0", "tenant-A", T0),
            new CrashRecord("fp-lokal", "NRE", "1.0", "tenant-A", T0),
            new CrashRecord("fp-lokal", "NRE", "1.0", "tenant-A", T0),
            new CrashRecord("fp-lokal", "NRE", "1.0", "tenant-A", T0),
            new CrashRecord("fp-wide", "IOException", "1.0", "tenant-B", T0),
            new CrashRecord("fp-wide", "IOException", "1.0", "tenant-C", T0),
            new CrashRecord("fp-wide", "IOException", "1.0", "tenant-D", T0),
        };
        var groups = Uc.GroupCrashes(records);
        Assert.Equal("fp-wide", groups[0].Fingerprint);
    }

    [Fact]
    public void Widespread_Threshold_Is_Applied_From_Config()
    {
        var t = new DeveloperConsoleUseCase.Thresholds(WidespreadInstallations: 2);
        var records = new[]
        {
            new CrashRecord("fp", "NRE", "1.0", "A", T0),
            new CrashRecord("fp", "NRE", "1.0", "B", T0),
        };
        var groups = Uc.GroupCrashes(records, t);
        Assert.True(groups[0].IsWidespread);
    }

    [Fact]
    public void Single_Version_Group_Is_Regression()
    {
        var records = new[] { new CrashRecord("fp", "NRE", "1.5", "A", T0) };
        Assert.True(Uc.GroupCrashes(records)[0].IsRegression);
    }

    [Fact]
    public void Top_Limit_Applies_Config_Default()
    {
        var t = new DeveloperConsoleUseCase.Thresholds(DashboardTopLimit: 2);
        var records = Enumerable.Range(0, 5)
            .Select(i => new CrashRecord($"fp{i}", "NRE", "1.0", $"T{i}", T0))
            .ToArray();
        Assert.Equal(2, Uc.TopCrashes(records, t).Count);
    }

    [Fact]
    public void Sla_Met_For_Closed_Under_Deadline()
    {
        var rec = new TicketRecord("t1", "Ten", "s", "CLOSED", T0,
            FirstResponseAt: T0.AddHours(1), ClosedAt: T0.AddHours(5));
        var views = Uc.BuildInbox(new[] { rec }, T0.AddDays(3));
        Assert.Equal(SlaState.Met, views[0].ResolutionSla);
        Assert.Equal(SlaState.Met, views[0].ResponseSla);
    }

    [Fact]
    public void Sla_Breached_For_Open_Past_Deadline()
    {
        var rec = new TicketRecord("t1", "Ten", "s", "OPEN", T0);
        var views = Uc.BuildInbox(new[] { rec }, T0.AddHours(48));
        Assert.Equal(SlaState.Breached, views[0].ResponseSla);
        Assert.Equal(SlaState.Breached, views[0].ResolutionSla);
    }

    [Fact]
    public void Sla_AtRisk_When_In_Warning_Band()
    {
        // response SLA hədəfi 4 saat, at-risk-ratio 0.75 → 3-cü saatda AtRisk
        var rec = new TicketRecord("t1", "Ten", "s", "OPEN", T0);
        var views = Uc.BuildInbox(new[] { rec }, T0.AddHours(3.5));
        Assert.Equal(SlaState.AtRisk, views[0].ResponseSla);
    }

    [Fact]
    public void Inbox_Sorts_Attention_First()
    {
        var breached = new TicketRecord("old-breach", "T", "s", "OPEN", T0);                       // T0 → breach at now
        var fresh = new TicketRecord("fresh", "T", "s", "OPEN", T0.AddHours(30));                  // fresh, on track
        var views = Uc.BuildInbox(new[] { fresh, breached }, T0.AddHours(30));
        Assert.Equal("old-breach", views[0].Record.TicketId);
    }

    [Fact]
    public void Age_Hours_Freezes_At_Close_Time()
    {
        var rec = new TicketRecord("t1", "Ten", "s", "CLOSED", T0, ClosedAt: T0.AddHours(2));
        var v = Uc.BuildInbox(new[] { rec }, T0.AddDays(30))[0];
        Assert.Equal(2.0, v.AgeHours, precision: 3);
    }
}
