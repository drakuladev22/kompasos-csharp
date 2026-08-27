# KompasOS — C# Miqrasiya Proqresi

> Bu fayl hər fazadan sonra yenilənir. Mənbə-həqiqət: `docs/KOMPASOS_FULL_SPEC_EXTRACTED.md`.

## Xülasə cədvəli

| # | Faza | Prompt | Status | Git tag |
|---|------|--------|--------|---------|
| 1 | Layihə + Dizayn + MVVM/DI + Supabase şell | `CSHARP_1_Project_Setup_Design.md` | ✅ tamamlandı | `csharp-baseline` |
| 2 | RBAC + 64 permission + hardlock | `CSHARP_2_RBAC_Permissions.md` | ⏳ pending | — |
| 3 | PIN + 2FA + Face Control + sessiya | `CSHARP_3_Auth_FaceControl.md` | ⏳ pending | — |
| 4 | İşçi ekranı + Morning Check-in + STEP1/2/3 + şift | `CSHARP_4_WorkerFlows_Kiosk.md` | ⏳ pending | — |
| 5 | HR modul + hesabatlar | `CSHARP_5_HR_Reports.md` | ⏳ pending | — |
| 6 | Admin/Vendor + Root Control + 232 parametr | `CSHARP_6_Admin_Vendor.md` | ⏳ pending | — |
| 7 | İnteqrasiyalar + deployment | `CSHARP_7_Integrations_Deployment.md` | ⏳ pending | — |
| 8 | V2 + QA + son paket + təhvil | `CSHARP_8_V2_QA_Delivery.md` | ⏳ pending | `v1.0-csharp` (planlanmış) |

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
