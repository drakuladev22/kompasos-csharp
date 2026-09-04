using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace KompasOS.UI.Services;

/// <summary>
/// Y-65 — <c>Loaded += async (_, _) =&gt; await vm.LoadAsync();</c> naxışının əvəzi.
///
/// <para>
/// <b>Köhnə naxışın iki ayrı qüsuru vardı.</b>
/// <list type="number">
/// <item><b>Gizli <c>async void</c>.</b> Lambda <c>async</c> olduğu üçün kompilyator
/// <c>async void</c> generasiya edir; <c>LoadAsync</c>-dən sızan hər istisna birbaşa
/// <c>DispatcherUnhandledException</c>-a çıxır və prosesi öldürür (K-10/K-11 sinfi,
/// <c>KioskMainView</c>-də artıq qeyd olunub).</item>
/// <item><b>Təkrar-attach.</b> WPF <c>Loaded</c> hadisəsi HƏR dəfə vizual ağaca qoşulanda
/// işləyir, view-lar isə DI-da singleton-dur. Naviqasiya geri-irəli edildikdə eyni
/// <c>LoadAsync</c> paralel işə düşür və hər ikisi eyni <c>ObservableCollection</c>-a
/// yazır — dublikat sətirlər.</item>
/// </list>
/// </para>
///
/// <para>
/// <b>Həll «bir dəfə yüklə» DEYİL.</b> Sadə <c>_loaded</c> bayrağı ŞİRKƏT KEÇİDİNİ sındırardı:
/// vendor Root başlıqdan şirkəti dəyişəndə Shell cari view-u ağacdan çıxarıb yenidən qoyur və
/// ekranın YENİ şirkətin datasını göstərməsi məhz <c>Loaded</c>-in təkrar işə düşməsinə
/// söykənir. Bayraq qoysaydıq, ekran köhnə şirkətin sətirlərini saxlayardı — bu, tenant
/// izolyasiyasının sükutla pozulmasıdır.
/// </para>
///
/// <para>
/// Ona görə burada təkrar yükləmə QADAĞAN OLUNMUR, İDARƏ OLUNUR:
/// <list type="bullet">
/// <item>hadisə handler-i <c>async</c> DEYİL — <c>async void</c> yaranmır;</item>
/// <item>yükləmələr ZƏNCİRLƏNİR — eyni anda ikisi işləmir, ona görə iki yükləmə eyni
/// kolleksiyanı bir-birinin üstünə doldura bilmir;</item>
/// <item>gözləyərkən daha yeni attach gəlibsə köhnə növbə BURAXILIR — sonuncu attach həmişə
/// işləyir, yəni şirkət keçidi hər zaman yeni datanı gətirir;</item>
/// <item>istisna tutulur və <see cref="Trace"/>-ə yazılır — ekran boş qala bilər, proses
/// ölmür.</item>
/// </list>
/// </para>
/// </summary>
public static class ViewLoadHook
{
    /// <summary>
    /// View vizual ağaca qoşulanda <paramref name="load"/>-u idarə olunmuş şəkildə işə salır.
    /// Konstruktorda BİR DƏFƏ çağırılır.
    /// </summary>
    public static void LoadWhenAttached(this FrameworkElement view, Func<Task> load)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(load);

        var coordinator = new ReattachLoadCoordinator(load, view.GetType().Name);
        // Handler QƏSDƏN `async` deyil — `async void` yaranmasın.
        view.Loaded += (_, _) => coordinator.OnAttached();
    }
}

/// <summary>
/// <see cref="ViewLoadHook"/>-un WPF-dən asılı OLMAYAN nüvəsi — davranış <c>FrameworkElement</c>
/// qurmadan yoxlana bilsin deyə ayrılıb.
/// </summary>
public sealed class ReattachLoadCoordinator
{
    private readonly Func<Task> _load;
    private readonly string _ownerName;
    private int _attachGeneration;
    private Task _chain = Task.CompletedTask;

    public ReattachLoadCoordinator(Func<Task> load, string ownerName = "view")
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        _ownerName = ownerName;
    }

    /// <summary>Sonuncu yükləmə zənciri — testlər gözləmək üçün istifadə edir.</summary>
    public Task Current => Volatile.Read(ref _chain);

    /// <summary>Neçə dəfə HƏQİQƏTƏN yükləmə icra olunub (buraxılanlar sayılmır).</summary>
    public int CompletedLoadCount => Volatile.Read(ref _completedLoads);

    private int _completedLoads;

    /// <summary>View ağaca qoşuldu — yükləməni növbəyə qoy.</summary>
    public void OnAttached()
    {
        var generation = Interlocked.Increment(ref _attachGeneration);
        Volatile.Write(ref _chain, RunAsync(Volatile.Read(ref _chain), generation));
    }

    private async Task RunAsync(Task previous, int generation)
    {
        // Əvvəlki yükləmənin BİTMƏSİNİ gözlə — iki yükləmə eyni kolleksiyaya paralel
        // yazmasın. Onun xətası bizim işimiz deyil (öz `catch`-ində qeyd olunub).
        try { await previous; }
        catch { /* əvvəlki zəncir öz xətasını özü qeyd edib */ }

        // Gözləyərkən daha yeni attach gəlibsə bu növbə köhnəlib: sonuncu attach onsuz da
        // işləyəcək və məhz O, doğru (yeni şirkətin) datasını gətirəcək.
        if (Volatile.Read(ref _attachGeneration) != generation) return;

        try
        {
            await _load();
            Interlocked.Increment(ref _completedLoads);
        }
        catch (Exception ex)
        {
            // WPF-də bu istisna `async void` olsaydı prosesi öldürərdi (K-10/K-11).
            Trace.WriteLine($"[ViewLoadHook {_ownerName}] yükləmə uğursuz oldu: {ex}");
        }
    }
}
