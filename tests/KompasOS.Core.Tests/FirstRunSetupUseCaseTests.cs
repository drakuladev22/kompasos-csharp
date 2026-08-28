using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Onboarding;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Onboarding;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// SPEC bölmə 7 — <see cref="FirstRunSetupUseCase"/> invariantları:
/// bir dəfəlik zəmanət (admin>0 → AlreadyCompleted); CEO yaradılır (Root deyil);
/// ən azı bir mağaza; single-admin xəbərdarlıq bloklamır.
/// </summary>
public class FirstRunSetupUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid CeoPositionId = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static readonly ExecutiveAccountDraft Ceo = new("Ali", "Vəli", "aliv", "Passw0rd!!123", "ali@example.com");
    private static readonly StoreDraft Store = new("MAIN", "Baş Mağaza", "MyBrand", "Bakı");

    [Fact]
    public async Task IsRequired_True_When_No_Admins()
    {
        var writer = new EmployeeWriter { AdminCount = 0 };
        var uc = MakeUc(writer);
        Assert.True(await uc.IsRequiredAsync(Tenant));
    }

    [Fact]
    public async Task Complete_Blocked_When_Admin_Already_Exists()
    {
        var writer = new EmployeeWriter { AdminCount = 1 };
        var uc = MakeUc(writer);
        var r = await uc.CompleteAsync(Tenant, Ceo, new[] { Store });
        Assert.Equal(SetupOutcome.AlreadyCompleted, r.Outcome);
    }

    [Fact]
    public async Task Complete_Rejects_When_No_Stores()
    {
        var uc = MakeUc(new EmployeeWriter());
        var r = await uc.CompleteAsync(Tenant, Ceo, Array.Empty<StoreDraft>());
        Assert.Equal(SetupOutcome.NoStores, r.Outcome);
    }

    [Fact]
    public async Task Complete_Missing_Position_Seed_Returns_Error()
    {
        var uc = MakeUc(new EmployeeWriter(), positionExists: false);
        var r = await uc.CompleteAsync(Tenant, Ceo, new[] { Store });
        Assert.Equal(SetupOutcome.PositionSeedMissing, r.Outcome);
    }

    [Fact]
    public async Task Complete_Success_Creates_Ceo_And_Store_And_Emits_Warning()
    {
        // Tək CEO → xəbərdarlıq (bloklamır).
        var writer = new EmployeeWriter { AdminCount = 0 };
        var stores = new StoreWriter();
        var uc = MakeUc(writer, stores);
        var r = await uc.CompleteAsync(Tenant, Ceo, new[] { Store }, recommendedAdminCount: 2);
        Assert.Equal(SetupOutcome.Ok, r.Outcome);
        Assert.NotNull(r.Checklist!.SingleAdminWarning);
        Assert.Single(writer.Created);
        Assert.Single(stores.Created);
        // Sihirbaz `CEO` positionId ilə çağırdı — Root deyil.
        Assert.Equal(CeoPositionId, writer.Created[0].PositionId);
        Assert.False(writer.Created[0].MustChangePassword);   // İlk hesab özü şifrəni təyin edir.
    }

    [Fact]
    public async Task Complete_With_Enough_Admins_No_Warning()
    {
        var uc = MakeUc(new EmployeeWriter { AdminCount = 0 }, new StoreWriter());
        var r = await uc.CompleteAsync(Tenant, Ceo, new[] { Store }, recommendedAdminCount: 1);
        Assert.Equal(SetupOutcome.Ok, r.Outcome);
        Assert.Null(r.Checklist!.SingleAdminWarning);
    }

    [Fact]
    public async Task Complete_With_Invite_Marks_Must_Change_Password()
    {
        var writer = new EmployeeWriter { AdminCount = 0 };
        var uc = MakeUc(writer, new StoreWriter());
        var invite = new InviteDraft("Nərmin", "Xanım", "hrone", "HR_ADMIN", "Temp!ini123");
        var r = await uc.CompleteAsync(Tenant, Ceo, new[] { Store }, new[] { invite });
        Assert.Equal(SetupOutcome.Ok, r.Outcome);
        Assert.Equal(2, writer.Created.Count);
        Assert.True(writer.Created[1].MustChangePassword);   // Dəvət olunan MƏCBURİ dəyişdirir.
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static FirstRunSetupUseCase MakeUc(
        EmployeeWriter writer, StoreWriter? stores = null, bool positionExists = true)
        => new(writer, stores ?? new StoreWriter(),
               new PositionLookup(positionExists),
               new StaticClock(T0, TimeTrustLevel.ServerVerified),
               new NoopDispatcher(), new NoopAudit());

    private sealed class EmployeeWriter : IFirstRunEmployeeWriter
    {
        public int AdminCount { get; set; }
        public List<CreatedEmployee> Created { get; } = new();
        public Task CreateAsync(Guid id, Guid t, Guid pos, string f, string l, Guid? s, string u, string? e, string p, bool m, CancellationToken ct = default)
        { Created.Add(new CreatedEmployee(id, pos, m)); return Task.CompletedTask; }
        public Task<int> CountActiveExecutivesAsync(Guid t, CancellationToken ct = default) => Task.FromResult(AdminCount);
    }

    private sealed record CreatedEmployee(Guid Id, Guid PositionId, bool MustChangePassword);

    private sealed class StoreWriter : IFirstRunStoreWriter
    {
        public List<Guid> Created { get; } = new();
        public Task CreateAsync(Guid id, Guid t, string c, string n, string b, string a, CancellationToken ct = default)
        { Created.Add(id); return Task.CompletedTask; }
        public Task<Guid?> GetIdByCodeAsync(Guid t, string c, CancellationToken ct = default) => Task.FromResult<Guid?>(null);
    }

    private sealed class PositionLookup : IFirstRunPositionLookup
    {
        private readonly bool _exists;
        public PositionLookup(bool exists) => _exists = exists;
        public Task<Guid?> GetPositionIdByRoleCodeAsync(Guid t, string code, CancellationToken ct = default)
            => Task.FromResult<Guid?>(_exists ? (code == "CEO" ? CeoPositionId : Guid.NewGuid()) : null);
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t; private readonly TimeTrustLevel _tr;
        public StaticClock(DateTimeOffset t, TimeTrustLevel tr) { _t = t; _tr = tr; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) => Task.FromResult((_t, _tr));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    { public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> e, CancellationToken ct = default) => Task.CompletedTask; }
    private sealed class NoopAudit : IAuditLog
    { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
