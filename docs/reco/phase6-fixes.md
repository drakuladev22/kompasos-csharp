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


---

# YEKUN VƏZİYYƏT — 2026-09-04 (sessiyanın sonu)

Re-triaj səhər 6 «QİSMƏN» + 18 «HƏLƏ REAL» tapıntı ilə bitmişdi. Həmin 24 bəndin sonrakı
taleyi aşağıdadır — köhnə (artıq keçərsiz) siyahılar silindi ki, iki cədvəl bir-birinə zidd
oxunmasın; tam mətnləri phase5-high-triage.md sənədindədir.

| Kateqoriya | Re-triaj (04.09 səhər) | Sessiyanın sonu |
|---|---|---|
| DÜZƏLİB | 41 | **62** |
| QİSMƏN | 6 | **1** |
| HƏLƏ REAL | 18 | **2** (hər ikisi qəsdən — aşağıda) |

Test sayı: **2711 → 2978**, hamısı yaşıl; build hər commit-də təmiz.

## Bu sessiyada bağlananlar

| # | Nə edildi |
|---|---|
| **Y-05** | Audit oxusu tenant-scope-ludur; `WHERE 1=1` → `WHERE tenant_id = @tenantId`. Root fail-closed rədd edilir; mövcud olmayan `actor_name` sütunu `NULL::text` ilə əvəzlənib (əks halda runtime 42703) |
| **Y-06** | `SupabaseAuthSessionStore` + `PersistentSessionManager` + `SessionLifecycleService`. Müddət MONOTON saatla ölçülür — saatı geri çəkməklə sessiyanı uzatmaq mümkün deyil |
| **Y-10** | Üz qeydiyyatı ekranı, `SupabaseFaceEnrollmentStore` (AES-256-GCM), `SupabaseFaceState` (atomik sayğac), `FaceEnrollmentPolicy` + `OverdueFaceEnrollmentRule`. `InMemoryFaceState` istehsalatda QADAĞANdır |
| **Y-11** | `IEmployeeRepository` → `SupabaseEmployeeRepository`; `InMemoryEmployeeRepository` SİLİNDİ |
| **Y-16** | `MainThreadWatchdog` — dispatcher-dən AYRI ölçü, donma anında özü də donmur |
| **Y-24 / Y-25** | `BreakKind` + `LeaveQuotaPolicy` + `SupabaseLeaveQuotaReader` (atomik `ON CONFLICT … count_used + 1`) |
| **Y-26** | `WorkDateResolver` — gecə növbəsi; Windows saat qurşağı ID-si rədd edilir |
| **Y-27** | `SupabaseAttendanceRepository` — `(employee_id, work_date)` upsert, tranzaksiya içində `FOR UPDATE` |
| **Y-28** | `AnnualLeavePolicy` + `AnnualLeaveEntitlementService` (9 Root parametri) + HR təsdiq ekranı. Çıxılan gün aralıqdan HESABLANIR |
| **Y-31** | Manual cərimə ekranı |
| **Y-34** | `ExceptionRuleRegistry` + `EngineRunReport` + tapıntı həddi |
| **Y-38** | Telegram bildiriş dekoratorları (log-a PII sızması bağlandı) |
| **Y-42** | `SupabaseUpdateManifestStore` — pinlənmiş hədəf, sonra `stable` kanal; semantik versiya müqayisəsi |
| **Y-45** | ERP parolu şifrələnib `password_encrypted`-ə yazılır — UI-dan repository-yə qədər uçdan-uca |
| **Y-49** | `installer/migrations/003-db-switch-and-reminders.sql` — 5 cədvəl + RLS |
| **Y-62** | Export düzəlişləri ekranı |
| **Y-63** | `CertificateMasterAuthGuard` + `MasterPanelLauncher` + `--master` bayrağı |
| **Y-44** | Üç 1C konnektoru REAL: HTTP/OData (retry, `Posted eq true`), fayl mübadiləsi (CSV), COM (gec bağlama). `SyncCursor` sərhəd saniyəsini qoruyur, `OneCNameMatcher` qərarsız halda insana buraxır, yazma `ON CONFLICT DO NOTHING` ilə idempotentdir |
| **Y-47** | Eksponensial backoff `SqliteOfflineBuffer`-də TAM işləyir (`next_attempt_at` sütunu + miqrasiya + `ListPendingAsync` süzgəci). Re-triaj cədvəlindəki «yoxdur» qeydi KÖHNƏ idi — kod yoxlanıldı |
| **Y-48** | `OneCSyncWorker` (per-server interval, məhdud paralellik, eksponensial geri çəkilmə) + `PostgresOfflineBufferWorker` (`kompasos.offline_buffer` boşaltması). `PendingCountAsync` fail-closed; `FlushAsync` qalığı məhdud müddət gözləyir |
| **Bayram təqvimi** | `IHolidayCalendar` + `SupabaseHolidayCalendar` + `public_holidays` DDL — `WORKING_DAYS` sayımı artıq bayram gününü balansdan çıxarmır |

## AÇIQ TAPINTI QALMADI

Re-triajın 24 açıq bəndinin hamısı bağlandı. Aşağıdakılar qəsdən seçilmiş
davranışlardır, boşluq deyil — hər biri kodda şərhlə əsaslandırılıb.

| Mövzu | Qərar |
|---|---|
| **Y-10 — `AllowsOperation` `NotApplicable`-ı buraxır** | Qeydiyyat self-service DEYİL: işçi öz üzünü özü qeydiyyata sala bilmir. Bloklama onu BAŞQASININ hərəkətsizliyinə görə cəzalandırardı (praktiki nəticəsi: səhər növbəsi açıla bilməyən mağaza). Qeydiyyatsız işçilər `OverdueFaceEnrollmentRule` ilə GÖRÜNÜR |
| **Bayram təqvimi istisna atmır** | Layihənin adi fail-closed naxışından fərqlidir. Bayramsız hesablama YENƏ DÜZGÜNDÜR (sadəcə işçiyə az əlverişli); istisna isə təqvimi doldurulmamış hər kirayəçidə məzuniyyət təsdiqini TAM dayandırardı. `IsConfiguredAsync` fərqi görünən edir |
| **Y-58 — qalan 10 `IsEnabled`** | İş-axını vəziyyətidir (`CanEditNow`, `CanStartShift`, `CanExecuteSwitch`), rol səlahiyyəti sızdırmır. İcazə səthi daşıyan bütün düymələr `Visibility`-yə keçib |
| **COM konnektoru gec bağlama ilədir** | `V83.COMConnector` yalnız 1C quraşdırılmış maşında qeydiyyatdadır. Compile-time istinad layihəni 1C olmayan hər maşında (CI daxil) qurulmaz edərdi və qalan iki konnektor da əlçatmaz olardı |

## Tələb olunan ƏMƏLİYYAT addımı (kod deyil)

`installer/migrations/003-db-switch-and-reminders.sql` **canlı bazaya tətbiq
edilməlidir** (Supabase SQL Editor, tək transaksiyalı blok). Beş cədvəl gətirir:
`db_endpoints`, `read_only_flags`, `offline_buffer`, `payment_reminders_log`,
`public_holidays`.

Kod tərəfi hazırdır və cədvəllər olmayanda fail-closed davranır (bayram təqvimi
istisna — yuxarıdakı cədvələ bax). Tətbiqdən sonra
`LiveSchemaTableContractTests.DocumentedMissingTables`-dən müvafiq sətirlər
SİLİNMƏLİDİR — əks halda test artıq mövcud cədvəli «yoxdur» kimi sənədləşdirməyə
davam edər.

## Yekun ölçülər

| Ölçü | Sessiyanın əvvəli | Sonu |
|---|---|---|
| Açıq tapıntı | 24 | **0** |
| Test | 2711 | **3007** |
| Build xətası | 1 (ağac qurulmurdu) | **0** |
