<#
    KompasOS — FİLİAL DANIŞIĞI MİQRASİYALARINI TƏTBİQ EDİR (000 → 009 → 010)

    NİYƏ AYRICA SKRİPT:
    Bu üç fayl bütün miqrasiya dəstindən AYRILIR, çünki `--apply-migrations` bütün qovluğu
    işlədir. Canlı bazada `kompasos.schema_migrations` reyestri Python quraşdırıcısının
    adlandırma sxemindədir (`001_username_auth.sql` — 108 sətir), yəni bu reponun faylları
    orada QEYDƏ ALINMAYIB. Bütün qovluğu versək, runner `00-base-schema.sql`-dən başlayaraq
    hamısını «yeni» sayıb icra etməyə çalışardı. Ona görə yalnız lazım olan üçü kopyalanır.

    SIRA MƏCBURİDİR (runner faylları ad sırası ilə işlədir, yəni ad özü sıranı verir):
      000-rls-helpers.sql  → `public.current_is_master()` funksiyasını yaradır;
                             009 onsuz `42883` ilə dayanır.
      009-support-branch-channel.sql → enum dəyəri, filial sütunları, `support_participants`,
                             RLS siyasətləri.
      010-support-branch-pair-uniqueness.sql → yarış qapağı (qismən unikal indeks).

    TƏKRAR İCRA TƏHLÜKƏSİZDİR: hər fayl idempotentdir (`IF NOT EXISTS` / `ADD VALUE IF NOT
    EXISTS`) və runner reyestrdə qeydə alınmışları onsuz da atlayır.

    LOG-U OXU: `%PROGRAMDATA%\KompasOS\apply-migrations.log`. Tətbiq WinExe olduğu üçün
    konsola HEÇ NƏ yazmır — uğursuzluq səssiz görünür, ona görə skript log-un tarix
    möhürünün DƏYİŞDİYİNİ ayrıca yoxlayır.
#>

[CmdletBinding()]
param(
    # Standart: Release build çıxışı. Quraşdırılmış versiya üçün
    # "C:\Program Files\KompasOS\KompasOS.UI.exe" ötür.
    [string]$Exe
)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$migrations = Join-Path $PSScriptRoot 'migrations'

if (-not $Exe) {
    $Exe = Join-Path $repo 'src\KompasOS.UI\bin\Release\net8.0-windows\win-x64\KompasOS.UI.exe'
}

if (-not (Test-Path $Exe)) {
    throw "KompasOS.UI.exe tapılmadı: $Exe`nÖnce `dotnet build -c Release` işlət və ya -Exe ilə yol ver."
}

# Üç fayl müvəqqəti qovluğa yığılır — orijinallara TOXUNULMUR.
$staging = Join-Path ([IO.Path]::GetTempPath()) ("kompasos-branch-chat-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $staging | Out-Null

$files = @(
    '000-rls-helpers.sql',
    '009-support-branch-channel.sql',
    '010-support-branch-pair-uniqueness.sql'
)

foreach ($f in $files) {
    $p = Join-Path $migrations $f
    if (-not (Test-Path $p)) { throw "Miqrasiya faylı yoxdur: $p" }
    Copy-Item $p $staging -Force
}

Write-Host "Tətbiq sırası:" -ForegroundColor Cyan
Get-ChildItem $staging -Filter *.sql | Sort-Object Name | ForEach-Object {
    Write-Host ("  {0}" -f $_.Name)
}

$log = Join-Path $env:PROGRAMDATA 'KompasOS\apply-migrations.log'
$before = if (Test-Path $log) { (Get-Item $log).LastWriteTimeUtc } else { [DateTime]::MinValue }

Write-Host "`nİcra olunur..." -ForegroundColor Cyan
$p = Start-Process $Exe -ArgumentList '--apply-migrations', '--migrations-dir', "`"$staging`"" -PassThru -Wait

Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue

if (-not (Test-Path $log)) {
    throw "Log yaradılmadı — proses ümumiyyətlə başlamadı (exit=$($p.ExitCode))."
}

$after = (Get-Item $log).LastWriteTimeUtc
if ($after -le $before) {
    throw ("Log YENİLƏNMƏDİ (hələ $before UTC) — proses başlamadı və ya config oxuya bilmədi. " +
           "exit=$($p.ExitCode)")
}

Write-Host "`n===== apply-migrations.log =====" -ForegroundColor Cyan
Get-Content $log

# Runner uğursuzluqda da `exit 0` qaytara bilir (WinExe), ona görə qərar LOG MƏTNİNƏ görədir.
$text = (Get-Content $log) -join "`n"
if ($text -match 'XƏTA') {
    Write-Host "`nNƏTİCƏ: DAYANDI — yuxarıdakı XƏTA sətrinə bax." -ForegroundColor Red
    exit 1
}
if ($text -match 'DİQQƏT') {
    Write-Host "`nNƏTİCƏ: tətbiq olundu, LAKİN xəbərdarlıq var (çox güman 010 dublikata görə atlandı)." -ForegroundColor Yellow
    exit 2
}

Write-Host "`nNƏTİCƏ: OK. İndi yoxlama probe-larını işlət:" -ForegroundColor Green
Write-Host '  $env:KOMPASOS_LIVE_SMOKE="1"; dotnet test tests/KompasOS.Infrastructure.Tests -c Release --filter "FullyQualifiedName~LiveBranchChatSmoke"'
