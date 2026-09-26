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
using KompasOS.UI.Views.Shared;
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
            StatusMessage = "Bu ekran üçün «Filial köçürmə sorğusunu təsdiqlə» icazəsi tələb olunur.";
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
                StoreName(r.ToStoreId),
                _actor.ActorId));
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

    // ─────────────── sorğu yaratma ───────────────

    /// <summary>
    /// MENECER YOLU ilə köçürmə sorğusu yaradır.
    ///
    /// <para>
    /// <b>Nə sınmışdı — ekran «məntiqsiz» görünürdü:</b> bu növbənin İÇİNƎ heç nə qoya
    /// bilən yox idi. <see cref="EmployeeTransferUseCase.SubmitAsync"/> (menecer yolu)
    /// bütün <c>src/</c> ağacında SIFIR dəfə çağırılırdı — yeganə mənbə kiosk-dakı
    /// <c>SubmitOwnAsync</c> idi, yəni sorğu YALNIZ işçinin özündən gələ bilərdi.
    /// Real həyatda köçürməni menecer başladır; nəticədə ekran həmişə «Təsdiq gözləyən
    /// köçürmə sorğusu yoxdur» yazırdı və təsdiq axını qapalı dövrə deyildi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə «Toplu Əməliyyatlar»dakı filial dəyişikliyi bunu əvəz etmir:</b> o, işçini
    /// BİRBAŞA köçürür, təsdiq mərhələsi olmadan. İkisi fərqli qərarlardır — biri icra,
    /// digəri təklifdir — və hər ikisi lazımdır.
    /// </para>
    ///
    /// <para>
    /// <b>Mənbə filial işçidən oxunur, soruşulmur:</b> onu istifadəçiyə yazdırsaydıq,
    /// səhv mənbə ilə yaradılan sorğu <c>StoreScope</c> yoxlamasını yan keçməyə cəhd
    /// kimi görünərdi. İşçinin filialı təyin edilməyibsə sorğu AÇILMIR və səbəb deyilir.
    /// </para>
    /// </summary>
    [RelayCommand]
    public async Task CreateRequestAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Köçürmə sorğusu bir şirkətin sənədidir — Root sessiyasında yaradıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            if (Stores.Count == 0) await LoadStoresAsync(scope).ConfigureAwait(true);

            var staff = (await _employees.ListActiveAsync(scope).ConfigureAwait(true))
                .OrderBy(e => e.FullName, StringComparer.CurrentCulture)
                .ToList();
            if (staff.Count == 0)
            {
                StatusMessage = "Aktiv işçi yoxdur — köçürmə sorğusu yaradıla bilməz.";
                return;
            }

            // Açar sətirdir: `ChoiceInputWindow` ləğv halında `default(TKey)` qaytarır və
            // `default(Guid)` boş GUID-dir — «ləğv etdim» ilə real seçim qarışardı.
            var employeeKey = ChoiceInputWindow.Prompt(
                "Kimi köçürürük?",
                "İşçini seçin. Mənbə filial işçinin cari filialıdır.",
                staff.Select(e => (
                    Key: e.Id.ToString("N"),
                    Label: $"{e.FullName} — {(e.StoreId is Guid sid ? StoreName(sid) : "filial təyin edilməyib")}"))
                    .ToList());
            if (employeeKey is null) return;

            var employee = staff.FirstOrDefault(e => e.Id.ToString("N") == employeeKey);
            if (employee is null) return;

            if (employee.StoreId is not Guid fromStoreId)
            {
                StatusMessage = $"«{employee.FullName}» heç bir filiala bağlı deyil — "
                    + "əvvəlcə işçi kartından filial təyin edin.";
                return;
            }

            var targets = Stores
                .Where(s => s.Id is Guid id && id != fromStoreId)
                .Select(s => (Key: s.Id!.Value.ToString("N"), Label: s.Name))
                .ToList();
            if (targets.Count == 0)
            {
                StatusMessage = "Səlahiyyətiniz daxilində başqa filial yoxdur — "
                    + "köçürmə hər iki filial üzərində icazə tələb edir.";
                return;
            }

            var toKey = ChoiceInputWindow.Prompt(
                "Hansı filiala?",
                $"«{employee.FullName}» hazırda «{StoreName(fromStoreId)}» filialındadır. Hədəf filialı seçin.",
                targets);
            if (toKey is null) return;
            if (!Guid.TryParseExact(toKey, "N", out var toStoreId)) return;

            var reason = ReasonInputWindow.Prompt(
                "Köçürmə səbəbi",
                $"«{employee.FullName}»: {StoreName(fromStoreId)} → {StoreName(toStoreId)}. "
                + $"Səbəb (ən azı {EmployeeTransferRequest.MinReasonLength} simvol) — təsdiqçi qərarını buna görə verir.",
                EmployeeTransferRequest.MinReasonLength,
                hint: "Səbəb");
            if (reason is null) return;

            // Qüvvəyə minmə tarixi OPSİONALDIR: «Müddətsiz» qutucuğu burada «tarixsiz»
            // deməkdir, yəni təsdiq anında dərhal qüvvəyə minir. Gələcək tarix seçilsə
            // təsdiq həmin günə qədər `NotYetEffective` qaytarır — bu, sorğunu İTİRMİR.
            var effective = DateInputWindow.Prompt(
                "Qüvvəyə minmə tarixi",
                "Köçürmə hansı gündən etibarlı olsun? Tarix veriləməsə təsdiq anında qüvvəyə minir.",
                fieldLabel: "Qüvvəyə minmə tarixi",
                initial: null);
            if (effective is null) return;

            var result = await _transfers.SubmitAsync(
                _actor.CurrentStoreScope, scope.TenantId, _actor.ActorId, employee.Id,
                fromStoreId, toStoreId, reason.Trim(), effective.Date).ConfigureAwait(true);

            StatusMessage = result.Outcome == TransferOutcome.Ok
                ? $"Sorğu yaradıldı: {employee.FullName}, {StoreName(fromStoreId)} → {StoreName(toStoreId)}."
                : DescribeAz(result.Outcome);

            await ReloadAsync().ConfigureAwait(true);
        }
        catch (StoreScopeViolationException)
        {
            StatusMessage = "Köçürmənin hər iki filialı üzərində səlahiyyətiniz olmalıdır.";
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = "Bu əməliyyat üçün «Filial köçürmə sorğusunu təsdiqlə» icazəsi tələb olunur.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "TRANSFER_SUBMIT_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Sorğu yaradılmadı");
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Sorğunu GERİ ÇƎKİR (rədd DEYİL).
    ///
    /// <para>
    /// Fərq vacibdir: rədd təsdiqçinin qərarıdır və səbəb tələb edir; geri çəkmə isə
    /// sorğunu YARADAN şəxsin öz təklifindən imtinasıdır. Domen qaydası bunu qoruyur —
    /// <c>WithdrawAsync</c> yalnız <c>RequestedBy</c> ilə aktor eyni olanda işləyir.
    /// Ona görə düymə də yalnız o sətirlərdə aktivdir: əks halda istifadəçi basıb
    /// izahsız «İcazəniz yoxdur» alardı.
    /// </para>
    /// </summary>
    [RelayCommand]
    public async Task WithdrawAsync()
    {
        if (SelectedRequest is not { } row)
        {
            StatusMessage = "Əvvəlcə sorğu seçin.";
            return;
        }

        if (!row.IsOwnedByActor)
        {
            StatusMessage = "Yalnız sorğunu yaradan şəxs onu geri çəkə bilər — "
                + "başqasının sorğusu üçün «RƎDD ET» işlədin.";
            return;
        }

        var reason = ReasonInputWindow.Prompt(
            "Sorğunu geri çək",
            $"«{row.EmployeeName}» köçürmə sorğusu geri çəkilir. Səbəb (istəyə bağlı).",
            minLength: 1,
            hint: "Səbəb");
        if (reason is null) return;

        await DecideAsync(
            () => _transfers.WithdrawAsync(
                _actor.CurrentStoreScope, _actor.CurrentScope.TenantId, row.Id, _actor.ActorId,
                reason.Trim()),
            okAz: $"{row.EmployeeName} köçürmə sorğusu geri çəkildi.",
            logKey: "TRANSFER_WITHDRAW_FAILED").ConfigureAwait(true);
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
            StatusMessage = "Bu əməliyyat üçün «Filial köçürmə sorğusunu təsdiqlə» icazəsi tələb olunur.";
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
        TransferOutcome.Unauthorized => "İcazəniz yoxdur («Filial köçürmə sorğusunu təsdiqlə»).",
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
        EmployeeTransferRequest request, string employeeName, string fromStoreName, string toStoreName,
        Guid actorId)
    {
        Id = request.Id;
        // «Geri çək» yalnız sorğunu YARADAN şəxs üçün mənalıdır (bax `WithdrawAsync`).
        IsOwnedByActor = request.RequestedBy == actorId;
        EmployeeName = employeeName;
        FromStoreName = fromStoreName;
        ToStoreName = toStoreName;
        Reason = request.Reason;
        EffectiveDate = request.EffectiveDate;
        CreatedAt = request.CreatedAt;
    }

    public Guid Id { get; }
    /// <summary>Sorğunu bu aktor yaradıb — «Geri çək» düyməsinin şərti.</summary>
    public bool IsOwnedByActor { get; }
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
