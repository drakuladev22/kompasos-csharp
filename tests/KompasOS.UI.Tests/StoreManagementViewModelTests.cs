using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Stores;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.UI.Tests;

/// <summary>
/// <see cref="StoreManagementViewModel"/> — filial reyestri ekranı.
///
/// <para>
/// <b>Diqqət mərkəzi BREND SAHƏSİDİR.</b> <c>kompasos.stores.brand</c> NOT NULL-dur, lakin
/// heç bir brend kataloqu yoxdur və sahə bu iterasiyaya qədər YALNIZ ilk-açılış sihirbazında
/// yazılırdı (C#-da heç yerdə oxunmurdu — ölü sütun). Sərbəst mətn olaraq açılsaydı «Enza
/// Home» / «ENZA HOME» üç ayrı brendə bölünüb hesabatların brend qruplaşdırmasını SƏSSİZCƏ
/// parçalayardı; ona görə forma mövcud yazılışları təklif edir.
/// </para>
/// </summary>
public class StoreManagementViewModelTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ActorId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // ─────────────────────────── səlahiyyət ───────────────────────────

    /// <summary>
    /// «Görmək = səlahiyyət» — flag olmadan ekran DATA GƏTİRMİR. Yalnız düymələri söndürmək
    /// kifayət etməzdi: siyahı onsuz da yüklənərdi.
    /// </summary>
    [Fact]
    public async Task Without_The_Permission_Nothing_Is_Loaded()
    {
        var f = new Fixture(hasPermission: false);
        await f.ViewModel.LoadAsync();

        Assert.Empty(f.ViewModel.Stores);
        Assert.Empty(f.ViewModel.BrandSuggestions);
        // Texniki bayraq kodu deyil, oxunaqlı ad (canlı QA, 2026-09-26).
        Assert.DoesNotContain("can_manage_positions", f.ViewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains("səlahiyyəti yoxdur", f.ViewModel.StatusMessage, StringComparison.Ordinal);
    }

    // ─────────────────────────── brend təklifləri ───────────────────────────

    /// <summary>Təkrarlanan brend siyahıda BİR dəfə görünür və əlifba sırasındadır.</summary>
    [Fact]
    public async Task Brand_Suggestions_Are_Distinct_And_Sorted()
    {
        var f = new Fixture();
        f.Stores.Seed(Store("BAKI-01", "Nizami", "Enza Home"));
        f.Stores.Seed(Store("BAKI-02", "Gənclik", "Enza Home"));
        f.Stores.Seed(Store("BAKI-03", "28 May", "Adore"));

        await f.ViewModel.LoadAsync();

        Assert.Equal(new[] { "Adore", "Enza Home" }, f.ViewModel.BrandSuggestions);
    }

    /// <summary>
    /// DEAKTİV filialın brendi də təklif olunur — bağlanmış «Enza Home» filialının yerinə
    /// yenisi açılanda yazılış eyni qalmalıdır, əks halda köhnə və yeni sətirlər hesabatda
    /// iki fərqli brend kimi görünərdi.
    /// </summary>
    [Fact]
    public async Task Brand_Suggestions_Include_Deactivated_Stores()
    {
        var f = new Fixture();
        f.Stores.Seed(Store("BAKI-01", "Nizami", "Adore"));
        f.Stores.Seed(Store("BAKI-09", "Bağlanmış", "Enza Home", isActive: false));

        await f.ViewModel.LoadAsync();

        Assert.Contains("Enza Home", f.ViewModel.BrandSuggestions);
    }

    /// <summary>
    /// Yeni brend yaradılandan sonra o, dərhal təklif siyahısına düşməlidir — növbəti filial
    /// eyni yazılışı təkrarlaya bilsin.
    /// </summary>
    [Fact]
    public async Task A_New_Brand_Joins_The_Suggestions_After_Save()
    {
        var f = new Fixture();
        await f.ViewModel.LoadAsync();
        Assert.Empty(f.ViewModel.BrandSuggestions);

        f.ViewModel.NewStoreCommand.Execute(null);
        f.ViewModel.FormCode = "BAKI-01";
        f.ViewModel.FormName = "Nizami";
        f.ViewModel.FormBrand = "Enza Home";
        f.ViewModel.FormTimezone = "Asia/Baku";
        await f.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "Enza Home" }, f.ViewModel.BrandSuggestions);
        Assert.False(f.ViewModel.IsEditorOpen);
    }

    // ─────────────────────────── brend validasiyası ───────────────────────────

    /// <summary>
    /// <c>brand</c> NOT NULL-dur — boş dəyər DB-yə çatsaydı çılpaq <c>23502</c> verərdi.
    /// Ekran anlaşılan mesaj göstərməli və sətri YAZMAMALIDIR.
    /// </summary>
    [Fact]
    public async Task Blank_Brand_Blocks_The_Save()
    {
        var f = new Fixture();
        await f.ViewModel.LoadAsync();

        f.ViewModel.NewStoreCommand.Execute(null);
        f.ViewModel.FormCode = "BAKI-01";
        f.ViewModel.FormName = "Nizami";
        f.ViewModel.FormBrand = "   ";
        f.ViewModel.FormTimezone = "Asia/Baku";
        await f.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Empty(f.Stores.Rows);
        Assert.Contains("Brend", f.ViewModel.StatusMessage, StringComparison.Ordinal);
        // Forma AÇIQ qalır — istifadəçi yazdıqlarını itirməsin.
        Assert.True(f.ViewModel.IsEditorOpen);
    }

    /// <summary>Kənar boşluqlar kəsilir — «Enza Home » ayrıca brend yaratmasın.</summary>
    [Fact]
    public async Task Brand_Is_Trimmed_Before_It_Reaches_The_Database()
    {
        var f = new Fixture();
        await f.ViewModel.LoadAsync();

        f.ViewModel.NewStoreCommand.Execute(null);
        f.ViewModel.FormCode = "BAKI-01";
        f.ViewModel.FormName = "Nizami";
        f.ViewModel.FormBrand = "  Enza Home  ";
        f.ViewModel.FormTimezone = "Asia/Baku";
        await f.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Enza Home", f.Stores.Rows.Single().Brand);
    }

    /// <summary>Redaktə formasında brend mövcud dəyərlə doldurulur (təsadüfən silinməsin).</summary>
    [Fact]
    public async Task Editing_Preloads_The_Current_Brand()
    {
        var f = new Fixture();
        f.Stores.Seed(Store("BAKI-01", "Nizami", "Enza Home"));
        await f.ViewModel.LoadAsync();

        f.ViewModel.SelectedStore = f.ViewModel.Stores.Single();
        f.ViewModel.EditStoreCommand.Execute(null);

        Assert.Equal("Enza Home", f.ViewModel.FormBrand);
        Assert.False(f.ViewModel.IsCreateMode);
    }

    /// <summary>Brend redaktə oluna bilməlidir — filial başqa brendə keçə bilər.</summary>
    [Fact]
    public async Task Brand_Can_Be_Changed()
    {
        var f = new Fixture();
        f.Stores.Seed(Store("BAKI-01", "Nizami", "Enza Home"));
        await f.ViewModel.LoadAsync();

        f.ViewModel.SelectedStore = f.ViewModel.Stores.Single();
        f.ViewModel.EditStoreCommand.Execute(null);
        f.ViewModel.FormBrand = "Adore";
        await f.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Adore", f.Stores.Rows.Single().Brand);
        Assert.Equal(new[] { "Adore" }, f.ViewModel.BrandSuggestions);
    }

    // ═══════════════════════════ test qoşquları ═══════════════════════════

    private static StoreRecord Store(string code, string name, string brand, bool isActive = true) =>
        new(Guid.NewGuid(), TenantId, code, name, brand, null, "Asia/Baku", isActive);

    /// <summary>
    /// Ekran REAL <see cref="StoreManagementUseCase"/> ilə işə salınır — yalnız portlar
    /// saxtadır. Belədə ekranın ARXASINDAKI qaydalar (səlahiyyət, trim, NOT NULL validasiyası)
    /// test yolunda yan keçilmir.
    /// </summary>
    private sealed class Fixture
    {
        public FakeStoreRepository Stores { get; } = new();
        public StoreManagementViewModel ViewModel { get; }

        public Fixture(bool hasPermission = true)
        {
            var permissions = new FakePermissionService();
            if (hasPermission)
                permissions.Grant(ActorId, PermissionCatalog.DbKey(StoreManagementUseCase.RequiredPermission));

            var useCase = new StoreManagementUseCase(Stores, permissions, new NoopAuditLog());

            ViewModel = new StoreManagementViewModel(
                useCase,
                new FakeStoreActorContext(hasPermission),
                NullLogger<StoreManagementViewModel>.Instance);
        }
    }

    private sealed class FakeStoreRepository : IStoreRepository
    {
        private readonly List<StoreRecord> _rows = new();

        public IReadOnlyList<StoreRecord> Rows => _rows.ToList();

        public void Seed(StoreRecord store) => _rows.Add(store);

        public Task<IReadOnlyList<StoreRecord>> ListAsync(
            TenantScope tenantScope, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StoreRecord>>(_rows
                .Where(r => r.TenantId == tenantScope.TenantId)
                .Where(r => includeInactive || r.IsActive)
                .OrderByDescending(r => r.IsActive).ThenBy(r => r.Name, StringComparer.Ordinal)
                .ToList());

        public Task<StoreRecord?> GetByIdAsync(
            TenantScope tenantScope, Guid storeId, CancellationToken ct = default) =>
            Task.FromResult(_rows.FirstOrDefault(
                r => r.Id == storeId && r.TenantId == tenantScope.TenantId));

        public Task<Guid?> FindIdByCodeAsync(
            TenantScope tenantScope, string code, CancellationToken ct = default) =>
            Task.FromResult(_rows
                .FirstOrDefault(r => r.TenantId == tenantScope.TenantId
                                  && string.Equals(r.Code, code, StringComparison.Ordinal))?.Id);

        public Task InsertAsync(TenantScope tenantScope, StoreRecord store, CancellationToken ct = default)
        {
            _rows.Add(store);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(TenantScope tenantScope, StoreRecord store, CancellationToken ct = default)
        {
            var index = _rows.FindIndex(r => r.Id == store.Id);
            if (index < 0) throw new InvalidOperationException("Filial tapılmadı.");
            // Adapter kimi: `code` və `is_active` UPDATE siyahısında YOXDUR.
            _rows[index] = _rows[index] with
            {
                Name = store.Name,
                Brand = store.Brand,
                Address = store.Address,
                Timezone = store.Timezone,
            };
            return Task.CompletedTask;
        }

        public Task SetActiveAsync(
            TenantScope tenantScope, Guid storeId, bool isActive, CancellationToken ct = default)
        {
            var index = _rows.FindIndex(r => r.Id == storeId);
            if (index < 0) throw new InvalidOperationException("Filial tapılmadı.");
            _rows[index] = _rows[index] with { IsActive = isActive };
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> ListTimezonesAsync(
            TenantScope tenantScope, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new List<string> { "Asia/Baku", "Europe/Istanbul", "UTC" });
    }

    private sealed class FakePermissionService : IPermissionService
    {
        private readonly HashSet<(Guid, string)> _granted = new();

        public void Grant(Guid userId, string key) => _granted.Add((userId, key));

        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(_granted.Contains((userId, permissionKey)));

        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class NoopAuditLog : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeStoreActorContext : ICurrentActorContext
    {
        private readonly bool _hasPermission;

        public FakeStoreActorContext(bool hasPermission)
        {
            _hasPermission = hasPermission;
            CurrentStoreScope = StoreScope.AllStores(CurrentScope);
        }

        public Guid ActorId { get; set; } = StoreManagementViewModelTests.ActorId;
        public SystemRole ActorRole { get; set; } = SystemRole.Ceo;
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
}
