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
    private string? _captureMode;

    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host hələ qurulmayıb.");

    protected override void OnStartup(StartupEventArgs e)
    {
        // WPF hardware render bəzi mühitlərdə (RDP, DirectX drayver konflikti, "ağ ekran" səhvi)
        // problem yaradır — səhv görüntü DWM composition tərəfindən boş çərçivəyə çevrilir.
        // Software render-ə keçmək bu problemi həll edir (performansı çətin görünəcək qədər azaltmır).
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var configDir = Path.Combine(programData, "KompasOS");
        Directory.CreateDirectory(configDir);
        var logDir = Path.Combine(configDir, "logs");
        Directory.CreateDirectory(logDir);
        var configPath = Path.Combine(configDir, "kompasos.config");

        // Diaqnostik: hər açılışda argument-ləri qeyd et.
        try
        {
            var argsLog = Path.Combine(configDir, "startup.log");
            File.AppendAllText(argsLog, $"[{DateTime.UtcNow:o}] args=[{string.Join(", ", e.Args)}]\n");
        }
        catch { /* ignore */ }

        // Bootstrap: `--onboard-config` bayrağı ilə açılanda konfiqurasiyanı env-dən yazır və çıxır.
        // Kredentiallar heç vaxt CLI arqumenti kimi ötürülmür — env-dən oxunur ki, proses siyahısına düşməsin.
        if (Array.IndexOf(e.Args, "--onboard-config") >= 0)
        {
            RunOnboardMode(configPath);
            Shutdown(0);
            return;
        }

        // Diaq: `--dump-schema` DB-dən cədvəl/permission_flags/system_limits siyahılarını JSON-a yazır.
        // Sirlər faylda yoxdur — yalnız metadata (adlar).
        if (Array.IndexOf(e.Args, "--dump-schema") >= 0)
        {
            RunDumpSchemaMode(configPath).GetAwaiter().GetResult();
            Shutdown(0);
            return;
        }

        // `--capture-screens <dir>` — hər view-u ardıcıl renderləyib PNG-yə saxlayır.
        // Sənədləşmə/skrinşot üçün istifadə olunur.
        var capIdx = Array.IndexOf(e.Args, "--capture-screens");
        if (capIdx >= 0)
        {
            var outDir = capIdx + 1 < e.Args.Length ? e.Args[capIdx + 1] : "screenshots";
            System.IO.Directory.CreateDirectory(outDir);
            // Serilog qurulmadan davam edirik — capture mode Serilog-a ehtiyac duymur.
            _captureMode = outDir;
        }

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
                services.AddSingleton<IPermissionService, SupabasePermissionService>(); // CSHARP-2: real
                services.AddSingleton<ISessionService, SessionServiceStub>();

                // CSHARP-3 (yenilənmiş prompt): ONNX Face Control
                var modelsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "models");
                // Kamera cihazı sadalayıcı + seçim yaddaşı — CameraPickerView burdan oxuyur,
                // CameraManager isə açılışda saxlanmış indeksi bu store-dan götürür.
                services.AddSingleton<KompasOS.Core.Domain.Devices.ICameraDeviceEnumerator,
                    KompasOS.Infrastructure.Camera.WindowsCameraDeviceEnumerator>();
                services.AddSingleton<KompasOS.Core.Domain.Devices.ICameraSelectionStore,
                    KompasOS.Infrastructure.Camera.FileCameraSelectionStore>();
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.CameraManager>(sp =>
                    new KompasOS.Infrastructure.FaceControl.CameraManager(
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.FaceControl.CameraManager>>(),
                        sp.GetRequiredService<KompasOS.Core.Domain.Devices.ICameraSelectionStore>()));
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.FaceEncoder>(sp =>
                    new KompasOS.Infrastructure.FaceControl.FaceEncoder(
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.FaceControl.FaceEncoder>>(), modelsDir));
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.AntiSpoofingService>(sp =>
                    new KompasOS.Infrastructure.FaceControl.AntiSpoofingService(
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.FaceControl.AntiSpoofingService>>(), modelsDir));
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.IFaceState, KompasOS.Infrastructure.FaceControl.InMemoryFaceState>();
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.FaceVerificationService>();
                services.AddSingleton<KompasOS.Infrastructure.FaceControl.FaceEnrollmentService>();
                services.AddSingleton<IFaceControlService, KompasOS.Infrastructure.FaceControl.OnnxFaceControlService>();

                // Camera picker — DI ilə hər dəfə yeni instans (preview üçün öz CameraManager-ini
                // qurur, view Unloaded-də dispose etsin — singleton edilsə handle sızması olar).
                services.AddTransient<KompasOS.UI.ViewModels.Camera.CameraPickerViewModel>();
                services.AddTransient<KompasOS.UI.Views.Camera.CameraPickerView>();

                // CSHARP-3: PIN + 2FA + audit real impl-ləri
                services.AddSingleton<IPinHasher, KompasOS.Infrastructure.Security.Argon2PinHasher>();
                services.AddSingleton<KompasOS.Core.UseCases.ITotpVerifier, KompasOS.Infrastructure.Security.TotpVerifier>();
                services.AddSingleton<KompasOS.Core.UseCases.IEmployeeCredentialsStore, KompasOS.Infrastructure.Database.SupabaseEmployeeCredentialsStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IAuditLog, KompasOS.Infrastructure.Database.SupabaseAuditLog>();
                services.AddSingleton<KompasOS.Core.UseCases.PinAuthUseCase>();
                services.AddSingleton<IAuthService, AuthServiceStub>();

                // Faza 10.2: SystemLimits portu — DB-dən oxu + DefaultLimits fallback + 60s keş.
                services.AddSingleton<KompasOS.Core.Domain.Policies.ISystemLimits, KompasOS.Infrastructure.Database.SupabaseSystemLimits>();

                // CSHARP-4: iş axını use-case-ləri (attendance store hələ Supabase-ə bağlanmayıb — CSHARP-5 və ya sonrasında)
                services.AddSingleton<KompasOS.Core.UseCases.IServerClock, KompasOS.Infrastructure.Database.SystemClock>();

                // CSHARP-5: report exporter
                services.AddSingleton<KompasOS.Core.UseCases.IReportExporter, KompasOS.Infrastructure.Database.ClosedXmlReportExporter>();

                // CSHARP-4/5/6/V2: in-memory store fallback-ları (real Supabase impl-ləri sonrakı iterasiyada)
                services.AddSingleton<KompasOS.Core.UseCases.IAttendanceStore, KompasOS.Infrastructure.Database.InMemoryAttendanceStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IPermissionFlowStore, KompasOS.Infrastructure.Database.InMemoryPermissionFlowStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IShiftStore, KompasOS.Infrastructure.Database.InMemoryShiftStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IFineRuleStore, KompasOS.Infrastructure.Database.InMemoryFineRuleStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IEmployeeSalaryStore, KompasOS.Infrastructure.Database.InMemoryEmployeeSalaryStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IAttendanceQueryStore, KompasOS.Infrastructure.Database.InMemoryAttendanceQueryStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IDeviceStore, KompasOS.Infrastructure.Database.InMemoryDeviceStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IEmbeddingStore, KompasOS.Infrastructure.Database.InMemoryEmbeddingStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IBehaviorStore, KompasOS.Infrastructure.Database.InMemoryBehaviorStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IAppVersionStore, KompasOS.Infrastructure.Database.InMemoryAppVersionStore>();

                // Faza 10.3: Domain aqreqatı portları (Fine → in-memory; real Supabase impl-i sonrakı iterasiyada).
                services.AddSingleton<KompasOS.Core.Interfaces.IFineRepository, KompasOS.Infrastructure.Database.InMemoryFineRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IDomainEventDispatcher, KompasOS.Infrastructure.Database.LoggingDomainEventDispatcher>();

                // ─────────────────────────────────────────────────────────────────
                // Wave 1 + Wave 2a — autonomous parity port (24 UC + ~30 interface)
                // Default: in-memory impl (DI dərhal boot olsun deyə). Real Supabase
                // impl-lər Infrastructure/Database/Supabase*.cs-də mövcuddur —
                // production-a keçəndə hər sətri swap et.
                // ─────────────────────────────────────────────────────────────────

                // HR/Users cluster (7 UC + 4 interface)
                services.AddSingleton<KompasOS.Core.Interfaces.IPositionRepository, KompasOS.Infrastructure.Database.InMemoryPositionRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IEmployeeDocumentRepository, KompasOS.Infrastructure.Database.InMemoryEmployeeDocumentRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IStaffingPatternRepository, KompasOS.Infrastructure.Database.InMemoryStaffingPatternRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IStaffingHistoryProvider, KompasOS.Infrastructure.Database.InMemoryStaffingHistoryProvider>();
                services.AddSingleton<KompasOS.Core.Interfaces.IBackupCatalog, KompasOS.Infrastructure.Database.InMemoryBackupCatalog>();
                services.AddSingleton<KompasOS.Core.Interfaces.IBackupOperations, KompasOS.Infrastructure.Database.InMemoryBackupOperations>();
                services.AddSingleton<KompasOS.Core.Application.Employees.BulkOperationsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.UserManagementUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.EmployeeProfileUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.EmployeeDocumentsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PositionManagementUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.DocumentComplianceUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.StaffingPatternUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.BackupAccessUseCase>();

                // Integration/Config cluster (7 UC + 13 interface + SecretCipher + 3 Erp testers)
                services.AddSingleton<KompasOS.Infrastructure.Security.SecretCipher>();
                services.AddSingleton<KompasOS.Core.Interfaces.ITelegramConfigRepository, KompasOS.Infrastructure.Database.InMemoryTelegramConfigRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IPluginRegistry, KompasOS.Infrastructure.Database.InMemoryPluginRegistry>();
                services.AddSingleton<KompasOS.Core.Interfaces.IPluginSignatureVerifier, KompasOS.Infrastructure.Database.InMemoryPluginSignatureVerifier>();
                services.AddSingleton<KompasOS.Core.Interfaces.IErpServerRepository, KompasOS.Infrastructure.Database.InMemoryErpServerRepository>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.HttpOneCConnectionTester>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.ComOneCConnectionTester>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.FileExchangeConnectionTester>();
                services.AddSingleton<KompasOS.Core.Interfaces.IErpConnectionTester, KompasOS.Infrastructure.Integrations.OneC.ErpConnectionTester>();
                services.AddSingleton<KompasOS.Core.Interfaces.IWebhookRepository, KompasOS.Infrastructure.Database.InMemoryWebhookRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.ITenantBrandingRepository, KompasOS.Infrastructure.Database.InMemoryTenantBrandingRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IFirstRunEmployeeWriter, KompasOS.Infrastructure.Database.InMemoryFirstRunEmployeeWriter>();
                services.AddSingleton<KompasOS.Core.Interfaces.IFirstRunStoreWriter, KompasOS.Infrastructure.Database.InMemoryFirstRunStoreWriter>();
                services.AddSingleton<KompasOS.Core.Interfaces.IFirstRunPositionLookup, KompasOS.Infrastructure.Database.InMemoryFirstRunPositionLookup>();
                services.AddSingleton<KompasOS.Core.Interfaces.ITenantProvisioning, KompasOS.Infrastructure.Database.InMemoryTenantProvisioning>();
                services.AddSingleton<KompasOS.Core.Interfaces.IDbEndpointRepository, KompasOS.Infrastructure.Database.InMemoryDbEndpointRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IDatabaseMigrator, KompasOS.Infrastructure.Database.InMemoryDatabaseMigrator>();
                services.AddSingleton<KompasOS.Core.Interfaces.IReadOnlyModeController, KompasOS.Infrastructure.Database.InMemoryReadOnlyModeController>();
                services.AddSingleton<KompasOS.Core.Interfaces.IOfflineBufferDrain, KompasOS.Infrastructure.Database.InMemoryOfflineBufferDrain>();
                services.AddSingleton<KompasOS.Core.Interfaces.IMigrationEventLog, KompasOS.Infrastructure.Database.InMemoryMigrationEventLog>();
                // Qeyd: port-int UC-ləri Application/{Feature}/ alt-namespace-lərində
                services.AddSingleton<KompasOS.Core.Application.Notifications.TelegramConfigUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Plugins.PluginManagementUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Erp.ErpConnectionUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Webhooks.WebhookRegistryUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Branding.TenantBrandingUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Onboarding.FirstRunSetupUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Infrastructure.DbSwitchUseCase>();

                // POS/Ops/Analytics cluster (10 UC + 15 interface + 3 log-notifiers)
                // Qeyd: bu interface-lər UseCase faylının yanındadır (CLAUDE.md-nin
                // "UseCase-lə bağlı struktur qaytarırsa use-case faylının yanında" qaydası)
                // → namespace `KompasOS.Core.UseCases`, `Interfaces` DEYİL.
                services.AddSingleton<KompasOS.Core.UseCases.ICatalogRepository, KompasOS.Infrastructure.Database.InMemoryCatalogRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.ICampaignPeriodRepository, KompasOS.Infrastructure.Database.InMemoryCampaignPeriodRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IPosThresholdRepository, KompasOS.Infrastructure.Database.InMemoryPosThresholdRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IPosThresholdRoleLookup, KompasOS.Infrastructure.Database.InMemoryPosThresholdRoleLookup>();
                services.AddSingleton<KompasOS.Core.UseCases.ISalesReviewQueueRepository, KompasOS.Infrastructure.Database.InMemorySalesReviewQueueRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.ISalesPointsAdjuster, KompasOS.Infrastructure.Database.InMemorySalesPointsAdjuster>();
                services.AddSingleton<KompasOS.Core.UseCases.ISyncConflictRepository, KompasOS.Infrastructure.Database.InMemorySyncConflictRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IFineBatchQueries, KompasOS.Infrastructure.Database.InMemoryFineBatchQueries>();
                services.AddSingleton<KompasOS.Core.UseCases.IOvertimeLogRepository, KompasOS.Infrastructure.Database.InMemoryOvertimeLogRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IWorkedHoursProvider, KompasOS.Infrastructure.Database.InMemoryWorkedHoursProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IOvertimeNotifier, KompasOS.Infrastructure.Notifications.LogOvertimeNotifier>();
                services.AddSingleton<KompasOS.Core.UseCases.ISentReminderLog, KompasOS.Infrastructure.Database.InMemorySentReminderLog>();
                services.AddSingleton<KompasOS.Core.UseCases.IReminderSender, KompasOS.Infrastructure.Notifications.LogReminderSender>();
                services.AddSingleton<KompasOS.Core.UseCases.IExecutiveDigestRepository, KompasOS.Infrastructure.Database.InMemoryExecutiveDigestRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IDigestMetricProvider, KompasOS.Infrastructure.Database.InMemoryDigestMetricProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IDigestNotifier, KompasOS.Infrastructure.Notifications.LogDigestNotifier>();
                services.AddSingleton<KompasOS.Core.UseCases.IBenchmarkMetricProvider, KompasOS.Infrastructure.Database.InMemoryBenchmarkMetricProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.CatalogManagementUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.CampaignPeriodsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PosThresholdUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.SalesReviewQueueUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.SyncConflictsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FineManagementUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.OvertimeTrackingUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PaymentRemindersUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.ExecutiveDigestUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.MultiStoreBenchmarkUseCase>();

                // Use-case-lər
                services.AddSingleton<KompasOS.Core.UseCases.MorningCheckInUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.AttendanceApprovalUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PermissionRequestUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PermissionApprovalUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.ReturnConfirmationUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.ShiftUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FineCalculationUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FineIssuanceUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FineReviewUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.AttendanceReportUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.DeviceRegistrationUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FraudDetectionUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.CanaryRolloutUseCase>();

                // CSHARP-5: Payslip PDF
                services.AddSingleton<KompasOS.Core.UseCases.IPayslipDataStore, KompasOS.Infrastructure.Database.InMemoryPayslipDataStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IPayslipRenderer, KompasOS.Infrastructure.Database.QuestPdfPayslipRenderer>();
                services.AddSingleton<KompasOS.Core.UseCases.PayslipUseCase>();

                // Domain event dispatcher (in-process)
                services.AddSingleton<KompasOS.Core.Interfaces.IDomainEventDispatcher, KompasOS.Infrastructure.Database.InProcessDomainEventDispatcher>();

                // CSHARP-6: Root Control (sistema_limits)
                services.AddSingleton<IRootControlService, KompasOS.Infrastructure.Database.SupabaseRootControlService>();

                // CSHARP-7: inteqrasiyalar
                services.AddHttpClient();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.HttpOneCConnector>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.ComOneCConnector>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.FileExchangeConnector>();
                services.AddSingleton<KompasOS.Infrastructure.Integrations.OneC.OneCConnectorSelector>();
                services.AddSingleton<KompasOS.Core.Interfaces.ITelegramSupportBot>(sp =>
                    new KompasOS.Infrastructure.Integrations.TelegramSupportBot(
                        sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient("telegram"),
                        sp.GetRequiredService<IRootControlService>(),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Integrations.TelegramSupportBot>>()));
                services.AddSingleton<KompasOS.Core.Interfaces.IWebhookRegistry>(sp =>
                    new KompasOS.Infrastructure.Integrations.WebhookRegistryService(
                        sp.GetRequiredService<IConfigManager>(),
                        sp.GetRequiredService<KompasOS.Core.UseCases.IAuditLog>(),
                        sp.GetRequiredService<System.Net.Http.IHttpClientFactory>().CreateClient("webhook"),
                        sp.GetRequiredService<ILogger<KompasOS.Infrastructure.Integrations.WebhookRegistryService>>()));

                // UI xidmətləri
                services.AddSingleton<INavigationService, NavigationService>();

                // Wave 11 — snackbar bildirişi. Queue tək instans olur ki, MainWindow-un
                // Snackbar-ı və NotificationService eyni növbəni bölüşsün.
                services.AddSingleton<MaterialDesignThemes.Wpf.SnackbarMessageQueue>(_ =>
                    new MaterialDesignThemes.Wpf.SnackbarMessageQueue(TimeSpan.FromSeconds(3)));
                services.AddSingleton<INotificationService, MaterialDesignSnackbarNotificationService>();

                // İşçi kataloqu (Login üçün)
                services.AddSingleton<KompasOS.Core.Interfaces.IEmployeeDirectory, KompasOS.Infrastructure.Database.SupabaseEmployeeDirectory>();

                // Cari aktor (real admin-tier login qoşulanadək paylaşılan placeholder — bax ICurrentActorContext).
                services.AddSingleton<KompasOS.UI.Services.ICurrentActorContext, KompasOS.UI.Services.CurrentActorContext>();

                // ViewModels — Transient (hər view yeni ViewModel götürür)
                services.AddTransient<MainWindowViewModel>();
                services.AddSingleton<ShellViewModel>();
                services.AddSingleton<LoginViewModel>();
                services.AddSingleton<RootControlViewModel>();
                services.AddSingleton<KioskViewModel>();
                services.AddSingleton<AdminDashboardViewModel>();
                services.AddSingleton<RecoveryViewModel>();
                services.AddSingleton<AnalyticsViewModel>();
                services.AddSingleton<EmployeesListViewModel>();
                services.AddSingleton<FinesReviewViewModel>();

                // Wave 2b — 15 yeni view + ViewModel (3 cluster: HR/Users, Integration/Config, POS/Ops/Analytics)
                services.AddSingleton<KompasOS.UI.ViewModels.Users.UserManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Positions.PositionManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Profile.EmployeeProfileViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Documents.EmployeeDocumentsViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Backup.BackupAccessViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Erp.ErpConnectionViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Telegram.TelegramConfigViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Webhooks.WebhookRegistryViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Plugins.PluginManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.DbSwitch.DbSwitchViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Catalog.CatalogManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.SalesReview.SalesReviewQueueViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.SyncConflicts.SyncConflictsViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Fines.FineManagementViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Campaigns.CampaignPeriodsViewModel>();
                services.AddSingleton<KompasOS.UI.Views.Users.UserManagementView>();
                services.AddSingleton<KompasOS.UI.Views.Positions.PositionManagementView>();
                services.AddSingleton<KompasOS.UI.Views.Profile.EmployeeProfileView>();
                services.AddSingleton<KompasOS.UI.Views.Documents.EmployeeDocumentsView>();
                services.AddSingleton<KompasOS.UI.Views.Backup.BackupAccessView>();
                services.AddSingleton<KompasOS.UI.Views.Erp.ErpConnectionView>();
                services.AddSingleton<KompasOS.UI.Views.Telegram.TelegramConfigView>();
                services.AddSingleton<KompasOS.UI.Views.Webhooks.WebhookRegistryView>();
                services.AddSingleton<KompasOS.UI.Views.Plugins.PluginManagementView>();
                services.AddSingleton<KompasOS.UI.Views.DbSwitch.DbSwitchView>();
                services.AddSingleton<KompasOS.UI.Views.Catalog.CatalogManagementView>();
                services.AddSingleton<KompasOS.UI.Views.SalesReview.SalesReviewQueueView>();
                services.AddSingleton<KompasOS.UI.Views.SyncConflicts.SyncConflictsView>();
                services.AddSingleton<KompasOS.UI.Views.Fines.FineManagementView>();
                services.AddSingleton<KompasOS.UI.Views.Campaigns.CampaignPeriodsView>();

                // Wave 3 — 14 yeni UC + 6 yeni view
                services.AddSingleton<KompasOS.Core.UseCases.LaborComplianceUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PerformanceReviewsUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.BehaviorBaselineUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.AttritionRiskUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.PairCorrelationUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.DashboardLayoutUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.ReportingUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.JobRunnerUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.AuditQueryUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.DeveloperConsoleUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.SupportChatUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FaceControlUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.FaceDuplicatesUseCase>();
                services.AddSingleton<KompasOS.Core.UseCases.ExportPreflightUseCase>();

                services.AddSingleton<KompasOS.UI.ViewModels.Branding.TenantBrandingViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Onboarding.FirstRunSetupWizardViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Staffing.StaffingPatternViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Compliance.DocumentComplianceViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.Overtime.OvertimeTrackingViewModel>();
                services.AddSingleton<KompasOS.UI.ViewModels.PosThresholds.PosThresholdViewModel>();
                services.AddSingleton<KompasOS.UI.Views.Branding.TenantBrandingView>();
                services.AddSingleton<KompasOS.UI.Views.Onboarding.FirstRunSetupWizard>();
                services.AddSingleton<KompasOS.UI.Views.Staffing.StaffingPatternView>();
                services.AddSingleton<KompasOS.UI.Views.Compliance.DocumentComplianceView>();
                services.AddSingleton<KompasOS.UI.Views.Overtime.OvertimeTrackingView>();
                services.AddSingleton<KompasOS.UI.Views.PosThresholds.PosThresholdView>();

                // Wave 4 — Wave 3 UC-ləri üçün real Postgres impl-lər (Supabase preferred)
                services.AddSingleton<KompasOS.Core.UseCases.IScheduledJobRepository, KompasOS.Infrastructure.Database.SupabaseScheduledJobRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IJobRunnerLimits, KompasOS.Infrastructure.Database.SystemLimitsJobRunnerLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.IAuditLogReader, KompasOS.Infrastructure.Database.SupabaseAuditLogReader>();
                services.AddSingleton<KompasOS.Core.UseCases.ISupportTicketRepository, KompasOS.Infrastructure.Database.SupabaseSupportTicketRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.ISupportThrottleRepository, KompasOS.Infrastructure.Database.SupabaseSupportThrottleRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IReportingLimits, KompasOS.Infrastructure.Database.SystemLimitsReportingLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.IPerformanceReviewRepository, KompasOS.Infrastructure.Database.SupabasePerformanceReviewRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IKpiCatalogProvider, KompasOS.Infrastructure.Database.InMemoryKpiCatalogProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IPerformanceReviewNotifier, KompasOS.Infrastructure.Database.NoOpPerformanceReviewNotifier>();
                services.AddSingleton<KompasOS.Core.UseCases.IAttritionSignalProvider, KompasOS.Infrastructure.Database.SupabaseAttritionSignalProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IAttritionRiskScoreRepository, KompasOS.Infrastructure.Database.SupabaseAttritionRiskScoreRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IAttritionRiskNotifier, KompasOS.Infrastructure.Database.NoOpAttritionRiskNotifier>();
                services.AddSingleton<KompasOS.Core.UseCases.IAttritionRiskLimits, KompasOS.Infrastructure.Database.SystemLimitsAttritionRiskLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.ICheckInHistoryReader, KompasOS.Infrastructure.Database.SupabaseCheckInHistoryReader>();
                services.AddSingleton<KompasOS.Core.UseCases.IBehaviorBaselineRepository, KompasOS.Infrastructure.Database.SupabaseBehaviorBaselineRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IBehaviorBaselineLimits, KompasOS.Infrastructure.Database.SystemLimitsBehaviorBaselineLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.IPairCheckInHistoryReader, KompasOS.Infrastructure.Database.SupabasePairCheckInHistoryReader>();
                services.AddSingleton<KompasOS.Core.UseCases.IPairCorrelationLimits, KompasOS.Infrastructure.Database.SystemLimitsPairCorrelationLimits>();
                services.AddSingleton<KompasOS.Core.UseCases.ILaborShiftReader, KompasOS.Infrastructure.Database.SupabaseLaborShiftReader>();
                services.AddSingleton<KompasOS.Core.UseCases.ILaborLimitsProvider, KompasOS.Infrastructure.Database.SystemLimitsLaborLimitsProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IFaceProfileReader, KompasOS.Infrastructure.Database.SupabaseFaceProfileReader>();
                services.AddSingleton<KompasOS.Core.UseCases.IExportCorrectionRepository, KompasOS.Infrastructure.Database.SupabaseExportCorrectionRepository>();
                services.AddSingleton<KompasOS.Core.UseCases.IDashboardLayoutStore, KompasOS.Infrastructure.Database.SupabaseDashboardLayoutStore>();
                services.AddSingleton<KompasOS.Core.UseCases.IDashboardCatalogProvider, KompasOS.Infrastructure.Database.InMemoryDashboardCatalogProvider>();
                services.AddSingleton<KompasOS.Core.UseCases.IDashboardLayoutLimits, KompasOS.Infrastructure.Database.SystemLimitsDashboardLayoutLimits>();

                // Wave 4 — auto-update mexanizmi
                services.AddSingleton<KompasOS.Core.Interfaces.IUpdateManifestStore, KompasOS.Infrastructure.Updates.InMemoryUpdateManifestStore>();
                services.AddSingleton<KompasOS.Core.Interfaces.IAutoUpdateService, KompasOS.Infrastructure.Updates.AutoUpdateService>();

                // Wave 4 — qalan UI stub-lar (yalnız ui-remaining LocalAdapters — data agent yazmadı)
                services.AddSingleton<KompasOS.UI.LocalAdapters.ISupportInboxSource, KompasOS.UI.LocalAdapters.InMemorySupportInboxSource>();
                services.AddSingleton<KompasOS.UI.LocalAdapters.ICrashSource, KompasOS.UI.LocalAdapters.InMemoryCrashSource>();

                // Wave 4 — 7 yeni ViewModel + View
                services.AddTransient<KompasOS.UI.ViewModels.Audit.AuditLogViewerViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Support.SupportInboxViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Developer.DeveloperConsoleViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Dashboard.DashboardBuilderViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Digest.ExecutiveDigestConfigViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Benchmarks.MultiStoreBenchmarkViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Plugins.PluginInstallWizardViewModel>();
                services.AddTransient<KompasOS.UI.Views.Audit.AuditLogViewerView>();
                services.AddTransient<KompasOS.UI.Views.Support.SupportInboxView>();
                services.AddTransient<KompasOS.UI.Views.Developer.DeveloperConsoleView>();
                services.AddTransient<KompasOS.UI.Views.Dashboard.DashboardBuilderView>();
                services.AddTransient<KompasOS.UI.Views.Digest.ExecutiveDigestConfigView>();
                services.AddTransient<KompasOS.UI.Views.Benchmarks.MultiStoreBenchmarkView>();
                services.AddTransient<KompasOS.UI.Views.Plugins.PluginInstallWizard>();

                // Bento demo — Faza 8 komponent kitabxanası vizual sınağı.
                services.AddTransient<KompasOS.UI.Views.Shared.BentoDemoView>();

                // Liquid Glass demo — Faza 8 glass komponent kitabxanası vizual sınağı.
                services.AddTransient<KompasOS.UI.Views.Shared.GlassDemoView>();

                // Haulix Shell demo — Faza 8 shell + status badges kitabxanası vizual sınağı.
                services.AddTransient<KompasOS.UI.Views.Shared.HaulixDemoView>();

                // Wave 5 — Master License Panel (AYRI Window; yalnız IMasterSession.IsAuthenticated true olduqda açılır)
                services.AddSingleton<KompasOS.UI.Services.IMasterSession, KompasOS.UI.Services.InMemoryMasterSession>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.MasterLicensePanelHostViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.TenantSubscriptionListViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.VendorTelemetryDashboardViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.UpdateBroadcastViewModel>();
                services.AddTransient<KompasOS.UI.ViewModels.Master.KillSwitchOrderWizardViewModel>();
                services.AddTransient<KompasOS.UI.Views.Master.TenantSubscriptionListView>();
                services.AddTransient<KompasOS.UI.Views.Master.VendorTelemetryDashboardView>();
                services.AddTransient<KompasOS.UI.Views.Master.UpdateBroadcastView>();
                services.AddTransient<KompasOS.UI.Views.Master.KillSwitchOrderWizardWindow>();
                services.AddTransient<KompasOS.UI.Views.Master.MasterLicensePanelHostWindow>();

                // Wave 6 — Help Center topic kataloqu (SPEC bölmə 7 tələbi)
                services.AddSingleton<KompasOS.UI.Services.IHelpTopicRegistry, KompasOS.UI.Services.HelpTopicRegistry>();

                // Wave 5 — Master License Panel UC + Vendor portları
                services.AddSingleton<KompasOS.Core.Application.Vendor.MasterLicensePanelUseCase>();
                services.AddSingleton<KompasOS.Core.Application.Vendor.VendorTelemetryUseCase>();
                services.AddSingleton<KompasOS.Core.Interfaces.IVendorSubscriptionRepository, KompasOS.Infrastructure.Vendor.InMemoryVendorStores.InMemorySubscriptionRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IVendorTelemetryRepository, KompasOS.Infrastructure.Vendor.InMemoryVendorStores.InMemoryTelemetryRepository>();
                services.AddSingleton<KompasOS.Core.Interfaces.IVendorLicenseClient, KompasOS.Infrastructure.Vendor.InMemoryVendorStores.InMemoryLicenseClient>();
                services.AddSingleton<KompasOS.Core.Interfaces.IMasterAuthGuard, KompasOS.Infrastructure.Vendor.InMemoryVendorStores.InMemoryMasterAuthGuard>();

                // Views (UI-1..UI-6): hamısı real
                services.AddSingleton<KompasOS.UI.Views.Login.LoginView>();
                services.AddSingleton<KompasOS.UI.Views.RootControl.RootControlCenterView>();
                services.AddSingleton<KompasOS.UI.Views.Kiosk.KioskMainView>();
                services.AddSingleton<KompasOS.UI.Views.Admin.AdminDashboardView>();
                services.AddSingleton<KompasOS.UI.Views.Recovery.RecoveryView>();
                services.AddSingleton<KompasOS.UI.Views.Analytics.AnalyticsView>();
                services.AddSingleton<KompasOS.UI.Views.Employees.EmployeesListView>();
                services.AddSingleton<KompasOS.UI.Views.Fines.FinesReviewView>();

                // Windows / Views
                services.AddSingleton<MainWindow>();

                // Runtime tema keçidi (light/dark/system) — %APPDATA%/KompasOS/settings.json ilə davamlı.
                services.AddSingleton<KompasOS.Infrastructure.Preferences.IThemeSettingsStore,
                    KompasOS.Infrastructure.Preferences.FileThemeSettingsStore>();
                services.AddSingleton<IThemeService, ThemeService>();

                // Runtime tema keçidi (light/dark/system) — %APPDATA%/KompasOS/settings.json ilə davamlı.
                services.AddSingleton<KompasOS.Infrastructure.Preferences.IThemeSettingsStore,
                    KompasOS.Infrastructure.Preferences.FileThemeSettingsStore>();
                services.AddSingleton<IThemeService, ThemeService>();
                services.AddSingleton<IPerformanceMonitor, PerformanceMonitor>();
            })
            .Build();

        _logger = _host.Services.GetRequiredService<ILogger<App>>();
        _logger.LogInformation("KompasOS UI başladıldı. Config: {ConfigPath}", configPath);

        // Liquid Glass komponentləri singleton PerformanceMonitor-u static locator vasitəsilə
        // əlçatan edir (UserControl-lar DI-a çıxışı olmadıqları üçün).
        KompasOS.UI.Controls.LiquidGlass.LiquidGlassRuntime.PerformanceMonitor =
            _host.Services.GetRequiredService<IPerformanceMonitor>();

        // Saxlanmış istifadəçi tema seçimini (Light/Dark/System) UI-a tətbiq et.
        // App.xaml default olaraq Dark palitrasını mərcek edir — burada seçim
        // fərqli olarsa, MergedDictionary və MDIX BaseTheme sinxronu ilə swap olunur.
        try
        {
            _host.Services.GetRequiredService<IThemeService>().Apply();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "İlkin tema tətbiqi uğursuz oldu — Dark defoltu qalır.");
        }

        // Saxlanmış istifadəçi tema seçimini (Light/Dark/System) UI-a tətbiq et.
        // App.xaml default olaraq Dark palitrasını mərcek edir — burada seçim
        // fərqli olarsa, MergedDictionary və MDIX BaseTheme sinxronu ilə swap olunur.
        try
        {
            _host.Services.GetRequiredService<IThemeService>().Apply();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "İlkin tema tətbiqi uğursuz oldu — Dark defoltu qalır.");
        }

        // Route qeydiyyat + defolt view.
        var nav = (NavigationService)_host.Services.GetRequiredService<INavigationService>();
        nav.Register("login", typeof(KompasOS.UI.Views.Login.LoginView));
        nav.Register("kiosk", typeof(KompasOS.UI.Views.Kiosk.KioskMainView));
        nav.Register("admin", typeof(KompasOS.UI.Views.Admin.AdminDashboardView));
        nav.Register("root", typeof(KompasOS.UI.Views.RootControl.RootControlCenterView));
        nav.Register("recovery", typeof(KompasOS.UI.Views.Recovery.RecoveryView));
        nav.Register("analytics", typeof(KompasOS.UI.Views.Analytics.AnalyticsView));
        nav.Register("employees", typeof(KompasOS.UI.Views.Employees.EmployeesListView));
        nav.Register("fines-review", typeof(KompasOS.UI.Views.Fines.FinesReviewView));

        // Wave 2b — 15 yeni ekran (HR/Users, Integration/Config, POS/Ops/Analytics)
        nav.Register("users", typeof(KompasOS.UI.Views.Users.UserManagementView));
        nav.Register("positions", typeof(KompasOS.UI.Views.Positions.PositionManagementView));
        nav.Register("profile", typeof(KompasOS.UI.Views.Profile.EmployeeProfileView));
        nav.Register("documents", typeof(KompasOS.UI.Views.Documents.EmployeeDocumentsView));
        nav.Register("backup", typeof(KompasOS.UI.Views.Backup.BackupAccessView));
        nav.Register("erp", typeof(KompasOS.UI.Views.Erp.ErpConnectionView));
        nav.Register("telegram", typeof(KompasOS.UI.Views.Telegram.TelegramConfigView));
        nav.Register("webhooks", typeof(KompasOS.UI.Views.Webhooks.WebhookRegistryView));
        nav.Register("plugins", typeof(KompasOS.UI.Views.Plugins.PluginManagementView));
        nav.Register("db-switch", typeof(KompasOS.UI.Views.DbSwitch.DbSwitchView));
        nav.Register("catalog", typeof(KompasOS.UI.Views.Catalog.CatalogManagementView));
        nav.Register("sales-review", typeof(KompasOS.UI.Views.SalesReview.SalesReviewQueueView));
        nav.Register("sync-conflicts", typeof(KompasOS.UI.Views.SyncConflicts.SyncConflictsView));
        nav.Register("fine-management", typeof(KompasOS.UI.Views.Fines.FineManagementView));
        nav.Register("campaigns", typeof(KompasOS.UI.Views.Campaigns.CampaignPeriodsView));

        // Wave 3 — 6 yeni view route
        nav.Register("branding", typeof(KompasOS.UI.Views.Branding.TenantBrandingView));
        nav.Register("onboarding", typeof(KompasOS.UI.Views.Onboarding.FirstRunSetupWizard));
        nav.Register("staffing", typeof(KompasOS.UI.Views.Staffing.StaffingPatternView));
        nav.Register("compliance", typeof(KompasOS.UI.Views.Compliance.DocumentComplianceView));
        nav.Register("overtime", typeof(KompasOS.UI.Views.Overtime.OvertimeTrackingView));
        nav.Register("pos-thresholds", typeof(KompasOS.UI.Views.PosThresholds.PosThresholdView));

        // Wave 4 — 7 yeni route
        nav.Register("audit", typeof(KompasOS.UI.Views.Audit.AuditLogViewerView));
        nav.Register("support-inbox", typeof(KompasOS.UI.Views.Support.SupportInboxView));
        nav.Register("dev-console", typeof(KompasOS.UI.Views.Developer.DeveloperConsoleView));
        nav.Register("dashboard-builder", typeof(KompasOS.UI.Views.Dashboard.DashboardBuilderView));
        nav.Register("digest-config", typeof(KompasOS.UI.Views.Digest.ExecutiveDigestConfigView));
        nav.Register("benchmark", typeof(KompasOS.UI.Views.Benchmarks.MultiStoreBenchmarkView));
        nav.Register("plugin-wizard", typeof(KompasOS.UI.Views.Plugins.PluginInstallWizard));

        // Kamera picker — sistem tənzimləmə səviyyəsi (bax ShellViewModel gating).
        nav.Register("camera-picker", typeof(KompasOS.UI.Views.Camera.CameraPickerView));

        // Bento demo — Faza 8 komponent kitabxanası vizual sınağı (sidebar-a bağlanmır;
        // design-matrix agent hansı ekranların Bento istifadə edəcəyinə qərar verir).
        nav.Register("bento-demo", typeof(KompasOS.UI.Views.Shared.BentoDemoView));

        // Liquid Glass demo — Faza 8 glass komponent kitabxanası vizual sınağı (sidebar-a bağlanmır).
        nav.Register("glass-demo", typeof(KompasOS.UI.Views.Shared.GlassDemoView));

        // Haulix Shell demo — Faza 8 shell + status badges kitabxanası vizual sınağı (sidebar-a bağlanmır).
        nav.Register("haulix-demo", typeof(KompasOS.UI.Views.Shared.HaulixDemoView));

        // Splash: MainWindow render olana qədər brend loqosu göstərilir.
        // Capture rejimində splash lazım deyil (avtomat skrinşotlar).
        KompasOS.UI.Views.Shared.SplashWindow? splash = null;
        if (_captureMode is null)
        {
            try
            {
                splash = new KompasOS.UI.Views.Shared.SplashWindow();
                splash.ShowAndFadeIn();
                splash.UpdateStatus("Xidmətlər hazırlanır…");
            }
            catch (Exception ex)
            {
                // Splash sırf estetikdir — çökdürməməlidir.
                _logger.LogWarning(ex, "Splash göstərilə bilmədi (davam edilir).");
                splash = null;
            }
        }

        var main = _host.Services.GetRequiredService<MainWindow>();
        main.DataContext = _host.Services.GetRequiredService<ShellViewModel>();
        // MainWindow ilk dəfə paint olunanda splash-ı fade-out et.
        if (splash is not null)
        {
            main.ContentRendered += (_, _) =>
            {
                try { splash.FadeOutAndClose(); }
                catch (Exception ex) { _logger!.LogWarning(ex, "Splash bağlana bilmədi."); }
            };
        }
        main.Show();

        // Auth gate: hazırda IsAuthenticated həmişə false başlanır (dev-mode CS0618 obsolete ilə
        // qeyd olunub) — production build-də bu qorunmuş qərar qalır. Login ekranı bütün
        // digər routate-lara girişi bloklayır (NavigationService auth guard-ı).
        // Lisenziya yoxlaması: hazırda bu mərhələdə eksplisit blok yoxdur — LicenseStatus UC
        // hazırda cache-ə görə hazırlanır və hər fərdi use-case daxildə blok edir. Auth gate
        // bunun üzərindəki əlavə qatdır; lisenziya-səviyyəsi UI blokunu ayrı bir prompt-da
        // əlavə edəcəyik (təqdimat qatının siyahısında).
        var actor = _host.Services.GetRequiredService<ICurrentActorContext>();
        var snackbar = _host.Services.GetRequiredService<MaterialDesignThemes.Wpf.SnackbarMessageQueue>();
        if (!actor.IsAuthenticated)
        {
            nav.NavigateTo("login");
        }

        // Config yoxdursa istifadəçini xəbərdar et — MainWindow açıq qalır ki, Ctrl+Shift+K
        // ilə Recovery ekranına keçmək mümkün olsun. Bloklamırıq.
        if (!File.Exists(configPath))
        {
            snackbar.Enqueue("Sistem qurulmayıb — konfiqurasiya yoxdur. Ctrl+Shift+K ilə bərpa ekranını aç.");
            _logger.LogWarning("kompasos.config tapılmadı: {ConfigPath}", configPath);
        }

        // Capture mode: hər route-u ardıcıl renderlə və PNG-yə saxla.
        if (_captureMode is not null)
        {
            _ = CaptureAllViewsAsync(main, nav, _captureMode);
        }

        // Fon: Supabase HealthCheck (SPEC FAZA 5 tələbi — real bağlantı sınağı).
        // Uğursuz olsa, snackbar-la xəbərdar et — offline buffer dizayn qaydasıdır, bloklamırıq.
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                var db = _host.Services.GetRequiredService<ISupabaseService>();
                var health = await db.HealthCheckAsync().ConfigureAwait(false);
                _logger.LogInformation("Supabase HealthCheck: healthy={Healthy}, msg={Msg}", health.IsHealthy, health.DiagnosticMessage ?? "-");
                if (!health.IsHealthy)
                {
                    var d = System.Windows.Application.Current?.Dispatcher;
                    if (d is not null)
                        await d.InvokeAsync(() => snackbar.Enqueue("DB bağlantısı: hazırda offline (yalnız kioskda çalışır)"));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "HealthCheck exception (bu baseline-də normaldır — config hələ yoxdur).");
                var d = System.Windows.Application.Current?.Dispatcher;
                if (d is not null)
                    await d.InvokeAsync(() => snackbar.Enqueue("DB bağlantısı: hazırda offline (yalnız kioskda çalışır)"));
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
    /// `--onboard-config` rejimi: env-dən DSN + Supabase açarları oxuyub şifrəli config yazır.
    /// Env dəyişənləri:
    ///   KOMPASOS_ONBOARD_PG_DSN         — Postgres pooler DSN (məcburi olmasa da, biri olmalıdır)
    ///   KOMPASOS_ONBOARD_SUPABASE_URL   — Supabase REST URL (istəyə bağlı)
    ///   KOMPASOS_ONBOARD_SUPABASE_ANON  — anon açar (istəyə bağlı)
    ///   KOMPASOS_ONBOARD_DEVICE_UUID    — cihaz UUID (yoxdursa yeni yaradılır)
    /// </summary>
    private static void RunOnboardMode(string configPath)
    {
        var diagPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "onboard.log");
        var lines = new System.Collections.Generic.List<string>
        {
            $"[onboard {DateTime.UtcNow:o}] başladı"
        };
        try
        {
            var pgDsn = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_PG_DSN");
            var supaUrl = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_SUPABASE_URL");
            var supaAnon = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_SUPABASE_ANON");
            var deviceUuid = Environment.GetEnvironmentVariable("KOMPASOS_ONBOARD_DEVICE_UUID");
            if (string.IsNullOrWhiteSpace(deviceUuid)) deviceUuid = Guid.NewGuid().ToString();

            lines.Add($"PG_DSN qeyd olunub: {!string.IsNullOrWhiteSpace(pgDsn)}");
            lines.Add($"SUPABASE_URL qeyd olunub: {!string.IsNullOrWhiteSpace(supaUrl)}");
            lines.Add($"SUPABASE_ANON qeyd olunub: {!string.IsNullOrWhiteSpace(supaAnon)}");

            if (string.IsNullOrWhiteSpace(pgDsn) && (string.IsNullOrWhiteSpace(supaUrl) || string.IsNullOrWhiteSpace(supaAnon)))
            {
                lines.Add("XETA: heç bir açar dəsti təqdim olunmayıb.");
                return;
            }

            var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());
            var config = new Core.Interfaces.KompasConfig(
                PostgresDsn: string.IsNullOrWhiteSpace(pgDsn) ? null : pgDsn,
                TenantSupabaseUrl: string.IsNullOrWhiteSpace(supaUrl) ? null : supaUrl,
                TenantSupabaseAnonKey: string.IsNullOrWhiteSpace(supaAnon) ? null : supaAnon,
                VendorSupabaseUrl: null,
                VendorSupabaseAnonKey: null,
                DeviceUuid: deviceUuid);
            mgr.SaveAsync(config).GetAwaiter().GetResult();
            lines.Add($"Config yazıldı: {configPath}");
        }
        catch (Exception ex)
        {
            // ex.Message DSN sətirini (parol daxil) əks etdirə bilər — yalnız tip.
            lines.Add($"XETA: {ex.GetType().Name} (mətn redaksiya olunub — DSN sızmasın)");
        }
        finally
        {
            try { File.WriteAllLines(diagPath, lines); } catch { /* diaqnostikanın özü sınırsa dayanma */ }
        }
    }

    /// <summary>
    /// `--dump-schema` rejimi: config-dan DSN oxu, DB-dən metadata çıxar, JSON-a yaz.
    /// </summary>
    private static async System.Threading.Tasks.Task RunDumpSchemaMode(string configPath)
    {
        var outPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "schema-snapshot.json");
        var diagPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "dump-schema.log");
        var diag = new System.Collections.Generic.List<string>
        {
            $"[dump-schema {DateTime.UtcNow:o}] başladı"
        };
        try
        {
            var mgr = new Infrastructure.Security.ConfigManager(configPath, GetMachineKey());
            var cfg = await mgr.LoadAsync().ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn))
            {
                diag.Add("Config və ya PostgresDsn yoxdur.");
                return;
            }

            var nb = new Npgsql.NpgsqlConnectionStringBuilder();
            var uri = new Uri(cfg.PostgresDsn!);
            nb.Host = uri.Host;
            nb.Port = uri.Port > 0 ? uri.Port : 5432;
            nb.Database = uri.AbsolutePath.TrimStart('/');
            var parts = uri.UserInfo.Split(':', 2);
            nb.Username = Uri.UnescapeDataString(parts[0]);
            if (parts.Length == 2) nb.Password = Uri.UnescapeDataString(parts[1]);
            nb.SslMode = Npgsql.SslMode.Require;

            await using var conn = new Npgsql.NpgsqlConnection(nb.ConnectionString);
            await conn.OpenAsync().ConfigureAwait(false);
            diag.Add("Postgres qoşuldu.");

            var snapshot = new System.Collections.Generic.Dictionary<string, object?>();

            // Görünən sxemalar
            snapshot["schemas"] = await ReadListAsync(conn,
                "SELECT nspname FROM pg_namespace WHERE nspname NOT LIKE 'pg_%' AND nspname != 'information_schema' ORDER BY nspname");
            diag.Add($"görünən sxema sayı: {((System.Collections.Generic.List<string>)snapshot["schemas"]!).Count}");

            // Cədvəllər (bütün user-sxemaları)
            snapshot["tables"] = await ReadListAsync(conn,
                "SELECT table_schema || '.' || table_name FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema') ORDER BY 1");
            diag.Add($"cədvəl sayı: {((System.Collections.Generic.List<string>)snapshot["tables"]!).Count}");

            // Cari istifadəçi + rol məlumatı
            snapshot["current_user"] = await ReadScalarAsync(conn, "SELECT current_user");
            snapshot["current_schemas"] = await ReadListAsync(conn, "SELECT unnest(current_schemas(true))");
            snapshot["search_path"] = await ReadScalarAsync(conn, "SHOW search_path");

            // Enum tipləri (biznes enum-larının SPEC ilə üst-üstə düşməsi üçün)
            snapshot["enums"] = await ReadListAsync(conn,
                "SELECT t.typname FROM pg_type t JOIN pg_namespace n ON n.oid=t.typnamespace WHERE t.typcategory='E' AND n.nspname='public' ORDER BY t.typname");

            // permission_flags — 64 can_* flag üçün mənbə-həqiqət (kompasos sxemasında)
            snapshot["permission_flags"] = await ReadDictListAsync(conn,
                "SELECT * FROM kompasos.permission_flags ORDER BY 1");
            diag.Add($"permission_flags cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["permission_flags"]!).Count}");

            // position_permissions — hər rol/vəzifə üçün defolt flag dəsti
            snapshot["position_permissions"] = await ReadDictListAsync(conn,
                "SELECT * FROM kompasos.position_permissions ORDER BY 1, 2");
            diag.Add($"position_permissions cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["position_permissions"]!).Count}");

            // system_limits — 232 ROOT parametri
            snapshot["system_limits"] = await ReadDictListAsync(conn,
                "SELECT * FROM kompasos.system_limits ORDER BY 1");
            diag.Add($"system_limits cərgə: {((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string,object?>>)snapshot["system_limits"]!).Count}");

            var json = System.Text.Json.JsonSerializer.Serialize(snapshot, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(outPath, json).ConfigureAwait(false);
            diag.Add($"snapshot yazıldı: {outPath}");
        }
        catch (Exception ex)
        {
            // ex.Message DSN sətirini (parol daxil) əks etdirə bilər — yalnız tip.
            diag.Add($"XETA: {ex.GetType().Name} (mətn redaksiya olunub — DSN sızmasın)");
        }
        finally
        {
            try { File.WriteAllLines(diagPath, diag); } catch { /* ignore */ }
        }
    }

    private static async System.Threading.Tasks.Task<string?> ReadScalarAsync(Npgsql.NpgsqlConnection conn, string sql)
    {
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        var r = await cmd.ExecuteScalarAsync().ConfigureAwait(false);
        return r?.ToString();
    }

    private static async System.Threading.Tasks.Task<System.Collections.Generic.List<string>> ReadListAsync(Npgsql.NpgsqlConnection conn, string sql)
    {
        var list = new System.Collections.Generic.List<string>();
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
        while (await r.ReadAsync().ConfigureAwait(false)) list.Add(r.GetString(0));
        return list;
    }

    private static async System.Threading.Tasks.Task<System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>> ReadDictListAsync(Npgsql.NpgsqlConnection conn, string sql)
    {
        var list = new System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object?>>();
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
        while (await r.ReadAsync().ConfigureAwait(false))
        {
            var row = new System.Collections.Generic.Dictionary<string, object?>();
            for (var i = 0; i < r.FieldCount; i++)
            {
                var name = r.GetName(i);
                var val = r.IsDBNull(i) ? null : r.GetValue(i);
                // Serializable-a çevir
                row[name] = val switch
                {
                    Guid g => g.ToString(),
                    DateTime dt => dt.ToString("o"),
                    DateTimeOffset dto => dto.ToString("o"),
                    _ => val
                };
            }
            list.Add(row);
        }
        return list;
    }

    private async System.Threading.Tasks.Task CaptureAllViewsAsync(MainWindow main, NavigationService nav, string outDir)
    {
        var routes = new[] { "login", "kiosk", "admin", "analytics", "root", "recovery" };
        // İlk render tam olsun deyə pəncərənin Layout Updated hadisəsini gözlə.
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2));
        foreach (var route in routes)
        {
            try
            {
                nav.NavigateTo(route);
                // Async yüklənən view-lar üçün (LoginViewModel.InitializeAsync və s.) 1.5 sn gözlə.
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromMilliseconds(1500));
                await main.Dispatcher.InvokeAsync(() => CaptureWindowToPng(main, System.IO.Path.Combine(outDir, $"{route}.png")));
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Capture uğursuz: {Route}", route);
            }
        }
        // 3 saniyə gözlə, sonra çıx (istifadəçi PNG-ləri açsın).
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2));
        await main.Dispatcher.InvokeAsync(() => Shutdown(0));
    }

    private static void CaptureWindowToPng(Window window, string path)
    {
        var w = (int)window.ActualWidth;
        var h = (int)window.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(window);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }

    /// <summary>
    /// Config faylı üçün machine-derived master açar (SPEC SEC-05 üslubu).
    /// **FAIL-CLOSED:** MachineGuid oxuna bilməzsə həmin maşında config açıla bilmir.
    /// Əgər dev-də test lazımdırsa `KOMPASOS_DEV_MASTER_KEY` env variable qoyulmalıdır — bu,
    /// aşkar seçimdir; sükutlu fallback DEYİL. Kiosk mühitində reyestr həmişə əlçatandır.
    /// Səbəb: sükutlu fallback bütün maşınlarda eyni açar → oğurlanmış config hər yerdə açılır.
    /// </summary>
    private static string GetMachineKey()
    {
        // Dev/test escape hatch — aşkar seçim (env var), sükutlu fallback deyil.
        var devKey = Environment.GetEnvironmentVariable("KOMPASOS_DEV_MASTER_KEY");
        if (!string.IsNullOrWhiteSpace(devKey)) return $"kompasos::dev::{devKey}";

        Exception? readError = null;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            var guid = key?.GetValue("MachineGuid") as string;
            if (!string.IsNullOrEmpty(guid)) return $"kompasos::{guid}";
        }
        catch (Exception ex)
        {
            // Reyestr açmaq mümkün olmadı (icazə, WOW64, sandbox). Fail-CLOSED — sükutlu
            // universal baseline açar bütün belə maşınlarda eyni AES açarını verərdi, yəni
            // oğurlanmış kompasos.config-i eyni səhv rejimli hər maşında oxumaq olardı.
            readError = ex;
        }

        // Fail-closed: eyni universal fallback açara qayıtmırıq. Dev üçün KOMPASOS_DEV_MASTER_KEY
        // aşkar yol açarını verir; kiosk mühitində MachineGuid həmişə əlçatan olur.
        var msg = "MachineGuid oxunmadı — config açılmır (fail-closed). " +
                  "Dev-də KOMPASOS_DEV_MASTER_KEY qoy; prod-da quraşdırıcının reyestr icazəsini yoxla.";
        if (readError is not null) Log.Fatal(readError, msg);
        else Log.Fatal(msg);
        throw new InvalidOperationException(msg, readError);
    }
}
