using System;
using KompasOS.Core.Domain.Employees;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// PROFİL ŞƏKLİ — işçi özü qoya bilir, format və ölçü domendə qorunur.
///
/// <para>
/// <b>Nə sınmışdı:</b> ekranda «şəkil seç» düyməsi var idi, seçilən fayl ön-baxışda
/// görünürdü — LAKİN heç yerə yazılmırdı. Kod şərhi bunu qəsdli boşluq kimi izah
/// edirdi: <c>profile_photo_url</c> Supabase Storage üçün nəzərdə tutulub, tətbiqdəki
/// yeganə yükləmə qatı (Drive) isə cərimə sübutuna bağlıdır. Nəticədə istifadəçi üçün
/// funksiya «sınıq» görünürdü: düymə işləyir, şəkil görünür, yenidən açanda yox olur.
/// </para>
///
/// <para>
/// <b>Həll — <c>data:</c> URI.</b> Şəkil 256 px kvadrata salınıb JPEG kimi sətrin
/// İÇİNDƏ saxlanılır. Ayrıca storage qatı lazım deyil və şəkil HƏR cihazda görünür.
/// </para>
/// </summary>
public class ProfilePhotoSelfServiceTests
{
    [Fact]
    public void Data_uri_qebul_olunur()
    {
        var e = NewEmployee();
        e.SetProfilePhoto("data:image/jpeg;base64,/9j/4AAQSkZJRg==");

        Assert.StartsWith("data:image/jpeg;base64,", e.ProfilePhotoUrl);
    }

    [Fact]
    public void Https_url_qebul_olunur()
    {
        // Gələcəkdə real storage qoşulsa, URL forması pozulmamalıdır.
        var e = NewEmployee();
        e.SetProfilePhoto("https://cdn.example.com/a.jpg");

        Assert.Equal("https://cdn.example.com/a.jpg", e.ProfilePhotoUrl);
    }

    [Fact]
    public void Lokal_fayl_yolu_RƏDD_edilir()
    {
        // Sınığın mahiyyəti: lokal yol bazada «var» görünər, başqa kompüterdə isə şəkil
        // olmazdı. Sükutla qəbul etmək əvəzinə səbəb AÇIQ deyilir.
        var e = NewEmployee();

        var ex = Assert.Throws<ArgumentException>(() => e.SetProfilePhoto(@"C:\Users\a\foto.jpg"));
        Assert.Contains("bir kompüterdə", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Hedden_boyuk_sekil_REDD_edilir()
    {
        // `employees` login, siyahı və tabel yollarında oxunur — nəhəng sətir bütün
        // sistemi yavaşladardı.
        var e = NewEmployee();
        var huge = "data:image/jpeg;base64," + new string('A', Employee.MaxProfilePhotoLength);

        var ex = Assert.Throws<ArgumentException>(() => e.SetProfilePhoto(huge));
        Assert.Contains("kiçildilməlidir", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Bos_deyer_sekli_SILIR()
    {
        var e = NewEmployee();
        e.SetProfilePhoto("data:image/png;base64,AAAA");
        Assert.NotNull(e.ProfilePhotoUrl);

        e.SetProfilePhoto("   ");
        Assert.Null(e.ProfilePhotoUrl);
    }

    [Fact]
    public void Hedd_normal_avatari_KESMIR()
    {
        // 256×256 JPEG (q≈82) base64-də ~20–34 KB tutur. Hədd 64 KB-dır, yəni normal
        // istifadəni heç vaxt kəsmir — yalnız sui-istifadəni dayandırır. Bu test həddin
        // səhvən aşağı salınmasının qarşısını alır.
        Assert.True(Employee.MaxProfilePhotoLength >= 48 * 1024,
            "Hədd normal 256px avatarı kəsəcək qədər aşağıdır.");
    }

    private static Employee NewEmployee() =>
        new(employeeId: Guid.NewGuid(),
            tenantId: Guid.NewGuid(),
            position: Position.CreateSystemRole(
                KompasOS.Core.Domain.Auth.SystemRole.Seller),
            name: new EmployeeName("Test", "İşçi"),
            storeId: null,
            username: "test.user",
            // Domen ən azı bir autentifikasiya vasitəsi tələb edir (PIN, ya ad+parol).
            hasPassword: true);
}
