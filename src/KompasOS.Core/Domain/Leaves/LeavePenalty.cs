using System;

namespace KompasOS.Core.Domain.Leaves;

/// <summary>
/// SPEC bölmə 4 — İcazə gecikməsinin hesablanmış nəticəsi (Python <c>value_objects/penalty.py</c> köçürməsi).
/// <para>
/// Düstur: <c>elapsed = CEIL((actual - requested)/60)</c>,
/// <c>delay = MAX(0, elapsed - allowance)</c>,
/// <c>total = allowance + 2 * delay</c>.
/// </para>
/// <para>
/// <b>KRİTİK (bölmə 4):</b> cərimə YALNIZ təsdiqlənmiş FAKTİKİ qayıdış vaxtına əsaslanır —
/// operatorun düyməni kliklədiyi vaxta YOX.
/// </para>
/// </summary>
public readonly record struct LeavePenalty(
    int ElapsedMinutes,
    int AllowanceMinutes,
    int DelayMinutes,
    int TotalMinutes)
{
    public bool IsLate => DelayMinutes > 0;

    /// <summary>Faktiki qayıdış vaxtına görə <see cref="LeavePenalty"/> hesablayır.</summary>
    /// <exception cref="ArgumentException">Vaxt UTC-də deyil və ya qayıdış sorğudan əvvəldirsə.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="allowanceMinutes"/> mənfidirsə.</exception>
    public static LeavePenalty Calculate(
        DateTimeOffset requestedTime,
        DateTimeOffset actualReturnTime,
        int allowanceMinutes = 0)
    {
        if (requestedTime.Offset != TimeSpan.Zero)
            throw new ArgumentException("Vaxt UTC olmalıdır.", nameof(requestedTime));
        if (actualReturnTime.Offset != TimeSpan.Zero)
            throw new ArgumentException("Vaxt UTC olmalıdır.", nameof(actualReturnTime));
        if (allowanceMinutes < 0)
            throw new ArgumentOutOfRangeException(nameof(allowanceMinutes),
                "Ayrılmış müddət mənfi ola bilməz.");
        if (actualReturnTime < requestedTime)
            // Bölmə 4 validasiya qaydası 1: sükutla 0-a yuvarlaqlaşdırmaq operator səhvini gizlədər.
            throw new ArgumentException("Qayıdış vaxtı sorğu vaxtından əvvəl ola bilməz.");

        // DB-dəki `calculate_leave_penalty()` ilə eyni: CEIL saniyələr / 60.
        var elapsedSeconds = (actualReturnTime - requestedTime).TotalSeconds;
        var elapsedMinutes = (int)Math.Ceiling(elapsedSeconds / 60d);
        var delay = Math.Max(0, elapsedMinutes - allowanceMinutes);
        var total = allowanceMinutes + 2 * delay;
        return new LeavePenalty(elapsedMinutes, allowanceMinutes, delay, total);
    }
}
