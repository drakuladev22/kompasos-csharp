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
/// <para>
/// <b>Y-22 — İKİ MƏNBƏ QADAĞASI:</b> bu düstur DB-dəki <c>calculate_leave_penalty()</c>
/// trigger-i ilə SÖZBƏSÖZ eyni olmalıdır. Yuvarlaqlaşdırmaya güzəşt/tolerantlıq ƏLAVƏ
/// EDİLMİR — belə bir sabit yalnız bu koddan keçən hadisələrə təsir edərdi və eyni qayıdış
/// üçün iki fərqli məbləğ yaradardı. Tolerantlıq lazımdırsa <c>allowanceMinutes</c>
/// (Root <c>LEAVE_ALLOWANCE_*</c>) istifadə olunur.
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

        // ─────────────────────────────────────────────────────────────────────
        // Y-22 — 30 SANİYƏLİK «GRACE PERIOD» SİLİNDİ (İKİ MƏNBƏ BİRLƏŞDİRİLDİ).
        //
        // Əvvəl burada `elapsed = CEIL(max(0, saniyə − 30) / 60)` idi («senior
        // review #13 fix»). Nə Python etalonu (`domain/value_objects/penalty.py`:
        // «Yuxarı yuvarlaqlaşdırma: 30 saniyəlik gecikmə də 1 dəqiqə sayılır»),
        // nə də DB-dəki `calculate_leave_penalty()` trigger-i belə bir güzəşt
        // TANIMIR — hər ikisi düz `CEIL(saniyə / 60)`-dır.
        //
        // Nəticə EYNİ HADİSƏ ÜÇÜN İKİ FƏRQLİ MƏBLƏĞ idi: allowance=60,
        // sorğu 15:00:00, qayıdış 16:00:30 → bu kod 60 dəqiqə (delay 0), DB
        // trigger-i və Python isə 62 dəqiqə (elapsed 61, delay 1). Hansı yolun
        // işlədiyindən asılı olaraq işçinin cibindən fərqli məbləğ çıxırdı.
        //
        // NİYƏ GÜZƏŞT SİLİNDİ, TRİGGER DƏYİŞDİRİLMƏDİ: (a) trigger bu repoda
        // deyil — canlı bazadadır və miqrasiya olmadan onu «düzəltmək» mümkün
        // deyil, yəni güzəşti saxlamaq iki mənbəni AÇIQ saxlamaq deməkdir;
        // (b) güzəştin ÖZÜ tək tərəfli deviasiyadır — Python versiyasında heç
        // vaxt olmayıb; (c) güzəşt qanuni ehtiyacdırsa onun yeri `allowance`
        // parametridir (Root `LEAVE_ALLOWANCE_*` ilə idarə edir), hesablama
        // düsturuna gizlədilmiş sabit deyil.
        // ─────────────────────────────────────────────────────────────────────
        var elapsedSeconds = (actualReturnTime - requestedTime).TotalSeconds;
        var elapsedMinutesLong = (long)Math.Ceiling(elapsedSeconds / 60d);
        // Senior review #14 fix: mənfi drift halında int overflow → mənfi total.
        // int sərhədini qoruyaq — ~4085 il gecikmə praktik imkansızdır.
        var elapsedMinutes = (int)Math.Min(elapsedMinutesLong, int.MaxValue / 3);
        var delay = Math.Max(0, elapsedMinutes - allowanceMinutes);
        var total = allowanceMinutes + 2 * delay;
        return new LeavePenalty(elapsedMinutes, allowanceMinutes, delay, total);
    }
}
