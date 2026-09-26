using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Stores;

/// <summary>
/// Filial (mağaza) reyestri ekranı.
///
/// <para>
/// <b>Niyə yarandı:</b> filial YALNIZ ilk-açılış sihirbazında yaradıla bilirdi — vendorun
/// quraşdırmadan sonra yeni filial açmaq üçün UI yolu ümumiyyətlə yox idi.
/// </para>
///
/// <para>
/// <b>Redaktor forması ayrı pəncərə DEYİL</b> — eyni ekranda açılan panel. Yeni
/// <c>Window</c> sinfi əlavə etməmək qərarı qəsdlidir: modal pəncərələr öz DataContext-i,
/// ownership-i və bağlanma yolları ilə əlavə vəziyyət daşıyır; burada isə forma sadəcə
/// dörd mətn sahəsi və bir seçicidir.
/// </para>
///
/// <para>
/// <b>Səlahiyyət:</b> use case <c>can_manage_positions</c> tələb edir (bax
/// <see cref="StoreManagementUseCase"/> — kataloqda filial üçün ayrıca flag yoxdur).
/// UI eyni flag-ə görə düymələri gizlədir; MƏCBURİYYƏT isə use case-dədir.
/// </para>
/// </summary>
public sealed partial class StoreManagementViewModel : ObservableObject
{
    private readonly StoreManagementUseCase _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<StoreManagementViewModel> _log;

    public StoreManagementViewModel(
        StoreManagementUseCase stores,
        ICurrentActorContext actor,
        ILogger<StoreManagementViewModel> log)
    {
        _stores = stores;
        _actor = actor;
        _log = log;
    }

    // ─────────────────────────── vəziyyət ───────────────────────────

    public ObservableCollection<StoreRow> Stores { get; } = new();

    /// <summary>Qurşaq seçicisi — dəyərlər BAZADAN gəlir (<c>pg_timezone_names</c>).</summary>
    public ObservableCollection<string> Timezones { get; } = new();

    /// <summary>
    /// Brend təklifləri — bu şirkətin MÖVCUD filiallarındakı DISTINCT brend adları.
    ///
    /// <para>
    /// <b>Niyə təklif siyahısı lazımdır:</b> <c>stores.brand</c> sərbəst mətndir və heç bir
    /// brend kataloqu yoxdur. Sərbəst yazılsaydı «Enza Home», «ENZA HOME» və «Enza  Home»
    /// üç AYRI brend kimi görünərdi — hesabatların brend qruplaşdırması səssizcə parçalanardı.
    /// Sahə yenə də sərbəst mətn qəbul edir (yeni brend açmaq mümkün olmalıdır), sadəcə
    /// mövcud yazılışlar bir klikdə seçilə bilir.
    /// </para>
    /// <para>
    /// <b>Mənbə ayrıca sorğu DEYİL:</b> siyahı <see cref="Stores"/>-dan törəyir — ekran
    /// onsuz da bütün filialları (deaktivlər daxil) yükləyir, ona görə burada
    /// <c>SELECT DISTINCT brand … WHERE tenant_id = …</c> ilə EYNİ dəst alınır, əlavə
    /// gediş-gəliş olmadan. Deaktiv filialın brendi də təklif olunur: bağlanmış «Enza Home»
    /// filialının yerinə yenisi açılanda yazılış eyni qalmalıdır.
    /// </para>
    /// </summary>
    public ObservableCollection<string> BrandSuggestions { get; } = new();

    [ObservableProperty] private StoreRow? _selectedStore;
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
    [ObservableProperty] private string _statusMessage = string.Empty;

    // ── redaktor forması ──
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private string _editorTitle = string.Empty;
    [ObservableProperty] private string _formCode = string.Empty;
    [ObservableProperty] private string _formName = string.Empty;
    [ObservableProperty] private string _formBrand = string.Empty;
    [ObservableProperty] private string _formAddress = string.Empty;
    [ObservableProperty] private string? _formTimezone;

    /// <summary>
    /// Filialda gündə tələb olunan işçi sayı. MƏTN sahəsidir, rəqəm deyil: boş qiymət
    /// «təyin edilməyib» deməkdir və <c>int</c> bunu ifadə edə bilməz (<c>0</c> AYRI
    /// mənadır — «yoxlamadan çıxarılıb»). Yazılan dəyər <see cref="SaveAsync"/>-də
    /// yoxlanılır; səhv mətn sükutla <c>0</c>-a çevrilmir.
    /// </summary>
    [ObservableProperty] private string _formRequiredStaff = string.Empty;

    /// <summary>
    /// Sahə yalnız port qoşulubsa göstərilir — işləməyən sahə «yazdım, yadda qalmadı»
    /// qüsuru doğurardı.
    /// </summary>
    public bool ShowStaffingField => _stores.SupportsStaffingRequirement;

    /// <summary>Redaktə rejimində kod qapalıdır (yaratma rejimində açıq).</summary>
    [ObservableProperty] private bool _isCreateMode;

    private Guid? _editingStoreId;

    /// <summary>«Görmək = səlahiyyət» qapısı — fərdi grant/revoke daxil.</summary>
    public bool CanManage => _actor.HasPermission(StoreManagementUseCase.RequiredPermission);

    /// <summary>Deaktiv/bərpa düyməsinin mətni seçilmiş sətrin vəziyyətindən asılıdır.</summary>
    public string ToggleActiveText => SelectedStore?.IsActive == false ? "Bərpa et" : "Deaktiv et";

    public bool HasSelection => SelectedStore is not null;

    partial void OnSelectedStoreChanged(StoreRow? value)
    {
        OnPropertyChanged(nameof(ToggleActiveText));
        OnPropertyChanged(nameof(HasSelection));
    }

    // ─────────────────────────── yükləmə ───────────────────────────

    public async Task LoadAsync()
    {
        if (!CanManage)
        {
            // Normalda bura çatılmır (route policy qapını bağlayır) — səlahiyyəti sonradan
            // geri alınmış açıq sessiya üçün fail-closed davranış.
            StatusMessage = "«Rol/vəzifə yarat» səlahiyyəti yoxdur.";
            return;
        }

        try
        {
            IsBusy = true;
            // Hər yükləmə cəhdi bayrağı SIFIRLAYIR: əks halda bir uğursuzluqdan sonra ekran
            // həmişəlik «yüklənmədi» vəziyyətində qalardı və uğurlu təkrar cəhd görünməzdi.
            LoadFailed = false;
            await ReloadAsync();
            await LoadTimezonesAsync();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Filial reyestri yüklənmədi");
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Qurşaq siyahısı BİR dəfə yüklənir — 1000+ sətirlik sistem kataloqudur və hər
    /// yeniləmədə təkrar oxunması mənasız yükdür.
    /// </summary>
    /// <summary>Cədvəlin öz DEFAULT-u (<c>stores.timezone</c>) — Root parametri deyil, sxemin güzgüsü.</summary>
    private const string DefaultTimezone = "Asia/Baku";

    private async Task LoadTimezonesAsync()
    {
        if (Timezones.Count > 0) return;
        var zones = await _stores.ListTimezonesAsync(_actor.CurrentScope, _actor.ActorId);
        foreach (var z in zones) Timezones.Add(z);
    }

    private async Task ReloadAsync()
    {
        // Deaktivlər də gətirilir: «bağlanmış filial yoxa çıxdı» görüntüsü yaranmasın.
        var rows = await _stores.ListAsync(_actor.CurrentScope, _actor.ActorId, includeInactive: true);

        // Tələb olunan işçi sayı AYRI cədvəldədir (`011-store-staffing.sql`) — bir sorğu ilə
        // hamısı gətirilir, sətir-sətir sorğu N+1 olardı.
        var staffing = await _stores.ListRequiredStaffAsync(_actor.CurrentScope, _actor.ActorId);

        var keepId = SelectedStore?.Id;
        Stores.Clear();
        foreach (var s in rows)
            Stores.Add(StoreRow.From(s, staffing.TryGetValue(s.Id, out var n) ? n : null));
        SelectedStore = keepId is Guid id ? Stores.FirstOrDefault(r => r.Id == id) : null;

        RebuildBrandSuggestions();

        StatusMessage = Stores.Count == 0
            ? "Hələ filial yaradılmayıb — «Yeni filial» ilə başlayın."
            : string.Empty;
    }

    /// <summary>
    /// Mövcud brendlərin DISTINCT dəsti. Müqayisə <see cref="StringComparer.CurrentCulture"/>
    /// ilədir — «Enza» və «enza» AYRI sayılır və hər ikisi göstərilir, çünki onlar bazada
    /// ARTIQ ayrı dəyərlərdir: siyahının işi mövcud vəziyyəti gizlətmək yox, GÖSTƏRMƏKdir ki,
    /// istifadəçi düzgün yazılışı seçsin və üçüncü variantı yaratmasın.
    /// </summary>
    private void RebuildBrandSuggestions()
    {
        var brands = Stores
            .Select(s => s.Brand)
            .Where(b => !string.IsNullOrWhiteSpace(b))
            .Distinct(StringComparer.CurrentCulture)
            .OrderBy(b => b, StringComparer.CurrentCulture)
            .ToList();

        BrandSuggestions.Clear();
        foreach (var b in brands) BrandSuggestions.Add(b);
    }

    [RelayCommand]
    private async Task RefreshAsync() => await RunAsync(ReloadAsync);

    // ─────────────────────────── forma ───────────────────────────

    [RelayCommand]
    private void NewStore()
    {
        if (!CanManage) return;

        _editingStoreId = null;
        IsCreateMode = true;
        EditorTitle = "Yeni filial";
        FormCode = string.Empty;
        FormName = string.Empty;
        FormBrand = string.Empty;
        FormAddress = string.Empty;
        // Defolt qurşaq cədvəlin öz DEFAULT-u ilə eynidir (Asia/Baku). Siyahı hələ
        // yüklənməyibsə də BOŞ qoyulmur: əvvəl bu halda sahə boş gəlirdi və saxlama
        // «Saat qurşağı boş ola bilməz» ilə rədd olunurdu (canlı QA, 2026-09-26).
        FormTimezone = Timezones.Count == 0 || Timezones.Contains(DefaultTimezone)
            ? DefaultTimezone
            : Timezones[0];
        // Yeni filialda BOŞ qalır: uydurma defolt («2 nəfər») yanlış xəbərdarlıq mənbəyi
        // olardı və istifadəçi onu heç vaxt nəzərdən keçirməzdi.
        FormRequiredStaff = string.Empty;
        IsEditorOpen = true;
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void EditStore()
    {
        if (!CanManage || SelectedStore is null) return;

        _editingStoreId = SelectedStore.Id;
        IsCreateMode = false;
        EditorTitle = $"Redaktə — {SelectedStore.Code}";
        // Kod göstərilir, amma redaktə oluna bilmir: o, toplu idxal fayllarının işlətdiyi
        // xarici açardır (bax StoreManagementUseCase.UpdateAsync).
        FormCode = SelectedStore.Code;
        FormName = SelectedStore.Name;
        FormBrand = SelectedStore.Brand;
        FormAddress = SelectedStore.Address ?? string.Empty;
        FormTimezone = SelectedStore.Timezone;
        FormRequiredStaff = SelectedStore.RequiredStaffCount?.ToString(CultureInfo.CurrentCulture)
                            ?? string.Empty;
        IsEditorOpen = true;
        StatusMessage = string.Empty;
    }

    /// <summary>
    /// Forma mətnindən işçi sayını çıxarır.
    /// <list type="bullet">
    ///   <item>boş → <c>null</c> (toxunma), uğurlu</item>
    ///   <item>0–200 arası tam ədəd → dəyər, uğurlu</item>
    ///   <item>digər hər şey → UĞURSUZ, açıq səbəblə</item>
    /// </list>
    /// <para>
    /// Hədd DB CHECK-i (<c>chk_store_staffing_range</c>) və repozitoriya yoxlaması ilə
    /// EYNİDİR — CLAUDE.md §5 «hər qayda İKİ yerdədir». Buradakı qat istifadəçiyə
    /// anlaşılan mesaj verir; digərləri hər hansı başqa yazma yolunu bağlayır.
    /// </para>
    /// </summary>
    internal static bool TryParse(string raw, out int? value, out string error)
    {
        value = null;
        error = string.Empty;

        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return true;

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var n) &&
            !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
        {
            error = "Tələb olunan işçi sayı tam ədəd olmalıdır (boş buraxsanız dəyişmir).";
            return false;
        }

        if (n is < 0 or > 200)
        {
            error = "Tələb olunan işçi sayı 0 ilə 200 arasında olmalıdır.";
            return false;
        }

        value = n;
        return true;
    }

    private bool TryParseRequiredStaff(out int? value, out string error)
    {
        if (!ShowStaffingField)
        {
            // Port yoxdursa sahə göstərilmir; hər ehtimala qarşı yazma da edilmir.
            value = null;
            error = string.Empty;
            return true;
        }
        return TryParse(FormRequiredStaff, out value, out error);
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditorOpen = false;
        _editingStoreId = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanManage || !IsEditorOpen) return;

        // Rəqəm YAZMADAN ƏVVƏL yoxlanılır: filial yenilənib, işçi sayı isə səhv mətnə görə
        // yazılmasaydı, istifadəçi «yadda saxlandı» görüb yarımçıq nəticə alardı.
        if (!TryParseRequiredStaff(out var requiredStaff, out var staffError))
        {
            StatusMessage = staffError;
            return;
        }

        await RunAsync(async () =>
        {
            Guid targetId;
            string done;
            if (_editingStoreId is Guid id)
            {
                await _stores.UpdateAsync(
                    _actor.CurrentScope, _actor.ActorId, id,
                    FormName, FormBrand, FormAddress, FormTimezone ?? string.Empty);
                targetId = id;
                done = "Filial yeniləndi.";
            }
            else
            {
                var created = await _stores.CreateAsync(
                    _actor.CurrentScope, _actor.ActorId,
                    FormCode, FormName, FormBrand, FormAddress, FormTimezone ?? string.Empty);
                targetId = created.Id;
                done = $"«{created.Name}» yaradıldı.";
            }

            // Filial ARTIQ yazılıb — forma bağlanır və cədvəl yenilənir, işçi sayı addımı
            // uğursuz olsa belə. Əvvəl həmin addım sınanda forma açıq qalır, yeni filial isə
            // cədvəldə görünmürdü — istifadəçi «yaradılmadı» sanıb təkrar basırdı (canlı QA).
            IsEditorOpen = false;
            _editingStoreId = null;

            // Boş qoyulubsa TOXUNULMUR: sahəni təmizləmək «tələbi sil» demək deyil —
            // belə şərh edilsəydi, adı düzəltmək üçün açılan forma işçi sayını sükutla
            // silərdi. Sıfırlamaq üçün açıq şəkildə «0» yazılır.
            string? staffNote = null;
            if (requiredStaff is int count)
            {
                try
                {
                    await _stores.SetRequiredStaffAsync(
                        _actor.CurrentScope, _actor.ActorId, targetId, count);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning(ex, "STORE_REQUIRED_STAFF_SAVE_FAILED store={Store}", targetId);
                    staffNote = " İşçi sayı yazılmadı: " + UserFacingError.Describe(ex);
                }
            }

            await ReloadAsync();
            // Nəticə yenidən yükləmədən SONRA — ReloadAsync status sətrini təmizləyir.
            StatusMessage = done + staffNote;
        });
    }

    // ─────────────────────────── deaktiv / bərpa ───────────────────────────

    /// <summary>
    /// Filialı sıradan çıxarır və ya bərpa edir. SİLMƏ YOXDUR — davamiyyət/cərimə tarixçəsi
    /// <c>store_id</c> ilə bu sətrə bağlıdır.
    /// </summary>
    [RelayCommand]
    private async Task ToggleActiveAsync()
    {
        if (!CanManage || SelectedStore is null) return;

        var target = SelectedStore;
        var reactivating = !target.IsActive;

        var confirm = KompasDialog.Show(
            reactivating
                ? $"«{target.Name}» filialı yenidən aktiv edilsin?"
                : $"«{target.Name}» filialı deaktiv edilsin?\n\n" +
                  "Filial SİLİNMİR — davamiyyət, cərimə və tabel tarixçəsi olduğu kimi qalır. " +
                  "Deaktiv filial yeni növbə/tabel siyahılarında görünməyəcək.",
            reactivating ? "Filialı bərpa et" : "Filialı deaktiv et",
            System.Windows.MessageBoxButton.YesNo,
            reactivating ? System.Windows.MessageBoxImage.Question : System.Windows.MessageBoxImage.Warning);
        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        await RunAsync(async () =>
        {
            if (reactivating)
                await _stores.ReactivateAsync(_actor.CurrentScope, _actor.ActorId, target.Id);
            else
                await _stores.DeactivateAsync(_actor.CurrentScope, _actor.ActorId, target.Id);

            StatusMessage = reactivating ? "Filial bərpa edildi." : "Filial deaktiv edildi.";
            await ReloadAsync();
        });
    }

    /// <summary>
    /// Ortaq icra qabığı. Use case-dən gələn <see cref="UnauthorizedAccessException"/>,
    /// <see cref="InvalidOperationException"/> və <see cref="ArgumentException"/> mətnləri
    /// OLDUĞU KİMİ göstərilir — onlar istifadəçi üçün Azərbaycan dilində yazılmış izahlardır.
    /// </summary>
    internal static string WithoutParameterName(ArgumentException ex) =>
        ex.ParamName is null
            ? ex.Message
            : ex.Message.Replace($" (Parameter '{ex.ParamName}')", string.Empty, StringComparison.Ordinal);

    private async Task RunAsync(Func<Task> action)
    {
        try
        {
            IsBusy = true;
            await action();
        }
        catch (UnauthorizedAccessException ex) { StatusMessage = ex.Message; }
        // `ArgumentException.Message` .NET-in «(Parameter 'timezone')» əlavəsini daşıyır —
        // istifadəçi mətnində texniki parametr adı görünməməlidir.
        catch (ArgumentException ex) { StatusMessage = WithoutParameterName(ex); }
        catch (InvalidOperationException ex) { StatusMessage = ex.Message; }
        catch (Exception ex)
        {
            _log.LogError(ex, "Filial əməliyyatı alınmadı");
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Əməliyyat alınmadı");
        }
        finally { IsBusy = false; }
    }
}

/// <summary>Filialın göstərilməyə hazır sətri.</summary>
public sealed record StoreRow(
    Guid Id, string Code, string Name, string Brand, string? Address, string Timezone, bool IsActive,
    int? RequiredStaffCount = null)
{
    public static StoreRow From(StoreRecord s, int? requiredStaffCount = null) =>
        new(s.Id, s.Code, s.Name, s.Brand, s.Address, s.Timezone, s.IsActive, requiredStaffCount);

    public string AddressText => string.IsNullOrWhiteSpace(Address) ? "—" : Address!;
    public string StatusText => IsActive ? "Aktiv" : "Deaktiv";

    /// <summary>
    /// «Təyin edilməyib» ilə «0» AYRI göstərilir: birincisi unudulmuş parametrdir,
    /// ikincisi isə filialın yoxlamadan QƏSDƏN çıxarılmasıdır.
    /// </summary>
    public string RequiredStaffText => RequiredStaffCount switch
    {
        null => "—",
        0    => "yoxlanmır",
        var n => n.Value.ToString(CultureInfo.CurrentCulture),
    };
}
