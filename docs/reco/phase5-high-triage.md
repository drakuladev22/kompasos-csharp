# FAZA 5 — «YÜKSƏK» (Y-01…Y-65) canlı vəziyyət triajı

**Tarix:** 2026-09-01
**Giriş:** `docs/reco/phase4-consolidated.md` §2 (65 Yüksək tapıntı)
**Metod:** hər tapıntının `fayl:sətir`-i işçi ağacda (uncommitted dəyişikliklərlə birlikdə)
AÇILIB OXUNDU. `grep = 0` iddiaları yenidən icra edildi. Sxem iddiaları
`C:\ProgramData\KompasOS\schema-snapshot.json` (152 kompasos cədvəli, **231 fərqli
`system_limits` açarı**, hamısı BÖYÜK HƏRFLİ — skript ilə təsdiqləndi) ilə tutuşduruldu.
`NpgsqlDataSource.Create` sayımı və `kompasos.<cədvəl>` / `INSERT ... (<sütunlar>)`
uyğunluq skanı skriptlə TƏKRAR icra edildi.

**Mənbə qaydası:** yalnız mənbə kodu + sxem snapshot-ı. Başqa raportlara güvənilməyib.

---

## XÜLASƏ

| Kateqoriya | Say | Faiz |
|---|---|---|
| **HƏLƏ REAL** | **52** | 80% |
| **DÜZƏLİB** | **9** | 14% |
| **QİSMƏN** | **4** | 6% |
| Cəmi | 65 | |

**DÜZƏLİB (9):** Y-13, Y-14, Y-36, Y-46, Y-50, Y-51, Y-52, Y-59, Y-61
**QİSMƏN (4):** Y-28, Y-45, Y-49, Y-65

> **Lead-in ilkin nümunəsinə düzəliş:** Y-52 (Root Control düyməsinin icazə qapısı) artıq
> **DÜZƏLİB** — `AdminDashboardView.xaml:66` indi
> `Visibility="{Binding CanOpenRootControl, Converter={StaticResource BoolToVisibility}}"`
> daşıyır və XAML-də açıq «Y-52» şərhi var. Y-43 və Y-51 lead-in dediyi kimidir
> (Y-43 real, Y-51 düzəlib).

**Mexaniki skan nəticələri (təkrar icra):**

| Ölçü | FAZA 4 | İNDİ | Dəyişiklik |
|---|---|---|---|
| `NpgsqlDataSource.Create` çağırışı | 85 / 49 fayl | **89 / 53 fayl** | ↑ pisləşib |
| İcra olunan SQL-də mövcud olmayan cədvəl | 14 | **4** | ↓ 10 düzəlib |
| İcra olunan SQL-də mövcud olmayan sütun bloku | 14 | **0** | ↓ hamısı düzəlib |
| `Loaded += async` olan view | 40 | **42** | ↑ |
| `Loaded += async` + guard-sız `LoadAsync` gövdəsi | 2 | **0** | ↓ düzəlib |
| `system_limits`-də kiçik hərfli açar | 0 | **0** | dəyişməyib |
| `Watchdog` sinfi | 0 fayl | **0 fayl** | dəyişməyib |

---

## CƏDVƏL

| # | Kateqoriya | Sübut (fayl:sətir) | Qısa qeyd |
|---|---|---|---|
| Y-01 | **HƏLƏ REAL** | `Core/Domain/Auth/RoleGuard.cs:11` — `CanActOn(actor,target) => (int)actor < (int)target`; `SystemRole.cs:9-15` 7 ayrı pillə (HrAdmin=3, StoreManager=4, CameraOperator=5) | `CanActOn(StoreManager, CameraOperator)` = **true**. Python-un OPERATIONAL=3 düzlüyü portlanmayıb. |
| Y-02 | **HƏLƏ REAL** | `PermissionGuard.cs:54` — `if (actorRole != Root && !descriptor.DefaultRoles.Contains(actorRole))` | Aktor tərəfi HƏLƏ statik kataloqa baxır, effektiv icazəyə YOX. K-05 düzəlişi yalnız hədəf tərəfi + SEC-001 dörd qaydasına toxunub. |
| Y-03 | **HƏLƏ REAL** | grep `CanControlUserPermissions` → 3 nəticə: `Permission.cs:25`, `PermissionCatalog.cs:31`, `App.xaml.cs:1001` (route policy). `PermissionGuard.cs`-də və `SupabasePermissionService.cs`-də YOXDUR | Flag-siz Admin hələ də `GrantPermissionAsync` çağıra bilir. |
| Y-04 | **HƏLƏ REAL** | `Core/UseCases/PinAuthUseCase.cs:65, 74, 86, 118, 119, 141, 142, 148, 149` — 9 sətrin hamısı `TenantScope.Root` | Sətir nömrələri belə dəyişməyib. Kiosk PIN axını RLS-i tam bypass edir. |
| Y-05 | **HƏLƏ REAL** | `SupabaseWave3Repositories.cs:314` `src.OpenConnectionAsync(...)` (scope YOX), `:318` `WHERE 1=1`, `:320-330` filtrlərdə `tenant_id` yoxdur; `AuditQueryUseCase.cs:69, 95` `HasPermissionAsync(TenantScope.Root, ...)` | Sinif `SupabaseAuditLogReader` (`:242`), metod `QueryPageAsync` (`:309`). |
| Y-06 | **HƏLƏ REAL** | grep `ISessionManager` → 3 nəticə: interfeys, `InMemorySessionManager.cs:23`, `App.xaml.cs:227` (DI). `IAuthSessionStore` → yalnız `Core/Interfaces/IAuthSessionStore.cs:12` (implementasiya YOX) | Heç bir sinif inyeksiya etmir. Idle/absolute timeout tətbiq edilmir. |
| Y-07 | **HƏLƏ REAL** | `InMemoryDeadlockGuardStores.cs:97` `InMemorySecurityEventRecorder : ISecurityEventRecorder`, `ConcurrentQueue` (`:100`); `App.xaml.cs:377` yeganə qeydiyyat | Postgres sink yoxdur; restartda hadisələr itir. |
| Y-08 | **HƏLƏ REAL** | grep `DualControlDeadlockGuard` → sinif özü + `App.xaml.cs:379` (DI). Çağıran SIFIR | `RevokePermissionAsync`/`UserManagementUseCase`/`Position.Revoke` hələ də çağırmır. |
| Y-09 | **HƏLƏ REAL** | `SupabasePermissionService.cs:322-328` — Revoke yolunda YALNIZ `RoleGuard.CanActOn`; hardlock / `AssertRootOnlyFlagAllowed` yoxdur. Grant yolu (`:236`) tam `PermissionGuard.CanGrant` | Asimmetriya qalır. K-06 (audit) düzəlib (`:346` `_audit.WriteAsync`), bu qapı yox. |
| Y-10 | **HƏLƏ REAL** | `FaceControlUseCase.cs:101-104` — `AllowsOperation` hələ `FaceGateOutcome.NotApplicable`-ı qəbul edir. grep `FaceEnrollmentGrace` → yalnız `SystemLimitKey.cs:205` + `DefaultLimits.cs:188`. `KompasOS.UI`-də «Face» adlı view **SIFIR**; `KioskPinPadView.xaml`-də üz düyməsi yoxdur | Üz nəzarəti funksiya olaraq mövcud deyil. |
| Y-11 | **HƏLƏ REAL** | `InMemoryEmployeeRepository.cs:13` «Fail-open InMemory stub» şərhi; `App.xaml.cs:255` yeganə qeydiyyat. Postgres impl grep = 0 | İstehlakçılar dəyişməyib: `UserManagementUseCase`, `BulkOperationsUseCase`, `PerformanceReviewsUseCase`, `DashboardLayoutUseCase`, `EmployeeProfileViewModel`. |
| Y-12 | **HƏLƏ REAL** | `CameraPickerViewModel.cs:86` `_ = SwitchPreviewSafeAsync(...)` (atəşlə-unut); `:200-204` `if (_previewingIndex == newIndex) return; await StopPreviewAsync(); … _previewingIndex = newIndex;` — yazı HƏLƏ `await`-dan SONRA; sinifdə `SemaphoreSlim` və `_disposed` bayrağı YOXDUR | K-09 (deadlock) düzəlib (`:296` `Dispose() => BeginShutdown()`, `:282` `ConfigureAwait(false)`), **yarış qalır**: iki paralel çağırış hər ikisi guard-dan keçir → yetim `CameraManager`. |
| Y-13 | **DÜZƏLİB** | `KioskShellViewModel.cs:75` `MaxBreakEndPromptAttempts = 10`; `:422-439` `for (attempt=1; attempt<=Max; …)` + `await Task.Delay(BreakEndRetryDelay)`; `:441-453` təslim yolu (uydurma qayıdış YAZILMIR, ekranda səbəb görünür) | `while(true)` sonsuz döngəsi tamamilə çıxarılıb. |
| Y-14 | **DÜZƏLİB** | `KioskShellViewModel.cs:120` `public void StartOnPinPad() => RunGuarded(StartOnPinPadAsync, "KIOSK_START");`; `:249-262` `RunGuardedAsync` bütün istisnaları tutur | `async void` yoxdur. Faylda qalan `async void` sətirləri yalnız ŞƏRHDƏDİR. |
| Y-15 | **HƏLƏ REAL** | Skript: `NpgsqlDataSource.Create` = **89 çağırış / 53 fayl** (FAZA 4-də 85/49). Hər repo öz hovuzunu qurur; `SupabaseWave3Repositories.cs:268`, `SupabaseErpServerRepository.cs`, `SupabasePermissionService.cs:150`, `SupabaseCatalogRepository` və s. | **Pisləşib.** Mərkəzi hovuz hələ yoxdur. |
| Y-16 | **HƏLƏ REAL** | `UI/Services/PerformanceMonitor.cs:35-37` — `CompositionTarget.Rendering += _renderingHandler;` (UI thread-in ÖZÜ). grep `Watchdog` → **0 fayl** | Donma anında monitor da dayanır. Python `MainThreadWatchdog` + proses supervizoru portlanmayıb. |
| Y-17 | **HƏLƏ REAL** | `Views/Positions/FlagGridWindow.xaml.cs:169` `private async void Save_Click(...)`; `:173` `try` … `:221` `finally { SaveButton.IsEnabled = true; }` — **`catch` YOXDUR**. `DialogResult` setter-i `:214`, `MessageBox.Show` `:217` daxili try-dan kənarda | Sətirlər ~14 sürüşüb, məzmun eynidir. |
| Y-18 | **HƏLƏ REAL** | 12 nöqtənin hamısı yerində: `Users/UserManagementViewModel.cs:120`, `Support/SupportInboxViewModel.cs:124,125`, `Documents/EmployeeDocumentsViewModel.cs:116`, `Compliance/DocumentComplianceViewModel.cs:97,102`, `Profile/EmployeeProfileViewModel.cs:142`, `PosThresholds/PosThresholdViewModel.cs:168`, `Benchmarks/MultiStoreBenchmarkViewModel.cs:86`, `Master/VendorTelemetryDashboardViewModel.cs:98,101`, `Attendance/DailyAttendanceSheetViewModel.cs:118,123` | Skript: bu 9 faylın **heç birində** `CancellationTokenSource`, `Interlocked` və ya ardıcıllıq nömrəsi YOXDUR (grep sayı = 0). |
| Y-19 | **HƏLƏ REAL** | `Storage/DriveScopeFactory.cs:91` `private bool _disposed;` — **`volatile` DEYİL**; `:132` `ObjectDisposedException.ThrowIf(_disposed, this)` → `:136` `_buildGate.Wait()` → `:183` `_scopes[tenantId] = built`; `Dispose()` `:202-211` | Ardıcıllıq dəyişməyib. |
| Y-20 | **HƏLƏ REAL** | `SupabaseService.cs:53` `_pgSource ??= NpgsqlDataSource.Create(NormalizeDsn(cfg.PostgresDsn));`; sinif `:23` `sealed class SupabaseService : ISupabaseService` (IDisposable DEYİL); `App.xaml.cs:217` `AddSingleton` | DB switch-dən sonra `HealthCheckAsync` köhnə bazanı yoxlayır. |
| Y-21 | **HƏLƏ REAL** | `Services/ICurrentActorContext.cs:118-126` — `ActorId`, `ActorRole`, `CurrentScope`, `CurrentStoreScope`, `IsAuthenticated` kilidsiz/volatile-siz auto-property; `CurrentActorAmbientTenantContext.cs:33` və `:35` — İKİ AYRI oxu; `SignOut()` `:209` `CurrentScope = TenantScope.ForTests(Guid.NewGuid())` | Yeni `ActingScope` (`:140-150`) `lock` altındadır, lakin **köhnə yollar dəyişməyib**. `Current` getter-inə `IsRoot`/`Guid.Empty` yoxlaması (`:39-40`) əlavə olunub — uydurma `Guid` isə hər ikisindən keçir, fantom scope qalır. |
| Y-22 | **HƏLƏ REAL** | `Core/Domain/Leaves/LeavePenalty.cs:49` `const int GracePeriodSeconds = 30;`, `:51` `Math.Max(0, elapsedSecondsRaw - GracePeriodSeconds)` | Şərh özü (`:47-48`) hələ də «DB `calculate_leave_penalty()` trigger-i də eyni pattern-ə keçirilməlidir (miqrasiya növbəti Wave-də)» deyir — yəni iki yol hələ də fərqli məbləğ verir. |
| Y-23 | **HƏLƏ REAL** | `Domain/Leaves/LeaveRequest.cs:37` `const int DefaultDualControlThresholdMinutes = 30`, istifadə `:212` və `:244`; `UseCases/LeaveVerificationUseCase.cs:504` `GetIntAsync(scope, SystemLimitKey.DualControlThresholdMinutes, ct)` | Eyni kod bazasında iki fərqli hədd — dəyişməyib. |
| Y-24 | **HƏLƏ REAL** | grep `BreakKind\|BreakAllowance\|DailyBreakUsage\|break_overuse` bütün `src/**/*.cs` üzrə → **0** | `LUNCH_BREAK_DAILY_COUNT` / `TEA_BREAK_DAILY_COUNT` hələ heç nə etmir. |
| Y-25 | **HƏLƏ REAL** | grep `MonthlyLeaveUsage\|MonthlyUsedMinutes\|monthly_used` → **0**. `SystemLimitKey.MonthlyLeaveMinutesLimit` yalnız `AttritionRiskUseCase.cs:56` və `SupabaseWave3Repositories.cs:2039`-da oxunur (risk skorlaması). `LeaveVerificationUseCase`-də YOXDUR | FAZA 4-ün QİSMƏN düzəlişi qüvvədədir; icazə axınındakı boşluq REALDIR. |
| Y-26 | **HƏLƏ REAL** | grep `ResolveWorkDate\|resolve_work_date` → **0**; `TimeRange` tipi də yoxdur | Gecə növbəsində iş günü səhv təyin olunur. |
| Y-27 | **HƏLƏ REAL** | grep `IAttendanceRepository` → 2 nəticə: `Core/Interfaces/IAttendanceRepository.cs:24` (interfeys) və `KioskViewModel.cs:96` (şərh: «implementasiyası yoxdur»). Impl SIFIR | `AssessLateness`, `MarkUnauthorizedAbsence`, `EscalateTimeout` istehsalatda icra olunmur. |
| Y-28 | **QİSMƏN** | **Düzəlib:** `AnnualLeaveUseCase`-in artıq çağıranı VAR — `UI/Services/Kiosk/EmployeeSelfServiceActions.cs:101, 117, 151-161` (`RequestAnnualLeaveAsync`). **Qalır:** `ApproveAsync(… decimal deductedDays …)` (`AnnualLeaveUseCase.cs:139-216`) — çağıran SIFIR (HR təsdiq ekranı yoxdur); `AnnualLeavePolicy`, `AnnualLeaveEntitlement`, `AccrualPeriod`, `LeaveDayCountMode`, `quantize_days`, `run_year_rollover` grep = **0**; 11 `ANNUAL_LEAVE_*` açardan yalnız **1**-i (`AnnualLeaveCountsAsWorkedDay`, `AttendanceSheet.cs:70`) oxunur, o da `DefaultLimits`-dən, tenant DB-dən yox | **PUL/BALANS riski dəyişməyib:** `deductedDays` hələ çağırandan gələn sərbəst parametrdir, il dönümü hesablanmır. |
| Y-29 | **HƏLƏ REAL** | `FineReviewUseCase.cs:71` `fine.Publish(actorId, now, reviewBatchId: reviewBatchId);` — `appealWindowHours` ötürülmür; konstruktor `:37-42` — `ISystemLimits` asılılığı YOXDUR; `Domain/Fines/Fine.cs:41` `const int DefaultAppealWindowHours = 72`, `:238` `Reconstitute` onu sabit yazır | Tenant parametri DB round-trip-də itir. |
| Y-30 | **HƏLƏ REAL** | `FineReviewUseCase.cs` bütöv **146 sətir** — yalnız `ApproveAsync` (`:53`) və `RejectAsync` (`:79`). grep `StuckFineScan\|OverdueFineReviewRule\|PublishResult\|unsynced` → **0** | Sinxronlaşmamış foto sübutu üçün saxlama yoxdur → sübutsuz pul kəsintisi. |
| Y-31 | **HƏLƏ REAL** | `FineIssuanceUseCase.cs:254-315` `IssueManualAsync` — yalnız `actorStoreScope.Assert(storeId, "fine.issue.manual")` (`:272`) və `RequireTrustedNowAsync` (`:279`). `Permission.CanIssueFines` yoxlaması YOXDUR. grep `CanIssueFines` → yalnız `Permission.cs:29` və `PermissionCatalog.cs:35` | FAZA 4-ün QİSMƏN düzəlişi qüvvədədir: avtomatik cərimə yolları işləyir, çatışmayan MANUAL yoldur + runtime icazə qapısı. |
| Y-32 | **HƏLƏ REAL** | `SystemLimitKey.SalesPointsDisputeWindowHours` → yalnız `SystemLimitKey.cs:94, 341` + `DefaultLimits.cs:77`. Oxu SIFIR. `Domain/SalesPoints/PointsEntry.cs:78` `public const int DefaultDisputeWindowHours = 72;` | Şərh (`:77`) «həqiqi mənbə `system_limits`» deyir — oxunmur. |
| Y-33 | **HƏLƏ REAL** | `OvertimeTrackingUseCase.cs:30-32` `DefaultDailyNormHours = 8m`, `DefaultWeeklyNormHours = 40m`, `DefaultNotifyThresholdHours = 2m` — sinif sabitləri; faylda `ISystemLimits` grep = 0; `:60-62` `?? Default…` | `DefaultNotifyThresholdHours = 2m` ilə `DefaultLimits.cs:54` (`1.00`) ziddiyyəti də qalır. |
| Y-34 | **HƏLƏ REAL** | `ExceptionEngineUseCase.cs` **158 sətir**; yalnız `RaiseAsync` (`:43`), `MarkReviewedAsync` (`:86`), `DismissAsync` (`:112`), `ListInboxAsync` (`:139`). `register_rule`/`RuleOutcome`/`EngineRunReport` grep = 0. `Permission.CanViewExceptions` → yalnız `Permission.cs:71`, `PermissionCatalog.cs:77` | Dörd `EXCEPTION_*` açar ölü; icazəsiz istifadəçi inbox-u oxuya bilər. |
| Y-35 | **HƏLƏ REAL** | `Domain/Auth/PinPolicy.cs:14-18` `Default = new(MaxFailedAttempts: 5, LockoutMinutes: 15, …)`. `SystemLimitKey.PinMaxFailedAttempts`/`PinLockoutMinutes` → yalnız `SystemLimitKey.cs:22,23,295,296` + `DefaultLimits.cs:26,27`. Oxu SIFIR. Eyni vəziyyət `KioskStorePin*` (`SystemLimitKey.cs:256,257`) üçün | Snapshot: `PIN_MAX_FAILED_ATTEMPTS` və `PIN_LOCKOUT_MINUTES` canlı bazada **VAR**. |
| Y-36 | **DÜZƏLİB** | `WebhookRegistryService.cs:58-63` `ListSql` — indi `SELECT id, event_type, target_url, is_active FROM kompasos.webhook_endpoints WHERE event_type=@e AND is_active=TRUE AND tenant_id=@t`; `max_per_minute` sütunu əvəzinə `:51` `const int DefaultMaxPerMinute = 60`; `:98` `src.OpenScopedAsync(tenant.Scope, …)`; `:95-97` tenant yoxdursa boş siyahı + səbəb logu | Sxem snapshot-ı təsdiq edir: `webhook_endpoints` sütunları `target_url` (VAR), `max_per_minute` (YOX). |
| Y-37 | **HƏLƏ REAL** | `App.xaml.cs:667` `services.AddHttpClient();` — TƏNZİMLƏNMƏMİŞ; `:674` `CreateClient("telegram")`, `:681` `CreateClient("webhook")` — adlı klientlər üçün `AddHttpClient("<ad>", c => c.Timeout=…)` qeydiyyatı **YOXDUR** → default 100 s. `AutoUpdateService.cs:116` `_http.GetStreamAsync(update.DownloadUrl, ct)` — per-request timeout yoxdur | Açıq timeout-lar artıb (`DriveApiClient.cs:93`, `DriveScopeFactory.cs:118`, `DriveOAuthFlow.cs:103`, `MTlsVendorLicenseClient.cs:92`), lakin **webhook / telegram / auto-update** yolları örtülmür. |
| Y-38 | **HƏLƏ REAL** | `Notifications/LogBasedOpsNotifiers.cs:26-41` `LogOvertimeNotifier`, `:50-61` `LogReminderSender`, `:70-86` `LogDigestNotifier` — hər üçü yalnız `_log.LogInformation`. `:57` `email={ContactEmail}` PII log-a yazır. `PostgresNotifier`/`EmailFallbackDispatcher`/SMTP grep = 0 | Fayl başlığı özü «Real email/Telegram göndərişi növbəti iterasiyada» deyir. |
| Y-39 | **HƏLƏ REAL** | `MTlsVendorLicenseClient.cs:153-155` `catch (HttpRequestException)` → `Grace, UtcNow.AddMinutes(2), 0`; `:158-161` `catch (TaskCanceledException)` → eyni. grep `EncryptedLicenseStateStore\|ILicenseStateStore` → **0** | Qrasın bitmə həddi yoxdur → sonsuz Grace. |
| Y-40 | **HƏLƏ REAL** | `MTlsVendorLicenseClient.cs:75-78` — `if (string.IsNullOrEmpty(_serverPin)) _log.LogWarning("… pinning söndürülmüş halda işləyir (SPEC bölmə 2 tələbi POZULUB, yalnız dev üçün qəbul edilir)")` və davam edir | Fail-open. Şərh problemi etiraf edir, davranış dəyişməyib. |
| Y-41 | **HƏLƏ REAL** | `DriveApiClient.cs:89` `_options = options ?? new DriveApiOptions();`, `DriveProviderFactory.cs:73` `_apiOptions = apiOptions ?? new DriveApiOptions();`, `DriveScopeFactory.cs:16` `public DriveApiOptions Api { get; init; } = new();`. Bütün layihədə `DriveApiOptions`-a `system_limits`-dən dəyər verən çağırış **YOXDUR** | `DRIVE_REQUEST_TIMEOUT_SECONDS`, `DRIVE_MAX_RETRIES`, `ERP_REQUEST_TIMEOUT_SECONDS`, `ERP_MAX_RETRIES`, `ERP_SYNC_PAGE_SIZE`, `TELEGRAM_REQUEST_TIMEOUT_SECONDS` — hamısı yalnız `SystemLimitKey.cs` + `DefaultLimits.cs`-də. |
| Y-42 | **HƏLƏ REAL** | grep `IUpdateManifestStore` → interfeys + `AutoUpdateService.cs:332` `InMemoryUpdateManifestStore` + `App.xaml.cs:833` (yeganə qeydiyyat). Real mənbə yoxdur | Snapshot: `app_versions` **VAR**, `app_version_tenant_targets` **VAR** — hər ikisi istifadəsizdir. |
| Y-43 | **HƏLƏ REAL** | `TelegramSupportBot.cs:31, 33, 34` — `"telegram_notifications_enabled"`, `"telegram_bot_token"`, `"telegram_chat_id"`; `OneC/HttpOneCConnector.cs:65` — `"one_c_connector_type"`. `IRootControlService` impl-i (`SupabaseRootControlService.cs:115, 183, 211`) məhz `kompasos.system_limits`-ə gedir. Skript: 231 fərqli açar, **kiçik hərfli 0** | `RootControlParameter.cs:102-105` bu açarları kiçik hərflə TƏRİF edir — yəni Root Panel onları yaza bilər, amma defolt bazada mövcud deyil və `:32` `if (!enabled) return null;` heç bir log yazmır. |
| Y-44 | **HƏLƏ REAL** | `OneC/HttpOneCConnector.cs:15-20` (Http), `:29-33` (Com), `:42-46` (File) — üçü də `_log.LogInformation(...)` + `Task.CompletedTask`. grep `SyncSalesPointsAsync` çağıranı → **0** (yalnız interfeys `IOneCConnector.cs:16`); `OneCConnectorSelector` → yalnız `App.xaml.cs:671` (DI) | FAZA 4-ün QİSMƏN düzəlişi qüvvədədir: sükutlu «uğur» yolu yoxdur, funksiya əlçatmazdır. |
| Y-45 | **QİSMƏN** | **Düzəlib (sxem):** `SupabaseErpServerRepository.cs:183-197` `UpsertSql` — indi `password_encrypted` (NOT NULL, INSERT-də `''`), `sync_interval_seconds`, `status`; `password_mask`/`password_updated_at` bütün layihədə yalnız `:34` ŞƏRHİNDƏ qalıb. `SelectColumns` `:95-98` canlı sütunlarla. **Qalır:** `password_encrypted`-ə REAL şifrəli dəyər yazan yol **YOXDUR** (`DO UPDATE` siyahısına qəsdən salınmayıb, `:175-179`), `connector_config_encrypted` heç vaxt yazılmır | «Admin serveri yadda saxlaya bilmir (`42703`)» hissəsi HƏLL OLUNUB; «1C-yə autentifikasiya mümkün deyil» hissəsi QALIR. |
| Y-46 | **DÜZƏLİB** | `SupabaseOpsRepositories.cs:41-55` — `SupabaseCatalogRepository` artıq üç AYRI canlı cədvələ gedir: `kompasos.work_modes`, `kompasos.fine_types`, `kompasos.leave_types` (hər üçü snapshot-da **VAR**); `:83` per-cədvəl `_checkedTables` keşi | `kompasos.catalog_items` yalnız şərhlərdə (`:27`, `:43`) qalıb. |
| Y-47 | **HƏLƏ REAL** | `Persistence/SqliteOfflineBuffer.cs:193-207` `MarkFailedAsync` — `UPDATE pending_operations SET attempt_count=attempt_count+1, last_error=$err` (`:201`). Sxemdə (`:63`) yalnız `attempt_count INTEGER NOT NULL DEFAULT 0`; `next_attempt_at`/backoff sütunu **YOXDUR**. Drain süzgəci `:116` `attempt_count < $maxAttempts` | Qısa kəsilmə audit sətrini «poison»a çevirir. |
| Y-48 | **HƏLƏ REAL** | `SupabaseDbSwitchStores.cs:487-495` `FlushAsync` — yalnız `UPDATE kompasos.offline_buffer SET flush_requested_at = now()`, sonra `PendingCountAsync`. Şərh (`:485-486`) açıq deyir: «sync worker onu görüb prioritet cədvələ keçir». `erp/sync_worker.py` qarşılığı layihədə YOXDUR | Snapshot: `kompasos.offline_buffer` **YOX** → `EnsureTableAsync` (`:507-512`) `NotSupportedException` atır (indi ucadan). |
| Y-49 | **QİSMƏN** | **Düzəlib (10/14):** `scheduled_jobs`, `sales_review_queue`, `shifts`, `dashboard_layouts`, `face_embeddings`, `exception_records`, `points_entries`, `behavior_baselines`, `erp_server_backups` (→ `erp_server_config_backups`, snapshot-da **VAR**), `backup_restore_events` — hamısında «FAZA 6 / T-xx» düzəliş şərhi var, icra olunan SQL-də adları qalmayıb. **Qalır (4/14):** `db_endpoints` (`SupabaseDbSwitchStores.cs:58, 81, 112, 120, 173`), `read_only_flags` (`:338, 364, 391, 406`), `offline_buffer` (`:462, 489`), `payment_reminders_log` (`SupabaseOpsRepositories.cs:1632, 1651`) — dördü də snapshot-da **YOX** | Mexaniki skan (`kompasos.<ad>` non-comment) ilə təsdiqləndi. DB switch, read-only rejim və ödəniş xatırlatmaları hələ də runtime-da sınır. |
| Y-50 | **DÜZƏLİB** | 14 blokun hamısı yenidən yazılıb: `SupabaseTelegramConfigRepository.cs:44-52, 61, 71-73, 78-82` (`bot_token_encrypted`), `SupabaseWave3Repositories.cs:465-467` (`is_urgent`), `SupabaseSupportThrottleRepository` (`locked_until`), `SupabaseFirstRunSetupStores.cs:72` (`must_change_password`, «FAZA 6 / C-18»), `SupabaseStaffingPatternRepository.cs:87` (`weekday`, «C-20»), `SupabasePluginRegistry.cs:48, 67-72, 168` (`kompasos.plugins`) | Mexaniki `INSERT INTO kompasos.X (…)` skanı: canlı sxemdə olmayan **0** sütun (yeganə istisna `announcements.starts_on` — bu FAZA 4-ün siyahısında deyil, bugünkü elan xüsusiyyətinin hələ İCRA EDİLMƏMİŞ miqrasiyasıdır). |
| Y-51 | **DÜZƏLİB** | `SupabasePositionRepository.cs:130-131` — `SelectColumns` şərhi: «`effective_system_role` YOXDUR»; grep `effective_system_role` → yalnız 2 ŞƏRH sətri (`:50`, `:130`), icra olunan SQL-də sıfır | Lead-in nümunəsi ilə uyğundur. |
| Y-52 | **DÜZƏLİB** | `Views/Admin/AdminDashboardView.xaml:59-62` açıq «Y-52» şərhi; `:66` `Visibility="{Binding CanOpenRootControl, Converter={StaticResource BoolToVisibility}}"`; mənbə `AdminDashboardViewModel.cs:74` `CanOpenRootControl`, `:94` `OnPropertyChanged` auth dəyişəndə | `IsEnabled` YOX, `Visibility` istifadə olunur — «boz düymə də səlahiyyət səthini sızdırır» prinsipi tətbiq edilib. |
| Y-53 | **HƏLƏ REAL** | Beş uyğunsuzluğun **hamısı** qalır: **support-inbox** menyu `ShellViewModel.cs:345` `Has(CanContactSupport)` (Root/Ceo/Admin/HrAdmin, `PermissionCatalog.cs:30`) ↔ marşrut `App.xaml.cs:1045` `CanViewTechnicalSupport` (yalnız Root, `:81`) · **documents** menyu `:235` `CanManageEmployees` bloku (Root/Ceo/Admin/HrAdmin, `:42`) ↔ marşrut `:1005` `CanManageEmployeeDocuments` (Root/Ceo, `:41`) · **catalog** menyu `:298-301` WorkModes\|\|FineTypes\|\|LeaveTypes ↔ marşrut `:1021` `CanManageSalesPoints` (Root/Ceo, `:56`) · **dashboard-builder** `ShellViewModel.cs:352` **`if` OLMADAN** ↔ marşrut `:1047` · **analytics** `:359` **`if` OLMADAN** ↔ marşrut `:993` | Menyu qruplaşdırması dəyişib, icazə şərtləri dəyişməyib (kod özü bunu `:212-215` şərhində deyir). |
| Y-54 | **HƏLƏ REAL** | `ShellViewModel.cs:335-339` — `if (Has(CanManageSystemLimits)) { branding; camera-picker; }`; `CanManageSystemLimits` `PermissionCatalog.cs:58` **RootOnly / yalnız Root**. Marşrutlar: `App.xaml.cs:987` `RouteAccessPolicy.RootCeo()` (branding), `:1061` `CanManageDevices` (Root/Ceo, `PermissionCatalog.cs:39`) | CEO hər ikisinə marşrut icazəsi alır, menyuda element görmür → funksiyaya çata bilmir. |
| Y-55 | **HƏLƏ REAL** | `ShellViewModel.cs:225-364` — `RefreshNavItems`-də `"admin"` route-u üçün `NavItem` **YOXDUR** (grep `"admin"` faylda 0). `AppSidebar.xaml`-də home/admin düyməsi yoxdur; `AppHeader.xaml:37-42` loqo sadəcə `Image`, klik idarəedicisi yoxdur | Dashboard-a qayıtmaq üçün yeganə yol çıxıb yenidən daxil olmaqdır. |
| Y-56 | **HƏLƏ REAL** | `Views/Shared/ReasonInputWindow.xaml:9` `WindowStyle="None"`; `.xaml.cs:20` `Title = title;` — görünməyən `Window.Title`-a yazılır; `.xaml:28` başlıq TextBlock-u sabit `"Səbəb daxil edin"`, `:38` `HintAssist.Hint="Səbəb"` sabit | İstifadə sayı **25 → 29** artıb (grep `ReasonInputWindow.Prompt`). |
| Y-57 | **HƏLƏ REAL** | `ReasonInputWindow.xaml:34-41` — `<TextBox x:Name="ReasonBox" … AcceptsReturn="True" …>` (maskasız, `PasswordBox` DEYİL); yeganə validasiya `.xaml.cs:32` `Text.Trim().Length >= _minLength`. Çağıranlar: `UserManagementViewModel.cs:133` (yeni PIN), `:158` (müvəqqəti şifrə) | Rəqəm/mürəkkəblik yoxlaması yoxdur; PIN-ə hərf yazmaq mümkündür. |
| Y-58 | **HƏLƏ REAL** | 12 nöqtənin hamısı qalır: `Catalog/CatalogManagementView.xaml:61, 213, 379`; `Campaigns/CampaignPeriodsView.xaml:48`; `Dashboard/DashboardBuilderView.xaml:35, 43, 53`; `Attendance/DailyAttendanceSheetView.xaml:179, 190, 201, 213`; `DbSwitch/DbSwitchView.xaml:153`; `Admin/AdminDashboardView.xaml:78` (`IsEnabled="{Binding CanStartKiosk}"`) | Y-52 həmin faylda `Visibility`-yə keçib, qalan 12 nöqtə hələ `IsEnabled`-dır → CLAUDE.md «even in a disabled state» qaydası pozulur. |
| Y-59 | **DÜZƏLİB** | `Developer/DeveloperConsoleViewModel.cs:76-91` — `HasPermissionAsync` indi `try`/`catch (Exception)` içindədir, xəta `StatusMessage`-ə yazılır və `return` olunur; `Views/Developer/DeveloperConsoleView.xaml.cs:12` `Loaded += (_, _) => _ = vm.LoadAsync();` (açıq şərh: «Gizli `async void` YOX») | Çökmə vektoru bağlanıb. |
| Y-60 | **HƏLƏ REAL** | `ViewModels/RecoveryViewModel.cs:73-78` `OpenLogsFolder` — `if (Directory.Exists(dir)) Process.Start(...)`, `else` YOXDUR; `:81-86` `OpenConfigFolder` eyni. Fayl hələ **97 sətir**; bağlantı parametrlərini REDAKTƏ etmək yolu yoxdur | Yalnız `OpenSchemaSnapshot` (`:89-96`) `else` ilə səbəb yazır. |
| Y-61 | **DÜZƏLİB** | `Controls/HaulixShell/AppHeader.xaml:238-240` `<Button x:Name="NotificationsButton" … Click="NotificationsButton_Click">`; `:248` `<hx:CountBadge x:Name="UnreadPill">`; `:268-305` `NotificationsPopup` + `NotificationsList`; `.xaml.cs:52-54, 328-331, 381-383` `UnreadCount` DependencyProperty. Port: `Core/Interfaces/INotificationInbox.cs`, impl `Infrastructure/Database/SupabaseNotificationInbox.cs`, DI `App.xaml.cs` | Sabit `Count="0"` aradan qalxıb. |
| Y-62 | **HƏLƏ REAL** | grep `RecordCorrectionAsync` → yalnız `ExportPreflightUseCase.cs:55` (təyinat); `ListCorrectionsAsync` → yalnız `:173`. Çağıran SIFIR. `CanManageExportCorrections` → yalnız `Permission.cs:39`, `PermissionCatalog.cs:45` (UI qarşılığı yoxdur) | Export düzəliş axını hələ əlçatmazdır. |
| Y-63 | **HƏLƏ REAL** | `MasterLicensePanelHostWindow` → yalnız `App.xaml.cs:881` (`AddTransient`) + öz `.xaml.cs:14`. `nav.Register("master…")` grep = **0**, `ShellViewModel`-də menyu elementi YOX, `GetRequiredService<MasterLicensePanelHostWindow>()` çağıranı YOX. `MasterLicensePanelUseCase.ExecuteKillSwitchAsync` (`:183`) çağıranı SIFIR | Wave 5 Master License Panel-in 5 ekranı hələ də açıla bilmir. |
| Y-64 | **HƏLƏ REAL** | `LoginViewModel.cs:274-292` `RouteAfterLogin` — admin-tier `_ => "admin"` (`:289`); marşrut `App.xaml.cs:990-991` `AnyOf(CanViewSystemHealth, CanViewEmployeeReports)`. `NavigationService.cs:75-90` — icazə yoxdursa `SetCurrent` çağırılmır, yalnız `return` | Yüngül yaxşılaşma: `:81` `_snackbar?.Enqueue(check.Reason)` indi səbəb göstərir. Əsas nəticə dəyişməyib: `CurrentView` LoginView qalır, sidebar isə açıqdır. |
| Y-65 | **QİSMƏN** | **Düzəlib:** guard-sız `LoadAsync` gövdəsi **2 → 0** (`AdminDashboardViewModel.cs:120-142` indi `try/catch` + bölmə-səviyyəli `LoadDbHealthAsync`/`LoadEmployeeCountAsync`; `DeveloperConsoleViewModel` — bax Y-59). Skript: `Loaded += async` bağlı 42 ViewModel-in **heç birində** guard-sız `LoadAsync` gövdəsi qalmayıb. **Qalır:** (a) `Loaded += async (_, _) => await vm.LoadAsync();` naxışı **42 faylda** (FAZA 4-də 40) — hamısı kompilyator-generasiyalı `async void`, `App.xaml.cs:81` isə hələ `args.Handled = false;`; (b) `_loaded` bayrağı **0 faylda** → hər re-attach-də təkrar DB sorğusu; (c) `SectionResult`/`SectionFailure` grep = 1 (yalnız `AdminDashboardViewModel`-in daxili naxışı, ümumi mexanizm yoxdur) | Çökmə riski xeyli azalıb, təkrar-sorğu və `async void` səthi qalır. |

---

## HƏLƏ REAL OLANLARIN PAKET ÜZRƏ QRUPLAŞMASI

Sıra `phase4-consolidated.md` §5 tövsiyəsinə uyğundur. **Paket 7** §5-də yoxdur —
inteqrasiya/vendor tapıntıları §5-in altı paketinin heç birinə düşmədiyi üçün ayrıca
qruplaşdırılıb.

### Paket 1 — Sxem və data bütövlüyü (4 tapıntı)

| # | Kateqoriya | Həcm |
|---|---|---|
| Y-45 | QİSMƏN (yalnız parol saxlama qalır) | M |
| Y-47 | HƏLƏ REAL | M |
| Y-48 | HƏLƏ REAL | L |
| Y-49 | QİSMƏN (14 cədvəldən 4-ü qalır) | XL |

**Həcm cəmi:** S×0 · M×2 · L×1 · XL×1
**Qeyd:** FAZA 4-ün ən böyük paketi idi (10 tapıntı) — indi 6-sı tam bağlanıb.
Qalan dörd cədvəl (`db_endpoints`, `read_only_flags`, `offline_buffer`,
`payment_reminders_log`) hamısı **DB switch + ödəniş xatırlatması** axınındadır,
yəni tək DDL miqrasiyası ilə birlikdə həll olunur.

### Paket 2 — Çökmə və donma (9 tapıntı)

| # | Kateqoriya | Həcm |
|---|---|---|
| Y-12 | HƏLƏ REAL (K-09 hissəsi düzəlib, yarış qalır) | M |
| Y-15 | HƏLƏ REAL (**pisləşib**: 85→89 çağırış) | XL |
| Y-16 | HƏLƏ REAL | L |
| Y-17 | HƏLƏ REAL | S |
| Y-18 | HƏLƏ REAL (12 nöqtə) | M |
| Y-19 | HƏLƏ REAL | M |
| Y-20 | HƏLƏ REAL | L |
| Y-21 | HƏLƏ REAL | M |
| Y-65 | QİSMƏN (çökmə vektoru bağlanıb) | L |

**Həcm cəmi:** S×1 · M×4 · L×3 · XL×1
**Qeyd:** Y-13, Y-14, Y-59 bu paketdən çıxdı. **Y-15 tək başına paketin ən böyük
riskidir və vəziyyəti pisləşib** — hər yeni repo öz hovuzunu əlavə edir.

### Paket 3 — Anti-fraud / RBAC / təhlükəsizlik (14 tapıntı)

| # | Kateqoriya | Həcm |
|---|---|---|
| Y-01 | HƏLƏ REAL | M |
| Y-02 | HƏLƏ REAL | M |
| Y-03 | HƏLƏ REAL | M |
| Y-04 | HƏLƏ REAL | M |
| Y-05 | HƏLƏ REAL | L |
| Y-06 | HƏLƏ REAL | L |
| Y-07 | HƏLƏ REAL | M |
| Y-08 | HƏLƏ REAL | M |
| Y-09 | HƏLƏ REAL | S |
| Y-10 | HƏLƏ REAL | XL |
| Y-11 | HƏLƏ REAL | L |
| Y-31 | HƏLƏ REAL (runtime icazə qapısı + manual UI) | L |
| Y-57 | HƏLƏ REAL | S |
| Y-58 | HƏLƏ REAL (12 nöqtə) | M |

**Həcm cəmi:** S×2 · M×7 · L×4 · XL×1
**Qeyd:** Bu paketdən **heç nə düzəlməyib**. K-05 (SEC-001 dörd qaydası) və K-06 (audit)
düzəlişləri Y-02/Y-03/Y-09-a toxunmayıb — üçü də `PermissionGuard`/`SupabasePermissionService`
daxilində, düzəlmiş kodun yanındadır.

### Paket 4 — Vaxt və pul (8 tapıntı)

| # | Kateqoriya | Həcm |
|---|---|---|
| Y-22 | HƏLƏ REAL | S |
| Y-23 | HƏLƏ REAL | S |
| Y-24 | HƏLƏ REAL | L |
| Y-25 | HƏLƏ REAL | L |
| Y-26 | HƏLƏ REAL | L |
| Y-27 | HƏLƏ REAL | L |
| Y-29 | HƏLƏ REAL | M |
| Y-30 | HƏLƏ REAL | L |

**Həcm cəmi:** S×2 · M×1 · L×5 · XL×0
**Qeyd:** Bu paketdən də **heç nə düzəlməyib**. Y-22 (30 saniyəlik güzəşt) ən ucuzdur
və kod-vs-DB-trigger uyğunsuzluğunu bağlayır.

### Paket 5 — Ölü root parametrləri (6 tapıntı)

| # | Kateqoriya | Həcm |
|---|---|---|
| Y-32 | HƏLƏ REAL | S |
| Y-33 | HƏLƏ REAL | M |
| Y-34 | HƏLƏ REAL | XL |
| Y-35 | HƏLƏ REAL | S |
| Y-41 | HƏLƏ REAL | M |
| Y-43 | HƏLƏ REAL | S |

**Həcm cəmi:** S×3 · M×2 · L×0 · XL×1
**Qeyd:** Hamısı K-21-in (198 ölü açar) törəməsidir. Y-43 xüsusi haldır — problem
«oxunmur» deyil, **açar adının böyük/kiçik hərf uyğunsuzluğudur** və S həcmlidir.

### Paket 6 — Əlçatmaz funksiyalar və naviqasiya (9 tapıntı)

| # | Kateqoriya | Həcm |
|---|---|---|
| Y-28 | QİSMƏN (işçi sorğusu qoşulub, HR təsdiqi + accrual qalır) | XL |
| Y-53 | HƏLƏ REAL (5 uyğunsuzluq) | M |
| Y-54 | HƏLƏ REAL | S |
| Y-55 | HƏLƏ REAL | S |
| Y-56 | HƏLƏ REAL (29 çağırış yeri) | S |
| Y-60 | HƏLƏ REAL | M |
| Y-62 | HƏLƏ REAL | L |
| Y-63 | HƏLƏ REAL | L |
| Y-64 | HƏLƏ REAL | S |

**Həcm cəmi:** S×4 · M×2 · L×2 · XL×1
**Qeyd:** Y-52 və Y-61 bu paketdən çıxdı. Y-53/Y-54/Y-55/Y-64-ün dördü də
`ShellViewModel.RefreshNavItems` ↔ `App.xaml.cs` route qeydiyyatı cütünə toxunur —
**bir iş kimi götürülməlidir**, ayrı-ayrı yox.

### Paket 7 — İnteqrasiya və vendor səthi (6 tapıntı, §5-də yoxdur)

| # | Kateqoriya | Həcm |
|---|---|---|
| Y-37 | HƏLƏ REAL | M |
| Y-38 | HƏLƏ REAL | L |
| Y-39 | HƏLƏ REAL | M |
| Y-40 | HƏLƏ REAL | S |
| Y-42 | HƏLƏ REAL | L |
| Y-44 | HƏLƏ REAL | XL |

**Həcm cəmi:** S×1 · M×2 · L×2 · XL×1
**Qeyd:** Y-36 və Y-45-in sxem hissəsi düzələndən sonra bu paket «sxem» deyil,
«funksionallıq» paketinə çevrilib: cədvəllər hazırdır, kod hələ yazılmayıb.

---

## ÜMUMİ HƏCM

| Paket | S | M | L | XL | Tapıntı |
|---|---|---|---|---|---|
| 1 — Sxem/data | 0 | 2 | 1 | 1 | 4 |
| 2 — Çökmə/donma | 1 | 4 | 3 | 1 | 9 |
| 3 — Anti-fraud/RBAC | 2 | 7 | 4 | 1 | 14 |
| 4 — Vaxt/pul | 2 | 1 | 5 | 0 | 8 |
| 5 — Ölü root parametrləri | 3 | 2 | 0 | 1 | 6 |
| 6 — Əlçatmaz funksiyalar | 4 | 2 | 2 | 1 | 9 |
| 7 — İnteqrasiya/vendor | 1 | 2 | 2 | 1 | 6 |
| **CƏMİ** | **13** | **20** | **17** | **6** | **56** |

> 56 = 52 HƏLƏ REAL + 4 QİSMƏN. DÜZƏLİB olan 9 tapıntı paketlərə daxil edilməyib.

---

## AGENT MARŞRUTLAŞDIRMASI ÜÇÜN QEYDLƏR

- **Paket 3 və 4-ə heç kim toxunmayıb** — 22 tapıntının hamısı canlıdır. Bunlar
  CLAUDE.md-nin qırmızı xətlərinə (vəzifə ayrılığı, VERIFIED vaxt üzərində cərimə,
  immutable audit) birbaşa dəyir və prioritetdə birinci olmalıdır.
- **Y-15 aktiv şəkildə pisləşir.** Yeni repo əlavə edən hər agent tapşırığı bu sayı
  artırır. Mərkəzi `NpgsqlDataSource` singleton-u tətbiq edilməyincə hər yeni port
  problemi böyüdür.
- **Y-53/Y-54/Y-55/Y-64 bir iş kimi verilməlidir** — dördü də eyni iki faylın
  (`ShellViewModel.cs` ↔ `App.xaml.cs` route reyestri) sinxronlaşdırılmasıdır;
  ayrı-ayrı tapşırıq kimi verilsə bir-birini üstələyəcək.
- **Y-49-un qalan dörd cədvəli tək DDL miqrasiyasıdır** — kod tərəfi (SQL, tenant filtri,
  fail-closed guard-lar) artıq yazılıb və düzgündür; yalnız cədvəllər yoxdur.
- **Y-43 ən ucuz «real təsir» düzəlişidir** (S): dörd açar adını böyük hərfə çevirmək
  Telegram inteqrasiyasını və 1C konnektor seçimini canlandırır.
