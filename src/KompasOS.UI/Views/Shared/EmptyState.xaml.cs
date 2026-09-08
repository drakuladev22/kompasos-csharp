using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaterialDesignThemes.Wpf;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// Reusable «boş vəziyyət» kartı. XAML nümunəsi:
///   <shared:EmptyState IconKind="AccountSearchOutline"
///                       Title="İşçi tapılmadı"
///                       Message="Filterinizə uyğun işçi yoxdur — filtri sıfırlayın."
///                       ActionText="Filtri sıfırla"
///                       ActionCommand="{Binding ClearFiltersCommand}" />
/// ActionText null/empty olsa düymə heç görünmür.
/// </summary>
public partial class EmptyState : UserControl
{
    public static readonly DependencyProperty IconKindProperty = DependencyProperty.Register(
        nameof(IconKind),
        typeof(PackIconKind),
        typeof(EmptyState),
        new PropertyMetadata(PackIconKind.InboxOutline, OnIconKindChanged));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(EmptyState),
        new PropertyMetadata("Heç nə tapılmadı", OnTitleChanged));

    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message),
        typeof(string),
        typeof(EmptyState),
        new PropertyMetadata(string.Empty, OnMessageChanged));

    /// <summary>
    /// <b>Yükləmə UĞURSUZ oldu?</b> <c>true</c> olanda kart biznes iddiasını GÖSTƏRMİR.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> siyahı yüklənə bilməyəndə ekranlar yenə də boş-vəziyyət kartını
    /// çıxarırdı və o, BİLİNMƏYƏN vəziyyəti TƏSDİQLƏNMİŞ FAKT kimi təqdim edirdi:
    /// «Növbə boşdur — bütün satışlar avtomatik təyin olunub», «Filialın bütün tapşırıqları
    /// bağlanıb», «Filial yoxdur». Alt zolaqda isə eyni anda «yüklənmədi» yazırdı.
    /// İstifadəçi bunu «hər şey qaydasındadır» kimi oxuyur və YOXLAMANI DAYANDIRIR —
    /// halbuki data sadəcə gəlməyib. Səssiz yanlış məlumat boş ekrandan pisdir.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə kontrolun içində:</b> alternativ hər ekranda iki ayrı kartı
    /// <c>Visibility</c> ilə növbələşdirmək olardı — 60+ ekranda təkrar və növbətisində
    /// yenə unudulan naxış. Burada qayda BİR yerdədir.
    /// </para>
    /// </summary>
    public static readonly DependencyProperty LoadFailedProperty = DependencyProperty.Register(
        nameof(LoadFailed),
        typeof(bool),
        typeof(EmptyState),
        new PropertyMetadata(false, OnLoadFailedChanged));

    public static readonly DependencyProperty ActionTextProperty = DependencyProperty.Register(
        nameof(ActionText),
        typeof(string),
        typeof(EmptyState),
        new PropertyMetadata(null, OnActionTextChanged));

    public static readonly DependencyProperty ActionCommandProperty = DependencyProperty.Register(
        nameof(ActionCommand),
        typeof(ICommand),
        typeof(EmptyState),
        new PropertyMetadata(null, OnActionCommandChanged));

    public EmptyState()
    {
        InitializeComponent();
    }

    public PackIconKind IconKind
    {
        get => (PackIconKind)GetValue(IconKindProperty);
        set => SetValue(IconKindProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public bool LoadFailed
    {
        get => (bool)GetValue(LoadFailedProperty);
        set => SetValue(LoadFailedProperty, value);
    }

    public string? ActionText
    {
        get => (string?)GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public ICommand? ActionCommand
    {
        get => (ICommand?)GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    private static void OnIconKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyState c) c.IconGlyph.Kind = (PackIconKind)e.NewValue;
    }

    private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyState c) c.TitleText.Text = (string)e.NewValue ?? string.Empty;
    }

    private static void OnMessageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyState c) c.MessageText.Text = (string)e.NewValue ?? string.Empty;
    }

    /// <summary>
    /// Uğursuzluq rejiminə keçid. Orijinal mətnlər SAXLANILIR ki, uğurlu təkrar yükləmədən
    /// sonra kart öz normal görkəminə qayıtsın — əks halda bir uğursuzluq ekranı
    /// həmişəlik «yüklənmədi» vəziyyətində qoyardı.
    /// </summary>
    private static void OnLoadFailedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not EmptyState c) return;

        if ((bool)e.NewValue)
        {
            c.IconGlyph.Kind = PackIconKind.CloudAlertOutline;
            c.TitleText.Text = "Siyahı yüklənmədi";
            c.MessageText.Text =
                "Bu bölmənin məlumatı gətirilə bilmədi, ona görə burada nə olduğu BİLİNMİR. "
                + "Yenidən cəhd edin; problem davam edərsə jurnala baxın.";
            // Əməliyyat düyməsi gizlədilir: «yeni əlavə et» təklifi uğursuz yükləmədən
            // sonra yanlış istiqamətdir — əvvəlcə siyahının açılması lazımdır.
            c.ActionButton.Visibility = Visibility.Collapsed;
            return;
        }

        c.IconGlyph.Kind = c.IconKind;
        c.TitleText.Text = c.Title ?? string.Empty;
        c.MessageText.Text = c.Message ?? string.Empty;
        c.ActionButton.Visibility =
            string.IsNullOrWhiteSpace(c.ActionText) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void OnActionTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not EmptyState c) return;
        var text = e.NewValue as string;
        c.ActionButton.Content = text ?? string.Empty;
        c.ActionButton.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void OnActionCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyState c) c.ActionButton.Command = e.NewValue as ICommand;
    }
}
