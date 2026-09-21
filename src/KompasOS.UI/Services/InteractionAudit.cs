using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Documents;
using System.Windows.Media;

namespace KompasOS.UI.Services;

/// <summary>
/// ÖLÜ DÜYMƏ AXTARIŞI — render olunmuş ekranda heç nə etməyən elementləri tapır.
///
/// <para>
/// <b>Niyə lazımdır.</b> Basılanda heç nə etməyən düymə nə istisna atır, nə jurnala
/// sətir yazır. <c>Command="{Binding X}"</c> həll olunmasa WPF əmri sadəcə <c>null</c>
/// qoyur — düymə görünür, kursor dəyişir, basılır, sonra sükut. Sahib onları bir-bir
/// tapıb bildirməli olurdu («çıxış işləmir», «köçürmə işləmir», «xal işləmir»). Bu, iş
/// üsulu deyil: axtarış MEXANİKİ olmalıdır.
/// </para>
///
/// <para>
/// <b><see cref="BindingErrorRecorder"/>-dan fərqi.</b> O, bağlantının SINDIĞINI tutur
/// (yolda olmayan xassə). Bu isə NƏTİCƏYƏ baxır: əmr yerindədirmi. İkisi fərqli halları
/// tutur — məsələn xassə mövcuddur, lakin həmişə <c>null</c> qaytarır: bağlantı xətası
/// YOXDUR, düymə isə ölüdür.
/// </para>
///
/// <para>
/// <b>Yalnız diaqnostika:</b> çəkiliş/audit rejimində işləyir, produksiya axınına
/// toxunmur və heç nəyi bloklamır.
/// </para>
/// </summary>
public static class InteractionAudit
{
    /// <summary>Bir tapıntı: hansı ekranda, hansı element, niyə ölüdür.</summary>
    /// <param name="Route">İlk dəfə görüldüyü marşrut.</param>
    /// <param name="Kind">Element tipi (<c>Button</c>, <c>MenuItem</c>, …).</param>
    /// <param name="Label">İstifadəçinin gördüyü mətn — hesabatın oxunaqlı hissəsi.</param>
    /// <param name="Reason">Niyə tapıntıdır.</param>
    public sealed record Finding(string Route, string Kind, string Label, string Reason);

    /// <summary>
    /// <c>Click</c> hadisəsinin qoşulub-qoşulmadığını REFLEKSİYA ilə oxuyur.
    ///
    /// <para>
    /// <b>Niyə refleksiya:</b> WPF hadisə abunələrini açıq API ilə vermir
    /// (<c>EventHandlersStore</c> internal-dır). Alternativ XAML-i mətn kimi skan etmək
    /// olardı, lakin o, run-time-da qoşulan handler-ləri (<c>+=</c>) görməzdi və adsız
    /// düyməni ekrandakı elementlə üzləşdirə bilməzdi.
    /// </para>
    ///
    /// <para>
    /// <b>Refleksiya sınarsa audit BUNU BİLDİRİR</b> (<see cref="ClickDetectionWorked"/>) —
    /// əks halda bütün düymələr «əmri yoxdur» kimi görünüb hesabatı yalanla doldurardı.
    /// </para>
    /// </summary>
    private static readonly PropertyInfo? _storeProperty =
        typeof(UIElement).GetProperty("EventHandlersStore", BindingFlags.NonPublic | BindingFlags.Instance);

    /// <summary>
    /// Ən azı bir <c>Click</c> abunəsi tapılıbmı. <c>false</c> qalsa refleksiya sınıb
    /// deməkdir — hesabat bunu AÇIQ yazır və tapıntılara etibar edilmir.
    /// </summary>
    public static bool ClickDetectionWorked { get; private set; }

    /// <summary>
    /// Pəncərənin vizual ağacını gəzib ölü elementləri qaytarır. UI axınında çağırılmalıdır.
    /// </summary>
    public static IReadOnlyList<Finding> Inspect(DependencyObject root, string route)
    {
        var findings = new List<Finding>();

        foreach (var element in Descendants(root))
        {
            switch (element)
            {
                case ButtonBase button:
                    Check(button, route, findings);
                    break;
                case MenuItem menu:
                    Check(menu, route, findings);
                    break;
            }
        }

        return findings;
    }

    private static void Check(ButtonBase button, string route, List<Finding> findings)
    {
        // Görünməyən element istifadəçi üçün mövcud deyil — «görmək = səlahiyyət»
        // qaydası ilə icazəsiz bölmələr onsuz da render olunmur.
        if (!button.IsVisible) return;

        // Kontrol şablonunun İÇİ atlanır: ComboBox-un oxu, ScrollBar-ın oxları,
        // DatePicker-in təqvim düyməsi və s. əmrlə deyil, kontrolun öz kodu ilə işləyir.
        // Fərq: ControlTemplate-dən gələn elementin `TemplatedParent`-i KONTROLDUR,
        // DataTemplate-dən gələnin isə `ContentPresenter` — yəni bizim data-driven
        // siyahılarımızdakı düymələr YOXLANILIR, kitabxana daxiliyyatı yox.
        if (button.TemplatedParent is Control) return;

        // ─── İKİ YANLIŞ MÜSBƏT, ölçülüb çıxarıldı (ilk qaçış: 117 tapıntının 117-si) ───
        //
        // 1) `DataGridColumnHeader` — başlıq düyməsidir, çeşidləməni DataGrid-in ÖZÜ
        //    edir. Əmri heç vaxt olmur və olmamalıdır. İlk qaçışda tapıntıların 116-sı
        //    məhz bunlar idi və əsl siyahını görünməz edirdi.
        if (button is System.Windows.Controls.Primitives.DataGridColumnHeader) return;

        // 2) `ToggleButton` — vəziyyət düyməsidir. Vəziyyəti BAŞQA element `ElementName`
        //    ilə oxuya bilər (nümunə: `DashboardBuilderView`-də «Widget əlavə et» —
        //    modalın `Visibility`-si düymənin `IsChecked`-inə bağlıdır). Bu bağlantı
        //    DÜYMƏDƏ deyil, MODALDA yazılır, ona görə vizual ağacdan görünmür: düymə
        //    «ölü» kimi görünür, əslində isə işləyir. Belə halı səhv bildirməkdənsə
        //    ümumiyyətlə bildirməmək düzgündür — yanlış siyahı siyahıya olan etibarı
        //    öldürür.
        if (button is ToggleButton) return;

        if (button.Command is not null) return;
        if (HasClickHandler(button)) return;

        findings.Add(new Finding(route, button.GetType().Name, Describe(button),
            "əmr də, Click abunəsi də yoxdur — basılanda HEÇ NƏ olmur"));
    }

    private static void Check(MenuItem item, string route, List<Finding> findings)
    {
        if (!item.IsVisible) return;
        // Alt-menyusu olan bənd açılış başlığıdır, əmri olmamalıdır.
        if (item.HasItems) return;
        if (item.Command is not null) return;
        if (HasClickHandler(item)) return;

        findings.Add(new Finding(route, "MenuItem", Describe(item),
            "əmr də, Click abunəsi də yoxdur — seçiləndə HEÇ NƏ olmur"));
    }

    private static bool HasClickHandler(DependencyObject element)
    {
        try
        {
            var store = _storeProperty?.GetValue(element);
            if (store is null) return false;

            var get = store.GetType().GetMethod(
                "GetRoutedEventHandlers",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

            var routedEvent = element is MenuItem ? MenuItem.ClickEvent : ButtonBase.ClickEvent;
            if (get?.Invoke(store, new object[] { routedEvent }) is not Array handlers) return false;
            if (handlers.Length == 0) return false;

            ClickDetectionWorked = true;
            return true;
        }
        catch (Exception)
        {
            // Refleksiya sınsa `ClickDetectionWorked` false qalır və hesabat xəbərdarlıq
            // yazır — səssiz yanlış nəticədən yaxşıdır.
            return false;
        }
    }

    /// <summary>
    /// Elementi istifadəçinin gördüyü kimi adlandırır. Sıra ƏHƏMİYYƏTLİDİR: mətn ən
    /// oxunaqlı, <c>x:Name</c> isə son çarədir.
    /// </summary>
    private static string Describe(FrameworkElement element)
    {
        if (element is ContentControl { Content: string text } && !string.IsNullOrWhiteSpace(text))
            return text.Trim();

        if (element is HeaderedItemsControl { Header: string header } && !string.IsNullOrWhiteSpace(header))
            return header.Trim();

        var inner = Descendants(element).OfType<TextBlock>()
            .Select(t => t.Text)
            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (inner is not null) return inner.Trim();

        if (element.ToolTip is string tip && !string.IsNullOrWhiteSpace(tip)) return $"[tooltip] {tip.Trim()}";

        var automation = AutomationProperties.GetName(element);
        if (!string.IsNullOrWhiteSpace(automation)) return $"[a11y] {automation.Trim()}";

        return string.IsNullOrWhiteSpace(element.Name) ? "(adsız, mətnsiz)" : $"[x:Name] {element.Name}";
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    /// <summary>
    /// Hesabat mətni. Tapıntılar TƏKRARSIZLAŞDIRILIR: header və yan menyu hər marşrutda
    /// yenidən render olunur, dedupe olmasaydı eyni düymə 40 dəfə sadalanardı.
    /// </summary>
    public static string BuildReport(IEnumerable<Finding> all)
    {
        var grouped = all
            .GroupBy(f => $"{f.Kind}|{f.Label}|{f.Reason}")
            .Select(g => (First: g.First(), Routes: g.Select(x => x.Route).Distinct().ToList()))
            .OrderByDescending(x => x.Routes.Count)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine("ÖLÜ DÜYMƏ AUDİTİ — render olunmuş ekranlarda heç nə etməyən elementlər");
        sb.AppendLine(new string('=', 78));
        sb.AppendLine();
        sb.AppendLine("ƏHATƏ: yalnız ekran açılanda GÖRÜNƏN elementlər. Qapalı popup-ın,");
        sb.AppendLine("açılmamış tabın və boş siyahının içindəki düymələr render olunmadığı");
        sb.AppendLine("üçün bu qaçışda yoxlanılmır. `DataGridColumnHeader` və `ToggleButton`");
        sb.AppendLine("qəsdən kənardadır (səbəb `InteractionAudit.Check` şərhindədir).");
        sb.AppendLine();

        if (!ClickDetectionWorked)
        {
            sb.AppendLine("XƏBƏRDARLIQ: heç bir `Click` abunəsi tapılmadı.");
            sb.AppendLine("Bu, ya həqiqətən belədir, ya da refleksiya yolu sınıb. İkinci halda");
            sb.AppendLine("aşağıdakı siyahı YANLIŞ MÜSBƏTLƏRLƏ doludur — əvvəlcə onu yoxlayın.");
            sb.AppendLine();
        }

        if (grouped.Count == 0)
        {
            sb.AppendLine("Tapıntı yoxdur: render olunmuş hər düymə ya əmrə, ya Click abunəsinə bağlıdır.");
            return sb.ToString();
        }

        sb.AppendLine($"Fərqli tapıntı: {grouped.Count}");
        sb.AppendLine();

        foreach (var (finding, routes) in grouped)
        {
            var where = routes.Count <= 3
                ? string.Join(", ", routes)
                : $"{string.Join(", ", routes.Take(3))} (+{routes.Count - 3} ekran)";

            sb.AppendLine($"[{finding.Kind}] «{finding.Label}»");
            sb.AppendLine($"    səbəb : {finding.Reason}");
            sb.AppendLine($"    ekran : {where}");
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
