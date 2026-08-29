# Tenant Multi-Isolation Audit — KompasOS C# Port

**Wave 5 planlaşdırma sənədi.** Yazar: `migration-architect` (plan-only).
Mənbələr: SPEC bölmə 5/7/8 + `KOMPASOS_FULL_SPEC_EXTRACTED.md` §RLS-lər (80 tenant_isolation policy) + Python `src/infrastructure/persistence/connection.py` (SEC-008 müqaviləsi).

Sənəd icra planıdır — heç bir src/ dəyişikliyi bura daxil deyil. Batch #A → #D ardıcıllığı Wave 6-dan sonrakı iterasiyalarda paylanır.

---

## TL;DR

C# port hazırda **tek-tenant fərziyyəsi** ilə işləyir. UI ViewModel-lərinin əksəriyyəti `ScopeTenantId = Guid.Empty` sabiti ötürür (27 fayl), `ICurrentActorContext` yalnız `ActorId` + `ActorRole` daşıyır (`TenantId` sahəsi ÜMUMİYYƏTLƏ yoxdur), və `SupabaseService` bağlantı açanda Python-un SEC-008 müqaviləsinə uyğun `SET LOCAL app.tenant_id` çağırmır. 21 Supabase adapter-in 6-sı sorğularında `tenant_id` şərtini ÜMUMİYYƏTLƏ istifadə etmir. Postgres tərəfindəki 80 RLS policy `current_tenant_id()` funksiyasını gözləyir, amma C# heç bir yerdə həmin GUC-u qurmur — nəticədə RLS ya block edir (bağlantı `service_role`-dursa) ya da tenant-lar arası leakage riski açıqdır.

Real multi-tenant üçün refactor: **4 batch, ~20-30 saat effort, 6 mini-wave, 75+ fayl toxunma, yüksək regresiya riski**. Aşağıda batch-lərin dəqiq sırası, hər batch-in giriş/çıxış müqaviləsi və "not-in-scope" siyahısı verilib.

---

## 1. Kod audit matrisi

### 1.1 Supabase adapter səviyyəsi (21 fayl, `tenant_id` referens sayısı)

Meyar: Adapter DML sətrində `WHERE tenant_id = @t` istifadə edirmi?

| Adapter | tenant_id refs | DML lines | Tenant-scope statusu | Şərh |
|---|---:|---:|---|---|
| `SupabaseAuditLog.cs` | 0 | 1 INSERT | **None** | `audit_logs` cədvəlində `tenant_id UUID nullable` var (SPEC L516). INSERT ONU DOLDURMUR — RLS `tenant_isolation` policy açıqdırsa hər tenant öz auditini yazacaq, əks halda cross-write. Kritik. |
| `SupabaseEmployeeCredentialsStore.cs` | 0 | 1 SELECT + 1 UPDATE | **None** | `employees` cədvəlində `tenant_id` var (SPEC L155). Employee ID-ni qlobal unikal fərz edir — cross-tenant leakage RİSKİ MÜMKÜN. |
| `SupabaseEmployeeDirectory.cs` | 0 | 1 SELECT + `LIMIT 200` | **None** | Employees siyahısı, hazırda dropdown üçün — istənilən tenant-ın işçisini qaytara bilər. |
| `SupabasePermissionService.cs` | 0 | 4 (SELECT/INSERT/UPDATE) | **None** | `v_effective_permissions` view + `user_permission_overrides`. `user_id`-ni açar götürür, tenant-ı yoxlamır. |
| `SupabaseRootControlService.cs` | 0 | 3 (SELECT/INSERT/UPDATE) | **None** | `system_limits` cədvəli SPEC-ə görə tenant-scoped (RLS policy L353). C# tərəfi `key` üzərindən oxuyur — tenant kontekstsiz. Python-da bu, `set_config` çağırışına etibar edir. |
| `SupabaseSystemLimits.cs` | 1 (schema disc) | 1 SELECT | **None** | Sxema-adaptive `system_limits` oxucu; `WHERE tenant_id` yoxdur. |
| `SupabaseFineRepository.cs` | 4 | 2 DML | **Partial** | Bəzi query-lərdə var, bəzilərində yoxdur. |
| `SupabaseBackupRepository.cs` | 4 | 3 DML | **Full** | `WHERE tenant_id = @tenantId` istifadə edir. |
| `SupabaseDbSwitchStores.cs` | 15 | 9 DML | **Full** | `db_endpoints`, `read_only_flags` — hamısı tenant-filter. |
| `SupabaseEmployeeDocumentRepository.cs` | 6 | 2 DML | **Full** | OK |
| `SupabaseErpServerRepository.cs` | 9 | 6 DML | **Full** | OK |
| `SupabaseFirstRunSetupStores.cs` | 10 | 4 DML | **Full** | `license_tenants` insert daxil olmaqla OK |
| `SupabaseOpsRepositories.cs` | 44 | 1 DML sətri (əsasən LINQ Where) | **Full** | OK |
| `SupabasePluginRegistry.cs` | 5 | 2 DML | **Full** | OK |
| `SupabasePositionRepository.cs` | 7 | 2 DML | **Full** | `positions` `tenant_id NULL OR = @t` (sistem rolları). OK |
| `SupabaseStaffingPatternRepository.cs` | 6 | 3 DML | **Full** | OK |
| `SupabaseTelegramConfigRepository.cs` | 8 | 4 DML | **Full** | OK |
| `SupabaseTenantBrandingRepository.cs` | 4 | 1 DML | **Full** | OK |
| `SupabaseWave3Repositories.cs` | 35 | 14 DML | **Partial** | 14 DML-in bəziləri `GetThreadAsync(ticketId)` kimi id-üzərindən oxuyur, `tenant_id`-ni SƏTİRDƏN oxuyur amma FİLTR etmir (L426-438) — kritik leakage riski. |
| `SupabaseWebhookRepository.cs` | 5 | 2 DML | **Full** | OK |

**Nəticə:** 21 adapter-dən 6 (~29%) tam tenant-sevvi (Full), 6 tenant-sevvi yoxdur (None), 9 qismən (Partial). Full olan repos-lar da təhlükəsiz DEYİL — RLS + session context yoxdursa `WHERE tenant_id = @t`-nin özü UI-dən gələn parametrə güvənir və UI hazırda `Guid.Empty` göndərir.

### 1.2 UI ViewModel səviyyəsi

`ScopeTenantId = Guid.Empty` sabiti fəallıqda:

- 27 fayl x 1-2 istifadə. Nümunə:
  - `ViewModels/Users/UserManagementViewModel.cs:53`
  - `ViewModels/Fines/FineManagementViewModel.cs:50,51`
  - `ViewModels/Positions/PositionManagementViewModel.cs:43`

Yəni real UI axını Repo-ya `tenant_id = 00000000-0000-0000-0000-000000000000` göndərir. Full-scoped repo-larda bu heç bir sətir tapmır (yaxşı, zərərsiz), amma multi-tenant DB-də DƏRHAL "empty result" verir — feature-lər boş görünəcək. Bu port zamanı bilərəkdən qoyulmuş **tap-me-later marker**-dir.

### 1.3 ICurrentActorContext boşluğu

`src/KompasOS.UI/Services/ICurrentActorContext.cs` fəallıqda yalnız `Guid ActorId` və `SystemRole ActorRole` daşıyır. `TenantId` sahəsi YOXDUR. Bu Wave 5 Batch #A-nın 1-ci addımı: interfeysi `TenantId` ilə genişləndirmə + real login (SPEC bölmə 2) UI axınına qoşulanda burada doldurulma.

---

## 2. Risk sinifləri

### 2.1 RLS (Row-Level Security) qorunması

SPEC-də 80 cədvəl `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())` policy-si daşıyır (`KOMPASOS_FULL_SPEC_EXTRACTED.md` L353, L680, L713 ... L3832). Cədvəllər:

- `app_scheduled_job_runs`, `app_version_tenant_targets`, `announcements`, `annual_leave_*`, `attendance_records`, `attrition_risk_scores`, `audit_logs`, `auth_sessions`, `backups`, `fines`, `system_limits`, `user_permission_overrides`, `positions` (dolayı) və s.

**Python müqaviləsi** (`src/infrastructure/persistence/connection.py:654-680`):

- HƏR tranzaksiyanın əvvəlində `set_config('app.tenant_id', <uuid>, true)` çağırılır (`true` = LOCAL, transaction sonunda avtomatik sıfırlanır, pool-a sızmır).
- Bu Postgres funksiyası `SET LOCAL app.tenant_id` ilə eynidir, amma parameter-bind dəstəklədiyi üçün seçilib.
- Boş kontekst → RLS bütün oxumaları BLOKlayır ("fail-closed").

**C# tərəfi:** heç bir yerdə `set_config` və ya `SET LOCAL` çağırılmır (`grep` təsdiq edir). Bağlantı `NpgsqlDataSource`-dan alınır və birbaşa sorğu edir. Nəticə:

- Bağlantı `service_role`-la açılıbsa (RLS bypass), bütün 80 policy susdurulur — hər sətir görünür. Cross-tenant leakage TAM açıqdır.
- Bağlantı adi `anon`-dursa, RLS boş kontekstlə SIFIR sətir qaytarır — UI hər yerdə boş görünür.

**Cari .env** (`docs/DELIVERY_REPORT.md`-yə görə) `DATABASE_URL` istifadə edir, yəni `postgres` service user — RLS bypass. Belədirsə, biz effektiv olaraq **tenant izolyasiyası olmayan single-tenant** olaraq işləyirik.

### 2.2 Cross-tenant queries (WHERE tenant_id yoxdur)

Qeyd olunan 6 "None" statuslu adapter siyahısı bölmə 1.1-də. Ən kritik:

1. **`SupabaseAuditLog.cs`** — audit YAZILARI tenant-siz. GDPR/audit-critical.
2. **`SupabaseWave3Repositories.cs::GetThreadAsync`** (L410-438) — id-üzərindən oxuyur, tenant filter yoxdur.
3. **`SupabaseRootControlService.cs`** — Root parametri tenant-a bağlıdır (SPEC L353), amma `key` üzərindən oxunur → başqa tenant-ın Root konfiqurasiyasını oxuya bilər.
4. **`SupabaseEmployeeCredentialsStore.cs`** — PIN/lockout counteri; id kollisiyası olarsa (nadir) bir tenant başqasının lockout state-inə təsir edə bilər.

### 2.3 Legacy defaults (`Guid.Empty` fallback)

`grep -rE "Guid\.Empty"` 29 UI VM-də `ScopeTenantId = Guid.Empty` göstərdi. Bu **tanınmış marker**-dir — Batch #A-nın giriş nöqtəsi.

Domain tərəfində `Position.cs:37` `Guid? tenantId = null` sistem rolları üçün (SPEC L155 `NULL OR = current_tenant_id()` policy-si) qanunidir — HR system role positions cədvəlində NULL saxlanılır.

`InMemoryStores.cs` (test/dev) `tenantId` parametrini required götürür (yaxşı) — refactor sırasında pozulmamalıdır.

---

## 3. Migration plan (mərhələli)

### Batch #A — Foundation (təxminən 4-6 saat)

**Məqsəd:** Tenant kontekst əkərini ekosistemə salmaq, cross-cutting yerdə bloklayıcı yoxlama.

Addımlar:

1. `ICurrentActorContext`-ə `Guid TenantId { get; set; }` əlavə + default `Guid.Empty` (hələ də login yoxdur — amma tip-səviyyəli mövcuddur).
2. Yeni value object: `Core/Domain/Tenants/TenantScope.cs`. Konstruktor `Guid.Empty` verilsə `InvalidOperationException` atır. Sinif `sealed record`, hər UC bunu parametr kimi qəbul edir.
3. `TenantScope.Assert(Guid tenantId, string operation)` static — Guard clause bütün UC-lərin başında.
4. `Infrastructure/Database/TenantScopedNpgsqlSession` — bağlantı wrapper:
   - `OpenAsync(TenantScope scope, ct)` → connection açır, TX başladır, `SELECT set_config('app.tenant_id', @t, true)` icra edir, TX qaytarır.
   - Bütün Supabase adapter-ləri bunun üzərindən keçəcək (Batch #B).
5. Real login yolu (SPEC bölmə 2 admin-tier) `LoginUseCase`-də employee-in `tenant_id`-sini `ICurrentActorContext.TenantId`-ə yükləyir. Onboard və Recovery axınları istisna edilir (o zaman TenantScope hələ qurulmayıb; RLS bypass olan `postgres` role-dan xüsusi endpoint istifadə etməli).

Çıxış müqaviləsi (Batch #B üçün): `TenantScope` mövcud, session wrapper hazırdır.

### Batch #B — Repository refactor (təxminən 10-14 saat)

**Məqsəd:** 21 Supabase adapter-ini `TenantScope`-a məcburi bağlamaq.

Addımlar:

1. Hər `IXStore` interface metoduna `TenantScope scope` parametri əlavə et — köhnə `Guid tenantId` overload-larını sil (yoxdur — Guid.Empty tələsi qapadılır).
2. Hər adapter methodu:
   - Session wrapper açsın (Batch #A step 4).
   - Hər SELECT/UPDATE/DELETE-ə `AND tenant_id = @t` əlavə et (halihazırda "Full" olanlar dəyişməz qalır; "Partial" və "None" olanlar toxunulur).
   - INSERT-də `tenant_id` sütununu doldur.
3. Kritik adapter-lər (bölmə 2.2 siyahısı) sırayla:
   - `SupabaseAuditLog` — `audit_logs.tenant_id` doldurulmalı (kolon artıq mövcuddur, SPEC L516).
   - `SupabaseRootControlService` — hər sorğuya `AND tenant_id = @t`.
   - `SupabaseWave3Repositories::GetThreadAsync` — assertion `if (rowTenantId != scope.TenantId) return null;` (fail-closed).
   - `SupabaseEmployeeCredentialsStore`, `SupabaseEmployeeDirectory` — filter əlavə et.
4. Test coverage (Batch #B davamı):
   - `TenantScopeGuardTests` — `Guid.Empty` → `InvalidOperationException`.
   - `CrossTenantLeakageTests` — Tenant A üçün `SaveAsync`, Tenant B kontekstində `GetAsync` → null qaytarmalı.
   - Bu test qrupu InMemoryStores-un TenantId dispatcher-i ilə də sınana bilər (real DB olmadan).

Regression riski: **YÜKSƏK**. 75+ fayl toxunulur (Adapter-lər + UC-lər + Interface + Test-lər). Hər Wave-də ~15 fayl toxunma məsləhətdir → 5-6 mini-wave.

### Batch #C — RLS aktivləşdirmə (təxminən 4-5 saat, real DB tələb edir)

**Məqsəd:** İkinci mühafizə qatı — DB tərəfi RLS-i məcburi et.

Addımlar:

1. Real DB (Postgres) — 80 policy artıq SPEC-də mövcuddur. Yoxlanış: `SELECT tablename FROM pg_policies WHERE schemaname = 'kompasos'` sorğusu C# tərəfdə `PostgresRlsProbe` (yalnız diaqnostik, `--dump-rls` flag-i ilə).
2. Bağlantı DSN-i `service_role`-dan `anon`-a keçir — RLS artıq bypass olmur. Bu, Batch #B-nin session wrapper-i `set_config` çağırdığından təhlükəsizdir (yoxsa hər şey qırılar).
3. Testcontainers integration test: Postgres container qaldırılır, SPEC-dəki miqrasiyalar tətbiq olunur, iki fərqli tenant konteksti ilə eyni sorğu edilir → fərqli nəticə. Bu Batch #C-nin son işidir.
4. Onboard axını üçün ayrı `service_role` bağlantı DSN — yalnız `--onboard-config` rejimində istifadə olunur (tenant hələ yoxdur).

Batch #C ONLY-if: real DB Testcontainers CI setup-ı hazırdırsa. Yoxdursa `qa-final` agent-i qaldırmalıdır.

### Batch #D — Multi-store scoping (təxminən 2-3 saat)

**Məqsəd:** Tenant içində rollara görə store-səviyyəsi scoping (Store Manager öz mağazasından kənarını görməməli).

Addımlar:

1. `ICurrentActorContext`-ə `Guid? ScopeStoreId` (Root/CEO üçün null, StoreManager üçün onun mağazası).
2. `StoreScope` value object — `TenantScope + optional StoreId`.
3. Adapter-lər `IStoreScopedRepository`-ə keçir — `WHERE store_id = @s` mübahisə olunan rol-larda əlavə olunur.
4. UI filter (SalesReview, Fines, Attendance) hazırda `ScopeStoreId = Guid.Empty` ötürür — real login-dən doldurulur.
5. Kamera Operator xüsusi: yalnız `cari_session_id` ilə məhdud (Face Control akışı — data-int / face-adapter Wave 5-də).

#### Wave 8 D-foundation — TAMAMLANDI (2026-08-29)

Foundation qatı `domain-logic-porter` tərəfindən yazıldı:

- `src/KompasOS.Core/Domain/Auth/StoreScope.cs` — 3 kateqoriyalı value object (`AllStores`, `ForStores`, `SingleStore`); `Assert(storeId, op)` fail-closed; `CoversStore(id)` yumşaq yoxlama; `Guid.Empty` HARD qadağa.
- `src/KompasOS.Core/Domain/Auth/StoreScopeViolationException.cs` — `IsSecurityCritical=true`; attempted store ID son 4 hex-ə maskalanır (existence disclosure qapısı).
- `src/KompasOS.UI/Services/ICurrentActorContext.cs` — `CurrentStoreScope` property əlavə olundu; dev bootstrap Root üçün `AllStores`.
- `src/KompasOS.Core/UseCases/AttendanceApprovalUseCase.cs` — PATTERN nümunəsi: `Approve/RejectAsync` metodlarına `StoreScope actorStoreScope, Guid recordStoreId` parametrləri əlavə olundu; SEC-check `actorStoreScope.Assert(recordStoreId, "attendance.approve")`.
- Test-lər: `StoreScopeTests` (19), `StoreScopeViolationExceptionTests` (6), `AttendanceApprovalStoreScopeTests` (4) → 29 yeni test, hamısı yaşıl.

**Növbəti Batch D mini-wave-lər üçün UC roadmap** (prioritet sırası — kioska yaxın olanlar birinci):

| Mini-wave | UC | Səbəb |
|---|---|---|
| D2 | `FineIssuanceUseCase`, `FineReviewUseCase`, `FineManagementUseCase` | Store Manager öz mağazasından kənara fine kəsə/təsdiq edə bilməməlidir (biznes zərəri ən yüksək). |
| D3 | `ShiftUseCase`, `MorningCheckInUseCase`, `ReturnConfirmationUseCase` | Attendance/shift kioska bağlıdır (Camera Operator `SingleStore`). |
| D4 | `PermissionRequestUseCase`, `PermissionApprovalUseCase`, `AnnualLeaveUseCase` | Store Manager öz işçilərinin icazə axınını görməlidir, amma başqa mağazanın işçisini rədd edə bilməz. |
| D5 | `SalesReviewQueueUseCase`, `PosThresholdUseCase`, `CatalogManagementUseCase` | Sales/POS eyni store-scope tələb edir. |
| D6 | `DeviceRegistrationUseCase`, `SyncConflictsUseCase`, `PayslipUseCase` | Cihaz və payslip mağazaya bağlıdır. |
| D7 | Qalan analytics/audit UC-lər | `MultiStoreBenchmarkUseCase` xüsusi: HR_Admin+ tələb edir (`AllStores`), başqaları rədd olunmalıdır. |
| D8 | Adapter səviyyəsi: `IStoreScopedRepository` interface + `WHERE store_id IN (@scope)` filter | Defense-in-depth ikinci qatı — UC assertion + repo filter. |
| D9 | UI ViewModel real login integration: `_actor.CurrentStoreScope` ötürülməsi | UC method arg-larına birləşdirmə. |

---

## 4. Risk hesabatı

| Risk | Ölçü | Azaltma |
|---|---|---|
| 75+ fayl toxunma → build qırılması | **YÜKSƏK** | Mini-wave: 15 fayl/wave, hər wave-də `dotnet build --no-restore` gate. |
| Cross-tenant leakage test şəbəkəsi | **ORTA** | Batch #B step 4-də unit + Batch #C step 3-də integration. |
| Onboard/Recovery axınında tenant hələ yox | **ORTA** | `service_role` bağlantı ayrıca DSN, `--onboard-config` və `--dump-schema` flag-ləri istisna. |
| `set_config` unudulmuş TX → RLS boş kontekstlə fail-close | **AŞAĞI** (fail-closed yaxşı) | Session wrapper həmişə açanda çağırır; wrapper kənarında bağlantı açmaq QADAĞAN — Roslyn analyzer və ya kod-review qaydası. |
| Python-C# davranış divergensiyası | **ORTA** | Python `set_config` müqaviləsi (`SEC-008`) qorunur; C# session wrapper-i eyni funksiyanı çağırır. |
| Bilərəkdən `Guid.Empty` istifadəsi qalır (test/dev) | **AŞAĞI** | `TenantScope` konstruktor məcburi bloklayır; unit-test-lərdə `TenantScope.ForTests(Guid.NewGuid())` factory. |

**Cəmi effort proqnozu:** Batch #A ~5h, Batch #B ~12h, Batch #C ~5h, Batch #D ~3h → **~25 saat**, 6 mini-wave üzərində paylanır.

---

## 5. Not-in-scope (bu iterasiyada YOX)

1. **Tenant deletion + data export** — Master Panel-də yeri var (Wave 5 skelet: `ui-master`). Sənədləşdirilir amma implementasiya sonra.
2. **Cross-tenant migration** — işçi köçürmə, mağaza tenant-dan tenant-a transfer. Domenin özündə arxitektura sual (audit-log immutability + saga kompensasiya).
3. **Federated queries** — bir sorğuda bir neçə tenant. Hazırda ehtiyac yoxdur; Master Panel-də vendor analytics üçün gələcəkdə lazım ola bilər — ayrıca `IVendorReadReplica` port.
4. **Row-level encryption per tenant** — kripto material-ın tenant-a bağlanması (envelope encryption). Hardware Security Module (HSM) inteqrasiyası tələb edir — ayrıca proje.
5. **Tenant-based rate limiting** — API/DB throttle. Postgres `pg_bouncer` səviyyəsində — infrastruktur qərarı.
6. **Custom domain per tenant** — self-hosted vs vendor-hosted routing. Deployment mövzusu.

---

## 6. Adapter əməliyyat sırası (mini-wave paylanması)

Batch #B iyirmi bir adapter-i altı mini-wave-ə bölür (hər dəfə **build gate keçmək** məcburidir):

| Mini-wave | Adapter-lər | Meyar |
|---|---|---|
| B1 | `SupabaseAuditLog`, `SupabaseSystemLimits`, `SupabaseRootControlService` | Cross-cutting, ilk qurulur (audit + config oxuma bütün UC-lərdə istifadə olunur). |
| B2 | `SupabaseEmployeeCredentialsStore`, `SupabaseEmployeeDirectory`, `SupabasePermissionService` | Auth axını — Batch #A step 5 login üçün lazımdır. |
| B3 | `SupabaseWave3Repositories` (35 refs, 14 DML) | Ən böyük fayl. Tək wave-də. `GetThreadAsync` kimi tenant-checkless sorğulara xüsusi diqqət. |
| B4 | `SupabaseOpsRepositories` (44 refs) | İkinci ən böyüyü, çoxu artıq Full. |
| B5 | `SupabaseDbSwitchStores`, `SupabaseFirstRunSetupStores`, `SupabaseBackupRepository` | Onboard/DR axını. |
| B6 | Qalan 10 adapter (Fine, Erp, Position, Plugin, Staffing, Telegram, TenantBranding, Webhook, EmployeeDocument) | Full-ə yaxın olanlar, cəld keçir. |

Hər mini-wave-də `dotnet build KompasOS.sln --no-restore` və `dotnet test tests/KompasOS.Core.Tests --no-build` yaşıl olmalıdır.

---

## 7. Bir-birindən asılılıq zənciri (Wave sequencing)

```
Batch #A (Foundation)
    |- ICurrentActorContext.TenantId  --+
    |- TenantScope value object         +-- Batch #B ilə paralel EDİLƏ BİLMƏZ
    +- TenantScopedNpgsqlSession   -----+
                                          |
                                          v
                    Batch #B (B1 -> B2 -> B3 -> B4 -> B5 -> B6)
                                          |
                                          v
                          Batch #C (Real DB + Testcontainers)
                                          |
                                          v
                        Batch #D (Store scoping)
```

Batch #A-nın step 5-i (`LoginUseCase` bağlanışı) Batch #B2 ilə paralel gedə bilər.

---

## 8. Referens: Python müqavilələri (qorunmalı davranış)

1. `src/infrastructure/persistence/connection.py:654-680` — `set_config('app.tenant_id', ..., true)` per-transaction.
2. `src/main.py:225` — `tenant_id = %s` AÇIQ ŞƏRTİ RLS-ə ƏLAVƏ ikinci qatdır (CLAUDE.md-də sənədləşdirilib).
3. `src/domain/interfaces/ports.py:3216` — SEC-008 müqaviləsi: `begin()` HƏR TX-nin əvvəlində.
4. `src/application/use_cases/announcements.py:246`, `attrition_risk.py:451`, `exception_engine.py:597`, `field_reports.py:760`, `pos_threshold.py:212`, `employee_documents.py:363` — **Üçüncü izolyasiya qatı**: UC səviyyəsində `if entity.tenant_id != actor.tenant_id: raise` (RLS + repo şərtindən SONRA belə əlavə yoxlama).
5. `src/domain/value_objects/licensing.py:237` — Yanlış `tenant_id` və ya RLS bloku ilə xəta təsnifatı.

Bu naxışların hər üçü (RLS + repo WHERE + UC assertion) C# porta gətirilməlidir. Batch #A + #B birinci iki qatı, Batch #C üçüncü qatı bərpa edir. UC-səviyyəli assertion Wave 6-ya köçürülür (ayrıca `TenantAssertionInterceptor` — cross-cutting).

---

## 9. Yekun

- **Auditin nəticəsi:** C# port hazırda tenant-izolyasiyasız (effektiv single-tenant, `service_role` DSN ilə).
- **Struktur zəmanət:** Batch #A + #B + #C SPEC bölmə 5/7/8 və Python SEC-008 müqaviləsini bərpa edir.
- **Effort:** ~25 saat / 6 mini-wave / 75+ fayl.
- **Risk:** yüksək regression, mütləq wave-per-wave build gate.
- **Bu sənəd:** yalnız plan. Kod dəyişikliyi Wave 6 və sonrakı iterasiyalarda paylanır.
