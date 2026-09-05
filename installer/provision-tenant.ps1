# ─────────────────────────────────────────────────────────────────────────────
# KompasOS — provision-tenant.ps1
# ─────────────────────────────────────────────────────────────────────────────
# Vendor multi-tenant provisioning script — tək PC-də bir neçə müştəri
# şirkəti idarə etmək üçün. Bir komanda ilə: tenant + store + CEO + Root
# hesabı bir atomic tranzaksiyada yaradır.
#
# Wizard-ı BYPASS edir — `--provision-tenant` CLI mode-una əsaslanır (bax
# `App.xaml.cs:RunProvisionTenantMode`).
#
# İstifadə:
#   .\provision-tenant.ps1                          # interactive prompts
#   .\provision-tenant.ps1 -CompanyName "ACME LLC" -ContactEmail "info@acme.az" -StoreCode "ACM-01" ...
#
# Yaradılan sətirlər (bir tranzaksiyada):
#   kompasos.license_tenants  ← tenant lövbəri (stores/employees FK-ları buna baxır)
#   vendor.tenants            ← vendor reyestri (Root Control şirkət seçicisi buradan oxuyur)
#   kompasos.stores, kompasos.employees (CEO + opsional Root)
#
# Şərtlər:
#   1. KompasOS install edilmiş olmalıdır (`C:\Program Files\KompasOS\...`)
#   2. Config qurulmuş olmalıdır (`%ProgramData%\KompasOS\kompasos.config`).
#      Yoxdursa əvvəlcə `--onboard-config` işlədin.
# ─────────────────────────────────────────────────────────────────────────────

[CmdletBinding()]
param(
    [string]$CompanyName,
    [string]$StoreCode,
    [string]$StoreName,
    [string]$StoreBrand,
    [string]$StoreAddress = "",
    [string]$CeoFullName,
    [string]$CeoUsername,
    [string]$CeoPassword,
    [string]$CeoEmail = "",
    [string]$ContactEmail,     # Şirkət əlaqə e-poçtu — MƏCBURİ (lisenziya sətri NOT NULL tələb edir)
    [string]$LicenseKey = "",  # Boş → exe yeni açar yaradır və nəticə faylında qaytarır
    [string]$RootPin,          # Boş → Root yaradılmır
    [string]$RootFullName,
    [string]$RootPassword,     # Root-un LOGIN parolu (≥8). Boş → Root Login-ə girə bilmir,
                               # çünki Login ekranı yalnız username+parol qəbul edir.
    [string]$ExePath = "C:\Program Files\KompasOS\KompasOS.UI.exe",
    [string]$RegistryPath = "$env:USERPROFILE\Documents\KompasOS\tenants.registry.txt"
)

$ErrorActionPreference = 'Stop'

function Read-Required($prompt) {
    do {
        $v = Read-Host $prompt
        if ([string]::IsNullOrWhiteSpace($v)) { Write-Host "  → Bu sahə məcburidir." -ForegroundColor Yellow }
    } while ([string]::IsNullOrWhiteSpace($v))
    return $v.Trim()
}

function Read-Password($prompt) {
    $secure = Read-Host $prompt -AsSecureString
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

Write-Host ""
Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Cyan
Write-Host "  KompasOS — Yeni Tenant Provisioning" -ForegroundColor Cyan
Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Cyan
Write-Host ""

if (-not (Test-Path $ExePath)) { throw "KompasOS install edilməyib: $ExePath" }

# ─── Prompts (parametr verilməyibsə) ─────────────────────────────────────────
if (-not $CompanyName)  { $CompanyName  = Read-Required "Şirkət adı (tenant)              " }
# `kompasos.license_tenants.company_contact_email` NOT NULL + e-poçt CHECK — məcburidir.
if (-not $ContactEmail) { $ContactEmail = Read-Required "Şirkət əlaqə e-poçtu (məcburi)   " }
Write-Host ""
Write-Host "─── Mağaza ───" -ForegroundColor Gray
if (-not $StoreCode)    { $StoreCode    = Read-Required "Mağaza kodu (məs. BAKU-01)      " }
if (-not $StoreName)    { $StoreName    = Read-Required "Mağaza adı                       " }
if (-not $StoreBrand)   { $StoreBrand   = Read-Required "Brand (məs. KompasRetail)        " }
if (-not $StoreAddress) { $StoreAddress = (Read-Host "Ünvan (Enter ilə keç)           ").Trim() }

Write-Host ""
Write-Host "─── CEO Hesabı (login username + password) ───" -ForegroundColor Gray
if (-not $CeoFullName)  { $CeoFullName  = Read-Required "CEO tam adı                      " }
if (-not $CeoUsername)  { $CeoUsername  = Read-Required "CEO username (lowercase tövsiyə) " }
if (-not $CeoPassword)  { $CeoPassword  = Read-Password  "CEO password (≥8 simvol, gizli)  " }
if (-not $CeoEmail)     { $CeoEmail     = (Read-Host "CEO email (Enter ilə keç)       ").Trim() }

Write-Host ""
Write-Host "─── Root Hesabı (opsional; PIN ilə giriş) ───" -ForegroundColor Gray
if (-not $RootPin) {
    $rp = Read-Host "Root PIN yaradılsın? (4 rəqəm, boş qoy = Root yox)"
    if ($rp -match '^\d{4}$') { $RootPin = $rp }
    elseif ($rp) { Write-Host "  → PIN 4 rəqəm olmalıdır; Root yaradılmayacaq." -ForegroundColor Yellow }
}
if ($RootPin -and -not $RootFullName) {
    $RootFullName = Read-Required "Root tam adı                     "
}
# Root PIN-i TƏK BAŞINA Login üçün kifayət ETMİR: Login ekranı username+parol istəyir,
# PIN isə yalnız fasilə modalı və Kiosk üçündür. Parolsuz Root yaradılsa, provisioning
# «uğurlu» bitir, sonra isə həmin hesabla heç bir ekrandan daxil olmaq mümkün olmur.
if ($RootPin -and -not $RootPassword) {
    Write-Host "  Root PIN-i yalnız fasilə/Kiosk üçündür — Login parol tələb edir." -ForegroundColor Yellow
    $RootPassword = Read-Password "Root LOGIN parolu (≥8; boş = Login yox)"
}

# ─── Xülasə + təsdiq ─────────────────────────────────────────────────────────
Write-Host ""
Write-Host "─── Xülasə ───" -ForegroundColor Cyan
Write-Host "  Şirkət:      $CompanyName"
Write-Host "  Əlaqə email: $ContactEmail"
Write-Host "  Mağaza:      $StoreCode / $StoreName / $StoreBrand"
Write-Host "  CEO:         $CeoFullName ($CeoUsername)"
if ($CeoEmail) { Write-Host "  CEO email:   $CeoEmail" }
if ($LicenseKey) { Write-Host "  Lisenziya:   $LicenseKey (verildi)" }
else             { Write-Host "  Lisenziya:   avtomatik yaradılacaq" }
if ($RootPin)  { Write-Host "  Root:        $RootFullName (PIN=$RootPin)" -ForegroundColor Yellow }
else           { Write-Host "  Root:        yaradılmır" }
Write-Host ""
$ok = Read-Host "Davam edim? (y/N)"
if ($ok -notmatch '^[yY]') { Write-Host "Ləğv edildi." -ForegroundColor Yellow; exit 0 }

# ─── Env-ə yaz + exe çağır ───────────────────────────────────────────────────
$env:KOMPASOS_PROVISION_COMPANY_NAME  = $CompanyName
$env:KOMPASOS_PROVISION_STORE_CODE    = $StoreCode
$env:KOMPASOS_PROVISION_STORE_NAME    = $StoreName
$env:KOMPASOS_PROVISION_STORE_BRAND   = $StoreBrand
$env:KOMPASOS_PROVISION_STORE_ADDRESS = $StoreAddress
$env:KOMPASOS_PROVISION_CEO_FULLNAME  = $CeoFullName
$env:KOMPASOS_PROVISION_CEO_USERNAME  = $CeoUsername
$env:KOMPASOS_PROVISION_CEO_PASSWORD  = $CeoPassword
$env:KOMPASOS_PROVISION_CEO_EMAIL     = $CeoEmail
$env:KOMPASOS_PROVISION_CONTACT_EMAIL = $ContactEmail
if ($LicenseKey)   { $env:KOMPASOS_PROVISION_LICENSE_KEY   = $LicenseKey }
if ($RootPin)      { $env:KOMPASOS_PROVISION_ROOT_PIN      = $RootPin }
if ($RootFullName) { $env:KOMPASOS_PROVISION_ROOT_FULLNAME = $RootFullName }
if ($RootPassword) { $env:KOMPASOS_PROVISION_ROOT_PASSWORD = $RootPassword }

Write-Host ""
Write-Host "Provisioning başladı… (birinci dəfə açılış ~5-10 saniyə çəkə bilər)" -ForegroundColor Gray

# DİQQƏT: KompasOS.UI.exe WinExe-dir (WPF) — konsolu yoxdur, stdout tutulmur.
# Ona görə: (a) Start-Process -Wait ilə bitməsini gözləyirik, (b) nəticəni
# exe-nin yazdığı struktur fayldan oxuyuruq.
$resultPath = Join-Path $env:ProgramData 'KompasOS\provision-tenant.result'
$logPath    = Join-Path $env:ProgramData 'KompasOS\provision-tenant.log'

# Köhnə nəticəni sil ki, uğursuzluqda əvvəlki qaçışın nəticəsini oxumayaq.
if (Test-Path $resultPath) { Remove-Item $resultPath -Force }

try {
    Start-Process -FilePath $ExePath -ArgumentList '--provision-tenant' -Wait -NoNewWindow
}
finally {
    # Env-i dərhal təmizlə — proses siyahısında sirlər qalmasın
    Remove-Item Env:KOMPASOS_PROVISION_* -ErrorAction SilentlyContinue
}

# ─── Nəticəni oxu ────────────────────────────────────────────────────────────
if (-not (Test-Path $resultPath)) {
    Write-Host ""
    Write-Host "─── XETA — nəticə faylı yaradılmadı ───" -ForegroundColor Red
    Write-Host "  Gözlənilirdi: $resultPath" -ForegroundColor Red
    if (Test-Path $logPath) {
        Write-Host ""
        Write-Host "Diaqnostik log:" -ForegroundColor Yellow
        Get-Content $logPath | ForEach-Object { Write-Host "  $_" -ForegroundColor Gray }
    }
    exit 1
}

$parsed = @{}
foreach ($line in (Get-Content $resultPath)) {
    if ($line -match '^([A-Z_]+)=(.*)$') { $parsed[$Matches[1]] = $Matches[2].Trim() }
}

$status  = $parsed['STATUS']
$tenId   = $parsed['TENANT_ID']
$storeId = $parsed['STORE_ID']
$ceoId   = $parsed['CEO_ID']
$rootId  = $parsed['ROOT_ID']
$licKey  = $parsed['LICENSE_KEY']

if ($status -ne 'OK') {
    Write-Host ""
    Write-Host "─── XETA ───" -ForegroundColor Red
    if (Test-Path $logPath) {
        Get-Content $logPath | Where-Object { $_ -match 'XETA' } | ForEach-Object {
            Write-Host "  $_" -ForegroundColor Red
        }
    }
    Write-Host ""
    Write-Host "Tam diaqnostik log: $logPath" -ForegroundColor Yellow
    exit 1
}

# ─── Uğur ────────────────────────────────────────────────────────────────────
Write-Host ""
Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Green
Write-Host "  UĞUR — tenant hazırdır" -ForegroundColor Green
Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Green
Write-Host "  Tenant ID:    $tenId"
Write-Host "  Store ID:     $storeId"
Write-Host "  CEO ID:       $ceoId"
if ($rootId -and $rootId -ne 'n/a') { Write-Host "  Root ID:      $rootId" -ForegroundColor Yellow }
# Açar `vendor.tenants.license_key`-də düz mətn, `license_tenants`-da yalnız SHA-256 hash
# kimi saxlanılır — bərpa yolu YOXDUR, ona görə operator onu indi qeyd etməlidir.
if ($licKey -and $licKey -ne 'n/a') { Write-Host "  Lisenziya:    $licKey" -ForegroundColor Yellow }
Write-Host ""
Write-Host "  Giriş:"
Write-Host "    Username: $CeoUsername"
Write-Host "    Password: <sizin təyin etdiyiniz>"
if ($RootPin) {
    Write-Host "    Root username: root"
    if ($RootPassword) {
        Write-Host "    Root parolu:   <sizin təyin etdiyiniz>  ← Login bununla olur"
    } else {
        Write-Host "    ⚠ Root parolsuzdur — Login ekranından GİRƏ BİLMİR." -ForegroundColor Red
    }
    Write-Host "    Root PIN:      $RootPin  (yalnız fasilə modalı və Kiosk üçün)" -ForegroundColor Yellow
}
Write-Host ""

# ─── Registry-yə yaz ─────────────────────────────────────────────────────────
$regDir = Split-Path $RegistryPath -Parent
if (-not (Test-Path $regDir)) { New-Item -ItemType Directory -Force -Path $regDir | Out-Null }

$entry = @"
─────────────────────────────────────────────────────────────
[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] $CompanyName
  Tenant ID:    $tenId
  Lisenziya:    $licKey
  Əlaqə email:  $ContactEmail
  Store:        $StoreCode / $StoreName
  CEO:          $CeoFullName ($CeoUsername)
  CEO password: <yalnız yaddaşda saxlanır — bura yazılmır>
$(if ($RootPin) { "  Root PIN:     $RootPin (⚠ təhlükəsiz saxla)" })

"@
Add-Content -Path $RegistryPath -Value $entry -Encoding UTF8
Write-Host "Tenant qeydiyyatı əlavə olundu: $RegistryPath" -ForegroundColor Gray
Write-Host ""
Write-Host "⚠  BU FAYL git-ə commit OLUNMAMALIDIR — .gitignore-a əlavə et." -ForegroundColor Yellow
Write-Host "⚠  Password açıq şəkildə saxlanmır; itirsəniz --seed-password ilə yenidən təyin edin." -ForegroundColor Yellow
Write-Host ""
