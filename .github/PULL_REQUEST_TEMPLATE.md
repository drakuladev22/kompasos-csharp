<!--
KompasOS PR şablonu — hər bölmə vacibdir. Boş qoyma; "N/A" yaz.
Cross-cutting review: CLAUDE.md §4 (audit_log immutability, RBAC, tenant isolation).
-->

## Summary
<!-- 1-3 cümlə: nə dəyişdi, niyə. İnternal ticket / issue nömrəsini əlavə et. -->

## Migration checklist (Python → C#)
- [ ] Toxunur: domain layer (`src/KompasOS.Core/Domain/**`)
- [ ] Toxunur: data layer (`src/KompasOS.Infrastructure/**`)
- [ ] Toxunur: UI layer (`src/KompasOS.UI/**`)
- [ ] Ports (interfaces) uyğun aktualdırlar (`src/KompasOS.Core/Interfaces/**`)
- [ ] Python-era konkret bug regression-ı üçün test əlavə olundu (əgər tətbiq olunursa)
- [ ] Migration architect route-una uyğun (multi-layer PR üçün: domain → data → UI)

## Security review
- [ ] Diff-də secret, credential, connection string, PFX, private key, `.env` YOXDUR
- [ ] Yeni attack surface (yeni endpoint, deserialization, external I/O) — sadalanır və mitigate olunur
- [ ] Auth / RBAC / TOTP / PIN path-ları toxunulubmu? (Store Manager restriction-ları qorunur?)
- [ ] Tenant scope: `TenantScope.ForTests` / `Root` istifadəsi əsaslandırılıb
- [ ] Audit-critical məlumat (leave_requests, fines, audit_logs) — last-write-wins tətbiq olunmayıb
- [ ] Fine hesabı toxunulubsa: `max(0, delay) * 2 + requested`, VERIFIED time əsasında
- [ ] Face embedding / PII: transmit olunmur, DB-də parolla qorunur, log-a düşmür

## Test evidence
- [ ] `dotnet build KompasOS.sln --no-restore --configuration Release /warnaserror` — 0 warn/err
- [ ] `dotnet test  KompasOS.sln --no-build --configuration Release` — bütün testlər yaşıl
- [ ] Toxunulan komponent üçün yeni unit / integration test əlavə olundu
- [ ] UI dəyişikliyi varsa: manual screenshot / smoke test qeyd edildi (nəyi kliklədin, nə gördün)

```
<!-- dotnet test output yapışdır (son 20 sətir yetər) -->
```

## Known deviations
<!--
Skip və ya defer edilən şeylər: hansı test skipped, hansı hissəni bu PR-də etmirsən, niyə.
Sıfır dəyişiklik olsa da "None" yaz — boş buraxma.
-->

## Rollout / Rollback
- [ ] Schema migration daxil deyil / lazım deyil
- [ ] Schema migration daxildir — down migration yoxlanılıb
- [ ] Feature flag: N/A / `system_limits.<flag>` altında toggle edilir

---

<sub>Reviewer üçün: CODEOWNERS security path-larını yoxla; `.github/workflows/vuln-scan.yml` yaşıldırsa dependency riski azdır.</sub>
