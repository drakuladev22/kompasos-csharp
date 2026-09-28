using System;
using System.Collections.Generic;
using System.Linq;

namespace KompasOS.Core.Domain.Backup;

/// <summary>
/// Ehtiyat nüsxənin SAF qaydaları — «bu gün nüsxə lazımdırmı» və «hansı nüsxələr silinir».
/// Vaxt/saat qurşağı çağırandan gəlir (TIME-1: domen saat oxumur), yəni qaydalar
/// deterministik test olunur.
/// </summary>
public static class BackupSchedule
{
    /// <summary>
    /// Gecə nüsxəsi lazımdırmı.
    ///
    /// <para>
    /// <b>Yuva (slot)</b> — sonuncu keçmiş «gecə saatı» (<c>SCHEDULER_NIGHTLY_HOUR</c>, yerli vaxt):
    /// saat 03:00-dan sonra bu günün 03:00-ı, ondan əvvəl dünənki. Sonuncu uğurlu nüsxə
    /// yuvadan KÖHNƏDİRSƏ nüsxə lazımdır.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə «tam 03:00-da» deyil, yuva:</b> mağaza kompüterləri gecə adətən sönülü olur.
    /// Qayda «03:00-da işlə» olsaydı, həmin gün nüsxə ümumiyyətlə alınmazdı. Yuva qaydası ilə
    /// səhər ilk açılan (qovluğa çıxışı olan) kompüter buraxılmış nüsxəni götürür.
    /// </para>
    ///
    /// <para>
    /// İstənilən tipdə (gecə/manual) uğurlu nüsxə yuvanı doldurur — 09:00-da əl ilə alınmış
    /// nüsxədən sonra eyni günün ikinci nüsxəsi mənasızdır.
    /// </para>
    /// </summary>
    /// <param name="nowUtc">Server vaxtı.</param>
    /// <param name="localOffset">Nüsxənin «gecəsi» hansı qurşaqda sayılır (kompüterin yerli qurşağı).</param>
    /// <param name="nightlyHour">0–23; kənar dəyər 0..23 aralığına sıxılır.</param>
    /// <param name="lastSuccessUtc">Sonuncu uğurlu nüsxə; heç olmayıbsa <c>null</c>.</param>
    public static bool IsNightlyDue(
        DateTimeOffset nowUtc, TimeSpan localOffset, int nightlyHour, DateTimeOffset? lastSuccessUtc)
    {
        var slot = CurrentSlot(nowUtc, localOffset, nightlyHour);
        return lastSuccessUtc is null || lastSuccessUtc.Value < slot;
    }

    /// <summary>Sonuncu keçmiş gecə yuvası (UTC ilə qaytarılır).</summary>
    public static DateTimeOffset CurrentSlot(DateTimeOffset nowUtc, TimeSpan localOffset, int nightlyHour)
    {
        var hour = Math.Clamp(nightlyHour, 0, 23);
        var local = nowUtc.ToOffset(localOffset);
        var todaySlot = new DateTimeOffset(local.Year, local.Month, local.Day, hour, 0, 0, localOffset);
        return (local >= todaySlot ? todaySlot : todaySlot.AddDays(-1)).ToUniversalTime();
    }

    /// <summary>
    /// Saxlama müddəti keçmiş nüsxələr — silinəcəklər.
    ///
    /// <para>
    /// <b>İki qoruyucu:</b> (1) müddət <paramref name="minRetentionDays"/>-dən aşağı düşə bilməz
    /// (SPEC: 30 gün döşəmə — Root parametri kiçik yazılsa belə); (2) ən yeni nüsxə HEÇ VAXT
    /// silinmir — nüsxə alınması uzun müddət dayansa, köhnə olsa da sonuncu nüsxə qalmalıdır.
    /// </para>
    /// </summary>
    public static IReadOnlyList<BackupRecord> SelectExpired(
        IReadOnlyList<BackupRecord> records, DateOnly today, int retentionDays, int minRetentionDays)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0) return Array.Empty<BackupRecord>();

        var effective = Math.Max(retentionDays, Math.Max(minRetentionDays, 0));
        var newest = records.MaxBy(r => r.CreatedAt)!;
        return records
            .Where(r => r.Id != newest.Id)
            .Where(r => today.DayNumber - DateOnly.FromDateTime(r.CreatedAt.UtcDateTime).DayNumber > effective)
            .ToList();
    }

    /// <summary>
    /// Sonuncu uğurlu nüsxə bu qədər köhnədirsə ekran xəbərdarlıq edir — gecə yuvası 24 saatdır,
    /// 2 saat isə səhər kompüterlərin gec açılmasına möhlətdir.
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(26);

    public static bool IsStale(DateTimeOffset nowUtc, DateTimeOffset? lastSuccessUtc) =>
        lastSuccessUtc is null || nowUtc - lastSuccessUtc.Value > StaleAfter;
}

/// <summary>
/// Bərpa şifrəsinin qaydası.
///
/// <para>
/// <b>Root parametri DEYİL</b> (CLAUDE.md §5 «üçüncü hal»): şifrə BÜTÜN nüsxələrin yeganə
/// açarını qoruyur və fayllar şirkətdən kənara (xarici disk, şəbəkə qovluğu) düşə bilər —
/// orada onu yalnız şifrənin gücü saxlayır. Root 12-dən aşağı endirə bilsəydi, bir parametrlə
/// bütün arxivin kriptoqrafik zəmanəti zəiflərdi.
/// </para>
/// </summary>
public static class BackupRecoveryPasswordPolicy
{
    public const int MinLength = 12;

    /// <summary>Problemi istifadəçi dilində qaytarır; <c>null</c> — qəbul edilir.</summary>
    public static string? Describe(string? password)
    {
        var value = password ?? string.Empty;
        if (value.Length < MinLength)
            return $"Bərpa şifrəsi ən azı {MinLength} simvol olmalıdır.";
        if (value.Trim().Length != value.Length)
            return "Bərpa şifrəsinin əvvəlində və sonunda boşluq ola bilməz.";
        return null;
    }
}
