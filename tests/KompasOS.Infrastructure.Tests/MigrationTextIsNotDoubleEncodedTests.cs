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
    private static readonly Regex DoubleEncoded = new(
        "[ÃÄÅÉÎÐ]" +                 // Ã Ä Å É Î Ð
        "[\u0080-\u009f -¿–-™­]",         // idarəetmə/simvol cütü
        RegexOptions.Compiled);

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

    private static string MigrationsRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "installer", "migrations")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "installer", "migrations");
    }
}
