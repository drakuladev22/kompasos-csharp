# FAZA 3 — İnteqrasiyalar üzrə Senior Audit

**Tarix:** 2026-08-31
**Sahə:** `RECONCILIATION_PHASE1.md` §3 «İnteqrasiyalar» (85 Python faylı)
**Metod:** yalnız kod. Python mənbəyi `C:\Users\Drakula\Desktop\KompasOS\src`, C# mənbəyi
`C:\Users\Drakula\Desktop\kompasos c#\src`, canlı sxem faktları
`C:\ProgramData\KompasOS\schema-snapshot.json` (106 `kompasos.*` cədvəl, 1262 sütun, 22 enum,
231 `system_limits` açarı, 282 indeks).
**Dəyişiklik:** heç bir fayl dəyişdirilməyib. Canlı bazaya sorğu göndərilməyib — yalnız
snapshot faylı oxunub.

**SPEC / docs / RECONCILIATION_REPORT.md istifadə olunmayıb.** `RECONCILIATION_PHASE1.md`
yalnız fayl→fayl xəritəsi kimi oxunub.

---

## 0. Metod qeydi — mexaniki yoxlamalar

Üç skript bütün 515 `.cs` faylı üzərində işlədilib:

1. **Cədvəl adları:** hər `kompasos.<ad>` istinadı snapshot-dakı 106 cədvəl + 22 enum tipi ilə
   tutuşdurulub.
2. **`INSERT`/`UPDATE` sütunları:** sütun siyahıları və `SET x = …` təyinatları çıxarılıb,
   `columns` ilə tutuşdurulub.
3. **`SELECT` sütunları:** yalnız tək-cədvəlli, alias-sız, funksiyasız `SELECT` blokları
   (mühafizəkar — nəticələr **aşağı hədd**dir, faktiki say daha çoxdur).

Hər avtomatik tapıntı sonra əl ilə fayl:sətir oxunmaqla təsdiqlənib. Şərh sətirlərindəki
adlar (məs. `kompasos.tenants` haqqında xəbərdarlıq şərhləri) tapıntı sayılmayıb.

---

## 1. SƏHV SQL AD CƏDVƏLİ — MÖVCUD OLMAYAN CƏDVƏLLƏR (`42P01`)

Aşağıdakılar **icra olunan SQL**-dədir (şərh deyil) və canlı sxemdə **yoxdur**.

| # | C# fayl:sətir | İstifadə olunan ad | Canlı sxemdə gözlənilən | Nəticə |
|---|---|---|---|---|
| T1 | `Database/SupabaseOpsRepositories.cs:103,134,174,204,244,274,314` | `kompasos.catalog_items` | belə cədvəl YOXDUR; ayrı-ayrı `work_modes`, `fine_types`, `leave_types`, `rewards` | `EnsureTableAsync` (`:76-86`) `NotSupportedException` atır → **bütün kataloq (iş rejimi / cərimə növü / icazə növü) oxunmur və yazılmır** |
| T2 | `Database/SupabaseWave3Repositories.cs:103,110,113-116,139,161` | `kompasos.scheduled_jobs` | `scheduled_job_runs`, `app_scheduled_job_runs` | planlayıcı icarəsi (`Acquire`) heç vaxt alınmır → **fon işləri işləmir** |
| T3 | `Database/SupabaseDbSwitchStores.cs:58,81,112,120` | `kompasos.db_endpoints` | belə cədvəl YOXDUR (`store_server_mapping` var) | DB switch axını (`:163-176` throw) |
| T4 | `Database/SupabaseDbSwitchStores.cs:335,361,388` | `kompasos.read_only_flags` | belə cədvəl YOXDUR | read-only rejim (miqrasiya pəncərəsi) tətbiq olunmur |
| T5 | `Database/SupabaseDbSwitchStores.cs:456,483` | `kompasos.offline_buffer` | belə cədvəl YOXDUR | `SupabaseOfflineBufferDrain` (`:493-504` throw) |
| T6 | `Database/SupabaseOpsRepositories.cs:728,797,820,848` | `kompasos.sales_review_queue` | `sales_transactions` | satış uyğunlaşdırma növbəsi oxunmur |
| T7 | `Database/SupabaseOpsRepositories.cs:1453,1472` | `kompasos.payment_reminders_log` | yalnız `v_license_payment_reminders` **view**-u var | ödəniş xatırlatmalarının idempotentlik jurnalı |
| T8 | `Database/SupabaseOpsRepositories.cs:1750` | `kompasos.exception_records` | `exceptions` | istisna sayğacı |
| T9 | `Database/SupabaseOpsRepositories.cs:1888` | `kompasos.points_entries` | `points_ledger` | xal hesabatı |
| T10 | `Database/SupabaseWave3Repositories.cs:1710` | `kompasos.shifts` | `shift_assignments` | növbə pəncərəsi oxunmur |
| T11 | `Database/SupabaseWave3Repositories.cs:1003,1026` | `kompasos.dashboard_layouts` | belə cədvəl YOXDUR | dashboard düzümü saxlanmır |
| T12 | `Database/SupabaseWave3Repositories.cs:1099` | `kompasos.face_embeddings` | `face_embedding_history` (+ `employees.face_embedding`) | üz vektoru oxunmur |
| T13 | `Database/SupabaseWave3Repositories.cs:1350,1381` | `kompasos.behavior_baselines` | `employee_behavior_baseline` | davranış bazası |
| T14 | `Database/SupabaseErpServerRepository.cs:166,207,273` | `kompasos.erp_server_backups` | `erp_server_config_backups` | ERP server nüsxəsi |
| T15 | `Database/SupabasePositionRepository.cs:254,262,277` | `kompasos.role_permissions` | `position_permissions` | **vəzifə→icazə yazısı** |
| T16 | `Database/PostgresAttendanceEventLogger.cs:94,108` | `kompasos.attendance_events` | belə cədvəl YOXDUR (`attendance_records` var) | giriş/çıxış audit izi (bax K1) |
| T17 | `Database/SupabaseBackupRepository.cs:281` | `kompasos.backup_restore_events` | belə cədvəl YOXDUR (`backup_records` var) | bərpa hadisəsi yazılmır |
| T18 | `Database/SupabaseWave3Repositories.cs:662` | `kompasos.record_support_message_throttle(...)` funksiyası | snapshot-da funksiya siyahısı yoxdur — **təsdiqlənə bilmədi** | dəstək throttle-ı |

**T15 xüsusi qeyd:** `RECONCILIATION_PHASE1.md` giriş qeydində «səhv sütun adı RBAC-ı aylarla
sınıq saxlamışdı» deyilir. `SupabasePositionRepository.cs:254-277` eyni sinifdən yeni bir
haldır — `role_permissions` yerinə `position_permissions` olmalıdır.

---

## 2. SƏHV SQL AD CƏDVƏLİ — MÖVCUD OLMAYAN SÜTUNLAR (`42703`)

| # | C# fayl:sətir | Cədvəl | İstifadə olunan sütun | Canlı sxemdə olan |
|---|---|---|---|---|
| C1 | `Database/SupabaseAuditLog.cs:81` | `audit_logs` | `subject_id` | `actor_id`, `entity_id` (`subject_id` YOXDUR) |
| C2 | `Database/SupabaseEmployeeCredentialsStore.cs:77` | `employees` | `totp_secret`, `failed_pin_attempts` | `pin_failed_attempts`; `totp_secret` ümumiyyətlə YOXDUR |
| C3 | `Database/SupabaseEmployeeCredentialsStore.cs:111` | `employees` | `failed_pin_attempts` | `pin_failed_attempts` |
| C4 | `Integrations/WebhookRegistryService.cs:46` | `webhook_endpoints` | `url`, `max_per_minute` | `target_url`; `max_per_minute` YOXDUR |
| C5 | `Database/SupabaseWebhookRepository.cs:52,118,125,127` | `webhook_endpoints` | `secret_mask`, `secret_updated_at` | yalnız `secret_encrypted` |
| C6 | `Database/SupabaseTelegramConfigRepository.cs:70,126,129` | `telegram_config` | `token_mask`, `secret_encrypted` | `bot_token_encrypted` |
| C7 | `Database/SupabaseTelegramConfigRepository.cs:117-118` | `telegram_config_history` | `token_mask`, `is_active`, `updated_by`, `archived_at` | `bot_token_encrypted`, `replaced_by`, `replaced_at` |
| C8 | `Database/SupabaseErpServerRepository.cs:49-50,114,126-127,168,171` | `erp_servers` | `password_mask`, `password_updated_at` | `password_encrypted`, `connector_config_encrypted` |
| C9 | `Database/SupabasePluginRegistry.cs:45,113` | `plugins` | `capabilities`, `digest`, `installed_by`, `installed_at`, `last_changed_by`, `last_changed_at` | `manifest`, `approved_by`, `approved_at`, `created_at`, `package_path` |
| C10 | `Database/SupabaseDbSwitchStores.cs:562-564` | `db_migration_events` | `event_id`, `source_kind`, `destination_kind`, `started_at` | `id`, `source_target`, `destination_target`, `created_at` |
| C11 | `Database/SupabaseDbSwitchStores.cs:599` | `db_migration_events` | `buffer_flushed`, `ended_at` | `pending_buffer_flushed`; `ended_at` YOXDUR |
| C12 | `Database/SupabaseWave3Repositories.cs:409,450,541` | `support_tickets` | `urgent` | `is_urgent` |
| C13 | `Database/SupabaseWave3Repositories.cs:766` | `performance_reviews` | `ratings` | `ratings_json` |
| C14 | `Database/SupabaseWave3Repositories.cs:1482,1512` | `attrition_risk_scores` | `factors` | `factors_json` |
| C15 | `Database/SupabaseWave3Repositories.cs:623` | `support_chat_throttle` | `lockout_until` | (bu adda sütun yoxdur) |
| C16 | `Database/SupabaseOpsRepositories.cs:1565` | `executive_digest_config` | `metrics` | `metrics_included` |
| C17 | `Database/SupabaseFirstRunSetupStores.cs:313` | `license_tenants` | `name`, `contact_email`, `self_hosted` | `tenant_name`, `company_contact_email`; `self_hosted` YOXDUR |
| C18 | `Database/SupabaseFirstRunSetupStores.cs:81` | `employees` | `pin_change_required` | `must_change_password` |
| C19 | `Database/SupabaseBackupRepository.cs:223` | `backup_records` | `retention_days` | `retention_until` |
| C20 | `Database/SupabaseStaffingPatternRepository.cs:88` | `staffing_pattern_suggestions` | `iso_weekday` | `weekday` |
| C21 | `Database/SupabasePositionRepository.cs:226` | `positions` | `effective_system_role` | (belə sütun yoxdur; `code`, `priority`, `is_store_tier` var) |

> Qeyd: `SELECT` skaneri qəsdən mühafizəkardır (JOIN-li, alias-lı, funksiyalı sorğular
> atlanıb) — yuxarıdakı siyahı **aşağı həddi** göstərir.

---

## 3. ƏSAS TAPINTI CƏDVƏLİ

Risk: **Kritik** / **Yüksək** / **Orta** / **Aşağı**.
A = Python ilə uyğunluq · B = müstəqil düzgünlük.

| # | C# fayl:sətir | Python qarşılığı | A/B | Tapıntı | Konkret nümunə (necə sınır) | Risk |
|---|---|---|---|---|---|---|
| K1 | `Database/PostgresAttendanceEventLogger.cs:105-125` | `infrastructure/persistence/repositories.py` (attendance) | **B** | `kompasos.attendance_events` sxemdə yoxdur (T16) → `probe.TableExists=false` → `INSERT` **tamamilə atlanır**, istisna atılmır, offline bufer də işə düşmür. Yalnız `LogInformation(... persisted=false)`. Sinif başlığı «`attendance_records`-a fallback» vəd edir — kodda belə fallback **yoxdur**. | İşçi 09:00-da giriş edir. Log-da `ATTENDANCE CheckIn … persisted=False` yazılır, DB-də sətir yoxdur, UI uğur göstərir. Ayın sonunda davamiyyət hesabatı boş. | **Kritik** |
| K2 | `Database/SupabaseAuditLog.cs:80-86` | `infrastructure/persistence/audit.py` | **B** | `INSERT INTO kompasos.audit_logs (action, subject_id, tenant_id)` — `subject_id` sütunu yoxdur (C1). Hər audit yazısı `42703` ilə atır; sətir 78 şərhi istisnanı bilərəkdən yuxarı buraxır. | Hər icazə dəyişikliyi / DB switch / manual override cəhdi audit yazısında çökür → use-case rollback olur və ya istifadəçi anlaşılmaz xəta görür. CLAUDE.md «hər override immutable audit log-a yazılır» qaydası **tam sınıqdır**. | **Kritik** |
| K3 | `Database/SupabaseEmployeeCredentialsStore.cs:109-119` | `application/use_cases/authentication.py::PinHandshakeUseCase.register_failure` | **B** | `SET failed_pin_attempts = @f` — canlı sütun `pin_failed_attempts` (C3). Oxu tərəfi (`:77`) də `totp_secret`, `failed_pin_attempts` istəyir (C2). | Səhv PIN daxil edilir → sayğacı artırmaq üçün `UPDATE` `42703` atır. Sinif özü fail-closed seçib (`:104-105` şərh), yəni **PIN yoxlaması ümumiyyətlə çökür** və ya sayğac heç vaxt artmır → brute-force kilidi işləmir. | **Kritik** |
| K4 | `Integrations/TelegramSupportBot.cs:31,33,34` | `notifications/telegram.py` | **A+B** | `_root.GetAsync(..., "telegram_notifications_enabled" / "telegram_bot_token" / "telegram_chat_id")` — bu açarların heç biri `system_limits`-də yoxdur. Canlı bazadakı 231 açarın **hamısı BÖYÜK HƏRFLƏdir** (`TELEGRAM_NOTIFY_MODE`, `TELEGRAM_POLL_INTERVAL_SECONDS`, `TELEGRAM_REQUEST_TIMEOUT_SECONDS`). | `enabled` həmişə `false` → `:32` **`return null`, heç bir log belə yazılmır**. Telegram inteqrasiyası tamamilə ölüdür və bunu heç kim görmür. | **Kritik** |
| K5 | `Integrations/OneC/HttpOneCConnector.cs:15-20, 29-33, 42-46` | `erp/one_c_connector.py` (504), `com_connector.py` (707), `file_exchange_connector.py` (599) | **A** | Üç konnektorun `SyncSalesPointsAsync`-i `LogInformation("…sinxron başladı")` yazıb `Task.CompletedTask` qaytarır. OData sorğusu, səhifələmə, `SyncCursor`, parse — heç biri yoxdur. | Çağıran istisna almadığı üçün sinxronizasiyanı **uğurlu** sayır. 1C-dən satış heç vaxt gəlmir, amma heç bir xəta göstərilmir → xal/mükafat hesablaması səssizcə sıfır qalır. | **Kritik** |
| K6 | `Database/SupabaseErpServerRepository.cs:111-147` | `erp/servers.py` | **A+B** | `INSERT`/`UPDATE` yalnız `password_mask` + `password_updated_at` yazır (C8). Canlı sxemdəki `password_encrypted` və `connector_config_encrypted` sütunlarına **heç vaxt yazılmır**. | Admin 1C parolunu daxil edir → yalnız maska saxlanılır (üstəlik sütun yoxdur → `42703`). Parol bərpa oluna bilmədiyi üçün 1C-yə autentifikasiya **heç vaxt mümkün deyil**. | **Kritik** |
| K7 | `Database/SupabaseOpsRepositories.cs:76-86` + T1 | `persistence/catalog_repositories.py` | **B** | `kompasos.catalog_items` yoxdur → `NotSupportedException`. Üç kataloqun (iş rejimi, cərimə növü, icazə növü) 7 metodu da bu qapıdan keçir. | Cərimə vermə ekranı «cərimə növü» siyahısını yükləyə bilmir → **cərimə verilə bilmir**. | **Kritik** |
| K8 | `Database/SupabaseLeaveRequestRepository.cs:257-269`; `SupabaseFineRepository.cs:212-218` | `persistence/repositories.py` | **B** | `ON CONFLICT (id) DO UPDATE SET …` **şərtsizdir** — status qapısı, versiya (`xmin`/optimistic) və ya `WHERE` yoxdur. Konflikt aşkarlanmır, sadəcə üzərinə yazılır. | İki kamera operatoru eyni `leave_request`-i eyni anda təsdiqləyir: ikinci `SaveAsync` birincinin `verified_by`/`delay_minutes`/`total_minutes` dəyərlərini **səssizcə əvəz edir**. CLAUDE.md: «audit-kritik data heç vaxt last-write-wins ilə həll edilmir; konfliktlər üzə çıxarılır» — **pozulub**. | **Kritik** |
| K9 | `Database/SupabasePositionRepository.cs:254-277` (T15) | `persistence/config_repositories.py::PermissionFlagRepository` | **B** | `kompasos.role_permissions` — canlı ad `position_permissions` (snapshot-da 706 sətr məlumat var). | Vəzifəyə icazə flag-i təyin edilir → `DELETE`/`INSERT` `42P01` atır. **Vəzifə icazələri heç vaxt yadda saxlanmır.** Bu, layihənin bir dəfə yaşadığı RBAC qüsurunun eyni sinfidir. | **Kritik** |
| Y1 | `Integrations/WebhookRegistryService.cs:39-54` | `use_cases/webhook_registry.py` + `persistence/webhook_repositories.py` | **B** | `SELECT id, event_type, url, is_active, max_per_minute` — `url` → `target_url`, `max_per_minute` mövcud deyil (C4). Üstəlik **tenant filtri yoxdur** (`OpenConnectionAsync`, `OpenScopedAsync` deyil) və `WHERE tenant_id` şərti yoxdur. | `DispatchAsync` → `ListAsync` `42703` atır və `try` blokundan KƏNARDA olduğu üçün istisna çağırana qalxır. Sxem düzəldilsə belə, **bir tenant-ın hadisəsi başqa tenant-ın webhook URL-inə göndərilər**. | **Yüksək** |
| Y2 | `Integrations/WebhookRegistryService.cs:70` | `webhook_registry.py` | **A+B** | `_http.SendAsync(req, ct)` — per-request timeout yoxdur. DI-da yalnız `services.AddHttpClient()` (`App.xaml.cs:622`) → default **100 saniyə**. | 10 webhook endpoint-i asılıb qalsa, dispatch döngəsi ~1000 saniyə bloklanır. Kiosk axınında bu, Python-dan qaçmağa səbəb olan «donma» simptomunun eynisidir. | **Yüksək** |
| Y3 | `Integrations/TelegramSupportBot.cs:52,56-61` | `notifications/telegram.py` | **A+B** | Timeout yoxdur (paylaşılan `HttpClient`, 100 s). `catch (Exception)` → `return null` + şərh «offline bufer-ə keçir» — **heç bir bufer yazısı yoxdur**. Retry də yoxdur (Python `telegram.py`-də retry var). | Telegram cavab vermir → istifadəçinin dəstək mesajı **itir**, o isə «göndərildi» görür. Şərh mövcud olmayan davranışı vəd edir. | **Yüksək** |
| Y4 | `Notifications/LogBasedOpsNotifiers.cs:26-86` | `notifications/notifier.py` (593) | **A** | `IOvertimeNotifier`, `IReminderSender`, `IDigestNotifier` — **hər üçü yalnız `_log.LogInformation`**. `PostgresNotifier` (növbə + status + backoff), `EmailFallbackDispatcher` yoxdur. SMTP ümumiyyətlə yoxdur. | Ödəniş xatırlatması «göndərildi» kimi audit olunur (`LogReminderSender:55`), amma **heç kimə çatmır**. `LogReminderSender:56` üstəlik `email={ContactEmail}` ilə **müştəri e-poçtunu app log-una yazır** (PII log sızması). | **Yüksək** |
| Y5 | `Vendor/MTlsVendorLicenseClient.cs:153-161` | `licensing/client.py` + `licensing/state_store.py` | **A+B** | Şəbəkə xətasında həmişə `TenantSubscriptionStatus.Grace` qaytarılır, `NextCheckAt = +2 dəq`. `EncryptedLicenseStateStore` (offline vəziyyət + grace period sayğacı) **yoxdur** — yəni qrasın bitmə həddi yoxdur. | Vendor API əbədi əlçatmaz olsa (və ya DNS bloklansa), tətbiq **sonsuz Grace** rejimində işləyir → lisenziya tətbiqi faktiki söndürülür. | **Yüksək** |
| Y6 | `Vendor/MTlsVendorLicenseClient.cs:75-77` | `licensing/client.py` | **B** | `VENDOR_SERVER_CERT_PIN` mühit dəyişəni verilməyibsə **yalnız `LogWarning`** yazılır və sertifikat pinning söndürülmüş halda davam edilir (fail-open). | Production maşınında env dəyişəni unudulsa, pinning yoxdur və heç kim bunu görmür — MITM səthi açıq qalır. Fail-closed olmalıdır. | **Yüksək** |
| Y7 | `Storage/DriveProviderFactory.cs:73`, `Storage/DriveApiClient.cs:89` | `storage/drive_api.py` | **A** | `DriveApiOptions` heç vaxt `system_limits`-dən doldurulmur — bütün layihədə yalnız `new DriveApiOptions()` (defolt 60 s / 4 retry). `DRIVE_REQUEST_TIMEOUT_SECONDS`, `DRIVE_MAX_RETRIES` canlı bazada mövcuddur və `SystemLimitKey.cs:413-414`-də map olunub, lakin **oxunmur**. | Root Panel-də admin Drive timeout-unu 120 s edir → heç bir təsiri yoxdur. Eyni naxış `ERP_REQUEST_TIMEOUT_SECONDS`, `ERP_MAX_RETRIES`, `ERP_SYNC_PAGE_SIZE`, `TELEGRAM_REQUEST_TIMEOUT_SECONDS` üçün də (`SystemLimitKey.cs:355,388-389,441` — istinad yalnız enum faylındadır). | **Yüksək** |
| Y8 | `Updates/AutoUpdateService.cs` + `UI/App.xaml.cs:762` | `updates/catalog.py`, `updates/client.py` | **A** | `IUpdateManifestStore` → `InMemoryUpdateManifestStore` (yeganə qeydiyyat). Real manifest mənbəyi yoxdur. Sxemdə `app_versions` + `app_version_tenant_targets` cədvəlləri **mövcuddur və istifadə olunmur**. | `CheckAsync` həmişə `up_to_date` qaytarır → **avtomatik yeniləmə heç vaxt işləmir**, təhlükəsizlik yamağı çatdırıla bilmir. | **Yüksək** |
| Y9 | `Updates/AutoUpdateService.cs:116-120` | `updates/client.py` | **B** | `_http.GetStreamAsync(url, ct)` — endirmə üçün timeout yoxdur (paylaşılan 100 s). `HttpClient.Timeout` bütün cavab müddətini əhatə etdiyindən böyük `.exe` **zəif kanalda həmişə 100-cü saniyədə kəsilir**. | 80 MB installer mağaza ADSL-i ilə 100 s-dən uzun çəkir → yeniləmə heç vaxt tamamlanmır, hər dəfə eyni yerdən başlayır. | **Yüksək** |
| Y10 | `Core/UseCases/LicenseStatusUseCase.cs:32,37,106` + `UI/App.xaml.cs` | `use_cases/license_status.py` | **B** | `ILicenseTenantRepository` **interfeys olaraq mövcuddur, implementasiyası yoxdur və DI-da qeydiyyatdan keçmir** (bütün layihədə cəmi 4 istinad, hamısı təyinat). | `LicenseStatusUseCase` DI-dan resolve olunmağa çalışılsa `InvalidOperationException` — lisenziya statusu ekranı runtime-da qalxmır. | **Yüksək** |
| Y11 | `Integrations/OneC/HttpOneCConnector.cs:65` | `erp/servers.py` | **A+B** | `_root.GetAsync(..., "one_c_connector_type")` — kiçik hərfli açar, `system_limits`-də yoxdur (K4 ilə eyni sinif). | `SelectAsync` həmişə `null` qaytarır → «konnektor seçilməyib» kimi davranır; heç bir xəbərdarlıq yoxdur. | **Yüksək** |
| Y12 | `Persistence/OfflineBufferDrainService.cs:162-179` | `infrastructure/offline/sync.py` | **B** | `ReplayAsync` yalnız `"attendance_event"` tipini tanıyır. Digər hər tip → `MarkFailedAsync` + `LogError`. `attendance_event` isə K1 səbəbindən heç vaxt persist olunmur, amma **istisna atılmadığı üçün `MarkSyncedAsync` çağırılır**. | Offline yazılan giriş hadisəsi «sinxronlaşdı» işarələnir, DB-də isə yoxdur. Bufer boşalır, data itir — **səssiz və geri dönməz**. | **Kritik** |
| Y13 | `Persistence/SqliteOfflineBuffer.cs:193-207` | `infrastructure/offline/buffer.py` (782) | **A+B** | `MarkFailedAsync` yalnız `attempt_count`-u artırır — **`next_attempt_at` / backoff sütunu yoxdur**. Drain 2 dəqiqədə bir bütün pending sətirləri yenidən götürür. Python `buffer.py` eksponensial backoff saxlayırdı. | Postgres 30 dəqiqə düşükdürsə, hər 2 dəqiqədə eyni sətirlər yenidən sınanır → 10 cəhd (~20 dəq) sonra **poison** sayılır və `ListPendingAsync`-dən süzülür. Yəni qısa kəsilmə audit sətrini əbədi «poison»a çevirir. | **Yüksək** |
| Y14 | `Persistence/SqliteOfflineBuffer.cs:17-19` | `infrastructure/offline/buffer.py` | **B** | `%ProgramData%\KompasOS\offline.db` **şifrələnmir** (sinif şərhi bunu açıq etiraf edir). İçində `tenant_id`, `employee_id`, giriş/çıxış vaxtları var. | Kiosk terminalına fiziki çıxışı olan şəxs faylı kopyalayıb bütün işçilərin hərəkət tarixçəsini oxuya bilər. | **Orta** |
| Y15 | `Database/SupabaseDbSwitchStores.cs:469-491` | `use_cases/db_switch.py` | **B** | `FlushAsync` faktiki boşaltma etmir — yalnız `flush_requested_at = now()` qoyur və **mövcud olmayan sync worker**-ə güvənir (`erp/sync_worker.py` C#-a köçürülməyib — Phase 1 §2). | `DbSwitchUseCase` qalıq sayına baxıb keçidi davam etdirir; heç kim buferi boşaltmır → **DB switch zamanı offline yazılar itir**. (Praktikada T5 səbəbindən daha əvvəl throw olur.) | **Yüksək** |
| Y16 | `Database/SupabaseLeaveRequestRepository.cs:119-121` | `domain/interfaces/ports.py::RowLockingLeaveRequests` | **A** | `GetOpenForEmployeeForUpdateAsync` sadəcə `GetOpenForEmployeeAsync`-ə alias-dır — `FOR UPDATE` yoxdur. Sənədləşmə səmimidir. | ✅ Mitiqasiya **REALDIR**: snapshot-da `uq_leave_one_open_per_employee` indeksi mövcuddur → paralel ikinci açıq icazə `23505` alır. Metod adı isə hələ də yanlış vəd verir. | **Orta** |
| Y17 | `Database/SupabaseEmployeeDirectory.cs:93-96` | `persistence/repositories.py` | **B** | `catch (Exception ex) { LogWarning("… RLS və ya sxema uyğunsuzluğu ola bilər"); }` → boş siyahı qaytarılır. | Sxem uyğunsuzluğu (bu raportda 21 dənə var) halında işçi siyahısı **boş görünür** və UI «işçi yoxdur» deyir — real səbəb yalnız log-dadır. | **Orta** |
| Y18 | `Database/SupabaseStaffingPatternRepository.cs:235-238` | `persistence/staffing_repositories.py` | **B** | Şərh açıq deyir: «bu qat SUSAN degradation ilə keçir». `catch (Exception)` → boş nəticə. | C20 (`iso_weekday`) səbəbindən yazı onsuz da çökür; oxu tərəfi isə səssizcə boş qaytarır → «məlumat yoxdur» ilə «sxem sınıqdır» fərqlənmir. | **Orta** |
| Y19 | `Database/SupabaseOpsRepositories.cs:655-658, 1163-1166, 1389-1392, 1771-1774, 1836-1839, 1913-1916` | müxtəlif | **B** | Altı ayrı `catch (Exception) { LogWarning(...); return null/0; }`. İşçi rolu, apellyasiya sayı, işlənmiş saatlar, digest metriki, aktiv mağazalar, benchmark metriki. | `:655` **işçinin rolunu** oxuyur — `null` qaytarılması icazə qərarına təsir edə bilər. Digərləri hesabat rəqəmini səssizcə **0** göstərir; istifadəçi «0 apellyasiya var» ilə «sorğu çökdü»-nü ayırd edə bilmir. | **Orta** |
| Y20 | `Storage/DriveApiClient.cs:199-253` | `storage/drive_api.py` | **A+B** | ✅ Doğru qurulub: 60 s timeout, 429/5xx üçün eksponensial backoff (4 cəhd), `MultipartContent` **hər cəhddə yenidən qurulur** (`:344-346`), `invalid_grant` ayrıca `DriveConsentRevokedException` ilə tutulur, cavab gövdəsi log-a yazılmır. | Qüsur yalnız Y7-dir (parametrlər root-dan gəlmir). **401 yenidən cəhdi `MaxRetries` sayğacını istehlak edir** — 4 dəfə 401 gəlsə heç bir faktiki sorğu getmir. | **Aşağı** |
| Y21 | `Integrations/OneC/ErpConnectionTesters.cs:97-101` | `erp/one_c_connector.py::test_connection` | **A+B** | ✅ 10 saniyəlik `CancelAfter` linked token; OCE ilə real cancel ayırd edilir (`:110-113`); COM testində hər addım ayrıca tutulur (`:166-186`). | Bu, bütün inteqrasiya qatındakı **yeganə düzgün per-call timeout**-dur. | **Aşağı** |
| Y22 | `Database/InProcessDomainEventDispatcher.cs:56-59` | `shared/event_bus.py` | **B** | Handler istisnası udulur (`LogError`), digər handler-lər davam edir. Python `event_bus.py` ilə eyni. Retry/DLQ yoxdur. | Audit yazan bir handler çöksə hadisə itir; çağıran əməliyyatı uğurlu sayır. | **Orta** |
| Y23 | `Storage/SqliteEvidenceUploadQueue.cs:21,756` | `storage/upload_queue.py` (1558) | **A** | ✅ Backoff cədvəli var (`30, 120, 600` s), claim köhnəlmə müddəti var. | Python-un 1558 sətrindən C#-da 838 sətr — struktur düzgün, lakin `EvidenceUploadWorker.cs` (247 sətr) Python-un tam davranışını əhatə etmir (ayrıca yoxlanmalıdır). | **Aşağı** |
| Y24 | `UI/App.xaml.cs:622` | — | **B** | Bütün inteqrasiya `HttpClient`-ləri (Telegram, webhook, auto-update, ERP tester) **eyni default `AddHttpClient()`** qeydiyyatından gəlir — `Timeout` təyin edilmir (100 s), `SocketsHttpHandler` pool ömrü tənzimlənmir. | Bir asılı qalmış çağırış 100 saniyə tutur. Kiosk UI thread-ində çağırılsa (bax `TelegramSupportBot` çağıranları) **donma** — miqrasiyanın qaçdığı simptomun eynisi. | **Yüksək** |

---

## 4. Müsbət təsdiqlər (yoxlanılıb, problem tapılmayıb)

| Nə | Fayl:sətir | Qeyd |
|---|---|---|
| Sirr/açar mənbə kodda | bütün `src` + `installer` | `grep` ilə hardcoded parol/token/secret **tapılmadı**. Git-də izlənilən konfiq faylları yalnız `.claude/settings.json`, `skills-lock.json` — sirr yoxdur. |
| SQL parametrizasiyası | bütün Supabase repoları | Yoxlanılan hər sorğu `NpgsqlParameter` istifadə edir; string birləşdirmə yalnız sabit fraqmentlərdə (`activeFilter`, `SelectColumns`) — SQL injection səthi tapılmadı. |
| Auto-update təhlükəsizliyi | `Updates/AutoUpdateService.cs:104-137, 201-209` | HTTPS məcburi, SHA-256, WinVerifyTrust, downgrade rejection fail-closed. Güclü. |
| mTLS lisenziya klienti | `Vendor/MTlsVendorLicenseClient.cs:79-95` | TLS 1.2/1.3, CRL yoxlaması, klient sertifikatı, 30 s timeout, kill-switch header təsdiqi. Python-dan güclüdür. |
| Torn-read fix | `Database/PostgresAttendanceEventLogger.cs:41-46, 88-103` | `SchemaProbe` record + `Volatile` — Python-dan gələn concurrency qüsur sinfi bilərəkdən bağlanıb. Doğru həlldir. |
| Poison-sətir qorunması | `Persistence/SqliteOfflineBuffer.cs:107-120` | `attempt_count` süzgəci növbənin başının bloklanmasını bağlayır; poison sətirlər silinmir. Doğru. |
| Mədəniyyət-asılı parse fix | `Persistence/SqliteOfflineBuffer.cs:133-134, 228-229` | `ParseExact("O", InvariantCulture)` — `ar-SA` lokalında çökmə bağlanıb. |
| SSRF müdafiəsi | `Integrations/WebhookRegistryService.cs` çağıranı (`UseCases/WebhookRegistryUseCase.cs`) | Phase 1-in `_is_internal_host` iddiası təsdiqlənir. |
| Drive retry davranışı | `Storage/DriveApiClient.cs:341-360` | Multipart hər cəhddə yenidən qurulur — Python-dakı «stream artıq oxunub» qüsuru təkrarlanmayıb. |
| `uq_leave_one_open_per_employee` | snapshot `indexes` | İndeks canlı bazada **REALdır** → Y16-dakı deqradasiya sənədləşdiyi kimi qorunur. |

---

## 5. Statistika

| Ölçü | Say |
|---|---|
| Mexaniki skan edilən `.cs` fayl | 515 |
| Əl ilə oxunub təsdiqlənən inteqrasiya faylı | 34 |
| Səhv **cədvəl** adı (icra olunan SQL-də) | **17** (+1 təsdiqlənə bilməyən funksiya) |
| Səhv **sütun** adı (təsdiqlənmiş) | **21 blok / 44 fərdi sütun** |
| Kritik | **10** |
| Yüksək | **14** |
| Orta | **7** |
| Aşağı | **3** |

---

## 6. Sistem naxışları (fərdi qüsurlardan daha vacib)

1. **Sxem sürüşməsi tək-tük səhv deyil, sistemli haldır.** 17 cədvəl + 44 sütun adı canlı
   bazaya uyğun deyil. Kod ya Python-un tarixi sxemini, ya da heç vaxt tətbiq olunmamış bir
   DDL-i güman edir. `EnsureTableAsync` naxışı (cədvəl varmı? yoxdursa throw) bunu **runtime-a
   qədər gizlədir** — kompilyator heç nə demir.

2. **«Root parametri var, təsiri yoxdur» naxışı inteqrasiyalarda da var.** Phase 1 bunu
   `annual_leave_rules.py` üçün qeyd etmişdi; eyni hal `DRIVE_*`, `ERP_*`,
   `TELEGRAM_REQUEST_TIMEOUT_SECONDS` üçün də keçərlidir (Y7).

3. **Açar adı böyük/kiçik hərf uyğunsuzluğu.** Canlı `system_limits`-in 231 açarının hamısı
   BÖYÜK hərflidir; C# kodu bəzi yerlərdə kiçik hərfli açar sorğulayır (K4, Y11). Nəticə:
   səssiz «söndürülmüş» rejim.

4. **Timeout mədəniyyəti yoxdur.** Bütün inteqrasiya qatında **yalnız iki** yerdə açıq timeout
   var: `ErpConnectionTesters.cs:100` (10 s) və `MTlsVendorLicenseClient.cs:92` (30 s).
   Qalan hər şey `AddHttpClient()`-in 100 saniyəsindədir.

5. **Şərh ilə kodun ziddiyyəti.** Bir neçə yerdə şərh mövcud olmayan davranış vəd edir:
   `TelegramSupportBot.cs:59` «offline bufer-ə keçir» (bufer yoxdur),
   `PostgresAttendanceEventLogger.cs:14-15` «`attendance_records`-a fallback» (fallback yoxdur).
   Bu, sonrakı review-ları yanıldan ən təhlükəli sinifdir.

6. **Audit-kritik yazılarda konflikt aşkarlanması yoxdur.** `leave_requests` və `fines`
   şərtsiz `ON CONFLICT (id) DO UPDATE` istifadə edir (K8) — bu, tərifə görə last-write-wins-dir.
