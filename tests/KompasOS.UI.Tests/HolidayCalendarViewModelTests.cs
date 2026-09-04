using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Leaves;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

#pragma warning disable CS0618

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 6 — rəsmi bayram təqvimi ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> təqvim portu, Postgres oxucusu, DDL və gün sayımına bağlanma
/// yazılmışdı — lakin cədvələ sətir SALAN heç bir yol yox idi. Bayram dəstəyi
/// hərəkətsiz qalırdı.
/// </para>
/// </summary>
public class HolidayCalendarViewModelTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-7777-7777-7777-000000000001");
    private static readonly Guid Actor = Guid.Parse("bbbbbbbb-7777-7777-7777-000000000001");

    private static (HolidayCalendarViewModel Vm, FakeWriter Writer) Build(
        bool hasPermission = true, bool listThrows = false)
    {
        var writer = new FakeWriter { ListThrows = listThrows };
        var useCase = new HolidayCalendarUseCase(
            writer, new TogglePermissions(hasPermission), new NoopAudit());

        var actor = new CurrentActorContext();
        var scope = TenantScope.ForTests(Tenant);
        actor.SetAuthenticatedActor(Actor, SystemRole.HrAdmin, scope, StoreScope.AllStores(scope));
        if (!hasPermission)
            actor.SetOverrides(
                new HashSet<Permission>(),
                new HashSet<Permission> { Permission.CanManageLeaveBalances });

        var vm = new HolidayCalendarViewModel(
            useCase, actor, NullLogger<HolidayCalendarViewModel>.Instance);
        return (vm, writer);
    }

    // ─────────────── yükləmə ───────────────

    [Fact]
    public async Task Holidays_of_the_selected_year_are_listed()
    {
        var (vm, writer) = Build();
        writer.Seed(2026, new PublicHoliday(new DateOnly(2026, 1, 1), "Yeni il", false));
        vm.Year = 2026;

        await vm.LoadAsync();

        var row = Assert.Single(vm.Holidays);
        Assert.Equal("Yeni il", row.TitleAz);
    }

    /// <summary>
    /// BOŞ təqvim səhv DEYİL, lakin NƏTİCƏSİ var — həmin il sayım bayramsız gedir.
    /// Ekran bunu susmaqla keçməməlidir.
    /// </summary>
    [Fact]
    public async Task An_empty_year_says_what_it_means_for_the_calculation()
    {
        var (vm, _) = Build();
        vm.Year = 2030;

        await vm.LoadAsync();

        Assert.Empty(vm.Holidays);
        Assert.Contains("şənbə/bazar", vm.StatusMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_failure_is_surfaced()
    {
        var (vm, _) = Build(listThrows: true);

        await vm.LoadAsync();

        Assert.Contains("oxunmadı", vm.StatusMessage!, StringComparison.Ordinal);
    }

    // ─────────────── əlavə / sil ───────────────

    [Fact]
    public async Task Adding_a_holiday_persists_it_and_clears_the_form()
    {
        var (vm, writer) = Build();
        vm.Year = 2026;
        vm.NewDate = new DateTime(2026, 3, 20);
        vm.NewTitle = "Novruz";
        vm.NewIsObserved = true;

        await vm.AddCommand.ExecuteAsync(null);

        Assert.Contains(writer.All, h => h.Date == new DateOnly(2026, 3, 20) && h.IsObserved);
        Assert.Equal(string.Empty, vm.NewTitle);   // form təmizləndi
        Assert.False(vm.NewIsObserved);
    }

    /// <summary>Qısa ad BAZAYA getmir — DB CHECK onsuz da rədd edərdi, lakin səbəbsiz.</summary>
    [Fact]
    public async Task A_too_short_title_is_rejected_before_the_database()
    {
        var (vm, writer) = Build();
        vm.NewTitle = "X";

        await vm.AddCommand.ExecuteAsync(null);

        Assert.Empty(writer.All);
        Assert.Contains("simvol", vm.StatusMessage!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Təkrar tarix «əlavə edildi» DEMİR — HR eyni günü iki adla yazmağa çalışırsa,
    /// hansının qaldığını bilməlidir.
    /// </summary>
    [Fact]
    public async Task A_duplicate_date_reports_that_it_already_exists()
    {
        var (vm, writer) = Build();
        writer.Seed(2026, new PublicHoliday(new DateOnly(2026, 1, 1), "Yeni il", false));
        vm.Year = 2026;
        vm.NewDate = new DateTime(2026, 1, 1);
        vm.NewTitle = "Başqa ad";

        await vm.AddCommand.ExecuteAsync(null);

        Assert.Single(writer.All);
        Assert.Contains("artıq təqvimdədir", vm.StatusMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removing_the_selected_holiday_deletes_it()
    {
        var (vm, writer) = Build();
        writer.Seed(2026, new PublicHoliday(new DateOnly(2026, 1, 1), "Yeni il", false));
        vm.Year = 2026;
        await vm.LoadAsync();
        vm.Selected = vm.Holidays[0];

        await vm.RemoveCommand.ExecuteAsync(null);

        Assert.Empty(writer.All);
    }

    [Fact]
    public async Task Removing_without_a_selection_does_nothing()
    {
        var (vm, writer) = Build();
        writer.Seed(2026, new PublicHoliday(new DateOnly(2026, 1, 1), "Yeni il", false));

        await vm.RemoveCommand.ExecuteAsync(null);

        Assert.Single(writer.All);
        Assert.Contains("seçin", vm.StatusMessage!, StringComparison.Ordinal);
    }

    // ─────────────── səlahiyyət ───────────────

    /// <summary>
    /// «Görmək = səlahiyyət»: flag olmayanda panel gizlənir VƏ runtime-da əməliyyat
    /// bloklanır — fərdi DENY override ekran açıq qalarkən qüvvəyə minə bilər.
    /// </summary>
    [Fact]
    public async Task Without_the_permission_nothing_is_written()
    {
        var (vm, writer) = Build(hasPermission: false);
        vm.NewTitle = "Novruz";

        await vm.AddCommand.ExecuteAsync(null);

        Assert.False(vm.CanManage);
        Assert.Empty(writer.All);
        Assert.Contains("səlahiyyət", vm.StatusMessage!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Cədvəl hələ yaradılmayıbsa səbəb AÇIQ deyilir — «xəta baş verdi» operatoru
    /// heç yerə aparmazdı.
    /// </summary>
    [Fact]
    public async Task A_missing_table_explains_the_migration_step()
    {
        var (vm, writer) = Build();
        writer.TableMissing = true;
        vm.NewTitle = "Novruz";

        await vm.AddCommand.ExecuteAsync(null);

        Assert.Contains("migrations", vm.StatusMessage!, StringComparison.Ordinal);
    }

    // ─────────────── qoşqu ───────────────

    private sealed class FakeWriter : IHolidayCalendarWriter
    {
        private readonly List<PublicHoliday> _rows = new();

        public bool ListThrows { get; init; }
        public bool TableMissing { get; set; }
        public IReadOnlyList<PublicHoliday> All => _rows;

        public void Seed(int year, params PublicHoliday[] rows) => _rows.AddRange(rows);

        public Task<IReadOnlyList<PublicHoliday>> ListYearAsync(
            TenantScope scope, int year, CancellationToken ct = default)
        {
            if (ListThrows) throw new InvalidOperationException("baza qoşulmayıb");
            return Task.FromResult<IReadOnlyList<PublicHoliday>>(
                _rows.Where(r => r.Date.Year == year).OrderBy(r => r.Date).ToList());
        }

        public Task<bool> AddAsync(
            TenantScope scope, DateOnly date, string titleAz, bool isObserved, Guid createdBy,
            CancellationToken ct = default)
        {
            if (TableMissing)
                throw new NotSupportedException(
                    "kompasos.public_holidays cədvəli canlı sxemdə mövcud deyil — " +
                    "installer/migrations/003-db-switch-and-reminders.sql tətbiq edilməlidir.");

            if (_rows.Any(r => r.Date == date)) return Task.FromResult(false);
            _rows.Add(new PublicHoliday(date, titleAz, isObserved));
            return Task.FromResult(true);
        }

        public Task<bool> RemoveAsync(TenantScope scope, DateOnly date, CancellationToken ct = default)
            => Task.FromResult(_rows.RemoveAll(r => r.Date == date) > 0);
    }

    private sealed class TogglePermissions : IPermissionService
    {
        private readonly bool _granted;
        public TogglePermissions(bool granted) => _granted = granted;

        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default)
            => Task.FromResult(_granted);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NoopAudit : KompasOS.Core.UseCases.IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
