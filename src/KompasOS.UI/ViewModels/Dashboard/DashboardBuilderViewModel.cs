using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Dashboards;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels.Dashboard;

/// <summary>
/// SPEC bölmə 6 — Panel Qurucusu (widget grid + drag/drop + save layout).
/// <para>
/// «Görmək = səlahiyyət» qapısı use-case daxilində tətbiq olunur — icazə flag-i olmayan
/// widget kataloqda görünmür, saxlanmış düzülüş oxunanda sükutla süzülür.
/// </para>
/// <para>
/// WebSocket real-time backend hazırda yoxdur — dispatcher-safe polling timeri (60s)
/// widget dəyərlərini yeniləyir. UI thread-də mutasiya <see cref="DispatcherTimer"/> vasitəsilə
/// təmin edilir; background thread-də ObservableCollection dəyişdirilmir.
/// </para>
/// </summary>
public partial class DashboardBuilderViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan PollingInterval = TimeSpan.FromSeconds(60);

    private readonly DashboardLayoutUseCase _useCase;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<DashboardBuilderViewModel> _log;
    private readonly DispatcherTimer _pollTimer;
    private CancellationTokenSource? _cts;

    public ObservableCollection<WidgetTile> Tiles { get; } = new();
    public ObservableCollection<WidgetTile> Hidden { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _canEdit;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private int _columns = 3;
    [ObservableProperty] private DateTimeOffset _lastUpdatedUtc = DateTimeOffset.UtcNow;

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

    public DashboardBuilderViewModel(
        DashboardLayoutUseCase useCase,
        ICurrentActorContext actor,
        ILogger<DashboardBuilderViewModel> log)
    {
        _useCase = useCase;
        _actor = actor;
        _log = log;
        _pollTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PollingInterval };
        _pollTimer.Tick += (_, _) => _ = RefreshValuesAsync();
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Panel düzülüşü yüklənir…";
            var view = await _useCase.ViewForAsync(ScopeTenantId, _actor.ActorId);
            Columns = view.Columns;
            Rebuild(view);
            CanEdit = await CanUserEditAsync();
            StatusMessage = view.IsDefault
                ? "Defolt düzülüş — düzülüşü dəyişəndə fərdi layiya yazılır."
                : $"{Tiles.Count} görünən, {Hidden.Count} gizli widget.";
            _pollTimer.Start();
        }
        catch (UnauthorizedAccessException uex)
        {
            StatusMessage = uex.Message;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Dashboard layout yüklənmədi");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Düzülüşü DƏYİŞMƏK qapısı — <see cref="Permission.CanEditDashboardWidgets"/>.
    ///
    /// <para>
    /// <b>Y-58 düzəlişi.</b> Metod əvvəl şərtsiz <c>true</c> qaytarırdı və şərhində
    /// «həqiqi qərar Save-də verilir» yazılırdı. Nəticədə hər baxıcı «Yadda saxla»,
    /// «Defolt-a sıfırla» və «Widget əlavə et» düymələrini görürdü; klik isə use case-dən
    /// <see cref="UnauthorizedAccessException"/> ilə qayıdırdı. Bu, «görmək = səlahiyyət»
    /// qaydasının pozulması idi — indi qapı ekranda da eyni flag-ə söykənir
    /// (<c>DashboardLayoutUseCase.SaveAsync</c>/<c>ResetAsync</c> ilə EYNİ flag).
    /// </para>
    ///
    /// <para>
    /// Use case-dəki yoxlama SİLİNMİR: bu, yalnız birinci qapıdır. Ekranı yan keçən
    /// çağırış hələ də domendə rədd olunur (defence in depth).
    /// </para>
    /// </summary>
    private async Task<bool> CanUserEditAsync()
    {
        await Task.CompletedTask;
        return _actor.HasPermission(Permission.CanEditDashboardWidgets);
    }

    [RelayCommand]
    private async Task ReloadAsync() => await LoadAsync();

    [RelayCommand]
    private async Task ResetAsync()
    {
        try
        {
            IsBusy = true;
            var view = await _useCase.ResetAsync(ScopeTenantId, _actor.ActorId);
            Rebuild(view);
            StatusMessage = "Düzülüş defoltuna qaytarıldı.";
        }
        catch (UnauthorizedAccessException uex) { StatusMessage = uex.Message; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Dashboard reset uğursuz");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            IsBusy = true;
            var layout = Tiles.Select(t => t.Widget.Key).ToList();
            var view = await _useCase.SaveAsync(ScopeTenantId, _actor.ActorId, layout);
            Rebuild(view);
            StatusMessage = "Düzülüş yaddaşa yazıldı.";
        }
        catch (UnauthorizedAccessException uex) { StatusMessage = uex.Message; }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Dashboard save uğursuz");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void MoveUp(WidgetTile? tile)
    {
        if (tile is null) return;
        var idx = Tiles.IndexOf(tile);
        if (idx > 0) Tiles.Move(idx, idx - 1);
    }

    [RelayCommand]
    private void MoveDown(WidgetTile? tile)
    {
        if (tile is null) return;
        var idx = Tiles.IndexOf(tile);
        if (idx >= 0 && idx < Tiles.Count - 1) Tiles.Move(idx, idx + 1);
    }

    [RelayCommand]
    private void Hide(WidgetTile? tile)
    {
        if (tile is null) return;
        Tiles.Remove(tile);
        Hidden.Add(tile);
    }

    [RelayCommand]
    private void Show(WidgetTile? tile)
    {
        if (tile is null) return;
        Hidden.Remove(tile);
        Tiles.Add(tile);
    }

    private void Rebuild(DashboardView view)
    {
        Tiles.Clear();
        Hidden.Clear();
        var visible = new HashSet<string>(view.OrderedVisible());
        foreach (var key in view.OrderedVisible())
        {
            var widget = view.Available.FirstOrDefault(w => w.Key == key);
            if (widget is null) continue;
            Tiles.Add(new WidgetTile(widget, SampleValueFor(widget.Key)));
        }
        foreach (var widget in view.Available)
        {
            if (visible.Contains(widget.Key)) continue;
            Hidden.Add(new WidgetTile(widget, SampleValueFor(widget.Key)));
        }
        LastUpdatedUtc = DateTimeOffset.UtcNow;
    }

    private async Task RefreshValuesAsync()
    {
        // Real WebSocket adapteri hələ yoxdur — polling fallback (60s). Mutasiya UI thread-də,
        // dispatcher timeri artıq bu kontekstdədir.
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        try
        {
            await Task.Delay(1, token); // dummy — həqiqi data source gələndə burada await olunur
            foreach (var tile in Tiles) tile.UpdateValue(SampleValueFor(tile.Widget.Key));
            foreach (var tile in Hidden) tile.UpdateValue(SampleValueFor(tile.Widget.Key));
            LastUpdatedUtc = DateTimeOffset.UtcNow;
        }
        catch (OperationCanceledException) { }
    }

    private static string SampleValueFor(string key) => key switch
    {
        "kpi.active-workers" => $"{DateTime.Now.Second % 40 + 20}",
        "kpi.pending-approvals" => $"{DateTime.Now.Second % 8}",
        "kpi.turnover-risk" => $"{DateTime.Now.Second % 5} yüksək",
        "chart.fines-30d" => "grafik →",
        "chart.overtime" => "grafik →",
        "gauge.support-sla" => "OK",
        _ => "—",
    };

    public void Dispose()
    {
        _pollTimer.Stop();
        _cts?.Cancel();
        _cts?.Dispose();
    }
}

public partial class WidgetTile : ObservableObject
{
    public WidgetTile(DashboardWidget widget, string value)
    {
        Widget = widget;
        _value = value;
    }
    public DashboardWidget Widget { get; }
    [ObservableProperty] private string _value;

    public void UpdateValue(string v) => Value = v;
}
