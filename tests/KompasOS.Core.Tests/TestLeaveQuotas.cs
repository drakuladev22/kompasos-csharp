using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.Tests;

/// <summary>
/// FAZA 6 / Y-24 + Y-25 — <see cref="ILeaveQuotaReader"/> üçün paylaşılan test qoşqusu.
///
/// <para>
/// <b>Niyə ayrıca sinif:</b> kvota qapısı <c>LeaveVerificationUseCase</c>-ə MƏCBURİ
/// asılılıq əlavə etdi. Mövcud testlərin böyük əksəriyyəti kvotanı YOX, cərimə/vaxt/
/// icazə məntiqini yoxlayır — onlar üçün kvota «heç bir hədd yoxdur» olmalıdır.
/// Kvotanın ÖZÜ ayrıca <c>LeaveQuotaGateTests</c>-də sınanır.
/// </para>
///
/// <para>
/// <b>Defolt qəsdən «limitsiz»dir</b> (sayğac 0, aylıq istifadə 0, növ <see cref="BreakKind.None"/>):
/// hədd təyin edilməmiş tenant real dünyada da belədir və bu qoşqu mövcud testlərin
/// davranışını DƏYİŞMİR.
/// </para>
/// </summary>
internal sealed class TestLeaveQuotas : ILeaveQuotaReader
{
    /// <summary>Heç bir hədd tətbiq olunmayan paylaşılan nümunə.</summary>
    public static TestLeaveQuotas Unlimited => new();

    public BreakKind Kind { get; set; } = BreakKind.None;
    public int BreaksStarted { get; set; }
    public int MonthlyUsedMinutes { get; set; }
    public string? StoreTimeZone { get; set; } = "Asia/Baku";

    /// <summary>Qeydə alınmış sayğac artımları — «sayğac artırıldımı?» sualı üçün.</summary>
    public List<(Guid EmployeeId, DateOnly Date, BreakKind Kind)> Recorded { get; } = new();

    public Task<BreakKind> GetBreakKindAsync(TenantScope scope, Guid leaveTypeId, CancellationToken ct = default)
        => Task.FromResult(Kind);

    public Task<int> GetBreaksStartedAsync(
        TenantScope scope, Guid employeeId, DateOnly usageDate, BreakKind kind, CancellationToken ct = default)
        => Task.FromResult(BreaksStarted);

    public Task RecordBreakStartedAsync(
        TenantScope scope, Guid employeeId, DateOnly usageDate, BreakKind kind,
        DateTimeOffset startedAt, CancellationToken ct = default)
    {
        Recorded.Add((employeeId, usageDate, kind));
        return Task.CompletedTask;
    }

    /// <summary>Sorğulanan aralıq — testlər qurşaq hesabını buradan yoxlayır.</summary>
    public (DateTimeOffset Start, DateTimeOffset End)? LastMonthWindow { get; private set; }

    public Task<int> GetMonthlyUsedMinutesAsync(
        TenantScope scope, Guid employeeId,
        DateTimeOffset monthStartUtc, DateTimeOffset monthEndUtc, CancellationToken ct = default)
    {
        LastMonthWindow = (monthStartUtc, monthEndUtc);
        return Task.FromResult(MonthlyUsedMinutes);
    }

    /// <summary>
    /// Sonuncu qayıdış anları — soyuma qapısı üçün. Defolt hamısı <c>null</c> = işçinin
    /// bağlanmış icazəsi yoxdur, yəni soyuma HEÇ VAXT tətbiq olunmur; mövcud testlərin
    /// davranışı dəyişmir.
    /// </summary>
    public BreakCooldownWindows LastLeaveEnds { get; set; }

    /// <summary>Qısayol: hər üç pəncərəni eyni ana qoyur (ümumi + nahar + çay).</summary>
    public DateTimeOffset? LastLeaveEnd
    {
        get => LastLeaveEnds.AnyLeaveEnd;
        set => LastLeaveEnds = new BreakCooldownWindows(value, value, value);
    }

    /// <summary>Portun neçə dəfə oxunduğu — «söndürülü hədd sorğu ATMIR» yoxlaması üçün.</summary>
    public int LastLeaveEndsReads { get; private set; }

    public Task<BreakCooldownWindows> GetLastLeaveEndsAsync(
        TenantScope scope, Guid employeeId, CancellationToken ct = default)
    {
        LastLeaveEndsReads++;
        return Task.FromResult(LastLeaveEnds);
    }

    public Task<string?> GetStoreTimeZoneAsync(TenantScope scope, Guid storeId, CancellationToken ct = default)
        => Task.FromResult(StoreTimeZone);
}
