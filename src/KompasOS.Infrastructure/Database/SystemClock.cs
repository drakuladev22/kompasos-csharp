using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.UseCases;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 3/12 — server vaxtı mənbəyi.
/// Bu baseline impl DateTime.UtcNow qaytarır və <see cref="TimeTrustLevel.ServerVerified"/> deyir.
/// Real NTP+monotonic keyfiyyət yoxlaması CSHARP-4 sonrakı iterasiyasında və ya
/// CSHARP-8 QA-da əlavə olunur.
/// </summary>
public sealed class SystemClock : IServerClock
{
    public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken cancellationToken = default)
        => Task.FromResult((DateTimeOffset.UtcNow, TimeTrustLevel.ServerVerified));
}
