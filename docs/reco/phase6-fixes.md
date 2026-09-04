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

| Dəyişiklik | Sətir |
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

---

## Canlı vəziyyət — MEXANİKİ təsdiqlənmiş AÇIQ tapıntılar

Aşağıdakılar üçün kod bazasında **sıfır** dəlil tapıldı (grep = 0), yəni FAZA 5-dən bəri
toxunulmayıb:

| # | Paket | Nə yoxdur |
|---|---|---|
| Y-06 | 3 | `IAuthSessionStore` implementasiyası — idle/absolute session timeout tətbiq edilmir |
| Y-16 | 2 | `Watchdog` sinfi — donma anında monitorun özü də dayanır |
| Y-24 | 4 | `BreakKind`/`BreakAllowance`/`DailyBreakUsage` — `LUNCH_BREAK_DAILY_COUNT` və `TEA_BREAK_DAILY_COUNT` heç nə etmir |
| Y-25 | 4 | `MonthlyLeaveUsage` — aylıq icazə balansı icazə axınında yoxlanılmır |
| Y-26 | 4 | `ResolveWorkDate` — gecə növbəsində iş günü səhv təyin olunur |
| Y-27 | 4 | `IAttendanceRepository` implementasiyası — `AssessLateness`/`MarkUnauthorizedAbsence` produksiyada icra olunmur |
| Y-34 | 5 | `ExceptionEngine` qayda reyestri (`RuleOutcome`/`EngineRunReport`) |
| Y-38 | 7 | `PostgresNotifier`/SMTP — bildirişlər yalnız log-a yazılır (`LogBasedOpsNotifiers`) |
| Y-42 | 7 | `IUpdateManifestStore`-un yeganə impl-i `InMemoryUpdateManifestStore` |
| Y-47 | 1 | offline buffer-də backoff sütunu (`next_attempt_at`) yoxdur |
| Y-62 | 6 | `ExportPreflightUseCase.RecordCorrectionAsync` — çağıran SIFIR |
| Y-63 | 6 | `MasterLicensePanelHostWindow` yalnız DI-da; naviqasiya qeydiyyatı YOX |
| Y-28 | 6 | `AnnualLeavePolicy`/`AccrualPeriod` — il dönümü hesablanmır |

**Artıq DÜZƏLİB olduğu təsdiqlənənlər (nümunə yoxlaması):** Y-09 (revoke asimmetriyası
bağlanıb), Y-15 (mərkəzi `NpgsqlDataSourceProvider`), Y-22 (30 s güzəşt silinib, tək mənbə),
Y-23 (cüt-nəzarət həddi tək oxu nöqtəsi), Y-57 (`SecretInputWindow` + `PasswordBox`).

> Qalan tapıntılar (`Y-01…Y-04`, `Y-07`, `Y-08`, `Y-11`, `Y-12`, `Y-17`…`Y-21`, `Y-29`,
> `Y-30`, `Y-32`, `Y-33`, `Y-35`, `Y-37`, `Y-39`…`Y-41`, `Y-43`, `Y-53`…`Y-56`, `Y-58`,
> `Y-60`, `Y-64`, `Y-65`) kod bazasında `Y-xx` işarəsi daşıyır — düzəliş **ehtimal olunur**,
> lakin bu sessiyada bir-bir təsdiqlənməyib.

---

## Commit vəziyyəti ⚠️

İşçi ağacda **330 dəyişmiş + 300+ yeni fayl commit OLUNMAYIB** (FAZA 2 + Kritik düzəlişlər +
FAZA 6-nın bu hissəsi). Son commit `f50c096` (2026-08-30, Faza 9 UI) bu işlərdən ƏVVƏLƏ aiddir.
