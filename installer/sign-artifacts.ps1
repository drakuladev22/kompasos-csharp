# ─────────────────────────────────────────────────────────────────────────────
# KompasOS — sign-artifacts.ps1
# ─────────────────────────────────────────────────────────────────────────────
# Authenticode imzalama skripti — publish çıxışındakı ÖZ binarlarımızı
# (`KompasOS.*.dll`, `KompasOS.UI.exe`) və installer `.exe`-ni imzalayır.
#
# İki rejim:
#   (a) Azure Trusted Signing  — tövsiyə edilən; USB token tələb etmir,
#                                sertifikat qısa ömürlüdür → timestamp MƏCBURİ.
#   (b) `.pfx` / HSM / USB token — ənənəvi `signtool.exe`.
#
# TƏHLÜKƏSİZLİK QAYDALARI (CLAUDE.md §5):
#   • Bu skriptdə HEÇ BİR parol, thumbprint və ya sertifikat yolu hardcode
#     EDİLMİR — hamısı env dəyişəni və ya interaktiv `Read-Host -AsSecureString`.
#   • `.pfx` parolu signtool-un ƏMR SƏTRİNƏ verilmir (proses siyahısında
#     görünərdi). Əvəzinə sertifikat müvəqqəti olaraq `CurrentUser\My` store-a
#     import olunur, imza thumbprint (`/sha1`) ilə atılır, sonra store-dan silinir.
#   • Sertifikat YOXDURSA skript AYDIN mesajla dayanır — heç vaxt "uydurma"
#     və ya self-signed imza yaratmır (self-signed imza SmartScreen-i də,
#     Smart App Control-u da keçmir — faydasızdır, yalnız yanıltıcıdır).
#
# İSTİFADƏ:
#   # 1) Publish çıxışını imzala (default yol)
#   .\sign-artifacts.ps1
#
#   # 2) Publish + installer birlikdə
#   .\sign-artifacts.ps1 -IncludeInstaller
#
#   # 3) Konkret fayl(lar) və ya qovluq(lar)
#   .\sign-artifacts.ps1 -Path 'publish\KompasOS','dist\KompasOS-Setup-1.0.0.exe'
#
#   # 4) Inno Setup-un SignTool hook-u üçün (bir fayl, səssiz rejim)
#   .\sign-artifacts.ps1 -Path 'C:\...\Setup.tmp' -Quiet
#
#   # 5) Yalnız yoxlama — heç nə imzalanmır
#   .\sign-artifacts.ps1 -VerifyOnly
#
# ENV DƏYİŞƏNLƏRİ (hansı rejimi seçdiyinizdən asılı olaraq):
#   Azure Trusted Signing:
#     KOMPASOS_SIGN_AZURE_ENDPOINT   məs. https://eus.codesigning.azure.net
#     KOMPASOS_SIGN_AZURE_ACCOUNT    Trusted Signing account adı
#     KOMPASOS_SIGN_AZURE_PROFILE    Certificate profile adı
#     KOMPASOS_SIGN_AZURE_DLIB       (opsional) Azure.CodeSigning.Dlib.dll yolu
#     AZURE_TENANT_ID / AZURE_CLIENT_ID / AZURE_CLIENT_SECRET  → auth
#     (və ya GitHub Actions-da OIDC federated credential)
#   .pfx:
#     KOMPASOS_SIGN_PFX_PATH         .pfx faylının yolu (repo-dan KƏNARDA)
#     KOMPASOS_SIGN_PFX_PASSWORD     (opsional) — verilməzsə interaktiv soruşulur
#   Cert store / HSM / USB token:
#     KOMPASOS_SIGN_THUMBPRINT       sertifikatın SHA1 thumbprint-i
#
# Ətraflı: installer\SIGNING_GUIDE.md
# ─────────────────────────────────────────────────────────────────────────────

[CmdletBinding()]
param(
    # İmzalanacaq qovluq(lar) və/və ya fayl(lar). Qovluq verilsə içindəki
    # KompasOS.*.dll / KompasOS.*.exe rekursiv tapılır.
    [Parameter(Position = 0)]
    [string[]]$Path,

    # `dist\KompasOS-Setup-*.exe` fayllarını da siyahıya əlavə et.
    [switch]$IncludeInstaller,

    # Auto → env dəyişənlərinə görə özü seçir.
    [ValidateSet('Auto', 'Azure', 'Pfx', 'Store')]
    [string]$Mode = 'Auto',

    [string]$AzureEndpoint = $env:KOMPASOS_SIGN_AZURE_ENDPOINT,
    [string]$AzureAccount  = $env:KOMPASOS_SIGN_AZURE_ACCOUNT,
    [string]$AzureProfile  = $env:KOMPASOS_SIGN_AZURE_PROFILE,
    [string]$AzureDlib     = $env:KOMPASOS_SIGN_AZURE_DLIB,

    [string]$PfxPath       = $env:KOMPASOS_SIGN_PFX_PATH,
    [string]$Thumbprint    = $env:KOMPASOS_SIGN_THUMBPRINT,

    # RFC 3161 timestamp server. MƏCBURİDİR — bunsuz sertifikat bitəndə
    # bütün köhnə imzalar da etibarsız olur.
    [string]$TimestampUrl  = 'http://timestamp.digicert.com',

    # Windows-un "Publisher" dialoqunda görünən ad.
    [string]$Description   = 'KompasOS',

    # Artıq imzalanmış faylları da yenidən imzala.
    [switch]$Force,

    # Heç nə imzalama — yalnız mövcud imzaları yoxla və hesabat ver.
    [switch]$VerifyOnly,

    # Inno Setup SignTool hook-u üçün: banner/xülasə yazma, yalnız xətaları göstər.
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Bu fayl UTF-8 **BOM ilə** saxlanmalıdır — Windows PowerShell 5.1 BOM-suz
# faylı ANSI kimi oxuyur və Azərbaycan hərfləri (ə/ş/ı/ğ) sətir literallarını
# korlayır → parse xətası. Redaktordan saxlayarkən "UTF-8 with BOM" seçin.
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }

$RepoRoot = Split-Path $PSScriptRoot -Parent

# ─── Çıxış köməkçiləri (provision-tenant.ps1 stili) ──────────────────────────
function Write-Banner($text) {
    if ($Quiet) { return }
    Write-Host ""
    Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Cyan
    Write-Host "  $text" -ForegroundColor Cyan
    Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Cyan
    Write-Host ""
}
function Write-Step($text) { if (-not $Quiet) { Write-Host "─── $text ───" -ForegroundColor Gray } }
function Write-Info($text) { if (-not $Quiet) { Write-Host "  $text" -ForegroundColor Gray } }
function Write-Ok($text)   { if (-not $Quiet) { Write-Host "  ✔ $text" -ForegroundColor Green } }
function Write-Warn($text) { Write-Host "  ⚠ $text" -ForegroundColor Yellow }
function Write-Err($text)  { Write-Host "  ✖ $text" -ForegroundColor Red }

function Fail($message, $hint) {
    Write-Host ""
    Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Red
    Write-Host "  İMZALAMA DAYANDIRILDI" -ForegroundColor Red
    Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor Red
    Write-Err $message
    if ($hint) {
        Write-Host ""
        foreach ($line in @($hint)) { Write-Host "  $line" -ForegroundColor Yellow }
    }
    Write-Host ""
    Write-Host "  Sənəd: installer\SIGNING_GUIDE.md" -ForegroundColor Gray
    Write-Host ""
    exit 2
}

# ─── signtool.exe-ni tap ─────────────────────────────────────────────────────
function Resolve-SignTool {
    # Windows SDK-nın ən yeni x64 versiyası (arm64/x86 deyil).
    $kitRoot = 'C:\Program Files (x86)\Windows Kits\10\bin'
    if (Test-Path $kitRoot) {
        $candidate = Get-ChildItem $kitRoot -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
            Sort-Object { [version]$_.Name } -Descending |
            ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
            Where-Object { Test-Path $_ } |
            Select-Object -First 1
        if ($candidate) { return $candidate }
    }
    $onPath = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    return $null
}

# ─── İmzalanacaq faylları topla ──────────────────────────────────────────────
function Get-TargetFiles {
    param([string[]]$Inputs, [switch]$WithInstaller)

    $files = [System.Collections.Generic.List[string]]::new()

    foreach ($item in $Inputs) {
        if (-not $item) { continue }
        $full = if ([IO.Path]::IsPathRooted($item)) { $item } else { Join-Path $RepoRoot $item }

        if (Test-Path $full -PathType Leaf) {
            $files.Add((Resolve-Path $full).Path)
            continue
        }
        if (Test-Path $full -PathType Container) {
            # Yalnız BİZİM binarlar. Üçüncü tərəf DLL-ləri (Serilog, Npgsql,
            # SkiaSharp…) artıq öz naşiri tərəfindən imzalanıb — onlara toxunmuruq.
            Get-ChildItem $full -Recurse -File -Include 'KompasOS.*.dll', 'KompasOS.*.exe' |
                ForEach-Object { $files.Add($_.FullName) }
            continue
        }
        Write-Warn "Tapılmadı, ötürülür: $full"
    }

    if ($WithInstaller) {
        $distDir = Join-Path $RepoRoot 'dist'
        if (Test-Path $distDir) {
            Get-ChildItem $distDir -File -Filter 'KompasOS-Setup-*.exe' |
                ForEach-Object { $files.Add($_.FullName) }
        } else {
            Write-Warn "dist\ qovluğu yoxdur — installer imzalanmayacaq (əvvəlcə ISCC.exe işlədin)."
        }
    }

    return $files | Select-Object -Unique
}

# ─── İmza vəziyyəti ──────────────────────────────────────────────────────────
function Get-SignatureRow($file) {
    $sig = Get-AuthenticodeSignature -LiteralPath $file
    $subject = if ($sig.SignerCertificate) {
        ($sig.SignerCertificate.Subject -split ',')[0] -replace '^CN=', ''
    } else { '—' }
    $stamped = if ($sig.TimeStamperCertificate) { 'bəli' } else { 'XEYR' }
    [pscustomobject]@{
        Fayl      = Split-Path $file -Leaf
        Status    = $sig.Status
        Naşir     = $subject
        Timestamp = $stamped
        _raw      = $sig
    }
}

# ─────────────────────────────────────────────────────────────────────────────
# BAŞLANĞIC
# ─────────────────────────────────────────────────────────────────────────────
Write-Banner "KompasOS — Authenticode İmzalama"

if (-not $Path -or $Path.Count -eq 0) {
    # Default: mövcud olan publish qovluğu. `dist\KompasOS` installer-in mənbəyidir
    # (KompasOS.iss [Files]), `publish\KompasOS` isə adi `dotnet publish` çıxışıdır.
    # Hər ikisi varsa `dist` üstün tutulur — installer məhz oradan yığılır.
    $Path = @(@('dist\KompasOS', 'publish\KompasOS') |
        Where-Object { Test-Path (Join-Path $RepoRoot $_) } |
        Select-Object -First 1)
    if (-not $Path) {
        Fail "Nə `dist\KompasOS`, nə də `publish\KompasOS` tapılmadı." @(
            "Əvvəlcə publish edin:",
            "  dotnet publish src\KompasOS.UI -c Release -r win-x64 -o dist\KompasOS",
            "və ya -Path ilə qovluğu açıq göstərin."
        )
    }
}

$targets = @(Get-TargetFiles -Inputs $Path -WithInstaller:$IncludeInstaller)

if ($targets.Count -eq 0) {
    Fail "İmzalanacaq fayl tapılmadı." @(
        "Əvvəlcə publish edin:",
        "  dotnet publish src\KompasOS.UI -c Release -r win-x64 -o publish\KompasOS",
        "",
        "Qeyd: PublishSingleFile=true olduqda bizim DLL-lər tək .exe-nin içinə",
        "bundle olunur — o halda yalnız KompasOS.UI.exe imzalanır (bu normaldır)."
    )
}

Write-Step "Hədəf fayllar ($($targets.Count))"
foreach ($t in $targets) { Write-Info ($t.Replace("$RepoRoot\", '')) }
if (-not $Quiet) { Write-Host "" }

# ─── VerifyOnly rejimi ───────────────────────────────────────────────────────
if ($VerifyOnly) {
    Write-Step "Mövcud imzalar (heç nə dəyişdirilmir)"
    $rows = $targets | ForEach-Object { Get-SignatureRow $_ }
    $rows | Format-Table Fayl, Status, Naşir, Timestamp -AutoSize | Out-String -Width 200 | Write-Host
    $bad = @($rows | Where-Object { $_.Status -ne 'Valid' })
    if ($bad.Count -gt 0) {
        Write-Warn "$($bad.Count) fayl imzasız və ya etibarsız imza ilə."
        exit 1
    }
    Write-Ok "Bütün fayllar etibarlı imzalıdır."
    exit 0
}

# ─── signtool ────────────────────────────────────────────────────────────────
$signtool = Resolve-SignTool
if (-not $signtool) {
    Fail "signtool.exe tapılmadı." @(
        "Windows SDK quraşdırın (yalnız 'Windows SDK Signing Tools' komponenti kifayətdir):",
        "  winget install --id Microsoft.WindowsSDK.10.0.26100 --silent",
        "və ya: https://developer.microsoft.com/windows/downloads/windows-sdk/"
    )
}
Write-Info "signtool: $signtool"

# ─── Rejimi müəyyən et ───────────────────────────────────────────────────────
if ($Mode -eq 'Auto') {
    if     ($AzureEndpoint -and $AzureAccount -and $AzureProfile) { $Mode = 'Azure' }
    elseif ($PfxPath)                                             { $Mode = 'Pfx' }
    elseif ($Thumbprint)                                          { $Mode = 'Store' }
    else {
        Fail "Sertifikat konfiqurasiyası tapılmadı — imzalanacaq açar yoxdur." @(
            "Heç bir sirr skriptə YAZILMIR; aşağıdakılardan BİRİNİ env-ə verin:",
            "",
            "  (a) Azure Trusted Signing (tövsiyə edilən):",
            "      `$env:KOMPASOS_SIGN_AZURE_ENDPOINT = 'https://<region>.codesigning.azure.net'",
            "      `$env:KOMPASOS_SIGN_AZURE_ACCOUNT  = '<account>'",
            "      `$env:KOMPASOS_SIGN_AZURE_PROFILE  = '<certificate-profile>'",
            "",
            "  (b) .pfx faylı (repo-dan KƏNARDA saxlanmalıdır):",
            "      `$env:KOMPASOS_SIGN_PFX_PATH = 'C:\secrets\kompasos-codesign.pfx'",
            "",
            "  (c) Cert store / HSM / USB token:",
            "      `$env:KOMPASOS_SIGN_THUMBPRINT = '<SHA1 thumbprint>'",
            "",
            "DİQQƏT: self-signed sertifikat YARADILMIR — o, nə SmartScreen-i,",
            "nə də Smart App Control-u keçmir və yalnız yanlış təhlükəsizlik hissi verir."
        )
    }
}
Write-Info "Rejim: $Mode"

# ─── signtool arqumentləri ───────────────────────────────────────────────────
# Ortaq hissə: SHA-256 file digest + RFC 3161 timestamp (SHA-256).
$common = @(
    '/fd', 'sha256',
    '/tr', $TimestampUrl,
    '/td', 'sha256',
    '/d',  $Description
)

$modeArgs        = @()
$importedThumb   = $null   # müvəqqəti import edilmişsə — sonda silinir
$azureMetadata   = $null   # müvəqqəti json — sonda silinir

switch ($Mode) {

    'Azure' {
        if (-not ($AzureEndpoint -and $AzureAccount -and $AzureProfile)) {
            Fail "Azure Trusted Signing üçün endpoint + account + profile üçünün də lazımdır." @(
                "KOMPASOS_SIGN_AZURE_ENDPOINT / _ACCOUNT / _PROFILE env dəyişənlərini təyin edin."
            )
        }

        # Dlib: `Microsoft.Trusted.Signing.Client` NuGet paketindən gəlir.
        if (-not $AzureDlib) {
            $candidates = @(
                (Join-Path $env:USERPROFILE '.nuget\packages\microsoft.trusted.signing.client'),
                (Join-Path $env:USERPROFILE '.nuget\packages\azure.codesigning.client')
            ) | Where-Object { Test-Path $_ }

            foreach ($c in $candidates) {
                $found = Get-ChildItem $c -Recurse -File -Filter '*.CodeSigning.Dlib.dll' -ErrorAction SilentlyContinue |
                    Where-Object { $_.FullName -match '\\x64\\' } |
                    Sort-Object FullName -Descending | Select-Object -First 1
                if ($found) { $AzureDlib = $found.FullName; break }
            }
        }
        if (-not $AzureDlib -or -not (Test-Path $AzureDlib)) {
            Fail "Azure Trusted Signing dlib tapılmadı." @(
                "Quraşdırın:",
                "  dotnet tool install --global Microsoft.Trusted.Signing.Client   # (yoxlanmalıdır)",
                "və ya NuGet paketini endirin:",
                "  nuget install Microsoft.Trusted.Signing.Client -OutputDirectory `$env:USERPROFILE\.nuget\packages",
                "",
                "Sonra yolu birbaşa verin:",
                "  `$env:KOMPASOS_SIGN_AZURE_DLIB = 'C:\...\bin\x64\Azure.CodeSigning.Dlib.dll'"
            )
        }

        # Metadata json — SİRR SAXLAMIR (yalnız endpoint/account/profile).
        # Auth ayrıca: AZURE_TENANT_ID / AZURE_CLIENT_ID / AZURE_CLIENT_SECRET
        # və ya GitHub OIDC (DefaultAzureCredential).
        $azureMetadata = Join-Path ([IO.Path]::GetTempPath()) "kompasos-signing-$([guid]::NewGuid()).json"
        @{
            Endpoint               = $AzureEndpoint
            CodeSigningAccountName = $AzureAccount
            CertificateProfileName = $AzureProfile
            CorrelationId          = "kompasos-$(Get-Date -Format 'yyyyMMddHHmmss')"
        } | ConvertTo-Json | Set-Content -LiteralPath $azureMetadata -Encoding utf8

        if (-not ($env:AZURE_CLIENT_ID -or $env:AZURE_USERNAME -or $env:ACTIONS_ID_TOKEN_REQUEST_TOKEN)) {
            Write-Warn "Azure auth env dəyişəni görünmür — DefaultAzureCredential `az login`-ə güvənəcək."
        }

        $modeArgs = @('/dlib', $AzureDlib, '/dmdf', $azureMetadata)
        Write-Info "dlib: $AzureDlib"
        Write-Info "endpoint: $AzureEndpoint / account: $AzureAccount / profile: $AzureProfile"
    }

    'Pfx' {
        if (-not (Test-Path $PfxPath -PathType Leaf)) {
            Fail ".pfx faylı tapılmadı: $PfxPath" @(
                "KOMPASOS_SIGN_PFX_PATH düzgün yolu göstərməlidir.",
                ".pfx faylı repo qovluğunda SAXLANMAMALIDIR (.gitignore-da bloklanıb)."
            )
        }

        # Parol: env → yoxdursa interaktiv. Heç vaxt ekrana yazılmır və
        # signtool-un əmr sətrinə DÜŞMÜR (aşağıda store-a import edilir).
        $securePwd = $null
        if ($env:KOMPASOS_SIGN_PFX_PASSWORD) {
            $securePwd = ConvertTo-SecureString $env:KOMPASOS_SIGN_PFX_PASSWORD -AsPlainText -Force
        } else {
            if ($Quiet) { Fail ".pfx parolu yoxdur və -Quiet rejimində soruşula bilmir." @("KOMPASOS_SIGN_PFX_PASSWORD env dəyişənini təyin edin.") }
            Write-Host ""
            $securePwd = Read-Host "  .pfx parolu (gizli)" -AsSecureString
        }

        Write-Info "Sertifikat müvəqqəti olaraq CurrentUser\My store-a import olunur…"
        $imported = Import-PfxCertificate -FilePath $PfxPath `
                                          -CertStoreLocation 'Cert:\CurrentUser\My' `
                                          -Password $securePwd
        $importedThumb = $imported.Thumbprint
        $Thumbprint    = $imported.Thumbprint
        $securePwd     = $null
        $modeArgs      = @('/sha1', $Thumbprint)
        Write-Info "Thumbprint: $Thumbprint"
    }

    'Store' {
        if (-not $Thumbprint) {
            Fail "KOMPASOS_SIGN_THUMBPRINT təyin edilməyib." @(
                "Mövcud sertifikatları görmək üçün:",
                "  Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Format-List Subject,Thumbprint,NotAfter"
            )
        }
        $cert = Get-ChildItem "Cert:\CurrentUser\My\$Thumbprint", "Cert:\LocalMachine\My\$Thumbprint" -ErrorAction SilentlyContinue |
                Select-Object -First 1
        if (-not $cert) {
            Fail "Thumbprint store-da tapılmadı: $Thumbprint" @(
                "USB token istifadə edirsinizsə tokeni taxın və drayverini quraşdırın."
            )
        }
        Write-Info "Sertifikat: $($cert.Subject)  (bitmə: $($cert.NotAfter.ToString('yyyy-MM-dd')))"
        if ($cert.NotAfter -lt (Get-Date)) {
            Write-Warn "SERTİFİKAT MÜDDƏTİ BİTİB — timestamp olsa da yeni imza etibarsız olacaq."
        }
        $modeArgs = @('/sha1', $Thumbprint)
    }
}

# ─────────────────────────────────────────────────────────────────────────────
# İMZALAMA
# ─────────────────────────────────────────────────────────────────────────────
$signed  = [System.Collections.Generic.List[string]]::new()
$skipped = [System.Collections.Generic.List[string]]::new()
$failed  = [System.Collections.Generic.List[string]]::new()

try {
    if (-not $Quiet) { Write-Host ""; Write-Step "İmzalanır" }

    foreach ($file in $targets) {
        $name = Split-Path $file -Leaf

        if (-not $Force) {
            $existing = Get-AuthenticodeSignature -LiteralPath $file
            if ($existing.Status -eq 'Valid') {
                Write-Info "$name — artıq etibarlı imzalıdır, ötürülür (-Force ilə məcbur et)"
                $skipped.Add($file)
                continue
            }
        }

        # /as YOX: tək imza atırıq. Timestamp və digest hər ikisi SHA-256.
        $signArgs = @('sign') + $common + $modeArgs + @($file)
        $out      = & $signtool @signArgs 2>&1
        if ($LASTEXITCODE -ne 0) {
            Write-Err "$name — imzalanmadı (exit $LASTEXITCODE)"
            $out | ForEach-Object { Write-Host "      $_" -ForegroundColor DarkGray }
            $failed.Add($file)
        } else {
            Write-Ok "$name"
            $signed.Add($file)
        }
    }
}
finally {
    # ─── Təmizlik: müvəqqəti import edilmiş sertifikat + metadata json ───────
    if ($importedThumb) {
        $leftover = Get-ChildItem "Cert:\CurrentUser\My\$importedThumb" -ErrorAction SilentlyContinue
        if ($leftover) {
            Remove-Item "Cert:\CurrentUser\My\$importedThumb" -Force -ErrorAction SilentlyContinue
            Write-Info "Müvəqqəti sertifikat store-dan silindi."
        }
    }
    if ($azureMetadata -and (Test-Path $azureMetadata)) {
        Remove-Item $azureMetadata -Force -ErrorAction SilentlyContinue
    }
}

# ─────────────────────────────────────────────────────────────────────────────
# YOXLAMA — hər faylın imzası Get-AuthenticodeSignature ilə təsdiqlənir
# ─────────────────────────────────────────────────────────────────────────────
if (-not $Quiet) {
    Write-Host ""
    Write-Step "İmza yoxlaması (Get-AuthenticodeSignature)"
}

$rows = $targets | ForEach-Object { Get-SignatureRow $_ }
if (-not $Quiet) {
    $rows | Format-Table Fayl, Status, Naşir, Timestamp -AutoSize | Out-String -Width 200 | Write-Host
}

$invalid   = @($rows | Where-Object { $_.Status -ne 'Valid' })
$noStamp   = @($rows | Where-Object { $_.Status -eq 'Valid' -and $_.Timestamp -eq 'XEYR' })

# signtool-un öz zənciri yoxlaması (/pa = default Authenticode policy)
if ($signed.Count -gt 0 -and -not $Quiet) {
    foreach ($f in $signed) {
        & $signtool verify /pa /q $f 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            Write-Warn "signtool verify /pa uğursuz: $(Split-Path $f -Leaf) — zəncir bu maşında etibarlı deyil."
        }
    }
}

if (-not $Quiet) {
    Write-Host ""
    Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor $(if ($failed.Count -or $invalid.Count) { 'Red' } else { 'Green' })
    Write-Host "  İmzalandı: $($signed.Count)   Ötürüldü: $($skipped.Count)   Uğursuz: $($failed.Count)" -ForegroundColor $(if ($failed.Count -or $invalid.Count) { 'Red' } else { 'Green' })
    Write-Host "═══════════════════════════════════════════════════════════════" -ForegroundColor $(if ($failed.Count -or $invalid.Count) { 'Red' } else { 'Green' })
    Write-Host ""
}

if ($noStamp.Count -gt 0) {
    Write-Warn "$($noStamp.Count) fayl TIMESTAMP-SIZ imzalanıb — sertifikat bitəndə imza etibarsız olacaq."
    Write-Warn "Timestamp serverinə çıxış olub-olmadığını yoxlayın: $TimestampUrl"
}

if ($failed.Count -gt 0 -or $invalid.Count -gt 0) {
    Write-Err "Bəzi fayllar etibarlı imzalanmadı — bu build RELEASE kimi paylanmamalıdır."
    exit 1
}

if (-not $Quiet) {
    Write-Host "  Növbəti addım: installer build → yenidən bu skript -IncludeInstaller ilə." -ForegroundColor Gray
    Write-Host ""
}
exit 0
