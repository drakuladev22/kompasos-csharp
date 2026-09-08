using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Developer;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.LocalAdapters;
using KompasOS.UI.Services;
using Microsoft.Extensions.Logging;
using KompasOS.UI.Views.Shared;

namespace KompasOS.UI.ViewModels.Developer;

/// <summary>
/// SPEC bölmə 8 Faza 6, bənd 4 — Developer Console (Root ONLY, hardlock=ROOT_ONLY).
/// <para>
/// Crash sətirləri fingerprint-ə görə qruplaşdırılır; siyahının başında geniş yayılan (widespread)
/// qruplar dayanır. Konsolun ikinci hissəsi WHITELIST-lənmiş komanda daxil edir — hər komanda
/// audit-lənir (use-case yazacaq). Ekranın özü etibarlı əməliyyat DEYİL: qırmızı bordur bannerı
/// istifadəçini gördüyünün gücündən xəbərdar edir.
/// </para>
/// </summary>
public partial class DeveloperConsoleViewModel : ObservableObject
{
    private static readonly IReadOnlySet<string> AllowedCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "cache.clear", "diag.dump", "health.ping", "session.expireAll"
    };

    private readonly DeveloperConsoleUseCase _console;
    private readonly ICrashSource _crashes;
    private readonly IPermissionService _permissions;
    private readonly IAuditLog _audit;
    private readonly ICurrentActorContext _actor;
    private readonly ILogger<DeveloperConsoleViewModel> _log;

    public ObservableCollection<CrashGroupRowViewModel> Groups { get; } = new();
    public IReadOnlyList<string> WhitelistedCommands => AllowedCommands.OrderBy(c => c).ToList();

    [ObservableProperty] private string _selectedCommand = "cache.clear";
    [ObservableProperty] private string _commandArguments = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private int _widespreadCount;
    [ObservableProperty] private int _totalCrashes;
    [ObservableProperty] private bool _isRootConfirmed;

    public DeveloperConsoleViewModel(
        DeveloperConsoleUseCase console,
        ICrashSource crashes,
        IPermissionService permissions,
        IAuditLog audit,
        ICurrentActorContext actor,
        ILogger<DeveloperConsoleViewModel> log)
    {
        _console = console;
        _crashes = crashes;
        _permissions = permissions;
        _audit = audit;
        _actor = actor;
        _log = log;
    }

    /// <summary>
    /// Ekranın açılış yükləməsi. <b>İstisna ATMIR</b>: view onu «atəşlə-unut» çağırır
    /// (gizli <c>async void</c>) — səlahiyyət sorğusu şəbəkə xətası ilə düşsə guard olmadan
    /// prosesi öldürərdi. Qapı FAIL-CLOSED-dur: xəta halında ekran DATA GƏTİRMİR.
    /// </summary>
    public async Task LoadAsync()
    {
        try
        {
            // ROOT ONLY yoxlaması ekran açılışında; qapı Core-dakı hardlock-un UI güzgüsüdür.
            var canOpen = await _permissions.HasPermissionAsync(_actor.ActorId, Permission.CanManagePlugins);
            if (!canOpen)
            {
                StatusMessage = "İcazə yoxdur — Developer Console yalnız Root üçündür.";
                return;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Developer console səlahiyyət yoxlanışı alınmadı");
            StatusMessage = UserFacingError.Describe(ex, "Səlahiyyət yoxlanmadı — ekran bağlıdır");
            return;
        }

        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            IsBusy = true;
            StatusMessage = "Crash siyahısı yüklənir…";
            var records = await _crashes.RecentAsync();
            var groups = _console.GroupCrashes(records);
            Groups.Clear();
            foreach (var g in groups) Groups.Add(new CrashGroupRowViewModel(g));
            TotalCrashes = records.Count;
            WidespreadCount = Groups.Count(g => g.Group.IsWidespread);
            StatusMessage = $"{Groups.Count} unikal qrup, {TotalCrashes} sətir. Geniş yayılan: {WidespreadCount}.";
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Developer console yüklənmədi");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RunCommandAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedCommand))
        {
            StatusMessage = "Komanda seçin.";
            return;
        }
        if (!AllowedCommands.Contains(SelectedCommand))
        {
            StatusMessage = "Bu komanda whitelist-də yoxdur — icra dayandırıldı.";
            return;
        }

        var confirm = KompasDialog.Show(
            $"«{SelectedCommand}» komandasını icra et?\n\n" +
            "TƏHLÜKƏLİ: bütün istifadəçilər üçün ani effekt yarada bilər.\n" +
            "Hər icra audit sətri yaradır və Root-un identifikatoru ilə imzalanır.",
            "Developer Console icrası",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            IsBusy = true;
            var canRun = await _permissions.HasPermissionAsync(_actor.ActorId, Permission.CanManagePlugins);
            if (!canRun)
            {
                StatusMessage = "İcazə yoxdur — komanda icra edilmədi.";
                return;
            }
            // Real icra alt-sistemi hələ Core-a əlavə edilməyib — hazırda audit sətri yazılır.
            await _audit.WriteAsync($"DEVCONSOLE_EXEC:{SelectedCommand}:{CommandArguments}", _actor.ActorId, _actor.CurrentScope);
            StatusMessage = $"«{SelectedCommand}» audit-ə yazıldı. (Backend icrası növbəti iterasiyada.)";
            IsRootConfirmed = true;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Komanda icrası uğursuz");
            StatusMessage = UserFacingError.Describe(ex);
        }
        finally { IsBusy = false; }
    }
}

public sealed class CrashGroupRowViewModel
{
    public CrashGroupRowViewModel(CrashGroup g)
    {
        Group = g;
        FirstSeenText = g.FirstSeen.LocalDateTime.ToString("MM-dd HH:mm");
        LastSeenText = g.LastSeen.LocalDateTime.ToString("MM-dd HH:mm");
        VersionsText = string.Join(", ", g.AppVersions);
        BadgeToken = g.IsWidespread ? "State.Danger" : (g.IsRegression ? "State.Warning" : "State.Info");
        BadgeText = g.IsWidespread ? "Geniş yayılıb" : (g.IsRegression ? "Regresiya" : "Adi");
    }
    public CrashGroup Group { get; }
    public string FirstSeenText { get; }
    public string LastSeenText { get; }
    public string VersionsText { get; }
    public string BadgeToken { get; }
    public string BadgeText { get; }
}
