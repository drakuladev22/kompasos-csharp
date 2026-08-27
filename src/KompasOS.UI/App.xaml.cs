using System;
using System.IO;
using System.Windows;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using KompasOS.Infrastructure.FaceControl;
using KompasOS.Infrastructure.Security;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels;
using KompasOS.UI.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

namespace KompasOS.UI;

/// <summary>
/// SPEC Faza 4 — <c>IHost</c>/DI container və Serilog burada qurulur.
/// FAZA 5-də <see cref="ISupabaseService"/> HealthCheck açılışda çağırılır.
/// </summary>
public partial class App : Application
{
    private IHost? _host;
    private ILogger<App>? _logger;

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host hələ qurulmayıb.");

    protected override void OnStartup(StartupEventArgs e)
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var logDir = Path.Combine(programData, "KompasOS", "logs");
        Directory.CreateDirectory(logDir);
        var configDir = Path.Combine(programData, "KompasOS");
        var configPath = Path.Combine(configDir, "kompasos.config");

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Console()
            .WriteTo.File(
                path: Path.Combine(logDir, "kompasos-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                shared: true)
            .Enrich.WithProperty("Application", "KompasOS")
            .CreateLogger();

        _host = Host.CreateDefaultBuilder()
            .UseSerilog()
            .ConfigureServices((_, services) =>
            {
                var machineKey = GetMachineKey();

                // Konfiqurasiya + təhlükəsizlik
                services.AddSingleton<IConfigManager>(_ => new ConfigManager(configPath, machineKey));

                // Xarici sistemlər — CSHARP-1 baseline stub-ları. Real impl-lər sonrakı fazalarda əvəz olunur.
                services.AddSingleton<ISupabaseService, SupabaseService>();
                services.AddSingleton<IAuthService, AuthServiceStub>();
                services.AddSingleton<IPermissionService, PermissionServiceStub>();
                services.AddSingleton<IFaceControlService, FaceControlServiceStub>();
                services.AddSingleton<ISessionService, SessionServiceStub>();

                // UI xidmətləri
                services.AddSingleton<INavigationService, NavigationService>();

                // ViewModels — Transient (hər view yeni ViewModel götürür)
                services.AddTransient<MainWindowViewModel>();

                // Windows / Views
                services.AddSingleton<MainWindow>();
            })
            .Build();

        _logger = _host.Services.GetRequiredService<ILogger<App>>();
        _logger.LogInformation("KompasOS UI başladıldı. Config: {ConfigPath}", configPath);

        var main = _host.Services.GetRequiredService<MainWindow>();
        main.DataContext = _host.Services.GetRequiredService<MainWindowViewModel>();
        main.Show();

        // Fon: Supabase HealthCheck (SPEC FAZA 5 tələbi — real bağlantı sınağı).
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var db = _host.Services.GetRequiredService<ISupabaseService>();
                var health = await db.HealthCheckAsync().ConfigureAwait(false);
                _logger.LogInformation("Supabase HealthCheck: healthy={Healthy}, msg={Msg}", health.IsHealthy, health.DiagnosticMessage ?? "-");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "HealthCheck exception (bu baseline-də normaldır — config hələ yoxdur).");
            }
        });

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _logger?.LogInformation("KompasOS UI dayandırılır.");
        _host?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    /// <summary>
    /// Config faylı üçün machine-derived master açar.
    /// Faktiki quraşdırma zamanı MachineGuid-in SHA-256 hash-i istifadə olunur (SPEC SEC-05 üslubu).
    /// </summary>
    private static string GetMachineKey()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            var guid = key?.GetValue("MachineGuid") as string;
            if (!string.IsNullOrEmpty(guid)) return $"kompasos::{guid}";
        }
        catch { /* baseline: reyestrə çata bilmirsə default açara düşür */ }
        return "kompasos::baseline";
    }
}
