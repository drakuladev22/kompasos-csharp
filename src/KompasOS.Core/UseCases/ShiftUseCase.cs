using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — Şift başlat/sonlandır. Server vaxtı ilə. Overlap müddəti və "Unudulmuş şift"
/// avtomatik-bağlanma ROOT parametrindən gəlir.
/// </summary>
public sealed class ShiftUseCase
{
    private readonly IServerClock _clock;
    private readonly IShiftStore _shifts;
    private readonly IAuditLog _audit;

    public ShiftUseCase(IServerClock clock, IShiftStore shifts, IAuditLog audit)
    {
        _clock = clock;
        _shifts = shifts;
        _audit = audit;
    }

    public async Task<Guid> StartAsync(Guid employeeId, Guid storeId, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var id = await _shifts.StartAsync(employeeId, storeId, now, ct).ConfigureAwait(false);
        await _audit.WriteAsync("shift.started", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return id;
    }

    public async Task<bool> EndAsync(Guid shiftId, Guid employeeId, string? handoffNote, CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var ok = await _shifts.EndAsync(shiftId, now, handoffNote, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "shift.ended" : "shift.end_failed", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }
}

public interface IShiftStore
{
    Task<Guid> StartAsync(Guid employeeId, Guid storeId, DateTimeOffset serverTime, CancellationToken cancellationToken = default);
    Task<bool> EndAsync(Guid shiftId, DateTimeOffset serverTime, string? handoffNote, CancellationToken cancellationToken = default);
}
