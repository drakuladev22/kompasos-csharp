using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.AnnualLeave;
using KompasOS.Core.Domain.AnnualLeave;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Leaves;

/// <summary>
/// FAZA 6 / Y-28 — HR-in illik məzuniyyət təsdiq ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="AnnualLeaveUseCase"/> tam yazılmışdı (submit / approve /
/// sick-leave / reject / cancel), Postgres repository-si vardı, <c>can_manage_leave_balances</c>
/// flag-i kataloqda idi — LAKİN heç bir ekran onu çağırmırdı. İşçi kioskdan illik məzuniyyət
/// sorğusu göndərəndə sorğu bazaya düşür və orada QALIRDI: HR-in onu görəcəyi yer yox idi.
/// </para>
///
/// <para>
/// <b>Çıxılacaq gün sayı burada YAZILMIR.</b> Ekran onu <see cref="AnnualLeaveEntitlementService"/>
/// vasitəsilə tarix aralığından hesablayıb GÖSTƏRİR; HR yalnız daha AZ gün (yarım gün, qismən
/// istifadə) yaza bilər və use case bunu yenidən yoxlayır. «Neçə gün silinsin» sualını sərbəst
/// mətn kimi soruşmaq məhz Y-28-in düzəltdiyi boşluq idi.
/// </para>
///
/// <para>
/// <b>Balans göstərilir, amma qərarı BLOKLAMIR:</b> balans sətri yoxdursa ekran bunu açıq
/// yazır («HR hüquq yazmayıb») və təsdiqə icazə verir — use case-in şərti UPDATE-i onsuz da
/// fail-closed rədd edəcək. UI-da qabaqcadan bloklamaq HR-ə səbəbi göstərmədən düyməni
/// söndürərdi.
/// </para>
/// </summary>
public partial class AnnualLeaveApprovalsViewModel : ObservableObject
{
    private readonly AnnualLeaveUseCase _useCase;
    private readonly AnnualLeaveEntitlementService _entitlements;
    private readonly IAnnualLeaveRepository _repo;
    private readonly IEmployeeDirectory _directory;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<AnnualLeaveApprovalsViewModel> _log;

    /// <summary>
    /// Sonuncu <see cref="LoadAsync"/> uğursuz oldumu. Qərardan sonra hansı mesajın
    /// qalacağını seçmək üçün lazımdır — mətnə görə ayırd etmək kövrək olardı.
    /// </summary>
    private bool _loadFailed;

    public ObservableCollection<AnnualLeaveApprovalRow> Pending { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private AnnualLeaveApprovalRow? _selected;

    /// <summary>HR-in əl ilə yazdığı gün sayı. Boş = aralıqdan hesablanan tam say.</summary>
    [ObservableProperty] private string _manualDaysText = string.Empty;

    [ObservableProperty] private string _decisionNote = string.Empty;

    /// <summary>Xəstəlik icazəsi üçün məcburi sənəd istinadı (balansdan gün ÇIXMIR).</summary>
    [ObservableProperty] private string _sickDocumentReference = string.Empty;

    /// <summary>
    /// «Görmək = səlahiyyət» qaydası. Marşrut qapısı da EYNİ flag-dədir — ikisi ayrılsa
    /// <c>MenuRouteParityTests</c> sınar.
    /// </summary>
    public bool CanDecide => _actor.HasPermission(Permission.CanManageLeaveBalances);

    public AnnualLeaveApprovalsViewModel(
        AnnualLeaveUseCase useCase,
        AnnualLeaveEntitlementService entitlements,
        IAnnualLeaveRepository repo,
        IEmployeeDirectory directory,
        ICurrentActorContext actor,
        ILogger<AnnualLeaveApprovalsViewModel> log)
    {
        _useCase = useCase ?? throw new ArgumentNullException(nameof(useCase));
        _entitlements = entitlements ?? throw new ArgumentNullException(nameof(entitlements));
        _repo = repo ?? throw new ArgumentNullException(nameof(repo));
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public Task LoadAsync() => LoadCoreAsync(afterDecisionOn: null);

    /// <param name="afterDecisionOn">
    /// Qərardan SONRAKI yükləmədə qərar verilən sorğunun ID-si. Sorğu siyahıda QALIBSA (qərar
    /// keçmədi — məs. sənəd yazılmayıb) seçim onda qalır; siyahıdan ÇIXIBSA seçim BOŞ qalır.
    /// <para>
    /// <b>Niyə (canlı QA, 2026-09-28):</b> qərardan sonra siyahı yenilənib avtomatik BİRİNCİ
    /// sətri seçirdi, «Təsdiqlə» düyməsi isə aktiv qalırdı. İkinci klik (iki dəfə basma, ya da
    /// cavabı gözləməyən istifadəçi) BAŞQA işçinin sorğusunu təsdiqlədi — QA-da məhz belə oldu:
    /// QA Satıcı-nın sorğusundan sonra real işçinin 21.09 sorğusu səhvən təsdiqləndi. Qərar
    /// həmişə açıq seçilmiş adama aid olmalıdır.
    /// </para>
    /// </param>
    private async Task LoadCoreAsync(Guid? afterDecisionOn)
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = null;
        _loadFailed = false;
        try
        {
            var scope = _actor.ActingScope;
            var tenantId = scope.TenantId;

            var requests = await _repo.ListPendingAsync(tenantId).ConfigureAwait(true);

            // İşçi kataloqu BİR sorğuda oxunur. Sətir başına ayrıca oxu 200 sorğu edərdi
            // və ekran Python versiyasındakı kimi donardı.
            var people = await LoadDirectoryAsync(scope).ConfigureAwait(true);

            // Çıxılacaq günlər və balanslar DƏSTƏ ilə oxunur, sətir-sətir YOX.
            //
            // Əvvəl bu döngü hər sətir üçün üç gediş-gəliş edirdi (bayram təqvimi, növbə
            // matrisi, balans). QA düymə auditi (2026-09-22) «Yenilə» düyməsini 6 saniyəyə
            // sığmayan YEGANƏ düymə kimi ölçdü. Pooler SESSİYA rejimindədir
            // (`pool_size = 15`, CLAUDE.md §7), ona görə sətir sayı ilə artan sorğu axını
            // yavaşlıqdan başqa qonşu istifadəçidə bağlantı tükənməsi kimi də görünə bilir.
            var computedDays = await _entitlements
                .CountDeductibleDaysBatchAsync(
                    scope,
                    requests.Select(r => (r.EmployeeId, r.StartDate, r.EndDate)).ToList())
                .ConfigureAwait(true);

            var balances = await SafeBalancesAsync(tenantId, requests).ConfigureAwait(true);

            // Yalnız GÖSTƏRİŞ üçün (qərar deyil) — CLAUDE.md §4 UI istisnası.
            var today = DateOnly.FromDateTime(DateTime.Today);
            var rows = new List<AnnualLeaveApprovalRow>(requests.Count);
            foreach (var r in requests)
            {
                // Açar ARALIQDIR — işçi ilə açarlananda bir işçinin bütün sorğuları sonuncunun sayını göstərirdi.
                var computed = computedDays.TryGetValue((r.EmployeeId, r.StartDate, r.EndDate), out var days) ? days : 0m;
                balances.TryGetValue((r.EmployeeId, r.StartDate.Year), out var balance);

                people.TryGetValue(r.EmployeeId, out var person);
                rows.Add(new AnnualLeaveApprovalRow(
                    r,
                    person?.FullName ?? r.EmployeeId.ToString(),
                    computed,
                    balance)
                {
                    // Mağaza bilinmirsə Guid.Empty qalır və Store Manager üçün
                    // `StoreScope.Assert` FAIL-CLOSED atır. HR (AllStores) halında dəyər
                    // onsuz da yoxlanılmır, ona görə HR axını bundan zərər görmür.
                    EmployeeStoreId = person?.StoreId ?? Guid.Empty,
                    StartsInPast = r.StartDate < today,
                });
            }

            Pending.Clear();
            foreach (var row in rows) Pending.Add(row);
            Selected = afterDecisionOn is Guid decided
                ? Pending.FirstOrDefault(p => p.Request.Id == decided)
                : Pending.FirstOrDefault();

            if (Pending.Count == 0)
                StatusMessage = "Təsdiq gözləyən illik məzuniyyət sorğusu yoxdur.";
        }
        catch (Exception ex)
        {
            // Sükutla boş siyahı GÖSTƏRMİRİK: «sorğu yoxdur» ilə «oxuya bilmədik» fərqlidir
            // və ikincisi görünməsə işçinin sorğusu izsiz itər.
            _log.LogError(ex, "ANNUAL_LEAVE_PENDING_LOAD_FAILED");
            _loadFailed = true;
            StatusMessage = UserFacingError.Describe(ex, "Sorğular oxunmadı");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<Dictionary<Guid, EmployeeSummary>> LoadDirectoryAsync(TenantScope scope)
    {
        try
        {
            var list = await _directory.ListActiveAsync(scope).ConfigureAwait(true);
            return list.ToDictionary(e => e.Id);
        }
        catch (Exception ex)
        {
            // Kataloq oxunmasa sorğular YENƏ göstərilir (ID ilə) — HR-in sorğunu heç
            // görməməsi ad siyahısının nasazlığından pisdir. Mağaza ID-si isə naməlum
            // qalır və Store Manager üçün qərar fail-closed bloklanır.
            _log.LogWarning(ex, "ANNUAL_LEAVE_DIRECTORY_LOAD_FAILED");
            return new Dictionary<Guid, EmployeeSummary>();
        }
    }

    /// <summary>
    /// Balanslar BİR sorğuda — açar <c>(işçi, il)</c>.
    ///
    /// <para>
    /// <b>Niyə il də açardadır:</b> təsdiq növbəsində dekabr/yanvar sərhədini keçən
    /// sorğular eyni anda ola bilər və onların balans SƏTRİ FƏRQLİDİR. Yalnız işçi ID-si
    /// ilə keşləsək, yanvar sorğusuna dekabrın qalığı göstərilərdi.
    /// </para>
    ///
    /// <para>
    /// <b>İstisna UDULUR</b> (əvvəlki tək sətirlik `SafeBalanceAsync` ilə eyni qərar):
    /// balans göstərilə bilməsə sətir yenə görünməlidir — qalıq köməkçi məlumatdır,
    /// sorğunun özü isə təsdiq gözləyir. Balanssız sətri gizlətsək işçinin sorğusu
    /// izsiz itərdi.
    /// </para>
    /// </summary>
    private async Task<Dictionary<(Guid, int), AnnualLeaveBalance>> SafeBalancesAsync(
        Guid tenantId, IReadOnlyList<AnnualLeaveRequest> requests)
    {
        var result = new Dictionary<(Guid, int), AnnualLeaveBalance>();

        foreach (var group in requests.GroupBy(r => r.StartDate.Year))
        {
            var ids = group.Select(r => r.EmployeeId).Distinct().ToArray();
            try
            {
                var map = await _repo.ListBalancesAsync(tenantId, ids, group.Key).ConfigureAwait(true);
                foreach (var kv in map) result[(kv.Key, group.Key)] = kv.Value;
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "ANNUAL_LEAVE_BALANCE_BATCH_FAILED {Year}", group.Key);
            }
        }

        return result;
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private Task ApproveAsync() => DecideAsync(async (scope, storeId, row, actorId) =>
    {
        if (string.IsNullOrWhiteSpace(ManualDaysText))
            return await _useCase.ApproveAsync(scope, storeId, row.Request.TenantId, row.Request.Id, actorId);

        if (!decimal.TryParse(ManualDaysText.Trim(),
                System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out var days))
            throw new FormatException("Gün sayı rəqəm deyil.");

        return await _useCase.ApproveAsync(
            scope, storeId, row.Request.TenantId, row.Request.Id, actorId, days);
    }, "Təsdiqləndi.");

    /// <summary>HR-5: xəstəlik icazəsi — balansdan gün ÇIXMIR, sənəd istinadı məcburidir.</summary>
    [RelayCommand]
    private Task ApproveAsSickAsync() => DecideAsync(async (scope, storeId, row, actorId) =>
    {
        if (string.IsNullOrWhiteSpace(SickDocumentReference))
            throw new InvalidOperationException("Xəstəlik vərəqəsinin istinadı məcburidir.");

        return await _useCase.ApproveAsSickLeaveAsync(
            scope, storeId, row.Request.TenantId, row.Request.Id, actorId,
            SickDocumentReference.Trim());
    }, "Xəstəlik icazəsi kimi təsdiqləndi — balansdan gün çıxmadı.");

    [RelayCommand]
    private Task RejectAsync() => DecideAsync(async (scope, storeId, row, actorId) =>
    {
        if (string.IsNullOrWhiteSpace(DecisionNote))
            throw new InvalidOperationException("Rədd səbəbi məcburidir.");

        return await _useCase.RejectAsync(
            scope, storeId, row.Request.TenantId, row.Request.Id, actorId, DecisionNote.Trim());
    }, "Rədd edildi.");

    private async Task DecideAsync(
        Func<StoreScope, Guid, AnnualLeaveApprovalRow, Guid, Task<AnnualLeaveResult>> action,
        string successMessage)
    {
        if (IsBusy) return;

        var row = Selected;
        if (row is null) { StatusMessage = "Əvvəlcə sorğu seçin."; return; }

        // Səlahiyyət RUNTIME-də də yoxlanılır: menyu qapısından sonra fərdi DENY override
        // tətbiq oluna bilər və o, ekran açıq qalarkən qüvvəyə minə bilər.
        if (!CanDecide) { StatusMessage = "Bu əməliyyat üçün səlahiyyətiniz yoxdur."; return; }

        IsBusy = true;
        StatusMessage = null;

        // Nəticə mətni LOKAL saxlanılır: aşağıdakı `LoadAsync` `StatusMessage`-i sıfırlayır,
        // ona görə birbaşa xassəyə yazsaydıq HR qərarın nəticəsini HEÇ VAXT görməzdi.
        string? decisionMessage;
        try
        {
            var result = await action(
                _actor.CurrentStoreScope, row.EmployeeStoreId, row, _actor.ActorId)
                .ConfigureAwait(true);

            decisionMessage = result.Outcome switch
            {
                AnnualLeaveOutcome.Ok => successMessage,
                AnnualLeaveOutcome.InsufficientBalance =>
                    "Balans çatmır — HR əvvəlcə bu il üçün hüquq sətrini açmalıdır.",
                AnnualLeaveOutcome.DeductionExceedsRange =>
                    $"Yazılan gün sayı aralığın izah etdiyindən ({row.ComputedDays:0.##}) çoxdur.",
                AnnualLeaveOutcome.UntrustedClock =>
                    "Server saatı təsdiqlənmədi — qərar yazılmadı.",
                AnnualLeaveOutcome.InvalidState =>
                    "Sorğu artıq həll edilib və ya öz sorğunuzu təsdiqləyə bilməzsiniz.",
                AnnualLeaveOutcome.NotFound => "Sorğu tapılmadı (başqası artıq həll edib?).",
                _ => $"Nəticə: {result.Outcome}",
            };
        }
        catch (StoreScopeViolationException)
        {
            decisionMessage = "Bu işçi sizin mağazanıza aid deyil.";
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ANNUAL_LEAVE_DECISION_FAILED request={Request}", row.Request.Id);
            decisionMessage = UserFacingError.Describe(ex, "Qərar yazılmadı");
        }
        finally
        {
            IsBusy = false;
        }

        ManualDaysText = string.Empty;
        DecisionNote = string.Empty;
        SickDocumentReference = string.Empty;

        // Siyahı `finally`-dən SONRA yenilənir: `LoadAsync` `IsBusy` qalxıqkən erkən
        // qayıdır və qərar verilmiş sətir siyahıda qalardı. Seçim başqa adama KEÇMİR — bax LoadCoreAsync.
        await LoadCoreAsync(afterDecisionOn: row.Request.Id).ConfigureAwait(true);

        // Yenidən yükləmə UĞURSUZ olubsa onun mesajı qalır — «siyahı oxunmadı» qərarın
        // nəticəsindən təcilidir. Uğurlu olubsa qərarın nəticəsi göstərilir («sorğu yoxdur»
        // mətnini əvəz edərək: HR-in indi bilmək istədiyi şey qərarın tutub-tutmadığıdır).
        if (!_loadFailed) StatusMessage = decisionMessage;
    }
}

/// <summary>
/// Bir təsdiq sətri. <see cref="ComputedDays"/> — aralıqdan hesablanmış say (HR-in yazdığı
/// deyil), <see cref="BalanceText"/> isə balans sətrinin YOXLUĞUNU «0 gün»dən ayırd edir.
/// </summary>
public sealed class AnnualLeaveApprovalRow
{
    public AnnualLeaveApprovalRow(
        AnnualLeaveRequest request, string employeeName, decimal computedDays,
        AnnualLeaveBalance? balance)
    {
        Request = request;
        EmployeeName = employeeName;
        ComputedDays = computedDays;
        Balance = balance;
    }

    public AnnualLeaveRequest Request { get; }
    public string EmployeeName { get; }
    public decimal ComputedDays { get; }
    public AnnualLeaveBalance? Balance { get; }

    public string Range => $"{Request.StartDate:dd.MM.yyyy} — {Request.EndDate:dd.MM.yyyy}";

    /// <summary>
    /// Başlanğıcı artıq keçmiş gözləyən sorğu. Canlı QA (2026-09-28): siyahıda 21.09 tarixli sorğu
    /// bir həftə sonra da «gözləyir» idi və təsdiq edildi — HR onun keçmiş tarix olduğunu sətirdə
    /// görmürdü. Qərar BLOKLANMIR (işçi həqiqətən istirahət edib ola bilər), yalnız işarələnir.
    /// </summary>
    public bool StartsInPast { get; init; }

    public string RangeLabel => StartsInPast ? $"{Range} · keçib" : Range;
    public string ComputedDaysText => $"{ComputedDays:0.##} gün";

    /// <summary>
    /// Balans sətri yoxdursa «0 gün» YAZILMIR — o, işçiyə məzuniyyətini yandırdığını
    /// deyərdi, halbuki sətir sadəcə açılmayıb.
    /// </summary>
    public string BalanceText => Balance is null
        ? "hüquq sətri açılmayıb"
        : $"{Balance.AvailableWholeDays} / {Balance.TotalWholeDays} gün qalıb";

    /// <summary>
    /// <c>StoreScope.Assert</c> üçün işçinin mağazası. Aqreqat <c>StoreId</c> DAŞIMIR
    /// (illik məzuniyyət tenant səviyyəlidir), ona görə Store Manager üçün öz mağazasını
    /// ötürürük — HR (AllStores) halında dəyər onsuz da yoxlanılmır.
    /// </summary>
    public Guid EmployeeStoreId { get; init; } = Guid.Empty;
}
