# KompasOS — Python → C# Migration: Orchestration Guide

This file tells Claude Code how the specialized subagents in `.claude/agents/` work together
on this migration. Read this before starting any multi-step migration task.

## Background
KompasOS is an enterprise retail-chain management desktop app (leave/fine/break tracking, shift
swaps, multi-server 1C ERP/POS integration, task engine, dashboard builder, health
diagnostics). It was originally built in Python 3.11+ (PySide6 + Supabase/PostgreSQL + local
SQLite offline buffer). The Python version had severe, unresolved stability issues (crashes,
freezing) that persisted even after a documented concurrency fix — this is the primary reason
for migrating to C#/.NET. **Any agent touching concurrency, threading, or async code must
treat this as a known-sensitive area and actively guard against reintroducing that bug class.**

## The team
| Agent | Owns | Never touches |
|---|---|---|
| `migration-architect` | Planning, structure, task routing, risk flagging | Writing feature code itself |
| `domain-logic-porter` | Business rules, penalty calc, leave verification, saga, RBAC rules | UI, SQL, CI/CD |
| `data-sync-agent` | Repositories, SQLite offline buffer, multi-server 1C connectors, DB switcher, encryption | Business rules, UI |
| `ui-xaml-agent` | All screens, XAML, role-based navigation, design system | Business logic, SQL |
| `qa-regression-agent` | Tests, regression checks against Python-era bugs | Feature code |
| `devops-packaging-agent` | CI/CD, signing, packaging, auto-update, license client | Feature code |

## Standard workflow for a migration task
1. **Route through `migration-architect` first** for anything that spans more than one file or
   layer. It decides which agent(s) handle it and in what order.
2. **Domain before data before UI.** If a feature touches all three layers (e.g. "port the
   shift-swap feature"), the sequence is:
   `domain-logic-porter` (entities + use cases + interfaces) →
   `data-sync-agent` (repository implementations against those interfaces) →
   `ui-xaml-agent` (screens consuming the use cases).
3. **`qa-regression-agent` runs after every layer**, not just at the end — catch regressions
   early rather than after three layers have compounded on top of a bug.
4. **`devops-packaging-agent` is invoked independently**, whenever build/release/licensing
   infrastructure is the actual task — it doesn't sit in the domain→data→UI chain.

## Non-negotiable rules that apply across ALL agents
- No secrets, credentials, or encryption keys in source, XAML, or committed config — ever.
- Audit-critical data (leave_requests, fines, audit_logs) is never resolved via
  last-write-wins; conflicts are surfaced, not silently merged.
- "Seeing a section = having permission for it" — the UI never renders content a role isn't
  authorized for, even in a disabled state.
- Fine calculations are always `max(0, delay) * 2 + requested`, based on VERIFIED time, never
  the operator's click timestamp.
- Store Managers can never hold return-verification, time-override, or fine-issuing
  permissions — enforce this in domain code, not just UI.
- Every manual override, DB switch, and appeal decision is written to an immutable audit log.

## When the person gives you a task
Just describe what needs to be done in plain language (e.g. "port the fine appeal workflow to
C#" or "build the HR appeals review screen"). Claude Code will match it to the right agent(s)
automatically based on their `description` fields — you don't need to name the agent
explicitly, though you can if you want to force a specific one.

---

<!--
  BİRLƏŞDİRMƏ QEYDİ (2026-09-05)

  Aşağıdakı hissə `CLAUD11E.md` faylından gəlir. Fayl adı yazı səhvi ilə yaradılmışdı
  («CLAUD11E» ≠ «CLAUDE») və nəticədə İKİ problem doğurmuşdu:

    1. Claude Code layihə təlimatı kimi YALNIZ `CLAUDE.md`-i yükləyir — yəni kod yazma
       qaydaları (§0–§10) heç bir sessiyaya düşmürdü.
    2. Repo boyu ~20 istinad «CLAUDE.md §2», «CLAUDE.md §5», «CLAUDE.md §7», «CLAUDE.md §10»
       deyir (o cümlədən `.github/workflows/ci.yml`-in build addımının adı). Həmin nömrəli
       bölmələr `CLAUDE.md`-də YOX idi — bütün istinadlar boşa çıxırdı.

  Ona görə məzmun birləşdirildi və `CLAUD11E.md` silindi. Bölmə nömrələri (## 0 … ## 10)
  QƏSDƏN olduğu kimi saxlanılıb ki, mövcud «§N» istinadları düz ünvana düşsün.
-->

# KompasOS — C# / WPF Miqrasiya Bələdçisi (Claude Code Execution Rules)

Bu fayl kodun necə yazıldığını izah edir — NƏ yazılacağını spesifikasiya deyir.
Python versiyasının `mm.md`-si C# portuna uyğunlaşdırılıb. Ziddiyyət halında
bu sənəd üstündür, `docs/SPEC_SUMMARY_CSHARP.md` və SPEC isə biznes-mənbələri.

---

## 0. Mənbələr

- **SPEC (mənbə-həqiqət):** `docs/KOMPASOS_FULL_SPEC_EXTRACTED.md` — 8858 sətir.
  Bütün biznes-qaydalar, DB sxemi, ekranlar, parametrlər burada.
- **İşçi xülasə:** `docs/SPEC_SUMMARY_CSHARP.md` — SPEC-in dəqiq rəqəm/hex/qayda çıxarışları.
- **Prompt-lər (icra qaydası):** `prompt/CSHARP_1_...md` → `CSHARP_8_...md`.
- **Delivery:** `docs/DELIVERY_REPORT.md` — hansı tag-da nə var, qalan iş.

## 1. Vəziyyət

8 fazadan hər birinin qatları yazılıb + UI shell + V2 features. **Faza qapıları
artıq YOXDUR** — hər dəyişiklik istənilən qatı toxuna bilər. Yalnız aşağıdakı
keyfiyyət qapıları qalır (§2).

| Faza | Status | Tag |
|------|--------|-----|
| CSHARP-1 | Layihə + dizayn + real Postgres | ✅ `csharp-baseline`, `csharp-1-complete` |
| CSHARP-2 | RBAC + 64 permission + hardlock | ✅ `csharp-2-complete` |
| CSHARP-3 | PIN/2FA/Session + ONNX Face | ✅ `csharp-3-onnx` (model faylları drop-in gözləyir) |
| CSHARP-4 | Worker use-case + KioskMainView | ✅ `ui-shell` |
| CSHARP-5 | Fine calc + Excel | ✅ `csharp-5-partial` |
| CSHARP-6 | Root Control 23 param + WPF | ✅ `ui-shell` |
| CSHARP-7 | 1C/Telegram/Webhook + Inno Setup | ✅ `csharp-7-partial` |
| CSHARP-8 | Publish + V2 (analytics, fraud, canary, a11y) | ✅ `v1.0-csharp-partial`, `v2-features` |

Repo: https://github.com/drakuladev22/kompasos-csharp

---

## 2. Keçilməli qapılar

Hər dəyişiklikdən sonra HAMISI keçməlidir:

```powershell
$env:PATH = "$env:PATH;C:\Program Files\dotnet"
dotnet build KompasOS.sln --no-restore -c Release -warnaserror   # 0 warning, 0 error
dotnet test  KompasOS.sln --no-build -c Release --logger "console;verbosity=minimal"
```

**`-c Release -warnaserror` QƏSDƏN yazılıb** (yenilənib 2026-09-05): CI qapısı MƏHZ budur
(`ci.yml` → `dotnet build KompasOS.sln --no-restore --configuration Release /warnaserror`).
Sadəcə `dotnet build` lokalda yaşıl olub CI-də sınırdı — bir dəfə 124 xəbərdarlıq xətaya
çevrilmişdi və CI aylarla test addımına ÇATMAMIŞDI.

Ölçüldü: build ~14s (təmiz), test ~70s, hazırda **4378 test, 0 skip**
(2185 Core + 1265 Infrastructure + 928 UI; 2026-10-04, rol gəzintisinin filial düzəlişlərindən sonra).

**Canlı baza duman testi:** `LiveBranchChatSmokeTests` produksiya repozitoriyasını REAL
bazaya buraxır (metadata oxumur — icra edir). Adi qaçışda erkən `return` edir; işə salmaq
üçün `KOMPASOS_LIVE_SMOKE=1` + `%PROGRAMDATA%\KompasOS\kompasos.config`. Yalnız OXUYUR.

**WDAC qeyd (bu maşın):** Windows Application Control kod dəyişikliyindən sonra
fresh-build DLL-ləri `0x800711C7` ilə bloklaya bilər. Semptom: `dotnet test`
"Could not load file or assembly ... Application Control policy has blocked" atır.
Həll:

```powershell
Get-ChildItem . -Recurse -Include *.dll | Unblock-File
dotnet test tests/KompasOS.Core.Tests --no-build          # ayrıca işlət
dotnet test tests/KompasOS.Infrastructure.Tests --no-build
```

WDAC ping-pong davranışı ilə bir test qrupu ilkin build-da tanımaya bilər — 2-ci
`--no-build` çağırışı adətən keçir. Sistem konfiqurasiyasıdır, kod dəyişikliyi ilə əlaqəsi yoxdur.

**Publish yalnız single-file-dır** (WDAC bypass — bax §7):

```powershell
dotnet publish src/KompasOS.UI -c Release
# → publish/KompasOS/KompasOS.UI.exe (~340 MB, hər şey bundle)
```

Runtime yoxlaması: `Start-Process publish/KompasOS/KompasOS.UI.exe` — 5 saniyə
canlı qalmalı, log-da `Postgres HealthCheck OK` görünməli.

---

## 3. Arxitektura qaydaları

### Qat sırası pozulmur

```
Core (Domain + UseCases + Interfaces)  ←  Infrastructure  ←  UI
```

- **`KompasOS.Core` heç vaxt** `Supabase`, `Npgsql`, `Isopoh.Cryptography.Argon2`,
  `Otp.NET`, `Microsoft.ML.OnnxRuntime`, `OpenCvSharp` istinad etmir. Yalnız
  BCL və `CommunityToolkit.Mvvm` (source generators, runtime asılılığı yoxdur).
- **Portlar** `Core/Interfaces/` altında **interface** olaraq təyin olunur,
  `Infrastructure/` altında implementasiya olunur.
- Port yalnız domen tipləri qaytarırsa `Core/Interfaces/`-ə gedir; UseCase-lə
  bağlı struktur qaytarırsa **use-case faylının yanında** təyin olunur (əks halda
  Core → UseCase asılılığı yaranır).
- `KompasOS.Infrastructure` yalnız `Core`-a bilir. UI-a istinad etmir.
- `KompasOS.UI` həm `Core`, həm `Infrastructure`-a bilir.

.NET-in project referens qraf-ı bu qatı SƏRT tətbiq edir — Python-dakı folder
konvensiyasından fərqli olaraq compile-time yoxlanır.

### Modullar bir-birinə birbaşa müraciət etmir (hadisə əsaslı)

Aggregate-lər hadisələri DƏRHAL yaymır — `AggregateRoot.RecordEvent()` ilə
toplayır, use-case save-dən SONRA `CollectEvents()` ilə götürür və dispatcher-ə
verir. Rollback halında hadisə heç vaxt yayılmır (§4).

Bax: `Core/Domain/AggregateRoot.cs`, `Core/Interfaces/IDomainEventDispatcher.cs`.

### Çox-aqreqatlı əməliyyat = koordinasiya (Saga tərzi)

Tək aqreqata toxunan əməliyyat sadə transaction-la kifayətlənir.
`MorningCheckInUseCase` iki aqreqatı (employee.credentials + attendance_record)
+ face gate + audit dörd yolu koordinasiya edir; uğursuzluqda kompensasiya
lazımdır. Hazırda bunu bircə tranzaksiya-atomu təmin etmir; **bu qalıq iş**
CSHARP-8 QA-də qeyd olunub.

---

## 4. Kod yazma qaydaları

### Placeholder QADAĞANDIR

`// TODO`, `throw new NotImplementedException()` (interface imzasından başqa),
`return null!;` ilə susdurma — YOXDUR. Hər fayl istehsalata hazır və tam
yazılmış olmalıdır.

**İSTİSNA:** ONNX modelləri (RetinaFace, ArcFace, MiniFASNet) hardware/lisenziya
səbəbindən drop-in gözlənilir. `FaceEncoder.Encode()` və `CameraManager` real
model faylları olmadıqda `IsReady=false` qaytarır, use-case-lər isə
`FaceGateOutcome.NotApplicable`-a keçir. Bu bir TODO deyil — **möhtəşəm
deqradasiya paternidir** (SPEC Faza 3 FAZA 5 tələbi) və `docs/Assets/models/README.md`-də
konkret hansı fayl gözlədiyi yazılıb.

### Şərhlər NİYƏ-ni izah edir, NƏ-ni yox

Modul başlığında və qeyri-aşkar qərarların yanında **niyə belə seçildiyi və
alternativin niyə rədd edildiyi** yazılır. Nümunə (`PermissionGuard.cs`):

> **RootOnlyTarget yoxlaması niyə var:** hardlock aktoru filtrelemek yetmir —
> Root öz-özünə ROOT_ONLY flag-ı CEO-ya "verə bilər" görünərdi. Hədəf yoxlaması
> struktur zəmanətin İKİNCİ qatıdır (birinci — hardlock, ikinci — hədəf rolu).

Yeni kod yazarkən mövcud fayllardakı şərh sıxlığını təkrarla.

### Dil

Bütün şərhlər, XML `<summary>`, istifadəçi mesajları və log açarları
**Azərbaycan dilindədir**. Class/method/enum adları ingiliscədir.

### Vaxt

Bütün `DateTimeOffset` **UTC** olmalıdır. **Domain kodu `DateTime.Now` və
`DateTimeOffset.Now` çağırmır** — `IServerClock` portu istifadə olunur ki,
vaxt-həssas qaydalar (lockout, timeout, etiraz pəncərəsi) deterministik test
oluna bilsin.

**İSTİSNA:** UI ViewModel-də `DispatcherTimer` görüntü üçün `DateTime.Now`
çağıra bilər (`MainWindow.xaml.cs` clock tick) — biznes qərar yolu deyil.

**TIME-1 struktur zəmanəti:** DB tərəfində `enforce_server_created_at`
BEFORE INSERT trigger-i `attendance_records`, `fines`, `audit_logs` və s. üzərində
client-verilən `created_at`-i `now()` ilə əvəzləyir. Kod tərəfi eyni qaydanı
`IServerClock` ilə tətbiq edir — **İKİ yer**, ikisi də zəruri.

### SQL

100% parameterized (`@name`). Npgsql-də `cmd.Parameters.AddWithValue(...)`.
Dinamik `WHERE`/`SELECT` fraqmentləri yalnız **sabit sətir siyahısından** qurulur
(`DiscoverColumnsAsync` → sütun adları) və şərhdə "sabit siyahıdan" qeyd olunur.

---

## 5. Təhlükəsizlik zəmanətləri (HARDCODED — dəyişdirilmir)

Bunlar "modul" DEYİL, struktur zəmanətlərdir və `system_limits` Feature Toggle
ilə söndürülə bilməz:

- **Anti-fraud vəzifə ayrılığı** — `can_verify_returns`, `can_override_return_time`,
  `can_issue_fines`, `can_publish_fines`, `can_resolve_sync_conflicts`,
  `can_approve_dual_control_override` heç vaxt `StoreManager`/`Seller`-ə verilmir.
  Kodda tətbiq: `PermissionCatalog.IsCameraOnly` + `PermissionGuard.CanGrant`
  `"CameraOnly"` reason kodu.
- **SEC-001** — kamera-tipli rol dual-control təsdiqini daşıya bilməz.
- **Strict Hierarchy Guard** — `RoleGuard.CanActOn(actor, target) = actor < target`
  STRICT (bərabər DEYİL).
- **Self-Escalation Guard** — aktor öz ID-si ilə hədəf ID-si eyni olsa bloklanır.
- **Dörd-pilləli hardlock** — `HardlockLevel` (`None/Delegable/RootCeo/RootOnly`);
  Root-un özü belə ROOT_ONLY-ni CEO-ya verə bilmir.
- **Vaxt-möhürü client-dən qəbul edilmir (TIME-1)** — həm `IServerClock`, həm DB trigger.

Hər qayda **İKİ yerdədir**:
- Kodda (`Core/Domain/Auth/`)
- DB trigger-ində (`enforce_permission_hardlock`, `enforce_server_created_at`, s.)

Birini dəyişəndə DİGƏRİ də dəyişməlidir.

### Audit yazısı istisna udmur

`IAuditLog.WriteAsync()` uğursuz olarsa istisna AŞAĞIYA buraxılır — sükutla
udulmur. Loglama fallback-i (Serilog-a) **əlavə** ola bilər, əvəz yox. Hazırkı
`SupabaseAuditLog`-un davranışı bu qaydaya uyğundur
(bax `Infrastructure/Database/SupabaseAuditLog.cs` başlığı).

**ZƏMANƏTİN HƏDDİ — ölçüldü 2026-09-21, oxumadan yazma.** Bu bölmə əvvəl «bütün
əməliyyat geri qaytarılır» deyirdi. **Belə deyil və heç vaxt olmayıb.** Repozitoriya
ilə audit AYRI bağlantılarda işləyir, yəni ortaq tranzaksiya yoxdur. Ölçü:
`StoreManagementUseCase` audit aktoru qüsuru ilə sınanda `stores` cədvəlində sətir
QALDI (QA02, 16:29:06), `audit_logs`-da isə `store.%` sətri sıfır idi — çağıran isə
istisna aldı. Yəni faktiki davranış budur:

| Nə | Zəmanətlidirmi |
|---|---|
| Audit uğursuzluğu çağırana ÇATIR (sükutla udulmur) | ✅ bəli |
| Audit uğursuz olsa iş sətri də geri qaytarılır | ❌ **XEYR** |

Bu, arxitektura boşluğudur: düzəlişi repozitoriya ilə auditin eyni
`TenantScopedNpgsqlSession`/tranzaksiyanı paylaşmasını tələb edir və bütün
use-case-lərə toxunur. Yeni kod yazarkən **atomiklik fərz etməyin**; audit
uğursuzluğu «heç nə olmadı» demək deyil, «bir hissəsi oldu, izi yoxdur» deməkdir.

### Bunlardan KƏNARDA qalan hər şey soft-coded-dir

Yeni sabit ədəd yazmazdan əvvəl özünüzə sual verin: bu, yuxarıdakı struktur
zəmanətlərdən biridirmi? Deyilsə, yeri `system_limits`-dədir.

| Nə | Hara yazılır | Kodda oxunur |
|---|---|---|
| Limit / taymaut | `RootControlCatalog` + DB `system_limits` | `IRootControlService.GetAsync(...)` |
| Yeni icazə flag-i | `PermissionCatalog._all` + DB `permission_flags` | `PermissionServiceExtensions.HasPermissionAsync(user, Permission.X)` |

Sinifdəki sabit YALNIZ **fallback** ola bilər (məs. `PinPolicy.Default`,
`FaceControlPolicy.Default`) və şərhində bunun fallback olduğu, həqiqi mənbənin
`system_limits` olduğu YAZILMALIDIR.

### ÜÇÜNCÜ hal: «Root parametri DEYİL» — qəbul edilmiş qərar

Bəzi sabitlər nə fallback, nə də struktur zəmanətdir: TƏRİFİN özüdür və Root-a
verilsəydi mənasını itirərdi. Siyahı BAĞLIDIR:

| Sabit | Yer | Niyə Root parametri deyil |
|---|---|---|
| `FormatVersion = 1` | `ConfigManager.cs` | Fayl formatının özü — Root-un ondan xəbəri yoxdur, versiya artımı kod dəyişikliyi ilə gəlir |
| `Iterations = 200_000` (PBKDF2) | `ConfigManager.cs` | Kriptoqrafik zəmanət parametri; Root aşağı endirsəydi config sındırıla bilərdi |
| `Salt = "kompasos-v1"` | `ConfigManager.cs` | Sabit salt (per-record salt Argon2-da) — Root parametri olsaydı köhnə config oxunmazdı |
| `MinRejectReasonLength = 10` | `AttendanceApprovalUseCase.cs` | Human-erqonomikası: qısa səbəb sükutla təsdiq kimi işləmir. Root onu 0-a endirsəydi ştrix boş göndərilərdi |
| `1e-9` (kosinus/pearson epsilon) | `FaceEncoder.cs`, `FraudDetectionUseCase.cs` | Sıfıra bölünmə mühafizəsi — Root parametri deyil, riyazi zərurət |
| `channel bounded/unbounded seçimi` | `CameraManager.cs` | `SingleReader=true` + `Unbounded` — kamera thread modelinin özü, Root Toggle-la fərqli deyil |
| `NpgsqlDbType.TimestampTz` | `SupabaseAuditLog.cs`, `SupabaseEmployeeCredentialsStore.cs` | SQL tipinin fiziki forması — Root parametri olsaydı sxema uyğunsuzluğu yaranardı |
| `LIMIT 200` (employee list) | `SupabaseEmployeeDirectory.cs` | UI dropdown-un ekranı sığdırma həddi; biznes mənası yoxdur |
| RSA-3072, Argon2id (64 MiB/3), AES-256-GCM, parça 1 MiB | `Backup/BackupKeyring.cs`, `BackupFileFormat.cs` | Nüsxə arxivinin kriptoqrafik zəmanəti; hər faylın başlığına yazılır, yəni gücləndirilsə də köhnə fayllar açılır |
| `MinLength = 12` (bərpa şifrəsi) | `Core/Domain/Backup/BackupPolicy.cs` | Bütün nüsxələrin yeganə açarını qoruyur; Root endirə bilsəydi bir parametrlə arxivin zəmanəti zəiflərdi |
| `StaleAfter = 26 saat` | `Core/Domain/Backup/BackupPolicy.cs` | «Gecə yuvası buraxılıb» tərifidir (24 saat + səhər möhləti), limit deyil |
| `ProbeTimeout = 10 s` | `Backup/TenantBackupService.cs` | Ekranın donmaması üçün fayl sistemi sorğusunun sərhədi (əlçatmaz UNC qovluğu); biznes mənası yoxdur |
| `IdleRelease = 30 s` | `FaceControl/CameraManager.cs` | Kamera boş qalanda cihazı buraxmaq — kamera thread modelinin hissəsidir (başqa proqram/Windows kameranı ala bilsin); biznes mənası yoxdur |
| Quraşdırma paketi kodu (20 simvol, qarışıqsız əlifba), Argon2id (64 MiB/3) + AES-256-GCM | `Security/InstallBundle.cs` | Şirkətin sirr açarını və pepper-i daşıyan faylın kriptoqrafik zəmanəti; zəiflədilmiş KDF parametrli fayl açılmır |
| Hissə ölçüsü `2 MiB` | `Storage/DriveApiClient.cs` (`ResumableChunkSize`) | Google tələbi (256 KiB-ın misli); hər hissə defolt 60 s taymautun içində qalsın — biznes mənası yoxdur |
| Götürmə müddəti `30 dəq` | `Core/Domain/Backup/BackupDriveCopy.cs` (`ClaimLease`) | Ölmüş prosesin işini azad etmə tərifi; azaltsa iki kompüter eyni faylı yükləyərdi |
| Turda şirkət başına `3` nüsxə | `Core/Domain/Backup/BackupDriveCopy.cs` (`MaxUploadsPerTour`) | Gecə işçisinin bir turunun sərhədi; qalanı növbəti turda gedir |

Bu sabitlər üçün şərh şablonu FƏRQLİDİR: "fallback" yazılmır, **niyə Root parametri olmadığı** yazılır.

---

## 6. Naxışlar (mövcud kodu təkrarla)

### Use case

```csharp
public sealed class XUseCase
{
    private readonly IXRepository _repo;
    private readonly IAuditLog _audit;
    private readonly IServerClock _clock;

    public async Task<Result> DoSomethingAsync(Guid actorId, ..., CancellationToken ct = default)
    {
        // 1. səlahiyyət (açıq istisna atır, sükutla "heç nə etmə" DEYİL)
        if (!await _permissions.HasPermissionAsync(actorId, Permission.X, ct))
            throw new UnauthorizedAccessException("...");

        // 2. domen qaydası entity-də
        entity.Mutate(...);

        // 3. yazma
        await _repo.SaveAsync(entity, ct);

        // 4. audit (istisna udulmur — geriyə buraxılır)
        await _audit.WriteAsync("x.done", actorId, ct);

        // 5. bildiriş (lazımsa)
        // ...
        return result;
    }
}
```

### AggregateRoot + hadisə

`Core/Domain/AggregateRoot.cs` istifadə et:

```csharp
public sealed class SomeAggregate : AggregateRoot
{
    public void Change() {
        // ...
        RecordEvent(new SomethingChanged(Id));  // yayılmır, TOPLANIR
    }
}

// Use case:
var events = aggregate.CollectEvents();
await _repo.SaveAsync(aggregate, ct);          // commit
await _dispatcher.DispatchAllAsync(events, ct); // save UĞURLU sonra
```

Save uğursuz olsa hadisə heç vaxt yayılmır — çünki `DispatchAll` `Save`-dən
SONRA çağırılır.

### Repository (Infrastructure)

- Sinif `IXStore` interface-ni implementasiya edir (Core-da təyin olunub).
- Npgsql `NpgsqlDataSource` singleton-u lazy `SemaphoreSlim` gate-i ilə qurulur.
- Parametrized SQL — hər dəyər `@name` ilə.
- `information_schema` üzərindən schema-adaptive query-lər (nümunə: `SupabaseEmployeeDirectory.DiscoverColumnsAsync`).

### View / ViewModel (WPF MVVM)

- ViewModel `CommunityToolkit.Mvvm.ComponentModel.ObservableObject`-dan törənir.
- `[ObservableProperty]` və `[RelayCommand]` attribute-ları.
- View code-behind yalnız `InitializeComponent()` + `DataContext = vm` + `Loaded += ...`.
- Biznes məntiqi View-də DEYİL, ViewModel-də.
- View data-driven olur, XAML DataTemplate-lərlə (nümunə: RootControlCenterView-in `ParamRowTemplate`).

### Ekran naviqasiyası

`INavigationService.NavigateTo(route)` — routes App.xaml.cs-də qeydiyyat.
Kod-da `nav.NavigateTo("my-day")`, XAML-də `Command="{Binding ...NavigateCommand}" CommandParameter="my-day"`.
(`kiosk` marşrutu yoxdur — silinib, bax §7 «Kiosk».)

---

## 7. Baza + Deployment

### Baza

**YENİLƏNİB (2026-09-07): sxem ARTIQ bu repodadır.** Əvvəlki qayda «DB-ni Python
quraşdırıcısı idarə edir» idi, lakin həmin Python layihəsi bu repoda YOXDUR — nəticədə
Setup.exe alan müştərinin boş bazasında proqram ümumiyyətlə qurula bilmirdi. İndi
`installer/migrations/00-base-schema.sql` bütün sxemi (105 cədvəl, 86 funksiya, 130
trigger, 104 siyasət, 7 görünüş) + sistem seed-ini + rol/qrant matrisini yaradır.

- **Yalnız oxu (runtime):** `information_schema` və `pg_catalog` üzərindən sxema kəşfi
- **Sxema-adaptive query-lər** — RLS və mövcud sütunlara uyğunlaşır
- **CRUD:** `kompasos.employees`, `kompasos.attendance_records`, `kompasos.system_limits`,
  `kompasos.audit_logs`, `kompasos.user_permission_overrides`, s.
- **DDL yalnız miqrasiya faylları ilə.** Sxem dəyişəndə fayl ƏL İLƏ redaktə edilmir,
  `installer/migrations/tools/` generatorları ilə YENİDƏN QURULUR.
- **YENİLƏNİB (2026-09-20): sxem DSN veriləndən sonra AVTOMATİK qurulur.** Əvvəlki qayda
  «tətbiq öz-özünə DDL icra ETMİR, operator `--apply-migrations` çağırır» idi — nəticədə
  müştəri DSN-i verir, config yazılır, proqram isə boş bazada açılıb heç kimi login edə
  bilmirdi və səbəb heç yerdə görünmürdü. İndi `OnboardingConfigService.ApplyAsync`
  config-i yazandan SONRA `SqlMigrationRunner`-i işlədir. Hər iki quraşdırma yolu
  (`--onboard-config` və Bərpa ekranı) eyni qıfdan keçir, yəni davranış eynidir.
  `--apply-migrations` operator aləti olaraq QALIR.
  - **Qoruyucu:** `00-base-schema.sql` YALNIZ boş bazada işləyir
    (`kompasos` sxemində cədvəl sayı = 0). Doldurulmuş bazada atlanır, çünki həmin fayl
    86 funksiyanı `CREATE OR REPLACE` edir və 104 policy-ni `DROP`/yenidən yaradır —
    mövcud quraşdırmada bu, sükutlu davranış itkisi olardı. Şübhə halında (yoxlama sınsa)
    «boş deyil» qəbul edilir. **Qapı `SqlMigrationRunner.ApplyAllAsync`-in ÖZÜNDƏDİR**
    (2026-10-03): əvvəl yalnız çağıranlarda idi və Root panelinin «Miqrasiyaları tətbiq et»
    düyməsi onu çağırmırdı — doldurulmuş bazada baza sxemini yenidən işlədərdi.
  - **Yeniləmə miqrasiyanı TƏTBİQ ETMİR** (Setup.exe də, `AutoUpdateWorker` də) — bu, Root-un
    addımıdır (Root paneli → «Miqrasiyaları tətbiq et», bir bazada bir dəfə). Unudulmasın deyə
    Root girişində `ISchemaMigrationStatus` qovluğu reyestrlə müqayisə edir (`GetPendingAsync`,
    yalnız oxu) və shell-də zolaq göstərir; tətbiqdən sonra zolaq özü yox olur. Bildiriş
    sətri DEYİL: miqrasiya bazaya aiddir, bildiriş bir şirkətə. Yalnız Root görür
    (`PendingMigrationsBannerTests`).
  - **Uğursuzluq `Saved`-i aşağı salmır:** config yazılıb, yalnız sxem qurulmayıb; səbəb
    `OnboardingApplyResult.SchemaError`-dadır. Birləşdirilsəydi istifadəçi düzgün DSN-i
    təkrar yazmağa çalışardı.
  - Miqrasiyalar `.exe`-nin yanındakı `migrations\` qovluğundan oxunur — həm Inno Setup
    (`DestDir: "{app}\migrations"`), həm dev build (`KompasOS.UI.csproj` → `Content`).
- **Qapı:** `BaseSchemaMigrationContractTests` — kodun istinad etdiyi hər cədvəl,
  7 sistem rolu, 64 icazə flag-i və hər funksiyanın `search_path` bəndi yoxlanılır

### Pooler: SESSİYA rejimi, `pool_size = 15` (ölçüldü 2026-09-21)

Bağlantı Supabase pooler-i üzərindəndir və o, **sessiya rejimindədir**. Eyni anda
15-dən çox bağlantı `XX000 (EMAXCONNSESSION)` ilə rədd olunur.

Praktik nəticələr:

- **Paralel diaqnostika məhdudlaşır.** QA gəzintisində dörd `KompasOS.UI.exe`
  nüsxəsi eyni anda işləyəndə limit doldu; üç nüsxə keçir. Alət yazarkən dəstə
  boyunu 3 saxlayın.
- **Ekran daxilində paralel sorğu SEÇİLMİR.** Trend ekranını sürətləndirərkən
  6 ayı eyni anda soruşmaq variantı rədd edildi və tək `GROUP BY` sorğusu
  seçildi (`MetricValuesByMonthAsync`) — bir ekran 6 bağlantı tutsaydı
  çox-mağazalı şəbəkədə bağlantı tükənərdi.
- Çox mağazalı istismar üçün pooler **tranzaksiya rejiminə** keçirilməlidir;
  bu, operator addımıdır.

### Deployment

Publish yalnız **single-file**:

```powershell
dotnet publish src/KompasOS.UI -c Release
```

**Niyə single-file:** Windows Application Control (WDAC) publish qovluğundakı
ayrı-ayrı DLL-ləri `0x800711C7` ilə bloklayır. Bundle bunu keçir (extract-to-temp
+ trust chain).

**csproj default-ları** (fərqli lazım olarsa CLI-də override et):
- `PublishSingleFile=true`
- `SelfContained=true`
- `RuntimeIdentifier=win-x64` (Release-də)
- `IncludeNativeLibrariesForSelfExtract=true`

**Setup.exe** üçün `installer/KompasOS.iss` Inno Setup skripti hazırdır —
istifadəçi sertifikatı olduqda `SignTool` sətrini uncomment et.

**Config yolları:**
- Şifrəli config: `%PROGRAMDATA%\KompasOS\kompasos.config` (AES-256-GCM)
- Loglar: `%PROGRAMDATA%\KompasOS\logs\kompasos-YYYY-MM-DD.log` (30 gün)
- Bootstrap: `KompasOS.UI.exe --onboard-config` env var-la — VƏ YA proqramın içindən
  Bərpa ekranındakı «Bağlantı quraşdırması» paneli (Ctrl+Shift+K). Hər ikisi eyni
  `IOnboardingConfigService`-i çağırır; DSN yazılmadan ƏVVƏL yoxlanılır.
- Diaqnostik dump: `KompasOS.UI.exe --dump-schema` → `schema-snapshot.json`
- **Nüsxədən bərpa:** Bərpa ekranı (Ctrl+Shift+K, login-siz) → «Nüsxədən bərpa», və ya
  `KompasOS.UI.exe --restore-backup <fayl.kbak>` + `KOMPASOS_RESTORE_PASSWORD`,
  `KOMPASOS_RESTORE_TARGET_DSN` (+ istəyə görə `KOMPASOS_RESTORE_SWITCH=1`) → `restore-backup.log`.
  Hədəf YALNIZ boş baza ola bilər (sxem yoxdur və ya şirkət yoxdur). «Bu bazaya keç» DSN
  dəyişməsidir və pre-auth qapısına tabedir (yalnız sistem qoşula bilmədikdə).
- **İkinci kompüter — quraşdırma paketi** (`Security/InstallBundle.cs`, `.kinstall`, 2026-09-28): işləyən
  kompüterdə Root/CEO «Cihazlar» → «Yeni kompüter üçün quraşdırma paketi» — DSN + HashPepper + sirr açarı
  (`kompasos.secret.key`) Argon2id + AES-256-GCM ilə 20 simvollu koda bağlanır (kod bir dəfə göstərilir,
  faylda yoxdur). Yeni kompüterdə Bərpa ekranı → «Paketdən quraşdır», və ya
  `--onboard-config` + `KOMPASOS_ONBOARD_BUNDLE` + `KOMPASOS_ONBOARD_BUNDLE_CODE`. **Qoruyucu:** şirkətdə
  artıq hesab varsa YENİ pepper yaradılmır (onboarding rədd edir) — ya paket, ya nüsxə lazımdır;
  qəsdən yeni pepper yalnız `KOMPASOS_ONBOARD_NEW_PEPPER=1` ilə. Köhnə sirr açarı silinmir,
  `.retired-*` kimi saxlanır və deşifrədə sınanır.
- **Loopback TLS istisnası** (`DsnConverter`, 2026-09-28): bütün hostlar `localhost`/`127.x`/`::1`
  isə TLS məcburi deyil (defolt `Prefer`, açıq `sslmode=disable` qəbul olunur) — Windows-un
  lokal Postgres-i SSL-siz gəlir. Uzaq hostda H-1 qaydası (məcburi `Require`) dəyişməyib.

**Kiosk — ayrıca terminal YOXDUR (silinib 2026-09-27, sahibin qərarı: «lazım deyil»):**

- **Kiosk funksiyaları «Şəxsi kabinet»dədir** (`my-day` marşrutu, `MyDayView` /
  `EmployeeHomeView`): fasiləyə çıxış (PIN → üz → növ → tam ekran kilid + geri sayım →
  qayıdış PIN-i, `Views/MyDay/BreakLockWindow`), tapşırıq sübutu, məzuniyyət, köçürmə,
  təhvil qeydi, xal/cərimə kartları. Satıcı login edəndə adi proqramı görür — rol kilidi
  yoxdur (sahibin 2026-09-21 qərarı «kiosk məntiqini proqramla birləşdirək»).
- **Silinənlər:** `KioskWindow` (`--kiosk` terminalı), `KioskShellViewModel`, `KioskLauncher`/
  `IKioskLauncher`, `KioskChrome`, `BreakPinDialog`, `KioskPinPadView`, `kiosk` marşrutu
  (`KioskMainView` + `KioskViewModel`), `Button.Kiosk.*` stilləri, `ShellViewModel.IsKioskLocked`.
  `--kiosk` bayrağı artıq heç nə etmir. Terminal yenidən lazım olsa, ayrıca iş kimi `git`
  tarixçəsindən bərpa edilməlidir (kod `5f3f982` commitində hələ tam durur) — yarımçıq geri gətirmə.
- **QALANLAR** (adında «Kiosk» olsa da «Şəxsi kabinet» işlədir — SİLİNMİR):
  `ViewModels/Kiosk/EmployeeHomeViewModel`, `ViewModels/Kiosk/KioskPinPadViewModel`
  (fasilə kilidinin PIN pad-i), `Views/Kiosk/EmployeeHomeView`, `Services/Kiosk/*`,
  `IKioskPinAuthenticator` (fasilə PIN-i yoxlaması).

**`Topmost` heç bir pəncərədə təyin edilmir** və bu, `NoWindowHijacksTheDesktopTests`
ilə bütün `src/KompasOS.UI` üzrə qapıdır. Səbəb: tətbiq bayrağı Ctrl+Alt+Del və
Ctrl+Shift+Esc-i bloklaya BİLMİR — yalnız nəticəsini gizlədir, yəni təhlükəsizlik vermir,
işləyən maşını donmuş göstərir (köhnə kiosk pəncərəsində məhz belə olmuşdu). Həqiqi kiosk
kilidi lazım olsa, o, OS səviyyəsindədir (Windows Assigned Access / Shell Launcher).

---

## 8. Tez-tez lazım olan yerlər

| Nə | Harada |
|---|---|
| İcazə flag kataloqu (64 flag) | `Core/Domain/Auth/PermissionCatalog.cs` |
| Rol iyerarxiyası | `Core/Domain/Auth/SystemRole.cs`, `RoleGuard.cs` |
| Hardlock qaydaları | `Core/Domain/Auth/PermissionGuard.cs`, `HardlockLevel.cs` |
| ROOT parametrləri (23) | `Core/Domain/RootControl/RootControlParameter.cs` (kataloq) + DB `system_limits` |
| Vaxt portu | `Core/UseCases/MorningCheckInUseCase.cs` (`IServerClock`), `Infrastructure/Database/SystemClock.cs` |
| Audit portu (istisna udmur) | `Core/UseCases/PinAuthUseCase.cs` (`IAuditLog`), `Infrastructure/Database/SupabaseAuditLog.cs` |
| PIN hash + lockout | `Core/UseCases/PinAuthUseCase.cs`, `Infrastructure/Security/Argon2PinHasher.cs` |
| Face Control (ONNX) | `Infrastructure/FaceControl/` (`FaceEncoder`, `AntiSpoofingService`, `FaceEnrollmentService`, `FaceVerificationService`) |
| Anti-fraud (dublik + collusion) | `Core/UseCases/FraudDetectionUseCase.cs` |
| Canary rollout + rollback | `Core/UseCases/CanaryRolloutUseCase.cs` |
| Kamera thread modeli (SPEC Faza 12.1) | `Infrastructure/FaceControl/CameraManager.cs` — dedicated Task + `Channel<T>` |
| Config şifrələmə (AES-256-GCM) | `Infrastructure/Security/ConfigManager.cs` |
| Route-əsaslı naviqasiya | `UI/Services/NavigationService.cs` — `nav.Register("route", typeof(TView))` |
| Recovery (Ctrl+Shift+K) | `UI/Views/Recovery/RecoveryView.xaml`, `MainWindow.xaml.cs`-də KeyBinding |
| Root Control 23 param UI | `UI/Views/RootControl/RootControlCenterView.xaml` — 4 tab, data-template ilə tip-uyğun redaktor |
| Analytics (LiveChartsCore) | `UI/Views/Analytics/AnalyticsView.xaml` |
| Dizayn tokenləri | `UI/Themes/KompasColors.xaml/.Light/.Dark`, `KompasTypography.xaml`, `KompasSpacing.xaml` |
| Bildirişlər (hadisə → zəng) | `Infrastructure/Notifications/DomainEventNotifications.cs` (hər emalçı `App.AddNotificationHandler<T>` ilə qeydiyyatda — `EveryNotificationEventIsRegisteredTests`), təsdiqləyən alıcılar `SupabaseNotificationWriter.InsertForPermissionHoldersSql` |
| Ad günü / «sabah bayramdır» | `Infrastructure/Notifications/DailyOccasionNotificationWorker.cs` (gündə bir dəfə, `onceSince` ilə kompüterlər arası təkrarsız) |
| Bildiriş / söhbət səsi | `UI/Services/IChatSoundPlayer.cs` (Windows səs sxemi: `Notification.Default` / `Notification.IM`), Root: `NOTIFICATION_SOUND_ENABLED`, `CHAT_NOTIFICATION_SOUND_ENABLED` |
| Sistem rolunda dəyişə bilən flag-lər (2 söhbət kanalı + 3 KPI/hədiyyə flag-i) | `PermissionCatalog.IsAdjustableOnSystemRoles` + `Position.AllowsFlagChange` — use-case VƏ flag matrisi pəncərəsi eyni metodu oxuyur; şablon (`tenant_id IS NULL`) bağlıdır |
| Ehtiyat nüsxə (həqiqi) | `Infrastructure/Backup/` — `TenantBackupService` (ixrac → şifrəli `.kbak` → oxuyub yoxlama → qeyd), `BackupSchedulerWorker` (gecə, qovluğa çıxışı olan ilk kompüter), `TenantTablePlan` (şirkət süzgəci), miqrasiya `026-backup-settings.sql` |
| KPI xalları + hədiyyələr | Domen `Core/Domain/Rewards/`, `Core/Domain/SalesPoints/MonthlySalesPoints.cs`; use-case `RewardCatalogUseCase`, `RewardRedemptionUseCase`, `MonthlySalesPointsUseCase`; baza `SupabaseRewardRepositories.cs`, `SupabaseMonthlySalesPointsSource.cs`; ekranlar `UI/Views/Rewards/` (`reward-catalog`, `reward-requests`, `sales-points-monthly`) + satıcının «Hədiyyələr» bölməsi xal kartında; miqrasiya `027-kpi-rewards.sql` |
| Söhbət düyməsi (sağ-aşağı) | `UI/Views/Support/ChatLauncherView.xaml` + `ChatLauncherViewModel` — texniki dəstək + filiallar arası; menyu bölməsi YOXDUR, `branch-chat` marşrutu yalnız «Tam ekranda aç»-dandır |
| Ehtiyat nüsxənin Drive-a ikinci nüsxəsi | `Infrastructure/Backup/BackupDriveCopyService.cs` (+ `BackupDriveCopyStore`, `BackupDriveClientFactory`), domen `Core/Domain/Backup/BackupDriveCopy.cs`, resumable `Storage/DriveApiClient.UploadFileResumableAsync`, miqrasiya `028-backup-drive-copy.sql`; spec `docs/superpowers/specs/2026-10-03-backup-drive-copy-design.md` |

### Mühit dəyişənləri

| Açar | Boş ola bilər? | Nəticə |
|---|---|---|
| `KOMPASOS_ONBOARD_PG_DSN` | ✅ (yalnız onboard rejimi) | Bootstrap zamanı config-ə yazılır |
| `KOMPASOS_ONBOARD_SUPABASE_URL`, `_ANON` | ✅ | REST client üçün — hazırda istifadə olunmur |
| `DOTNET_CLI_TELEMETRY_OPTOUT`, `DOTNET_NOLOGO` | ✅ | Build çıxışını təmizləyir |
| `KOMPASOS_SCENARIO_TENANT/_STORE/_CEO/_ROOT` | ❌ (ssenari rejimində) | QA iş günü ssenarisinin hədəfi — bax aşağı |

### QA: real iş günü ssenarisi (`--scenario`)

Statik audit (ekran açılırmı, düymə bağlıdırmı) «işləyirmi» sualına cavab **vermir**.
Ssenari rejimi əməliyyatın ÖZÜNÜ real bazada icra edir:

```powershell
# 1) Atılacaq QA şirkəti yarat (məhsulun öz provisioning yolu)
$env:KOMPASOS_PROVISION_COMPANY_NAME="QA Test Sebekesi"; # + STORE_*, CEO_*, ROOT_* — bax §7
KompasOS.UI.exe --provision-tenant     # → %PROGRAMDATA%\KompasOS\provision-tenant.result

# 2) İş gününü qaçır (ID-lər 1-ci addımın nəticəsindən)
$env:KOMPASOS_SCENARIO_TENANT="<TENANT_ID>"; $env:KOMPASOS_SCENARIO_STORE="<STORE_ID>"
$env:KOMPASOS_SCENARIO_CEO="<CEO_ID>";       $env:KOMPASOS_SCENARIO_ROOT="<ROOT_ID>"
KompasOS.UI.exe --scenario qa-out      # → qa-out\workday.txt
```

CEO 5 rol hesabı açır; satıcı PIN ilə girir, fasiləyə çıxıb qayıdır; kamera nəzarətçisi
təsdiqləyir və cərimə hesablanır; Root hardlock/self-escalation sınayır. Sonra **26
use-case-in 40 oxu metodu hər 7 rolla** çağırılır — rol sərhədi xəritəsi çıxır.

- **ID-lər məcburidir** — defolt qoyulsaydı alət təsadüfən müştərinin real şirkətinə yaza bilərdi.
- **«İcazə yoxdur» tapıntı DEYİL** — ayrıca kateqoriyadır (rol sərhədi).
- **Təkrar qaçış eyni nəticəni vermir**: vaxt saxtalaşdırılmır, soyuma müddəti real keçməlidir.

**Ehtiyat nüsxə ssenarisi** (`KOMPASOS_SCENARIO_PART=backup`, bax `Diagnostics/BackupScenario.cs`) —
yalnız `_TENANT` + `_CEO` + `KOMPASOS_SCENARIO_BACKUP_DIR` + `KOMPASOS_SCENARIO_BACKUP_PASSWORD`
tələb edir, `backup.txt` yazır. Ekranın `BackupAccessUseCase`-i ilə quraşdırma, gecə işçisinin
turu (səhər tutması, təkrarsızlıq, «köhnəlib → gündə BİR bildiriş»), «İndi Nüsxə Yarat», səhv/düzgün
şifrə ilə yoxlama, şifrə dəyişmə və qovluq xətaları real bazada, real faylla icra olunur. Qovluq
əlçatmazlığı ACL qadağası ilə simulyasiya edilir (qovluğu silmək olmaz — yoxlama lokal qovluğu
yenidən YARADIR). Faylın şirkət izolyasiyası ayrıca: `LiveBackupIsolationTests`
(`KOMPASOS_LIVE_BACKUP_FILE/_PASSWORD/_TENANT`) — hər sətrin `tenant_id`-si və uşaq cədvəllərin
valideyn istinadları EYNİ faylın içindən yoxlanır.

Rol üzrə UI gəzintisi (hər rolun gördüyü ekranlar + ölü düymə auditi):

```powershell
KompasOS.UI.exe --capture-screens out --capture-tenant <T> --capture-actor <ID> --capture-role Seller
```

### Runtime asılılıqlar

15+ NuGet paketi. Kritik olanlar:
- **MaterialDesignThemes 5.1** — `MaterialDesign3.Defaults.xaml` (5.x-də yeni ad)
- **Supabase 1.1** və **Npgsql 8.0.5** — REST + direct pooler (biz Npgsql-dan istifadə edirik)
- **Microsoft.ML.OnnxRuntime 1.20.1** — Face Control
- **LiveChartsCore.SkiaSharpView.WPF 2.0-rc5.4** — Analytics (NU1701 warning-i suppress edilib — WPF-də normal işləyir)

## 9. Spesifikasiyadan qəsdli deviasiyalar (C# porta xas)

Bunlar səhv deyil — sənədləşdirilmiş qərarlardır:

| Deviasiya | Səbəb |
|---|---|
| dlib əvəzinə **ONNX/InsightFace** | LFW 99.86% (dlib 99.38%) + cross-platform + daha yaxşı C# ekosistem |
| Supabase REST əvəzinə **Npgsql birbaşa** | `.env`-də `SUPABASE_URL`/`ANON_KEY` boşdur, `DATABASE_URL` var; Python versiyası da eyni yolla |
| 232 ROOT parametri əvəzinə **23** | Prompt yeniləməsi — 200+ texniki parametr kodda sabit qalır (thread sayı, timeout batch) |
| Single-file publish default | WDAC ayrı DLL-ləri bloklayır (0x800711C7) |
| Face Control impl-i placeholder | Model faylları (~400 MB) sonrakı iterasiyada drop edilir; framework hazırdır |

---

## 10. Qalan iş

Detallar `docs/DELIVERY_REPORT.md`-də. Xülasə:

1. **Real Face Control impl-i** — ONNX model faylları + preprocessing pipeline
   (Avtomatik yeniləmə ARTIQ işləyir: `AutoUpdateWorker` + Root açarları
   `auto_update_enabled` / `auto_update_tenant_id` / `auto_update_check_interval_hours`;
   manifest vendor panelindən müştəri bazasına `ITenantUpdatePublisher` ilə yazılır.)
2. **CameraManager** — real `VideoCapture.Read` OpenCvSharp ilə
3. **Sxema-adaptive digər sorğular** — bəzi query-lər hələ hardcoded sütun adlarına bağlıdır
4. **PDF payslip (QuestPDF)** — struktur hazırdır, template lazımdır
5. **Vendor DB (mərkəzi)** — canary rollout üçün ayrı Postgres/Supabase bağlantısı
6. ~~**Tenant multi-isolation**~~ — **BİTİB** (2026-09-05 yoxlandı). `TenantScope`/`StoreScope`,
   sorğularda `tenant_id` süzgəci, RLS policy və audit `tenant_id`-si mövcuddur; zəmanətlər
   `TenantIsolationRegressionTests`, `TenantGuardSqlShapeTests`, `RlsIntegrationTests` və
   use-case səviyyəli cross-tenant testləri ilə sübut olunur.
7. **Deep integration test-lər** — real DB üzərində E2E hələ dardır. İnfrastruktur QURULUB:
   `Integration tests (Postgres RLS)` iş axını TLS-li `postgres:16` qaldırır və
   `Requires=Postgres` trait-li testləri qaçırır. `Requires=KompasosSchema` trait-lilər isə
   production sxemasını tələb edir — onlar yalnız real dev DSN (`KOMPASOS_TEST_PG_DSN`
   sirri) veriləndə işə düşür.
8. ~~**Ödəniş xatırlatmaları**~~ — **ZƏNCİR BAĞLANDI** (#17/#30/#31). Mənbə
   (`SupabaseTenantBillingSource` → `v_license_payment_reminders`), planlayıcı
   (`PaymentReminderWorker`, gündə bir dəfə / 6 saatlıq tik), göndərici zənciri
   (jurnal → Telegram → **SMTP**) və `payments` ekranı (`can_manage_license`) mövcuddur.
   **QALAN OPERATOR İŞİ — İKİ MİQRASİYA:** `003-db-switch-and-reminders.sql`
   (`payment_reminders_log`, idempotentlik) və `007-smtp-delivery.sql` (`smtp_config`,
   şifrəli parol). İkisi də tətbiq olunana qədər davranış FAIL-LOUD-dur: planlayıcı günü
   möhürləmir və ekran səbəbi olduğu kimi göstərir — «göndərildi» illüziyası yaranmır.
9. **Fasilələr arası soyuma** (2026-09-21) — kod tam işlək, `LeaveVerificationUseCase`
   BLOKLAYIR (gündəlik say və aylıq həddən fərqli olaraq). Üç Root parametri:
   `BREAK_COOLDOWN_MINUTES` (10 — bütün icazələr arasında DÖŞƏMƏ),
   `LUNCH_BREAK_COOLDOWN_MINUTES` (240 — yalnız nahar),
   `TEA_BREAK_COOLDOWN_MINUTES` (60 — yalnız çay). Növ qaydası ÖZ növünə baxır; ümumi
   qayda nahar↔çay növbələşməsi ilə yan keçilməsinin qarşısını alır. Qərar
   `LeaveQuotaPolicy.EvaluateCooldown`-dadır (saf funksiya), faktlar bir sorğuda
   (`ILeaveQuotaReader.GetLastLeaveEndsAsync`). **Operator işi:**
   `012-break-cooldown.sql` üç sətri `system_limits`-ə yazır və yeni tenant seed-inə
   əlavə edir. Tətbiq olunmasa davranış DƏYİŞMİR (`DefaultLimits`-ə düşür) — yalnız
   Root-dan dəyişdirilən dəyər kalıcı olmur.
10. **Ehtiyat nüsxə — YAZILIB (2026-09-27), bərpa növbəti mərhələdir.** Əvvəl ekran yalnız
    `pending://` sətri yazırdı, «bərpa» isə `restored_at`-ı möhürləyirdi. İndi `TenantBackupService`
    YALNIZ bu şirkətin məlumatını (`tenant_id` + valideyn üzərindən uşaq cədvəllər; qlobal
    kataloqlar xaric) bir snapshot-da `COPY … CSV` ilə çıxarır, Brotli + AES-256-GCM parçaları ilə
    `.kbak` faylına yazır, faylı OXUYUB YOXLAYIR, sonra sətri qeyd edir. Açar: RSA açıq açar
    (insansız gecə nüsxəsi), gizli açar bərpa şifrəsi ilə (Argon2id) — həm bazada, həm HƏR faylın
    başlığında. Saxta «Bərpa et» silinib; yerinə «Yoxla» (şifrə ilə tam yoxlama).
    **Canlı yoxlandı 2026-09-28 (QA şirkəti, 22 ssenari addımı + izolyasiya testi 3 faylda):**
    105 cədvəl (96 `tenant_id`, 9 valideyn üzərindən, 6 qlobal xaric), ~2340 sətir, ~304 KB, ~40 s.
    Tapılıb-düzəldilənlər: `backup_type` xəritəsi bazanın CHECK-inə uyğun deyildi (`NIGHTLY` ≠
    `NIGHTLY_AUTO` — gecə nüsxəsi faylı yazılır, qeyd isə `23514` ilə düşürdü; qapı
    `BackupTypeMatchesTheSchemaTests`), ölmüş qaçışın `.partial` faylı qalırdı (indi kilid altında
    silinir), gün etiketi UTC-yə görə idi (03:00 Bakı nüsxəsi səhər «Dünən» görünürdü), 026 olmadan
    «Quraşdır» aktiv görünürdü. **Bilinən xüsusiyyət:** şifrə dəyişmə KÖHNƏ faylları yenidən şifrələmir —
    onlar o vaxtkı şifrə ilə də açılır (fayl öz açarını daşıyır).
    **Bərpa YAZILIB (2026-09-28)** — `Infrastructure/Backup/TenantRestoreService.cs`: fayl tam yoxlanır →
    hədəf boş olmalıdır → sxem miqrasiyalarla qurulur → sütun uyğunluğu YÜKLƏMƏDƏN ƏVVƏL →
    tək tranzaksiyada `session_replication_role = replica` + `COPY FROM` (trigger-lər atəşlənmir,
    orijinal vaxt möhürləri qalır) → sayılar manifestlə, hər FK hədəflə yoxlanır (trigger-siz yükləmənin
    əvəzi) → sequence-lər → hədəfin audit jurnalına `backup.restored` → commit. Parol/PIN pepper-i
    artıq nüsxənin içində (`secrets.json`, şifrəli); «Bu bazaya keç» onu config-ə yazır
    (`OnboardingRequest.RestoredPepper`). 2026-09-28-dən əvvəlki nüsxələrdə pepper YOXDUR — bərpa
    bunu qeyd kimi deyir. **Canlı bərpa APARILIB (2026-10-03):** QA nüsxəsi (28.09 06:19) paketdəki 1.1.0
    ilə təmiz Postgres 17-yə — 105 cədvəl, 2398 sətir, ~4 s, `NƏTİCƏ: OK`; müstəqil yoxlama: 1 şirkət,
    276 xarici açarın heç birində yetim sətir yox, `backup.restored` audit sətri var. Supabase-ə xas
    genişlənmə (`pg_cron`, `pgsodium`) TƏLƏB OLUNMUR. **Necə sınanır:** bu maşının 5432/5433
    instansiyalarının `postgres` parolu məlum deyil — parolsuz yol atılacaq klasterdir:
    `initdb -A trust` (scratchpad) + `pg_ctl … -o "-p 5499 -c listen_addresses=localhost" start`
    (`postgres.exe` admin hüquqlu shell-də başlamır; `pg_ctl` məhdud token yaradır), sınaqdan sonra
    `pg_ctl stop` + qovluğu sil. Sınanmayan: «Bu bazaya keç» (bu kompüterin config-ini dəyişir).
    **Drive-a ikinci nüsxə — YAZILIB (2026-10-03):** «Ehtiyat Nüsxə» ekranında «Google Drive-a da yüklə»
    açarı; şirkətin qoşulu Drive-ına `Ehtiyat nüsxələr` qovluğuna, 2 MiB hissələrlə + MD5 yoxlaması;
    lokal ilə eyni saxlama (əvvəl Drive faylı silinir); Drive-da 26 saat təzə nüsxə yoxdursa gündə bir
    bildiriş. «Gözləyir» hesablanır (açar ∧ `created_at ≥ drive_copy_since` ∧ `drive_file_id IS NULL`) —
    mövcud backup SQL-i dəyişmədi, `028`-siz lokal nüsxə işləyir. **OPERATOR İŞİ: `028`.**
    **Real Drive-a yükləmə sahib tərəfindən yoxlanmalıdır** (açar → «İndi Nüsxə Yarat» → Drive-da fayl).
11. **Baza/bulud keçidi yarımçıqdır** — `NpgsqlDatabaseMigrator.CopyAsync` `NotSupportedException`
    atır (məlumat köçürmə boru xətti yoxdur). Keçid açıq xəta ilə dayanır, sükutla «uğurlu» olmur.
12. ~~**Operator işi — üç miqrasiya**~~ — **TƏTBİQ OLUNUB 2026-09-28** (sahibin razılığı ilə,
    `--apply-migrations`): `024-store-tier-can-contact-support.sql`, `025-notification-sound.sql`,
    `026-backup-settings.sql`. Canlı bazada `026`-ya qədər hamısı var (jurnal
    `%PROGRAMDATA%\KompasOS\apply-migrations.log`).
13. ~~**AÇIQ MƏSƏLƏ — pepper hər kompüterin öz config-indədir**~~ — **HƏLL OLUNUB (2026-09-28)**:
    quraşdırma paketi (`.kinstall`, bax §7) pepper-i və sirr açarını kodla qorunan faylda ötürür; şirkətdə
    hesab varsa onboarding YENİ pepper yaratmağı rədd edir (səssiz «heç kim girə bilmir» halı bağlandı).
    Nüsxə də sirr açarını daşıyır (`BackupSecrets.SecretKey`).
14. **KPI xalları və hədiyyələr — YAZILIB (2026-09-28); `027-kpi-rewards.sql` canlı bazaya TƏTBİQ OLUNUB
    (2026-10-03, sahibin razılığı ilə).**
    Sahibin qaydası: 1C satışı aylıq cəmlənir → Root dərəcəsi (`SALES_POINTS_CURRENCY_PER_POINT`, defolt
    1000 AZN = 1 xal, aşağı yuvarlaqlaşdırma) → **təsdiqlə** yazılır (avtomatik deyil); təkrar təsdiq yalnız
    DELTA yazır (işçi+ay kilidi + «artıq verilmiş hələ X-dirmi» şərti). «Şübhəli satışlar» növbəsindəki
    sənəd xal vermir. Balans **kumulyativdir** — xal aydan-aya köçür, 6 aylıq sıfırlama söndürülüb
    (`cron_reset_sales_points` 027-də heç nə etmir). Hədiyyə: işçi kabinetdən istəyir → xal BLOKLANIR
    (ledger-dən silinmir) → «Gözləyir» → icraçıya bildiriş → «Təsdiqləndi — hazırlanır» / «Göndərildi» /
    «Rədd edildi» (səbəb ≥ 10, xal və stok geri). Üç flag — `can_approve_sales_points`, `can_manage_rewards`,
    `can_fulfil_rewards` — defolt Root+CEO, Root vəzifə matrisində sistem rollarına da aça bilir
    (`IsAdjustableOnSystemRoles`); öz xalını təsdiqləmək / öz hədiyyəsini icra etmək domendə bloklanır.
    **027 tətbiq olunmasa** flag-lər bazada yoxdur → heç kim (CEO da) üç ekranı görmür. Mövcud şirkətdə
    dərəcə sətri baza sxemindən köhnə defoltla (100) qala bilər — 027 onun üzərinə YAZMIR, Root panelində
    «Satış xalları & Hədiyyə» bölməsindən dəyişdirilir. SQL canlı bazada yoxlanıb
    (`LiveKpiRewardsSqlSmokeTests`, `KOMPASOS_LIVE_SMOKE=1`: oxu təsadüfi şirkətlə, DML yalnız `Prepare`).
15. **Canlı QA 2026-10-03 — tapılıb-düzəldilənlər** (iş günü ssenarisi 362 addım / 0 tapıntı, nüsxə
    ssenarisi 17/17, Root çəkilişi 72 ekran / 0 ölü düymə — tapıntılar ssenarinin ÖZÜNDƏ yox, jurnalda idi):
    - Avtomatik yeniləmə versiyanı Infrastructure assembly-sindən oxuyurdu, o isə 1.0.0.0 qalmışdı → versiya
      `Directory.Build.props`-a köçdü (TƏK mənbə; qapı `ProductVersionIsUniformTests`).
    - `FACE_ENROLLMENT_OVERDUE` `exception_sources`-da yox idi → real şirkətdə hər gecə `23503`, menecer
      xəbərdarlıq görmürdü. **OPERATOR İŞİ: `029-exception-source-face-enrollment.sql`** (qapı
      `ExceptionSourcesAreSeededTests` — yeni qayda kodu kataloqsuz ola bilməz).
    - Root paneli ~130 parametri ardıcıl ayrı sorğu ilə oxuyurdu (~20 s) → `IRootControlService.GetManyAsync`.
    - «POS hədləri» hər işçi üçün icazə+hədd sorğusu edirdi (+ hər işçi üçün `denied` auditi) →
      `PosThresholdUseCase.GetThresholdsAsync`. **Naxış:** ekranın yükləmə dövrəsində `await` = N gediş-gəliş;
      pooler Sinqapurdadır, hər biri 100–250 ms.
16. **Rol gəzintisi 2026-10-04 — FİLİAL ƏHATƏSİ** (7 rolun hamısı real QA hesabı ilə; 0 ERR, 0 ölü düymə).
    Əsas dərs: çəkiliş aləti VƏ menyu-marşrut testləri hər rola `AllStores` verirdi, yəni filial sızması
    struktur olaraq görünməz idi. İndi qayda TƏKDİR — `StoreScope.ForRole` (login, `--capture-*` və
    `MenuRouteParityTests` onu çağırır). Real əhatə ilə tapılanlar (menecer, öz filialında 10 işçi):
    - «İdarəetmə Paneli» kartı və «Analitika» şirkətin 36 işçisini sayırdı → `Services/VisibleEmployees`
      (siyahı ilə eyni mənbə).
    - «Müqayisə» menecerin menyusunda idi, use-case isə yalnız `AllStores` aktora işləyir → «texniki xəta».
      İndi `RouteAccessPolicy.RequiresAllStores` + menyu şərti.
    - Növbə matrisində filialsız CEO/Root sətirləri → yalnız şəbəkə əhatəli aktora (sahibin 22.09 qərarı qalır).
    - Çəkilişin «ikinci keçidi» (sintetik kamera rolu) indi yalnız Root gəzintisindədir.
