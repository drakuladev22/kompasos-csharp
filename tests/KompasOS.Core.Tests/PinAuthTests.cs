using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC Faza 3 — PIN auth ssenariləri (Argon2/DB mock ilə deterministik).</summary>
public class PinAuthTests
{
    [Fact]
    public async Task Success_ResetsFailedAttempts()
    {
        var store = new InMemoryStore(new EmployeeCredentials(TestUser, "hash-1234", null, 2, null, false));
        var uc = MakeUseCase(store, verifyResult: true);
        var r = await uc.AuthenticateAsync(Scope, TestUser, "1234", null);
        Assert.Equal(AuthOutcome.Success, r.Outcome);
        Assert.Equal(0, store.LastFailed);
        Assert.Null(store.LastLocked);
    }

    [Fact]
    public async Task Wrong_IncrementsFailedAttempts()
    {
        var store = new InMemoryStore(new EmployeeCredentials(TestUser, "hash-x", null, 1, null, false));
        var uc = MakeUseCase(store, verifyResult: false);
        var r = await uc.AuthenticateAsync(Scope, TestUser, "0000", null);
        Assert.Equal(AuthOutcome.InvalidCredentials, r.Outcome);
        Assert.Equal(2, store.LastFailed);
        Assert.Null(store.LastLocked);
    }

    [Fact]
    public async Task ReachingThreshold_TriggersLockout()
    {
        // Defolt policy 5 uğursuz cəhd
        var store = new InMemoryStore(new EmployeeCredentials(TestUser, "hash-x", null, 4, null, false));
        var uc = MakeUseCase(store, verifyResult: false);
        var r = await uc.AuthenticateAsync(Scope, TestUser, "0000", null);
        Assert.Equal(AuthOutcome.InvalidCredentials, r.Outcome);
        Assert.Equal(5, store.LastFailed);
        Assert.NotNull(store.LastLocked);
    }

    [Fact]
    public async Task WhileLocked_ReturnsLockedOut()
    {
        var locked = DateTimeOffset.UtcNow.AddMinutes(10);
        var store = new InMemoryStore(new EmployeeCredentials(TestUser, "hash-1234", null, 5, locked, false));
        var uc = MakeUseCase(store, verifyResult: true);
        var r = await uc.AuthenticateAsync(Scope, TestUser, "1234", null);
        Assert.Equal(AuthOutcome.LockedOut, r.Outcome);
        Assert.NotNull(r.LockoutRemaining);
    }

    [Fact]
    public async Task Deactivated_Rejected()
    {
        var store = new InMemoryStore(new EmployeeCredentials(TestUser, "hash-1234", null, 0, null, IsDeactivated: true));
        var uc = MakeUseCase(store, verifyResult: true);
        var r = await uc.AuthenticateAsync(Scope, TestUser, "1234", null);
        Assert.Equal(AuthOutcome.Deactivated, r.Outcome);
    }

    [Fact]
    public async Task TotpRequired_WhenSecretPresentAndCodeMissing()
    {
        var store = new InMemoryStore(new EmployeeCredentials(TestUser, "hash-1234", "SECRET", 0, null, false));
        var uc = MakeUseCase(store, verifyResult: true, totpAccept: true);
        var r = await uc.AuthenticateAsync(Scope, TestUser, "1234", null);
        Assert.Equal(AuthOutcome.TotpRequired, r.Outcome);
    }

    [Fact]
    public async Task TotpInvalid_Rejected()
    {
        var store = new InMemoryStore(new EmployeeCredentials(TestUser, "hash-1234", "SECRET", 0, null, false));
        var uc = MakeUseCase(store, verifyResult: true, totpAccept: false);
        var r = await uc.AuthenticateAsync(Scope, TestUser, "1234", "000000");
        Assert.Equal(AuthOutcome.TotpInvalid, r.Outcome);
    }

    [Fact]
    public async Task TotpValid_Success()
    {
        var store = new InMemoryStore(new EmployeeCredentials(TestUser, "hash-1234", "SECRET", 0, null, false));
        var uc = MakeUseCase(store, verifyResult: true, totpAccept: true);
        var r = await uc.AuthenticateAsync(Scope, TestUser, "1234", "654321");
        Assert.Equal(AuthOutcome.Success, r.Outcome);
    }

    private static readonly Guid TestUser = new("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    // Y-04: PIN axını artıq tenant scope-u AÇIQ tələb edir (əvvəl sabit `TenantScope.Root` idi).
#pragma warning disable CS0618 // ForTests — bu, real login deyil, deterministik test scope-u
    private static readonly TenantScope Scope = TenantScope.ForTests(
        new Guid("dddddddd-dddd-dddd-dddd-dddddddddddd"));
#pragma warning restore CS0618

    private static PinAuthUseCase MakeUseCase(InMemoryStore store, bool verifyResult, bool totpAccept = false)
    {
        return new PinAuthUseCase(store, new FakeHasher(verifyResult), new FakeTotp(totpAccept), new NoopAudit(), new FakeClock(), PinPolicy.Default);
    }

    private sealed class InMemoryStore : IEmployeeCredentialsStore
    {
        private readonly EmployeeCredentials _c;
        public int LastFailed;
        public DateTimeOffset? LastLocked;
        public InMemoryStore(EmployeeCredentials c) { _c = c; LastFailed = c.FailedAttempts; LastLocked = c.LockedUntilUtc; }
        public Task<EmployeeCredentials?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult<EmployeeCredentials?>(_c);
        public Task UpdateAttemptsAsync(Guid id, int failed, DateTimeOffset? locked, CancellationToken ct = default)
        {
            LastFailed = failed; LastLocked = locked; return Task.CompletedTask;
        }
    }

    private sealed class FakeHasher : IPinHasher
    {
        private readonly bool _r;
        public FakeHasher(bool r) => _r = r;
        public string Hash(string pin) => "hash-" + pin;
        public bool Verify(string pin, string hash) => _r;
        public bool IsUsingCurrentPepper(string hash) => true;
    }

    private sealed class FakeTotp : ITotpVerifier
    {
        private readonly bool _r;
        public FakeTotp(bool r) => _r = r;
        public bool Verify(string s, string c) => _r;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken cancellationToken = default)
            => Task.FromResult((DateTimeOffset.UtcNow, TimeTrustLevel.ServerVerified));
    }
}
