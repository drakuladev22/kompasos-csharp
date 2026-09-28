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

    // ─── EKRANDA göstərilən TAM günlər (sahibin tələbi, 2026-09-28: «5.83 kimi şeylər yox») ───
    //
    // Hüquq ay-ay hesablanır (21 gün / 12 ay), ona görə balans kəsrli olur (5.58). Göstərişdə
    // AŞAĞI yuvarlaqlaşdırılır, yuxarı YOX: işçi kartı əvvəl Math.Round edirdi — 2.58 «3 gün»
    // görünürdü, işçi 3 gün istəyirdi, təsdiq isə şərti UPDATE-də (qalıq ≥ gün) «balans çatmır»
    // ilə düşürdü. Göstərilən rəqəm həqiqətən götürülə bilən gün olmalıdır. «İstifadə» isə
    // fərqdən çıxarılır ki, ekrandakı üç rəqəm həmişə toplansın (ümumi = istifadə + qalan).
    // Qərarlar və balans yazısı kəsrli dəyərlərlə işləyir — bu, yalnız GÖSTƏRİŞDİR.

    /// <summary>Götürülə bilən tam gün (qalığın tam hissəsi).</summary>
    public int AvailableWholeDays => (int)Math.Floor(RemainingDays);

    /// <summary>İndiyə qədər qazanılmış tam gün.</summary>
    public int TotalWholeDays => (int)Math.Floor(TotalDays);

    /// <summary>Göstərişdə istifadə — ümumi ilə qalanın fərqi (yarım gün tam sayılır).</summary>
    public int UsedWholeDays => Math.Max(0, TotalWholeDays - AvailableWholeDays);
}
