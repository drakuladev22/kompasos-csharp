using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// MİQRASİYA MƏTNİ İKİ-QAT KODLAŞDIRILMIR.
///
/// <para>
/// <b>Nə sınmışdı (QA rol gəzintisində ekranda görüldü, 2026-09-21).</b> «Növbə
/// Matrisi» ekranında vəzifə adı <c>Kamera N…zar…t…isi</c> kimi görünürdü. Bazada
/// <c>kompasos.positions</c> cədvəlində 21 təsvirin 21-i, 21 addan 9-u korlanmışdı.
/// </para>
///
/// <para>
/// <b>Korlanmanın mexanizmi:</b> <c>ə</c> (U+0259) UTF-8-də <c>C9 99</c> baytlarıdır.
/// Həmin baytlar CP1252 kimi oxunub yenidən UTF-8 yazılanda iki simvola çevrilir. Eyni
/// şey <c>ğ</c>, <c>ı</c>, <c>ç</c> ilə də baş verir. Nəticə ekranda dərhal görünür,
/// lakin heç bir xəta vermir — ona görə uzun müddət qala bilər.
/// </para>
///
/// <para>
/// <b>Bu qapı FAYLLARI yoxlayır, bazanı yox.</b> Baza yoxlaması CI-də mümkün deyil;
/// fayl isə repodadır və korlanmış mətnin bazaya getməsinin yeganə yolu odur. Mövcud
/// korlanma <c>020-fix-position-text-encoding.sql</c> ilə təmizlənir — bu qapı isə
/// yenisinin yazılmasının qarşısını alır.
/// </para>
/// </summary>
public class MigrationTextIsNotDoubleEncodedTests
{
    /// <summary>
    /// İki-qat kodlaşmanın imzaları: latın böyük hərf + idarəetmə/simvol cütü.
    /// Azərbaycan dilində belə ardıcıllıq YAZILMIR, ona görə tapılması birmənalıdır.
    /// </summary>
    /// <remarks>
    /// <b>İKİNCİ SİNİF NİYƏ BU QƏDƏR GENİŞDİR.</b> CP1252 <c>0x80–0x9F</c> baytlarını xam
    /// C1 idarəetmə simvollarına DEYİL, ayrıca hərflərə xəritələyir (<c>0x9F</c> → <c>Ÿ</c>
    /// U+0178, <c>0x99</c> → <c>™</c> U+2122, <c>0x8A</c> → <c>Š</c> …). Əvvəlki naxış
    /// yalnız <c>-</c> və U+20xx aralığına baxırdı, ona görə <c>ğ</c>-nin
    /// korlanmış forması — <c>Ä</c> + <c>Ÿ</c> — TUTULMURDU. Yəni ən çox işlənən
    /// Azərbaycan hərflərindən biri qapıdan sərbəst keçirdi; qüsur
    /// <c>reseed-system-positions.sql</c> faylında məhz belə sağ qalmışdı (2026-09-22).
    /// </remarks>
    private static readonly Regex DoubleEncoded = new(
        "[\u00C2-\u00C5\u00C9\u00CE\u00D0]"     // UTF-8 aparıcı baytı CP1252 kimi
        + "[\u0080-\u00BF"                     // xam C1 + Latin-1 durğu/işarə
        + "\u0152\u0153\u0160\u0161\u0178\u017D\u017E\u0192\u02C6\u02DC"  // CP1252-nin xüsusi hərfləri: Œ œ Š š Ÿ Ž ž ƒ ˆ ˜
        + "\u2013-\u2122]",                    // tire, dırnaq, …, ‰, €, ™
        RegexOptions.Compiled);

    /// <summary>
    /// QAPININ ÖZ HƏSSASLIĞI — boş yerə yaşıl olmadığının sübutu.
    ///
    /// <para>
    /// Fayllar təmizləndikdən sonra əsas qapı onsuz da keçir; bu isə naxışın həqiqi
    /// korlanmanı hələ də TANIDIĞINI göstərir. Nümunələr canlı bazadan götürülüb
    /// (<c>ə</c> → <c>É™</c>, <c>ğ</c> → <c>ÄŸ</c>, <c>ı</c> → <c>Ä±</c>, <c>ç</c> → <c>Ã§</c>).
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("Kamera NÉ™zarÉ™tÃ§isi")]
    [InlineData("MaÄŸaza Meneceri")]
    [InlineData("SatÄ±cÄ±")]
    public void The_detector_still_recognises_real_corruption(string corrupted)
        => Assert.Matches(DoubleEncoded, corrupted);

    /// <summary>Düzgün mətn YANLIŞ müsbət vermir.</summary>
    [Theory]
    [InlineData("Kamera Nəzarətçisi")]
    [InlineData("Mağaza Meneceri")]
    [InlineData("Satıcı")]
    [InlineData("İşçi/növbə/cərimə/etiraz idarəetməsi")]
    public void Correct_azerbaijani_text_is_not_flagged(string clean)
        => Assert.DoesNotMatch(DoubleEncoded, clean);

    [Fact]
    public void No_migration_file_contains_double_encoded_azerbaijani_text()
    {
        var offenders = new List<string>();
        var scanned = 0;

        foreach (var file in Directory.EnumerateFiles(MigrationsRoot(), "*.sql", SearchOption.AllDirectories))
        {
            scanned++;
            var text = StripComments(File.ReadAllText(file, Encoding.UTF8));

            foreach (Match match in DoubleEncoded.Matches(text))
            {
                var line = text.Take(match.Index).Count(c => c == '\n') + 1;
                offenders.Add($"{Path.GetFileName(file)}:{line} → «{match.Value}»");
            }
        }

        Assert.True(offenders.Count == 0,
            "Miqrasiyada iki-qat kodlaşdırılmış mətn var — bazaya belə yazılsa ekranda "
            + "«Kamera N…zar…t…isi» kimi görünəcək. Faylı UTF-8 olaraq yenidən yazın:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders.Distinct().Take(20)));

        // DÖŞƏMƏ: skan sınıb sıfır fayl oxumamalıdır.
        Assert.True(scanned >= 20, $"Yalnız {scanned} miqrasiya oxundu — axtarış sınmış ola bilər.");
    }

    /// <summary>
    /// Şərhlər ÇIXARILIR — düzəldici miqrasiyanın öz izahı korlanmış nümunəni
    /// GÖSTƏRMƏLİDİR, yoxsa oxuyan nəyin səhv olduğunu görməz.
    /// </summary>
    private static string StripComments(string sql)
    {
        sql = Regex.Replace(sql, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(sql, @"--[^\n]*", string.Empty);
    }

    /// <summary>
    /// <c>installer/</c> — BÜTÜNÜ, yalnız <c>migrations/</c> yox.
    ///
    /// <para>
    /// <b>Nə sınmışdı (2026-09-22).</b> Qapı yalnız <c>installer/migrations</c>-a baxırdı.
    /// Korlanmış mətn isə <c>installer/reseed-system-positions.sql</c>-də oturmuşdu — tam
    /// sıfırlamadan sonra sistem vəzifələrini BƏRPA EDƏN operator aləti. Yəni qüsur
    /// bazadan silinsə də, növbəti sıfırlamada geri qayıdırdı: yeddi rolun həm adı, həm
    /// təsviri yenidən «Kamera NÉ™zarÉ™tÃ§isi» kimi yazılardı.
    /// </para>
    ///
    /// <para>
    /// Qovluq ALT-QOVLUQLARI ilə oxunur: yeni operator skripti harada yaransa da qapıdan
    /// keçir. Dar əhatə məhz bu qüsurun yaşamasına imkan vermişdi.
    /// </para>
    /// </summary>
    private static string MigrationsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "installer", "migrations")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "installer");
    }
}
