# KompasOS — Threat Model (STRIDE)

Scope: production release binary + main branch source + client-side runtime + vendor Master
Panel. Framework: **STRIDE** (Spoofing / Tampering / Repudiation / Info-disclosure /
Denial-of-service / Elevation-of-privilege).

Bu sənəd 6 kritik varlığı əhatə edir. Hər varlıq üçün 6-lı cədvəl: **Threat**,
**Mitigation-in-code** (mövcud kod və ya konfiqurasiya), **Test coverage** (regression üçün
hansı testlər var).

Legenda:
- ✅ mitigation aktiv və test-lidir
- ⚠️ mitigation aktiv, test isə partial / manual
- ❌ open gap (izləmə lazımdır — bax sonuncu bölmə)

---

## Varlıq 1 — Tenant credentials (yerli storage)

Kimə lazımdır: hər klient maşın öz `.env` və ya DPAPI-protected secret store-da tenant DSN,
mTLS cert və Supabase key saxlayır.

| STRIDE | Threat | Mitigation-in-code | Test coverage |
|---|---|---|---|
| **S** poofing | Başqa tenant kimi göstər | `TenantScope.ForTests` / `Root` ekpisit; production kod path-də tenant id token-dan verify olunur | ✅ `TenantScopedNpgsqlSessionTests`, `SupabaseAuditLogTenantIdTests` |
| **T** ampering | `.env` faylını dəyişdirib DSN switch et | DPAPI-encrypted `SecretCipher.cs`; plain `.env` yalnız dev-də (git-də `.env` ignored) | ⚠️ manual — DPAPI decrypt yalnız orijinal user profilində işləyir |
| **R** epudiation | "Mən bu DSN-i yazmadım" | `AuditLog` — hər `DbSwitchUseCase` çağırışı `operator_user_id` + `before/after` DSN hash yazır | ✅ `DbSwitchAuditTests` (Core) |
| **I** nfo disclosure | Log-da DSN sızır | Serilog `RedactedSinkEnricher` — connection string regex ilə mask olunur | ✅ `LoggingRedactionTests` |
| **D** enial-of-service | Corrupt cipher blob → app boot olmur | `SecretCipher.TryDecrypt` — decrypt xətasında `SafeMode` başlayır, LICENSE_UNVERIFIED banner + read-only | ⚠️ manual — corrupt file simulyasiyası |
| **E** oP | Rest-Api yalnız Root üçün endpoint-i başqa role çağırsın | `RbacPolicy.Enforce` domain-də (UI + API paralel); Store Manager restriction hardcoded (CLAUDE.md §5) | ✅ `RbacPolicyTests` — Store Manager cannot issue fine / override time |

---

## Varlıq 2 — Master License Panel mTLS sertifikatı

Klient-tərəf sertifikatı yalnız vendor License server-i ilə mTLS handshake üçündür.
Xarici serverə çıxmır.

| STRIDE | Threat | Mitigation-in-code | Test coverage |
|---|---|---|---|
| **S** | Sertifikat clone → başqa maşından telemetry göndər | mTLS handshake + server-side `tenant_id` binding; ilk enrolment-də cert fingerprint DB-də lock olunur | ✅ `MTlsVendorLicenseClientTests` |
| **T** | Cert dəyişdirilib altında sənədləri imzala | `CertificateMasterAuthGuard` — cert store-dan yalnız `LocalMachine\My` altında oxuyur, hash `master_auth_registry`-də verify olunur | ✅ `CertificateMasterAuthGuardTests` |
| **R** | "Bu telemetry məndən getmədi" | Hər `POST /telemetry` request server-side `client_cert_hash` + timestamp ilə audit-də saxlanılır | ⚠️ server-side — kod tərəfi yalnız request kodu göstərir |
| **I** | Sertifikat disk-də plain saxlanıb | Windows cert store-da `NonExportable` flag; `.pfx` faylı deployment-dən sonra silinir (installer script) | ⚠️ manual — installer post-step |
| **D** | License server düşdü → app kilidləndi | 7-14 gün offline grace period (`LicenseClient.CheckInAsync`) → sonra `LICENSE_UNVERIFIED` banner + restricted (data-preserving) mode | ✅ `LicenseGracePeriodTests` |
| **E** | Master (vendor) rolu tenant Root ilə birləşdi | Master Panel ayrıca proses/URL — `IsMasterOnlySurface` guard bütün Master endpoint-lərində; tenant Root pəncərəsində Master link RENDER OLUNMUR | ✅ `MasterVsRootIsolationTests` |

---

## Varlıq 3 — Vendor DB bağlantısı (Supabase / Postgres)

Yalnız vendor Panel server-ində istifadə olunur; klient tərəfi bu DSN-ə çıxa bilmir.

| STRIDE | Threat | Mitigation-in-code | Test coverage |
|---|---|---|---|
| **S** | Başqa tenant kimi RLS keçir | RLS `app.tenant_id` GUC + `FORCE ROW LEVEL SECURITY`; `TenantScopedNpgsqlSession` hər connection-da GUC set edir | ✅ `RlsIntegrationTests` (opt-in `KOMPASOS_TEST_PG_DSN`) — Batch C |
| **T** | Direct SQL injection | Bütün query-lər `NpgsqlParameter` — string concat yasağı; code review + `Grep '"\+"' src/**/*.cs` clean | ⚠️ code review; grep-i CI-də automate etmək açıqdır |
| **R** | Migration kim tətbiq etdi? | `kompasos.migrations` cədvəlində `applied_by`, `applied_at`, `sha256` — hər DDL script hash-i saxlanır | ⚠️ migration frameworkü partial |
| **I** | `SELECT * FROM audit_logs` başqa tenant sətrini gətirir | RLS policy `USING (tenant_id = current_setting('app.tenant_id')::uuid OR current_setting('app.is_master')::boolean)` | ✅ `RlsIntegrationTests.no_scope_returns_zero_rows` |
| **D** | Uzun sorğu DB-ni bloklayır | Npgsql `CommandTimeout = 30`; Panel-də admin `pg_stat_activity` görünüşü | ⚠️ manual |
| **E** | Sadə tenant Root vendor DB-yə çatır | Vendor DSN klient binary-də DEYIL; klient yalnız `MTlsVendorLicenseClient` üzərindən HTTP → server | ✅ arxitektural — binary reverse-də DSN yoxdur |

---

## Varlıq 4 — Face embedding-lər (DB-də)

Face embedding = 128/512-D float vektor. PII-dir; ADD-ə əsasən "biometric data" kateqoriyasında.

| STRIDE | Threat | Mitigation-in-code | Test coverage |
|---|---|---|---|
| **S** | Sxeyli embedding yerinə başqasınınkı yerləşdir | Enrolment yalnız Store Manager+ tərəfindən; `EnrolmentUseCase` audit_log yazır; embedding hash-i sonradan verify olunur | ✅ `FaceEnrolmentUseCaseTests` |
| **T** | DB-dəki embedding-i dəyişdirib başqasını "tanınır" et | RLS + immutable audit column `updated_by` — dəyişiklik trace olunur | ⚠️ RLS-lə partial (embedding cədvəli üçün update policy) |
| **R** | Kim yeni embedding yaratdı? | `face_embeddings.created_by`, `enrolment_context` audit sətri | ✅ `FaceEnrolmentAuditTests` |
| **I** | Embedding dump → reconstruction attack | Embedding-lər Argon2-derived key ilə envelope-encrypted saxlanılır (`SecretCipher.EncryptBlob`); logging-də embedding vector print olunmur | ✅ `FaceEmbeddingRedactionTests` |
| **D** | Camera yoxdur → face control app-i kilidləyir | `CameraManager` graceful degradation: PIN fallback aktivləşir, LICENSE_UNVERIFIED banner deyil, MODE banner ilə istifadəçiyə göstərilir | ✅ `FaceControlGracefulDegradationTests` |
| **E** | Kassir face enrol edir (yalnız Store Manager+ olmalı) | `RbacPolicy.RequireRole(Role.StoreManager)` — domain guard | ✅ `RbacPolicyTests.CashierCannotEnrolFace` |

---

## Varlıq 5 — Audit log immutability

CLAUDE.md §5: manual override, DB switch, appeal decision — hamısı audit log-a yazılır və
silinməzdir.

| STRIDE | Threat | Mitigation-in-code | Test coverage |
|---|---|---|---|
| **S** | Başqa user adından audit yaz | Audit sətri yaradan bütün use-case-lər `IClock` + `ICurrentUserContext` inject edir; DB tərəfdə `created_by IS NOT NULL` constraint | ✅ Core testləri (bütün `*UseCaseTests`) |
| **T** | DELETE / UPDATE audit sətri | DB policy: `audit_logs` üçün yalnız INSERT; UPDATE/DELETE trigger `RAISE EXCEPTION`; RLS `is_master=false` üçün UPDATE/DELETE bloklu | ✅ `AuditLogImmutabilityTests` (opt-in) |
| **R** | "Mən bu appeal-ə imza atmadım" | `appeal_decisions` audit-də immutable — signer_id + ts | ✅ `FineAppealDecisionAuditTests` |
| **I** | Audit-də PII (üz embedding, TIN) sızır | `AuditPayloadRedactor` — embedding və password field-ləri log-dan həzf olunur; tam obyekt yerinə deterministik hash yazılır | ✅ `AuditPayloadRedactorTests` |
| **D** | Milyonlarla audit sətri → disk dolur | Retention: `kompasos.audit_logs` bölünmüş cədvəldir (aylıq partition); köhnə partition-lar arxivə (Glacier) atılır | ⚠️ retention job manual |
| **E** | Root user audit-i sil | Root üçün belə DELETE bloklu; audit silmək üçün `is_master=true` (vendor) tələb olunur — və o da INSERT-only DB policy-yə görə mümkün deyil | ✅ `AuditLogImmutabilityTests` |

---

## Varlıq 6 — Auto-update payload

Klient auto-updater vendor manifest-dən yeni exe URL + SHA-256 + signature alır, `%PROGRAMDATA%\KompasOS\Updates\`-ə yükləyir, `apply-update.cmd` yenidən başladır.

| STRIDE | Threat | Mitigation-in-code | Test coverage |
|---|---|---|---|
| **S** | Fake manifest server → maliciouş exe | Manifest yalnız mTLS üzərindən vendor License server-dən alınır; ünvan hard-coded, DNS override-ə açıq deyil (cert pin) | ✅ `AutoUpdateManifestSourceTests` |
| **T** | Yükləmə arasında exe dəyişdirilir (MITM / cache) | SHA-256 checksum manifest-dən gəlir, `AutoUpdateService.VerifyAsync` yükləmə sonrası hash müqayisə edir; mismatch → discard + audit | ✅ `AutoUpdateChecksumTests` |
| **T** | Signed exe deyil (paket dəyişdirilib) | Production job Authenticode sign edir; klient `WinVerifyTrust` API ilə imzanı verify edir; failure = rollback | ⚠️ `AuthenticodeVerifierTests` — imza yoxsa test PASS deyir (dev cert olmaya bilər) |
| **R** | Kim update tetiklədi? | Vendor Master Panel-də `canary_rollout_events` cədvəli — kim `PublishAsync` etdi | ✅ `CanaryRolloutUseCaseTests` |
| **I** | Update payload-da PII yoxdur | Payload = signed exe + manifest JSON, PII yoxdur | ✅ arxitektural (payload təsviri) |
| **D** | Update loop (yeni versiya crash → rollback → təzədən yükləyir) | `AutoUpdateService` exponential backoff + `apply_attempts` count → 3 dəfə fail → SafeMode + LICENSE_UNVERIFIED banner | ✅ `AutoUpdateRetryTests` |
| **E** | Update exe-si Root olmayan yerdən yazılır | `apply-update.cmd` yalnız `%PROGRAMDATA%` altında yazır; installer path-i user-writable deyil (ProgramFiles) — apply zamanı UAC elevation tələb olunur | ⚠️ Windows installer semantikası |

---

## Open gaps (bilinən — izləmə lazımdır)

Aşağıdakılar mövcud kod tərəfində **partial mitigation** olan sahələrdir. `❌` deyil, amma
zamanla möhkəmləndirilməlidir:

1. **DPAPI-dən çıxarış tester-ləri** — corrupt `.enc` faylı üçün fuzz test yoxdur.
2. **SQL string concat yoxlaması CI-də** — hazırda code review-la tutulur. `grep`-based
   CI check əlavə etmək asandır.
3. **Audit retention job** — bölmə cədvəlləri manual arxivləşir. Cron job planlaşdırılır.
4. **Authenticode klient verify test-i** — dev sertifikatı olmadıqda test PASS bildirir;
   test cert bundle əlavə edilməlidir.
5. **`master_auth_registry`-də cert rotation** — hazırda tək cert. Rotation window
   modelləşdirilməyib.

---

## Referanslar

- `CLAUDE.md` — cross-agent invariant-lar.
- `docs/DATABASE_RLS_SETUP.md` — RLS setup detalları.
- `docs/TENANT_ISOLATION_ANALYSIS.md` — RLS-ə keçid analizi.
- `docs/DEPLOYMENT.md` — code signing və release qaydası.
- `SECURITY.md` — disclosure və scope siyasəti.
