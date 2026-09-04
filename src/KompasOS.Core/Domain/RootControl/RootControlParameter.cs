using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.RootControl;

/// <summary>
/// SPEC Faza 6 (yenilənmiş prompt) — Root panelindən idarə olunan ~25 parametr.
/// Bütün digər 200+ texniki parametr kodda sabit qalır (thread sayı, timeout, batch).
/// </summary>
public enum RootParamCategory
{
    TimeAndAccess = 0,
    Fines = 1,
    FaceRecognition = 2,
    SystemAndLicense = 3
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
    JsonArray = 7
}

public sealed record RootParameterDescriptor(
    string Key,
    string TitleAz,
    RootParamCategory Category,
    RootParamType Type,
    string DefaultRaw,
    string? MinValue = null,
    string? MaxValue = null,
    string? EnumOptionsCsv = null);

public static class RootControlCatalog
{
    private static readonly List<RootParameterDescriptor> _all = new()
    {
        // Vaxt & Giriş
        new("late_arrival_threshold_minutes", "Gec-gəlmə həddi (dəq)", RootParamCategory.TimeAndAccess, RootParamType.Int, "10", "0", "120"),
        new("pin_max_attempts", "PIN kilidlənmə cəhd sayı", RootParamCategory.TimeAndAccess, RootParamType.Int, "5", "3", "20"),
        new("pin_lockout_duration_minutes", "PIN kilid müddəti (dəq)", RootParamCategory.TimeAndAccess, RootParamType.Int, "15", "1", "180"),
        new("shift_start_time", "Şift başlama saatı", RootParamCategory.TimeAndAccess, RootParamType.Time, "09:00"),
        new("shift_end_time", "Şift bitmə saatı", RootParamCategory.TimeAndAccess, RootParamType.Time, "18:00"),
        new("lunch_break_minutes", "Nahar fasiləsi (dəq)", RootParamCategory.TimeAndAccess, RootParamType.Int, "60", "0", "180"),
        new("tea_break_minutes", "Çay fasiləsi (dəq)", RootParamCategory.TimeAndAccess, RootParamType.Int, "15", "0", "60"),
        new("shift_auto_close_hours", "Unudulmuş şift avto-bağlanma (saat)", RootParamCategory.TimeAndAccess, RootParamType.Int, "24", "1", "72"),

        // ── Cərimə ───────────────────────────────────────────────────────────
        // DİQQƏT: burada YALNIZ kodun HƏQİQƏTƏN oxuduğu açarlar olmalıdır.
        // Əvvəl bu bölmədə `late_fine_percentage`, `max_monthly_fine_percentage` və
        // `auto_fine_triggers` vardı — Root onları dəyişir, `system_limits`-ə yazılır,
        // amma HEÇ BİR KOD oxumurdu (yoxlanılıb: 0 istifadə). Yəni operator cəriməni
        // konfiqurasiya etdiyini düşünür, praktikada heç nə baş vermirdi. Silindilər.
        //
        // İki gecikmə növü AYRICA idarə olunur — hər biri dərəcə + hadisə tavanı ilə.
        // Dərəcə 0 = həmin növ SÖNDÜRÜLÜB (BR-002: təyin edilməmiş dərəcə ilə avtomatik
        // pul kəsmək hüquqi riskdir). Bax `LatenessFinePolicy`.

        // 1) Fasilədən gecikmə — işçi icazə alıb çıxır, vaxtında qayıtmır.
        new("DELAY_FINE_RATE_PER_MINUTE", "Fasilədən gecikmə — dəqiqə dəyəri (AZN)",
            RootParamCategory.Fines, RootParamType.Decimal, "0.00", "0", "100"),
        new("DELAY_FINE_MAX_PER_INCIDENT", "Fasilədən gecikmə — hadisə üzrə tavan (AZN, 0 = tavansız)",
            RootParamCategory.Fines, RootParamType.Decimal, "0.00", "0", "10000"),

        // 2) İşə gecikmə — növbənin başlanğıcına gecikmə (LATE_TOLERANCE_MINUTES güzəştindən sonra).
        new("LATE_ARRIVAL_FINE_RATE_PER_MINUTE", "İşə gecikmə — dəqiqə dəyəri (AZN)",
            RootParamCategory.Fines, RootParamType.Decimal, "0.00", "0", "100"),
        new("LATE_ARRIVAL_FINE_MAX_PER_INCIDENT", "İşə gecikmə — hadisə üzrə tavan (AZN, 0 = tavansız)",
            RootParamCategory.Fines, RootParamType.Decimal, "0.00", "0", "10000"),

        // Güzəşt: bu dəqiqələr gecikmə sayılmır (hər iki növ üçün ayrı mexanizm —
        // işə gecikmədə tolerantlıq, fasilədə isə icazənin öz `allowance`-ı).
        new("LATE_TOLERANCE_MINUTES", "İşə gecikmə güzəşti (dəq)",
            RootParamCategory.Fines, RootParamType.Int, "15", "0", "120"),

        // Etiraz pəncərəsi — cərimə dərc olunandan sonra işçinin etiraz müddəti.
        new("FINE_APPEAL_WINDOW_HOURS", "Cərimə etiraz pəncərəsi (saat)",
            RootParamCategory.Fines, RootParamType.Int, "72", "24", "336"),

        // Sahibkar payı — cərimə məbləğinin NECƏ BÖLÜNDÜYÜ. Yuxarıdakı dərəcələrdən
        // FƏRQLİ olaraq bu parametr heç bir pul kəsintisini artırmır/azaltmır: işçidən
        // tutulan yekun məbləğ (G sütunu) dəyişməz qalır, yalnız «Premiya və Cərimə»
        // hesabatına üç sütun (pay %, pay məbləği, qalıq) əlavə olunur.
        // Bax `FineSharePolicy`. 0 = bölgü göstərilmir.
        new("FINE_OWNER_SHARE_PERCENT", "Cərimədən sahibkar payı (%, hesabatda göstərilir)",
            RootParamCategory.Fines, RootParamType.Decimal, "0", "0", "100"),

        // Üz-tanıma
        new("face_quality_threshold", "Doğrulama keyfiyyət həddi", RootParamCategory.FaceRecognition, RootParamType.Decimal, "0.60", "0.30", "0.95"),
        new("face_daily_fail_limit", "Gündəlik uğursuz cəhd limiti", RootParamCategory.FaceRecognition, RootParamType.Int, "5", "1", "20"),
        new("face_data_retention_days", "Üz datası saxlama müddəti (GDPR, gün)", RootParamCategory.FaceRecognition, RootParamType.Int, "365", "30", "1825"),

        // Sistem & Lisenziya
        new("sales_points_enabled", "Satış xalı sistemi", RootParamCategory.SystemAndLicense, RootParamType.Bool, "true"),
        new("google_drive_enabled", "Google Drive bağlantısı", RootParamCategory.SystemAndLicense, RootParamType.Bool, "false"),
        new("telegram_notifications_enabled", "Telegram bildirişləri", RootParamCategory.SystemAndLicense, RootParamType.Bool, "false"),
        new("telegram_bot_token", "Telegram bot token", RootParamCategory.SystemAndLicense, RootParamType.String, ""),
        new("telegram_chat_id", "Telegram chat ID", RootParamCategory.SystemAndLicense, RootParamType.String, ""),
        new("one_c_connector_type", "1C connector tipi", RootParamCategory.SystemAndLicense, RootParamType.Enum, "None", EnumOptionsCsv: "None,Http,Com,File"),
        new("one_c_sync_interval_minutes", "1C sinxron interval (dəq)", RootParamCategory.SystemAndLicense, RootParamType.Int, "30", "5", "1440"),
        new("max_devices_per_tenant", "Tenant üzrə max cihaz sayı", RootParamCategory.SystemAndLicense, RootParamType.Int, "10", "1", "500"),
        new("subscription_start_date", "Abunə başlama tarixi", RootParamCategory.SystemAndLicense, RootParamType.Date, ""),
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
        => _all.Find(p => string.Equals(p.Key, key, System.StringComparison.OrdinalIgnoreCase));
}
