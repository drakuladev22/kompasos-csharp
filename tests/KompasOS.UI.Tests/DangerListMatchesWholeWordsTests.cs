using System;
using System.Linq;
using System.Reflection;
using KompasOS.UI.Diagnostics;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// AUDİTİN «TƏHLÜKƏLİ» SİYAHISI TAM SÖZ ÜZRƏ İŞLƏYİR.
///
/// <para>
/// <b>Nə sınmışdı (2026-09-22).</b> Siyahı sadə alt-sətir müqayisəsi idi
/// (<c>label.Contains("sil")</c>). Azərbaycan dilində «sil» hərfləri
/// <b>«Fa<u>sil</u>əyə çıx»</b> və <b>«Fa<u>sil</u>ədən qayıt»</b> sözlərinin İÇİNDƏ keçir —
/// yəni proqramın ən çox işlənən gündəlik əməliyyatı auditdə HEÇ VAXT basılmırdı və
/// hesabatda «BASILMADI — təhlükəli siyahıda» kimi görünürdü. Eyni səbəbdən
/// «Bağlantını Test Et» «Bağla» sayılırdı.
/// </para>
///
/// <para>
/// <b>Niyə bu, auditin özü üçün qapıdır.</b> Alət kor olsa, onun «hər şey işləyir»
/// hesabatı da mənasızdır: sahibin tapdığı üç qüsurun hamısı məhz alətin görmədiyi
/// yerdə idi. Ona görə siyahının DƏQİQLİYİ məhsul kodu qədər qorunur.
/// </para>
/// </summary>
public class DangerListMatchesWholeWordsTests
{
    private static bool IsDangerous(string label)
    {
        var m = typeof(ButtonPressAudit).GetMethod(
            "IsDangerous", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(m is not null, "`IsDangerous` tapılmadı — ad dəyişibsə bu qapı yenilənməlidir.");
        return (bool)m!.Invoke(null, new object[] { label })!;
    }

    /// <summary>Gündəlik iş axını KƏSİLMİR — auditin ən zərərli kor nöqtəsi bu idi.</summary>
    [Theory]
    [InlineData("Fasiləyə çıx")]
    [InlineData("Fasilədən qayıt")]
    [InlineData("Bağlantını Test Et")]
    [InlineData("Bağlanmışları göstər")]
    [InlineData("Yenilə")]
    [InlineData("Təsdiqlə")]
    [InlineData("Başlat")]
    public void Everyday_buttons_are_pressed(string label)
        => Assert.False(IsDangerous(label), $"«{label}» səhvən təhlükəli sayılır — audit onu basmayacaq.");

    /// <summary>Həqiqətən geri qaytarıla bilməyən əməliyyatlar HƏLƏ DƏ kəsilir.</summary>
    [Theory]
    [InlineData("Sil")]
    [InlineData("Seçiləni sil")]
    [InlineData("Bütününü sil")]
    [InlineData("Planı sil")]
    [InlineData("Deaktiv et")]
    [InlineData("Blokla")]
    [InlineData("Çıxış")]
    [InlineData("Kiosk-ı başlat")]
    [InlineData("Baza keçidi")]
    [InlineData("Keçidi İcra Et")]
    [InlineData("Miqrasiyaları tətbiq et")]
    [InlineData("Defolt-a sıfırla")]
    [InlineData("Arxivləşdir")]
    [InlineData("Bərpa et")]
    [InlineData("Kill-switch")]
    public void Destructive_buttons_are_still_skipped(string label)
        => Assert.True(IsDangerous(label), $"«{label}» basılacaq — geri qaytarıla bilməyən əməliyyat qorunmur.");
}
