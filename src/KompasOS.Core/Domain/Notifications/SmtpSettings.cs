using System;

namespace KompasOS.Core.Domain.Notifications;

/// <summary>
/// #31 — e-poçt göndərişi üçün SMTP quraşdırması.
///
/// <para>
/// <b>Niyə e-poçt lazımdır (Telegram varkən):</b> Telegram kanalı SAHİBKARIN öz qrupudur —
/// bildiriş oraya düşür. Ödəniş xatırlatmasının ünvanı isə MÜŞTƏRİNİN əlaqə e-poçtudur
/// (<c>license_tenants.company_contact_email</c>). <see cref="Reminders.ReminderMessage"/>
/// həmin ünvanı daşıyırdı, lakin onu istifadə edən heç bir göndərici yox idi: yəni «xatırlatma
/// göndərildi» sətri müştəriyə HEÇ NƏ çatmadığı halda yazılırdı.
/// </para>
///
/// <para>
/// <b>Parol burada YOXDUR — bu QƏSDƏNdir.</b> Domen obyekti yalnız «quraşdırılıbmı» faktını
/// (<see cref="PasswordConfigured"/>) daşıyır; şifrəli parol yalnız Infrastructure qatında,
/// göndəriş anında deşifrə olunur. Parolu domenə çıxarsaydıq o, ViewModel-ə, oradan da
/// ekran/gorüntü ağacına və diaqnostik dump-a düşərdi (CLAUDE.md §5).
/// </para>
/// </summary>
public sealed record SmtpSettings(
    Guid TenantId,
    string Host,
    int Port,
    bool UseStartTls,
    string FromAddress,
    string? FromName,
    string? Username,
    bool PasswordConfigured,
    bool IsActive,
    Guid? UpdatedBy,
    DateTimeOffset? UpdatedAt)
{
    /// <summary>
    /// Şifrələnmiş kanalın standart portu. <b>Root parametri DEYİL</b>: bu, protokolun
    /// özünün rəqəmidir (RFC 6409 submission) — Root onu dəyişsəydi, dəyişən ayar deyil,
    /// SƏHV konfiqurasiya olardı. İstifadəçi öz provayderinin portunu ekranda yazır.
    /// </summary>
    public const int DefaultSubmissionPort = 587;

    /// <summary>
    /// Konfiqurasiya göndərişə hazırdırmı. <b>Aktivlik AYRI bayraqdır:</b> operator ayarı
    /// saxlayıb müvəqqəti söndürə bilməlidir — silmək tək alternativ olsaydı, parolu hər
    /// dəfə yenidən yazmaq lazım gələrdi.
    /// </summary>
    public bool IsUsable =>
        IsActive
        && !string.IsNullOrWhiteSpace(Host)
        && Port is > 0 and <= 65535
        && !string.IsNullOrWhiteSpace(FromAddress);

    /// <summary>Göndərən sahəsinin göstərilən forması — ad yoxdursa yalnız ünvan.</summary>
    public string DisplayFrom =>
        string.IsNullOrWhiteSpace(FromName) ? FromAddress : $"{FromName} <{FromAddress}>";
}
