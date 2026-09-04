# RECONCILIATION — FAZA 1: Fayl İnventarı və Sahə Xəritəsi

**Tarix:** 2026-08-31
**Əhatə:** yalnız Faza 1 (inventar + sahə təyini + qarşılıq xəritəsi). Faza 2/3-ə keçilməyib.
**Metod:** hər iddia mənbə kodun MƏZMUNU ilə yoxlanılıb (imza dump + adresli `grep` + faylların oxunması).
**Qırmızı xətt:** `SPEC`/`docs/*.md`/köhnə `RECONCILIATION_REPORT.md` İSTİFADƏ OLUNMAYIB.
**Dəyişiklik:** heç bir kod faylı yaradılmayıb və dəyişdirilməyib.

---

## Xaric edilənlər

| Nə | Say | Səbəb |
|---|---|---|
| `__init__.py` | 34 | paket marker-i, məntiq daşımır (istisna: `src/shared/__init__.py` 41 sətr — yalnız re-export) |
| `__pycache__/` | — | derlenmiş artefakt |
| `tests/` | — | tapşırıqla xaric |
| `scratchpad/` | — | tapşırıqla xaric |
| C# `obj/`, `bin/` | — | build artefaktı |

Boş fayl tapılmadı — ən kiçik qeyri-`__init__` Python faylı 41 sətrdir.
`src/build/` və `src/logs/` altında `.py` faylı yoxdur.
`src/main.py` inventara DAXİLDİR.

---

## Yekun say

| | Python | C# |
|---|---|---|
| Sayılan fayl | **377** `.py` | **515** `.cs` + **86** `.xaml` |
| Ümumi sətir (Python) | 194 351 | — |

### Vəziyyət bölgüsü (377 Python faylı)

| Vəziyyət | Say | Faiz |
|---|---|---|
| ✅ var (funksional qarşılıq mövcuddur) | **119** | 32% |
| ⚠️ qismən (birləşdirilib / adı fərqlidir / hissəsi çatışmır) | **145** | 38% |
| ❌ çatışmır | **113** | 30% |

### Sahə üzrə say

| Sahə | Fayl | ✅ | ⚠️ | ❌ | ❌ % |
|---|---|---|---|---|---|
| 1. Təhlükəsizlik/Auth | 37 | 12 | 16 | 9 | 24% |
| 2. Konkurrensiya | 28 | 2 | 11 | 15 | 54% |
| 3. İnteqrasiyalar | 85 | 37 | 30 | 18 | 21% |
| 4. Biznes-məntiqi | 103 | 57 | 38 | 8 | 8% |
| 5. UI/Naviqasiya | 124 | 11 | 50 | 63 | 51% |
| **CƏMİ** | **377** | **119** | **145** | **113** | **30%** |

Hər fayl bir **əsas** sahəyə təyin edilib ki, 377 faylın hamısı tam bir dəfə sadalansın.
Sahələr: **A** Təhlükəsizlik/Auth · **K** Konkurrensiya · **İ** İnteqrasiyalar · **B** Biznes-məntiqi · **U** UI/Naviqasiya.

---

# 1. Təhlükəsizlik/Auth (37 fayl · 12 ✅ / 16 ⚠️ / 9 ❌)

RBAC, permission, sessiya, PIN, parol, tenant izolyasiyası, audit, üz tanımanın autentifikasiya hissəsi.

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `application/use_cases/authentication.py` (1400) | `Infrastructure/Security/Argon2PasswordAuthenticator.cs`, `Argon2KioskPinAuthenticator.cs`, `Core/UseCases/PinAuthUseCase.cs`, `Infrastructure/Security/InMemorySessionManager.cs` | ⚠️ |
| `application/use_cases/permission_guards.py` | `Core/Domain/Auth/PermissionGuard.cs` | ⚠️ |
| `application/use_cases/dual_control_guard.py` | `Core/UseCases/DualControlDeadlockGuardUseCase.cs` | ✅ |
| `application/use_cases/break_glass.py` | `Core/UseCases/BreakGlassUseCase.cs` | ✅ |
| `application/use_cases/audit_query.py` | `Core/UseCases/AuditQueryUseCase.cs` | ✅ |
| `application/use_cases/device_registry.py` (569) | `Core/UseCases/DeviceRegistrationUseCase.cs` (91) | ⚠️ |
| `application/use_cases/position_management.py` | `Core/UseCases/PositionManagementUseCase.cs` | ✅ |
| `application/use_cases/user_management.py` (1466) | `Core/UseCases/UserManagementUseCase.cs` (297) | ⚠️ |
| `application/use_cases/employee_profile.py` | `Core/UseCases/EmployeeProfileUseCase.cs` | ✅ |
| `application/use_cases/root_control.py` (589) | `Core/Interfaces/IRootControlService.cs`, `Domain/RootControl/RootControlParameter.cs`, `UI/ViewModels/RootControlViewModel.cs` | ⚠️ |
| `application/use_cases/backup_access.py` | `Core/UseCases/BackupAccessUseCase.cs` | ✅ |
| `domain/value_objects/authorization.py` | `Domain/Auth/{SystemRole,HardlockLevel,Permission,PermissionCatalog,PermissionDescriptor,RoleGuard,RoleCodeParser}.cs` | ⚠️ |
| `domain/value_objects/credentials.py` | — | ❌ |
| `domain/value_objects/pin_throttle.py` | `Core/Interfaces/IPinThrottle.cs`, `Infrastructure/Security/InMemoryPinThrottle.cs` | ⚠️ |
| `domain/value_objects/machine_identity.py` | `Interfaces/IMachineIdentity.cs`, `Security/WindowsMachineIdentity.cs` | ✅ |
| `domain/value_objects/devices.py` | `Domain/Devices/DeviceValueObjects.cs` | ⚠️ |
| `domain/entities/employee.py` | `Domain/Employees/Employee.cs` | ✅ |
| `domain/entities/position.py` | `Domain/Employees/Position.cs` | ✅ |
| `domain/entities/auth_session.py` | `Domain/Auth/AuthSession.cs` | ✅ |
| `domain/entities/registered_device.py` | `Domain/Devices/RegisteredDevice.cs` | ✅ |
| `domain/entities/break_glass.py` | `Domain/BreakGlass/BreakGlass.cs` | ✅ |
| `infrastructure/security/hashing.py` (667) | `Security/Argon2PinHasher.cs`, `Argon2PasswordAuthenticator.cs`, `Domain/Auth/{PinPolicy,PasswordPolicy}.cs` | ⚠️ |
| `infrastructure/security/encryption.py` (954) | `Security/SecretCipher.cs` (227) | ⚠️ |
| `infrastructure/security/face_matcher.py` (751) | — | ❌ |
| `infrastructure/config/connection_file.py` | `Security/ConfigManager.cs` | ⚠️ |
| `infrastructure/config/device_identity.py` | `Security/WindowsMachineIdentity.cs` | ⚠️ |
| `infrastructure/persistence/audit.py` | `Database/SupabaseAuditLog.cs`, `SupabaseWave3Repositories.cs:SupabaseAuditLogReader` | ⚠️ |
| `infrastructure/persistence/auth_session_repository.py` | — | ❌ |
| `infrastructure/persistence/pin_throttle_repository.py` | — | ❌ |
| `infrastructure/persistence/face_throttle_repository.py` | — | ❌ |
| `infrastructure/persistence/security_event_repository.py` | — | ❌ |
| `shared/security_events.py` | `Database/InMemoryDeadlockGuardStores.cs:InMemorySecurityEventRecorder` | ⚠️ |
| `presentation/controllers/auth.py` | `UI/ViewModels/LoginViewModel.cs` | ⚠️ |
| `presentation/controllers/session_guard.py` | — | ❌ |
| `presentation/controllers/face_login.py` | — | ❌ |
| `presentation/controllers/face_setup.py` | — | ❌ |
| `presentation/controllers/permission_matrix.py` | `UI/Views/Positions/FlagGridWindow.xaml.cs`, `ViewModels/Positions/PositionManagementViewModel.cs` | ⚠️ |

## 1.1 Sahə 1 üzrə əsas qeydlər (məzmun yoxlaması)

**`authentication.py` — 5 use-case-dən 3-ü var.**
`AdminLoginUseCase.login` → `Argon2PasswordAuthenticator.LoginAsync` · `PinHandshakeUseCase.authenticate/register_failure` → `PinAuthUseCase.AuthenticateAsync` + `Argon2KioskPinAuthenticator` · `SessionManagementUseCase.issue/validate/touch/revoke` → `InMemorySessionManager.IssueAsync/ValidateAsync/TouchAsync/RevokeAsync`.
**Çatışmır:** `CredentialResetUseCase` (`reset_password`, `reset_pin`, `TemporaryCredential`) və `EmergencyAccessRecoveryUseCase` (`recover`). Yoxlama: `grep -rl "TemporaryCredential\|EmergencyAccess" --include=*.cs` → 0 nəticə.

**`permission_guards.py` — 5 qaydadan 3-ü.**
`PermissionGuard.cs:CanGrant` bunları edir: (1) self-escalation `RoleGuard.IsSelfEscalation`, (2) strict hierarchy `RoleGuard.CanActOn`, (3) hardlock aktor+hədəf tərəfi `descriptor.Hardlock.Allows`, (4) camera-only anti-fraud.
**Çatışmır:** `_assert_actor_may_manage_permissions` (aktorda `can_control_user_permissions` flag-i olmalıdır — C# əvəzinə `descriptor.DefaultRoles.Contains(actorRole)` yoxlayır, bu FƏRQLİ qaydadır) və `_assert_actor_owns_flag` (aktor özündə olmayan flag-i verə bilməz).
**Çatışmır:** `apply()` — Python override-ı tətbiq edir, `audit.record("PERMISSION_OVERRIDE_APPLIED", before/after)` yazır və rədd halında `security_events.record("PERMISSION_CHANGE_DENIED")` qeyd edir. C# tərəf saf statik qapıdır, audit yazısı yoxdur → CLAUDE.md-nin «hər icazə dəyişikliyi immutable audit log-a yazılır» qaydası pozulur.

**`user_management.py`** — CRUD var; `OffboardingSignalReader`, `OpenFineExposureReader`, `ReferralBonusAwarder`, `ScheduledDeactivationCandidateReader`, `RetentionAnonymizationCandidateReader` protokolları və `OffboardingReview` axını yoxdur.

**`root_control.py`** — `IRootControlService` yalnız `GetAsync`/`SetAsync`. Python-dakı `list_limits`, `set_limit` (clamp + audit), `list_modules`, `set_module_enabled`, `_require_no_dependent_guarantee` (modul asılılıq zəmanəti), `language`/`set_language`, `list_flags`/`create_flag` yoxdur.

**`authorization.py`** — `RolePriority` IntEnum C#-da yoxdur (`grep RolePriority` → 0); iyerarxiya `RoleGuard.CanActOn` ilə enum sırası üzərindən qurulub. `PermissionFlag` VO yerinə `Permission` enum + `PermissionDescriptor` record.

**`encryption.py`** — DPAPI (`ProtectedData`) var; `KeyProvider` zənciri, `key_id` ilə açar versiyalaşdırma/rotasiya, `EnvironmentKeyProvider`, `ensure_machine_key` yoxdur.

**`face_matcher.py`** — dlib landmark, göz/ağız/baş hərəkəti gesture təsdiqi (`_blink_detected`, `_smile_detected`, `_head_turn_detected`), keyfiyyət balı (`_sharpness_factor`, `_brightness_factor`, `_clipping_factor`, `_contrast_factor`), göz üzrə hizalama (`_align_by_eyes`) — heç biri köçürülməyib. `FaceEncoder.cs` ONNX embedding-dir, funksional paritet vermir.

**Sessiya/throttle davamlılığı:** `IAuthSessionStore` interfeysi mövcuddur, lakin **implementasiyası yoxdur və layihədə heç yerdən istifadə olunmur** (ölü interfeys). PIN və üz throttle-ı yalnız `InMemoryPinThrottle` ilə — proses restart-ında brute-force sayğacı sıfırlanır.

---

# 2. Konkurrensiya (28 fayl · 2 ✅ / 11 ⚠️ / 15 ❌)

Kamera, thread, async/await, singleton, kilid, background servis, bufer, saga, DI/event infrastrukturu, bağlantı hovuzu.

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `infrastructure/kiosk/camera.py` (548) | `Infrastructure/FaceControl/CameraManager.cs`, `Camera/WindowsCameraDeviceEnumerator.cs` | ⚠️ |
| `infrastructure/kiosk/watchdog.py` | — | ❌ |
| `presentation/background_task.py` | — | ❌ |
| `presentation/stall_monitor.py` | `UI/Services/PerformanceMonitor.cs` | ⚠️ |
| `infrastructure/offline/buffer.py` (782) | `Infrastructure/Persistence/SqliteOfflineBuffer.cs` (234) | ⚠️ |
| `infrastructure/offline/sync.py` | `Persistence/OfflineBufferDrainService.cs`, `Database/SupabaseDbSwitchStores.cs:SupabaseOfflineBufferDrain` | ⚠️ |
| `infrastructure/offline/backlog.py` | — | ❌ |
| `infrastructure/storage/upload_queue.py` (1558) | `Storage/SqliteEvidenceUploadQueue.cs`, `EvidenceUploadWorker.cs`, `EvidenceUploadDrainService.cs` | ⚠️ |
| `shared/event_bus.py` | `Database/InProcessDomainEventDispatcher.cs` | ⚠️ |
| `shared/saga_orchestrator.py` (692) | — | ❌ |
| `shared/saga_policies.py` | — | ❌ |
| `infrastructure/persistence/saga_repository.py` | — | ❌ |
| `shared/di_container.py` | `Microsoft.Extensions.DependencyInjection` (`UI/App.xaml.cs`) | ⚠️ |
| `infrastructure/realtime/channel.py` | — | ❌ |
| `infrastructure/realtime/supabase_transport.py` | — | ❌ |
| `infrastructure/persistence/connection.py` (1305) | `Database/TenantScopedNpgsqlSession.cs`, `NpgsqlDataSourceExtensions.cs` | ⚠️ |
| `infrastructure/persistence/connection_types.py` | `Vendor/VendorDataSource.cs` | ⚠️ |
| `infrastructure/persistence/dsn.py` | `Database/SupabasePermissionService.cs:DsnConverter` | ⚠️ |
| `application/use_cases/job_runner.py` | `Core/UseCases/JobRunnerUseCase.cs` | ✅ |
| `infrastructure/persistence/scheduled_job_repository.py` | `SupabaseWave3Repositories.cs:SupabaseScheduledJobRepository` | ✅ |
| `infrastructure/erp/sync_worker.py` | — | ❌ |
| `infrastructure/plugins/sandbox.py` | — | ❌ |
| `infrastructure/timekeeping/ntp.py` | — | ❌ |
| `infrastructure/timekeeping/server_time.py` | — | ❌ |
| `infrastructure/timekeeping/clock.py` | `Database/SystemClock.cs` | ⚠️ |
| `presentation/controllers/camera_queue.py` | — | ❌ (ikinci sahə: U) |
| `presentation/controllers/ui_feedback.py` | — | ❌ |
| `shared/runtime.py` | — | ❌ |

## 2.1 Sahə 2 üzrə əsas qeydlər

**Kamera modeli C#-da DAHA TƏHLÜKƏSİZDİR.** `CameraManager.cs` `Channel<CameraRequest>` ilə tək-sahib (single-owner) modelə keçib; Python `OpenCvCameraCapture` kilid + `camera_executor()` hovuzu işlədirdi. Bu, miqrasiyanın hədəflədiyi konkurrensiya problem sinfi üçün müsbətdir. Çatışan: `UnavailableFaceEngine` fallback və `camera_available()` probe.

**Saga infrastrukturu tam yoxdur.** `grep -rl "Saga" --include=*.cs` yalnız `Fine.cs`/`FineStatus.cs`/`IFineRepository.cs`-də şərh olaraq keçir. `SagaStep`, `StepExecution`, `SagaResult`, `ReconciliationPolicy`, `SagaPendingReconciliationEvent`, `InMemorySagaStateRepository`, `SagaOrchestrator` — heç birinin qarşılığı yoxdur. Kompensasiya məntiqi `AttendanceApprovalUseCase.cs`, `BulkOperationsUseCase.cs`, `LeaveVerificationUseCase.cs` daxilinə səpələnib. Nəticə: yarımçıq qalmış çoxaddımlı əməliyyat restart-dan sonra bərpa edilə bilmir və uzlaşdırma (reconciliation) növbəsi yoxdur.

**Vaxt zənciri qırılıb.** `SystemClock.cs` `IServerClock`-u implementasiya edir, lakin lokal maşın saatını qaytarır. `SntpClient`, `NtpDriftChecker`, `ServerTimeService`, `PostgresServerTimeProbe`, `ServerAnchor` — heç biri yoxdur (`grep Sntp/DriftCheck/ServerTimeService` → 0). Bu, CLAUDE.md-nin «cərimə həmişə VERIFIED vaxta əsaslanır, operatorun klik vaxtına yox» qaydasının texniki təməlini aradan qaldırır.

**Donma aşkarlanması yoxdur.** `PerformanceMonitor.cs` render/FPS izləyir; Python `StallMonitor` + `MainThreadWatchdog`-un əsas thread donma (hang threshold) aşkarlaması köçürülməyib — bu, məhz Python-dan qaçmağa səbəb olan simptomdur.

**Realtime yoxdur.** `LiveUpdateChannel` və `SupabaseRealtimeTransport` köçürülməyib; C#-da yalnız `SupabaseService.cs`-də «Realtime» sözü şərhdə keçir. Ekranlar canlı yenilənmir, yalnız manual refresh.

---

# 3. İnteqrasiyalar (85 fayl · 37 ✅ / 30 ⚠️ / 18 ❌)

Supabase/Postgres, Telegram, 1C ERP, Google Drive, Webhook, e-poçt, lisenziya, yeniləmə.

## 3.1 Persistence — repozitoriyalar (40 fayl · 20 ✅ / 13 ⚠️ / 7 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `persistence/announcement_repository.py` | `Database/SupabaseAnnouncementRepository.cs` | ✅ |
| `persistence/annual_leave_repository.py` | `Database/SupabaseAnnualLeaveRepository.cs` | ✅ |
| `persistence/attrition_repository.py` | `SupabaseWave3Repositories.cs:SupabaseAttritionRiskScoreRepository` + `SupabaseAttritionSignalProvider` | ✅ |
| `persistence/behavior_repositories.py` | `SupabaseWave3Repositories.cs:SupabaseBehaviorBaselineRepository` + `SupabaseCheckInHistoryReader` | ✅ |
| `persistence/benchmark_repository.py` | `SupabaseOpsRepositories.cs:SupabaseBenchmarkMetricProvider` | ✅ |
| `persistence/branding_repository.py` | `Database/SupabaseTenantBrandingRepository.cs` | ✅ |
| `persistence/break_usage_repository.py` | — | ❌ |
| `persistence/bulk_operations_repository.py` | — | ❌ |
| `persistence/catalog_repositories.py` (727) | `SupabaseOpsRepositories.cs:SupabaseCatalogRepository`, `SupabaseTaskRepository.cs`, `SupabasePointsEntryRepository.cs` | ⚠️ |
| `persistence/config_repositories.py` (951) | `SupabaseSystemLimits.cs`, `SupabasePermissionService.cs`, `SupabaseShiftPlanningRepository.cs`, `SupabaseFirstRunSetupStores.cs` | ⚠️ |
| `persistence/device_repository.py` | `Database/SupabaseDeviceStore.cs` | ✅ |
| `persistence/employee_document_repository.py` | `Database/SupabaseEmployeeDocumentRepository.cs` | ✅ |
| `persistence/exception_repositories.py` | — | ❌ |
| `persistence/executive_digest_repository.py` | `SupabaseOpsRepositories.cs:SupabaseExecutiveDigestRepository` | ✅ |
| `persistence/export_correction_repository.py` | `SupabaseWave3Repositories.cs:SupabaseExportCorrectionRepository` | ✅ |
| `persistence/face_repository.py` (698) | `Database/SupabaseEmbeddingStore.cs` | ⚠️ |
| `persistence/field_report_repositories.py` | — | ❌ |
| `persistence/fine_review_repository.py` | `SupabaseOpsRepositories.cs:SupabaseFineBatchQueries` | ⚠️ |
| `persistence/hr_lifecycle_v2_repositories.py` | `Database/SupabaseEmployeeTransferRepository.cs` | ⚠️ |
| `persistence/mappers.py` | (hər repo öz `Map…` metodunu daşıyır) | ⚠️ |
| `persistence/migration.py` | `SupabaseDbSwitchStores.cs:{NpgsqlDatabaseMigrator,SupabaseMigrationEventLog,SupabaseReadOnlyModeController}` | ⚠️ |
| `persistence/notification_repositories.py` | — | ❌ |
| `persistence/open_shift_repository.py` | `Database/SupabaseOpenShiftRepository.cs` | ✅ |
| `persistence/overtime_repositories.py` | `SupabaseOpsRepositories.cs:SupabaseOvertimeLogRepository` + `SupabaseWorkedHoursProvider` | ✅ |
| `persistence/performance_review_repository.py` | `SupabaseWave3Repositories.cs:SupabasePerformanceReviewRepository` | ✅ |
| `persistence/platform_repositories.py` | `SupabasePluginRegistry.cs`, `SupabaseBackupRepository.cs:SupabaseBackupCatalog` | ⚠️ |
| `persistence/pos_policy_repository.py` | `SupabaseOpsRepositories.cs:SupabasePosThresholdRepository` | ✅ |
| `persistence/preferences.py` | `Preferences/FileThemeSettingsStore.cs` | ⚠️ |
| `persistence/provisioning.py` | `Database/TenantProvisioningSql.cs` | ⚠️ |
| `persistence/report_repositories.py` | `Database/SupabaseMonthlyReportFactsProvider.cs` | ✅ |
| `persistence/repositories.py` (1798) | `SupabaseEmployeeDirectory.cs`, `SupabasePositionRepository.cs`, `SupabaseLeaveRequestRepository.cs`, `SupabaseAttendanceStores.cs`, `SupabaseFineRepository.cs` | ⚠️ |
| `persistence/resilience_repositories.py` | `Database/SupabaseShiftHandoffNoteRepository.cs` | ⚠️ |
| `persistence/staffing_repositories.py` | `SupabaseStaffingPatternRepository.cs` (+`SupabaseStaffingHistoryProvider`), `SupabaseCampaignPeriodRepository` | ✅ |
| `persistence/support_repositories.py` | `SupabaseWave3Repositories.cs:SupabaseSupportTicketRepository` + `SupabaseSupportThrottleRepository` | ✅ |
| `persistence/sync_conflict_repository.py` | `SupabaseOpsRepositories.cs:SupabaseSyncConflictRepository` | ✅ |
| `persistence/telegram_repositories.py` | `Database/SupabaseTelegramConfigRepository.cs` | ✅ |
| `persistence/tenant_argument_audit.py` | — | ❌ (Python AST dev aləti) |
| `persistence/webhook_repositories.py` | `Database/SupabaseWebhookRepository.cs` | ✅ |
| `persistence/whats_new_repositories.py` | — | ❌ |
| `persistence/workflow_repositories.py` (518) | `Database/SupabaseShiftSwapRepository.cs` | ⚠️ |

**Qeydlər:**
- `catalog_repositories.py` — `WorkMode`/`FineType`/`Task`/`SalesPoints` var; **`RewardRepository` (mükafat kataloqu) ❌**.
- `config_repositories.py` — `SystemLimits`, `PermissionFlagRepository`, `ShiftRepository`, `StoreWriter`, `TenantProvisioning` var; `FeatureToggles` və `LeaveTypeRepository` `SupabaseCatalogRepository` içində qismən; **`CameraAssignmentRepository` ❌**.
- `face_repository.py` — yalnız `SupabaseEmbeddingStore`. **`FaceVerificationLogRepository`, `FaceExemptionRepository`, `FaceStoreScopeRepository` ❌** (`grep FaceStoreScope/FaceThrottle` → 0).
- `hr_lifecycle_v2_repositories.py` — transfer var; **offboarding checklist + checklist template repo-ları ❌**.
- `repositories.py` — 7 repodan 5-i. **`PostgresOpenFineExposureReader` və `PostgresOffboardingSignalReader` ❌**. `IEmployeeRepository`-nin YALNIZ `InMemoryEmployeeRepository` implementasiyası var; `SupabaseEmployeeDirectory` ayrı interfeysdir (`IEmployeeDirectory`).
- `resilience_repositories.py` — handoff var; **`BreakGlassRepository` ❌**.
- `workflow_repositories.py` — 4 repodan 1-i. **`DailyAttendanceSheetRepository`, `AttendanceFactProvider`, `FineAppealRepository` ❌**.
- `mappers.py` — mərkəzi mapper yoxdur; hər repo öz map-ini daşıyır (dublikasiya/uzaqlaşma riski).

## 3.2 ERP / 1C (9 fayl · 0 ✅ / 6 ⚠️ / 3 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `erp/connector_base.py` | `Integrations/OneC/HttpOneCConnector.cs` (ortaq `IOneCConnector`) | ⚠️ |
| `erp/one_c_connector.py` (504) | `HttpOneCConnector.cs` (74) + `ErpConnectionTesters.cs:HttpOneCConnectionTester` | ⚠️ |
| `erp/com_connector.py` (707) | `HttpOneCConnector.cs:ComOneCConnector` (13 sətr) + `ComOneCConnectionTester` | ⚠️ |
| `erp/file_exchange_connector.py` (599) | `HttpOneCConnector.cs:FileExchangeConnector` (15 sətr) + `FileExchangeConnectionTester` | ⚠️ |
| `erp/servers.py` (721) | `Database/SupabaseErpServerRepository.cs` | ⚠️ |
| `erp/sales.py` | `SupabaseOpsRepositories.cs:SupabaseSalesReviewQueueRepository` | ⚠️ |
| `erp/matching.py` | — | ❌ |
| `erp/health.py` | — | ❌ |
| `erp/system_health.py` (516) | — | ❌ |

**Qeyd — bu sahə görünəndən zəifdir.** C# tərəfdə üç konnektor tipinin **yalnız bağlantı TESTİ** implementasiya olunub (`ErpConnectionTesters.cs`, 382 sətr). Faktiki satış çəkmə məntiqi — OData sorğusu, səhifələmə, `SyncCursor` idarəsi, `OneCSaleRecord` parse-ı — heç bir konnektorda yoxdur (`HttpOneCConnector.cs` cəmi 74 sətrdir, üç sinif üçün). `grep OneCSaleRecord/SyncCursor` → 0. Nəticədə **1C-dən satış məlumatı ümumiyyətlə çəkilmir**, satış–işçi uyğunlaşdırması (`SalesMatcher`, `normalize_name`, `name_similarity`) yoxdur, dövri sinxronizasiya (`ErpSyncManager`) yoxdur.

## 3.3 Storage / Google Drive (7 fayl · 7 ✅)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `storage/connections.py` | `Storage/SupabaseDriveConnectionRepository.cs`, `DriveProviderFactory.cs` | ✅ |
| `storage/drive_api.py` | `Storage/DriveApiClient.cs` | ✅ |
| `storage/folder_resolver.py` | `Storage/DriveFolderResolver.cs` (+`InMemoryDriveFolderCache`, `PostgresDriveFolderCache`) | ✅ |
| `storage/google_drive.py` | `Storage/GoogleDriveStorageProvider.cs`, `EvidencePayloadValidator.cs` | ✅ |
| `storage/image_cache.py` | `Storage/ImageFileCache.cs` | ✅ |
| `storage/oauth_flow.py` | `Storage/DriveOAuthFlow.cs`, `DriveOAuthClientStore.cs` | ✅ |
| `storage/quota_monitor.py` | `Storage/DriveQuotaMonitor.cs`, `LogDriveQuotaNotifier.cs` | ✅ |

**Bu, miqrasiyanın ən tam köçürülmüş bloku-dur** — 7/7 faylın funksional qarşılığı var, üstəlik `DriveScopeFactory.cs` və `MonthlyFineReportPublisher.cs` əlavə edilib.

## 3.4 Bildirişlər (4 fayl · 0 ✅ / 2 ⚠️ / 2 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `notifications/telegram.py` (445) | `Integrations/TelegramSupportBot.cs` (63) | ⚠️ |
| `notifications/notifier.py` (593) | `Notifications/LogBasedOpsNotifiers.cs` (86) | ⚠️ |
| `notifications/email.py` | — | ❌ |
| `notifications/crash_reporter.py` | — | ❌ |

**Qeyd:** `LogBasedOpsNotifiers.cs` adından göründüyü kimi yalnız `ILogger`-ə yazır. Python-dakı `PostgresNotifier` (bildiriş növbəsi, status yazısı, backoff) və `EmailFallbackDispatcher` yoxdur → **istifadəçiyə heç bir bildiriş çatmır**. `TelegramSupportBot.cs` yalnız göndərir; `TelegramReplyPoller` (cavabların qəbulu) yoxdur → dəstək söhbəti tək istiqamətlidir. SMTP ümumiyyətlə yoxdur (`grep Smtp` → yalnız `SystemLimitKey` açarı).

## 3.5 Lisenziyalaşdırma (6 fayl · 0 ✅ / 2 ⚠️ / 4 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `licensing/client.py` | `Vendor/MTlsVendorLicenseClient.cs` | ⚠️ |
| `licensing/developer_directory.py` (775) | `UseCases/MasterLicensePanelUseCase.cs`, `Vendor/SupabaseVendorSubscriptionRepository.cs` | ⚠️ |
| `licensing/gateway.py` | — | ❌ |
| `licensing/state_store.py` | — | ❌ |
| `licensing/vendor_maintenance.py` | — | ❌ |
| `licensing/break_glass_reporter.py` | — | ❌ |

**Qeyd:** `MTlsVendorLicenseClient` Python `LicenseClient`-dən texniki olaraq GÜCLÜDÜR (mTLS + sertifikat). Lakin `EncryptedLicenseStateStore` (offline lisenziya vəziyyəti + grace period) yoxdur → internet kəsiləndə tətbiqin davranışı müəyyən deyil. `domain/value_objects/licensing.py`-dəki `evaluate()` qərar mühərriki (restriction-lar, time-drift, ödəniş xəbərdarlığı) də köçürülməyib (bax §4.3).

## 3.6 Yeniləmə, plugin, hesabat, backup (8 fayl · 3 ✅ / 3 ⚠️ / 2 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `updates/verification.py` | `Updates/AutoUpdateService.cs` (WinVerifyTrust P/Invoke) | ✅ |
| `updates/client.py` | `Updates/AutoUpdateService.cs` | ⚠️ |
| `updates/catalog.py` | `Interfaces/IUpdateManifestStore.cs` + `InMemoryUpdateManifestStore` | ❌ |
| `updates/publisher.py` | — | ❌ |
| `plugins/contracts.py` | `Domain/Plugins/Plugin.cs` | ✅ |
| `plugins/signature.py` | `SupabasePluginRegistry.cs:HmacPluginSignatureVerifier` | ⚠️ |
| `reporting/excel.py` | `Reporting/ClosedXmlMonthlyReportWriter.cs`, `Database/ClosedXmlReportExporter.cs` | ✅ |
| `backup/service.py` | `Database/SupabaseBackupRepository.cs:SupabaseBackupOperations` | ⚠️ |

**Qeyd:** `plugins/signature.py` — Python asimmetrik imza + `TrustStore`/`TrustedPublisher` işlədirdi; C# `HmacPluginSignatureVerifier`-ə keçib (`grep TrustStore` → 0). Bu, **təhlükəsizlik modelinin dəyişməsidir**: HMAC paylaşılan sirr tələb edir, publisher açarı ilə doğrulama itir.
`updates/catalog.py` — release kataloqu yalnız `InMemoryUpdateManifestStore`-dur, Supabase mənbəyi yoxdur.
`backup/service.py` — katalog/əməliyyat interfeysi var; gecə `pg_dump` + sha256 doğrulaması olan `NightlyBackupService` yoxdur.

## 3.7 İnteqrasiya use-case-ləri (9) + developer_panel (2) — 7 ✅ / 4 ⚠️

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `use_cases/telegram_config.py` | `UseCases/TelegramConfigUseCase.cs` | ✅ |
| `use_cases/webhook_registry.py` | `UseCases/WebhookRegistryUseCase.cs`, `Integrations/WebhookRegistryService.cs` | ✅ |
| `use_cases/db_switch.py` | `UseCases/DbSwitchUseCase.cs` | ✅ |
| `use_cases/plugin_management.py` | `UseCases/PluginManagementUseCase.cs` | ✅ |
| `use_cases/sales_review_queue.py` | `UseCases/SalesReviewQueueUseCase.cs` | ✅ |
| `use_cases/developer_console.py` | `UseCases/DeveloperConsoleUseCase.cs` | ✅ |
| `use_cases/payment_reminders.py` | `UseCases/PaymentRemindersUseCase.cs` | ✅ |
| `use_cases/erp_connection.py` | `UseCases/ErpConnectionUseCase.cs` | ⚠️ |
| `use_cases/license_status.py` | `UseCases/LicenseStatusUseCase.cs` | ⚠️ |
| `developer_panel/console.py` | `UseCases/MasterLicensePanelUseCase.cs` | ⚠️ |
| `developer_panel/ui.py` | `UI/Views/Master/*` (5 view), `UI/ViewModels/Master/*` (5 VM) | ⚠️ |

`webhook_registry.py`-nin SSRF müdafiəsi (`_is_internal_host`) C#-da da mövcuddur — təsdiqləndi.
`license_status.py` → `LicenseStatusUseCase.cs` var, **lakin `ILicenseTenantRepository` implementasiyasızdır** → runtime-da DI-dan qalxmır.

---

# 4. Biznes-məntiqi (103 fayl · 57 ✅ / 38 ⚠️ / 8 ❌)

Cərimə, xal, icazə balansı, vəziyyət maşınları, hesablamalar, domen qaydaları.

## 4.1 Domain qaydaları (8 fayl · 4 ✅ / 1 ⚠️ / 3 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `domain/attrition_rules.py` | `Domain/Analytics/AttritionRisk.cs` | ✅ |
| `domain/document_rules.py` | `Domain/Compliance/{DocumentRuleEvaluator,DocumentRuleFinding}.cs` | ✅ |
| `domain/labor_rules.py` | `Domain/Compliance/LaborComplianceRule.cs` | ✅ |
| `domain/export_validation.py` | `Domain/Exports/ExportPreflightRule.cs` | ✅ |
| `domain/policies.py` (2347) | `Domain/Policies/{SystemLimitKey,DefaultLimits,LatenessFinePolicy,FineSharePolicy,ISystemLimits}.cs` | ⚠️ |
| `domain/annual_leave_rules.py` (520) | — | ❌ |
| `domain/exception_rules.py` | — | ❌ |
| `domain/work_norm.py` (393) | — | ❌ |

**`policies.py` qeydi:** `SystemLimitKey` enum-u və defolt dəyərləri tam köçüb (`SystemLimitKey.cs` 533 sətr, `DefaultLimits.cs` 264 sətr). `DelayFinePolicy` → `LatenessFinePolicy`-də birləşdirilib və genişləndirilib (`LatenessKind.WorkArrival` yeni funksiyadır). **Çatışmır:** `BreakKind`, `BreakAllowance` (gündəlik fasilə kvotası və `ordinal_az` etiketləri), `LeaveAllowancePolicy`, `LeaveAllowanceSource`. Yoxlama: `grep BreakKind/BreakAllowance/LeaveAllowancePolicy/OrdinalAz --include=*.cs` → 0.

**`annual_leave_rules.py`:** `AnnualLeavePolicy`, `AccrualPeriod`, `LeaveDayCountMode`, `AnnualLeaveEntitlement`, `AnnualLeaveRolloverInput`, `quantize_days`, `_completed_years` — heç biri yoxdur. C#-da yalnız uyğun `SystemLimitKey` açarları (`AnnualLeaveAccrual…`, `AccrualPeriod`, `LeaveDayCountMode`) mövcuddur, **onları oxuyan hesablama kodu yoxdur** — yəni parametrlər Root Control-da görünür, heç bir təsiri yoxdur.

**`work_norm.py`:** `calculate_work_norm`, `daily_norm_hours`, `EmploymentWindow`, `PlannedDay`, `WorkNormRequest` — `grep WorkNorm --include=*.cs` → 0.

**`exception_rules.py`:** `ExceptionRuleRegistry` (qayda plaginləri reyestri, dublikat/mənbə validasiyası) yoxdur; C#-da qaydalar `ExceptionEngineUseCase.cs` daxilində sərt kodlanıb.

## 4.2 Domain entity-lər (20 fayl · 18 ✅ / 2 ⚠️ / 0 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `entities/base.py` | `Domain/AggregateRoot.cs` | ✅ |
| `entities/announcement.py` | `Domain/Announcements/Announcement.cs` | ✅ |
| `entities/appeal.py` | `Domain/Fines/Appeal.cs` | ✅ |
| `entities/attendance_record.py` | `Domain/Attendance/AttendanceRecord.cs` | ✅ |
| `entities/attendance_sheet.py` | `Domain/Attendance/{AttendanceSheet,DailyAttendance,AttendanceStatus}.cs` | ✅ |
| `entities/employee_document.py` | `Domain/Employees/EmployeeDocument.cs` | ✅ |
| `entities/employee_transfer.py` | `Domain/Employees/EmployeeTransferRequest.cs` | ✅ |
| `entities/exception_record.py` | `Domain/Exceptions/ExceptionRecord.cs` | ✅ |
| `entities/field_report.py` | `Domain/FieldReports/FieldReport.cs` | ✅ |
| `entities/fine.py` | `Domain/Fines/{Fine,FineStatus}.cs` | ✅ |
| `entities/leave_request.py` | `Domain/Leaves/{LeaveRequest,LeaveStatus,ManualOverride,MinuteRounding}.cs` | ✅ |
| `entities/offboarding_checklist.py` | `Domain/Offboarding/OffboardingChecklist.cs` | ✅ |
| `entities/open_shift.py` | `Domain/OpenShifts/OpenShiftPosting.cs` | ✅ |
| `entities/performance_review.py` | `Domain/Performance/PerformanceReview.cs` | ✅ |
| `entities/pos_threshold.py` | `Domain/PosThresholds/PosPermissionThreshold.cs` | ✅ |
| `entities/shift.py` | `Domain/Shifts/{ShiftAssignment,ShiftSwapRequest}.cs` | ✅ |
| `entities/shift_handoff.py` | `Domain/ShiftHandoff/ShiftHandoffNote.cs` | ✅ |
| `entities/task.py` | `Domain/Tasks/TaskItem.cs` | ✅ |
| `entities/annual_leave.py` (781) | `Domain/AnnualLeave/{AnnualLeaveRequest,AnnualLeaveBalance}.cs` | ⚠️ |
| `entities/sales_points.py` | `Domain/SalesPoints/{PointsEntry,PointsPeriod,PointsCardSummary}.cs` | ⚠️ |

**Bu, ən yaxşı köçürülmüş blokdur** (18/20 ✅). Qeydlər:
- `annual_leave.py` — `AnnualLeaveRequest` aqreqatı ✅, lakin `AnnualLeaveBalance` C#-da 34 sətrlik sadə `record`-dur; Python-dakı reserve/consume/release davranışı və hadisələri yoxdur.
- `sales_points.py` — `PointsEntry` ✅; **`RewardRedemption` aqreqatı ❌**.

## 4.3 Domain value object-lər (25 fayl · 9 ✅ / 14 ⚠️ / 2 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `vo/behavior_signals.py` | `Domain/Analytics/BehaviorBaseline.cs` | ✅ |
| `vo/executive_digest.py` | `Domain/Digests/ExecutiveDigest.cs` | ✅ |
| `vo/infrastructure.py` | `Domain/Infrastructure/DbEndpoint.cs` | ✅ |
| `vo/money.py` | `Domain/ValueObjects/Money.cs` | ✅ |
| `vo/overtime.py` | `Domain/Overtime/OvertimeRecord.cs` | ✅ |
| `vo/penalty.py` | `Domain/Leaves/LeavePenalty.cs` | ✅ |
| `vo/staffing_signals.py` | `Domain/Staffing/StaffingPatternSuggestion.cs` | ✅ |
| `vo/storage.py` | `Domain/Storage/{StorageValueObjects,StorageExceptions}.cs` | ✅ |
| `vo/support.py` | `Domain/Support/SupportMessage.cs` | ✅ |
| `vo/branding.py` | `Domain/Branding/TenantBranding.cs` | ⚠️ |
| `vo/catalogs.py` | `Domain/Catalog/CatalogItems.cs`, `Offboarding/OffboardingChecklist.cs` | ⚠️ |
| `vo/erp.py` (901) | `Domain/Erp/ErpConnection.cs` (183) | ⚠️ |
| `vo/exception_signals.py` | `Domain/Exceptions/ExceptionRecord.cs` | ⚠️ |
| `vo/export_corrections.py` | `UseCases/ExportPreflightUseCase.cs:ExportCorrection` | ⚠️ |
| `vo/face_recognition.py` (713) | `Domain/Auth/FaceControlPolicy.cs`, `Domain/FaceControl/FaceDuplicate.cs`, `Infrastructure/FaceControl/*` | ⚠️ |
| `vo/field_reports.py` | `Domain/FieldReports/FieldReport.cs` | ⚠️ |
| `vo/gamification.py` | `Domain/SalesPoints/*.cs` | ⚠️ |
| `vo/identifiers.py` (449) | `Domain/Ids/{TypedIds,DeterministicGuid}.cs` | ⚠️ |
| `vo/job_runs.py` | `Domain/Jobs/BackgroundJob.cs` | ⚠️ |
| `vo/licensing.py` (875) | `Domain/Licensing/LicenseStatus.cs` (94) | ⚠️ |
| `vo/scheduling.py` | `Domain/Attendance/AttendanceRecord.cs` (`AssessLateness`) | ⚠️ |
| `vo/time_integrity.py` | `Domain/Attendance/WorkerState.cs:TimeTrustLevel` | ⚠️ |
| `vo/updates.py` | `Interfaces/{IAutoUpdateService,IUpdateManifestStore}.cs` | ⚠️ |
| `vo/notifications.py` | — | ❌ |
| `vo/store_templates.py` | — | ❌ |

**Konkret çatışmalar:**
- `branding.py` — `relative_luminance` / kontrast nisbəti yoxlaması və `_validate_logo` yoxdur (`grep RelativeLuminance/ContrastRatio` → 0) → tenant əlçatan olmayan rəng sxemi təyin edə bilər.
- `erp.py` — `ErpServer`/`ConnectorType`/status ✅. **`ConnectorConfig` (+`is_secret_config_key`), `OneCSaleRecord`, `SyncCursor`, `OneCDocumentMapping`, `MatchResult`, `MatchConfidence` ❌.**
- `face_recognition.py` — **`FaceToleranceBand`, `FaceExemption`, `FaceStoreScope`, `FaceVerificationLogEntry`, `LivenessGesture`, `gesture_pool`, `parse_tolerance`, `FaceArchiveStatus` ❌.**
- `identifiers.py` — 45 tipli ID → `Guid` alias-larına çevrilib; kompilyasiya zamanı ID qarışdırma müdafiəsi zəifləyib.
- `licensing.py` — **`evaluate()` qərar mühərriki, `Restriction`/`RestrictionKind`, `payment_warning`, time-drift məhdudiyyəti, `extend_by_month`, `LicenseSnapshot` ❌** (875 → 94 sətr).
- `scheduling.py` — `assess_lateness` `AttendanceRecord.cs`-ə köçüb ✅; **`TimeRange` VO və `resolve_work_date` (gecə növbəsində iş gününün təyini) ❌**.
- `notifications.py` — `NotificationCategory` kataloqu, `is_critical_category`, `hidden_tenant_categories`, `email_subject`/`email_body` şablonları ❌.

## 4.4 Portlar (1 fayl · 1 ⚠️)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `domain/interfaces/ports.py` (3304, 78 Protocol) | `Core/Interfaces/*.cs` (61 fayl) + use-case daxili interfeyslər | ⚠️ |

**Çatışmayan portlar:** `NtpVerifier`, `EventPublisher`, `RowLockingLeaveRequests`, `RowLockingAttendance`, `RangeScopedFineReader`, `DailyBreakUsageRepository`, `RewardRepository`, `FaceMatcher`, `CameraCapture`, `FaceEmbeddingRepository`, `FaceVerificationLogRepository`, `FaceExemptionRepository`, `FaceStoreScopeRepository`, `CameraAssignmentRepository`, `ExceptionSourceCatalog`, `FieldReportCatalog`, `BulkImportLogRepository`, `StoreTemplateRepository`, `ChecklistItemTemplateRepository`, `VendorBreakGlassReporter`.

`RowLocking*` portlarının olmaması ayrıca risk daşıyır — Python-da `SELECT … FOR UPDATE` bu portlarla ifadə olunurdu; C#-da eyni qorumanın harada olduğu koddan aydın deyil (**əmin deyiləm** — Faza 3-də yoxlanmalıdır).

## 4.5 Biznes use-case-ləri (41 fayl · 26 ✅ / 15 ⚠️ / 0 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `use_cases/announcements.py` | `UseCases/AnnouncementUseCase.cs` | ✅ |
| `use_cases/attrition_risk.py` | `UseCases/AttritionRiskUseCase.cs` | ✅ |
| `use_cases/behavior_baseline.py` | `UseCases/BehaviorBaselineUseCase.cs` | ✅ |
| `use_cases/campaign_periods.py` | `UseCases/CampaignPeriodsUseCase.cs` | ✅ |
| `use_cases/dashboard_layout.py` | `UseCases/DashboardLayoutUseCase.cs`, `Domain/Dashboards/DashboardLayout.cs` | ✅ |
| `use_cases/document_compliance.py` | `UseCases/DocumentComplianceUseCase.cs` | ✅ |
| `use_cases/employee_documents.py` | `UseCases/EmployeeDocumentsUseCase.cs` | ✅ |
| `use_cases/employee_transfer.py` | `UseCases/EmployeeTransferUseCase.cs` | ✅ |
| `use_cases/executive_digest.py` | `UseCases/ExecutiveDigestUseCase.cs` | ✅ |
| `use_cases/face_duplicates.py` | `UseCases/FaceDuplicatesUseCase.cs`, `FraudDetectionUseCase.cs` | ✅ |
| `use_cases/labor_compliance.py` | `UseCases/LaborComplianceUseCase.cs` | ✅ |
| `use_cases/morning_check_in.py` | `UseCases/MorningCheckInUseCase.cs` | ✅ |
| `use_cases/multi_store_benchmark.py` | `UseCases/MultiStoreBenchmarkUseCase.cs` | ✅ |
| `use_cases/offboarding_checklist.py` | `UseCases/OffboardingChecklistUseCase.cs` | ✅ |
| `use_cases/open_shift_market.py` | `UseCases/OpenShiftMarketUseCase.cs` | ✅ |
| `use_cases/overtime_tracking.py` | `UseCases/OvertimeTrackingUseCase.cs` | ✅ |
| `use_cases/pair_correlation.py` | `UseCases/PairCorrelationUseCase.cs`, `Domain/Analytics/PairCorrelation.cs` | ✅ |
| `use_cases/performance_reviews.py` | `UseCases/PerformanceReviewsUseCase.cs` | ✅ |
| `use_cases/pos_threshold.py` | `UseCases/PosThresholdUseCase.cs` | ✅ |
| `use_cases/reporting.py` (863) | `UseCases/ReportingUseCase.cs`, `AttendanceReportUseCase.cs` | ✅ |
| `use_cases/shift_scheduling.py` (1004) | `UseCases/ShiftPlanningUseCase.cs` (636) + `ShiftSwapUseCase.cs` (477) | ✅ |
| `use_cases/staffing_pattern.py` | `UseCases/StaffingPatternUseCase.cs` | ✅ |
| `use_cases/sync_conflicts.py` | `UseCases/SyncConflictsUseCase.cs` | ✅ |
| `use_cases/task_workflow.py` | `UseCases/TaskWorkflowUseCase.cs` | ✅ |
| `use_cases/tenant_branding.py` | `UseCases/TenantBrandingUseCase.cs` | ✅ |
| `use_cases/whats_new.py` | `UseCases/WhatsNewUseCase.cs` | ✅ |
| `use_cases/annual_leave.py` (1215) | `UseCases/AnnualLeaveUseCase.cs` (411) | ⚠️ |
| `use_cases/bulk_operations.py` (948) | `UseCases/BulkOperationsUseCase.cs` (221) | ⚠️ |
| `use_cases/catalog_management.py` | `UseCases/CatalogManagementUseCase.cs` | ⚠️ |
| `use_cases/daily_attendance.py` (543) | `Domain/Attendance/AttendanceSheet.cs` (yalnız domen) | ⚠️ |
| `use_cases/exception_engine.py` (690) | `UseCases/ExceptionEngineUseCase.cs` (158) | ⚠️ |
| `use_cases/export_preflight.py` (777) | `UseCases/ExportPreflightUseCase.cs` (233) | ⚠️ |
| `use_cases/face_control.py` (3410) | `UseCases/FaceControlUseCase.cs` (116) + `Infrastructure/FaceControl/*` | ⚠️ |
| `use_cases/field_reports.py` (912) | `UseCases/FieldReportUseCase.cs` (215) | ⚠️ |
| `use_cases/fine_management.py` (1094) | `UseCases/FineIssuanceUseCase.cs` + `FineManagementUseCase.cs` | ⚠️ |
| `use_cases/fine_review.py` (778) | `UseCases/FineReviewUseCase.cs` (146) | ⚠️ |
| `use_cases/first_run_setup.py` (555) | `UseCases/FirstRunSetupUseCase.cs` (208) | ⚠️ |
| `use_cases/leave_verification.py` (1218) | `UseCases/LeaveVerificationUseCase.cs` (618) | ⚠️ |
| `use_cases/sales_points.py` (921) | `UseCases/SalesPointsUseCase.cs` (289) | ⚠️ |
| `use_cases/shift_handoff.py` | `Domain/ShiftHandoff/ShiftHandoffNote.cs` + repo (ayrıca use-case yox) | ⚠️ |
| `use_cases/support_chat.py` (1295) | `UseCases/SupportChatUseCase.cs` (274) | ⚠️ |

**Metod-səviyyəli konkret çatışmalar (yoxlanmış):**

`annual_leave.py` → C#-da var: `SubmitAsync`, `ApproveAsync`, `ApproveAsSickLeaveAsync`, `RejectAsync`, `CancelApprovedAsync`.
**Yoxdur:** `policy()`, `my_balance()`, `balance_for()`, `list_balances()`, `adjust_balance()`, `pending_inbox()`, `my_requests()`, `return_early()`, `run_year_rollover()`, `_deducted_days()`, `_planned_work_days()`, `_warn_planned_shifts()`, `_ensure_balance()`, `_available_days()`.

`leave_verification.py` → C#-da var: `OpenLeaveAsync`, `ClaimReturnAsync`, `VerifyReturnAsync`, `ApplyOverrideAsync`, `ApproveOverrideAsync`, `RejectOverrideAsync`.
**Yoxdur:** `expire_pending_overrides()`, `escalate_timeouts()`, `break_status()`, `break_overuse_for_day()`, `monthly_usage()`, `_record_break_use()`, `_resolve_allowance()`, `_require_operator_scope()`.

`daily_attendance.py` → C#-da **yalnız domen aqreqatı** (`AttendanceSheet.cs`) və `IDailyAttendanceSheetRepository` interfeysi var. Use-case metodlarının HEÇ BİRİ yoxdur: `open_sheet`, `pending_sheets`, `annotate_line`, `save_draft_note`, `confirm`, `reopen`, `worked_days_in_period`. `AttendanceApprovalUseCase.cs` FƏRQLİ axındır (səhər check-in təsdiqi).

`face_control.py` → 8 use-case/qaydadan ~2-si. **Yoxdur:** `FaceReEnrollmentUseCase`, `FaceControlExemptionUseCase`, `FaceLockReleaseUseCase`, `FaceVerificationLogRetentionUseCase`, `FaceMismatchExceptionRule`, `OverdueFaceEnrollmentRule`, `FaceEnrollmentGrace`, `BiometricConsentRecorder`.

`fine_management.py` → `ManualFineUseCase` ✅ (`FineIssuanceUseCase`). **Yoxdur:** `FineAppealUseCase` (etiraz vermə/qərar) və `UnansweredFineAppealRule`.

`fine_review.py` → qərar qeydi var. **Yoxdur:** `PublishResult`/aylıq dərc axını, `_StuckFineScan`, `OverdueFineReviewRule`, `HeldFineForInactiveEmployeeRule`.

`bulk_operations.py` → toplu deaktivasiya var. **Yoxdur:** CSV import (parse/preview/report, `CsvRowError`, `BulkImportPreview`, `BulkImportReport`) və bütün `StoreTemplateUseCase`.

`sales_points.py` → xal əməliyyatları var. **Yoxdur:** `PointsDisputeView` (xal mübahisələri) və `ResetNoticeResult`.

## 4.6 Digər (8 fayl · 0 ✅ / 5 ⚠️ / 3 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `application/root_limits.py` | `Domain/Policies/{DefaultLimits,ISystemLimits}.cs` | ⚠️ |
| `infrastructure/config/limits.py` | `Database/SupabaseSystemLimits.cs` | ⚠️ |
| `shared/exceptions.py` | dağınıq: `DomainRuleException`, `StoreScopeViolationException`, `TenantMismatchException`, `SchedulerException`, `StorageException` | ⚠️ |
| `shared/logger.py` (467) | `Microsoft.Extensions.Logging` | ⚠️ |
| `src/main.py` (952) | `UI/App.xaml.cs` (2225) | ⚠️ |
| `shared/text.py` | — | ❌ |
| `shared/data_paths.py` | — | ❌ |
| `shared/installation.py` | — | ❌ |

**`shared/logger.py`** — `redact()` (sirlərin log-dan çıxarılması), `JsonFormatter`, `LogChannel` (APP/SECURITY/AUDIT ayrımı), `_usable_log_dir` fallback köçürülməyib. Sirr sızması riski.

**`src/main.py`** — startup var. **Yoxdur:** `run_self_check()` və onun 8 yoxlaması (`_check_saga_registry`, `_check_event_bus`, `_check_pending_reconciliation`, `_check_encryption`, `_check_pepper`, `_check_migrations`, `_check_schema_file`, `_check_dotenv`) və CLI alt-əmrləri (`--developer-panel`, `--scheduled-jobs`, `--watchdog`).

**`shared/exceptions.py`** — vahid `KompasOSError` iyerarxiyası (+`user_message` sahəsi, istifadəçiyə göstərilən mətn) yoxdur; C#-da hər modul öz exception-unu təyin edir → istifadəçiyə göstərilən mesajların vahidliyi itir.

---

# 5. UI/Naviqasiya (124 fayl · 11 ✅ / 50 ⚠️ / 63 ❌)

## 5.1 Presentation nüvəsi (6 fayl · 1 ✅ / 2 ⚠️ / 3 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `presentation/navigation.py` | `Services/{INavigationService,NavigationService}.cs` + `RouteAccessPolicy` | ✅ |
| `presentation/app.py` (6649) | `UI/App.xaml.cs` (2225), `Services/NavigationService.cs`, `Database/PostgresStartupRouteResolver.cs` | ⚠️ |
| `presentation/composition.py` (4814) | `UI/App.xaml.cs` DI qeydiyyatı | ⚠️ |
| `presentation/plugin_surface.py` | — | ❌ |
| `presentation/preview_data.py` (2236) | — | ❌ (dev alət) |
| `presentation/preview_screens.py` (1126) | — | ❌ (dev alət) |

`App.xaml.cs`-də 44 marşrut `nav.Register(route, viewType, RouteAccessPolicy…)` ilə qeyd olunub — `RouteAccessPolicy` (PreAuth / AuthenticatedOnly / RootOnly) rol qapısı ilə. Bu, «görmək = icazə var» qaydasını struktur səviyyəsində qoruyur — **müsbət**.
`composition.py`-dəki `classify_connection_failure` (startup xətasının təsnifatı və istifadəçiyə düzgün mesaj) köçürülməyib.

## 5.2 Kontrollerlər (53 fayl · 8 ✅ / 15 ⚠️ / 30 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `controllers/audit_log.py` | `ViewModels/Audit/AuditLogViewerViewModel.cs` | ✅ |
| `controllers/catalog_admin.py` | `ViewModels/Catalog/CatalogManagementViewModel.cs` | ✅ |
| `controllers/dashboard_builder.py` | `ViewModels/Dashboard/DashboardBuilderViewModel.cs` | ✅ |
| `controllers/erp_servers.py` | `ViewModels/Erp/ErpConnectionViewModel.cs`, `Views/Erp/ErpServerEditWindow.xaml.cs` | ✅ |
| `controllers/plugin_admin.py` | `ViewModels/Plugins/{PluginManagementViewModel,PluginInstallWizardViewModel}.cs` | ✅ |
| `controllers/sales_review.py` | `ViewModels/SalesReview/SalesReviewQueueViewModel.cs` | ✅ |
| `controllers/support_inbox.py` | `ViewModels/Support/SupportInboxViewModel.cs` | ✅ |
| `controllers/sync_conflicts.py` | `ViewModels/SyncConflicts/SyncConflictsViewModel.cs` | ✅ |
| `controllers/backup_admin.py` | `ViewModels/Backup/BackupAccessViewModel.cs` | ⚠️ |
| `controllers/connection_settings.py` | `Security/ConfigManager.cs` + `ViewModels/RecoveryViewModel.cs` | ⚠️ |
| `controllers/employee_documents.py` | `ViewModels/Documents/EmployeeDocumentsViewModel.cs` | ⚠️ |
| `controllers/infrastructure.py` | `ViewModels/DbSwitch/DbSwitchViewModel.cs` | ⚠️ |
| `controllers/kiosk.py` (715) | `ViewModels/{KioskShellViewModel,KioskViewModel}.cs` | ⚠️ |
| `controllers/kiosk_self_service.py` (611) | `ViewModels/Kiosk/EmployeeHomeViewModel.cs`, `Services/Kiosk/EmployeeHomeDataLoader.cs` | ⚠️ |
| `controllers/pos_threshold.py` | `ViewModels/PosThresholds/PosThresholdViewModel.cs` | ⚠️ |
| `controllers/profile.py` | `ViewModels/Profile/EmployeeProfileViewModel.cs` | ⚠️ |
| `controllers/recovery_console.py` (753) | `ViewModels/RecoveryViewModel.cs` (97) | ⚠️ |
| `controllers/report_export.py` (976) | `ViewModels/Reports/MonthlyReportsViewModel.cs` (617) | ⚠️ |
| `controllers/root_control.py` (1186) | `ViewModels/RootControlViewModel.cs` (486) | ⚠️ |
| `controllers/screen_data.py` (4059) | hər VM-in öz `LoadAsync`-i | ⚠️ |
| `controllers/settings.py` | `Services/ThemeService.cs`, `ViewModels/Shared/ThemeToggleViewModel.cs` | ⚠️ |
| `controllers/user_admin.py` | `ViewModels/Users/UserManagementViewModel.cs`, `Views/Users/NewEmployeeWindow.xaml.cs` | ⚠️ |
| `controllers/user_status_filter.py` | `UserManagementViewModel` daxili filtr | ⚠️ |
| `controllers/announcements.py` | — | ❌ |
| `controllers/annual_leave.py` | — | ❌ |
| `controllers/attrition_risk.py` | — | ❌ |
| `controllers/break_glass.py` | — | ❌ |
| `controllers/bulk_operations.py` | — | ❌ |
| `controllers/checklist_templates.py` | — | ❌ |
| `controllers/daily_roster.py` | — | ❌ |
| `controllers/devices.py` | — | ❌ |
| `controllers/drive_connection.py` (511) | — | ❌ |
| `controllers/exceptions.py` | — | ❌ |
| `controllers/face_control.py` (862) | — | ❌ |
| `controllers/field_reports.py` (632) | — | ❌ |
| `controllers/fine_appeals.py` | — | ❌ |
| `controllers/fine_entry.py` | — | ❌ |
| `controllers/fine_review.py` (711) | — | ❌ |
| `controllers/notifications.py` | — | ❌ |
| `controllers/open_shift.py` (600) | — | ❌ |
| `controllers/performance_review.py` | — | ❌ |
| `controllers/plugin_page.py` | — | ❌ |
| `controllers/points_disputes.py` | — | ❌ |
| `controllers/sales_points.py` | — | ❌ |
| `controllers/shift_handoff.py` | — | ❌ |
| `controllers/shift_matrix.py` | — | ❌ |
| `controllers/shift_swaps.py` | — | ❌ |
| `controllers/shift_window.py` | — | ❌ |
| `controllers/support_chat.py` | — | ❌ (işçi tərəfi; admin inbox var) |
| `controllers/tasks.py` | — | ❌ |
| `controllers/transfer_requests.py` | — | ❌ |
| `controllers/user_lifecycle.py` (598) | — | ❌ |
| `controllers/whats_new.py` | — | ❌ |

**`screen_data.py` qeydi (4059 sətr):** Python-da bütün ekranların məlumat yükləməsi bir mərkəzi `ScreenDataBinder`-də idi; `SectionResult`/`SectionFailure` ilə **hər bölmə müstəqil xəta izolyasiyasına** malik idi (bir bölmə uğursuz olsa, ekranın qalanı işləyirdi). C#-da bu naxış YOXDUR — hər VM öz `LoadAsync`-ini daşıyır və bölmə-səviyyəli xəta banneri (`report_section_error`) köçürülməyib.

## 5.3 Ekranlar (30 fayl · 2 ✅ / 11 ⚠️ / 17 ❌)

| Python faylı (daxilindəki ekranlar) | C# qarşılığı | Vəziyyət |
|---|---|---|
| `screens/support_inbox.py` | `Views/Support/SupportInboxView` | ✅ |
| `screens/sync_conflicts.py` | `Views/SyncConflicts/SyncConflictsView` | ✅ |
| `screens/base.py` (`Screen`, `ContentSwitcher`, section-error banner) | `Views/Shared/{EmptyState,LoadingOverlay}` | ⚠️ |
| `screens/fine_review.py` (729) | `Views/Fines/FinesReviewView` | ⚠️ |
| `screens/group_a_entry.py` (1548) — `SplashScreen`, `AdminLoginScreen`, `FirstRunWizard`, `FatalStartupScreen`, `ConnectionSettingsScreen` | `Views/Shared/SplashWindow`, `Views/Login/LoginView`, `Views/Onboarding/FirstRunSetupWizard`, `Views/Recovery/RecoveryView` | ⚠️ |
| `screens/group_a_kiosk.py` (1754) — `PinPadScreen`, `PinDots`, `KioskOnboardingOverlay`, `EmployeeHomeScreen` | `Views/Kiosk/{KioskPinPadView,KioskMainView,EmployeeHomeView,KioskWindow,BreakPinDialog}` | ⚠️ |
| `screens/group_c.py` (3505) — `DashboardScreen`, `PermissionMatrixScreen`, `UsersScreen`, `ShiftPlanningScreen`, `DailyRosterScreen`, `ShiftSwapScreen` + 7 dialoq | `Views/Admin/AdminDashboardView`, `Positions/FlagGridWindow`, `Users/UserManagementView`+`NewEmployeeWindow`, `Shared/ChangePasswordWindow` | ⚠️ |
| `screens/group_d.py` (3352) — `ErpServersScreen`, `ServerConnectionWizard`, `BackupScreen`, `HealthScreen`, `AuditScreen`, `SettingsScreen`, `DriveConnectionScreen`, `RootControlScreen` | `Views/Erp/*`, `Backup/BackupAccessView`, `Audit/AuditLogViewerView`, `RootControl/RootControlCenterView` | ⚠️ |
| `screens/group_f.py` (1393) — `TasksScreen`, `SalesPointsScreen`, `FineAppealScreen`, `FineAppealInboxScreen`, `UnassignedSalesScreen` + 3 dialoq | `Views/SalesReview/SalesReviewQueueView` (yalnız `UnassignedSales`) | ⚠️ |
| `screens/group_g.py` — `NotificationPanel`, `ProfileScreen` | `Views/Profile/EmployeeProfileView` | ⚠️ |
| `screens/group_h.py` (1563) — `CatalogScreen`×3, `ReportExportScreen`, `ExportCorrectionDialog`, `HelpCenterScreen` | `Views/Catalog/CatalogManagementView`, `Reports/MonthlyReportsView`, `Shared/HelpPopupWindow` + `Services/HelpTopicRegistry.cs` | ⚠️ |
| `screens/group_i.py` (1356) — `InfrastructureScreen`, `DashboardBuilderScreen`, `PluginScreen`, `PluginPageScreen`, `ExceptionsScreen` | `Views/DbSwitch/DbSwitchView`, `Dashboard/DashboardBuilderView`, `Plugins/PluginManagementView` | ⚠️ |
| `screens/recovery_console.py` | `Views/Recovery/RecoveryView` | ⚠️ |
| `screens/group_b.py` (1280) — `OperatorQueueScreen`, `ManualTimeOverrideDialog`, `PhotoDropZone`, `FineEntryScreen` | — | ❌ |
| `screens/group_e.py` — `SupportChatWidget`, `LicenseInactiveScreen` | — | ❌ |
| `screens/announcements.py` | — | ❌ |
| `screens/annual_leave.py` | — | ❌ |
| `screens/attrition_risk.py` | — | ❌ |
| `screens/break_glass.py` | — | ❌ |
| `screens/bulk_operations.py` (730) | — | ❌ |
| `screens/checklist_templates.py` | — | ❌ |
| `screens/devices.py` | — | ❌ |
| `screens/face_control.py` (1224) | — | ❌ |
| `screens/field_reports.py` (998) | — | ❌ |
| `screens/offboarding_checklist.py` | — | ❌ |
| `screens/open_shift.py` | — | ❌ |
| `screens/performance_review.py` | — | ❌ |
| `screens/shift_handoff.py` | — | ❌ |
| `screens/transfer_requests.py` | — | ❌ |
| `screens/whats_new.py` | — | ❌ |

**`group_b.py` tam çatışmır** — bu, kamera operatorunun gündəlik iş yeridir: canlı növbə, əl ilə vaxt override dialoqu, foto yükləmə zonası, cərimə daxiletmə. C#-da heç bir qarşılığı yoxdur (`ls | grep -i "OperatorQueue\|LiveQueue\|FineEntry"` → 0).

**`group_d.py`-dən çatışan 3 ekran:** `HealthScreen` (sistem sağlamlığı), `SettingsScreen` (tənzimləmələr), `DriveConnectionScreen` (Google Drive bağlantısı) — hər üçü `ls ViewModels/ Views/ | grep -i "Health\|Settings\|DriveConnection"` → 0.

## 5.4 Shell (5 fayl · 4 ⚠️ / 1 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `shell/admin_shell.py` | `ViewModels/ShellViewModel.cs`, `Controls/HaulixShell/{AppHeader,AppSidebar,AppStatusBar}` | ⚠️ |
| `shell/kiosk.py` | `Views/Kiosk/KioskWindow.xaml.cs` | ⚠️ |
| `shell/menu.py` (799, `build_default_registry`) | `App.xaml.cs`-də 44 `nav.Register(...)` + `ShellViewModel.NavItem` | ⚠️ |
| `shell/window.py` (`FramelessWindow`) | `Views/MainWindow.xaml.cs` | ⚠️ |
| `shell/native_chrome.py` (637, Win32 hit-test) | — | ❌ (WPF öz chrome-unu daşıyır) |

## 5.5 i18n (3 fayl · 3 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `i18n/translator.py` | — | ❌ |
| `i18n/catalog_az.py` | — | ❌ |
| `i18n/text.py` (`az_upper`) | — | ❌ |

**Qeyd:** C#-da bütün mətnlər XAML və kod içində Azərbaycanca sərt kodlanıb; `.resx` və ya başqa lokallaşdırma mexanizmi yoxdur (`grep I18n/Translator --include=*.cs` → 0). Əgər məhsul yalnız Azərbaycan dilində qalacaqsa, bu problem deyil. **Bu qərarın verilib-verilmədiyini koddan müəyyən edə bilmirəm — əmin deyiləm.** `az_upper` (İ/ı hərflərinin düzgün böyüdülməsi) isə dildən asılı olmayaraq lazımdır və yoxdur.

## 5.6 Theme (5 fayl · 3 ⚠️ / 2 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `theme/tokens.py` (673) | `Themes/*.xaml` resurs açarları | ⚠️ |
| `theme/qss.py` (1660) | `Themes/{LiquidGlass,BentoCard}.xaml` + WPF Style-lar | ⚠️ |
| `theme/manager.py` | `Services/ThemeService.cs`, `Preferences/ThemeMode.cs` | ⚠️ |
| `theme/fonts.py` | — | ❌ |
| `theme/transition.py` | — | ❌ |

Dizayn sistemi tam yenidən yazılıb (QSS → XAML + Bento/LiquidGlass/Haulix). Python-dakı `_assert_themes_are_parallel()` qoruyucusunun (açıq/tünd temaların token dəstlərinin eyni olmasını yoxlayır) C# qarşılığı yoxdur → temalar arasında token uyğunsuzluğu sükutla qala bilər.

## 5.7 Widgets (22 fayl · 15 ⚠️ / 7 ❌)

| Python faylı | C# qarşılığı | Vəziyyət |
|---|---|---|
| `widgets/brand_assets.py` | `assets/` + `Views/Shared/AvatarControl` | ⚠️ |
| `widgets/buttons.py` (765) | `Themes/*.xaml` Style-ları, `Controls/HaulixShell/AppSidebar` | ⚠️ |
| `widgets/charts.py` | LiveChartsCore + `Controls/ChartAxisDefaults.cs` | ⚠️ |
| `widgets/data_table.py` | WPF `DataGrid` + `Controls/Converters.cs` | ⚠️ |
| `widgets/forms.py` | XAML Style-ları | ⚠️ |
| `widgets/help_hint.py` | `Views/Shared/{HelpButton,HelpPopupWindow}` | ⚠️ |
| `widgets/icons.py` (538) | MaterialDesignThemes `PackIcon` | ⚠️ |
| `widgets/logo.py` | `assets/` | ⚠️ |
| `widgets/metrics.py` | `Themes/*.xaml` ölçü token-ləri | ⚠️ |
| `widgets/page_header.py` | `Controls/HaulixShell/AppHeader` | ⚠️ |
| `widgets/primitives.py` (945) | `Controls/BentoGrid/BentoCard`, `LiquidGlass/GlassPanel`, `Views/Shared/*` | ⚠️ |
| `widgets/sidebar.py` (628) | `Controls/HaulixShell/AppSidebar` | ⚠️ |
| `widgets/states.py` | `Views/Shared/{EmptyState,LoadingOverlay}` | ⚠️ |
| `widgets/title_bar.py` | `Views/MainWindow.xaml.cs` chrome | ⚠️ |
| `widgets/toggle.py` | `Views/Shared/ThemeToggleButton`, WPF `ToggleButton` | ⚠️ |
| `widgets/live_clock.py` | — | ❌ |
| `widgets/focus_ring.py` | — | ❌ (WPF `FocusVisualStyle` native) |
| `widgets/layout_utils.py` | — | ❌ (WPF layout native) |
| `widgets/multi_select.py` | — | ❌ |
| `widgets/responsive.py` | — | ❌ (WPF `VisualStateManager`) |
| `widgets/safe_text.py` | — | ❌ (WPF tooltip native) |
| `widgets/worker_status.py` | — | ❌ |

**`live_clock.py` istisnadır** — o, sadə widget deyil: server vaxtını və `TimeTrustLevel` etibar göstəricisini (tooltip ilə) kiosk ekranında göstərir. Bu, məhsul funksiyasıdır və §2-dəki server-vaxt boşluğu ilə birbaşa bağlıdır.

---

# 6. ❌ ÇATIŞMIR — tam siyahı, təsir dərəcəsinə görə (113 fayl)

## 6.1 KRİTİK — təhlükəsizlik və ya audit bütövlüyü pozulur (14 fayl)

| # | Python faylı | İtən nə var |
|---|---|---|
| 1 | `infrastructure/timekeeping/server_time.py` | Server vaxtı anchor-u yoxdur → «VERIFIED time» mənbəyi yoxdur; cərimə operator klik vaxtına əsaslanır (CLAUDE.md pozuntusu) |
| 2 | `infrastructure/timekeeping/ntp.py` | Saat sürüşməsi aşkarlanmır; manipulyasiya edilmiş maşın saatı görünməz qalır |
| 3 | `infrastructure/persistence/auth_session_repository.py` | Sessiyalar DB-də saxlanmır; uzaqdan ləğv və çoxcihazlı nəzarət mümkün deyil |
| 4 | `infrastructure/persistence/pin_throttle_repository.py` | PIN brute-force sayğacı restart-da sıfırlanır |
| 5 | `infrastructure/persistence/face_throttle_repository.py` | Üz tanıma throttle-ı restart-da sıfırlanır |
| 6 | `infrastructure/persistence/security_event_repository.py` | Təhlükəsizlik hadisələri davamlı saxlanmır (yalnız in-memory) |
| 7 | `domain/value_objects/credentials.py` | PIN/username/e-poçt validasiyası mərkəzsizdir; hər çağırış yerində təkrarlanmalıdır |
| 8 | `presentation/controllers/session_guard.py` | Idle/absolute timeout UI-da tətbiq olunmur — açıq qalmış kiosk sessiyası bağlanmır |
| 9 | `infrastructure/security/face_matcher.py` | Canlılıq (liveness) yoxlaması yoxdur → foto ilə aldatma müdafiəsi zəifdir |
| 10 | `shared/saga_orchestrator.py` | Çoxaddımlı əməliyyat yarımçıq qalarsa geri qaytarılmır |
| 11 | `shared/saga_policies.py` | Uzlaşdırma siyasətləri yoxdur |
| 12 | `infrastructure/persistence/saga_repository.py` | Saga vəziyyəti davamlı deyil → restart-dan sonra bərpa mümkün deyil |
| 13 | `infrastructure/kiosk/watchdog.py` | Kiosk prosesi çökərsə avtomatik qalxmır |
| 14 | `infrastructure/licensing/state_store.py` | Offline lisenziya vəziyyəti yoxdur → internet kəsiləndə davranış müəyyən deyil |

## 6.2 YÜKSƏK — böyük funksional blok itir (49 fayl)

**Üz nəzarəti (4):** `controllers/face_control.py`, `controllers/face_login.py`, `controllers/face_setup.py`, `screens/face_control.py`

**Cərimə və növbə əməliyyatı (7):** `screens/group_b.py`, `controllers/camera_queue.py`, `controllers/fine_entry.py`, `controllers/fine_appeals.py`, `controllers/fine_review.py`, `controllers/points_disputes.py`, `controllers/sales_points.py`

**Növbə planlaması (6):** `controllers/daily_roster.py`, `controllers/shift_swaps.py`, `controllers/shift_window.py`, `controllers/shift_matrix.py`, `controllers/shift_handoff.py`, `screens/shift_handoff.py`

**Biznes qaydaları (5):** `domain/work_norm.py`, `domain/annual_leave_rules.py`, `domain/exception_rules.py`, `domain/value_objects/notifications.py`, `domain/value_objects/store_templates.py`

**Repozitoriya boşluqları (7):** `persistence/break_usage_repository.py`, `persistence/bulk_operations_repository.py`, `persistence/exception_repositories.py`, `persistence/field_report_repositories.py`, `persistence/notification_repositories.py`, `persistence/whats_new_repositories.py`, `infrastructure/offline/backlog.py`

**1C/ERP (4):** `erp/matching.py`, `erp/sync_worker.py`, `erp/health.py`, `erp/system_health.py`

**Bildiriş (2):** `notifications/email.py`, `notifications/crash_reporter.py`

**Lisenziya/vendor (3):** `licensing/gateway.py`, `licensing/vendor_maintenance.py`, `licensing/break_glass_reporter.py`

**Yeniləmə dərci (2):** `updates/catalog.py`, `updates/publisher.py`

**Plugin (3):** `plugins/sandbox.py`, `presentation/plugin_surface.py`, `controllers/plugin_page.py`

**Realtime (2):** `realtime/channel.py`, `realtime/supabase_transport.py`

**Digər UI kontrollerləri (4):** `controllers/drive_connection.py`, `controllers/exceptions.py`, `controllers/user_lifecycle.py`, `controllers/field_reports.py`

## 6.3 ORTA — ayrıca ekran itir (29 fayl)

**Kontrollerlər (14):** `controllers/{announcements, annual_leave, attrition_risk, break_glass, bulk_operations, checklist_templates, devices, notifications, open_shift, performance_review, support_chat, tasks, transfer_requests, whats_new}.py`

**Ekranlar (14):** `screens/group_e.py` (`SupportChatWidget` + `LicenseInactiveScreen`), `screens/{announcements, annual_leave, attrition_risk, break_glass, bulk_operations, checklist_templates, devices, field_reports, offboarding_checklist, open_shift, performance_review, transfer_requests, whats_new}.py`

**Widget (1):** `widgets/live_clock.py` (server vaxtı + etibar göstəricisi)

*Yoxlama: 14 + 49 + 29 + 21 = 113 ✓*

## 6.4 AŞAĞI / PROBLEM DEYİL — platforma fərqi və ya dev alət (21 fayl)

Bu fayllar C#-da **ayrıca qarşılıq tələb ETMİR** — ya .NET/WPF platforması onları native olaraq təmin edir, ya da onlar Python-a xas dev alətləridir.

| Python faylı | Niyə problem deyil |
|---|---|
| `presentation/background_task.py` | Qt thread pool wrapper-i; .NET-də `async`/`await` + `Task` native |
| `presentation/controllers/ui_feedback.py` | Qt event loop flush; WPF Dispatcher native |
| `shared/runtime.py` | PyInstaller freeze/bundle yol həlli; .NET-də `AppContext.BaseDirectory` |
| `shared/data_paths.py` | Yol həlli; C#-da `Environment.SpecialFolder` ilə inline |
| `shared/installation.py` | Quraşdırma UUID-si; `WindowsMachineIdentity.cs` əhatə edir |
| `shared/text.py` | Kiçik string util (`normalise_decision_text`) |
| `presentation/preview_data.py` | Yalnız dizayn preview-u üçün test datası |
| `presentation/preview_screens.py` | Yalnız dizayn preview-u |
| `persistence/tenant_argument_audit.py` | Python AST ilə kod borcunu skan edən dev alət |
| `shell/native_chrome.py` | Qt üçün Win32 hit-test; WPF `WindowChrome` native |
| `theme/fonts.py` | Qt font qeydiyyatı; WPF resource font native |
| `theme/transition.py` | Qt animasiya köməkçisi; WPF `Storyboard` native |
| `widgets/focus_ring.py` | WPF `FocusVisualStyle` native |
| `widgets/layout_utils.py` | Qt layout təmizləmə; WPF layout native |
| `widgets/multi_select.py` | Qt `QComboBox` genişlənməsi; WPF `ComboBox`+`CheckBox` native |
| `widgets/responsive.py` | Breakpoint helper; WPF `VisualStateManager` native |
| `widgets/safe_text.py` | Qt tooltip escape; WPF native |
| `widgets/worker_status.py` | Sadə enum |
| `i18n/translator.py` | Yalnız çoxdilli dəstək tələb olunarsa lazımdır — **əmin deyiləm** |
| `i18n/catalog_az.py` | eyni |
| `i18n/text.py` | eyni (lakin `az_upper` İ/ı çevirməsi hər halda lazımdır) |

**Nəticə: 113 ❌ faylın 21-i platforma fərqi/dev alətidir. REAL boşluq = 92 fayl.**

---

# 7. «Python-da yoxdur, C#-da var» — yeni əlavələr (səhv deyil)

## 7.1 Vendor / Master paneli — tamamilə yeni domen (20+ fayl)

`Domain/Vendor/{KillSwitchOrder,TenantSubscription,UpdateBroadcast,VendorTelemetry}.cs`
`Infrastructure/Vendor/{MTlsVendorLicenseClient,CertificateMasterAuthGuard,SupabaseVendorSubscriptionRepository,SupabaseVendorTelemetryRepository,VendorDataSource,InMemoryVendorStores}.cs`
`UseCases/{MasterLicensePanelUseCase,VendorTelemetryUseCase}.cs`
`Interfaces/{IMasterAuthGuard,IVendorLicenseClient,IVendorSubscriptionRepository,IVendorTelemetryRepository}.cs`
`UI/ViewModels/Master/*` (5) + `UI/Views/Master/*` (5)

Yoxlama: `grep -rli "kill_switch\|killswitch" --include=*.py` → 0. Yəni **kill-switch və broadcast konsepsiyası Python-da mövcud deyildi**. Telemetriya Python-da `licensing/` daxilində var idi, amma ayrıca domen kimi modelləşdirilməmişdi.

## 7.2 Yeni biznes funksiyaları

| C# faylı | Qeyd |
|---|---|
| `UseCases/PayslipUseCase.cs` + `QuestPdfPayslipRenderer.cs` + `InMemoryPayslipDataStore.cs` | Əmək haqqı vərəqəsi — Python-da `payslip` sözü heç yerdə keçmir |
| `UseCases/CanaryRolloutUseCase.cs` + `InMemoryAppVersionStore` | Python-da canary yalnız `updates/publisher.py` daxilində idi |
| `Domain/Policies/LatenessFinePolicy.cs` — `LatenessKind.WorkArrival` | **İşə gecikmə cəriməsi** — Python-da `late_minutes` qeyd olunurdu, pul tərəfi YOX idi |
| `UseCases/FraudDetectionUseCase.cs` | Python `face_duplicates` + `pair_correlation`-ın birləşdirilmiş forması (konsolidasiya, yeni funksiya deyil) |
| `UseCases/{PermissionRequestUseCase,PermissionApprovalUseCase,ReturnConfirmationUseCase}.cs` | `leave_verification.py`-ın alternativ, sadələşdirilmiş modeli. **Diqqət: `LeaveVerificationUseCase.cs` ilə paralel/dublikat axındır; hansının canlı olduğu koddan aydın deyil — əmin deyiləm, Faza 3-də aydınlaşdırılmalıdır** |

## 7.3 Arxitektura təkmilləşdirmələri (Python-da implicit idi, indi açıqdır)

| C# faylı | Nə verir |
|---|---|
| `Domain/Auth/{TenantScope,StoreScope,TenantMismatchException,StoreScopeViolationException}.cs` | Tenant/mağaza izolyasiyası tip səviyyəsində modelləşdirilib — Python-da implicit idi |
| `Core/Infrastructure/TenantScopedRepositoryBase.cs` + `Database/TenantScopedNpgsqlSession.cs` | RLS tenant konteksti bütün repolarda mərkəzləşdirilib |
| `Services/INavigationService.cs:RouteAccessPolicy` | Marşrut səviyyəsində rol qapısı — «görmək = icazə var» qaydası struktur olaraq təmin olunur |
| `Domain/Auth/{FaceControlPolicy,DeadlockCriticalFlags}.cs` | Siyasətlərin açıq modelləşdirilməsi |
| `Domain/Ids/DeterministicGuid.cs` | Deterministik ID yaradılması (idempotentlik üçün) |
| `Infrastructure/FaceControl/CameraManager.cs` | Channel-əsaslı tək-sahib kamera modeli — Python kilid modelindən daha təhlükəsizdir |

## 7.4 Kamera seçimi UI-ı (yeni)

`Domain/Devices/{CameraDevice,ICameraDeviceEnumerator,ICameraSelectionStore}.cs`, `Camera/{FileCameraSelectionStore,WindowsCameraDeviceEnumerator}.cs`, `ViewModels/Camera/CameraPickerViewModel.cs`, `Views/Camera/CameraPickerView`.
Python-da kamera indeksi ENV dəyişənindən oxunurdu (`_camera_index()` — `composition.py:4520`), istifadəçi seçicisi yox idi.

## 7.5 Dizayn sistemi — tamamilə yeni (19 fayl + 2 XAML tema)

`Controls/BentoGrid/*` (5), `Controls/LiquidGlass/*` (6), `Controls/HaulixShell/*` (7), `Controls/Converters.cs`, `Themes/{BentoCard,LiquidGlass}.xaml`, `Views/Shared/{BentoDemoView,GlassDemoView,HaulixDemoView}`.
Yoxlama: `grep -rli "bento\|liquid.glass\|haulix" --include=*.py` → 0.

## 7.6 Test/dev skafoldu (Python-da qarşılığı yoxdur, məqsədli)

`Database/InMemory*.cs` (13 fayl, ~3200 sətr), `UI/LocalAdapters/*` (4), `Security/{AuthServiceStub,SessionServiceStub}.cs`, `Database/PermissionServiceStub.cs`, `FaceControl/FaceControlServiceStub.cs`, `Views/Placeholder/ComingSoonView.xaml.cs`.

## 7.7 Digər

`Security/TotpVerifier.cs` (Python-da TOTP `authentication.py` daxilində idi — yerdəyişmə), `Services/HelpTopicRegistry.cs`, `Preferences/{IThemeSettingsStore,FileThemeSettingsStore,ThemeMode}.cs`, `Database/PositionSchemaResolver.cs` (sxem uyğunlaşdırma köməkçisi), `Storage/DriveScopeFactory.cs`, `Storage/MonthlyFineReportPublisher.cs`.

---

# 8. Struktur riski: implementasiyasız interfeyslər

`KompasOS.Core/Interfaces`-də təyin olunmuş, lakin **heç bir implementasiyası olmayan** interfeyslər.
Yoxlama metodu: hər `public interface I…` üçün `: … I<Ad>` daşıyan `class`/`record` axtarışı.

## 8.1 Use-case tərəfindən TƏLƏB OLUNUR, implementasiyası YOXDUR (8)
Bu interfeyslər konstruktor arqumentidir → uyğun use-case DI-dan qalxa bilməz.

| Interfeys | Onu tələb edən use-case |
|---|---|
| `IExceptionRepository` | `ExceptionEngineUseCase` |
| `IFieldReportRepository` | `FieldReportUseCase` |
| `IBreakGlassRepository` | `BreakGlassUseCase` |
| `IOffboardingChecklistRepository` | `OffboardingChecklistUseCase` |
| `IWhatsNewRepository` | `WhatsNewUseCase` |
| `ILicenseTenantRepository` | `LicenseStatusUseCase` |
| `IEmployeeCompensationStore` | `BulkOperationsUseCase` |
| `IVendorAuditLog` | `MasterLicensePanelUseCase` |

## 8.2 Ölü interfeyslər — nə implementasiya, nə də istifadə var (4)

`IAttendanceRepository`, `IAttendanceFactProvider`, `IDailyAttendanceSheetRepository`, `IAuthSessionStore`.

## 8.3 Yalnız InMemory implementasiyası olan (istehsalat üçün hazır deyil)

`IEmployeeRepository` → yalnız `InMemoryEmployeeRepository`
`IPinThrottle` → yalnız `InMemoryPinThrottle`
`ISessionManager` → yalnız `InMemorySessionManager`
`ISecurityEventRecorder` → yalnız `InMemorySecurityEventRecorder`
`IUpdateManifestStore` → yalnız `InMemoryUpdateManifestStore`

---

# 9. Faza 1-in ən vacib 6 tapıntısı

1. **«VERIFIED time» zənciri qırılıb.** `server_time.py` + `ntp.py` + `time_integrity.py`-nin hesablama hissəsi köçürülməyib; `SystemClock.cs` lokal maşın saatını qaytarır. Bu, CLAUDE.md-nin danışılmaz qaydasının (`max(0, delay) * 2 + requested`, VERIFIED vaxt üzərində) texniki təməlini aradan qaldırır.

2. **12 Core interfeysi işlək deyil** — 8-i use-case tərəfindən tələb olunur amma implementasiyasızdır, 4-ü ölü koddur. Yəni ExceptionEngine, FieldReport, BreakGlass, Offboarding, WhatsNew, LicenseStatus, BulkOperations və MasterLicensePanel use-case-ləri hazırda runtime-da qurula bilməz.

3. **Saga infrastrukturu tam yoxdur** (3 fayl). Kompensasiya məntiqi use-case-lərə səpələnib; yarımçıq əməliyyatın bərpası və uzlaşdırma növbəsi yoxdur — bu, məhz miqrasiyanın hədəflədiyi konkurrensiya risk sinifidir.

4. **UI-ın 51%-i köçürülməyib** (124-dən 63 ❌; platforma fərqləri çıxılandan sonra 49 real boşluq). Ən böyük itki: `group_b.py` bütövlükdə — kamera operatorunun canlı növbəsi, əl ilə vaxt override dialoqu və cərimə daxiletmə ekranı.

5. **Bildiriş kanalları log-a düşür.** `LogBasedOpsNotifiers.cs` yalnız `ILogger`-ə yazır; Postgres bildiriş növbəsi, SMTP və Telegram cavab qəbulu yoxdur → istifadəçiyə heç bir bildiriş çatmır.

6. **1C inteqrasiyası yalnız bağlantı testidir.** Üç konnektor tipi üçün 382 sətrlik test kodu var, lakin faktiki satış çəkmə (OData sorğusu, `SyncCursor`, `OneCSaleRecord`), satış–işçi uyğunlaşdırması və dövri sinxronizasiya yoxdur.

---

**Faza 1 tamamlandı.** Faza 2/3-ə keçilməyib. Heç bir kod faylı yaradılmayıb və dəyişdirilməyib.
