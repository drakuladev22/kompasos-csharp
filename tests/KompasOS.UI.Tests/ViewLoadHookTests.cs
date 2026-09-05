using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KompasOS.UI.Services;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Y-65 — <c>Loaded += async (_, _) =&gt; await vm.LoadAsync();</c> naxışı 41 view-da.
///
/// <para>
/// İki ayrı qüsur vardı: (a) lambda <c>async</c> olduğu üçün gizli <c>async void</c> —
/// sızan istisna <c>DispatcherUnhandledException</c>-a çıxıb prosesi öldürür; (b) WPF
/// <c>Loaded</c> HƏR re-attach-də işləyir, view-lar isə singleton-dur, ona görə eyni
/// <c>LoadAsync</c> paralel işə düşür və eyni <c>ObservableCollection</c>-a iki tərəfdən
/// yazılır (dublikat sətirlər).
/// </para>
///
/// <para>
/// <b>Ən vacib məhdudiyyət.</b> Həll «bir dəfə yüklə» OLA BİLMƏZ. Vendor Root başlıqdan
/// şirkəti dəyişəndə <c>ShellViewModel.ReloadCurrentViewForNewTenant()</c>
/// <c>CurrentView</c>-u <c>null</c> edib route-a yenidən keçir — ekranın YENİ şirkətin
/// datasını göstərməsi məhz <c>Loaded</c>-in TƏKRAR işə düşməsinə söykənir. Sadə
/// <c>_loaded</c> bayrağı bunu sındırar və köhnə şirkətin sətirləri ekranda qalardı:
/// tenant izolyasiyasının səssiz pozulması. Buradakı testlərin YARISI məhz bu davranışın
/// qorunduğunu sübut edir.
/// </para>
/// </summary>
public class ViewLoadHookTests
{
    // Bu, «gözlənilən icra müddəti» DEYİL — İLİŞMƏ həddidir. Sağlam halda testlər
    // millisaniyələrdə bitir. 5 saniyə iki nüvəli CI agentində kifayət etmirdi: xUnit
    // paralel kolleksiyaları eyni sync-context növbəsini paylaşır və uzun qonşu test
    // continuation-ları gecikdirir. Böyük hədd yalnız HƏQİQİ ilişmənin bildirilməsini
    // gecikdirir, saxta qırmızı isə yaratmır.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>
    /// ŞİRKƏT KEÇİDİ: view ağacdan çıxarılıb yenidən qoşulanda yükləmə TƏKRAR işləməlidir.
    /// Bu test uğursuz olarsa, vendor şirkəti dəyişir və ekranda köhnə şirkətin datası qalır.
    /// </summary>
    [Fact]
    public async Task Re_attaching_the_view_reloads_it_company_switch_must_keep_working()
    {
        var loads = 0;
        var coordinator = new ReattachLoadCoordinator(() => { loads++; return Task.CompletedTask; });

        coordinator.OnAttached();               // ilk açılış
        await coordinator.Current;

        coordinator.OnAttached();               // şirkət dəyişdi → view yenidən qoşuldu
        await coordinator.Current;

        Assert.Equal(2, loads);
    }

    /// <summary>
    /// Eyni ssenari REAL WPF hadisəsi ilə: <c>Loaded</c> ikinci dəfə atəşlənəndə hook
    /// yükləməni yenidən başlatmalıdır. (WPF-in <c>Loaded</c>-i re-attach-də yenidən
    /// atəşləməsi platformanın davranışıdır; burada bizim ona REAKSİYAMIZ yoxlanılır.)
    /// </summary>
    [Fact]
    public void The_hook_responds_to_every_Loaded_event() => Sta.Run(() =>
    {
        var loads = 0;
        var element = new Grid();
        element.LoadWhenAttached(() => { loads++; return Task.CompletedTask; });

        element.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        element.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));

        Assert.Equal(2, loads);
    });

    /// <summary>
    /// Təkrar yükləmələr ÜST-ÜSTƏ DÜŞMÜR. Düşsəydi, hər ikisi eyni kolleksiyanı doldurar
    /// və sətirlər iki dəfə görünərdi — Y-65-in ikinci qüsuru.
    /// </summary>
    [Fact]
    public async Task Reloads_are_serialised_never_two_at_once()
    {
        var concurrent = 0;
        var peak = 0;
        var gate = new SemaphoreSlim(0);

        var coordinator = new ReattachLoadCoordinator(async () =>
        {
            var now = Interlocked.Increment(ref concurrent);
            if (now > peak) peak = now;
            await gate.WaitAsync();
            Interlocked.Decrement(ref concurrent);
        });

        coordinator.OnAttached();
        coordinator.OnAttached();
        coordinator.OnAttached();

        // Üç attach → ən çoxu iki yükləmə icra oluna bilər (birincisi + sonuncusu);
        // ortadakı köhnəlmiş sayılır. Nə olursa olsun, PARALEL işləməməlidirlər.
        gate.Release(3);

        // `Current` DƏYİŞƏN xassədir: `WhenAny`-dən sonra yenidən oxumaq iki fərqli tapşırığı
        // müqayisə etmək riski yaradırdı. Bir dəfə tutulur — həm doğru, həm oxunaqlı.
        var chain = coordinator.Current;
        var completed = await Task.WhenAny(chain, Task.Delay(Patience));
        Assert.True(ReferenceEquals(chain, completed),
            $"Yükləmə zənciri {Patience.TotalSeconds} saniyəyə bitmədi — ilişib qalıb.");
        await chain;   // istisna varsa BURADA üzə çıxsın

        Assert.Equal(1, peak);
        // Ortadakı attach BURAXILIR, sonuncu isə mütləq işləyir: 3 attach → 2 yükləmə.
        Assert.Equal(2, coordinator.CompletedLoadCount);
    }

    /// <summary>
    /// Gözləyən köhnə növbə BURAXILIR — sonuncu attach həmişə işləyir. Bu, «şirkət keçidi
    /// işləsin» tələbinin digər üzüdür: sürətli iki keçiddə də EN SON şirkət yüklənir.
    /// </summary>
    [Fact]
    public async Task Only_the_newest_attach_survives_a_queued_reload()
    {
        var order = new List<int>();
        var release = new TaskCompletionSource();
        var attach = 0;

        var coordinator = new ReattachLoadCoordinator(async () =>
        {
            var mine = Interlocked.Increment(ref attach);
            order.Add(mine);
            if (mine == 1) await release.Task;
        });

        coordinator.OnAttached();   // #1 başlayır və ilişir
        coordinator.OnAttached();   // #2 növbədə
        coordinator.OnAttached();   // #3 — #2-ni köhnəldir

        release.SetResult();
        var finished = await Task.WhenAny(coordinator.Current, Task.Delay(Patience));
        Assert.Same(coordinator.Current, finished);

        // Yalnız iki yükləmə icra olunub: ilişən birinci və SONUNCU attach.
        Assert.Equal(new[] { 1, 2 }, order);
        Assert.Equal(2, coordinator.CompletedLoadCount);
    }

    /// <summary>
    /// Yükləmə partlasa proses ÖLMƏMƏLİDİR. Köhnə naxışda handler <c>async void</c> idi və
    /// bu istisna birbaşa <c>DispatcherUnhandledException</c>-a çıxırdı.
    /// </summary>
    [Fact]
    public async Task A_failing_load_never_escapes_as_an_unhandled_exception()
    {
        var coordinator = new ReattachLoadCoordinator(
            () => Task.FromException(new InvalidOperationException("DB əlçatmazdır")));

        coordinator.OnAttached();
        await coordinator.Current;      // atmamalıdır

        // Növbəti attach hələ də işləyir — bir xəta ekranı əbədi bloklamır.
        var loads = 0;
        var recovering = new ReattachLoadCoordinator(() =>
        {
            loads++;
            return loads == 1
                ? Task.FromException(new InvalidOperationException("keçici xəta"))
                : Task.CompletedTask;
        });

        recovering.OnAttached();
        await recovering.Current;
        recovering.OnAttached();
        await recovering.Current;

        Assert.Equal(2, loads);
        Assert.Equal(1, recovering.CompletedLoadCount);
    }

    /// <summary>
    /// Hadisə handler-inin ÖZÜ <c>async</c> olmamalıdır. WPF-də <c>Loaded</c> handler-i
    /// sinxron çağırılır; yükləmənin partlaması handler-in çağırış sahəsinə qayıtmır.
    /// </summary>
    [Fact]
    public void The_Loaded_handler_itself_never_throws() => Sta.Run(() =>
    {
        var element = new Grid();
        element.LoadWhenAttached(() => throw new InvalidOperationException("sinxron partlayış"));

        // İstisna sızsaydı, bu sətir testi uğursuz edərdi (WPF-də isə proses ölərdi).
        element.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
    });
}
