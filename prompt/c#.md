# PYTHON-TO-CSHARP: EYNI DDD ARXITEKTURASININ TAM MİQRASİYASI

Python/PySide6 versiyasındakı BÜTÜN məntiqi, infrastrukturu, DDD
strukturunu C#/.NET 8/WPF-ə köçür. Bu, "bənzər bir şey qur" deyil —
"EYNI şeyi, C#-ın öz idiomları ilə qur" tapşırığıdır.

===============================================================================
MƏNBƏ-HƏQİQƏT FİLAYLARI (HAMISI OX, HAMISI İSTİFADƏ ET)
===============================================================================
1. `github.com/drakuladev22/kompas` — Python repo-su (birbaşa oxu)
2. `docs/KOMPASOS_FULL_SPEC_EXTRACTED.md` — tam spesifikasiya (yüklənib)
3. Python repo-sunun `src/` qovluğu — birbaşa mənbə kod

ƏVVƏLCƏ repo-nun BÜTÜN strukturunu oxu, sonra aşağıdakı ardıcıllıqla qur.

===============================================================================
HƏDƏF STACK (DƏYİŞMƏZ)
===============================================================================
- .NET 8 + WPF + MaterialDesignInXAML
- CommunityToolkit.Mvvm (MVVM pattern)
- Supabase-csharp (backend)
- Microsoft.ML.OnnxRuntime + InsightFace/ArcFace (Face Control)
- BouncyCastle (şifrələmə)
- Serilog (loglama)
- xUnit (testlər)

===============================================================================
PYTHON → C# EŞLƏŞDİRMƏ (HƏR QAT ÜÇÜN)
===============================================================================

**src/domain/ → KompasOS.Domain/**
```
Python                          C#
──────────────────────────────────────────────────────
entities/                    → Domain/Entities/
value_objects/               → Domain/ValueObjects/
interfaces/                  → Domain/Interfaces/
policies.py                  → Domain/Policies/SystemPolicies.cs
events/                      → Domain/Events/
```

**src/application/ → KompasOS.Application/**
```
use_cases/authentication.py  → Application/UseCases/Auth/AuthUseCase.cs
use_cases/leave_*.py         → Application/UseCases/Leave/
use_cases/fine_*.py          → Application/UseCases/Fine/
use_cases/shift_*.py         → Application/UseCases/Shift/
use_cases/root_control.py    → Application/UseCases/Root/
... (HAMISI, biri belə atlanmasın)
shared/saga_orchestrator.py  → Application/Sagas/SagaOrchestrator.cs
shared/event_bus.py          → Application/Events/EventBus.cs
```

**src/infrastructure/ → KompasOS.Infrastructure/**
```
security/encryption.py       → Infrastructure/Security/AesEncryption.cs
security/hashing.py          → Infrastructure/Security/Argon2Hasher.cs
persistence/                 → Infrastructure/Database/
offline/                     → Infrastructure/Offline/
storage/                     → Infrastructure/Storage/ (Google Drive)
timekeeping/                 → Infrastructure/Time/NtpDriftChecker.cs
erp/                         → Infrastructure/Erp/ (1C connectors)
licensing/                   → Infrastructure/Licensing/
updates/                     → Infrastructure/Updates/
backup/                      → Infrastructure/Backup/
notifications/               → Infrastructure/Notifications/
```

**src/presentation/ → KompasOS.UI/**
```
screens/                     → UI/Views/
controllers/                 → UI/ViewModels/
theme/tokens.py              → UI/Themes/KompasColors.xaml
shell/menu.py                → UI/Shell/NavigationService.cs
composition.py               → UI/App.xaml.cs (DI composition root)
```

**src/developer_panel/ → scripts/DeveloperPanel/**
(müştəri .exe-sinə DAXİL EDİLMİR — ayrı CLI tool)

===============================================================================
FAZA 0 — OXUMA (HƏR ŞEYDƏN ƏVVƏL)
===============================================================================
1. `github.com/drakuladev22/kompas`-ı tam oxu:
   - `CLAUDE.md` — layihə qaydaları
   - `src/domain/` — BÜTÜN entity və value object-lər
   - `src/application/use_cases/` — BÜTÜN use case-lər
   - `src/infrastructure/` — BÜTÜN infrastruktur qatı
   - `src/presentation/` — BÜTÜN ekranlar və kontrolerlər
   - `database/schema.sql` — DB sxemi (C#-da dəyişmir, eyni Supabase)
   - `docs/security_decisions.md` — SEC-001...SEC-017
2. Neçə use case, neçə entity, neçə ekran tapıldığını say.
**DAYAN, tam sayımı göstər.**

===============================================================================
FAZA 1 — DOMAIN QATI (KompasOS.Domain/)
===============================================================================
Python-dakı hər entity, value object, interface, policy-ni C#-a köçür:

- `Employee`, `LeaveRequest`, `AttendanceRecord`, `Fine` → C# record/class
- `Pin`, `Money`, `PermissionFlag` → C# record (immutable value object)
- Bütün domain interface-ləri (`IEmployeeRepository` və s.) → C# interface
- `policies.py`-dakı BÜTÜN qaydalar (`BR-001`, `BR-002`) → C# metodları
- Domain events → C# record-lar (`INotification` ilə MediatR üçün hazır)

**DAYAN, qurulmuş entity/value object sayını göstər.**

===============================================================================
FAZA 2 — APPLICATION QATI (KompasOS.Application/)
===============================================================================
Python-dakı HƏR use case-i C#-a köçür (biri belə atlanmasın):
- Hər `XxxUseCase` → C# `IRequestHandler<XxxCommand, XxxResult>` (MediatR)
- `saga_orchestrator.py` → `SagaOrchestrator.cs`
- `event_bus.py` → `EventBus.cs`
- Guard-lar (Hierarchy, Self-Escalation) → C# attribute/middleware
- BÜTÜN use case-ləri tamamladıqdan sonra say: neçəsi var?

**DAYAN, use case sayını göstər.**

===============================================================================
FAZA 3 — İNFRASTRUKTUR QATI (KompasOS.Infrastructure/)
===============================================================================
Python-dakı hər infrastruktur modulunu C# ekvivalenti ilə qur:

**Təhlükəsizlik (SEC-001...SEC-017 qaydalarına riayət et):**
- `encryption.py` (AES-256-GCM) → `AesEncryption.cs` (BouncyCastle)
- `hashing.py` (Argon2id + pepper) → `Argon2Hasher.cs`
- Pepper MÜTLƏQ var, `KOMPASOS_HASH_PEPPER` environment variable-dan

**Persistence:**
- Hər Python repository-si → C# `IXxxRepository` implementasiyası
- `UnitOfWork` pattern
- RLS context (Supabase-ə rol-əsaslı qoşulma)

**Offline buffer:**
- SQLite outbox → `Microsoft.Data.Sqlite` ilə eyni məntiq

**1C connectors (3 tip):**
- `HttpOneCConnector`, `ComOneCConnector`, `FileExchangeConnector`
- Strategy Pattern (Python-dakı eyni)

**Lisenziya:**
- `license_tenants` cədvəlinə `check_license_status` RPC
- Şifrəli lokal keş
- 15 dəqiqəlik yenidən-yoxlama (bloklanmış rejim)

**Yeniləmə:**
- `app_versions` cədvəlindən pull-model
- SHA-256 + Authenticode yoxlama
- Rollback

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 4 — UI QATI (KompasOS.UI/) — MaterialDesignInXAML ilə
===============================================================================
Python-dakı HƏR ekranı XAML + ViewModel kimi qur:

**Vizual əsas:**
- `theme/tokens.py`-dakı BÜTÜN rəng tokenləri → `KompasColors.xaml`
  (Navy `#0B1D3A`, Amber `#F5A623`, bütün tonlar)
- `design_reference/` qovluğundakı skrinşotları vizual referans kimi işlət
- MaterialDesignInXAML-in hazır komponentlərindən istifadə et

**HƏR Python ekranı → XAML View + ViewModel:**
- `screens/group_a.py` (Kiosk, Login, PIN) → `Views/Auth/`
- `screens/group_b.py` (İşçi paneli) → `Views/Worker/`
- `screens/group_c.py` (HR, Admin) → `Views/Admin/`
- `screens/group_d.py` (Drive, Dəstək) → `Views/Settings/`
- `controllers/root_control.py` → `Views/Root/RootControlCenterView.xaml`
- Developer paneli → `scripts/DeveloperPanel/` (ayrı, .exe-yə DAXİL DEYİL)

HƏR ViewModel-də:
- `[ObservableProperty]` (CommunityToolkit.Mvvm)
- `[RelayCommand]` (düymə bağlantıları)
- Permission yoxlaması (XAML Visibility binding-i ilə)

**DAYAN, neçə ekranın XAML-inin qurulduğunu göstər.**

===============================================================================
FAZA 5 — DI COMPOSITION ROOT (App.xaml.cs)
===============================================================================
Python-dakı `composition.py`-ın tam ekvivalenti:
- Bütün service-lər `IServiceCollection`-ə qeydiyyatdan keçir
- `IPermissionService`, `IFaceControlService`, `ILicenseService`...
- Startup: `--strict` rejimi (Python-dakı `--strict` bayrağının ekvivalenti)
- Konfigurasiyanın şifrəli `kompasos.config`-dən oxunması

**DAYAN, DI konteynerinin tam siyahısını göstər.**

===============================================================================
FAZA 6 — TESTLƏR
===============================================================================
Python-dakı test strukturunu xUnit-ə köçür:
- `tests/unit/` → `KompasOS.Core.Tests/`
- `tests/integration/` → `KompasOS.Integration.Tests/`
- `database/tests/test_guards.sql` — SQL testlər dəyişmir, eyni qalır

`dotnet test` — HAMISI KEÇSIN.
**DAYAN, nəticəni göstər.**

===============================================================================
YEKUN
===============================================================================
1. Python-dakı use case sayı vs C#-dakı: eyni olmalıdır
2. Python-dakı ekran sayı vs C#-dakı: eyni olmalıdır
3. `dotnet build` — SIFIR xəta
4. `dotnet test` — HAMISI KEÇSIN
5. Tətbiq açılır, MaterialDesignInXAML görünür, Supabase bağlantısı işləyir

QAYDA: Hər fazadan sonra DAYAN, mən "davam et" deməyincə keçmə.
Faza 0-da saydığın rəqəmlər (use case, entity, ekran) YEKUN fazada
eyni olmalıdır — azalma qəbul edilmir.
