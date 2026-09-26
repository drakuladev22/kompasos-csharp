using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KompasOS.Core.Domain.Tasks;
using KompasOS.UI.ViewModels.Tasks;
using TaskEntity = KompasOS.Core.Domain.Tasks.TaskItem;

namespace KompasOS.UI.Views.Tasks;

/// <summary>
/// «Yeni tapşırıq» modalı — <c>Views/Shared/*InputWindow</c> naxışının çoxsahəli variantı.
///
/// <para>
/// <b>Niyə ayrıca pəncərə:</b> <c>ReasonInputWindow</c> tək mətn, <c>ChoiceInputWindow</c> tək
/// seçim, <c>DateRangeInputWindow</c> isə iki tarix alır. Tapşırıq isə başlıq, filial, icraçı,
/// son tarix və prioriteti BİR qərarda toplayır; sahələr arasındakı bağlılıq (filial seçilmədən
/// icraçı siyahısı yoxdur) məhz dialoqda həll olunmalıdır.
/// </para>
///
/// <para>
/// <b>Burada VALİDASİYA QƏRARI verilmir.</b> Başlıq həddi aqreqatın sabitlərindən oxunur
/// (<see cref="TaskEntity.MinTitleLength"/>/<see cref="TaskEntity.MaxTitleLength"/>) və son
/// tarixin gələcəkdə olması yalnız DƏRHAL geribildirim üçün yoxlanılır — həqiqi qapı domendədir
/// və oradakı saat TƏSDİQLƏNMİŞ server vaxtıdır, bu pəncərənin oxuduğu terminal saatı deyil.
/// </para>
/// </summary>
public partial class TaskCreateWindow : Window
{
    /// <summary>İş gününün adətən bitdiyi saat — ən çox rast gəlinən son tarix.</summary>
    private const int DefaultDeadlineHour = 18;

    private readonly Func<Guid, Task<IReadOnlyList<TaskAssigneeOption>>> _assigneesOf;

    /// <summary>Toplanmış yük; ləğv edilibsə <c>null</c>.</summary>
    public TaskDraft? Draft { get; private set; }

    private TaskCreateWindow(
        IReadOnlyList<TaskStoreOption> stores,
        Func<Guid, Task<IReadOnlyList<TaskAssigneeOption>>> assigneesOf)
    {
        InitializeComponent();
        _assigneesOf = assigneesOf;

        Title = "Yeni tapşırıq";
        TitleBox.MaxLength = TaskEntity.MaxTitleLength;

        StorePicker.ItemsSource = stores;

        PriorityPicker.ItemsSource = new[]
        {
            new PriorityOption(TaskPriority.Low, "Aşağı"),
            new PriorityOption(TaskPriority.Normal, "Normal"),
            new PriorityOption(TaskPriority.High, "Yüksək"),
        };
        PriorityPicker.SelectedIndex = 1;

        // 30 dəqiqəlik slotlar: sərbəst mətnlə saat yazdırmaq səhv formatı gətirir və
        // istifadəçi səhvi yalnız «yarat» basandan sonra görərdi.
        var slots = new List<TimeSpan>();
        for (var hour = 6; hour <= 23; hour++)
        {
            slots.Add(new TimeSpan(hour, 0, 0));
            slots.Add(new TimeSpan(hour, 30, 0));
        }
        DeadlineTime.ItemsSource = slots.Select(s => s.ToString(@"hh\:mm")).ToList();
        DeadlineTime.SelectedItem = new TimeSpan(DefaultDeadlineHour, 0, 0).ToString(@"hh\:mm");

        DeadlineDate.SelectedDate = DateTime.Today.AddDays(1);

        // İlk filial əvvəlcədən seçilir: sahə boş qalsaydı icraçı siyahısı da boş görünərdi
        // və istifadəçi «bu filialda işçi yoxdur» nəticəsinə gələrdi.
        if (stores.Count > 0) StorePicker.SelectedIndex = 0;

        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
        Validate();
    }


    private void Field_Changed(object sender, RoutedEventArgs e) => Validate();

    /// <summary>
    /// Filial dəyişəndə icraçı siyahısı yenidən oxunur.
    /// <para>
    /// <b>UI thread:</b> hadisə UI thread-indən başlayır və <c>await</c>-dan sonrakı davam da
    /// tutulmuş kontekstə qayıdır, yəni <c>ItemsSource</c> arxa fondan yazılmır. Yükləmə
    /// müddətində combo bağlanır ki, yarımçıq siyahıdan seçim edilməsin.
    /// </para>
    /// </summary>
    private async void Store_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Y-17 sinfi: `async void` handler-inin GÖVDƏSİ bütövlükdə əhatə olunur. Əvvəl
        // `try` yalnız şəbəkə çağırışını tuturdu; ondan sonrakı UI sətirləri (və `Validate`)
        // kənarda idi və oradan sızan istisna prosesi öldürərdi.
        try
        {
            if (StorePicker?.SelectedItem is not TaskStoreOption store) return;

            AssigneePicker.IsEnabled = false;
            AssigneeNotice.Visibility = Visibility.Collapsed;
            // Seçim siyahısını çağıran qurur — «filialın meneceri (avtomatik)» variantı da daxil
            // (menecer aktor üçün təklif olunmur, bax TaskBoardViewModel.OffersStoreManagerRouting).
            var options = new List<TaskAssigneeOption>();

            try
            {
                options.AddRange(await _assigneesOf(store.Id));
            }
            catch (Exception ex)
            {
                options.Add(TaskAssigneeOption.StoreManager);
                // Siyahı gəlmədisə axın DAYANMIR: filiala təyinat yolu açıq qalır, çünki məsul
                // şəxsi domen özü tapır. Səbəb isə gizlədilmir.
                AssigneeNotice.Text = "Filialın işçi siyahısı yüklənmədi — tapşırığı yalnız filialın " +
                                      "menecerinə yaza bilərsiniz. Səbəb: " + ex.Message;
                AssigneeNotice.Visibility = Visibility.Visible;
            }

            if (options.Count == 0)
            {
                // Boş açılan siyahı səbəbsiz sönük düymə deməkdir — səbəb yazılır.
                AssigneeNotice.Text = "Bu filialda sizə tabe aktiv işçi yoxdur.";
                AssigneeNotice.Visibility = Visibility.Visible;
            }

            AssigneePicker.ItemsSource = options;
            AssigneePicker.SelectedIndex = 0;
            AssigneePicker.IsEnabled = true;
            Validate();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"[TaskCreateWindow.Store_Changed] {ex}");
        }
    }

    /// <summary>
    /// Sahələri yoxlayır və səbəbi DƏRHAL göstərir — istifadəçi «yarat» basıb sonra rədd
    /// cavabı almamalıdır.
    /// </summary>
    private void Validate()
    {
        // XAML hadisələri elementlər hazır olmadan da atəşlənə bilir.
        if (TitleBox is null || StorePicker is null || DeadlineDate is null
            || DeadlineTime is null || OkButton is null) return;

        ErrorText.Visibility = Visibility.Collapsed;
        OkButton.IsEnabled = false;

        var title = (TitleBox.Text ?? string.Empty).Trim();
        if (title.Length < TaskEntity.MinTitleLength)
        {
            ShowError($"Başlıq ən azı {TaskEntity.MinTitleLength} simvol olmalıdır.");
            return;
        }

        if (StorePicker.SelectedItem is not TaskStoreOption)
        {
            ShowError("Filial seçilməlidir.");
            return;
        }

        if (Deadline() is not DateTime deadline)
        {
            ShowError("Son tarix və saat seçilməlidir.");
            return;
        }

        if (deadline <= DateTime.Now)
        {
            ShowError("Son tarix indidən sonra olmalıdır — keçmişə tapşırıq dərhal gecikmiş sayılar.");
            return;
        }

        OkButton.IsEnabled = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private DateTime? Deadline()
    {
        if (DeadlineDate.SelectedDate is not DateTime date) return null;
        if (DeadlineTime.SelectedItem is not string slot) return null;
        if (!TimeSpan.TryParse(slot, out var time)) return null;
        return date.Date + time;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (StorePicker.SelectedItem is not TaskStoreOption store) return;
        if (Deadline() is not DateTime deadline) return;

        var priority = PriorityPicker.SelectedItem is PriorityOption p ? p.Value : TaskPriority.Normal;
        var assignee = AssigneePicker.SelectedItem as TaskAssigneeOption;

        Draft = new TaskDraft(
            Title: (TitleBox.Text ?? string.Empty).Trim(),
            Description: (DescriptionBox.Text ?? string.Empty).Trim(),
            StoreId: store.Id,
            AssigneeId: assignee?.Id,
            // Aqreqat UTC ofset tələb edir (`TaskItem.RequireUtc`); yerli seçim burada çevrilir.
            Deadline: new DateTimeOffset(deadline).ToUniversalTime(),
            Priority: priority,
            RequiresEvidence: EvidenceBox.IsChecked == true);

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Modal göstərir; ləğv edilərsə <c>null</c> qaytarır.</summary>
    public static TaskDraft? Prompt(
        IReadOnlyList<TaskStoreOption> stores,
        Func<Guid, Task<IReadOnlyList<TaskAssigneeOption>>> assigneesOf)
    {
        var win = new TaskCreateWindow(stores, assigneesOf);
        return win.ShowDialog() == true ? win.Draft : null;
    }

    private sealed record PriorityOption(TaskPriority Value, string Name);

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
