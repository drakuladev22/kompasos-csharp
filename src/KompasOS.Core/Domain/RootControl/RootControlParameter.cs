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

        // Cərimə
        new("late_fine_percentage", "Gecikmə cərimə faizi (maaşdan %)", RootParamCategory.Fines, RootParamType.Decimal, "0.5", "0", "10"),
        new("max_monthly_fine_percentage", "Aylıq max cərimə həddi (%)", RootParamCategory.Fines, RootParamType.Decimal, "15", "0", "100"),
        new("auto_fine_triggers", "Avto-cərimə pozuntuları (JSON)", RootParamCategory.Fines, RootParamType.JsonArray, "[\"late\",\"no_face\"]"),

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
}
