using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using TaskEntity = KompasOS.Core.Domain.Tasks.TaskItem;

namespace KompasOS.UI.ViewModels.Tasks;

/// <summary>
/// Filialın tapşırıq lövhəsi + «Yeni tapşırıq» axını.
///
/// <para>
/// <b>İKİ AYRI SƏLAHİYYƏT, İKİ AYRI SƏTH.</b> <see cref="CanViewBoard"/>
/// (<c>can_view_employee_reports</c>) BAŞQALARININ tapşırıqlarını görmək, <see cref="CanAssign"/>
/// (<c>can_assign_tasks</c>) isə tapşırıq yazmaq deməkdir. Onlar bir-birini əvəz etmir: filialın
/// lövhəsini görən hər kəs iş verə bilməz, iş verən hər kəs isə lövhəni görməyə bilər.
/// </para>
///
/// <para>
/// <b>«Görmək = səlahiyyət»:</b> bayrağı olmayan üçün lövhə də, düymə də vizual ağacdan çıxır
/// (bax <c>TaskBoardView.xaml</c> — <c>Visibility</c> bağlanır, <c>IsEnabled</c> YOX). Buradakı
/// yoxlama TƏKRARDIR; əsl qapı <see cref="TaskWorkflowUseCase"/>-dədir və rədd halında
/// <see cref="TaskWorkflowOutcome.PermissionDenied"/> qaytarıb audit sətri yazır.
/// </para>
///
/// <para>
/// <b>«Mənim tapşırıqlarım» bayraqsızdır</b> — süzgəc <c>assignee = özü</c>-dür
/// (<see cref="TaskWorkflowUseCase.ListMyOpenTasksAsync"/>). Ona bayraq tələb etmək bayraqsız
/// istifadəçini ona verilmiş işi görməkdən məhrum edərdi.
/// </para>
/// </summary>
public partial class TaskBoardViewModel : ObservableObject
{
    private readonly TaskWorkflowUseCase _tasks;
    private readonly IStoreRepository _stores;
    private readonly IEmployeeDirectory _directory;
    private readonly IServerClock _clock;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<TaskBoardViewModel> _log;

    private readonly Dictionary<Guid, string> _employeeNames = new();
    private readonly Dictionary<Guid, string> _storeNames = new();

    public TaskBoardViewModel(
        TaskWorkflowUseCase tasks,
        IStoreRepository stores,
        IEmployeeDirectory directory,
        IServerClock clock,
        ICurrentActorContext actor,
        ILogger<TaskBoardViewModel> log)
    {
        _tasks = tasks;
        _stores = stores;
        _directory = directory;
        _clock = clock;
        _actor = actor;
        _log = log;
    }

    // ─────────────────────────── vəziyyət ───────────────────────────

    /// <summary>Filialın lövhəsi — BAŞQALARININ tapşırıqları da daxil.</summary>
    public ObservableCollection<TaskRow> BoardItems { get; } = new();

    /// <summary>Aktorun ÖZ bağlanmamış tapşırıqları.</summary>
    public ObservableCollection<TaskRow> MyItems { get; } = new();

    /// <summary>Yaratma dialoqunun filial siyahısı — yalnız AKTİV filiallar.</summary>
    public ObservableCollection<TaskStoreOption> Stores { get; } = new();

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

    /// <summary>Bağlanmış (təsdiqlənmiş/ləğv edilmiş) tapşırıqlar da göstərilsinmi.</summary>
    [ObservableProperty] private bool _showClosed;

    /// <summary>
    /// Vendor Root sessiyasında şirkət HƏLƏ seçilməyib — sorğu göndərilmir və səbəb yazılır
    /// (sükutla boş lövhə göstərmək «tapşırıq yoxdur» kimi oxunardı).
    /// </summary>
    [ObservableProperty] private bool _needsTenantSelection;

    public bool CanViewBoard => _actor.HasPermission(Permission.CanViewEmployeeReports);
    public bool CanAssign => _actor.HasPermission(Permission.CanAssignTasks);

    public bool HasBoardItems => BoardItems.Count > 0;
    public bool HasMyItems => MyItems.Count > 0;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranın sorğularının getdiyi şirkət. Vendor Root sessiyasında başlıqdan seçilən
    /// şirkət <see cref="ICurrentActorContext.ActingScope"/>-dadır; <c>CurrentScope</c> orada
    /// cross-tenant Root qalır və onunla sorğu göndərmək başqa şirkətlərin sətirlərini
    /// qarışdırardı. Setter yalnız test/debug üçündür.
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    /// <summary>
    /// Yaratma dialoqu — test seaması. Prodda modal <c>TaskCreateWindow</c> açılır.
    /// <para>
    /// İkinci parametr filialın işçilərini gətirən yükləyicidir: siyahı dialoq FİLİAL
    /// seçildikdən sonra oxunur, çünki bütün kirayəçinin işçisini bir combo-ya tökmək
    /// böyük şəbəkədə seçimi mümkünsüz edir.
    /// </para>
    /// </summary>
    public Func<IReadOnlyList<TaskStoreOption>,
                Func<Guid, Task<IReadOnlyList<TaskAssigneeOption>>>,
                TaskDraft?> CreatePrompt
    { get; set; } = Views.Tasks.TaskCreateWindow.Prompt;

    // ─────────────────────────── yükləmə ───────────────────────────

    /// <param name="notice">
    /// Yükləmədən ƏVVƏLKİ əməliyyatın nəticəsi (məsələn «tapşırıq yaradıldı»). Yenilənmə
    /// icmalı onu ÜSTÜNDƏN yazsaydı, istifadəçi əməliyyatın alınıb-alınmadığını görməzdi.
    /// </param>
    public async Task LoadAsync(string? notice = null)
    {
        OnPropertyChanged(nameof(CanViewBoard));
        OnPropertyChanged(nameof(CanAssign));
        CreateCommand.NotifyCanExecuteChanged();

        BoardItems.Clear();
        MyItems.Clear();
        Stores.Clear();
        _employeeNames.Clear();
        _storeNames.Clear();
        NotifyCollectionsChanged();

        if (!_actor.IsAuthenticated)
        {
            StatusMessage = "Sessiya bağlanıb — yenidən daxil olun.";
            return;
        }

        NeedsTenantSelection = _actor.ActingScope.IsRoot;
        if (NeedsTenantSelection)
        {
            StatusMessage = "Tapşırıqlar hər şirkət üçün ayrıdır — başlıqdan şirkəti seçin.";
            return;
        }

        try
        {
            IsBusy = true;
            // Hər yükləmə cəhdi bayrağı SIFIRLAYIR: əks halda bir uğursuzluqdan sonra ekran
            // həmişəlik «yüklənmədi» vəziyyətində qalardı və uğurlu təkrar cəhd görünməzdi.
            LoadFailed = false;
            StatusMessage = "Yüklənir…";

            var now = await VerifiedNowAsync();
            await LoadDirectoryAsync();
            await LoadMyTasksAsync(now);

            // Lövhə sorğusu rədd edilibsə səbəb ÜSTÜNDƏN YAZILMIR — icmal mətni onu
            // «tapşırıq yoxdur» kimi gizlədərdi.
            var boardOk = !CanViewBoard || await LoadBoardAsync(now);
            if (boardOk)
                StatusMessage = string.Join(" ", new[] { notice, SummaryText() }.Where(s => !string.IsNullOrEmpty(s)));
        }
        catch (NotSupportedException ex)
        {
            // Adapter portu implement etmir — səbəb AÇIQ deyilir, boş lövhə göstərilmir.
            _log.LogWarning(ex, "TASK_BOARD_PORT_MISSING");
            StatusMessage = "Tapşırıq lövhəsi bu quraşdırmada oxuna bilmir — verilənlər bazası " +
                            "adapteri filial üzrə oxu yolunu dəstəkləmir. Sistem administratoruna bildirin.";
        }
        catch (StoreScopeViolationException ex)
        {
            _log.LogWarning(ex, "TASK_BOARD_SCOPE_DENIED op={Op}", ex.Operation);
            StatusMessage = "Bu filialın tapşırıqlarına baxmaq səlahiyyətiniz yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TASK_BOARD_LOAD_FAILED");
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Tapşırıqlar yüklənmədi");
        }
        finally
        {
            IsBusy = false;
            NotifyCollectionsChanged();
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>
    /// Süzgəc dəyişəndə siyahı yenilənir. <b>Davam edən yükləmə varkən İKİNCİ yükləmə
    /// başlamır:</b> hər iki axın eyni <see cref="ObservableCollection{T}"/>-ları təmizləyib
    /// doldurur və üst-üstə düşsəydi sətirlər qarışardı (layihənin bilinən həssas sahəsi —
    /// bax CLAUDE.md, konkurentlik). Setter binding-dən, yəni UI thread-indən çağırılır;
    /// <c>await</c>-lardan sonra davam da həmin kontekstə qayıdır.
    /// </summary>
    partial void OnShowClosedChanged(bool value)
    {
        if (IsBusy) return;
        _ = LoadAsync();
    }

    /// <summary>
    /// TƏSDİQLƏNMİŞ server vaxtı; etibarsız olduqda <c>null</c> — gecikmə nişanı çəkilmir
    /// (bax <see cref="TaskRow"/> konstruktoru).
    /// </summary>
    private async Task<DateTimeOffset?> VerifiedNowAsync()
    {
        try
        {
            var (now, trust) = await _clock.NowAsync();
            return trust == TimeTrustLevel.Untrusted ? null : now.ToUniversalTime();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TASK_BOARD_CLOCK_UNAVAILABLE");
            LoadFailed = true;
            return null;
        }
    }

    private async Task LoadDirectoryAsync()
    {
        var scope = _actor.ActingScope;

        // Yalnız aktiv filiallar tapşırıq hədəfi ola bilər — bağlanmış filiala iş yazmaq
        // heç kimin görməyəcəyi bir göstərişdir.
        var stores = await _stores.ListAsync(scope, includeInactive: false);
        var storeScope = ActingStoreScope;
        foreach (var store in stores.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            _storeNames[store.Id] = store.Name;
            // Seçim siyahısına YALNIZ aktorun sahəsindəki filiallar düşür. Əvvəl menecer
            // başqa filialı (və onun işçilərini) görürdü, saxlayanda isə «səlahiyyətiniz
            // yoxdur (task.assign)» alırdı — görmək = səlahiyyət (canlı QA, 2026-09-26).
            // Ad xəritəsi isə bütün filialları saxlayır: lövhədəki köhnə sətir adla görünsün.
            if (storeScope.CoversStore(store.Id))
                Stores.Add(new TaskStoreOption(store.Id, store.Name));
        }

        // Ad xəritəsi: sətirdə GUID görünməsin. Ad tapılmasa UYDURULMUR (bax `NameOf`).
        var people = await _directory.ListActiveAsync(scope);
        foreach (var person in people) _employeeNames[person.Id] = person.FullName;
    }

    private async Task LoadMyTasksAsync(DateTimeOffset? now)
    {
        var result = await _tasks.ListMyOpenTasksAsync(ActingStoreScope, _actor.ActorId, _actor.ActorId);
        foreach (var task in Order(result.Tasks)) MyItems.Add(Row(task, now));
    }

    /// <returns><c>false</c> — sorğu rədd edildi və səbəb <see cref="StatusMessage"/>-ə yazıldı.</returns>
    private async Task<bool> LoadBoardAsync(DateTimeOffset? now)
    {
        var result = await _tasks.ListForStoreScopeAsync(
            ActingStoreScope, _actor.ActorId, outstandingOnly: !ShowClosed);

        if (result.Outcome != TaskWorkflowOutcome.Ok)
        {
            // Domen qapısı UI-dakından fərqli cavab verdi (fərdi DENY və s.) — istifadəçi
            // səbəbi AÇIQ mətnlə görür, boş lövhə ilə deyil.
            StatusMessage = TaskWorkflowUseCase.DescribeOutcome(result.Outcome);
            return false;
        }

        foreach (var task in Order(result.Tasks)) BoardItems.Add(Row(task, now));
        return true;
    }

    private static IEnumerable<TaskEntity> Order(IReadOnlyList<TaskEntity> tasks) =>
        tasks.OrderBy(t => t.Deadline);

    private TaskRow Row(TaskEntity task, DateTimeOffset? now) =>
        new(task, NameOf, StoreNameOf, now);

    private string NameOf(Guid employeeId) =>
        _employeeNames.TryGetValue(employeeId, out var name)
            ? name
            // İşçi deaktiv edilmiş ola bilər — ad uydurulmur, tanınan qısa forma yazılır.
            : "İşçi #" + employeeId.ToString()[..8];

    private string StoreNameOf(Guid storeId) =>
        _storeNames.TryGetValue(storeId, out var name) ? name : "Filial #" + storeId.ToString()[..8];

    /// <summary>
    /// Alt sətir. Siyahı boşdursa BOŞ qalır — boş vəziyyət kartı eyni şeyi onsuz da deyir;
    /// əvvəl eyni cümlə ekranda iki-üç dəfə görünürdü (canlı QA, 2026-09-26).
    /// </summary>
    private string SummaryText()
    {
        if (!CanViewBoard)
        {
            return MyItems.Count > 0
                ? $"Sizə {MyItems.Count} açıq tapşırıq təyin olunub."
                : string.Empty;
        }

        var overdue = BoardItems.Count(r => r.IsOverdue);
        return BoardItems.Count == 0
            ? string.Empty
            : overdue > 0
                ? $"{BoardItems.Count} tapşırıq — bunlardan {overdue}-i vaxtı keçib."
                : $"{BoardItems.Count} tapşırıq.";
    }

    private void NotifyCollectionsChanged()
    {
        OnPropertyChanged(nameof(HasBoardItems));
        OnPropertyChanged(nameof(HasMyItems));
    }

    /// <summary>
    /// Sorğunun mağaza sahəsi. Adi sessiyada login-dən gələn scope olduğu kimi işlədilir;
    /// vendor Root sessiyasında isə həmin scope Root tenant-ı daşıyır və seçilmiş şirkətlə
    /// birləşdirilməlidir — əks halda lövhə bütün kirayəçilərin sətirlərini qarışdırardı.
    /// </summary>
    private StoreScope ActingStoreScope
    {
        get
        {
            var scope = _actor.CurrentStoreScope;
            if (scope.Tenant.TenantId == ScopeTenantId) return scope;

            var acting = TenantScope.Create(ScopeTenantId);
            return scope.Category == StoreScopeCategory.AllStores
                ? StoreScope.AllStores(acting)
                : StoreScope.ForStores(acting, scope.StoreIds);
        }
    }

    // ─────────────────────────── yaratma ───────────────────────────

    private bool CanCreate() => !IsBusy && CanAssign && !NeedsTenantSelection;

    /// <summary>
    /// «Yeni tapşırıq». Hədəf FİLİAL seçiləndə məsul şəxsi domen tapır
    /// (<see cref="TaskWorkflowUseCase.AssignToStoreAsync"/>) — ekran menecer TƏXMİN ETMİR;
    /// konkret şəxs seçiləndə isə adlı təyinat yolu işləyir.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        // İkinci qat: düymə onsuz da vizual ağacda yoxdur, amma əmr birbaşa da çağırıla bilər.
        if (!CanAssign || NeedsTenantSelection) return;

        if (Stores.Count == 0)
        {
            StatusMessage = "Filial siyahısı boşdur — əvvəlcə Filiallar ekranından filial yaradın.";
            return;
        }

        var draft = CreatePrompt(Stores.ToList(), LoadAssigneesAsync);
        if (draft is null) return;

        try
        {
            IsBusy = true;

            var result = draft.AssigneeId is Guid person
                ? await _tasks.AssignAsync(
                    ActingStoreScope, ScopeTenantId, draft.Title, person, _actor.ActorId,
                    draft.Deadline, draft.Description, draft.Priority, draft.StoreId,
                    draft.RequiresEvidence)
                : await _tasks.AssignToStoreAsync(
                    ActingStoreScope, ScopeTenantId, draft.Title, draft.StoreId, _actor.ActorId,
                    draft.Deadline, draft.Description, draft.Priority, draft.RequiresEvidence);

            if (result.Outcome != TaskWorkflowOutcome.Ok)
            {
                // Uğursuz nəticənin izahı use case-in TƏK mənbəyindən gəlir — ekran öz
                // mətnini uydursaydı, eyni nəticə iki ekranda iki cür oxunardı.
                StatusMessage = TaskWorkflowUseCase.DescribeOutcome(result.Outcome);
                return;
            }

            await LoadAsync($"«{draft.Title}» tapşırığı yaradıldı.");
        }
        catch (StoreScopeViolationException ex)
        {
            // Əməliyyat kodu («task.assign») jurnala gedir — əvvəl ekranda görünürdü (canlı QA).
            _log.LogWarning(ex, "TASK_ASSIGN_SCOPE_DENIED op={Op}", ex.Operation);
            StatusMessage = "Bu filiala tapşırıq yazmaq səlahiyyətiniz yoxdur.";
        }
        catch (NotSupportedException ex)
        {
            _log.LogWarning(ex, "TASK_ASSIGN_PORT_MISSING");
            StatusMessage = "Filialın işçi siyahısı oxuna bilmədiyi üçün məsul menecer tapılmadı — " +
                            "tapşırığı konkret şəxsin adına yaradın.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TASK_ASSIGN_FAILED");
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Tapşırıq yaradılmadı");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Seçilmiş filialın işçiləri. Süzgəc SQL-də olmalıdır: kirayəçi siyahısı
    /// <c>LIMIT 200</c> ilə bağlıdır və müştəri tərəfdə süzmək filialın işçisini siyahıdan
    /// tamamilə düşürə bilər (<see cref="IEmployeeDirectory.ListActiveByStoreAsync"/> şərhi).
    /// Adapter həmin portu dəstəkləmirsə kirayəçi siyahısına düşülür — seçim tamamilə
    /// yoxa çıxmasın deyə.
    /// </summary>
    internal async Task<IReadOnlyList<TaskAssigneeOption>> LoadAssigneesAsync(Guid storeId)
    {
        var scope = _actor.ActingScope;
        IReadOnlyList<EmployeeSummary> source;
        try
        {
            source = await _directory.ListActiveByStoreAsync(scope, storeId);
        }
        catch (NotSupportedException ex)
        {
            _log.LogWarning(ex, "TASK_ASSIGNEE_STORE_PORT_MISSING store={Store}", storeId);

            var all = await _directory.ListActiveAsync(scope);
            var scoped = all.Where(p => p.StoreId == storeId).ToList();
            source = scoped.Count > 0 ? scoped : all;
        }

        var options = new List<TaskAssigneeOption>();
        if (OffersStoreManagerRouting) options.Add(TaskAssigneeOption.StoreManager);

        // Yalnız aktordan CİDDİ aşağı pillə və özü xaric. Əvvəl menecerin siyahısında HR və
        // kamera nəzarətçisi (eyni pillə) də var idi (canlı QA, 2026-09-26). Özünə tapşırıq
        // yazmaq isə onu təsdiqləyə biləcək adam qoymur — icraçı öz sübutunu təsdiqləyə bilmir.
        options.AddRange(source
            .Where(p => p.Id != _actor.ActorId && RoleGuard.CanActOn(_actor.ActorRole, p.Role))
            .Select(p => new TaskAssigneeOption(p.Id, p.FullName)));
        return options;
    }

    /// <summary>
    /// «Filialın meneceri (avtomatik)» seçimi mağaza meneceri üçün TƏKLİF EDİLMİR: öz filialı
    /// üçün o, tapşırığı ÖZÜNƏ yazır (canlı QA: menecer «avtomatik» seçdi, tapşırıq özünə
    /// düşdü və filialda onu təsdiqləyə biləcək adam qalmadı); başqa filial üçün isə eyni
    /// pillədəki həmkarına iş vermiş olur.
    /// </summary>
    private bool OffersStoreManagerRouting => _actor.ActorRole != SystemRole.StoreManager;
}
