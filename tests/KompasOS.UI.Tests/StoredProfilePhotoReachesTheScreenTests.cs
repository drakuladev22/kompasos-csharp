using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// SAXLANILMIŞ PROFİL ŞƏKLİ EKRANA ÇATIR.
///
/// <para>
/// <b>Nə sınmışdı (istifadəçi bildirdi, 2026-09-21).</b> Şəkil bazada VAR idi
/// (<c>employees.profile_photo_url</c> — base64 <c>data:</c> URI), proqramda isə heç
/// yerdə görünmürdü. İki ayrı qüsur eyni kökdən gəlirdi:
/// </para>
///
/// <list type="number">
///   <item>profil kartı sütunu yalnız SƏTİR kimi oxuyurdu, şəklə çevirmə isə yalnız
///         istifadəçi fayl seçəndə baş verirdi — yəni şəkil yalnız yükləndiyi sessiyada
///         görünürdü;</item>
///   <item>header-in avatarı şəkil dəstəkləyirdi, lakin ona heç kim şəkil ötürmürdü.</item>
/// </list>
///
/// <para>
/// Hər ikisi SÜKUTLUDUR: hərflər düzgün göründüyü üçün avatar işlək sanılır. Ona görə
/// qapı həm çevirmənin ÖZÜNÜ, həm də hər iki istehlakçının qoşqusunu yoxlayır.
/// </para>
/// </summary>
public class StoredProfilePhotoReachesTheScreenTests
{
    /// <summary>
    /// 1×1 piksel PNG, base64. Şəklin MƏZMUNU əhəmiyyətsizdir — dekoderin xam baytları
    /// həqiqətən şəklə çevirdiyini sübut etmək üçün kifayətdir.
    /// </summary>
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    [Fact]
    public void A_stored_data_uri_becomes_a_real_image()
    {
        var image = ProfilePhotoImage.TryDecode("data:image/png;base64," + OnePixelPng);

        Assert.NotNull(image);
        Assert.True(image!.PixelWidth > 0, "Şəkil dekod olundu, amma ölçüsü sıfırdır.");
        // Dondurulmuş olmalıdır: şəkil fon axınında oxunub UI axınına ötürülür.
        Assert.True(image.IsFrozen, "Şəkil dondurulmayıb — fon axınından UI-yə keçə bilməz.");
    }

    [Theory]
    // Boş sətir «şəkil yoxdur» deməkdir — bu, xəta deyil, adi haldır.
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    // Xarab base64 və tanınmayan format İSTİSNA ATMAMALIDIR: avatar ikinci dərəcəli
    // məlumatdır, onun ucbatından ekran açılmamazlıq edə bilməz.
    [InlineData("data:image/png;base64,@@@@bu-base64-deyil@@@@")]
    [InlineData("data:image/png;base64,")]
    // Uzaq URL dəstəklənmir (yazan tərəf yalnız `data:` yaradır) — hərflərə düşməlidir.
    [InlineData("https://example.invalid/photo.png")]
    public void A_missing_or_broken_value_falls_back_to_initials_without_throwing(string? stored)
        => Assert.Null(ProfilePhotoImage.TryDecode(stored));

    /// <summary>
    /// Profil kartı: sütun dəyişəndə ön-baxış da dəyişməlidir. Bağlantı
    /// <c>OnPhotoUrlChanged</c> vasitəsilədir — o silinsə şəkil yenidən yalnız
    /// «bu sessiyada seçilmiş» halda görünərdi.
    /// </summary>
    [Fact]
    public void The_profile_card_decodes_the_column_it_loads()
    {
        var source = Read(Path.Combine(UiRoot(), "ViewModels", "Profile", "EmployeeProfileViewModel.cs"));

        Assert.Contains("partial void OnPhotoUrlChanged", source, StringComparison.Ordinal);
        Assert.Contains("ProfilePhotoImage.TryDecode", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// Header: shell şəkli oxumalı, <c>AppHeader</c> onu avatara ötürməli, <c>MainWindow</c>
    /// isə ikisini bağlamalıdır. Zəncirin İSTƏNİLƏN halqası qırılsa şəkil sükutla itir —
    /// ona görə üçü də ayrıca yoxlanılır.
    /// </summary>
    [Fact]
    public void The_header_avatar_is_wired_from_the_shell_to_the_control()
    {
        var shell = Read(Path.Combine(UiRoot(), "ViewModels", "ShellViewModel.cs"));
        Assert.Contains("ProfilePhotoImage.TryDecode", shell, StringComparison.Ordinal);
        Assert.Contains("_actorPhoto", shell, StringComparison.Ordinal);

        var header = Read(Path.Combine(UiRoot(), "Controls", "HaulixShell", "AppHeader.xaml.cs"));
        Assert.Contains("UserPhotoProperty", header, StringComparison.Ordinal);
        Assert.Contains("Avatar.ImageSource", header, StringComparison.Ordinal);

        var window = Read(Path.Combine(UiRoot(), "Views", "MainWindow.xaml"));
        Assert.Matches(new Regex(@"UserPhoto\s*=\s*""\{Binding\s+ActorPhoto\}"""), window);
    }

    /// <summary>
    /// KÖHNƏLMİŞ NƏTİCƏ QAPISI. Şəkil fon sorğusu ilə gəlir; nəticə yazılmazdan əvvəl
    /// aktorun HƏLƏ DƏ eyni adam olduğu yoxlanılmalıdır. Yoxlanmasaydı header-də bir
    /// adamın şəkli, altında başqasının rolu görünə bilərdi.
    /// </summary>
    [Fact]
    public void A_stale_photo_load_is_discarded()
    {
        var shell = Read(Path.Combine(UiRoot(), "ViewModels", "ShellViewModel.cs"));
        var body = Between(shell, "private async Task LoadActorIdentityAsync", "ActorDisplayName =");

        Assert.Contains("_actor.ActorId != actorId", body, StringComparison.Ordinal);
    }

    private static string Between(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"«{from}» tapılmadı — skan sınmış ola bilər.");
        var end = text.IndexOf(to, start, StringComparison.Ordinal);
        Assert.True(end > start, $"«{to}» tapılmadı — skan sınmış ola bilər.");
        return text[start..end];
    }

    private static string Read(string path)
    {
        Assert.True(File.Exists(path), $"Fayl yoxdur: {path}");
        return File.ReadAllText(path, Encoding.UTF8);
    }

    private static string UiRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Views")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
