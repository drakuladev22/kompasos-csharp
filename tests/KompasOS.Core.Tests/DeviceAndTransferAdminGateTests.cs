using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

// `TenantScope.ForTests` QƏSDƏN obsolete-dir (istehsalat kodu `Create` işlətməlidir);
// test qoşqusunda o, yeganə düzgün yoldur.
#pragma warning disable CS0618

namespace KompasOS.Core.Tests;

/// <summary>
/// #43 və #29 — YENİ İDARƏETMƏ SƏTHLƏRİNİN İCAZƏ QAPILARI.
///
/// <para>
/// <b>Niyə bu testlər var:</b> hər iki use-case ekransız yaşayırdı və məhz buna görə qapısı
/// da diqqətdən qaçmışdı — <see cref="DeviceRegistrationUseCase"/>-də səlahiyyət yoxlaması
/// ÜMUMİYYƏTLƏ yox idi, <see cref="EmployeeTransferUseCase"/> isə yalnız
/// <see cref="StoreScope"/>-a baxırdı (flag kataloqda vardı, kod ona baxmırdı). Ekran əlavə
/// edildiyi an bu boşluqlar real istismar səthinə çevrilir; testlər onların geri qayıtmasını
/// struktur olaraq bloklayır.
/// </para>
/// </summary>
public sealed class DeviceAndTransferAdminGateTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Actor = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Device = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid FromStore = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid ToStore = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Employee = Guid.Parse("66666666-6666-6666-6666-666666666666");

    // ══════════════════ #43 — cihaz idarəetməsi ══════════════════

    [Fact]
    public async Task Cihaz_siyahisi_icazesiz_aktora_ACIQ_istisna_atir()
    {
        var uc = Devices(allow: false);

        // ƏSAS ZƏMANƏT: boş siyahı QAYTARILMIR. Boş siyahı «cihaz yoxdur» kimi oxunardı və
        // icazəsiz aktor kassa PC-lərinin adlarını görməsə də, admin problemi tapa bilməzdi.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => uc.ListAsync(TenantScope.ForTests(Tenant), Actor));
    }

    [Fact]
    public async Task Cihaz_bloklamasi_icazesiz_aktora_ACIQ_istisna_atir()
    {
        var uc = Devices(allow: false);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => uc.BlockAsync(TenantScope.ForTests(Tenant), Actor, Device, "oğurlanmış cihazdır"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("qısa")]
    public async Task Blok_sebebi_qisadirsa_emeliyyat_rədd_edilir(string reason)
    {
        var store = new RecordingDeviceStore();
        var uc = Devices(allow: true, store: store);

        await Assert.ThrowsAsync<ArgumentException>(
            () => uc.BlockAsync(TenantScope.ForTests(Tenant), Actor, Device, reason));

        // Anbara HEÇ NƏ getmir: validasiya yazmadan ƏVVƏLdir, əks halda səbəbsiz bloklanmış
        // cihaz bazada qalar və niyəsi əbədi itərdi.
        Assert.Empty(store.Blocked);
    }

    [Fact]
    public async Task Icazeli_aktor_cihazi_bloklaya_bilir()
    {
        var store = new RecordingDeviceStore();
        var uc = Devices(allow: true, store: store);

        var ok = await uc.BlockAsync(
            TenantScope.ForTests(Tenant), Actor, Device, "  oğurlanmış cihazdır  ");

        Assert.True(ok);
        // Səbəb TRIM olunur — sondakı boşluqlar audit sətrində mənasız fərq yaradardı.
        Assert.Equal(("oğurlanmış cihazdır", Device), store.Blocked[0]);
    }

    [Fact]
    public async Task Anbar_portu_desteklemirse_ACIQ_NotSupported_gelir()
    {
        // `MinimalDeviceStore` yalnız köhnə üç metodu implementasiya edir — yeni səth
        // interface-in DEFOLT metodundan gəlir və o, fail-loud-dur.
        var uc = Devices(allow: true, store: new MinimalDeviceStore());

        await Assert.ThrowsAsync<NotSupportedException>(
            () => uc.ListAsync(TenantScope.ForTests(Tenant), Actor));
    }

    // ══════════════════ #29 — filial köçürməsi ══════════════════

    [Fact]
    public async Task Kocurme_tesdiqi_icazesiz_aktora_ACIQ_istisna_atir()
    {
        var repo = new TransferRepo(Pending());
        var uc = Transfers(repo, allow: false);

        // StoreScope BÜTÜN mağazaları əhatə edir — yəni yeganə qapı icazə flag-idir.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => uc.ApproveAsync(StoreScope.AllStores(TenantScope.ForTests(Tenant)),
                                  Tenant, Pending().Id, Actor));
    }

    [Fact]
    public async Task Kocurme_novbesi_icazesiz_aktora_ACIQ_istisna_atir()
    {
        var uc = Transfers(new TransferRepo(Pending()), allow: false);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => uc.PendingInboxAsync(StoreScope.AllStores(TenantScope.ForTests(Tenant)), Tenant, Actor));
    }

    [Fact]
    public async Task Icazeli_aktor_novbeni_oxuya_bilir()
    {
        var uc = Transfers(new TransferRepo(Pending()), allow: true);

        var rows = await uc.PendingInboxAsync(
            StoreScope.AllStores(TenantScope.ForTests(Tenant)), Tenant, Actor);

        Assert.Single(rows);
    }

    // ══════════════════ qoşqular ══════════════════

    private static DeviceRegistrationUseCase Devices(bool allow, IDeviceStore? store = null) =>
        new(store ?? new RecordingDeviceStore(), new StubRoot(), new NoopAudit(), new TogglePerms(allow));

    private static EmployeeTransferUseCase Transfers(TransferRepo repo, bool allow)
    {
        // İşçi anbarı SEED EDİLİR: təsdiq artıq `store_id`-ni həqiqətən yazır, boş anbarda
        // isə səlahiyyət qapısı yox, «işçi tapılmadı» nəticəsi ölçülərdi.
        var employees = new TransferStubEmployees();
        employees.Add(Tenant, Employee, FromStore);
        return new EmployeeTransferUseCase(
            repo, new TrustedClock(), new NoopDispatcher(), new NoopAudit(),
            new TogglePerms(allow), employees);
    }

    private static EmployeeTransferRequest Pending() =>
        new(Guid.Parse("77777777-7777-7777-7777-777777777777"), Tenant, Employee,
            FromStore, ToStore, "ailə vəziyyəti", Employee,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private sealed class TogglePerms : IPermissionService
    {
        private readonly bool _allow;
        public TogglePerms(bool allow) => _allow = allow;

        public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(_allow);
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.FromResult(_allow);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    /// <summary>Yeni səthi implementasiya EDƏN anbar — yazılanları yadda saxlayır.</summary>
    private sealed class RecordingDeviceStore : IDeviceStore
    {
        public Task<Guid?> FindIdByFingerprintAsync(string fp, CancellationToken ct = default) => Task.FromResult<Guid?>(null);

        public List<(string Reason, Guid Id)> Blocked { get; } = new();

        public Task<int> CountActiveAsync(CancellationToken ct = default) => Task.FromResult(0);
        public Task<Guid> CreatePendingAsync(string uuid, string name, CancellationToken ct = default)
            => Task.FromResult(Guid.NewGuid());
        public Task<bool> ApproveAsync(Guid deviceId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult(true);

        public Task<IReadOnlyList<DeviceListRow>> ListAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DeviceListRow>>(Array.Empty<DeviceListRow>());

        public Task<bool> BlockAsync(Guid deviceId, string reason, CancellationToken ct = default)
        {
            Blocked.Add((reason, deviceId));
            return Task.FromResult(true);
        }

        public Task<bool> ReactivateAsync(Guid deviceId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> AcceptFingerprintAsync(Guid deviceId, CancellationToken ct = default) => Task.FromResult(true);
    }

    /// <summary>Yalnız KÖHNƏ üç metodu bilən anbar — defolt fail-loud yolunu sübut edir.</summary>
    private sealed class MinimalDeviceStore : IDeviceStore
    {
        public Task<Guid?> FindIdByFingerprintAsync(string fp, CancellationToken ct = default) => Task.FromResult<Guid?>(null);

        public Task<int> CountActiveAsync(CancellationToken ct = default) => Task.FromResult(0);
        public Task<Guid> CreatePendingAsync(string uuid, string name, CancellationToken ct = default)
            => Task.FromResult(Guid.NewGuid());
        public Task<bool> ApproveAsync(Guid deviceId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class StubRoot : IRootControlService
    {
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult<string?>("100");
        public Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class TransferRepo : IEmployeeTransferRepository
    {
        private readonly EmployeeTransferRequest _one;
        public TransferRepo(EmployeeTransferRequest one) => _one = one;

        public Task<EmployeeTransferRequest?> GetByIdAsync(Guid tenantId, Guid requestId, CancellationToken ct = default)
            => Task.FromResult<EmployeeTransferRequest?>(_one);
        public Task<EmployeeTransferRequest?> FindOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<EmployeeTransferRequest?>(_one);
        public Task SaveAsync(EmployeeTransferRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<EmployeeTransferRequest>> ListPendingAsync(
            Guid tenantId, Guid? storeId = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EmployeeTransferRequest>>(new[] { _one });
    }

    private sealed class TrustedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((new DateTimeOffset(2026, 2, 1, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? actorId, CancellationToken ct = default) => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
