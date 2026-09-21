using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// CİHAZ QEYDİYYATI — «Cihaz İdarəetməsi HƏMİŞƏ BOŞ İDİ».
///
/// <para>
/// <b>Nə sınmışdı:</b> ekran «Qeydiyyatdan keçmiş cihaz yoxdur» yazırdı. Yükləmə uğurlu,
/// icazə var idi — cədvəl HƏQİQƏTƏN boş idi. Səbəb:
/// <see cref="DeviceRegistrationUseCase.RegisterAsync"/>-in bütün <c>src/</c> ağacında
/// SIFIR çağırışı vardı. Bütün zəncir (Postgres anbarı, təsdiq/blok/bərpa, ekran, icazə
/// flag-i) hazır idi, sadəcə heç nə qeydiyyat AÇMIRDI.
/// </para>
///
/// <para>
/// İndi <c>DeviceSelfRegistrationWorker</c> açılışda çağırır. Bu, yeni tələb yaradır:
/// <b>qeydiyyat idempotent olmalıdır</b> — əks halda hər başlatma reyestrə eyni maşının
/// bir nüsxəsini əlavə edərdi və siyahı bir gündə onlarla sətirlə dolardı.
/// </para>
/// </summary>
public class DeviceSelfRegistrationTests
{
    /// <summary>İlk qeydiyyat: cihaz <c>PENDING_APPROVAL</c> ilə yazılır.</summary>
    [Fact]
    public async Task A_new_machine_is_registered_as_pending()
    {
        var store = new FakeDeviceStore();
        var uc = Make(store);

        var result = await uc.RegisterAsync("fp-aaa", "KASSA-01");

        Assert.Equal(DeviceRegistrationOutcome.PendingApproval, result.Outcome);
        Assert.Single(store.Created);
        Assert.Equal("fp-aaa", store.Created[0].Fingerprint);
    }

    /// <summary>
    /// <b>ƏSAS QAPI:</b> eyni aparat izi ilə təkrar çağırış YENİ sətir yaratmır.
    /// Bu olmasa proqramın hər açılışı reyestrə bir «gözləyən» cihaz əlavə edərdi.
    /// </summary>
    [Fact]
    public async Task Registering_the_same_machine_twice_does_not_create_a_second_row()
    {
        var store = new FakeDeviceStore();
        var uc = Make(store);

        await uc.RegisterAsync("fp-aaa", "KASSA-01");
        var second = await uc.RegisterAsync("fp-aaa", "KASSA-01");

        Assert.Equal(DeviceRegistrationOutcome.AlreadyRegistered, second.Outcome);
        Assert.Single(store.Created);
    }

    /// <summary>Fərqli maşın ayrıca sətir alır — idempotentlik izə görədir, qlobal deyil.</summary>
    [Fact]
    public async Task A_different_machine_still_gets_its_own_row()
    {
        var store = new FakeDeviceStore();
        var uc = Make(store);

        await uc.RegisterAsync("fp-aaa", "KASSA-01");
        var other = await uc.RegisterAsync("fp-bbb", "KASSA-02");

        Assert.Equal(DeviceRegistrationOutcome.PendingApproval, other.Outcome);
        Assert.Equal(2, store.Created.Count);
    }

    /// <summary>
    /// Artıq qeydiyyatlı maşın lisenziya həddi dolu olsa BELƏ «hədd doldu» almır — o, yeni
    /// cihaz deyil. Yoxlama sırası buna görə həddən ƏVVƏLdir.
    /// </summary>
    [Fact]
    public async Task A_known_machine_is_not_refused_when_the_licence_cap_is_full()
    {
        var store = new FakeDeviceStore { ActiveCount = 999 };
        var uc = Make(store);
        store.Existing["fp-aaa"] = Guid.NewGuid();

        var result = await uc.RegisterAsync("fp-aaa", "KASSA-01");

        Assert.Equal(DeviceRegistrationOutcome.AlreadyRegistered, result.Outcome);
        Assert.Empty(store.Created);
    }

    /// <summary>Yeni maşın həddi aşırsa rədd edilir — cihaz nəzarəti məhz bunun üçündür.</summary>
    [Fact]
    public async Task A_new_machine_beyond_the_licence_cap_is_refused()
    {
        var store = new FakeDeviceStore { ActiveCount = 10 };
        var uc = Make(store);

        var result = await uc.RegisterAsync("fp-new", "KASSA-99");

        Assert.Equal(DeviceRegistrationOutcome.LicenseCapExceeded, result.Outcome);
        Assert.Empty(store.Created);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static DeviceRegistrationUseCase Make(FakeDeviceStore store)
        => new(store, new FixedRootControl(), new NoopAudit(), TestPermissions.AllowAll());

    private sealed class FakeDeviceStore : IDeviceStore
    {
        public Dictionary<string, Guid> Existing { get; } = new(StringComparer.Ordinal);
        public List<(string Fingerprint, string Name)> Created { get; } = new();
        public int ActiveCount { get; set; }

        public Task<int> CountActiveAsync(CancellationToken ct = default)
            => Task.FromResult(ActiveCount);

        public Task<Guid?> FindIdByFingerprintAsync(string fingerprint, CancellationToken ct = default)
            => Task.FromResult(Existing.TryGetValue(fingerprint, out var id) ? id : (Guid?)null);

        public Task<Guid> CreatePendingAsync(string deviceUuid, string deviceName, CancellationToken ct = default)
        {
            var id = Guid.NewGuid();
            Created.Add((deviceUuid, deviceName));
            Existing[deviceUuid] = id;
            return Task.FromResult(id);
        }

        public Task<bool> ApproveAsync(Guid deviceId, Guid storeId, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    /// <summary>`max_devices_per_tenant` = 10 (DefaultLimits ilə eyni).</summary>
    private sealed class FixedRootControl : IRootControlService
    {
        public Task<string?> GetAsync(string key, CancellationToken ct = default)
            => Task.FromResult<string?>("10");

        public Task<bool> SetAsync(
            string key, string rawValue, Guid actorId, SystemRole actorRole, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
