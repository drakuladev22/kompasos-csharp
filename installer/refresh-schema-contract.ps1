<#
.SYNOPSIS
    `live-schema-tables.txt` faylını canlı sxem snapshot-ından yenidən qurur və
    `DocumentedMissingTables`-dən SİLİNMƏLİ olan sətirləri sadalayır.

.DESCRIPTION
    NİYƏ BU SKRIPT VAR
    ──────────────────────────────────────────────────────────────────────────
    `LiveSchemaTableContractTests` iki fayla söykənir:

        C:\ProgramData\KompasOS\schema-snapshot.json      ← `--dump-schema` yazır
        tests/.../live-schema-tables.txt                  ← ƏL İLƏ törədilirdi

    İkinci addımın aləti YOX İDİ. Nəticədə miqrasiya canlı bazaya tətbiq
    olunandan sonra kimsə 106 sətirlik siyahını əl ilə yeniləməli, sonra
    `DocumentedMissingTables`-dən hansı sətirlərin silinəcəyini əl ilə
    tapmalı idi. Bu iş unudulanda test YAŞIL qalır (istisna siyahısı onsuz da
    həmin adları buraxır) — yəni ARTIQ MÖVCUD cədvəl əbədi «yoxdur» kimi
    sənədlənmiş qalır və növbəti oxucu kodun fail-closed dayandığına inanır.

    ⚠️ BU SKRIPT DDL İCRA ETMİR. Yalnız oxuyur və mətn faylı yazır.
       Miqrasiyanın özü Supabase SQL Editor-dan icra edilir
       (installer/migrations/003-db-switch-and-reminders.sql).

.PARAMETER SnapshotPath
    Sxem snapshot-ı. Defolt: C:\ProgramData\KompasOS\schema-snapshot.json

.PARAMETER Check
    Yalnız YOXLAYIR, fayla yazmır. Fərq varsa exit code 1.

    ⚠️ CI-DƏ İŞLƏMİR: snapshot faylı yerli maşındadır (C:\ProgramData),
       CI agentində isə yoxdur. Bu keçid DEVELOPER maşınında, miqrasiyadan
       sonra «siyahını yeniləməyi unutdummu?» sualına cavab verir.

.EXAMPLE
    # 1) Miqrasiyanı Supabase SQL Editor-dan icra et
    # 2) Snapshot-u yenilə:
    .\KompasOS.exe --dump-schema
    # 3) Müqaviləni yenilə və nə silinməli olduğunu gör:
    pwsh installer\refresh-schema-contract.ps1

.EXAMPLE
    # Yerli yoxlama: siyahı snapshot-la sinxrondurmu? (fayla toxunmur)
    pwsh installer\refresh-schema-contract.ps1 -Check
#>
[CmdletBinding()]
param(
    [string] $SnapshotPath = "$env:ProgramData\KompasOS\schema-snapshot.json",
    [switch] $Check
)

$ErrorActionPreference = 'Stop'

# Repo kökü: skript installer/ altındadır.
$repoRoot = Split-Path -Parent $PSScriptRoot
$contractPath = Join-Path $repoRoot 'tests\KompasOS.Infrastructure.Tests\live-schema-tables.txt'
$testsPath = Join-Path $repoRoot 'tests\KompasOS.Infrastructure.Tests\LiveSchemaTableContractTests.cs'

if (-not (Test-Path $SnapshotPath)) {
    Write-Error @"
Snapshot tapılmadı: $SnapshotPath

Əvvəlcə onu yaradın:
    KompasOS.exe --dump-schema

Skript snapshot-ı ÖZÜ yarada bilməz — bu, DB bağlantısı tələb edir və
bağlantı sətri yerli şifrələnmiş konfiqurasiyadadır (tətbiqin öz açarı ilə).
"@
}

# ── Snapshot-dan `kompasos.*` adlarını çıxar ────────────────────────────────
# `tables` massivi HƏM cədvəl, HƏM view adlarını daşıyır — test hər ikisini
# qəbul edir, çünki kod bəzi oxuları view üzərindən aparır
# (məs. v_erp_server_health).
$snapshot = Get-Content -Raw -Encoding UTF8 $SnapshotPath | ConvertFrom-Json

$live = @($snapshot.tables |
    Where-Object { $_ -is [string] -and $_.StartsWith('kompasos.') } |
    Sort-Object -Unique)

if ($live.Count -lt 100) {
    # Fail-closed: qısa siyahı yazsaydıq, test bütün istinadları «yoxdur» sayıb
    # partlayardı VƏ YA (daha pisi) növbəti dəfə kimsə istisna siyahısını
    # şişirdərdi.
    Write-Error "Snapshot-dan yalniz $($live.Count) kompasos.* adi cixdi — snapshot natamam gorunur. Fayl yazilmadi."
}

# Başlıq QOŞA-DIRNAQSIZ here-string-dir (@'...'@): PowerShell @"..."@ içində
# backtick-i ESCAPE simvolu sayır və mətndəki `kompasos` kimi işarələmə parser-i
# sındırırdı. Dinamik dəyərlər aşağıda ayrıca birləşdirilir.
$headerTemplate = @'
# KompasOS — CANLI SXEMDƏKİ kompasos.* CƏDVƏL/VIEW ADLARI (həqiqətin mənbəyi)
#
# Mənbə: {SNAPSHOT} (information_schema dump-ı).
# Bu fayl LiveSchemaTableContractTests tərəfindən oxunur: src/ ağacındakı hər
# FROM/JOIN/INTO/UPDATE kompasos.X istinadı bu siyahıda OLMALIDIR.
#
# ⚠️ ƏL İLƏ REDAKTƏ ETMƏ. Fayl installer\refresh-schema-contract.ps1 tərəfindən
#    yenidən qurulur. Cədvəl əlavə etmək DDL qərarıdır — siyahıya ad yazmaq
#    cədvəli YARATMIR, yalnız testi kor edər.
#
# Cəmi: {COUNT} sətir.

'@

$header = $headerTemplate.Replace('{SNAPSHOT}', $SnapshotPath).Replace('{COUNT}', $live.Count)

$body = ($live -join "`n") + "`n"
$content = $header + $body

# ── Dəyişiklik varmı ───────────────────────────────────────────────────────
$existing = if (Test-Path $contractPath) { Get-Content -Raw -Encoding UTF8 $contractPath } else { '' }

# Yalnız AD siyahısını müqayisə edirik — başlıqdakı yol/say sətri fərqli
# maşınlarda dəyişir və onu «fərq» saymaq hər dəfə yalançı siqnal verərdi.
function Get-Names([string] $text) {
    return @($text -split "`r?`n" |
        ForEach-Object { $_.Trim() } |
        Where-Object { $_.Length -gt 0 -and -not $_.StartsWith('#') } |
        Sort-Object -Unique)
}

$oldNames = Get-Names $existing
$newNames = Get-Names $content

$added = @($newNames | Where-Object { $oldNames -notcontains $_ })
$removed = @($oldNames | Where-Object { $newNames -notcontains $_ })

Write-Host ''
Write-Host "Snapshot: $SnapshotPath"
Write-Host "Müqavilə: $contractPath"
Write-Host "  canlı ad sayı : $($live.Count)"
Write-Host "  yeni əlavə    : $($added.Count)"
Write-Host "  siyahıdan çıxan: $($removed.Count)"

if ($added.Count -gt 0) {
    Write-Host ''
    Write-Host 'YENİ CƏDVƏLLƏR:' -ForegroundColor Green
    $added | ForEach-Object { Write-Host "  + $_" -ForegroundColor Green }
}

if ($removed.Count -gt 0) {
    Write-Host ''
    Write-Host 'SİYAHIDAN ÇIXANLAR (cədvəl silinib?):' -ForegroundColor Yellow
    $removed | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
    Write-Host ''
    Write-Host '  ⚠️ Cədvəlin YOX OLMASI adətən səhv snapshot deməkdir. Kod hələ' -ForegroundColor Yellow
    Write-Host '     həmin adı işlədirsə, test dərhal qırmızıya düşəcək.' -ForegroundColor Yellow
}

# ── DocumentedMissingTables: artıq canlıda olan sətirlər ────────────────────
# Bu, skriptin ƏSAS FAYDASIDIR: hansı istisnanın ARTIQ SİLİNMƏLİ olduğunu
# deyir. Test də bunu tutur (`Documented_Exceptions_Are_Really_Absent…`),
# lakin test yalnız FAKTdan sonra qırmızı olur — skript isə addımı göstərir.
$nowPresent = @()
if (Test-Path $testsPath) {
    $testSource = Get-Content -Raw -Encoding UTF8 $testsPath
    $documented = [regex]::Matches($testSource, '\["(kompasos\.[a-z0-9_]+)"\]') |
        ForEach-Object { $_.Groups[1].Value } |
        Sort-Object -Unique
    $nowPresent = @($documented | Where-Object { $newNames -contains $_ })
}

if ($nowPresent.Count -gt 0) {
    Write-Host ''
    Write-Host 'DocumentedMissingTables-DƏN SİLİNMƏLİ:' -ForegroundColor Cyan
    $nowPresent | ForEach-Object { Write-Host "  × $_" -ForegroundColor Cyan }
    Write-Host ''
    Write-Host "  Fayl: tests\KompasOS.Infrastructure.Tests\LiveSchemaTableContractTests.cs" -ForegroundColor Cyan
    Write-Host '  Bu setirler silinmese Documented_Exceptions_Are_Really_Absent_From_The_Live_Schema testi qirmizi olacaq.' -ForegroundColor Cyan
} else {
    Write-Host ''
    Write-Host 'DocumentedMissingTables: silinməli sətir yoxdur (hamısı hələ canlı sxemdə deyil).'
}

# ── Yaz və ya yoxla ────────────────────────────────────────────────────────
if ($Check) {
    if ($added.Count -gt 0 -or $removed.Count -gt 0) {
        Write-Host ''
        Write-Error 'Muqavile fayli snapshot ile SINXRON DEYIL — refresh-schema-contract.ps1 isledin.'
    }
    Write-Host ''
    Write-Host 'Müqavilə faylı snapshot ilə sinxrondur.' -ForegroundColor Green
    exit 0
}

if ($added.Count -eq 0 -and $removed.Count -eq 0) {
    Write-Host ''
    Write-Host 'Dəyişiklik yoxdur — fayla toxunulmadı.' -ForegroundColor Green
    exit 0
}

# UTF-8 BOM-suz, LF: fayl git-də saxlanılır və CRLF fərqi hər maşında
# yalançı diff verərdi.
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($contractPath, ($content -replace "`r`n", "`n"), $utf8NoBom)

Write-Host ''
Write-Host "Yazıldı: $contractPath" -ForegroundColor Green
Write-Host 'Indi: dotnet test tests\KompasOS.Infrastructure.Tests'
