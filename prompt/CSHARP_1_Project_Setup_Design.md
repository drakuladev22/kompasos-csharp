# CSHARP-1: .NET/WPF LAYIHƏ QURULMASI VƏ DİZAYN SİSTEMİ

KompasOS-u yenidən C#/.NET/WPF-də sıfırdan qururuq. Bu, birinci fazadır:
boş layihə, texniki əsas, dizayn sistemi. Mənbə-həqiqət:
`docs/KOMPASOS_FULL_SPEC_EXTRACTED.md` (bütün qaydalar, ekranlar,
cədvəllər, rənglər, parametrlər). Bu faylı ilk növbədə OX.

===============================================================================
TEXNIKI STACK (DƏYİŞMƏZ)
===============================================================================
- **.NET 8** (LTS, Windows 10/11 kiosk-PC-lər üçün sabit)
- **WPF** (Windows Presentation Foundation) — XAML-əsaslı UI
- **MaterialDesignInXAML** (`dotnet add package MaterialDesignThemes`) —
  hazır, müasir, axıcı Material Design komponentləri (düymə, kart, input,
  dialog, notification — HAMISI bu kitabxanadan, əldən yazma YOX)
- **Supabase-csharp** (`dotnet add package Supabase`) — backend
- **CommunityToolkit.Mvvm** (`dotnet add package CommunityToolkit.Mvvm`) —
  MVVM pattern, `[RelayCommand]`, `[ObservableProperty]`
- **Microsoft.Extensions.DependencyInjection** — DI container
- **Serilog** — loglama (məhz Serilog — Python-dakı logging modulunun
  C# ekvivalenti, strukturlaşdırılmış, aydın)
- **BouncyCastle** (`dotnet add package BouncyCastle.Cryptography`) —
  Fernet/AES-256 şifrələmə ekvivalenti
- **OpenCvSharp4** + **DlibDotNet** — Face Control (Python-dakı
  `face_recognition`/`dlib`-in birbaşa C# ekvivalentləri)

===============================================================================
FAZA 0 — AGENT (VARSA TƏKRAR YARATMA)
===============================================================================
--- csharp-architect ---
---
name: csharp-architect
description: KompasOS-u C#/WPF/MVVM-də sıfırdan qurur. SPEC faylını
  mənbə-həqiqət kimi işlədir.
tools: Read, Write, Edit, Bash, Glob
permissionMode: default
model: opus
---
Sən Senior C#/.NET Architect-sən. SPEC faylını OX, SONRA kod yaz —
heç bir Python-davranışını C#-da "eynilə" köçürməyə CƏHD ETMƏ (dillər
fərqlidir), SPEC-dəki BİZNES-MƏNTİQİNİ C#-ın özünə-uyğun şəkildə tətbiq
et. MaterialDesignInXAML-in öz komponentlərindən istifadə et — həmişə.

`/agents` ilə təsdiqlə, FAZA 1-ə keç.

===============================================================================
FAZA 1 — SPEC-i OX VƏ XÜLASƏ ET
===============================================================================
`docs/KOMPASOS_FULL_SPEC_EXTRACTED.md` faylını TAM OX. Sonra mənə
göstər:
1. Neçə cədvəl, neçə permission-flag, neçə ekran, neçə ROOT-parametr var.
2. Dizayn sistemindən: dəqiq rəng-hex-kodları (Navy `#0B1D3A`, Amber
   `#F5A623`), font (Inter), boşluq-şəbəkəsi.
3. Ən mürəkkəb 3 biznes-axını (sən özün seç — bunlar Faza 4-dən əvvəl
   planlaşdırılmalıdır).
**DAYAN, xülasəni göstər, təsdiq gözlə.**

===============================================================================
FAZA 2 — LAYIHƏ STRUKTURU VƏ SOLUTION
===============================================================================
`KompasOS.sln` yaradıb, bu strukturda projektlər əlavə et:

```
KompasOS/
├── KompasOS.sln
├── src/
│   ├── KompasOS.Core/          ← biznes məntiqi (C# Class Library)
│   │   ├── Domain/             ← entity-lər, value-object-lər
│   │   ├── UseCases/           ← SPEC-dəki hər use case sinfi
│   │   └── Interfaces/         ← DB/xidmət interfeyslərı
│   ├── KompasOS.Infrastructure/ ← Supabase, şifrələmə, kamera, face
│   │   ├── Database/           ← Supabase-implementasiya
│   │   ├── FaceControl/        ← OpenCvSharp4 + DlibDotNet
│   │   └── Security/           ← Argon2, Fernet-ekvivalent
│   └── KompasOS.UI/            ← WPF App layihəsi
│       ├── Views/              ← XAML ekranları (SPEC Faza 4-dən)
│       ├── ViewModels/         ← MVVM, [RelayCommand]
│       ├── Controls/           ← yenidən-istifadə edilən custom-widget-lər
│       └── Themes/             ← rəng, font, stil resurslari
├── tests/
│   ├── KompasOS.Core.Tests/
│   └── KompasOS.Infrastructure.Tests/
└── scripts/                    ← onboarding, migrasiya (Python-dan köçür)
```

Hər projeyi yaradıb, asılılıqları (`ProjectReference`) qurul, hər
projenin `dotnet build`-i KEÇSIN (boş, amma derlenilə bilən).
**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 3 — DİZAYN SİSTEMİ (MATERIALDESIGNINXAML İLƏ)
===============================================================================
`KompasOS.UI/Themes/` qovluğunda:

1. **`KompasColors.xaml`** — SPEC-dəki dəqiq rəng-dəyərləri ilə
   MaterialDesign rəng-palitrası:
   - Primary: `#0B1D3A` (Navy), PrimaryLight/Dark tonları
   - Secondary/Accent: `#F5A623` (Amber)
   - Dark-rejim fon: `#1C1C1E`, surface, card tonları
   - Light-rejim: ağ/boz tonlar

2. **`KompasTypography.xaml`** — `Inter` font-ailəsi, SPEC-dəki ölçü/
   çəki-dəyərləri (başlıq: 600-700, gövdə: 400-500, sətir-aralığı 1.4-1.6)

3. **`KompasSpacing.xaml`** — 8-punktlu şəbəkə (8,16,24,32,40px)
   `Thickness` resurslari kimi

4. **`App.xaml`** — MaterialDesign yükləməsi:
   ```xml
   <materialDesign:BundledTheme BaseTheme="Dark"
       PrimaryColor="DeepPurple" SecondaryColor="Lime"/>
   ```
   (bunlar placeholder — CustomColorTheme ilə Navy/Amber-lə ƏVƏZLƏ)

5. Tətbiqi işə sal, MaterialDesign-ın bazis-görünüşünü TƏSDİQLƏ.

**DAYAN, skrinşot (boş pəncərə, Navy/Amber-rənglərlə) göstər.**

===============================================================================
FAZA 4 — MVVM ƏSASI VƏ DI CONTAINER
===============================================================================
1. `App.xaml.cs`-də `IServiceCollection` qurul (DI container):
   - `ISupabaseService`, `IFaceControlService`, `IAuthService`,
     `IPermissionService` interfeysləri — `Core`-da
   - Onların implementasiyaları — `Infrastructure`-da
   - ViewModels `AddTransient` ilə qeydiyyatdan keçsin
2. Nümunə olaraq `MainWindowViewModel` + `MainWindow.xaml` yarat
   (boş, amma DI-dən düzgün alınan, MVVM-pattern-i nümayiş etdirən).
3. NavigationService-in əsasını qur — ekranlar arasında keçid,
   sonrakı fazalarda HƏR ekranın əlavə edilməsinə HAZIR.

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 5 — DB-BAĞLANTISI (SUPABASE, TENANT+VENDOR)
===============================================================================
SPEC-in Faza 7 (İnteqrasiyalar) bölməsini əsas götür:
1. `SupabaseService` — tenant-bazası bağlantısı (`config` faylından
   oxunan URL+açar, Python-dakı config-sistemi məntiqini SAXLA).
2. `VendorSupabaseService` — mərkəzi vendor-bazası bağlantısı (ayrı).
3. Sadə bir `HealthCheckAsync()` metodu — bağlantını sına.
4. `kompasos.config` faylının SPEC-dəki formatını (Fernet-şifrəli)
   C#-da oxuyan bir `ConfigManager` sinfi (BouncyCastle ilə).
5. Real bağlantını sına (test-tenant-a qoşul).

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 6 — TAM YENİLƏMƏ VƏ TƏSDİQ
===============================================================================
1. `dotnet build --configuration Release` — SIFIR xəbərdarlıq/xəta.
2. `dotnet test` — boş test-paketi keçir.
3. Tətbiq açılır: Navy/Amber rəngləri, MaterialDesign-komponentlər
   görünür, DB-bağlantısı uğurludur.
4. Layihəni `git init`, `git tag csharp-baseline` et.
5. `docs/csharp_migration_progress.md` yarat: "Faza 1 tamamlandı:
   layihə-strukturu, dizayn-sistemi, DB-bağlantısı quruldu. Növbəti:
   RBAC + autentifikasiya."

QAYDA: Hər fazadan sonra DAYAN, mən "davam et" deməyincə keçmə.
