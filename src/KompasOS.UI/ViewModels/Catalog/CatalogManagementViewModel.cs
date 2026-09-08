using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Catalog;

/// <summary>
/// SPEC bölmə 4 — üç kataloq (İş Rejimi / Cərimə Növü / İcazə Növü) idarəetməsi.
/// <para>
/// <b>ÜÇ AYRI TAB, ÜÇ AYRI SƏLAHİYYƏT:</b> hər tab öz <see cref="Permission"/>-una görə
/// açılır (<c>CanManageWorkModes</c>, <c>CanManageFineTypes</c>, <c>CanManageLeaveTypes</c>).
/// Cərimə Növü qiymət təyin etdiyi üçün HR-a DEFOLT verilmir — anti-fraud sövdələşməsinin
/// qarşısını alır (bax use case başlığı).
/// </para>
/// <para>
/// <b>DELETE DÜYMƏSİ YOXDUR:</b> yalnız <c>Deaktiv et</c> — keçmiş cərimənin/icazənin
/// səbəbini «naməlum»a çevirmək audit izini əbədi qırardı.
/// </para>
/// <para>
/// <b>SPEC:</b> real <c>ICurrentActorContext.TenantId</c> gələnədək <see cref="ScopeTenantId"/>
/// FinesReviewViewModel-də olduğu kimi müvəqqəti debug scope-dur.
/// </para>
/// </summary>
public partial class CatalogManagementViewModel : ObservableObject
{
    private readonly CatalogManagementUseCase _uc;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<CatalogManagementViewModel> _log;

    public ObservableCollection<WorkModeRowViewModel> WorkModes { get; } = new();
    public ObservableCollection<FineTypeRowViewModel> FineTypes { get; } = new();
    public ObservableCollection<LeaveTypeRowViewModel> LeaveTypes { get; } = new();

    [ObservableProperty] private bool _isBusy;

    /// <summary>
    /// Sonuncu yükləmə UĞURSUZ oldu? Boş-vəziyyət kartı buna baxır.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> yükləmə sınanda ekran yenə də «… yoxdur» kartını göstərirdi və
    /// BİLİNMƏYƏN vəziyyəti təsdiqlənmiş fakt kimi təqdim edirdi. İstifadəçi «hər şey
    /// qaydasındadır» qənaətinə gəlib yoxlamanı dayandırırdı — halbuki data sadəcə gəlməmişdi.
    /// </para>
    /// </summary>
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private int _selectedTabIndex;

    // — WorkMode giriş sahələri —
    [ObservableProperty] private string _newWorkModeName = string.Empty;
    [ObservableProperty] private string _newWorkModeSchedule = string.Empty;

    // — FineType giriş sahələri —
    [ObservableProperty] private string _newFineTypeName = string.Empty;
    [ObservableProperty] private string _newFineTypeAmount = string.Empty;

    // — LeaveType giriş sahələri —
    [ObservableProperty] private string _newLeaveTypeName = string.Empty;
    [ObservableProperty] private string _newLeaveTypeDurationMin = string.Empty;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Kataloq sətirlərinin yazıldığı tenant.
    /// <para>
    /// <b>BUG FIX:</b> əvvəl sabit <c>Guid.Empty</c> idi — yəni HƏR tenant-in cərimə
    /// növü boş GUID altında saxlanılırdı və çox-tenant quraşdırmada bir şirkətin
    /// kataloqu digərində görünürdü. İndi login-dən gələn həqiqi scope oxunur;
    /// setter yalnız test/debug üçün saxlanılıb.
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    public bool CanEditWorkModes => HasFlag(Permission.CanManageWorkModes);
    public bool CanEditFineTypes => HasFlag(Permission.CanManageFineTypes);
    public bool CanEditLeaveTypes => HasFlag(Permission.CanManageLeaveTypes);

    public CatalogManagementViewModel(
        CatalogManagementUseCase uc,
        ICurrentActorContext actor,
        ILogger<CatalogManagementViewModel> log)
    {
        _uc = uc; _actor = actor; _log = log;
    }

    /// <summary>
    /// <b>BUG FIX (FineManagementViewModel.CanPublish ilə eyni sinif):</b> əvvəl
    /// <c>PermissionCatalog.DefaultsByRole[_actor.ActorRole].Contains(p)</c> yazılmışdı —
    /// yalnız ROL-DEFOLTU görürdü. Nəticədə:
    /// <list type="bullet">
    /// <item>fərdi GRANT almış istifadəçi tab-ı bağlı görürdü;</item>
    /// <item>fərdi REVOKE olunmuş istifadəçi tab-ı açıq görüb klikləyəndə izahsız
    /// <c>UnauthorizedAccessException</c> alırdı — domen override-a üstünlük verir;</item>
    /// <item>indeksator (<c>[...]</c>) naməlum rol üçün <c>KeyNotFoundException</c> atırdı
    /// və ekran tamamilə açılmırdı.</item>
    /// </list>
    /// <see cref="ICurrentActorContext.HasPermission"/> hər üçünü həll edir (deny &gt; grant &gt; rol-defolt).
    /// </summary>
    private bool HasFlag(Permission p) => _actor.HasPermission(p);

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            // Hər yükləmə cəhdi bayrağı SIFIRLAYIR: əks halda bir uğursuzluqdan sonra ekran
            // həmişəlik «yüklənmədi» vəziyyətində qalardı və uğurlu təkrar cəhd görünməzdi.
            LoadFailed = false;
            StatusMessage = "Kataloqlar yüklənir…";

            WorkModes.Clear(); FineTypes.Clear(); LeaveTypes.Clear();

            if (CanEditWorkModes)
            {
                var wm = await _uc.ListWorkModesForManagementAsync(_actor.ActorId, ScopeTenantId);
                foreach (var w in wm) WorkModes.Add(new WorkModeRowViewModel(w));
            }
            if (CanEditFineTypes)
            {
                var ft = await _uc.ListFineTypesForManagementAsync(_actor.ActorId, ScopeTenantId);
                foreach (var f in ft) FineTypes.Add(new FineTypeRowViewModel(f));
            }
            if (CanEditLeaveTypes)
            {
                var lt = await _uc.ListLeaveTypesForManagementAsync(_actor.ActorId, ScopeTenantId);
                foreach (var l in lt) LeaveTypes.Add(new LeaveTypeRowViewModel(l));
            }

            StatusMessage = $"WorkMode: {WorkModes.Count}, FineType: {FineTypes.Count}, LeaveType: {LeaveTypes.Count}.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Kataloqlar yüklənmədi");
            LoadFailed = true;
            StatusMessage = "Xəta: log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    // ─────────────────────── WORK MODE ─────────────────────── //

    [RelayCommand]
    private async Task AddWorkModeAsync()
    {
        if (!CanEditWorkModes) return;
        var name = (NewWorkModeName ?? string.Empty).Trim();
        var sched = (NewWorkModeSchedule ?? string.Empty).Trim();
        if (name.Length == 0) { Warn("İş rejimi adı boş ola bilməz."); return; }
        try
        {
            var wm = new WorkMode(Guid.NewGuid(), ScopeTenantId, name, sched);
            await _uc.SaveWorkModeAsync(_actor.ActorId, wm);
            NewWorkModeName = string.Empty;
            NewWorkModeSchedule = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("İş rejimi əlavə", ex); }
    }

    /// <summary>Mövcud iş rejiminin adını/qrafikini dəyişir — <see cref="WorkMode.Rename"/>
    /// domendə vardı, çağırışçısı YOX idi (bax <see cref="SaveFineTypeEditAsync"/> şərhi).</summary>
    [RelayCommand]
    private async Task SaveWorkModeEditAsync(WorkModeRowViewModel? row)
    {
        if (row is null || !CanEditWorkModes) return;
        var name = (row.EditName ?? string.Empty).Trim();
        if (name.Length == 0) { Warn("İş rejimi adı boş ola bilməz."); return; }
        try
        {
            row.Apply(name, (row.EditScheduleLabel ?? string.Empty).Trim());
            await _uc.SaveWorkModeAsync(_actor.ActorId, row.Model);
            row.EndEdit();
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("İş rejimi düzəlişi", ex); }
    }

    [RelayCommand]
    private static void BeginEditWorkMode(WorkModeRowViewModel? row) => row?.BeginEdit();

    [RelayCommand]
    private static void CancelEditWorkMode(WorkModeRowViewModel? row) => row?.EndEdit();

    [RelayCommand]
    private async Task DeactivateWorkModeAsync(WorkModeRowViewModel? row)
    {
        if (row is null || !CanEditWorkModes) return;
        if (!Confirm($"«{row.Name}» iş rejimi deaktiv edilsin? (Silinmir — audit izi qorunur.)")) return;
        try { await _uc.DeactivateWorkModeAsync(_actor.ActorId, row.Id); await LoadAsync(); }
        catch (Exception ex) { HandleError("Deaktivasiya", ex); }
    }

    // ─────────────────────── FINE TYPE ─────────────────────── //

    [RelayCommand]
    private async Task AddFineTypeAsync()
    {
        if (!CanEditFineTypes) return;
        var name = (NewFineTypeName ?? string.Empty).Trim();
        if (name.Length == 0) { Warn("Cərimə növü adı boş ola bilməz."); return; }
        if (!TryParseMoney(NewFineTypeAmount, out var amount)) { Warn("Standart məbləğ düzgün deyil (məs. 5.00)."); return; }
        try
        {
            var ft = new FineTypeCatalogItem(Guid.NewGuid(), ScopeTenantId, name, amount);
            await _uc.SaveFineTypeAsync(_actor.ActorId, ft);
            NewFineTypeName = string.Empty; NewFineTypeAmount = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Cərimə növü əlavə", ex); }
    }

    /// <summary>
    /// MÖVCUD cərimə növünün adını və QİYMƏTİNİ dəyişir.
    /// <para>
    /// <b>NİYƏ ƏLAVƏ EDİLDİ:</b> əvvəl ekranda yalnız «Əlavə et» və «Deaktiv» vardı —
    /// qiyməti dəyişmək üçün yeganə yol köhnə növü deaktiv edib eyni adla yenisini
    /// yaratmaq idi. Bu, hesabatda eyni cərimənin iki fərqli sətir kimi görünməsinə və
    /// kataloqun dublikatlarla dolmasına aparırdı. Domendə
    /// <see cref="FineTypeCatalogItem.Update"/> ARTIQ VARDI, sadəcə heç kim çağırmırdı.
    /// </para>
    /// <para>
    /// <b>KEÇMİŞ CƏRİMƏLƏRƏ TƏSİR ETMİR:</b> cərimə yaradılarkən məbləğ
    /// <c>fines.amount</c>-a KÖÇÜRÜLÜR (bax <see cref="FineTypeCatalogItem.AmountForNewFine"/>);
    /// kataloq sətri sonradan dəyişəndə köhnə cərimələr öz məbləğini saxlayır.
    /// Əks halda qiymət düzəlişi keçmişə şamil olub audit izini pozardı.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task SaveFineTypeEditAsync(FineTypeRowViewModel? row)
    {
        if (row is null || !CanEditFineTypes) return;
        var name = (row.EditName ?? string.Empty).Trim();
        if (name.Length == 0) { Warn("Cərimə növü adı boş ola bilməz."); return; }
        if (!TryParseMoney(row.EditAmountText, out var amount)) { Warn("Standart məbləğ düzgün deyil (məs. 5.00)."); return; }

        if (amount != row.Amount &&
            !Confirm($"«{row.Name}» növünün qiyməti {row.AmountText} → {amount} dəyişdirilsin?\n\n" +
                     "Yalnız BUNDAN SONRA yazılacaq cərimələrə şamil olunur; keçmiş cərimələr dəyişmir."))
            return;

        try
        {
            row.Apply(name, amount);                      // domen validasiyası burada işləyir
            await _uc.SaveFineTypeAsync(_actor.ActorId, row.Model);
            row.EndEdit();
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("Cərimə növü düzəlişi", ex); }
    }

    [RelayCommand]
    private static void BeginEditFineType(FineTypeRowViewModel? row) => row?.BeginEdit();

    [RelayCommand]
    private static void CancelEditFineType(FineTypeRowViewModel? row) => row?.EndEdit();

    [RelayCommand]
    private async Task DeactivateFineTypeAsync(FineTypeRowViewModel? row)
    {
        if (row is null || !CanEditFineTypes) return;
        if (!Confirm($"«{row.Name}» cərimə növü deaktiv edilsin? Keçmiş cərimələrə TƏSİR ETMİR.")) return;
        try { await _uc.DeactivateFineTypeAsync(_actor.ActorId, row.Id); await LoadAsync(); }
        catch (Exception ex) { HandleError("Deaktivasiya", ex); }
    }

    // ─────────────────────── LEAVE TYPE ─────────────────────── //

    [RelayCommand]
    private async Task AddLeaveTypeAsync()
    {
        if (!CanEditLeaveTypes) return;
        var name = (NewLeaveTypeName ?? string.Empty).Trim();
        if (name.Length == 0) { Warn("İcazə növü adı boş ola bilməz."); return; }
        if (!int.TryParse(NewLeaveTypeDurationMin, out var minutes) || minutes < 0)
        { Warn("Standart müddət mənfi olmayan tam ədəd olmalıdır (dəqiqə)."); return; }
        try
        {
            var lt = new LeaveTypeCatalogItem(Guid.NewGuid(), ScopeTenantId, name, minutes);
            await _uc.SaveLeaveTypeAsync(_actor.ActorId, lt);
            NewLeaveTypeName = string.Empty; NewLeaveTypeDurationMin = string.Empty;
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("İcazə növü əlavə", ex); }
    }

    /// <summary>Mövcud icazə növünün adını/standart müddətini dəyişir —
    /// <see cref="LeaveTypeCatalogItem.Update"/> domendə vardı, çağırışçısı YOX idi.</summary>
    [RelayCommand]
    private async Task SaveLeaveTypeEditAsync(LeaveTypeRowViewModel? row)
    {
        if (row is null || !CanEditLeaveTypes) return;
        var name = (row.EditName ?? string.Empty).Trim();
        if (name.Length == 0) { Warn("İcazə növü adı boş ola bilməz."); return; }
        if (!int.TryParse(row.EditDurationText, out var minutes) || minutes < 0)
        { Warn("Standart müddət mənfi olmayan tam ədəd olmalıdır (dəqiqə)."); return; }
        try
        {
            row.Apply(name, minutes);
            await _uc.SaveLeaveTypeAsync(_actor.ActorId, row.Model);
            row.EndEdit();
            await LoadAsync();
        }
        catch (Exception ex) { HandleError("İcazə növü düzəlişi", ex); }
    }

    [RelayCommand]
    private static void BeginEditLeaveType(LeaveTypeRowViewModel? row) => row?.BeginEdit();

    [RelayCommand]
    private static void CancelEditLeaveType(LeaveTypeRowViewModel? row) => row?.EndEdit();

    [RelayCommand]
    private async Task DeactivateLeaveTypeAsync(LeaveTypeRowViewModel? row)
    {
        if (row is null || !CanEditLeaveTypes) return;
        if (!Confirm($"«{row.Name}» icazə növü deaktiv edilsin?")) return;
        try { await _uc.DeactivateLeaveTypeAsync(_actor.ActorId, row.Id); await LoadAsync(); }
        catch (Exception ex) { HandleError("Deaktivasiya", ex); }
    }

    // ─────────────────────── köməkçilər ─────────────────────── //

    private static bool TryParseMoney(string? text, out Money money)
    {
        money = Money.Zero;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try { money = Money.Parse(text.Trim()); return !money.IsNegative; }
        catch { return false; }
    }

    private static bool Confirm(string msg) =>
        KompasDialog.Show(msg, "Təsdiqləyin", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            == MessageBoxResult.Yes;

    private static void Warn(string msg) =>
        KompasDialog.Show(msg, "Yoxlama", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void HandleError(string action, Exception ex)
    {
        _log.LogWarning(ex, "Kataloq əməliyyatı uğursuz: {Action}", action);
        KompasDialog.Show(UserFacingError.Describe(ex), $"{action} uğursuz oldu", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// Sətir ViewModel-ləri.
//
// NİYƏ AYRI «Edit*» SAHƏLƏRİ, BİRBAŞA MODELƏ BINDING YOX: istifadəçi məbləği
// yazarkən hər hərfdən sonra domen obyekti dəyişsəydi, «Ləğv et» düyməsi işləməzdi
// və yarımçıq mətn («5.» kimi) domen validasiyasını partladardı. Redaktə mətni
// AYRI saxlanılır, domenə YALNIZ «Yadda saxla» anında köçürülür.
// ─────────────────────────────────────────────────────────────────────────────

public partial class WorkModeRowViewModel : ObservableObject
{
    public WorkModeRowViewModel(WorkMode wm)
    {
        Model = wm;
        _editName = wm.Name;
        _editScheduleLabel = wm.ScheduleLabel;
    }

    public WorkMode Model { get; }
    public Guid Id => Model.Id;
    public string Name => Model.Name;
    public string ScheduleLabel => Model.ScheduleLabel;
    public bool IsActive => Model.IsActive;
    public string StatusAz => Model.IsActive ? "Aktiv" : "Deaktiv";

    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _editName;
    [ObservableProperty] private string _editScheduleLabel;

    public void BeginEdit()
    {
        EditName = Model.Name;
        EditScheduleLabel = Model.ScheduleLabel;
        IsEditing = true;
    }

    public void EndEdit() => IsEditing = false;

    public void Apply(string name, string scheduleLabel)
    {
        Model.Rename(name, scheduleLabel);
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(ScheduleLabel));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(StatusAz));
    }
}

public partial class FineTypeRowViewModel : ObservableObject
{
    public FineTypeRowViewModel(FineTypeCatalogItem ft)
    {
        Model = ft;
        _editName = ft.Name;
        _editAmountText = ft.StandardAmount.ToDbString();
    }

    public FineTypeCatalogItem Model { get; }
    public Guid Id => Model.Id;
    public string Name => Model.Name;
    public Money Amount => Model.StandardAmount;
    public string AmountText => Model.StandardAmount.ToString();
    public bool IsActive => Model.IsActive;
    public string StatusAz => Model.IsActive ? "Aktiv" : "Deaktiv";

    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _editName;

    /// <summary>Redaktə xanasının mətni. <see cref="Money.ToDbString"/> ilə doldurulur
    /// («5.00»), <see cref="Money.ToString"/> ilə YOX — sonuncu «5.00 AZN» qaytarır və
    /// istifadəçi yadda saxlayanda «AZN» sözü parse-ı sındırardı.</summary>
    [ObservableProperty] private string _editAmountText;

    public void BeginEdit()
    {
        EditName = Model.Name;
        EditAmountText = Model.StandardAmount.ToDbString();
        IsEditing = true;
    }

    public void EndEdit() => IsEditing = false;

    public void Apply(string name, Money amount)
    {
        Model.Update(name, amount);
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Amount));
        OnPropertyChanged(nameof(AmountText));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(StatusAz));
    }
}

public partial class LeaveTypeRowViewModel : ObservableObject
{
    public LeaveTypeRowViewModel(LeaveTypeCatalogItem lt)
    {
        Model = lt;
        _editName = lt.Name;
        _editDurationText = lt.DefaultDurationMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public LeaveTypeCatalogItem Model { get; }
    public Guid Id => Model.Id;
    public string Name => Model.Name;
    public int DefaultDurationMinutes => Model.DefaultDurationMinutes;
    public bool IsActive => Model.IsActive;
    public string StatusAz => Model.IsActive ? "Aktiv" : "Deaktiv";

    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _editName;
    [ObservableProperty] private string _editDurationText;

    public void BeginEdit()
    {
        EditName = Model.Name;
        EditDurationText = Model.DefaultDurationMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        IsEditing = true;
    }

    public void EndEdit() => IsEditing = false;

    public void Apply(string name, int minutes)
    {
        Model.Update(name, minutes);
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(DefaultDurationMinutes));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(StatusAz));
    }
}
