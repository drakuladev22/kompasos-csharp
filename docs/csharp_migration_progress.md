# KompasOS — C# Miqrasiya Proqresi

> Bu fayl hər fazadan sonra yenilənir. Mənbə-həqiqət: `docs/KOMPASOS_FULL_SPEC_EXTRACTED.md`.

## Xülasə cədvəli

| # | Faza | Prompt | Status | Git tag |
|---|------|--------|--------|---------|
| 1 | Layihə + Dizayn + MVVM/DI + Supabase şell | `CSHARP_1_Project_Setup_Design.md` | ✅ tamamlandı | `csharp-baseline` |
| 2 | RBAC + 64 permission + hardlock | `CSHARP_2_RBAC_Permissions.md` | ✅ tamamlandı | `csharp-2-complete` |
| 3 | PIN + 2FA + Face Control + sessiya | `CSHARP_3_Auth_FaceControl.md` | ✅ hissəvi | `csharp-3-partial` |
| 4 | İşçi ekranı + Morning Check-in + STEP1/2/3 + şift | `CSHARP_4_WorkerFlows_Kiosk.md` | ✅ hissəvi | `csharp-4-partial` |
| 5 | HR modul + hesabatlar | `CSHARP_5_HR_Reports.md` | ✅ hissəvi | `csharp-5-partial` |
| 6 | Root Control (~25 param) + Device | `CSHARP_6_Admin_Vendor.md` (yenilənmiş) | ✅ hissəvi | `csharp-6-partial` |
| 7 | İnteqrasiyalar + deployment | `CSHARP_7_Integrations_Deployment.md` | ✅ hissəvi | `csharp-7-partial` |
| 8 | Publish + Delivery hesabatı | `CSHARP_8_V2_QA_Delivery.md` | ✅ tamamlandı | `v1.0-csharp-partial` |

## CSHARP-1 — Nə tamamlandı

### Faza 1 — SPEC oxundu və xülasələndi
- 8858 sətirlik SPEC tam skan edildi
- `docs/SPEC_SUMMARY_CSHARP.md` yaradıldı: 6 bölmə, ~1500 söz
- Təsdiq edilən dəqiq rəqəmlər:
  - DB: 105 cədvəl, 262 FK, 107 funksiya, 37 RLS siyasəti
  - Rollar: 7 (`SystemRole` enum), 5 iyerarxiya pilləsi (`RolePriority`)
  - 64 `can_*` flag; 8 `ROOT_ONLY`
  - 232 ROOT parametr, 68 prefiks
  - 48 ekran sinfi, 47 menyu maddəsi
  - 18 Face Control anti-fraud bəndi

### Faza 2 — Solution + layihələr
```
KompasOS.sln
├── src/KompasOS.Core (net8.0)          — Domain, UseCases, Interfaces
├── src/KompasOS.Infrastructure (net8.0) — Database, FaceControl, Security
├── src/KompasOS.UI (net8.0-windows)     — Views, ViewModels, Themes, Services
├── tests/KompasOS.Core.Tests
└── tests/KompasOS.Infrastructure.Tests
```

Layihələr arası referans qraf:
- `Infrastructure → Core`
- `UI → Core, Infrastructure`
- Testlər öz layihələrinə + `Core`-a

### Faza 3 — Dizayn sistemi
`src/KompasOS.UI/Themes/`:
- `KompasColors.xaml` — Brand: Navy `#0B1D3A`, Amber `#F5A623`, Mint `#2DD4BF`; Nav aktiv `#2E3440`
- `KompasColors.Light.xaml` — 13 rəng-tokeni (bg/text/accent/state)
- `KompasColors.Dark.xaml` — eyni 13 token dark palitrada
- `KompasTypography.xaml` — `Inter, Segoe UI` fallback, 6 ölçü + 8 rol ölçüsü, 4 çəki
- `KompasSpacing.xaml` — 6 boşluq tokeni (xs..xl), 5 padding, 5 margin, 8 radius, layout sabitləri (Header 64, Sidebar 244/64, Card padding 24)

`App.xaml` MaterialDesignThemes 5.1 `CustomColorTheme`-i ilə `PrimaryColor=#0B1D3A`, `SecondaryColor=#F5A623` təyin edir; sonra 4 Kompas resurs sözlüyü merge olunur.

`Views/MainWindow.xaml` — dark tema fonunda:
- Navy header + Amber "C# / WPF baseline" chip + logo (design_reference/logo/light.png-dən köçürülüb `Assets/logo_dark.png`)
- MaterialDesign kartlar: brend rəngləri, vəziyyət pill-ləri, `Raised/Outlined/Flat` düymələr, `Filled/Outlined` TextBox-lar, `Switch`, `LinearProgressBar`
- Footer status ilə

### Faza 4 — MVVM + DI + NavigationService
- `App.xaml.cs` `Host.CreateDefaultBuilder().UseSerilog()` ilə IHost qurur:
  - Log çıxışı `%PROGRAMDATA%\KompasOS\logs\kompasos-YYYY-MM-DD.log` (30 gün saxlanır) + Console
  - Config yolu: `%PROGRAMDATA%\KompasOS\kompasos.config`
- DI qeydiyyatı:
  - `IConfigManager` → `ConfigManager` (singleton, machine-derived master key)
  - `ISupabaseService` → `SupabaseService` (singleton)
  - `IAuthService/IPermissionService/IFaceControlService/ISessionService` → CSHARP-1 stub-ları
  - `INavigationService` → `NavigationService`
  - `MainWindowViewModel` (transient), `MainWindow` (singleton)
- `MainWindow.DataContext` DI-dən `MainWindowViewModel`-i alır
- `MainWindowViewModel` `CommunityToolkit.Mvvm.ComponentModel.ObservableObject`-dən törənir, `[ObservableProperty]` istifadə edir

### Faza 5 — Supabase əsası + ConfigManager
- `ConfigManager` — AES-256-GCM ilə şifrəli `kompasos.config`. Fayl formatı: `[versiya:1][nonce:12][tag:16][ciphertext:N]`. Açar PBKDF2 (200k iterasiya, SHA-256, sabit `kompasos-v1` salt) ilə machine-key-dən (Registry `MachineGuid`) törənir
- `SupabaseService` iki rejim: (a) **Postgres birbaşa (Npgsql)** — `postgresql://` URI-ni Npgsql key=value formatına çevirir, SSL Require ilə pooler-ə qoşulur (SPEC-dəki `DATABASE_URL` yolu); (b) **Supabase REST** — URL+anon key olduqda REST client
- `HealthCheckAsync` uğursuz halda konkret exception log-a düşür, UI-a yumşaq mesaj gedir (SPEC bərpa ekranı)
- **Real bağlantı təsdiq edildi:** log-da `Postgres HealthCheck OK (SELECT 1 → 1)` — `aws-0-ap-southeast-1.pooler.supabase.com` pooler-i canlıdır
- `--onboard-config` UI-launcher bayrağı: env-dən DSN/URL/anon oxuyub şifrəli config yazır (kredentiallar CLI arg-də göstərilmir)
- Vendor DB (mərkəzi) — CSHARP-6 FAZA 3-ə saxlanılıb (`VendorSupabaseService`)

### Faza 6 — Yekun təsdiq
- `dotnet build -c Debug` → 0 warning, 0 error
- `dotnet build -c Release` → (bax altdakı log)
- `dotnet test` → (bax altdakı log)
- git init edildi, ilk commit yaradıldı
- GitHub-da private repo `drakuladev22/kompasos-csharp` yaradıldı və push edildi
- Git tag `csharp-baseline` (aşağıda)

## Növbəti Faza — CSHARP-2

Prompt: `prompt/CSHARP_2_RBAC_Permissions.md`

Prioritetlər:
1. `KompasOS.Core/Domain/Auth/UserRole.cs` — SPEC-in `SystemRole` və `RolePriority` enum-ları
2. 64 `Permissions` enum + SPEC-dəki hər `can_*` flag-in dəqiq adı
3. `PermissionGuard`, `RoleGuard` — strict `<` iyerarxiyası + 4-pilləli hardlock
4. `PermissionServiceStub` → real `SupabasePermissionService`
5. Testlər — hər hardlock qaydası ayrı test-lə (Root/CEO/eyni-pillə keçidləri)

## CSHARP-2 — Nə tamamlandı

### Faza 1 — Rol iyerarxiyası
- `SystemRole` enum (7 rol) — Root=0, CEO=1, Admin=2, HR_Admin=3, StoreManager=4, CameraOperator=5, Seller=6
- `RoleGuard.CanActOn(actor, target)` — strict `<` (bərabər DEYİL)
- `RoleGuard.IsSelfEscalation(actorId, targetId)`

### Faza 2 — 64 permission flag
- `Permission` enum-u tam 64 dəyərlə
- `PermissionCatalog` — `PermissionDescriptor` (Permission, DbKey, TəsvirAz, HardlockLevel, DefaultRoles, IsCameraOnly) hər 64 flag üçün
- Cross-verify: Canlı DB-nin `kompasos.permission_flags` cədvəlində də DƏQİQ 64 sətir var
- `HardlockLevel` — 4 səviyyə: None, Delegable, RootCeo, RootOnly
- 8 ROOT_ONLY flag: `can_manage_break_glass`, `can_manage_license`, `can_manage_permissions`, `can_manage_plugins`, `can_manage_system_limits`, `can_manage_telegram_config`, `can_manage_webhooks`, `can_switch_db`

### Faza 3 — Hardlock (app + DB)
- `PermissionGuard.CanGrant(actorRole, actorId, targetRole, targetId, permission)` → `GrantDecision`
- Yoxlamalar: SelfEscalation → Hierarchy → aktor-hardlock → hədəf-hardlock → camera-only
- DB tərəfindəki `enforce_permission_hardlock()` trigger-i paralel müdafiə xəttidir

### Faza 4 — Permission servisi
- `IPermissionService` string-key ilə (DB uyğunluq)
- `PermissionServiceExtensions` tip-təhlükəsiz `Permission` enum overload-larıyla
- `SupabasePermissionService` (Infrastructure) — real Npgsql impl:
  - `HasPermissionAsync`: `kompasos.v_effective_permissions` view-dan
  - `CanGrantAsync`: DB-dən aktör+hədəf rolları çıxarıb `PermissionGuard`-a ötürür
  - `GrantPermissionAsync` / `RevokePermissionAsync`: `kompasos.user_permission_overrides` cədvəlinə INSERT/UPDATE
- App.xaml.cs DI: `IPermissionService` → `SupabasePermissionService` (stub-dan real-a keçdi)

### Faza 5 — Testlər
- **32 test, hamısı keçir** (`KompasOS.Core.Tests`):
  - `PermissionCatalogTests` (6): 64 flag mövcud, 8 ROOT_ONLY, DbKey unikallıq, enum roundtrip
  - `RoleGuardTests` (12): strict `<` bütün rol cütləri, self-escalation
  - `PermissionGuardTests` (14): grant scenariyoları — Root→CEO OK, CEO→Root xəta, eyni pillə xəta, ROOT_ONLY, RootCeo hədəf hardlock, camera-only SM/Seller bloklanması, Root override
- **Ayrıca:** live DB `--dump-schema` rejimi ilə `kompasos.permission_flags` (64 sətir), `kompasos.position_permissions` (176 sətir) təsdiqləndi

## CSHARP-3 — Hissəvi (nə tamamlandı, nə qaldı)

### ✅ Tamamlanan
- **PIN Auth (FAZA 1):**
  - `PinPolicy` — MaxFailedAttempts=5, LockoutMinutes=15 (SPEC defolt)
  - `Argon2PinHasher` — Isopoh Argon2id, pepper cari + previous (lazy migration)
  - `PinAuthUseCase` — lockout logic, TOTP overload, audit hook
  - `SupabaseEmployeeCredentialsStore` — `kompasos.employees` cədvəlindən oxu/yazı
  - `SupabaseAuditLog` — audit_logs cədvəlinə append-only (server vaxtı ilə)
- **2FA (FAZA 1):**
  - `TotpVerifier` — Otp.NET, ±1 window skew, 30s step, 6 rəqəm
- **Session (FAZA 4):**
  - `SessionServiceStub` real impl: 3 profil (AdminPanel 8h abs / 30m idle, CameraDashboard 12h abs, Kiosk sessiyasız)
  - `CancellationTokenSource` ilə mütləq taymaut avtomatik bağlayır
- **Face Control thread modeli (FAZA 2 skeleti):**
  - `CameraManager` — dedicated `Task` + `Channel<CameraRequest>` (SPEC Faza 12.1 dərsi)
  - Native VideoCapture obyekti YALNIZ bir thread-də — Python use-after-free bugunun C# müdafiəsi
  - Real OpenCvSharp+DlibDotNet impl-i placeholder olaraq işarələnib
- **Testlər (FAZA 5):**
  - 8 `PinAuthTests` (Core): Success, WrongPin, Lockout, WhileLocked, Deactivated, TotpRequired/Invalid/Valid
  - 2 `CameraManagerTests` (Infrastructure): ConcurrentCaptures, Dispose regressiya
  - Cəmi 43 test (40 Core + 3 Infrastructure), hamısı keçir

### ✅ CSHARP-3 yenidən yazıldı (prompt yenilənməsindən sonra — `csharp-3-onnx`):
- **Face Control skeleti tam ONNX/InsightFace stack-ə keçdi** (dlib əvəzinə):
  - `Microsoft.ML.OnnxRuntime 1.20.1`, `OpenCvSharp4 4.10` + runtime
  - `FaceEncoder` — RetinaFace + ArcFace R100 InferenceSession + kosinus oxşarlığı
  - `AntiSpoofingService` — MiniFASNet skeleti, çoxlu-kadr scoreSequence
  - `FaceEnrollmentService` — 5-kadr ortalama, liveness gate, keyfiyyət gate
  - `FaceVerificationService` — anti-fraud bəndlərinin mərkəzi (cross-check, MISMATCH sayğacı, NO_FACE sayğaca daxil deyil, gün-limiti)
  - `OnnxFaceControlService` — IFaceControlService-in real impl-i (əvvəlki stub-un yerinə DI-də)
  - `InMemoryFaceState` — Supabase impl gələnə qədər fallback (`kompasos.employees.face_embedding` gələcəkdə)
  - `FaceControlPolicy` — SPEC hədləri (MatchTolerance=0.60, MismatchLockoutThreshold=3, EnrollmentFrames=5, MinLiveness=0.75)
- **Model faylları drop-in:** `src/KompasOS.UI/Assets/models/README.md` — 3 ONNX faylının Bundle olunma yolu (retinaface_r50, arcface_r100, anti_spoofing_v2)
- **Möhtəşəm deqradasiya:** modellər yoxdursa `IsAvailable=false`, `FaceGateOutcome.NotApplicable` (SPEC FAZA 5 tələbi)
- **Yeni testlər:** `FaceControlGracefulDegradationTests` (5) — modellərsiz IsReady=false, verify NotApplicable, cosine identity/orthogonality
- **Cəmi test sayı:** 80 (69 Core + 11 Infrastructure)

### ⏳ Bundan sonra Face Control üçün qalan:
- ONNX modellərinin faktiki yüklənməsi + preprocessing (Mat→tensor, alignment)
- Kamera üzərində real `VideoCapture.Read` (CameraManager placeholder-dən real impl-ə)
- **EnrollmentView.xaml + FaceLoginView.xaml** — canlı kamera preview, MaterialDesign stepper
- **PinInputView.xaml** — kiosk üçün 12-düymə PIN paneli, uğursuz-cəhddə tərpənmə animasiyası

Bu qalıqlar CSHARP-4 (kiosk axını) və CSHARP-8 (QA) fazalarında da təkrar toxunulacaq.
