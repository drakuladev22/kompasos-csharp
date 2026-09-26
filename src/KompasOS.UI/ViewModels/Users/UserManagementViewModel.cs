using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using KompasOS.UI.Views.Users;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Users;

/// <summary>
/// SPEC bölmə 3, 5 / Faza 6 — İşçi lifecycle (create/deactivate/reactivate/reset PIN/reset password/
/// change position) ekranının ViewModel-i. <see cref="UserManagementUseCase"/>-ə həvalə edir;
/// icazə/audit qərarları domen tərəfindədir, biz yalnız mesajları göstəririk.
/// <para>
/// <b>Görmək = səlahiyyət:</b> sidebar bu ekranı yalnız <see cref="Permission.CanManageEmployees"/>
/// icazəsi olan rollara göstərir (Root/CEO/Admin/HrAdmin). Düymə-səviyyəli defence-in-depth
/// <see cref="CanManage"/>-də təkrar yoxlanır.
/// </para>
/// <para>
/// <b>Actor Employee sintezi:</b> real admin-tier login <see cref="ICurrentActorContext"/>-i
/// dolduranadək (bax <c>FinesReviewViewModel</c>-dəki eyni müvəqqəti pattern) burada aktor
/// obyekti <see cref="Position.CreateSystemRole"/> + rol-defolt icazə çantası ilə sintez olunur —
/// UC-in <see cref="Employee.HasPermission"/> yoxlaması <see cref="PermissionCatalog.DefaultsByRole"/>-a
/// düşür və doğru cavab verir.
/// </para>
/// </summary>
public partial class UserManagementViewModel : ObservableObject
{
    private readonly IEmployeeDirectory _directory;
    private readonly UserManagementUseCase _users;
    private readonly IPinHasher _hasher;
    private readonly IPositionRepository _positions;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<UserManagementViewModel> _log;
    private readonly IStoreRepository? _stores;
    private readonly KompasOS.Core.Domain.Policies.ISystemLimits? _limits;

    public ObservableCollection<EmployeeRow> Employees { get; } = new();

    /// <summary>
    /// Y-18 — axtarış yazılarkən paralel yükləmələr yaranır (hər hərf bir yükləmə).
    /// Siyahını YALNIZ sonuncu sorğunun nəticəsi doldura bilər; əks halda operator «abc»
    /// görür, siyahıda isə «a»-nın nəticəsi qalır və PIN sıfırlama SƏHV işçiyə düşür.
    /// </summary>
    private readonly LoadGeneration _loads = new();

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private EmployeeRow? _selectedEmployee;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>
    /// Deaktiv işçilər siyahısı. Əvvəl ekran yalnız aktivləri göstərirdi, «Bərpa» isə hər
    /// sətirdə idi — deaktiv işçini geri qaytarmağın yolu yox idi (canlı QA, 2026-09-26).
    /// </summary>
    [ObservableProperty] private bool _showInactive;

    partial void OnShowInactiveChanged(bool value) => _ = LoadAsync();

    private Guid? _scopeTenantIdOverride;

    /// <summary>
    /// Bu ekranin sorgularinin getdiyi tenant.
    ///
    /// <para>
    /// <b>BUG FIX &#8212; evvel sabit <c>Guid.Empty</c> idi.</b> Yeni ekran login-den asili
    /// olmayaraq BOS GUID-li &#171;sirkete&#187; sorgu gonderirdi: oxu yollari hemise bos netice
    /// qaytarir, yazi yollari ise setri hec bir sirkete aid olmayan tenant altinda
    /// yaradirdi. Sehv istifadeciye xeta kimi YOX, &#171;melumat yoxdur&#187; kimi gorunurdu &#8212;
    /// ona gore uzun muddet nezerden qacdi.
    /// </para>
    /// <para>
    /// Indi deyer login-den gelen heqiqi scope-dan oxunur. Setter yalniz test/debug
    /// ucun saxlanilib (<c>CatalogManagementViewModel</c>-deki eyni naxis).
    /// </para>
    /// </summary>
    public Guid ScopeTenantId
    {
        get => _scopeTenantIdOverride ?? _actor.ActingScope.TenantId;
        set => _scopeTenantIdOverride = value;
    }

    public UserManagementViewModel(
        IEmployeeDirectory directory,
        UserManagementUseCase users,
        IPinHasher hasher,
        IPositionRepository positions,
        ICurrentActorContext actor,
        ILogger<UserManagementViewModel> log,
        IStoreRepository? stores = null,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null)
    {
        _stores = stores;
        _limits = limits;
        _directory = directory;
        _users = users;
        _hasher = hasher;
        _positions = positions;
        _actor = actor;
        _log = log;
    }

    public Task LoadAsync() => ReloadAsync(resultMessage: null);

    /// <summary>
    /// Siyahını yenidən oxuyur. <paramref name="resultMessage"/> verilibsə status sətrində
    /// SAXLANILIR — sayğac mətninin ÖNÜNDƏ.
    ///
    /// <para>
    /// <b>Nə sınmışdı (2026-09-26 real hesabla sınaqda görüldü):</b> əməliyyatlar nəticəni
    /// («Vəzifə dəyişdirildi», «Deaktiv edildi» …) yazıb DƏRHAL siyahını yeniləyirdi, yeniləmə
    /// isə status sətrini «N aktiv işçi» ilə ƏVƏZ edirdi. Uğurlu əməliyyat ekranda heç bir iz
    /// buraxmırdı — «Şəxsi kabinet»dəki fasilə qüsuru ilə eyni sinif.
    /// </para>
    /// </summary>
    private async Task ReloadAsync(string? resultMessage)
    {
        var load = _loads.Begin();
        try
        {
            IsBusy = true;
            StatusMessage = "İşçilər yüklənir…";
            // Süzgəc mətni SORĞUDAN ƏVVƏL götürülür — gözləmə müddətində dəyişsə, nəticəni
            // onsuz da köhnəlmiş sayacağıq, amma sətirləri qarışıq meyarla süzməyək.
            var search = SearchText?.Trim();
            var inactive = ShowInactive;
            IReadOnlyList<EmployeeSummary> list;
            try
            {
                list = inactive
                    ? await _directory.ListInactiveAsync(_actor.CurrentScope)
                    : await _directory.ListActiveAsync(_actor.CurrentScope);
            }
            catch (NotSupportedException ex) when (inactive)
            {
                _log.LogWarning(ex, "INACTIVE_EMPLOYEES_UNSUPPORTED");
                if (!load.IsStale) StatusMessage = "Deaktiv işçilər bu quraşdırmada oxuna bilmir.";
                return;
            }

            // Y-18: bütün `await`-lərdən SONRA, kolleksiyaya toxunmazdan ƏVVƏL.
            // `Clear()`-i yuxarı qaldırsaydıq, iki yükləmə növbə ilə təmizləyib növbə ilə
            // doldurar və siyahıda DUBLİKAT sətirlər qalardı.
            if (load.IsStale) return;

            Employees.Clear();
            foreach (var s in list)
            {
                if (!string.IsNullOrEmpty(search)
                    && s.FullName.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                Employees.Add(new EmployeeRow(s, isActive: !inactive, canAct: CanActOn(s)));
            }
            var summary = inactive ? $"{Employees.Count} deaktiv işçi." : $"{Employees.Count} aktiv işçi.";
            StatusMessage = resultMessage is null ? summary : resultMessage + " " + summary;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı yüklənmədi");
            // Köhnəlmiş sorğunun xətası aktual yükləmənin statusunu əzməməlidir.
            if (!load.IsStale) StatusMessage = "Xəta: log-a baxın.";
        }
        finally { if (!load.IsStale) IsBusy = false; }
    }

    partial void OnSearchTextChanged(string value) => _ = LoadAsync();

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>
    /// Sətirdə əməliyyat düymələri göstərilirmi. Aktorun ÖZ sətri və ondan aşağı OLMAYAN
    /// pillələr üçün heç bir düymə yoxdur — use case onları onsuz da rədd edir
    /// (Self-Escalation + Strict Hierarchy), düymə isə yalnız xəta verərdi. Əvvəl CEO öz
    /// sətrində «Deaktiv/Şifrə/Rol» görürdü (canlı QA, 2026-09-26) — görmək = səlahiyyət.
    /// </summary>
    private bool CanActOn(EmployeeSummary s) =>
        s.Id != _actor.ActorId && RoleGuard.CanActOn(_actor.ActorRole, s.Role);

    /// <summary>Defence-in-depth: sidebar süzgəci pozulsa belə düymələr işlənmir.</summary>
    private bool CanManage() =>
        _actor.HasPermission(Permission.CanManageEmployees);

    /// <summary>
    /// Y-57 — yeni PIN <see cref="SecretInputWindow"/>-dan, MASKALI şəkildə alınır.
    /// Əvvəl ümumi <see cref="ReasonInputWindow"/> işlədilirdi: PIN HR-in ekranında açıq
    /// mətnlə dayanırdı və yeganə yoxlama «uzunluq ≥ 4» idi, yəni «abcd» qəbul olunurdu —
    /// kiosk PIN-pad-ı isə yalnız rəqəm göndərir və işçi terminala girə bilmirdi.
    /// Rəqəm/uzunluq qaydası <c>PinPolicy</c>-dəndir.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ResetPin(EmployeeRow row)
    {
        if (row is null) return;
        var pin = SecretInputWindow.PromptPin(
            "PIN sıfırla",
            $"«{row.FullName}» üçün yeni kiosk PIN-i. İşçi ilk girişdə dəyişməli olacaq.",
            await LivePinPolicyAsync());
        if (pin is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            // Auth #1 fix-i Hash-dən sinxron config yükləməsini çıxardı — pepper açılışda
            // yüklənir, amma sihirbazdan sonra config gec gələ bilər. Idempotent preload.
            await _hasher.PreloadAsync();
            var hash = _hasher.Hash(pin);
            await _users.ResetPinAsync(ScopeTenantId, actor, row.Id, hash);
            StatusMessage = $"PIN sıfırlandı: {row.FullName}.";
        }
        catch (Exception ex) { Warn(ex, "PIN sıfırlama uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ResetPassword(EmployeeRow row)
    {
        if (row is null) return;
        // Y-57 — bax `ResetPin`. Mürəkkəblik qaydası `PasswordPolicy`-dəndir; əvvəlki
        // «uzunluq ≥ 8» yoxlaması «12345678» kimi şifrəni qəbul edirdi.
        var pw = SecretInputWindow.PromptPassword(
            "Şifrə sıfırla",
            $"«{row.FullName}» üçün yeni müvəqqəti şifrə. İşçi ilk girişdə dəyişməli olacaq.");
        if (pw is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _hasher.PreloadAsync();
            var hash = _hasher.Hash(pw);
            await _users.ResetPasswordAsync(ScopeTenantId, actor, row.Id, hash);
            StatusMessage = $"Şifrə sıfırlandı: {row.FullName}.";
        }
        catch (Exception ex) { Warn(ex, "Şifrə sıfırlama uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task Deactivate(EmployeeRow row)
    {
        if (row is null) return;
        var reason = ReasonInputWindow.Prompt(
            "İşçini deaktiv et",
            $"«{row.FullName}» deaktiv edilir (soft delete — cərimə/xal tarixçəsi qalır). Səbəb " +
            $"(minimum {UserManagementUseCase.MinStatusChangeReasonLength} simvol):",
            UserManagementUseCase.MinStatusChangeReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _users.DeactivateAsync(ScopeTenantId, actor, row.Id, reason);
            await ReloadAsync($"Deaktiv edildi: {row.FullName}.");
        }
        catch (Exception ex) { Warn(ex, "Deaktivasiya uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task Reactivate(EmployeeRow row)
    {
        if (row is null) return;
        var reason = ReasonInputWindow.Prompt(
            "İşçini bərpa et",
            $"«{row.FullName}» yenidən aktivləşdirilir. Səbəb " +
            $"(minimum {UserManagementUseCase.MinStatusChangeReasonLength} simvol):",
            UserManagementUseCase.MinStatusChangeReasonLength);
        if (reason is null) return;

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _users.ReactivateAsync(ScopeTenantId, actor, row.Id, reason);
            await ReloadAsync($"Bərpa edildi: {row.FullName}.");
        }
        catch (Exception ex) { Warn(ex, "Bərpa uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Vəzifə dəyişikliyi — hədəf vəzifə AÇILAN SİYAHIDAN, BAZADAKI sətirlərdən seçilir.
    ///
    /// <para>
    /// <b>Nə sınmışdı (jurnal 2026-09-25 18:10:54, <c>23503 employees_position_id_fkey</c>):</b>
    /// siyahı <c>SystemRole</c> enum-undan qurulurdu və seçilən rol üçün
    /// <c>Position.CreateSystemRole(picked)</c> ilə YADDAŞDA yeni vəzifə yaradılırdı — təsadüfi
    /// ID ilə. Həmin ID bazada olmadığı üçün hər vəzifə dəyişikliyi xarici açarla rədd
    /// olunurdu. İndi siyahı <see cref="IPositionRepository"/>-dən gəlir və seçilən sətrin
    /// ÖZ ID-si yazılır; şirkətin xüsusi vəzifələri («Kassir» və s.) də seçilə bilir.
    /// </para>
    ///
    /// <para>
    /// Siyahıya yalnız aktordan CİDDİ aşağı pillələr düşür (<see cref="AssignablePositions"/>) —
    /// <c>RoleGuard.CanActOn</c>-un UI güzgüsü; həqiqi qapı use-case-dədir.
    /// </para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ChangePosition(EmployeeRow row)
    {
        if (row is null) return;

        IReadOnlyList<Position> candidates;
        try
        {
            IsBusy = true;
            var all = await _positions.ListForTenantAsync(TenantScope.Create(ScopeTenantId)).ConfigureAwait(true);
            candidates = Services.Employees.AssignablePositions.For(_actor.ActorRole, all);
        }
        catch (Exception ex) { Warn(ex, "Vəzifə siyahısı yüklənmədi"); return; }
        finally { IsBusy = false; }

        if (candidates.Count == 0)
        {
            KompasDialog.Show("Təyin edə biləcəyiniz aktiv vəzifə yoxdur.", "Vəzifə dəyişikliyi",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Açar `Guid?`-dir: `ChoiceInputWindow.Prompt` ləğvdə `default(TKey)` qaytarır və
        // nullable açarda «ləğv etdim» (`null`) ilə «seçdim» ayrılır.
        var chosen = ChoiceInputWindow.Prompt(
            "Vəzifə dəyişdir",
            $"«{row.FullName}» üçün yeni vəzifə seçin.",
            candidates.Select(p => ((Guid?)p.Id, Services.Employees.AssignablePositions.Label(p))).ToList());
        if (chosen is null) return;

        var newPosition = candidates.FirstOrDefault(p => p.Id == chosen);
        if (newPosition is null)
        {
            // Bura düşmək kod qüsurudur (siyahı `candidates`-dən qurulub), sükutla
            // buraxmırıq — yoxsa düymə heç nə etməzdi və səbəb görünməzdi.
            KompasDialog.Show("Seçilmiş vəzifə bu aktora icazə verilmir.", "Vəzifə dəyişikliyi",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            IsBusy = true;
            var actor = SynthActor();
            await _users.ChangePositionAsync(ScopeTenantId, actor, row.Id, newPosition);
            await ReloadAsync(
                $"Vəzifə dəyişdirildi: {row.FullName} → {Services.Employees.AssignablePositions.Label(newPosition)}.");
        }
        catch (Exception ex) { Warn(ex, "Vəzifə dəyişikliyi uğursuz oldu"); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CreateEmployeeAsync()
    {
        try
        {
            IsBusy = true;
            var actor = SynthActor();
            if (_stores is null)
            {
                KompasDialog.Show("Filial reyestri qoşulmayıb — yeni işçi yaradıla bilməz.", "Yeni işçi",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var (created, pin) = await NewEmployeeWindow.PromptAsync(
                _users, _hasher, _positions, _stores, ScopeTenantId, actor);
            if (created is null) return;

            await ReloadAsync($"Yaradıldı: {created.FullName} (PIN yalnız bir dəfə göstərildi).");
        }
        catch (Exception ex) { Warn(ex, "Yeni işçi yaradıla bilmədi"); }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Şirkətin canlı PIN siyasəti — dialoq etiketini və yoxlamasını domenlə eyniləşdirir.
    /// Əvvəl dialoq «4–8 rəqəm» deyirdi, domen isə canlı «4–4» ilə rədd edirdi (canlı QA).
    /// Oxunmasa fallback — domen onsuz da canlı siyasəti tətbiq edir.
    /// </summary>
    private async Task<PinPolicy?> LivePinPolicyAsync()
    {
        if (_limits is null || _actor.CurrentScope.IsRoot) return null;
        try { return await PinPolicy.LoadAsync(_limits, _actor.CurrentScope); }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "PIN_POLICY_LOAD_FAILED");
            return null;
        }
    }

    private Employee SynthActor()
    {
        var position = Position.CreateSystemRole(_actor.ActorRole);
        return Employee.ForAuthorization(_actor.ActorId, ScopeTenantId, position);
    }

    private void Warn(Exception ex, string title)
    {
        _log.LogWarning(ex, title);
        KompasDialog.Show(UserFacingError.Describe(ex), title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

public sealed class EmployeeRow
{
    public EmployeeRow(EmployeeSummary summary, bool isActive = true, bool canAct = true)
    {
        IsActive = isActive;
        CanAct = canAct;
        Id = summary.Id;
        FullName = summary.FullName;
        // Ekranda C# enum adı («HrAdmin», «StoreManager») deyil, azərbaycanca ad görünür.
        // `Position` custom vəzifənin ÖZ adıdır — varsa o üstündür, yoxdursa rolun adı.
        RoleName = RoleDisplayName.For(summary.Role);
        Position = RoleDisplayName.ForEmployee(summary.Position, summary.Role);
    }
    public Guid Id { get; }
    public string FullName { get; }
    public string RoleName { get; }
    public string Position { get; }

    public bool IsActive { get; }
    /// <summary>Aktor bu sətrə təsir edə bilərmi (özü deyil, ondan aşağı pillədir).</summary>
    public bool CanAct { get; }
    /// <summary>PIN / Şifrə / Rol / Deaktiv — yalnız aktiv və təsir edilə bilən sətirdə.</summary>
    public bool ShowActiveActions => IsActive && CanAct;
    /// <summary>Bərpa — yalnız deaktiv və təsir edilə bilən sətirdə.</summary>
    public bool ShowReactivate => !IsActive && CanAct;
}
