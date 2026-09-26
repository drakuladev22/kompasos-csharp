using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Employees;

/// <summary>
/// KAMERA NƏZARƏTÇİSİ → FİLİALLAR ekranı (BACKLOG-1).
///
/// <para>
/// <b>Nə sınmışdı (QA ilə ölçüldü, 2026-09-22).</b> Çox-mağazalı təyinat modeli DB-də,
/// domendə və repozitoriya OXUsunda mövcud idi, lakin yazan bir sətir belə yox idi və
/// bu ekran heç vaxt yazılmamışdı. <see cref="KompasOS.Core.Domain.Employees.Employee.CanSeeStore"/>
/// fail-closed olduğuna görə hər quraşdırmada hər kamera nəzarətçisi BOŞ ekran görürdü —
/// yəni rol mövcud idi, işləmirdi və səbəb heç yerdə görünmürdü.
/// </para>
///
/// <para>
/// <b>Niyə «hamısını seç» düyməsi YOXDUR.</b> Nəzarətçiyə bütün şəbəkəni vermək bir
/// klikdən asan olsaydı, defolt davranış «hamısı» olardı və çox-mağazalı təyinatın bütün
/// mənası (kimin nəyə baxdığının məhdud və audit oluna bilən olması) itərdi. Seçim
/// filial-filial edilir.
/// </para>
///
/// <para>
/// <b>Boş seçim QANUNİDİR</b> — «bütün əhatəni geri al» deməkdir (məsələn işdən ayrılanda)
/// və istifadəçiyə açıq yazılır ki, «heç nə seçmədim, deməli dəyişmədi» kimi oxunmasın.
/// </para>
/// </summary>
public partial class CameraOperatorStoresViewModel : ObservableObject
{
    private readonly CameraOperatorAssignmentUseCase _useCase;
    private readonly IEmployeeRepository _employees;
    private readonly IEmployeeDirectory _directory;
    /// <summary>
    /// Filial siyahısı OXU portundan gəlir, <c>StoreManagementUseCase</c>-dən YOX.
    /// <para>
    /// O use case filial REYESTRİNİ idarə etmək üçündür və <c>can_manage_positions</c> tələb
    /// edir; bu ekran isə <c>can_manage_employees</c> ilə açılır. Nəticə: HR ekranı görürdü,
    /// açanda isə «Siyahı oxunmadı — … «can_manage_positions» səlahiyyəti tələb olunur»
    /// alırdı (canlı QA, 2026-09-26). Filial adlarını oxumaq reyestri idarə etmək deyil;
    /// təyinatın özünü <c>CameraOperatorAssignmentUseCase</c> öz qapısı ilə yoxlayır.
    /// </para>
    /// </summary>
    private readonly IStoreRepository _stores;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<CameraOperatorStoresViewModel> _log;

    public ObservableCollection<OperatorRow> Operators { get; } = new();
    public ObservableCollection<StoreCheck> Stores { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public CameraOperatorStoresViewModel(
        CameraOperatorAssignmentUseCase useCase,
        IEmployeeRepository employees,
        IEmployeeDirectory directory,
        IStoreRepository stores,
        ICurrentActorContext actor,
        ILogger<CameraOperatorStoresViewModel> log)
    {
        _useCase = useCase;
        _employees = employees;
        _directory = directory;
        _stores = stores;
        _actor = actor;
        _log = log;
    }

    private OperatorRow? _selected;

    /// <summary>
    /// Seçilmiş nəzarətçi. Dəyişəndə filial qutuları həmin şəxsin MÖVCUD təyinatına görə
    /// yenidən işarələnir — əks halda əvvəlki şəxsin seçimi ekranda qalar və istifadəçi
    /// onu yanlışlıqla yeni şəxsə yazardı.
    /// </summary>
    public OperatorRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            _ = MarkAssignedAsync(value);
        }
    }

    public bool CanEdit => _actor.HasPermission(Permission.CanManageEmployees);

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = null;
        try
        {
            var scope = _actor.ActingScope;

            var storeRows = await _stores
                .ListAsync(scope, includeInactive: false).ConfigureAwait(true);

            Stores.Clear();
            foreach (var s in storeRows) Stores.Add(new StoreCheck(s.Id, s.Name));

            var people = await _directory.ListActiveAsync(scope).ConfigureAwait(true);

            Operators.Clear();
            foreach (var p in people.Where(p => p.Role == SystemRole.CameraOperator)
                                    .OrderBy(p => p.FullName))
                Operators.Add(new OperatorRow(p.Id, p.FullName));

            if (Operators.Count == 0)
                StatusMessage = "Bu şirkətdə kamera nəzarətçisi yoxdur.";
        }
        catch (Exception ex)
        {
            // Sükutla boş siyahı GÖSTƏRMİRİK: «nəzarətçi yoxdur» ilə «oxuya bilmədik»
            // fərqlidir və ikincisi görünməsə istifadəçi olmayan problemi həll edərdi.
            _log.LogError(ex, "CAMERA_STORES_LOAD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Siyahı oxunmadı");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Seçilmiş nəzarətçinin MÖVCUD təyinatını qutulara köçürür.</summary>
    private async Task MarkAssignedAsync(OperatorRow? row)
    {
        foreach (var s in Stores) s.IsAssigned = false;
        if (row is null) return;

        try
        {
            var employee = await _employees
                .GetByIdAsync(_actor.ActingScope.TenantId, row.EmployeeId).ConfigureAwait(true);

            if (employee is null) return;

            foreach (var s in Stores)
                s.IsAssigned = employee.AssignedStoreIds.Contains(s.StoreId);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "CAMERA_STORES_CURRENT_READ_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Mövcud təyinat oxunmadı");
        }
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (IsBusy || Selected is null) return;

        IsBusy = true;
        StatusMessage = null;
        try
        {
            var chosen = Stores.Where(s => s.IsAssigned).Select(s => s.StoreId).ToArray();

            var result = await _useCase.ReplaceAsync(
                _actor.ActingScope, _actor.ActorId, Selected.EmployeeId, chosen).ConfigureAwait(true);

            StatusMessage = result.Outcome switch
            {
                CameraAssignmentOutcome.Ok when chosen.Length == 0 =>
                    // Açıq yazılır: boş seçim «dəyişiklik yoxdur» DEYİL.
                    $"«{Selected.FullName}» artıq HEÇ BİR filiala baxmır.",
                CameraAssignmentOutcome.Ok =>
                    $"«{Selected.FullName}» {chosen.Length} filiala baxır.",
                CameraAssignmentOutcome.PermissionDenied =>
                    "İcazə yoxdur: «İşçiləri idarə et» tələb olunur.",
                CameraAssignmentOutcome.NotCameraOperator =>
                    "Seçilmiş işçi kamera nəzarətçisi deyil — filial təyinatı yalnız o rol üçündür.",
                CameraAssignmentOutcome.NotFound =>
                    "İşçi tapılmadı.",
                _ => "Naməlum nəticə.",
            };
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "CAMERA_STORES_SAVE_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Təyinat yazılmadı");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public sealed record OperatorRow(Guid EmployeeId, string FullName);

    /// <summary>
    /// Filial qutusu. <see cref="ObservableObject"/>-dən törənir, çünki
    /// <see cref="IsAssigned"/> seçilmiş nəzarətçi dəyişəndə KODDAN yenilənir və
    /// adi record olsaydı qutular ekranda köhnə vəziyyətdə qalardı.
    /// </summary>
    public sealed partial class StoreCheck : ObservableObject
    {
        public StoreCheck(Guid storeId, string name)
        {
            StoreId = storeId;
            Name = name;
        }

        public Guid StoreId { get; }
        public string Name { get; }

        [ObservableProperty] private bool _isAssigned;
    }
}
