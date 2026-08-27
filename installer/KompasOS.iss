; KompasOS Inno Setup skripti — SPEC Faza 11
;
; Build addımları:
;   1) `dotnet publish src\KompasOS.UI -c Release -r win-x64 --self-contained`
;   2) Publish çıxışını `dist\KompasOS\` qovluğuna kopyala
;   3) Inno Setup Compiler ilə bu faylı build et
;
; Code-signing: SignTool="signtool.exe sign /f cert.pfx /p PWD /t http://timestamp.digicert.com $f"
; (Sertifikat hazır olanda uncomment)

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
; SignTool=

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
