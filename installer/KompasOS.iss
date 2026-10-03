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

; AppVersion qurulmuş `KompasOS.UI.exe`-nin ProductVersion-undan gəlir —
; `build-setup.ps1` onu `/DAppVersionOverride=...` ilə ötürür.
; NİYƏ: burada sabit yazılsaydı `csproj`-dakı `Version` ilə ayrı sürüşərdi və
; müştəri «1.0.0» quraşdırıb Haqqında pəncərəsində başqa rəqəm görərdi.
; Aşağıdakı sabit yalnız FALLBACK-dır (ISCC əl ilə, skriptsiz çağırılanda).
#ifdef AppVersionOverride
  #define AppVersion AppVersionOverride
#else
  #define AppVersion "1.1.0"
#endif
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
; `ignoreversion` MƏCBURİDİR — unudulmuşdu və nəticəsi ağır idi.
;
; NƏ SINMIŞDI: Inno versiyalı faylları (exe/dll) versiyaya görə müqayisə edir və
; mövcud fayl KÖHNƏ DEYİLSƏ onu ƏVƏZ ETMİR. `AppVersion` buraxılışlar arasında
; 1.0.0-da qaldığı üçün hər təkrar quraşdırma binary-ni SÜKUTLA atlayırdı: quraşdırıcı
; «uğurla tamamlandı» deyir, `{app}\KompasOS.UI.exe` isə ƏVVƏLKİ build olaraq qalır.
; Yəni müştəriyə göndərilən düzəliş heç vaxt çatmır və nə o, nə biz bunu görürük —
; jurnalda da iz yoxdur. (2026-09-20: hash müqayisəsi ilə aşkarlandı; quraşdırmadan
; sonra `{app}` -dakı exe publish çıxışından FƏRQLİ idi.)
;
; Versiya nömrəsini hər build-də artırmaq da həll olardı, lakin o, intizama söykənir —
; bir dəfə unudulsa qüsur qayıdır. `ignoreversion` struktur həllidir: fayl HƏMİŞƏ əvəzlənir.
; MƏNBƏ BİRBAŞA PUBLISH ÇIXIŞIDIR — aradakı `dist\KompasOS` kopyası SİLİNDİ.
;
; NİYƏ: əvvəl ardıcıllıq `publish → dist\KompasOS → Setup.exe` idi, yəni buraxılışdan
; əvvəl İKİ addım lazım gəlirdi. Kopyalama unudulsa (və ya yarımçıq qalsa) ISCC KÖHNƏ
; `dist` məzmununu paketləyir və heç bir xəta vermir — Setup.exe uğurla yaranır,
; içindəki proqram isə əvvəlki build olur. `ignoreversion` qüsuru ilə birlikdə bu,
; düzəlişin müştəriyə çatmamasının İKİNCİ yolu idi.
;
;
; ═══ 2026-09-21 — PAKETLƏMƏ SÜRÜŞMƏSİ (ölçüldü, təxmin deyil) ═══════════════
; Yuxarıdakı şərh «tək mənbə var» deyirdi, LAKİN bu sətir csproj-un DEFOLT
; publish qovluğuna baxırdı, `build-setup.ps1` isə `-o dist\KompasOS` ilə
; BAŞQA qovluğa publish edir. Yəni iki «tək mənbə» fərqli yerə işarə edirdi.
;
; Nəticə ölçüldü:
;     bin\...\publish\KompasOS.UI.exe   08:58:57   238B6EF9…   ← KÖHNƏ
;     dist\KompasOS\KompasOS.UI.exe      13:24:08   3AC5B9DC…   ← təzə build
; Setup.exe birincini bükürdü. Yəni bütün günün düzəlişləri qurulan paketdə
; YOX idi və istifadəçi haqlı olaraq «heç nə dəyişməyib» deyirdi. Xəta da
; çıxmırdı: ISCC mövcud faylı tapıb uğurla paketləyirdi.
;
; İndi qovluq ÇAĞIRANDAN gəlir (`/DPublishDir=...`). Fallback yalnız .iss-i
; əl ilə IDE-dən kompilyasiya edən hal üçündür.
#ifndef PublishDir
  #define PublishDir "..\src\KompasOS.UI\bin\Release\net8.0-windows\win-x64\publish"
#endif
Source: "{#PublishDir}\*"; DestDir: "{app}"; \
    Excludes: "*.pdb,*.lib,*.exp,*.ilk"; \
    Flags: recursesubdirs createallsubdirs ignoreversion

; ─── Baza miqrasiyaları ──────────────────────────────────────────────────────
; NİYƏ PAKETƏ DÜŞÜR: bunlarsız quraşdırma YARIMÇIQDIR. Proqram açılır və DB-yə
; qoşulur, amma `000-rls-helpers.sql` tətbiq olunmayıbsa RLS köməkçiləri yoxdur,
; `003` isə fail-closed dayanır — müştəri «proqram işləmir» görür, səbəb isə onun
; əlində OLMAYAN bir SQL faylıdır. Əvvəl bu fayllar yalnız git repo-da idi:
; Setup.exe alan müştəri onlara heç vaxt çata bilmirdi.
; SIRA MƏCBURİDİR: 000 → 001 → 002 → 003 (bax `migrations\README.md`).
Source: "migrations\*.sql"; DestDir: "{app}\migrations"; Flags: ignoreversion
Source: "migrations\README.md"; DestDir: "{app}\migrations"; Flags: ignoreversion

; ─── Operator sənədləri ──────────────────────────────────────────────────────
; Quraşdıran şəxs ilk 10 dəqiqədə məhz bunlara baxır. Onlayn link əvəzinə paketə
; qoyulur: quraşdırma tez-tez şəbəkəsi məhdud kassa/server maşınında gedir.
Source: "FIRST_RUN_GUIDE.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\docs\DATABASE_RLS_SETUP.md"; DestDir: "{app}\docs"; Flags: ignoreversion

; ─── Operator skriptləri ─────────────────────────────────────────────────────
; `provision-tenant.ps1` vendor üçün yeni müştəri şirkəti açır; `reset-user-data.sql`
; demo/təlim datasını təmizləyir. Hər ikisi quraşdırmadan SONRA lazım olur, ona görə
; müştəri maşınında olmalıdır.
Source: "provision-tenant.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "refresh-schema-contract.ps1"; DestDir: "{app}\scripts"; Flags: ignoreversion
Source: "reset-user-data.sql"; DestDir: "{app}\scripts"; Flags: ignoreversion

[Dirs]
Name: "{commonappdata}\KompasOS"; Permissions: users-modify
Name: "{commonappdata}\KompasOS\logs"; Permissions: users-modify

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\{#AppExeName}"; Tasks: desktopicon
; Təlimat və miqrasiya qovluğu Start menyusundan bir kliklə açılır — quraşdıran
; şəxs `{app}` yolunu əlindən axtarmır (müştəri maşınında bu, ən çox itirilən addımdır).
Name: "{group}\Quraşdırma təlimatı"; Filename: "{app}\docs\FIRST_RUN_GUIDE.md"
Name: "{group}\Miqrasiyalar (SQL)"; Filename: "{app}\migrations"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "KompasOS-i işə sal"; Flags: nowait postinstall skipifsilent
