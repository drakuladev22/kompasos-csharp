using System;
using System.Linq;
using System.Reflection;
using KompasOS.UI.ViewModels;
using KompasOS.UI.ViewModels.Benchmarks;
using KompasOS.UI.ViewModels.Master;
using KompasOS.UI.ViewModels.Staffing;
using LiveChartsCore.SkiaSharpView;

namespace KompasOS.UI.Tests;

/// <summary>
/// REQRESSİYA — PROSESİ ÖLDÜRƏN DİAQRAM ÇÖKMƏSİ.
///
/// <para>
/// <b>BUG:</b> ox massivləri <c>Array.Empty&lt;Axis&gt;()</c> ilə başlayırdı və yalnız
/// məlumat yükləndikdən sonra doldurulurdu. LiveCharts binding anında render etməyə
/// çalışıb atırdı:
/// </para>
/// <code>System.Exception: XAxes and YAxes must contain at least one element.</code>
/// <para>
/// İstisna diaqramın öz <c>UpdateThrottler</c> tapşırığında baş verir və heç kim onu
/// müşahidə etmir → <c>TaskScheduler.UnobservedTaskException</c> → finalizer thread-i
/// yenidən atır → <b>bütün proses ölür</b>. Canlı <c>startup-crash.log</c>-da altı ayrı
/// tarixdə qeydə alınıb.
/// </para>
///
/// <para>
/// <b>Bu testlər WPF pəncərəsi TƏLƏB ETMİR</b> — yalnız ViewModel-in ilkin vəziyyətinə
/// baxılır. Refleksiya ilə BÜTÜN <c>Axis[]</c> property-ləri tapılır, yəni gələcəkdə
/// əlavə ediləcək yeni diaqram oxu da avtomatik yoxlanılır (siyahını əl ilə saxlamaq
/// lazım deyil — unudulan bir sahə prosesi öldürərdi).
/// </para>
/// </summary>
public class ChartAxisCrashRegressionTests
{
    public static TheoryData<Type> ChartViewModelTypes => new()
    {
        typeof(AnalyticsViewModel),
        typeof(MultiStoreBenchmarkViewModel),
        typeof(VendorTelemetryDashboardViewModel),
        typeof(StaffingPatternViewModel),
    };

    [Theory]
    [MemberData(nameof(ChartViewModelTypes))]
    public void Every_Axis_Property_Starts_Non_Empty(Type vmType)
    {
        // Konstruktor asılılıqları bu testdə İSTİFADƏ OLUNMUR — yoxlanan yalnız sahə
        // ilkinləşdirməsidir, ona görə null! ötürülür (mövcud UI test naxışı).
        var vm = CreateWithNulls(vmType);

        var axisProps = vmType
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.PropertyType == typeof(Axis[]))
            .ToList();

        Assert.True(axisProps.Count > 0, $"{vmType.Name}: heç bir Axis[] property tapılmadı — test mənasız qalıb.");

        foreach (var prop in axisProps)
        {
            var value = (Axis[]?)prop.GetValue(vm);
            Assert.True(value is not null, $"{vmType.Name}.{prop.Name} null-dur.");
            Assert.True(value!.Length > 0,
                $"{vmType.Name}.{prop.Name} BOŞ massivlə başlayır — LiveChartsCore " +
                "«XAxes and YAxes must contain at least one element» atacaq və " +
                "müşahidə olunmayan tapşırıq istisnası prosesi öldürəcək.");
        }
    }

    [Fact]
    public void Placeholder_Returns_A_Fresh_Instance_Each_Time()
    {
        // `Axis` DƏYİŞKƏN obyektdir və LiveCharts render zamanı ona yazır. Paylaşılan
        // nüsxə iki diaqram arasında vəziyyət daşıyar (bir ekranın etiketləri digərində).
        var a = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();
        var b = KompasOS.UI.Controls.ChartAxisDefaults.Placeholder();

        Assert.NotSame(a, b);
        Assert.NotSame(a[0], b[0]);
        Assert.Single(a);
    }

    private static object CreateWithNulls(Type type)
    {
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => DefaultFor(p.ParameterType)).ToArray();
        return ctor.Invoke(args);
    }

    private static object? DefaultFor(Type t) => t.IsValueType ? Activator.CreateInstance(t) : null;
}
