# RECONCILIATION_REPORT — Python ↔ C# Mexaniki Uyğunluq Auditi

**Auditor:** Senior Migration Auditor (mexaniki müqayisə, spec/docs OXUMADAN)
**Mənbələr:**
- Python: `C:\Users\Drakula\Desktop\KompasOS\src\`
- C#:     `C:\Users\Drakula\Desktop\kompasos c#\src\`

**Metod:** Yalnız kod bazlı müqayisə. Fix edilmir — yalnız raport.

---

## FAZA 1 — Fayl siyahısı və cross-reference

**Rəqəmlər:**
- Python: **411** `.py` fayl (`__pycache__` xaric)
- C#: **418** `.cs` fayl (`obj/`, `bin/` xaric; XAML kod-arxası daxil)
- Python `src/` daxilindəki `__init__.py` sayı: 25 (paket markerləri — C#-də ekvivalenti yoxdur, təbii boşluq)

C# faylların strukturu Python-la HƏRFƏN uyğun deyil: `KompasOS.Core` + `KompasOS.Infrastructure` + `KompasOS.UI` üç layihəyə bölünür və "use_cases → UseCases", "entities → Domain/{Aggregate}", "controllers + screens + widgets → ViewModels + Views" kimi yenidən qruplaşdırılıb. Ona görə cədvəl **AGGREGATE ƏSASINDA** verilir (fayla-fayl deyil — o, minlərlə sətir olardı və vahid qeydiyyat mənasız olardı).

### Cədvəl A — Application/UseCases (Python `application/use_cases/*.py` → C# `KompasOS.Core/UseCases/`)

| Python fayl | C# qarşılığı | Status |
|---|---|---|
| announcements.py | AnnouncementUseCase.cs | ✅ |
| annual_leave.py | AnnualLeaveUseCase.cs | ✅ |
| attrition_risk.py | AttritionRiskUseCase.cs | ✅ |
| audit_query.py | AuditQueryUseCase.cs | ✅ |
| authentication.py | **QISMƏN** — `PinAuthUseCase.cs` (yalnız PIN yolu); **`AdminLoginUseCase` (username+password) YOXDUR**, `SessionManagementUseCase` YOXDUR, `CredentialResetUseCase` YOXDUR | 🔴 |
| backup_access.py | BackupAccessUseCase.cs | ✅ |
| behavior_baseline.py | BehaviorBaselineUseCase.cs | ✅ |
| break_glass.py | BreakGlassUseCase.cs | ✅ |
| bulk_operations.py | BulkOperationsUseCase.cs (Application/Employees/) | ✅ |
| campaign_periods.py | CampaignPeriodsUseCase.cs | ✅ |
| catalog_management.py | CatalogManagementUseCase.cs | ✅ |
| daily_attendance.py | **YOXDUR** — MorningCheckInUseCase.cs, AttendanceApprovalUseCase.cs, AttendanceReportUseCase.cs yalnız qonşu funksiyalardır; `DailyAttendanceSheetUseCase` (open_sheet/annotate/confirm/reopen/pending_sheets/save_draft_note) mexaniki qarşılığı yoxdur | ❌ |
| dashboard_layout.py | DashboardLayoutUseCase.cs | ✅ |
| db_switch.py | DbSwitchUseCase.cs (Application/Infrastructure/) | ✅ |
| developer_console.py | DeveloperConsoleUseCase.cs | ✅ |
| device_registry.py | DeviceRegistrationUseCase.cs | ✅ |
| document_compliance.py | DocumentComplianceUseCase.cs | ✅ |
| dual_control_guard.py | **YOXDUR** — deadlock-guard use case ayrıca sinif kimi tapılmadı | ❌ |
| employee_documents.py | EmployeeDocumentsUseCase.cs | ✅ |
| employee_profile.py | EmployeeProfileUseCase.cs | ✅ |
| employee_transfer.py | EmployeeTransferUseCase.cs | ✅ |
| erp_connection.py | ErpConnectionUseCase.cs (Application/Erp/) | ✅ |
| exception_engine.py | ExceptionEngineUseCase.cs | ✅ |
| executive_digest.py | ExecutiveDigestUseCase.cs | ✅ |
| export_preflight.py | ExportPreflightUseCase.cs | ✅ |
| face_control.py | FaceControlUseCase.cs | ✅ |
| face_duplicates.py | FaceDuplicatesUseCase.cs | ✅ |
| field_reports.py | FieldReportUseCase.cs | ✅ |
| fine_management.py | FineManagementUseCase.cs (+FineIssuance/Calculation) | ✅ |
| fine_review.py | FineReviewUseCase.cs | ✅ |
| first_run_setup.py | FirstRunSetupUseCase.cs (Application/Onboarding/) | ✅ (kod var, amma AUTO-ROUTE qoşulmayıb — bax Faza 3) |
| job_runner.py | JobRunnerUseCase.cs | ✅ |
| labor_compliance.py | LaborComplianceUseCase.cs | ✅ |
| leave_verification.py | LeaveVerificationUseCase.cs | ✅ |
| license_status.py | LicenseStatusUseCase.cs | ✅ |
| morning_check_in.py | MorningCheckInUseCase.cs | ✅ |
| multi_store_benchmark.py | MultiStoreBenchmarkUseCase.cs | ✅ |
| offboarding_checklist.py | OffboardingChecklistUseCase.cs | ✅ |
| open_shift_market.py | OpenShiftMarketUseCase.cs | ✅ |
| overtime_tracking.py | OvertimeTrackingUseCase.cs | ✅ |
| pair_correlation.py | PairCorrelationUseCase.cs | ✅ |
| payment_reminders.py | PaymentRemindersUseCase.cs | ✅ |
| performance_reviews.py | PerformanceReviewsUseCase.cs | ✅ |
| permission_guards.py | **QISMƏN** — `PermissionRequestUseCase`, `PermissionApprovalUseCase`, `PermissionGuard.cs`; Python-un Hierarchy/Self-Escalation Guard use-case-lərinin bütöv paketi tapılmadı | 🔴 |
| plugin_management.py | PluginManagementUseCase.cs (Application/Plugins/) | ✅ |
| pos_threshold.py | PosThresholdUseCase.cs | ✅ |
| position_management.py | PositionManagementUseCase.cs | ✅ |
| reporting.py | ReportingUseCase.cs | ✅ |
| root_control.py | **YOXDUR** — `IRootControlService`/`SupabaseRootControlService` var (service qatı), Python-un `RootControlUseCase`-i UseCase kimi ayrıca yoxdur | 🔴 |
| root_limits.py | **YOXDUR** — `SystemLimitsAttritionRisk*Limits`/`SystemLimitsJobRunnerLimits` və s. AYRI-AYRI kiçik siniflərə səpələnib; Python-dakı vahid `fallback_int`/`limit_int` köməkçiləri yoxdur | 🔴 |
| sales_points.py | SalesPointsUseCase.cs | ✅ |
| sales_review_queue.py | SalesReviewQueueUseCase.cs | ✅ |
| shift_handoff.py | **YOXDUR** ayrı UseCase kimi (aqreqat `ShiftHandoffNote.cs` mövcuddur, use-case tapılmadı) | ❌ |
| shift_scheduling.py | ShiftUseCase.cs (birləşdirilmiş) | 🔴 |
| staffing_pattern.py | StaffingPatternUseCase.cs | ✅ |
| support_chat.py | SupportChatUseCase.cs | ✅ |
| sync_conflicts.py | SyncConflictsUseCase.cs | ✅ |
| task_workflow.py | TaskWorkflowUseCase.cs | ✅ |
| telegram_config.py | TelegramConfigUseCase.cs (Application/Notifications/) | ✅ |
| tenant_branding.py | TenantBrandingUseCase.cs | ✅ |
| user_management.py | UserManagementUseCase.cs | ✅ |
| webhook_registry.py | WebhookRegistryUseCase.cs (Application/Webhooks/) | ✅ |
| whats_new.py | WhatsNewUseCase.cs | ✅ |

**Application/UseCases xülasə:** 63 Python UseCase faylı → ~52 birbaşa qarşılıq + 6 qismən + 5 yox.

### Cədvəl B — Domain (Python `domain/` → C# `KompasOS.Core/Domain/`)

| Python fayl | C# qarşılığı | Status |
|---|---|---|
| domain/entities/announcement.py | Domain/Announcements/Announcement.cs | ✅ |
| domain/entities/annual_leave.py | Domain/AnnualLeave/AnnualLeaveRequest.cs | ✅ |
| domain/entities/appeal.py | Domain/Fines/Appeal.cs | ✅ |
| domain/entities/attendance_record.py | Domain/Attendance/AttendanceRecord.cs | ✅ |
| domain/entities/attendance_sheet.py | Domain/Attendance/AttendanceSheet.cs, DailyAttendance.cs | ✅ |
| domain/entities/auth_session.py | Domain/Auth/AuthSession.cs | ✅ |
| domain/entities/base.py | Domain/AggregateRoot.cs | ✅ |
| domain/entities/break_glass.py | Domain/BreakGlass/BreakGlass.cs | ✅ |
| domain/entities/employee.py | Domain/Employees/Employee.cs | 🔴 (bax Faza 3) |
| domain/entities/employee_document.py | Domain/Employees/EmployeeDocument.cs | ✅ |
| domain/entities/employee_transfer.py | Domain/Employees/EmployeeTransferRequest.cs | ✅ |
| domain/entities/exception_record.py | Domain/Exceptions/ExceptionRecord.cs | ✅ |
| domain/entities/field_report.py | Domain/FieldReports/FieldReport.cs | ✅ |
| domain/entities/fine.py | Domain/Fines/Fine.cs | ✅ |
| domain/entities/leave_request.py | Domain/Leaves/LeaveRequest.cs | ✅ |
| domain/entities/offboarding_checklist.py | Domain/Offboarding/OffboardingChecklist.cs | ✅ |
| domain/entities/open_shift.py | Domain/OpenShifts/OpenShiftPosting.cs | ✅ |
| domain/entities/performance_review.py | Domain/Performance/PerformanceReview.cs | ✅ |
| domain/entities/pos_threshold.py | Domain/PosThresholds/PosPermissionThreshold.cs | ✅ |
| domain/entities/position.py | Domain/Employees/Position.cs | ✅ |
| domain/entities/registered_device.py | Domain/Devices/RegisteredDevice.cs | ✅ |
| domain/entities/sales_points.py | Domain/SalesPoints/PointsEntry.cs | ✅ |
| domain/entities/shift.py | Domain/Shifts/ShiftAssignment.cs | ✅ |
| domain/entities/shift_handoff.py | Domain/ShiftHandoff/ShiftHandoffNote.cs | ✅ |
| domain/entities/task.py | Domain/Tasks/TaskItem.cs | ✅ |
| domain/value_objects/authorization.py | Domain/Auth/{SystemRole,HardlockLevel,Permission,...}.cs (bölünmüş) | 🔴 (bax Faza 3 — hardlock ədədləri fərqli) |
| domain/value_objects/credentials.py | *(inline string-lərə yayılıb)* | ❌ (VO yoxdur) |
| domain/value_objects/identifiers.py | *(Guid işlədilir — VO YOXDUR)* | ❌ (Python `TenantId`, `EmployeeId`, `StoreId`... hamısı `Guid`-ə düşür) |
| domain/value_objects/machine_identity.py | *(yoxdur)* | ❌ (Python `MachineIdentityHash` konsepti C#-də tapılmadı) |
| domain/value_objects/money.py | Domain/ValueObjects/Money.cs | ✅ |
| domain/value_objects/pin_throttle.py | *(yoxdur)* | ❌ (terminal-səviyyəli PIN throttle konsepti C#-də tapılmadı) |
| domain/value_objects/time_integrity.py | Domain/Auth/TimeTrustLevel (inline) | 🔴 |
| domain/policies.py | Domain/Policies/DefaultLimits.cs, ISystemLimits.cs, SystemLimitKey.cs | ✅ |
| domain/annual_leave_rules.py | *(inline AnnualLeaveRequest içində)* | 🔴 |
| domain/attrition_rules.py | *(inline)* | 🔴 |
| domain/document_rules.py | Domain/Compliance/DocumentRuleEvaluator.cs | ✅ |
| domain/exception_rules.py | *(inline)* | 🔴 |
| domain/export_validation.py | Domain/Exports/ExportPreflightRule.cs | ✅ |
| domain/labor_rules.py | Domain/Compliance/LaborComplianceRule.cs | ✅ |
| domain/work_norm.py | *(yoxdur ayrıca)* | 🔴 |

**Domain xülasə:** 40+ Python domain faylı → ~28 birbaşa qarşılıq. Ən böyük struktur boşluqlar: **strongly-typed VO-ların (`TenantId`, `EmployeeId`, `StoreId`, `MachineIdentityHash`) `Guid`-ə yuvarlaqlaşdırılması** — bu, tip-səviyyəli tenant izolasiyası zəmanətini itirir.

### Cədvəl C — Infrastructure (Python `infrastructure/` → C# `KompasOS.Infrastructure/`)

| Python fayl | C# qarşılığı | Status |
|---|---|---|
| infrastructure/backup/service.py | *(BackupAccessUseCase-ə birbaşa bağlı, ayrı service yoxdur)* | 🔴 |
| infrastructure/config/connection_file.py | Security/ConfigManager.cs | ✅ (adı fərqli, funksional ekvivalent) |
| infrastructure/config/device_identity.py | *(yoxdur)* | ❌ |
| infrastructure/config/limits.py | *(inline SystemLimits*Limits siniflərinə səpələnib)* | 🔴 |
| infrastructure/erp/* (11 fayl) | Infrastructure/Integrations/OneC/{HttpOneCConnector, ErpConnectionTesters}.cs | 🔴 (com_connector, file_exchange_connector, sync_worker, matching, servers, sales, health, system_health — bunların hər biri ayrıca sinif kimi yoxdur) |
| infrastructure/kiosk/camera.py | Infrastructure/Camera/WindowsCameraDeviceEnumerator.cs + FaceControl/CameraManager.cs | 🔴 |
| infrastructure/kiosk/watchdog.py | *(yoxdur)* | ❌ |
| infrastructure/licensing/* (6 fayl) | Infrastructure/Vendor/{MTlsVendorLicenseClient, SupabaseVendorSubscriptionRepository, ...}.cs | 🔴 |
| infrastructure/notifications/* (4 fayl) | Infrastructure/Notifications/LogBasedOpsNotifiers.cs + Integrations/TelegramSupportBot.cs | 🔴 (crash_reporter, email, notifier — ayrı-ayrı yoxdur) |
| infrastructure/offline/{backlog,buffer,sync}.py | *(yoxdur)* | ❌ (OFFLINE BUFFER TAM YOXDUR — CLAUDE.md-nin əsas tələbi) |
| infrastructure/persistence/* (~50 repo) | Infrastructure/Database/Supabase*.cs (~30 real + ~30 InMemory) | 🔴 (bir çox Python repo InMemory olaraq qalıb) |
| infrastructure/plugins/{contracts,sandbox,signature}.py | *(yoxdur)* | ❌ (plugin sandbox+signature verification tam yoxdur) |
| infrastructure/realtime/{channel,supabase_transport}.py | *(yoxdur)* | ❌ (Supabase realtime channel abunəçiliyi yoxdur) |
| infrastructure/reporting/excel.py | Database/ClosedXmlReportExporter.cs | ✅ |
| infrastructure/security/encryption.py | Security/SecretCipher.cs | ✅ |
| infrastructure/security/face_matcher.py | FaceControl/FaceVerificationService.cs | ✅ |
| infrastructure/security/hashing.py | Security/Argon2PinHasher.cs | 🔴 (Python `HashingService` daha genişdir: `hash_password`, `hash_pin`, `evaluate_pin_attempt`, `generate_temporary_password`, `needs_pepper_rehash` — C# yalnız `IPinHasher.Verify/Hash`) |
| infrastructure/storage/* (7 fayl — Google Drive) | *(yoxdur)* | ❌ (Google Drive inteqrasiyası tam yoxdur) |
| infrastructure/timekeeping/{clock,ntp,server_time}.py | Database/SystemClock.cs | 🔴 (NTP drift yoxlaması, server vaxtı use-case-ləri yoxdur) |
| infrastructure/updates/* (4 fayl) | Infrastructure/Updates/AutoUpdateService.cs | 🔴 (catalog, publisher, verification ayrı yoxdur) |

**Infrastructure xülasə:** ~80 Python fayl → ~40 C# fayl. **Kritik boşluqlar: offline buffer, realtime, Google Drive, plugin sandbox, NTP.**

### Cədvəl D — Presentation (Python `presentation/` → C# `KompasOS.UI/`)

Python `screens/` (32 fayl) + `controllers/` (60+ fayl) + `widgets/` (23 fayl) + `shell/` (5 fayl) + `theme/` (5 fayl) + `i18n/` (4 fayl).
C# `Views/` (~60 XAML+cs) + `ViewModels/` (~46) + `Controls/` (Bento, Haulix, LiquidGlass) + `Services/` (~10).

Python kontrollerlərinin əksəriyyəti C#-də ViewModel-ə birləşib (adətən 1:1 ekvivalent — `AuthController` yoxdur — `LoginViewModel`-də inline).

| Python | C# |
|---|---|
| presentation/app.py (6649 sətir) | UI/App.xaml.cs (1193 sətir) — bax Faza 3 |
| presentation/composition.py | *(App.xaml.cs-in daxilində DI qeydiyyatları — ayrı `ApplicationContext` yoxdur)* |
| presentation/navigation.py | Services/NavigationService.cs (nazik — role-based `NavigationRegistry` konsepti yoxdur) |
| presentation/shell/admin_shell.py | *(yoxdur birbaşa qarşılıq)* — `MainWindow`-un ContentControl-u kimi görünür, `AdminShell` class ayrıca yoxdur |
| presentation/shell/kiosk.py | *(ayrı Window YOXDUR)* — `KioskMainView` UserControl kimi normal Window-a yerləşdirilir |
| presentation/shell/menu.py | *(yoxdur)* — nav registry yoxdur, `App.xaml.cs`-də sadə string-key sətirlər |
| presentation/shell/window.py, native_chrome.py | *(yoxdur)* — Frameless özəl chrome yoxdur |
| presentation/screens/group_a_entry.py (Splash+Login+Wizard+Fatal+ConnSettings) | LoginView.xaml, SplashWindow.xaml, FirstRunSetupWizard.xaml (bir neçə View-a bölünüb) |
| presentation/screens/group_a_kiosk.py (PinPad+KioskHome+Onboarding) | KioskMainView.xaml (birləşmiş) |
| presentation/screens/group_b..group_i.py | Views/{Users, Documents, Fines, Overtime, ...}/*.xaml |
| presentation/widgets/{sidebar, page_header, forms, ...} | Controls/{HaulixShell/AppSidebar, AppHeader, LiquidGlass/*, BentoGrid/*} |
| presentation/theme/{manager, tokens, qss, fonts, transition} | Services/ThemeService.cs, Infrastructure/Preferences/{FileThemeSettingsStore, ThemeMode} |
| presentation/i18n/{catalog_az, translator, text} | *(yoxdur)* — bütün az mətnlər hardcoded XAML-də |
| presentation/plugin_surface.py | *(yoxdur)* |
| presentation/preview_data.py, preview_screens.py | *(yoxdur)* — dizayn-vaxtı preview data yox |
| presentation/stall_monitor.py, background_task.py | Services/PerformanceMonitor.cs (fərqli konsept, bax `LiquidGlassRuntime.PerformanceMonitor`) |
| presentation/controllers/session_guard.py | *(yoxdur)* — sessiya müddəti idarəsi yoxdur |
| presentation/controllers/recovery_console.py | RecoveryViewModel.cs (Views/Recovery/RecoveryView.xaml.cs) |
| presentation/controllers/screen_data.py | *(yoxdur)* — prefetch/binder konsepti yoxdur |

**Presentation xülasə:** Python 130+ presentation fayl → C# 100+ fayl. **Kritik strukturlar itib: `AdminShell`, `KioskWindow` (frameless), `NavigationRegistry` (role-based visibility), i18n, session guard, screen data binder.**

### Cədvəl E — Shared (Python `shared/` → müxtəlif yerlərə səpələnib)

| Python | C# |
|---|---|
| shared/di_container.py | App.xaml.cs (Microsoft.Extensions.Hosting) |
| shared/event_bus.py | Infrastructure/Database/InProcessDomainEventDispatcher.cs (fərqli konsept) |
| shared/exceptions.py | *(inline throw new InvalidOperationException)* — mərkəzi `KompasOSError` iyerarxiyası YOXDUR |
| shared/logger.py | Serilog qurulur App.xaml.cs-də |
| shared/runtime.py | *(yoxdur)* |
| shared/saga_orchestrator.py, saga_policies.py | *(yoxdur)* — SAGA orchestration TAM yoxdur |
| shared/security_events.py | *(yoxdur)* — `FailSoftSecurityEventRecorder` yoxdur, `SecurityEventRepository` port yoxdur |
| shared/text.py, installation.py, data_paths.py | *(inline)* |

### Cədvəl F — Developer Panel (Python `developer_panel/` → yoxdur)

| Python | C# |
|---|---|
| developer_panel/console.py | ViewModels/Developer/DeveloperConsoleViewModel.cs (fərqli konsept) |
| developer_panel/ui.py | *(yoxdur)* |

---

## FAZA 2 — Çatışmayan faylların prioritetləşdirilməsi

| Çatışan Python fayl | Kritiklik | Səbəb (bir cümlə) | İş həcmi |
|---|---|---|---|
| `application/use_cases/authentication.py::AdminLoginUseCase` (username+password) | **KRİTİK** (auth) | Admin/CEO/HR daxil olmaq üçün username+password yolu YOXDUR; C# `LoginViewModel` yalnız PIN qəbul edir | Large |
| `application/use_cases/authentication.py::SessionManagementUseCase` | **KRİTİK** (auth) | Sessiya müddəti, idle timeout, absolute timeout, revoke — SEC-011 tam yoxdur | Medium |
| `application/use_cases/authentication.py::CredentialResetUseCase` | **YÜKSƏK** | Admin tərəfindən müvəqqəti şifrə/PIN təyini yolu yoxdur | Medium |
| `application/use_cases/daily_attendance.py` | **KRİTİK** (business) | Store Manager-in ƏSAS funksiyası (gündəlik tabel) yoxdur — bölmə 3 | Large |
| `application/use_cases/dual_control_guard.py` | **KRİTİK** (RBAC) | Dual-control deadlock guard use-case-i tam yoxdur | Medium |
| `application/use_cases/root_control.py` | **YÜKSƏK** | Root parametrləri yalnız `IRootControlService` səviyyəsində; UseCase qatı yoxdur | Small |
| `application/use_cases/shift_handoff.py` | **YÜKSƏK** | Shift handoff use-case-i tapılmadı (yalnız domain entity mövcud) | Small |
| `application/use_cases/permission_guards.py` (Hierarchy/Self-Escalation Guard) | **KRİTİK** (RBAC) | Aktor iyerarxiya yoxlaması use-case səviyyəsində yoxdur | Medium |
| `application/root_limits.py` | ORTA | Root parametr fallback köməkçiləri; C# hər limit üçün ayrıca kiçik sinif yaradır (təkrar kod) | Small |
| `domain/value_objects/identifiers.py` (strongly-typed IDs) | **KRİTİK** (təhlükəsizlik) | `Guid`-in `TenantId`/`EmployeeId`/`StoreId`-ə yayılması — tip-səviyyəli tenant izolasiyası zəmanətini itirir; təsadüfi qarışıqlıq risk yaradır | Large |
| `domain/value_objects/pin_throttle.py` + `infrastructure/persistence/pin_throttle_repository.py` | **KRİTİK** (təhlükəsizlik) | Terminal-səviyyəli PIN throttle (SEC-01, dövrə 3) yoxdur — kioskda anonim PIN cəhdləri üçün lockout qoruması yoxdur | Medium |
| `domain/value_objects/machine_identity.py` + `infrastructure/config/device_identity.py` | **KRİTİK** | `MachineIdentityHash` konsepti yoxdur — klon aşkarlama və terminal-səviyyəli throttle üçün əsas | Small |
| `domain/value_objects/time_integrity.py` (server vaxt/NTP drift) | **YÜKSƏK** (təhlükəsizlik) | Vaxt drift qoruması (fine calc üçün) yoxdur | Medium |
| `infrastructure/offline/{backlog,buffer,sync}.py` | **KRİTİK** | Offline SQLite buffer — CLAUDE.md `data-sync-agent` təsvirinin əsas tələbi; **TAM YOXDUR** | Large |
| `infrastructure/realtime/{channel,supabase_transport}.py` | **YÜKSƏK** | Supabase realtime abunəçilikləri (canlı bildirişlər, notification feed) yoxdur | Medium |
| `infrastructure/plugins/{contracts,sandbox,signature}.py` | **YÜKSƏK** (təhlükəsizlik) | Plugin sandbox və imza yoxlaması yoxdur — `IPluginRegistry` var, amma icra qatı yoxdur | Large |
| `infrastructure/storage/*` (Google Drive) | **YÜKSƏK** | Cərimə sübutu, profil şəkli yükləmə qatı yoxdur | Large |
| `infrastructure/timekeeping/{ntp,server_time}.py` | **YÜKSƏK** | Yalnız `SystemClock` var; NTP drift ölçüsü, server-authoritative vaxt yoxdur | Small |
| `infrastructure/kiosk/watchdog.py` | ORTA | Kiosk watchdog yoxdur | Small |
| `infrastructure/notifications/crash_reporter.py` | **YÜKSƏK** | Crash reporter yoxdur (yalnız Serilog fatal log-u) | Small |
| `infrastructure/erp/{sync_worker,matching,servers,sales,health}.py` | **YÜKSƏK** | Multi-server 1C sync worker və health probes yoxdur | Large |
| `infrastructure/licensing/{break_glass_reporter,developer_directory,gateway,state_store,vendor_maintenance}.py` | **YÜKSƏK** | Lisenziya break-glass reporter, gateway və developer directory yoxdur | Medium |
| `presentation/app.py::_resolve_startup_route()` | **KRİTİK** | Startup router (SCHEMA_MISSING/SETUP_WIZARD/LOGIN) yoxdur — `App.xaml.cs` həmişə `NavigateTo("login")` çağırır | Small |
| `presentation/shell/kiosk.py::KioskWindow` (ayrı Window) | **KRİTİK** (təhlükəsizlik) | `FramelessWindowHint` + `showFullScreen()` + `Ctrl+Shift+Q` + `closeEvent` bloklanması YOXDUR — kiosk normal Window-un içindədir | Medium |
| `presentation/shell/admin_shell.py::AdminShell` | **YÜKSƏK** | Sidebar+PageHeader+ContentStack layout və role-based visibility ayrıca sinif kimi yoxdur | Medium |
| `presentation/shell/menu.py` (`NavigationRegistry`) | **YÜKSƏK** (RBAC) | Role-based navigation registry yoxdur (menyu icazə ilə filtrasiyası) | Medium |
| `presentation/controllers/session_guard.py` | **KRİTİK** (auth) | Idle timeout, session touch, absolute timeout hardheçəci UI-də yoxdur | Medium |
| `presentation/controllers/screen_data.py` (Binder) | **YÜKSƏK** (performance) | Ekran məlumatının prefetch/lifecycle idarəsi yoxdur — PERF-6 optimallaşdırmalar itir | Medium |
| `presentation/controllers/recovery_console.py::may_open` gate | **YÜKSƏK** | Recovery console açılış qapısı (`SchemaMissing`/`CredentialsInvalid` bypass) tapılmadı | Small |
| `presentation/i18n/*` | **YÜKSƏK** (i18n) | Bütün az mətnlər hardcoded — tərcümə cədvəli, translator, catalog yoxdur | Medium |
| `presentation/plugin_surface.py` | ORTA | Plugin səthinin UI qatı yoxdur | Small |
| `presentation/stall_monitor.py`, `background_task.py` | **YÜKSƏK** | UI thread watchdog və background task idarəsi yoxdur — Python-un stability probleminin bir hissəsi | Medium |
| `shared/saga_orchestrator.py`, `shared/saga_policies.py` | **KRİTİK** | Kompensasiya tranzaksiyaları/SAGA orchestrasiyası tam yoxdur | Large |
| `shared/security_events.py::FailSoftSecurityEventRecorder` | **KRİTİK** (təhlükəsizlik) | SEC-7 qərarında fail-soft security event recorder tam yoxdur | Small |
| `shared/exceptions.py::KompasOSError` | ORTA | Mərkəzi istisna iyerarxiyası (user_message, context) yoxdur — hər yerdə `InvalidOperationException` | Small |
| `developer_panel/*` | AŞAĞI | Dev panel + console yoxdur (yalnız UseCase kodu qismən mövcuddur) | Medium |

---

## FAZA 3 — Funksiya-bə-funksiya (10 hədəf fayl)

### 1. `authentication.py::AdminLoginUseCase.login()` (sətir 282-358)

**Python:**
1. `_employees.get_by_username(tenant_id, username)` (305) — istifadəçini tap
2. Argon2 hesab tapılsın-tapılmasın icra edilir (timing oracle-a qarşı, 310-312)
3. `employee is None or not password_ok` → `SecurityEvent(LOGIN_FAILED)` yaz + `AuthenticationError` (313-335)
4. `employee.assert_admin_login_allowed()` — deaktiv/no-password yoxla
5. `must_change_password` → `LoginResult(MUST_CHANGE_PASSWORD)` (341-349)
6. Uğur → `_record_login()` audit + security_event, `LoginResult(AUTHENTICATED, needs_pepper_rehash)` (351-358)

**C# qarşılığı:** `KompasOS.UI/ViewModels/LoginViewModel.cs::SubmitAsync()` sətir 95-155.

**C#:**
1. `SelectedEmployee` null yoxlaması + `Pin.Length < 4` yoxlaması (98-107)
2. `_auth.AuthenticateAsync(SelectedEmployee.Id, Pin, totpCode: null)` (113) — **PIN yolu, username+password YOXDUR**
3. `switch (r.Outcome)` — Success/InvalidCredentials/LockedOut/TotpRequired/TotpInvalid/Deactivated
4. Uğur → `ApplyAuthenticatedActor(SelectedEmployee)` + `RouteAfterLogin(SelectedEmployee.Role)`
5. `must_change_password` şərti YOXDUR
6. `needs_pepper_rehash` yolu YOXDUR (yalnız pin hasher-də `Verify` var)

**Nəticə:** 🔴 **TAM FƏRQLİ**
- Python `AdminLoginUseCase` = username + Argon2 password + user enumeration protection + must_change_password branch + pepper migration.
- C# `LoginViewModel.SubmitAsync` = PIN + optional TOTP + role routing. Admin/CEO/HR də PIN-lə daxil olur — SPESİFİKASİYAYA ZİDDIR (bölmə 2 SEC-016).

### 2. `authentication.py::PinHandshakeUseCase.authenticate()` (sətir 425-555)

**Python:**
1. `now = clock.now()`, `_require_unlocked_throttle(tenant_id, machine_key, store_id, now, ...)` — TERMİNAL throttle KİLİDLİ oxu, fail-closed (459-466)
2. `policy = _pin_policy(tenant_id)` — SystemLimits-dən oxu (467)
3. `candidates = _employees.find_by_pin_candidates(tenant_id, store_id)` — mağazadakı işçilər (468)
4. Hər namizəd üçün: `verify_pin(hash, pin, employee_id, pepper_version)` — `employee_id`-yə bound (475-487)
5. Uğur → `register_successful_pin_attempt`, `_log_attempt(OK)`, `PinResult` (498-519)
6. Uyğun tapılmadı → `_record_throttle_failure` (anonim, terminal sayğacı) + `AuthenticationError` (521-555)

**C# qarşılığı:** `KompasOS.Core/UseCases/PinAuthUseCase.cs::AuthenticateAsync()`.

**C#:**
1. `creds = _store.GetAsync(TenantScope.Root, employeeId, ...)` — **konkret `employeeId` gözlənilir, mağaza üzrə brute-force axtarış YOXDUR** (40)
2. `creds is null || IsDeactivated` → `Deactivated` outcome (41-45)
3. `LockedUntilUtc > now` → `LockedOut` outcome (49-54)
4. `_hasher.Verify(pin, creds.PinHash)` — **`employee_id`-yə bound pepper YOXDUR** (56)
5. Uğursuz → `UpdateAttemptsAsync(failedAttempts+1, newLocked)` + `InvalidCredentials` (57-67)
6. TOTP əgər aktivdirsə: `_totp.Verify(creds.TotpSecret, totpCode)` (69-81)
7. Uğur → `UpdateAttemptsAsync(0, null)` + `Success` (83-86)

**Nəticə:** 🔴 **KONSEPTUAL FƏRQLİ**
- Python: anonim PIN → mağazadakı bütün namizədləri sınayır (heç kim əvvəldən seçilmir), terminal-səviyyəli lockout var, `employee_id`-yə bound pepper.
- C#: qabaqcadan `employeeId` seçilib (UI-da SelectedEmployee siyahıdan) — yəni "PIN kim üçün?" sualı YOX; işçi-səviyyəli sayğac var, terminal-səviyyəli sayğac YOX.
- **Nəticə: SEC-01 (terminal throttle), SEC-05 (machine identity), SEC-016 (username enumeration) qaydalarından heç biri C# tərəfdə tətbiq olunmur.**

### 3. `authentication.py::SessionManagementUseCase.{issue,validate,touch,revoke}`

**Python:** 4 əməliyyat + `_hash_session_token` (SHA-256), `AuthSession.token_hash`, absolute vs idle timeout, `_expire_if_needed` audit.

**C# qarşılığı:** `Interfaces/ISessionService.cs`, `Security/SessionServiceStub.cs` (stub-dur, davranış olmaya bilər).

**Nəticə:** 🔴 **TAM YOXDUR** — session stub-dur; `issue/validate/touch/revoke` mexanizması, SEC-011 idle/absolute timeout ayrımı, token_hash SHA-256, `SESSION_EXPIRED` audit — heç biri yoxdur.

### 4. `first_run_setup.py::FirstRunSetupUseCase.complete()` (sətir 254-382)

**Python:**
1. `_admin_count(tenant_id) > 0` → `SetupAlreadyCompletedError` (277-284)
2. `not stores` → `SetupValidationError` (285-289)
3. `provision_tenant` → `_provision(...)` — özünə-host tenant (295-296)
4. `_require_position(tenant_id, SystemRole.CEO.value)` — CEO position tələb (317)
5. Mağazalar yaradılır (321-331)
6. CEO Employee yaradılır (`store_id=None`, `must_change_password=False`) + `_employees.create(root_employee, raw_password=root.password)` (334-354)
7. Dəvətlər yaradılır (`must_change_password=True`) (357-361)
8. Audit `FIRST_RUN_SETUP_COMPLETED` (363-375)
9. `SetupOutcome(single_admin_warning=_warning_for(tenant_id))` (377-382)

**C# qarşılığı:** `KompasOS.Core/UseCases/FirstRunSetupUseCase.cs::CompleteAsync()` (sətir 63-169).

**C#:**
1. `stores is null || Count == 0` → `SetupResult(NoStores)` (70-71)
2. `existingAdmins > 0` → `SetupResult(AlreadyCompleted)` (75-80)
3. `TimeTrustLevel.Untrusted` → `SetupResult(UntrustedClock)` (82-84) — **ƏLAVƏ, Python-da yoxdur**
4. `provisionTenant` → `EnsureSelfHostedTenantAsync(...)` (88-96)
5. `GetPositionIdByRoleCodeAsync(scope, tenantId, "CEO", ...)` (99-101)
6. Mağazalar yaradılır (104-116)
7. CEO Employee yaradılır (`storeId: null`, `mustChangePassword: false`) (119-130)
8. Dəvətlər (`mustChangePassword: true`) (133-152)
9. `SetupChecklist.Complete(...)` + `_events.DispatchAllAsync(...)` (154-166)
10. Audit `setup.completed` (167)

**Nəticə:** 🔴 **ORTA FƏRQLİ**
- Struktur MƏNTİQ EYNİDİR (CEO yaradılır, mağazalar əvvəl, dəvətlər sonra).
- Fərqlər:
  - C# `TimeTrustLevel.Untrusted` yoxlaması Python-da YOXDUR
  - Python `single_admin_warning` (`_warning_for`) mətn yaradır; C#-də `SetupChecklist.Complete` daxilində
  - Python exception-lar (`SetupValidationError`, `SetupAlreadyCompletedError`); C# enum outcome (`SetupResult`)
  - Python `Username`/`EmailAddress` VO-lar; C# raw string
- **AUTO-ROUTE YOXDUR:** `IsRequiredAsync` metodu var, amma `App.xaml.cs` startup-da onu çağırmır — `_resolve_startup_route` ekvivalenti yoxdur. Wizard yalnız `nav.NavigateTo("onboarding")` ilə əl ilə açılır.

### 5. `daily_attendance.py::DailyAttendanceSheetUseCase.*`

**Python:** 6 metod (`open_sheet`, `pending_sheets`, `annotate_line`, `save_draft_note`, `confirm`, `reopen`, `worked_days_in_period`) + `_counting_policy(tenant_id)` Root parametri (D1).

**C# qarşılığı:** **YOXDUR.** `MorningCheckInUseCase.cs`, `AttendanceApprovalUseCase.cs`, `AttendanceReportUseCase.cs` mövcuddur amma bunlar fərqli konseptlərdir.

**Nəticə:** 🔴 **TAM YOXDUR** — Store Manager-in ƏSAS iş axını (ön-doldurma → müqayisə → təsdiq + dual-control reopen) C#-də mexaniki qarşılığı olmadan qalıb.

### 6. `domain/entities/employee.py::Employee`

**Python:**
- `ADMIN_TIER_ROLES = {ROOT, CEO, ADMIN, HR_ADMIN, CAMERA_OPERATOR}` (5 rol — STORE_MANAGER XARİCDƏDIR)
- `PermissionOverride` (frozen dataclass) — `flag_code` string
- `has_permission(flag_code, *, now)` — override → rol-defolt → `False` (294-303)
- `change_position(position, *, catalog)` — override-ları YENİDƏN `assert_grantable_to` ilə yoxlayır (`is_camera_type_role`, `is_store_tier_role` explicit ötürülür, 227-288)
- `assign_store` — yalnız CAMERA_OPERATOR (315-323)
- `can_see_store` — camera üçün assigned_store_ids, digərləri üçün `store_id == store_id` (332-339)
- `anonymize_personal_data(now)` — idempotent, aktiv işçidə istisna (382-425)

**C# qarşılığı:** `KompasOS.Core/Domain/Employees/Employee.cs` (312 sətir).

**C#:**
- `AdminTierRoles = {Root, Ceo, Admin, HrAdmin, CameraOperator}` (31-34) — ✅ EYNİDİR
- `PermissionOverride` record — `Permission` enum tipli (325-333) — 🔴 Python string, C# enum
- `HasPermission(permission, nowUtc)` (216-222) — override → Position.HasFlag → `PermissionCatalog.DefaultsByRole[role].Contains` — 🔴 Python-da `PermissionCatalog.DefaultsByRole` fallback YOXDUR (yalnız `position.has_flag`)
- `ChangePosition(position)` (186-210) — 🔴 SADƏLƏŞDİRİLMİŞ: yalnız `IsCameraOnly && isStoreTier` və `Hardlock == RootOnly && role != Root` yoxlamaları var; Python-un `assert_grantable_to(role, is_camera_type_role, is_store_tier_role)` genişliyi YOXDUR (custom rol T6 boşluğu qorunmur)
- `AssignStore(storeId)` (236-242) — ✅ EYNİDİR
- `CanSeeStore(storeId)` (250-255) — ✅ EYNİDİR
- `AnonymizePersonalData(nowUtc)` (295-308) — ✅ konseptual eynidir (idempotent, aktiv işçidə istisna)

**Nəticə:** 🔴 **ORTA FƏRQLİ**
- ADMIN_TIER_ROLES eyni
- `ChangePosition` — Python T6/SEC-001 üçün genişləndirilmiş yoxlama; C# həmin genişliyi itirir
- `HasPermission` fallback qaydasında fərq (Python daha sərtdir — position.has_flag SƏLƏMDİR mənbəyidir)
- `PermissionOverride`: Python `flag_code: str` + `catalog: Mapping`; C# `Permission enum` + `PermissionCatalog.ByPermission` — struktur ekvivalent, amma "kataloqda olmayan flag toxunulmur" davranışı C#-də YOXDUR (Dictionary-də olmayan key exception atır — yaxud silinməz)

### 7. `domain/value_objects/authorization.py`

**Python `SystemRole`:** 7 üzv, string dəyər (`"MAGAZA_MENECERI"`, `"KAMERA_NEZARETCISI"`, `"SATICI"`), heç bir `DEVELOPER` yoxdur.
**C# `SystemRole`:** 7 üzv, int dəyər (Root=0..Seller=6), heç bir `DEVELOPER` yoxdur.
**Nəticə:** ✅ Rol dəsti EYNİDİR (Developer yoxdur — spec-ə uyğun). Dəyər tipi fərqlidir (Python str, C# int).

**Python `RolePriority`:** `ROOT=0, EXECUTIVE=1, ADMIN=2, OPERATIONAL=3, STAFF=4` — Root+CEO **AYRI** pillələr.
**C# qarşılığı:** `RolePriority` ayrı enum kimi tapılmadı; `Employee.Priority => Position.Priority` (int) — ədəd birbaşa `Position`-dan gəlir. Pillə ayrılığı `PermissionCatalog.DefaultsByRole` daxilində saxlanır.
**Nəticə:** 🔴 **QISMƏN** — Python-un `RolePriority.outranks()` tipli VO C#-də ayrı sinif deyil.

**Python `HardlockLevel`:** `NONE=0, ROOT_ONLY=1, ROOT_CEO=2, DELEGABLE=3` + `allows(role)` metodu.
**C# `HardlockLevel`:** `None=0, Delegable=1, RootCeo=2, RootOnly=3` — **DƏYƏRLƏR FƏRQLİDİR!** + `allows` metodu YOXDUR.
**Nəticə:** 🔴 **FƏRQLİ** — enum ədədi dəyərlər fərqli sıra ilə. DB-də `hardlock_level INT` sütununda saxlanılırsa MİQRASİYA PROBLEMİDİR: Python-un `ROOT_ONLY=1` C#-də `Delegable=1` deməkdir. `allows(role)` metodu C#-də yoxdur.

**Python `PermissionFlag`:** `code, category, hardlock, is_anti_fraud, is_camera_only, excludes_camera_role` + `assert_grantable_to(role, *, is_camera_type_role, is_store_tier_role)` + `is_grantable_to(...)` helper + `__post_init__` invariant yoxlamaları.
**C# qarşılığı:** `Permission` enum + `PermissionDescriptor`/`PermissionCatalog`. `assert_grantable_to` metodu C#-də konkret yerdə yoxdur (`Employee.ChangePosition` sadə if-check).
**Nəticə:** 🔴 **STRUKTUR FƏRQLİ** — Python zəngin VO, C# enum + dictionary.

**Python `ANTI_FRAUD_FORBIDDEN_ROLES = {STORE_MANAGER, SELLER}`:** ✅ C# `Employee.ChangePosition`-də inline hardcoded eyni siyahı (192-195).

**Python `DEADLOCK_CRITICAL_FLAGS: dict[str, str]` (6 flag):** C#-də tapılmadı. 🔴

### 8. `presentation/app.py`

**Python:** 6649 sətir. Əsas funksiyalar:
- `StartupRoute` enum (LOGIN/SETUP_WIZARD/SCHEMA_MISSING) — sətir 110-121
- `_resolve_startup_route(context) -> StartupRoute` — sətir 5619-5641 — `session.setup.is_required(tenant_id)` yoxlayır, `SQLSTATE 42P01` → SCHEMA_MISSING
- `_compute_startup_preload(context)` — sətir 5644-5694 — post-splash preload (PERF-6)
- `KompasApplication.run()` — sətir 6085 — splash → route → login/wizard/schema_error → admin_shell/kiosk
- `_build_kiosk_controller`, `_build_auth_controller`
- Icon, App User Model ID, `_recovery_may_open`

**C# qarşılığı:** `KompasOS.UI/App.xaml.cs` (1193 sətir).

**C#:**
- `OnStartup()` — DI qurulur, splash, `nav.NavigateTo("login")` HƏMİŞƏ (687)
- **`StartupRoute` enum YOXDUR** — heç bir SCHEMA_MISSING/SETUP_WIZARD yoxlaması yoxdur
- **`_resolve_startup_route` ekvivalenti YOXDUR** — `FirstRunSetupUseCase.IsRequiredAsync` mövcuddur amma startup axınında çağırılmır
- Splash var (`SplashWindow`), fade-out `main.ContentRendered`-də
- Auth gate: `if (!actor.IsAuthenticated) nav.NavigateTo("login")` — heç zaman digər yola getmir

**Nəticə:** 🔴 **FUNDAMENTAL FƏRQLİ**
- Python-da 3 yollu startup router (SCHEMA/WIZARD/LOGIN) var və `SQLSTATE 42P01` yoxlanılır
- C#-də bu qərar məntiqi tamamilə YOXDUR — həmişə LOGIN-ə gedir. Bu, İLK QURAŞDIRMANIN AVTOMATİK GÖSTƏRİLMƏMƏSİ demeqdir.

### 9. `presentation/shell/kiosk.py::KioskWindow`

**Python:**
- `QWidget` subclass, `FramelessWindowHint` (sətir 56)
- `showFullScreen()` (sətir 80)
- `Ctrl+Shift+Q` gizli qısayol → `exit_requested` signal (sətir 41, 68-69)
- `closeEvent` — Alt+F4 bloklanır (`event.ignore()`), `KIOSK_CLOSE_BLOCKED` log (sətir 147-153)
- `_apply_layout_mode` — kiosk-un ÖZ hədd (KIOSK_CARDS_ROW_MIN_WIDTH), `QScreen.availableGeometry()`

**C# qarşılığı:** `KompasOS.UI/Views/Kiosk/KioskMainView.xaml.cs`.

**C#:**
- **`UserControl` — Window DEYİL!** (sətir 9)
- FullScreen: yoxdur (MainWindow-un `WindowStyle="SingleBorderWindow"`)
- `Ctrl+Shift+Q`: **yoxdur**
- Frameless: **yoxdur** (`MainWindow.xaml:23` — `SingleBorderWindow`)
- CloseEvent blocking: **yoxdur**
- Kiosk-a özəl layout mode: yoxdur
- Kiosk yalnız `DispatcherTimer` clock idarəsi

**Nəticə:** 🔴 **TAM FƏRQLİ**
- Python: ayrı `QWidget`, tam ekran, frameless, close bloklanır, Ctrl+Shift+Q gizli çıxış
- C#: sadə `UserControl` — normal Window-da göstərilir, "×" düyməsi işləyir, tam ekran deyil, hər hansı gizli qısayol yoxdur
- **NƏTİCƏ: KİOSK MODU FAKTIKI OLARAQ YOXDUR** — hər hansı işçi tətbiqi bağlaya bilər.

### 10. `presentation/shell/admin_shell.py::AdminShell`

**Python:** `QWidget` — Sidebar (226px) + PageHeader (62px) + Stack (screens). Metodlar: `register_screen`, `show_screen(key)` (icazə yoxlayır), `rebuild_screen`, `set_page_subtitle`, `refresh_navigation`, `set_employee`, `set_enabled_modules`, `apply_layout_mode`, `apply_theme`.

**C# qarşılığı:** `AdminShell` sinifi **YOXDUR.** `MainWindow.xaml` + `ShellViewModel.cs` funksional oxşar rolu oynayır (naviqasiya ilə ContentControl-da view swap), amma:
- Sidebar rolunu `Controls/HaulixShell/AppSidebar.xaml` oynayır
- PageHeader rolunu `AppHeader.xaml` oynayır
- Screen registrasiyası — `NavigationService.Register(key, type)` (App.xaml.cs 588-)
- Ekran icazə yoxlaması (`_registry.is_visible(...)`) — YOXDUR (NavigationService yalnız route lookup edir)
- `refresh_navigation` — YOXDUR

**Nəticə:** 🔴 **STRUKTUR FƏRQLİ**
- Konsept oxşar (Sidebar + Header + Stack), lakin **rol-əsaslı naviqasiya filtrasiyası (`NavigationRegistry.visible_for`) tam yoxdur** — hər istifadəçi `nav.NavigateTo("root-control")` və s. çağırışına icazə verilir (yalnız view-un ÖZ daxilində gate ola bilər).

### 11. `presentation/screens/group_a_entry.py`

**Python:** `SplashScreen`, `AdminLoginScreen`, `FirstRunWizard` (`_WizardStep`), `FatalStartupScreen`, `ConnectionSettingsScreen` — 5 ekran, 1548 sətir.

**C# qarşılığı:**
- `SplashScreen` → `Views/Shared/SplashWindow.xaml.cs` ✅
- `AdminLoginScreen` → `Views/Login/LoginView.xaml.cs` + `LoginViewModel` 🔴 (username+password DEYİL, PIN-lidir)
- `FirstRunWizard` → `Views/Onboarding/FirstRunSetupWizard.xaml.cs` ✅
- `FatalStartupScreen` → **YOXDUR**
- `ConnectionSettingsScreen` → **YOXDUR** (yalnız Recovery-də ola bilər)

**Nəticə:** 🔴 **QISMƏN** — Splash + Wizard var, Login PIN-lidir (username-password deyil), Fatal və ConnectionSettings tam yoxdur.

### 12. `presentation/screens/group_a_kiosk.py`

**Python:** `PinDots`, `PinPadScreen`, `KioskOnboardingOverlay`, `EmployeeHomeScreen` — 4 ekran, 1754 sətir. Kartlar: tasks, points, fines, open_shifts, annual_leave, transfer_request, handoff, announcements. `apply_layout_mode(mode)`, `set_status(WorkerStatus)`, `set_break_options`, `set_tasks`, `set_points`, `set_fines`, `set_annual_leave_balance`, `set_open_shifts`, `set_claimed_shifts`, `set_handoff_notes`, `set_announcements`.

**C# qarşılığı:** `Views/Kiosk/KioskMainView.xaml.cs` + `KioskViewModel.cs`.
- `KioskViewModel`: `State: WorkerState`, `EmployeeName`, `StateLabelAz`, `StateBrush`, `StartCheckIn`, `SimulateVerified`, `EndShift`. **Vəssalam.**
- PIN pad: LoginView-də (kiosk ilə paylaşılır — ayrı `PinPadScreen` yoxdur)
- Kartlar: **YOXDUR** (tasks, points, fines, open_shifts, annual_leave, handoff, announcements — heç biri)
- Onboarding overlay: **YOXDUR**

**Nəticə:** 🔴 **TAM FƏRQLİ**
- Python `EmployeeHomeScreen` = 8 informativ kart + break-select + status card
- C# `KioskMainView` = tək state göstərici (Available/OnDuty/OnLeave/...) + 3 düymə
- **İşçi Ana Ekranının ~95%-i C#-də yoxdur.**

---

## YEKUN STATİSTİKA

| Kateqoriya | Yoxlanıldı | ✅ İDENTİK | 🔴 FƏRQLİ | ❌ YOX |
|---|---|---|---|---|
| Faza 3 funksiyaları | 12 aggregate | 0 | 10 | 2 (daily_attendance, session mgmt) |
| Faza 1 UseCase | 63 | 52 | 6 (birləşdirilmiş) | 5 |
| Faza 1 Domain | 40+ | 28 | 8 | 4 |
| Faza 1 Infrastructure | ~80 | ~40 | ~25 | ~15 |
| Faza 1 Presentation | ~130 | ~40 (birbaşa 1:1) | ~50 | ~40 |
| **Cəm (Faza 1 fayl bazlı)** | **~410 Python** | **~160 (39%)** | **~90 (22%)** | **~64 (16%)** — qalan ~90 kifayət qədər dəqiq müqayisə edilə bilmir |

## KRITIKAL TAPINTILAR (bir baxışla)

1. 🔴 **`LoginViewModel` PIN-lidir, username+password DEYİL** — SEC-016 spec-ə birbaşa ZİDD.
2. 🔴 **Startup route (`_resolve_startup_route`) YOXDUR** — SCHEMA_MISSING/SETUP_WIZARD/LOGIN qərarı verilmir, həmişə LOGIN.
3. 🔴 **`FirstRunSetupWizard` auto-göstərilmir** — `IsRequiredAsync` metodu var, çağırılmır.
4. 🔴 **`KompasConfig`-də `TenantId` YOXDUR** (spoiler dəqiq təsdiq olundu — sətir 28-37).
5. 🔴 **Ayrı `KioskWindow` YOXDUR** — `FramelessWindowHint`, `showFullScreen`, `Ctrl+Shift+Q`, close blocking heç biri yoxdur.
6. 🔴 **`DailyAttendanceSheetUseCase` YOXDUR** — Store Manager-in əsas iş axını.
7. 🔴 **Terminal-səviyyəli PIN throttle (SEC-01), `MachineIdentityHash` (SEC-05) YOXDUR.**
8. 🔴 **`SessionManagementUseCase` (SEC-011) YOXDUR** — sessiya müddəti idarəsi yalnız stub.
9. 🔴 **Strongly-typed identifier VO-lar yoxdur** — `TenantId`/`EmployeeId`/`StoreId` hamısı `Guid` — tip-səviyyəli tenant izolasiyası itir.
10. 🔴 **`HardlockLevel` enum ədədi dəyərləri Python-la fərqli sırada** — `ROOT_ONLY=1` (Py) vs `Delegable=1` (C#). DB-də int saxlanılırsa POZUCUDUR.
11. ❌ **Offline SQLite buffer TAM YOXDUR** — CLAUDE.md `data-sync-agent` təsvirinin əsas tələbi.
12. ❌ **SAGA orchestration TAM YOXDUR.**
13. ❌ **i18n qatı yoxdur** — bütün az mətnlər hardcoded.
14. ❌ **NavigationRegistry (rol-based visibility) yoxdur** — hər view marşrutuna açıq giriş.
15. ✅ **SystemRole 7 rol dəsti spec-ə uyğun** (Developer yoxdur, hər iki tərəfdə eyni).
16. ✅ **ADMIN_TIER_ROLES = {Root, Ceo, Admin, HrAdmin, CameraOperator}** — hər iki tərəfdə eyni.
17. ✅ **FirstRunSetup axını konseptual olaraq düzgün** (CEO yaradılır, mağazalar əvvəl, dəvətlər sonra).

---

*Raport bitdi. Fix EDİLMƏDİ — yalnız audit.*
