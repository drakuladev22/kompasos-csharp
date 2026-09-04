using System.Collections.Generic;

namespace KompasOS.Core.Domain.Fines;

/// <summary>
/// Cərimə mənbəyi — SPEC bölmə 4.
/// <para><see cref="AutoDelay"/> — 3-STEP axınından avtomatik (FASİLƏDƏN gecikmə düsturu).</para>
/// <para><see cref="ManualCamera"/> — Kamera Operatorunun müşahidəsi (foto sübutu MƏCBURİ).</para>
/// <para><see cref="AutoLateArrival"/> — İŞƏ gecikmə (davamiyyət təsdiqindən avtomatik).</para>
/// </summary>
public enum FineSource
{
    AutoDelay = 0,
    ManualCamera = 1,

    /// <summary>
    /// İŞƏ gecikmə cəriməsi — <c>attendance_records.late_minutes</c> üzərindən
    /// <see cref="KompasOS.Core.Domain.Policies.LatenessFinePolicy"/> ilə hesablanır və
    /// davamiyyət sətrinə (<see cref="Fine.AttendanceRecordId"/>) bağlanır.
    /// <para>
    /// <b>Niyə <see cref="AutoDelay"/>-dən AYRI mənbə:</b> ikisi FƏRQLİ hadisələrdir və
    /// fərqli Root dərəcələri ilə idarə olunur (fasilə: <c>DELAY_FINE_*</c>, işə gecikmə:
    /// <c>LATE_ARRIVAL_FINE_*</c>). Eyni mənbə kodu altında birləşdirilsəydi hesabatda
    /// «bu pul niyə kəsildi?» sualı cavabsız qalardı və ikiqat cərimə qapağı (hər mənbənin
    /// ÖZ qismən unikal indeksi var) işləməzdi. DB tərəfdə
    /// <c>kompasos.fine_source</c> enum-unda <c>AUTO_LATE_ARRIVAL</c> dəyəri —
    /// bax <c>installer/migrations/001-late-arrival-fine.sql</c>.
    /// </para>
    /// </summary>
    AutoLateArrival = 2,
}

/// <summary>
/// Cərimənin həyat dövrü. DB-dəki <c>fine_status</c> enum-u ilə eynidir.
/// <para><b>Köhnə <c>ACTIVE</c> dəyəri ÇIXARILIB:</b> yeni modeldə onun mənası
/// <see cref="Published"/> ilə üst-üstə düşürdü — iki sinonim status
/// sorğularda «hansını yoxlamalıyam?» sualı yaradırdı.</para>
/// </summary>
public enum FineStatus
{
    /// <summary>Yaradılıb, LAKIN aylıq icmalda hələ nəşr olunmayıb — işçi görmür.</summary>
    PendingReview = 0,

    /// <summary>Aylıq icmaldan «Bütün Filiallara Göndər» ilə açıldı — işçiyə görünür və 72 saatlıq etiraz pəncərəsi başladı.</summary>
    Published = 1,

    /// <summary>Tam ləğv (etirazın qəbulu, icmalda «Sil», və ya Saga kompensasiyası). Orijinal qeyd silinmir, yalnız statusu dəyişir.</summary>
    Reversed = 2,

    /// <summary>Etirazın qismən qəbulu ilə məbləği azaldıldı. <see cref="Fine.OriginalAmount"/> saxlanılır.</summary>
    Reduced = 3,
}

/// <summary>
/// Cərimə etirazının həyat dövrü. DB-dəki <c>appeal_status</c> ilə eynidir.
/// </summary>
public enum AppealStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,

    /// <summary>72 saatlıq pəncərə cavabsız bağlandı — LAKIN qərar HƏLƏ mümkündür
    /// (bax <c>Appeal.py</c> başlığı, M-6): 72 saat işçinin GÖNDƏRMƏ hüququdur,
    /// HR-ın cavab vermə borcu deyil.</summary>
    Expired = 3,
}

/// <summary>Enum köməkçiləri.</summary>
public static class FineStatusExtensions
{
    /// <summary>Premiya&amp;Cərimə export-una düşə bilən statuslar (bölmə 6).
    /// <see cref="FineStatus.Reduced"/> daxildir — etiraz qismən qəbul olunubsa
    /// işçi azaldılmış məbləği yenə ödəyir.</summary>
    public static readonly IReadOnlySet<FineStatus> Exportable = new HashSet<FineStatus>
    {
        FineStatus.Published,
        FineStatus.Reduced,
    };

    /// <summary>HR qərar verdimi (M-6). <see cref="AppealStatus.Expired"/> BURADA
    /// <c>false</c>-dur: müddətin bitməsi qərar deyil, qərarın gecikməsidir —
    /// məhz bu fərq cərimənin export kilidini saxlayır.</summary>
    public static bool IsDecided(this AppealStatus status)
        => status is AppealStatus.Approved or AppealStatus.Rejected;

    public static bool IsOpen(this AppealStatus status) => status is AppealStatus.Pending;
}
