using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.RootControl;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// Root Control Center — ŞİRKƏT (TENANT) SEÇİCİSİ reqressiya testləri.
///
/// <para>
/// <b>BUG:</b> ekran <c>ICurrentActorContext.CurrentScope</c>-u göndərirdi. Vendor Root
/// hesabı konkret şirkətə bağlı deyil — <c>LoginViewModel.ApplyAuthenticatedActor</c>
/// <c>r.TenantId</c> null olduqda dev bootstrap-dan TƏSADÜFİ GUID götürür. Nəticə:
/// <c>system_limits</c>-ə (PK <c>(tenant_id, limit_key)</c>) ya heç kimin oxumadığı
/// sətir yazılırdı, ya da SƏHV şirkətin parametri dəyişirdi.
/// </para>
/// </summary>
public class RootControlTenantSelectionTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // ── şirkət seçilməyəndə yazı bloklanır ──────────────────────────────────

    [Fact]
    public async Task Save_Is_Blocked_When_No_Company_Is_Selected()
    {
        var service = new FakeRootControlService();
        var vm = Build(service, Directory((TenantA, "Alfa MMC", "ACTIVE"), (TenantB, "Beta MMC", "ACTIVE")));

        await vm.LoadAsync();

        // İki şirkət var → avtoseçim YOXDUR (hansı olduğu təxmin edilə bilməz).
        Assert.Null(vm.SelectedTenant);
        Assert.False(vm.SaveAllCommand.CanExecute(null));

        // Dəyişiklik olsa belə yazı getmir.
        // Dəyər ETİBARLIDIR — test şirkət qapısını yoxlayır, validasiyanı yox.
        FirstFineRow(vm).PendingValue = "1.50";
        await vm.SaveAllCommand.ExecuteAsync(null);

        Assert.Empty(service.Writes);
        // Səbəb SÜKUTLA udulmur — istifadəçi nə etməli olduğunu oxuyur.
        Assert.Contains("şirkət seçin", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Save_Uses_The_Selected_Company_Scope_Not_The_Actor_Scope()
    {
        var service = new FakeRootControlService();
        var actor = Actor();               // vendor Root — scope-u təsadüfi dev GUID-dir
        var vm = Build(service, Directory((TenantB, "Beta MMC", "ACTIVE")), actor);

        await vm.LoadAsync();
        Assert.NotNull(vm.SelectedTenant);

        var row = FirstFineRow(vm);
        // Dəyər öz hüdudundan KEÇMƏLİDİR, əks halda yazma validasiyada dayanar və test
        // scope-u deyil, validasiyanı yoxlamış olardı.
        row.PendingValue = "2.75";
        await vm.SaveAllCommand.ExecuteAsync(null);

        var write = Assert.Single(service.Writes);
        Assert.Equal(TenantB, write.Scope.TenantId);
        Assert.NotEqual(actor.CurrentScope.TenantId, write.Scope.TenantId);
    }

    // ── seçim dəyişəndə dəyərlər yenidən yüklənir ───────────────────────────

    /// <summary>
    /// Canlı QA (2026-10-03) — panel kataloqdakı ~127 parametrin HƏR BİRİNİ ayrıca bağlantı və
    /// sorğu ilə ARDICIL oxuyurdu; Sinqapurdakı pooler-lə bu, ~20 s «Yüklənir» demək idi (ekran
    /// çəkilişi 15 s-də kəsildi). Şirkət seçiləndə bütün dəyərlər BİR oxu ilə gəlməlidir.
    /// </summary>
    [Fact]
    public async Task Loading_A_Company_Reads_All_Parameters_In_One_Batch()
    {
        var service = new FakeRootControlService();
        service.Values[(TenantA, RootControlCatalog.All[0].Key)] = "A-dəyəri";

        var vm = Build(service, Directory((TenantA, "Alfa MMC", "ACTIVE"), (TenantB, "Beta MMC", "ACTIVE")));
        await vm.LoadAsync();
        vm.SelectedTenant = vm.Tenants.Single(t => t.TenantId == TenantA);
        await vm.PendingReload;

        Assert.Equal(0, service.SingleReads);
        Assert.Equal(1, service.BatchReads);
        Assert.Equal("A-dəyəri", RowFor(vm, RootControlCatalog.All[0].Key).CurrentValue);
    }

    [Fact]
    public async Task Changing_The_Company_Reloads_The_Values()
    {
        var service = new FakeRootControlService();
        service.Values[(TenantA, RootControlCatalog.All[0].Key)] = "A-dəyəri";
        service.Values[(TenantB, RootControlCatalog.All[0].Key)] = "B-dəyəri";

        var vm = Build(service, Directory((TenantA, "Alfa MMC", "ACTIVE"), (TenantB, "Beta MMC", "ACTIVE")));
        await vm.LoadAsync();

        vm.SelectedTenant = vm.Tenants.Single(t => t.TenantId == TenantA);
        await vm.PendingReload;
        Assert.Equal("A-dəyəri", RowFor(vm, RootControlCatalog.All[0].Key).CurrentValue);

        vm.SelectedTenant = vm.Tenants.Single(t => t.TenantId == TenantB);
        await vm.PendingReload;
        // KRİTİK: köhnə şirkətin dəyəri ekranda QALMAMALIDIR.
        Assert.Equal("B-dəyəri", RowFor(vm, RootControlCatalog.All[0].Key).CurrentValue);
    }

    [Fact]
    public async Task Deselecting_The_Company_Clears_The_Previous_Companys_Values()
    {
        var service = new FakeRootControlService();
        service.Values[(TenantA, RootControlCatalog.All[0].Key)] = "A-dəyəri";

        var vm = Build(service, Directory((TenantA, "Alfa MMC", "ACTIVE")));
        await vm.LoadAsync();
        Assert.Equal("A-dəyəri", RowFor(vm, RootControlCatalog.All[0].Key).CurrentValue);

        vm.SelectedTenant = null;

        // Defolta qayıdır — «A-dəyəri» ekranda qalsaydı, istifadəçi onu başqa şirkətin
        // dəyəri sanıb yadda saxlaya bilərdi.
        Assert.Equal(RootControlCatalog.All[0].DefaultRaw, RowFor(vm, RootControlCatalog.All[0].Key).CurrentValue);
        Assert.False(vm.SaveAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unsaved_Edits_Are_Discarded_On_Switch_And_The_User_Is_Told()
    {
        var service = new FakeRootControlService();
        var vm = Build(service, Directory((TenantA, "Alfa MMC", "ACTIVE"), (TenantB, "Beta MMC", "ACTIVE")));
        await vm.LoadAsync();

        vm.SelectedTenant = vm.Tenants.Single(t => t.TenantId == TenantA);
        await vm.PendingReload;
        FirstFineRow(vm).PendingValue = "3.25";
        Assert.True(FirstFineRow(vm).IsDirty);

        vm.SelectedTenant = vm.Tenants.Single(t => t.TenantId == TenantB);
        await vm.PendingReload;

        Assert.False(FirstFineRow(vm).IsDirty);
        // Xəbərdarlıq StatusMessage-də OLSAYDI, dərhal sonrakı «… yükləndi» mesajı onu
        // üzərinə yazardı və istifadəçi dəyişikliklərini itirdiyini görməzdi.
        Assert.Contains("ləğv edildi", vm.DiscardedEditsNotice, StringComparison.OrdinalIgnoreCase);
    }

    // ── tək şirkət avtomatik seçilir ────────────────────────────────────────

    [Fact]
    public async Task A_Single_Company_Is_Selected_Automatically()
    {
        var vm = Build(new FakeRootControlService(), Directory((TenantA, "Alfa MMC", "ACTIVE")));

        await vm.LoadAsync();

        Assert.NotNull(vm.SelectedTenant);
        Assert.Equal(TenantA, vm.SelectedTenant!.TenantId);
        Assert.True(vm.SaveAllCommand.CanExecute(null));
        Assert.Contains("Alfa MMC", vm.SelectedTenantHeader);
    }

    // ── boş / oxunmayan siyahı AÇIQ izah edilir ─────────────────────────────

    [Fact]
    public async Task An_Empty_Company_List_Explains_Itself()
    {
        var vm = Build(new FakeRootControlService(), Directory());

        await vm.LoadAsync();

        Assert.Empty(vm.Tenants);
        Assert.False(string.IsNullOrWhiteSpace(vm.TenantLoadError));
        // İDDİA DƏYİŞDİ: əvvəl mesajın «tenants» sözünü SAXLAMASINI tələb edirdi, yəni
        // testin özü baza cədvəl adının istifadəçiyə göstərilməsini kilidləyirdi. Skrinşot
        // auditi bunu sızma kimi tapdı — sxem adı ekranda olmamalıdır. Testin ƏSL niyyəti
        // «boş siyahı özünü izah edir»dir; indi məhz o yoxlanılır.
        Assert.Contains("şirkət", vm.TenantLoadError!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("vendor.", vm.TenantLoadError!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("kompasos.", vm.TenantLoadError!, StringComparison.OrdinalIgnoreCase);
        Assert.False(vm.SaveAllCommand.CanExecute(null));

        // XAML-dəki «yenilə» düyməsi məhz bu komandaya bağlanır — adın mövcudluğu
        // burada kompilyasiya ilə təsdiqlənir (binding səhvi runtime-da səssiz olardı).
        await vm.LoadTenantsCommand.ExecuteAsync(null);
        Assert.Empty(vm.Tenants);
    }

    [Fact]
    public async Task A_Failing_Company_List_Shows_The_Ports_Own_Reason_Verbatim()
    {
        const string reason = "`kompasos.tenants` cədvəli tapılmadı — DB sxemi qurulmayıb.";
        var vm = Build(new FakeRootControlService(), new ThrowingDirectory(new InvalidOperationException(reason)));

        await vm.LoadAsync();

        // Generik «Xəta» ilə əvəz edilmir — portun diaqnozu olduğu kimi göstərilir.
        Assert.Equal(reason, vm.TenantLoadError);
        Assert.Equal(reason, vm.StatusMessage);
    }

    // ── köməkçilər ──────────────────────────────────────────────────────────

    private static RootParamRowViewModel RowFor(RootControlViewModel vm, string key) =>
        vm.Groups.SelectMany(g => g.Rows).Single(r => r.Key == key);

    /// <summary>
    /// «Cərimə» bölməsinin ilk sətri. Əvvəl <c>vm.Fines</c> idi — qruplar kataloqdan
    /// hesablandığı üçün indi kateqoriya ilə soruşulur.
    /// </summary>
    private static RootParamRowViewModel FirstFineRow(RootControlViewModel vm) =>
        vm.RowsOf(RootParamCategory.Fines).First();

    private static CurrentActorContext Actor()
    {
        var actor = new CurrentActorContext();
        actor.SetAuthenticatedActor(Guid.NewGuid(), SystemRole.Root, actor.CurrentScope, actor.CurrentStoreScope);
        return actor;
    }

    private static RootControlViewModel Build(IRootControlService service,
                                              IRootControlTenantDirectory directory,
                                              ICurrentActorContext? actor = null)
    {
        var vm = new RootControlViewModel(service, directory, actor ?? Actor(),
                                          NullLogger<RootControlViewModel>.Instance);
        // Modal MessageBox test prosesini dondurardı — seam ilə «Bəli» simulyasiya olunur.
        vm.ConfirmDialog = (_, _) => true;
        vm.ErrorDialog = (_, _) => { };
        return vm;
    }

    private static IRootControlTenantDirectory Directory(params (Guid, string, string)[] rows) =>
        new FakeTenantDirectory(rows);

    private sealed class FakeTenantDirectory : IRootControlTenantDirectory
    {
        private readonly (Guid, string, string)[] _rows;
        public FakeTenantDirectory((Guid, string, string)[] rows) => _rows = rows;

        public Task<IReadOnlyList<(Guid TenantId, string CompanyName, string Status)>> ListAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<(Guid, string, string)>>(_rows.ToList());
    }

    private sealed class ThrowingDirectory : IRootControlTenantDirectory
    {
        private readonly Exception _ex;
        public ThrowingDirectory(Exception ex) => _ex = ex;

        public Task<IReadOnlyList<(Guid TenantId, string CompanyName, string Status)>> ListAsync(
            CancellationToken cancellationToken = default) => Task.FromException<IReadOnlyList<(Guid, string, string)>>(_ex);
    }

    /// <summary>
    /// Tenant-aware saxta servis: dəyərləri <c>(tenant, key)</c> cütü ilə saxlayır —
    /// yəni test səhv tenant-ə yazmağı GÖRÜR (tenant-siz saxta impl bunu gizlədərdi).
    /// </summary>
    private sealed class FakeRootControlService : IRootControlService
    {
        public Dictionary<(Guid Tenant, string Key), string> Values { get; } = new();
        public List<(TenantScope Scope, string Key, string Value)> Writes { get; } = new();

        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Tenant-siz oxu bu ekranda istifadə olunmamalıdır.");

        public int SingleReads { get; private set; }
        public int BatchReads { get; private set; }

        public Task<string?> GetAsync(TenantScope tenantScope, string key, CancellationToken cancellationToken = default)
        {
            SingleReads++;
            return Task.FromResult(Values.TryGetValue((tenantScope.TenantId, key), out var v) ? v : null);
        }

        public Task<IReadOnlyDictionary<string, string?>> GetManyAsync(
            TenantScope tenantScope, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
        {
            BatchReads++;
            return Task.FromResult<IReadOnlyDictionary<string, string?>>(keys.ToDictionary(
                k => k, k => Values.TryGetValue((tenantScope.TenantId, k), out var v) ? v : (string?)null));
        }

        public Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole,
                                   CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Tenant-siz yazı bu ekranda istifadə olunmamalıdır.");

        public Task<bool> SetAsync(TenantScope tenantScope, string key, string rawValue, Guid actorId,
                                   SystemRole actorRole, CancellationToken cancellationToken = default)
        {
            Writes.Add((tenantScope, key, rawValue));
            Values[(tenantScope.TenantId, key)] = rawValue;
            return Task.FromResult(true);
        }
    }
}
