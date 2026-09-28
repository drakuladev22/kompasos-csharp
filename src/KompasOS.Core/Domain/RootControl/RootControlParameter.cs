using System;
using System.Collections.Generic;
using System.Globalization;

namespace KompasOS.Core.Domain.RootControl;

/// <summary>
/// Root panelindəki parametr QRUPLARI. Qruplaşdırma yalnız ekran üçündür — davranışa
/// təsir etmir.
/// </summary>
public enum RootParamCategory
{
    /// <summary>Giriş, sessiya, təsdiq taymautları.</summary>
    TimeAndAccess = 0,

    /// <summary>Cərimə dərəcələri, tavanlar, etiraz pəncərəsi, sahibkar payı.</summary>
    Fines = 1,

    /// <summary>Üz tanıma.</summary>
    FaceRecognition = 2,

    /// <summary>Lisenziya, cihaz limiti.</summary>
    SystemAndLicense = 3,

    /// <summary>Gündəlik icazə və fasilələr.</summary>
    LeavesAndBreaks = 4,

    /// <summary>İllik məzuniyyət hüququ, staj, köçürmə.</summary>
    AnnualLeave = 5,

    /// <summary>Növbə, əlavə iş saatı və iş qanunvericiliyi hədləri.</summary>
    ShiftsAndLabor = 6,

    /// <summary>Hesabat, risk skoru, davranış analitikası.</summary>
    Analytics = 7,

    /// <summary>
    /// TEXNİKİ parametrlər — inteqrasiya taymautları, sorğu ölçüləri, planlayıcı.
    ///
    /// <para>
    /// <b>Niyə ayrıca qrup:</b> bunlar da <c>system_limits</c>-dən oxunur, yəni İDARƏ
    /// OLUNA BİLƏN parametrlərdir və paneldə görünməlidir — əks halda onları dəyişmək
    /// üçün bazaya əl ilə SQL yazmaq lazım gələrdi. Lakin sahibkarın gündəlik işi deyil,
    /// ona görə ekranda ayrı bölmədədir.
    /// </para>
    /// </summary>
    Advanced = 8,

    /// <summary>
    /// Satış xalları və hədiyyələr — 1C satışından aylıq xal dərəcəsi, etiraz pəncərəsi.
    ///
    /// <para>
    /// <b>Niyə «Analitika» altında deyil:</b> dərəcə işçinin qazancına birbaşa təsir edir
    /// (sahibin sözü: «bu ballar Root parametri olmalıdır»). Hesabat parametrlərinin arasında
    /// itərdi; sahibkar onu «xal» sözü ilə axtarır.
    /// </para>
    /// </summary>
    SalesPoints = 9,
}

public enum RootParamType
{
    Int = 0,
    Decimal = 1,
    Bool = 2,
    Time = 3,
    Date = 4,
    String = 5,
    Enum = 6,
    JsonArray = 7,
}

/// <summary>
/// Bir Root parametrinin təsviri.
/// </summary>
/// <param name="Key">
/// <c>system_limits.limit_key</c> dəyəri. <b>Kodun OXUDUĞU açarla hərfi-hərfinə eyni
/// olmalıdır</b> — bax <see cref="RootControlCatalog"/> başlığındakı əsaslandırma.
/// </param>
/// <param name="HelpAz">
/// Bir cümləlik izah: parametr NƏYƏ təsir edir. Ekranda dəyərin altında göstərilir —
/// «Gec-gəlmə həddi» kimi başlıq tək başına operatora nə dəyişdiyini demir.
/// </param>
public sealed record RootParameterDescriptor(
    string Key,
    string TitleAz,
    RootParamCategory Category,
    RootParamType Type,
    string DefaultRaw,
    string? MinValue = null,
    string? MaxValue = null,
    string? EnumOptionsCsv = null,
    string? HelpAz = null)
{
    /// <summary>
    /// Daxil edilmiş dəyəri yoxlayır. Uğurda <c>null</c>, əks halda Azərbaycanca səbəb.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <see cref="MinValue"/>/<see cref="MaxValue"/> kataloqda VAR idi,
    /// lakin onları HEÇ KİM yoxlamırdı — nə ekran, nə <c>SupabaseRootControlService.SetAsync</c>.
    /// Yəni Root <c>PIN_MAX_FAILED_ATTEMPTS = 0</c> və ya <c>FINE_APPEAL_WINDOW_HOURS = -5</c>
    /// yaza bilirdi; kod tərəfindəki normallaşdırmalar bəzi halları tuturdu, bəziləri isə
    /// sükutla sistemi yararsız edirdi (məs. sıfır PIN cəhdi ilə heç kim giriş edə bilməzdi).
    /// Bir parametr 86-ya çevriləndə bu, artıq ehtimal deyil, zaman məsələsidir.
    /// </para>
    /// <para>
    /// <b>Niyə domendə:</b> yoxlama həm ekrandan, həm servisdən çağırılır — iki yerdə iki
    /// fərqli qayda yazsaydıq, biri dəyişəndə digəri sükutla köhnələrdi.
    /// </para>
    /// </summary>
    public string? Validate(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();

        switch (Type)
        {
            case RootParamType.Int:
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                    return "Tam ədəd gözlənilir.";
                return RangeError(i);

            case RootParamType.Decimal:
                // Nöqtə DƏ, vergül DƏ qəbul olunur: operator klaviaturasından asılı olaraq
                // «0,50» yazır və rədd edilməsi onu «proqram sınıqdır» qənaətinə gətirir.
                var normalized = value.Replace(',', '.');
                if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
                    return "Onluq ədəd gözlənilir (məs. 0.50).";
                return RangeError(d);

            case RootParamType.Bool:
                return bool.TryParse(value, out _) || value is "0" or "1"
                    ? null
                    : "Yalnız «true» və ya «false».";

            case RootParamType.Time:
                return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out _)
                    ? null
                    : "Saat formatı gözlənilir (məs. 09:00).";

            case RootParamType.Date:
                // Boş tarix «təyin edilməyib» deməkdir — məcburi deyil.
                if (value.Length == 0) return null;
                return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    ? null
                    : "Tarix formatı gözlənilir (məs. 2026-03-01).";

            case RootParamType.Enum:
                var options = EnumOptionsCsv?.Split(',', StringSplitOptions.RemoveEmptyEntries);
                if (options is null || options.Length == 0) return null;
                foreach (var o in options)
                    if (string.Equals(o.Trim(), value, StringComparison.OrdinalIgnoreCase)) return null;
                return $"Yalnız bunlardan biri: {string.Join(", ", options)}.";

            default:
                return null;
        }
    }

    private string? RangeError(decimal actual)
    {
        if (MinValue is not null &&
            decimal.TryParse(MinValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var min) &&
            actual < min)
            return $"Minimum {MinValue} olmalıdır.";

        if (MaxValue is not null &&
            decimal.TryParse(MaxValue, NumberStyles.Number, CultureInfo.InvariantCulture, out var max) &&
            actual > max)
            return $"Maksimum {MaxValue} olmalıdır.";

        return null;
    }
}

/// <summary>
/// ROOT PANELİNİN PARAMETR KATALOQU.
///
/// <para>
/// <b>YEGANƏ QAYDA — burada YALNIZ kodun HƏQİQƏTƏN oxuduğu açarlar ola bilər.</b>
/// Bu, üslub seçimi deyil: paneldə görünən, lakin heç kimin oxumadığı düymə operatoru
/// ALDADIR — o, sistemi konfiqurasiya etdiyini düşünür, praktikada isə heç nə dəyişmir və
/// səhv yalnız aylar sonra, real pul hesablananda üzə çıxır.
/// </para>
///
/// <para>
/// <b>Nə sınmışdı (bu yenidənqurmadan əvvəl):</b> kataloqda 27 düymə var idi, onlardan
/// <b>yalnız 8-i işləyirdi</b>. Qalan 19-u ya heç kimin oxumadığı açara yazırdı
/// (<c>shift_start_time</c>, <c>face_quality_threshold</c>, <c>google_drive_enabled</c>),
/// ya da kodun oxuduğundan FƏRQLİ ADLA yazırdı — məsələn panel <c>pin_max_attempts</c>
/// yazırdı, kod isə <c>PIN_MAX_FAILED_ATTEMPTS</c> oxuyurdu. Eyni zamanda kodun oxuduğu
/// <b>78 parametr paneldə ümumiyyətlə görünmürdü</b> və onları dəyişmək üçün bazaya əl ilə
/// SQL yazmaq lazım idi.
/// </para>
///
/// <para>
/// <b>Bu qayda POZULA BİLMƏZ:</b> <c>RootCatalogMatchesWiredLimitsTests</c> kataloqu
/// <see cref="Policies.SystemLimitUsage"/> siyahısı ilə hər iki istiqamətdə tutuşdurur və
/// fərq varsa build SINIR. Yəni yeni parametr oxumağa başlayan kod onu paneldə də açmağa
/// MƏCBURDUR, silinən oxu isə ölü düyməni arxada qoya bilmir.
/// </para>
///
/// <para>
/// <b>Burada OLMAYAN, lakin yenə də idarə oluna bilən şeylər</b> (öz ekranları var, ona görə
/// təkrar düymə yaratmırıq): Telegram konfiqurasiyası (<c>kompasos.telegram_config</c> +
/// «Telegram» ekranı), 1C server siyahısı və konnektor tipi (<c>erp_servers</c> + «ERP»
/// ekranı), mağaza iş rejimləri və növbə saatları (<c>work_modes</c> + «Kataloq» ekranı),
/// abunə/lisenziya (satıcının Master paneli), modul açar-bağla
/// (<c>IFeatureModuleToggles</c> + «Plaginlər» ekranı).
/// </para>
/// </summary>
public static class RootControlCatalog
{
    private static readonly List<RootParameterDescriptor> _all = new()
    {
        // ══════════════════ VAXT & GİRİŞ ══════════════════
        new("PIN_MAX_FAILED_ATTEMPTS", "PIN — kilidlənməyə qədər cəhd sayı",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "5", "3", "20",
            HelpAz: "Bu qədər ardıcıl səhv PIN-dən sonra hesab müvəqqəti kilidlənir."),
        new("PIN_LOCKOUT_MINUTES", "PIN — kilid müddəti (dəq)",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "15", "1", "180",
            HelpAz: "Kilidlənmiş hesab bu qədər dəqiqədən sonra özü açılır."),
        new("PIN_MIN_LENGTH", "PIN — minimum rəqəm sayı",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "4", "4", "12",
            HelpAz: "Həm HR-in yaratdığı PIN, həm kiosk klaviaturası bu hədləri işlədir."),
        new("PIN_MAX_LENGTH", "PIN — maksimum rəqəm sayı",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "4", "4", "12",
            HelpAz: "Kiosk pad-i bu uzunluğa çatanda PIN-i avtomatik göndərir."),
        new("KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS", "Kiosk mağaza PIN-i — cəhd sayı",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "20", "3", "100",
            HelpAz: "Kiosk terminalının mağaza PIN-i üçün ayrıca hədd (işçi PIN-indən fərqli)."),
        new("KIOSK_STORE_PIN_LOCKOUT_MINUTES", "Kiosk mağaza PIN-i — kilid müddəti (dəq)",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "15", "1", "180"),
        new("VERIFICATION_TIMEOUT_MINUTES", "Qayıdış təsdiqi — eskalasiya həddi (dəq)",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "45", "5", "480",
            HelpAz: "Kamera operatoru bu qədər dəqiqə təsdiqləməsə, sətir HR/CEO-ya keçir."),
        new("DUAL_CONTROL_THRESHOLD_MINUTES", "Vaxt düzəlişi — ikinci təsdiq həddi (dəq)",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "30", "1", "480",
            HelpAz: "Sistem vaxtı ilə bu qədərdən çox fərqlənən düzəliş ikinci şəxsin təsdiqini tələb edir."),
        new("DUAL_CONTROL_APPROVAL_TIMEOUT_MINUTES", "Vaxt düzəlişi — ikinci təsdiq gözləmə müddəti (dəq)",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "480", "30", "10080",
            HelpAz: "Bu müddətdə təsdiqlənməyən düzəliş ləğv olunur, orijinal vaxt qüvvədə qalır."),
        new("LATE_TOLERANCE_MINUTES", "İşə gecikmə güzəşti (dəq)",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "15", "0", "120",
            HelpAz: "Bu qədər gecikmə cərimə sayılmır."),
        // 2026-09-21: defolt 30 → 15 dəqiqə (sahibin qərarı). Parametr Root panelindən
        // dəyişdirilə bilir; burada yalnız YENİ quraşdırmanın başlanğıc dəyəri var.
        new("ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES", "Admin paneli — hərəkətsizlik həddi (dəq)",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "15", "5", "480"),
        new("ADMIN_PANEL_SESSION_ABSOLUTE_TIMEOUT_HOURS", "Admin paneli — maksimum sessiya (saat)",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "8", "1", "24"),
        new("CAMERA_DASHBOARD_SESSION_ABSOLUTE_TIMEOUT_HOURS", "Kamera paneli — maksimum sessiya (saat)",
            RootParamCategory.TimeAndAccess, RootParamType.Int, "12", "1", "24"),

        // ══════════════════ CƏRİMƏ ══════════════════
        // İki gecikmə növü AYRICA idarə olunur — hər biri dərəcə + hadisə tavanı ilə.
        // Dərəcə 0 = həmin növ SÖNDÜRÜLÜB (BR-002: təyin edilməmiş dərəcə ilə avtomatik
        // pul kəsmək hüquqi riskdir). Bax `LatenessFinePolicy`.
        new("DELAY_FINE_RATE_PER_MINUTE", "Fasilədən gecikmə — dəqiqə dəyəri (AZN)",
            RootParamCategory.Fines, RootParamType.Decimal, "0.00", "0", "100",
            HelpAz: "0 = fasilədən gecikməyə görə pul cəriməsi YARANMIR (yalnız dəqiqə qeyd olunur)."),
        new("DELAY_FINE_MAX_PER_INCIDENT", "Fasilədən gecikmə — hadisə üzrə tavan (AZN)",
            RootParamCategory.Fines, RootParamType.Decimal, "0.00", "0", "10000",
            HelpAz: "0 = tavansız. Uzun gecikmənin nəhəng məbləğə çevrilməsinin qarşısını alır."),
        new("LATE_ARRIVAL_FINE_RATE_PER_MINUTE", "İşə gecikmə — dəqiqə dəyəri (AZN)",
            RootParamCategory.Fines, RootParamType.Decimal, "0.00", "0", "100",
            HelpAz: "0 = işə gecikməyə görə pul cəriməsi YARANMIR."),
        new("LATE_ARRIVAL_FINE_MAX_PER_INCIDENT", "İşə gecikmə — hadisə üzrə tavan (AZN)",
            RootParamCategory.Fines, RootParamType.Decimal, "0.00", "0", "10000",
            HelpAz: "0 = tavansız."),
        new("FINE_APPEAL_WINDOW_HOURS", "Cərimə etiraz pəncərəsi (saat)",
            RootParamCategory.Fines, RootParamType.Int, "72", "24", "336",
            HelpAz: "Cərimə dərc olunandan sonra işçinin etiraz edə biləcəyi müddət."),
        new("FINE_OWNER_SHARE_PERCENT", "Cərimədən sahibkar payı (%)",
            RootParamCategory.Fines, RootParamType.Decimal, "0", "0", "100",
            HelpAz: "İşçidən tutulan məbləği DƏYİŞMİR — yalnız hesabata bölgü sütunları əlavə edir. 0 = göstərilmir."),

        // ══════════════════ İCAZƏ & FASİLƏ ══════════════════
        new("LUNCH_BREAK_DURATION_MINUTES", "Nahar fasiləsi (dəq)",
            RootParamCategory.LeavesAndBreaks, RootParamType.Int, "60", "0", "180",
            HelpAz: "İcazə növü seçilmədikdə tətbiq olunan güzəşt müddəti."),
        new("LUNCH_BREAK_DAILY_COUNT", "Nahar fasiləsi — gündəlik say",
            RootParamCategory.LeavesAndBreaks, RootParamType.Int, "1", "0", "10",
            HelpAz: "Aşılma BLOKLAMIR — işçi xəbərdarlıq görür, rəhbərə bildirilir. 0 = hədd yoxdur."),
        new("TEA_BREAK_DAILY_COUNT", "Çay fasiləsi — gündəlik say",
            RootParamCategory.LeavesAndBreaks, RootParamType.Int, "2", "0", "20",
            HelpAz: "Aşılma BLOKLAMIR — xəbərdarlıq edilir. 0 = hədd yoxdur."),
        new("MONTHLY_LEAVE_MINUTES_LIMIT", "Aylıq icazə həddi (dəq)",
            RootParamCategory.LeavesAndBreaks, RootParamType.Int, "240", "0", "10000",
            HelpAz: "Aşılma BLOKLAMIR — xəbərdarlıq edilir. 0 = hədd yoxdur."),
        new("BREAK_COOLDOWN_MINUTES", "Soyuma — bütün icazələr arasında (dəq)",
            RootParamCategory.LeavesAndBreaks, RootParamType.Int, "10", "0", "480",
            HelpAz: "Yuxarıdakı hədlərdən FƏRQLİ olaraq bu, icazəni BLOKLAYIR: işçi qayıdandan "
                  + "sonra bu qədər dəqiqə keçməsə HEÇ BİR növdə yenidən çıxa bilmir. Aşağıdakı "
                  + "növ soyumaları bunun ÜSTÜNƏ əlavə olunur. 0 = söndürülü."),
        new("LUNCH_BREAK_COOLDOWN_MINUTES", "Soyuma — iki nahar arasında (dəq)",
            RootParamCategory.LeavesAndBreaks, RootParamType.Int, "240", "0", "1440",
            HelpAz: "Yalnız NAHAR fasiləsinə tətbiq olunur — çay fasiləsini bloklamır. "
                  + "«Gündəlik say» xəbərdarlıq edir, bu isə BLOKLAYIR. 0 = söndürülü."),
        new("TEA_BREAK_COOLDOWN_MINUTES", "Soyuma — iki çay fasiləsi arasında (dəq)",
            RootParamCategory.LeavesAndBreaks, RootParamType.Int, "60", "0", "1440",
            HelpAz: "Yalnız ÇAY fasiləsinə tətbiq olunur — naharı bloklamır. "
                  + "«Gündəlik say» xəbərdarlıq edir, bu isə BLOKLAYIR. 0 = söndürülü."),
        new("LEAVE_ALLOWANCE_SOURCE", "Güzəşt müddətinin mənbəyi",
            RootParamCategory.LeavesAndBreaks, RootParamType.Enum, "LEAVE_TYPE",
            EnumOptionsCsv: "LEAVE_TYPE,FIXED,NONE",
            HelpAz: "LEAVE_TYPE = seçilmiş icazə növünün müddəti; FIXED = aşağıdakı sabit dəyər; NONE = güzəşt yoxdur."),
        new("LEAVE_ALLOWANCE_FIXED_MINUTES", "Sabit güzəşt (dəq)",
            RootParamCategory.LeavesAndBreaks, RootParamType.Int, "0", "0", "480",
            HelpAz: "Yalnız yuxarıdakı mənbə FIXED olduqda işləyir."),

        // ══════════════════ İLLİK MƏZUNİYYƏT ══════════════════
        new("ANNUAL_LEAVE_BASE_ENTITLEMENT_DAYS", "Baza illik məzuniyyət (gün)",
            RootParamCategory.AnnualLeave, RootParamType.Decimal, "21.00", "0", "60",
            HelpAz: "İşə qəbul ilində işlənmiş günlərə görə PROPORSİONAL verilir."),
        new("ANNUAL_LEAVE_SENIORITY_PERIOD_YEARS", "Staj əlavəsi — dövr (il)",
            RootParamCategory.AnnualLeave, RootParamType.Int, "5", "0", "50",
            HelpAz: "0 = staj əlavəsi yoxdur."),
        new("ANNUAL_LEAVE_SENIORITY_BONUS_DAYS", "Staj əlavəsi — hər dövrə gün",
            RootParamCategory.AnnualLeave, RootParamType.Decimal, "1.00", "0", "30"),
        new("ANNUAL_LEAVE_SENIORITY_BONUS_MAX_DAYS", "Staj əlavəsi — tavan (gün)",
            RootParamCategory.AnnualLeave, RootParamType.Decimal, "5.00", "0", "60",
            HelpAz: "0 = tavansız."),
        new("ANNUAL_LEAVE_CARRYOVER_MAX_DAYS", "Növbəti ilə köçürmə tavanı (gün)",
            RootParamCategory.AnnualLeave, RootParamType.Decimal, "5.00", "0", "60",
            HelpAz: "0 = köçürmə yoxdur, istifadə olunmayan günlər yanır."),
        new("ANNUAL_LEAVE_CARRYOVER_DEADLINE_MONTH", "Köçürmənin son tarixi — ay",
            RootParamCategory.AnnualLeave, RootParamType.Int, "3", "1", "12",
            HelpAz: "«İstifadə et ya itir»: bu tarixdən sonra istifadə olunmamış köçürmə silinir."),
        new("ANNUAL_LEAVE_CARRYOVER_DEADLINE_DAY", "Köçürmənin son tarixi — gün",
            RootParamCategory.AnnualLeave, RootParamType.Int, "31", "1", "31",
            HelpAz: "Ayın uzunluğundan artıq gün nömrəsi həmin ayın son gününə sıxılır."),
        new("ANNUAL_LEAVE_ACCRUAL_PERIOD", "Toplanma dövrü",
            RootParamCategory.AnnualLeave, RootParamType.Enum, "ANNUAL",
            EnumOptionsCsv: "ANNUAL,MONTHLY,QUARTERLY",
            HelpAz: "ANNUAL = ilin əvvəlində tam verilir; MONTHLY/QUARTERLY = tamamlanmış dövr başına toplanır."),
        new("ANNUAL_LEAVE_ACCRUAL_RATE_DAYS_PER_PERIOD", "Toplanma — dövr başına gün",
            RootParamCategory.AnnualLeave, RootParamType.Decimal, "0.00", "0", "10",
            HelpAz: "Yalnız MONTHLY/QUARTERLY dövründə işləyir."),
        new("ANNUAL_LEAVE_DAY_COUNT_MODE", "Gün sayma rejimi",
            RootParamCategory.AnnualLeave, RootParamType.Enum, "WORKING_DAYS",
            EnumOptionsCsv: "WORKING_DAYS,CALENDAR_DAYS",
            HelpAz: "WORKING_DAYS = Növbə Matrisində istirahət olmayan günlər sayılır."),
        new("ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY", "Məzuniyyət günü işlənmiş sayılır",
            RootParamCategory.AnnualLeave, RootParamType.Bool, "1",
            HelpAz: "Hesabatlarda və normalarda məzuniyyət gününün necə sayılacağı."),

        // ══════════════════ NÖVBƏ & ƏMƏK NORMALARI ══════════════════
        new("LABOR_MIN_REST_HOURS", "İki növbə arası minimum istirahət (saat)",
            RootParamCategory.ShiftsAndLabor, RootParamType.Int, "12", "0", "48",
            HelpAz: "Növbə planlaşdırılanda pozuntu xəbərdarlığı verilir."),
        new("LABOR_MAX_CONSECUTIVE_WORK_DAYS", "Ardıcıl maksimum iş günü",
            RootParamCategory.ShiftsAndLabor, RootParamType.Int, "6", "1", "31"),
        new("LABOR_BREAK_REQUIRED_AFTER_HOURS", "Bu qədər saatdan sonra fasilə məcburidir",
            RootParamCategory.ShiftsAndLabor, RootParamType.Int, "6", "1", "24"),
        new("LABOR_MANDATORY_BREAK_MINUTES", "Məcburi fasilənin müddəti (dəq)",
            RootParamCategory.ShiftsAndLabor, RootParamType.Int, "60", "0", "240"),
        new("OVERTIME_DAILY_NORM_HOURS", "Gündəlik iş norması (saat)",
            RootParamCategory.ShiftsAndLabor, RootParamType.Decimal, "8.00", "1", "24",
            HelpAz: "Bu normadan artığı əlavə iş saatı sayılır."),
        new("OVERTIME_WEEKLY_NORM_HOURS", "Həftəlik iş norması (saat)",
            RootParamCategory.ShiftsAndLabor, RootParamType.Decimal, "40.00", "1", "168"),
        new("OVERTIME_NOTIFY_THRESHOLD_HOURS", "Əlavə iş bildiriş həddi (saat)",
            RootParamCategory.ShiftsAndLabor, RootParamType.Decimal, "1.00", "0", "24",
            HelpAz: "Bu qədər əlavə saatdan sonra rəhbərə bildiriş gedir."),
        new("SHIFT_SWAP_MAX_LEAD_DAYS", "Növbə dəyişmə — maksimum irəli gün",
            RootParamCategory.ShiftsAndLabor, RootParamType.Int, "90", "1", "365",
            HelpAz: "Bu qədər gündən uzağa sorğu qəbul edilmir."),
        new("SHIFT_HANDOFF_VISIBILITY_HOURS", "Növbə təhvili qeydinin görünmə müddəti (saat)",
            RootParamCategory.ShiftsAndLabor, RootParamType.Int, "12", "1", "168"),
        new("SHIFT_HANDOFF_NOTE_MAX_CHARS", "Növbə təhvili qeydi — maksimum simvol",
            RootParamCategory.ShiftsAndLabor, RootParamType.Int, "1000", "100", "10000"),

        // ══════════════════ ÜZ TANIMA ══════════════════
        // #15/#28 — bu yeddi həddi `FaceControlPolicy.LoadAsync` oxuyur. Əvvəl onlar
        // yalnız `DefaultLimits`-də vardı və heç kim oxumurdu: operator həssaslığı
        // dəyişirdi, üz qapısı isə köhnə sabitlə işləyirdi.
        // 2026-09-21 — girişdə üz qapısının açarı.
        //
        // NİYƏ ROOT PARAMETRİ: üz qeydiyyatı bütün işçilər üçün tamamlanmamış ola bilər
        // və qapını vaxtından əvvəl məcburi etmək adamları öz proqramlarından kənarda
        // qoyardı. Struktur zəmanət DEYİL — həqiqi qapı qeydiyyatı OLAN işçi üçün
        // onsuz da işləyir; bu açar yalnız «hamıya tətbiq et / hələ tətbiq etmə»
        // seçimidir (CLAUDE.md §5: struktur zəmanət olmayan hər şey soft-coded-dir).
        //
        // Defolt AÇIQDIR: üzü qeydiyyatdan keçməmiş işçi onsuz da `NotApplicable` ilə
        // buraxılır, yəni açıq defolt heç kimi kilidləmir.
        new("FACE_GATE_ON_LOGIN_ENABLED", "Üz — girişdə təsdiq tələb olunsun",
            RootParamCategory.FaceRecognition, RootParamType.Bool, "1",
            HelpAz: "Açıq olduqda parol doğrulandıqdan sonra üz təsdiqi istənilir. "
                  + "Üzü qeydiyyatdan keçməmiş işçi buraxılır — qapı yalnız qeydiyyatı "
                  + "olanlara tətbiq olunur."),
        new("FACE_MATCH_TOLERANCE", "Üz — uyğunluq həddi",
            RootParamCategory.FaceRecognition, RootParamType.Decimal, "0.60", "0.30", "0.99",
            HelpAz: "Aşağı dəyər daha çox üzü qəbul edir (yanlış müsbət riski), yüksək dəyər daha sərtdir (işçi tanınmaya bilər)."),
        new("FACE_MISMATCH_LOCKOUT_THRESHOLD", "Üz — ardıcıl uyğunsuzluq həddi",
            RootParamCategory.FaceRecognition, RootParamType.Int, "3", "1", "20",
            HelpAz: "Bu qədər ardıcıl uğursuzluqdan sonra işçi müvəqqəti kilidlənir."),
        new("FACE_DAILY_FAIL_LIMIT", "Üz — gündəlik uğursuzluq limiti",
            RootParamCategory.FaceRecognition, RootParamType.Int, "5", "1", "50",
            HelpAz: "Gün ərzində bu qədər uğursuzluqdan sonra üz yoxlaması dayandırılır."),
        new("FACE_ENROLLMENT_FRAME_COUNT", "Üz qeydiyyatı — kadr sayı",
            RootParamCategory.FaceRecognition, RootParamType.Int, "5", "1", "20",
            HelpAz: "Qeydiyyatda neçə kadrın ortalaması götürülür. Çox kadr = daha dəqiq, daha uzun."),
        new("FACE_ENROLLMENT_MIN_QUALITY", "Üz qeydiyyatı — minimum keyfiyyət",
            RootParamCategory.FaceRecognition, RootParamType.Decimal, "0.50", "0.10", "0.99",
            HelpAz: "Bundan aşağı keyfiyyətli kadr qeydiyyata qəbul edilmir."),
        new("FACE_MIN_LIVENESS_SCORE", "Üz — minimum canlılıq balı",
            RootParamCategory.FaceRecognition, RootParamType.Decimal, "0.75", "0.10", "0.99",
            HelpAz: "Anti-spoofing həddi: şəkil/video ilə aldatma cəhdini bloklayır."),
        new("FACE_VERIFICATION_LOG_RETENTION_MONTHS", "Üz — jurnal saxlama müddəti (ay)",
            RootParamCategory.FaceRecognition, RootParamType.Int, "12", "1", "120",
            HelpAz: "Üz yoxlama jurnalının saxlanma müddəti (biometrik məlumatın saxlanması)."),
        new("FACE_ENROLLMENT_GRACE_DAYS", "Üz qeydiyyatı üçün möhlət (gün)",
            RootParamCategory.FaceRecognition, RootParamType.Int, "7", "0", "90",
            HelpAz: "Yeni işçi bu müddət ərzində üz qeydiyyatısız işləyə bilər."),

        // ══════════════════ ANALİTİKA & HESABAT ══════════════════
        new("REPORT_RANGE_MAX_DAYS", "Hesabat aralığı — maksimum gün",
            RootParamCategory.Analytics, RootParamType.Int, "366", "1", "1830",
            HelpAz: "Daha uzun aralıq sorğusu rədd edilir (baza yükünün qorunması)."),
        new("DASHBOARD_GRID_COLUMNS", "Dashboard sütun sayı",
            RootParamCategory.Analytics, RootParamType.Int, "2", "1", "6"),
        new("ANNOUNCEMENT_VISIBILITY_DAYS", "Elanın görünmə müddəti (gün)",
            RootParamCategory.Analytics, RootParamType.Int, "14", "1", "365"),
        new("SALES_POINTS_DISPUTE_WINDOW_HOURS", "Satış xalı — etiraz pəncərəsi (saat)",
            RootParamCategory.SalesPoints, RootParamType.Int, "72", "1", "720"),
        new("SALES_POINTS_CURRENCY_PER_POINT", "Satış xalı — neçə AZN satış = 1 xal",
            RootParamCategory.SalesPoints, RootParamType.Decimal, "1000", "1", "100000",
            HelpAz: "Aylıq 1C satış cəmi bu məbləğə bölünür və aşağı yuvarlaqlaşdırılır: 1000 olarsa "
                  + "4 750 AZN = 4 xal. Xal avtomatik yazılmır — «Aylıq Satış Xalları» ekranında "
                  + "təsdiqlənəndə yazılır. Dəyişiklik artıq verilmiş xallara toxunmur."),
        new("EXCEPTION_MAX_FINDINGS_PER_RULE", "İstisna motoru — qayda başına maksimum tapıntı",
            RootParamCategory.Analytics, RootParamType.Int, "500", "10", "10000"),
        new("ATTRITION_WINDOW_MONTHS", "İşçi itkisi riski — baxılan aylar",
            RootParamCategory.Analytics, RootParamType.Int, "3", "1", "24"),
        new("ATTRITION_ATTENDANCE_VIOLATION_WEIGHT", "Risk çəkisi — davamiyyət pozuntusu",
            RootParamCategory.Analytics, RootParamType.Int, "8", "0", "100"),
        new("ATTRITION_FINE_TREND_WEIGHT", "Risk çəkisi — cərimə tendensiyası",
            RootParamCategory.Analytics, RootParamType.Int, "5", "0", "100"),
        new("ATTRITION_LEAVE_USAGE_WEIGHT", "Risk çəkisi — icazə istifadəsi",
            RootParamCategory.Analytics, RootParamType.Int, "20", "0", "100"),
        new("ATTRITION_NEW_HIRE_RISK_POINTS", "Risk balı — yeni işçi",
            RootParamCategory.Analytics, RootParamType.Int, "15", "0", "100"),
        new("ATTRITION_NEW_HIRE_THRESHOLD_MONTHS", "«Yeni işçi» həddi (ay)",
            RootParamCategory.Analytics, RootParamType.Int, "3", "1", "24"),
        new("ATTRITION_HIGH_RISK_THRESHOLD", "Yüksək risk həddi (bal)",
            RootParamCategory.Analytics, RootParamType.Int, "70", "1", "100"),
        new("BEHAVIOR_BASELINE_WINDOW_DAYS", "Davranış təhlili — baza pəncərəsi (gün)",
            RootParamCategory.Analytics, RootParamType.Int, "30", "7", "365"),
        new("BEHAVIOR_PAIR_CORRELATION_THRESHOLD", "Cüt davranış — korrelyasiya həddi (%)",
            RootParamCategory.Analytics, RootParamType.Int, "90", "50", "100",
            HelpAz: "İki işçinin hərəkətlərinin bu qədər üst-üstə düşməsi sui-istifadə siqnalıdır."),
        new("BEHAVIOR_PAIR_MIN_SHARED_DAYS", "Cüt davranış — minimum ortaq gün",
            RootParamCategory.Analytics, RootParamType.Int, "10", "1", "365"),
        new("BEHAVIOR_PAIR_SYNC_MINUTES", "Cüt davranış — sinxronluq pəncərəsi (dəq)",
            RootParamCategory.Analytics, RootParamType.Int, "5", "1", "120"),

        // ══════════════════ SİSTEM & LİSENZİYA ══════════════════
        new("LICENSE_DEFAULT_OFFLINE_GRACE_DAYS", "Lisenziya — defolt oflayn möhləti (gün)",
            RootParamCategory.SystemAndLicense, RootParamType.Int, "14", "1", "90",
            HelpAz: "Şəbəkə olmadan proqramın işləməyə davam etdiyi müddət."),
        new("LICENSE_MIN_OFFLINE_GRACE_DAYS", "Lisenziya — minimum oflayn möhləti (gün)",
            RootParamCategory.SystemAndLicense, RootParamType.Int, "7", "1", "90"),
        new("LICENSE_MAX_OFFLINE_GRACE_DAYS", "Lisenziya — maksimum oflayn möhləti (gün)",
            RootParamCategory.SystemAndLicense, RootParamType.Int, "14", "1", "365"),
        new("max_devices_per_tenant", "Maksimum cihaz sayı",
            RootParamCategory.SystemAndLicense, RootParamType.Int, "10", "1", "500",
            HelpAz: "Bu tenant üçün qeydiyyatdan keçə bilən terminal sayı."),

        // ── Avtomatik yeniləmə (blocker #5/#14) ──
        // `AutoUpdateService` bu İKİ açarı oxuyur və hər ikisi olmadan SÜKUTLA dayanır.
        // Kataloqda olmadıqları üçün onları yalnız DB-yə əl ilə SQL yazmaqla qoymaq olardı —
        // yəni imza yoxlaması, SHA-256, downgrade qorunması yazılıb, lakin ~250 sətirlik
        // servis HEÇ VAXT icra olunmurdu.
        new("auto_update_enabled", "Avtomatik yeniləmə aktivdir",
            RootParamCategory.SystemAndLicense, RootParamType.Bool, "false",
            HelpAz: "Söndürülü olduqda proqram yeni versiyanı ARAŞDIRMIR (VDI/kiosk mühitləri "
                  + "üçün). Yandırmaq üçün aşağıdakı tenant kimliyi də doldurulmalıdır."),
        new("auto_update_tenant_id", "Avtomatik yeniləmə — tenant kimliyi",
            RootParamCategory.SystemAndLicense, RootParamType.String, "",
            HelpAz: "Yeniləmə manifestinin hansı şirkət üçün oxunacağını göstərir (UUID). "
                  + "Boş qalsa yoxlama «tenant_id_missing» ilə dayanır."),
        new("auto_update_check_interval_hours", "Avtomatik yeniləmə — yoxlama tezliyi (saat)",
            RootParamCategory.SystemAndLicense, RootParamType.Decimal, "6", "0.25", "168",
            HelpAz: "Ölçülü kanalda işləyən müştəri üçün seyrəkləşdirilə bilər. "
                  + "Söndürmək üçün yuxarıdakı açar istifadə olunur — interval deyil."),

        // ══════════════════ HARDCODED-DAN AZAD EDİLƏNLƏR ══════════════════
        // Hər biri əvvəl `DefaultLimits`-də elan olunmuş, LAKİN heç kim oxumayan açar idi:
        // kod öz sabitini işlədirdi, panel isə həmin parametri ümumiyyətlə göstərmirdi.
        new("POS_MAX_DISCOUNT_PCT_CEILING", "POS — maksimum endirim tavanı (%)",
            RootParamCategory.Advanced, RootParamType.Decimal, "100", "0.01", "100",
            HelpAz: "Satıcıya təyin edilə bilən ƏN YÜKSƏK endirim faizi. Əvvəl praktikada həmişə 100% idi — siyasət tətbiq olunmurdu."),
        new("BENCHMARK_TREND_MONTHS", "Benchmark — trend pəncərəsi (ay)",
            RootParamCategory.Advanced, RootParamType.Int, "6", "1", "36",
            HelpAz: "Mağazalararası müqayisədə neçə aylıq tarixçə götürülür."),
        new("BENCHMARK_OUTLIER_SIGMA_MULTIPLIER", "Benchmark — kənarlaşma həddi (σ)",
            RootParamCategory.Advanced, RootParamType.Decimal, "2.0", "0.5", "5",
            HelpAz: "Neçə standart kənarlaşmadan sonra filial «kənarlaşma» sayılır. Kiçik şəbəkədə 2σ demək olar heç nə tapmır."),
        new("AUDIT_LOG_DEFAULT_PAGE_SIZE", "Audit jurnalı — defolt səhifə ölçüsü",
            RootParamCategory.Advanced, RootParamType.Int, "100", "10", "500"),
        new("AUDIT_LOG_MAX_PAGE_SIZE", "Audit jurnalı — maksimum səhifə ölçüsü",
            RootParamCategory.Advanced, RootParamType.Int, "500", "10", "2000",
            HelpAz: "Bir sorğuda oxunan maksimum sətir sayı — böyük dəyər UI-ni yavaşladır."),
        new("EMAIL_SMTP_TIMEOUT_SECONDS", "E-poçt — SMTP taymautu (saniyə)",
            RootParamCategory.SystemAndLicense, RootParamType.Decimal, "15.0", "3", "120",
            HelpAz: "Poçt serverinin cavabını neçə saniyə gözləyək. Kiçik dəyər yavaş provayderdə xatırlatmanı uğursuz edir; böyük dəyər fon işçisini kilidləyir."),
        new("LICENSE_PAYMENT_REMINDER_OFFSET_DAYS", "Ödəniş xatırlatma cədvəli (gün)",
            RootParamCategory.SystemAndLicense, RootParamType.String, "-7,-3,-1,1,7",
            HelpAz: "Vergüllə ayrılmış günlər: mənfi = ödənişdən ƏVVƏL, müsbət = SONRA. Məsələn «-14,-7,-1» üç dəfə əvvəlcədən xəbərdarlıq deməkdir."),

        new("SUPPORT_FIRST_RESPONSE_SLA_HOURS", "Dəstək — ilk cavab SLA-sı (saat)",
            RootParamCategory.Advanced, RootParamType.Int, "24", "1", "168",
            HelpAz: "Bu müddətdən sonra müraciət «SLA pozuldu» sayılır."),
        new("SUPPORT_RESOLUTION_SLA_HOURS", "Dəstək — həll SLA-sı (saat)",
            RootParamCategory.Advanced, RootParamType.Int, "72", "1", "720"),
        new("SUPPORT_SLA_AT_RISK_RATIO", "Dəstək — «risk altında» nisbəti",
            RootParamCategory.Advanced, RootParamType.Decimal, "0.75", "0.1", "1",
            HelpAz: "SLA-nın bu hissəsi keçəndə müraciət «risk altında» kimi işarələnir."),
        new("EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS", "Sənəd bitməsi — xəbərdarlıq günləri",
            RootParamCategory.Advanced, RootParamType.String, "30,14,7",
            HelpAz: "Vergüllə ayrılmış pillələr. Ekran ən böyük dəyəri pəncərə kimi götürür — ilk xəbərdarlıq ən erkən pillədə görünməlidir."),

        new("PERFORMANCE_REVIEW_KPI_CATALOG", "Performans — KPI kataloqu",
            RootParamCategory.Advanced, RootParamType.String,
            "KEYFIYYET:İş Keyfiyyəti;MEHSULDARLIQ:Məhsuldarlıq;", null, null,
            HelpAz: "Format: KOD:Etiket;KOD2:Etiket2. Kod dəyişsə köhnə qiymətləndirmələr həmin göstərici üzrə oxunmaz qalır."),
        new("CURRENCY_CODE", "Valyuta kodu (ISO-4217)",
            RootParamCategory.Advanced, RootParamType.String, "AZN", null, null,
            HelpAz: "Məbləğlərin yanında görünən üç hərfli kod: AZN, TRY, USD. Dəyişiklik proqram yenidən açılanda tətbiq olunur."),
        new("MAX_UPLOAD_SIZE_BYTES", "Yükləmə — maksimum fayl ölçüsü (bayt)",
            RootParamCategory.Advanced, RootParamType.Int, "5242880", "65536", "67108864",
            HelpAz: "Sübut şəkli və aylıq hesabat faylına aiddir. Çox böyük hədd zəif kanalda yükləməni sonsuzlaşdırır."),
        new("BACKUP_RETENTION_DAYS", "Ehtiyat nüsxə — saxlanma müddəti (gün)",
            RootParamCategory.Advanced, RootParamType.Int, "30", "7", "3650",
            HelpAz: "Bu müddətdən köhnə nüsxələr təmizlənir. Auditin tələb etdiyi minimumdan aşağı salmayın."),
        new("BACKUP_MIN_RETENTION_DAYS", "Ehtiyat nüsxə — saxlanmanın döşəməsi (gün)",
            RootParamCategory.Advanced, RootParamType.Int, "30", "30", "3650",
            HelpAz: "Saxlanma müddəti bundan aşağı yazılsa belə nüsxələr ən azı bu qədər saxlanılır. "
                  + "30-dan aşağı salına bilməz (SPEC). Ən yeni nüsxə isə heç vaxt silinmir."),
        new("BACKUP_DUMP_TIMEOUT_SECONDS", "Ehtiyat nüsxə — vaxt həddi (san)",
            RootParamCategory.Advanced, RootParamType.Int, "3600", "60", "86400",
            HelpAz: "Nüsxə bu müddətdən uzun çəkərsə dayandırılır və uğursuz sayılır; yarımçıq fayl silinir "
                  + "və bildiriş gəlir."),
        new("WORKER_ABSENCE_SCAN_MINUTES", "İşçi — icazəsiz qayıb skanı (dəq)",
            RootParamCategory.Advanced, RootParamType.Int, "60", "5", "1440",
            HelpAz: "Qərar gün sərhədinə bağlıdır; daha tez skan yalnız gecikməni azaldır."),
        new("WORKER_EXCEPTION_SCAN_MINUTES", "İşçi — istisna skanı (dəq)",
            RootParamCategory.Advanced, RootParamType.Int, "15", "5", "1440"),
        new("WORKER_ANNUAL_LEAVE_SCAN_MINUTES", "İşçi — illik məzuniyyət skanı (dəq)",
            RootParamCategory.Advanced, RootParamType.Int, "30", "5", "1440"),
        new("WORKER_LEAVE_ESCALATION_SCAN_MINUTES", "İşçi — qayıdış eskalasiyası (dəq)",
            RootParamCategory.Advanced, RootParamType.Int, "2", "1", "120",
            HelpAz: "Gecikən qayıdış təsdiqi bu tezlikdə yoxlanılır — kiçik dəyər daha cəld reaksiya."),

        // ══════════════════ TEXNİKİ (inteqrasiya, planlayıcı) ══════════════════
        new("NTP_POLL_INTERVAL_SECONDS", "NTP — sorğu intervalı (san)",
            RootParamCategory.Advanced, RootParamType.Int, "300", "30", "86400",
            HelpAz: "Server saatının doğrulanma tezliyi. Cərimə hesablaması buna bağlıdır."),
        new("NTP_QUERY_TIMEOUT_SECONDS", "NTP — sorğu taymautu (san)",
            RootParamCategory.Advanced, RootParamType.Decimal, "3.0", "0.5", "60"),
        new("NTP_MAX_DRIFT_SECONDS", "NTP — maksimum icazəli sürüşmə (san)",
            RootParamCategory.Advanced, RootParamType.Int, "60", "1", "3600",
            HelpAz: "Bundan çox fərq olsa saat «doğrulanmamış» sayılır və vaxt-kritik əməliyyatlar bloklanır."),
        new("NTP_MAX_ROUND_TRIP_SECONDS", "NTP — maksimum gediş-gəliş (san)",
            RootParamCategory.Advanced, RootParamType.Decimal, "2.0", "0.1", "30"),
        new("NTP_SAMPLE_TTL_SECONDS", "NTP — nümunənin etibarlılıq müddəti (san)",
            RootParamCategory.Advanced, RootParamType.Int, "1800", "60", "86400"),
        new("ERP_SYNC_PAGE_SIZE", "1C — səhifə ölçüsü",
            RootParamCategory.Advanced, RootParamType.Int, "500", "10", "10000"),
        new("ERP_SYNC_MAX_PAGES_PER_RUN", "1C — turda maksimum səhifə",
            RootParamCategory.Advanced, RootParamType.Int, "10", "1", "1000"),
        new("ERP_SYNC_MAX_PARALLEL_SERVERS", "1C — paralel server sayı",
            RootParamCategory.Advanced, RootParamType.Int, "4", "1", "32"),
        new("ERP_NAME_MATCH_THRESHOLD", "1C — ad uyğunluq həddi",
            RootParamCategory.Advanced, RootParamType.Decimal, "0.87", "0.5", "1",
            HelpAz: "1C-dəki satıcı adının sistemdəki işçi ilə uyğunlaşma həddi."),
        new("ERP_MATCH_AMBIGUITY_MARGIN", "1C — qeyri-müəyyənlik marjası",
            RootParamCategory.Advanced, RootParamType.Decimal, "0.05", "0", "0.5",
            HelpAz: "İki namizədin fərqi bundan azdırsa uyğunlaşma ŞÜBHƏLİ sayılır və əl ilə həll edilir."),
        new("ERP_REQUEST_TIMEOUT_SECONDS", "1C — sorğu taymautu (san)",
            RootParamCategory.Advanced, RootParamType.Decimal, "30.0", "1", "600"),
        new("DRIVE_MAX_RETRIES", "Google Drive — təkrar cəhd sayı",
            RootParamCategory.Advanced, RootParamType.Int, "3", "0", "10"),
        new("DRIVE_REQUEST_TIMEOUT_SECONDS", "Google Drive — sorğu taymautu (san)",
            RootParamCategory.Advanced, RootParamType.Decimal, "30.0", "1", "600"),
        new("DRIVE_TOKEN_REFRESH_MARGIN_SECONDS", "Google Drive — token yeniləmə marjası (san)",
            RootParamCategory.Advanced, RootParamType.Int, "60", "10", "3600"),
        new("TELEGRAM_REQUEST_TIMEOUT_SECONDS", "Telegram — sorğu taymautu (san)",
            RootParamCategory.Advanced, RootParamType.Int, "15", "1", "300"),
        new("INTER_BRANCH_CHAT_ENABLED", "Filiallar arası danışıq",
            RootParamCategory.Advanced, RootParamType.Bool, "1",
            HelpAz: "Söndürüldükdə YENİ filial danışığı başlamır. MÖVCUD yazışmalar SİLİNMİR "
                  + "və arxivdə oxunmağa açıq qalır — bu açar tarixçəyə toxunmur."),
        new("INTER_BRANCH_ALLOWED_ROLES", "Filiallar arası danışığı kim başlada bilər",
            RootParamCategory.Advanced, RootParamType.Enum, "HAMISI",
            EnumOptionsCsv: "HAMISI,MAĞAZA MÜDİRİ,ADMİN,CEO",
            HelpAz: "Seçilən roldan YUXARI olanlar da başlada bilər. Bu hədd «Dəstəklə "
                  + "əlaqə» icazəsini ƏVƏZ ETMİR, onun üstünə gəlir."),
        new("CHAT_LOG_RETENTION_DAYS", "Söhbət jurnalı — saxlanma müddəti (gün)",
            RootParamCategory.Advanced, RootParamType.Int, "730", "30", "3650",
            HelpAz: "Söhbət Arxivi defolt olaraq bu müddəti göstərir və bundan köhnə "
                  + "yazışmaları «müddəti keçib» kimi nişanlayır. MESAJ SİLİNMİR — arxivdə "
                  + "tarix aralığını genişləndirməklə hamısı oxunur."),
        new("CHAT_NOTIFICATION_SOUND_ENABLED", "Söhbət — yeni mesaj səsi",
            RootParamCategory.Advanced, RootParamType.Bool, "1",
            HelpAz: "Yeni mesaj gələndə sistem bildiriş səsi çalınır. Səs ƏLAVƏDİR — "
                  + "söndürülsə də mesaj ekranda görünür və sayğac artır."),
        new("NOTIFICATION_SOUND_ENABLED", "Bildirişlər — yeni bildiriş səsi",
            RootParamCategory.Advanced, RootParamType.Bool, "1",
            HelpAz: "Zəngə yeni bildiriş düşəndə Windows-un bildiriş səsi çalınır. Səs ƏLAVƏDİR — "
                  + "söndürülsə də bildiriş zəngdə görünür və sayğac artır."),
        new("CHAT_POLL_INTERVAL_SECONDS", "Söhbət — yenilənmə aralığı (san)",
            RootParamCategory.Advanced, RootParamType.Int, "15", "5", "300",
            HelpAz: "Söhbət ekranı yeni mesajları bu aralıqla soruşur. Qısa aralıq daha "
                  + "cəld görünür, lakin hər terminal üçün sorğu sayını artırır."),
        new("TELEGRAM_NOTIFY_MODE", "Telegram — texniki dəstək bildirişi",
            RootParamCategory.Advanced, RootParamType.Enum, "HAMISI",
            EnumOptionsCsv: "HAMISI,YALNIZ TƏCİLİ,DEAKTİV",
            HelpAz: "YALNIZ TELEGRAM-A TƏSİR EDİR. Müraciət hər rejimdə proqramdakı «Texniki "
                  + "Dəstək» bölməsinə düşür — bu parametr mesajı SİLMİR, yalnız telefona "
                  + "bildiriş gedib-getməyəcəyini təyin edir. «DEAKTİV» seçən Root mesajları "
                  + "itirmir, sadəcə onları proqramdan oxuyur."),
        new("UPDATE_DOWNLOAD_TIMEOUT_SECONDS", "Yeniləmə — endirmə taymautu (san)",
            RootParamCategory.Advanced, RootParamType.Decimal, "300.0", "30", "7200"),
        new("SCHEDULER_NIGHTLY_HOUR", "Planlayıcı — gecə işlərinin saatı",
            RootParamCategory.Advanced, RootParamType.Int, "3", "0", "23",
            HelpAz: "Ağır gecə işləri (hesabat, təmizləmə) bu saatda başlayır."),
        new("SCHEDULER_POLL_INTERVAL_MINUTES", "Planlayıcı — yoxlama intervalı (dəq)",
            RootParamCategory.Advanced, RootParamType.Int, "15", "1", "1440"),
        new("SCHEDULER_LEASE_MINUTES", "Planlayıcı — icra kilidi (dəq)",
            RootParamCategory.Advanced, RootParamType.Int, "30", "1", "1440",
            HelpAz: "Eyni işin iki terminalda paralel başlamasının qarşısını alır."),
        new("SCHEDULER_MAX_ATTEMPTS", "Planlayıcı — maksimum təkrar cəhd",
            RootParamCategory.Advanced, RootParamType.Int, "3", "1", "20"),
        new("SHIFT_SWAP_HISTORY_PAGE_SIZE", "Növbə dəyişmə tarixçəsi — səhifə ölçüsü",
            RootParamCategory.Advanced, RootParamType.Int, "50", "10", "500"),
    };

    public static IReadOnlyList<RootParameterDescriptor> All => _all;

    public static IReadOnlyList<RootParameterDescriptor> ByCategory(RootParamCategory cat)
        => _all.FindAll(p => p.Category == cat);

    /// <summary>
    /// Açara görə deskriptor; tanınmasa <c>null</c>.
    /// <para>
    /// İnfrastruktur qatı bunu <c>system_limits.value_type</c> sütununu düzgün doldurmaq
    /// üçün oxuyur (INTEGER / DECIMAL / BOOLEAN / TEXT). Naməlum açar üçün istisna ATILMIR:
    /// kataloqdan silinmiş, lakin DB-də qalmış köhnə sətir yazını bloklamamalıdır.
    /// </para>
    /// </summary>
    public static RootParameterDescriptor? TryFind(string key)
        => _all.Find(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Kataloqdan KƏNARDA idarə olunan açarlar — bunlar Root panelində GÖRÜNMÜR, çünki öz
    /// ekranları var. Qapı testi (<c>RootCatalogMatchesWiredLimitsTests</c>) onları
    /// istisna kimi tanıyır.
    /// <para>
    /// Bu siyahıya açar əlavə etmək ŞÜURLU qərardır: parametr paneldə görünməyəcək, yəni
    /// onu idarə edən başqa bir ekran MÖVCUD olmalıdır. Səbəb hər sətirdə yazılıb.
    /// </para>
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> ManagedElsewhere =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Bu açar yalnız ONBOARD/bootstrap yolunda oxunur — istifadəçi ekranı yoxdur.
            // (Hazırda belə açar yoxdur; siyahı gələcək istisnalar üçün açıq saxlanılır.)
        };

    /// <summary>
    /// <c>ISystemLimits</c> ilə DEYİL, <c>IRootControlService</c> ilə birbaşa MƏTN açarı
    /// kimi oxunan parametrlər.
    ///
    /// <para>
    /// <b>Niyə ayrıca siyahı lazımdır:</b> bunlar <see cref="Policies.SystemLimitKey"/>
    /// enum-unda yoxdur, ona görə <see cref="Policies.SystemLimitUsage.Wired"/> onları
    /// daşıya bilmir. Siyahı olmasaydı, həm qapı testi onları «saxta düymə» sayardı, həm də
    /// ekran istifadəçiyə «bu parametr qoşulmayıb» kimi YANLIŞ xəbərdarlıq göstərərdi.
    /// </para>
    /// <para>
    /// Yeni belə açar əlavə edən kod bu siyahını da yeniləməlidir — hər sətirdə oxuyan
    /// faylın adı yazılır ki, iddia yoxlana bilsin.
    /// </para>
    /// </summary>
    public static readonly IReadOnlySet<string> ReadViaRootControlService =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // DeviceRegistrationUseCase.cs → _root.GetAsync(TenantScope.Root, "max_devices_per_tenant")
            "max_devices_per_tenant",

            // AutoUpdateService.cs → _limits.GetAsync(TenantScope.Root, "auto_update_enabled")
            "auto_update_enabled",
            // AutoUpdateService.cs → _limits.GetAsync(TenantScope.Root, "auto_update_tenant_id")
            "auto_update_tenant_id",
            // AutoUpdateWorker.cs → _limits.GetAsync(TenantScope.Root, "auto_update_check_interval_hours")
            "auto_update_check_interval_hours",
        };

    /// <summary>
    /// Bu açarı kod HƏQİQƏTƏN oxuyurmu — hər iki mexanizm nəzərə alınmaqla.
    /// </summary>
    public static bool IsReadByCode(string key)
        => Policies.SystemLimitUsage.IsWired(key) || ReadViaRootControlService.Contains(key);
}
