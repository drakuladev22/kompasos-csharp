using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Attendance;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// <see cref="DailyAttendanceSheetViewModel"/> — ekran davranışı.
///
/// <para>
/// <b>Diqqət mərkəzi YARIŞ HALIDIR.</b> Mağaza və tarix seçiciləri hər dəyişiklikdə yeni
/// asinxron yükləmə başladır; köhnə yükləmə isə hələ <c>await</c>-də ola bilər. Nəsil
/// (generation) yoxlaması olmasaydı, gec qayıdan köhnə sorğu YENİ seçimin sətirlərinin
/// üstünə öz sətirlərini yazardı — istifadəçi B mağazasını seçib A-nın tabelini görərdi və
/// heç bir xəta görünməzdi. Python versiyasını qeyri-sabit edən məhz bu sinif səhvlər idi
/// (CLAUDE.md), ona görə burada açıq test var.
/// </para>
/// </summary>
public class DailyAttendanceSheetViewModelTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid StoreA = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid StoreB = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid ManagerId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid WorkerA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid WorkerB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    // ─────────────────────────── səlahiyyət ───────────────────────────

    /// <summary>
    /// «Görmək = səlahiyyət» — flag olmadan ekran DATA GƏTİRMİR. Yalnız düymələri
    /// söndürmək kifayət deyildi: sətirlər onsuz da yüklənərdi.
    /// </summary>
    [Fact]
    public async Task Without_The_Permission_Nothing_Is_Loaded()
    {
        var f = new Fixture(hasPermission: false);
        await f.ViewModel.LoadAsync();

        Assert.Empty(f.ViewModel.Lines);
        Assert.Empty(f.ViewModel.Stores);
        // Texniki bayraq kodu deyil, oxunaqlı ad (canlı QA, 2026-09-26).
        Assert.DoesNotContain("can_fill_daily_attendance", f.ViewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("səlahiyyəti yoxdur", f.ViewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Load_Fills_Stores_And_Lines()
    {
        var f = new Fixture();
        await f.ViewModel.LoadAsync();

        Assert.Equal(2, f.ViewModel.Stores.Count);
        Assert.Equal(StoreA, f.ViewModel.SelectedStore!.Id);
        Assert.Equal(2, f.ViewModel.Lines.Count);
        Assert.True(f.ViewModel.HasSheet);
    }

    /// <summary>
    /// İlk mağaza seçimi ikinci (paralel) yükləmə TETİKLƏMƏMƏLİDİR — hər ikisi eyni
    /// kolleksiyanı doldurduğu üçün sətirlər İKİQAT görünərdi.
    /// </summary>
    [Fact]
    public async Task Initial_Store_Selection_Does_Not_Double_Load()
    {
        var f = new Fixture();
        await f.ViewModel.LoadAsync();

        Assert.Equal(2, f.ViewModel.Lines.Count);
        Assert.Equal(1, f.Sheets.GetCalls);
    }

    // ─────────────────────────── yarış halı ───────────────────────────

    /// <summary>
    /// Köhnə yükləmə GEC qayıdanda nəticəsi ATILMALIDIR.
    /// <para>
    /// Ssenari: A mağazası seçilib, sorğu yavaş gedir; istifadəçi B-yə keçir; B tez qayıdır;
    /// sonra A qayıdır. Ekranda B-nin sətirləri qalmalıdır.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_Stale_Result_Does_Not_Overwrite_The_Current_Selection()
    {
        var f = new Fixture();
        await f.ViewModel.LoadAsync();

        // Yüklənmədən sonra seçili mağaza A-dır (siyahının birincisi). B-nin sorğusunu
        // dayandırırıq — nəticəsi biz icazə verənə qədər gəlməyəcək.
        Assert.Equal(StoreA, f.ViewModel.SelectedStore!.Id);
        var slowB = new TaskCompletionSource();
        f.Sheets.GateFor(StoreB, slowB.Task);

        // İstifadəçi B-yə keçir (sorğu ilişir), sonra fikrini dəyişib A-ya qayıdır.
        f.ViewModel.SelectedStore = f.ViewModel.Stores.Single(s => s.Id == StoreB);
        f.ViewModel.SelectedStore = f.ViewModel.Stores.Single(s => s.Id == StoreA);
        await WaitUntil(() => f.ViewModel.Lines.Count == 2);

        // İndi köhnəlmiş B sorğusu qayıdır — ekranı DƏYİŞDİRMƏMƏLİDİR.
        slowB.SetResult();
        await Task.Delay(100);

        Assert.Equal(2, f.ViewModel.Lines.Count);
        Assert.Equal(StoreA, f.ViewModel.SelectedStore!.Id);
        Assert.Contains(f.ViewModel.Lines, l => l.EmployeeName == "A mağazasının işçisi");
    }

    /// <summary>Fire-and-forget yükləmənin bitməsini gözləyir (sonsuz gözləmə YOX).</summary>
    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        Assert.True(condition(), "Gözlənilən vəziyyət 2 saniyə ərzində baş vermədi.");
    }

    // ─────────────────────────── göstərilən məlumat ───────────────────────────

    /// <summary>
    /// Uyğunsuzluq sayı və xülasə mətni sətirlərdən çıxarılmalıdır — menecerin imzadan
    /// əvvəl görməli olduğu yeganə siqnal budur.
    /// </summary>
    [Fact]
    public async Task Mismatch_Count_Is_Surfaced()
    {
        var f = new Fixture();
        await f.ViewModel.LoadAsync();

        Assert.Equal(1, f.ViewModel.MismatchCount);
        Assert.True(f.ViewModel.HasMismatches);
        Assert.Contains("uyğun gəlmir", f.ViewModel.MismatchSummary, StringComparison.Ordinal);
        Assert.Single(f.ViewModel.Lines.Where(l => l.HasMismatch));
    }

    /// <summary>Reyestrdə tapılmayan işçi GİZLƏDİLMİR — menecerin görməli olduğu haldır.</summary>
    [Fact]
    public async Task Unknown_Employee_Is_Shown_Not_Hidden()
    {
        var f = new Fixture();
        f.Employees.Remove(WorkerB);
        await f.ViewModel.LoadAsync();

        Assert.Equal(2, f.ViewModel.Lines.Count);
        Assert.Contains(f.ViewModel.Lines, l => l.EmployeeName.Contains("naməlum işçi", StringComparison.Ordinal));
    }

    /// <summary>Təsdiqlənmiş tabeldə redaktə bağlanır.</summary>
    [Fact]
    public async Task Confirmed_Sheet_Is_Not_Editable()
    {
        var f = new Fixture();
        f.Sheets.PreConfirm(StoreA);
        await f.ViewModel.LoadAsync();

        Assert.True(f.ViewModel.IsConfirmed);
        Assert.False(f.ViewModel.CanEdit);
        Assert.Contains("Təsdiqlənib", f.ViewModel.ConfirmationText, StringComparison.Ordinal);
    }

    /// <summary>Hər status üçün istifadəçi dilində mətn var — enum adı sızmır.</summary>
    [Fact]
    public void Every_Status_Has_Azerbaijani_Text()
    {
        foreach (var status in Enum.GetValues<AutoAttendanceStatus>())
        {
            var text = DailyAttendanceSheetViewModel.StatusTextAz(status);
            Assert.NotEqual(status.ToString(), text);
            Assert.False(string.IsNullOrWhiteSpace(text));
        }
    }

    // ═══════════════════════════ test qoşquları ═══════════════════════════

    /// <summary>
    /// Ekran REAL <see cref="DailyAttendanceSheetUseCase"/> ilə işə salınır — yalnız portlar
    /// saxtadır. Use case-i test üçün subclass etmək onu <c>sealed</c>-dən çıxarmağı tələb
    /// edərdi; həm də o zaman ekranın ARXASINDAKI qaydalar (Root qadağası, səlahiyyət
    /// yoxlaması) test yolunda yan keçilərdi.
    /// </summary>
    private sealed class Fixture
    {
        public FakeSheetRepository Sheets { get; } = new();
        public FakeFactProvider Facts { get; } = new();
        public FakeEmployeeDirectory Employees { get; } = new();
        public DailyAttendanceSheetViewModel ViewModel { get; }

        public Fixture(bool hasPermission = true)
        {
            var permissions = new FakePermissionService();
            if (hasPermission)
                permissions.Grant(ManagerId, PermissionCatalog.DbKey(Permission.CanFillDailyAttendance));

            var useCase = new DailyAttendanceSheetUseCase(
                Sheets, Facts, permissions, new FakeClock(), new NoopAudit(), new NoopDispatcher());

            ViewModel = new DailyAttendanceSheetViewModel(
                useCase, new FakeStoreDirectory(), Employees,
                BuildPinAuth(), new FakeActorContext(hasPermission),
                NullLogger<DailyAttendanceSheetViewModel>.Instance);
        }

        /// <summary>PIN yalnız «təsdiqi geri al» axınında işlədilir — bu testlərdə çağırılmır.</summary>
        private static PinAuthUseCase BuildPinAuth() =>
            new(new UnusedCredentialsStore(), new UnusedHasher(), new UnusedTotp(),
                new NoopAudit(), new FakeClock());
    }

    /// <summary>Yükləməni istənilən anda dayandıra bilən repo — yarış testi üçün.</summary>
    private sealed class FakeSheetRepository : IDailyAttendanceSheetRepository
    {
        private readonly Dictionary<Guid, Task> _gates = new();
        private readonly HashSet<Guid> _confirmed = new();

        public int GetCalls { get; private set; }

        public void GateFor(Guid storeId, Task gate) => _gates[storeId] = gate;
        public void PreConfirm(Guid storeId) => _confirmed.Add(storeId);

        public async Task<DailyAttendanceSheet?> GetForDayAsync(
            TenantScope tenantScope, Guid storeId, DateOnly sheetDate, CancellationToken ct = default)
        {
            GetCalls++;
            if (_gates.TryGetValue(storeId, out var gate)) await gate;

            if (!_confirmed.Contains(storeId)) return null;

            return new DailyAttendanceSheet(
                Guid.NewGuid(), TenantId, storeId, sheetDate,
                new[] { new SheetLine(WorkerA, AutoAttendanceStatus.Verified) },
                isConfirmed: true, confirmedBy: ManagerId,
                confirmedAt: new DateTimeOffset(2026, 3, 17, 18, 0, 0, TimeSpan.Zero));
        }

        public Task<IReadOnlyList<DailyAttendanceSheet>> ListUnconfirmedAsync(
            TenantScope tenantScope, DateOnly upToInclusive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DailyAttendanceSheet>>(Array.Empty<DailyAttendanceSheet>());

        public Task SaveAsync(TenantScope tenantScope, DailyAttendanceSheet sheet, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeFactProvider : IAttendanceFactProvider
    {
        public Task<IReadOnlyList<AttendanceFact>> FactsForAsync(
            TenantScope tenantScope, Guid storeId, DateOnly sheetDate, CancellationToken ct = default)
        {
            var facts = storeId == StoreB
                ? new[] { new AttendanceFact(WorkerB, PlannedOff: false, HasVerifiedCheckIn: true, DayIsOver: true) }
                : new[]
                {
                    new AttendanceFact(WorkerA, PlannedOff: false, HasVerifiedCheckIn: true, DayIsOver: true),
                    // Plan «iş günü», heç bir qeyd yoxdur, gün bitib → GƏLMƏYİB (uyğunsuzluq).
                    new AttendanceFact(WorkerB, PlannedOff: false, DayIsOver: true),
                };
            return Task.FromResult<IReadOnlyList<AttendanceFact>>(facts);
        }
    }

    private sealed class FakeStoreDirectory : IBenchmarkMetricProvider
    {
#pragma warning disable CS0618 // saxta adapter köhnə imzanı realizə edir; VM yeni overload-u çağırır
        public Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(
            Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>
            {
                [StoreA] = "A filialı",
                [StoreB] = "B filialı",
            });

        public Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
            Guid tenantId, BenchmarkMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, double>>(new Dictionary<Guid, double>());
#pragma warning restore CS0618
    }

    private sealed class FakeEmployeeDirectory : IEmployeeDirectory
    {
        private readonly Dictionary<Guid, EmployeeSummary> _rows = new()
        {
            [WorkerA] = new EmployeeSummary(WorkerA, "A mağazasının işçisi", SystemRole.Seller, "Satıcı", StoreA),
            [WorkerB] = new EmployeeSummary(WorkerB, "B mağazasının işçisi", SystemRole.Seller, "Satıcı", StoreB),
        };

        public void Remove(Guid id) => _rows.Remove(id);

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EmployeeSummary>>(_rows.Values.ToList());
    }

    private sealed class FakePermissionService : IPermissionService
    {
        private readonly HashSet<(Guid, string)> _granted = new();
        public void Grant(Guid userId, string key) => _granted.Add((userId, key));

        public Task<bool> HasPermissionAsync(Guid userId, string key, CancellationToken ct = default) =>
            Task.FromResult(_granted.Contains((userId, key)));
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string key, CancellationToken ct = default) =>
            Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string key, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string key, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((new DateTimeOffset(2026, 3, 17, 18, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(
            IReadOnlyList<KompasOS.Core.Domain.IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeActorContext : ICurrentActorContext
    {
        private readonly bool _hasPermission;
        public FakeActorContext(bool hasPermission)
        {
            _hasPermission = hasPermission;
            CurrentStoreScope = StoreScope.AllStores(CurrentScope);
        }

        public Guid ActorId { get; set; } = ManagerId;
        public SystemRole ActorRole { get; set; } = SystemRole.StoreManager;
#pragma warning disable CS0618 // test scope-u
        public TenantScope CurrentScope { get; } = TenantScope.ForTests(TenantId);
#pragma warning restore CS0618
        public StoreScope CurrentStoreScope { get; }
        public bool IsAuthenticated => true;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => _hasPermission;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }

    // ─── yalnız PinAuthUseCase konstruktorunu doldurmaq üçün; çağırılsalar test dayanmalıdır ───

    private sealed class UnusedCredentialsStore : IEmployeeCredentialsStore
    {
        public Task<EmployeeCredentials?> GetAsync(Guid employeeId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAttemptsAsync(Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class UnusedHasher : IPinHasher
    {
        public string Hash(string pin) => throw new NotSupportedException();
        public bool Verify(string pin, string hash) => throw new NotSupportedException();
        public bool IsUsingCurrentPepper(string hash) => throw new NotSupportedException();
    }

    private sealed class UnusedTotp : ITotpVerifier
    {
        public bool Verify(string secret, string code) => throw new NotSupportedException();
    }
}
