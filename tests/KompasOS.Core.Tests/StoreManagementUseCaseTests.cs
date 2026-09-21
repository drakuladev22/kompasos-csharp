using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Tests;

/// <summary>
/// <see cref="StoreManagementUseCase"/> — filial (mağaza) reyestri.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> filial sətri YALNIZ ilk-açılış sihirbazında yaradıla
/// bilirdi — nə port, nə use case, nə ekran vardı. Yeni axının üç invariantı burada
/// kilidlənir: səlahiyyət qapısı, kodun unikallığı/dəyişməzliyi və «silmə yoxdur,
/// yalnız deaktiv».
/// </para>
/// </summary>
public class StoreManagementUseCaseTests
{
    private static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherTenantId = Guid.Parse("99999999-9999-9999-9999-999999999999");
    private static readonly Guid ActorId = Guid.Parse("33333333-3333-3333-3333-333333333333");

#pragma warning disable CS0618 // test scope-u
    private static TenantScope Scope => TenantScope.ForTests(TenantId);
#pragma warning restore CS0618

    // ───────────────────────── səlahiyyət ─────────────────────────

    /// <summary>
    /// Seçilmiş flag `can_manage_positions`-dur — kataloqda filial üçün ayrıca flag yoxdur.
    /// Test seçimi KİLİDLƏYİR: flag dəyişsə, dəyişikliyin qəsdən olduğu görünsün.
    /// </summary>
    [Fact]
    public void Required_Permission_Is_The_Root_Ceo_Structure_Flag()
    {
        Assert.Equal(Permission.CanManagePositions, StoreManagementUseCase.RequiredPermission);
        // Hardlock RootCeo — HR_Admin və ya Mağaza Menecerinə deleqasiya oluna BİLMƏZ.
        Assert.Equal(HardlockLevel.RootCeo,
            PermissionCatalog.HardlockOf(StoreManagementUseCase.RequiredPermission));
    }

    /// <summary>
    /// Mağaza Meneceri filial reyestrini idarə edə bilməz — öz filialının saat qurşağını
    /// sürüşdürsəydi, gündəlik tabelin «gün bitdimi» qərarını və deməli gecikmə cəriməsini
    /// dəyişərdi.
    /// </summary>
    [Fact]
    public void Store_Tier_Roles_Do_Not_Get_The_Flag_By_Default()
    {
        Assert.DoesNotContain(StoreManagementUseCase.RequiredPermission,
            PermissionCatalog.DefaultsByRole[SystemRole.StoreManager]);
        Assert.DoesNotContain(StoreManagementUseCase.RequiredPermission,
            PermissionCatalog.DefaultsByRole[SystemRole.HrAdmin]);
    }

    [Fact]
    public async Task Create_Requires_The_Permission()
    {
        var f = new Fixture(grantPermission: false);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku"));
        Assert.Empty(f.Stores.Rows);
    }

    [Fact]
    public async Task Update_Requires_The_Permission()
    {
        var f = new Fixture();
        var store = await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");
        f.Permissions.Revoke(ActorId, PermissionCatalog.DbKey(StoreManagementUseCase.RequiredPermission));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => f.UseCase.UpdateAsync(Scope, ActorId, store.Id, "Yeni ad", "Kompas", null, "Asia/Baku"));
        Assert.Equal("Nizami", f.Stores.Rows.Single().Name);
    }

    [Fact]
    public async Task Deactivate_Requires_The_Permission()
    {
        var f = new Fixture();
        var store = await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");
        f.Permissions.Revoke(ActorId, PermissionCatalog.DbKey(StoreManagementUseCase.RequiredPermission));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => f.UseCase.DeactivateAsync(Scope, ActorId, store.Id));
        Assert.True(f.Stores.Rows.Single().IsActive);
    }

    /// <summary>Siyahı da qapının arxasındadır — «görmək = səlahiyyət».</summary>
    [Fact]
    public async Task List_Requires_The_Permission()
    {
        var f = new Fixture(grantPermission: false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => f.UseCase.ListAsync(Scope, ActorId));
    }

    /// <summary>
    /// Filial BİR şirkətin obyektidir — Root scope-un sentinel id-si <c>stores.tenant_id</c>
    /// FK-sını pozardı.
    /// </summary>
    [Fact]
    public async Task Root_Scope_Cannot_Manage_Stores()
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.CreateAsync(TenantScope.Root, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku"));
    }

    // ───────────────────────── yaratma / kod ─────────────────────────

    [Fact]
    public async Task Create_Persists_A_Normalized_Active_Store()
    {
        var f = new Fixture();

        var store = await f.UseCase.CreateAsync(
            Scope, ActorId, "  baki-01 ", "  Nizami küç.  ", " Kompas ", "  ", "Asia/Baku");

        Assert.Equal("BAKI-01", store.Code);
        Assert.Equal("Nizami küç.", store.Name);
        Assert.Equal("Kompas", store.Brand);
        Assert.Null(store.Address);          // boş ünvan NULL yazılır (sütun nullable)
        Assert.Equal(TenantId, store.TenantId);
        Assert.True(store.IsActive);
        // Audit sətri artıq mağazanın id-sini də daşıyır («store.create:<guid>»).
        // Səbəb: aktor sahəsi İŞÇİ üçündür (`audit_logs.actor_id` → `employees(id)`),
        // ona görə obyektin id-si mətn hissəsinə keçdi — əks halda audit «bir mağaza
        // yaradıldı» deyib HANSI olduğunu deməzdi.
        Assert.Contains(f.Audit.Actions, a => a.StartsWith("store.create", StringComparison.Ordinal));
    }

    /// <summary>
    /// <b>ƏSAS REGRESSİYA — təkrar kod.</b> <c>(tenant_id, code)</c> UNIQUE-dir; təkrar kod
    /// bazaya çatmazdan ƏVVƏL tutulmalıdır ki, istifadəçi çılpaq <c>23505</c> əvəzinə
    /// anlaşılan mesaj görsün.
    /// </summary>
    [Fact]
    public async Task Duplicate_Code_Is_Rejected()
    {
        var f = new Fixture();
        await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Başqa ad", "Kompas", null, "Asia/Baku"));

        Assert.Contains("BAKI-01", ex.Message, StringComparison.Ordinal);
        Assert.Single(f.Stores.Rows);
    }

    /// <summary>Normalizasiyadan sonra eyniləşən kod da təkrar sayılır («baki-01» = «BAKI-01»).</summary>
    [Fact]
    public async Task Duplicate_Code_Is_Detected_After_Normalization()
    {
        var f = new Fixture();
        await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.CreateAsync(Scope, ActorId, " baki-01 ", "Başqa ad", "Kompas", null, "Asia/Baku"));
    }

    /// <summary>
    /// DEAKTİV filialın kodu da tutulmuş sayılır — baza unikallığı <c>is_active</c>-ə
    /// baxmır. Əks halda «kod boşdur» deyib UNIQUE pozuntusuna düşərdik.
    /// </summary>
    [Fact]
    public async Task Deactivated_Store_Still_Holds_Its_Code()
    {
        var f = new Fixture();
        var store = await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");
        await f.UseCase.DeactivateAsync(Scope, ActorId, store.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Yeni", "Kompas", null, "Asia/Baku"));
    }

    /// <summary>Başqa şirkətin eyni kodu bu şirkəti bloklamamalıdır.</summary>
    [Fact]
    public async Task Codes_Are_Unique_Only_Within_The_Tenant()
    {
        var f = new Fixture();
        f.Stores.Seed(new StoreRecord(
            Guid.NewGuid(), OtherTenantId, "BAKI-01", "Yad filial", "Başqa brend", null, "Asia/Baku", true));

        var store = await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");
        Assert.Equal(TenantId, store.TenantId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("BAKI 01")]           // boşluq — idxal faylında sütun sərhədini pozar
    [InlineData("BAKI/01")]
    [InlineData("BAKI.01")]
    [InlineData("-BAKI")]             // ayırıcı ilə başlaya bilməz
    public async Task Malformed_Code_Is_Rejected(string code)
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<ArgumentException>(
            () => f.UseCase.CreateAsync(Scope, ActorId, code, "Nizami", "Kompas", null, "Asia/Baku"));
        Assert.Empty(f.Stores.Rows);
    }

    [Fact]
    public async Task Blank_Name_Or_Brand_Is_Rejected()
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<ArgumentException>(
            () => f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "   ", "Kompas", null, "Asia/Baku"));
        await Assert.ThrowsAsync<ArgumentException>(
            () => f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "  ", null, "Asia/Baku"));
    }

    // ───────────────────────── saat qurşağı ─────────────────────────

    /// <summary>
    /// <b>ƏSAS REGRESSİYA.</b> Qurşaq gündəlik tabelin «gün bitdimi» qərarında işlədilir
    /// (<c>AT TIME ZONE st.timezone</c>). Windows adı («Azerbaijan Standard Time») Postgres-də
    /// TANINMIR — yazılsaydı, xəta aylar sonra tabeldə üzə çıxardı.
    /// </summary>
    [Fact]
    public async Task Unknown_Timezone_Is_Rejected()
    {
        var f = new Fixture();
        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => f.UseCase.CreateAsync(
                Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Azerbaijan Standard Time"));

        Assert.Contains("Azerbaijan Standard Time", ex.Message, StringComparison.Ordinal);
        Assert.Empty(f.Stores.Rows);
    }

    /// <summary>
    /// Siyahı alınmayıbsa hər hansı dəyəri qəbul etmək «yoxlandı» illüziyası yaradardı —
    /// fail-CLOSED.
    /// </summary>
    [Fact]
    public async Task Empty_Timezone_Catalog_Blocks_The_Write()
    {
        var f = new Fixture();
        f.Stores.Timezones.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku"));
        Assert.Empty(f.Stores.Rows);
    }

    /// <summary>Qurşaq redaktə oluna bilməlidir — filial başqa vaxt qurşağına köçə bilər.</summary>
    [Fact]
    public async Task Timezone_Can_Be_Changed()
    {
        var f = new Fixture();
        var store = await f.UseCase.CreateAsync(Scope, ActorId, "IST-01", "İstanbul", "Kompas", null, "Asia/Baku");

        var updated = await f.UseCase.UpdateAsync(
            Scope, ActorId, store.Id, "İstanbul", "Kompas", null, "Europe/Istanbul");

        Assert.Equal("Europe/Istanbul", updated.Timezone);
        Assert.Equal("Europe/Istanbul", f.Stores.Rows.Single().Timezone);
    }

    // ───────────────────────── redaktə ─────────────────────────

    /// <summary>
    /// <b>ƏSAS REGRESSİYA — kod dəyişməzdir.</b> Kod toplu idxal CSV-lərinin filialı
    /// göstərdiyi xarici açardır; use case imzasında ümumiyyətlə kod parametri yoxdur, bu
    /// test isə redaktədən sonra dəyərin qorunduğunu yoxlayır.
    /// </summary>
    [Fact]
    public async Task Update_Preserves_The_Code_And_Active_Flag()
    {
        var f = new Fixture();
        var store = await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");

        var updated = await f.UseCase.UpdateAsync(
            Scope, ActorId, store.Id, "Nizami küç. 12", "Kompas Express", "Bakı, Nizami 12", "Asia/Baku");

        Assert.Equal("BAKI-01", updated.Code);
        Assert.True(updated.IsActive);
        Assert.Equal("Nizami küç. 12", updated.Name);
        Assert.Equal("Kompas Express", updated.Brand);
        Assert.Equal("Bakı, Nizami 12", updated.Address);
        Assert.Contains(f.Audit.Actions, a => a.StartsWith("store.update", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Update_Of_A_Missing_Store_Fails_Loudly()
    {
        var f = new Fixture();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.UpdateAsync(Scope, ActorId, Guid.NewGuid(), "Ad", "Brend", null, "Asia/Baku"));
    }

    // ───────────────────────── deaktiv / bərpa ─────────────────────────

    /// <summary>
    /// <b>ƏSAS REGRESSİYA — SİLMƏ YOXDUR.</b> Sətir bazada qalır; yalnız bayraq dəyişir.
    /// Silinsəydi davamiyyət/cərimə tarixçəsi sahibsiz qalardı.
    /// </summary>
    [Fact]
    public async Task Deactivate_Keeps_The_Row_And_Audits()
    {
        var f = new Fixture();
        var store = await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");

        await f.UseCase.DeactivateAsync(Scope, ActorId, store.Id);

        var row = Assert.Single(f.Stores.Rows);
        Assert.False(row.IsActive);
        Assert.Equal("BAKI-01", row.Code);
        Assert.Contains(f.Audit.Actions, a => a.StartsWith("store.deactivate", StringComparison.Ordinal));
    }

    /// <summary>
    /// Port müqaviləsində silmə metodu ÜMUMİYYƏTLƏ olmamalıdır — «silmək olmaz» qaydası
    /// çağıranın nizam-intizamına deyil, imzaya bağlanır.
    /// </summary>
    [Fact]
    public void The_Port_Exposes_No_Delete_Operation() =>
        Assert.DoesNotContain(
            typeof(IStoreRepository).GetMethods(),
            m => m.Name.Contains("Delete", StringComparison.OrdinalIgnoreCase)
              || m.Name.Contains("Remove", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task Reactivate_Restores_The_Store()
    {
        var f = new Fixture();
        var store = await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");
        await f.UseCase.DeactivateAsync(Scope, ActorId, store.Id);

        await f.UseCase.ReactivateAsync(Scope, ActorId, store.Id);

        Assert.True(f.Stores.Rows.Single().IsActive);
        Assert.Contains(f.Audit.Actions, a => a.StartsWith("store.reactivate", StringComparison.Ordinal));
    }

    /// <summary>
    /// Təkrar deaktiv audit izini çirkləndirərdi («deaktiv etdim» yazısı heç nə
    /// dəyişməyən əməliyyat üçün).
    /// </summary>
    [Fact]
    public async Task Deactivating_Twice_Fails_Loudly()
    {
        var f = new Fixture();
        var store = await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");
        await f.UseCase.DeactivateAsync(Scope, ActorId, store.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => f.UseCase.DeactivateAsync(Scope, ActorId, store.Id));
        Assert.Equal(1, f.Audit.Actions.Count(a => a.StartsWith("store.deactivate", StringComparison.Ordinal)));
    }

    // ───────────────────────── siyahı ─────────────────────────

    /// <summary>Deaktiv filial siyahıdan YOX OLMUR — o, hələ də tarixçənin sahibidir.</summary>
    [Fact]
    public async Task List_Can_Include_Inactive_Stores()
    {
        var f = new Fixture();
        var a = await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-01", "Nizami", "Kompas", null, "Asia/Baku");
        await f.UseCase.CreateAsync(Scope, ActorId, "BAKI-02", "Gənclik", "Kompas", null, "Asia/Baku");
        await f.UseCase.DeactivateAsync(Scope, ActorId, a.Id);

        Assert.Equal(2, (await f.UseCase.ListAsync(Scope, ActorId, includeInactive: true)).Count);
        Assert.Single(await f.UseCase.ListAsync(Scope, ActorId, includeInactive: false));
    }

    // ═══════════════════════════ test qoşquları ═══════════════════════════

    private sealed class Fixture
    {
        public FakeStoreRepository Stores { get; } = new();
        public FakePermissionService Permissions { get; } = new();
        public FakeAuditLog Audit { get; } = new();
        public StoreManagementUseCase UseCase { get; }

        public Fixture(bool grantPermission = true)
        {
            if (grantPermission)
                Permissions.Grant(ActorId, PermissionCatalog.DbKey(StoreManagementUseCase.RequiredPermission));
            UseCase = new StoreManagementUseCase(Stores, Permissions, Audit);
        }
    }

    /// <summary>Yaddaşda filial reyestri — adapterin davranışını təqlid edir.</summary>
    private sealed class FakeStoreRepository : IStoreRepository
    {
        private readonly List<StoreRecord> _rows = new();

        public IReadOnlyList<StoreRecord> Rows => _rows.Where(r => r.TenantId == TenantId).ToList();
        public List<string> Timezones { get; } = new() { "Asia/Baku", "Europe/Istanbul", "UTC" };

        public void Seed(StoreRecord store) => _rows.Add(store);

        public Task<IReadOnlyList<StoreRecord>> ListAsync(
            TenantScope tenantScope, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StoreRecord>>(_rows
                .Where(r => tenantScope.IsRoot || r.TenantId == tenantScope.TenantId)
                .Where(r => includeInactive || r.IsActive)
                .OrderByDescending(r => r.IsActive).ThenBy(r => r.Name, StringComparer.Ordinal)
                .ToList());

        public Task<StoreRecord?> GetByIdAsync(
            TenantScope tenantScope, Guid storeId, CancellationToken ct = default) =>
            Task.FromResult(_rows.FirstOrDefault(
                r => r.Id == storeId && (tenantScope.IsRoot || r.TenantId == tenantScope.TenantId)));

        public Task<Guid?> FindIdByCodeAsync(
            TenantScope tenantScope, string code, CancellationToken ct = default)
        {
            var hit = _rows.FirstOrDefault(
                r => r.TenantId == tenantScope.TenantId && string.Equals(r.Code, code, StringComparison.Ordinal));
            return Task.FromResult(hit?.Id);
        }

        public Task InsertAsync(TenantScope tenantScope, StoreRecord store, CancellationToken ct = default)
        {
            _rows.Add(store);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(TenantScope tenantScope, StoreRecord store, CancellationToken ct = default)
        {
            var index = _rows.FindIndex(r => r.Id == store.Id);
            if (index < 0) throw new InvalidOperationException("Filial tapılmadı.");
            // Adapter kimi davranır: kod və aktivlik UPDATE siyahısında YOXDUR.
            _rows[index] = _rows[index] with
            {
                Name = store.Name,
                Brand = store.Brand,
                Address = store.Address,
                Timezone = store.Timezone,
                TechnicalContactEmployeeId = store.TechnicalContactEmployeeId,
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
            Task.FromResult<IReadOnlyList<string>>(Timezones.ToList());
    }

    private sealed class FakePermissionService : IPermissionService
    {
        private readonly HashSet<(Guid, string)> _granted = new();

        public void Grant(Guid userId, string key) => _granted.Add((userId, key));
        public void Revoke(Guid userId, string key) => _granted.Remove((userId, key));

        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(_granted.Contains((userId, permissionKey)));

        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeAuditLog : IAuditLog
    {
        public List<string> Actions { get; } = new();

        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        {
            Actions.Add(action);
            return Task.CompletedTask;
        }
    }
}
