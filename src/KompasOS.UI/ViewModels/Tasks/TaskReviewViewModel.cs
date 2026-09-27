using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using TaskEntity = KompasOS.Core.Domain.Tasks.TaskItem;

namespace KompasOS.UI.ViewModels.Tasks;

/// <summary>
/// Sübut təsdiq növbəsi — <c>can_approve_task_evidence</c> sahibinin inbox-u.
///
/// <para>
/// <b>Niyə tapşırıq yaratma səlahiyyətindən AYRIDIR:</b> tapşırığı verən öz sübutunu
/// təsdiqləyə bilməz. Aqreqat bu qadağanı özü daşıyır (<c>TaskItem.Approve</c> self-review
/// yoxlaması) və pozulduqda use case <see cref="TaskWorkflowOutcome.InvalidState"/> qaytarır —
/// ekran həmin mətni olduğu kimi göstərir.
/// </para>
///
/// <para>
/// <b>«Görmək = səlahiyyət»:</b> bayrağı olmayan üçün növbə vizual ağacda ÜMUMİYYƏTLƏ yoxdur
/// (bax <c>TaskReviewView.xaml</c>). Buradakı yoxlama təkrardır; əsl qapı use case-dədir və
/// rədd halında audit sətri yazır.
/// </para>
/// </summary>
public partial class TaskReviewViewModel : ObservableObject
{
    private readonly TaskWorkflowUseCase _tasks;
    private readonly IStoreRepository _stores;
    private readonly IEmployeeDirectory _directory;
    private readonly IServerClock _clock;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<TaskReviewViewModel> _log;

    private readonly Dictionary<Guid, string> _employeeNames = new();
    private readonly Dictionary<Guid, string> _storeNames = new();

    public TaskReviewViewModel(
        TaskWorkflowUseCase tasks,
        IStoreRepository stores,
        IEmployeeDirectory directory,
        IServerClock clock,
        ICurrentActorContext actor,
        ILogger<TaskReviewViewModel> log)
    {
        _tasks = tasks;
        _stores = stores;
        _directory = directory;
        _clock = clock;
        _actor = actor;
        _log = log;
    }

    public ObservableCollection<TaskRow> Items { get; } = new();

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
    [ObservableProperty] private bool _needsTenantSelection;

    public bool CanReview => _actor.HasPermission(Permission.CanApproveTaskEvidence);
    public bool HasItems => Items.Count > 0;

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Sorğuların getdiyi şirkət — vendor Root sessiyasında başlıqdan seçilən şirkət
    /// (<see cref="ICurrentActorContext.ActingScope"/>), adi sessiyada login-in şirkəti.
    /// Setter yalnız test/debug üçündür.
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    /// <summary>Rədd səbəbini soruşan modal — test seaması (prodda <see cref="ReasonInputWindow"/>).</summary>
    // Lambda, metod-qrupu YOX: `ReasonInputWindow.Prompt`-un əlavə opsional parametrləri var,
    // metod qrupu üç parametrli deleqata bağlana bilmir (CS0123).
    public Func<string, string, int, string?> TextPrompt { get; set; } =
        (title, message, minLength) => ReasonInputWindow.Prompt(title, message, minLength);

    /// <summary>Təsdiq üçün son soruşma — test seaması (prodda <see cref="MessageBox"/>).</summary>
    public Func<string, string, bool> ConfirmDialog { get; set; } = (text, caption) =>
        KompasDialog.Show(text, caption, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    // ─────────────────────────── yükləmə ───────────────────────────

    /// <param name="notice">
    /// Yükləmədən ƏVVƏLKİ qərarın nəticəsi. Növbənin icmalı onu üstündən yazsaydı, istifadəçi
    /// təsdiqin/rəddin yazılıb-yazılmadığını görməzdi.
    /// </param>
    public async Task LoadAsync(string? notice = null)
    {
        OnPropertyChanged(nameof(CanReview));

        Items.Clear();
        _employeeNames.Clear();
        _storeNames.Clear();
        OnPropertyChanged(nameof(HasItems));

        if (!_actor.IsAuthenticated)
        {
            StatusMessage = "Sessiya bağlanıb — yenidən daxil olun.";
            return;
        }

        NeedsTenantSelection = _actor.ActingScope.IsRoot;
        if (NeedsTenantSelection)
        {
            StatusMessage = "Təsdiq növbəsi hər şirkət üçün ayrıdır — başlıqdan şirkəti seçin.";
            return;
        }

        if (!CanReview)
        {
            // Səth ümumiyyətlə göstərilmir; mətn yalnız birbaşa naviqasiya cəhdi üçündür.
            StatusMessage = TaskWorkflowUseCase.DescribeOutcome(TaskWorkflowOutcome.PermissionDenied);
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

            var result = await _tasks.ListAwaitingReviewAsync(ActingStoreScope, _actor.ActorId);
            if (result.Outcome != TaskWorkflowOutcome.Ok)
            {
                StatusMessage = TaskWorkflowUseCase.DescribeOutcome(result.Outcome);
                return;
            }

            // Ən çox gözləyən sətir yuxarıda: sübut göndərilmə anına görə sıralanır.
            // Aktorun ÖZ tapşırığı növbədə göstərilmir: onu təsdiqləyə bilməz (domen:
            // «icraçı öz sübutunu özü təsdiqləyə bilməz»), yəni «Təsdiqlə» düyməsi yalnız
            // xəta verərdi — görmək = səlahiyyət (canlı QA, 2026-09-26). Tapşırıq onun
            // «Mənim tapşırıqlarım» siyahısında qalır.
            foreach (var task in result.Tasks
                         .Where(t => t.AssigneeId != _actor.ActorId)
                         .OrderBy(t => t.SubmittedAt ?? t.Deadline))
                Items.Add(new TaskRow(task, NameOf, StoreNameOf, now));

            // Boş halda alt sətir SUSUR — boş vəziyyət kartı eyni şeyi onsuz da deyir; əvvəl
            // eyni cümlə ekranda iki dəfə görünürdü (canlı QA, 2026-09-26).
            var summary = Items.Count == 0
                ? string.Empty
                : $"{Items.Count} sübut sizin qərarınızı gözləyir.";
            StatusMessage = string.Join(" ", new[] { notice, summary }.Where(s => !string.IsNullOrEmpty(s)));
        }
        catch (NotSupportedException ex)
        {
            _log.LogWarning(ex, "TASK_REVIEW_PORT_MISSING");
            StatusMessage = "Təsdiq növbəsi bu quraşdırmada oxuna bilmir — verilənlər bazası " +
                            "adapteri həmin oxu yolunu dəstəkləmir. Sistem administratoruna bildirin.";
        }
        catch (StoreScopeViolationException ex)
        {
            // Əməliyyat kodu («task.review…») jurnala gedir, ekrana yox.
            _log.LogWarning(ex, "TASK_REVIEW_SCOPE_DENIED op={Op}", ex.Operation);
            StatusMessage = "Bu filialın sübutlarına baxmaq səlahiyyətiniz yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TASK_REVIEW_LOAD_FAILED");
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Təsdiq növbəsi yüklənmədi");
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(HasItems));
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    // ─────────────────────────── qərarlar ───────────────────────────

    [RelayCommand]
    private async Task ApproveAsync(TaskRow? row)
    {
        if (row is null || !CanReview || IsBusy) return;

        if (!ConfirmDialog(
                $"«{row.Title}» tapşırığının sübutu təsdiqlənsin?\n\n" +
                $"İcraçı: {row.AssigneeName}\nSübut: {row.EvidenceSummary}",
                "Sübutu təsdiqlə"))
            return;

        await DecideAsync(
            () => _tasks.ApproveEvidenceAsync(ActingStoreScope, ScopeTenantId, row.Id, _actor.ActorId),
            $"«{row.Title}» təsdiqləndi.");
    }

    [RelayCommand]
    private async Task RejectAsync(TaskRow? row)
    {
        if (row is null || !CanReview || IsBusy) return;

        var reason = TextPrompt(
            "Sübutu rədd et",
            $"«{row.Title}» tapşırığının sübutu rədd edilir. İcraçı işi yenidən görməli " +
            $"olduğu üçün səbəb konkret olmalıdır (min. {TaskEntity.MinRejectionReasonLength} simvol):",
            TaskEntity.MinRejectionReasonLength);

        // Ləğv edildi — heç nə yazılmır (rədd səbəbsiz qeydə düşməməlidir).
        if (string.IsNullOrWhiteSpace(reason)) return;

        await DecideAsync(
            () => _tasks.RejectEvidenceAsync(ActingStoreScope, ScopeTenantId, row.Id, _actor.ActorId, reason),
            $"«{row.Title}» rədd edildi — icraçıya yenidən göndərmə imkanı açıldı.");
    }

    private async Task DecideAsync(Func<Task<TaskWorkflowResult>> operation, string okMessage)
    {
        try
        {
            IsBusy = true;
            var result = await operation();
            if (result.Outcome != TaskWorkflowOutcome.Ok)
            {
                // Uğursuz nəticənin izahı use case-in TƏK mənbəyindən gəlir.
                StatusMessage = TaskWorkflowUseCase.DescribeOutcome(result.Outcome);
                return;
            }

            IsBusy = false;
            await LoadAsync(okMessage);
        }
        catch (StoreScopeViolationException ex)
        {
            _log.LogWarning(ex, "TASK_DECISION_SCOPE_DENIED op={Op}", ex.Operation);
            StatusMessage = "Bu tapşırıq üzrə qərar vermək səlahiyyətiniz yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TASK_REVIEW_DECISION_FAILED");
            LoadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Qərar yazılmadı");
        }
        finally { IsBusy = false; }
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private async Task<DateTimeOffset?> VerifiedNowAsync()
    {
        try
        {
            var (now, trust) = await _clock.NowAsync();
            return trust == TimeTrustLevel.Untrusted ? null : now.ToUniversalTime();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TASK_REVIEW_CLOCK_UNAVAILABLE");
            LoadFailed = true;
            return null;
        }
    }

    private async Task LoadDirectoryAsync()
    {
        var scope = _actor.ActingScope;

        var stores = await _stores.ListAsync(scope, includeInactive: false);
        foreach (var store in stores) _storeNames[store.Id] = store.Name;

        var people = await _directory.ListActiveAsync(scope);
        foreach (var person in people) _employeeNames[person.Id] = person.FullName;
    }

    private string NameOf(Guid employeeId) =>
        _employeeNames.TryGetValue(employeeId, out var name)
            ? name
            : "İşçi #" + employeeId.ToString()[..8];

    private string StoreNameOf(Guid storeId) =>
        _storeNames.TryGetValue(storeId, out var name) ? name : "Filial #" + storeId.ToString()[..8];

    /// <summary>
    /// Sorğunun mağaza sahəsi — vendor Root sessiyasında seçilmiş şirkətlə birləşdirilir
    /// (eyni mülahizə <see cref="TaskBoardViewModel"/>-də yazılıb).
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
}
