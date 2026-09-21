using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace KompasOS.UI.Services;

/// <summary>
/// WPF BAĞLANTI XƏTALARINI TUTUR — «sükutla işləməyən düymə»nin yeganə maşın-oxunan izi.
///
/// <para>
/// <b>Niyə lazım oldu.</b> Ölü düymə heç bir yerdə xəta vermir: <c>Command="{Binding X}"</c>
/// həll olunmasa WPF sadəcə əmri <c>null</c> qoyur, düymə sönür və ya basılır — heç nə
/// olmur. Jurnalda sətir yoxdur, istisna yoxdur. Sahib onları bir-bir tapıb bildirməli
/// olurdu: «çıxış işləmir», «köçürmə işləmir», «xal işləmir». Bu, iş üsulu deyil.
/// </para>
///
/// <para>
/// WPF həmin uğursuzluğu <c>PresentationTraceSources.DataBindingSource</c>-a YAZIR. Bu
/// sinif həmin mənbəyə qulaq asır və xətaları CARİ EKRANIN adı ilə toplayır. Çəkiliş
/// rejimi bütün marşrutları ardıcıl açdığı üçün bir qaçışda BÜTÜN ekranların bağlantı
/// qüsurları siyahılanır.
/// </para>
///
/// <para>
/// <b>Yalnız diaqnostikadır:</b> heç nəyi bloklamır, istifadəçiyə heç nə göstərmir və
/// produksiya axınına toxunmur. Yalnız çəkiliş/audit rejimində qoşulur — daimi qoşulsaydı
/// hər binding cəhdi əlavə iz yazardı və UI axınına lüzumsuz yük düşərdi.
/// </para>
/// </summary>
public sealed class BindingErrorRecorder : TraceListener
{
    private readonly ConcurrentQueue<string> _entries = new();
    private readonly object _gate = new();
    private string _screen = "(başlanğıc)";

    /// <summary>Hazırda hansı ekran çəkilir — xətalar bu ada yazılır.</summary>
    public void SetScreen(string screen)
    {
        lock (_gate) _screen = string.IsNullOrWhiteSpace(screen) ? "(naməlum)" : screen;
    }

    /// <summary>Toplanmış xətalar, ekran adı ilə.</summary>
    public IReadOnlyList<string> Entries => _entries.ToArray();

    private readonly System.Text.StringBuilder _pending = new();

    /// <summary>
    /// <b>MESAJ İKİ ÇAĞIRIŞDA GƏLİR.</b> <c>TraceSource</c> əvvəlcə başlığı
    /// («System.Windows.Data Error: 40 : ») <see cref="Write"/> ilə, sonra əsl mətni
    /// <see cref="WriteLine"/> ilə verir. Yalnız birincisini saxlasaydıq — ilk cəhddə
    /// belə oldu — hesabatda «Error: 40 :» yazılır, HANSI bağlantının sındığı isə
    /// görünmürdü. Ona görə parçalar yığılır və sətir bitəndə birlikdə yazılır.
    /// </summary>
    public override void Write(string? message)
    {
        if (string.IsNullOrEmpty(message)) return;
        lock (_gate) _pending.Append(message);
    }

    public override void WriteLine(string? message)
    {
        string full;
        string screen;
        lock (_gate)
        {
            _pending.Append(message ?? string.Empty);
            full = _pending.ToString().Trim();
            _pending.Clear();
            screen = _screen;
        }

        if (full.Length == 0) return;
        if (!full.Contains("System.Windows.Data Error", StringComparison.Ordinal)) return;

        _entries.Enqueue($"[{screen}] {full}");
    }

    /// <summary>
    /// Hesabat mətni — ekran üzrə qruplaşdırılmış, təkrarsız.
    ///
    /// <para>
    /// Təkrarlar atılır: eyni bağlantı `ItemsControl`-un hər sətri üçün yenidən qiymətləndirilir
    /// və bir qüsur yüzlərlə sətir yaza bilər — siyahı belə halda oxunmaz olur.
    /// </para>
    /// </summary>
    public string BuildReport()
    {
        var unique = _entries.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (unique.Count == 0)
            return "BAĞLANTI XƏTASI YOXDUR — bütün çəkilmiş ekranlarda hər binding həll olundu.";

        return $"BAĞLANTI XƏTASI: {unique.Count} fərqli hal." + Environment.NewLine
             + Environment.NewLine + string.Join(Environment.NewLine, unique);
    }

    /// <summary>
    /// İzləmə mənbəyinə qoşulur və səviyyəni <c>Warning</c>-ə qaldırır.
    ///
    /// <para>
    /// Defolt səviyyə <c>Critical</c>-dır, yəni adi «binding tapılmadı» xəbərdarlığı
    /// ÜMUMİYYƏTLƏ yazılmır — məhz bu səbəbdən qüsurlar görünməz qalırdı.
    /// </para>
    /// </summary>
    public static BindingErrorRecorder Attach()
    {
        var recorder = new BindingErrorRecorder();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(recorder);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        return recorder;
    }
}
