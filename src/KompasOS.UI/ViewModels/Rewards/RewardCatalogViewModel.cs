using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Rewards;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.Views.Shared;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Rewards;

/// <summary>
/// «Hədiyyə Kataloqu» — satış xalı ilə alına bilən hədiyyələrin siyahısı.
///
/// <para>
/// <b>Qapı — <see cref="Permission.CanManageRewards"/></b> (sahibin qərarı 2026-09-28: «Root təyin
/// etsin kim hədiyyə əlavə etsin, kim yox»). Marşrut, menyu və use-case eyni flag-ə baxır;
/// Root onu vəzifə matrisində istənilən rola açır.
/// </para>
///
/// <para>
/// <b>Redaktə forması yuxarıdakı panelin ÖZÜDÜR:</b> «Redaktə et» sətrin dəyərlərini panelə
/// köçürür, düymə «Yadda saxla» olur. Ayrıca dialoq iki formanın fərqli qayda göstərməsi riskini
/// yaradardı (ad uzunluğu, mənfi stok) — qayda bir yerdədir: <see cref="Reward.Change"/>.
/// </para>
/// </summary>
public partial class RewardCatalogViewModel : ObservableObject
{
    private readonly RewardCatalogUseCase _uc;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<RewardCatalogViewModel> _log;

    public ObservableCollection<RewardRowViewModel> Rewards { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private string _formName = string.Empty;
    [ObservableProperty] private string _formCost = string.Empty;

    /// <summary>Boş = hədsiz (məs. «bir günlük əlavə istirahət»).</summary>
    [ObservableProperty] private string _formStock = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing), nameof(SubmitLabel))]
    private Guid? _editingId;

    public bool IsEditing => EditingId is not null;
    public string SubmitLabel => IsEditing ? "Yadda saxla" : "Əlavə et";

    public bool CanManage => _actor.HasPermission(Permission.CanManageRewards);

    /// <summary>Testdə əvəz olunur — defolt KompasDialog.</summary>
    public Func<string, string, bool> Confirm { get; set; } =
        (title, message) => KompasDialog.Show(message, title, MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    public RewardCatalogViewModel(RewardCatalogUseCase uc, ICurrentActorContext actor, ILogger<RewardCatalogViewModel> log)
    {
        _uc = uc ?? throw new ArgumentNullException(nameof(uc));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task LoadAsync()
    {
        if (IsBusy) return;
        try
        {
            IsBusy = true;
            Rewards.Clear();
            if (!CanManage)
            {
                StatusMessage = "Hədiyyə kataloqunu idarə etmək səlahiyyətiniz yoxdur.";
                return;
            }

            var list = await _uc.ListAsync(_actor.ActingScope.TenantId, _actor.ActorId).ConfigureAwait(true);
            foreach (var r in list) Rewards.Add(new RewardRowViewModel(r));
            StatusMessage = Rewards.Count > 0
                ? $"{Rewards.Count} hədiyyə."
                : "Hələ hədiyyə əlavə edilməyib — yuxarıdakı paneldən əlavə edin.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "REWARD_CATALOG_LOAD_FAILED");
            StatusMessage = UserFacingError.Describe(ex, "Hədiyyələr yüklənmədi");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand] private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (!CanManage || IsBusy) return;
        if (!TryReadForm(out var name, out var cost, out var stock, out var problem))
        {
            StatusMessage = problem;
            return;
        }

        try
        {
            IsBusy = true;
            var tenantId = _actor.ActingScope.TenantId;
            if (EditingId is { } id)
            {
                await _uc.UpdateAsync(tenantId, _actor.ActorId, id, name, cost, stock).ConfigureAwait(true);
                StatusMessage = $"«{name}» yeniləndi.";
            }
            else
            {
                await _uc.CreateAsync(tenantId, _actor.ActorId, name, cost, stock).ConfigureAwait(true);
                StatusMessage = $"«{name}» əlavə edildi.";
            }
            ClearForm();
        }
        catch (Exception ex) { Fail("Hədiyyə yadda saxlanmadı", ex); return; }
        finally { IsBusy = false; }

        var message = StatusMessage;
        await LoadAsync().ConfigureAwait(true);
        StatusMessage = message;
    }

    [RelayCommand]
    private void Edit(RewardRowViewModel? row)
    {
        if (row is null || !CanManage) return;
        EditingId = row.Id;
        FormName = row.Name;
        FormCost = row.CostPoints.ToString(CultureInfo.InvariantCulture);
        FormStock = row.Stock?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        StatusMessage = $"«{row.Name}» redaktə olunur — dəyişib «Yadda saxla» basın.";
    }

    [RelayCommand]
    private void CancelEdit()
    {
        ClearForm();
        StatusMessage = null;
    }

    [RelayCommand]
    private async Task ToggleActiveAsync(RewardRowViewModel? row)
    {
        if (row is null || !CanManage || IsBusy) return;
        var activate = !row.IsActive;
        if (!activate && !Confirm("Passivləşdir",
                $"«{row.Name}» passivləşdirilsin?\n\nİşçilər onu artıq seçə bilməyəcək. Gözləyən sorğular normal qərar alır."))
            return;

        string? message = null;
        try
        {
            IsBusy = true;
            await _uc.SetActiveAsync(_actor.ActingScope.TenantId, _actor.ActorId, row.Id, activate).ConfigureAwait(true);
            message = activate ? $"«{row.Name}» yenidən aktivdir." : $"«{row.Name}» passivləşdirildi.";
        }
        catch (Exception ex) { Fail("Vəziyyət dəyişmədi", ex); return; }
        finally { IsBusy = false; }

        await LoadAsync().ConfigureAwait(true);
        StatusMessage = message;
    }

    /// <summary>
    /// Formanın ədəd sahələri. Domen qaydası (<see cref="Reward.Change"/>) yenə yoxlayır — burada
    /// yalnız «rəqəm yazılıbmı» sualı cavablanır, ki, istifadəçi xam parse xətası görməsin.
    /// </summary>
    internal bool TryReadForm(out string name, out int cost, out int? stock, out string problem)
    {
        name = (FormName ?? string.Empty).Trim();
        cost = 0;
        stock = null;
        problem = string.Empty;

        if (name.Length == 0) { problem = "Hədiyyənin adını yazın."; return false; }
        if (!int.TryParse((FormCost ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out cost) || cost <= 0)
        {
            problem = "Qiymət müsbət tam ədəd olmalıdır (xal).";
            return false;
        }

        var rawStock = (FormStock ?? string.Empty).Trim();
        if (rawStock.Length == 0) return true;
        if (!int.TryParse(rawStock, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) || s < 0)
        {
            problem = "Stok boş (hədsiz) və ya 0-dan böyük tam ədəd olmalıdır.";
            return false;
        }
        stock = s;
        return true;
    }

    private void ClearForm()
    {
        EditingId = null;
        FormName = string.Empty;
        FormCost = string.Empty;
        FormStock = string.Empty;
    }

    private void Fail(string action, Exception ex)
    {
        _log.LogWarning(ex, "REWARD_CATALOG_ACTION_FAILED action={Action}", action);
        StatusMessage = UserFacingError.Describe(ex, action);
    }
}

public sealed class RewardRowViewModel
{
    private readonly Reward _r;
    public RewardRowViewModel(Reward r) => _r = r;

    public Guid Id => _r.Id;
    public string Name => _r.Name;
    public int CostPoints => _r.CostPoints;
    public int? Stock => _r.Stock;
    public bool IsActive => _r.IsActive;

    public string CostLabel => $"{_r.CostPoints} xal";
    public string StockLabel => _r.Stock is { } s ? (s == 0 ? "Stok bitib" : $"{s} ədəd") : "Hədsiz";
    public string StatusAz => _r.IsActive ? "Aktiv" : "Passiv";
    public string ToggleLabel => _r.IsActive ? "Passivləşdir" : "Aktivləşdir";
}
