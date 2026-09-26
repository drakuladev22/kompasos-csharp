using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Pəncərə bağlananda açıq sessiya SERVERDƏ bitməlidir (sahibin tələbi, 2026-09-26).
///
/// <para>
/// Real hesabla sınaqda görüldü: bağlanmış proqramın sessiyası «Açıq sessiyalar»da
/// hərəkətsizlik müddəti (15 dəq) dolana qədər qalırdı. Bağlanma isə HEÇ VAXT ləğvi
/// gözləyib ilişməməlidir — şəbəkə yoxdursa proqram yenə bağlanır.
/// </para>
/// </summary>
public class SessionEndsWhenTheWindowClosesTests
{
    [Fact]
    public void Closing_revokes_the_open_session_as_app_closed()
    {
        var lifecycle = new FakeLifecycle();

        var ended = SessionOnExit.End(lifecycle, NullLogger.Instance);

        Assert.True(ended);
        Assert.Equal(SessionEndReason.AppClosed, lifecycle.EndedWith);
    }

    [Fact]
    public void Nothing_happens_without_a_session()
    {
        var lifecycle = new FakeLifecycle { Active = false };

        Assert.False(SessionOnExit.End(lifecycle, NullLogger.Instance));
        Assert.Null(lifecycle.EndedWith);
        Assert.False(SessionOnExit.End(null, NullLogger.Instance));
    }

    /// <summary>
    /// Şəbəkə ilişib, ləğv heç vaxt bitmir (token-ə də hörmət etmir) — bağlanma YENƏ
    /// sərhəddə davam edir.
    /// </summary>
    [Fact]
    public void A_hanging_revoke_does_not_hold_the_app_open()
    {
        var lifecycle = new FakeLifecycle { Hang = true };
        var sw = Stopwatch.StartNew();

        var ended = SessionOnExit.End(lifecycle, NullLogger.Instance, TimeSpan.FromMilliseconds(200));

        sw.Stop();
        Assert.False(ended);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Bağlanma {sw.Elapsed} gözlədi.");
    }

    [Fact]
    public void A_failing_revoke_does_not_escape()
    {
        var lifecycle = new FakeLifecycle { Throw = true };

        Assert.False(SessionOnExit.End(lifecycle, NullLogger.Instance));
    }

    private sealed class FakeLifecycle : ISessionLifecycle
    {
        public bool Active { get; init; } = true;
        public bool Hang { get; init; }
        public bool Throw { get; init; }
        public SessionEndReason? EndedWith { get; private set; }

        public bool HasActiveSession => Active;

        public async Task EndAsync(SessionEndReason reason, CancellationToken ct = default)
        {
            EndedWith = reason;
            if (Throw) throw new InvalidOperationException("şəbəkə yoxdur");
            // Token QƏSDƏN nəzərə alınmır — «token-ə hörmət etməyən» implementasiya.
            if (Hang) await Task.Delay(Timeout.InfiniteTimeSpan, CancellationToken.None);
        }

        public Task StartAsync(Guid tenantId, Guid employeeId, SessionProfile profile, CancellationToken ct = default)
            => Task.CompletedTask;
        public void NotifyActivity() { }
#pragma warning disable CS0067 // hadisə bu testdə atılmır
        public event EventHandler<SessionEndedEventArgs>? SessionEnded;
#pragma warning restore CS0067
    }
}
