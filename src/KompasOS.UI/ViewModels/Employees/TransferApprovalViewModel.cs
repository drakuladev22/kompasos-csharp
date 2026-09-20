using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Employees;

/// <summary>
/// FİLİAL KÖÇÜRMƏ TƏSDİQİ — <c>can_approve_transfer_request</c> sahibinin növbəsi (#29).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="EmployeeTransferUseCase"/> tam yazılmışdı və kiosk
/// tərəfindən işçi ÖZ adına köçürmə sorğusu göndərə bilirdi
/// (<c>EmployeeSelfServiceActions</c>). Lakin sorğunu GÖRƏN ekran yox idi və port belə bir
/// siyahı metodunu DAŞIMIRDI — yəni təsdiqçi sorğunun ID-sini haradansa bilməli idi.
/// Praktikada hər köçürmə sorğusu <c>PENDING_APPROVAL</c>-da əbədi qalırdı.
/// </para>
///
/// <para>
/// <b>Səlahiyyət:</b> qapı use-case-dədir (<c>can_approve_transfer_request</c>) və HƏR İKİ
/// filial üzərində <see cref="StoreScope"/> assertion-u tələb olunur — işçini köçürən şəxsin
/// həm mənbə, həm hədəf filial üzərində səlahiyyəti olmalıdır.
/// </para>
/// </summary>
public partial class TransferApprovalViewModel : ObservableObject
{
    /// <summary>
    /// Rədd səbəbinin minimum uzunluğu — <b>Root parametri DEYİL</b>: human-erqonomikası.
    /// İşçi köçürməsi karyera qərarıdır; boş səbəblə rədd izahsız qalardı.
    /// </summary>
    public const int MinRejectReasonLength = 10;

    private readonly EmployeeTransferUseCase _transfers;
    private readonly IEmployeeDirectory _employees;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<TransferApprovalViewModel> _log;

    public ObservableCollection<TransferRowViewModel> Requests { get; } = new();
    public ObservableCollection<StoreFilterOption> Stores { get; } = new();

    [ObservableProperty] private TransferRowViewModel? _selectedRequest;
    [ObservableProperty] private StoreFilterOption? _selectedStore;
    [ObservableProperty] private string _decisionReason = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public TransferApprovalViewModel(
        EmployeeTransferUseCase transfers,
        IEmployeeDirectory employees,
        IBenchmarkMetricProvider stores,
        ICurrentActorContext actor,
        ILogger<TransferApprovalViewModel> log)
    {
        _transfers = transfers ?? throw new ArgumentNullException(nameof(transfers));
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
            StatusMessage = "Köçürmə növbəsi bir şirkətin sənədidir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            if (Stores.Count == 0) await LoadStoresAsync(scope).ConfigureAwait(true);
            await ReloadAsync().ConfigureAwait(true);

            StatusMessage = Requests.Count == 0
                ? "Təsdiq gözləyən köçürmə sorğusu yoxdur."
                : $"{Requests.Count} köçürmə sorğusu təsdiq gözləyir.";
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu ekran üçün `can_approve_transfer_request` icazəsi tələb olunur.";
        }
        catch (NotSupportedException)
        {
            StatusMessage = "Bu quraşdırmada köçürmə növbəsi dəstəklənmir (anbar portu implementasiya olunmayıb).";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TRANSFER_INBOX_LOAD_FAILED");
            StatusMessage = "Növbə yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    private async Task LoadStoresAsync(TenantScope scope)
    {
        Stores.Add(new StoreFilterOption(null, "Bütün filiallar"));

        var storeScope = _actor.CurrentStoreScope;
        _storeNames.Clear();
        foreach (var kv in (await _stores.ActiveStoresAsync(scope).ConfigureAwait(true))
                 .OrderBy(k => k.Value, StringComparer.CurrentCulture))
        {
            // Ad lüğəti süzgəcdən ASILI DEYİL: sorğunun digər tərəfi menecerin scope-undan
            // kənar filial ola bilər və orada GUID göstərmək sətri oxunmaz edərdi.
            _storeNames[kv.Key] = kv.Value;
            if (!storeScope.CoversStore(kv.Key)) continue;
            Stores.Add(new StoreFilterOption(kv.Key, kv.Value));
        }
        SelectedStore ??= Stores.FirstOrDefault();
    }

    private readonly Dictionary<Guid, string> _storeNames = new();

    private async Task ReloadAsync()
    {
        var scope = _actor.CurrentScope;
        var pending = await _transfers.PendingInboxAsync(
            _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId, SelectedStore?.Id)
            .ConfigureAwait(true);

        var names = await ResolveEmployeeNamesAsync(scope).ConfigureAwait(true);

        Requests.Clear();
        foreach (var r in pending.OrderBy(r => r.CreatedAt))
        {
            Requests.Add(new TransferRowViewModel(
                r,
                names.TryGetValue(r.EmployeeId, out var n) ? n : "—",
                StoreName(r.FromStoreId),
                StoreName(r.ToStoreId)));
        }
    }

    private string StoreName(Guid id) =>
        _storeNames.TryGetValue(id, out var n) ? n : $"Filial-{id.ToString()[..8]}";

    private async Task<Dictionary<Guid, string>> ResolveEmployeeNamesAsync(TenantScope scope)
    {
        var map = new Dictionary<Guid, string>();
        try
        {
            foreach (var e in await _employees.ListActiveAsync(scope).ConfigureAwait(true))
                map[e.Id] = e.FullName;
        }
        catch (Exception ex)
        {
            // Ad çözülməsə siyahı YENƏ göstərilir — sorğunu gizlətmək daha pisdir.
            _log.LogDebug(ex, "TRANSFER_NAME_RESOLVE_FAILED");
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
            () => _transfers.ApproveAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id, _actor.ActorId),
            okAz: $"{row.EmployeeName}: {row.FromStoreName} → {row.ToStoreName} təsdiqləndi.",
            logKey: "TRANSFER_APPROVE_FAILED").ConfigureAwait(true);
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
            StatusMessage = $"Rədd səbəbi ən azı {MinRejectReasonLength} simvol olmalıdır.";
            return;
        }

        await DecideAsync(
            () => _transfers.RejectAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id, _actor.ActorId,
                DecisionReason.Trim()),
            okAz: $"{row.EmployeeName} köçürməsi rədd edildi.",
            logKey: "TRANSFER_REJECT_FAILED").ConfigureAwait(true);

        DecisionReason = string.Empty;
    }

    private async Task DecideAsync(Func<Task<TransferResult>> action, string okAz, string logKey)
    {
        try
        {
            IsBusy = true;
            var result = await action().ConfigureAwait(true);
            StatusMessage = result.Outcome == TransferOutcome.Ok ? okAz : DescribeAz(result.Outcome);
            await ReloadAsync().ConfigureAwait(true);
        }
        catch (StoreScopeViolationException)
        {
            // Köçürmə İKİ filiala toxunur: menecer yalnız birinə çıxışlıdırsa qərar verə bilməz.
            StatusMessage = "Köçürmənin hər iki filialı üzərində səlahiyyətiniz olmalıdır.";
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu əməliyyat üçün `can_approve_transfer_request` icazəsi tələb olunur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "{Key}", logKey);
            StatusMessage = "Əməliyyat alınmadı — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    internal static string DescribeAz(TransferOutcome outcome) => outcome switch
    {
        TransferOutcome.Ok => "Tamamlandı.",
        TransferOutcome.UntrustedClock =>
            "Server saatı doğrulanmayıb — qərar yazılmadı.",
        TransferOutcome.NotFound => "Sorğu tapılmadı — başqası artıq qərar vermiş ola bilər.",
        TransferOutcome.InvalidInput => "Sorğu məlumatı yararsızdır.",
        TransferOutcome.InvalidState =>
            "Sorğu artıq qərara bağlanıb və ya öz sorğunuzu təsdiqləyə bilməzsiniz.",
        TransferOutcome.AlreadyOpen => "İşçinin artıq açıq köçürmə sorğusu var.",
        TransferOutcome.Unauthorized => "İcazəniz yoxdur (`can_approve_transfer_request`).",
        // Səbəb AÇIQ deyilir: təsdiq düyməsi «işləmədi» kimi görünməməlidir. Sorğu
        // gözləmədə qalır və qüvvəyə minmə günü eyni düymə ilə təsdiqlənir.
        TransferOutcome.NotYetEffective =>
            "Qüvvəyə minmə tarixi hələ çatmayıb — sorğu gözləmədə saxlanıldı. "
            + "Həmin gün (və ya sonra) yenidən təsdiqləyin.",
        // Naməlum dəyər GİZLƏDİLMİR: enum genişlənsə ekran susmamalıdır.
        _ => $"Nəticə: {outcome}",
    };

    public sealed record StoreFilterOption(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }
}

/// <summary>Növbənin bir sətri — GUID-lər burada oxunaqlı adlara çevrilir.</summary>
public sealed class TransferRowViewModel
{
    public TransferRowViewModel(
        EmployeeTransferRequest request, string employeeName, string fromStoreName, string toStoreName)
    {
        Id = request.Id;
        EmployeeName = employeeName;
        FromStoreName = fromStoreName;
        ToStoreName = toStoreName;
        Reason = request.Reason;
        EffectiveDate = request.EffectiveDate;
        CreatedAt = request.CreatedAt;
    }

    public Guid Id { get; }
    public string EmployeeName { get; }
    public string FromStoreName { get; }
    public string ToStoreName { get; }
    public string Reason { get; }
    public DateOnly? EffectiveDate { get; }
    public DateTimeOffset CreatedAt { get; }

    /// <summary>«Tarixsiz» — təsirə minmə tarixi opsionaldır; boş xana səhv oxunardı.</summary>
    public string EffectiveText => EffectiveDate is { } d ? d.ToString("dd.MM.yyyy") : "Tarixsiz";

    public string CreatedText => CreatedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm");

    public string RouteText => $"{FromStoreName} → {ToStoreName}";

    /// <summary>Sorğunun neçə gün gözlədiyi — təsdiqçi üçün əsas prioritet siqnalı.</summary>
    public int WaitingDays => Math.Max(0, (int)(DateTimeOffset.UtcNow - CreatedAt).TotalDays);
}
