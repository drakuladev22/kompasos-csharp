; KompasOS Inno Setup skripti — SPEC Faza 11
;
; KODLAŞMA: bu fayl UTF-8 **BOM ilə** saxlanmalıdır. Inno Setup 6 BOM-suz .iss
; faylını sistem ANSI kod səhifəsində oxuyur və Azərbaycan hərfləri (ə/ş/ı/ğ/ü)
; sətir literallarında korlanır — məs. [Tasks] Description müştəriyə qarışıq
; simvollarla görünür. Redaktordan "UTF-8 with BOM" seçin.
;
; ─────────────────────────────────────────────────────────────────────────────
; BUILD ADDIMLARI
; ─────────────────────────────────────────────────────────────────────────────
;   1) dotnet publish src\KompasOS.UI -c Release -r win-x64 --self-contained -o dist\KompasOS
;   2) (sertifikat varsa) installer\sign-artifacts.ps1 -Path dist\KompasOS
;      ← installer-in İÇİNDƏKİ binarlar əvvəlcə imzalanmalıdır; Setup.exe-ni
;        imzalamaq içindəki faylları imzalamır.
;   3) ISCC.exe installer\KompasOS.iss   (aşağıdakı imzalama bölməsinə bax)
;
; ─────────────────────────────────────────────────────────────────────────────
; CODE-SIGNING (SPEC bölmə 1, CLAUDE.md §5) — sertifikat gələndə TEK ADDIM
; ─────────────────────────────────────────────────────────────────────────────
; Bütün imzalama məntiqi `installer\sign-artifacts.ps1`-dədir (Azure Trusted
; Signing / .pfx / HSM). Burada sertifikat, parol və ya thumbprint YAZILMIR.
;
; A) ISCC komanda sətrindən (tövsiyə edilən — bu faylda heç nə dəyişmir):
;
;      & "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" `
;          installer\KompasOS.iss `
;          /DSignSetup `
;          /S"kompasossign=powershell -NoProfile -ExecutionPolicy Bypass -File ""%CD%\installer\sign-artifacts.ps1"" -Quiet -Force -Path $f"
;
; B) Inno Setup IDE-dən (GUI):
;      1. Tools → Configure Sign Tools… → Add:
;           Name:    kompasossign
;           Command: powershell -NoProfile -ExecutionPolicy Bypass -File "C:\...\installer\sign-artifacts.ps1" -Quiet -Force -Path $f
;      2. Aşağıdakı `#define SignSetup` sətrini uncomment et (TƏK sətir).
;
; İmzasız build: heç bir bayraq vermə → Setup.exe imzasız çıxır. Belə build
; "UNSIGNED" etiketi ilə YALNIZ daxili test üçündür, müştəriyə verilmir.

#ifndef SignSetup
;   #define SignSetup      ; ← sertifikat gəldikdə bu TƏK sətri uncomment et (IDE yolu)
#endif

#define AppName "KompasOS"
#define AppVersion "1.0.0"
#define AppPublisher "KompasOS Team"
#define AppURL "https://kompasos.local"
#define AppExeName "KompasOS.UI.exe"

[Setup]
AppId={{6C7C88F1-9A3B-4B0F-8B3B-3B3B7B3B7B3B}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}
AppUpdatesURL={#AppURL}
AppCopyright=Copyright (C) KompasOS Team 2026
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableDirPage=no
DisableProgramGroupPage=yes
OutputBaseFilename=KompasOS-Setup-{#AppVersion}
OutputDir=..\dist
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; "x64" identifikatoru Inno Setup 6.3+/7-də köhnəlmişdir və kompilyator onu
; "x64os"-a çevirir — bu isə ARM64 Windows-da quraşdırmanı BLOKLAYIR.
; "x64compatible" həm doğma x64-ü, həm də ARM64-ün x64 emulyasiyasını qəbul edir;
; paket self-contained win-x64 olduğu üçün emulyasiya altında işləyir.
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
SetupIconFile=..\src\KompasOS.UI\Assets\kompas.ico

; VersionInfo — imzasız halda da Windows Properties → Details panelində
; və SmartScreen dialoqunda "Unknown publisher" əvəzinə bu qeydlər görünür.
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Setup
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersion}
VersionInfoCopyright=Copyright (C) KompasOS Team 2026

; ─── İmzalama (yuxarıdakı SignSetup bayrağı ilə aktivləşir) ───────────────────
#ifdef SignSetup
SignTool=kompasossign
; Uninstaller də imzalanır — əks halda uninstall zamanı SmartScreen/AV
; xəbərdarlığı çıxır və müştəri "virus" deyə düşünür.
SignedUninstaller=yes
; Timestamp serveri müvəqqəti əlçatmaz olarsa build sınmasın.
SignToolRetryCount=3
SignToolRetryDelay=1000
#else
#pragma message "DIQQET: Setup IMZASIZ build edilir (SignSetup verilmeyib) - musteriye paylanmamalidir."
#endif

[Languages]
Name: "az"; MessagesFile: "compiler:Default.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Masaüstündə qısayol yarat"; GroupDescription: "Əlavələr:"

[Files]
; Debug simvolları və linker artefaktları müştəri paketinə DÜŞMÜR.
; `DebugType=none` (csproj) onları onsuz da yaratmır — bu, ikinci müdafiə qatıdır
; ki, köhnə `dist` qovluğundan qalıq fayl təsadüfən paketə düşməsin.
; `.pdb`/`.lib` buraxılış quraşdırıcısında "release kimi hazırlanmamış paket"
; siqnalıdır və antivirus evristikasında lazımsız diqqət çəkir.
Source: "..\dist\KompasOS\*"; DestDir: "{app}"; \
    Excludes: "*.pdb,*.lib,*.exp,*.ilk"; \
    Flags: recursesubdirs createallsubdirs

[Dirs]
Name: "{commonappdata}\KompasOS"; Permissions: users-modify
Name: "{commonappdata}\KompasOS\logs"; Permissions: users-modify

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"; Tasks: desktopicon
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "KompasOS-i işə sal"; Flags: nowait postinstall skipifsilent
