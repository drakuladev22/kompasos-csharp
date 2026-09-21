using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Xəta/xəbərdarlıq/təsdiq dialoqu — <see cref="MessageBox"/>-un əvəzi.
///
/// <para>
/// <b>Nə sınmışdı (görüntü):</b> proqram 109 yerdə Windows-un öz <c>MessageBox</c>-unu
/// açırdı. O, sistem pəncərəsidir: açıq boz fon, sistem şrifti, kvadrat düymələr, sistem
/// ikonu — yəni tətbiqin qaranlıq Liquid Glass səthinin ORTASINDA tamamilə yad bir kvadrat.
/// Üstəlik mövzu (light/dark) və brend rəngi ona TƏSİR ETMİR.
/// </para>
///
/// <para>
/// <b>Niyə imza eyni saxlanılıb:</b> metodlar <c>MessageBox.Show</c> ilə HƏRFİ-HƏRFİNƏ eyni
/// parametrləri və <see cref="MessageBoxResult"/> qaytarır. Beləliklə 109 çağırış yerində
/// yalnız TİP ADI dəyişir — məntiq toxunulmur, yəni əvəzləmə davranış riski gətirmir.
/// </para>
///
/// <para>
/// <b>Modal QALIR.</b> Dialoq <c>ShowDialog</c> ilə açılır: səhv mesajı arxa fona düşüb
/// oxunmadan itməməlidir. Scrim-ə klik də bağlamır — yalnız düymə bağlayır.
/// </para>
/// </summary>
public partial class KompasDialog : Window
{
    private MessageBoxResult _result = MessageBoxResult.None;

    private KompasDialog()
    {
        InitializeComponent();

        // Sahib pəncərə ekranda mərkəzləşdirmə üçün lazımdır. Yoxdursa (erkən boot,
        // skrinşot rejimi) ekranın mərkəzinə düşür — istisna atmır.
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? Application.Current?.MainWindow;
        if (owner is not null && !ReferenceEquals(owner, this) && owner.IsVisible)
            Owner = owner;
        else
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    // ─────────────────────────── MessageBox-uyğun API ───────────────────────────

    /// <summary>
    /// DÜYMƏ AUDİTİ REJİMİ — dialoq modal açılmır, mətni <see cref="LastAuditedMessage"/>-ə
    /// yazılır. Yalnız <c>--press-buttons</c> diaqnostikası qoyur; produksiyada həmişə
    /// <c>false</c>-dur.
    /// </summary>
    public static bool AutoDismissForAudit { get; set; }

    /// <summary>Audit rejimində göstərilməyən sonuncu dialoqun mətni.</summary>
    public static string? LastAuditedMessage { get; set; }

    public static MessageBoxResult Show(string messageBoxText) =>
        Show(messageBoxText, string.Empty, MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(string messageBoxText, string caption) =>
        Show(messageBoxText, caption, MessageBoxButton.OK, MessageBoxImage.None);

    public static MessageBoxResult Show(
        string messageBoxText, string caption, MessageBoxButton button) =>
        Show(messageBoxText, caption, button, MessageBoxImage.None);

    public static MessageBoxResult Show(
        string messageBoxText, string caption, MessageBoxButton button, MessageBoxImage icon) =>
        Show(messageBoxText, caption, button, icon, MessageBoxResult.None);

    /// <param name="defaultResult">
    /// Dialoq düymə basılmadan bağlanarsa (Escape) qaytarılan nəticə. <c>MessageBox</c> ilə
    /// eyni semantika — təsdiq axınlarında bu, «Yox» olmalıdır ki, Escape təsadüfən
    /// təsdiq kimi oxunmasın.
    /// </param>
    public static MessageBoxResult Show(
        string messageBoxText, string caption, MessageBoxButton button,
        MessageBoxImage icon, MessageBoxResult defaultResult) =>
        Show(null, messageBoxText, caption, button, icon, defaultResult);

    // ── Sahib pəncərəli variantlar (kiosk pəncərəsi öz dialoqunu özünə bağlayır) ──

    public static MessageBoxResult Show(
        Window? owner, string messageBoxText, string caption,
        MessageBoxButton button, MessageBoxImage icon) =>
        Show(owner, messageBoxText, caption, button, icon, MessageBoxResult.None);

    public static MessageBoxResult Show(
        Window? owner, string messageBoxText, string caption, MessageBoxButton button,
        MessageBoxImage icon, MessageBoxResult defaultResult)
    {
        var dialog = new KompasDialog();

        // AÇIQ verilən sahib avtomatik seçimi ƏVƏZ EDİR: kiosk tam ekran rejimindədir və
        // dialoq başqa pəncərəyə bağlansaydı kiosk-un ARXASINDA açıla bilərdi.
        if (owner is not null && !ReferenceEquals(owner, dialog) && owner.IsVisible)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        dialog._result = defaultResult;
        dialog.Compose(messageBoxText, caption, button, icon);

        // ─── DÜYMƏ AUDİTİ REJİMİ: dialoq göstərilmir, MƏTNİ yazılır ───
        //
        // `ShowDialog()` modaldır — dispatcher-i BLOKLAYIR və insan «OK» basana qədər
        // qaytarmır. Düymə auditi yüzlərlə düyməni ardıcıl basır; ilk təsdiq dialoqu
        // bütün gəzintini əbədi dondurardı.
        //
        // Susdurmaq DEYİL: mətn `LastAuditedMessage`-ə yazılır və hesabata düşür, yəni
        // düymənin NƏ DEDİYİ görünür. Rejim yalnız `--press-buttons` ilə açılır və
        // produksiya axınına toxunmur.
        if (AutoDismissForAudit)
        {
            LastAuditedMessage = string.IsNullOrWhiteSpace(caption)
                ? messageBoxText
                : $"{caption}: {messageBoxText}";
            return defaultResult;
        }

        dialog.ShowDialog();
        return dialog._result;
    }

    // ─────────────────────────── qurulma ───────────────────────────

    private void Compose(string message, string caption, MessageBoxButton button, MessageBoxImage icon)
    {
        // `Window.Title` görünmür (WindowStyle=None), amma Alt+Tab və avtomatlaşdırma
        // ağacı üçün doğru qalmalıdır.
        var title = string.IsNullOrWhiteSpace(caption) ? "KompasOS" : caption;
        Title = title;
        TitleText.Text = title;

        MessageText.Text = message ?? string.Empty;
        MessageText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;

        ApplyIcon(icon);
        BuildButtons(button);
    }

    /// <summary>
    /// İkon və onun rəngi. <b>Rəng semantikadır:</b> problem qırmızı, xəbərdarlıq sarı,
    /// sual/məlumat mavi — istifadəçi mətni oxumadan hadisənin ağırlığını görməlidir.
    /// </summary>
    private void ApplyIcon(MessageBoxImage icon)
    {
        var (kind, token) = icon switch
        {
            MessageBoxImage.Error => (PackIconKind.AlertOctagonOutline, "Status.Problem"),
            // `Status.Diqqət` (kəhrəba), `Status.Gözləmə` DEYİL: sonuncu BOZDUR (#6B7280) və
            // «gözləyir» vəziyyəti üçündür. Xəbərdarlıq ikonu boz olsaydı diqqət çəkmək
            // funksiyasını itirərdi — istifadəçi onu sadəcə ikinci dərəcəli mətn sanardı.
            MessageBoxImage.Warning => (PackIconKind.AlertOutline, "Status.Diqqət"),
            MessageBoxImage.Question => (PackIconKind.HelpCircleOutline, "Status.Məlumat"),
            MessageBoxImage.Information => (PackIconKind.InformationOutline, "Status.Məlumat"),
            _ => (PackIconKind.InformationOutline, "Status.Məlumat"),
        };

        KindIcon.Kind = kind;

        var brush = TryFindResource(token) as Brush;
        if (brush is null)
        {
            // Mövzu resursu tapılmadısa ikon GİZLƏNMİR — rəngsiz göstərilir. Gizlətmək
            // dialoqun ağırlıq siqnalını tamamilə itirərdi.
            IconChip.Background = Brushes.Transparent;
            return;
        }

        KindIcon.Foreground = brush;

        // Çip fonu eyni rəngin şəffaf variantıdır — ayrıca token yaratmadan.
        if (brush is SolidColorBrush solid)
        {
            var c = solid.Color;
            IconChip.Background = new SolidColorBrush(Color.FromArgb(0x28, c.R, c.G, c.B));
        }
    }

    private void BuildButtons(MessageBoxButton button)
    {
        switch (button)
        {
            case MessageBoxButton.OKCancel:
                AddButton("Ləğv et", MessageBoxResult.Cancel, primary: false);
                AddButton("OK", MessageBoxResult.OK, primary: true);
                break;

            case MessageBoxButton.YesNo:
                AddButton("Xeyr", MessageBoxResult.No, primary: false);
                AddButton("Bəli", MessageBoxResult.Yes, primary: true);
                break;

            case MessageBoxButton.YesNoCancel:
                AddButton("Ləğv et", MessageBoxResult.Cancel, primary: false);
                AddButton("Xeyr", MessageBoxResult.No, primary: false);
                AddButton("Bəli", MessageBoxResult.Yes, primary: true);
                break;

            default:
                AddButton("Bağla", MessageBoxResult.OK, primary: true);
                break;
        }
    }

    private void AddButton(string caption, MessageBoxResult result, bool primary)
    {
        var button = new Button
        {
            Content = caption,
            Style = (Style?)TryFindResource(primary ? "Button.Primary" : "Button.Ghost"),
            Margin = new Thickness(8, 0, 0, 0),
            MinWidth = 96,
        };

        // Əsas düymə həm defolt (Enter), həm də fokusludur; ləğv düyməsi Escape-ə bağlıdır.
        // Klaviatura ilə işləyən operator siçana uzanmamalıdır.
        if (primary) { button.IsDefault = true; button.Focus(); }
        if (result is MessageBoxResult.Cancel or MessageBoxResult.No) button.IsCancel = true;

        button.Click += (_, _) =>
        {
            _result = result;
            DialogResult = true;
        };

        Buttons.Children.Add(button);
    }

    /// <summary>
    /// Esc dialoqu ləğv edir.
    ///
    /// <para>
    /// <b>Niyə əl ilə yazılır:</b> pəncərə <c>WindowStyle="None"</c>-dur, yəni native «X»
    /// düyməsi yoxdur; kənara klikləyib bağlamaq da götürülüb (pəncərə artıq kart
    /// ölçüsündədir, «kənar» qalmayıb). Esc olmasaydı yeganə çıxış «Ləğv et» düyməsi
    /// olardı — klaviatura ilə işləyən istifadəçi üçün tələ.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə <c>IsCancel="True"</c> deyil:</b> o, düymənin <c>Click</c>-ini atəşləyir və
    /// WPF ƏLAVƏ olaraq özü <c>DialogResult</c>-u qoyur. Mövcud <c>Cancel_Click</c>
    /// handler-lərimiz onu onsuz da qoyur — ikinci təyinat artıq bağlanmış pəncərədə
    /// <c>InvalidOperationException</c> atır. Bir yol seçilir, iki yol deyil.
    /// </para>
    /// </summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e is not null && e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
            return;
        }
        base.OnPreviewKeyDown(e!);
    }
}
