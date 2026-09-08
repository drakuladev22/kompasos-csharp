using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Offboarding;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Offboarding;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Offboarding;

/// <summary>
/// İŞDƏN ÇIXMA CHECKLIST-İ — avadanlıq, hesablaşma, çıxış müsahibəsi (#26).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="OffboardingChecklistUseCase"/> tam yazılmışdı (bloklayıcı
/// bəndlərin qapısı, hadisə yayımı, audit) və hər iki cədvəl canlı sxemdə vardı — lakin nə
/// anbar, nə DI qeydiyyatı, nə də ekran mövcud idi. Yəni «işdən çıxan işçidən avadanlığı
/// geri al, hesabı bağla» prosesi proqramda ÜMUMİYYƏTLƏ izlənmirdi; avadanlıq geri
/// alınmadan bağlanan proses real maddi itkidir.
/// </para>
///
/// <para>
/// <b>Checklist DEAKTİVASİYANI BLOKLAMIR</b> — aqreqatın qaydası budur: «işdən çıxarma hüquqi
/// faktdır». Checklist deaktivasiyadan SONRA yaradılır və yalnız TAMAMLANMA bloklayıcı
/// bəndlərə tabedir. Ekran bunu təkrarlamır, sadəcə sayğacda göstərir.
/// </para>
/// </summary>
public partial class OffboardingViewModel : ObservableObject
{
    /// <summary>
    /// Yeni checklist üçün standart bəndlər. <b>Root parametri DEYİL</b>: bunlar prosesin
    /// TƏRİFİDİR (avadanlıq → hesablaşma → müsahibə) və <c>checklist_item_templates</c>
    /// cədvəli doldurulanda oradan gələcək. Hazırda şablon cədvəli boşdur, ona görə minimal
    /// standart dəst kodda saxlanılır — boş checklist yaratmaq prosesi mənasız edərdi.
    /// </summary>
    internal static readonly IReadOnlyList<(ChecklistItemCategory Category, string Text, bool Blocking)>
        DefaultTemplate = new[]
        {
            (ChecklistItemCategory.Equipment, "Kassa açarı və kart geri alındı", true),
            (ChecklistItemCategory.Equipment, "Форма/geyim geri alındı", false),
            (ChecklistItemCategory.Settlement, "Son əməkhaqqı hesablandı", true),
            (ChecklistItemCategory.Settlement, "Açıq cərimə/borc bağlandı", true),
            (ChecklistItemCategory.ExitInterview, "Çıxış müsahibəsi keçirildi", false),
        };

    private readonly OffboardingChecklistUseCase _offboarding;
    private readonly IOffboardingChecklistRepository _repo;
    private readonly IEmployeeDirectory _employees;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<OffboardingViewModel> _log;

    public ObservableCollection<OffboardingRowViewModel> Checklists { get; } = new();
    public ObservableCollection<ChecklistItemViewModel> Items { get; } = new();
    public ObservableCollection<EmployeeOption> Candidates { get; } = new();

    [ObservableProperty] private OffboardingRowViewModel? _selectedChecklist;
    [ObservableProperty] private ChecklistItemViewModel? _selectedItem;
    [ObservableProperty] private EmployeeOption? _selectedEmployee;
    [ObservableProperty] private string _itemNote = string.Empty;
    [ObservableProperty] private bool _showCompleted;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public OffboardingViewModel(
        OffboardingChecklistUseCase offboarding,
        IOffboardingChecklistRepository repo,
        IEmployeeDirectory employees,
        ICurrentActorContext actor,
        ILogger<OffboardingViewModel> log)
    {
        _offboarding = offboarding ?? throw new ArgumentNullException(nameof(offboarding));
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Offboarding bir şirkətin prosesidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            var names = await ResolveNamesAsync(scope).ConfigureAwait(true);

            Candidates.Clear();
            foreach (var kv in names.OrderBy(k => k.Value, StringComparer.CurrentCulture))
                Candidates.Add(new EmployeeOption(kv.Key, kv.Value));
            SelectedEmployee ??= Candidates.FirstOrDefault();

            var rows = await _repo.ListOpenAsync(scope.TenantId, ShowCompleted).ConfigureAwait(true);

            Checklists.Clear();
            foreach (var s in rows)
                Checklists.Add(new OffboardingRowViewModel(s, names.TryGetValue(s.EmployeeId, out var n) ? n : "—"));

            StatusMessage = Checklists.Count == 0
                ? (ShowCompleted ? "Offboarding qeydi yoxdur." : "Açıq offboarding yoxdur.")
                : $"{Checklists.Count} checklist — {Checklists.Count(c => c.OpenBlockingItems > 0)}-də bloklayıcı bənd açıqdır.";
        }
        catch (NotSupportedException)
        {
            StatusMessage = "Bu quraşdırmada offboarding siyahısı dəstəklənmir (anbar portu implementasiya olunmayıb).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "OFFBOARDING_LOAD_FAILED");
            StatusMessage = "Siyahı yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    private async Task<Dictionary<Guid, string>> ResolveNamesAsync(TenantScope scope)
    {
        var map = new Dictionary<Guid, string>();
        try
        {
            foreach (var e in await _employees.ListActiveAsync(scope).ConfigureAwait(true))
                map[e.Id] = e.FullName;
        }
        catch (Exception ex)
        {
            // Ad çözülməsə siyahı YENƏ göstərilir — açıq offboarding-i gizlətmək daha pisdir.
            _log.LogDebug(ex, "OFFBOARDING_NAME_RESOLVE_FAILED");
        }
        return map;
    }

    /// <summary>Seçilmiş checklist-in bəndlərini yükləyir.</summary>
    [RelayCommand]
    public async Task LoadItemsAsync()
    {
        if (SelectedChecklist is not { } row)
        {
            StatusMessage = "Əvvəlcə checklist seçin.";
            return;
        }

        try
        {
            IsBusy = true;
            var checklist = await _repo
                .GetByIdAsync(_actor.CurrentScope.TenantId, row.ChecklistId).ConfigureAwait(true);

            Items.Clear();
            if (checklist is null)
            {
                StatusMessage = "Checklist tapılmadı — siyahını yeniləyin.";
                return;
            }

            foreach (var i in checklist.Items.OrderBy(i => i.PositionNo))
                Items.Add(new ChecklistItemViewModel(i));

            StatusMessage = $"{row.EmployeeName}: {Items.Count} bənd.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "OFFBOARDING_ITEMS_FAILED");
            StatusMessage = "Bəndlər yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public async Task CreateAsync()
    {
        if (SelectedEmployee is not { } employee)
        {
            StatusMessage = "Əvvəlcə işçi seçin.";
            return;
        }

        var scope = _actor.CurrentScope;
        var now = DateTimeOffset.UtcNow;
        var checklistId = Guid.NewGuid();

        var items = DefaultTemplate.Select((t, index) => new OffboardingChecklistItem(
            itemId: Guid.NewGuid(),
            tenantId: scope.TenantId,
            checklistId: checklistId,
            positionNo: index + 1,
            category: t.Category,
            itemText: t.Text,
            createdAt: now,
            updatedAt: now,
            isBlocking: t.Blocking)).ToList();

        await RunAsync(
            () => _offboarding.CreateAsync(
                _actor.CurrentStoreScope, scope.TenantId, employee.Id, _actor.ActorId, items),
            okAz: $"{employee.FullName} üçün offboarding başladıldı ({items.Count} bənd).",
            logKey: "OFFBOARDING_CREATE_FAILED").ConfigureAwait(true);
    }

    [RelayCommand]
    public Task MarkPassedAsync() => AnswerAsync(passed: true);

    [RelayCommand]
    public Task MarkFailedAsync() => AnswerAsync(passed: false);

    private async Task AnswerAsync(bool passed)
    {
        if (SelectedChecklist is not { } row || SelectedItem is not { } item)
        {
            StatusMessage = "Checklist və bənd seçin.";
            return;
        }

        var note = string.IsNullOrWhiteSpace(ItemNote) ? null : ItemNote.Trim();

        await RunAsync(
            () => _offboarding.AnswerItemAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.ChecklistId,
                item.Id, passed, note),
            okAz: passed ? "Bənd «keçdi» olaraq işarələndi." : "Bənd «keçmədi» olaraq işarələndi.",
            logKey: "OFFBOARDING_ANSWER_FAILED").ConfigureAwait(true);

        ItemNote = string.Empty;
        await LoadItemsAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task CompleteAsync()
    {
        if (SelectedChecklist is not { } row)
        {
            StatusMessage = "Əvvəlcə checklist seçin.";
            return;
        }

        await RunAsync(
            () => _offboarding.CompleteAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.ChecklistId, _actor.ActorId),
            okAz: $"{row.EmployeeName} üçün offboarding tamamlandı.",
            logKey: "OFFBOARDING_COMPLETE_FAILED").ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task ToggleCompletedAsync()
    {
        ShowCompleted = !ShowCompleted;
        await LoadAsync().ConfigureAwait(true);
    }

    private async Task RunAsync(Func<Task<OffboardingResult>> action, string okAz, string logKey)
    {
        try
        {
            IsBusy = true;
            var result = await action().ConfigureAwait(true);
            StatusMessage = result.Outcome == OffboardingOutcome.Ok ? okAz : DescribeAz(result.Outcome);
            await LoadAsync().ConfigureAwait(true);
        }
        catch (StoreScopeViolationException)
        {
            // Offboarding şəbəkə-səviyyəli HR proseduresidir (aqreqatın qaydası).
            StatusMessage = "Offboarding yalnız bütün filiallara çıxışı olan aktor tərəfindən aparıla bilər.";
        }
        catch (ChecklistNotCompletableException ex)
        {
            // Bloklayıcı bənd qapısı — mesaj aqreqatdan gəlir və Azərbaycancadır.
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "{Key}", logKey);
            StatusMessage = "Əməliyyat alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    internal static string DescribeAz(OffboardingOutcome outcome) => outcome switch
    {
        OffboardingOutcome.Ok => "Tamamlandı.",
        OffboardingOutcome.UntrustedClock => "Server saatı doğrulanmayıb — qərar yazılmadı.",
        OffboardingOutcome.NotFound => "Checklist tapılmadı.",
        OffboardingOutcome.InvalidState => "Checklist artıq tamamlanıb.",
        OffboardingOutcome.AlreadyOpen => "Bu işçinin artıq açıq checklist-i var.",
        OffboardingOutcome.BlockingItemsRemain =>
            "Bloklayıcı bəndlər həll olunmayıb — checklist tamamlana bilməz.",
        // Naməlum dəyər GİZLƏDİLMİR: enum genişlənsə ekran susmamalıdır.
        _ => $"Nəticə: {outcome}",
    };

    public sealed record EmployeeOption(Guid Id, string FullName)
    {
        public override string ToString() => FullName;
    }
}

/// <summary>Siyahının bir sətri — sayğaclarla.</summary>
public sealed class OffboardingRowViewModel
{
    public OffboardingRowViewModel(OffboardingSummary summary, string employeeName)
    {
        ChecklistId = summary.ChecklistId;
        EmployeeName = employeeName;
        Status = summary.Status;
        CreatedAt = summary.CreatedAt;
        CompletedAt = summary.CompletedAt;
        TotalItems = summary.TotalItems;
        UnansweredItems = summary.UnansweredItems;
        OpenBlockingItems = summary.OpenBlockingItems;
    }

    public Guid ChecklistId { get; }
    public string EmployeeName { get; }
    public OffboardingStatus Status { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? CompletedAt { get; }
    public int TotalItems { get; }
    public int UnansweredItems { get; }

    /// <summary>Sıfır olmayan sətir TAMAMLANA BİLMƏZ — ekranın ən vacib sütunu.</summary>
    public int OpenBlockingItems { get; }

    public string StatusAz => Status switch
    {
        OffboardingStatus.InProgress => "Davam edir",
        OffboardingStatus.Completed => "Tamamlandı",
        _ => Status.ToString(),
    };

    public string ProgressText => $"{TotalItems - UnansweredItems}/{TotalItems}";
    public string CreatedText => CreatedAt.LocalDateTime.ToString("dd.MM.yyyy");
    public string CompletedText => CompletedAt is { } c ? c.LocalDateTime.ToString("dd.MM.yyyy") : "—";
}

/// <summary>Bir checklist bəndi.</summary>
public sealed class ChecklistItemViewModel
{
    public ChecklistItemViewModel(OffboardingChecklistItem item)
    {
        Id = item.Id;
        PositionNo = item.PositionNo;
        Category = item.Category;
        ItemText = item.ItemText;
        IsBlocking = item.IsBlocking;
        Passed = item.Passed;
        Notes = item.Notes ?? string.Empty;
    }

    public Guid Id { get; }
    public int PositionNo { get; }
    public ChecklistItemCategory Category { get; }
    public string ItemText { get; }
    public bool IsBlocking { get; }
    public bool? Passed { get; }
    public string Notes { get; }

    public string CategoryAz => Category switch
    {
        ChecklistItemCategory.Equipment => "Avadanlıq",
        ChecklistItemCategory.Settlement => "Hesablaşma",
        ChecklistItemCategory.ExitInterview => "Çıxış müsahibəsi",
        _ => Category.ToString(),
    };

    /// <summary>
    /// <c>null</c> «cavabsız» deməkdir və «keçmədi»dən FƏRQLİDİR — ikisini eyni göstərmək
    /// hələ yoxlanılmamış bəndi problem kimi işarələyərdi.
    /// </summary>
    public string PassedAz => Passed switch
    {
        true => "Keçdi",
        false => "Keçmədi",
        _ => "Cavabsız",
    };

    public string BlockingAz => IsBlocking ? "Bəli" : "—";
}
