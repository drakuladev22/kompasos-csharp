using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace KompasOS.UI.Services;

/// <summary>
/// <c>employees.profile_photo_url</c> sətrini ekrana veriləcək şəklə çevirir.
///
/// <para>
/// <b>Nə sınmışdı (istifadəçi bildirdi, 2026-09-21).</b> Şəkil bazada VAR idi, lakin
/// proqramda heç yerdə görünmürdü. Səbəb: profil ekranı sütunu <c>PhotoUrl</c> sətrinə
/// oxuyurdu, şəklə ÇEVİRMƏ isə yalnız istifadəçi fayl seçəndə baş verirdi. Yəni şəkil
/// yalnız YÜKLƏNDİYİ sessiyada görünürdü; proqram yenidən açılanda sətir yerində qalır,
/// ekranda isə boş ikon olurdu — nə xəta, nə jurnal sətri.
/// </para>
///
/// <para>
/// <b>Niyə ortaq yer:</b> eyni sətri indi İKİ yer göstərir — profil kartı və header-in
/// avatarı. Çevirmə hər birində ayrı yazılsaydı, biri düzələndə digəri sükutla köhnə
/// qalardı (məhz bu qüsurun özü belə yaranmışdı).
/// </para>
///
/// <para>
/// <b>Yalnız <c>data:</c> URI dəstəklənir</b> — çünki yazan tərəf yalnız onu yaradır
/// (<see cref="KompasOS.UI.ViewModels.Profile.EmployeeProfileViewModel"/>-də səbəbi
/// izah olunub: yükləmə qatı yoxdur, şəkil sətrin ÖZÜNDƏ saxlanılır). Uzaq URL gəlsə
/// <c>null</c> qayıdır və avatar initials-ə düşür: səhv şəkil göstərməkdənsə hərf
/// göstərmək düzgündür.
/// </para>
/// </summary>
public static class ProfilePhotoImage
{
    private const string DataPrefix = "data:";
    private const string Base64Marker = ";base64,";

    /// <summary>
    /// Saxlanılmış dəyəri dondurulmuş şəklə çevirir. Dəyər boşdursa, <c>data:</c> URI
    /// deyilsə və ya şəkil xarabdırsa <c>null</c> qaytarır — İSTİSNA ATMIR, çünki avatar
    /// ikinci dərəcəli məlumatdır və onun ucbatından ekran açılmamazlıq edə bilməz.
    /// </summary>
    public static BitmapImage? TryDecode(string? storedValue)
    {
        if (string.IsNullOrWhiteSpace(storedValue)) return null;

        var value = storedValue.Trim();
        if (!value.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase)) return null;

        var marker = value.IndexOf(Base64Marker, StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return null;

        try
        {
            var bytes = Convert.FromBase64String(value[(marker + Base64Marker.Length)..]);
            if (bytes.Length == 0) return null;

            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            // OnLoad: axın `using`-dən çıxandan sonra da şəkil oxunaqlı qalsın.
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            // Freeze: şəkil arxa fon axınında oxunub UI axınına ötürülür.
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception)
        {
            // `FormatException` (xarab base64), `NotSupportedException` (tanınmayan format),
            // `IOException` — hamısının nəticəsi eynidir: şəkil yoxdur, initials qalır.
            // Geniş tutmaq burada yerindədir, çünki mənbə istifadəçi faylıdır və hansı
            // dekoderin hansı istisnanı atacağı platformadan asılıdır.
            return null;
        }
    }
}
