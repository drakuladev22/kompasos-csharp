using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Benchmarks;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Shifts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

// `LeaveRequest` adı iki ad fəzasında var (domen aqreqatı və use-case DTO-su) —
// qoşqu domen olanını implementasiya edir.
using DomainLeaveRequest = KompasOS.Core.Domain.Leaves.LeaveRequest;

namespace KompasOS.UI.Tests;

/// <summary>
/// NÖVBƏ MATRİSİ BİR DƏFƏ YÜKLƏNİR — işçilər təkrarlanmır.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>LoadAsync</c> mağaza siyahısını yükləyəndə
/// <c>SelectedStore ??= Stores.FirstOrDefault()</c> sətri <c>OnSelectedStoreChanged</c>-i
/// tətikləyirdi, o isə <c>_ = ReloadSafelyAsync()</c> ilə GÖZLƏNİLMƏYƏN ikinci yükləmə
/// başladırdı — <c>await</c> edilmədən. <c>LoadAsync</c> dərhal sonra özü də
/// <c>ReloadMatrixAsync</c> çağırırdı. Nəticədə eyni anda İKİ yükləmə gedirdi və hər ikisi
/// əvvəl <c>Rows.Clear()</c>, sonra (await-dən qayıdandan sonra) sətir əlavə edirdi.
/// </para>
/// <para>
/// Nəticə hansı sorğunun tez qayıtmasından asılı idi: ya hər işçi İKİ dəfə görünürdü, ya da
/// matris boş qalırdı. Bu, Python versiyasını qeyri-sabit edən yarış-şərti sinfinin eynisidir
/// (CLAUDE.md «Background») — ona görə test icra ilə yoxlayır, mətn axtarışı ilə yox.
/// </para>
/// </summary>
public class ShiftMatrixDoubleLoadTests
{
    private static readonly Guid Tenant = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid StoreA = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid StoreB = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Emp1 = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp2 = new("55555555-5555-5555-5555-555555555555");

    [Fact]
    public async Task Yükləmə_matrisi_YALNIZ_BİR_dəfə_sorğulayır()
    {
        var (vm, shifts, _) = Build();

        await vm.LoadAsync();

        // Əvvəl 2 idi: biri `LoadAsync`-dən, biri ilk mağaza seçiminin tətiklədiyi
        // fire-and-forget yükləmədən. İkincisi həm artıq DB yükü, həm də yarış idi.
        Assert.Equal(1, shifts.RangeQueryCount);
    }

    [Fact]
    public async Task Yükləmədən_sonra_hər_işçi_BİR_dəfə_görünür()
    {
        var (vm, _, _) = Build();

        await vm.LoadAsync();

        Assert.Equal(2, vm.Rows.Count);
        Assert.Equal(vm.Rows.Count, vm.Rows.Select(r => r.EmployeeId).Distinct().Count());
    }

    /// <summary>
    /// Sütun başlıqları da təkrarlanmır. <c>DayHeaders</c> eyni ikiqat yükləmədən əziyyət
    /// çəkirdi — 7 əvəzinə 14 sütun başlığı matrisi tamamilə sürüşdürürdü.
    /// </summary>
    [Fact]
    public async Task Gün_başlıqları_tam_yeddi_dənədir()
    {
        var (vm, _, _) = Build();

        await vm.LoadAsync();

        Assert.Equal(ShiftMatrixViewModel.DaysInWeek, vm.DayHeaders.Count);
    }

    /// <summary>
    /// Mağaza dəyişmək yeniləmə DOĞURUR — bastırma yalnız ilk avtomatik seçimə aiddir.
    /// Əks halda düzəliş qüsuru başqa qüsurla əvəz edərdi: ekran seçimə reaksiya verməzdi.
    /// </summary>
    [Fact]
    public async Task Mağazanı_dəyişmək_yenə_də_yeniləyir()
    {
        var (vm, shifts, _) = Build();
        await vm.LoadAsync();
        var afterLoad = shifts.RangeQueryCount;

        vm.SelectedStore = vm.Stores.Single(s => s.Id == StoreB);
        await vm.ReloadMatrixAsync();

        Assert.True(shifts.RangeQueryCount > afterLoad,
            "Mağaza seçimi matrisi yeniləmədi — bastırma çox geniş tətbiq olunub.");
    }

    /// <summary>
    /// KÖHNƏLMİŞ NƏTİCƏ EKRANA YAZILMIR. İstifadəçi mağazanı tez dəyişəndə ləng qayıdan
    /// əvvəlki sorğu yenisinin üzərindən yazırdı — ekranda seçilmiş mağaza bir şey, sətirlər
    /// başqa şey göstərirdi.
    /// </summary>
    [Fact]
    public async Task Köhnəlmiş_yükləmə_yeni_nəticəni_üzərindən_yazmır()
    {
        var (vm, shifts, people) = Build();
        await vm.LoadAsync();

        // İki yükləmənin nəticəsi FƏRQLİ olmalıdır, yoxsa test heç nə ayırd etməz:
        // eyni sətirlər yazılanda «köhnə üzərindən yazdı» ilə «yazmadı» eyni görünür.
        // Kataloq növbəti çağırışda BİR işçi qaytarır.
        people.NextCallReturnsOneEmployee();

        // `slow` ƏVVƏL başlayır (köhnə nəsil), amma matris sorğusunda saxlanılır.
        // `fast` sonra başlayır (yeni nəsil) və ƏVVƏL bitir.
        shifts.HoldNext();
        var slow = vm.ReloadMatrixAsync();
        var fast = vm.ReloadMatrixAsync();
        await fast;

        var afterFast = vm.Rows.Count;

        shifts.ReleaseHold();
        await slow;

        // Köhnə yükləmə nəticəsini EKRANA YAZMAMALIDIR.
        Assert.Equal(afterFast, vm.Rows.Count);
        Assert.Equal(vm.Rows.Count, vm.Rows.Select(r => r.EmployeeId).Distinct().Count());
    }

    /// <summary>
    /// FİLİALSIZ HESAB filiala bağlı aktorun matrisində sətir DEYİL (canlı QA, 2026-10-04).
    /// Mağaza meneceri öz filialının matrisində CEO və Root hesablarını boş sətir kimi görürdü:
    /// use-case onların planını ona qəsdən qaytarmır (mağaza süzgəci menecer üçün TƏHLÜKƏSİZLİK
    /// əhatəsidir — bax <c>IShiftPlanningRepository.ListRangeAsync</c>), sətir siyahısı isə
    /// bu qaydanı təkrarlamırdı — «sətir var, plan yoxdur» və «İşçilər»də görünməyən adlar.
    /// </summary>
    [Fact]
    public async Task Filiala_bağlı_aktor_filialsız_hesabı_matrisdə_görmür()
    {
        var (vm, _, people) = Build(t => StoreScope.ForStores(t, new[] { StoreA }));
        people.IncludeStorelessCeo = true;

        await vm.LoadAsync();

        Assert.Equal(new[] { Emp1, Emp2 }.OrderBy(x => x), vm.Rows.Select(r => r.EmployeeId).OrderBy(x => x));
    }

    /// <summary>
    /// Şəbəkə əhatəli planlayıcı (HR) filialsız hesabı GÖRÜR — sahibin 2026-09-22 qərarı:
    /// CEO-nun öz növbə planı olur və seçilmiş filialın matrisində görünməlidir.
    /// </summary>
    [Fact]
    public async Task Şəbəkə_əhatəli_planlayıcı_filialsız_hesabı_görür()
    {
        var (vm, _, people) = Build();
        people.IncludeStorelessCeo = true;

        await vm.LoadAsync();

        Assert.Contains(vm.Rows, r => r.EmployeeId == StorelessCeo);
    }

    // ─────────────── qurulma ───────────────

    private static readonly Guid StorelessCeo = new("66666666-6666-6666-6666-666666666666");

    private static (ShiftMatrixViewModel Vm, CountingShifts Shifts, StubDirectory People) Build(
        Func<TenantScope, StoreScope>? stores = null)
    {
        var shifts = new CountingShifts();
        var people = new StubDirectory();
        var planning = new ShiftPlanningUseCase(
            shifts, new UnusedLeaveRequests(), new AllowAll(), new NoopAudit());
        var catalog = new CatalogManagementUseCase(new StubCatalog(), new AllowAll(), new NoopAudit());

        var vm = new ShiftMatrixViewModel(
            planning, catalog, people, new StubStores(), new StubActor { Stores = stores },
            NullLogger<ShiftMatrixViewModel>.Instance);

        return (vm, shifts, people);
    }

    /// <summary>Sorğu sayan və istəyə görə gecikdirilə bilən matris anbarı.</summary>
    private sealed class CountingShifts : IShiftPlanningRepository
    {
        // İKİ AYRI SAHƏ qəsdən: `_hold` buraxma hədəfidir və SİLİNMİR, `_holdNext` isə
        // yalnız BİR çağırışın saxlanmasını təmin edir. Tək sahə ilə yazılanda birinci
        // çağırış onu null edirdi və `ReleaseHold()` boşa gedib test kilidlənirdi.
        private TaskCompletionSource<bool>? _hold;
        private bool _holdNext;

        public int RangeQueryCount { get; private set; }

        public void HoldNext()
        {
            _hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _holdNext = true;
        }

        public void ReleaseHold() => _hold?.TrySetResult(true);

        public async Task<IReadOnlyList<ShiftAssignment>> ListRangeAsync(
            TenantScope tenantScope, DateOnly start, DateOnly end,
            IReadOnlyCollection<Guid>? storeIds = null,
            IReadOnlyCollection<Guid>? employeeIds = null,
            bool includeStorelessEmployees = false,
            CancellationToken ct = default)
        {
            RangeQueryCount++;

            if (_holdNext)
            {
                _holdNext = false;          // yalnız BİR çağırışı saxlayır
                await _hold!.Task.ConfigureAwait(false);
            }
            else
            {
                // Həqiqi async davranış: sinxron tamamlanan qoşqu yarışı GİZLƏDƏRDİ,
                // çünki fire-and-forget yükləmə növbətisi başlamazdan əvvəl bitərdi.
                await Task.Yield();
            }

            return Array.Empty<ShiftAssignment>();
        }

        public Task<ShiftAssignment?> GetAssignmentAsync(TenantScope s, Guid e, DateOnly d, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task SaveAssignmentAsync(TenantScope s, ShiftAssignment a, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task ClearAssignmentAsync(TenantScope s, Guid e, DateOnly d, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class StubDirectory : IEmployeeDirectory
    {
        private int _shrinkAfter = -1;
        private int _calls;

        /// <summary>
        /// Növbəti çağırışdan sonrakı çağırış TƏK işçi qaytarır — köhnəlmiş yükləmənin
        /// nəticəsini yenidən AYIRD ETMƏK üçün. Eyni siyahı qaytarılsaydı, «üzərindən
        /// yazdı» ilə «yazmadı» eyni görünərdi və test heç nəyi sübut etməzdi.
        /// </summary>
        public void NextCallReturnsOneEmployee() => _shrinkAfter = _calls + 1;

        /// <summary>Filiala bağlanmamış CEO hesabı da qaytarılır (defolt söndürülüb — köhnə testlər 2 sətir sayır).</summary>
        public bool IncludeStorelessCeo { get; set; }

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default)
        {
            var single = _shrinkAfter >= 0 && _calls >= _shrinkAfter;
            _calls++;

            var all = new List<EmployeeSummary>
            {
                new(Emp1, "Aygün Məmmədova", SystemRole.Seller, "Satıcı", StoreA),
                new(Emp2, "Elçin Hüseynov", SystemRole.Seller, "Satıcı", StoreA),
            };
            if (single) all.RemoveAt(1);
            if (IncludeStorelessCeo) all.Add(new(StorelessCeo, "Bəxtiyar Rzayev", SystemRole.Ceo, "CEO", null));

            return Task.FromResult<IReadOnlyList<EmployeeSummary>>(all);
        }
    }

    private sealed class StubStores : IBenchmarkMetricProvider
    {
#pragma warning disable CS0618 // köhnə imza qəsdən — qoşqu yalnız onu implementasiya edir
        public Task<IReadOnlyDictionary<Guid, string>> ActiveStoresAsync(Guid tenantId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>
            {
                // Adlar əlifba sırası ilə seçilib: ViewModel mağazaları ADA görə sıralayır
                // və BİRİNCİSİNİ avtomatik seçir. İşçilər «Alfa»-dadır, yəni ilk seçim
                // onları görməlidir — əks halda test sıfır sətir ölçər və qüsuru yox,
                // öz məlumat qurulmasını yoxlamış olardı.
                [StoreA] = "Alfa filialı",
                [StoreB] = "Beta filialı",
            });

        public Task<IReadOnlyDictionary<Guid, double>> MetricValuesAsync(
            Guid tenantId, BenchmarkMetric metric, DateOnly start, DateOnly end, CancellationToken ct = default)
            => throw new NotSupportedException();
#pragma warning restore CS0618
    }

    private sealed class StubCatalog : ICatalogRepository
    {
        public Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<WorkMode>>(Array.Empty<WorkMode>());

        public Task<WorkMode?> GetWorkModeAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveWorkModeAsync(WorkMode entry, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<FineTypeCatalogItem?> GetFineTypeAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveFineTypeAsync(FineTypeCatalogItem entry, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveLeaveTypeAsync(LeaveTypeCatalogItem entry, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class UnusedLeaveRequests : ILeaveRequestRepository
    {
        public Task<DomainLeaveRequest?> GetOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<DomainLeaveRequest?>(null);
        public Task<DomainLeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid t, Guid e, CancellationToken ct = default)
            => Task.FromResult<DomainLeaveRequest?>(null);
        public Task<DomainLeaveRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default)
            => Task.FromResult<DomainLeaveRequest?>(null);
        public Task<IReadOnlyList<DomainLeaveRequest>> ListPendingVerificationAsync(
            Guid t, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DomainLeaveRequest>>(Array.Empty<DomainLeaveRequest>());
        public Task SaveAsync(DomainLeaveRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class AllowAll : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<PermissionOverrideSet> ListOverridesAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult(PermissionOverrideSet.Empty);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubActor : ICurrentActorContext
    {
        public Guid ActorId { get; set; } = new("99999999-9999-9999-9999-999999999999");
        public SystemRole ActorRole { get; set; } = SystemRole.HrAdmin;
        public TenantScope CurrentScope => TenantScope.Create(Tenant);
        public Func<TenantScope, StoreScope>? Stores { get; init; }
        public StoreScope CurrentStoreScope => Stores?.Invoke(CurrentScope) ?? StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;
        public event EventHandler? AuthChanged { add { } remove { } }

        // Bu testdə auth axını işlədilmir — qoşqu yalnız oxuma tərəfini təmin edir.
        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => true;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }
}
