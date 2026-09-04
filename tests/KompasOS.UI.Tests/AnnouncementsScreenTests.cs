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
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.Services.Kiosk;
using KompasOS.UI.ViewModels.Announcements;
using Microsoft.Extensions.Logging.Abstractions;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Elan yaratma ekranı — icazə qapısı, miqrasiyasız rejim və «silmə yoxdur» qaydası.
/// </summary>
public class AnnouncementsScreenTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");

    // ─────────────────── İCAZƏ QAPISI ─────────────────── //

    [Fact]
    public async Task Icazesiz_Aktor_Ucun_Ekran_MEZMUNU_Render_Olunmur()
    {
        var vm = Build(out _, permitted: false);

        await vm.LoadAsync();

        // «Görmək = səlahiyyət»: sahələr deaktiv EDİLMİR, məzmun ümumiyyətlə göstərilmir.
        Assert.True(vm.IsDenied);
        Assert.Empty(vm.Items);
        Assert.Empty(vm.StoreTargets);
    }

    [Fact]
    public async Task Icazesiz_Aktor_Elan_Yarada_Bilmir()
    {
        var vm = Build(out var repo, permitted: false);
        await vm.LoadAsync();

        vm.DraftTitle = "başlıq";
        vm.DraftMessage = "mesaj mətni";
        await vm.CreateCommand.ExecuteAsync(null);

        Assert.Empty(repo.All);
    }

    [Fact]
    public async Task Icazeli_Aktor_Ekrani_Gorur()
    {
        var vm = Build(out _, permitted: true);

        await vm.LoadAsync();

        Assert.False(vm.IsDenied);
        Assert.Single(vm.StoreTargets);
    }

    // ─────────────────── MİQRASİYASIZ REJİM ─────────────────── //

    [Fact]
    public async Task Migrasiya_Icra_Edilmeyibse_Tarix_Saheleri_Baglanir_Ve_SEBEB_Yazilir()
    {
        var vm = Build(out _, permitted: true, dateRangeSupported: false);

        await vm.LoadAsync();

        Assert.False(vm.SupportsDateRange);
        Assert.NotNull(vm.DateRangeNotice);
        // Səbəb konkretdir — «bir şey işləmir» deyil.
        Assert.Contains("002", vm.DateRangeNotice!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Migrasiyasiz_Rejimde_Tarixsiz_Elan_ISLEYIR()
    {
        var vm = Build(out var repo, permitted: true, dateRangeSupported: false);
        await vm.LoadAsync();

        vm.DraftTitle = "Adi bildiriş";
        vm.DraftMessage = "mesaj mətni burada";
        await vm.CreateCommand.ExecuteAsync(null);

        Assert.Single(repo.All);
        Assert.Null(repo.All.Values.Single().StartsOn);
    }

    [Fact]
    public async Task Migrasiyasiz_Rejimde_Tarix_Verilse_SUKUTLA_Yazilmir()
    {
        var vm = Build(out var repo, permitted: true, dateRangeSupported: false);
        await vm.LoadAsync();

        vm.DraftTitle = "Qurban bayramı";
        vm.DraftMessage = "20-22 avqust bayram günləridir";
        // Sahələr UI-da bağlıdır, lakin bağlanma yeganə müdafiə OLMAMALIDIR.
        vm.DraftStartsOn = new DateTime(2026, 8, 20);
        vm.DraftEndsOn = new DateTime(2026, 8, 22);

        await vm.CreateCommand.ExecuteAsync(null);

        Assert.Empty(repo.All);
        Assert.Contains("002", vm.StatusMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Migrasiyali_Rejimde_Tarixler_Yazilir()
    {
        var vm = Build(out var repo, permitted: true, dateRangeSupported: true);
        await vm.LoadAsync();

        vm.DraftTitle = "Qurban bayramı";
        vm.DraftMessage = "20-22 avqust bayram günləridir";
        vm.DraftStartsOn = new DateTime(2026, 8, 20);
        vm.DraftEndsOn = new DateTime(2026, 8, 22);

        await vm.CreateCommand.ExecuteAsync(null);

        var saved = Assert.Single(repo.All.Values);
        Assert.Equal(new DateOnly(2026, 8, 20), saved.StartsOn);
        Assert.Equal(new DateOnly(2026, 8, 22), saved.EndsOn);
    }

    // ─────────────────── HƏDƏF FİLİALLAR ─────────────────── //

    [Fact]
    public async Task Butun_Filiallar_Secildikde_Hedef_Setri_YAZILMIR()
    {
        var vm = Build(out var repo, permitted: true);
        await vm.LoadAsync();

        vm.TargetsAllStores = true;
        vm.DraftTitle = "başlıq";
        vm.DraftMessage = "mesaj mətni";
        await vm.CreateCommand.ExecuteAsync(null);

        var saved = Assert.Single(repo.All.Values);
        Assert.Equal(AnnouncementScope.All, saved.Scope);
        Assert.Empty(saved.TargetStoreIds);
    }

    [Fact]
    public async Task Filial_Secilmeyibse_Elan_Yayimlanmir()
    {
        var vm = Build(out var repo, permitted: true);
        await vm.LoadAsync();

        vm.TargetsAllStores = false;   // amma heç bir filial işarələnməyib
        vm.DraftTitle = "başlıq";
        vm.DraftMessage = "mesaj mətni";
        await vm.CreateCommand.ExecuteAsync(null);

        Assert.Empty(repo.All);
        Assert.Contains("filial", vm.StatusMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Secilmis_Filial_Hedef_Kimi_Yazilir()
    {
        var vm = Build(out var repo, permitted: true);
        await vm.LoadAsync();

        vm.TargetsAllStores = false;
        vm.StoreTargets.Single().IsSelected = true;
        vm.DraftTitle = "başlıq";
        vm.DraftMessage = "mesaj mətni";
        await vm.CreateCommand.ExecuteAsync(null);

        var saved = Assert.Single(repo.All.Values);
        Assert.Equal(AnnouncementScope.StoreList, saved.Scope);
        Assert.Equal(Store, saved.TargetStoreIds.Single());
    }

    // ─────────────────── SİLMƏ YOXDUR ─────────────────── //

    [Fact]
    public async Task Geri_Cekme_Setri_SILMIR_Yalniz_Deaktiv_Edir()
    {
        var vm = Build(out var repo, permitted: true);
        await vm.LoadAsync();

        vm.DraftTitle = "başlıq";
        vm.DraftMessage = "mesaj mətni";
        await vm.CreateCommand.ExecuteAsync(null);

        var row = Assert.Single(vm.Items);
        Assert.True(row.IsActive);

        await vm.WithdrawCommand.ExecuteAsync(row);

        // Sətir qalır — yalnız statusu dəyişir (audit izi).
        Assert.Single(repo.All);
        Assert.False(repo.All.Values.Single().IsActive);
        Assert.Equal("Geri çəkilib", Assert.Single(vm.Items).StatusLabel);
    }

    [Fact]
    public async Task Geri_Cekilmis_Elan_Siyahida_QALIR()
    {
        var vm = Build(out _, permitted: true);
        await vm.LoadAsync();

        vm.DraftTitle = "başlıq";
        vm.DraftMessage = "mesaj mətni";
        await vm.CreateCommand.ExecuteAsync(null);
        await vm.WithdrawCommand.ExecuteAsync(vm.Items.Single());

        Assert.Single(vm.Items);
        Assert.False(vm.Items.Single().IsActive);
    }

    // ─────────────────── SƏTİR FORMATI ─────────────────── //

    [Fact]
    public void Tarixsiz_Elan_Setrinde_Aralig_Sətri_GORUNMUR()
    {
        var a = new Announcement(
            Guid.NewGuid(), Tenant, Guid.NewGuid(), "başlıq", "mesaj mətni",
            AnnouncementScope.All, Array.Empty<Guid>(),
            new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero));

        var row = new AnnouncementRow(a, _ => "Filial");

        Assert.False(row.HasDateRange);
        Assert.Equal(string.Empty, row.DateRangeLabel);
    }

    [Theory]
    [InlineData(2026, 8, 20, 2026, 8, 22, "20.08.2026 — 22.08.2026")]
    [InlineData(2026, 8, 20, 2026, 8, 20, "20.08.2026")]
    public void Aralig_Setri_Insan_Oxuyan_Formadadir(
        int sy, int sm, int sd, int ey, int em, int ed, string expected)
    {
        var a = new Announcement(
            Guid.NewGuid(), Tenant, Guid.NewGuid(), "başlıq", "mesaj mətni",
            AnnouncementScope.All, Array.Empty<Guid>(),
            new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero),
            startsOn: new DateOnly(sy, sm, sd), endsOn: new DateOnly(ey, em, ed));

        Assert.Equal(expected, new AnnouncementRow(a, _ => "Filial").DateRangeLabel);
    }

    // ─────────────────── AD GÜNÜ ETİKETİ ─────────────────── //

    [Theory]
    [InlineData(0, "Bu gün")]
    [InlineData(1, "Sabah")]
    [InlineData(6, "6 gün sonra")]
    public void Ad_Gunu_Etiketi_Insan_Dilindedir(int daysUntil, string expected) =>
        // Çılpaq tarix («03.01») işçiyə yaxınlığı çatdırmır.
        Assert.Equal(expected, EmployeeHomeDataLoader.WhenLabel(daysUntil));

    // ─────────────────── köməkçilər ─────────────────── //

    private static AnnouncementsViewModel Build(
        out Repo repo, bool permitted, bool dateRangeSupported = true)
    {
        repo = new Repo { DateRangeSupported = dateRangeSupported };
        var uc = new AnnouncementUseCase(
            repo, new StaticClock(), new NoopDispatcher(), new NoopAudit());
        return new AnnouncementsViewModel(
            uc, new StoreStub(), new FakeActor(permitted),
            NullLogger<AnnouncementsViewModel>.Instance);
    }

    private sealed class Repo : IAnnouncementRepository
    {
        public Dictionary<Guid, Announcement> All { get; } = new();
        public bool DateRangeSupported { get; set; } = true;

        public Task<Announcement?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var a) ? a : null);
        public Task<IReadOnlyList<Announcement>> ListActiveAsync(
            Guid t, Guid? storeId, DateTimeOffset now, int visibilityDays, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(All.Values.Where(a => a.IsActive).ToList());
        public Task SaveAsync(Announcement a, CancellationToken ct = default) { All[a.Id] = a; return Task.CompletedTask; }
        public Task<IReadOnlyList<Announcement>> ListForManagementAsync(Guid t, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Announcement>>(All.Values.ToList());
        public Task<bool> SupportsDateRangeAsync(CancellationToken ct = default) =>
            Task.FromResult(DateRangeSupported);
    }

    private sealed class StoreStub : IStoreRepository
    {
        public Task<IReadOnlyList<StoreRecord>> ListAsync(
            TenantScope scope, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StoreRecord>>(new[]
            {
                new StoreRecord(Store, Tenant, "S1", "28 May filialı", "Kompas", null, "UTC", true),
            });

        public Task<StoreRecord?> GetByIdAsync(TenantScope s, Guid id, CancellationToken ct = default) =>
            Task.FromResult<StoreRecord?>(null);
        public Task<Guid?> FindIdByCodeAsync(TenantScope s, string code, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task InsertAsync(TenantScope s, StoreRecord store, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateAsync(TenantScope s, StoreRecord store, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetActiveAsync(TenantScope s, Guid id, bool active, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> ListTimezonesAsync(TenantScope s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private sealed class FakeActor : ICurrentActorContext
    {
        private readonly bool _permitted;
        public FakeActor(bool permitted) => _permitted = permitted;

        public Guid ActorId { get; set; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
        public SystemRole ActorRole { get; set; } = SystemRole.HrAdmin;
        public TenantScope CurrentScope { get; } = TenantScope.ForTests(Tenant);
        public StoreScope CurrentStoreScope => StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) =>
            _permitted && permission == Permission.CanBroadcastAnnouncements;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }

    private sealed class StaticClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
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
