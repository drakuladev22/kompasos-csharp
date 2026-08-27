# KompasOS — C# / WPF Miqrasiya Bələdçisi

Bu fayl Claude Code sessiyaları üçün layihə kontekstidir. Yeni sessiyada
bunu ilk oxu, sonra kod yaz.

## Miqyas və Mənbə-Həqiqət

- **SPEC (mənbə-həqiqət):** `docs/KOMPASOS_FULL_SPEC_EXTRACTED.md` — 8858 sətir. Bütün biznes-qaydalar, DB sxemi, ekranlar, parametrlər burada. Ziddiyyət halında SPEC üstündür.
- **İşçi xülasə:** `docs/SPEC_SUMMARY_CSHARP.md` — SPEC-in dəqiq rəqəm/hex/qayda çıxarışları, tez istinad üçün.
- **Prompt-lər (icra qaydası):** `prompt/CSHARP_1_...md` → `CSHARP_8_...md`, sırayla.

## Texniki Stack

- **.NET 8** LTS, hədəf `net8.0` (Core, Infrastructure, testlər) və `net8.0-windows` (UI)
- **WPF** + **MaterialDesignInXAML 5.1** (əl ilə yazılmış custom kontrol YOX — MaterialDesign komponenti istifadə et)
- **CommunityToolkit.Mvvm 8.4** — `[ObservableProperty]`, `[RelayCommand]`
- **Microsoft.Extensions.DependencyInjection / Hosting 9.0**
- **Serilog 4.2** + File/Console sinks (Python `logging` ekvivalenti)
- **Supabase 1.1** (`Supabase` paketi)
- **BouncyCastle.Cryptography 2.4** (Fernet ekvivalenti — AES-256-GCM)
- **Isopoh.Cryptography.Argon2 2.0** (PIN hash)
- CSHARP-3-dən: **OpenCvSharp4 + Microsoft.ML.OnnxRuntime** (Face Control — RetinaFace + ArcFace R100 + MiniFASNet, dlib DEYİL — LFW 99.86% dəqiqlik)
- CSHARP-5-dən: **ClosedXML** (Excel), **QuestPDF** (PDF)
- CSHARP-7-dən: **Telegram.Bot**, **Google.Apis.Drive.v3**

## Solution Strukturu

```
KompasOS.sln
├── src/
│   ├── KompasOS.Core/              # Biznes məntiqi (net8.0)
│   │   ├── Domain/{Auth,Employees,Attendance}/
│   │   ├── UseCases/
│   │   └── Interfaces/
│   ├── KompasOS.Infrastructure/    # Xarici sistemlər (net8.0)
│   │   ├── Database/                # Supabase impl
│   │   ├── FaceControl/             # OpenCvSharp + DlibDotNet
│   │   └── Security/                # Argon2, Fernet-ekvivalent
│   └── KompasOS.UI/                # WPF (net8.0-windows)
│       ├── Views/                   # XAML ekranları
│       ├── ViewModels/              # MVVM
│       ├── Controls/                # Yenidən-istifadə edilən UI
│       ├── Themes/                  # KompasColors/Typography/Spacing
│       ├── Services/                # NavigationService, dialog və s.
│       └── Assets/                  # Logo PNG-lər
├── tests/
│   ├── KompasOS.Core.Tests/
│   └── KompasOS.Infrastructure.Tests/
├── scripts/                         # OnboardNewTenant CLI və s.
└── docs/
    ├── KOMPASOS_FULL_SPEC_EXTRACTED.md
    └── SPEC_SUMMARY_CSHARP.md
```

## Adi Komandalar

`dotnet` PATH-də olmaya bilər (winget-dən quraşdırılıb). Hər shell sessiyasında:

```powershell
$env:PATH = "$env:PATH;C:\Program Files\dotnet"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
$env:DOTNET_NOLOGO = "1"
```

| Məqsəd            | Komanda |
|-------------------|---------|
| Restore paketlər  | `dotnet restore KompasOS.sln` |
| Build             | `dotnet build KompasOS.sln --no-restore` |
| Release build     | `dotnet build KompasOS.sln -c Release` |
| Testlər           | `dotnet test KompasOS.sln --no-build` |
| Tətbiqi işə sal   | `dotnet run --project src/KompasOS.UI/KompasOS.UI.csproj` |
| Publish (Win x64) | `dotnet publish src/KompasOS.UI -r win-x64 --self-contained -c Release` |

## Dizayn Sistemi (Yaddaşlanma)

Bütün rəng/font/spacing tokenləri `src/KompasOS.UI/Themes/`-də XAML `ResourceDictionary` kimi. Kod-lardan hardcode hex İSTİFADƏ ETMƏ — həmişə `{DynamicResource Bg.Card}` və s.

### Brend sabitləri (temadan asılı deyil)
- Navy `#0B1D3A`
- Amber `#F5A623`
- Mint `#2DD4BF`

### Boşluq (8-pt şəbəkəsi)
xs=4 · sm=8 · ms=12 · md=16 · lg=24 · xl=32. Toxunma minimumu 44.

### Layout
`Header.Height=64`, `Sidebar.Width=244/64`, `Card.Padding=24`, `Card.Spacing=16`,
`Window.Min=1280×800`.

### Tipoqrafiya
Sans: `Inter, Segoe UI, Arial` (Regular/Medium/SemiBold). Ölçülər 11/13/15/19/26 + 40 (PIN).

## Konvensiyalar

- **MVVM:** hər View-in yanında ViewModel, `[ObservableProperty]` və `[RelayCommand]` istifadə et. Code-behind yalnız `InitializeComponent()` və UI-hadisə köprüləri üçün.
- **DI:** Bütün servislər `IServiceCollection`-ə qeydiyyat, ctor-ilə injection. `new` istifadə etmə (View-Model istisna).
- **Logging:** Serilog `ILogger<T>` DI ilə. Sətir interpolasiyası YOX — `{PlaceHolder}` istifadə et.
- **Async:** Bütün I/O əməliyyatları `Task`/`CancellationToken` ilə. UI-thread-i bloklama.
- **Thread-təhlükəsizlik:** SPEC Faza 12 → kamera `VideoCapture` YALNIZ dedicated `Task`-da; `Channel<T>` ilə mesajlaş.
- **Serverə etibar:** biznes qərarları `DateTime.Now` ilə DEYİL. `time_trust_level` sütununa istinad et.
- **Şifrələmə:** PIN Argon2id (Isopoh); `face_embedding` AES-256-GCM (BouncyCastle); `kompasos.config` AES-256-GCM.
- **GDPR:** deaktiv işçidə `face_embedding=NULL`, `face_embedding_history.status='PURGED'`.

## Faza Statusu

Hər faza tamamlandıqda bu cədvəli yenilə:

| Faza | Ad | Status |
|------|----|--------|
| CSHARP-1 | Layihə + dizayn + real Postgres bağlantısı | ✅ tamamlandı (`csharp-baseline`) |
| CSHARP-2 | RBAC + 64 permission | ✅ tamamlandı (`csharp-2-complete`) |
| CSHARP-3 | PIN/2FA/Session + ONNX Face skeleti | ✅ hissəvi (`csharp-3-onnx`) — model faylları drop-in gözləyir |
| CSHARP-4 | İşçi/Kiosk axını (use-case-lər) | ✅ hissəvi (`csharp-4-partial`) — kiosk WPF ekranı sonrakı iterasiyada |
| CSHARP-5 | HR modul (fine + Excel) | ✅ hissəvi (`csharp-5-partial`) — məzuniyyət/köçürmə/payslip PDF sonra |
| CSHARP-6 | Root Control (23 param) + Device | ✅ hissəvi (`csharp-6-partial`) — WPF ekranlar sonra |
| CSHARP-7 | Telegram/1C/Webhook + Inno Setup | ✅ hissəvi (`csharp-7-partial`) — Google Drive OAuth sonra |
| CSHARP-8 | Publish + Delivery hesabatı | ✅ (`v1.0-csharp-partial`) — Setup.exe build user-tərəfli |

## Qırmızı Xətlər

1. **SPEC-i "İCAD ETMƏ"** — flag adı, ROOT parametr adı, cərimə düsturu → SPEC-dən köçür.
2. **8 ROOT_ONLY flag** heç kimə (CEO belə) verilə bilməz.
3. **PostgreSQL `enforce_*` funksiyaları** DB-də mövcuddur — C# yalnız onları çağırır, MƏNTİQİ TƏKRARLAMIR.
4. **Kamera thread modeli** SPEC Faza 12-də təsvir olunub — Python səhvini C#-da təkrar etmə.
5. **Custom UI kontrol yazma** — MaterialDesign-in var olan komponentindən istifadə et.
6. **Hardcode açar/token .exe-də yoxdur** — hər zaman `system_limits` / `kompasos.config`.

## Bu Xülasəni Yeniləmə

Faza tamamlananda:
- Yuxarıdakı cədvəldə statusu ✅-ə çevir
- Faza-spesifik yeni konvensiya varsa, "Konvensiyalar" bölməsinə əlavə et
- Yeni git tag yarat (`csharp-baseline`, `csharp-rbac`, ...) və CSHARP-1 FAZA 6-dakı sxemə uyğun `docs/csharp_migration_progress.md`-i yenilə
