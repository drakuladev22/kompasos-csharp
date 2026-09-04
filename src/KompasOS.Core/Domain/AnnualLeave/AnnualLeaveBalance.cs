using System;

namespace KompasOS.Core.Domain.AnnualLeave;

/// <summary>
/// <c>kompasos.annual_leave_balances</c> sətrinin OXU modeli — aqreqat DEYİL.
/// <para>
/// <b>Niyə aqreqat deyil:</b> balansın YAZI yolu qəsdən repository-dədir
/// (<see cref="KompasOS.Core.Interfaces.IAnnualLeaveRepository.ConsumeBalanceAsync"/> —
/// şərti UPDATE + rowcount ilə yarış həll olunur). Balansı domendə mutable aqreqat kimi
/// modelləşdirsəydik «oxu → yoxla → yaz» forması qayıdardı və məhz o yarış yenidən açılardı.
/// Bu tip yalnız GÖSTƏRMƏ üçündür (kiosk «İllik məzuniyyət» kartı, HR ekranları).
/// </para>
/// <para>
/// <b><see cref="RemainingDays"/> saxlanılan sütun deyil</b> — SQL-dəki
/// <c>entitled_days + carried_over_days - used_days</c> ifadəsinin eynisi. İkinci mənbə
/// yaratmamaq üçün burada da hesablanır, sahə kimi saxlanılmır.
/// </para>
/// </summary>
public sealed record AnnualLeaveBalance(
    Guid TenantId,
    Guid EmployeeId,
    int Year,
    decimal EntitledDays,
    decimal CarriedOverDays,
    decimal UsedDays)
{
    /// <summary>Ümumi hüquq — verilmiş + keçirilmiş günlər.</summary>
    public decimal TotalDays => EntitledDays + CarriedOverDays;

    /// <summary>Qalan gün. Mənfi olmur: <c>used_days</c> ümumidən çox olsa 0 göstərilir —
    /// mənfi balans işçiyə «-3 gün» kimi görünərdi, bu isə heç bir mənası olmayan rəqəmdir.</summary>
    public decimal RemainingDays => Math.Max(0m, TotalDays - UsedDays);
}
