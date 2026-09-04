using System;

namespace KompasOS.Core.Domain.Attendance;

/// <summary>
/// FAZA 6 / Y-26 — bir ANIN hansı İŞ GÜNÜNƏ aid olduğunu təyin edir.
///
/// <para>
/// <b>Nə sınmışdı — İKİ ayrı qüsur.</b>
/// <list type="number">
/// <item>
///   <b>UTC ≠ mağazanın günü.</b> Kod hər yerdə <c>DateOnly.FromDateTime(now.UtcDateTime)</c>
///   yazırdı. Bakı UTC+4-dür: yerli 02:00 (6 yanvar) UTC-də 22:00 (5 yanvar) deməkdir —
///   yəni gecə yarısından sonra işə başlayan hər kəsin qeydi ƏVVƏLKİ günə düşürdü.
///   Səhv heç bir xəta vermirdi, sadəcə tabeldə səhv sətir yaranırdı.
/// </item>
/// <item>
///   <b>Gecə növbəsi.</b> 22:00–06:00 növbəsində saat 01:00-da baş verən hadisə TƏQVİM
///   olaraq növbəti gündədir, lakin İŞ GÜNÜ olaraq növbənin başladığı gündür. Təqvim
///   gününü götürsək, bir növbə iki iş gününə bölünür: gecikmə bir günə, şiftin sonu
///   başqa günə yazılır və hər ikisi natamam görünür.
/// </item>
/// </list>
/// </para>
///
/// <para>
/// <b>Niyə statik və saf (state-siz):</b> nəticə YALNIZ giriş parametrlərindən asılıdır.
/// Belə funksiya test edilə bilər və «hansı mağazadayıq» sualını çağırana ötürür — zonanı
/// içəridən <c>TimeZoneInfo.Local</c> ilə oxusaydıq, server UTC-də işlədiyi üçün nəticə
/// mağazanın həqiqi günü ilə uyğun gəlməzdi (məhz düzəltdiyimiz qüsur).
/// </para>
/// </summary>
public static class WorkDateResolver
{
    /// <summary>
    /// Növbə cədvəli MƏLUM OLMAYAN hallar üçün — mağazanın YERLİ təqvim günü.
    /// <para>
    /// Bu, <c>DateOnly.FromDateTime(now.UtcDateTime)</c>-dan fərqlidir və düzgün olanıdır:
    /// gün mağazanın yaşadığı zonada başlayır, serverin zonasında yox.
    /// </para>
    /// </summary>
    public static DateOnly Resolve(DateTimeOffset moment, TimeZoneInfo storeTimeZone)
    {
        if (storeTimeZone is null) throw new ArgumentNullException(nameof(storeTimeZone));
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, storeTimeZone).DateTime);
    }

    /// <summary>
    /// Növbə cədvəli MƏLUM olan hallar üçün — gecə növbəsi nəzərə alınır.
    ///
    /// <para>
    /// <b>Alqoritm:</b> əvvəlcə yerli təqvim günü tapılır. Növbə gecə növbəsi deyilsə cavab
    /// budur. Gecə növbəsidirsə, ƏVVƏLKİ günün növbəsi bu anı əhatə edirmi yoxlanılır
    /// (<see cref="TimeRange.Covers"/>) — əhatə edirsə iş günü ƏVVƏLKİ gündür.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə əvvəlcə əvvəlki gün yoxlanılır:</b> gecə növbəsində 01:00 anı HƏM «dünən
    /// başlamış növbənin ortası», HƏM DƏ «bu gün başlayacaq növbədən əvvəl» ola bilər.
    /// Birincisi FAKTdır (növbə davam edir), ikincisi isə hələ baş verməmiş plandır —
    /// ona görə faktda olan qol üstündür.
    /// </para>
    ///
    /// <para>
    /// <b>Sərhəd anı:</b> <see cref="TimeRange.Covers"/> yarı-açıq aralıq işlədir, yəni
    /// növbənin BİTMƏ anı (06:00) artıq ona aid deyil. Beləliklə 06:00-da başlayan gündüz
    /// növbəsi ilə üst-üstə düşmə olmur və nəticə determinist qalır.
    /// </para>
    /// </summary>
    /// <param name="moment">Hadisənin anı (istənilən ofsetdə — daxildə zonaya çevrilir).</param>
    /// <param name="storeTimeZone">Mağazanın IANA saat qurşağı (<c>stores.timezone</c>).</param>
    /// <param name="shift">İşçinin növbə aralığı. <c>null</c> olarsa yerli təqvim günü qaytarılır.</param>
    public static DateOnly Resolve(DateTimeOffset moment, TimeZoneInfo storeTimeZone, TimeRange? shift)
    {
        if (storeTimeZone is null) throw new ArgumentNullException(nameof(storeTimeZone));

        var localDate = Resolve(moment, storeTimeZone);
        if (shift is null || !shift.IsOvernight) return localDate;

        var previousDay = localDate.AddDays(-1);
        return shift.Covers(previousDay, moment, storeTimeZone) ? previousDay : localDate;
    }

    /// <summary>
    /// <c>stores.timezone</c> (IANA, məs. <c>Asia/Baku</c>) → <see cref="TimeZoneInfo"/>.
    ///
    /// <para>
    /// <b>Tanınmayan zona SÜKUTLA UTC-yə düşmür.</b> Belə fallback bütün tabeli 4 saat
    /// sürüşdürər və heç bir xəta verməzdi — qüsur aylar sonra, «gecikmə sayı niyə artıb?»
    /// sualı ilə üzə çıxardı. Ona görə açıq istisna atılır: səhv filial redaktəsində
    /// görünsün, tabeldə yox.
    /// </para>
    /// <para>
    /// .NET 6+ Windows-da da IANA adlarını tanıyır (ICU), ona görə əlavə Windows↔IANA
    /// çevirməsinə ehtiyac yoxdur.
    /// </para>
    /// </summary>
    public static TimeZoneInfo TimeZoneFor(string ianaId)
    {
        if (string.IsNullOrWhiteSpace(ianaId))
            throw new ArgumentException(
                "Filialın saat qurşağı boşdur — iş günü təyin edilə bilməz.", nameof(ianaId));

        // .NET Windows-da HƏM Windows («Azerbaijan Standard Time»), HƏM IANA («Asia/Baku»)
        // adlarını qəbul edir — yəni səhv format BURADA sükutla işləyər, Postgres tərəfdə isə
        // `AT TIME ZONE` ilə çökərdi (aylar sonra, gündəlik tabel açılanda). Windows adını
        // MƏHZ BURADA rədd edirik ki, səhv filial redaktəsində görünsün.
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(ianaId, out _))
            throw new ArgumentException(
                $"Filialın saat qurşağı WINDOWS formatındadır: «{ianaId}». IANA adı gözlənilir "
                + "(məs. «Asia/Baku») — Postgres `AT TIME ZONE` Windows adlarını TANIMIR.",
                nameof(ianaId));

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(ianaId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new ArgumentException(
                $"Filialın saat qurşağı tanınmır: «{ianaId}». Dəyər IANA formatında olmalıdır "
                + "(məs. «Asia/Baku») — Postgres `AT TIME ZONE` də məhz bu formatı gözləyir.",
                nameof(ianaId), ex);
        }
    }
}
