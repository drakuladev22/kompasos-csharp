using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Application.Shifts;
using KompasOS.Core.Domain.Shifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Shifts;

/// <summary>
/// NÖVBƏ DƏYİŞMƏ TƏSDİQİ — <c>can_approve_shift_swap</c> sahibinin növbəsi (#23).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="ShiftSwapUseCase"/> tam yazılmışdı (təqdim, menecer qeydi,
/// təsdiq, rədd, münaqişə aşkarlanması, bildiriş), real Postgres anbarı DI-da qoşulmuşdu və
/// kiosk tərəfindən işçi sorğu GÖNDƏRƏ bilirdi — lakin sorğunu GÖRƏN ekran yox idi. Yəni
/// işçinin göndərdiyi hər sorğu <c>PENDING_APPROVAL</c>-da əbədi qalırdı.
/// </para>
///
/// <para>
/// <b>Niyə bu sükutlu itki idi:</b> təsdiqlənməyən sorğu işçinin növbəsini DƏYİŞMİR — həmin
/// gün işə çıxmayan işçiyə «İcazəsiz Qayıb» yazılır və cərimə hesablanır. Ekranın olmaması
/// birbaşa haqsız cərimə doğururdu.
/// </para>
///
/// <para>
/// <b>Səlahiyyət:</b> use-case hər əməliyyatda <c>can_approve_shift_swap</c> tələb edir və
/// <see cref="StoreScope"/> ilə mağaza kəsimini tətbiq edir. Ekran qapını TƏKRARLAMIR.
/// </para>
/// </summary>
public partial class ShiftSwapApprovalViewModel : ObservableObject
{
    /// <summary>
    /// Rədd səbəbinin minimum uzunluğu — <b>Root parametri DEYİL</b>: human-erqonomikasıdır,
    /// <see cref="AttendanceApprovalUseCase"/>-dəki eyni qərarla uzlaşdırılıb. Boş səbəb
    /// işçiyə gedən bildirişi mənasız edərdi («rədd edildi», niyəsi yox).
    /// </summary>
    public const int MinRejectReasonLength = 10;

    private readonly ShiftSwapUseCase _swaps;
    private readonly IEmployeeDirectory _employees;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<ShiftSwapApprovalViewModel> _log;

    public ObservableCollection<SwapRowViewModel> Requests { get; } = new();
    public ObservableCollection<StoreFilterOption> Stores { get; } = new();

    [ObservableProperty] private SwapRowViewModel? _selectedRequest;
    [ObservableProperty] private StoreFilterOption? _selectedStore;
    [ObservableProperty] private string _decisionReason = string.Empty;
    [ObservableProperty] private string _managerNote = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public ShiftSwapApprovalViewModel(
        ShiftSwapUseCase swaps,
        IEmployeeDirectory employees,
        IBenchmarkMetricProvider stores,
        ICurrentActorContext actor,
        ILogger<ShiftSwapApprovalViewModel> log)
    {
        _swaps = swaps ?? throw new ArgumentNullException(nameof(swaps));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _stores = stores ?? throw new ArgumentNullException(nameof(stores));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            // Növbə sorğusu bir şirkətin sənədidir; Root sessiyasında «hansı şirkət?»
            // sualının cavabı yoxdur və cross-tenant növbə izolyasiyanı pozardı.
            StatusMessage = "Növbə dəyişmə növbəsi bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            if (Stores.Count == 0) await LoadStoresAsync(scope).ConfigureAwait(true);
            await ReloadAsync().ConfigureAwait(true);

            StatusMessage = Requests.Count == 0
                ? "Təsdiq gözləyən növbə dəyişmə sorğusu yoxdur."
                : $"{Requests.Count} sorğu təsdiq gözləyir.";
        }
        catch (ShiftPermissionException)
        {
            // Fail-closed: səlahiyyət xətası boş siyahıya çevrilmir — «sorğu yoxdur» ilə
            // «icazən yoxdur» fərqli hallardır və qarışdırılsa təsdiq növbəsi görünməz qalardı.
            StatusMessage = "Bu ekran üçün «Növbə dəyişməni təsdiqlə» icazəsi tələb olunur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "SHIFT_SWAP_INBOX_LOAD_FAILED");
            StatusMessage = "Növbə yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    private async Task LoadStoresAsync(TenantScope scope)
    {
        // «Hamısı» seçimi ilk sıradadır: təsdiqçi adətən bütün mağazaların növbəsinə baxır,
        // mağaza süzgəci isə yalnız iri şəbəkədə lazım olur.
        Stores.Add(new StoreFilterOption(null, "Bütün filiallar"));

        var storeScope = _actor.CurrentStoreScope;
        var all = await _stores.ActiveStoresAsync(scope).ConfigureAwait(true);
        foreach (var kv in all.OrderBy(k => k.Value, StringComparer.CurrentCulture))
        {
            if (!storeScope.CoversStore(kv.Key)) continue;
            Stores.Add(new StoreFilterOption(kv.Key, kv.Value));
        }
        SelectedStore ??= Stores.FirstOrDefault();
    }

    private async Task ReloadAsync()
    {
        var scope = _actor.CurrentScope;
        var pending = await _swaps.PendingInboxAsync(
            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId, SelectedStore?.Id)
            .ConfigureAwait(true);

        var names = await ResolveNamesAsync(scope, pending).ConfigureAwait(true);

        Requests.Clear();
        foreach (var r in pending.OrderBy(r => r.TargetDate))
            Requests.Add(new SwapRowViewModel(r, names.TryGetValue(r.EmployeeId, out var n) ? n : "—"));
    }

    /// <summary>
    /// İşçi adları AYRICA çəkilir: aqreqat yalnız <c>EmployeeId</c> daşıyır və siyahıda GUID
    /// göstərmək təsdiqçini «kimin sorğusudur?» sualı ilə tək qoyardı.
    /// </summary>
    private async Task<Dictionary<Guid, string>> ResolveNamesAsync(
        TenantScope scope, IReadOnlyList<ShiftSwapRequest> pending)
    {
        var map = new Dictionary<Guid, string>();
        if (pending.Count == 0) return map;

        try
        {
            foreach (var e in await _employees.ListActiveAsync(scope).ConfigureAwait(true))
                map[e.Id] = e.FullName;
        }
        catch (Exception ex)
        {
            // Ad çözülməsə siyahı YENƏ göstərilir — «—» ilə. Sorğunu gizlətmək daha pisdir.
            _log.LogDebug(ex, "SHIFT_SWAP_NAME_RESOLVE_FAILED");
        }

        return map;
    }

    // ─────────────── qərarlar ───────────────

    [RelayCommand]
    public async Task ApproveAsync()
    {
        if (SelectedRequest is not { } row)
        {
            StatusMessage = "Əvvəlcə sorğu seçin.";
            return;
        }

        await DecideAsync(
            () => _swaps.ApproveAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id, _actor.ActorId),
            okAz: $"{row.EmployeeName} — {row.TargetDateText} təsdiqləndi.",
            logKey: "SHIFT_SWAP_APPROVE_FAILED").ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task RejectAsync()
    {
        if (SelectedRequest is not { } row)
        {
            StatusMessage = "Əvvəlcə sorğu seçin.";
            return;
        }

        if (DecisionReason.Trim().Length < MinRejectReasonLength)
        {
            StatusMessage =
                $"Rədd səbəbi ən azı {MinRejectReasonLength} simvol olmalıdır — işçiyə səbəblə bildiriş gedir.";
            return;
        }

        await DecideAsync(
            () => _swaps.RejectAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id,
                _actor.ActorId, DecisionReason.Trim()),
            okAz: $"{row.EmployeeName} — {row.TargetDateText} rədd edildi.",
            logKey: "SHIFT_SWAP_REJECT_FAILED").ConfigureAwait(true);

        DecisionReason = string.Empty;
    }

    [RelayCommand]
    public async Task AttachNoteAsync()
    {
        if (SelectedRequest is not { } row)
        {
            StatusMessage = "Əvvəlcə sorğu seçin.";
            return;
        }

        if (string.IsNullOrWhiteSpace(ManagerNote))
        {
            StatusMessage = "Qeyd mətni boş ola bilməz.";
            return;
        }

        await DecideAsync(
            () => _swaps.AttachManagerNoteAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id,
                _actor.ActorId, ManagerNote.Trim()),
            okAz: "Menecer qeydi əlavə olundu — sorğunun STATUSU dəyişmədi.",
            logKey: "SHIFT_SWAP_NOTE_FAILED").ConfigureAwait(true);

        ManagerNote = string.Empty;
    }

    /// <summary>
    /// Üç komandanın ortaq qabığı. <b>Nəticə kodu sükutla udulmur</b> — use-case
    /// <see cref="ShiftSwapOutcome"/> qaytarır və hər dəyər üçün istifadəçi dilində səbəb var;
    /// «heç nə olmadı» görüntüsü təsdiqçini eyni düyməni təkrar basmağa məcbur edərdi.
    /// </summary>
    private async Task DecideAsync(Func<Task<ShiftSwapResult>> action, string okAz, string logKey)
    {
        try
        {
            IsBusy = true;
            var result = await action().ConfigureAwait(true);
            StatusMessage = result.Outcome == ShiftSwapOutcome.Ok ? okAz : DescribeAz(result.Outcome);
            await ReloadAsync().ConfigureAwait(true);
        }
        catch (StoreScopeViolationException)
        {
            StatusMessage = "Bu sorğu sizin mağaza kəsiminizdən kənardadır.";
        }
        catch (ShiftPermissionException)
        {
            StatusMessage = "Bu əməliyyat üçün icazəniz yoxdur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "{Key}", logKey);
            StatusMessage = "Əməliyyat alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    internal static string DescribeAz(ShiftSwapOutcome outcome) => outcome switch
    {
        ShiftSwapOutcome.Ok => "Tamamlandı.",
        ShiftSwapOutcome.UntrustedClock =>
            "Server saatı doğrulanmayıb — qərar yazılmadı. Vaxt-həssas qərar etibarsız saatla verilə bilməz.",
        ShiftSwapOutcome.NotFound => "Sorğu tapılmadı — başqası artıq qərar vermiş ola bilər.",
        ShiftSwapOutcome.InvalidInput => "Sorğu məlumatı yararsızdır.",
        ShiftSwapOutcome.InvalidState => "Sorğu artıq qərara bağlanıb.",
        ShiftSwapOutcome.ModuleDisabled => "Növbə dəyişmə modulu söndürülüb.",
        ShiftSwapOutcome.PastDate => "Keçmiş tarixə sorğu qərara bağlana bilməz.",
        ShiftSwapOutcome.LeadWindowExceeded => "Tarix icazəli pəncərədən kənardadır.",
        ShiftSwapOutcome.DuplicateOpenRequest => "Həmin tarix üçün artıq açıq sorğu var.",
        ShiftSwapOutcome.PermissionDenied => "İcazəniz yoxdur («Növbə dəyişməni təsdiqlə»).",
        // Naməlum dəyər GİZLƏDİLMİR: enum genişlənsə ekran susmamalı, xam adı göstərməlidir.
        _ => $"Nəticə: {outcome}",
    };

    public sealed record StoreFilterOption(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }
}

/// <summary>Növbənin bir sətri — aqreqat dəyərləri istifadəçi dilinə burada çevrilir.</summary>
public sealed class SwapRowViewModel
{
    public SwapRowViewModel(ShiftSwapRequest request, string employeeName)
    {
        Id = request.Id;
        EmployeeName = employeeName;
        TargetDate = request.TargetDate;
        Reason = request.Reason;
        ManagerNote = request.ManagerNote ?? string.Empty;
        CreatedAt = request.CreatedAt;
        HasManagerNote = !string.IsNullOrWhiteSpace(request.ManagerNote);
    }

    public Guid Id { get; }
    public string EmployeeName { get; }
    public DateOnly TargetDate { get; }
    public string Reason { get; }
    public string ManagerNote { get; }
    public DateTimeOffset CreatedAt { get; }
    public bool HasManagerNote { get; }

    public string TargetDateText => TargetDate.ToString("dd.MM.yyyy");
    public string CreatedText => CreatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");

    /// <summary>
    /// Sorğunun nə qədər gözlədiyi. Təsdiqçi üçün ƏSAS siqnal budur — tarixi tək başına
    /// göstərmək «bu neçə gündür gözləyir?» sualını cavabsız qoyardı.
    /// </summary>
    public int WaitingDays => Math.Max(0, (int)(DateTimeOffset.UtcNow - CreatedAt).TotalDays);
}
