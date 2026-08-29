<#
.SYNOPSIS
    KompasOS git hooks installer.

.DESCRIPTION
    Sets `core.hooksPath` to `.githooks` for THIS repository (repo-local, does not
    touch user global config). Also does a smoke check that bash is on PATH (hook
    is bash — Git for Windows ships one).

    Run once after cloning:  pwsh .githooks/install.ps1
    Uninstall:               git config --unset core.hooksPath
#>

param(
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'

$repoRoot = git rev-parse --show-toplevel
if (-not $repoRoot) {
    Write-Error "Bu qovluq git repo deyil."
    exit 1
}
Set-Location $repoRoot

if ($Uninstall) {
    git config --unset core.hooksPath 2>$null
    Write-Host "core.hooksPath uninstall olundu. Standart .git/hooks aktivdir." -ForegroundColor Green
    exit 0
}

# 1. Bash lazımdır — Git for Windows ilə birlikdə gəlir.
$bash = Get-Command bash -ErrorAction SilentlyContinue
if (-not $bash) {
    Write-Warning "bash PATH-də tapılmadı. Git for Windows quraşdır (bash birlikdə gəlir)."
    Write-Warning "Hook install olacaq, amma icra edildikdə uğursuz olacaq."
}

# 2. core.hooksPath -> .githooks
git config core.hooksPath ".githooks"
Write-Host "core.hooksPath = .githooks təyin olundu." -ForegroundColor Green

# 3. Executable bit — Windows-da lazım deyil, amma WSL / mixed dev üçün fayda verir.
$hook = Join-Path $repoRoot ".githooks/pre-commit"
if (Test-Path $hook) {
    git update-index --chmod=+x $hook 2>$null | Out-Null
    Write-Host "pre-commit hook executable bit yeniləndi." -ForegroundColor Green
} else {
    Write-Warning ".githooks/pre-commit tapılmadı — repo yenidən clone et."
}

Write-Host ""
Write-Host "Test etmək üçün: `git commit` — hook avtomatik işə düşəcək." -ForegroundColor Cyan
Write-Host "Emergency bypass:  git commit --no-verify  (CI eyni check-ləri yenə edir)" -ForegroundColor Cyan
