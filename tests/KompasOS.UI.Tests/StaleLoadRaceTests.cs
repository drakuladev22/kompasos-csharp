using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Y-18 — «KÖHNƏLMİŞ NƏTİCƏ» yarışı.
///
/// <para>
/// <b>Ssenari.</b> Operator axtarış qutusuna yazır. Hər hərf yeni, «atəşlə-unut» yükləmə
/// başladır və onların bitmə sırası şəbəkədən asılıdır. Əvvəl heç bir qapı yox idi: hansı
/// sorğu SON qayıdırsa, siyahını O doldururdu. Yəni operator ekranda «ab» yazısını görür,
/// siyahıda isə «a» sorğusunun nəticəsi dayanır — və növbəti «PIN sıfırla» əməliyyatı
/// EKRANDA GÖRÜNMƏYƏN sorğunun sətrinə düşür.
/// </para>
///
/// <para>
/// <b>Niyə bu, ən təhlükəli sinifdir:</b> heç bir xəta göstərilmir. Ekran tam normal
/// görünür. Python versiyasında sistemi qeyri-sabit edən səhvlər məhz bu cür «səssiz»
/// idi (CLAUDE.md).
/// </para>
///
/// <para>
/// <b>Qoşqu.</b> Test <see cref="Sta.Run"/> altında, <see cref="SynchronizationContext"/>-siz
/// işləyir: <c>TaskCompletionSource.SetResult</c> davamı DƏRHAL, sətir-içi icra edir.
/// Beləliklə yarış təsadüfi vaxtlamaya yox, testin özünün diktə etdiyi sıraya söykənir —
/// nəticə determinist olur.
/// </para>
/// </summary>
public class StaleLoadRaceTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    /// <summary>
    /// İki yükləmə başlayır; BİRİNCİ qəsdən GEC bitir. Siyahı SONUNCU sorğunun nəticəsi
    /// ilə dolmalı və birincinin gec gələn cavabı onu ƏZMƏMƏLİDİR.
    /// </summary>
    [Fact]
    public void List_is_filled_by_the_LAST_query_even_when_an_earlier_one_finishes_later() => Sta.Run(() =>
    {
        var directory = new GatedDirectory();
        var vm = BuildViewModel(directory);

        // 1-ci yükləmə: «a» — cavabı hələ verilmir.
        vm.SearchText = "a";
        // 2-ci yükləmə: «ab» — cavabı da hələ verilmir.
        vm.SearchText = "ab";

        Assert.Equal(2, directory.Pending.Count);

        // SONUNCU sorğu («ab») ƏVVƏL cavablanır — operator elə bunu gözləyir.
        directory.Complete(1, Summary("Abbas Nəbiyev"), Summary("Abdulla Cəfərov"));
        Assert.Equal(
            new[] { "Abbas Nəbiyev", "Abdulla Cəfərov" },
            vm.Employees.Select(r => r.FullName).ToArray());

        // KÖHNƏ sorğu («a») indi qayıdır — məhz Y-18-in reproduksiyası. «Bəhram» yalnız
        // «a» süzgəcinə düşür, ona görə siyahıda görünsə bu, ARTIQ yazılmayan sorğunun
        // nəticəsidir.
        directory.Complete(0, Summary("Abbas Nəbiyev"), Summary("Bəhram Əliyev"));

        Assert.Equal(
            new[] { "Abbas Nəbiyev", "Abdulla Cəfərov" },
            vm.Employees.Select(r => r.FullName).ToArray());
        Assert.DoesNotContain(vm.Employees, r => r.FullName == "Bəhram Əliyev");
    });

    /// <summary>
    /// Köhnəlmiş nəticə sətirləri cari siyahıya QARIŞDIRA da bilməz.
    /// <para>
    /// Bu, dublikat sətir hadisəsinin özüdür: iki yükləmə eyni kolleksiyanı doldurursa və
    /// nəticələrin bir hissəsi üst-üstə düşürsə, ekranda eyni işçi İKİ DƏFƏ görünür və
    /// «{n} aktiv işçi» sayğacı yalan danışır.
    /// </para>
    /// </summary>
    [Fact]
    public void A_late_stale_result_never_mixes_its_rows_into_the_current_list() => Sta.Run(() =>
    {
        var directory = new GatedDirectory();
        var vm = BuildViewModel(directory);

        vm.SearchText = "a";
        vm.SearchText = "ab";

        directory.Complete(1, Summary("Abbas Nəbiyev"));
        directory.Complete(0, Summary("Abbas Nəbiyev"), Summary("Bəhram Əliyev"));

        Assert.Single(vm.Employees);
        Assert.Equal("Abbas Nəbiyev", vm.Employees[0].FullName);
    });

    /// <summary>
    /// Köhnəlmiş yükləmənin XƏTASI da udulmalıdır: əks halda operator aktual (uğurlu)
    /// siyahını görür, altında isə artıq keçərsiz olan sorğunun xəta mesajı qalır.
    /// </summary>
    [Fact]
    public void A_stale_query_failure_does_not_overwrite_the_current_status() => Sta.Run(() =>
    {
        var directory = new GatedDirectory();
        var vm = BuildViewModel(directory);

        vm.SearchText = "a";
        vm.SearchText = "ab";

        directory.Complete(1, Summary("Abbas Nəbiyev"));
        var statusAfterCurrentLoad = vm.StatusMessage;

        directory.Fail(0, new InvalidOperationException("köhnə sorğu partladı"));

        Assert.Equal(statusAfterCurrentLoad, vm.StatusMessage);
        Assert.False(vm.IsBusy, "Köhnəlmiş yükləmə `IsBusy`-ni də əzməməlidir.");
    });

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private static EmployeeSummary Summary(string fullName) =>
        new(Guid.NewGuid(), fullName, SystemRole.Seller, "Satıcı");

    private static UserManagementViewModel BuildViewModel(GatedDirectory directory)
    {
        // `LoadAsync` YALNIZ `_directory` və `_actor`-a toxunur. Qalan asılılıqlar bu axında
        // çağırılmamalıdır, ona görə onlar SÜKUTLA BOŞ deyil, çağırılsa PARTLAYAN stub-lardır
        // (repo naxışı: `UnusedCredentialsStore` — bax `DailyAttendanceSheetViewModelTests`).
        var useCase = new UserManagementUseCase(
            new UnusedEmployeeRepository(), new UnusedClock(),
            new UnusedEventDispatcher(), new UnusedAudit());

        return new UserManagementViewModel(
            directory, useCase, new UnusedHasher(), new UnusedPositions(),
            new FixedActor(), NullLogger<UserManagementViewModel>.Instance);
    }

    /// <summary>
    /// Hər <c>ListActiveAsync</c> çağırışını AÇIQ saxlayır; testin özü hansı çağırışın nə
    /// vaxt bitəcəyini təyin edir.
    /// </summary>
    private sealed class GatedDirectory : IEmployeeDirectory
    {
        public List<TaskCompletionSource<IReadOnlyList<EmployeeSummary>>> Pending { get; } = new();

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(TenantScope scope, CancellationToken ct = default)
        {
            var tcs = new TaskCompletionSource<IReadOnlyList<EmployeeSummary>>();
            Pending.Add(tcs);
            return tcs.Task;
        }

        [Obsolete("tenant-siz oxu bu testdə işlədilmir")]
        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default) =>
            throw new NotSupportedException("Tenant-siz oxu çağırılmamalıdır.");

        public void Complete(int index, params EmployeeSummary[] rows) =>
            Pending[index].SetResult(rows);

        public void Fail(int index, Exception error) => Pending[index].SetException(error);
    }

    private sealed class FixedActor : ICurrentActorContext
    {
        public FixedActor() => CurrentStoreScope = StoreScope.AllStores(CurrentScope);

        public Guid ActorId { get; set; } = Guid.NewGuid();
        public SystemRole ActorRole { get; set; } = SystemRole.HrAdmin;
        public TenantScope CurrentScope { get; } = TenantScope.Create(TenantId);
        public StoreScope CurrentStoreScope { get; }
        public bool IsAuthenticated => true;
        public event EventHandler? AuthChanged { add { } remove { } }
        public void SetAuthenticatedActor(Guid actorId, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }
        public bool HasPermission(Permission permission) => true;
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }

    // ─── çağırılsalar test dayanmalıdır ───

    private sealed class UnusedEmployeeRepository : IEmployeeRepository
    {
        public Task<Employee?> GetByIdAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Employee?> GetByUsernameAsync(Guid tenantId, string username, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(Guid tenantId, Guid storeId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveAsync(Employee employee, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateCredentialsAsync(Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(Guid employeeId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class UnusedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, KompasOS.Core.Domain.Attendance.TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedEventDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<KompasOS.Core.Domain.IDomainEvent> events, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class UnusedAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class UnusedHasher : IPinHasher
    {
        public string Hash(string pin) => throw new NotSupportedException();
        public bool Verify(string pin, string hash) => throw new NotSupportedException();
        public bool IsUsingCurrentPepper(string hash) => throw new NotSupportedException();
    }

    private sealed class UnusedPositions : IPositionRepository
    {
        public Task<Position?> GetByIdAsync(Guid tenantId, Guid positionId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Position?> GetByCodeAsync(Guid? tenantId, string code, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<Position>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveAsync(Position position, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
