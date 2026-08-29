; KompasOS Inno Setup skripti — SPEC Faza 11
;
; Build addımları:
;   1) `dotnet publish src\KompasOS.UI -c Release -r win-x64 --self-contained`
;   2) Publish çıxışını `dist\KompasOS\` qovluğuna kopyala
;   3) Inno Setup Compiler ilə bu faylı build et
;
; Code-signing (SPEC bölmə 1, CLAUDE.md §5):
;   1) EV/OV Authenticode sertifikatı əldə et (Digicert / GlobalSign / SSL.com);
;   2) `.pfx` faylını GÜVƏNLİ yerdə saxla — repo-ya QOYMA;
;   3) Inno Setup Compiler-də: Tools → Configure Sign Tools → yeni entry əlavə et:
;        Name:    signtool
;        Command: signtool.exe sign /f "C:\path\to\cert.pfx" /p "PAROL" /tr http://timestamp.digicert.com /td sha256 /fd sha256 /d "KompasOS" $f
;   4) Aşağıdakı `SignTool=` sətrini uncomment et.
; Sertifikat GƏLDİKDƏ və Sign Tool konfiqurasiyası hazır olduqda uncomment et:
; SignTool=signtool

#define AppName "KompasOS"
#define AppVersion "1.0.0"
#define AppPublisher "KompasOS Team"
#define AppExeName "KompasOS.UI.exe"

[Setup]
AppId={{6C7C88F1-9A3B-4B0F-8B3B-3B3B7B3B7B3B}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableDirPage=no
DisableProgramGroupPage=yes
OutputBaseFilename=KompasOS-Setup-{#AppVersion}
OutputDir=..\dist
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}
; SignTool=signtool   ; ← sertifikat gəldikdə uncomment et (yuxarıdakı Sign Tools qeydiyyatı ilə birlikdə)

[Languages]
Name: "az"; MessagesFile: "compiler:Default.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Masaüstündə qısayol yarat"; GroupDescription: "Əlavələr:"

[Files]
Source: "..\dist\KompasOS\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs

[Dirs]
Name: "{commonappdata}\KompasOS"; Permissions: users-modify
Name: "{commonappdata}\KompasOS\logs"; Permissions: users-modify

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "KompasOS-i işə sal"; Flags: nowait postinstall skipifsilent
