# KompasOS — Deployment & Release Qaydası

Bu sənəd sertifikat, code-signing, GitHub Secrets, manual release və rollback prosedurunu
təsvir edir. CI/CD workflow-ları: `.github/workflows/ci.yml` (dev + staging),
`.github/workflows/release.yml` (production: sign + installer + release) və
`.github/workflows/security.yml`.

> **Code-signing üzrə tam bələdçi: [`installer/SIGNING_GUIDE.md`](../installer/SIGNING_GUIDE.md)**
> — Azure Trusted Signing qurulması, `.pfx` alternativi, Smart App Control / WDAC
> blokunun həlli və SmartScreen reputasiyası orada ətraflı izah olunub.
> Bütün imzalama əməliyyatları `installer/sign-artifacts.ps1` skripti ilə aparılır.

## 1. Authenticode sertifikatı əldə etmək

**Nə lazımdır:** EV (Extended Validation) və ya OV (Organization Validation) Code Signing
sertifikatı — SmartScreen-in "Unknown publisher" xəbərdarlığını sıfırdan minimuma endirmək
üçün EV tövsiyə olunur (SPEC bölmə 1: SmartScreen/AV blokları real risk kimi qeyd olunub).

**Provayderlər (yoxlanılmış):**

| Provayder | Tip | Tipik müddət |
|---|---|---|
| DigiCert | EV / OV | 1-3 gün |
| GlobalSign | EV / OV | 1-3 gün |
| SSL.com | EV / OV | 1-2 gün |
| Sectigo | OV | 1-2 gün |

**Format:** `.pfx` (PKCS#12) — parolla qorunmuş. EV üçün adətən hardware token (YubiKey)
verilir; token drayveri quraşdırıldıqdan sonra `signtool` avtomatik onu görür.

## 2. `signtool.exe` istifadəsi (manual)

Windows SDK ilə gəlir: `C:\Program Files (x86)\Windows Kits\10\bin\<version>\x64\signtool.exe`.

```powershell
signtool sign `
  /f "C:\secrets\kompasos-codesign.pfx" `
  /p "PFX_PAROL" `
  /tr http://timestamp.digicert.com `
  /td sha256 `
  /fd sha256 `
  /d "KompasOS" `
  "publish\KompasOS\KompasOS.UI.exe"

signtool verify /pa /v "publish\KompasOS\KompasOS.UI.exe"
```

**Vacib flag-lar:**
- `/tr` — RFC 3161 timestamp server. Sertifikatın etibar müddəti bitsə belə timestamped
  imza etibarlı qalır — YOX etmə.
- `/td sha256`, `/fd sha256` — SHA-1 köhnəlmişdir, Windows 10+ SHA-256 gözləyir.
- `/d "KompasOS"` — Windows-un "Publisher" dialogunda göründüyü ad.

Setup.exe üçün eyni əmr — sadəcə fayl adını dəyişdirin:

```powershell
signtool sign /f ... "dist\KompasOS-Setup-1.1.0.exe"
```

## 3. GitHub Secrets qaydası

**CLAUDE.md §5:** heç bir sertifikat, parol və ya API açarı repo-ya commit edilmir.
Aşağıdakı secret-lar `Settings → Secrets and variables → Actions` altında yaradılır:

| Secret adı | Məcburi? | Nə üçün |
|---|---|---|
| `TRUSTED_SIGNING_ENDPOINT` | Azure Trusted Signing üçün | `https://<region>.codesigning.azure.net` |
| `TRUSTED_SIGNING_ACCOUNT` | Yuxarıdakı ilə birlikdə | Trusted Signing account adı |
| `TRUSTED_SIGNING_PROFILE` | Yuxarıdakı ilə birlikdə | Certificate profile adı |
| `AZURE_CLIENT_ID` / `AZURE_TENANT_ID` / `AZURE_SUBSCRIPTION_ID` | Yuxarıdakı ilə birlikdə | OIDC federated credential (client secret YARADILMIR) |
| `SIGN_CERT_PFX_BASE64` | Alternativ — `.pfx` yolu | `.pfx` faylının base64-i |
| `SIGN_CERT_PFX_PASSWORD` | Yuxarıdakı ilə birlikdə | `.pfx` parolu |
| `KOMPASOS_TEST_PG_DSN` | İnteqrasiya testləri üçün | Test Postgres bağlantı sətri |

`release.yml` hansı dəstin dolu olduğuna baxıb rejimi özü seçir (`azure` → `pfx` → `none`).
Secret dəyərləri heç vaxt log-a yazılmır — yalnız boş olub-olmadığı yoxlanır.

**Base64 encode etmək:**

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes("cert.pfx")) | Set-Clipboard
```

Buffer secret-in "Value" xanasına yapışdırılır. Fayl özü heç yerdə saxlanılmır.

**Secret-lar yoxdursa:** `release.yml` imzalama addımlarını ATLAYIR (build sınmır — fork/PR
üçün vacibdir), artefaktı `-UNSIGNED` adlandırır və GitHub Release-i **draft** kimi yaradır
— customer-ə yayılmır (bu SPEC tələbidir).

## 4. Manual release proseduru

Adi release axını **tag push** ilə avtomatik işə düşür. Manual override üçün:

```powershell
# 1. Local build və smoke test
#    Testlər Debug-da: maintainer maşınında Smart App Control Release DLL-lərini
#    bloklayır (0x800711C7) — bax installer/SIGNING_GUIDE.md §3.
dotnet build KompasOS.sln --no-restore -c Release /warnaserror
dotnet test  KompasOS.sln -c Debug

# 2. Version bump — src/KompasOS.UI/KompasOS.UI.csproj-də <Version>
#    və installer/KompasOS.iss-də #define AppVersion

# 3. Publish + imza (locally) — bütün imzalama məntiqi skriptdədir
dotnet publish src/KompasOS.UI -c Release -r win-x64 -o dist/KompasOS
$env:KOMPASOS_SIGN_PFX_PATH = 'C:\secrets\kompasos-codesign.pfx'   # və ya AZURE_* dəyişənləri
.\installer\sign-artifacts.ps1 -Path dist\KompasOS

# 4. Setup.exe qurulması + imzalanması
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\KompasOS.iss `
    /DSignSetup `
    /S"kompasossign=powershell -NoProfile -ExecutionPolicy Bypass -File ""$PWD\installer\sign-artifacts.ps1"" -Quiet -Force -Path `$f"

# 5. Yekun yoxlama
.\installer\sign-artifacts.ps1 -Path dist\KompasOS -IncludeInstaller -VerifyOnly

# 6. Tag + push — bu release.yml-i tetikləyir
git tag -a v1.0.1 -m "KompasOS 1.0.1"
git push origin v1.0.1
```

`release.yml` tag push-dan sonra:
1. Build (Release, `/warnaserror`) + test (Debug);
2. Publish → imzala (secret varsa) → Inno Setup installer → installer-i imzala;
3. `Get-AuthenticodeSignature` ilə hər faylı yoxla (imzasız qalsa job SINIR);
4. SHA-256 hesabla (imzadan SONRA);
5. GitHub Release yarat — imzalıdırsa published, deyilsə **draft**;
6. Artefaktları 365 gün saxla.

## 5. Rollback strategiyası

İki səviyyəli rollback:

### 5.1 Klient tərəfi (avtomatik)

`AutoUpdateService.ApplyOnRestartAsync()` yeni exe-ni yerinə qoymazdan əvvəl cari exe-ni
`%PROGRAMDATA%\KompasOS\Backup\KompasOS.UI.exe.<UTC-timestamp>.bak` altına köçürür.
`apply-update.cmd` script-i yeni exe yerinə köçürməkdə uğursuz olarsa avtomatik `:restore`
label-ına atılır və backup-dan bərpa edir. Backup-lar əl ilə silinə bilər (retention siyasəti
`system_limits.update_backup_retention_days` ilə tənzimlənir).

### 5.2 Vendor tərəfi (canary rollback)

Bad release müəyyən edilsə vendor Master Panel-dən `CanaryRolloutUseCase.RollbackAsync()`
çağırılır. Bu:
1. `kompasos.app_versions` cədvəlində `is_rolled_back=true` qoyur;
2. Bütün klientlərin növbəti check-in-də `IUpdateManifestStore.GetLatestForTenantAsync()`
   həmin versiyanı ötür — yəni əvvəlki stable-ə "downgrade" siqnalı yayılır;
3. Audit sətri `canary.rolled_back:<versionId>:<reason>` (min. 10 simvol) yazılır.

Rollback **kod dəyişikliyi TƏLƏB ETMİR** — sadəcə vendor DB-də toggle.

### 5.3 Kritik hallarda (SmartScreen block, mass crash)

1. **DƏRHAL:** `system_limits.auto_update_enabled` → `false` (bütün klient yeni download-ları dayandırır);
2. GitHub Release-i "Draft" et (yeni download-ların da qarşısı alınır);
3. Fix hazırla, yeni tag push et, sertifikatı yeniləyib push et;
4. `auto_update_enabled` → `true` — klientlər növbəti check-də yeni versiyaya keçir.

## 6. Yoxlama check-list (release-dən əvvəl)

- [ ] `dotnet build KompasOS.sln --no-restore -c Release /warnaserror` — 0 warn/err
- [ ] `dotnet test KompasOS.sln -c Debug` — bütün testlər yaşıl (Release lokal olaraq
      Smart App Control tərəfindən bloklanır — SIGNING_GUIDE.md §3)
- [ ] `dotnet list KompasOS.sln package --vulnerable --include-transitive` — High/Critical yoxdur
- [ ] Publish exe SmartScreen-də icra olunur (əl ilə Windows 11 test maşınında yoxla)
- [ ] `.\installer\sign-artifacts.ps1 -IncludeInstaller -VerifyOnly` → hamısı `Valid` + `Timestamp = bəli`
- [ ] SHA-256 checksum release notes-a əlavə olunub
- [ ] Rollback proseduru sənədləşdirilib və vendor operator tanış edilib

## 7. Pre-commit hook (developer setup)

Repository-də `.githooks/pre-commit` bash hook-u var: secret pattern, `.env`, `src/*/bin`
/ `src/*/obj` staging və `dotnet format` yoxlaması. Aktivləşdirmək üçün (bir dəfə clone-dan
sonra):

```powershell
pwsh .githooks/install.ps1
```

Bu skript `git config core.hooksPath .githooks` təyin edir (yalnız bu repo üçün, user global
config-ə toxunmur). Uninstall: `pwsh .githooks/install.ps1 -Uninstall`.

Emergency-də bypass: `git commit --no-verify`. Diqqət — CI eyni check-ləri işlədir, ona görə
bypass PR-da yenidən red flag doğurur.

## 8. Əlaqəli fayllar

- `installer/SIGNING_GUIDE.md` — code signing + Smart App Control/WDAC + SmartScreen bələdçisi
- `installer/sign-artifacts.ps1` — Authenticode imzalama və yoxlama skripti
- `.github/workflows/release.yml` — production: sign + installer + GitHub Release
- `.github/workflows/ci.yml` — dev/staging pipeline
- `.github/workflows/security.yml` — həftəlik vuln scan
- `.github/workflows/vuln-scan.yml` — daily + PR-də `dotnet list package --vulnerable`
- `.github/workflows/testcontainers-postgres.yml` — RLS integration test-lərini CI-də aktivləşdirir
- `.github/workflows/codeql.yml` — CodeQL C# SAST. **Hazırda yalnız `workflow_dispatch`**:
  private repo-da code scanning GitHub Advanced Security tələb edir, o olmadan analiz addımı
  `Code scanning is not enabled for this repository` ilə dayanır. Repo public olanda və ya
  GHAS alınanda `on:` blokundakı `push`/`pull_request`/`schedule` tətikləri geri qoyulur
  (təfərrüat faylın öz başlığında). Asılılıq skanı bundan asılı deyil — `ci.yml`,
  `vuln-scan.yml`, `security.yml` işləməyə davam edir.
- `.github/dependabot.yml` — NuGet + GH Actions weekly updates
- `.github/CODEOWNERS` — security-sensitive path-lar üçün review qaydası
- `.githooks/pre-commit`, `.githooks/install.ps1` — commit-time secret / format scan
- `installer/KompasOS.iss` — Inno Setup + SignTool hook
- `src/KompasOS.Infrastructure/Updates/AutoUpdateService.cs` — klient auto-update
- `src/KompasOS.Core/Interfaces/IAutoUpdateService.cs`, `IUpdateManifestStore.cs` — portlar
- `docs/RELEASE_PROCESS.md` — step-by-step release axını
- `docs/THREAT_MODEL.md` — STRIDE assets və mitigation matrix
- `SECURITY.md` — disclosure siyasəti
