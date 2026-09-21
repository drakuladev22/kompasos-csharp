using System;
using System.Collections.Generic;

namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Bir <see cref="Permission"/> flag-inin tam tərifi — canlı
/// <c>kompasos.permission_flags</c> cədvəlinin əksi.
///
/// <para>
/// <b>NİYƏ ÜÇ AYRI XASSƏ (K-05 düzəlişi):</b> əvvəl burada TƏK bir <c>IsCameraOnly</c>
/// bayrağı vardı və o, ÜÇ FƏRQLİ qaydanın işini görürdü. Nəticədə iki flag-in mənası
/// TAM TƏRSİNƏ düşmüşdü:
/// <list type="bullet">
/// <item><c>can_publish_fines</c> — bazada <c>excludes_camera_role = true</c> (kamera rolu
///   onu HEÇ VAXT daşıya bilməz), C#-da isə «camera-only» işarələnmişdi. Yəni cəriməni
///   YARADAN operator onu ÖZÜ nəşr edə bilirdi — SEC-001 vəzifə ayrılığının çöküşü.</item>
/// <item><c>can_resolve_sync_conflicts</c> — eyni səhv; üstəlik defolt rolu
///   <c>CameraOperator</c> idi, halbuki bazada bu flag məhz kamera rolundan QADAĞANdır
///   və canlı <c>position_permissions</c>-da 16 admin vəzifəsinə verilib.</item>
/// </list>
/// </para>
///
/// <para>
/// Xassələrin mənası (canlı sxem sütunları ilə birbaşa uyğun):
/// <list type="table">
/// <item><term><see cref="IsAntiFraud"/></term><description><c>is_anti_fraud</c> —
///   mağaza-pilləli rollara (Mağaza Meneceri, Satıcı) HEÇ VAXT verilmir.</description></item>
/// <item><term><see cref="IsCameraOnly"/></term><description><c>is_camera_only</c> —
///   ƏLAVƏ OLARAQ yalnız kamera-tipli rollarda ola bilər.</description></item>
/// <item><term><see cref="ExcludesCameraRole"/></term><description><c>excludes_camera_role</c> —
///   <see cref="IsCameraOnly"/>-nin ƏKSİ: kamera-tipli rola heç vaxt verilmir.</description></item>
/// </list>
/// </para>
/// </summary>
public sealed record PermissionDescriptor(
    Permission Permission,
    string DbKey,
    string DescriptionAz,
    HardlockLevel Hardlock,
    IReadOnlySet<SystemRole> DefaultRoles,
    bool IsAntiFraud = false,
    bool IsCameraOnly = false,
    bool ExcludesCameraRole = false)
{
    /// <summary>
    /// Tərifin özü-özü ilə ziddiyyətli olmadığını yoxlayır.
    /// <para>
    /// <b>Niyə ayrıca metod, konstruktorda deyil:</b> kataloq <c>static readonly</c>
    /// massivdir; konstruktorda atılan istisna <c>TypeInitializationException</c>-a
    /// bükülür və əsl səbəb gizlənir. <see cref="PermissionCatalog"/> bunu massiv
    /// qurulandan sonra AÇIQ çağırır və oxunaqlı mesaj verir.
    /// </para>
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(DbKey) || !DbKey.StartsWith("can_", StringComparison.Ordinal))
            throw new InvalidOperationException($"Flag kodu 'can_' ilə başlamalıdır: «{DbKey}».");

        // Python `PermissionFlag.__post_init__` ilə eyni üç invariant.
        if (IsCameraOnly && !IsAntiFraud)
            throw new InvalidOperationException(
                $"{DbKey}: `IsCameraOnly` yalnız anti-fraud flag-lərdə mənalıdır (SEC-001).");

        if (ExcludesCameraRole && !IsAntiFraud)
            throw new InvalidOperationException(
                $"{DbKey}: `ExcludesCameraRole` yalnız anti-fraud flag-lərdə mənalıdır.");

        // Hər ikisi eyni anda olsaydı flag HEÇ BİR rola verilə bilməzdi — sükutla ölü flag.
        if (IsCameraOnly && ExcludesCameraRole)
            throw new InvalidOperationException(
                $"{DbKey}: `IsCameraOnly` və `ExcludesCameraRole` eyni anda ola bilməz — " +
                "flag heç bir rola verilə bilməzdi.");

        // Defolt rol dəsti flag-in öz qaydasını pozmamalıdır: əks halda sistem
        // «qanunsuz» vəziyyətdə seed olunar və qayda ilk gündən pozulmuş sayılar.
        foreach (var role in DefaultRoles)
        {
            if (IsAntiFraud && role.IsStoreTier())
                throw new InvalidOperationException(
                    $"{DbKey}: anti-fraud flag «{role}» (mağaza-pilləli) rola defolt verilə bilməz.");

            if (ExcludesCameraRole && role.IsCameraType())
                throw new InvalidOperationException(
                    $"{DbKey}: bu flag kamera-tipli «{role}» rolundan QADAĞANdır, defolt verilə bilməz.");

            // ROOT İSTİSNASI — `PermissionGuard`-ın 3-cü qaydası ilə EYNİ sərhəd.
            //
            // Bu özünü-yoxlama qaydanın ÜÇÜNCÜ nüsxəsidir (digər ikisi: `PermissionGuard`
            // və DB-dəki `enforce_anti_fraud_segregation`). Sahibin qərarı ilə sistem
            // sahibi bu flag-ləri daşıyır — əks halda üç ekran («Cərimə ver», «Qayıdış
            // Təsdiqi», «Gəliş Təsdiq Növbəsi») ona bağlı qalırdı. Üçü də eyni anda
            // dəyişməlidir, yoxsa kataloq öz defoltunu «qanunsuz» sayıb proqramı
            // açılışda dayandırır — məhz bu istisna yazılana qədər belə oldu.
            if (IsCameraOnly && !role.IsCameraType() && role != SystemRole.Root)
                throw new InvalidOperationException(
                    $"{DbKey}: bu flag yalnız kamera-tipli rolda (və Root-da) ola bilər, "
                    + $"«{role}» isə heç biri deyil.");
        }
    }
}
