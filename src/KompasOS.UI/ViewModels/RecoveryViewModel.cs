using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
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
    private readonly INavigationService _nav;
    private readonly ILogger<RecoveryViewModel> _log;

    [ObservableProperty] private string? _configPath;
    [ObservableProperty] private bool _configExists;
    [ObservableProperty] private string? _postgresHostHint;
    [ObservableProperty] private string? _healthCheckMessage;
    [ObservableProperty] private bool _isBusy;

    public ObservableCollection<string> DiagnosticLines { get; } = new();

    public RecoveryViewModel(ISupabaseService supabase, IConfigManager config, INavigationService nav, ILogger<RecoveryViewModel> log)
    {
        _supabase = supabase;
        _config = config;
        _nav = nav;
        _log = log;
        ConfigPath = _config.ConfigFilePath;
        ConfigExists = _config.Exists;
    }

    /// <summary>Login ekranına qayıt — Recovery-yə tək istiqamətli girib qalmasın deyə (bug fix).</summary>
    [RelayCommand]
    private void BackToLogin()
    {
        try { _nav.NavigateTo("login"); }
        catch (Exception ex) { _log.LogError(ex, "Recovery → login naviqasiyası uğursuz."); }
    }

    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        try
        {
            IsBusy = true;
            HealthCheckMessage = "Bağlantı sınanılır…";
            var r = await _supabase.HealthCheckAsync();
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
        OpenPath(dir, isDirectory: true,
            missingMessage: $"Log qovluğu hələ yoxdur: {dir}\n" +
                            "Tətbiq bu maşında heç vaxt uğurla başlamayıbsa qovluq yaradılmır.");
    }

    [RelayCommand]
    private void OpenConfigFolder()
    {
        var dir = Path.GetDirectoryName(ConfigPath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            Report("Konfiqurasiya yolu təyin edilməyib — sistem hələ qurulmayıb. " +
                   "Quraşdırma sihirbazını işlədin.");
            return;
        }

        OpenPath(dir, isDirectory: true,
            missingMessage: $"Konfiqurasiya qovluğu hələ yoxdur: {dir}\n" +
                            "Quraşdırma sihirbazı tamamlanmayıbsa fayl və qovluq yaradılmır.");
    }

    [RelayCommand]
    private void OpenSchemaSnapshot()
    {
        var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KompasOS", "schema-snapshot.json");
        OpenPath(f, isDirectory: false,
            missingMessage: "schema-snapshot.json hələ yaradılmayıb. --dump-schema rejimini işlət.");
    }

    /// <summary>
    /// Y-60 — bərpa ekranının düymələri SƏSSİZ olmamalıdır.
    ///
    /// <para>
    /// <b>Tapılan hal.</b> <c>OpenLogsFolder</c> və <c>OpenConfigFolder</c>
    /// <c>if (Directory.Exists(dir))</c> ilə yazılmışdı və <c>else</c> qolu YOX idi.
    /// Qovluq olmayanda düymə heç nə etmirdi: nə pəncərə açılır, nə mesaj görünür.
    /// Bu ekran məhz o an istifadə olunur ki, sistem artıq işləmir — istifadəçi
    /// «düymə xarabdır» ilə «qovluq yoxdur» arasında fərq qoya bilmir və dəstəyə
    /// verəcək heç bir fakt qalmır.
    /// </para>
    ///
    /// <para>
    /// <c>Process.Start</c> özü də səssiz deyil: shell assosiasiyası yoxdursa və ya
    /// siyasət bloklayırsa <see cref="System.ComponentModel.Win32Exception"/> atır.
    /// Əvvəl bu istisna guard-sız idi və birbaşa <c>DispatcherUnhandledException</c>-a
    /// çıxırdı — yəni bərpa ekranı prosesi ÖLDÜRƏ bilərdi.
    /// </para>
    /// </summary>
    private void OpenPath(string path, bool isDirectory, string missingMessage)
    {
        var exists = isDirectory ? Directory.Exists(path) : File.Exists(path);
        if (!exists)
        {
            Report(missingMessage);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Report($"Açıldı: {path}");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "RECOVERY_OPEN_PATH_FAILED {Path}", path);
            Report($"Açıla bilmədi: {path}\nSəbəb: {ex.Message}");
        }
    }

    /// <summary>
    /// Nəticəni HƏM status sətrinə, HƏM diaqnostika jurnalına yazır. Jurnal sətri
    /// TƏK SƏTİRDİR — orada `TextWrapping` yoxdur və çoxsətirli mətn siyahını dağıdır.
    /// </summary>
    private void Report(string message)
    {
        HealthCheckMessage = message;
        var oneLine = message.Replace("\r\n", " · ").Replace("\n", " · ");
        DiagnosticLines.Add($"[{DateTime.Now:HH:mm:ss}] {oneLine}");
    }
}
