using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Ad günü və «sabah bayramdır» bildirişləri (sahibin sualı, 2026-09-27: «bayram, ad günü
/// bildirişləri notifications-a düşür?» — düşmürdü).
///
/// <para>
/// Yoxlanılır: təbrik ad günü sahibinə, xatırlatma yalnız onun filialına (özündən başqa),
/// bayram hamıya bir gün əvvəl; hər yazı «gündə bir dəfə» rejimindədir (bir neçə kompüter
/// eyni günü emal edir); gün proses daxilində təkrar emal olunmur; doğrulanmamış saatla heç nə
/// yazılmır.
/// </para>
/// </summary>
public class DailyOccasionNotificationWorkerTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Aysel = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Enza = Guid.Parse("55555555-5555-5555-5555-555555555555");

    /// <summary>Bakı günortası — yerli gün qurşaqdan asılı olmadan eyni təqvim günüdür.</summary>
    private static readonly DateTimeOffset Noon = new(2026, 11, 8, 8, 0, 0, TimeSpan.Zero);

    private static DateOnly LocalToday => DateOnly.FromDateTime(Noon.ToLocalTime().DateTime);

    private sealed class Fixture
    {
        public Birthdays Birthdays { get; } = new();
        public Holidays Holidays { get; } = new();
        public Writer Writer { get; } = new();
        public TimeTrustLevel Trust { get; set; } = TimeTrustLevel.ServerVerified;

        public DailyOccasionNotificationWorker Sut() => new(
            Birthdays, Holidays, Writer, new NoConfig(), new Clock(this),
            NullLogger<DailyOccasionNotificationWorker>.Instance);

        private sealed class Clock : IServerClock
        {
            private readonly Fixture _f;
            public Clock(Fixture f) => _f = f;
            public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
                Task.FromResult((Noon, _f.Trust));
        }
    }

    [Fact]
    public async Task A_birthday_greets_the_celebrant_and_reminds_only_their_store()
    {
        var f = new Fixture();
        f.Birthdays.Rows.Add(new EmployeeBirthday(Aysel, "Aysel Məmmədova", LocalToday.Month, LocalToday.Day, Enza));

        await f.Sut().RunDueTenantsAsync(new[] { Tenant });

        var greet = Assert.Single(f.Writer.Personal);
        Assert.Equal(Aysel, greet.Recipient);
        Assert.Contains("Aysel Məmmədova", greet.Content.BodyAz, StringComparison.Ordinal);
        Assert.NotNull(greet.Since);

        var remind = Assert.Single(f.Writer.Bulk);
        Assert.Equal(new[] { Enza }, remind.Stores);
        Assert.Equal(Aysel, remind.Except);
        Assert.Contains("Aysel Məmmədova", remind.Content.TitleAz, StringComparison.Ordinal);
        Assert.Equal(greet.Since, remind.Since);
    }

    /// <summary>Filialsız işçinin «həmkarları» bütün şirkət olardı — yalnız özü təbrik alır.</summary>
    [Fact]
    public async Task A_birthday_without_a_store_only_greets_the_celebrant()
    {
        var f = new Fixture();
        f.Birthdays.Rows.Add(new EmployeeBirthday(Aysel, "Aysel Məmmədova", LocalToday.Month, LocalToday.Day));

        await f.Sut().RunDueTenantsAsync(new[] { Tenant });

        Assert.Single(f.Writer.Personal);
        Assert.Empty(f.Writer.Bulk);
    }

    /// <summary>Pəncərə sabahı da qaytarır (29 fevral qaydası üçün) — sabahkı ad günü bu gün təbrik olunmur.</summary>
    [Fact]
    public async Task Tomorrows_birthday_is_not_celebrated_today()
    {
        var f = new Fixture();
        var tomorrow = LocalToday.AddDays(1);
        f.Birthdays.Rows.Add(new EmployeeBirthday(Aysel, "Aysel Məmmədova", tomorrow.Month, tomorrow.Day, Enza));

        await f.Sut().RunDueTenantsAsync(new[] { Tenant });

        Assert.Empty(f.Writer.Personal);
        Assert.Empty(f.Writer.Bulk);
    }

    [Fact]
    public async Task The_day_before_a_holiday_everyone_is_told()
    {
        var f = new Fixture();
        f.Holidays.Items.Add(new PublicHoliday(LocalToday.AddDays(1), "Dövlət Bayrağı Günü", false));

        await f.Sut().RunDueTenantsAsync(new[] { Tenant });

        var bulk = Assert.Single(f.Writer.Bulk);
        Assert.Null(bulk.Stores);
        Assert.Null(bulk.Except);
        Assert.Contains("Sabah bayramdır", bulk.Content.TitleAz, StringComparison.Ordinal);
        Assert.NotNull(bulk.Since);
    }

    /// <summary>Proqram gün ərzində açıq qalır və hər 30 dəqiqədə tikləyir — gün bir dəfə emal olunur.</summary>
    [Fact]
    public async Task A_day_is_processed_once_per_process()
    {
        var f = new Fixture();
        f.Birthdays.Rows.Add(new EmployeeBirthday(Aysel, "Aysel Məmmədova", LocalToday.Month, LocalToday.Day, Enza));
        var sut = f.Sut();

        await sut.RunDueTenantsAsync(new[] { Tenant });
        await sut.RunDueTenantsAsync(new[] { Tenant });

        Assert.Single(f.Writer.Personal);
    }

    [Fact]
    public async Task Nothing_is_written_with_an_unverified_clock()
    {
        var f = new Fixture { Trust = TimeTrustLevel.Untrusted };
        f.Birthdays.Rows.Add(new EmployeeBirthday(Aysel, "Aysel Məmmədova", LocalToday.Month, LocalToday.Day, Enza));

        await f.Sut().RunDueTenantsAsync(new[] { Tenant });

        Assert.Empty(f.Writer.Personal);
        Assert.Equal(0, f.Birthdays.Calls);
    }

    // ─── saxta portlar ───

    private sealed class Birthdays : IBirthdayDirectory
    {
        public List<EmployeeBirthday> Rows { get; } = new();
        public int Calls { get; private set; }

        public Task<IReadOnlyList<EmployeeBirthday>> ListInWindowAsync(
            TenantScope tenantScope, BirthdayWindow window, CancellationToken ct = default)
        {
            Calls++;
            Assert.Equal(Tenant, tenantScope.TenantId);
            return Task.FromResult<IReadOnlyList<EmployeeBirthday>>(
                Rows.Where(r => BirthdayCalendar.IsInWindow(window, r.Month, r.Day)).ToList());
        }
    }

    private sealed class Holidays : IHolidayCalendarWriter
    {
        public List<PublicHoliday> Items { get; } = new();

        public Task<IReadOnlyList<PublicHoliday>> ListYearAsync(TenantScope scope, int year, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PublicHoliday>>(Items.Where(h => h.Date.Year == year).ToList());
    }

    private sealed class Writer : INotificationWriter
    {
        public List<(Guid Recipient, NotificationContent Content, DateTimeOffset? Since)> Personal { get; } = new();
        public List<(IReadOnlyCollection<Guid>? Stores, Guid? Except, NotificationContent Content, DateTimeOffset? Since)> Bulk { get; } = new();

        public Task<int> WriteAsync(TenantScope scope, Guid recipientId, NotificationContent content,
            CancellationToken ct = default, DateTimeOffset? onceSince = null)
        {
            Personal.Add((recipientId, content, onceSince));
            return Task.FromResult(1);
        }

        public Task<int> WriteToActiveEmployeesAsync(TenantScope scope, IReadOnlyCollection<Guid>? storeIds,
            Guid? exceptEmployeeId, NotificationContent content, CancellationToken ct = default,
            DateTimeOffset? onceSince = null)
        {
            Bulk.Add((storeIds?.ToList(), exceptEmployeeId, content, onceSince));
            return Task.FromResult(1);
        }

        public Task<int> WriteToPermissionHoldersAsync(TenantScope scope, Permission permission,
            Guid? subjectEmployeeId, Guid? storeId, NotificationContent content, CancellationToken ct = default,
            DateTimeOffset? onceSince = null) =>
            throw new InvalidOperationException("Gündəlik bildiriş səlahiyyət sahiblərinə getmir.");
    }

    private sealed class NoConfig : IConfigManager
    {
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasConfig?>(null);
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
    }
}
