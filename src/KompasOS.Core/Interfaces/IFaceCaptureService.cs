using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// FAZA 6 / Y-10 — kamera + model qatının Core-a baxan üzü.
/// <para>
/// Domen ONNX-ə, kameraya və ya <c>System.Drawing</c>-ə bağlanmır: use case yalnız
/// «etalon vektor gətir» deyir, kadr sayı / liveness həddi / keyfiyyət süzgəci isə
/// Infrastructure adapterindədir.
/// </para>
/// </summary>
public interface IFaceCaptureService
{
    /// <summary>Kamera və modellər hazırdırmı. <c>false</c> olanda qeydiyyat CƏHD ETMİR.</summary>
    bool IsReady { get; }

    /// <summary>
    /// Qeydiyyat üçün etalon vektoru topla.
    /// <para>
    /// Uğursuzluq <see cref="FaceCaptureResult.Embedding"/> = <c>null</c> ilə bildirilir və
    /// SƏBƏB daşınır — «alınmadı» mesajı operatoru kameranı yoxlamağa göndərir, halbuki
    /// problem işıqlandırma və ya liveness ola bilər.
    /// </para>
    /// </summary>
    Task<FaceCaptureResult> CaptureEnrollmentAsync(Guid employeeId, CancellationToken ct = default);
}

/// <summary>
/// Kadr toplama nəticəsi.
/// </summary>
/// <param name="Embedding">Etalon vektor; <c>null</c> = alınmadı.</param>
/// <param name="FailureCode">Maşın oxuyan səbəb (audit sətrində).</param>
/// <param name="FailureMessage">Operatora göstərilən izah.</param>
/// <param name="LivenessScore">Anti-spoofing balı — diaqnostika üçün.</param>
/// <param name="Snapshot">
/// Vektorun çıxarıldığı kadr — OPERATORUN GÖRMƏSİ ÜÇÜN.
///
/// <para>
/// <b>Niyə port bunu qaytarmalıdır:</b> əvvəl nəticə yalnız ədədi vektor idi, yəni
/// qeydiyyatı aparan adam KİMİN üzünün yazıldığını heç vaxt görmürdü. Kamera açılır,
/// beş kadr götürülür və ekranda sadəcə «tamamlandı» yazılırdı. Səhv işçi seçilsəydi
/// və ya kadra başqası düşsəydi, bu, yalnız aylar sonra — həmin adam giriş edə
/// bilməyəndə — üzə çıxardı. Vektor geri qaytarıla bilməz, ona görə yoxlama
/// YAZIDAN ƏVVƏL olmalıdır.
/// </para>
///
/// <para>
/// <c>null</c> ola bilər: uğursuz toplamada kadr yoxdur, köhnə adapterlər isə onu
/// doldurmaya bilər. Ekran bu halda yalnız mətn göstərir — sükutla boş şəkil yox.
/// </para>
/// </param>
public sealed record FaceCaptureResult(
    float[]? Embedding,
    string? FailureCode = null,
    string? FailureMessage = null,
    double LivenessScore = 0,
    FaceSnapshot? Snapshot = null);

/// <summary>
/// Kamera kadrının xam təsviri — <b>BGRA8</b>, sətir uzunluğu <c>Width * 4</c>.
///
/// <para>
/// <b>Niyə xam piksel, JPEG deyil:</b> Core-da şəkil kodlayıcı yoxdur və olmamalıdır
/// (BCL-dən kənar asılılıq). Kodlaşdırma təqdimat qatının işidir; WPF onsuz da BGRA8-i
/// birbaşa <c>BitmapSource</c>-a çevirir, yəni aradakı kodlama həm lazımsız, həm itkili
/// olardı.
/// </para>
/// </summary>
public sealed record FaceSnapshot(int Width, int Height, byte[] Bgra);

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatının YAZI portu.
/// <para>
/// <b>Etalon vektor ŞİFRƏLƏNMİŞ saxlanılır</b> (AES-256-GCM, <c>employees.face_embedding</c>
/// text sütunu). Şifrələmə adapterin işidir — açar Core-a heç vaxt daxil olmur.
/// </para>
/// <para>
/// <b>Default impl <see cref="NotSupportedException"/> atır, sükutla uğur QAYTARMIR:</b>
/// yazmayan adapter «qeydiyyat alındı» deyib heç nə saxlamasaydı, admin işi bitmiş sayar
/// və işçi növbəti girişdə yenə qeydiyyatsız görünərdi.
/// </para>
/// </summary>
public interface IFaceEnrollmentWriter
{
    Task SaveAsync(
        TenantScope scope, Guid employeeId, float[] embedding, DateTimeOffset enrolledAt,
        CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IFaceEnrollmentWriter.SaveAsync` portunu implement etmir — " +
            "üz qeydiyyatı SAXLANILA bilmir. Sükutla uğur qaytarılmır: admin işi bitmiş sayardı.");

    /// <summary>Qeydiyyat tarixi; <c>null</c> = qeydiyyat YOXDUR.</summary>
    Task<DateTimeOffset?> GetEnrolledAtAsync(
        TenantScope scope, Guid employeeId, CancellationToken ct = default)
        => throw new NotSupportedException(
            $"{GetType().Name} `IFaceEnrollmentWriter.GetEnrolledAtAsync` portunu implement etmir.");
}
