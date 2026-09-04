using LiveChartsCore.SkiaSharpView;

namespace KompasOS.UI.Controls;

/// <summary>
/// Diaqram oxlarının BAŞLANĞIC dəyəri.
///
/// <para>
/// <b>NİYƏ MÖVCUDDUR — PROSESİ ÖLDÜRƏN ÇÖKMƏ:</b> ViewModel-lərdə oxlar
/// <c>Array.Empty&lt;Axis&gt;()</c> ilə başlayır və yalnız məlumat yükləndikdən SONRA
/// doldurulurdu. LiveCharts isə binding anında — yükləmə hələ bitməmiş — render etməyə
/// çalışır və atır:
/// </para>
/// <code>
/// System.Exception: XAxes and YAxes must contain at least one element.
/// </code>
/// <para>
/// Bu istisna diaqramın öz daxili <c>UpdateThrottler</c> tapşırığında baş verir və
/// HEÇ KİM onu müşahidə etmir → <c>TaskScheduler.UnobservedTaskException</c> → finalizer
/// thread-i onu yenidən atır və <b>bütün prosesi öldürür</b>. Canlı log-da
/// (<c>startup-crash.log</c>) bu, altı ayrı tarixdə qeydə alınıb.
/// </para>
/// <para>
/// <b>Həll:</b> ox massivi HEÇ VAXT boş olmur — ekran açılan an bir boş (etiketsiz) ox
/// mövcuddur, məlumat gələndə isə tam konfiqurasiya edilmiş oxlarla əvəz olunur.
/// Boş diaqram göstərmək prosesi öldürməkdən yaxşıdır.
/// </para>
/// <para>
/// <b>Niyə hər dəfə YENİ massiv:</b> <see cref="Axis"/> dəyişkən (mutable) obyektdir və
/// LiveCharts render zamanı ona yazır. Paylaşılan <c>static readonly</c> nüsxə iki
/// diaqram arasında vəziyyət daşıyar və bir ekranın etiketləri digərində görünərdi.
/// </para>
/// </summary>
internal static class ChartAxisDefaults
{
    /// <summary>Bir ədəd konfiqurasiyasız ox — «hələ məlumat yoxdur» vəziyyəti.</summary>
    public static Axis[] Placeholder() => new[] { new Axis() };
}
