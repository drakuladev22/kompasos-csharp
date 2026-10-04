using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Controls.HaulixShell;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// K-12 — login-dən sonrakı İLK ekranın yüklənməsi.
///
/// <para>
/// Bu ekran ən təhlükəli yerdə dayanır: istifadəçi indicə daxil olub və DB əlçatmaz ola
/// bilər. Əvvəl <c>LoadAsync</c> guard-sız idi, view isə onu
/// <c>Loaded += async (_,_) => await vm.LoadAsync();</c> ilə çağırırdı — gizli
/// <c>async void</c>. Nəticə: DB düşəndə tətbiq login ekranından dərhal sonra ölürdü, yəni
/// miqrasiyanı doğuran simptomun eynisi (CLAUDE.md).
/// </para>
/// </summary>
public class AdminDashboardLoadTests
{
    /// <summary>
    /// DB tamamilə əlçatmazdır (istisna). Ekran YÜKLƏNİR, istisna XARİCƏ ÇIXMIR və səbəb
    /// istifadəçiyə görünən mətnə çevrilir.
    /// </summary>
    [Fact]
    public async Task An_unreachable_database_does_not_take_down_the_screen()
    {
        var f = new Fixture();
        f.Db.Failure = new InvalidOperationException("Connection refused");

        // İstisna atılsaydı, view-dakı `async void` naxışında bu, prosesin ölümü olardı.
        await f.ViewModel.LoadAsync();

        Assert.Contains("DB yoxlanışı alınmadı", f.ViewModel.DbHealthMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(StatusKind.Problem, f.ViewModel.DbHealthKind);
        Assert.False(string.IsNullOrWhiteSpace(f.ViewModel.StatusMessage));
    }

    /// <summary>
    /// Bir bölmənin düşməsi digərini boş qoymur (Python-un <c>SectionResult</c> izolyasiyası):
    /// işçi reyestri xarab olsa da DB sağlamlıq nəticəsi göstərilir.
    /// </summary>
    [Fact]
    public async Task A_failing_section_does_not_blank_the_healthy_one()
    {
        var f = new Fixture();
        f.Directory.Failure = new TimeoutException("reyestr cavab vermir");

        await f.ViewModel.LoadAsync();

        Assert.Contains("DB canlıdır", f.ViewModel.DbHealthMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(StatusKind.Aktiv, f.ViewModel.DbHealthKind);
        // Kart GİZLƏDİLMİR: «məlumat yoxdur» ilə «sıfır işçi» eyni şey deyil.
        var employeeCard = f.ViewModel.Stats.Single(s => s.TitleAz == "Aktiv işçilər");
        Assert.Equal("—", employeeCard.Value);
        Assert.False(string.IsNullOrWhiteSpace(f.ViewModel.StatusMessage));
    }

    /// <summary>
    /// Ekrana hər qayıdışda kartlar TƏKRARLANMIR.
    /// <para>
    /// WPF <c>Loaded</c> hər re-attach-də işləyir; <c>Stats.Add(...)</c> isə <c>Clear()</c>-siz
    /// idi — istifadəçi paneli ikinci dəfə açanda eyni kartları iki dəfə görürdü (UI#19).
    /// </para>
    /// </summary>
    [Fact]
    public async Task Reloading_the_screen_does_not_duplicate_the_cards()
    {
        var f = new Fixture();

        await f.ViewModel.LoadAsync();
        var firstPass = f.ViewModel.Stats.Count;
        await f.ViewModel.LoadAsync();
        await f.ViewModel.LoadAsync();

        Assert.Equal(firstPass, f.ViewModel.Stats.Count);
        Assert.Equal(
            f.ViewModel.Stats.Select(s => s.TitleAz).Distinct().Count(),
            f.ViewModel.Stats.Count);
    }

    /// <summary>Uğurlu yükləmədə nişan «Online», xəta mətni isə BOŞDUR.</summary>
    [Fact]
    public async Task A_healthy_load_shows_an_online_badge_and_no_error()
    {
        var f = new Fixture();

        await f.ViewModel.LoadAsync();

        Assert.Equal(StatusKind.Aktiv, f.ViewModel.DbHealthKind);
        Assert.Equal("Online", f.ViewModel.DbHealthLabel);
        Assert.Equal(string.Empty, f.ViewModel.StatusMessage);
        Assert.Equal("1", f.ViewModel.Stats.Single(s => s.TitleAz == "Aktiv işçilər").Value);
    }

    /// <summary>
    /// DB sağlam DEYİL (istisna yox, sadəcə <c>IsHealthy = false</c>): nişan da bunu
    /// göstərməlidir. Əvvəl XAML-də sabit «Online» yazılıb «✗ DB» mesajının yanında
    /// dayanırdı (UI#20) — istifadəçi eyni anda iki ziddiyyətli siqnal görürdü.
    /// </summary>
    [Fact]
    public async Task An_unhealthy_database_is_not_labelled_online()
    {
        var f = new Fixture();
        f.Db.Healthy = false;

        await f.ViewModel.LoadAsync();

        Assert.Equal(StatusKind.Problem, f.ViewModel.DbHealthKind);
        Assert.NotEqual("Online", f.ViewModel.DbHealthLabel);
    }

    /// <summary>
    /// «Aktiv işçilər» kartı aktorun filial əhatəsini saymalıdır (canlı QA, 2026-10-04).
    /// Mağaza meneceri «İşçilər» siyahısında öz filialının 10 nəfərini görürdü, panelin kartı
    /// isə şirkətin 36 nəfərini sayırdı — kart əhatəni ümumiyyətlə oxumurdu.
    /// </summary>
    [Fact]
    public async Task A_store_manager_counts_only_the_employees_of_the_own_store()
    {
        var own = Guid.Parse("aaaaaaaa-0000-0000-0000-00000000000a");
        var other = Guid.Parse("bbbbbbbb-0000-0000-0000-00000000000b");
        var f = new Fixture(actor => StoreScope.ForStores(actor, new[] { own }));
        f.Directory.Rows = new[]
        {
            new EmployeeSummary(Guid.NewGuid(), "Öz 1", SystemRole.Seller, "Satıcı", own),
            new EmployeeSummary(Guid.NewGuid(), "Öz 2", SystemRole.StoreManager, "Menecer", own),
            new EmployeeSummary(Guid.NewGuid(), "Başqa", SystemRole.Seller, "Satıcı", other),
        };

        await f.ViewModel.LoadAsync();

        Assert.Equal("2", f.ViewModel.Stats.Single(s => s.TitleAz == "Aktiv işçilər").Value);
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private sealed class Fixture
    {
        public FakeDb Db { get; } = new();
        public FakeDirectory Directory { get; } = new();
        public AdminDashboardViewModel ViewModel { get; }

        public Fixture(Func<TenantScope, StoreScope>? storeScope = null)
        {
            ViewModel = new AdminDashboardViewModel(
                Db, Directory, new FakeActor(storeScope),
                NullLogger<AdminDashboardViewModel>.Instance);
        }
    }

    private sealed class FakeDb : ISupabaseService
    {
        public Exception? Failure { get; set; }
        public bool Healthy { get; set; } = true;

        public Task<HealthCheckResult> HealthCheckAsync(CancellationToken cancellationToken = default)
        {
            if (Failure is not null) return Task.FromException<HealthCheckResult>(Failure);
            return Task.FromResult(new HealthCheckResult(Healthy, Healthy ? "12 ms" : "əlaqə yoxdur"));
        }
    }

    private sealed class FakeDirectory : IEmployeeDirectory
    {
        public Exception? Failure { get; set; }

        public IReadOnlyList<EmployeeSummary> Rows { get; set; } = new[]
        {
            new EmployeeSummary(Guid.NewGuid(), "Test İşçi", SystemRole.Seller, "Satıcı", null),
        };

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken cancellationToken = default)
        {
            if (Failure is not null) return Task.FromException<IReadOnlyList<EmployeeSummary>>(Failure);
            return Task.FromResult(Rows);
        }

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveByStoreAsync(
            TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default)
        {
            if (Failure is not null) return Task.FromException<IReadOnlyList<EmployeeSummary>>(Failure);
            return Task.FromResult<IReadOnlyList<EmployeeSummary>>(Rows.Where(r => r.StoreId == storeId).ToList());
        }
    }

    private sealed class FakeActor : ICurrentActorContext
    {
        private readonly Func<TenantScope, StoreScope>? _storeScope;

        public FakeActor(Func<TenantScope, StoreScope>? storeScope = null) => _storeScope = storeScope;

        public Guid ActorId { get; set; } = Guid.Parse("44444444-4444-4444-4444-444444444444");
        public SystemRole ActorRole { get; set; } = SystemRole.Admin;
#pragma warning disable CS0618 // test scope-u
        public TenantScope CurrentScope { get; } = TenantScope.ForTests(
            Guid.Parse("11111111-1111-1111-1111-111111111111"));
#pragma warning restore CS0618
        public StoreScope CurrentStoreScope =>
            _storeScope?.Invoke(CurrentScope) ?? StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => true;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }
}
