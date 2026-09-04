using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Storage;

/// <summary>
/// Saxlama qatının bütün istisnalarının kökü. <see cref="UserMessage"/> ekranda göstərilən
/// Azərbaycanca mətndir (bölmə 9: yeganə interfeys dili) — texniki <see cref="Exception.Message"/>
/// isə jurnal üçündür və istifadəçiyə GÖSTƏRİLMİR.
/// </summary>
public class StorageException : Exception
{
    public StorageException(string message, string? userMessage = null, IReadOnlyDictionary<string, string>? context = null)
        : base(message)
    {
        UserMessage = userMessage ?? "Fayl əməliyyatı tamamlanmadı.";
        Context = context ?? new Dictionary<string, string>();
    }

    public string UserMessage { get; }

    /// <summary>Struktur jurnal üçün əlavə sahələr (HTTP statusu, bağlantı ID-si və s.).
    /// <b>Sirr yazılmır</b> — token/parol heç vaxt bura düşmür.</summary>
    public IReadOnlyDictionary<string, string> Context { get; }
}

/// <summary>Drive API çağırışı uğursuz oldu — MÜVƏQQƏTİ nasazlıq, təkrar cəhdlə keçir.</summary>
public class DriveApiException : StorageException
{
    public DriveApiException(string message, string? userMessage = null, IReadOnlyDictionary<string, string>? context = null)
        : base(message, userMessage ?? "Google Drive ilə əlaqə alınmadı — bir azdan yenidən cəhd ediləcək.", context)
    {
    }

    /// <summary>Cavabın HTTP statusu (varsa) — <c>404</c> kimi «məqsədə çatılıb» hallarını
    /// ayırd etmək üçün.</summary>
    public int? StatusCode { get; init; }
}

/// <summary>Hesabda yer qalmayıb. Cərimə yaradılması BLOKLANMIR — element növbədə gözləyir.</summary>
public sealed class DriveQuotaExceededException : DriveApiException
{
    public DriveQuotaExceededException(string message, IReadOnlyDictionary<string, string>? context = null)
        : base(message, "Google Drive hesabında yer qalmayıb — administratorla əlaqə saxlayın.", context)
    {
    }
}

/// <summary>
/// İstifadəçi Google-da razılığı GERİ ALIB — refresh token artıq işləmir.
/// <para>
/// <b>Niyə ayrıca istisna:</b> adi <see cref="DriveApiException"/> «şəbəkə problemi» deməkdir və
/// ona qarşı düzgün reaksiya GÖZLƏYİB yenidən cəhd etməkdir. Razılıq ləğvi isə heç vaxt öz-özünə
/// keçmir — administrator hesabı YENİDƏN qoşmalıdır. İkisini birləşdirsək sistem əbədi «bir azdan
/// yenə cəhd edərəm» vəziyyətində qalar və ekran hələ də «Aktiv» göstərərdi.
/// </para>
/// </summary>
public sealed class DriveConsentRevokedException : DriveApiException
{
    /// <summary>Google OAuth token endpoint-inin razılıq-ləğvi kodu (RFC 6749 §5.2).
    /// Kod cavabın GÖVDƏSİNDƏDİR, status kodunda yox — Google onu HTTP 400 ilə qaytarır.</summary>
    public const string OAuthRevokedErrorCode = "invalid_grant";

    public DriveConsentRevokedException(string message, IReadOnlyDictionary<string, string>? context = null)
        : base(
            message,
            "Google Drive icazəsi ləğv edilib — Ayarlar → Drive Bağlantısı bölməsindən hesabı yenidən qoşun.",
            context)
    {
    }
}

/// <summary>Tenant-da aktiv Drive bağlantısı yoxdur.</summary>
public sealed class NoActiveDriveConnectionException : StorageException
{
    public NoActiveDriveConnectionException(IReadOnlyDictionary<string, string>? context = null)
        : base(
            "Aktiv Drive bağlantısı yoxdur",
            "Cərimə şəkilləri üçün Google Drive hesabı qoşulmayıb — administrator Ayarlar → Drive Bağlantısı bölməsindən qoşmalıdır.",
            context)
    {
    }
}

/// <summary>
/// Fayl sübut ola bilməz (ölçü/uzantı/imza) — <b>TƏKRAR CƏHD NƏTİCƏNİ DƏYİŞMƏZ</b>.
/// <para>
/// <b>Niyə ayrıca sinif:</b> <see cref="StorageException"/>-un digər törəmələri MÜVƏQQƏTİdir —
/// şəbəkə qayıdanda və ya admin yeni hesab qoşanda eyni bayt uğurla yüklənir. Ölçü/uzantı/imza
/// pozuntusu isə heç vaxt düzəlmir; onu adi nasazlıqla eyni yola salmaq sonsuz retry dövrəsi
/// yaradır (bax <c>SqliteEvidenceUploadQueue.MarkRejectedAsync</c>).
/// </para>
/// </summary>
public sealed class EvidenceValidationException : StorageException
{
    public EvidenceValidationException(string message, string? userMessage = null, IReadOnlyDictionary<string, string>? context = null)
        : base(message, userMessage ?? "Seçilmiş fayl qəbul edilmir.", context)
    {
    }
}

/// <summary>
/// Google razılıq (OAuth consent) axını tamamlanmadı — istifadəçi rədd etdi, vaxt bitdi və ya
/// <c>state</c> uyğun gəlmədi.
/// </summary>
public sealed class DriveOAuthFlowException : StorageException
{
    public DriveOAuthFlowException(string message, string? userMessage = null, IReadOnlyDictionary<string, string>? context = null)
        : base(message, userMessage ?? "Google hesabı qoşula bilmədi.", context)
    {
    }
}
