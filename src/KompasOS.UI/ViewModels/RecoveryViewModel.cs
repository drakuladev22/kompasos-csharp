using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.ViewModels;

/// <summary>
/// SPEC Faza 6 FAZA 2 — Gizli bərpa ekranı (Ctrl+Shift+K).
/// Bölmə 1 istifadəçi mesajı, Bölmə 2 Root diaqnostikası.
/// </summary>
public partial class RecoveryViewModel : ObservableObject
{
    private readonly ISupabaseService _supabase;
    private readonly IConfigManager _config;
    private readonly ILogger<RecoveryViewModel> _log;

    [ObservableProperty] private string? _configPath;
    [ObservableProperty] private bool _configExists;
    [ObservableProperty] private string? _postgresHostHint;
    [ObservableProperty] private string? _healthCheckMessage;
    [ObservableProperty] private bool _isBusy;

    public ObservableCollection<string> DiagnosticLines { get; } = new();

    public RecoveryViewModel(ISupabaseService supabase, IConfigManager config, ILogger<RecoveryViewModel> log)
    {
        _supabase = supabase;
        _config = config;
        _log = log;
        ConfigPath = _config.ConfigFilePath;
        ConfigExists = _config.Exists;
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        try
        {
            IsBusy = true;
            HealthCheckMessage = "Bağlantı sınanılır…";
            var r = await _supabase.HealthCheckAsync().ConfigureAwait(false);
            HealthCheckMessage = r.IsHealthy
                ? $"✓ Bağlantı canlıdır. {r.DiagnosticMessage}"
                : $"✗ {r.DiagnosticMessage}";
            DiagnosticLines.Add($"[{DateTime.Now:HH:mm:ss}] {HealthCheckMessage}");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "TestConnection xəta");
            HealthCheckMessage = "Exception — log-a baxın.";
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KompasOS", "logs");
        if (Directory.Exists(dir))
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }

    [RelayCommand]
    private void OpenConfigFolder()
    {
        var dir = Path.GetDirectoryName(ConfigPath);
        if (dir is not null && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
    }

    [RelayCommand]
    private void OpenSchemaSnapshot()
    {
        var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KompasOS", "schema-snapshot.json");
        if (File.Exists(f))
            Process.Start(new ProcessStartInfo(f) { UseShellExecute = true });
        else
            HealthCheckMessage = "schema-snapshot.json hələ yaradılmayıb. --dump-schema rejimini işlət.";
    }
}
