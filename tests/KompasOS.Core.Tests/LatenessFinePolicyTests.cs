using KompasOS.Core.Domain.Policies;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// Gecikmə cərimələrinin İDARƏ OLUNAN davranışı — hər iki növ (işə gecikmə,
/// fasilədən gecikmə) müstəqil konfiqurasiya olunur.
/// <para>
/// <b>Tutduğu problem:</b> əvvəl Root Control ekranında <c>late_fine_percentage</c>,
/// <c>max_monthly_fine_percentage</c>, <c>auto_fine_triggers</c> parametrləri vardı və
/// HEÇ BİR KOD onları oxumurdu — operator cəriməni konfiqurasiya etdiyini düşünürdü,
/// praktikada heç nə baş vermirdi. İşə gecikmə üçün isə pul mexanizmi ÜMUMİYYƏTLƏ yox idi.
/// </para>
/// </summary>
public class LatenessFinePolicyTests
{
    // ─────────────── Söndürülmüş vəziyyət (BR-002 defoltu) ─────────────── //

    [Theory]
    [InlineData(LatenessKind.BreakReturn)]
    [InlineData(LatenessKind.WorkArrival)]
    public void Derece_Teyin_Edilmeyibse_Cerime_Yaranmir(LatenessKind kind)
    {
        var p = LatenessFinePolicy.From(kind, rawRate: 0m, rawMax: 0m);

        Assert.False(p.IsConfigured);
        Assert.Equal(0m, p.AmountFor(120).Amount);
        // Vəziyyət AÇIQ bildirilir — sükutla sıfır kəsmək qadağandır.
        Assert.Contains("Söndürülüb", p.StatusAz);
    }

    [Theory]
    [InlineData(LatenessKind.BreakReturn)]
    [InlineData(LatenessKind.WorkArrival)]
    public void Menfi_Derece_Sifira_Sixilir_Istisna_Atmir(LatenessKind kind)
    {
        // Fail-safe istiqamət: qüsurlu Root sətri bütün axını bloklamamalıdır,
        // yalnız pul cəriməsini söndürməlidir (işçinin xeyrinə).
        var p = LatenessFinePolicy.From(kind, rawRate: -5m, rawMax: -10m);

        Assert.False(p.IsConfigured);
        Assert.Equal(0m, p.AmountFor(60).Amount);
    }

    // ─────────────── Aktiv vəziyyət ─────────────── //

    [Fact]
    public void Fasileden_Gecikme_Derece_Ile_Hesablanir()
    {
        var p = LatenessFinePolicy.From(LatenessKind.BreakReturn, rawRate: 2.50m, rawMax: 0m);

        Assert.True(p.IsConfigured);
        Assert.Equal(75.00m, p.AmountFor(30).Amount);   // 30 dəq × 2.50
        Assert.Contains("Aktiv", p.StatusAz);
    }

    [Fact]
    public void Ise_Gecikme_Ayrica_Derece_Ile_Hesablanir()
    {
        // İki növ MÜSTƏQİLDİR — biri söndürülü, digəri aktiv ola bilər.
        var work = LatenessFinePolicy.From(LatenessKind.WorkArrival, rawRate: 1.00m, rawMax: 0m);
        var brk = LatenessFinePolicy.From(LatenessKind.BreakReturn, rawRate: 0m, rawMax: 0m);

        Assert.Equal(20.00m, work.AmountFor(20).Amount);
        Assert.Equal(0m, brk.AmountFor(20).Amount);
    }

    [Fact]
    public void Gecikme_Yoxdursa_Ve_Ya_Menfidirse_Cerime_Yoxdur()
    {
        var p = LatenessFinePolicy.From(LatenessKind.WorkArrival, rawRate: 3m, rawMax: 0m);

        Assert.Equal(0m, p.AmountFor(0).Amount);
        Assert.Equal(0m, p.AmountFor(-15).Amount);
    }

    // ─────────────── Hadisə tavanı ─────────────── //

    [Fact]
    public void Tavan_Nezaretsiz_Mebleqi_Mehdudlasdirir()
    {
        // Unudulmuş check-out ssenarisi: 8 saat = 480 dəq.
        // Tavansız: 480 × 2.50 = 1200 AZN — nəzarətsiz.
        var noCap = LatenessFinePolicy.From(LatenessKind.WorkArrival, rawRate: 2.50m, rawMax: 0m);
        Assert.Equal(1200.00m, noCap.AmountFor(480).Amount);

        // Tavanla: 50 AZN-də dayanır.
        var capped = LatenessFinePolicy.From(LatenessKind.WorkArrival, rawRate: 2.50m, rawMax: 50m);
        Assert.Equal(50.00m, capped.AmountFor(480).Amount);
    }

    [Fact]
    public void Tavan_Astindaki_Mebleq_Deyismir()
    {
        var p = LatenessFinePolicy.From(LatenessKind.BreakReturn, rawRate: 2.00m, rawMax: 100m);

        Assert.Equal(20.00m, p.AmountFor(10).Amount);   // tavana çatmır
        Assert.Contains("tavan 100.00", p.StatusAz);
    }

    // ─────────────── Açar xəritələməsi ─────────────── //

    [Fact]
    public void Her_Nov_Oz_Root_Parametrlerine_Baglidir()
    {
        Assert.Equal(SystemLimitKey.DelayFineRatePerMinute,
            LatenessFinePolicy.RateKeyFor(LatenessKind.BreakReturn));
        Assert.Equal(SystemLimitKey.DelayFineMaxPerIncident,
            LatenessFinePolicy.MaxKeyFor(LatenessKind.BreakReturn));

        Assert.Equal(SystemLimitKey.LateArrivalFineRatePerMinute,
            LatenessFinePolicy.RateKeyFor(LatenessKind.WorkArrival));
        Assert.Equal(SystemLimitKey.LateArrivalFineMaxPerIncident,
            LatenessFinePolicy.MaxKeyFor(LatenessKind.WorkArrival));
    }

    [Fact]
    public void Butun_Yeni_Acarlarin_Defoltu_Var()
    {
        // Defolt yoxdursa `ISystemLimits` fallback-i sınar və cərimə axını çökər.
        foreach (var key in new[]
                 {
                     SystemLimitKey.DelayFineRatePerMinute,
                     SystemLimitKey.DelayFineMaxPerIncident,
                     SystemLimitKey.LateArrivalFineRatePerMinute,
                     SystemLimitKey.LateArrivalFineMaxPerIncident,
                 })
        {
            Assert.True(DefaultLimits.Values.ContainsKey(key), $"{key} üçün defolt yoxdur.");
        }
    }
}
