using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.SalesPoints;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services.Kiosk;
using KompasOS.UI.ViewModels.Kiosk;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using IServerClock = KompasOS.Core.UseCases.IServerClock;

namespace KompasOS.UI.Tests;

/// <summary>
/// «Xallar» kartı YALNIZ satış edənlərdədir — Satıcı və Mağaza meneceri (sahibin qərarı,
/// 2026-09-26). Əvvəl kart hər rolun kabinetində görünürdü: CEO, HR, kamera operatoru
/// «0 xal · Növbəti mükafat» görürdü.
/// </summary>
public class PointsCardIsOnlyForSellersTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000009");
    private static readonly Guid Employee = Guid.Parse("cccccccc-0000-0000-0000-000000000009");

    [Theory]
    [InlineData(SystemRole.Seller, true)]
    [InlineData(SystemRole.StoreManager, true)]
    [InlineData(SystemRole.Ceo, false)]
    [InlineData(SystemRole.Admin, false)]
    [InlineData(SystemRole.HrAdmin, false)]
    [InlineData(SystemRole.CameraOperator, false)]
    [InlineData(SystemRole.Root, false)]
    public void Only_store_tier_roles_earn_sales_points(SystemRole role, bool expected)
    {
        Assert.Equal(expected, SalesPointsEligibility.Applies(role));
    }

    /// <summary>Xüsusi adlı satış vəzifəsi («Kassir») mağaza pilləsi bayrağı ilə daxil olur.</summary>
    [Fact]
    public void A_custom_store_tier_position_earns_points_too()
    {
        Assert.True(SalesPointsEligibility.Applies(SystemRole.Admin, isStoreTierPosition: true));
    }

    [Fact]
    public async Task Non_sellers_do_not_see_the_card_and_no_points_query_is_sent()
    {
        var points = new CountingPoints();
        var vm = new EmployeeHomeViewModel { ShowPointsCard = true };

        await Loader(points).LoadAsync(vm, Context(earnsPoints: false));

        Assert.False(vm.ShowPointsCard);
        Assert.Equal(0, points.SummaryReads);
    }

    [Fact]
    public async Task Sellers_see_the_card_with_their_balance()
    {
        var points = new CountingPoints();
        var vm = new EmployeeHomeViewModel();

        await Loader(points).LoadAsync(vm, Context(earnsPoints: true));

        Assert.True(vm.ShowPointsCard);
        Assert.Equal(1, points.SummaryReads);
        Assert.Equal(42, vm.PointsTotal);
    }

    /// <summary>
    /// Defolt KONTEKST kartı GİZLƏDİR (fail-closed): konteksti quran yeni ekran bayrağı
    /// unutsa, kart satış etməyən rola sükutla açılmamalıdır.
    /// </summary>
    [Fact]
    public void The_context_default_hides_the_card()
    {
#pragma warning disable CS0618 // test scope-u
        Assert.False(new KioskHomeContext(TenantScope.ForTests(Tenant), Employee, null).EarnsSalesPoints);
#pragma warning restore CS0618
    }

    /// <summary>Kartın görünüşü həmin bayrağa BAĞLIDIR — bağlantı silinsə kart hamıya görünərdi.</summary>
    [Fact]
    public void The_points_card_visibility_is_bound_to_the_flag()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "KompasOS.UI", "Views", "Kiosk", "EmployeeHomeView.xaml"), Encoding.UTF8);
        var card = System.Text.RegularExpressions.Regex.Match(
            xaml, @"<!-- Xallar.*?-->\s*<materialDesign:Card(?<attrs>[^>]*)>",
            System.Text.RegularExpressions.RegexOptions.Singleline);

        Assert.True(card.Success, "Xal kartı tapılmadı — naxış dəyişibsə test yenilənməlidir.");
        Assert.Contains("ShowPointsCard", card.Groups["attrs"].Value, StringComparison.Ordinal);
    }

    // ─────────────────────────── qoşqu ───────────────────────────

#pragma warning disable CS0618 // test scope-u
    private static KioskHomeContext Context(bool earnsPoints) =>
        new(TenantScope.ForTests(Tenant), Employee, StoreId: null, EarnsSalesPoints: earnsPoints);
#pragma warning restore CS0618

    private static EmployeeHomeDataLoader Loader(CountingPoints points)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPointsEntryRepository>(points);
        services.AddSingleton<IServerClock>(new FixedClock());
        var sp = services.BuildServiceProvider();
        return new EmployeeHomeDataLoader(sp, NullLogger<EmployeeHomeDataLoader>.Instance);
    }

    private sealed class CountingPoints : IPointsEntryRepository
    {
        public int SummaryReads { get; private set; }

        public Task<PointsEntry?> GetByIdAsync(Guid tenantId, Guid entryId, CancellationToken ct = default)
            => Task.FromResult<PointsEntry?>(null);
        public Task SaveAsync(PointsEntry entry, CancellationToken ct = default) => Task.CompletedTask;

        public Task<PointsCardSummary> GetCardSummaryAsync(
            TenantScope tenantScope, Guid employeeId, DateOnly periodStart, DateOnly monthStart,
            CancellationToken ct = default)
        {
            SummaryReads++;
            return Task.FromResult(new PointsCardSummary(42, 5, 100));
        }
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((new DateTimeOffset(2026, 9, 26, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
