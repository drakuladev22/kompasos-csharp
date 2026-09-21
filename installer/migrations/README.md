# Miqrasiyalar

Bazanı **sıfırdan** quran DDL faylları. Hər biri ya `--apply-migrations` ilə, ya da
Supabase Dashboard → **SQL Editor**-dan icra olunur.

> **Bu fayllar quraşdırıcıya daxildir.** Setup.exe ilə quraşdırandan sonra
> `C:\Program Files\KompasOS\migrations\` qovluğunda olurlar (Start menyusunda
> «Miqrasiyalar (SQL)» qısayolu).

---

## Sıra

```
00-base-schema.sql      ← BÜTÜN sxem: 105 cədvəl, 86 funksiya, 130 trigger, 104 siyasət,
   │                       7 görünüş, 4 ardıcıllıq + sistem seed-i + rol icazələri
   ├─ 000-rls-helpers.sql          public.current_tenant_id() / current_is_master()
   ├─ 001-late-arrival-fine.sql    gecikmə cəriməsi sütunları
   ├─ 002-announcement-date-range  elan tarix aralığı
   ├─ 003-db-switch-and-reminders  db_endpoints, read_only_flags, offline_buffer,
   │                               payment_reminders_log, public_holidays
   ├─ 004-attendance-events.sql    attendance_events (kiosk hadisələri)
   ├─ 005-vendor-license-chain     9 vendor cədvəli — lisenziya zəncirinin özəyi
   ├─ 006-whats-new-targeting      whats_new_entries.target_roles + whats_new_dismissals
   └─ 007-smtp-delivery.sql        smtp_config (ödəniş xatırlatmasının e-poçt kanalı)
```

**`00-` (bir sıfır) QƏSDƏN `000-`-dan əvvəldir.** `SqlMigrationRunner` faylları
`StringComparer.Ordinal` ilə sıralayır və orada `'-'` (45) < `'0'` (48). Cədvəllər RLS
köməkçilərindən əvvəl yaranmalıdır. Sıra `BaseSchemaMigrationContractTests` ilə qorunur.

Hamısı **idempotentdir** — istənilən sayda təkrar icra oluna bilər, heç bir sətir silinmir.

---

## Yeni müştəri — boş bazada quraşdırma

```powershell
# 1) Sxem + seed + qrantlar (sahib rolu ilə: Supabase-də `postgres`)
psql "$OWNER_DSN" -v ON_ERROR_STOP=1 -f 00-base-schema.sql
psql "$OWNER_DSN" -v ON_ERROR_STOP=1 -f 000-rls-helpers.sql
psql "$OWNER_DSN" -v ON_ERROR_STOP=1 -f 001-late-arrival-fine.sql
psql "$OWNER_DSN" -v ON_ERROR_STOP=1 -f 002-announcement-date-range.sql
psql "$OWNER_DSN" -v ON_ERROR_STOP=1 -f 003-db-switch-and-reminders.sql
psql "$OWNER_DSN" -v ON_ERROR_STOP=1 -f 004-attendance-events.sql
psql "$OWNER_DSN" -v ON_ERROR_STOP=1 -f 005-vendor-license-chain.sql
psql "$OWNER_DSN" -v ON_ERROR_STOP=1 -f 006-whats-new-targeting.sql
psql "$OWNER_DSN" -v ON_ERROR_STOP=1 -f 007-smtp-delivery.sql

# 2) Tətbiq rolunun PAROLU — fayllarda YOXDUR (sirr mənbəyə yazılmır)
psql "$OWNER_DSN" -c "ALTER ROLE kompasos_app WITH PASSWORD '…'"

# 3) Yoxlama (aşağıdakı bölmə)
# 4) --onboard-config → First-Run Wizard → --seed-root
```

`00-base-schema.sql` rolları da yaradır (`kompasos_app`, `kompasos_vendor`) və 394 qrant
verir. **2-ci addım olmadan tətbiq bağlana bilmir** — rol parolsuz yaranır.

Sahib DSN-i yoxdursa fayl Supabase SQL Editor-a da yapışdırıla bilər, lakin 619 KB-dır —
`psql` daha etibarlıdır.

---

## İCRADAN SONRA — «işlədimi?» yoxlaması

Miqrasiya «uğurlu» yazsa belə tranzaksiya geri qayıda bilər. Ona görə **hər dəfə**:

```sql
-- 1) Baza sxemi. Gözlənilən: tables ≥ 111, functions = 86, policies ≥ 110
SELECT (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE c.relkind = 'r' AND n.nspname IN ('kompasos','vendor'))            AS tables,
       (SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
         WHERE n.nspname IN ('kompasos','vendor'))                                 AS functions,
       (SELECT count(*) FROM pg_policies WHERE schemaname IN ('kompasos','vendor')) AS policies;

-- 2) Sistem seed-i. Gözlənilən: 7 | 64 | 176
SELECT (SELECT count(*) FROM kompasos.positions WHERE tenant_id IS NULL) AS positions,
       (SELECT count(*) FROM kompasos.permission_flags)                  AS flags,
       (SELECT count(*) FROM kompasos.position_permissions)              AS defaults;

-- 3) Əlavə miqrasiyaların cədvəlləri. Gözlənilən: 6 sətir, hamısında mövcud = true
SELECT t.name, to_regclass('kompasos.' || t.name) IS NOT NULL AS mövcud
FROM (VALUES ('db_endpoints'), ('read_only_flags'), ('offline_buffer'),
             ('payment_reminders_log'), ('public_holidays'),
             ('attendance_events')) AS t(name)
ORDER BY 1;

-- 4) Lisenziya zənciri (005). Gözlənilən: 9 sətir, hamısında mövcud = true
SELECT t.name, to_regclass('vendor.' || t.name) IS NOT NULL AS mövcud
FROM (VALUES ('tenant_subscriptions'), ('kill_switch_orders'), ('update_broadcasts'),
             ('tenant_telemetry'), ('master_actors'), ('master_certificates'),
             ('master_auth_events'), ('tenant_endpoints'),
             ('tenant_license_outbox')) AS t(name)
ORDER BY 1;

-- 5) RLS köməkçiləri (000) — gözlənilən: 2 sətir
SELECT p.proname FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
WHERE n.nspname = 'public' AND p.proname IN ('current_tenant_id','current_is_master')
ORDER BY 1;
```

`mövcud = false` görsəniz həmin miqrasiya **tətbiq olunmayıb** — proqramda uyğun ekran
`NotSupportedException` ilə «cədvəl canlı sxemdə mövcud deyil» deyəcək. Sıranı əvvəldən
təkrarlayın.

Tətbiqin özündən də: `KompasOS.UI.exe --dump-schema` → `%PROGRAMDATA%\KompasOS\schema-snapshot.json`.

---

## Fayl-fayl

| Fayl | Nə gətirir | Canlı dev bazasında |
|---|---|---|
| `00-base-schema.sql` | Bütün sxem + 7 vəzifə + 64 icazə flag-i + 176 rol defoltu + rol/qrant matrisi | ✅ mövcuddur (fayl ondan törədilib) |
| `000-rls-helpers.sql` | `public.current_tenant_id()` + `public.current_is_master()` | ⏳ **gözləyir** |
| `001-late-arrival-fine.sql` | Gecikmə cəriməsi sütunları | ✅ tətbiq olunub |
| `002-announcement-date-range.sql` | Elan tarix aralığı | ✅ tətbiq olunub |
| `003-db-switch-and-reminders.sql` | 5 cədvəl: `db_endpoints`, `read_only_flags`, `offline_buffer`, `payment_reminders_log`, `public_holidays` | ⏳ **gözləyir** |
| `004-attendance-events.sql` | `attendance_events` — kiosk davamiyyət hadisələrinin hədəf cədvəli | ⏳ **gözləyir** |
| `005-vendor-license-chain.sql` | 9 vendor cədvəli: abunəlik, kill-switch, məcburi yeniləmə, telemetriya, Master kimliyi + **`tenant_endpoints`** (müştəri bazasının şifrəli ünvanı) və **`tenant_license_outbox`** (çatdırılma növbəsi) | ⏳ **gözləyir** |
| `006-whats-new-targeting.sql` | `whats_new_entries.target_roles` sütunu + `whats_new_dismissals` cədvəli — «Nə Yeni?» jurnalının hədəflənməsi və fərdi rədd sətirləri | ⏳ **gözləyir** |
| `007-smtp-delivery.sql` | `smtp_config` — ödəniş xatırlatmasının MÜŞTƏRİYƏ e-poçtla çatdırılması (parol AES-256-GCM ilə şifrəli). **003 ilə birlikdə lazımdır:** çatdırılma buradadır, idempotentlik jurnalı (`payment_reminders_log`) isə 003-də | ⏳ **gözləyir** |

### 2026-09-21 QA turunun faylları (020–023)

Bu dördü canlı bazada aparılan «hər düyməni bas, hər rolu gəz» auditində tapılan
qüsurlardan doğub. **020 və 021 tətbiq olunub; 022 və 023 gözləyir.**

| Fayl | Nə düzəldir | Tətbiq olunmasa |
|---|---|---|
| `020-fix-position-text-encoding.sql` | Korlanmış rol adları | — (təsiri 023-ə qədər udulurdu, bax aşağı) |
| `021-root-sees-every-screen.sql` | Root-a 4 anti-fraud flag-i | Sistem sahibi 3 ekranı görmür |
| `022-app-role-grants.sql` | `kompasos_app` roluna çatışmayan 10 hüquq + gələcək cədvəllər üçün `DEFAULT PRIVILEGES` | Heç nə pisləşmir; yalnız `postgres`-dən `kompasos_app`-a keçid mümkün olmur (RLS inert qalır) |
| `023-position-update-is-not-silently-discarded.sql` | `positions` triggerinin BEFORE UPDATE-də `RETURN OLD` etməsi | **Vəzifə redaktəsi sükutla atılır** — ekran «yadda saxlanıldı» yazır, baza dəyişmir. 020-nin işi də məhz buna görə görünmürdü |

> **020 niyə təkbaşına bəs etmədi.** Fayl reyestrdə «tətbiq olunub» kimi qeydlidir və
> SQL-i təmiz UTF-8-dir, lakin `positions` triggeri hər `UPDATE`-i udurdu. Tətbiq olunmuş
> faylı redaktə etmək olmaz (checksum reyestri onu rədd edər və tarix yalan olardı), ona
> görə mətn düzəlişi **023-də təkrarlanır**.

---

> **004 niyə ən vacibidir.** Bu cədvəl olmadan kiosk hadisələri (giriş / fasilə / çıxış)
> bazaya **ümumiyyətlə düşmür** — `PostgresAttendanceEventLogger` `to_regclass` probu ilə
> hədəfi tapmayıb hadisəni lokal offline buferdə saxlayır, drenaj isə hər turda eyni
> səbəblə uğursuz olur. Nəticə: işçilər hər gün işləyir, ayın sonunda davamiyyət hesabatı
> **boş** çıxır.

---

## `00-base-schema.sql` — niyə və necə

**Niyə lazım oldu.** Bu fayla qədər məhsulun əsas sxemi heç bir artefaktda yox idi. Repoda
yalnız əlavə miqrasiyalar (000–004) vardı və onlar cəmi 6 köməkçi cədvəl yaradırdı;
`employees`, `positions`, `stores`, `system_limits`, `audit_logs`, `license_tenants` və
qalan ~100 cədvəl üçün heç bir `CREATE TABLE` yazılmamışdı. Setup.exe alan müştərinin boş
Supabase layihəsində proqram **qurula bilmirdi**: First-Run sihirbazı «DB seed tam deyil»
deyib dayanır, `--provision-tenant` isə «`positions`-da CEO kodu tapılmadı» ilə düşürdü.

**Necə yaranıb.** Canlı bazanın `pg_catalog` məlumatından generasiya olunub
(`pg_get_constraintdef` / `pg_get_indexdef` / `pg_get_functiondef` / `pg_get_triggerdef` /
`pg_get_viewdef` / `pg_policies`). `pg_dump` işlədilməyib — o, bütün cədvəllərə
`LOCK TABLE` tələb edir və tətbiq rolunda həmin icazə yoxdur.

**Yenidən generasiya:** `tools/` qovluğu (aşağıda).

**Boş bazada yoxlanılıb.** Təmiz PostgreSQL 17 klasterində bütün zəncir iki dəfə icra
edilib: hər iki keçid uğurlu, obyekt sayları eyni, seed dublikatsız. Yoxlama zamanı dörd
real qüsur tapılıb və düzəldilib:

1. **Ardıcıllıqlar yox idi** — `bigint DEFAULT nextval('kompasos.audit_logs_id_seq')`
   sütunu ardıcıllıq olmadan yaradıla bilmir.
2. **`public.employee_transfer_status` enum-u buraxılmışdı** — o, `kompasos` sxemindən
   KƏNARDA yaradılıb, sxem filtri onu görmürdü.
3. **86 funksiyanın heç birində `SET search_path` yox idi**, gövdələr isə cədvəllərə
   prefikssiz müraciət edirdi (`FROM permission_flags`). Tətbiq rolunun search_path-ı
   `"$user", public`-dir — orada `kompasos` yoxdur, yəni həmin triggerlər runtime-da
   «relation does not exist» ilə düşürdü. Fayl hər funksiyaya bəndi əlavə edir.
4. **Görünüşlər (7) generasiyaya düşmürdü.**

Eyni yoxlama üç köhnə faylda da qüsur tapdı:

- `000-rls-helpers.sql` — `current_is_master()` GUC qurulmayanda `false` yox, **NULL**
  qaytarırdı (`NULL = 'true'` → NULL). Faylın öz yoxlama bloku bunu tuturdu, yəni fayl
  **heç vaxt tətbiq oluna bilməzdi** — 003 və 004 də ona görə bloklu qalmışdı.
- `004-attendance-events.sql` — `EXECUTE FUNCTION enforce_server_created_at()` prefikssiz
  yazılmışdı; mövcudluq yoxlamasını keçirdi, `CREATE TRIGGER` isə düşürdü.
- **Hamısı** — Windows-da `psql` client_encoding-i konsol kod səhifəsindən (WIN1252)
  götürür və faylın ortasında, ilk çevrilə bilməyən baytda düşür. İndi hər fayl ilk
  əməliyyat kimi `SET client_encoding = 'UTF8'` yazır.

**Faylda NƏ YOXDUR:** istifadəçi məlumatı (işçilər, cərimələr, davamiyyət) və **parollar**
(CLAUDE.md §5 — sirr mənbə koduna yazılmır). `system_limits` sətirləri də yaradılmır:
defoltlar koddadır (`DefaultLimits`), Root paneli yalnız fərqi yazır.

---

## `005-vendor-license-chain.sql` — lisenziya zənciri

**Niyə lazım oldu.** Master License Panel-in kodu tam yazılmışdı, lakin altındakı yeddi
vendor cədvəli heç bir yerdə yaradılmırdı. Repozitoriyalar fail-closed işləyir — cədvəl
yoxdursa `NotSupportedException` atırlar — yəni panel açılırdı, sonra **hər əməliyyat**
istisna ilə dayanırdı. Müştərini bloklamaq/açmaq üçün baza sətrini əl ilə redaktə etmək
lazım idi.

### Arxitektura — «panel müştəri bazasına yazır»

```
   VENDOR bazası                          MÜŞTƏRİ bazası
   ─────────────                          ──────────────
   tenant_subscriptions   ── panel ──▶    kompasos.license_tenants
   tenant_endpoints  (DSN, şifrəli)             ▲
   tenant_license_outbox (növbə)                │
                                         tətbiq buradan OXUYUR
                                         (oflayn işləyir, vendora çıxmır)
```

Müştəri tətbiqi lisenziyanı **öz** bazasından oxuyur — bu yol qəsdən oflayndır və
dəyişmir. Panel isə müştərinin bazasına qısa ömürlü bağlantı açıb sətri yeniləyir.

### Operator axını

1. **Ünvanı qeyd et.** Master paneldə müştərini seç → «Müştəri bazası» → DSN yaz →
   «ÜNVANI QEYD ET». DSN **şifrələnib** (`AES-256-GCM`) `vendor.tenant_endpoints`-ə düşür;
   paneldə yalnız `host:port` görünür.
2. **Statusu dəyiş.** «AKTIVLƏŞDIR» / «GRACE UZAT» / «DEAKTIVLƏŞDIR».
3. **Nəticəni oxu.** Panel iki fərqli şeyi ayırır:
   - `✓ Müştəri bazasında qüvvəyə mindi` — yazı çatdı;
   - `⏳ NÖVBƏDƏDİR` — müştəri əlçatan deyil, fon işçisi 2 dəqiqədən bir təkrar cəhd edir;
   - `✗ RƏDD ETDİ` — bağlantı açıldı, yazı keçmədi (sxem yoxdur, rol sahib deyil).

> **DSN SAHİB rolu ilə olmalıdır.** `kompasos.license_tenants` üzərində RLS aktivdir və
> **UPDATE siyasəti qəsdən yoxdur** — müştərinin öz rolu (`kompasos_app`) lisenziyanı
> dəyişə bilməməlidir, əks halda bloklanan müştəri özünü açardı. Yoxlanılıb: həmin rol
> üçün `UPDATE` ümumiyyətlə qrant almayıb (`permission denied`), sətri isə yalnız öz
> tenant GUC-u ilə OXUYA bilir.

### Niyə outbox var

Müştəri serveri hər an sönülü ola bilər. Növbə olmasa panel «bloklandı» deyər, müştəri isə
işləməyə davam edərdi — yəni panel **yalan danışardı**. İndi sifariş
`vendor.tenant_license_outbox`-da qalır, `TenantLicenseOutboxWorker` onu geometrik gecikmə
ilə təkrar cəhd edir (`attempts` artdıqca interval böyüyür) və nəticə paneldə görünür.

İşçi **yalnız vendor maşınında** işləyir: müştəri maşınında vendor DSN-i yoxdur, işçi bunu
görüb bir sətir jurnal yazıb sakitcə dayanır.

### Vendor DB-nin özü

`VENDOR_DB_DSN` mühit dəyişəni və ya `%PROGRAMDATA%\KompasOS\vendor.dsn` (DPAPI ilə
qorunmuş fayl). Heç biri yoxdursa vendor ekranları açıq xəta ilə dayanır — sükutla
RAM-a düşmək kill-switch mexanizmini zərərsizləşdirərdi.

Master aktoru və sertifikat barmaq izi əl ilə əlavə olunur:

```sql
INSERT INTO vendor.master_actors (id, display_name) VALUES (gen_random_uuid(), 'Vendor Root');
INSERT INTO vendor.master_certificates (actor_id, thumbprint, subject)
VALUES ('<actor-id>', '<SHA1-thumbprint>', 'CN=KompasOS Vendor');
```

---

## `tools/` — sxemi yenidən generasiya etmək

Sxem dəyişəndə (yeni cədvəl, yeni trigger) `00-base-schema.sql` **əl ilə redaktə
edilmir** — yenidən generasiya olunur:

```powershell
$env:PGCLIENTENCODING = "UTF8"
$DSN = "postgresql://…"      # canlı/dev baza — YALNIZ OXU, kilid tələb etmir

psql $DSN -f tools\gen-base-schema.sql -o tools\base-body.sql    # cədvəllər, indekslər
psql $DSN -f tools\gen-base-logic.sql  -o tools\logic-body.sql   # funksiya, view, trigger, RLS
psql $DSN -f tools\gen-seed.sql        -o tools\seed-body.sql    # vəzifə + icazə seed-i
psql $DSN -f tools\gen-grants.sql      -o tools\grants-body.sql  # rol icazələri

python tools\assemble.py     # → installer/migrations/00-base-schema.sql
```

Sonra **boş bazada yoxlayın** (lokal klaster kifayətdir):

```powershell
initdb -D $env:TEMP\pgverify -U verifier -A trust
pg_ctl -D $env:TEMP\pgverify -o "-p 55433" start
createdb -h 127.0.0.1 -p 55433 -U verifier kompasos_verify
# bütün zənciri iki dəfə qaçırın — ikisi də ON_ERROR_STOP ilə uğurlu olmalıdır
```

`dotnet test` da qapı qoyur: `BaseSchemaMigrationContractTests` faylın sırasını, kodun
istinad etdiyi hər cədvəli, 7 sistem rolunu, 64 icazə flag-ini, `IF NOT EXISTS`
mühafizəsini, kodlaşdırma sətrini və hər funksiyanın `search_path` bəndini yoxlayır.

---

## Tətbiqdən SONRAKI addımlar (canlı baza)

003/004 canlı bazaya tətbiq olunandan sonra test müqaviləsi də yenilənməlidir — əks halda
artıq mövcud cədvəl əbədi «yoxdur» kimi sənədlənmiş qalar:

```powershell
KompasOS.UI.exe --dump-schema                     # 1) snapshot
pwsh installer\refresh-schema-contract.ps1        # 2) live-schema-tables.txt
#  3) skriptin sadaladığı sətirləri sil:
#     tests\KompasOS.Infrastructure.Tests\LiveSchemaTableContractTests.cs
#       → DocumentedMissingTables  (attendance_events, db_endpoints, read_only_flags,
#         offline_buffer, public_holidays, payment_reminders_log)
dotnet test tests\KompasOS.Infrastructure.Tests
```

`Documented_Exceptions_Are_Really_Absent_From_The_Live_Schema` testi bu addım
buraxılanda **qırmızı olur** — bu, qəsdən belədir: unudulmanı tutur.

### 003-ün tətbiqi nəyi dəyişir

| Cədvəl | Nə açılır |
|---|---|
| `db_endpoints`, `read_only_flags`, `offline_buffer` | DB keçidi (Cloud ↔ Özəl Server) və read-only rejim artıq `NotSupportedException` atmır. Axın **operator tərəfindən başladılır**, avtomatik deyil. |
| `payment_reminders_log` | Davranış dəyişmir: `PaymentRemindersUseCase.RunAsync`-in hazırda **çağıranı yoxdur** (planlayıcı yazılmayıb). Cədvəl gələcək planlayıcı üçün idempotentlik bazasıdır. |
| `public_holidays` | Boş yaradılır → gün sayımı dəyişmir. Doldurulandan sonra illik məzuniyyət `WORKING_DAYS` rejimi bayram gününü balansdan çıxarır. Doldurma «Bayram Təqvimi» ekranından (`can_manage_leave_balances`) və ya 003-ün sonundakı SQL şablonu ilə edilir. |

`PostgresOfflineBufferWorker` (hər 2 dəqiqə) `offline_buffer`-i boşaltmağa başlayacaq. C#
tətbiqi həmin cədvələ **yazmır** (lokal SQLite buferi ayrıdır), ona görə worker 0 sətir
tapacaq — bu, gözlənilən haldır.

### Geri qaytarma

`003-…sql` faylının sonundakı ROLLBACK bloku. **Silməzdən əvvəl** məzmunu yoxlayın:
`offline_buffer`-də sinxronlaşmamış sətir varsa, cədvəli silmək həmin yazıları itirir.

`00-base-schema.sql` üçün geri qaytarma bloku **qəsdən yoxdur** — o, bütün məhsulu
yaradır; geri qaytarma `DROP SCHEMA kompasos CASCADE` deməkdir və bütün müştəri
məlumatını silərdi.
