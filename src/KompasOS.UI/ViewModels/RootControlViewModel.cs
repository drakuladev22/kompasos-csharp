using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.RootControl;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// SPEC Faza 6 — Root Control Center. 4 tab, 23 parametr.
/// Hər tab öz <see cref="RootParamCategory"/>-si üçün parametr sətirlərini göstərir.
/// </summary>
public partial class RootControlViewModel : ObservableObject
{
    private readonly IRootControlService _service;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<RootControlViewModel> _log;

    public ObservableCollection<RootParamRowViewModel> TimeAccess { get; } = new();
    public ObservableCollection<RootParamRowViewModel> Fines { get; } = new();
    public ObservableCollection<RootParamRowViewModel> Face { get; } = new();
    public ObservableCollection<RootParamRowViewModel> System { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    /// <summary>Cari cari istifadəçi rolu (dəyişməzsə Root olmalıdır — kilid təsiri yalnız Root üçün).</summary>
    public SystemRole ActorRole { get; set; } = SystemRole.Root;
    public Guid ActorId { get; set; } = Guid.NewGuid(); // hələ real login yoxdur — placeholder

    public RootControlViewModel(IRootControlService service, ICurrentActorContext actor, ILogger<RootControlViewModel> log)
    {
        _service = service;
        _actor = actor;
        _log = log;
        Populate();
    }

    private void Populate()
    {
        Fill(TimeAccess, RootParamCategory.TimeAndAccess);
        Fill(Fines, RootParamCategory.Fines);
        Fill(Face, RootParamCategory.FaceRecognition);
        Fill(System, RootParamCategory.SystemAndLicense);
    }

    private void Fill(ObservableCollection<RootParamRowViewModel> dest, RootParamCategory cat)
    {
        dest.Clear();
        foreach (var d in RootControlCatalog.ByCategory(cat))
            dest.Add(new RootParamRowViewModel(d));
    }

    public async Task LoadAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Cari dəyərlər Supabase-dən oxunur…";
            foreach (var row in AllRows())
            {
                // ConfigureAwait(true) — UI thread-də qalmaq lazım çünki ObservableProperty
                // dəyişikliyi CollectionView update-i tetikliyor.
                var v = await _service.GetAsync(_actor.CurrentScope, row.Descriptor.Key);
                row.CurrentValue = v ?? row.Descriptor.DefaultRaw;
                row.PendingValue = row.CurrentValue;
                row.IsDirty = false;
            }
            StatusMessage = $"{AllRows().Count()} parametr yükləndi.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Root Control yükləmə xətası");
            StatusMessage = "Xəta: log-a baxın (config və ya RLS ola bilər).";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SaveAllAsync()
    {
        if (ActorRole != SystemRole.Root)
        {
            StatusMessage = "Yalnız Root dəyişə bilər. (can_manage_system_limits = ROOT_ONLY)";
            return;
        }
        try
        {
            IsBusy = true;
            var dirty = AllRows().Where(r => r.IsDirty).ToList();
            if (dirty.Count == 0)
            {
                StatusMessage = "Dəyişiklik yoxdur.";
                return;
            }

            // Kritik: sistem-səviyyəli parametr dəyişikliyi üçün təsdiq tələb olunur.
            var preview = string.Join("\n", dirty.Take(6).Select(r => $"  • {r.TitleAz} ({r.Key})"));
            if (dirty.Count > 6) preview += $"\n  …və {dirty.Count - 6} əlavə.";
            var confirm = MessageBox.Show(
                $"{dirty.Count} sistem parametrini dəyişdirmək üzrəsiniz:\n\n{preview}\n\nDavam edilsin?",
                "Root parametr dəyişikliyini təsdiqlə",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes)
            {
                StatusMessage = "Ləğv edildi.";
                return;
            }

            var saved = 0;
            foreach (var row in dirty)
            {
                if (await _service.SetAsync(row.Descriptor.Key, row.PendingValue ?? "", ActorId, ActorRole).ConfigureAwait(false))
                {
                    row.CurrentValue = row.PendingValue;
                    row.IsDirty = false;
                    saved++;
                }
            }
            StatusMessage = $"{saved}/{dirty.Count} parametr yadda saxlanıldı.";
        }
        finally { IsBusy = false; }
    }

    private IEnumerable<RootParamRowViewModel> AllRows()
    {
        foreach (var r in TimeAccess) yield return r;
        foreach (var r in Fines) yield return r;
        foreach (var r in Face) yield return r;
        foreach (var r in System) yield return r;
    }
}

public partial class RootParamRowViewModel : ObservableObject
{
    public RootParameterDescriptor Descriptor { get; }
    public string Key => Descriptor.Key;
    public string TitleAz => Descriptor.TitleAz;
    public string Type => Descriptor.Type.ToString();

    /// <summary>Enum tipi üçün seçim variantları (CSV-dən split olunur).</summary>
    public IReadOnlyList<string>? EnumOptions => Descriptor.EnumOptionsCsv?.Split(',', StringSplitOptions.RemoveEmptyEntries);

    [ObservableProperty] private string? _currentValue;
    [ObservableProperty] private string? _pendingValue;
    [ObservableProperty] private bool _isDirty;

    public RootParamRowViewModel(RootParameterDescriptor d)
    {
        Descriptor = d;
        CurrentValue = d.DefaultRaw;
        PendingValue = d.DefaultRaw;
    }

    partial void OnPendingValueChanged(string? value) => IsDirty = value != CurrentValue;
}
