using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KompasOS.UI.Controls.HaulixShell;

/// <summary>
/// Başlıqdakı şirkət seçicisinin elementi.
///
/// <para>
/// <b>Niyə ayrıca record, <c>IRootControlTenantDirectory</c>-nin tuple-i deyil:</b> həmin
/// interfeys <c>(Guid TenantId, string CompanyName, string Status)</c> qaytarır və
/// <c>ValueTuple</c>-ın üzvləri PROPERTY deyil, FIELD-dir. WPF binding yalnız property
/// oxuyur — tuple-i birbaşa bind etsək siyahı SÜKUTLA boş görünərdi (xəta da verməzdi).
/// Bağlayan tərəf tuple-ləri bura köçürməlidir.
/// </para>
/// </summary>
public sealed record CompanyOption(Guid TenantId, string CompanyName, string Status);

/// <summary>
/// Haulix üst pane: 64px hündürlük, loqo (32) | ŞİRKƏT seçicisi (yalnız vendor Root) |
/// axtarış (max 420, defolt GİZLİ) | bildiriş bell + CountBadge | tema keçidi | avatar.
/// Axtarış yalnız <see cref="SearchCommand"/> bağlananda görünür (bax
/// <see cref="IsSearchEnabled"/>) — funksional olmayan boş qutu göstərilmir.
///
/// <para>
/// Komponent SAF GÖRÜNÜŞdür: nə <c>ICurrentActorContext</c>, nə <c>INavigationService</c>,
/// nə də <c>IRootControlTenantDirectory</c> haqqında bilir. Bütün məlumat DP-lər və
/// deleqatlar vasitəsilə gəlir, seçim isə hadisə ilə geri verilir.
/// </para>
/// </summary>
public partial class AppHeader : UserControl
{
    public static readonly DependencyProperty UserRoleProperty = DependencyProperty.Register(
        nameof(UserRole), typeof(string), typeof(AppHeader),
        new PropertyMetadata(string.Empty, OnUserRoleChanged));

    public static readonly DependencyProperty IsSearchEnabledProperty = DependencyProperty.Register(
        nameof(IsSearchEnabled), typeof(bool), typeof(AppHeader),
        new PropertyMetadata(false, OnIsSearchEnabledChanged));

    public static readonly DependencyProperty LogoSourceProperty = DependencyProperty.Register(
        nameof(LogoSource), typeof(ImageSource), typeof(AppHeader),
        new PropertyMetadata(null, OnLogoSourceChanged));

    public static readonly DependencyProperty UnreadCountProperty = DependencyProperty.Register(
        nameof(UnreadCount), typeof(int), typeof(AppHeader),
        new PropertyMetadata(0, OnUnreadCountChanged));

    public static readonly DependencyProperty UserInitialsProperty = DependencyProperty.Register(
        nameof(UserInitials), typeof(string), typeof(AppHeader),
        new PropertyMetadata(string.Empty, OnUserInitialsChanged));

    public static readonly DependencyProperty UserNameProperty = DependencyProperty.Register(
        nameof(UserName), typeof(string), typeof(AppHeader),
        new PropertyMetadata(string.Empty, OnUserNameChanged));

    /// <summary>
    /// Avatarda göstərilən profil şəkli (<c>employees.profile_photo_url</c>).
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <see cref="Views.Shared.AvatarControl"/> şəkil dəstəkləyirdi,
    /// lakin header ona YALNIZ hərfləri ötürürdü — yəni şəkil bazada olsa da yuxarı
    /// sağda heç vaxt görünmürdü. Bağlanmayan bir xassə nə xəta, nə boş çərçivə verir:
    /// hərflər düzgün göründüyü üçün hər şey işlək sanılır.
    /// </para>
    ///
    /// <para>
    /// <c>null</c> olanda avatar hərflərə düşür — şəkli olmayan istifadəçinin halı budur.
    /// </para>
    /// </summary>
    public static readonly DependencyProperty UserPhotoProperty = DependencyProperty.Register(
        nameof(UserPhoto), typeof(ImageSource), typeof(AppHeader),
        new PropertyMetadata(null, OnUserPhotoChanged));

    public static readonly DependencyProperty SearchTextProperty = DependencyProperty.Register(
        nameof(SearchText), typeof(string), typeof(AppHeader),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSearchTextChanged));

    public static readonly DependencyProperty SearchCommandProperty = DependencyProperty.Register(
        nameof(SearchCommand), typeof(ICommand), typeof(AppHeader),
        new PropertyMetadata(null));

    /// <summary>
    /// Avatar blokuna klikləndikdə işə düşən əmr — profil ekranını açır.
    ///
    /// <para>
    /// <b>Niyə DP, birbaşa naviqasiya deyil:</b> <c>AppHeader</c> saf görünüş komponentidir və
    /// <c>INavigationService</c>-i tanımır. Route adını da bilmir — onu bağlayan tərəf
    /// (<c>MainWindow</c>) verir. Beləliklə komponent Shell-dən kənarda (test, dizayner) da
    /// qurula bilir.
    /// </para>
    /// <para>
    /// <b>Əmr bağlanmayıbsa blok kliklənən görünmür</b> (<see cref="IsProfileClickable"/>) —
    /// heç nə etməyən düymə istifadəçini aldadır.
    /// </para>
    /// </summary>
    public static readonly DependencyProperty ProfileCommandProperty = DependencyProperty.Register(
        nameof(ProfileCommand), typeof(ICommand), typeof(AppHeader),
        new PropertyMetadata(null, OnProfileCommandChanged));

    /// <summary><see cref="ProfileCommand"/>-a ötürülən parametr (route adı).</summary>
    public static readonly DependencyProperty ProfileCommandParameterProperty = DependencyProperty.Register(
        nameof(ProfileCommandParameter), typeof(object), typeof(AppHeader),
        new PropertyMetadata(null));

    public ICommand? ProfileCommand
    {
        get => (ICommand?)GetValue(ProfileCommandProperty);
        set => SetValue(ProfileCommandProperty, value);
    }

    public object? ProfileCommandParameter
    {
        get => GetValue(ProfileCommandParameterProperty);
        set => SetValue(ProfileCommandParameterProperty, value);
    }

    private static void OnProfileCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not AppHeader h) return;

        var clickable = e.NewValue is ICommand;
        h.ProfileButton.IsHitTestVisible = clickable;
        h.ProfileButton.Cursor = clickable ? System.Windows.Input.Cursors.Hand : null;
        h.ProfileButton.ToolTip = clickable ? "Profilim" : null;
    }

    // ─────────────────────── ŞİRKƏT SEÇİCİSİ ───────────────────────

    /// <summary>
    /// Seçicinin GÖRÜNMƏSİ. Defolt <c>false</c> — «GÖRMƏK = SƏLAHİYYƏTİN OLMASI»:
    /// adi (tenant) istifadəçinin seçəcəyi şirkət yoxdur, ona görə element disabled
    /// deyil, TAMAMİLƏ yaradılmır (<c>Collapsed</c> → `Auto` sütun 0 px tutur və
    /// axtarış/sağ blok sıxılmır).
    /// </summary>
    public static readonly DependencyProperty IsCompanyPickerVisibleProperty = DependencyProperty.Register(
        nameof(IsCompanyPickerVisible), typeof(bool), typeof(AppHeader),
        new PropertyMetadata(false, OnIsCompanyPickerVisibleChanged));

    /// <summary>Seçim siyahısı — <see cref="CompanyOption"/> elementləri.</summary>
    public static readonly DependencyProperty CompaniesProperty = DependencyProperty.Register(
        nameof(Companies), typeof(IEnumerable), typeof(AppHeader),
        new PropertyMetadata(null, OnCompaniesChanged));

    /// <summary>
    /// Cari seçim. <c>null</c> → düymə AÇIQ ÇAĞIRIŞ göstərir («Şirkət seçin», aksent
    /// rəngdə) — boş və mənasız görünmür.
    /// </summary>
    public static readonly DependencyProperty SelectedCompanyProperty = DependencyProperty.Register(
        nameof(SelectedCompany), typeof(CompanyOption), typeof(AppHeader),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnSelectedCompanyChanged));

    public bool IsCompanyPickerVisible
    {
        get => (bool)GetValue(IsCompanyPickerVisibleProperty);
        set => SetValue(IsCompanyPickerVisibleProperty, value);
    }

    public IEnumerable? Companies
    {
        get => (IEnumerable?)GetValue(CompaniesProperty);
        set => SetValue(CompaniesProperty, value);
    }

    public CompanyOption? SelectedCompany
    {
        get => (CompanyOption?)GetValue(SelectedCompanyProperty);
        set => SetValue(SelectedCompanyProperty, value);
    }

    /// <summary>
    /// İstifadəçi seçim etdikdə atəşlənir; <c>null</c> = «seçimi ləğv et».
    /// Bağlayan tərəf burada <c>ICurrentActorContext.SetActingTenant(...)</c> çağırır.
    ///
    /// <para>
    /// <b>Niyə hadisə, birbaşa çağırış deyil:</b> komponent <c>ICurrentActorContext</c>-i
    /// tanımır. Hadisə həm də <see cref="SelectedCompany"/> DP-sindən AYRI lazımdır —
    /// DP-ni bağlayan tərəf proqram yolu ilə də dəyişə bilər (məsələn sessiya
    /// bərpasında) və bu, istifadəçi seçimi kimi qəbul edilməməlidir.
    /// </para>
    /// </summary>
    public event EventHandler<CompanyOption?>? CompanySelected;

    /// <summary>
    /// Şirkət siyahısının mənbəyi — bildiriş qutusundakı naxışın eynisi.
    ///
    /// <para>
    /// <b>Niyə deleqat, əvvəlcədən doldurulmuş DP deyil:</b> siyahı DB-dən gəlir və
    /// yeni müştəri şirkəti əlavə oluna bilər. Açılışda bir dəfə oxusaydıq, vendor yeni
    /// şirkəti siyahıda GÖRMƏZDİ və səbəbini də bilməzdi. Popup hər açılanda yenilənir.
    /// Təyin edilməyibsə <see cref="Companies"/> DP-si olduğu kimi göstərilir.
    /// </para>
    /// </summary>
    public Func<CancellationToken, Task<IReadOnlyList<CompanyOption>>>? CompanySource { get; set; }

    /// <summary>Eyni anda iki yükləmə getməsin.</summary>
    private bool _companyLoading;

    public AppHeader()
    {
        InitializeComponent();

        // İLKİN VƏZİYYƏT KODDAN QURULUR, XAML defoltundan YOX.
        // DP callback-i yalnız qiymət DƏYİŞƏNDƏ işləyir: DP defoltu ilə eyni qiymət
        // təyin edilsə callback heç vaxt çağırılmır və görünüş şablonda yazılmış
        // ilkin dəyərdə ilişib qalır. Bu, DP ilə vizual arasında sükutlu uyğunsuzluq
        // deməkdir. Burada hər ikisini bir mənbədən qururuq.
        ApplyCompanyPickerVisibility();
        ApplyCompanySelectionVisual();
    }

    private static void OnIsCompanyPickerVisibleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h) h.ApplyCompanyPickerVisibility();
    }

    private void ApplyCompanyPickerVisibility()
    {
        var visible = IsCompanyPickerVisible;
        CompanyPickerHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // Gizlədiləndə açıq qalmış popup ekranda asılı qalmamalıdır (məsələn vendor
        // popup açıq ikən çıxış edir — seçici yox olur, panel isə havada qalardı).
        if (!visible) CompanyPopup.IsOpen = false;
    }

    private static void OnCompaniesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h) h.ShowCompanies(e.NewValue as IEnumerable);
    }

    private static void OnSelectedCompanyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h) h.ApplyCompanySelectionVisual();
    }

    /// <summary>
    /// Seçim varsa: neytral mətn = şirkət adı. Seçim yoxdursa: AKSENT rəngdə «Şirkət seçin»
    /// — vendor nəyi etməli olduğunu düymənin özündən oxuyur.
    /// </summary>
    private void ApplyCompanySelectionVisual()
    {
        var selected = SelectedCompany;
        var hasSelection = selected is not null;

        CompanyText.Text = hasSelection ? selected!.CompanyName : "Şirkət seçin";

        var brushKey = hasSelection ? "Text.Primary" : "Accent.Primary";
        var brush = TryFindResource(brushKey) as Brush;
        CompanyText.Foreground = brush;
        CompanyIcon.Foreground = brush;
        CompanyIcon.Kind = hasSelection
            ? MaterialDesignThemes.Wpf.PackIconKind.OfficeBuildingOutline
            : MaterialDesignThemes.Wpf.PackIconKind.OfficeBuildingMarkerOutline;

        CompanyButton.ToolTip = hasSelection
            ? $"Cari şirkət: {selected!.CompanyName} — dəyişmək üçün klikləyin"
            : "İşlədiyiniz şirkəti seçin";

        ClearCompanyButton.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// <b>Bütün gövdə <c>try</c> ilə örtülüb — bu, <c>async void</c> olduğu üçün ŞƏRTDİR.</b>
    /// WPF hadisə handler-i <c>Task</c> qaytara bilmir; tutulmamış istisna isə burada
    /// <c>SynchronizationContext</c> üzərindən yenidən atılır və PROSESİ ÇÖKDÜRÜR — sadəcə
    /// bir düymənin işləməməsi ilə bitmir.
    /// </summary>
    private async void CompanyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (CompanyPopup.IsOpen)
            {
                CompanyPopup.IsOpen = false;
                return;
            }

            CompanyPopup.IsOpen = true;
            await ReloadCompaniesAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"Şirkət siyahısı açılmadı: {ex}");
        }
    }

    private async Task ReloadCompaniesAsync()
    {
        if (_companyLoading) return;
        _companyLoading = true;
        try
        {
            CompanyError.Visibility = Visibility.Collapsed;

            if (CompanySource is null)
            {
                ShowCompanies(Companies);
                return;
            }

            var items = await CompanySource(CancellationToken.None).ConfigureAwait(true);
            Companies = items;   // DP-ni də yenilə ki, mənbə ilə göstərilən eyni qalsın
            ShowCompanies(items);
        }
        catch (Exception ex)
        {
            // BOŞ SİYAHI GÖSTƏRİLMİR. «Şirkət yoxdur» ilə «siyahını oxuya bilmədim»
            // fərqli hallardır; ikincisini birinci kimi göstərmək problemi gizlədir və
            // vendor səbəbsiz boş ekrana baxır.
            ShowCompanies(Array.Empty<CompanyOption>());
            CompanyEmptyState.Visibility = Visibility.Collapsed;
            CompanyError.Text = $"Şirkət siyahısı yüklənmədi: {ex.Message}";
            CompanyError.Visibility = Visibility.Visible;
        }
        finally { _companyLoading = false; }
    }

    private void ShowCompanies(IEnumerable? items)
    {
        CompanyList.ItemsSource = items;
        var any = false;
        if (items is not null)
        {
            foreach (var _ in items) { any = true; break; }
        }
        CompanyList.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        CompanyEmptyState.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CompanyItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not CompanyOption option) return;
        CompanyPopup.IsOpen = false;
        SelectedCompany = option;
        CompanySelected?.Invoke(this, option);
    }

    private void ClearCompany_Click(object sender, RoutedEventArgs e)
    {
        CompanyPopup.IsOpen = false;
        SelectedCompany = null;
        CompanySelected?.Invoke(this, null);
    }

    public ImageSource? LogoSource
    {
        get => (ImageSource?)GetValue(LogoSourceProperty);
        set => SetValue(LogoSourceProperty, value);
    }

    public int UnreadCount
    {
        get => (int)GetValue(UnreadCountProperty);
        set => SetValue(UnreadCountProperty, value);
    }

    public string UserInitials
    {
        get => (string)GetValue(UserInitialsProperty);
        set => SetValue(UserInitialsProperty, value);
    }

    public string UserName
    {
        get => (string)GetValue(UserNameProperty);
        set => SetValue(UserNameProperty, value);
    }

    /// <inheritdoc cref="UserPhotoProperty"/>
    public ImageSource? UserPhoto
    {
        get => (ImageSource?)GetValue(UserPhotoProperty);
        set => SetValue(UserPhotoProperty, value);
    }

    /// <summary>Avatarın yanındakı İKİNCİ sətir — rol adı (referansdakı «Admin» sətri).</summary>
    public string UserRole
    {
        get => (string)GetValue(UserRoleProperty);
        set => SetValue(UserRoleProperty, value);
    }

    /// <summary>
    /// Qlobal axtarış sahəsinin görünməsi. Defolt <c>false</c>: heç bir şey axtarmayan
    /// qutu istifadəçini aldadır. Real axtarış <see cref="SearchCommand"/>-a bağlananda
    /// çağıran tərəf bunu <c>true</c> edir.
    /// </summary>
    public bool IsSearchEnabled
    {
        get => (bool)GetValue(IsSearchEnabledProperty);
        set => SetValue(IsSearchEnabledProperty, value);
    }

    public string SearchText
    {
        get => (string)GetValue(SearchTextProperty);
        set => SetValue(SearchTextProperty, value);
    }

    public ICommand? SearchCommand
    {
        get => (ICommand?)GetValue(SearchCommandProperty);
        set => SetValue(SearchCommandProperty, value);
    }

    private static void OnLogoSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h && e.NewValue is ImageSource s) h.LogoImage.Source = s;
    }

    private static void OnUnreadCountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h) h.UnreadPill.Count = (int)e.NewValue;
    }

    private static void OnUserInitialsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h) h.Avatar.Initials = (string)e.NewValue ?? string.Empty;
    }

    private static void OnUserPhotoChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h) h.Avatar.ImageSource = e.NewValue as ImageSource;
    }

    private static void OnUserNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not AppHeader h) return;
        var name = e.NewValue as string ?? string.Empty;
        h.Avatar.ToolTip = name;
        h.UserNameText.Text = name;
        // Ad yoxdursa sətir tamamilə çıxarılır — boş sətir rol sətrini aşağı sürüşdürüb
        // avatarla mərkəzləməni pozur.
        h.UserNameText.Visibility = string.IsNullOrWhiteSpace(name)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private static void OnUserRoleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not AppHeader h) return;
        var role = e.NewValue as string ?? string.Empty;
        h.UserRoleText.Text = role;
        h.UserRoleText.Visibility = string.IsNullOrWhiteSpace(role)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private static void OnIsSearchEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h)
            h.SearchShell.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void OnSearchTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AppHeader h && !string.Equals(h.SearchBox.Text, (string)e.NewValue, System.StringComparison.Ordinal))
            h.SearchBox.Text = (string)e.NewValue ?? string.Empty;
    }

    /// <summary>
    /// Bildiriş qutusunun mənbəyi. Komponent <c>INotificationInbox</c>-u TANIMIR —
    /// bağlayan tərəf (<c>MainWindow</c>) hazır siyahını gətirən deleqat verir.
    ///
    /// <para>
    /// <b>Niyə deleqat, DP-də siyahı deyil:</b> qutu düyməyə basılanda YENİDƏN oxunmalıdır —
    /// istifadəçi bildirişi gözləyib zəngə basır. Əvvəlcədən doldurulmuş siyahı köhnə
    /// qalardı və «bildiriş yoxdur» yazarkən əslində bildiriş MÖVCUD olardı.
    /// </para>
    ///
    /// <para>
    /// Təyin edilməyibsə düymə yenə də açılır və boş vəziyyət göstərir — heç nə etməyən
    /// düymə istifadəçi üçün sınıq proqram deməkdir.
    /// </para>
    /// </summary>
    public Func<CancellationToken, Task<IReadOnlyList<object>>>? NotificationSource { get; set; }

    /// <summary>
    /// Qutu uğurla göstəriləndən SONRA çağırılır — bağlayan tərəf burada şəxsi bildirişləri
    /// «oxundu» işarələyir və sayğacı sıfırlayır. Əvvəl belə bir yol yox idi: sayğac heç vaxt
    /// azalmazdı (daha doğrusu, heç vaxt artmırdı — sabit 0 idi).
    /// </summary>
    public Func<CancellationToken, Task>? InboxShown { get; set; }

    /// <summary>Eyni anda iki yükləmə getməsin (istifadəçi zəngə tez-tez basa bilər).</summary>
    private bool _inboxLoading;

    /// <summary>
    /// Bax <see cref="CompanyButton_Click"/> — eyni səbəbdən bütün gövdə <c>try</c> altındadır.
    /// <c>ReloadInboxAsync</c> öz istisnasını onsuz da tutur, lakin popup açılışı və
    /// <c>IsOpen</c> mənimsətmələri onun XARİCİNDƏDİR.
    /// </summary>
    private async void NotificationsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Açıqdırsa bağla — zəng «keçid» kimi işləyir.
            if (NotificationsPopup.IsOpen)
            {
                NotificationsPopup.IsOpen = false;
                return;
            }

            NotificationsPopup.IsOpen = true;
            await ReloadInboxAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"Bildiriş qutusu açılmadı: {ex}");
        }
    }

    private async Task ReloadInboxAsync()
    {
        if (_inboxLoading) return;
        _inboxLoading = true;
        try
        {
            InboxError.Visibility = Visibility.Collapsed;

            if (NotificationSource is null)
            {
                ShowInbox(System.Array.Empty<object>());
                return;
            }

            var items = await NotificationSource(CancellationToken.None).ConfigureAwait(true);
            ShowInbox(items);

            // «Oxundu» YALNIZ siyahı həqiqətən göstəriləndən sonra — yükləmə sınsa, istifadəçi
            // görmədiyi bildirişi oxunmuş saymamalıdır.
            if (InboxShown is not null) await InboxShown(CancellationToken.None).ConfigureAwait(true);
        }
        catch (System.Exception ex)
        {
            // BOŞ SİYAHI GÖSTƏRİLMİR. «Bildiriş yoxdur» ilə «bildirişləri oxuya bilmədim»
            // istifadəçi üçün tamamilə fərqli hallardır; ikincisini birinci kimi göstərmək
            // problemi gizlədir.
            ShowInbox(System.Array.Empty<object>());
            EmptyState.Visibility = Visibility.Collapsed;
            InboxError.Text = $"Bildirişlər yüklənmədi: {ex.Message}";
            InboxError.Visibility = Visibility.Visible;
        }
        finally { _inboxLoading = false; }
    }

    private void ShowInbox(IReadOnlyList<object> items)
    {
        NotificationsList.ItemsSource = items;
        var any = items.Count > 0;
        NotificationsList.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        // TextBox → DP one-way axını (WPF SearchBox.Text-i bind etsək iki tərəfli olur — biz
        // manual sink edirik ki, faza 9-də custom search davranışı asan olsun).
        SearchText = SearchBox.Text;
        if (e.Key == Key.Enter && SearchCommand?.CanExecute(SearchText) == true)
        {
            SearchCommand.Execute(SearchText);
            e.Handled = true;
        }
    }
}
