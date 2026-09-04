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

/// <summary>
/// AUTH bug fix regresiya sipəri (2026-08-31 senior review).
/// Hər test bir təsdiqlənmiş tapıntıya uyğundur — fix geri qaytarılsa test qırılır.
///
/// #2 — user enumeration: hesab yoxdursa Verify ümumiyyətlə çağırılmırdı (~1ms vs ~150ms).
/// #3 — lockout off-by-one: kilid bitəndə FailedAttempts sıfırlanmırdı (5 əvəzinə 1 cəhd).
/// #7 — TOTP replay: use case employeeId ötürməli ki, verifier replay-i tuta bilsin.
/// </summary>
public sealed class AuthTimingLockoutRegressionTests
{
    private static readonly Guid Emp = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset Now = new(2026, 8, 31, 10, 0, 0, TimeSpan.Zero);

    // Y-04: PIN axını artıq tenant scope-u AÇIQ tələb edir (əvvəl sabit `TenantScope.Root` idi).
#pragma warning disable CS0618 // ForTests — bu, real login deyil, deterministik test scope-u
    private static readonly TenantScope Scope = TenantScope.ForTests(
        new Guid("cccccccc-cccc-cccc-cccc-cccccccccccc"));
#pragma warning restore CS0618

    // ── #2: user enumeration ─────────────────────────────────────────────────

    [Fact]
    public async Task NoAccount_StillBurnsArgon2_ViaVerifyDummy()
    {
        var store = new RecordingStore(null);
        var hasher = new RecordingHasher(verifyResult: false);
        var uc = Make(store, hasher, new RecordingTotp(true));

        var r = await uc.AuthenticateAsync(Scope, Emp, "1234", null);

        Assert.Equal(AuthOutcome.Deactivated, r.Outcome);
        // Fix olmasa 0 olardı — yəni cavab Argon2-siz, ~1ms-də qayıdardı.
        Assert.Equal(1, hasher.DummyCalls);
    }

    [Fact]
    public async Task DeactivatedAccount_StillBurnsArgon2_ViaVerifyDummy()
    {
        var store = new RecordingStore(new EmployeeCredentials(Emp, "hash", null, 0, null, IsDeactivated: true));
        var hasher = new RecordingHasher(verifyResult: false);
        var uc = Make(store, hasher, new RecordingTotp(true));

        var r = await uc.AuthenticateAsync(Scope, Emp, "1234", null);

        Assert.Equal(AuthOutcome.Deactivated, r.Outcome);
        Assert.Equal(1, hasher.DummyCalls);
    }

    [Fact]
    public async Task AccountWithoutPinHash_StillBurnsArgon2_ViaVerifyDummy()
    {
        var store = new RecordingStore(new EmployeeCredentials(Emp, null, null, 0, null, false));
        var hasher = new RecordingHasher(verifyResult: false);
        var uc = Make(store, hasher, new RecordingTotp(true));

        var r = await uc.AuthenticateAsync(Scope, Emp, "1234", null);

        Assert.Equal(AuthOutcome.InvalidCredentials, r.Outcome);
        Assert.Equal(1, hasher.DummyCalls);
        Assert.Equal(0, hasher.RealCalls); // real hash yoxdur — yalnız dummy
    }

    [Fact]
    public async Task ExistingAccount_UsesRealVerify_NotDummy()
    {
        var store = new RecordingStore(new EmployeeCredentials(Emp, "hash", null, 0, null, false));
        var hasher = new RecordingHasher(verifyResult: true);
        var uc = Make(store, hasher, new RecordingTotp(true));

        var r = await uc.AuthenticateAsync(Scope, Emp, "1234", null);

        Assert.Equal(AuthOutcome.Success, r.Outcome);
        Assert.Equal(1, hasher.RealCalls);
        Assert.Equal(0, hasher.DummyCalls);
    }

    // ── #3: lockout off-by-one ───────────────────────────────────────────────

    [Fact]
    public async Task ExpiredLockout_ResetsCounter_SoOneFailDoesNotRelock()
    {
        // Kilid 15 dəqiqə əvvəl bitib, sayğac hələ 5-də qalıb (bug-ın vəziyyəti).
        var store = new RecordingStore(new EmployeeCredentials(
            Emp, "hash", null, FailedAttempts: 5, LockedUntilUtc: Now.AddMinutes(-1), IsDeactivated: false));
        var uc = Make(store, new RecordingHasher(verifyResult: false), new RecordingTotp(true));

        var r = await uc.AuthenticateAsync(Scope, Emp, "0000", null);

        Assert.Equal(AuthOutcome.InvalidCredentials, r.Outcome);
        // Fix-dən əvvəl: 6 → dərhal yeni 15 dəqiqəlik kilid.
        Assert.Equal(1, store.LastFailed);
        Assert.Null(store.LastLocked);
    }

    [Fact]
    public async Task ExpiredLockout_StillLocksAgain_AtFullThreshold()
    {
        // Kilid bitib, sayğac sıfırlanır — amma siyasət yenə 5 cəhdə kilidləməlidir.
        var store = new RecordingStore(new EmployeeCredentials(
            Emp, "hash", null, FailedAttempts: 5, LockedUntilUtc: Now.AddMinutes(-1), IsDeactivated: false));
        var uc = Make(store, new RecordingHasher(verifyResult: false), new RecordingTotp(true));

        for (var i = 1; i <= PinPolicy.Default.MaxFailedAttempts; i++)
        {
            store.Current = store.Current! with { FailedAttempts = store.LastFailed, LockedUntilUtc = store.LastLocked };
            var r = await uc.AuthenticateAsync(Scope, Emp, "0000", null);
            Assert.Equal(AuthOutcome.InvalidCredentials, r.Outcome);
            Assert.Equal(i, store.LastFailed);
        }
        Assert.NotNull(store.LastLocked);
    }

    [Fact]
    public async Task ActiveLockout_StillReturnsLockedOut()
    {
        // Köhnə (düzgün) davranış toxunulmamalıdır.
        var store = new RecordingStore(new EmployeeCredentials(
            Emp, "hash", null, 5, Now.AddMinutes(10), false));
        var uc = Make(store, new RecordingHasher(verifyResult: true), new RecordingTotp(true));

        var r = await uc.AuthenticateAsync(Scope, Emp, "1234", null);

        Assert.Equal(AuthOutcome.LockedOut, r.Outcome);
        Assert.NotNull(r.LockoutRemaining);
    }

    [Fact]
    public async Task ExpiredLockout_TotpFailure_AlsoStartsFromZero()
    {
        var store = new RecordingStore(new EmployeeCredentials(
            Emp, "hash", "SECRET", FailedAttempts: 5, LockedUntilUtc: Now.AddMinutes(-1), IsDeactivated: false));
        var uc = Make(store, new RecordingHasher(verifyResult: true), new RecordingTotp(accept: false));

        var r = await uc.AuthenticateAsync(Scope, Emp, "1234", "000000");

        Assert.Equal(AuthOutcome.TotpInvalid, r.Outcome);
        Assert.Equal(1, store.LastFailed);
        Assert.Null(store.LastLocked);
    }

    // ── #7: TOTP replay — employeeId ötürülür ────────────────────────────────

    [Fact]
    public async Task TotpVerify_ReceivesEmployeeId_ForReplayTracking()
    {
        var store = new RecordingStore(new EmployeeCredentials(Emp, "hash", "SECRET", 0, null, false));
        var totp = new RecordingTotp(accept: true);
        var uc = Make(store, new RecordingHasher(verifyResult: true), totp);

        var r = await uc.AuthenticateAsync(Scope, Emp, "1234", "654321");

        Assert.Equal(AuthOutcome.Success, r.Outcome);
        // Fix olmasa employeeId-siz overload çağırılardı → verifier replay-i izləyə bilməzdi.
        Assert.Equal(new[] { Emp }, totp.SeenEmployeeIds);
        Assert.Equal(0, totp.LegacyCalls);
    }

    // ── test dublyorları ─────────────────────────────────────────────────────

    private static PinAuthUseCase Make(RecordingStore store, RecordingHasher hasher, RecordingTotp totp)
        => new(store, hasher, totp, new NoopAudit(), new FixedClock(Now), PinPolicy.Default);

    private sealed class RecordingStore : IEmployeeCredentialsStore
    {
        public EmployeeCredentials? Current;
        public int LastFailed;
        public DateTimeOffset? LastLocked;

        public RecordingStore(EmployeeCredentials? c)
        {
            Current = c;
            LastFailed = c?.FailedAttempts ?? 0;
            LastLocked = c?.LockedUntilUtc;
        }

        public Task<EmployeeCredentials?> GetAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Current);

        public Task UpdateAttemptsAsync(Guid id, int failed, DateTimeOffset? locked, CancellationToken ct = default)
        {
            LastFailed = failed;
            LastLocked = locked;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingHasher : IPinHasher
    {
        private readonly bool _r;
        public int RealCalls;
        public int DummyCalls;
        public RecordingHasher(bool verifyResult) => _r = verifyResult;
        public string Hash(string pin) => "hash-" + pin;
        public bool Verify(string pin, string hash) { RealCalls++; return _r; }
        public bool IsUsingCurrentPepper(string hash) => true;
        public void VerifyDummy(string pin) => DummyCalls++;
    }

    private sealed class RecordingTotp : ITotpVerifier
    {
        private readonly bool _accept;
        public readonly List<Guid> SeenEmployeeIds = new();
        public int LegacyCalls;
        public RecordingTotp(bool accept) => _accept = accept;
        public bool Verify(string secret, string code) { LegacyCalls++; return _accept; }
        public bool Verify(Guid employeeId, string secret, string code)
        {
            SeenEmployeeIds.Add(employeeId);
            return _accept;
        }
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        public FixedClock(DateTimeOffset now) => _now = now;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken cancellationToken = default)
            => Task.FromResult((_now, TimeTrustLevel.ServerVerified));
    }
}
