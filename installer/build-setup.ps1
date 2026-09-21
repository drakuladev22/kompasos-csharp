<#
.SYNOPSIS
    KompasOS buraxılış paketini BİR əmrlə qurur: publish → (imza) → Setup.exe → SHA256.

.DESCRIPTION
    NİYƏ BU SKRİPT VAR
    ------------------
    Buraxılış addımları əvvəl üç ayrı yerdə sənədlənmişdi — `README.md` §11,
    `docs/DEPLOYMENT.md` və `installer/KompasOS.iss` başlığındakı şərh. Onlar
    bir-birindən fərqli publish əmri göstərirdi (biri `-o dist\KompasOS`, digəri
    csproj defoltu) və ISCC yolu heç birində axtarılmırdı. Nəticə: paket ƏLLƏ
    yığılırdı, hər dəfə fərqli çıxırdı, addım buraxmaq isə sükutla keçirdi —
    məsələn `dist\KompasOS` köhnə qalanda Setup.exe ÖNCƏKİ versiyanı bükürdü və
    bunu heç nə bildirmirdi.

    Bu skript həmin zənciri məcburi sıraya salır və hər addımı yoxlayır.

    ADDIMLAR
    --------
      1. `dist\KompasOS` təmizlənir  ← köhnə binarın paketə düşməsinin qarşısı
      2. `dotnet publish` — self-contained, single-file, win-x64
      3. (opsional) binarlar imzalanır — `sign-artifacts.ps1`
      4. ISCC tapılır (7 → 6 → registry) və `KompasOS.iss` kompilyasiya olunur
      5. (opsional) Setup.exe imzalanır
      6. Hər artefakt üçün SHA256 yazılır — müştəri yüklədiyini yoxlaya bilsin

.PARAMETER Sign
    Binarları və Setup.exe-ni imzalayır. Sertifikat `sign-artifacts.ps1`-in
    gözlədiyi env dəyişənlərindən gəlir (Azure Trusted Signing / .pfx / Store).
    Verilməsə paket İMZASIZ çıxır — belə build YALNIZ daxili test üçündür:
    müştəri maşınında SmartScreen «Unknown publisher» xəbərdarlığı çıxır.

.PARAMETER SkipTests
    Test qapısını atlayır. Defolt olaraq testlər QAÇIR — imzalanmış paketin
    qırmızı testlə çıxması ən bahalı səhvdir (müştəriyə çatandan sonra bilinir).

.NOTES
    VERSİYA SÜRÜŞMƏSİ QARŞISI
    Setup-un versiyası ƏLLƏ verilmir — qurulmuş `KompasOS.UI.exe`-nin
    `ProductVersion`-undan oxunur və ISCC-yə ötürülür. Əks halda `.iss`-dəki
    `AppVersion` ilə `csproj`-dakı `Version` bir-birindən ayrı sürüşürdü:
    müştəri «1.0.0» quraşdırıb proqramın Haqqında pəncərəsində «1.0.2» görürdü
    və hansı versiyada olduğunu heç kim deyə bilmirdi.

.EXAMPLE
    pwsh installer\build-setup.ps1
    İmzasız build — daxili test üçün.

.EXAMPLE
    pwsh installer\build-setup.ps1 -Sign
    Müştəriyə veriləcək imzalı buraxılış.
#>
[CmdletBinding()]
param(
    [switch]$Sign,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

# Skript `installer\` içindədir — repo kökü bir səviyyə yuxarıdır. Bütün yollar
# kökə görə qurulur ki, skript istənilən cari qovluqdan çağırıla bilsin.
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistDir  = Join-Path $RepoRoot 'dist'
$AppDir   = Join-Path $DistDir  'KompasOS'
$IssPath  = Join-Path $PSScriptRoot 'KompasOS.iss'

function Write-Step { param([string]$Text) Write-Host "`n=== $Text ===" -ForegroundColor Cyan }
function Write-Ok   { param([string]$Text) Write-Host "    OK — $Text" -ForegroundColor Green }

# ─────────────────────────────────────────────────────────────────────────────
# 0. Ön şərtlər
# ─────────────────────────────────────────────────────────────────────────────
Write-Step '0/6  Ön şərtlər'

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    # `C:\Program Files\dotnet` PATH-də olmaya bilər (bu maşında məhz belədir).
    $candidate = 'C:\Program Files\dotnet\dotnet.exe'
    if (Test-Path $candidate) { $env:PATH = "$env:PATH;C:\Program Files\dotnet" }
    else { throw 'dotnet tapılmadı — .NET 8 SDK quraşdırın.' }
}
Write-Ok "dotnet $(& dotnet --version)"

# ISCC axtarışı: Inno Setup 7 və 6 fərqli qovluqlara quraşdırılır və `x64`
# identifikatoru 6.3+-da köhnəldiyi üçün .iss `x64compatible` işlədir — hər iki
# versiya ilə uyğundur. Registry son çarədir (qeyri-standart quraşdırma).
$isccCandidates = @(
    'C:\Program Files\Inno Setup 7\ISCC.exe',
    'C:\Program Files (x86)\Inno Setup 7\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe',
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
)
$Iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $Iscc) {
    foreach ($hive in 'HKLM:\SOFTWARE\WOW6432Node','HKLM:\SOFTWARE') {
        $key = Join-Path $hive 'Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1'
        if (Test-Path $key) {
            $loc = (Get-ItemProperty $key).InstallLocation
            if ($loc -and (Test-Path (Join-Path $loc 'ISCC.exe'))) { $Iscc = Join-Path $loc 'ISCC.exe'; break }
        }
    }
}
if (-not $Iscc) {
    throw "ISCC.exe tapılmadı. Quraşdırın: winget install --id JRSoftware.InnoSetup"
}
Write-Ok "ISCC: $Iscc"

# ─────────────────────────────────────────────────────────────────────────────
# 1. Test qapısı
# ─────────────────────────────────────────────────────────────────────────────
if ($SkipTests) {
    Write-Step '1/6  Testlər — ATLANDI (-SkipTests)'
    Write-Host '    DİQQƏT: bu paketin testdən keçdiyi TƏSDİQLƏNMƏYİB.' -ForegroundColor Yellow
} else {
    Write-Step '1/6  Build + test qapısı'
    # CI ilə EYNİ qapı: `-warnaserror` olmadan lokal yaşıl olub CI-də sınırdı.
    & dotnet build (Join-Path $RepoRoot 'KompasOS.sln') -c Release -warnaserror | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Build uğursuz (exit $LASTEXITCODE) — paket YIĞILMADI." }
    & dotnet test (Join-Path $RepoRoot 'KompasOS.sln') --no-build -c Release --logger 'console;verbosity=minimal'
    if ($LASTEXITCODE -ne 0) { throw "Testlər qırmızıdır (exit $LASTEXITCODE) — paket YIĞILMADI." }
    Write-Ok 'build 0 xəbərdarlıq / testlər yaşıl'
}

# ─────────────────────────────────────────────────────────────────────────────
# 2. Təmizlik — köhnə binar paketə DÜŞMƏSİN
# ─────────────────────────────────────────────────────────────────────────────
Write-Step '2/6  dist\KompasOS təmizlənir'
if (Test-Path $AppDir) { Remove-Item -LiteralPath $AppDir -Recurse -Force }
New-Item -ItemType Directory -Path $AppDir -Force | Out-Null
Write-Ok $AppDir

# ─────────────────────────────────────────────────────────────────────────────
# 3. Publish — single-file (WDAC ayrı-ayrı DLL-ləri 0x800711C7 ilə bloklayır)
# ─────────────────────────────────────────────────────────────────────────────
Write-Step '3/6  dotnet publish (self-contained, single-file, win-x64)'
& dotnet publish (Join-Path $RepoRoot 'src\KompasOS.UI') `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $AppDir | Out-Null
if ($LASTEXITCODE -ne 0) { throw "publish uğursuz (exit $LASTEXITCODE)" }

$exePath = Join-Path $AppDir 'KompasOS.UI.exe'
if (-not (Test-Path $exePath)) { throw "publish bitdi, amma $exePath yoxdur." }
Write-Ok ("KompasOS.UI.exe — {0} MB" -f [math]::Round((Get-Item $exePath).Length / 1MB, 1))

# Versiya BİNARDAN oxunur — bax .NOTES (Setup ilə .exe versiyası ayrı sürüşməsin).
# `ProductVersion` `InformationalVersion`-dan gəlir; `+sha` şəkilçisi olsa kəsilir,
# çünki Inno Setup `AppVersion`-da yalnız sadə versiya sətrini gözləyir.
$AppVersion = (Get-Item $exePath).VersionInfo.ProductVersion
if ($AppVersion) { $AppVersion = ($AppVersion -split '\+')[0].Trim() }
if (-not $AppVersion) { throw 'KompasOS.UI.exe-də ProductVersion boşdur — csproj `Version` təyin olunmayıb?' }
Write-Ok "versiya (binardan): $AppVersion"

# ─────────────────────────────────────────────────────────────────────────────
# 4. Binarların imzalanması (Setup.exe-dən ƏVVƏL)
# ─────────────────────────────────────────────────────────────────────────────
if ($Sign) {
    Write-Step '4/6  Binarlar imzalanır'
    # SIRA VACİBDİR: Setup.exe-ni imzalamaq İÇİNDƏKİ faylları imzalamır.
    & (Join-Path $PSScriptRoot 'sign-artifacts.ps1') -Path $AppDir -Force
    if ($LASTEXITCODE -ne 0) { throw "İmzalama uğursuz (exit $LASTEXITCODE)" }
    Write-Ok 'binarlar imzalandı'
} else {
    Write-Step '4/6  İmzalama — ATLANDI'
    Write-Host '    Paket İMZASIZ çıxacaq: müştəri maşınında SmartScreen' -ForegroundColor Yellow
    Write-Host '    «Unknown publisher» xəbərdarlığı verəcək. Müştəriyə paylanmamalıdır.' -ForegroundColor Yellow
}

# ─────────────────────────────────────────────────────────────────────────────
# 5. Setup.exe
# ─────────────────────────────────────────────────────────────────────────────
Write-Step '5/6  Setup.exe kompilyasiya olunur'
# `/DPublishDir` — paketin MƏNBƏYİ. Bu olmadan `.iss` csproj-un defolt publish
# qovluğuna baxırdı, skript isə `-o dist\KompasOS` ilə başqa yerə publish edirdi:
# Setup.exe köhnə binarı bükür, heç bir xəta vermirdi (bax .iss-dəki şərh).
$isccArgs = @($IssPath, "/DAppVersionOverride=$AppVersion", "/DPublishDir=$AppDir")
if ($Sign) {
    # İmza aləti ISCC-yə komanda sətrindən verilir ki, sertifikat/parol .iss faylında
    # SAXLANMASIN (CLAUDE.md: sirlər heç vaxt mənbədə olmur).
    $signCmd = 'powershell -NoProfile -ExecutionPolicy Bypass -File "' +
               (Join-Path $PSScriptRoot 'sign-artifacts.ps1') + '" -Quiet -Force -Path $f'
    $isccArgs += '/DSignSetup'
    $isccArgs += "/Skompasossign=$signCmd"
}
& $Iscc @isccArgs | Where-Object { $_ -match 'Successful|Error|error|Compressing' } | ForEach-Object { "    $_" }
if ($LASTEXITCODE -ne 0) { throw "ISCC uğursuz (exit $LASTEXITCODE)" }

$setup = Get-ChildItem -LiteralPath $DistDir -Filter 'KompasOS-Setup-*.exe' |
         Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $setup) { throw 'ISCC bitdi, amma Setup.exe tapılmadı.' }

# QAPI: paket publish-dən SONRA yaranmalıdır. Sürüşmə bir dəfə baş verib —
# Setup.exe uğurla qurulurdu, içindəki proqram isə saatlar əvvəlki build idi və
# HEÇ BİR xəta çıxmırdı. Vaxt müqayisəsi ucuzdur və məhz həmin sükutlu halı tutur.
if ($setup.LastWriteTime -lt (Get-Item $exePath).LastWriteTime) {
    throw ("Setup.exe ($($setup.LastWriteTime)) publish edilmiş .exe-dən " +
           "($((Get-Item $exePath).LastWriteTime)) KÖHNƏDİR — paketə köhnə binar düşüb.")
}
Write-Ok ("$($setup.Name) — {0} MB" -f [math]::Round($setup.Length / 1MB, 1))

# ─────────────────────────────────────────────────────────────────────────────
# 6. SHA256 — müştəri yüklədiyi faylı yoxlaya bilsin
# ─────────────────────────────────────────────────────────────────────────────
Write-Step '6/6  SHA256'
foreach ($f in @($exePath, $setup.FullName)) {
    $h = (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash
    Set-Content -LiteralPath "$f.sha256" -Value "$h  $(Split-Path -Leaf $f)" -Encoding utf8
    Write-Ok "$(Split-Path -Leaf $f) → $($h.Substring(0,16))…"
}

Write-Host "`n───────────────────────────────────────────────" -ForegroundColor Cyan
Write-Host " PAKET HAZIRDIR" -ForegroundColor Green
Write-Host "   $($setup.FullName)"
if (-not $Sign) {
    Write-Host "   DİQQƏT: İMZASIZ — müştəriyə vermək üçün `-Sign` ilə yenidən qurun." -ForegroundColor Yellow
}
Write-Host "───────────────────────────────────────────────`n" -ForegroundColor Cyan
