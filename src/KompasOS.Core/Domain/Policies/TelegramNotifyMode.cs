using System;

namespace KompasOS.Core.Domain.Policies;

/// <summary>
/// <c>TELEGRAM_NOTIFY_MODE</c> Root parametrinin dəyərləri (CHAT-1 Faza 7).
///
/// <para>
/// <b>YALNIZ TELEGRAM-A TƏSİR EDİR.</b> Proqramdakı «Texniki Dəstək» bölməsinə müraciət
/// HƏR rejimdə düşür — bu parametr mesajı SİLMİR, yalnız telefona bildiriş gedib-getməyəcəyini
/// təyin edir. Fərq vacibdir: <see cref="Disabled"/> seçən Root mesajları itirmir, sadəcə
/// onları proqramdan oxuyur.
/// </para>
///
/// <para>
/// <b>Niyə ayrıca tip, sadəcə sətir müqayisəsi deyil:</b> dəyərlər Azərbaycan dilindədir və
/// bazada mətn kimi saxlanılır. Hər çağırış yerində <c>== "YALNIZ TƏCİLİ"</c> yazılsaydı, bir
/// hərflik fərq (məsələn «TECILI») qapını sükutla açardı və heç bir test bunu tutmazdı.
/// </para>
/// </summary>
public enum TelegramNotifyMode
{
    /// <summary>Hər texniki mesaj Telegram-a düşür.</summary>
    All = 0,

    /// <summary>Yalnız işçinin AÇIQ «təcili» işarələdiyi müraciətlər (<c>support_tickets.is_urgent</c>).</summary>
    UrgentOnly = 1,

    /// <summary>Telegram-a heç nə getmir — müraciət yalnız proqram daxilində qalır.</summary>
    Disabled = 2,
}

public static class TelegramNotifyModeExtensions
{
    /// <summary>Bazada saxlanılan mətn qarşılıqları — <c>system_limits.limit_value</c> ilə eyni.</summary>
    public const string AllValue = "HAMISI";
    public const string UrgentOnlyValue = "YALNIZ TƏCİLİ";
    public const string DisabledValue = "DEAKTİV";

    /// <summary>
    /// Mətndən rejim oxuyur.
    ///
    /// <para>
    /// <b>Naməlum dəyər → <see cref="TelegramNotifyMode.All"/>, <see cref="TelegramNotifyMode.Disabled"/> DEYİL.</b>
    /// Səhv yazılmış bir limit sətri bütün bildirişləri sükutla kəsərdi və nasazlıq yalnız
    /// «niyə cavab vermirsiniz?» sualı ilə üzə çıxardı — yəni ən gec və ən bahalı yolla.
    /// Artıq bildiriş göndərmək, çatmayan bildirişdən qat-qat ucuz səhvdir.
    /// </para>
    /// </summary>
    public static TelegramNotifyMode ParseOrAll(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.Length == 0) return TelegramNotifyMode.All;

        if (string.Equals(value, UrgentOnlyValue, StringComparison.OrdinalIgnoreCase))
            return TelegramNotifyMode.UrgentOnly;
        if (string.Equals(value, DisabledValue, StringComparison.OrdinalIgnoreCase))
            return TelegramNotifyMode.Disabled;
        return TelegramNotifyMode.All;
    }

    /// <summary>Bu rejimdə həmin təcililik dərəcəsi Telegram-a çıxırmı.</summary>
    public static bool Allows(this TelegramNotifyMode mode, bool isUrgent) => mode switch
    {
        TelegramNotifyMode.All => true,
        TelegramNotifyMode.UrgentOnly => isUrgent,
        TelegramNotifyMode.Disabled => false,
        _ => true,
    };
}
