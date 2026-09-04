#pragma warning disable CS0618
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Announcements;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// Bayram tarix aralığı (<c>installer/migrations/002-announcement-date-range.sql</c>) və
/// yaxınlaşan ad günləri.
///
/// <para>
/// <b>Ən kritik iki hal:</b> (1) miqrasiya İCRA EDİLMƏYƏNDƏ tarixli elan SÜKUTLA tarixsiz
/// YAZILMAMALIDIR; (2) aralıq bitəndən sonra elan ÖZÜ-ÖZÜNƏ görünməz olmalıdır.
/// </para>
/// </summary>
public class AnnouncementDateRangeTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Author = new("22222222-2222-2222-2222-222222222222");

    // ─────────────────── Aqreqat invariantları ─────────────────── //

    [Fact]
    public void Bitme_Baslangicdan_Evvel_Ola_Bilmez()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new Announcement(
            Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
            AnnouncementScope.All, Array.Empty<Guid>(),
            Utc(2026, 8, 1), Utc(2026, 8, 1),
            startsOn: new DateOnly(2026, 8, 22), endsOn: new DateOnly(2026, 8, 20)));

        Assert.Contains("bitmə", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Tek_Uc_Icaze_Verilir()
    {
        // «Bu tarixdən etibarən» və «bu tarixə qədər» REAL hallardır — qadağan deyil.
        var fromOnly = Make(startsOn: new DateOnly(2026, 8, 20), endsOn: null);
        var toOnly = Make(startsOn: null, endsOn: new DateOnly(2026, 8, 22));

        Assert.True(fromOnly.HasDateRange);
        Assert.True(toOnly.HasDateRange);
    }

    [Fact]
    public void Tarixsiz_Elan_Her_Gun_Gorunur()
    {
        var a = Make(null, null);

        Assert.False(a.HasDateRange);
        Assert.True(a.IsWithinDateRange(new DateOnly(2020, 1, 1)));
        Assert.True(a.IsWithinDateRange(new DateOnly(2099, 12, 31)));
    }

    [Fact]
    public void Araligin_Her_Iki_Ucu_DAXILDIR()
    {
        var a = Make(new DateOnly(2026, 8, 20), new DateOnly(2026, 8, 22));

        Assert.True(a.IsWithinDateRange(new DateOnly(2026, 8, 20)));  // ilk gün
        Assert.True(a.IsWithinDateRange(new DateOnly(2026, 8, 22)));  // son gün
        Assert.False(a.IsWithinDateRange(new DateOnly(2026, 8, 19)));
        Assert.False(a.IsWithinDateRange(new DateOnly(2026, 8, 23)));
    }

    [Fact]
    public void Yalniz_Baslangic_Bu_Tarixden_Etibaren_Demekdir()
    {
        var a = Make(new DateOnly(2026, 8, 20), null);

        Assert.False(a.IsWithinDateRange(new DateOnly(2026, 8, 19)));
        Assert.True(a.IsWithinDateRange(new DateOnly(2030, 1, 1)));
    }

    [Fact]
    public void Yalniz_Bitme_Bu_Tarixe_Qeder_Demekdir()
    {
        var a = Make(null, new DateOnly(2026, 8, 22));

        Assert.True(a.IsWithinDateRange(new DateOnly(2000, 1, 1)));
        Assert.False(a.IsWithinDateRange(new DateOnly(2026, 8, 23)));
    }

    // ─────────────────── Use case: görünmə ─────────────────── //

    [Fact]
    public async Task Bayram_Bitdikden_Sonra_Elan_Gorunmur()
    {
        var repo = new Repo();
        // Server vaxtı 25 avqust; bayram 20–22 avqustda bitib.
        var uc = MakeUc(repo, Utc(2026, 8, 25));

        repo.Candidates.Add(Make(new DateOnly(2026, 8, 20), new DateOnly(2026, 8, 22)));
        repo.Candidates.Add(Make(null, null)); // tarixsiz — qalmalıdır

        var visible = await uc.ListVisibleAsync(Tenant, storeId: null, visibilityDays: 0);

        Assert.Single(visible);
        Assert.False(visible[0].HasDateRange);
    }

    [Fact]
    public async Task Bayram_Basmamisdan_Evvel_Elan_Gorunmur()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, Utc(2026, 8, 19));
        repo.Candidates.Add(Make(new DateOnly(2026, 8, 20), new DateOnly(2026, 8, 22)));

        Assert.Empty(await uc.ListVisibleAsync(Tenant, storeId: null, visibilityDays: 0));
    }

    [Fact]
    public async Task Bayramin_Ilk_Ve_Son_Gunu_Gorunur()
    {
        var repo = new Repo();
        repo.Candidates.Add(Make(new DateOnly(2026, 8, 20), new DateOnly(2026, 8, 22)));

        var first = await MakeUc(repo, Utc(2026, 8, 20)).ListVisibleAsync(Tenant, null, 0);
        var last = await MakeUc(repo, Utc(2026, 8, 22)).ListVisibleAsync(Tenant, null, 0);

        Assert.Single(first);
        Assert.Single(last);
    }

    // ─────────────────── Use case: miqrasiyasız davranış ─────────────────── //

    [Fact]
    public async Task Migrasiyasiz_Bazada_Tarixli_Elan_SUKUTLA_Yazilmir()
    {
        var repo = new Repo { DateRangeSupported = false };
        var uc = MakeUc(repo, Utc(2026, 8, 1));

        var r = await uc.BroadcastAsync(
            StoreScope.AllStores(TenantScope.ForTests(Tenant)),
            Tenant, Author, "Qurban bayramı", "20-22 avqust bayram günləridir",
            AnnouncementScope.All, null, default,
            startsOn: new DateOnly(2026, 8, 20), endsOn: new DateOnly(2026, 8, 22));

        Assert.Equal(AnnouncementOutcome.DateRangeNotSupported, r.Outcome);
        Assert.Null(r.Announcement);
        // Ən vacibi: HEÇ NƏ YAZILMAYIB — «göndərildi» yalanı yoxdur.
        Assert.Empty(repo.All);
    }

    [Fact]
    public async Task Migrasiyasiz_Bazada_Tarixsiz_Elan_ISLEYIR()
    {
        var repo = new Repo { DateRangeSupported = false };
        var uc = MakeUc(repo, Utc(2026, 8, 1));

        var r = await uc.BroadcastAsync(
            StoreScope.AllStores(TenantScope.ForTests(Tenant)),
            Tenant, Author, "Adi bildiriş", "mesaj mətni burada",
            AnnouncementScope.All);

        Assert.Equal(AnnouncementOutcome.Ok, r.Outcome);
        Assert.Single(repo.All);
    }

    [Fact]
    public async Task Migrasiyali_Bazada_Tarixler_Saxlanilir()
    {
        var repo = new Repo { DateRangeSupported = true };
        var uc = MakeUc(repo, Utc(2026, 8, 1));

        var r = await uc.BroadcastAsync(
            StoreScope.AllStores(TenantScope.ForTests(Tenant)),
            Tenant, Author, "Qurban bayramı", "20-22 avqust bayram günləridir",
            AnnouncementScope.All, null, default,
            startsOn: new DateOnly(2026, 8, 20), endsOn: new DateOnly(2026, 8, 22));

        Assert.Equal(AnnouncementOutcome.Ok, r.Outcome);
        Assert.Equal(new DateOnly(2026, 8, 20), r.Announcement!.StartsOn);
        Assert.Equal(new DateOnly(2026, 8, 22), r.Announcement.EndsOn);
    }

    // ─────────────────── Ad günləri (use case qatı) ─────────────────── //

    [Fact]
    public async Task Ad_Gunleri_Yaxinliga_Gore_Siralanir()
    {
        var dir = new BirthdayStub
        {
            Rows =
            {
                new EmployeeBirthday(Guid.NewGuid(), "Uzaq", 9, 10),
                new EmployeeBirthday(Guid.NewGuid(), "Yaxın", 9, 2),
            },
        };
        var uc = MakeUc(new Repo(), Utc(2026, 9, 1), dir);

        var rows = await uc.ListUpcomingBirthdaysAsync(TenantScope.ForTests(Tenant));

        Assert.Equal(new[] { "Yaxın", "Uzaq" }, rows.Select(r => r.FullName).ToArray());
        Assert.Equal(1, rows[0].DaysUntil);
        Assert.Equal(9, rows[1].DaysUntil);
    }

    [Fact]
    public async Task Il_Serhedinde_Yanvar_Ad_Gunu_Dekabrda_Gorunur()
    {
        var dir = new BirthdayStub
        {
            Rows = { new EmployeeBirthday(Guid.NewGuid(), "Yanvarlı", 1, 3) },
        };
        var uc = MakeUc(new Repo(), Utc(2026, 12, 28), dir);

        var rows = await uc.ListUpcomingBirthdaysAsync(TenantScope.ForTests(Tenant));

        Assert.Single(rows);
        Assert.Equal(6, rows[0].DaysUntil);
        Assert.Equal(new DateOnly(2027, 1, 3), rows[0].Occurrence);
        // Porta ötürülən pəncərə DOLANAN olmalıdır — əks halda SQL heç nə qaytarmazdı.
        Assert.True(dir.LastWindow.WrapsYear);
    }

    [Fact]
    public async Task Penceredeye_Dusmeyen_Setir_Atilir()
    {
        // Port (və ya SQL) səhvən uzaq bir tarix qaytarsa, use case onu göstərmir.
        var dir = new BirthdayStub
        {
            Rows = { new EmployeeBirthday(Guid.NewGuid(), "Uzaq", 6, 1) },
        };
        var uc = MakeUc(new Repo(), Utc(2026, 1, 1), dir);

        Assert.Empty(await uc.ListUpcomingBirthdaysAsync(TenantScope.ForTests(Tenant)));
    }

    [Fact]
    public async Task Ad_Gunu_Portu_Yoxdursa_ACIQ_Istisna_Atilir()
    {
        var uc = MakeUc(new Repo(), Utc(2026, 9, 1), birthdays: null);

        // Boş siyahı QAYTARILMIR — «ad günü yoxdur» ilə «port yoxdur» eyni görünərdi.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => uc.ListUpcomingBirthdaysAsync(TenantScope.ForTests(Tenant)));
    }

    // ─────────────────── köməkçilər ─────────────────── //

    private static DateTimeOffset Utc(int y, int m, int d) => new(y, m, d, 9, 0, 0, TimeSpan.Zero);

    private static Announcement Make(DateOnly? startsOn, DateOnly? endsOn) => new(
        Guid.NewGuid(), Tenant, Author, "başlıq", "mesaj mətni",
        AnnouncementScope.All, Array.Empty<Guid>(),
        Utc(2026, 8, 1), Utc(2026, 8, 1),
        startsOn: startsOn, endsOn: endsOn);

    private static AnnouncementUseCase MakeUc(
        Repo repo, DateTimeOffset now, IBirthdayDirectory? birthdays = null) =>
        new(repo, new StaticClock(now), new NoopDispatcher(), new NoopAudit(), birthdays);

    private sealed class Repo : IAnnouncementRepository
    {
        public Dictionary<Guid, Announcement> All { get; } = new();
        public List<Announcement> Candidates { get; } = new();
        public bool DateRangeSupported { get; set; } = true;

        public Task<Announcement?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var a) ? a : null);
        public Task<IReadOnlyList<Announcement>> ListActiveAsync(
            Guid t, Guid? storeId, DateTimeOffset now, int visibilityDays, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(Candidates);
        public Task SaveAsync(Announcement a, CancellationToken ct = default) { All[a.Id] = a; return Task.CompletedTask; }
        public Task<IReadOnlyList<Announcement>> ListForManagementAsync(Guid t, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(All.Values.ToList());
        public Task<bool> SupportsDateRangeAsync(CancellationToken ct = default) =>
            Task.FromResult(DateRangeSupported);
    }

    private sealed class BirthdayStub : IBirthdayDirectory
    {
        public List<EmployeeBirthday> Rows { get; } = new();
        public BirthdayWindow LastWindow { get; private set; }

        public Task<IReadOnlyList<EmployeeBirthday>> ListInWindowAsync(
            TenantScope scope, BirthdayWindow window, CancellationToken ct = default)
        {
            LastWindow = window;
            return Task.FromResult<IReadOnlyList<EmployeeBirthday>>(Rows);
        }
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        public StaticClock(DateTimeOffset t) => _t = t;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
#pragma warning restore CS0618
