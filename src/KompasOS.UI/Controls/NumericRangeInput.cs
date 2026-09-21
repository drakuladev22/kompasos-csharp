using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KompasOS.UI.Controls;

/// <summary>
/// Mətn xanasına YALNIZ verilmiş aralıqdakı tam ədədin yazılmasına imkan verir.
///
/// <para>
/// <b>Nə sınmışdı.</b> KPI balı sərbəst <c>TextBox</c> idi: «9», «-3», «abc» yazmaq olurdu.
/// Rəqəm olmayan dəyər WPF bağlantısında SÜKUTLA uğursuz olur — xana yazılanı göstərir,
/// model isə köhnə dəyərdə qalır. Yəni qiymətləndirən «9 yazdım» deyir, sistemdə başqa
/// rəqəm qeyd olunur. Aralıqdan kənar rəqəm isə göndərişdə süzülüb sükutla atılırdı.
/// </para>
///
/// <para>
/// <b>Niyə qapı BURADA, yalnız domendə deyil.</b> Domen qapısı
/// (<c>PerformanceReview.KpiScoreMin/Max</c>) qalır və əsl zəmanət odur. Bu isə erqonomika
/// qatıdır: səhvi mümkün etməmək, sonra izah etməkdən yaxşıdır.
/// </para>
///
/// <para>
/// <b>Üç yol da bağlanır</b> — klaviatura (<c>PreviewTextInput</c>), yapışdırma
/// (<c>DataObject.Pasting</c>) və boşluq düyməsi. Sonuncu ayrıca lazımdır: WPF-də boşluq
/// <c>PreviewTextInput</c>-a HƏMİŞƏ düşmür, ona görə yalnız mətn filtri qoysaq xanaya
/// boşluq daxil ola bilər.
/// </para>
///
/// <para>
/// Xananın BOŞ qalmasına icazə verilir — «bal verilməyib» halı budur. Boş mətnin modeldə
/// hansı dəyərə düşməsi bağlantının işidir (bax <see cref="ZeroToEmptyConverter"/>).
/// </para>
/// </summary>
public static class NumericRangeInput
{
    public static readonly DependencyProperty MinProperty =
        DependencyProperty.RegisterAttached(
            "Min", typeof(int), typeof(NumericRangeInput),
            new PropertyMetadata(int.MinValue, OnRangeChanged));

    public static readonly DependencyProperty MaxProperty =
        DependencyProperty.RegisterAttached(
            "Max", typeof(int), typeof(NumericRangeInput),
            new PropertyMetadata(int.MaxValue, OnRangeChanged));

    public static void SetMin(DependencyObject element, int value) => element.SetValue(MinProperty, value);
    public static int GetMin(DependencyObject element) => (int)element.GetValue(MinProperty);

    public static void SetMax(DependencyObject element, int value) => element.SetValue(MaxProperty, value);
    public static int GetMax(DependencyObject element) => (int)element.GetValue(MaxProperty);

    private static void OnRangeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;

        // İki xassə ayrı-ayrı təyin olunur (Min sonra Max) — hər dəfə yenidən abunə
        // olmamaq üçün əvvəlcə çıxarılır. Eyni işləyiciyə iki dəfə abunə olsaq, hər
        // simvol iki dəfə yoxlanardı və yapışdırma iki dəfə kəsilərdi.
        box.PreviewTextInput -= OnPreviewTextInput;
        box.PreviewKeyDown -= OnPreviewKeyDown;
        DataObject.RemovePastingHandler(box, OnPaste);

        box.PreviewTextInput += OnPreviewTextInput;
        box.PreviewKeyDown += OnPreviewKeyDown;
        DataObject.AddPastingHandler(box, OnPaste);
    }

    private static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox box) return;
        e.Handled = !IsAcceptable(box, ResultOf(box, e.Text));
    }

    /// <summary>Boşluq <c>PreviewTextInput</c>-a düşməyə bilər — ayrıca bağlanır.</summary>
    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space) e.Handled = true;
    }

    private static void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox box) return;

        var pasted = e.DataObject.GetDataPresent(DataFormats.UnicodeText)
            ? e.DataObject.GetData(DataFormats.UnicodeText) as string
            : null;

        if (pasted is null || !IsAcceptable(box, ResultOf(box, pasted)))
            e.CancelCommand();
    }

    /// <summary>Daxiletmədən SONRA xananın mətni nə olacaq — seçili hissə əvəzlənir.</summary>
    private static string ResultOf(TextBox box, string incoming)
    {
        var text = box.Text ?? string.Empty;
        var start = box.SelectionStart;
        var length = Math.Min(box.SelectionLength, Math.Max(0, text.Length - start));
        return text.Remove(start, length).Insert(start, incoming);
    }

    private static bool IsAcceptable(TextBox box, string candidate)
    {
        // Boş = «dəyər verilməyib». Silməyə icazə verilməsəydi, səhv yazılmış balı
        // düzəltmək üçün xananı tamamilə təmizləmək mümkün olmazdı.
        if (candidate.Length == 0) return true;

        // Mənfi işarə yalnız aralıq mənfiyə icazə verirsə. Tək «-» hələ rəqəm deyil,
        // lakin yazmağın ORTASIDIR — bloklasaq mənfi ədəd ümumiyyətlə yazıla bilməzdi.
        var min = GetMin(box);
        if (candidate == "-") return min < 0;

        if (!candidate.All(ch => char.IsAsciiDigit(ch) || ch == '-')) return false;
        if (!int.TryParse(candidate, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            return false;

        return value >= min && value <= GetMax(box);
    }
}
