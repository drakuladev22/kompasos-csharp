using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KompasOS.UI.ViewModels.Support;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 5 — qabarcıq rənginin filiala görə seçilməsi.
///
/// <para>
/// Rəng burada BƏZƏK DEYİL, məlumat daşıyıcısıdır: üç filial eyni mövzuda yazanda ad
/// sətrini oxumadan «bu, hansı mağazadır» sualına cavab verir. Ona görə iki xassəsi
/// testlə kilidlənir: <b>sabitlik</b> (eyni filial həmişə eyni rəng) və <b>tam əhatə</b>
/// (indeks palitradan kənara çıxa bilməz).
/// </para>
/// </summary>
public class ChatBubblePaletteTests
{
    private const int PaletteSize = 6;

    private static BranchMessageRow Row(Guid? storeId) => new(
        MessageId: Guid.NewGuid(),
        Body: "test",
        SenderName: "Elçin",
        SenderStoreName: "Filial",
        CreatedAt: DateTimeOffset.UtcNow,
        IsMine: false,
        IsRead: false,
        SenderStoreId: storeId);

    [Fact]
    public void Eyni_filial_HEMISE_eyni_rengi_alir()
    {
        // Sabitlik olmasaydı rəng heç bir məlumat daşımazdı — hər açılışda dəyişən
        // rəng sadəcə səs-küydür.
        var store = Guid.NewGuid();
        var first = Row(store).PaletteIndex;

        for (var i = 0; i < 50; i++)
            Assert.Equal(first, Row(store).PaletteIndex);
    }

    [Fact]
    public void Indeks_HEMISE_palitranin_icindedir()
    {
        // Kənara çıxan indeks üçün DataTrigger yoxdur → qabarcıq defolt fonla qalar və
        // rəng-fərqləndirmə sükutla itərdi.
        for (var i = 0; i < 500; i++)
        {
            var index = Row(Guid.NewGuid()).PaletteIndex;
            Assert.InRange(index, 0, PaletteSize - 1);
        }
    }

    [Fact]
    public void Filialsiz_mesaj_sifirinci_tona_dusur()
    {
        // Mərkəzi ofis söhbətdə tək tərəfdir — ona ayrıca ton lazım deyil.
        Assert.Equal(0, Row(null).PaletteIndex);
    }

    [Fact]
    public void Palitra_her_iki_temada_TAM_teyin_olunub()
    {
        // Bir tonun bir temada çatışmaması ekranı SINDIRMIR — sadəcə həmin filialın
        // qabarcığı görünməz fonla qalır. Bu cür qüsur yalnız o filial yazanda üzə çıxır.
        foreach (var theme in new[] { "KompasColors.Dark.xaml", "KompasColors.Light.xaml" })
        {
            var xaml = File.ReadAllText(Path.Combine(ThemesDirectory(), theme), Encoding.UTF8);
            for (var i = 0; i < PaletteSize; i++)
            {
                Assert.True(xaml.Contains($"Chat.Branch.{i}Color", StringComparison.Ordinal),
                    $"{theme}: «Chat.Branch.{i}Color» rəngi yoxdur.");
                Assert.True(xaml.Contains($"x:Key=\"Chat.Branch.{i}\"", StringComparison.Ordinal),
                    $"{theme}: «Chat.Branch.{i}» fırçası yoxdur.");
            }
        }
    }

    [Fact]
    public void Ekran_butun_palitra_indekslerini_ISLEDIR()
    {
        // VM 0–5 qaytarır; XAML yalnız 0–3 üçün trigger saxlasaydı, iki filial rəngsiz
        // qalardı və heç bir test bunu tutmazdı.
        var view = File.ReadAllText(
            Path.Combine(ThemesDirectory(), "..", "Views", "Support", "InterBranchChatView.xaml"),
            Encoding.UTF8);

        for (var i = 0; i < PaletteSize; i++)
        {
            Assert.True(view.Contains($"Chat.Branch.{i}", StringComparison.Ordinal),
                $"Ekranda «Chat.Branch.{i}» üçün DataTrigger yoxdur.");
        }
    }

    private static string ThemesDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "Themes")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI", "Themes");
    }
}
