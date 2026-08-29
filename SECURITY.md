# Security Policy · Təhlükəsizlik Siyasəti

> Bilingual: **Azərbaycan** (primary) + **English** (mirror below each section).

---

## 1. Dəstəklənən versiyalar / Supported versions

Yalnız aşağıdakı release-lər aktiv təhlükəsizlik yamaq alır. Köhnə tag-lar `unsupported`
sayılır — yeniləmə tövsiyə olunur.

| Versiya / Version | Vəziyyət / Status              |
|---|---|
| `main` (dev)      | Rəsmi release deyil, security fix-lər tətbiq olunur |
| `v1.x` (latest)   | Dəstəklənir · Supported         |
| `v1.x-1`          | Yalnız kritik CVE-lər · Critical CVE only |
| `< v1.x-1`        | Dəstəklənmir · Unsupported      |

> **EN:** Only the listed release lines receive active security patches. Older tags are
> treated as `unsupported`; please upgrade.

---

## 2. Zəiflik bildirmə kanalı / Reporting a vulnerability

**Xahiş edirik zəifliyi PUBLIC issue kimi açmayın.** Aşağıdakı yollardan biri ilə xəbər verin:

1. **Email:** `gaming.series.213@gmail.com` (mövzu sətri: `[SECURITY] KompasOS — <qısa>`)
   - Ünvan dəyişkəndir; ən aktual ünvan bu faylda olacaq.
2. **GitHub Security Advisories** (private): `Security → Advisories → Report a vulnerability`.

Bildirişə daxil ediləsi məlumat:

- Zəiflik təsviri, təsir edən komponent(lər), affected release / commit.
- Reprodüksiya addımları (PoC), PoC-un data / sistem üzərindəki gözlənilən nəticəsi.
- Sənin əlaqə (email, təxəllüs), CVE / bounty gözləntisi (yoxdursa da yaz).

Cavab müddətləri (best-effort, real vaxtlar məsələnin növündən asılıdır):

| Mərhələ / Stage             | Hədəf müddət / Target SLA |
|---|---|
| Qəbul təsdiqi / Ack         | 3 iş günü / business days |
| Ilkin triage                | 7 gün / days              |
| Fix və ya mitigation        | 30 gün (High/Critical); 90 gün (digər) |
| Public disclosure           | Fix çıxdıqdan 14 gün sonra və ya CVSS ≥ 9.0 olduqda dərhal (koordinasiyalı) |

> **EN:** Do NOT open a public issue. Report via the email above or via GitHub's private
> Security Advisories. Include a description, affected commit/tag, reproduction steps, PoC
> impact, and preferred contact. We aim to acknowledge within 3 business days, triage within
> 7, and ship a fix or mitigation within 30 days for High/Critical (90 for lower).

---

## 3. Açıqlama qaydası / Disclosure policy

- **Koordinasiyalı 90-günlük** disclosure. Fix çıxandan sonra 14 gün icazə verilir ki,
  müştərilər yenilənsin, sonra CVE-ə tam texniki detal əlavə olunur.
- Yamağı **client-side auto-update** (`AutoUpdateService`) vasitəsilə yayırıq. Manual override
  vendor Master Panel-dən triger olunur — bax `docs/DEPLOYMENT.md`.
- Səni credit-də qeyd edəcəyik (istəməsən — dediyin kimi).

> **EN:** Coordinated 90-day disclosure. After a fix ships we grant a 14-day patch window
> before publishing full CVE details. Deployment is pushed through client-side auto-update;
> vendors can force a rollout from the Master Panel. Reporter credit is granted unless you
> opt out.

---

## 4. Scope

### Daxildir / In scope
- Production release binaries (imzalanmış GitHub Release artefaktları — `KompasOS-vX.Y.Z-SIGNED`).
- `main` branch mənbə kodu — `src/**`, `tests/**`, workflow-lar.
- Vendor Master License Panel mTLS auth səthi.
- Tenant data izolyasiyası (RLS, `TenantScopedNpgsqlSession`).
- Auto-update payload doğrulama (SHA-256 + signature).

### Xaricdir / Out of scope
- Self-DoS (öz maşınında resource tükətmək) və load-test.
- Social engineering (phishing, vishing, physical entry).
- Third-party pkg-in artıq public bilinən CVE-si — bunu dependabot izləyir.
- Fork-lar, arxivləşdirilmiş branch-lar, dev-only test artifact-ları.
- Test tenant-larında (`00000000-...`) sızmalar — məqsədli açıq test datası.
- UI wording, translation, non-security bug-lar (bug tracker-də ayrıca açılmalıdır).

> **EN:** In scope: signed production binaries, `main` source, Vendor mTLS, tenant isolation,
> update payload verification. Out of scope: self-DoS, social engineering, already-known
> third-party CVEs, forks/archived branches, test-tenant data, and non-security bugs.

---

## 5. Safe harbor

Xoş niyyətlə aparılan təhlükəsizlik tədqiqatını tanıyırıq. Aşağıdakı şərtlərlə istifadəçilərə
qarşı hüquqi tədbir açmayacağıq:

- Yalnız test tenant-larında və ya öz test infrastrukturunda test edirsən.
- Real istifadəçi məlumatına və ya PII-yə (adlar, TIN, üz embedding, ödəniş məlumatı)
  toxunmursan, yükləmirsən, saxlamırsan.
- Zəifliyi bizə xəbər verməzdən əvvəl public açıqlamırsan.
- Xidməti xarab etmirsən, spam göndərmirsən, kütləvi crawling etmirsən.
- Sənin fəaliyyətin tətbiq olunan yerli qanunlara zidd deyil.

Bu şərtləri qorumasan **safe harbor tətbiq olunmur**.

> **EN:** We recognize good-faith security research and will not pursue legal action if you
> stay within test tenants, don't access real user PII, don't publicly disclose before we
> patch, don't degrade service, and stay within applicable law. Violating any of these voids
> safe harbor.

---

## 6. Əlaqəli sənədlər / Related documents

- `docs/DEPLOYMENT.md` — release, signing, rollback.
- `docs/RELEASE_PROCESS.md` — step-by-step release axını.
- `docs/THREAT_MODEL.md` — STRIDE assets və mitigation matrix.
- `docs/DATABASE_RLS_SETUP.md` — tenant izolyasiyası qurulumu.
- `CLAUDE.md` — cross-agent non-negotiable qaydaları (§5 no-secrets).
