# FAZA 6 — düzəliş jurnalı

**Giriş:** `docs/reco/phase5-high-triage.md` (2026-09-01 — 56 açıq tapıntı)
**Metod:** hər düzəlişdən sonra konkret regressiya testi + `dotnet test` (bütün həll).

---

## Sessiya 2026-09-04

### Başlanğıc vəziyyət

İşçi ağac **build OLUNMURDU** — `SupabaseWave3Repositories.cs:299` `CS7036`. Səbəb: Y-05
düzəlişi yarımçıq qalmışdı (`ColumnMap`-a `TenantId` üzvü əlavə edilmiş, lakin
`DiscoverColumnsAsync`-dəki konstruktor çağırışı yenilənməmişdi). Yəni əvvəlki sessiya
Y-05-in ortasında kəsilib.

### Y-05 — audit oxusunda tenant izolyasiyası ✅ TAMAMLANDI

**Nə sınmışdı:** `SupabaseAuditLogReader` bağlantını `OpenConnectionAsync` ilə açırdı
(`app.tenant_id` GUC-u qurulmurdu → RLS policy-si kontekstsiz), SQL isə `WHERE 1=1` ilə
başlayıb heç bir süzgəcdə `tenant_id` işlətmirdi. RLS konfiqurasiyasından asılı olaraq audit
ekranı ya SIFIR, ya BÜTÜN kirayəçilərin sətirlərini qaytarırdı.

**Düzəliş** (`src/KompasOS.Infrastructure/Database/SupabaseWave3Repositories.cs`):

| Dəyişiklik | Yer |
|---|---|
| `ColumnMap.TenantId` sütun kəşfi tamamlandı | `DiscoverColumnsAsync` |
| `tenant_id` sütunu YOXDURSA xəritə qurulmur (fail-closed + ERROR log) | `DiscoverColumnsAsync` |
| `BuildWhereClause` — `WHERE` HƏMİŞƏ `tenant_id = @tenantId` ilə başlayır (`WHERE 1=1` silindi) | yeni `internal` metod |
| `OpenConnectionAsync` → `OpenScopedAsync(scope)` (GUC qurulur) | `QueryPageAsync`, `DistinctActionsAsync` |
| `DistinctActionsAsync` SQL-inə tenant filtri | — |
| Root scope FAIL-CLOSED rədd (vendor izi ayrı porta aiddir) | `RequireTenant` |
| Tenant-siz köhnə imzalar `InvalidOperationException` ilə bloklandı | — |

**Əlavə tapılan real qüsur (eyni sinif):** `actor_name` sütunu canlı sxemdə **yoxdur**
(snapshot: `actor_role` var). Köhnə `Pick` fallback-i mövcud olmayan adı SQL-ə yazırdı →
audit ekranı `42703` ilə çökərdi. İndi ad sütunu tapılmayanda SQL `NULL::text` literal-ı
qoyulur (ekran boş ad göstərir, çökmür). Adı `employees`-dən JOIN ilə gətirmək ayrı işdir.

**Qalan çağırış yeri düzəldildi:** `AuditLogViewerViewModel.cs:63` hələ bloklanmış
tenant-siz overload-u çağırırdı → `_actor.CurrentScope` ötürülür.

**Testlər:**
- `tests/KompasOS.Infrastructure.Tests/AuditLogReaderTenantScopeSqlShapeTests.cs` (5 test):
  WHERE həmişə tenant filtri ilə başlayır · filtrin HƏR kombinasiyasında qalır · axtarış
  parametrizə olunub · Root fail-closed · tenant-siz imzalar bloklu.
- `AuditQueryUseCaseTests` — bloklanmış overload-un bloklu qaldığını yoxlayan test əlavə edildi.

### Y-31 — manual cərimədə runtime icazə qapısı ✅ TAMAMLANDI (kod tərəfi)

**Nə sınmışdı:** `FineIssuanceUseCase.IssueManualAsync` yalnız `StoreScope.Assert` (mağaza
sərhədi) və saat etibarlılığını yoxlayırdı. `can_issue_fines` DAŞIMAYAN aktor manual cərimə
yaza bilirdi. `PermissionCatalog` yalnız DEFOLTU təsvir edir — fərdi GRANT/DENY override-ları
effektiv icazəni dəyişir, ona görə kataloq tək başına qapı deyil.

**Düzəliş:**
- `FineIssuanceUseCase` → `IPermissionService` **məcburi** ctor asılılığı (nullable defolt
  DEYİL: yeni çağıran onu unutsa, səhv kompilyasiya vaxtında görünür).
- `RequireIssuePermissionAsync` — `can_issue_fines` effektiv icazəsi; icazə xidməti xəta atsa
  da cərimə YAZILMIR (fail-closed), bloklanmış cəhd audit-lənir
  (`fine.issue.manual.denied` / `fine.issue.manual.permission_unavailable`).
- Yeni `UnauthorizedFineIssuanceException` (`StoreScopeViolationException`-dan AYRI: o,
  «düzgün icazəli aktor səhv mağazada», bu isə «icazəsi ümumiyyətlə olmayan aktor»).
- **Avtomatik yol (`IssueAutoDelayAsync`) qəsdən bu qapıdan keçmir** — onu operator deyil,
  3-STEP icazə axını (sistem) başladır.
- 22 konstruktor çağırış yeri (test) yeniləndi.

**Testlər:** `tests/KompasOS.Core.Tests/FineIssuancePermissionGateTests.cs` (4 test):
icazəli operator yaza bilir · icazəsiz rədd + cərimə YAZILMIR + audit sətri · icazə xidməti
çökəndə fail-closed · avtomatik yol icazədən asılı deyil.

> **Y-31-in QALAN hissəsi:** manual cərimə ekranı (foto sübutu + cərimə növü ilə Camera
> Operator UI-si) hələ MÖVCUD DEYİL — `IssueManualAsync`-in produksiyada çağıranı yoxdur.

### Nəticə

| | |
|---|---|
| Build | ✅ 0 xəta |
| Test | ✅ **2715 keçdi** / 0 uğursuz / 9 ötürüldü |
| Yeni test | 10 |

### Commit vəziyyəti ✅

FAZA 2 + Kritik + FAZA 6 işi 3 məntiqi commit-lə yazıldı:
`5bfbc2f` (sənədlər / agent tərifləri / ekran görüntüləri) → `4c051c8` (devops + installer) →
`e228c2d` (src + tests, 644 fayl, build təmiz, 2715 test yaşıl).

---

# TAM RE-TRİAJ — 2026-09-04

**Metod:** `phase5-high-triage.md`-nin 65 tapıntısının hər biri üçün həlledici kod yeri açılıb
oxundu. **`grep` sayı tək başına dəlil sayılmadı** — bir neçə halda mexaniki süzgəc düzəlişi
GÖRMƏDİ: məsələn `SupabaseSecurityEventRecorder` `TenantScopedRepositoryBase,
ISecurityEventRecorder` şəklində elan olunduğu üçün `": ISecurityEventRecorder"` süzgəcinə
düşmür; Y-18 isə `CancellationTokenSource` yox, `LoadGeneration` ardıcıllıq nömrəsi ilə
həll edilib.

## Xülasə

| Kateqoriya | FAZA 5 (01.09) | İNDİ (04.09) |
|---|---|---|
| DÜZƏLİB | 9 | **41** |
| QİSMƏN | 4 | **6** |
| HƏLƏ REAL | 52 | **18** |

## DÜZƏLİB — 41 (təsdiqləndi)

| # | Sübut |
|---|---|
| Y-01 | `RoleGuard.CanActOn` → `RolePriority.Outranks`; HrAdmin/StoreManager/CameraOperator eyni pillədə (Python `_DEFAULT_PRIORITIES`) |
| Y-02 | `PermissionGuard.CanGrant(…, EffectivePermissionSet actorPermissions)` — aktor tərəfi artıq effektiv icazəyə baxır |
| Y-03 | `PermissionGuard.cs:242-248` — `can_control_user_permissions` olmadan `GrantDecision.Denied("MissingControlFlag")` |
| Y-04 | `PinAuthUseCase` scope-u ÇAĞIRANDAN alır; kontekst yoxdursa fail-closed rədd (sükutla Root-a düşmək qapandı) |
| Y-05 | bu sessiya — yuxarıya bax |
| Y-07 | `SupabaseSecurityEventRecorder` (`SupabaseSecurityStores.cs:54`) → `kompasos.security_events`; cədvəl yoxdursa ucadan xəta |
| Y-08 | `DualControlDeadlockGuardUseCase` çağıranları var: `UserManagementUseCase`, `SupabasePermissionService` |
| Y-09 | Revoke yolunda hardlock + control-flag qapısı (Grant/Revoke asimmetriyası bağlandı) |
| Y-12 | `CameraPickerViewModel` `SemaphoreSlim _switchGate` — paralel keçid yarışı bağlandı |
| Y-15 | `NpgsqlDataSourceProvider` (197 istifadə); qalan 2 `Create` çağırışı provider-in özü + ayrıca vendor hovuzudur |
| Y-17 | `FlagGridWindow.Save_Click` — `catch (Exception)` son sipər kimi əlavə olundu |
| Y-18 | `LoadGeneration` ardıcıllıq nömrəsi — köhnəlmiş yükləmə `IsStale` ilə kolleksiyaya toxunmur |
| Y-19 | `DriveScopeFactory` `private volatile bool _disposed` |
| Y-20 | `SupabaseService.HealthCheckAsync` mərkəzi provider-dən oxuyur (`_pgSource` keşi silindi) |
| Y-21 | `ICurrentActorContext` bütün oxu/yazıları `lock (_lock)` altında |
| Y-22 | 30 saniyəlik güzəşt silindi — kod və DB trigger-i tək düsturda |
| Y-23 | Cüt-nəzarət həddi TƏK oxu nöqtəsindən |
| Y-29 | `FineReviewUseCase.ResolveAppealWindowHoursAsync` → `fine.Publish(…, appealWindowHours)` |
| Y-30 | Fayl 146 → 513 sətir; `IFineEvidenceSyncReader` + `SupabaseFineEvidenceSyncReader` (sinxronlaşmamış foto sübutu tutulur) |
| Y-31 | kod tərəfi — bu sessiya (UI yarısı açıq qalır) |
| Y-32 | `SalesPointsUseCase.cs:64` `GetIntAsync(scope, SalesPointsDisputeWindowHours)` |
| Y-33 | `OvertimeTrackingUseCase` `ISystemLimits` asılılığı alır |
| Y-35 | `PinPolicy.cs:71` + `KioskPinThrottlePolicy.cs:84` `system_limits`-dən oxuyur |
| Y-37 | Adlı klientlər taymautla: `telegram` 60s, `webhook` 30s, `update` axın üçün ayrıca idarə olunur |
| Y-39 | `EncryptedLicenseStateStore` + `_maxOfflineGrace` — sonsuz Grace bağlandı |
| Y-40 | Pin yoxdursa klient **ÜMUMİYYƏTLƏ qurulmur**; söndürmə yalnız açıq etiraf env-i ilə |
| Y-41 | `SystemLimitsDriveApiOptions.LoadAsync` — `DRIVE_*` açarları canlandı |
| Y-43 | Telegram mənbəyi `system_limits`-dən `kompasos.telegram_config`-ə keçdi (token AES-256-GCM şifrəli) |
| Y-52 | `AdminDashboardView` Root Control düyməsi `Visibility` ilə |
| Y-53 | Menyu və marşrut eyni icazəni işlədir (`CanViewTechnicalSupport` və s.) |
| Y-54 | Menyu artıq marşrutdan sərt deyil — hər element ÖZ marşrutunun qapısı ilə gəlir |
| Y-55 | `ShellViewModel.cs:380` `NavItem("admin", "Panel", …)` |
| Y-56 | `ReasonInputWindow` başlığı `TitleText`-ə yazılır |
| Y-57 | `SecretInputWindow` + `PasswordBox` + `SecretInputRules` mürəkkəblik yoxlaması |
| Y-59 | `DeveloperConsoleViewModel` try/catch + `ViewLoadHook` |
| Y-60 | `RecoveryViewModel` 97 → 155 sətir, `else` qolları səbəb yazır |
| Y-61 | `AppHeader` bildiriş sayğacı `INotificationInbox`-dan |
| Y-64 | `RouteAfterLogin` rola görə marşrutlayır (Seller→kiosk, CameraOperator→leave-verification) |
| Y-65 | `ViewLoadHook` — `Loaded += async` naxışı əvəzləndi |
| Y-13, Y-14, Y-36, Y-46, Y-50, Y-51 | FAZA 5-də artıq DÜZƏLİB kimi qeyd edilmişdi |

## QİSMƏN — 6

| # | Düzəlib | Qalır |
|---|---|---|
| Y-10 | Model nasazlığı artıq `Blocked` (fail-closed) — ONNX faylının adını dəyişməklə üz nəzarətini söndürmək mümkün deyil | Face enrollment/doğrulama EKRANI yoxdur (`Views/`-də Face qovluğu yox); `FaceEnrollmentGrace` oxunmur |
| Y-28 | `AnnualLeaveBalance` + `GetBalanceAsync` (Supabase impl ilə); işçi sorğusu qoşulub | `ANNUAL_LEAVE_ACCRUAL_PERIOD` oxunmur — il dönümü/accrual hesablanmır, HR təsdiq ekranı yoxdur |
| Y-45 | Sxem uyğunlaşdı (`password_encrypted`, `sync_interval_seconds`, `status`) | `password_encrypted`-ə REAL şifrəli dəyər yazan yol yoxdur → 1C-yə autentifikasiya mümkün deyil |
| Y-47 | Poison sətir növbəni bloklamır (`attempt_count < max` süzgəci + DLQ siyahısı) | Eksponensial backoff sütunu (`next_attempt_at`) yoxdur — uğursuz sətir dərhal yenidən cəhd edilir |
| Y-58 | İcazə səthi daşıyan düymələr `Visibility`-yə keçdi | Qalan 10 `IsEnabled` iş-axını vəziyyətidir (`CanEditNow`, `CanStartShift`, `CanExecuteSwitch`) — icazə səthi DEYİL, praktiki olaraq bağlı sayıla bilər |
| Y-31 | Runtime icazə qapısı (bu sessiya) | Manual cərimə EKRANI yoxdur |

## HƏLƏ REAL — 18

### Ucuz və təsirli (S)

| # | Nə lazımdır | Qeyd |
|---|---|---|
| **Y-11** | `App.xaml.cs:270` DI qeydiyyatını `InMemoryEmployeeRepository` → `SupabaseEmployeeRepository`-yə keçir | ⚠️ **Real impl ARTIQ YAZILIB** (`SupabaseEmployeeRepository.cs:60`), sadəcə qoşulmayıb. Hazırda `UserManagementUseCase`, `BulkOperationsUseCase`, `PerformanceReviewsUseCase`, `DashboardLayoutUseCase` boş, fail-open lüğətlə işləyir |
| **Y-63** | `nav.Register("master…")` + Master-tier menyu elementi | 5 ekran (host pəncərəsi, kill-switch sihirbazı, abunə siyahısı və s.) yazılıb, açıla bilmir |
| **Y-62** | `ExportPreflightUseCase.RecordCorrectionAsync` üçün UI | `CanManageExportCorrections` flag-inin UI qarşılığı yoxdur |

### Təhlükəsizlik / dayanıqlılıq (M–L)

| # | Nə lazımdır |
|---|---|
| **Y-06** | `IAuthSessionStore` implementasiyası + wiring. Domen (`AuthSession`, `HasIdleTimeout`) və limitlər (`ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES`=30, `…ABSOLUTE_TIMEOUT_HOURS`=8) HAZIRDIR; yeganə `ISessionManager` impl-i `InMemorySessionManager`-dır və timeout tətbiq etmir |
| **Y-16** | `MainThreadWatchdog` + proses supervizoru — `PerformanceMonitor` UI thread-in ÖZÜNDƏ (`CompositionTarget.Rendering`) işləyir, yəni donma anında monitor da dayanır |
| **Y-42** | `IUpdateManifestStore`-un Postgres impl-i (`app_versions`, `app_version_tenant_targets` cədvəlləri canlı sxemdə VAR, istifadəsizdir) |

### Vaxt / pul portları (Paket 4 — L)

| # | Nə lazımdır |
|---|---|
| **Y-24** | `BreakKind` / gündəlik fasilə sayğacı — `LUNCH_BREAK_DAILY_COUNT`, `TEA_BREAK_DAILY_COUNT` hazırda heç nə etmir |
| **Y-25** | Aylıq icazə istifadəsi — `MONTHLY_LEAVE_MINUTES_LIMIT` icazə axınında yoxlanılmır (yalnız risk skorlamasında oxunur) |
| **Y-26** | `ResolveWorkDate` — gecə növbəsində iş günü səhv təyin olunur |
| **Y-27** | `IAttendanceRepository` implementasiyası — `AssessLateness`, `MarkUnauthorizedAbsence`, `EscalateTimeout` produksiyada İCRA OLUNMUR |

### Funksionallıq boşluqları (L–XL)

| # | Nə lazımdır |
|---|---|
| **Y-34** | ExceptionEngine qayda reyestri (`RegisterRule` / `RuleOutcome` / `EngineRunReport`) + `CanViewExceptions` qapısı |
| **Y-38** | Real bildiriş kanalı — `LogBasedOpsNotifiers` yalnız log yazır və `email={ContactEmail}` PII-ni log-a çıxarır |
| **Y-44** | 1C konnektorların real implementasiyası — Http/Com/File üçü də `Task.CompletedTask` stub; `SyncSalesPointsAsync` çağıranı SIFIR |
| **Y-48** | Sync worker — `FlushAsync` yalnız `flush_requested_at` yazır, onu oxuyan proses yoxdur (`erp/sync_worker.py` qarşılığı) |
| **Y-49** | 4 cədvəlin DDL miqrasiyası: `db_endpoints`, `read_only_flags`, `offline_buffer`, `payment_reminders_log`. **Kod tərəfi hazır və düzgündür** (fail-closed, aydın xəta mesajı ilə) — `installer/migrations/`-də hazırda yalnız 2 fayl var |
| Y-10 / Y-28 / Y-31 UI yarıları | yuxarıdakı «QİSMƏN» cədvəlinə bax |

## Tövsiyə olunan sıra

1. **Y-11** — bir sətir DI dəyişikliyi, ən yüksək təsir/xərc nisbəti (fail-open işçi reyestri bağlanır).
2. **Y-49** — tək DDL miqrasiyası dörd axını (DB switch, read-only rejim, offline buffer, ödəniş xatırlatması) eyni anda canlandırır.
3. **Y-06** — sessiya timeout-u; domen hazırdır, yalnız store + wiring lazımdır.
4. **Y-63 + Y-62** — yazılmış, lakin əlçatmaz ekranların naviqasiyaya bağlanması.
5. **Paket 4 (Y-24…Y-27)** — vaxt/pul portları, ən böyük blok.
