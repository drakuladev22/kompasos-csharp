# KompasOS — Release prosesi

Bu sənəd yeni versiyanın (`v1.x.x`) staging-dən production-a çıxarılmasının step-by-step
axınıdır. `docs/DEPLOYMENT.md` sertifikat və signtool detalları üçündür — burada release
"cadence"-i və rollback rəftarı təsvir olunur.

---

## 0. Prereq

- `main` branch yaşıldır (CI dev job green).
- Bütün new deps üçün `dependabot` PR-ları merge olunub və vuln-scan yaşıldır.
- Vendor console-da `auto_update_enabled = true`.

---

## 1. Release branch cut

```powershell
git checkout main
git pull --ff-only
git checkout -b release/v1.x.x
```

Release branch qalxdıqdan sonra `main`-ə yalnız **hotfix** qəbul olunur; feature-lər
`v1.(x+1).0`-a təxirə salınır.

---

## 2. Version bump

Dəyişən yerlər (**hər üçünü sinxronize et — mismatch = auto-update siqnal xətası**):

| Fayl | Açar |
|---|---|
| `src/KompasOS.UI/KompasOS.UI.csproj` | `<Version>1.x.x</Version>` |
| `src/KompasOS.UI/KompasOS.UI.csproj` | `<AssemblyVersion>` və `<FileVersion>` |
| `installer/KompasOS.iss` (varsa) | `#define AppVersion "1.x.x"` |
| `src/KompasOS.Core/Domain/Updates/AppVersion*.cs` (constant varsa) | həmin sabit |

Sanity:

```powershell
Select-String -Path src/KompasOS.UI/KompasOS.UI.csproj -Pattern '<(Assembly|File)?Version>'
```

Commit:

```powershell
git commit -am "chore(release): bump to v1.x.x"
git push origin release/v1.x.x
```

---

## 3. CI green wait

Release branch push-ları `dev` + `vuln-scan` + `testcontainers-postgres` workflow-larını
işə salır. Hamısı yaşıl olana qədər **davam etmə**. Fail olubsa fix release branch
üzərində edilir, rebase / squash olur.

`codeql` bu siyahıda DEYİL: private repo-da code scanning GitHub Advanced Security tələb
etdiyi üçün iş axını `workflow_dispatch`-a keçirilib (bax `docs/DEPLOYMENT.md`). Şərt
ödənəndə tətiklər geri qoyulur və bu sətrə yenidən əlavə edilir.

Green olduqda:

```powershell
gh run list --branch release/v1.x.x --limit 8
```

---

## 4. Tag və push

```powershell
git tag -a v1.x.x -m "KompasOS v1.x.x"
git push origin v1.x.x
```

Bu tag CI-nin `production` job-unu tetikləyir:
1. `dotnet publish` single-file self-contained;
2. `signtool sign` (sertifikat secret-ları mövcuddursa; əks halda `UNSIGNED` etiketli
   draft release);
3. SHA-256 hesablanır və artefaktla yanaşdakı `.sha256` faylına yazılır;
4. `gh release create` — signed olsa published, unsigned olsa draft.

---

## 5. SHA-256 verification (məcburi)

Release səhifəsindəki `.sha256` faylını **əl ilə** artefaktla müqayisə et:

```powershell
$expected = (Invoke-WebRequest 'https://github.com/<repo>/releases/download/v1.x.x/KompasOS.UI.exe.sha256').Content.Trim()
$actual   = (Get-FileHash .\KompasOS.UI.exe -Algorithm SHA256).Hash.ToLower()
if ($expected -ne $actual) { throw "SHA-256 mismatch" }
```

Uyğun deyilsə release-i **draft**-a qaytar və istintaq et (in-flight tamper riski).

---

## 6. Staging rollout (canary)

Vendor Master Panel-də yeni versiya default olaraq `canary = true` yaradılır. Manifest
`IUpdateManifestStore.GetLatestForTenantAsync()` — canary tenant siyahısına daxil
mağazalar üçün göstərilir.

```csharp
// smoke: 1 canary tenant → 15 dəqiqə → error rate + telemetry check
await AutoUpdateService.CheckAsync(cancellationToken);
```

Staging kriteriyaları (24 saat müşahidə):
- Crash rate ≤ baseline + %10.
- `LICENSE_UNVERIFIED` banner nisbətində sıçrayış yoxdur.
- Auto-update apply success rate ≥ 95%.

---

## 7. Production rollout

Staging keçdikdən sonra Master Panel-də:
- `canary = false` (bütün tenant-lar üçün açıq);
- Optional: staged rollout — `rollout_percent = 25 → 50 → 100` gündəlik artım.

GitHub Release-i `pre-release=false` et:

```powershell
gh release edit v1.x.x --prerelease=false --draft=false
```

---

## 8. Rollback proseduru

**Səviyyə 1 — canary geri çevir** (bad release aşkarlanıbsa saatlar içində):

```csharp
await canaryRolloutUseCase.RollbackAsync(versionId, reason: "regression: X");
```

- `kompasos.app_versions.is_rolled_back = true`;
- Manifest sorğularına köhnə stable versiya cavab verir → auto-update downgrade siqnalı;
- Audit sətri `canary.rolled_back:<versionId>:<reason>` (min. 10 simvol).

**Səviyyə 2 — auto-update-i tam söndür** (SmartScreen block, mass crash):

1. `system_limits.auto_update_enabled = false` — yeni download-lar dayanır;
2. `gh release edit v1.x.x --draft=true` — GH release draft-a çevrilir;
3. Fix release: yeni `v1.x.x+1` tag, ci production job yenidən qaçır, imzalanır;
4. `system_limits.auto_update_enabled = true` — klientlər növbəti check-də yeni versiyaya keçir.

**Səviyyə 3 — Klient-tərəfi bərpa** (avtomatik, kod dəyişikliyi lazım deyil):

`AutoUpdateService.ApplyOnRestartAsync` yeni exe-ni qoymamışdan əvvəl köhnəni
`%PROGRAMDATA%\KompasOS\Backup\`-da saxlayır; `apply-update.cmd` uğursuz olsa `:restore`
label-ına atılır. İş stansiyasında əl ilə də bərpa mümkündür.

---

## 9. Post-release check-list

- [ ] Release səhifəsində SHA-256 fayl əlavə olunub və manual verify keçib.
- [ ] Vendor Master Panel-də versiya rollout status = 100%.
- [ ] `system_limits.min_supported_client_version` yenilənib (köhnə klient-lər üçün block).
- [ ] `docs/DEPLOYMENT.md`-də CVE / significant change qeyd olunub (release notes referans).
- [ ] Rollback playbook-u vendor operatoruna yönləndirilib.

---

## 10. Referanslar

- `docs/DEPLOYMENT.md` — signtool, secret-lar, manual publish.
- `docs/THREAT_MODEL.md` — release payload üzərində STRIDE mitigation.
- `.github/workflows/ci.yml` — production job.
- `src/KompasOS.Infrastructure/Updates/AutoUpdateService.cs` — klient checker.
