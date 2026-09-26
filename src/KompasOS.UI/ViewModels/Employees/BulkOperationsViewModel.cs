using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Employees;

/// <summary>
/// TOPLU ƏMƏLİYYATLAR — çox işçi üzərində filial/maaş/vəzifə dəyişikliyi (#61).
///
/// <para>
/// <b>Nə sınmışdı:</b> <see cref="BulkOperationsUseCase"/> tam yazılmışdı (hər sətir üçün
/// ayrıca Self-Escalation və Strict Hierarchy Guard, qismən uğur hesabatı, kompensasiya
/// portu) və DI-da qeydiyyatlı idi — lakin heç bir ekran onu çağırmırdı və
/// <c>can_perform_bulk_operations</c> bayrağı bütün kod bazasında bir dəfə də yoxlanmırdı.
/// </para>
///
/// <para>
/// <b>Qismən uğur GİZLƏDİLMİR:</b> use-case sətir-sətir işləyir və uğursuzları SƏBƏBİ ilə
/// qaytarır. Ekran «tamamlandı» yazmır — neçə sətrin keçdiyini, neçəsinin niyə keçmədiyini
/// göstərir. Əks halda operator 50 işçidən 3-ünün dəyişmədiyini heç vaxt bilməzdi.
/// </para>
/// </summary>
public partial class BulkOperationsViewModel : ObservableObject
{
    private readonly BulkOperationsUseCase _bulk;
    private readonly IEmployeeDirectory _employees;
    private readonly IBenchmarkMetricProvider _stores;
    private readonly ICurrentActorContext _actor;
    private readonly IPositionRepository _positions;
    private readonly ILogger<BulkOperationsViewModel> _log;

    public ObservableCollection<BulkCandidateViewModel> Candidates { get; } = new();
    public ObservableCollection<StoreOption> Stores { get; } = new();
    public ObservableCollection<RoleChoice> RoleChoices { get; } = new();
    public ObservableCollection<BulkFailureRow> Failures { get; } = new();

    /// <summary>Əməliyyat növləri — <see cref="BulkOperationType"/>-dan törəyir.</summary>
    public ObservableCollection<OperationOption> Operations { get; } = new();

    [ObservableProperty] private OperationOption? _selectedOperation;
    [ObservableProperty] private StoreOption? _targetStore;
    [ObservableProperty] private RoleChoice? _targetRole;
    [ObservableProperty] private string _newSalary = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>
    /// Neçə işçi seçilib — ekranda DAİM görünür.
    ///
    /// <para>
    /// <b>Niyə lazım oldu:</b> operator «İCRA ET» basırdı və heç nə olmurdu. Səbəb
    /// seçimin BOŞ qalması idi, lakin ekranda bunu göstərən heç nə yox idi — səbəb
    /// yalnız ən altdakı solğun status sətrinə yazılırdı. İndi say düymənin
    /// yanındadır: «0 seçilib» yazarsa operator düymənin işləməyəcəyini ƏVVƏLDƏN görür.
    /// </para>
    /// </summary>
    public int SelectedCount => Candidates.Count(c => c.IsSelected);

    /// <summary>«3 / 12 seçilib» — düymənin yanındakı etiket.</summary>
    public string SelectionSummary => $"{SelectedCount} / {Candidates.Count} seçilib";

    // Əməliyyata UYĞUN olmayan sahələr gizlənir.
    //
    // NƏ SINMIŞDI: üç sahə (filial, maaş, vəzifə) EYNİ ANDA görünürdü, əməliyyat
    // seçimi isə defolt «Filial dəyişikliyi» idi. Operator «Hədəf vəzifə» seçib
    // «İCRA ET» basanda proqram vəzifəni yox, FİLİALI dəyişməyə çalışırdı — yəni
    // «seçdiyim şey heç nə etmədi». Doldurulan sahə ilə icra olunan əməliyyat
    // arasında uyğunsuzluq mümkün olmamalıdır: indi ekranda YALNIZ seçilmiş
    // əməliyyatın sahəsi var.
    public bool IsTransfer => SelectedOperation?.Type == BulkOperationType.Transfer;
    public bool IsSalaryChange => SelectedOperation?.Type == BulkOperationType.SalaryChange;
    public bool IsRoleChange => SelectedOperation?.Type == BulkOperationType.RoleChange;

    partial void OnSelectedOperationChanged(OperationOption? value) => NotifyOperationFields();

    private void NotifyOperationFields()
    {
        OnPropertyChanged(nameof(IsTransfer));
        OnPropertyChanged(nameof(IsSalaryChange));
        OnPropertyChanged(nameof(IsRoleChange));
    }

    /// <summary>Seçim sayğacını yeniləyir — sətir qutucuğu və siyahı dəyişikliyi.</summary>
    private void RefreshSelectionSummary()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionSummary));
    }

    public BulkOperationsViewModel(
        BulkOperationsUseCase bulk,
        IEmployeeDirectory employees,
        IBenchmarkMetricProvider stores,
        ICurrentActorContext actor,
        IPositionRepository positions,
        ILogger<BulkOperationsViewModel> log)
    {
        _bulk = bulk ?? throw new ArgumentNullException(nameof(bulk));
        _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        _stores = stores ?? throw new ArgumentNullException(nameof(stores));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _positions = positions ?? throw new ArgumentNullException(nameof(positions));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        // Seçim sayğacı CANLI qalmalıdır: həm siyahı dəyişəndə, həm də sətirdəki
        // qutucuq işarələnəndə. İkincisi üçün hər sətrə ayrıca abunə lazımdır —
        // kolleksiya hadisəsi elementə aid xassə dəyişikliyini XƏBƏR VERMİR.
        Candidates.CollectionChanged += (_, e) =>
        {
            foreach (var item in e.OldItems?.Cast<BulkCandidateViewModel>() ?? Enumerable.Empty<BulkCandidateViewModel>())
                item.PropertyChanged -= OnCandidateChanged;
            foreach (var item in e.NewItems?.Cast<BulkCandidateViewModel>() ?? Enumerable.Empty<BulkCandidateViewModel>())
                item.PropertyChanged += OnCandidateChanged;
            RefreshSelectionSummary();
        };

        Operations.Add(new OperationOption(BulkOperationType.Transfer, "Filial dəyişikliyi"));
        Operations.Add(new OperationOption(BulkOperationType.SalaryChange, "Maaş dəyişikliyi"));
        Operations.Add(new OperationOption(BulkOperationType.RoleChange, "Vəzifə dəyişikliyi"));
        SelectedOperation = Operations[0];
        NotifyOperationFields();

        // Hədəf vəzifə siyahısı `LoadAsync`-də BAZADAN qurulur (bax `LoadPositionsAsync`).
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var scope = _actor.CurrentScope;
        if (scope.IsRoot)
        {
            StatusMessage = "Toplu əməliyyat bir şirkətin işçiləri üzərindədir — Root sessiyasında açıla bilmir.";
            return;
        }

        try
        {
            IsBusy = true;
            StatusMessage = "Yüklənir…";

            await LoadStoresAsync(scope).ConfigureAwait(true);
            await LoadPositionsAsync(scope).ConfigureAwait(true);
            await LoadCandidatesAsync(scope).ConfigureAwait(true);

            StatusMessage = $"{Candidates.Count} işçi seçimə açıqdır.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BULK_LOAD_FAILED");
            StatusMessage = "Siyahı yüklənmədi — jurnala baxın.";
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Hədəf vəzifələr — BAZADAKI sətirlər, aktordan CİDDİ aşağı pillələr.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> siyahı <c>SystemRole</c> enum-undan qurulurdu və icra zamanı
    /// hər sətir üçün <c>Position.CreateSystemRole(role)</c> ilə YADDAŞDA təsadüfi ID-li
    /// vəzifə yaradılırdı. Baza həmin ID-ni tanımadığı üçün (<c>employees_position_id_fkey</c>)
    /// toplu vəzifə dəyişikliyi HƏR sətirdə uğursuz olurdu. Süzgəc qaydası
    /// <see cref="Services.Employees.AssignablePositions"/>-dadır — tək vəzifə dəyişikliyi
    /// ilə EYNİ mənbə (əvvəl hər ekran öz nüsxəsini daşıyırdı).
    /// </para>
    /// </summary>
    private async Task LoadPositionsAsync(TenantScope scope)
    {
        var previous = TargetRole?.Position.Id;
        RoleChoices.Clear();
        var all = await _positions.ListForTenantAsync(scope).ConfigureAwait(true);
        foreach (var p in Services.Employees.AssignablePositions.For(_actor.ActorRole, all))
            RoleChoices.Add(new RoleChoice(p));
        TargetRole = RoleChoices.FirstOrDefault(c => c.Position.Id == previous);
    }

    private async Task LoadStoresAsync(TenantScope scope)
    {
        Stores.Clear();
        var storeScope = _actor.CurrentStoreScope;
        foreach (var kv in (await _stores.ActiveStoresAsync(scope).ConfigureAwait(true))
                 .OrderBy(k => k.Value, StringComparer.CurrentCulture))
        {
            if (!storeScope.CoversStore(kv.Key)) continue;
            Stores.Add(new StoreOption(kv.Key, kv.Value));
        }
        TargetStore ??= Stores.FirstOrDefault();
    }

    private async Task LoadCandidatesAsync(TenantScope scope)
    {
        Candidates.Clear();
        var storeScope = _actor.CurrentStoreScope;

        foreach (var e in (await _employees.ListActiveAsync(scope).ConfigureAwait(true))
                 .OrderBy(e => e.FullName, StringComparer.CurrentCulture))
        {
            // Self-Escalation Guard-ın ekran güzgüsü: aktor öz-özü üzərində toplu əməliyyat
            // apara bilməz — use-case onsuz da rədd edir, siyahıda göstərmək isə operatoru
            // mənasız bir sətir seçməyə dəvət edərdi.
            if (e.Id == _actor.ActorId) continue;

            // Strict Hierarchy Guard-ın güzgüsü: yalnız CİDDİ şəkildə aşağı pillə.
            if ((int)e.Role <= (int)_actor.ActorRole) continue;

            if (e.StoreId is Guid sid && !storeScope.CoversStore(sid)) continue;

            Candidates.Add(new BulkCandidateViewModel(e));
        }
    }

    [RelayCommand]
    public async Task ExecuteAsync()
    {
        // BU İKİ YOL ƏVVƏL SÜKUTLA QAYIDIRDI.
        //
        // Metodun qalanı hər rədd səbəbini POPUP ilə deyir, bu iki hal isə yalnız ən
        // altdakı solğun status sətrini yazırdı. Operator üçün nəticə eynidir: düyməni
        // basırsan, HEÇ NƏ olmur. İstifadəçinin təkrar bildirdiyi «toplu əməliyyatlar
        // işləmir» qüsuru məhz bu idi — əməliyyat sınmırdı, seçim boş idi və bunu
        // deyən heç nə yox idi.
        if (SelectedOperation is not { } operation)
        {
            Refuse("Əməliyyat növünü seçin.");
            return;
        }

        var selected = Candidates.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
        {
            Refuse(Candidates.Count == 0
                ? "Seçimə açıq işçi yoxdur — siyahı boşdur."
                : "Heç bir işçi seçilməyib. Cədvəldəki «Seç» qutucuğunu işarələyin "
                  + "və ya «HAMISINI SEÇ» düyməsini basın.");
            return;
        }

        if (!TryBuildItems(operation.Type, selected, out var items, out var validationError))
        {
            // POPUP, sadəcə status sətri DEYİL. Əvvəl səbəb ekranın ən altındakı solğun
            // `Text.Secondary` sətrində görünürdü — operator «İcra et» basır, heç nə
            // dəyişmir kimi görünürdü və əməliyyatın niyə getmədiyini bilmirdi.
            StatusMessage = validationError;
            KompasDialog.Show(validationError, "Toplu əməliyyat",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            IsBusy = true;
            Failures.Clear();

            var result = await _bulk.ExecuteAsync(
                _actor.CurrentScope.TenantId, _actor.ActorId, items).ConfigureAwait(true);

            foreach (var f in result.Failures)
            {
                var name = Candidates.FirstOrDefault(c => c.Id == f.EmployeeId)?.FullName
                           ?? f.EmployeeId.ToString();
                Failures.Add(new BulkFailureRow(name, f.Reason));
            }

            // Rəqəmlər OLDUĞU KİMİ göstərilir — «tamamlandı» sözü qismən uğuru gizlədərdi.
            var summary =
                $"{result.TotalCount} sətir: {result.SuccessCount} uğurlu, {result.FailureCount} uğursuz.";
            StatusMessage = summary;

            // Nəticə də POPUP-la bildirilir: uğurlu icra da görünməlidir, əks halda
            // operator əməliyyatın ümumiyyətlə işləyib-işləmədiyini bilmir.
            var detail = result.FailureCount > 0
                ? summary + Environment.NewLine + Environment.NewLine
                    + "Uğursuz sətirlərin səbəbi aşağıdakı cədvəldədir."
                : summary;
            KompasDialog.Show(detail, "Toplu əməliyyat",
                MessageBoxButton.OK,
                result.FailureCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

            if (result.SuccessCount > 0) await LoadAsync().ConfigureAwait(true);
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusMessage = ex.Message;
            KompasDialog.Show(ex.Message, "İcazə yoxdur",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage = ex.Message;
            KompasDialog.Show(ex.Message, "Toplu əməliyyat",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (NotSupportedException ex)
        {
            // Portun ÖZ mətni konkret və hərəkətə çağırandır («maaş cədvəli yoxdur,
            // miqrasiya tələb olunur; köçürmə və rol dəyişikliyi işləyir»). Əvvəl bu qol
            // yox idi və mesaj ümumi `catch`-ə düşüb «jurnala baxın»a çevrilirdi — yəni
            // ekran əlindəki dəqiq izahı UDURDU və istifadəçini log oxumağa göndərirdi.
            _log.LogWarning(ex, "BULK_EXECUTE_UNSUPPORTED");
            StatusMessage = ex.Message;
            KompasDialog.Show(ex.Message, "Toplu əməliyyat",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "BULK_EXECUTE_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Əməliyyat alınmadı");
            KompasDialog.Show(StatusMessage, "Toplu əməliyyat",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Rədd səbəbini HƏM status sətrinə, HƏM də popup-a yazır.
    ///
    /// <para>
    /// Yalnız status sətri kifayət etmir: o, ekranın ən altında, solğun rəngdədir və
    /// düymə ilə göz arasında yüzlərlə piksel məsafə var — operator onu görmür.
    /// </para>
    /// </summary>
    private void Refuse(string reason)
    {
        StatusMessage = reason;
        KompasDialog.Show(reason, "Toplu əməliyyat",
            MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>
    /// Sətirləri qurur. <b>Validasiya BURADA, göndərişdən ƏVVƏL</b>: yarımçıq giriş ilə
    /// 50 sətir göndərsəydik, hamısı «uğursuz» qayıdar və operator səbəbi sətir-sətir
    /// oxumalı olardı.
    /// </summary>
    internal bool TryBuildItems(
        BulkOperationType type, IReadOnlyList<BulkCandidateViewModel> selected,
        out IReadOnlyList<BulkOperationItem> items, out string error)
    {
        items = Array.Empty<BulkOperationItem>();
        error = string.Empty;

        switch (type)
        {
            case BulkOperationType.Transfer:
                if (TargetStore is null) { error = "Hədəf filialı seçin."; return false; }
                items = selected
                    .Select(c => new BulkOperationItem(c.Id, type, NewStoreId: TargetStore.Id))
                    .ToList();
                return true;

            case BulkOperationType.SalaryChange:
                // «1200,00» DA qəbul edilir. Əvvəl yalnız `InvariantCulture` işlədilirdi,
                // yəni onluq ayırıcı MƏCBURİ nöqtə idi — Azərbaycan klaviaturasında
                // vergül yazan operator «Maaş müsbət rəqəm olmalıdır» alırdı və səbəbi
                // başa düşmürdü (rəqəm həqiqətən müsbət idi).
                if (!TryParseMoney(NewSalary, out var amount) || amount <= 0)
                {
                    error = "Maaş müsbət rəqəm olmalıdır (məs. 1200.00 və ya 1200,00).";
                    return false;
                }
                items = selected
                    .Select(c => new BulkOperationItem(c.Id, type, NewSalary: new Money(amount)))
                    .ToList();
                return true;

            case BulkOperationType.RoleChange:
                if (TargetRole is null) { error = "Hədəf vəzifəni seçin."; return false; }
                items = selected
                    .Select(c => new BulkOperationItem(
                        c.Id, type, NewPosition: TargetRole.Position))
                    .ToList();
                return true;

            default:
                // Enum genişlənsə ekran SÜKUTLA boş siyahı göndərməməlidir.
                error = $"Dəstəklənməyən əməliyyat növü: {type}";
                return false;
        }
    }

    /// <summary>
    /// Məbləği oxuyur: onluq ayırıcı həm nöqtə, həm vergül ola bilər.
    ///
    /// <para>
    /// <b>Niyə ayrıca funksiya, sadəcə <c>CurrentCulture</c> deyil:</b> cari mədəniyyət
    /// maşından asılıdır və eyni fayl iki terminalda fərqli davranardı. Burada qayda
    /// AÇIQdır: vergül nöqtəyə çevrilir, sonra invariant oxunur. Minlik ayırıcı QƏBUL
    /// EDİLMİR — «1.200» ilə «1,200» arasındakı fərq mədəniyyətə görə dəyişir və səhv
    /// oxunuş burada birbaşa səhv MAAŞ deməkdir.
    /// </para>
    /// </summary>
    internal static bool TryParseMoney(string? raw, out decimal value)
    {
        value = 0m;
        var cleaned = (raw ?? string.Empty).Trim().Replace(',', '.');
        if (cleaned.Length == 0) return false;
        return decimal.TryParse(
            cleaned, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out value);
    }

    [RelayCommand]
    public void SelectAll()
    {
        foreach (var c in Candidates) c.IsSelected = true;
        RefreshSelectionSummary();
        StatusMessage = $"{Candidates.Count} işçi seçildi.";
    }

    [RelayCommand]
    public void ClearSelection()
    {
        foreach (var c in Candidates) c.IsSelected = false;
        RefreshSelectionSummary();
        StatusMessage = "Seçim təmizləndi.";
    }

    private void OnCandidateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BulkCandidateViewModel.IsSelected)) RefreshSelectionSummary();
    }

    public sealed record StoreOption(Guid Id, string Name)
    {
        public override string ToString() => Name;
    }

    public sealed record OperationOption(BulkOperationType Type, string LabelAz)
    {
        public override string ToString() => LabelAz;
    }

    /// <summary>Hədəf vəzifə — bazadakı sətir (ID-si yazıya gedir).</summary>
    public sealed record RoleChoice(Position Position)
    {
        public SystemRole Role => Position.EffectiveSystemRole;

        /// <summary>
        /// Ekranda azərbaycanca ad görünür — etiket tək mənbədən
        /// (<see cref="Services.Employees.AssignablePositions.Label"/>). Əvvəl
        /// `Role.ToString()` idi və istifadəçi C# enum adlarını («HrAdmin») görürdü.
        /// </summary>
        public override string ToString() => Services.Employees.AssignablePositions.Label(Position);
    }
}

/// <summary>Seçilə bilən işçi sətri.</summary>
public partial class BulkCandidateViewModel : ObservableObject
{
    public BulkCandidateViewModel(EmployeeSummary summary)
    {
        Id = summary.Id;
        FullName = summary.FullName;
        // Ekranda C# enum adı deyil, azərbaycanca ad — tək mənbə `RoleDisplayName`.
        RoleName = RoleDisplayName.For(summary.Role);
        PositionAz = RoleDisplayName.ForEmployee(summary.Position, summary.Role);
    }

    public Guid Id { get; }
    public string FullName { get; }
    public string RoleName { get; }
    public string PositionAz { get; }

    [ObservableProperty] private bool _isSelected;
}

/// <summary>Uğursuz sətrin SƏBƏBİ — hesabatın ən vacib hissəsi.</summary>
public sealed record BulkFailureRow(string EmployeeName, string Reason);
