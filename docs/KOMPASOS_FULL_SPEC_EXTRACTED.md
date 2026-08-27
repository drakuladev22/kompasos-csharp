# KompasOS — KODDAN ÇIXARILMIŞ TAM SPESİFİKASİYA

> Bu sənəd `.md` spesifikasiya faylları repozitoriyadan çıxarıldıqdan sonra,
> **KODUN ÖZÜNDƏN** avtomatik çıxarılıb. Məqsəd: bunu oxuyan mühəndis
> proqramın içində NƏ VARSA, heç nəyi görmədən TAM YENİDƏN QURA bilsin.

**Metod.** Heç bir rəqəm əl ilə yazılmayıb. Sxem SQL parser-i ilə, məntiq
`ast.parse()` ilə, ekranlar HƏQİQƏTƏN QURULARAQ (offscreen Qt), rənglər isə
`theme_tokens(mode)` ÇAĞIRILARAQ alınıb. Hər iddianın yanında `fayl:sətir`
istinadı var.

---

## TAMLIQ TƏSDİQİ

| Nə | Say |
|---|---|
| Cədvəl | **105** |
| Sütun | **1193** |
| Xarici açar | **262** |
| İndeks | **142** |
| Trigger | **147** |
| DB funksiyası | **107** |
| RLS siyasəti | **37** |
| İcazə flag-i (`can_*`) | **64** |
| Vəziyyət enum-u (Python / DB) | **101 / 23** |
| Use case sinfi | **72** |
| Use case keçidi (ictimai metod) | **353** |
| Entity mutator metodu | **93** |
| Ekran | **48** |
| Menyu maddəsi | **47** |
| Ekran siqnalı | **248** |
| Rəng tokeni (hər tema) | **99** |
| QSS qaydası | **163** |
| İkon | **56** |
| Skrinşot (dark + light) | **96** |
| İnteqrasiya sahəsi | **11** |
| Xarici şəbəkə çağırışı | **14** |
| ROOT parametri | **232** |
| Asılılıq | **31** |
| Test faylı | **304** |
| Test funksiyası | **5500** |

### Ölçünün ETİRAF EDİLƏN hüdudları

Sənəd «bilmirəm»i gizlətmir. Aşağıdakılar ÖLÇÜNÜN hüdududur, kodun
əskikliyi deyil:

1. **Düymə/sahə sayları BOŞ ekrana aiddir** — cədvəl sətirləri ilə gələn
   düymələr məlumatla birlikdə yaranır və sayılmır.
2. **Bir cədvəldə RLS aktivdir, siyasəti parse edilmədi** — siyasət `DO $$`
   blokunda və ya fərqli sintaksisdə ola bilər; əl ilə yoxlanmalıdır.
3. **`scheduled_job_runs` cədvəlinin kodda cəmi 1 istinadı var** — işlək yol
   `app_scheduled_job_runs`-dır; bu cədvəlin statusu kod-əsaslı aydın deyil.
4. **`login`, `power`, `slash`, `wifi_off` ikonları heç yerdə işlənmir.**
5. **31 cədvəldə `COMMENT ON TABLE` yoxdur** — təyinatları istifadə
   yerindən çıxarılıb (SQL felləri + toxunan modullar), İCAD EDİLMƏYİB.

### Sənədin özündə düzəldilmiş ÖLÇÜ SƏHVLƏRİ

Parserlər ilk cəhddə səhv rəqəm verdi; hər biri tapılıb düzəldildi və
burada qeyd olunur ki, oxuyan metoda güvənə bilsin:

| Nə səhv idi | İlk nəticə | Düzəlişdən sonra |
|---|---|---|
| Çox-sütunlu `ALTER TABLE` | 44 `ADD COLUMN` | **78** (qreplə eyni) |
| Seed sətrində `;` (mətn içində) | 61 flag | **64** |
| Etiket/izah arasında vergül | 0 flag | **64** |
| `(p_tenant_id, 'AÇAR', …)` forması | 13 açar «seed edilməyib» | **hamısı seed edilib** |
| Çılpaq `.get(`/`.post(` | 485 şəbəkə çağırışı | **14** |
| Əl ilə yazılmış paket adı xəritəsi | 9 asılılıq bağlandı | **12** |
| Skrinşotda şrift qeydiyyatsız | mətn KVADRAT QUTU | **düzgün mətn** |

---

## MƏZMUN

1. [Sxem və məlumat modeli](#faza-1--sxem-və-məlumat-modeli)
2. [RBAC, iyerarxiya, hardlock](#faza-2--rbac-iyerarxiya-hardlock)
3. [Biznes məntiqi və vəziyyət maşınları](#faza-3--biznes-məntiqi-və-vəziyyət-maşınları)
4. [Ekranlar və naviqasiya](#faza-4--ekranlar-və-naviqasiya)
5. [Dizayn sistemi](#faza-5--dizayn-sistemi)
6. [Vizual referans (skrinşotlar)](#faza-6--vizual-referans-skrinşotlar)
7. [İnteqrasiyalar](#faza-7--i̇nteqrasiyalar)
8. [Root-idarəli parametrlər](#faza-8--root-idarəli-parametrlər)
9. [Asılılıqlar](#faza-9--asılılıqlar)
10. [Test əhatəsi](#faza-10--test-əhatəsi)
11. [Paketləmə və yerləşdirmə](#faza-11--paketləmə-və-yerləşdirmə)
12. [Konkurrensiya və təhlükəsizlik qeydləri](#faza-12--konkurrensiya-və-təhlükəsizlik-qeydləri)

---

# FAZA 1 — SXEM VƏ MƏLUMAT MODELİ (TAM)

> Bu bölmə `database/schema.sql` və 109 miqrasiya faylının (+4 vendor)
> MAŞINLA oxunmasından çıxarılıb. Hər iddia `fayl:sətir` istinadı ilə
> dəstəklənir. Heç bir dəyər əl ilə yazılmayıb.

## 1.0 Tamlıq təsdiqi

| Ölçü | Say |
|---|---|
| Oxunan SQL faylı | 114 |
| Cədvəl | 105 |
| Sütun (cəmi) | 1193 |
| Xarici açar (sütun səviyyəsində) | 262 |
| İndeks | 142 |
| Trigger | 147 |
| Funksiya | 107 |
| RLS siyasəti | 37 |
| RLS aktiv cədvəl | 31 |
| `COMMENT ON TABLE` | 74 |
| `COMMENT ON COLUMN` | 412 |

**Yoxlama:** `ADD COLUMN` ifadələri — şərh olmayan sətirlərdə qrep **78**,
parserin tapdığı **78**. Qalan 12 `ADD COLUMN` sətri DOWN bloklarında və
izah şərhlərindədir, yəni sxemə tətbiq OLUNMUR.

## 1.1 Cədvəllər-arası əlaqə (FK qrafı)

Ən çox istinad ALAN cədvəllər (yəni modelin mərkəzləri):

| Cədvəl | Neçə cədvəldən istinad alır | İstinad edənlər |
|---|---|---|
| `employees` | 124 | `announcements`, `annual_leave_balances`, `annual_leave_requests`, `app_version_tenant_targets`, `attendance_records`, `attrition_risk_scores`, `audit_logs`, `auth_sessions` … (+66) |
| `license_tenants` | 83 | `announcement_targets`, `announcements`, `annual_leave_balances`, `annual_leave_requests`, `app_scheduled_job_runs`, `app_version_tenant_targets`, `attendance_records`, `attrition_risk_scores` … (+75) |
| `stores` | 24 | `announcement_targets`, `attendance_records`, `camera_operator_store_assignment`, `daily_attendance_sheets`, `drive_folder_cache`, `employee_transfer_requests`, `employees`, `exceptions` … (+15) |
| `work_modes` | 3 | `open_shift_postings`, `shift_assignments`, `shift_swap_requests` |
| `erp_servers` | 3 | `erp_server_config_backups`, `sales_transactions`, `store_server_mapping` |
| `positions` | 2 | `employees`, `position_permissions` |
| `permission_flags` | 2 | `position_permissions`, `user_permission_overrides` |
| `leave_requests` | 2 | `fines`, `manual_time_overrides` |
| `drive_connections` | 2 | `drive_folder_cache`, `fines` |
| `field_report_types` | 2 | `field_report_categories`, `field_reports` |
| `vendor_accounts` | 2 | `tenant_payments`, `vendor_audit_logs` |
| `daily_attendance_sheets` | 1 | `daily_attendance_sheet_lines` |
| `leave_types` | 1 | `leave_requests` |
| `attendance_records` | 1 | `manual_time_overrides` |
| `fine_types` | 1 | `fines` |

Heç bir cədvələ istinad ETMƏYƏN (kök) cədvəllər:

`app_releases`, `app_versions`, `break_glass_events`, `crash_reports`, `license_tenants`, `permission_flags`, `scheduled_job_runs`, `schema_migrations`, `tenants`, `vendor_accounts`

## 1.2 Cədvəllər (əlifba sırası ilə)

### `announcement_targets`

*Mənbə:* `database\migrations\020_hr_lifecycle_tables.sql:240`

**Təyinat (`COMMENT ON TABLE`):** ƏLAVƏ CƏDVƏL (#19): `scope = STORE_LIST` elanının hədəf mağazaları. Massiv/JSONB əvəzinə uşaq cədvəl seçildi — FK bütövlüyü və indeks üçün.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası. Valideyndən sürüşməsi birləşmiş FK ilə qadağandır. |
| `announcement_id` | `UUID` | XEYR | `—` | — | Hədəf aid olduğu elan. |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` | Elanın göstəriləcəyi mağaza. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Hədəfin əlavə olunma anı (tz-aware). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `PRIMARY KEY (announcement_id, store_id)`
- `FOREIGN KEY (tenant_id, announcement_id) REFERENCES announcements (tenant_id, id) ON DELETE CASCADE`

**İndekslər:**

- `idx_announcement_targets_store` (tenant_id, store_id) — `database\migrations\020_hr_lifecycle_tables.sql:257`

**Trigger-lər:**

- `trg_announcement_target_scope` — BEFORE INSERT OR UPDATE → `enforce_announcement_target_scope()` — `database\migrations\020_hr_lifecycle_tables.sql:297`

### `announcements`

*Mənbə:* `database\migrations\020_hr_lifecycle_tables.sql:158`

**Təyinat (`COMMENT ON TABLE`):** #19 — Rəhbərlikdən işçilərə elan. Mövcud `notifications` ilə BİRLƏŞDİRİLMƏDİ: o, tək-alıcılı sistem bildirişidir və elanın mətni orada hər alıcı üçün təkrarlanardı. Bu cədvəl mətnin TƏK nüsxəsidir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `created_by` | `UUID` | XEYR | `—` | `employees(id)` | Elanı yazan şəxs. `ON DELETE NO ACTION` — müəllif olmadan elan yetim qalmamalıdır. |
| `title_az` | `TEXT` | XEYR | `—` | — | Qısa başlıq (Azərbaycanca, bölmə 9) — siyahı ekranı üçün. Mətndən avtomatik kəsilmir, çünki kəsik söz ortasından düşür. |
| `message` | `TEXT` | XEYR | `—` | — | Elanın tam mətni (Azərbaycanca). |
| `scope` | `TEXT` | XEYR | `—` | — | ALL = bütün mağazalar; STORE_LIST = yalnız `announcement_targets`-dəki mağazalar. ALL halında hədəf sətri OLMAMALIDIR (trigger yoxlayır). |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — | Soft delete: FALSE = elan geri çəkilib, yeni göstərilmir. Sətir SİLİNMİR. |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — | Geri çəkilmə anı (tz-aware). |
| `deactivated_by` | `UUID` | bəli | `—` | `employees(id)` | Elanı geri çəkən şəxs. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma (dərc) anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_announcement_deactivation CHECK (is_active OR deactivated_at IS NOT NULL)`
- `UNIQUE (tenant_id, id)`

**İndekslər:**

- `idx_announcements_active` (tenant_id, created_at DESC) WHERE is_active — `database\migrations\020_hr_lifecycle_tables.sql:198`

**Trigger-lər:**

- `trg_announcements_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\020_hr_lifecycle_tables.sql:195`

### `annual_leave_balances`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:592`

**Təyinat (`COMMENT ON TABLE`):** #28 — İllik məzuniyyət haqqı və istifadəsi (işçi + il). Mövcud GÜNDAXİLİ icazə sistemi (`leave_requests`, STEP1/STEP2) və Shift Matrix istirahət günü sistemi ilə TAM AYRIDIR: biri dəqiqə və cərimə, digəri plan, bu isə gün haqqıdır — sonradan birləşdirilməməlidir (bax fayl başlığı).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Balansın aid olduğu işçi. |
| `year` | `SMALLINT` | XEYR | `—` | — | Təqvim ili (2000–2100). Hər il AYRI sətirdir — keçmiş ilin haqqı sonrakı ilin düzəlişi ilə üstündən yazılmamalıdır. |
| `entitled_days` | `NUMERIC(5,` | XEYR | `0` | — | Həmin il üçün qazanılmış haqq (gün). Baza haqq və staj əlavəsi ROOT parametrləridir — hesablama tətbiq qatındadır, nəticə burada saxlanılır. |
| `used_days` | `NUMERIC(5,` | XEYR | `0` | — | İstifadə edilmiş gün. Təsdiqlənmiş sorğunun `deducted_days` cəmi ilə uyğunlaşdırılır; yarım-gün üçün kəsr dəyər mümkündür. |
| `carried_over_days` | `NUMERIC(5,` | XEYR | `0` | — | Keçən ildən köçürülmüş gün. Köçürmə TAVANI burada deyil — o, ROOT parametridir və dəyişəndə köhnə sətirlər yenidən yazılmamalıdır. |
| `updated_by` | `UUID` | bəli | `—` | `employees(id)` | Balansı sonuncu dəfə əl ilə dəyişən şəxs — rəqəm pul dəyəri daşıyır. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, employee_id, year)`
- `CONSTRAINT chk_annual_leave_balance_not_negative CHECK (used_days <= entitled_days + carried_over_days)`

**İndekslər:**

- `idx_annual_leave_balances_year` (tenant_id, year) — `database\migrations\037_field_reports_and_hr_operations.sql:638`

**Trigger-lər:**

- `trg_annual_leave_balances_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\037_field_reports_and_hr_operations.sql:632`

### `annual_leave_requests`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:669`

**Təyinat (`COMMENT ON TABLE`):** #28 — İllik məzuniyyət sorğusu və təsdiqi. Təsdiqlənmiş aralıqlar eyni işçi üçün KƏSİŞƏ BİLMİR: qapaq `EXCLUDE USING gist` ilə DB qatındadır, çünki paralel iki təsdiqdə tətbiq qatının yoxlaması uduzur.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Sorğunu verən işçi. |
| `start_date` | `DATE` | XEYR | `—` | — | Məzuniyyətin ilk günü (DAXİLDİR). |
| `end_date` | `DATE` | XEYR | `—` | — | Məzuniyyətin son günü (DAXİLDİR) — kəsişmə qapağı `[]` aralığı ilə işləyir. `end_date >= start_date` DB-də yoxlanılır. |
| `status` | `TEXT` | XEYR | `'PENDING_APPROVAL'` | — | PENDING_APPROVAL → APPROVED / REJECTED. Siyahı SƏRTDİR: hər dəyər təsdiq axınının addımıdır və ekran dəstəyi tələb edir. |
| `deducted_days` | `NUMERIC(5,` | bəli | `—` | — | Balansdan çıxılan gün — TƏSDİQ anında dondurulur. Təqvim günü deyil: istirahət günləri Shift Matrix-dən asılıdır və matris sonradan dəyişsə, keçmiş sorğunun rəqəmi dəyişməməlidir. |
| `approved_by` | `UUID` | bəli | `—` | `employees(id)` | QƏRARI verən şəxs — həm təsdiq, həm rədd halında. Ad spesifikasiyadan gəlir; rədd üçün ayrıca sütun yaradılmadı, çünki qərar HƏMİŞƏ birdir və iki sütundan yalnız biri dolu olardı. |
| `decided_at` | `TIMESTAMPTZ` | bəli | `—` | — | Qərar anı (tz-aware). |
| `decision_note` | `TEXT` | bəli | `—` | — | Qərarın əsası — xüsusilə rəddin səbəbi işçiyə izah edilməlidir. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sorğunun verilmə anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_annual_leave_request_range CHECK (end_date >= start_date)`
- `CONSTRAINT chk_annual_leave_request_decision CHECK (status = 'PENDING_APPROVAL' OR (approved_by IS NOT NULL AND decided_at IS NOT NULL))`
- `CONSTRAINT chk_annual_leave_request_deduction CHECK (status <> 'APPROVED' OR deducted_days IS NOT NULL)`
- `CONSTRAINT excl_annual_leave_no_overlap EXCLUDE USING gist ( employee_id WITH =, daterange(start_date, end_date, '[]') WITH && ) WHERE (status = 'APPROVED')`

**İndekslər:**

- `idx_annual_leave_requests_employee` (employee_id, start_date DESC) — `database\migrations\037_field_reports_and_hr_operations.sql:733`
- `idx_annual_leave_requests_pending` (tenant_id, start_date) WHERE status = 'PENDING_APPROVAL' — `database\migrations\037_field_reports_and_hr_operations.sql:729`

**Trigger-lər:**

- `trg_annual_leave_requests_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\037_field_reports_and_hr_operations.sql:724`

### `app_releases`

*Mənbə:* `database\migrations\008_auto_update_and_backup.sql:45`

**Təyinat (`COMMENT ON TABLE`):** Buraxılış kataloqu (bölmə 7). Ayrıca update serveri YOXDUR — fayl Supabase Storage-dadır, sətir isə buradadır. Yazma: yalnız service_role.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `version` | `TEXT` | XEYR | `—` | — |  |
| `channel` | `TEXT` | XEYR | `'STABLE'` | — |  |
| `storage_path` | `TEXT` | XEYR | `—` | — |  |
| `sha256` | `TEXT` | XEYR | `—` | — |  |
| `size_bytes` | `BIGINT` | bəli | `—` | — |  |
| `mandatory_below` | `TEXT` | bəli | `—` | — | Bu versiyadan köhnə quraşdırmalar üçün yenilənmə məcburidir. "Məcburi" tətbiqi BLOKLAMIR — növbəti uyğun anda tətbiq olunur (bölmə 7). |
| `release_notes_az` | `TEXT` | XEYR | `''` | — |  |
| `published_at` | `TIMESTAMPTZ` | bəli | `—` | — | NULL olduqda buraxılış klientlərə GÖRÜNMÜR — hazırlıq mərhələsi. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (version, channel)`

**İndekslər:**

- `idx_releases_channel_published` (channel, published_at DESC) WHERE published_at IS NOT NULL — `database\migrations\008_auto_update_and_backup.sql:72`

**RLS siyasətləri:**

- `everyone_reads_releases` — SELECT
  - `FOR SELECT USING (published_at IS NOT NULL)`
  - mənbə: `database\migrations\008_auto_update_and_backup.sql:95`

### `app_scheduled_job_runs`

*Mənbə:* `database\migrations\036_scheduled_jobs.sql:78`

**Təyinat (`COMMENT ON TABLE`):** TƏTBİQİN (Python) planlanmış işlərinin icra qeydi və İCARƏSİ. `schema.sql` §29-dakı `scheduled_job_runs` ilə QARIŞDIRILMAMALIDIR — o, DB-nin öz SQL cron işlərinin jurnalıdır (tenant-sız, icarəsiz). Burada hər sətir bir kirayəçinin bir işinin bir slotudur və `UNIQUE (tenant_id, job_key, scheduled_for)` çox-terminallı quraşdırmada təkrar icranı bloklayır.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı və unikal icarə açarının birinci hissəsi. |
| `job_key` | `TEXT` | XEYR | `—` | — | İşin kanonik açarı (BÖYÜK hərflərlə, ən azı 3 simvol). Kod tərəfi `domain.value_objects.job_runs.normalize_job_key()` ilə eyni qaydanı tətbiq edir — açar reyestrdə, DB-də və log-da EYNİ yazılmalıdır. |
| `scheduled_for` | `TIMESTAMPTZ` | XEYR | `—` | — | İcranın AİD OLDUĞU an (məs. yerli 03:00), faktiki başlanğıc DEYİL. Gecikmiş icra (catch-up) yalnız `started_at` ilə fərqindən görünür. |
| `status` | `TEXT` | XEYR | `'RUNNING'` | — | RUNNING → SUCCEEDED / FAILED. SUCCEEDED TERMİNALDIR (trigger bloklayır) — idempotentlik zəmanətinin özü budur. FAILED təkrar cəhd üçün açıq qalır. |
| `leased_by` | `TEXT` | XEYR | `—` | — | İcarə sahibi: hansı terminal/proses işi götürüb. Nəticə yazılarkən şərt kimi işlədilir — icarəsi bitmiş instansiya yeni sahibin nəticəsini ÜSTÜNDƏN yaza bilməz. |
| `leased_until` | `TIMESTAMPTZ` | XEYR | `—` | — | İcarənin son istifadə tarixi. Bu andan (DAXİL OLMAQLA) sonra icarə bitmiş sayılır və işi başqa instansiya götürə bilər — cərəyan kəsilməsindən çökmüş terminalın işi əbədi "RUNNING" qalmasın deyə. Dəyər ROOT-dan idarə olunur (`SCHEDULER_LEASE_MINUTES`). |
| `started_at` | `TIMESTAMPTZ` | XEYR | `—` | — | Faktiki başlanğıc anı (tz-aware). Geri götürmədə YENİLƏNİR — sətir hər zaman SONUNCU icarənin başlanğıcını göstərir. |
| `finished_at` | `TIMESTAMPTZ` | bəli | `—` | — | Bitmə anı. `RUNNING` sətirdə MÜTLƏQ NULL-dur (`chk_job_run_finished`), geri götürmədə yenidən NULL edilir. |
| `attempts` | `INTEGER` | XEYR | `1` | — | Bu slot üçün ümumi cəhd sayı (1-dən başlayır). `SCHEDULER_MAX_ATTEMPTS` tavanı buna görə tətbiq olunur: tətbiqi öldürən iş sonsuz təkrarlanmasın. |
| `last_error` | `TEXT` | bəli | `—` | — | Sonuncu uğursuzluğun səbəbi (kəsilmiş, ~2000 simvol). Uğurlu icrada NULL-a qaytarılır — sətir SONUNCU vəziyyəti göstərir, tarixçəni `attempts` saxlayır. |
| `result_detail` | `TEXT` | bəli | `—` | — | İşin qaytardığı qısa xülasə ("235 işçi yeniləndi"). Uğurlu icra ilə "heç nə tapmayan" icranı bir-birindən seçmək üçün. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, job_key, scheduled_for)`
- `CONSTRAINT chk_job_run_finished CHECK ((status = 'RUNNING' AND finished_at IS NULL) OR (status <> 'RUNNING' AND finished_at IS NOT NULL))`
- `CONSTRAINT chk_job_run_error CHECK (status <> 'FAILED' OR (last_error IS NOT NULL AND char_length(trim(last_error)) > 0))`

**İndekslər:**

- `idx_app_job_runs_stale` (tenant_id, leased_until) WHERE status = 'RUNNING' — `database\migrations\036_scheduled_jobs.sql:146`

**Trigger-lər:**

- `trg_app_job_run_transition` — BEFORE UPDATE → `enforce_app_job_run_transition()` — `database\migrations\036_scheduled_jobs.sql:187`
- `trg_app_job_runs_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\036_scheduled_jobs.sql:140`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\036_scheduled_jobs.sql:247`

### `app_version_tenant_targets`

*Mənbə:* `database\migrations\092_vendor_tier_and_release_targeting.sql:101`

**Təyinat (`COMMENT ON TABLE`):** Faza 11.1 (Canary) + Faza 11.2 (Versiya Geri-Qaytarma), v2backlog.md: "bu tenant HANSI `app_versions` sətrini görsün?" sualının CAVABI. Sətir YOXDURSA tenant öz KANALININ (STABLE/BETA) son nəşrini alır (mövcud auto-update davranışı DƏYİŞMİR) — sətir YALNIZ İSTİSNA halında yaranır. Bir cədvəl İKİ funksiyanı örtür: hədəf versiya YENİDİRSƏ canary, KÖHNƏDİRSƏ rollback — məntiq eynidir. Ad `app_versions`-a uyğunlaşdırılıb (migrations/009), köhnə `app_releases` DEYİL (migrations/092).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `target_version_id` | `UUID` | XEYR | `—` | `app_versions(id)` |  |
| `reason` | `TEXT` | XEYR | `—` | — |  |
| `set_by` | `UUID` | XEYR | `—` | `employees(id)` | MƏZUNİYYƏTİ DƏYİŞDİ (migrations/106): Vendor Konsolu employee kimliyi daşımayan yerli alətdir — onun əməliyyatları `reason` (məcburi) və `set_at` ilə audit-lənir. Tenant kontekstli gələcək yollar (Root-un öz rollback-i) bu sütunu DOLDURUR; FK qalır ki, o zaman kimlik saxtalaşmasın. |
| `set_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id)`

**RLS siyasətləri:**

- `tenant_reads_own_target` — SELECT
  - `FOR SELECT USING (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\092_vendor_tier_and_release_targeting.sql:138`

### `app_versions`

*Mənbə:* `database\migrations\009_app_versions_and_update_bucket.sql:92`

**Təyinat (`COMMENT ON TABLE`):** Buraxılış kataloqu (bölmə 1, 7). Ayrıca update serveri/CDN YOXDUR — quraşdırıcı `app-updates` bucket-ində, metadata isə buradadır. Bütün tenant-lar EYNİ bu cədvəli oxuyur (pull model). Yazma: service_role.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `version` | `TEXT` | XEYR | `—` | — |  |
| `channel` | `TEXT` | XEYR | `'STABLE'` | — |  |
| `storage_path` | `TEXT` | XEYR | `—` | — | Bucket-daxili açar, məs. "1.4.0/KompasOS-Setup.exe". |
| `sha256` | `TEXT` | XEYR | `—` | — |  |
| `size_bytes` | `BIGINT` | bəli | `—` | — |  |
| `mandatory_below` | `TEXT` | bəli | `—` | — | Məcburiliyin dar variantı: yalnız bu versiyadan köhnə quraşdırmalar. NULL + is_mandatory = FALSE → yenilənmə isteğe bağlıdır. |
| `release_notes_az` | `TEXT` | XEYR | `''` | — |  |
| `published_at` | `TIMESTAMPTZ` | bəli | `—` | — | NULL olduqda buraxılış klientlərə GÖRÜNMÜR — hazırlıq mərhələsi. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `release_date` | `DATE` | XEYR | `CURRENT_DATE` | — | Buraxılış tarixi (insan üçün). Sıralama `published_at` ilə aparılır — o, dəqiq AN-dır və eyni gün iki buraxılış olduqda fərqi saxlayır. _(əlavə: database\migrations\009_app_versions_and_update_bucket.sql:141)_ |
| `is_mandatory` | `BOOLEAN` | XEYR | `FALSE` | — | Developer Panelindəki "Məcburi Yeniləmədir" checkbox-u — bu buraxılışdan KÖHNƏ bütün quraşdırmalar üçün məcburi. Daha dar hədəf üçün `mandatory_below` istifadə olunur (yalnız ondan köhnələr). _(əlavə: database\migrations\009_app_versions_and_update_bucket.sql:141)_ |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (version, channel)`

**İndekslər:**

- `idx_app_versions_channel_published` (channel, published_at DESC) WHERE published_at IS NOT NULL — `database\migrations\009_app_versions_and_update_bucket.sql:170`

**RLS siyasətləri:**

- `everyone_reads_app_versions` — SELECT
  - `FOR SELECT USING (published_at IS NOT NULL)`
  - mənbə: `database\migrations\009_app_versions_and_update_bucket.sql:185`

### `attendance_records`

*Mənbə:* `database\schema.sql:620`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **57** istinad.
- SQL əməliyyatları: `FROM` ×12, `INSERT INTO` ×1, `JOIN` ×1
- Ən çox toxunan modullar: `src\application\use_cases\morning_check_in.py` (6), `src\presentation\controllers\screen_data.py` (5), `src\infrastructure\persistence\behavior_repositories.py` (4), `src\infrastructure\persistence\staffing_repositories.py` (4)
- Nümunə istifadə:
  - `src\application\use_cases\executive_digest.py:107` — `bax aşağı) — bu da MÖVCUD attendance_records.is_late sütununu (Morning`
  - `src\application\use_cases\executive_digest.py:193` — `"""[start, end) aralığında attendance_records.is_late sayı."""`
  - `src\application\use_cases\export_preflight.py:25` — `record_correction() attendance_records/shift_assignments cədvəllərinə`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `work_date` | `DATE` | XEYR | `—` | — |  |
| `check_in_status` | `check_in_status` | XEYR | `'NOT_STARTED'` | — |  |
| `requested_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `verified_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `verified_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `reject_reason` | `TEXT` | bəli | `—` | — |  |
| `rejected_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `is_late` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `late_minutes` | `INTEGER` | XEYR | `0` | — |  |
| `is_unauthorized_absence` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `ntp_verified` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `escalated_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `escalation_resolved_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |
| `time_trust_level` | `TEXT` | XEYR | `'SERVER_VERIFIED'` | — | Bu sətrin vaxt-möhürünün mənbəyi (migrations/062, TIME-1). SERVER_VERIFIED = təzə server lövbəri; MONOTONIC_ESTIMATE = oflayn, Root həddi daxilində; UNTRUSTED = oflayn müddət həddi aşıb. Dəyərlər `domain/value_objects/time_integrity.py::TimeTrustLevel` ilə eynidir. _(əlavə: database\migrations\062_s |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (employee_id, work_date)`
- `CONSTRAINT chk_attendance_verified CHECK (check_in_status <> 'VERIFIED' OR (verified_at IS NOT NULL AND verified_by IS NOT NULL))`
- `CONSTRAINT chk_attendance_rejected CHECK (check_in_status <> 'REJECTED' OR (reject_reason IS NOT NULL AND char_length(trim(reject_reason)) >= 10))`

**İndekslər:**

- `idx_attendance_date` (work_date) — `database\schema.sql:662`
- `idx_attendance_pending` (store_id, check_in_status) WHERE check_in_status = 'PENDING_VERIFICATION' — `database\schema.sql:659`
- `idx_attendance_time_trust_suspect` (tenant_id, work_date DESC) WHERE time_trust_level <> 'SERVER_VERIFIED' — `database\migrations\062_server_time_integrity.sql:220`

**Trigger-lər:**

- `trg_attendance_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:656`
- `trg_server_created_at_attendance` — BEFORE INSERT → `enforce_server_created_at()` — `database\schema.sql:2297`
- `trg_server_created_at_attendance` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\062_server_time_integrity.sql:159`

### `attrition_risk_scores`

*Mənbə:* `database\migrations\020_hr_lifecycle_tables.sql:393`

**Təyinat (`COMMENT ON TABLE`):** #21 — İşdən çıxma riski balının GÜNLÜK tarixçəsi. Yalnız cari bal saxlanılsaydı trend (əsas HR siqnalı) itərdi. Bal mənbələri YALNIZ KompasOS-un öz datasıdır — 1C-yə bağlantı yoxdur.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Balı hesablanan işçi. |
| `score` | `NUMERIC(5,` | XEYR | `—` | — | Çəkili risk balı (0–100). Çəkilər KODDA DEYİL, `system_limits`-dədir (kompasos11.md mərkəzi tələbi) — burada yalnız nəticə saxlanılır. |
| `factors_json` | `JSONB` | XEYR | `—` | — | Balın PARÇALANMASI: hər amilin xam dəyəri, çəkisi və payı. BOŞ OLA BİLMƏZ — izah edilə bilməyən bal HR qərarını əsaslandıra bilməz. |
| `score_date` | `DATE` | XEYR | `CURRENT_DATE` | — | Balın aid olduğu gün. Gün başına bir sətir — təkrar hesablama UPSERT edir. |
| `calculated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Faktiki hesablama anı (tz-aware) — gecə işi neçədə işlədiyini göstərir. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, employee_id, score_date)`

**İndekslər:**

- `idx_attrition_scores_employee` (employee_id, score_date DESC) — `database\migrations\020_hr_lifecycle_tables.sql:426`
- `idx_attrition_scores_ranking` (tenant_id, score_date DESC, score DESC) — `database\migrations\020_hr_lifecycle_tables.sql:423`

**Trigger-lər:**

- `trg_attrition_scores_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\020_hr_lifecycle_tables.sql:419`

### `audit_logs`

*Mənbə:* `database\schema.sql:1254`

**Təyinat (`COMMENT ON TABLE`):** Append-only. Silmə/redaktə tətbiq səviyyəsində qadağandır; DB rolu üçün yalnız INSERT/SELECT verilməlidir (bax bölmə 17 RLS/GRANT qeydi).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `BIGSERIAL` | bəli | `—` | — | **PK**  |
| `tenant_id` | `UUID` | bəli | `—` | — |  |
| `occurred_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `actor_id` | `UUID` | bəli | `—` | `employees(id)` |  |
| `actor_role` | `TEXT` | bəli | `—` | — |  |
| `action` | `TEXT` | XEYR | `—` | — |  |
| `entity_type` | `TEXT` | XEYR | `—` | — |  |
| `entity_id` | `UUID` | bəli | `—` | — |  |
| `before_state` | `JSONB` | bəli | `—` | — |  |
| `after_state` | `JSONB` | bəli | `—` | — |  |
| `reason` | `TEXT` | bəli | `—` | — |  |
| `correlation_id` | `UUID` | bəli | `—` | — |  |
| `ip_address` | `INET` | bəli | `—` | — |  |
| `machine_name` | `TEXT` | bəli | `—` | — |  |
| `app_version` | `TEXT` | bəli | `—` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |

**İndekslər:**

- `idx_audit_actor` (actor_id, occurred_at DESC) — `database\schema.sql:1275`
- `idx_audit_correlation` (correlation_id) WHERE correlation_id IS NOT NULL — `database\schema.sql:1276`
- `idx_audit_entity` (entity_type, entity_id) — `database\schema.sql:1274`
- `idx_audit_tenant_time` (tenant_id, occurred_at DESC) — `database\schema.sql:1273`

**Trigger-lər:**

- `trg_audit_logs_append_only` — BEFORE UPDATE OR DELETE → `enforce_append_only()` — `database\schema.sql:3053`

### `auth_sessions`

*Mənbə:* `database\schema.sql:1543`

**Təyinat (`COMMENT ON TABLE`):** Sessiya müddətləri (tövsiyə): ADMIN_PANEL — 30 dəq. hərəkətsizlik / 8 saat mütləq; CAMERA_DASHBOARD — 12 saat mütləq (bir növbə), hərəkətsizlik yoxlaması YOX (operator ekrana baxır, klikləmir); KIOSK — sessiya yoxdur, hər əməliyyat üçün PIN. Dəyərlər system_limits-dən oxunur (Faza 2).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `user_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `token_hash` | `TEXT` | XEYR | `—` | — |  |
| `context` | `TEXT` | XEYR | `—` | — |  |
| `issued_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `expires_at` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `last_seen_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `absolute_expiry` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `revoked_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `revoked_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `revocation_reason` | `TEXT` | bəli | `—` | — |  |
| `machine_name` | `TEXT` | bəli | `—` | — |  |
| `ip_address` | `INET` | bəli | `—` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_session_expiry CHECK (expires_at <= absolute_expiry)`

**İndekslər:**

- `idx_sessions_active` (user_id, expires_at DESC) WHERE revoked_at IS NULL — `database\schema.sql:1564`
- `idx_sessions_cleanup` (absolute_expiry) — `database\schema.sql:1567`

### `backup_records`

*Mənbə:* `database\schema.sql:1519`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **14** istinad.
- SQL əməliyyatları: `FROM` ×2, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\application\use_cases\backup_access.py` (4), `src\infrastructure\backup\service.py` (3), `src\infrastructure\persistence\platform_repositories.py` (3), `src\presentation\controllers\backup_admin.py` (2)
- Nümunə istifadə:
  - `src\application\use_cases\backup_access.py:67` — `"""Yaradılmış nüsxələrin siyahısı (backup_records)."""`
  - `src\application\use_cases\backup_access.py:155` — `entity_type="backup_records",`
  - `src\application\use_cases\backup_access.py:185` — `entity_type="backup_records",`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `backup_type` | `TEXT` | XEYR | `—` | — |  |
| `storage_ref` | `TEXT` | XEYR | `—` | — |  |
| `size_bytes` | `BIGINT` | bəli | `—` | — |  |
| `checksum` | `TEXT` | XEYR | `—` | — |  |
| `retention_until` | `DATE` | XEYR | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `restored_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `restored_by` | `UUID` | bəli | `—` | `employees(id)` |  |

**İndekslər:**

- `idx_backups_tenant` (tenant_id, created_at DESC) — `database\schema.sql:1532`

### `break_glass_events`

*Mənbə:* `database\migrations\vendor\004_break_glass_events.sql:45`

**Təyinat (`COMMENT ON TABLE`):** Müştəri quraşdırmasında fövqəladə (break-glass) Root səlahiyyətinin hər istifadəsi (v2backlog.md Faza 5.4). PII YOXDUR — yalnız UUID-lər. APPEND-ONLY.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | — |  |
| `grant_id` | `UUID` | XEYR | `—` | — |  |
| `requested_by` | `UUID` | XEYR | `—` | — |  |
| `approved_by` | `UUID` | bəli | `—` | — |  |
| `status` | `TEXT` | XEYR | `—` | — |  |
| `reason` | `TEXT` | XEYR | `—` | — |  |
| `requested_at` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `expires_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `received_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**İndekslər:**

- `idx_vendor_break_glass_tenant` (tenant_id, received_at DESC) — `database\migrations\vendor\004_break_glass_events.sql:71`

**RLS siyasətləri:**

- `vendor_only` — ALL, rol: `kompasos_vendor`
  - `FOR ALL TO kompasos_vendor USING (TRUE) WITH CHECK (TRUE)`
  - mənbə: `database\migrations\vendor\004_break_glass_events.sql:84`

### `break_glass_grants`

*Mənbə:* `database\migrations\099_shift_handoff_and_break_glass.sql:184`

**Təyinat (`COMMENT ON TABLE`):** Faza 5.4 (v2backlog.md): fövqəladə Root-səviyyəli müvəqqəti səlahiyyətin HƏR istifadəsi. Sətir heç vaxt silinmir və heç vaxt yenidən istifadə edilmir — bitmiş səlahiyyət üçün YENİ sorğu tələb olunur (migrations/099).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `requested_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `approved_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `reason` | `TEXT` | XEYR | `—` | — |  |
| `status` | `TEXT` | XEYR | `'PENDING_APPROVAL'` | — |  |
| `requested_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `approval_expires_at` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `approved_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `expires_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `revoked_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `revoked_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `vendor_synced_at` | `TIMESTAMPTZ` | bəli | `—` | — | Mərkəzi vendor bazasına yazılma anı. NULL = hələ göndərilməyib (offline ola bilər). Göndərmənin uğursuzluğu fövqəladə girişi BLOKLAMIR — məhz fövqəladə halda mərkəzi bazanın əlçatmazlığı sistemi işləməz edərdi. |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_break_glass_approval CHECK ((status = 'PENDING_APPROVAL' AND approved_by IS NULL AND approved_at IS NULL AND expires_at IS NULL) OR (status = 'REJECTED' AND approved_by IS NOT NULL AND expires_at IS NULL) OR (status IN ('ACTIVE', 'EXPIRED', 'REVOKED') AND approved_by IS NOT NULL AND approved_at IS NOT NULL AND expires_at IS NOT NULL))`
- `CONSTRAINT chk_break_glass_not_self CHECK (approved_by IS NULL OR approved_by <> requested_by)`

**İndekslər:**

- `idx_break_glass_active` (tenant_id, requested_by, expires_at DESC) WHERE status = 'ACTIVE' — `database\migrations\099_shift_handoff_and_break_glass.sql:249`
- `idx_break_glass_pending` (tenant_id, approval_expires_at) WHERE status = 'PENDING_APPROVAL' — `database\migrations\099_shift_handoff_and_break_glass.sql:253`
- `idx_break_glass_requested_at` (tenant_id, requested_at DESC) — `database\migrations\099_shift_handoff_and_break_glass.sql:258`
- `idx_break_glass_vendor_pending` (tenant_id, requested_at) WHERE vendor_synced_at IS NULL — `database\migrations\099_shift_handoff_and_break_glass.sql:262`

**Trigger-lər:**

- `trg_server_created_at_break_glass` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\099_shift_handoff_and_break_glass.sql:267`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\099_shift_handoff_and_break_glass.sql:243`

### `break_glass_trustees`

*Mənbə:* `database\migrations\099_shift_handoff_and_break_glass.sql:138`

**Təyinat (`COMMENT ON TABLE`):** Faza 5.4 (v2backlog.md): Root ƏVVƏLCƏDƏN təyin etdiyi ehtiyat-adminlər reyestri. Böhran anında bu siyahıya əlavə etmək MÜMKÜN DEYİL (tətbiq qatı can_manage_break_glass tələb edir, o isə YALNIZ Root-dadır) — break-glass-ın bütün təhlükəsizliyi «əvvəlcədən təyin» şərtindədir (migrations/099).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `designated_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `designated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `revoked_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `revoked_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_trustee_revocation CHECK ((is_active AND revoked_at IS NULL) OR (NOT is_active AND revoked_at IS NOT NULL))`

**İndekslər:**

- `UNIQUE uq_break_glass_trustee_active` (tenant_id, employee_id) WHERE is_active — `database\migrations\099_shift_handoff_and_break_glass.sql:164`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\099_shift_handoff_and_break_glass.sql:177`

### `bulk_import_log`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:778`

**Təyinat (`COMMENT ON TABLE`):** #29 — Toplu əməliyyatların audit jurnalı. Fiziki silmə QADAĞANDIR: 500 sətri bir kliklə dəyişən əməliyyatın izi, məhz o əməliyyatı edən tərəf üçün ən əlverişli silinəsi qeyddir (`REVOKE DELETE` aşağıdadır).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `import_type` | `TEXT` | XEYR | `—` | — | Əməliyyatın növü, BÖYÜK hərflərlə (məs. ISCI_IDXALI, NOVBE_IDXALI). Sərt siyahı yoxdur — növ etiketdir, davranışı idarə etmir. |
| `performed_by` | `UUID` | XEYR | `—` | `employees(id)` | Əməliyyatı icra edən şəxs (`can_perform_bulk_operations` sahibi). |
| `file_ref` | `TEXT` | bəli | `—` | — | Mənbə faylın istinadı. NULL = əməliyyat fayldan deyil, ekrandan seçimlə aparılıb — #29 hər iki yolu əhatə edir. |
| `row_count` | `INTEGER` | XEYR | `0` | — | Emal üçün götürülmüş ümumi sətir sayı. |
| `success_count` | `INTEGER` | XEYR | `0` | — | Uğurla tətbiq edilən sətir sayı. |
| `error_count` | `INTEGER` | XEYR | `0` | — | Rədd edilən sətir sayı. Sıfırdan böyükdürsə `error_summary` MƏCBURİDİR. |
| `error_summary` | `TEXT` | bəli | `—` | — | Uğursuzluğun qısa izahı (hansı sətir, hansı səbəb). Səbəbsiz uğursuzluq növbəti idxalda eynilə təkrarlanardı. |
| `performed_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Əməliyyatın başlama anı (tz-aware). Spesifikasiyadakı vaxt sütunu budur; ayrıca yaradılma sütunu saxlanılmır — sətir məhz bu anda yaranır. |
| `finished_at` | `TIMESTAMPTZ` | bəli | `—` | — | Bitmə anı. NULL = əməliyyat yarımçıq qalıb (proses çöküb) — bu vəziyyət GÖRÜNƏN saxlanılır, sükutla "uğurlu" sayılmır. |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_bulk_import_counts CHECK (success_count + error_count <= row_count)`
- `CONSTRAINT chk_bulk_import_error_detail CHECK (error_count = 0 OR (error_summary IS NOT NULL AND char_length(trim(error_summary)) > 0))`

**İndekslər:**

- `idx_bulk_import_log_recent` (tenant_id, performed_at DESC) — `database\migrations\037_field_reports_and_hr_operations.sql:822`

### `camera_operator_store_assignment`

*Mənbə:* `database\schema.sql:520`

**Təyinat (`COMMENT ON TABLE`):** DEFOLT-TƏHLÜKƏSİZ (fail-safe): sətir yoxdursa operator HEÇ BİR mağaza/işçi görmür. Defolt "hər şeyi göstər" DEYİL (bölmə 4).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `operator_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `assigned_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `assigned_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `PRIMARY KEY (operator_id, store_id)`

**İndekslər:**

- `idx_camera_assignment_store` (store_id) — `database\schema.sql:532`

### `campaign_periods`

*Mənbə:* `database\migrations\089_resilience_and_campaign_periods.sql:67`

**Təyinat (`COMMENT ON TABLE`):** Faza 6.4 (v2backlog.md): CEO/Root-un daxil etdiyi kampaniya tarix- aralığı — mövcud "tarixi-nümunə-təklifi" (`staffing_pattern_ suggestions`) bu tarixlərdə ƏLAVƏ ÇƏKİ tətbiq edir. Bu cədvəl İSTEHLAK OLUNUR, istehsal etmir (migrations/089).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `name` | `TEXT` | XEYR | `—` | — |  |
| `start_date` | `DATE` | XEYR | `—` | — |  |
| `end_date` | `DATE` | XEYR | `—` | — |  |
| `created_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_campaign_period_dates CHECK (end_date >= start_date)`

**İndekslər:**

- `idx_campaign_periods_range` (tenant_id, start_date, end_date) WHERE is_active — `database\migrations\089_resilience_and_campaign_periods.sql:96`

**Trigger-lər:**

- `trg_campaign_periods_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\089_resilience_and_campaign_periods.sql:107`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\089_resilience_and_campaign_periods.sql:102`

### `checklist_item_templates`

*Mənbə:* `database\migrations\088_hr_lifecycle_v2_tables.sql:230`

**Təyinat (`COMMENT ON TABLE`):** Faza 3.4 + 4.1 ORTAQ (v2backlog.md): Root-un ƏVVƏLCƏDƏN təyin etdiyi checklist bənd mətnləri. `owner_type`/`owner_key` HANSI domenin kataloquna aid olduğunu göstərir (`FIELD_REPORT` → `field_report_types. code`, `OFFBOARDING` → sabit sentinel). İnstansiya sətirləri (faktiki doldurulan checklist-lər) BURADAN OXUYUR, amma bu cədvələ FK ilə BAĞLANMIR — instansiya öz valideynindən (report/offboarding) asılıdır, şablon isə YALNIZ mətnin mənbəyidir (migrations/088).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `owner_type` | `TEXT` | XEYR | `—` | — |  |
| `owner_key` | `TEXT` | XEYR | `—` | — | FK QOYULA BİLMİR: `owner_type` dəyərinə görə fərqli kataloqa işarə edir (şərti FK PostgreSQL-də yoxdur) — `field_report_categories.route_to_ role`-dakı EYNİ məhdudiyyət (migrations/037). Mövcudluğu tətbiq qatı yoxlayır. |
| `position_no` | `SMALLINT` | XEYR | `—` | — |  |
| `item_text` | `TEXT` | XEYR | `—` | — |  |
| `is_blocking` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `photo_required` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `category` | `TEXT` | bəli | `—` | — | YALNIZ `owner_type = OFFBOARDING` üçün dolu — `employee_offboarding_ checklist_items.category` ilə EYNİ üç dəyər (parite qorunur, migrations/094). `owner_type = FIELD_REPORT` üçün MÜTLƏQ NULL: `field_report_checklist_items`-də kateqoriya konsepti yoxdur (bax fayl başlığı). _(əlavə: database\migratio |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, owner_type, owner_key, position_no)`

**Trigger-lər:**

- `trg_checklist_item_templates_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\088_hr_lifecycle_v2_tables.sql:279`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\088_hr_lifecycle_v2_tables.sql:274`

### `crash_reports`

*Mənbə:* `database\schema.sql:1482`

*Təkrar tərif:* `database\migrations\vendor\001_vendor_schema.sql:152`

**Təyinat (`COMMENT ON TABLE`):** Anonim çökmə hesabatları — PII YOXDUR. `tenant_ref` heşdir, birbaşa identifikator deyil.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `anonymous_tenant_ref` | `TEXT` | XEYR | `—` | — |  |
| `app_version` | `TEXT` | XEYR | `—` | — |  |
| `exception_type` | `TEXT` | XEYR | `—` | — |  |
| `stack_trace` | `TEXT` | XEYR | `—` | — |  |
| `fingerprint` | `TEXT` | XEYR | `—` | — |  |
| `os_version` | `TEXT` | bəli | `—` | — |  |
| `occurred_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**İndekslər:**

- `idx_crash_fingerprint` (fingerprint, occurred_at DESC) — `database\schema.sql:1493`
- `idx_vendor_crash_fingerprint` (fingerprint, occurred_at DESC) — `database\migrations\vendor\001_vendor_schema.sql:166`

**RLS siyasətləri:**

- `anyone_writes_crash_report` — INSERT
  - `FOR INSERT WITH CHECK (TRUE)`
  - mənbə: `database\migrations\006_license_supabase_only.sql:141`

### `daily_attendance_sheet_lines`

*Mənbə:* `database\schema.sql:689`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **7** istinad.
- SQL əməliyyatları: `JOIN` ×1, `DELETE FROM` ×1, `INSERT INTO` ×1, `FROM` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\workflow_repositories.py` (4), `src\infrastructure\persistence\benchmark_repository.py` (2), `src\domain\entities\attendance_sheet.py` (1)
- Nümunə istifadə:
  - `src\domain\entities\attendance_sheet.py:70` — `"""daily_attendance_sheet_lines.auto_status — avtomatik təyin olunan vəziyyət.`
  - `src\infrastructure\persistence\benchmark_repository.py:62` — `# Davamiyyət faizi — daily_attendance_sheet_lines.auto_status`
  - `src\infrastructure\persistence\benchmark_repository.py:73` — `JOIN daily_attendance_sheet_lines dal ON dal.sheet_id = das.id`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `sheet_id` | `UUID` | XEYR | `—` | `daily_attendance_sheets(id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `auto_status` | `TEXT` | XEYR | `—` | — |  |
| `planned_off` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `has_mismatch` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `manager_note` | `TEXT` | bəli | `—` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (sheet_id, employee_id)`

### `daily_attendance_sheets`

*Mənbə:* `database\schema.sql:665`

**Təyinat (`COMMENT ON TABLE`):** AVTOMATİK ÖN-DOLDURMA: tabel BOŞ başlamır — attendance_records-dan doldurulur. Store Manager yalnız NƏZƏRDƏN KEÇİRİR və təsdiqləyir (bölmə 4).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `sheet_date` | `DATE` | XEYR | `—` | — |  |
| `is_confirmed` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `confirmed_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `confirmed_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `manager_note` | `TEXT` | bəli | `—` | — |  |
| `mismatch_count` | `SMALLINT` | XEYR | `0` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (store_id, sheet_date)`

**Trigger-lər:**

- `trg_sheets_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:681`

### `daily_break_usage`

*Mənbə:* `database\migrations\045_break_parameters_and_daily_usage.sql:191`

**Təyinat (`COMMENT ON TABLE`):** İşçinin bir gün ərzində Nahar/Çay fasiləsini neçə dəfə başlatdığı (nahar.md). Sayğac YALNIZ STEP1-də artır və heç bir əməliyyatı BLOKLAMIR — ROOT say-həddi aşılanda işçi ekranında və HR panelində xəbərdarlıq göstərilir, axın davam edir (mövcud aylıq-limit naxışı).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `usage_date` | `DATE` | XEYR | `—` | — | Fasilənin başladığı yerli gün. Gecə yarısını keçən fasilə BAŞLANĞIC gününə yazılır — hədd "gündə neçə dəfə BAŞLADI" sualına aiddir. |
| `break_type` | `TEXT` | XEYR | `—` | — | LUNCH (Nahar) / TEA (Çay) — `leave_types.break_kind` ilə eyni siyahı. |
| `count_used` | `INTEGER` | XEYR | `0` | — | Həmin gün başladılmış fasilə sayı. Yuxarı hədd QOYULMUR: hədd siyasətdir ve `system_limits`-dədir (LUNCH_BREAK_DAILY_COUNT / TEA_BREAK_DAILY_COUNT). |
| `last_used_at` | `TIMESTAMPTZ` | bəli | `—` | — | Sonuncu başlanğıcın tz-aware anı — "sonuncusu 14:30-da" göstəricisi üçün. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (employee_id, usage_date, break_type)`

**İndekslər:**

- `ix_daily_break_usage_tenant_date` (tenant_id, usage_date DESC) — `database\migrations\045_break_parameters_and_daily_usage.sql:228`

**Trigger-lər:**

- `trg_daily_break_usage_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\045_break_parameters_and_daily_usage.sql:232`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\045_break_parameters_and_daily_usage.sql:258`

### `db_migration_events`

*Mənbə:* `database\schema.sql:1285`

**Təyinat (`COMMENT ON TABLE`):** Cloud ↔ Private Server keçidi yalnız maintenance window rejimində, məcburi pre-flight checksum və avtomatik rollback ilə icra olunur (bölmə 2).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `initiated_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `source_target` | `TEXT` | XEYR | `—` | — |  |
| `destination_target` | `TEXT` | XEYR | `—` | — |  |
| `maintenance_window_start` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `maintenance_window_end` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `preflight_checksum` | `TEXT` | bəli | `—` | — |  |
| `postflight_checksum` | `TEXT` | bəli | `—` | — |  |
| `checksum_matched` | `BOOLEAN` | bəli | `—` | — |  |
| `pending_buffer_flushed` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `rolled_back` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `rollback_reason` | `TEXT` | bəli | `—` | — |  |
| `status` | `TEXT` | XEYR | `'IN_PROGRESS'` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

### `drive_connections`

*Mənbə:* `database\migrations\002_drive_evidence_storage.sql:45`

**Təyinat (`COMMENT ON TABLE`):** Tenant-ın öz Google Drive hesabı (developer-in paylaşılan Drive-ı DEYİL) — data mülkiyyəti və kvota müstəqilliyi üçün. Drive dolduqda admin yeni hesab qoşur, köhnəsi ARCHIVED olur və oradakı şəkillər OXUNMAĞA davam edir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `google_account_email` | `TEXT` | XEYR | `—` | — |  |
| `oauth_refresh_token` | `TEXT` | XEYR | `—` | — | AES-256-GCM ilə şifrələnmiş refresh token (AAD = drive_connection:<id>). Plaintext saxlamaq bütün cərimə arxivinə çıxış vermək demək olardı. |
| `root_folder_id` | `TEXT` | bəli | `—` | — |  |
| `status` | `drive_connection_status` | XEYR | `'ACTIVE'` | — |  |
| `quota_used_bytes` | `BIGINT` | bəli | `—` | — |  |
| `quota_total_bytes` | `BIGINT` | bəli | `—` | — |  |
| `quota_checked_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `quota_warning_sent_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `connected_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `connected_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `archived_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `last_error` | `TEXT` | bəli | `—` | — | Son nasazlığın Azərbaycanca izahı. REVOKED vəziyyətində buraya «Google razılığı geri alınıb (invalid_grant)» yazılır — administrator ekranda «İcazə ləğv edilib» görəndə növbəti sualı «nə vaxt və niyə?» olur və cavab burada qalır. |
| `last_error_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_drive_email CHECK (google_account_email ~* '^[^@\s]+@[^@\s]+\.[^@\s]+$')`
- `CONSTRAINT chk_drive_quota CHECK (quota_used_bytes IS NULL OR quota_used_bytes >= 0)`
- `CONSTRAINT chk_drive_archived CHECK (status <> 'ARCHIVED' OR archived_at IS NOT NULL)`

**İndekslər:**

- `idx_drive_connections_tenant` (tenant_id, status) — `database\migrations\002_drive_evidence_storage.sql:85`
- `UNIQUE uq_drive_one_active_per_tenant` (tenant_id) WHERE status = 'ACTIVE' — `database\migrations\002_drive_evidence_storage.sql:82`

**Trigger-lər:**

- `trg_drive_connections_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\002_drive_evidence_storage.sql:89`

### `drive_folder_cache`

*Mənbə:* `database\migrations\002_drive_evidence_storage.sql:107`

**Təyinat (`COMMENT ON TABLE`):** AYLIQ ROTASİYA burada TƏBİİ şəkildə baş verir: qovluq adında {İl-Ay} olduğu üçün ay dəyişəndə axtarış açarı dəyişir, keşdə tapılmır və yeni qovluq lazy şəkildə yaradılır. Ayrıca "arxivləmə" əməliyyatı LAZIM DEYİL.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `drive_connection_id` | `UUID` | XEYR | `—` | `drive_connections(id)` |  |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `year_month` | `TEXT` | XEYR | `—` | — |  |
| `drive_folder_id` | `TEXT` | XEYR | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_folder_year_month CHECK (year_month ~ '^\d{4}-(0[1-9]|1[0-2])$')`
- `UNIQUE (drive_connection_id, store_id, year_month)`

**İndekslər:**

- `idx_drive_folder_cache_lookup` (drive_connection_id, store_id, year_month) — `database\migrations\002_drive_evidence_storage.sql:123`

### `employee_behavior_baseline`

*Mənbə:* `database\migrations\018_pos_policy_and_exception_engine.sql:161`

**Təyinat (`COMMENT ON TABLE`):** #8 — İşçinin ADƏTİ davranışı (orta check-in vaxtı və yayılması). Törəmə məlumatdır: `attendance_records`-dan yenidən hesablana bilər, ona görə ehtiyat nüsxə/bərpa üçün kritik deyil.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Baz xətti aid olan işçi (işçi başına BİR sətir). |
| `avg_checkin_minutes` | `NUMERIC(6,` | XEYR | `—` | — | Orta check-in vaxtı — MAĞAZANIN yerli gecəyarısından keçən dəqiqə (məs. 08:30 → 510.00). `TIME` deyil, çünki statistik hesablama tələb olunur. |
| `stddev_minutes` | `NUMERIC(6,` | XEYR | `0` | — | Standart kənarlaşma (dəqiqə). Spesifikasiyadakı "variance" bunun kvadratıdır; kənarlaşma saxlanılır ki, ortanın vahidi ilə müqayisə oluna bilsin. |
| `sample_size` | `INTEGER` | XEYR | `0` | — | Baz xəttinin neçə günlük müşahidədən çıxdığı. Az nümunədə anomaliya elan edilməməlidir — həddi Faza 5-də `system_limits`-dən oxunur. |
| `last_calculated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu hesablama anı (tz-aware). Köhnə baz xətti yanlış siqnal verir. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı — trigger doldurur. |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, employee_id)`

**İndekslər:**

- `idx_behavior_baseline_stale` (tenant_id, last_calculated_at) — `database\migrations\018_pos_policy_and_exception_engine.sql:197`

**Trigger-lər:**

- `trg_behavior_baseline_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\018_pos_policy_and_exception_engine.sql:193`

### `employee_documents`

*Mənbə:* `database\migrations\020_hr_lifecycle_tables.sql:49`

**Təyinat (`COMMENT ON TABLE`):** #17 — İşçi sənədləri və müqavilələri. Fiziki silmə YOXDUR: müddəti bitmiş sənəd keçmiş növbə təyinatının NİYƏ icazəli olduğunu sübut edir. Fayl özü mövcud Google Drive kanalındadır (migrations/002) — yeni saxlama kanalı açılmır.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Sənədin aid olduğu işçi. |
| `doc_type` | `TEXT` | XEYR | `—` | — | Sənəd növü, BÖYÜK hərflərlə (məs. MUQAVILE, SANITAR_KITABCA). Sərt siyahı YOXDUR — davranışı `is_blocking` müəyyən edir, ad yalnız etiketdir. |
| `file_ref` | `TEXT` | bəli | `—` | — | Drive fayl açarı (`StorageReference`). NULL = skan hələ yüklənməyib, lakin sənədin mövcudluğu və bitmə tarixi izlənir. |
| `expiry_date` | `DATE` | bəli | `—` | — | Bitmə tarixi. NULL = müddətsiz sənəd — xəbərdarlıq mexanizmindən kənardır. |
| `is_blocking` | `BOOLEAN` | XEYR | `FALSE` | — | TRUE = sənəd bitibsə Shift Matrix təyinetməsi XƏBƏRDARLIĞA salınır (Faza 7). Təyinetməni SƏRT bloklamır — qərar admindədir, sistem yalnız xəbərdarlıq edir. |
| `uploaded_by` | `UUID` | bəli | `—` | `employees(id)` | Qeydi sistemə salan şəxs. |
| `doc_number` | `TEXT` | bəli | `—` | — | Sənəd nömrəsi/seriyası — köhnə və yenilənmiş nüsxəni ayırmaq üçün. |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — | Soft delete: FALSE = qeyd səhv salınıb və ya ləğv edilib. Sətir SİLİNMİR. |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — | Söndürülmə anı (tz-aware). |
| `deactivated_by` | `UUID` | bəli | `—` | `employees(id)` | Söndürən şəxs. |
| `deactivation_reason` | `TEXT` | bəli | `—` | — | Söndürmənin səbəbi — sənəd qeydinin yoxa çıxması izah tələb edir. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_employee_document_deactivation CHECK (is_active OR deactivated_at IS NOT NULL)`

**İndekslər:**

- `idx_employee_documents_blocking` (employee_id, expiry_date) WHERE is_active AND is_blocking — `database\migrations\020_hr_lifecycle_tables.sql:105`
- `idx_employee_documents_expiring` (tenant_id, expiry_date) WHERE is_active AND expiry_date IS NOT NULL — `database\migrations\020_hr_lifecycle_tables.sql:110`

**Trigger-lər:**

- `trg_employee_documents_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\020_hr_lifecycle_tables.sql:94`

### `employee_offboarding_checklist_items`

*Mənbə:* `database\migrations\088_hr_lifecycle_v2_tables.sql:347`

**Təyinat (`COMMENT ON TABLE`):** Faza 3.4 (v2backlog.md): offboarding checklist bəndinin İNSTANSİYASI — mətn `checklist_item_templates`-dən köçürülür (yaradılış anında), sonrakı redaktə şablonu GERİYƏ TƏSİR ETMİR (`field_report_checklist_ items` ilə eyni prinsip: keçmiş sətir "o an nə yazılmışdı"-nın sübutudur) (migrations/088).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `checklist_id` | `UUID` | XEYR | `—` | — |  |
| `position_no` | `SMALLINT` | XEYR | `—` | — |  |
| `category` | `TEXT` | XEYR | `—` | — |  |
| `item_text` | `TEXT` | XEYR | `—` | — |  |
| `passed` | `BOOLEAN` | bəli | `—` | — |  |
| `notes` | `TEXT` | bəli | `—` | — |  |
| `is_blocking` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (checklist_id, position_no)`
- `FOREIGN KEY (tenant_id, checklist_id) REFERENCES employee_offboarding_checklists (tenant_id, id) ON DELETE CASCADE`

**Trigger-lər:**

- `trg_offboarding_items_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\088_hr_lifecycle_v2_tables.sql:389`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\088_hr_lifecycle_v2_tables.sql:384`

### `employee_offboarding_checklists`

*Mənbə:* `database\migrations\088_hr_lifecycle_v2_tables.sql:286`

**Təyinat (`COMMENT ON TABLE`):** Faza 3.4 (v2backlog.md): struktur offboarding checklist-i — mövcud "deaktiv et" əməliyyatına ƏLAVƏ, `field_reports`-un GENİŞLƏNMƏSİ DEYİL (bax fayl başlığı: o, MAĞAZA-mərkəzlidir, bu İŞÇİ-mərkəzlidir). Bəndlər `checklist_item_templates`-dən (`owner_type = OFFBOARDING`) köçürülür (migrations/088).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `status` | `TEXT` | XEYR | `'IN_PROGRESS'` | — |  |
| `initiated_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `completed_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `completed_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, id)`
- `CONSTRAINT chk_offboarding_completion CHECK (status <> 'COMPLETED' OR (completed_at IS NOT NULL AND completed_by IS NOT NULL))`

**İndekslər:**

- `UNIQUE uq_offboarding_active_per_employee` (tenant_id, employee_id) WHERE status = 'IN_PROGRESS' — `database\migrations\088_hr_lifecycle_v2_tables.sql:324`

**Trigger-lər:**

- `trg_offboarding_checklists_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\088_hr_lifecycle_v2_tables.sql:335`
- `trg_server_created_at_offboarding` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\088_hr_lifecycle_v2_tables.sql:340`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\088_hr_lifecycle_v2_tables.sql:330`

### `employee_transfer_requests`

*Mənbə:* `database\migrations\088_hr_lifecycle_v2_tables.sql:160`

**Təyinat (`COMMENT ON TABLE`):** Faza 3.3 (v2backlog.md): filiallar-arası DAİMİ köçürmə sorğusu — təsdiqdən sonra `employees.store_id` yenilənir (tətbiq qatı), bu sətir isə tarixçə olaraq QALIR. `shift_swap_requests` ilə QARIŞDIRILMIR: o, BİR GÜNLÜK rejim dəyişikliyidir, bu isə struktur dəyişiklikdir (migrations/088).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `from_store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `to_store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `effective_date` | `DATE` | bəli | `—` | — | NULL = təsdiqlə DƏRHAL effektiv olur. Dolu dəyər = HR planlaşdırılmış keçid tarixini əvvəlcədən qeyd edir, icra isə həmin tarixdə (mövcud cron-pattern) baş verir. |
| `reason` | `TEXT` | XEYR | `—` | — |  |
| `status` | `employee_transfer_status` | XEYR | `'PENDING_APPROVAL'` | — |  |
| `requested_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `decided_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `decision_reason` | `TEXT` | bəli | `—` | — |  |
| `decided_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_transfer_different_store CHECK (from_store_id <> to_store_id)`
- `CONSTRAINT chk_transfer_decision CHECK ((status = 'PENDING_APPROVAL' AND decided_by IS NULL) OR (status <> 'PENDING_APPROVAL' AND decided_by IS NOT NULL))`

**İndekslər:**

- `idx_transfer_pending` (tenant_id, status) WHERE status = 'PENDING_APPROVAL' — `database\migrations\088_hr_lifecycle_v2_tables.sql:218`

**Trigger-lər:**

- `trg_server_created_at_transfer_requests` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\088_hr_lifecycle_v2_tables.sql:223`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\088_hr_lifecycle_v2_tables.sql:214`

### `employees`

*Mənbə:* `database\schema.sql:377`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **338** istinad.
- SQL əməliyyatları: `FROM` ×53, `JOIN` ×16, `UPDATE` ×9, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\presentation\composition.py` (36), `src\presentation\controllers\screen_data.py` (23), `src\presentation\app.py` (16), `src\infrastructure\persistence\repositories.py` (14)
- Nümunə istifadə:
  - `src\main.py:812` — `# deyil: prosedur tenant-ın employees cədvəlinə yazır və gündəlik`
  - `src\application\use_cases\attrition_risk.py:202` — `employees: EmployeeRepository,`
  - `src\application\use_cases\attrition_risk.py:210` — `self._employees = employees`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `store_id` | `UUID` | bəli | `—` | `stores(id)` |  |
| `position_id` | `UUID` | XEYR | `—` | `positions(id)` |  |
| `first_name` | `TEXT` | XEYR | `—` | — |  |
| `last_name` | `TEXT` | XEYR | `—` | — |  |
| `employee_code` | `TEXT` | bəli | `—` | — |  |
| `username` | `CITEXT` | bəli | `—` | — | Admin-tier giriş identifikatoru (bölmə 2). CITEXT — "Rashad" və "rashad" eyni hesabdır. Kiosk-yalnız işçilər üçün NULL ola bilər; admin-tier rollar üçün chk_employee_auth onu şifrə ilə birlikdə məcburi edir. |
| `password_hash` | `TEXT` | bəli | `—` | — |  |
| `must_change_password` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `password_changed_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `notification_email` | `CITEXT` | bəli | `—` | — | YALNIZ bildiriş üçün, autentifikasiyadan TAM ASILI DEYİL. İstifadəçi Ayarlar ekranından özü doldurur. Boşdursa kritik bildiriş yalnız tətbiq-daxili qalır — bu, gözlənilən davranışdır, xəta deyil (bölmə 7). |
| `pin_hash` | `TEXT` | bəli | `—` | — |  |
| `pepper_version` | `SMALLINT` | XEYR | `1` | — | Hash-in hansı pepper versiyası ilə yaradıldığı (SEC-005). Rotasiyadan sonra köhnə sətirlər köhnə pepper ilə yoxlanılır və uğurlu girişdən SONRA yeni pepper ilə yenidən yazılır (lazy migration) — kütləvi sıfırlama yoxdur. |
| `pin_failed_attempts` | `SMALLINT` | XEYR | `0` | — |  |
| `pin_locked_until` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `pin_last_reset_by` | `UUID` | bəli | `—` | — |  |
| `pin_last_reset_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `profile_photo_url` | `TEXT` | bəli | `—` | — |  |
| `date_of_birth` | `DATE` | bəli | `—` | — | HƏSSAS SAHƏ: yalnız `can_view_employee_reports` sahibi (öz profilindən başqa) görə bilər. Yoxlama TƏKCƏ UI-da deyil, sorğu qatında da aparılmalıdır — `EmployeeProfileAccessUseCase`. |
| `hire_date` | `DATE` | bəli | `—` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `one_c_seller_id` | `TEXT` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |
| `pepper_version` | `SMALLINT` | XEYR | `1` | — | Hash-in hansı pepper versiyası ilə yaradıldığı (SEC-005). Rotasiyadan sonra köhnə sətirlər köhnə pepper ilə yoxlanılır və uğurlu girişdən SONRA yeni pepper ilə yenidən yazılır (lazy migration) — kütləvi sıfırlama yoxdur. _(əlavə: database\schema.sql:456)_ |
| `username` | `CITEXT` | bəli | `—` | — | Admin-tier giriş identifikatoru (bölmə 2). CITEXT — "Rashad" və "rashad" eyni hesabdır. Kiosk-yalnız işçilər üçün NULL ola bilər; admin-tier rollar üçün chk_employee_auth onu şifrə ilə birlikdə məcburi edir. _(əlavə: database\migrations\001_username_auth.sql:39)_ |
| `notification_email` | `CITEXT` | bəli | `—` | — | YALNIZ bildiriş üçün, autentifikasiyadan TAM ASILI DEYİL. İstifadəçi Ayarlar ekranından özü doldurur. Boşdursa kritik bildiriş yalnız tətbiq-daxili qalır — bu, gözlənilən davranışdır, xəta deyil (bölmə 7). _(əlavə: database\migrations\001_username_auth.sql:66)_ |
| `date_of_birth` | `DATE` | bəli | `—` | — | HƏSSAS SAHƏ: yalnız `can_view_employee_reports` sahibi (öz profilindən başqa) görə bilər. Yoxlama TƏKCƏ UI-da deyil, sorğu qatında da aparılmalıdır — `EmployeeProfileAccessUseCase`. _(əlavə: database\migrations\003_fine_review_and_profile.sql:266)_ |
| `face_embedding` | `TEXT` | bəli | `—` | — | ŞİFRƏLƏNMİŞ üz vektoru (istinad embedding). AÇIQ MƏTN DEYİL — tətbiq qatı onu `infrastructure/security/encryption.py` ilə (AES-256-GCM, köhnə Fernet token-ləri ilə uyğun) şifrələyir və bazaya yalnız token yazılır. FOTO SAXLANMIR: bu sütun kadr deyil, vektordur və vektordan şəkil bərpa edilə bilmir.  |
| `face_enrolled_at` | `TIMESTAMPTZ` | bəli | `—` | — | Cari istinad vektorunun qeydiyyat anı (tz-aware). Bənd 13-ün «üz- qeydiyyatı köhnəlib» xəbərdarlığı MƏHZ bu tarixdən hesablanır (`FACE_REENROLLMENT_REMINDER_MONTHS`). Xəbərdarlıq BLOKLAMIR — insan üzü zamanla dəyişir (saqqal, eynək, yaş) və bu, admin üçün tövsiyədir. _(əlavə: database\migrations\047 |
| `face_mismatch_attempts` | `SMALLINT` | XEYR | `0` | — | Ardıcıl MISMATCH sayğacı — PIN sayğacından (`pin_failed_attempts`) TAM AYRIDIR (bənd 3). `NO_FACE_DETECTED` bu sayğaca DAXİL EDİLMİR: kameranın üzü görməməsi texniki nasazlıqdır, aldatma siqnalı deyil. Uğurlu doğrulamada sıfırlanır. Hədd `FACE_MISMATCH_LOCKOUT_THRESHOLD`-dadır. _(əlavə: database\mig |
| `face_locked_until` | `TIMESTAMPTZ` | bəli | `—` | — | Üz-uyğunsuzluğuna görə kilid bitmə anı (tz-aware). Kilidin MÜDDƏTİ yeni parametr DEYİL — mövcud `PIN_LOCKOUT_MINUTES` işlədilir, çünki bənd 4 lockout MEXANİZMİNİN təkrar yazılmasını qadağan edir; yalnız SAYĞAC və HƏDD ayrıdır. `pin_locked_until` ilə eyni anda dolu ola bilər — ikisi müstəqil qapıdır  |
| `scheduled_deactivation_date` | `DATE` | bəli | `—` | — | Faza 3.1 (v2backlog.md): mövsümi/müvəqqəti işçi üçün istəyə-bağlı planlaşdırılmış deaktivasiya tarixi. NULL = müddətsiz. Gecəlik cron (mövcud `scheduled_job_runs` naxışı) bu tarixi keçmiş AKTİV işçiləri tapıb deaktiv edir və HR-ə bildiriş göndərir — sxem YALNIZ niyyəti saxlayır, icra tətbiq qatındad |
| `data_anonymized_at` | `TIMESTAMPTZ` | bəli | `—` | — | Faza 3.2 (v2backlog.md): retensiya müddəti (ROOT PARAMETRİ, `system_limits`) keçmiş DEAKTİV işçinin PII sahələri (ad, telefon və s.) anonimləşdirildiyi AN. NULL = hələ anonimləşdirilməyib. Marker BU sətirdədir, `fines`/`attendance_records`-da DEYİL: FK-lar saxlanılır, aqreqat statistika (say, məbləğ |
| `referred_by_employee_id` | `UUID` | bəli | `—` | `employees(id)` | Faza 3.5 (v2backlog.md): işçi yaradılarkən "kim tövsiyə etdi" sahəsi. ON DELETE SET NULL — tövsiyə edən sonradan deaktiv/silinsə (praktikada soft delete) belə, tövsiyə edilən işçinin sətri YETİM QALMAMALIDIR. Bonus-xal mövcud `points_ledger`-ə YENİ mənbə kimi yazılır (ROOT PARAMETRİ məbləğ, `system_ |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, employee_code)`
- `CONSTRAINT chk_employee_username CHECK (username IS NULL OR username ~* '^[a-z0-9][a-z0-9._-]{2,31}$')`
- `CONSTRAINT chk_employee_notification_email CHECK (notification_email IS NULL OR notification_email ~* '^[^@\s]+@[^@\s]+\.[^@\s]+$')`
- `CONSTRAINT chk_employee_auth CHECK (pin_hash IS NOT NULL OR (username IS NOT NULL AND password_hash IS NOT NULL))`

**İndekslər:**

- `idx_employees_1c` (one_c_seller_id) WHERE one_c_seller_id IS NOT NULL — `database\schema.sql:451`
- `idx_employees_face_enrolled` (tenant_id, store_id, face_enrolled_at) WHERE face_embedding IS NOT NULL — `database\migrations\047_face_control_schema.sql:260`
- `idx_employees_position` (position_id) — `database\schema.sql:449`
- `idx_employees_store` (store_id) WHERE is_active — `database\schema.sql:448`
- `idx_employees_tenant` (tenant_id) WHERE is_active — `database\schema.sql:450`
- `UNIQUE uq_employees_tenant_username` (tenant_id, username) WHERE username IS NOT NULL — `database\schema.sql:441`
- `UNIQUE uq_employees_tenant_username` (tenant_id, username) WHERE username IS NOT NULL — `database\migrations\001_username_auth.sql:126`

**Trigger-lər:**

- `trg_employees_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:445`
- `trg_server_employee_deactivated_at` — BEFORE UPDATE → `enforce_server_employee_deactivated_at()` — `database\migrations\096_employee_deactivated_at_trigger.sql:90`

### `erp_server_config_backups`

*Mənbə:* `database\schema.sql:1088`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **6** istinad.
- SQL əməliyyatları: `FROM` ×2, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\infrastructure\erp\servers.py` (5), `src\presentation\screens\group_d.py` (1)
- Nümunə istifadə:
  - `src\infrastructure\erp\servers.py:99` — `"""erp_server_config_backups sətri (məzmun DEŞİFRƏ EDİLMƏMİŞ)."""`
  - `src\infrastructure\erp\servers.py:109` — `"""erp_servers + erp_server_config_backups üzərində əməliyyatlar."""`
  - `src\infrastructure\erp\servers.py:441` — `FROM erp_server_config_backups`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `server_id` | `UUID` | XEYR | `—` | `erp_servers(id)` |  |
| `config_json_encrypted` | `TEXT` | XEYR | `—` | — |  |
| `backed_up_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `backed_up_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `was_verified` | `BOOLEAN` | XEYR | `TRUE` | — |  |

**İndekslər:**

- `idx_erp_backup_server` (server_id, backed_up_at DESC) — `database\schema.sql:1097`

### `erp_servers`

*Mənbə:* `database\schema.sql:1063`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **70** istinad.
- SQL əməliyyatları: `FROM` ×6, `UPDATE` ×5, `JOIN` ×2, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\domain\value_objects\erp.py` (10), `src\infrastructure\erp\servers.py` (10), `src\application\use_cases\erp_connection.py` (5), `src\presentation\app.py` (5)
- Nümunə istifadə:
  - `src\application\use_cases\erp_connection.py:187` — `entity_type="erp_servers",`
  - `src\application\use_cases\erp_connection.py:219` — `entity_type="erp_servers",`
  - `src\application\use_cases\erp_connection.py:253` — `entity_type="erp_servers",`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `server_name` | `TEXT` | XEYR | `—` | — |  |
| `host` | `TEXT` | XEYR | `—` | — | TİPƏ GÖRƏ oxunan ünvan sahəsi: HTTP-də şəbəkə ünvanı, COM-da 1C server adı (və ya fayl bazasının qovluğu), FILE_EXCHANGE-də mübadilə qovluğunun yolu. Sirr DEYİL və ekranda göstərilir — bax migrations/050 başlığı. |
| `port` | `INTEGER` | XEYR | `—` | — | Şəbəkə portu — YALNIZ HTTP tipində mənalıdır (1..65535). COM və FILE_EXCHANGE sətirlərində sentinel 0 saxlanılır və ekranda göstərilmir (`ErpServer.display_address`). Qayda `chk_erp_port_matches_connector_type` ilə MƏCBURİDİR: əks halda tip dəyişdirildikdə köhnə port sətirdə qalardı. |
| `username` | `TEXT` | XEYR | `—` | — |  |
| `password_encrypted` | `TEXT` | XEYR | `—` | — |  |
| `status` | `erp_server_status` | XEYR | `'INACTIVE'` | — |  |
| `last_successful_sync` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `last_error` | `TEXT` | bəli | `—` | — |  |
| `last_error_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `sync_interval_seconds` | `INTEGER` | XEYR | `300` | — |  |
| `created_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `infobase` | `TEXT` | XEYR | `''` | — | 1C publikasiya (infobase) adı — OData ünvanının tərkib hissəsi. Bağlantı Sihirbazındakı [Bağlantını Test Et] bunu doğrulayır. _(əlavə: database\migrations\004_erp_connector.sql:47)_ |
| `use_https` | `BOOLEAN` | XEYR | `FALSE` | — | _(əlavə: database\migrations\004_erp_connector.sql:47)_ |
| `document_mapping_json` | `JSONB` | bəli | `—` | — | _(əlavə: database\migrations\004_erp_connector.sql:47)_ |
| `sync_cursor_at` | `TIMESTAMPTZ` | bəli | `—` | — | _(əlavə: database\migrations\004_erp_connector.sql:67)_ |
| `sync_cursor_document_ids` | `TEXT[]` | XEYR | `'{}'` | — | Sərhəd saniyəsində artıq emal olunmuş sənəd ID-ləri. `>=` filtrinin qaçılmaz təkrarını süzür — bax migration başlığı. _(əlavə: database\migrations\004_erp_connector.sql:67)_ |
| `last_sync_started_at` | `TIMESTAMPTZ` | bəli | `—` | — | _(əlavə: database\migrations\004_erp_connector.sql:67)_ |
| `consecutive_failures` | `INTEGER` | XEYR | `0` | — | _(əlavə: database\migrations\004_erp_connector.sql:67)_ |
| `connector_type` | `TEXT` | XEYR | `'HTTP'` | — | 1C ilə əlaqənin ÜSULU (1c.md): HTTP (OData veb-servisi) / COM (V83.COMConnector, yalnız Windows) / FILE_EXCHANGE (şəbəkə qovluğundakı CSV/XML ixracı). Defolt HTTP — migrations/050-dən əvvəlki bütün sətirlər OData ilə qurulub. Domen qarşılığı: `ConnectorType`. _(əlavə: database\migrations\050_erp_plu |
| `connector_config_encrypted` | `TEXT` | bəli | `—` | — | Bağlantı növünə XAS parametrlərin JSON sənədi, BÜTÖV şəkildə AES-256-GCM ilə şifrələnmiş (AAD = "erp_server:<id>", `password_encrypted` ilə eyni naxış). Sözlükdə sirr ola bilər (COM parolu, fayl-paylaşımı kimlik məlumatı), ona görə açıq mətn QADAĞANDIR. NULL = tipə xas parametr yoxdur. _(əlavə: data |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, server_name)`

**İndekslər:**

- `idx_erp_servers_syncable` (tenant_id, status) WHERE status <> 'INACTIVE' — `database\migrations\004_erp_connector.sql:130`

**Trigger-lər:**

- `trg_erp_servers_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:1083`

### `exception_sources`

*Mənbə:* `database\migrations\018_pos_policy_and_exception_engine.sql:227`

**Təyinat (`COMMENT ON TABLE`):** #9 — İstisna Motorunun MƏNBƏ kataloqu. Yeni mənbə DDL-siz, sadə `INSERT` ilə əlavə olunur (ENUM/CHECK siyahısı qəsdən rədd edildi — hər ikisi miqrasiya tələb edərdi). `tenant_id IS NULL` = sistem mənbəyi.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `code` | `TEXT` | bəli | `—` | — | **PK** Mənbə kodu (BÖYÜK hərflərlə). Faza 3 qayda reyestri KODDA bu açarla bağlanır, ona görə QLOBAL unikaldır — iki tenant eyni kodu fərqli mənada işlətsəydi reyestr hansı qaydanı seçəcəyini bilməzdi. |
| `tenant_id` | `UUID` | bəli | `—` | `license_tenants(tenant_id)` | NULL = bütün tenant-lar üçün sistem mənbəyi (`positions` naxışı); dolu = yalnız həmin kirayəçinin mənbəyi. |
| `name_az` | `TEXT` | XEYR | `—` | — | İstisnalar ekranında görünən ad — Azərbaycanca (bölmə 9). Mətn BAZADADIR ki, ekran ikinci ad məkanı qurmasın (`menu.py` başlığındakı qüsur növü). |
| `description_az` | `TEXT` | bəli | `—` | — | Mənbənin nə aşkarladığının izahı — istisnaya baxan şəxs üçün kontekst. |
| `default_severity` | `TEXT` | XEYR | `'MEDIUM'` | — | Motor ciddiyyəti təyin etmədikdə istifadə olunan defolt. Kodda sabit YAZILMIR — dəyişikliyi Root buraxılışsız edə bilməlidir. |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — | Soft delete: FALSE = yeni istisna YARATMIR, mövcud sətirlər toxunulmaz qalır (Feature Toggle-ın retroaktiv olmaması qaydası ilə eyni məntiq). |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — | Söndürülmə anı (tz-aware). |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_exception_source_deactivation CHECK (is_active OR deactivated_at IS NOT NULL)`

**Trigger-lər:**

- `trg_exception_sources_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\018_pos_policy_and_exception_engine.sql:255`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id() OR tenant_id IS NULL) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\018_pos_policy_and_exception_engine.sql:435`

### `exceptions`

*Mənbə:* `database\migrations\018_pos_policy_and_exception_engine.sql:303`

**Təyinat (`COMMENT ON TABLE`):** #9 — Vahid İstisna Jurnalı. Bu partiyada yeganə mənbə `BEHAVIOR_ANOMALY` olsa da, motor çox-mənbəli dizayn edilib (kompasos11.md struktur qərarı B). #7 bura heç nə göndərmir — o, avtomatik aşkarlama etmir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `source` | `TEXT` | XEYR | `—` | `exception_sources(code)` | Mənbə kodu — `exception_sources` kataloquna FK. Sərt CHECK siyahısı QƏSDƏN işlədilmir: yeni mənbə DDL tələb etməməlidir. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | İstisnanın aid olduğu işçi. |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` | Hadisənin baş verdiyi mağaza — mağaza-əhatəli süzgəc üçün AYRICA saxlanılır; işçi sonradan başqa filiala keçsə, tarixi istisna öz filialında qalmalıdır. |
| `detail` | `TEXT` | XEYR | `—` | — | İnsan-oxunaqlı izah (Azərbaycanca) — ekranda göstərilən mətn. |
| `context_json` | `JSONB` | XEYR | `'{}'::jsonb` | — | Aşkarlamanın RƏQƏMLƏRİ (baz xətt, faktiki dəyər, kənarlaşma). Qara-qutu siqnal intizam qərarını əsaslandıra bilməz. |
| `severity` | `TEXT` | XEYR | `'MEDIUM'` | — | LOW/MEDIUM/HIGH/CRITICAL — sıralama və bildiriş həddini idarə edir. Siyahı SƏRTDİR, çünki yeni dəyər kod dəyişikliyi olmadan mənasızdır. |
| `status` | `TEXT` | XEYR | `'OPEN'` | — | OPEN → REVIEWED / DISMISSED. Sətir heç vaxt SİLİNMİR: rədd edilmiş istisna da "buna baxıldı və əsassız sayıldı" faktının sübutudur. |
| `dedupe_key` | `TEXT` | bəli | `—` | — | Təkrar-yaratma açarı (qayda+işçi+tarix). Planlaşdırılmış aşkarlama hər gün işləyir; açar olmadan eyni tapıntı hər icrada təzələnərdi. |
| `reviewed_by` | `UUID` | bəli | `—` | `employees(id)` | Qərarı verən şəxs (OPEN-dən çıxaran). |
| `reviewed_at` | `TIMESTAMPTZ` | bəli | `—` | — | Qərar anı (tz-aware). |
| `review_note` | `TEXT` | bəli | `—` | — | Qərarın əsası — "niyə rədd edildi?". |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Aşkarlanma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_exception_review CHECK (status = 'OPEN' OR (reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL))`

**İndekslər:**

- `idx_exceptions_employee` (employee_id, created_at DESC) — `database\migrations\018_pos_policy_and_exception_engine.sql:362`
- `idx_exceptions_open` (tenant_id, created_at DESC) WHERE status = 'OPEN' — `database\migrations\018_pos_policy_and_exception_engine.sql:359`
- `idx_exceptions_store` (store_id, created_at DESC) — `database\migrations\018_pos_policy_and_exception_engine.sql:365`
- `UNIQUE uq_exceptions_dedupe` (tenant_id, source, dedupe_key) WHERE dedupe_key IS NOT NULL — `database\migrations\018_pos_policy_and_exception_engine.sql:371`

**Trigger-lər:**

- `trg_exceptions_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\018_pos_policy_and_exception_engine.sql:355`

### `executive_digest_config`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:929`

**Təyinat (`COMMENT ON TABLE`):** #30 — Planlaşdırılmış icra xülasəsinin kirayəçi başına konfiqurasiyası: kimə, nə tezlikdə, hansı metriklər. Göndərmə mexanizmi mövcud planlayıcı ve bildiriş kanallarındadır — yeni kanal açılmır.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `recipient_role` | `TEXT` | XEYR | `—` | — | Alıcı rolun kodu (`positions.code`, BÖYÜK hərflərlə). Konkret işçi deyil, ROL saxlanılır: şəxs dəyişəndə xülasə avtomatik yeni vəzifə sahibinə gedir. FK yoxdur — `positions.code` yalnız kirayəçi daxilində unikaldır. |
| `frequency` | `TEXT` | XEYR | `—` | — | DAILY / WEEKLY / MONTHLY. Siyahı SƏRTDİR: hər dəyər planlayıcının iş açarına bağlıdır, kod dəstəyi olmayan tezlik heç vaxt göndərilməzdi. |
| `metrics_included` | `TEXT[]` | XEYR | `—` | — | Xülasəyə daxil edilən metrik açarları. Ən azı bir element MƏCBURİDİR — boş siyahı boş e-poçt deməkdir. |
| `last_sent_at` | `TIMESTAMPTZ` | bəli | `—` | — | Sonuncu göndərmə anı (tz-aware). NULL = heç vaxt göndərilməyib. Planlayıcı təkrar göndərmənin qarşısını məhz bu sütunla alır. |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — | Soft delete: FALSE = xülasə göndərilmir. Sətir SİLİNMİR ki, keçmiş göndərmələrin hansı ayarla edildiyi görünsün. |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — | Söndürülmə anı (tz-aware). |
| `created_by` | `UUID` | bəli | `—` | `employees(id)` | Konfiqurasiyanı yaradan şəxs. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, recipient_role, frequency)`
- `CONSTRAINT chk_executive_digest_deactivation CHECK (is_active OR deactivated_at IS NOT NULL)`

**İndekslər:**

- `idx_executive_digest_due` (tenant_id, frequency, last_sent_at) WHERE is_active — `database\migrations\037_field_reports_and_hr_operations.sql:976`

**Trigger-lər:**

- `trg_executive_digest_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\037_field_reports_and_hr_operations.sql:972`

### `export_manual_corrections`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:1013`

**Təyinat (`COMMENT ON TABLE`):** HR-yaxşılaşdırması D — export cədvəlinə edilən ƏL İLƏ düzəlişlərin dəyişməz audit izi. Sətir nə silinir, nə yenilənir: yenidən düzəliş YENİ sətirdir (`old_value` = əvvəlki `new_value`). Düzəlişin özü düzəldilə bilsəydi, "kim nəyi nəyə dəyişdi" izi geri yazıla bilərdi.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `export_type` | `TEXT` | XEYR | `—` | — | Hansı export düzəldilib (məs. DAVAMIYYET, BONUS_CERIME). Sərt siyahı yoxdur — yeni export növü miqrasiya tələb etməməlidir. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Düzəlişin aid olduğu işçi — sətir onun ödənişinə təsir edir. |
| `target_date` | `DATE` | XEYR | `—` | — | Düzəlişin aid olduğu təqvim günü. Ad spesifikasiyadan bir qədər fərqlidir, çünki qısa variant SQL-də tip adı ilə eyni yazılır. |
| `field` | `TEXT` | XEYR | `—` | — | Düzəldilən sahənin adı (export sütunu) — hansı rəqəmin dəyişdiyi. Faza 8-dən etibarən tətbiq qatının qəbul etdiyi açarlar: NORMA_GUN, FAKTIKI_GUN, OFF_DAY, ICAZESIZ_QAYIB (ədədi — export rəqəminə TƏTBİQ olunur) və QEYD (sərbəst mətn — Excel-in «Qeyd» sütununu doldurur, rəqəmə toxunmur). Siyahı sxemd |
| `old_value` | `TEXT` | bəli | `—` | — | Düzəlişdən ƏVVƏLKİ dəyər (mətn). NULL = sahə boş idi. |
| `new_value` | `TEXT` | bəli | `—` | — | Düzəlişdən SONRAKI dəyər (mətn). NULL = düzəliş dəyəri təmizləyir. Köhnə və yeni dəyərin eyni olması DB səviyyəsində bloklanır. |
| `reason` | `TEXT` | XEYR | `—` | — | Düzəlişin səbəbi — MƏCBURİ. Səbəbsiz düzəliş auditdə dəyərsizdir. DB-dəki minimum uzunluq yalnız absurd cavabı kəsən döşəmədir. |
| `corrected_by` | `UUID` | XEYR | `—` | `employees(id)` | Düzəlişi edən şəxs (`can_manage_export_corrections` sahibi). |
| `corrected_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Düzəliş anı (tz-aware). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_export_correction_changes CHECK (old_value IS DISTINCT FROM new_value)`

**İndekslər:**

- `idx_export_corrections_employee` (employee_id, target_date DESC) — `database\migrations\037_field_reports_and_hr_operations.sql:1058`
- `idx_export_corrections_lookup` (tenant_id, export_type, target_date) — `database\migrations\037_field_reports_and_hr_operations.sql:1055`

### `face_control_exemptions`

*Mənbə:* `database\migrations\047_face_control_schema.sql:537`

**Təyinat (`COMMENT ON TABLE`):** Face Control-dan PIN-only istisnası (facecontrol.md bənd 14) — tibbi/ fiziki səbəblə üz təsdiqindən azad edilən işçilər. YALNIZ Root/CEO təyin edə bilər (`can_manage_face_exemptions`, hardlock səviyyə 2). İstisna MÜVƏQQƏTİDİR: `expires_at` məcburidir və maksimum ömrü `FACE_EXEMPTION_MAX_DAYS` ilə məhdudlaşır. Kompensasiya edici nəzarət (istisnalı işçinin hər təsdiqinin MƏCBURİ dual-control axınına düşməsi) tətbiq qatındadır — bu cədvəl həmin qaydanın mənbəyidir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS `tenant_isolation` siyasətinin açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | İstisnadan yararlanan işçi. Eyni anda YALNIZ BİR aktiv sətir ola bilər (`ux_face_exemption_active`). |
| `granted_by` | `UUID` | XEYR | `—` | `employees(id)` | İstisnanı verən Root/CEO. `ON DELETE NO ACTION` — "kim icazə verdi?" sualı istisnadan uzun yaşayır və yetim qala bilməz. |
| `reason` | `TEXT` | XEYR | `—` | — | İstisnanın səbəbi (Azərbaycanca, ən azı 10 simvol). Boş/absurd səbəb qəbul edilmir: istisnanın özü bir aldatma yoluna çevrilə bilər və sənədləşməmiş boşluq müdafiə oluna bilməz. |
| `granted_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Təyinat anı (tz-aware). |
| `expires_at` | `TIMESTAMPTZ` | XEYR | `—` | — | İstisnanın avtomatik bitmə anı (tz-aware). MƏCBURİDİR — `NULL` icazə verilsəydi «müvəqqəti» istisna sükutla əbədi qalardı. Gecəlik iş bu tarixi keçmiş sətirləri `EXPIRED`-ə keçirir. |
| `status` | `TEXT` | XEYR | `'ACTIVE'` | — | ACTIVE → EXPIRED (avtomatik, vaxt keçib) / REVOKED (insan qərarı ilə ləğv). Sətir heç vaxt SİLİNMİR: "həmin gün bu işçi niyə üz təsdiqindən keçmirdi?" sualının yeganə struktur cavabıdır. |
| `revoked_by` | `UUID` | bəli | `—` | `employees(id)` | İstisnanı vaxtından əvvəl ləğv edən şəxs (yalnız `REVOKED` statusunda). |
| `revoked_at` | `TIMESTAMPTZ` | bəli | `—` | — | Ləğv anı (tz-aware). |
| `revoke_reason` | `TEXT` | bəli | `—` | — | Ləğvin əsası — "niyə vaxtından əvvəl bitirildi?". |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı — `set_updated_at()` trigger-i doldurur. |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_face_exemption_window CHECK (expires_at > granted_at)`
- `CONSTRAINT chk_face_exemption_revocation CHECK (status <> 'REVOKED' OR (revoked_by IS NOT NULL AND revoked_at IS NOT NULL))`

**İndekslər:**

- `idx_face_exemption_expiry` (tenant_id, expires_at) WHERE status = 'ACTIVE' — `database\migrations\047_face_control_schema.sql:589`
- `UNIQUE ux_face_exemption_active` (tenant_id, employee_id) WHERE status = 'ACTIVE' — `database\migrations\047_face_control_schema.sql:584`

**Trigger-lər:**

- `trg_exemption_requires_compensation` — BEFORE INSERT OR UPDATE → `enforce_exemption_requires_compensation()` — `database\migrations\051_face_exemption_compensation_lock.sql:184`
- `trg_face_exemptions_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\047_face_control_schema.sql:594`

### `face_control_store_scope`

*Mənbə:* `database\migrations\047_face_control_schema.sql:643`

**Təyinat (`COMMENT ON TABLE`):** Face Control-un AKTİV olduğu mağazalar (facecontrol.md bənd 15). AKTİV sətir YOXDURSA (defolt) modul qlobal Feature Toggle-a tabe olur — yəni bu cədvəl boş qalarsa indiki davranış heç cür dəyişmir. Qlobal toggle mexanizminə (`feature_toggles`) TOXUNULMUR; bu, onun üstündə yalnız DARALDICI süzgəcdir. Vergüllü `system_limits` siyahısı əvəzinə uşaq cədvəl seçildi (`announcement_targets` naxışı): mətn siyahısında səhv yazılmış ID Face Control-u həmin mağazada SÜKUTLA söndürərdi.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS `tenant_isolation` siyasətinin açarı. |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` | Face Control-un aktiv olduğu mağaza. Real `FOREIGN KEY` — silinmiş və ya başqa kirayəçiyə aid ID buraya düşə bilmir. |
| `added_by` | `UUID` | bəli | `—` | `employees(id)` | Mağazanı pilot əhatəsinə salan Root. İşçi qeydi silinsə `NULL` olur. |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — | Soft delete: FALSE = mağaza əhatədən ÇIXARILIB. Sətir SİLİNMİR — keçmiş kilid/uyğunsuzluq qeydlərinin hansı dövrdə yarandığını izah edir. |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — | Əhatədən çıxarılma anı (tz-aware). |
| `deactivated_by` | `UUID` | bəli | `—` | `employees(id)` | Mağazanı əhatədən çıxaran şəxs. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı — trigger doldurur. |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, store_id)`
- `CONSTRAINT chk_face_scope_deactivation CHECK (is_active OR deactivated_at IS NOT NULL)`

**Trigger-lər:**

- `trg_face_store_scope_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\047_face_control_schema.sql:674`

### `face_embedding_history`

*Mənbə:* `database\migrations\047_face_control_schema.sql:267`

**Təyinat (`COMMENT ON TABLE`):** Üz qeydiyyatının ARXİVİ (facecontrol.md bənd 2). Köhnə vektor yenidən-qeydiyyatda SİLİNMİR, `REPLACED` statusu ilə bura köçürülür — "bu işçinin üzü neçə dəfə və kim tərəfindən dəyişdirilib?" sualı aldatma axtarışının özüdür. Spesifikasiya bunu `employees` sütunu kimi yazır, lakin BİR sütun tarixçə saxlaya bilməz (ikinci dəyişiklik birincini üstündən yazardı) — ona görə AYRICA cədvəldir. Cədvəldə kadr/şəkil YOXDUR, yalnız şifrələnmiş vektor.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS `tenant_isolation` siyasətinin açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Arxivlənən qeydiyyatın sahibi olan işçi. |
| `face_embedding` | `TEXT` | bəli | `—` | — | Arxivlənən ŞİFRƏLƏNMİŞ vektor (açıq mətn DEYİL, foto DEYİL). `PURGED` statusunda `NULL`-dur: işçi deaktiv ediləndə (bənd 8) yalnız `employees.face_embedding` təmizlənsəydi, biometrik məlumat MƏHZ BURADA sağ qalar və silmə qaydası sükutla pozulardı. |
| `enrolled_at` | `TIMESTAMPTZ` | XEYR | `—` | — | Arxivlənən vektorun İLKİN qeydiyyat anı (tz-aware) — `employees. face_enrolled_at` dəyərinin köçürülmüş nüsxəsi. "Bu vektor nə qədər istifadədə qaldı?" sualının yeganə cavabı. |
| `archived_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Arxivə düşmə anı (tz-aware) — yenidən-qeydiyyat və ya təmizləmə anı. |
| `status` | `TEXT` | XEYR | `'REPLACED'` | — | REPLACED = yeni qeydiyyatla əvəzlənib (vektor saxlanılır); PURGED = işçi deaktiv edilib və vektor SİLİNİB (yalnız iz qalıb). Siyahı SƏRTDİR: hər iki dəyər fərqli DAVRANIŞ deməkdir, yeni dəyər kod dəyişikliyi olmadan mənasızdır (`exceptions.status` ilə eyni qərar). |
| `archived_by` | `UUID` | bəli | `—` | `employees(id)` | Yenidən-qeydiyyatı/təmizləməni aparan şəxs. İşçi qeydi silinsə `NULL` olur, arxiv sətri qalır. Tam mətn izi `audit_logs`-dadır. |
| `reason` | `TEXT` | bəli | `—` | — | Yenidən-qeydiyyatın səbəbi (məs. «eynək dəyişdi», «tanınma pisləşdi»). Səbəbsiz təkrar qeydiyyat auditdə müdafiə oluna bilməz. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sətrin yaradılma anı (tz-aware). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_face_history_purge CHECK ((status = 'PURGED') = (face_embedding IS NULL))`

**İndekslər:**

- `idx_face_history_employee` (employee_id, archived_at DESC) — `database\migrations\047_face_control_schema.sql:310`

### `face_verification_log`

*Mənbə:* `database\migrations\047_face_control_schema.sql:365`

**Təyinat (`COMMENT ON TABLE`):** Hər üz-doğrulama cəhdinin jurnalı (facecontrol.md bənd 9). Cədvəldə NƏ VEKTOR, NƏ KADR var — yalnız nəticə, bal və kontekst; əks halda hər cəhd ikinci bir biometrik nüsxə yaradar və deaktivasiyada silmə qaydası (bənd 8) mənasız olardı. Sətirlər `FACE_VERIFICATION_LOG_RETENTION_ MONTHS` müddətindən sonra gecəlik işlə TAM SİLİNİR (anonimləşdirmə lazım deyil — silinəcək həssas məzmun onsuz da yoxdur).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS `tenant_isolation` siyasətinin açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | PIN-i daxil edən (yəni doğrulanmaq İDDİASINDA olan) işçi. |
| `store_id` | `UUID` | bəli | `—` | `stores(id)` | Cəhdin baş verdiyi mağaza. AYRICA saxlanılır, çünki işçi sonradan başqa filiala keçə bilər — tarixi cəhd isə öz filialında qalmalıdır (`exceptions.store_id` ilə eyni qərar). |
| `occurred_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Doğrulamanın BAŞ VERDİYİ an (tz-aware, `Clock` portundan). |
| `result` | `TEXT` | XEYR | `—` | — | SUCCESS / NO_FACE_DETECTED / MISMATCH. İki uğursuzluq rejimi QƏSDƏN ayrılıb (bənd 3): NO_FACE_DETECTED texniki problemdir və heç bir sayğaca düşmür; MISMATCH isə ən güclü fırıldaqçılıq siqnalıdır və İLK DƏFƏDƏN dərhal bildiriş doğurur. |
| `trigger_context` | `TEXT` | XEYR | `—` | — | Üz təsdiqinin tətbiq nöqtəsi: LOGIN (kiosk girişi — PIN-dən dərhal sonra, ekran açılmazdan ƏVVƏL), STEP_A (səhər işə başlama), STEP_1 (icazə sorğusu), STEP_2 (qayıdış təsdiqi). |
| `matched_other_employee_id` | `UUID` | bəli | `—` | `employees(id)` | MISMATCH halında EYNİ MAĞAZANIN hansı işçisinə uyğun gəldiyi (bənd 3). Cross-check qəsdən mağaza ilə məhdudlaşır: bütün şəbəkə üzrə axtarış həm yavaş, həm də yalançı-müsbətə meyllidir. Uyğun tapılmasa `NULL`. |
| `lockout_triggered` | `BOOLEAN` | XEYR | `FALSE` | — | Bu cəhd MISMATCH sayğacını həddə çatdırıb kilidi işə saldımı (`FACE_MISMATCH_LOCKOUT_THRESHOLD`). Kilidin müddəti mövcud PIN mexanizmindən gəlir (`PIN_LOCKOUT_MINUTES`) — yeni mexanizm yazılmır. |
| `confidence_score` | `NUMERIC(5,` | bəli | `—` | — | Faktiki oxşarlıq FAİZİ (0–100) — nəticə binar deyil (bənd 12). NO_FACE_DETECTED halında `NULL` (müqayisə aparılmayıb). VAHİD QEYDİ: ROOT həddləri (`FACE_MATCH_TOLERANCE`, `FACE_LOW_CONFIDENCE_TOLERANCE`) kitabxananın öz vahidindədir — MƏSAFƏ (kiçik = oxşar). Faizə çevirmə yalnız İNSAN üçün, təqdimat |
| `is_low_confidence` | `BOOLEAN` | XEYR | `FALSE` | — | «Aşağı-etibarlı təsdiq» nişanı (bənd 12): əməliyyata icazə verilib, lakin bal tam-uyğunluq zolağının kənarındadır. Qərar HƏMİN ANDAKI hədd ilə verilir və saxlanılır — sonradan hesablansaydı, Root həddi dəyişəndə keçmiş qeydlərin nişanı da geriyə dönük dəyişərdi. |
| `liveness_action` | `TEXT` | bəli | `—` | — | Bu cəhddə TƏLƏB olunan təsadüfi liveness hərəkəti (bənd 6). Sərt CHECK yoxdur: aktiv siyahı `FACE_LIVENESS_ACTIONS` ROOT parametrindədir. Sütun randomlaşdırmanın həqiqətən işlədiyini auditdə yoxlamağa imkan verir. |
| `duration_ms` | `INTEGER` | bəli | `—` | — | Doğrulamanın davam etdiyi müddət (millisaniyə) — bənd 18 performans diaqnostikası üçün. `FACE_VERIFICATION_MAX_SECONDS` aşılarsa System Health Monitor-a xəbərdarlıq yazılır. Bu ölçmə HEÇ VAXT keyfiyyət parametrlərini zəiflətmək üçün istifadə edilmir — həll hardware/kod optimallaşdırmasıdır, təhlükəs |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sətrin bazaya düşdüyü an (tz-aware). Oflayn buferdə gözləyən cəhdlərdə `occurred_at`-dan gec olur — ona görə iki sütun birləşdirilmir. |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_face_log_no_face_has_no_score CHECK (result <> 'NO_FACE_DETECTED' OR confidence_score IS NULL)`
- `CONSTRAINT chk_face_log_match_only_on_mismatch CHECK (matched_other_employee_id IS NULL OR result = 'MISMATCH')`
- `CONSTRAINT chk_face_log_match_is_another_person CHECK (matched_other_employee_id IS NULL OR matched_other_employee_id <> employee_id)`
- `CONSTRAINT chk_face_log_low_confidence_only_on_success CHECK (NOT is_low_confidence OR result = 'SUCCESS')`
- `CONSTRAINT chk_face_log_lockout_only_on_mismatch CHECK (NOT lockout_triggered OR result = 'MISMATCH')`

**İndekslər:**

- `idx_face_verification_log_employee` (employee_id, occurred_at DESC) — `database\migrations\047_face_control_schema.sql:449`
- `idx_face_verification_log_mismatch` (tenant_id, occurred_at DESC) WHERE result = 'MISMATCH' — `database\migrations\047_face_control_schema.sql:454`
- `idx_face_verification_log_retention` (tenant_id, occurred_at) — `database\migrations\047_face_control_schema.sql:458`

### `feature_toggles`

*Mənbə:* `database\schema.sql:1228`

**Təyinat (`COMMENT ON TABLE`):** RETROAKTİV TƏSİR QAYDASI (bölmə 3): deaktivasiya YALNIZ yeni instansiyalara təsir edir — mövcud/tarixi qeydlər toxunulmaz qalır, silinmir, export-lardan yox olmur.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `module_key` | `TEXT` | XEYR | `—` | — |  |
| `is_enabled` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `is_structural` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `description_az` | `TEXT` | bəli | `—` | — |  |
| `changed_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `changed_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `disable_confirmation` | `TEXT` | bəli | `—` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `PRIMARY KEY (tenant_id, module_key)`

**Trigger-lər:**

- `trg_dual_control_compensation_lock` — BEFORE INSERT OR UPDATE → `enforce_face_exemption_compensation()` — `database\migrations\051_face_exemption_compensation_lock.sql:138`

### `field_report_categories`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:255`

**Təyinat (`COMMENT ON TABLE`):** #26+#27 — Sahə hesabatının kateqoriya kataloqu. Sərt CHECK siyahısı QƏSDƏN rədd edildi (`migrations/018` `exceptions.source` qərarı): yeni kateqoriya bir INSERT olmalıdır, miqrasiya yox.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `code` | `TEXT` | bəli | `—` | — | **PK** Kateqoriya kodu (BÖYÜK hərflərlə). Şablon prefiksi ilə yazılır (AUDIT_… / INCIDENT_…) ki, hesabat ixracında kod tək başına oxunaqlı olsun. |
| `report_type` | `TEXT` | XEYR | `—` | `field_report_types(code)` | Kateqoriyanın aid olduğu şablon. `field_reports` birləşmiş FK ilə buna bağlanır — insident kateqoriyası audit hesabatına yazıla bilmir. |
| `tenant_id` | `UUID` | bəli | `—` | `license_tenants(tenant_id)` | NULL = sistem kateqoriyası (hamı görür); dolu = kirayəçinin öz kateqoriyası. RLS açarı. |
| `name_az` | `TEXT` | XEYR | `—` | — | Formada görünən ad — Azərbaycanca (bölmə 9). |
| `description_az` | `TEXT` | bəli | `—` | — | Kateqoriyanın nəyi əhatə etdiyi — səhv kateqoriya seçimini azaldır. |
| `route_to_role` | `TEXT` | bəli | `—` | — | ROOT PARAMETRİ (#27): hesabat hansı rola marşrutlanır (`positions.code` dəyəri, BÖYÜK hərflərlə). NULL = marşrutlama yoxdur — audit kateqoriyaları belədir, çünki onların nəticəsi rola deyil, Tapşırıq Mühərrikinə gedir. FK yoxdur: `positions.code` yalnız kirayəçi daxilində unikaldır. |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — | Soft delete: FALSE = yeni hesabatda seçilmir; keçmiş hesabatlar toxunulmaz. |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — | Söndürülmə anı (tz-aware). |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (report_type, code)`
- `CONSTRAINT chk_field_report_category_deactivation CHECK (is_active OR deactivated_at IS NOT NULL)`

**İndekslər:**

- `idx_field_report_categories_type` (report_type) WHERE is_active — `database\migrations\037_field_reports_and_hr_operations.sql:302`

**Trigger-lər:**

- `trg_field_report_categories_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\037_field_reports_and_hr_operations.sql:297`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id() OR tenant_id IS NULL) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\037_field_reports_and_hr_operations.sql:1126`

### `field_report_checklist_items`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:489`

**Təyinat (`COMMENT ON TABLE`):** #26 — Mağaza auditi checklist bəndləri. Uğursuz BLOKLAYICI bənd mövcud Tapşırıq Mühərrikində düzəliş tapşırığı yaradır (Struktur Qərar B) — bu miqrasiya yeni tapşırıq sistemi QURMUR.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası. Valideyndən sürüşməsi birləşmiş FK ilə qadağandır. |
| `report_id` | `UUID` | XEYR | `—` | — | Bəndin aid olduğu sahə hesabatı. |
| `position_no` | `SMALLINT` | XEYR | `—` | — | Bəndin sırası (1-dən). Addım-addım naviqasiya sabit ardıcıllıq tələb edir; SQL sətir sırasına zəmanət vermir. |
| `item_text` | `TEXT` | XEYR | `—` | — | Yoxlanılan bəndin mətni (Azərbaycanca) — şablondan KÖÇÜRÜLÜR. Şablon sonradan dəyişsə də, keçmiş auditdə NƏYİN yoxlandığı dəyişməməlidir. |
| `passed` | `BOOLEAN` | bəli | `—` | — | TRUE = keçdi, FALSE = keçmədi, NULL = hələ yoxlanılmadı. Üç vəziyyət üçün ayrı sütun QƏSDƏN yaradılmadı — o, ziddiyyətli cütə imkan verərdi. |
| `is_blocking` | `BOOLEAN` | XEYR | `FALSE` | — | TRUE = bu bəndin uğursuzluğu avtomatik düzəliş tapşırığı yaradır (#26). |
| `photo_required` | `BOOLEAN` | XEYR | `FALSE` | — | TRUE = bənd üçün foto-sübut gözlənilir. DB MƏCBUR ETMİR: yükləmə asinxrondur, istinad sətirdən sonra gəlir — məcburiyyət oflayn terminalda checklist yazılmasını tam bloklayardı. |
| `photo_ref` | `TEXT` | bəli | `—` | — | Bəndə aid foto istinadı (`StorageReference`). NULL = hələ yüklənməyib və ya tələb olunmur. |
| `note` | `TEXT` | bəli | `—` | — | Bəndə aid qeyd — uğursuz bənddə yaranan tapşırığın mətninin mənbəyi. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (report_id, position_no)`
- `FOREIGN KEY (tenant_id, report_id) REFERENCES field_reports (tenant_id, id) ON DELETE CASCADE`

**İndekslər:**

- `idx_field_report_items_failed_blocking` (tenant_id, report_id) WHERE passed IS FALSE AND is_blocking — `database\migrations\037_field_reports_and_hr_operations.sql:543`

**Trigger-lər:**

- `trg_field_report_items_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\037_field_reports_and_hr_operations.sql:532`

### `field_report_types`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:177`

**Təyinat (`COMMENT ON TABLE`):** #26+#27 — Sahə hesabatının ŞABLON reyestri (STORE_AUDIT, INCIDENT). Vahid `field_reports` gövdəsi üzərində iki fərqli forma məhz bu kataloqla ayrılır (Struktur Qərar A). Yeni şablon DDL-siz, sadə INSERT ilə əlavə olunur.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `code` | `TEXT` | bəli | `—` | — | **PK** Şablon kodu (BÖYÜK hərflərlə, ən azı 3 simvol). Tətbiq qatı formanı bu açarla seçir, ona görə QLOBAL unikaldır. |
| `tenant_id` | `UUID` | bəli | `—` | `license_tenants(tenant_id)` | NULL = bütün kirayəçilər üçün sistem şablonu (`positions` naxışı); dolu = yalnız həmin kirayəçinin öz şablonu. RLS açarı. |
| `name_az` | `TEXT` | XEYR | `—` | — | Ekranda görünən ad — Azərbaycanca (bölmə 9). Mətn BAZADADIR ki, ekran ikinci ad məkanı qurmasın (`menu.py` başlığındakı qüsur növü). |
| `description_az` | `TEXT` | bəli | `—` | — | Şablonun nə üçün olduğunun izahı — formanı ilk dəfə açan üçün kontekst. |
| `requires_checklist` | `BOOLEAN` | XEYR | `FALSE` | — | TRUE = təqdimat checklist bəndləri olmadan tamamlana bilməz (#26). Davranış KODDA şablon adına görə yazılmır — fərq MƏLUMATDADIR. |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — | Soft delete: FALSE = yeni hesabat üçün seçilmir, mövcud sətirlər toxunulmaz qalır (Feature Toggle-ın retroaktiv olmaması qaydası ilə eyni məntiq). |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — | Söndürülmə anı (tz-aware). |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |
| `once_per_day` | `BOOLEAN` | XEYR | `FALSE` | — | Faza 4.1 (v2backlog.md): bu şablondan mağaza+gün başına YALNIZ BİR hesabat qəbul edilir. `requires_checklist` ilə EYNİ naxış — "if type == ... " kod-daxili şərti ƏVƏZ EDİR (migrations/097). _(əlavə: database\migrations\097_daily_checklist_and_self_correction.sql:89)_ |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_field_report_type_deactivation CHECK (is_active OR deactivated_at IS NOT NULL)`

**Trigger-lər:**

- `trg_field_report_types_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\037_field_reports_and_hr_operations.sql:210`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id() OR tenant_id IS NULL) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\037_field_reports_and_hr_operations.sql:1120`

### `field_reports`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:368`

**Təyinat (`COMMENT ON TABLE`):** #26+#27 — Sahə hesabatının VAHİD gövdəsi: mağaza auditi və insident bildirişi EYNİ axındır, yalnız şablonu fərqlidir (Struktur Qərar A). Mövcud `exceptions` ilə birləşdirilmədi: o, MAŞIN aşkarlamasıdır, bu isə İNSAN müşahidəsidir və Tapşırıq Mühərrikinə bağlanır.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `type` | `TEXT` | XEYR | `—` | `field_report_types(code)` | Şablon kodu — `field_report_types` kataloquna FK (STORE_AUDIT / INCIDENT). Sərt CHECK siyahısı QƏSDƏN işlədilmir: yeni şablon DDL tələb etməməlidir. |
| `category` | `TEXT` | XEYR | `—` | — | Kateqoriya kodu. `(type, category)` cütü kataloqa BİRLƏŞMİŞ FK ilə bağlıdır — yəni şablona aid olmayan kateqoriya yazıla bilmir. |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` | Hesabatın aid olduğu mağaza. Hesabat sübutdur, ona görə mağazanın FİZİKİ silinməsi bloklanır (soft delete normal yoldur). |
| `reported_by` | `UUID` | XEYR | `—` | `employees(id)` | Hesabatı yazan şəxs. `ON DELETE NO ACTION` — müəllifsiz sübut mənasızdır. |
| `detail` | `TEXT` | XEYR | `—` | — | İnsan-oxunaqlı təsvir (Azərbaycanca) — nə müşahidə edildi. |
| `photo_refs` | `TEXT[]` | XEYR | `'{}'::text[]` | — | Foto istinadları (`StorageReference` açarları). Fayl BAYTI burada deyil: yükləmə mövcud növbə + Drive kanalındadır, yeni saxlama kanalı açılmır. JSONB əvəzinə mətn massivi seçildi — element tipi struktur şəkildə zəmanətlidir (bax fayl başlığı). |
| `status` | `TEXT` | XEYR | `'SUBMITTED'` | — | SUBMITTED → IN_PROGRESS → RESOLVED / DISMISSED. Siyahı SƏRTDİR, çünki hər dəyər iş axınının addımıdır və kod dəstəyi tələb edir. |
| `resolved_by` | `UUID` | bəli | `—` | `employees(id)` | Hesabatı bağlayan şəxs. |
| `resolved_at` | `TIMESTAMPTZ` | bəli | `—` | — | Bağlanma anı (tz-aware). |
| `resolution_note` | `TEXT` | bəli | `—` | — | Bağlanmanın əsası — "nə edildi / niyə əsassız sayıldı". |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Təqdimat anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, id)`
- `FOREIGN KEY (type, category) REFERENCES field_report_categories (report_type, code) ON DELETE NO ACTION`
- `CONSTRAINT chk_field_report_resolution CHECK (status IN ('SUBMITTED', 'IN_PROGRESS') OR (resolved_by IS NOT NULL AND resolved_at IS NOT NULL))`

**İndekslər:**

- `idx_field_reports_open` (tenant_id, created_at DESC) WHERE status IN ('SUBMITTED', 'IN_PROGRESS') — `database\migrations\037_field_reports_and_hr_operations.sql:432`
- `idx_field_reports_store` (store_id, created_at DESC) — `database\migrations\037_field_reports_and_hr_operations.sql:436`
- `idx_field_reports_type_period` (tenant_id, type, created_at DESC) — `database\migrations\037_field_reports_and_hr_operations.sql:439`
- `UNIQUE uq_field_reports_once_per_day` (tenant_id, store_id, type, ((created_at AT TIME ZONE 'UTC') ::date)) WHERE type IN ('DAILY_OPEN', 'DAILY_CLOSE') — `database\migrations\097_daily_checklist_and_self_correction.sql:141`

**Trigger-lər:**

- `trg_field_reports_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\037_field_reports_and_hr_operations.sql:427`

### `fine_appeals`

*Mənbə:* `database\schema.sql:994`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **53** istinad.
- SQL əməliyyatları: `FROM` ×4, `UPDATE` ×1, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\application\use_cases\fine_management.py` (5), `src\infrastructure\persistence\workflow_repositories.py` (5), `src\presentation\controllers\screen_data.py` (5), `src\domain\entities\appeal.py` (4)
- Nümunə istifadə:
  - `src\application\use_cases\fine_management.py:599` — `entity_type="fine_appeals",`
  - `src\application\use_cases\fine_management.py:704` — `entity_type="fine_appeals",`
  - `src\application\use_cases\fine_management.py:780` — `entity_type="fine_appeals",`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `fine_id` | `UUID` | XEYR | `—` | `fines(id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `reason` | `TEXT` | XEYR | `—` | — |  |
| `status` | `appeal_status` | XEYR | `'PENDING'` | — |  |
| `decided_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `decision_note` | `TEXT` | bəli | `—` | — |  |
| `decided_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `new_amount` | `NUMERIC(10,` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |
| `document_ref` | `TEXT` | bəli | `—` | — | Etiraza əlavə edilən sənədin (həkim arayışı, sərəncam, ezamiyyət əmri) Drive istinadı — `StorageReference.cache_key` formatı (`GOOGLE_DRIVE:<connection_id>:<file_id>`), URL DEYİL: fayllar private saxlanılır. NULL = sənəd əlavə edilməyib (sahə istəyə görədir). Dəyəri fon yükləyicisi yazır (`UploadOwn |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (fine_id)`

**İndekslər:**

- `idx_appeals_pending` (tenant_id, status) WHERE status = 'PENDING' — `database\schema.sql:1010`

**Trigger-lər:**

- `trg_server_created_at_fine_appeals` — BEFORE INSERT → `enforce_server_created_at()` — `database\schema.sql:2287`
- `trg_server_created_at_fine_appeals` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\062_server_time_integrity.sql:149`

### `fine_types`

*Mənbə:* `database\schema.sql:860`

**Təyinat (`COMMENT ON TABLE`):** ANTI-FRAUD (bölmə 4): Kamera Operatoru SƏRBƏST məbləğ təyin edə bilmir — yalnız CEO-nun təsdiqlədiyi növ və standart qiymətdən seçir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `name_az` | `TEXT` | XEYR | `—` | — |  |
| `standard_amount` | `NUMERIC(10,` | XEYR | `—` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `created_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, name_az)`

### `fines`

*Mənbə:* `database\schema.sql:876`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **211** istinad.
- SQL əməliyyatları: `FROM` ×12, `UPDATE` ×2, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\presentation\controllers\fine_review.py` (35), `src\presentation\composition.py` (18), `src\presentation\controllers\screen_data.py` (18), `src\application\use_cases\fine_review.py` (17)
- Nümunə istifadə:
  - `src\application\use_cases\backup_access.py:222` — `audit/fines/override cədvəllərini DROP+CREATE edir — db_switch ilə`
  - `src\application\use_cases\dashboard_layout.py:145` — `feature_module="fines",`
  - `src\application\use_cases\fine_management.py:92` — `#: Fine.idempotency_key + DB-dəki qismən unikal indeksdir (fines,`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `source` | `fine_source` | XEYR | `—` | — |  |
| `fine_type_id` | `UUID` | bəli | `—` | `fine_types(id)` |  |
| `leave_request_id` | `UUID` | bəli | `—` | `leave_requests(id)` |  |
| `amount` | `NUMERIC(10,` | XEYR | `—` | — |  |
| `fine_date` | `DATE` | XEYR | `CURRENT_DATE` | — |  |
| `issued_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `photo_evidence_url` | `TEXT` | bəli | `—` | — |  |
| `status` | `fine_status` | XEYR | `'PENDING_REVIEW'` | — |  |
| `published_at` | `TIMESTAMPTZ` | bəli | `—` | — | "[Bütün Filiallara Göndər]" basıldığı an. 72-saatlıq etiraz pəncərəsi BUNDAN hesablanır, `created_at`-dan DEYİL — əks halda işçi cəriməni görmədən etiraz hüququnu itirə bilərdi. |
| `reviewed_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `review_decision_reason` | `TEXT` | bəli | `—` | — |  |
| `review_batch_id` | `UUID` | bəli | `—` | — | Bu cərimənin nəşr/rədd qərarının aid olduğu Aylıq İcmal partiyası. FK migrations/073-də əlavə olunub (SEC-8) — sütunun özü migrations/003-də yaranıb, lakin heç vaxt yazılmayıb (bax `PostgresFineRepository.save`). |
| `reversed_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `reversed_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `reversal_reason` | `TEXT` | bəli | `—` | — |  |
| `appeal_window_closes_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `exported_period` | `TEXT` | bəli | `—` | — | Cərimənin HANSI export dövründə tutulduğu. Tam ay: YYYY-MM . Xüsusi aralıq (Faza 7): YYYY-MM-DD_YYYY-MM-DD . DOLU olması cərimənin BİR DƏFƏ tutulduğunun zəmanətidir — `Fine.is_exportable()` dolu sətri bir daha export-a buraxmır, ona görə ÜST-ÜSTƏ DÜŞƏN iki aralıq işçidən ikiqat pul kəsə BİLMƏZ. Üst- |
| `exported_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |
| `evidence_drive_file_id` | `TEXT` | bəli | `—` | — | _(əlavə: database\migrations\002_drive_evidence_storage.sql:134)_ |
| `evidence_drive_connection_id` | `UUID` | bəli | `—` | `drive_connections(id)` | Şəklin HANSI Drive hesabında olduğu. Yeni hesab qoşulduqda KÖHNƏ sətirlərin bu sahəsi DƏYİŞMİR — köhnə şəkillər öz hesabından oxunur. _(əlavə: database\migrations\002_drive_evidence_storage.sql:134)_ |
| `evidence_upload_status` | `sync_status` | XEYR | `'SYNCED'` | — | _(əlavə: database\migrations\002_drive_evidence_storage.sql:134)_ |
| `published_at` | `TIMESTAMPTZ` | bəli | `—` | — | "[Bütün Filiallara Göndər]" basıldığı an. 72-saatlıq etiraz pəncərəsi BUNDAN hesablanır, `created_at`-dan DEYİL — əks halda işçi cəriməni görmədən etiraz hüququnu itirə bilərdi. _(əlavə: database\migrations\003_fine_review_and_profile.sql:80)_ |
| `reviewed_by` | `UUID` | bəli | `—` | `employees(id)` | _(əlavə: database\migrations\003_fine_review_and_profile.sql:80)_ |
| `review_decision_reason` | `TEXT` | bəli | `—` | — | _(əlavə: database\migrations\003_fine_review_and_profile.sql:80)_ |
| `review_batch_id` | `UUID` | bəli | `—` | — | Bu cərimənin nəşr/rədd qərarının aid olduğu Aylıq İcmal partiyası. FK migrations/073-də əlavə olunub (SEC-8) — sütunun özü migrations/003-də yaranıb, lakin heç vaxt yazılmayıb (bax `PostgresFineRepository.save`). _(əlavə: database\migrations\003_fine_review_and_profile.sql:80)_ |
| `idempotency_key` | `UUID` | bəli | `—` | — | D7: GUI forma AÇILAN anda BİR dəfə yaranan açar (hər klikdə YOX) — ikiqat manual cərimə göndərişinin qarşısını alır. Yalnız MANUAL_CAMERA üçün mənalıdır (bax uq_fines_manual_camera_idempotency_key, migrations/074). _(əlavə: database\migrations\074_fines_idempotency_key.sql:51)_ |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_fine_manual_requires_evidence CHECK (source <> 'MANUAL_CAMERA' OR (fine_type_id IS NOT NULL AND photo_evidence_url IS NOT NULL AND issued_by IS NOT NULL))`
- `CONSTRAINT chk_fine_auto_requires_leave CHECK (source <> 'AUTO_DELAY' OR leave_request_id IS NOT NULL)`
- `CONSTRAINT chk_fine_published CHECK (status = 'PENDING_REVIEW' OR (published_at IS NOT NULL AND appeal_window_closes_at IS NOT NULL) OR (status = 'REVERSED' AND published_at IS NULL))`
- `CONSTRAINT chk_fine_reversal CHECK (status <> 'REVERSED' OR (reversed_by IS NOT NULL AND reversal_reason IS NOT NULL))`

**İndekslər:**

- `idx_fines_employee` (employee_id, fine_date DESC) — `database\schema.sql:943`
- `idx_fines_evidence_pending` (created_at) WHERE evidence_upload_status = 'PENDING' — `database\migrations\002_drive_evidence_storage.sql:145`
- `idx_fines_export_ready` (tenant_id, published_at) WHERE status IN ('PUBLISHED', 'REDUCED') AND exported_period IS NULL — `database\schema.sql:945`
- `idx_fines_export_ready` (tenant_id, published_at) WHERE status IN ('PUBLISHED', 'REDUCED') AND exported_period IS NULL — `database\migrations\003_fine_review_and_profile.sql:111`
- `idx_fines_pending_review` (tenant_id, fine_date) WHERE status = 'PENDING_REVIEW' — `database\schema.sql:948`
- `idx_fines_pending_review` (tenant_id, fine_date) WHERE status = 'PENDING_REVIEW' — `database\migrations\003_fine_review_and_profile.sql:107`
- `idx_fines_store_month` (store_id, fine_date) — `database\schema.sql:944`
- `UNIQUE uq_fines_manual_camera_idempotency_key` (tenant_id, idempotency_key) WHERE source = 'MANUAL_CAMERA' AND idempotency_key IS NOT NULL — `database\migrations\074_fines_idempotency_key.sql:60`
- `UNIQUE uq_fines_one_live_auto_delay_per_leave` (leave_request_id) WHERE source = 'AUTO_DELAY' AND leave_request_id IS NOT NULL AND status IN ('PENDING_REVIEW', 'PUBLISHED', 'REDUCED') — `database\schema.sql:962`
- `UNIQUE uq_fines_one_live_auto_delay_per_leave` (leave_request_id) WHERE source = 'AUTO_DELAY' AND leave_request_id IS NOT NULL AND status IN ('PENDING_REVIEW', 'PUBLISHED', 'REDUCED') — `database\migrations\015_race_condition_guards.sql:87`

**Trigger-lər:**

- `trg_fine_appeal_window` — BEFORE INSERT OR UPDATE → `set_fine_appeal_window()` — `database\schema.sql:2365`
- `trg_fine_appeal_window` — BEFORE INSERT OR UPDATE → `set_fine_appeal_window()` — `database\migrations\016_appeal_window_and_open_leave_parity.sql:85`
- `trg_fines_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:940`
- `trg_server_created_at_fines` — BEFORE INSERT → `enforce_server_created_at()` — `database\schema.sql:2282`
- `trg_server_created_at_fines` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\062_server_time_integrity.sql:144`
- `trg_server_published_at_fines` — BEFORE UPDATE → `enforce_server_published_at()` — `database\schema.sql:2320`
- `trg_server_published_at_fines` — BEFORE UPDATE → `enforce_server_published_at()` — `database\migrations\062_server_time_integrity.sql:188`

### `leave_requests`

*Mənbə:* `database\schema.sql:720`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **55** istinad.
- SQL əməliyyatları: `FROM` ×9, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\application\use_cases\leave_verification.py` (9), `src\infrastructure\persistence\connection.py` (6), `src\infrastructure\persistence\repositories.py` (5), `src\presentation\composition.py` (4)
- Nümunə istifadə:
  - `src\application\use_cases\leave_verification.py:184` — `leave_requests: LeaveRequestRepository,`
  - `src\application\use_cases\leave_verification.py:199` — `self._leave_requests = leave_requests`
  - `src\application\use_cases\leave_verification.py:298` — `entity_type="leave_requests",`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `leave_type_id` | `UUID` | bəli | `—` | `leave_types(id)` |  |
| `requested_time` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `requested_ntp_verified` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `return_claimed_time` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `actual_return_time` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `verified_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `verified_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `status` | `leave_status` | XEYR | `'OUTSIDE'` | — |  |
| `requested_minutes` | `INTEGER` | XEYR | `0` | — |  |
| `delay_minutes` | `INTEGER` | XEYR | `0` | — |  |
| `total_minutes` | `INTEGER` | XEYR | `0` | — |  |
| `was_manual_override` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `escalated_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `escalation_resolved_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_return_after_request CHECK (actual_return_time IS NULL OR actual_return_time >= requested_time)`
- `CONSTRAINT chk_verified_complete CHECK (status <> 'VERIFIED' OR (actual_return_time IS NOT NULL AND verified_by IS NOT NULL))`

**İndekslər:**

- `idx_leave_employee` (employee_id, requested_time DESC) — `database\schema.sql:781`
- `idx_leave_pending_queue` (store_id, status) WHERE status = 'PENDING_RETURN_VERIFICATION' — `database\schema.sql:778`
- `UNIQUE uq_leave_one_open_per_employee` (employee_id) WHERE status IN ('OUTSIDE', 'PENDING_RETURN_VERIFICATION', 'TIMEOUT_ESCALATED') — `database\schema.sql:774`
- `UNIQUE uq_leave_one_open_per_employee` (employee_id) WHERE status IN ('OUTSIDE', 'PENDING_RETURN_VERIFICATION', 'TIMEOUT_ESCALATED') — `database\migrations\016_appeal_window_and_open_leave_parity.sql:212`

**Trigger-lər:**

- `trg_leave_requests_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:765`
- `trg_server_created_at_leave_requests` — BEFORE INSERT → `enforce_server_created_at()` — `database\schema.sql:2292`
- `trg_server_created_at_leave_requests` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\062_server_time_integrity.sql:154`

### `leave_types`

*Mənbə:* `database\schema.sql:704`

**Təyinat (`COMMENT ON TABLE`):** Seçim YALNIZ kateqoriyalaşdırma/hesabat məqsədlidir — Requested_Time/Delay/Total düsturunu DƏYİŞMİR (bölmə 4).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `name_az` | `TEXT` | XEYR | `—` | — |  |
| `default_duration_minutes` | `INTEGER` | XEYR | `—` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `created_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `break_kind` | `TEXT` | bəli | `—` | — | Sistem fasiləsinin növü: LUNCH (Nahar) / TEA (Çay) / NULL (adi icazə növü). Bu sütun HR_Admin ekranından YAZILMIR — `can_manage_leave_types` sətrin adını və müddətini idarə edir, struktur rolunu isə Root (migrations/045). Sütun `daily_break_usage` sayğacının hansı sətrə aid olduğunu təyin edir; NULL |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, name_az)`

**İndekslər:**

- `UNIQUE ux_leave_types_break_kind` (tenant_id, break_kind) WHERE break_kind IS NOT NULL — `database\migrations\045_break_parameters_and_daily_usage.sql:121`

### `license_audit_log`

*Mənbə:* `database\migrations\006_license_supabase_only.sql:72`

**Təyinat (`COMMENT ON TABLE`):** Developer Panelindəki lisenziya əməliyyatlarının izi (bölmə 8). İcraçı HƏMİŞƏ hazırlayıcının özüdür — ayrıca "kim" sütunu ona görə yoxdur. Müştəri tərəfdən GÖRÜNMÜR: yalnız service_role oxuya bilir.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `action` | `TEXT` | XEYR | `—` | — |  |
| `old_expires_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `new_expires_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `note` | `TEXT` | bəli | `—` | — |  |
| `performed_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**İndekslər:**

- `idx_license_audit_tenant` (tenant_id, performed_at DESC) — `database\migrations\006_license_supabase_only.sql:87`

### `license_tenants`

*Mənbə:* `database\schema.sql:186`

**Təyinat (`COMMENT ON TABLE`):** Çox-tenant lisenziya reyestri. Aktiv/Deaktiv keçidi YALNIZ Developer Panelindən edilir — tenant öz can_manage_license flag-i ilə bunu dəyişə bilməz (bölmə 8).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `tenant_id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_name` | `TEXT` | XEYR | `—` | — |  |
| `license_key_hash` | `TEXT` | XEYR | `—` | — |  |
| `install_date` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `last_payment_date` | `DATE` | bəli | `—` | — |  |
| `next_payment_date` | `DATE` | bəli | `—` | — |  |
| `status` | `license_status` | XEYR | `'ODENIS_GOZLENILIR'` | — |  |
| `grace_period_days` | `SMALLINT` | XEYR | `7` | — |  |
| `offline_grace_days` | `SMALLINT` | XEYR | `14` | — |  |
| `last_check_in_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `company_contact_email` | `TEXT` | XEYR | `—` | — | Şirkət-səviyyəli əlaqə — fərdi hesabdan TAM AYRI. Emergency Access Recovery-də kimlik təsdiqinin yeganə mənbəyi (bölmə 2, 8). NOT NULL: miqrasiya 059-a qədər nullability quraşdırma yolundan asılı idi (schema.sql → NOT NULL, 001 → nullable). |
| `company_contact_phone` | `TEXT` | bəli | `—` | — | Şirkət-səviyyəli əlaqə telefonu — Emergency Access Recovery-də alternativ kimlik təsdiqi kanalı (bölmə 2). |
| `deactivation_reason` | `TEXT` | bəli | `—` | — |  |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `app_version` | `TEXT` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `company_contact_email` | `TEXT` | bəli | `—` | — | Şirkət-səviyyəli əlaqə — fərdi hesabdan TAM AYRI. Emergency Access Recovery-də kimlik təsdiqinin yeganə mənbəyi (bölmə 2, 8). NOT NULL: miqrasiya 059-a qədər nullability quraşdırma yolundan asılı idi (schema.sql → NOT NULL, 001 → nullable). _(əlavə: database\migrations\001_username_auth.sql:219)_ |
| `company_contact_phone` | `TEXT` | bəli | `—` | — | Şirkət-səviyyəli əlaqə telefonu — Emergency Access Recovery-də alternativ kimlik təsdiqi kanalı (bölmə 2). _(əlavə: database\migrations\001_username_auth.sql:220)_ |
| `expires_at` | `TIMESTAMPTZ` | bəli | `—` | — | Lisenziyanın bitmə anı. Klient bunu YERLİ olaraq indiki vaxtla müqayisə edir → LICENSE_INACTIVE. Server tərəfdə cron/Edge Function TƏLƏB OLUNMUR. _(əlavə: database\migrations\006_license_supabase_only.sql:47)_ |
| `forced_update_version` | `TEXT` | bəli | `—` | — | Bu tenant üçün məcburi edilmiş versiya (bölmə 8 — "seçilmiş tenant-a"). Bütün tenant-lar üçün məcburilik app_releases.mandatory_below ilə verilir. _(əlavə: database\migrations\008_auto_update_and_backup.sql:79)_ |
| `service_tier` | `TEXT` | XEYR | `'ESAS'` | — | Faza 9.2 (v2backlog.md): Xidmət-Səviyyəsi (Tier) Fərqləndirməsi. "ESAS"/"TAM" — mövcud Feature Toggle sisteminə TİER-ƏSASLI DEFOLT-DƏST verir (Developer Panel/Vendor Konsolundan Root tənzimləyir). Bu sütun YALNIZ defolt dəsti təyin edir, FeatureToggles-i ƏVƏZ ETMİR — tenant daxilində Root hər hansı  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_tenant_company_contact_email CHECK (company_contact_email ~* '^[^@\s]+@[^@\s]+\.[^@\s]+$')`

**İndekslər:**

- `idx_tenants_expires_at` (expires_at) WHERE status <> 'DEAKTIV' — `database\migrations\006_license_supabase_only.sql:61`
- `idx_tenants_next_payment` (next_payment_date) WHERE status <> 'DEAKTIV' — `database\schema.sql:221`
- `idx_tenants_status` (status) — `database\schema.sql:220`

**Trigger-lər:**

- `trg_license_tenants_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:217`
- `trg_seed_analytics_limits` — AFTER INSERT → `seed_analytics_limits_for_new_tenant()` — `database\migrations\102_analytics_v2_sources_and_flags.sql:177`
- `trg_seed_annual_leave_limits` — AFTER INSERT → `seed_annual_leave_limits_for_new_tenant()` — `database\migrations\040_annual_leave_limits.sql:173`
- `trg_seed_application_layer_limits` — AFTER INSERT → `seed_application_layer_limits_for_new_tenant()` — `database\migrations\034_application_layer_limits.sql:197`
- `trg_seed_attendance_counting_limits` — AFTER INSERT → `seed_attendance_counting_limits_for_new_tenant()` — `database\migrations\082_annual_leave_counts_as_worked_day.sql:108`
- `trg_seed_attrition_risk_limits` — AFTER INSERT → `seed_attrition_risk_limits_for_new_tenant()` — `database\migrations\030_attrition_risk_limits.sql:119`
- `trg_seed_behavior_baseline_limits` — AFTER INSERT → `seed_behavior_baseline_limits_for_new_tenant()` — `database\migrations\024_behavior_baseline_limits.sql:114`
- `trg_seed_behavior_pair_limits` — AFTER INSERT → `seed_behavior_pair_limits_for_new_tenant()` — `database\migrations\103_behavior_pair_correlation.sql:122`
- `trg_seed_br_limits` — AFTER INSERT → `seed_br_limits_for_new_tenant()` — `database\migrations\013_antifraud_hardening.sql:246`
- `trg_seed_break_parameters` — AFTER INSERT → `seed_break_parameters_for_new_tenant()` — `database\migrations\045_break_parameters_and_daily_usage.sql:376`
- `trg_seed_bulk_operations_limits` — AFTER INSERT → `seed_bulk_operations_limits_for_new_tenant()` — `database\migrations\041_bulk_operations_root_limits.sql:110`
- `trg_seed_campaign_weight_limit` — AFTER INSERT → `seed_campaign_weight_limit_for_new_tenant()` — `database\migrations\108_campaign_weighted_staffing.sql:125`
- `trg_seed_communication_performance_limits` — AFTER INSERT → `seed_communication_performance_limits_for_new_tenant()` — `database\migrations\029_communication_performance_limits.sql:123`
- `trg_seed_device_limits` — AFTER INSERT → `seed_device_limits_for_new_tenant()` — `database\migrations\063_device_registration.sql:274`
- `trg_seed_domain_value_object_limits` — AFTER INSERT → `seed_domain_value_object_limits_for_new_tenant()` — `database\migrations\033_domain_value_object_limits.sql:216`
- `trg_seed_dual_control_timeout` — AFTER INSERT → `seed_dual_control_timeout_for_new_tenant()` — `database\migrations\052_dual_control_timeout_and_disputed_fine_export_lock.sql:106`
- `trg_seed_employee_document_expiry_limits` — AFTER INSERT → `seed_employee_document_expiry_limits_for_new_tenant()` — `database\migrations\028_employee_document_expiry_limits.sql:88`
- `trg_seed_erp_connector_limits` — AFTER INSERT → `seed_erp_connector_limits_for_new_tenant()` — `database\migrations\050_erp_pluggable_connectors.sql:320`
- `trg_seed_exception_limits` — AFTER INSERT → `seed_exception_limits_for_new_tenant()` — `database\migrations\022_exception_engine_limits.sql:108`
- `trg_seed_executive_digest_limits` — AFTER INSERT → `seed_executive_digest_limits_for_new_tenant()` — `database\migrations\042_executive_digest_root_limits.sql:118`
- `trg_seed_export_preflight_limits` — AFTER INSERT → `seed_export_preflight_limits_for_new_tenant()` — `database\migrations\044_export_preflight_limits.sql:139`
- `trg_seed_face_control_limits` — AFTER INSERT → `seed_face_control_limits_for_new_tenant()` — `database\migrations\047_face_control_schema.sql:1008`
- `trg_seed_field_report_limits` — AFTER INSERT → `seed_field_report_limits_for_new_tenant()` — `database\migrations\039_field_report_limits.sql:134`
- `trg_seed_history_page_size_limits` — AFTER INSERT → `seed_history_page_size_limits_for_new_tenant()` — `database\migrations\060_history_page_size_limits.sql:81`
- `trg_seed_hr_and_retention_limits` — AFTER INSERT → `seed_hr_and_retention_limits_for_new_tenant()` — `database\migrations\084_hr_and_retention_limit_seeds.sql:154`
- `trg_seed_hr_lifecycle_v2_limits` — AFTER INSERT → `seed_hr_lifecycle_v2_limits_for_new_tenant()` — `database\migrations\095_hr_lifecycle_v2_limit_seeds.sql:120`
- `trg_seed_infrastructure_runtime_limits` — AFTER INSERT → `seed_infrastructure_runtime_limits_for_new_tenant()` — `database\migrations\032_infrastructure_runtime_limits.sql:342`
- `trg_seed_labor_and_staffing_limits` — AFTER INSERT → `seed_labor_and_staffing_limits_for_new_tenant()` — `database\migrations\025_labor_and_staffing_limits.sql:137`
- `trg_seed_multi_store_benchmark_limits` — AFTER INSERT → `seed_multi_store_benchmark_limits_for_new_tenant()` — `database\migrations\031_multi_store_benchmark_limits.sql:88`
- `trg_seed_open_shift_market_limits` — AFTER INSERT → `seed_open_shift_market_limits_for_new_tenant()` — `database\migrations\027_open_shift_market_limits.sql:110`
- `trg_seed_overtime_limits` — AFTER INSERT → `seed_overtime_limits_for_new_tenant()` — `database\migrations\026_overtime_norm_limits.sql:109`
- `trg_seed_pin_throttle_limits` — AFTER INSERT → `seed_pin_throttle_limits_for_new_tenant()` — `database\migrations\075_store_pin_throttle.sql:482`
- `trg_seed_pos_threshold_limits` — AFTER INSERT → `seed_pos_threshold_limits_for_new_tenant()` — `database\migrations\023_pos_threshold_limits.sql:92`
- `trg_seed_presentation_runtime_limits` — AFTER INSERT → `seed_presentation_runtime_limits_for_new_tenant()` — `database\migrations\035_presentation_runtime_limits.sql:132`
- `trg_seed_report_range_limits` — AFTER INSERT → `seed_report_range_limits_for_new_tenant()` — `database\migrations\043_report_range_limits.sql:94`
- `trg_seed_resilience_limits` — AFTER INSERT → `seed_resilience_limits_for_new_tenant()` — `database\migrations\100_break_glass_flags_and_resilience_limits.sql:254`
- `trg_seed_scheduler_limits` — AFTER INSERT → `seed_scheduler_limits_for_new_tenant()` — `database\migrations\036_scheduled_jobs.sql:354`
- `trg_seed_self_correction_limits` — AFTER INSERT → `seed_self_correction_limits_for_new_tenant()` — `database\migrations\101_self_correction_limit_seeds.sql:131`
- `trg_seed_server_time_limits` — AFTER INSERT → `seed_server_time_limits_for_new_tenant()` — `database\migrations\062_server_time_integrity.sql:117`
- `trg_seed_session_limits` — AFTER INSERT → `seed_session_limits_for_new_tenant()` — `database\migrations\072_session_limits_and_revoke_flag.sql:140`
- `trg_seed_support_chat_throttle_limits` — AFTER INSERT → `seed_support_chat_throttle_limits_for_new_tenant()` — `database\migrations\107_support_chat_throttle_seeds.sql:67`
- `trg_seed_telegram_limits` — AFTER INSERT → `seed_telegram_limits_for_new_tenant()` — `database\migrations\068_support_channels_telegram.sql:417`
- `trg_seed_tenant_branding` — AFTER INSERT → `seed_branding_for_new_tenant()` — `database\migrations\064_tenant_branding.sql:151`
- `trg_seed_ui_card_shadows_limit` — AFTER INSERT → `seed_ui_card_shadows_limit_for_new_tenant()` — `database\migrations\109_ui_card_shadows_limit.sql:81`
- `trg_seed_ui_language_limits` — AFTER INSERT → `seed_ui_language_limit_for_new_tenant()` — `database\migrations\104_whats_new_and_ui_language.sql:180`
- `trg_seed_ui_surface_limits` — AFTER INSERT → `seed_ui_surface_limits_for_new_tenant()` — `database\migrations\054_queue_store_filter_and_dashboard_grid.sql:128`

**RLS siyasətləri:**

- `tenant_bootstraps_own_license` — INSERT
  - `FOR INSERT WITH CHECK ( tenant_id = license_scope_tenant_id() AND license_key_hash = 'SELF_HOSTED_NO_LICENSE_KEY' )`
  - mənbə: `database\migrations\065_self_hosted_tenant_bootstrap.sql:103`
- `tenant_reads_own_license` — SELECT
  - `FOR SELECT USING (tenant_id = license_scope_tenant_id())`
  - mənbə: `database\migrations\006_license_supabase_only.sql:120`

### `manual_time_overrides`

*Mənbə:* `database\schema.sql:817`

**Təyinat (`COMMENT ON TABLE`):** AUDIT (bölmə 4): hər override operator ID, işçi ID, sistem vaxtı, override vaxtı, məcburi səbəb və (30+ dəq. halında) ikinci təsdiqçinin ID-si ilə qeyd olunur.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `leave_request_id` | `UUID` | bəli | `—` | `leave_requests(id)` |  |
| `attendance_record_id` | `UUID` | bəli | `—` | `attendance_records(id)` |  |
| `operator_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `system_time` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `overridden_time` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `delta_minutes` | `INTEGER` | XEYR | `—` | — |  |
| `reason` | `TEXT` | XEYR | `—` | — |  |
| `status` | `override_status` | XEYR | `'AUTO_APPROVED'` | — |  |
| `approved_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `approved_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `rejection_reason` | `TEXT` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_override_not_future CHECK (overridden_time <= system_time + INTERVAL '1 minute')`
- `CONSTRAINT chk_override_target CHECK (num_nonnulls(leave_request_id, attendance_record_id) = 1)`
- `CONSTRAINT chk_override_dual_control CHECK (status <> 'APPROVED' OR approved_by IS NOT NULL)`
- `CONSTRAINT chk_override_self_approval CHECK (approved_by IS NULL OR approved_by <> operator_id)`

**İndekslər:**

- `idx_override_pending` (tenant_id, status) WHERE status = 'PENDING_DUAL_CONTROL' — `database\schema.sql:848`

### `monthly_fine_review_batches`

*Mənbə:* `database\schema.sql:1358`

*Təkrar tərif:* `database\migrations\003_fine_review_and_profile.sql:152`

**Təyinat (`COMMENT ON TABLE`):** Kütləvi nəşrin audit izi: kim, nə vaxt, neçə cərimə göndərdi. Kütləvi "geri al" YOXDUR — ləğv fərdi-fərdi `REVERSED` ilə aparılır.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `reviewed_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `review_month` | `TEXT` | XEYR | `—` | — |  |
| `pushed_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `total_kept_count` | `INTEGER` | XEYR | `0` | — |  |
| `total_reversed_count` | `INTEGER` | XEYR | `0` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_batch_month CHECK (review_month ~ '^\d{4}-(0[1-9]|1[0-2])$')`

**İndekslər:**

- `idx_review_batches_tenant` (tenant_id, review_month DESC) — `database\schema.sql:1369`
- `idx_review_batches_tenant` (tenant_id, review_month DESC) — `database\migrations\003_fine_review_and_profile.sql:163`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\003_fine_review_and_profile.sql:295`

### `notifications`

*Mənbə:* `database\schema.sql:1395`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **99** istinad.
- SQL əməliyyatları: `FROM` ×23, `UPDATE` ×5, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\infrastructure\notifications\notifier.py` (11), `src\presentation\composition.py` (8), `src\infrastructure\persistence\notification_repositories.py` (7), `src\presentation\i18n\catalog_az.py` (7)
- Nümunə istifadə:
  - `src\application\use_cases\announcements.py:29` — `TENANT_NOTIFICATION_AUDIENCE (domain/value_objects/notifications.py)`
  - `src\application\use_cases\annual_leave.py:31` — `(value_objects/notifications.py) — yəni günü YENİDƏN PLANLAYA BİLƏN şəxs.`
  - `src\application\use_cases\attrition_risk.py:111` — `#: domain/value_objects/notifications.py::TENANT_NOTIFICATION_AUDIENCE-də`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `recipient_id` | `UUID` | bəli | `—` | `employees(id)` |  |
| `category` | `TEXT` | XEYR | `—` | — |  |
| `title_az` | `TEXT` | XEYR | `—` | — |  |
| `body_az` | `TEXT` | XEYR | `—` | — |  |
| `is_critical` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `email_sent` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `email_sent_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `read_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `email_attempts` | `SMALLINT` | XEYR | `0` | — | Uğursuz e-poçt cəhdlərinin sayı. Limitə çatdıqda sətir növbədən çıxır — in-app bildiriş isə yerində qalır (bölmə 7). _(əlavə: database\migrations\007_notification_email_fallback.sql:38)_ |
| `email_error` | `TEXT` | bəli | `—` | — | _(əlavə: database\migrations\007_notification_email_fallback.sql:38)_ |
| `email_next_attempt_at` | `TIMESTAMPTZ` | bəli | `—` | — | Növbəti cəhdin ən erkən vaxtı (eksponensial gözləmə). NULL = daha cəhd edilmir (ya göndərilib, ya da səbəb təkrarla düzəlməyəndir). _(əlavə: database\migrations\007_notification_email_fallback.sql:38)_ |

**İndekslər:**

- `idx_notifications_email_pending` (created_at) WHERE is_critical AND NOT email_sent — `database\schema.sql:1418`
- `idx_notifications_email_pending` (email_next_attempt_at NULLS FIRST, created_at) WHERE is_critical AND NOT email_sent AND email_attempts < 5 — `database\migrations\007_notification_email_fallback.sql:57`
- `idx_notifications_panel_priority` (tenant_id, (read_at IS NULL) DESC, is_critical DESC, created_at DESC) — `database\migrations\071_notification_panel_priority_order.sql:48`
- `idx_notifications_unread` (recipient_id, created_at DESC) WHERE read_at IS NULL — `database\schema.sql:1409`

### `open_shift_postings`

*Mənbə:* `database\migrations\019_shift_intelligence_tables.sql:216`

**Təyinat (`COMMENT ON TABLE`):** #16 — Açıq növbə bazarı. Elan ŞABLONA (`work_modes`) istinad edir, çünki konkret təyinat (`shift_assignments`) hələ mövcud deyil — elanın mənası məhz budur. "İlk basan qazanır" üç qatla qorunur: CHECK + qismən unikal indekslər + status keçid trigger-i.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` | Növbənin açıq olduğu mağaza. |
| `shift_date` | `DATE` | XEYR | `—` | — | Növbənin tarixi. |
| `work_mode_id` | `UUID` | XEYR | `—` | `work_modes(id)` | Növbə şablonu (spesifikasiyadakı `shift_id`). KompasOS-da `shifts` cədvəli yoxdur; şablon `work_modes`, konkret təyinat isə `shift_assignments`-dədir. |
| `status` | `TEXT` | XEYR | `'OPEN'` | — | OPEN → CLAIMED / CANCELLED. Geri keçid YOXDUR (trigger bloklayır). CANCELLED spesifikasiyaya ƏLAVƏDİR: geri çəkilən elan silinmir, söndürülür. |
| `posted_by` | `UUID` | bəli | `—` | `employees(id)` | Elanı açan şəxs — tutulma bildirişinin ünvanı və audit izi. |
| `claimed_by` | `UUID` | bəli | `—` | `employees(id)` | Elanı TUTAN işçi. Dolduqdan sonra dəyişdirilə bilməz (trigger). |
| `claimed_at` | `TIMESTAMPTZ` | bəli | `—` | — | Tutulma anı (tz-aware). |
| `cancelled_by` | `UUID` | bəli | `—` | `employees(id)` | Ləğv edən şəxs. NULL = avtomatik bağlanma (müddət bitdi, OP-4) — uydurma aktor yazılmır. İnsan qərarında sütun HƏMİŞƏ doludur, çünki `cancel()` aktoru MƏCBURİ arqument kimi tələb edir (migrations/085). |
| `cancelled_at` | `TIMESTAMPTZ` | bəli | `—` | — | Bağlanma anı — həm insan, həm avtomatik yolda MƏCBURİDİR. `chk_open_shift_cancel` invariantının dayağı məhz budur (migrations/085). |
| `cancel_reason` | `TEXT` | bəli | `—` | — | Ləğvin səbəbi — elanı görmüş işçinin "hara getdi?" sualının cavabı. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Elanın yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_open_shift_claim CHECK ((status = 'CLAIMED' AND claimed_by IS NOT NULL AND claimed_at IS NOT NULL) OR (status <> 'CLAIMED' AND claimed_by IS NULL AND claimed_at IS NULL))`
- `CONSTRAINT chk_open_shift_cancel CHECK ((status = 'CANCELLED' AND cancelled_by IS NOT NULL AND cancelled_at IS NOT NULL) OR (status <> 'CANCELLED' AND cancelled_by IS NULL AND cancelled_at IS NULL))`

**İndekslər:**

- `idx_open_shift_postings_open` (tenant_id, store_id, shift_date) WHERE status = 'OPEN' — `database\migrations\019_shift_intelligence_tables.sql:277`
- `UNIQUE uq_open_shift_one_claim_per_employee_day` (tenant_id, claimed_by, shift_date) WHERE status = 'CLAIMED' — `database\migrations\019_shift_intelligence_tables.sql:272`
- `UNIQUE uq_open_shift_one_open_per_slot` (tenant_id, store_id, shift_date, work_mode_id) WHERE status = 'OPEN' — `database\migrations\019_shift_intelligence_tables.sql:265`

**Trigger-lər:**

- `trg_open_shift_claim_transition` — BEFORE UPDATE → `enforce_open_shift_claim_transition()` — `database\migrations\019_shift_intelligence_tables.sql:320`
- `trg_open_shift_claim_transition` — BEFORE UPDATE → `enforce_open_shift_claim_transition()` — `database\migrations\085_open_shift_release_and_expiry.sql:134`
- `trg_open_shift_postings_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\019_shift_intelligence_tables.sql:260`

### `overtime_log`

*Mənbə:* `database\migrations\019_shift_intelligence_tables.sql:128`

**Təyinat (`COMMENT ON TABLE`):** #15 — Norma üstü işlənmiş saatların jurnalı. MAĞAZA sütunu YOXDUR: iş günü hansı filialda keçdiyi `attendance_records` ilə join edilərək alınır — eyni faktı iki yerdə saxlamaq onların bir gün fərqlənməsi riskini yaradır.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Aşımı olan işçi. |
| `work_date` | `DATE` | XEYR | `—` | — | İş günü (spesifikasiyadakı `date`). Ad `attendance_records.work_date` ilə uyğunlaşdırılıb; `date` həm də tip adı olduğu üçün işlədilmir. |
| `norm_hours` | `NUMERIC(5,` | XEYR | `—` | — | Həmin gün üçün QÜVVƏDƏ OLAN norma (saat). Dondurulur, çünki `work_modes` sonradan dəyişsə keçmiş hesablamanın əsası itərdi. |
| `actual_hours` | `NUMERIC(5,` | XEYR | `—` | — | Faktiki işlənmiş saat. `hours_over_norm` bu iki sütunun fərqindən çıxır — fərq CHECK ilə məcbur EDİLMİR, çünki yuvarlaqlaşdırma 0.01 fərqlə qanuni sətri bloklaya bilərdi. |
| `hours_over_norm` | `NUMERIC(5,` | XEYR | `—` | — | Norma üstü saat. 0.00 = yenidən hesablandı və aşım qalmadı (sətir SİLİNMİR). |
| `source` | `TEXT` | XEYR | `'AUTO_ATTENDANCE'` | — | AUTO_ATTENDANCE = davamiyyət datasından hesablandı; MANUAL_HR = HR əl ilə yazdı. |
| `recorded_by` | `UUID` | bəli | `—` | `employees(id)` | Əl ilə yazılışda məsul şəxs. Avtomatik sətirdə NULL — sahibi sistemdir. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, employee_id, work_date)`
- `CONSTRAINT chk_overtime_manual_author CHECK (source <> 'MANUAL_HR' OR recorded_by IS NOT NULL)`

**İndekslər:**

- `idx_overtime_employee_date` (employee_id, work_date DESC) — `database\migrations\019_shift_intelligence_tables.sql:175`
- `idx_overtime_tenant_date` (tenant_id, work_date DESC) WHERE hours_over_norm > 0 — `database\migrations\019_shift_intelligence_tables.sql:178`

**Trigger-lər:**

- `trg_overtime_log_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\019_shift_intelligence_tables.sql:171`

### `performance_reviews`

*Mənbə:* `database\migrations\020_hr_lifecycle_tables.sql:311`

**Təyinat (`COMMENT ON TABLE`):** #20 — Dövri performans qiymətləndirməsi. KPI dəsti Faza 8-də konfiqurasiya ediləcəyi üçün sxem SABİT göstərici siyahısı yaratmır: qiymətlər JSONB-dədir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Qiymətləndirilən işçi. |
| `reviewer_id` | `UUID` | XEYR | `—` | `employees(id)` | Qiymətləndirən şəxs. Öz-özünü qiymətləndirmə CHECK ilə bloklanır. |
| `period` | `TEXT` | XEYR | `—` | — | Dövr: "2026" (illik), "2026-Q1" (rüblük) və ya "2026-03" (aylıq). Sərbəst mətn qadağandır — əks halda dövrlər arası müqayisə mümkün olmazdı. |
| `ratings_json` | `JSONB` | XEYR | `'{}'::jsonb` | — | KPI kodu → qiymət obyekti. Sütun siyahısı QƏSDƏN sabitlənmir: göstəricilər Root tərəfindən konfiqurasiya ediləcək (Faza 8). |
| `overall_score` | `NUMERIC(5,` | bəli | `—` | — | Çəkili yekun bal (0–100). Sıralama/hesabat üçün yazı anında hesablanır — konfiqurasiya edilə bilən JSONB açarları indekslənə bilmir. |
| `notes` | `TEXT` | bəli | `—` | — | Sərbəst mətn rəy (Azərbaycanca). |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, employee_id, period)`
- `CONSTRAINT chk_review_not_self CHECK (employee_id <> reviewer_id)`

**İndekslər:**

- `idx_performance_reviews_employee` (employee_id, period DESC) — `database\migrations\020_hr_lifecycle_tables.sql:353`
- `idx_performance_reviews_period` (tenant_id, period DESC) — `database\migrations\020_hr_lifecycle_tables.sql:355`

**Trigger-lər:**

- `trg_performance_reviews_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\020_hr_lifecycle_tables.sql:350`

### `permission_flags`

*Mənbə:* `database\schema.sql:311`

**Təyinat (`COMMENT ON TABLE`):** System Permission Registry (bölmə 3): YENİ flag yaratmaq yalnız Root-un inhisarındadır (can_manage_permissions, hardlock_level=1); yaradıldıqdan sonra CEO/Admin istifadə edə bilər.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `code` | `TEXT` | bəli | `—` | — | **PK**  |
| `category` | `TEXT` | XEYR | `—` | — |  |
| `name_az` | `TEXT` | XEYR | `—` | — |  |
| `description_az` | `TEXT` | bəli | `—` | — |  |
| `hardlock_level` | `SMALLINT` | XEYR | `0` | — |  |
| `is_anti_fraud` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `excludes_camera_role` | `BOOLEAN` | XEYR | `FALSE` | — | `is_camera_only`-nin ƏKSİ: flag kamera-tipli rollara HEÇ VAXT verilmir. Yalnız `is_anti_fraud` ilə birlikdə mənalıdır. |
| `is_camera_only` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `is_system` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `created_by` | `UUID` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `excludes_camera_role` | `BOOLEAN` | XEYR | `FALSE` | — | `is_camera_only`-nin ƏKSİ: flag kamera-tipli rollara HEÇ VAXT verilmir. Yalnız `is_anti_fraud` ilə birlikdə mənalıdır. _(əlavə: database\migrations\003_fine_review_and_profile.sql:181)_ |

**Trigger-lər:**

- `trg_flag_attributes_immutable` — BEFORE UPDATE → `enforce_flag_attributes_immutable()` — `database\schema.sql:1732`
- `trg_flag_attributes_immutable` — BEFORE UPDATE → `enforce_flag_attributes_immutable()` — `database\migrations\013_antifraud_hardening.sql:191`

### `plugins`

*Mənbə:* `database\schema.sql:1500`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **63** istinad.
- SQL əməliyyatları: `FROM` ×19, `INSERT INTO` ×1, `UPDATE` ×1, `DELETE FROM` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\platform_repositories.py` (10), `src\presentation\controllers\plugin_admin.py` (7), `src\application\use_cases\plugin_management.py` (6), `src\presentation\composition.py` (6)
- Nümunə istifadə:
  - `src\application\use_cases\plugin_management.py:13` — `(infrastructure/plugins/). Bu modul onların üzərinə YALNIZ idarəetmə`
  - `src\application\use_cases\plugin_management.py:38` — `from src.infrastructure.plugins.contracts import (`
  - `src\application\use_cases\plugin_management.py:52` — `from src.infrastructure.plugins.contracts import PluginManifest`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `name` | `TEXT` | XEYR | `—` | — |  |
| `version` | `TEXT` | XEYR | `—` | — |  |
| `publisher` | `TEXT` | bəli | `—` | — |  |
| `signature` | `TEXT` | XEYR | `—` | — |  |
| `signature_verified` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `status` | `plugin_status` | XEYR | `'PENDING_APPROVAL'` | — |  |
| `approved_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `approved_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `manifest` | `JSONB` | XEYR | `'{}'::JSONB` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `package_path` | `TEXT` | XEYR | `''` | — | Quraşdırılan plugin paketinin FAYL SİSTEMİNDƏKİ yolu — sandbox alt-prosesi məhz bu faylı icra edir (`[python, -I, -S, <package_path>]`). Manifestin İÇİNDƏ saxlanmır, çünki manifest imzanın girişidir və host-un hesabladığı sahə oraya düşsəydi imza yoxlaması sınardı. BOŞ SƏTİR qanuni dəyərdir və "yol  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, name, version)`
- `CONSTRAINT chk_plugin_approved CHECK (status <> 'APPROVED' OR (signature_verified AND approved_by IS NOT NULL))`

### `points_appeals`

*Mənbə:* `database\schema.sql:1167`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **11** istinad.
- SQL əməliyyatları: `FROM` ×1, `INSERT INTO` ×1, `JOIN` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\catalog_repositories.py` (5), `src\domain\value_objects\gamification.py` (2), `src\application\use_cases\sales_points.py` (1), `src\domain\entities\sales_points.py` (1)
- Nümunə istifadə:
  - `src\application\use_cases\sales_points.py:372` — `Ən çox gözləyən sətir BAŞDA (repo points_appeals.created_at`
  - `src\domain\entities\sales_points.py:106` — `#: Etiraz AYRICA points_appeals sətridir; burada onun XÜLASƏSİ`
  - `src\domain\interfaces\ports.py:1228` — `Sıra points_appeals.created_at üzrədir: ən çox gözləyən sətir`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `ledger_id` | `UUID` | XEYR | `—` | `points_ledger(id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `reason` | `TEXT` | XEYR | `—` | — |  |
| `status` | `appeal_status` | XEYR | `'PENDING'` | — |  |
| `window_closes_at` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `decided_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `decision_note` | `TEXT` | bəli | `—` | — |  |
| `decided_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (ledger_id)`

### `points_ledger`

*Mənbə:* `database\schema.sql:1145`

**Təyinat (`COMMENT ON TABLE`):** Xal hərəkətləri ledger formatındadır — orijinal qeyd SİLİNMİR, yalnız REVERSED/CORRECTED statusu əlavə olunur (bölmə 6, etiraz mexanizmi).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `delta_points` | `INTEGER` | XEYR | `—` | — |  |
| `reason` | `TEXT` | XEYR | `—` | — |  |
| `source_transaction_id` | `UUID` | bəli | `—` | `sales_transactions(id)` |  |
| `period_start` | `DATE` | XEYR | `—` | — |  |
| `status` | `points_entry_status` | XEYR | `'ACTIVE'` | — |  |
| `corrected_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `corrected_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**İndekslər:**

- `idx_points_employee_period` (employee_id, period_start) WHERE status = 'ACTIVE' — `database\schema.sql:1159`

### `pos_permission_thresholds`

*Mənbə:* `database\migrations\018_pos_policy_and_exception_engine.sql:70`

**Təyinat (`COMMENT ON TABLE`):** #7 — İşçinin RƏSMİ kassa səlahiyyəti (endirim/ləğv/geri-qaytarma). YALNIZ sənədləşdirmə: heç bir əməliyyat bu cədvələ görə bloklanmır və İstisna Motoruna heç nə göndərilmir (avtomatik aşkarlama 1C sync-i tələb edirdi — kompasos11.md struktur qərarı A ilə çıxarıldı).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS `tenant_isolation` siyasətinin açarı. |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` | Səlahiyyəti daşıyan işçi. Bir işçiyə bir diri sətir (UNIQUE). |
| `max_discount_pct` | `NUMERIC(5,` | XEYR | `0` | — | İcazə verilən maksimum endirim faizi (0–100). DEFOLT 0 — səlahiyyət açıq verilməyibsə YOXDUR (fail-closed, SEC-008 fəlsəfəsi). |
| `can_void` | `BOOLEAN` | XEYR | `FALSE` | — | Satışı ləğv etmə səlahiyyəti verilibmi (sənəd qeydi). |
| `can_refund` | `BOOLEAN` | XEYR | `FALSE` | — | Geri-qaytarma səlahiyyəti verilibmi (sənəd qeydi). |
| `note` | `TEXT` | bəli | `—` | — | Səlahiyyətin NİYƏ verildiyi — səbəbsiz hədd mübahisədə müdafiə olunmur. |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — | Soft delete: FALSE = səlahiyyət geri alınıb. Sətir SİLİNMİR, çünki keçmiş hadisənin araşdırılması "o gün hədd nə idi?" sualını verir. |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — | Səlahiyyətin geri alınma anı (tz-aware). |
| `deactivated_by` | `UUID` | bəli | `—` | `employees(id)` | Səlahiyyəti geri alan şəxs. İşçi qeydi silinsə NULL olur, sətir qalır. |
| `updated_by` | `UUID` | bəli | `—` | `employees(id)` | Həddi sonuncu dəfə təyin/dəyişən şəxs. TAM tarixçə `audit_logs`-dadır. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı — `set_updated_at()` trigger-i doldurur. |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, employee_id)`
- `CONSTRAINT chk_pos_threshold_deactivation CHECK (is_active OR deactivated_at IS NOT NULL)`

**İndekslər:**

- `idx_pos_thresholds_tenant` (tenant_id) WHERE is_active — `database\migrations\018_pos_policy_and_exception_engine.sql:113`

**Trigger-lər:**

- `trg_pos_thresholds_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\018_pos_policy_and_exception_engine.sql:110`

### `position_permissions`

*Mənbə:* `database\schema.sql:349`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **12** istinad.
- SQL əməliyyatları: `FROM` ×2, `DELETE FROM` ×1, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\repositories.py` (5), `src\application\use_cases\position_management.py` (3), `src\domain\entities\break_glass.py` (1), `src\infrastructure\persistence\config_repositories.py` (1)
- Nümunə istifadə:
  - `src\application\use_cases\position_management.py:380` — `Kod dəyişməsi mümkün deyil, çünki position_permissions və audit`
  - `src\application\use_cases\position_management.py:456` — `position_permissions üzərindəki DB trigger-i həmin sətri rədd edərdi.`
  - `src\application\use_cases\position_management.py:492` — `(position_permissions.flag_code → permission_flags(code) FK), yəni`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `position_id` | `UUID` | XEYR | `—` | `positions(id)` |  |
| `flag_code` | `TEXT` | XEYR | `—` | `permission_flags(code)` |  |
| `granted` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `granted_by` | `UUID` | bəli | `—` | — |  |
| `granted_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `PRIMARY KEY (position_id, flag_code)`

**Trigger-lər:**

- `trg_anti_fraud_position` — BEFORE INSERT OR UPDATE → `enforce_anti_fraud_segregation()` — `database\schema.sql:1693`
- `trg_grantor_owns_flag_position` — BEFORE INSERT OR UPDATE → `enforce_grantor_owns_flag()` — `database\schema.sql:1989`
- `trg_grantor_owns_flag_position` — BEFORE INSERT OR UPDATE → `enforce_grantor_owns_flag()` — `database\migrations\014_self_escalation_db_parity.sql:283`
- `trg_hardlock_position` — BEFORE INSERT OR UPDATE → `enforce_permission_hardlock()` — `database\schema.sql:1797`
- `trg_position_flag_hierarchy` — BEFORE INSERT OR UPDATE OR DELETE → `enforce_position_flag_hierarchy()` — `database\schema.sql:2242`
- `trg_position_flag_hierarchy` — BEFORE INSERT OR UPDATE OR DELETE → `enforce_position_flag_hierarchy()` — `database\migrations\046_position_flag_hierarchy_guard.sql:211`
- `trg_root_only_revoke_position` — BEFORE DELETE → `enforce_root_only_flag_revoke()` — `database\schema.sql:2048`
- `trg_root_only_revoke_position` — BEFORE DELETE → `enforce_root_only_flag_revoke()` — `database\migrations\076_root_only_flag_delete_guard.sql:129`

**RLS siyasətləri:**

- `tenant_isolation_read` — SELECT
  - `FOR SELECT USING ( EXISTS ( SELECT 1 FROM positions p WHERE p.id = position_permissions.position_id AND (p.tenant_id = current_tenant_id() OR p.tenant_id IS NULL) ) )`
  - mənbə: `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:127`
- `tenant_isolation_write` — ALL
  - `FOR ALL USING ( EXISTS ( SELECT 1 FROM positions p WHERE p.id = position_permissions.position_id AND p.tenant_id = current_tenant_id() ) ) WITH CHECK ( EXISTS ( SELECT 1 FROM positions p WHERE p.id = position_permissions.position_id AND p.tenant_id = current_tenant_id() ) )`
  - mənbə: `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:136`

### `positions`

*Mənbə:* `database\schema.sql:256`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **103** istinad.
- SQL əməliyyatları: `FROM` ×9, `JOIN` ×7, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\presentation\controllers\bulk_operations.py` (9), `src\presentation\controllers\user_admin.py` (9), `src\presentation\composition.py` (8), `src\presentation\controllers\user_lifecycle.py` (7)
- Nümunə istifadə:
  - `src\application\use_cases\bulk_operations.py:174` — `* positions/work_modes KATALOQLARI YENİDƏN YARADILMIR: onlar artıq`
  - `src\application\use_cases\bulk_operations.py:183` — `Bu, HƏM DƏ TƏHLÜKƏSİZLİK QƏRARIDIR: positions prioritet (iyerarxiya)`
  - `src\application\use_cases\bulk_operations.py:417` — `positions: PositionRepository,`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | bəli | `—` | `license_tenants(tenant_id)` |  |
| `code` | `TEXT` | XEYR | `—` | — |  |
| `name_az` | `TEXT` | XEYR | `—` | — |  |
| `priority` | `SMALLINT` | XEYR | `—` | — | Strict Hierarchy Guard-ın əsası: can_control_user_permissions sahibi yalnız ÖZ priority dəyərindən CİDDİ ŞƏKİLDƏ BÖYÜK (daha aşağı səlahiyyətli) istifadəçilərə toxuna bilər (bölmə 3). Model (048): Root=0 (TƏK BAŞINA), CEO=1, Admin=2, HR_Admin/Mağaza_Meneceri/ Kamera_Nəzarətçisi=3, Satıcı=4. Diapazon |
| `is_system` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `is_camera_type` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `is_store_tier` | `BOOLEAN` | XEYR | `FALSE` | — | T6 (migrations/080): "mağaza-pilləli" (Mağaza Meneceri EKVİVALENTİ) custom rol işarəsi — `is_camera_type`-ın EYNİ naxışı. `enforce_anti_fraud_segregation()`-un (c) budağı VƏ domendəki `PermissionFlag.assert_grantable_to(is_store_tier_role=...)` bu sütunu oxuyur/güzgüləyir. |
| `description` | `TEXT` | bəli | `—` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `created_by` | `UUID` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `is_store_tier` | `BOOLEAN` | XEYR | `FALSE` | — | T6 (migrations/080): "mağaza-pilləli" (Mağaza Meneceri EKVİVALENTİ) custom rol işarəsi — `is_camera_type`-ın EYNİ naxışı. `enforce_anti_fraud_segregation()`-un (c) budağı VƏ domendəki `PermissionFlag.assert_grantable_to(is_store_tier_role=...)` bu sütunu oxuyur/güzgüləyir. _(əlavə: database\migratio |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, code)`

**İndekslər:**

- `UNIQUE uq_positions_system_code` (code) WHERE tenant_id IS NULL — `database\schema.sql:293`

**Trigger-lər:**

- `trg_position_template_protection` — BEFORE UPDATE OR DELETE → `enforce_position_template_protection()` — `database\schema.sql:3202`
- `trg_position_template_protection` — BEFORE UPDATE OR DELETE → `enforce_position_template_protection()` — `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:177`
- `trg_positions_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:297`

**RLS siyasətləri:**

- `tenant_isolation_read` — SELECT
  - `FOR SELECT USING (tenant_id = current_tenant_id() OR tenant_id IS NULL)`
  - mənbə: `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:110`
- `tenant_isolation_write` — ALL
  - `FOR ALL USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:117`

### `registered_devices`

*Mənbə:* `database\migrations\063_device_registration.sql:60`

**Təyinat (`COMMENT ON TABLE`):** Qeydiyyatdan keçmiş PC-lər (migrations/063, DEVICE-1). Filial tanıma IP ilə DEYİL, bu cədvəllə edilir — səbəb fayl başlığındadır.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `hardware_fingerprint` | `TEXT` | XEYR | `—` | — | Anakart/disk seriyası + Windows machine GUID-in SHA-256 hash-i (32 simvol). Kimlik DEYİL, dəyişiklik detektorudur: uyğunsuzluq bloklamır, audit-ə düşür. |
| `short_code` | `TEXT` | XEYR | `—` | — | Telefonla söylənilən qeydiyyat kodu. Qarışan simvollar (0/O, 1/I/L) əlifbadan çıxarılıb — bax domain/value_objects/devices.py. |
| `machine_name` | `TEXT` | XEYR | `''` | — |  |
| `device_name` | `TEXT` | XEYR | `''` | — |  |
| `store_id` | `UUID` | bəli | `—` | `stores(id)` |  |
| `device_type` | `TEXT` | XEYR | `'ADMIN_PC'` | — |  |
| `status` | `TEXT` | XEYR | `'PENDING_APPROVAL'` | — |  |
| `block_reason` | `TEXT` | XEYR | `''` | — |  |
| `registered_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `approved_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `approved_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `last_seen_at` | `TIMESTAMPTZ` | bəli | `—` | — | Cihazın son dəfə özünü göstərdiyi an. Passivlik həddi (Root parametri) bundan ölçülür; heç vaxt görünməyibsə registered_at işlədilir. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `pending_fingerprint` | `TEXT` | bəli | `—` | — | Müşahidə olunan, lakin admin tərəfindən hələ QƏBUL EDİLMƏMİŞ aparat izi. NULL = gözləyən dəyişiklik yoxdur. Qəbul `accept_fingerprint()` ilə olur ve dəyəri `hardware_fingerprint`-ə köçürür (migrations/067). _(əlavə: database\migrations\067_device_pending_fingerprint.sql:50)_ |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, short_code)`
- `CONSTRAINT chk_device_active_has_store CHECK (status <> 'ACTIVE' OR store_id IS NOT NULL)`

**İndekslər:**

- `idx_devices_active` (tenant_id, store_id) WHERE status = 'ACTIVE' — `database\migrations\063_device_registration.sql:133`
- `idx_devices_pending` (tenant_id, registered_at DESC) WHERE status = 'PENDING_APPROVAL' — `database\migrations\063_device_registration.sql:128`

**Trigger-lər:**

- `trg_registered_devices_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\063_device_registration.sql:116`
- `trg_server_created_at_devices` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\063_device_registration.sql:123`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\063_device_registration.sql:154`

### `reward_redemptions`

*Mənbə:* `database\schema.sql:1194`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **4** istinad.
- SQL əməliyyatları: `FROM` ×1, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\catalog_repositories.py` (3), `src\domain\value_objects\gamification.py` (1)
- Nümunə istifadə:
  - `src\domain\value_objects\gamification.py:177` — `DB-də (reward_redemptions) bu dəyərlər migration 010 ilə əlavə olunur;`
  - `src\infrastructure\persistence\catalog_repositories.py:607` — `"""rewards + reward_redemptions (migration 010 sütunları ilə)."""`
  - `src\infrastructure\persistence\catalog_repositories.py:642` — `FROM reward_redemptions`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `reward_id` | `UUID` | XEYR | `—` | `rewards(id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `points_spent` | `INTEGER` | XEYR | `—` | — |  |
| `approved_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `approved_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `status` | `redemption_status` | XEYR | `'REQUESTED'` | — | Mübadilənin vəziyyəti (bölmə 6). REQUESTED/APPROVED/FULFILLED xalları BLOKLAYIR — işçi eyni xalı iki mükafata xərcləyə bilməz. REJECTED xalı geri açır. _(əlavə: database\migrations\010_reward_redemption_status.sql:60)_ |
| `decision_note` | `TEXT` | bəli | `—` | — | _(əlavə: database\migrations\010_reward_redemption_status.sql:60)_ |
| `fulfilled_at` | `TIMESTAMPTZ` | bəli | `—` | — | _(əlavə: database\migrations\010_reward_redemption_status.sql:60)_ |
| `reward_name_snapshot` | `TEXT` | bəli | `—` | — | _(əlavə: database\migrations\010_reward_redemption_status.sql:60)_ |

**İndekslər:**

- `idx_redemptions_holding` (employee_id) WHERE status IN ('REQUESTED', 'APPROVED', 'FULFILLED') — `database\migrations\010_reward_redemption_status.sql:108`
- `idx_redemptions_pending` (tenant_id, created_at DESC) WHERE status = 'REQUESTED' — `database\migrations\010_reward_redemption_status.sql:103`

### `rewards`

*Mənbə:* `database\schema.sql:1183`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **18** istinad.
- SQL əməliyyatları: `FROM` ×3, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\presentation\controllers\screen_data.py` (6), `src\infrastructure\persistence\catalog_repositories.py` (4), `src\presentation\screens\group_f.py` (3), `src\application\use_cases\sales_points.py` (2)
- Nümunə istifadə:
  - `src\application\use_cases\sales_points.py:161` — `rewards: RewardRepository,`
  - `src\application\use_cases\sales_points.py:182` — `self._rewards = rewards`
  - `src\infrastructure\persistence\catalog_repositories.py:607` — `"""rewards + reward_redemptions (migration 010 sütunları ilə)."""`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `name_az` | `TEXT` | XEYR | `—` | — |  |
| `cost_points` | `INTEGER` | XEYR | `—` | — |  |
| `stock` | `INTEGER` | bəli | `—` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

### `saga_instances`

*Mənbə:* `database\schema.sql:1310`

**Təyinat (`COMMENT ON TABLE`):** PENDING_RECONCILIATION sistemin ən ciddi məlumat-bütövlüyü vəziyyətidir — e-poçt fallback kanalı ilə bildirilir və heç vaxt sükutla qeyd olunmur (bölmə 1 və 7).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `saga_id` | `UUID` | bəli | `—` | — | **PK**  |
| `tenant_id` | `UUID` | bəli | `—` | `license_tenants(tenant_id)` |  |
| `saga_name` | `TEXT` | XEYR | `—` | — |  |
| `status` | `saga_status` | XEYR | `—` | — |  |
| `compensation_outcome` | `TEXT` | bəli | `—` | — |  |
| `failed_step` | `TEXT` | bəli | `—` | — |  |
| `error_message` | `TEXT` | bəli | `—` | — |  |
| `correlation_id` | `UUID` | bəli | `—` | — |  |
| `step_log` | `JSONB` | XEYR | `'[]'::JSONB` | — |  |
| `started_at` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `finished_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `reconciled_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `reconciled_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `reconciliation_note` | `TEXT` | bəli | `—` | — |  |

**İndekslər:**

- `idx_saga_pending` (tenant_id, status) WHERE status = 'PENDING_RECONCILIATION' — `database\schema.sql:1327`

### `sales_transactions`

*Mənbə:* `database\schema.sql:1113`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **24** istinad.
- SQL əməliyyatları: `FROM` ×4, `UPDATE` ×2, `INSERT INTO` ×1, `JOIN` ×1
- Ən çox toxunan modullar: `src\infrastructure\erp\sales.py` (8), `src\application\use_cases\sales_review_queue.py` (3), `src\domain\value_objects\erp.py` (3), `src\infrastructure\persistence\benchmark_repository.py` (2)
- Nümunə istifadə:
  - `src\application\use_cases\erp_connection.py:360` — `sales_transactions sətirləri öz store_id-sini artıq saxlayır, ona`
  - `src\application\use_cases\sales_review_queue.py:110` — `"""sales_transactions üzərində növbə əməliyyatları."""`
  - `src\application\use_cases\sales_review_queue.py:273` — `entity_type="sales_transactions",`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `server_id` | `UUID` | XEYR | `—` | `erp_servers(id)` |  |
| `one_c_seller_id` | `TEXT` | XEYR | `—` | — |  |
| `one_c_store_code` | `TEXT` | XEYR | `—` | — |  |
| `one_c_document_id` | `TEXT` | XEYR | `—` | — |  |
| `employee_id` | `UUID` | bəli | `—` | `employees(id)` |  |
| `store_id` | `UUID` | bəli | `—` | `stores(id)` |  |
| `gross_amount` | `NUMERIC(14,` | XEYR | `—` | — |  |
| `transaction_date` | `DATE` | XEYR | `—` | — |  |
| `confidence` | `match_confidence` | XEYR | `'UNASSIGNED'` | — | Mətn-əsaslı ad uyğunlaşdırması YALNIZ fallback-dır; nəticə LOW_CONFIDENCE_MATCH kimi işarələnib "Təyin Olunmamış / Şübhəli Uyğunlaşma" növbəsinə düşür (bölmə 6). |
| `matched_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `matched_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |
| `match_reason` | `TEXT` | bəli | `—` | — | _(əlavə: database\migrations\004_erp_connector.sql:85)_ |
| `one_c_seller_name` | `TEXT` | bəli | `—` | — | _(əlavə: database\migrations\004_erp_connector.sql:85)_ |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (server_id, one_c_document_id)`

**İndekslər:**

- `idx_sales_employee_date` (employee_id, transaction_date) — `database\schema.sql:1136`
- `idx_sales_review_queue` (tenant_id, confidence) WHERE confidence IN ('LOW_CONFIDENCE_MATCH', 'UNASSIGNED') — `database\schema.sql:1133`

### `scheduled_job_runs`

*Mənbə:* `database\schema.sql:3371`

*Təkrar tərif:* `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:226`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **1** istinad.
- SQL əməliyyatları: birbaşa SQL feli tapılmadı
- Ən çox toxunan modullar: `src\infrastructure\persistence\connection.py` (1)
- Nümunə istifadə:
  - `src\infrastructure\persistence\connection.py:104` — `"scheduled_job_runs",`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `BIGSERIAL` | bəli | `—` | — | **PK**  |
| `job_name` | `TEXT` | XEYR | `—` | — |  |
| `started_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `finished_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `affected_rows` | `INTEGER` | bəli | `—` | — |  |
| `succeeded` | `BOOLEAN` | bəli | `—` | — |  |
| `error_message` | `TEXT` | bəli | `—` | — |  |

**İndekslər:**

- `idx_job_runs_name_time` (job_name, started_at DESC) — `database\schema.sql:3381`
- `idx_job_runs_name_time` (job_name, started_at DESC) — `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:236`

**Trigger-lər:**

- `trg_scheduled_job_runs_append_only` — BEFORE DELETE → `enforce_append_only()` — `database\schema.sql:3391`
- `trg_scheduled_job_runs_append_only` — BEFORE DELETE → `enforce_append_only()` — `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:319`

### `schema_migrations`

*Mənbə:* `database\migrations\061_schema_migration_ledger.sql:51`

**Təyinat (`COMMENT ON TABLE`):** Tətbiq olunmuş miqrasiyaların reyestri (migrations/061). Sətirləri `scripts/apply_migrations.py` yazır; miqrasiya faylları özlərini QEYD ETMİR — bax faylın başlığı.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `filename` | `TEXT` | bəli | `—` | — | **PK**  |
| `checksum` | `TEXT` | XEYR | `—` | — | Faylın SHA-256 hash-ı. Tətbiqdən sonra fayl redaktə olunarsa, icraçı fərqi görüb XƏBƏRDARLIQ edir — eyni ad altında müxtəlif sxem ən çətin aşkarlanan uyğunsuzluqdur. |
| `applied_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `applied_by` | `TEXT` | XEYR | `current_user` | — |  |
| `duration_ms` | `INTEGER` | bəli | `—` | — | İcra müddəti. Yavaşlayan miqrasiya növbəti quraşdırmada taymauta düşməzdən ƏVVƏL görünməlidir. |

### `security_events`

*Mənbə:* `database\schema.sql:1338`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **64** istinad.
- SQL əməliyyatları: `FROM` ×4, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\application\use_cases\authentication.py` (16), `src\presentation\composition.py` (10), `src\application\use_cases\face_control.py` (7), `src\presentation\controllers\kiosk.py` (6)
- Nümunə istifadə:
  - `src\application\use_cases\authentication.py:25` — `* hər cəhdin security.log-a və security_events-ə yazılması;`
  - `src\application\use_cases\authentication.py:268` — `security_events: SecurityEventRepository,`
  - `src\application\use_cases\authentication.py:275` — `# bağlanmalıdır (src.shared.security_events) — bax portun öz`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `BIGSERIAL` | bəli | `—` | — | **PK**  |
| `tenant_id` | `UUID` | bəli | `—` | `license_tenants(tenant_id)` |  |
| `occurred_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `event_type` | `TEXT` | XEYR | `—` | — |  |
| `employee_id` | `UUID` | bəli | `—` | `employees(id)` |  |
| `username_attempt` | `CITEXT` | bəli | `—` | — |  |
| `ip_address` | `INET` | bəli | `—` | — |  |
| `machine_name` | `TEXT` | bəli | `—` | — |  |
| `details` | `JSONB` | bəli | `—` | — |  |
| `username_attempt` | `CITEXT` | bəli | `—` | — | _(əlavə: database\migrations\001_username_auth.sql:179)_ |

**İndekslər:**

- `idx_security_events_employee` (employee_id, occurred_at DESC) — `database\schema.sql:1353`
- `idx_security_events_time` (tenant_id, occurred_at DESC) — `database\schema.sql:1351`

**Trigger-lər:**

- `trg_security_events_append_only` — BEFORE UPDATE → `enforce_append_only()` — `database\schema.sql:3058`

### `shift_assignments`

*Mənbə:* `database\schema.sql:564`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **31** istinad.
- SQL əməliyyatları: `FROM` ×9, `JOIN` ×2, `INSERT INTO` ×1, `DELETE FROM` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\config_repositories.py` (9), `src\application\use_cases\open_shift_market.py` (3), `src\domain\entities\shift.py` (3), `src\application\use_cases\shift_scheduling.py` (2)
- Nümunə istifadə:
  - `src\application\use_cases\export_preflight.py:25` — `record_correction() attendance_records/shift_assignments cədvəllərinə`
  - `src\application\use_cases\open_shift_market.py:702` — `#    source=SHIFT_SWAP seçilib, ADMIN_MATRIX yox: shift_assignments.`
  - `src\application\use_cases\open_shift_market.py:764` — `# shift_assignments-ə keçmiş gün yazılar və gecikmə hesablaması`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `shift_date` | `DATE` | XEYR | `—` | — |  |
| `work_mode_id` | `UUID` | bəli | `—` | `work_modes(id)` |  |
| `is_off_day` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `assigned_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `source` | `TEXT` | XEYR | `'ADMIN_MATRIX'` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (employee_id, shift_date)`
- `CONSTRAINT chk_shift_mode CHECK ((is_off_day AND work_mode_id IS NULL) OR (NOT is_off_day AND work_mode_id IS NOT NULL))`

**İndekslər:**

- `idx_shift_date` (shift_date) — `database\schema.sql:587`
- `idx_shift_employee_date` (employee_id, shift_date DESC) — `database\schema.sql:588`

**Trigger-lər:**

- `trg_shift_assignments_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:584`

### `shift_handoff_notes`

*Mənbə:* `database\migrations\099_shift_handoff_and_break_glass.sql:68`

**Təyinat (`COMMENT ON TABLE`):** Faza 5.3 (v2backlog.md): növbəni təhvil verən işçinin növbəti işçiyə qoyduğu qeyd (açıq tapşırıqlar, kassa vəziyyəti). Görünmə pəncərəsi SÜTUN DEYİL — Root parametri (SHIFT_HANDOFF_VISIBILITY_HOURS) oxuma anında tətbiq olunur (migrations/099).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `author_employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `note` | `TEXT` | XEYR | `—` | — |  |
| `work_date` | `DATE` | XEYR | `—` | — |  |
| `acknowledged_by` | `UUID` | bəli | `—` | `employees(id)` | Qeydi görüb qəbul edən növbəti işçi. NULL = hələ oxunmayıb. Sətir heç vaxt silinmir — kimin təhvil aldığı təhvil-qəbulun özü qədər faktdır. |
| `acknowledged_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_handoff_ack CHECK ((acknowledged_by IS NULL AND acknowledged_at IS NULL) OR (acknowledged_by IS NOT NULL AND acknowledged_at IS NOT NULL))`

**İndekslər:**

- `idx_handoff_store_date` (tenant_id, store_id, work_date DESC) — `database\migrations\099_shift_handoff_and_break_glass.sql:127`
- `idx_handoff_unacknowledged` (tenant_id, store_id, created_at DESC) WHERE acknowledged_at IS NULL — `database\migrations\099_shift_handoff_and_break_glass.sql:123`

**Trigger-lər:**

- `trg_server_created_at_handoff_notes` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\099_shift_handoff_and_break_glass.sql:131`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\099_shift_handoff_and_break_glass.sql:116`

### `shift_swap_requests`

*Mənbə:* `database\schema.sql:592`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **11** istinad.
- SQL əməliyyatları: `FROM` ×1, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\application\use_cases\shift_scheduling.py` (4), `src\infrastructure\persistence\workflow_repositories.py` (4), `src\domain\entities\shift.py` (2), `src\domain\interfaces\ports.py` (1)
- Nümunə istifadə:
  - `src\application\use_cases\shift_scheduling.py:774` — `entity_type="shift_swap_requests",`
  - `src\application\use_cases\shift_scheduling.py:848` — `entity_type="shift_swap_requests",`
  - `src\application\use_cases\shift_scheduling.py:898` — `entity_type="shift_swap_requests",`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `target_date` | `DATE` | XEYR | `—` | — |  |
| `requested_mode_id` | `UUID` | bəli | `—` | `work_modes(id)` |  |
| `reason` | `TEXT` | XEYR | `—` | — |  |
| `status` | `shift_swap_status` | XEYR | `'PENDING_APPROVAL'` | — |  |
| `manager_note` | `TEXT` | bəli | `—` | — |  |
| `manager_id` | `UUID` | bəli | `—` | `employees(id)` |  |
| `decided_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `decision_reason` | `TEXT` | bəli | `—` | — |  |
| `decided_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_swap_decision CHECK ((status = 'PENDING_APPROVAL' AND decided_by IS NULL) OR (status <> 'PENDING_APPROVAL' AND decided_by IS NOT NULL))`

**İndekslər:**

- `idx_swap_pending` (tenant_id, status) WHERE status = 'PENDING_APPROVAL' — `database\schema.sql:613`

### `staffing_pattern_suggestions`

*Mənbə:* `database\migrations\019_shift_intelligence_tables.sql:64`

**Təyinat (`COMMENT ON TABLE`):** #13 — "Bu mağaza son N həftədə çərşənbə günləri orta hesabla neçə işçi ilə işləyib?" TƏKLİFİ. Mənbə YALNIZ KompasOS-un öz Attendance/Shift tarixçəsidir (1C satış datası QƏSDƏN İŞLƏDİLMİR — struktur qərar D). Bu, TƏLƏB proqnozu deyil, keçmiş nümunənin təkrarıdır: zəif siqnal, heç vaxt avtomatik təyinetmə səbəbi ola bilməz.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` | Təklifin aid olduğu mağaza. |
| `weekday` | `SMALLINT` | XEYR | `—` | — | ISO həftə günü: 1 = Bazar ertəsi … 7 = Bazar. SQL `EXTRACT(ISODOW)`, Python `date.isoweekday()` ilə uyğundur — `EXTRACT(DOW)` (0 = Bazar) İŞLƏDİLMİR. |
| `avg_historical_headcount` | `NUMERIC(5,` | XEYR | `—` | — | Həmin həftə günündə faktiki işləmiş işçilərin ortası (kəsr ola bilər — məs. 8 həftənin 3-ündə 2, 5-ində 3 nəfər → 2.63). |
| `based_on_weeks` | `SMALLINT` | XEYR | `—` | — | Ortanın neçə həftəlik pəncərədən çıxdığı. Pəncərənin uzunluğu Root parametridir (`system_limits`), burada YALNIZ faktiki dəyər saxlanılır. |
| `calculated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu hesablama anı (tz-aware) — köhnəlmiş təklif xəbərdarlıqla göstərilir. |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |
| `campaign_adjusted_headcount` | `NUMERIC(5,` | bəli | `—` | — | Faza 6.4 (v2backlog.md): kampaniya günləri `STAFFING_CAMPAIGN_WEIGHT_ MULTIPLIER` çarpanı ilə ağırlaşdırılmış orta. `NULL` = pəncərədə kampaniya günü OLMAYIB (sıfır DEYİL — sual mənasızdır). `avg_historical_headcount` TOXUNULMUR: onun mənası «faktiki orta»dır və çəkili rəqəmi ora yazmaq həmin tərifi |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, store_id, weekday)`

**İndekslər:**

- `idx_staffing_suggestions_store` (store_id, weekday) — `database\migrations\019_shift_intelligence_tables.sql:94`

**Trigger-lər:**

- `trg_staffing_suggestions_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\019_shift_intelligence_tables.sql:90`

### `store_face_throttle`

*Mənbə:* `database\migrations\086_store_face_throttle.sql:68`

**Təyinat (`COMMENT ON TABLE`):** AF-2: 1:N ÜZLƏ girişin TERMİNAL sayğacı — `store_pin_throttle`-dan AYRI. Ortaq sayğac zamanı kameraya baxan kənar şəxs bütün mağazanın PIN girişini dayandıra bilirdi (xidmətdən imtina). Hədd hər iki kanal üçün EYNİ `KIOSK_STORE_PIN_*` açarlarındandır (migrations/086).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `machine_key` | `TEXT` | XEYR | `—` | — | Windows `MachineGuid`-in SHA-256 heşi (`MachineIdentityHash`) — admin hüququ olmadan dəyişdirilə BİLMƏZ. `store_id` açar kimi SEC-05-ə görə RƏDD EDİLİB (bax migrations/075). |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` | SON GÖRÜLƏN mağaza — AÇARIN HİSSƏSİ DEYİL. Üz yolunda klon-aşkarlaması APARILMIR (o, PIN yolunda qalır), sütun diaqnostika üçün saxlanılır: «bu terminal hansı mağazada idi?». |
| `failed_count` | `INTEGER` | XEYR | `0` | — | Cari (SABİT) pəncərədəki uğursuz 1:N ÜZ cəhdlərinin sayı. Uğurlu girişdə SIFIRLANMIR (075 ilə eyni qərar: sıfırlama olsaydı hücumçu N-1 cəhddən sonra qanuni girişi gözləyib sayğacı pulsuz təmizləyərdi). |
| `window_started_at` | `TIMESTAMPTZ` | bəli | `—` | — | Sayğacın YIĞILMAĞA başladığı AN — SERVER vaxtı, trigger məcbur edir (TIME-1). Domen qatına ÇATMIR. |
| `locked_until` | `TIMESTAMPTZ` | bəli | `—` | — | Bu andan ƏVVƏL yeni ÜZ cəhdi RƏDD edilməlidir. `NULL` = bloklanmayıb. PIN girişi BU sütundan ASILI DEYİL — AF-2-nin bütün mahiyyəti budur. |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | TIME-1: hər yazıda server vaxtına ŞƏRTSİZ məcbur edilir (diaqnostika). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `PRIMARY KEY (tenant_id, machine_key)`

**Trigger-lər:**

- `trg_store_face_throttle_lockout` — BEFORE INSERT OR UPDATE → `enforce_store_face_throttle_lockout()` — `database\migrations\086_store_face_throttle.sql:194`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\086_store_face_throttle.sql:118`

### `store_pin_throttle`

*Mənbə:* `database\migrations\075_store_pin_throttle.sql:252`

**Təyinat (`COMMENT ON TABLE`):** SEC-01/SEC-05: TERMİNAL (maşın) səviyyəli PIN throttle — PIN anonim olduğu üçün işçi-başına lockout mümkün deyil, açar isə `store_id` YOX (admin-siz dəyişdirilə bilər), `machine_key`-dir (migrations/075). Sətir "ilk uğursuz cəhd"də UPSERT ilə yaranır, əvvəlcədən doldurulmur.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `machine_key` | `TEXT` | XEYR | `—` | — | Windows `MachineGuid`-in SHA-256 heşi (`MachineIdentityHash`, `device_identity.py`) — ADMİN HÜQUQU olmadan dəyişdirilə BİLMƏZ. `store_id` (mühit dəyişəni, admin-siz dəyişdirilə bilər) SEC-05 audit tapıntısına görə RƏDD EDİLDİ. |
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` | SON GÖRÜLƏN mağaza — AÇARIN HİSSƏSİ DEYİL VƏ FİLTR ÜÇÜN DEYİL. YALNIZ klon-aşkarlaması üçün: sysprep edilməmiş klon disk imicində N maşın eyni `machine_key`-i daşıya bilər (`docs/build_and_release.md`-ə bax) — bu sütunun dəyişməsi `PinHandshakeUseCase`-ə `SUSPECTED_CLONED_ MACHINE_GUID` siqnalı veri |
| `failed_count` | `INTEGER` | XEYR | `0` | — | Cari (SABİT) pəncərədəki ardıcıl uğursuz PIN cəhdi sayı. Uğurlu girişdə SIFIRLANMIR (qəsdən — bax modul başlığı, "PƏNCƏRƏ MODELİ") — YALNIZ pəncərə vaxtı ötəndə təbii sıfırlanır. |
| `window_started_at` | `TIMESTAMPTZ` | bəli | `—` | — | Sayğacın YIĞILMAĞA başladığı AN — SERVER vaxtı, trigger tərəfindən məcbur edilir (TIME-1). `KIOSK_STORE_PIN_LOCKOUT_MINUTES` qədər vaxt ötübsə sayğac YENİDƏN başlayır. Domen qatına ÇATMIR (`TerminalPinThrottle` bu sahəni daşımır) — YALNIZ DB-daxili hesablama üçündür. |
| `locked_until` | `TIMESTAMPTZ` | bəli | `—` | — | Bu andan ƏVVƏL yeni PIN cəhdi RƏDD edilməlidir. `NULL` = bloklanmayıb. Dəyər trigger tərəfindən `now() + KIOSK_STORE_PIN_LOCKOUT_MINUTES` kimi HESABLANIR — repository-nin göndərdiyi HƏR HANSI dəyər nəzərə alınmır. |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | TIME-1: hər yazıda server vaxtına ŞƏRTSİZ məcbur edilir (diaqnostika — "bu sətir SON DƏFƏ NƏ VAXT toxunulub"). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `PRIMARY KEY (tenant_id, machine_key)`

**Trigger-lər:**

- `trg_store_pin_throttle_lockout` — BEFORE INSERT OR UPDATE → `enforce_store_pin_throttle_lockout()` — `database\migrations\075_store_pin_throttle.sql:434`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\075_store_pin_throttle.sql:309`

### `store_server_mapping`

*Mənbə:* `database\schema.sql:1101`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **11** istinad.
- SQL əməliyyatları: `FROM` ×2, `INSERT INTO` ×1, `DELETE FROM` ×1
- Ən çox toxunan modullar: `src\infrastructure\erp\servers.py` (4), `src\infrastructure\erp\matching.py` (3), `src\application\use_cases\erp_connection.py` (2), `src\domain\value_objects\erp.py` (1)
- Nümunə istifadə:
  - `src\application\use_cases\erp_connection.py:112` — `"""store_server_mapping sətri — ekranın göstərdiyi forma."""`
  - `src\application\use_cases\erp_connection.py:123` — `"""store_server_mapping — mağaza ↔ 1C server bağlantısı (bölmə 7)."""`
  - `src\domain\value_objects\erp.py:57` — `olunur: sənəddəki mağaza kodu ƏVVƏLCƏ store_server_mapping (server_id +`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `store_id` | `UUID` | XEYR | `—` | `stores(id)` |  |
| `server_id` | `UUID` | XEYR | `—` | `erp_servers(id)` |  |
| `one_c_store_code` | `TEXT` | XEYR | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `PRIMARY KEY (store_id, server_id)`

**İndekslər:**

- `idx_store_server_mapping_code` (server_id, one_c_store_code) — `database\migrations\004_erp_connector.sql:134`

### `store_templates`

*Mənbə:* `database\migrations\037_field_reports_and_hr_operations.sql:857`

**Təyinat (`COMMENT ON TABLE`):** #29 — Yeni mağazanın adlandırılmış konfiqurasiya şablonu. Şablon mənbə mağazadan MÜSTƏQİLDİR: mənbə silinsə `based_on_store_id` NULL olur, şablonun özü qalır.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK** Sətir identifikatoru. |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` | Kirayəçi izolyasiyası — RLS açarı. |
| `name` | `TEXT` | XEYR | `—` | — | Şablonun adı (kirayəçi daxilində unikal) — istifadəçi onu bu adla seçir. |
| `based_on_store_id` | `UUID` | bəli | `—` | `stores(id)` | Nümunə götürülmüş mağaza. NULL = mənbə mağaza artıq yoxdur (SET NULL) və ya şablon sıfırdan qurulub. Şablonun dəyəri `config_snapshot`-dadır. |
| `config_snapshot` | `JSONB` | XEYR | `—` | — | Şablonun ayar toplusu (JSONB obyekt). Sabit sütun siyahısı rədd edildi: hər yeni ayar miqrasiya tələb edərdi və köhnə şablonlar həmin sütunu boş daşıyardı (`dashboard_layout` və `ratings_json` ilə eyni qərar). Boş obyekt QADAĞANDIR — parametrsiz şablon sükutla mənasızdır. |
| `created_by` | `UUID` | bəli | `—` | `employees(id)` | Şablonu yaradan şəxs. |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — | Soft delete: FALSE = yeni mağaza üçün seçilmir; sətir SİLİNMİR, çünki mövcud mağazaların ayarlarının mənbəyi odur. |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — | Söndürülmə anı (tz-aware). |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Yaradılma anı (tz-aware). |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | Sonuncu dəyişiklik anı (trigger). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, name)`
- `CONSTRAINT chk_store_template_deactivation CHECK (is_active OR deactivated_at IS NOT NULL)`

**Trigger-lər:**

- `trg_store_templates_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\037_field_reports_and_hr_operations.sql:895`

### `stores`

*Mənbə:* `database\schema.sql:232`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **236** istinad.
- SQL əməliyyatları: `FROM` ×41, `JOIN` ×9, `INSERT INTO` ×1, `UPDATE` ×1
- Ən çox toxunan modullar: `src\presentation\controllers\screen_data.py` (25), `src\presentation\composition.py` (18), `src\presentation\app.py` (15), `src\application\use_cases\first_run_setup.py` (13)
- Nümunə istifadə:
  - `src\application\use_cases\bulk_operations.py:129` — `first_run_setup.py) insan-oxunaqlı kodu (stores.code) UUID-ə çevirir —`
  - `src\application\use_cases\bulk_operations.py:154` — `StoreTemplateUseCase.capture() mənbə mağazanın stores sətrinə HEÇ VAXT`
  - `src\application\use_cases\bulk_operations.py:418` — `stores: StoreWriter,`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `code` | `TEXT` | XEYR | `—` | — |  |
| `name` | `TEXT` | XEYR | `—` | — |  |
| `brand` | `TEXT` | XEYR | `—` | — |  |
| `address` | `TEXT` | bəli | `—` | — |  |
| `timezone` | `TEXT` | XEYR | `'Asia/Baku'` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `technical_contact_employee_id` | `UUID` | bəli | `—` | `employees(id)` | Faza 5.2 (v2backlog.md): Kiosk/POS aparat-nasazlığı bildirişinin göndəriləcəyi KONKRET texniki-məsul şəxs. İSTƏYƏ-BAĞLI (NULL = bildiriş System Health Monitor-un mövcud defolt kanalına gedir). ON DELETE SET NULL: məsul şəxs deaktiv/silinsə (praktikada soft delete) mağaza sətri yetim qalmamalıdır (mi |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, code)`

**İndekslər:**

- `idx_stores_tenant` (tenant_id) WHERE is_active — `database\schema.sql:250`

**Trigger-lər:**

- `trg_stores_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:247`

### `support_chat_throttle`

*Mənbə:* `database\migrations\090_support_chat_throttle.sql:60`

**Təyinat (`COMMENT ON TABLE`):** Faza 12.1 (v2backlog.md): dəstək-çat mesaj sürəti sayğacı. `store_pin_ throttle`-un GENİŞLƏNMƏSİ DEYİL — açar İSTİFADƏÇİ-mərkəzlidir (o, TERMİNAL-mərkəzlidir), bax fayl başlığı. `PENDING_VERIFICATION` kimi status YOXDUR: bu, sadəcə sayğacdır, iş axını deyil (migrations/090).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `employee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `message_count` | `INTEGER` | XEYR | `0` | — | Cari SABİT 1-dəqiqəlik pəncərədəki mesaj sayı. `store_face_throttle` ilə eyni qərar: uğurlu (bloklanmamış) mesajda da SIFIRLANMIR — pəncərə YALNIZ vaxt bitəndə sıfırlanır (aşağı trigger). |
| `window_started_at` | `TIMESTAMPTZ` | bəli | `—` | — | Pəncərənin YIĞILMAĞA başladığı AN — SERVER vaxtı, trigger məcbur edir (TIME-1). Domen qatına ÇATMIR. |
| `locked_until` | `TIMESTAMPTZ` | bəli | `—` | — | Bu andan ƏVVƏL yeni dəstək mesajı RƏDD edilməlidir. NULL = bloklanmayıb. |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — | TIME-1: hər yazıda server vaxtına ŞƏRTSİZ məcbur edilir (diaqnostika). |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `PRIMARY KEY (tenant_id, employee_id)`

**Trigger-lər:**

- `trg_support_chat_throttle_lockout` — BEFORE INSERT OR UPDATE → `enforce_support_chat_throttle_lockout()` — `database\migrations\090_support_chat_throttle.sql:172`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\090_support_chat_throttle.sql:97`

### `support_messages`

*Mənbə:* `database\schema.sql:1468`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **30** istinad.
- SQL əməliyyatları: `FROM` ×8, `UPDATE` ×2, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\support_repositories.py` (10), `src\application\use_cases\support_chat.py` (6), `src\infrastructure\licensing\developer_directory.py` (5), `src\presentation\composition.py` (2)
- Nümunə istifadə:
  - `src\application\use_cases\developer_console.py:13` — `support_messages) Faza 3-də mövcuddur və TƏKRAR YAZILMIR (spesifikasiya:`
  - `src\application\use_cases\support_chat.py:29` — `EYNİ support_tickets/support_messages cədvəllərini OXUYUR, amma`
  - `src\application\use_cases\support_chat.py:41` — `Səbəb: mesajın ÖZÜ artıq support_messages-də saxlanılır (kim, nə vaxt, nə`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `ticket_id` | `UUID` | XEYR | `—` | `support_tickets(id)` |  |
| `sender_id` | `UUID` | bəli | `—` | `employees(id)` |  |
| `is_from_developer` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `body` | `TEXT` | XEYR | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `telegram_ref` | `TEXT` | bəli | `—` | — | Telegram mesajındakı `#msg_XXXX` istinadı — reply yönləndirməsi üçün (migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:116)_ |
| `telegram_message_id` | `BIGINT` | bəli | `—` | — | Telegram-ın öz mesaj nömrəsi; reply-də ƏSAS uyğunlaşdırma açarıdır. _(əlavə: database\migrations\068_support_channels_telegram.sql:116)_ |
| `telegram_sent_at` | `TIMESTAMPTZ` | bəli | `—` | — | Telegram-a göndərilmə anı. NULL = göndərilməyib (ekranda sinxronluq göstəricisi məhz buna baxır). _(əlavə: database\migrations\068_support_channels_telegram.sql:116)_ |
| `from_telegram` | `BOOLEAN` | XEYR | `FALSE` | — | Cavab Telegram-dan REPLY ilə gəldi. `is_from_developer` ilə qarışdırma: o, MƏNBƏ tərəfi (cavablayan), bu isə GİRİŞ YOLUdur — ekran işçiyə cavabın haradan yazıldığını göstərir (migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:116)_ |
| `attachment_ref` | `TEXT` | bəli | `—` | — | Drive istinadı (`StorageReference` mətni) — şəkil yükləndikdən sonra fon işçisi yazır (migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:116)_ |
| `attachment_name` | `TEXT` | bəli | `—` | — | İstifadəçinin gördüyü fayl adı — istinad texniki açardır (migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:116)_ |

**İndekslər:**

- `idx_support_messages_telegram_id` (telegram_message_id) WHERE telegram_message_id IS NOT NULL — `database\migrations\068_support_channels_telegram.sql:159`
- `UNIQUE idx_support_messages_telegram_ref` (telegram_ref) WHERE telegram_ref IS NOT NULL — `database\migrations\068_support_channels_telegram.sql:155`
- `idx_support_messages_ticket` (ticket_id, created_at) — `database\schema.sql:1477`
- `idx_support_messages_unread` (ticket_id, created_at) WHERE is_from_developer — `database\migrations\012_support_read_state.sql:43`

### `support_tickets`

*Mənbə:* `database\schema.sql:1451`

*Təkrar tərif:* `database\migrations\vendor\001_vendor_schema.sql:183`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **32** istinad.
- SQL əməliyyatları: `FROM` ×7, `UPDATE` ×6, `JOIN` ×2, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\support_repositories.py` (18), `src\infrastructure\licensing\developer_directory.py` (4), `src\application\use_cases\support_chat.py` (2), `src\domain\value_objects\support.py` (2)
- Nümunə istifadə:
  - `src\application\use_cases\developer_console.py:327` — `"""Bir support_tickets sətri + sayğacları."""`
  - `src\application\use_cases\support_chat.py:29` — `EYNİ support_tickets/support_messages cədvəllərini OXUYUR, amma`
  - `src\application\use_cases\support_chat.py:324` — `"""support_tickets + support_messages — tenant tərəfi."""`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `opened_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `subject` | `TEXT` | XEYR | `—` | — |  |
| `status` | `ticket_status` | XEYR | `'OPEN'` | — |  |
| `first_response_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `closed_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `customer_last_read_at` | `TIMESTAMPTZ` | bəli | `—` | — | Tenant istifadəçisinin chat panelini son dəfə açdığı an. Bundan SONRA gələn hazırlayıcı mesajları "oxunmamış" sayılır (bölmə 8 badge qaydası). NULL = heç vaxt açılmayıb → bütün hazırlayıcı mesajları oxunmamışdır. _(əlavə: database\migrations\012_support_read_state.sql:33)_ |
| `channel` | `support_channel` | XEYR | `'TECHNICAL'` | — | INTERNAL = şirkətin öz CEO/Admin/HR-ına; TECHNICAL = hazırlayıcıya (+ Telegram). Defolt TECHNICAL — köhnə sətirlər məhz o kanaldandır (migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:74)_ |
| `is_urgent` | `BOOLEAN` | XEYR | `FALSE` | — | İşçinin AÇIQ təcili işarəsi. «YALNIZ TƏCİLİ» Telegram rejimi məhz buna baxır; proqramdakı bölməyə müraciət HƏR halda düşür (migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:106)_ |
| `staff_last_read_at` | `TIMESTAMPTZ` | bəli | `—` | — | Cavablayan tərəfin (CEO/HR/Root) söhbəti son oxuduğu an — «yalnız oxunmamışlar» süzgəci buna baxır (migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:174)_ |
| `resolved_at` | `TIMESTAMPTZ` | bəli | `—` | — | «Həll olundu» anı — avtomatik bağlanma taymerinin başlanğıcı (SUPPORT_AUTO_CLOSE_DAYS, migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:196)_ |
| `waiting_since` | `TIMESTAMPTZ` | bəli | `—` | — | «Gözləmədə» anı — işçiyə xatırlatma taymerinin başlanğıcı (SUPPORT_WAITING_REMINDER_DAYS, migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:196)_ |
| `reminded_at` | `TIMESTAMPTZ` | bəli | `—` | — | Son xatırlatmanın anı — eyni bildirişin hər dövrdə təkrarlanmasını bağlayır (migrations/068). _(əlavə: database\migrations\068_support_channels_telegram.sql:196)_ |

**İndekslər:**

- `idx_support_tickets_channel` (tenant_id, channel, status, updated_at DESC) — `database\migrations\068_support_channels_telegram.sql:84`
- `idx_support_tickets_status_timers` (tenant_id, status, resolved_at, waiting_since) — `database\migrations\068_support_channels_telegram.sql:212`
- `idx_vendor_tickets_tenant` (tenant_id, created_at DESC) — `database\migrations\vendor\001_vendor_schema.sql:194`

**Trigger-lər:**

- `trg_tickets_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:1464`

### `sync_conflicts`

*Mənbə:* `database\schema.sql:1374`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **65** istinad.
- SQL əməliyyatları: `FROM` ×16, `INSERT INTO` ×1, `DELETE FROM` ×1, `UPDATE` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\sync_conflict_repository.py` (13), `src\presentation\app.py` (8), `src\application\use_cases\sync_conflicts.py` (7), `src\presentation\controllers\sync_conflicts.py` (7)
- Nümunə istifadə:
  - `src\application\use_cases\sync_conflicts.py:6` — `infrastructure/offline/sync.py konflikti AŞKARLAYIR və sync_conflicts-ə`
  - `src\application\use_cases\sync_conflicts.py:30` — `Hər üç halda sync_conflicts.local_version/remote_version sütunları`
  - `src\application\use_cases\sync_conflicts.py:58` — `(controllers/sync_conflicts.py bunu istifadəçiyə AÇIQ yazır). İki yol var`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `table_name` | `TEXT` | XEYR | `—` | — |  |
| `record_id` | `UUID` | XEYR | `—` | — |  |
| `local_version` | `JSONB` | XEYR | `—` | — |  |
| `remote_version` | `JSONB` | XEYR | `—` | — |  |
| `detected_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `resolved_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `resolved_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `resolution` | `TEXT` | bəli | `—` | — |  |
| `resolution_note` | `TEXT` | bəli | `—` | — |  |

**İndekslər:**

- `idx_sync_conflicts_open` (tenant_id) WHERE resolved_at IS NULL — `database\schema.sql:1388`

### `system_limits`

*Mənbə:* `database\schema.sql:1209`

**Təyinat (`COMMENT ON TABLE`):** YALNIZ Root (can_manage_system_limits, hardlock_level=1). Bu dəyərlər bütün tenant-ın davranışına təsir etdiyi üçün hər dəyişiklik audit_logs-a düşür.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `limit_key` | `TEXT` | XEYR | `—` | — |  |
| `limit_value` | `TEXT` | XEYR | `—` | — |  |
| `value_type` | `TEXT` | XEYR | `'INTEGER'` | — |  |
| `min_value` | `TEXT` | bəli | `—` | — |  |
| `max_value` | `TEXT` | bəli | `—` | — |  |
| `description_az` | `TEXT` | bəli | `—` | — |  |
| `changed_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `changed_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `PRIMARY KEY (tenant_id, limit_key)`

### `task_evidence`

*Mənbə:* `database\schema.sql:1047`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **5** istinad.
- SQL əməliyyatları: `FROM` ×2, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\catalog_repositories.py` (5)
- Nümunə istifadə:
  - `src\infrastructure\persistence\catalog_repositories.py:22` — `task_evidence sətirləri tasks-dan ayrıdır (bir tapşırıqda bir neçə fayl).`
  - `src\infrastructure\persistence\catalog_repositories.py:254` — `"""tasks + task_evidence."""`
  - `src\infrastructure\persistence\catalog_repositories.py:263` — `ARRAY(SELECT e.file_url FROM task_evidence e`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `task_id` | `UUID` | XEYR | `—` | `tasks(id)` |  |
| `file_url` | `TEXT` | XEYR | `—` | — |  |
| `file_size` | `INTEGER` | bəli | `—` | — |  |
| `mime_type` | `TEXT` | bəli | `—` | — |  |
| `uploaded_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `uploaded_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**İndekslər:**

- `idx_task_evidence_task` (task_id) — `database\schema.sql:1057`

### `tasks`

*Mənbə:* `database\schema.sql:1017`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **68** istinad.
- SQL əməliyyatları: `FROM` ×6, `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\presentation\composition.py` (8), `src\presentation\controllers\kiosk_self_service.py` (7), `src\presentation\controllers\screen_data.py` (6), `src\infrastructure\persistence\catalog_repositories.py` (5)
- Nümunə istifadə:
  - `src\application\use_cases\dashboard_layout.py:170` — `feature_module="tasks",`
  - `src\application\use_cases\field_reports.py:229` — `tasks: TaskWorkflowUseCase,`
  - `src\application\use_cases\field_reports.py:251` — `self._tasks = tasks`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `store_id` | `UUID` | bəli | `—` | `stores(id)` |  |
| `title` | `TEXT` | XEYR | `—` | — |  |
| `description` | `TEXT` | bəli | `—` | — |  |
| `assignee_id` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `assigned_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `deadline` | `TIMESTAMPTZ` | XEYR | `—` | — |  |
| `status` | `task_status` | XEYR | `'OPEN'` | — |  |
| `completed_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `reviewed_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `reviewed_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `reject_reason` | `TEXT` | bəli | `—` | — |  |
| `escalated_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `sync_status` | `sync_status` | XEYR | `'SYNCED'` | — |  |
| `source` | `TEXT` | XEYR | `'ASSIGNED'` | — | Faza 4.2 (v2backlog.md): tapşırığın mənbəyi. `EMPLOYEE_SELF_CORRECTION` = işçi Kamera/Face Control uyğunsuzluğuna öz-düzəliş sorğusu göndərib (`assignee_id == assigned_by`), `ASSIGNED` = adi HR/menecer təyinatı. Sui-istifadə tavanının (`SELF_CORRECTION_REQUEST_WINDOW_DAYS`) sayğac sütunudur (migrati |
| `priority` | `TEXT` | XEYR | `'NORMAL'` | — | `entities/task.py::TaskPriority` — YARADILIŞDA seçilir (`group_f.py` UI), heç bir ekran hazırda sıralamır/filtrləmir, LAKİN bu, TƏSADÜFDƏNDİR DİZAYN QƏRARI DEYİL — sütun olmadan dəyər hər oxunuşda `NORMAL`-a sıfırlanırdı (migrations/098). _(əlavə: database\migrations\098_task_priority_evidence_and_t |
| `requires_evidence` | `BOOLEAN` | XEYR | `TRUE` | — | YARADILIŞDA təyin olunur (`Task.__init__` defoltu `TRUE`). `FALSE` = Faza 4.2 öz-düzəliş sorğusu (`request_self_correction`) — izahat kifayətdir, foto istəyə-bağlıdır. Sütun olmadan `submit_evidence()`-in DB-dən yenidən oxuduğu tapşırıq HƏMİŞƏ `TRUE` görürdü və fotosuz YENİDƏN cəhdi SƏHVƏN bloklayır |
| `submitted_at` | `TIMESTAMPTZ` | bəli | `—` | — | `Task.submit_evidence()`-in möhürlədiyi an — sübutun NƏ VAXT yükləndiyinin tarixçəsi. Sütun olmadan hər oxunuşda `NULL`-a sıfırlanırdı (migrations/098). _(əlavə: database\migrations\098_task_priority_evidence_and_timestamps.sql:53)_ |
| `cancelled_at` | `TIMESTAMPTZ` | bəli | `—` | — | `Task.cancel()`-in möhürlədiyi an — ləğvin tarixçəsi. Sütun olmadan hər oxunuşda `NULL`-a sıfırlanırdı (migrations/098). _(əlavə: database\migrations\098_task_priority_evidence_and_timestamps.sql:53)_ |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_task_reject CHECK (status <> 'REJECTED' OR reject_reason IS NOT NULL)`

**İndekslər:**

- `idx_tasks_assignee` (assignee_id, status) — `database\schema.sql:1042`
- `idx_tasks_overdue` (deadline) WHERE status IN ('OPEN', 'EVIDENCE_SUBMITTED') — `database\schema.sql:1043`

**Trigger-lər:**

- `trg_tasks_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:1039`

### `telegram_config`

*Mənbə:* `database\migrations\068_support_channels_telegram.sql:218`

**Təyinat (`COMMENT ON TABLE`):** Telegram bot konfiqurasiyası — kirayəçi başına bir sətir. Token AES-256-GCM ilə şifrələnir (CHAT-1, migrations/068).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `tenant_id` | `UUID` | bəli | `—` | `license_tenants(tenant_id)` | **PK**  |
| `bot_token_encrypted` | `TEXT` | XEYR | `—` | — |  |
| `chat_id` | `TEXT` | XEYR | `—` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `updated_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Trigger-lər:**

- `trg_telegram_config_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\068_support_channels_telegram.sql:234`

**RLS siyasətləri:**

- `telegram_config_tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\068_support_channels_telegram.sql:239`

### `telegram_config_history`

*Mənbə:* `database\migrations\068_support_channels_telegram.sql:245`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **4** istinad.
- SQL əməliyyatları: `INSERT INTO` ×1
- Ən çox toxunan modullar: `src\application\use_cases\telegram_config.py` (2), `src\infrastructure\persistence\telegram_repositories.py` (2)
- Nümunə istifadə:
  - `src\application\use_cases\telegram_config.py:23` — `«Botu Dəyiş» köhnə sətri telegram_config_history-ə köçürür. Səbəb: bot`
  - `src\application\use_cases\telegram_config.py:107` — `"""telegram_config + telegram_config_history (migrations/068).`
  - `src\infrastructure\persistence\telegram_repositories.py:1` — `"""telegram_config + telegram_config_history (CHAT-1 Faza 3, migrations/068).`

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `bot_token_encrypted` | `TEXT` | XEYR | `—` | — |  |
| `chat_id` | `TEXT` | XEYR | `—` | — |  |
| `replaced_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `replaced_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**RLS siyasətləri:**

- `telegram_config_history_tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\068_support_channels_telegram.sql:257`

### `tenant_branding`

*Mənbə:* `database\migrations\064_tenant_branding.sql:52`

**Təyinat (`COMMENT ON TABLE`):** Kirayəçinin vizual kimliyi (migrations/064, TENANT-1 Faza 2). YALNIZ görünüş: funksionallıq, təhlükəsizlik qaydaları və RBAC buradan DƏYİŞMİR — bax fayl başlığındakı qəti sərhəd.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `tenant_id` | `UUID` | bəli | `—` | `license_tenants(tenant_id)` | **PK**  |
| `company_name` | `TEXT` | XEYR | `''` | — |  |
| `logo_png` | `BYTEA` | bəli | `—` | — | İstəyə bağlı PNG (≤256 KB). NULL = defolt KompasOS loqosu. Drive-da DEYİL, çünki Drive bağlantısı istəyə bağlıdır və loqo açılış ekranında lazımdır. |
| `accent_color` | `TEXT` | bəli | `—` | — | İstəyə bağlı `#RRGGBB`. NULL = defolt Amber. Kontrast qapısından keçmir — yoxlama tətbiq qatındadır (value_objects/branding.py). |
| `updated_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Trigger-lər:**

- `trg_server_created_at_branding` — BEFORE INSERT → `enforce_server_created_at()` — `database\migrations\064_tenant_branding.sql:98`
- `trg_tenant_branding_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\064_tenant_branding.sql:93`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\064_tenant_branding.sql:123`

### `tenant_check_ins`

*Mənbə:* `database\migrations\005_license_client.sql:41`

**Təyinat (`COMMENT ON TABLE`):** Dövri check-in telemetriyası (bölmə 8). YALNIZ sayğaclar — işçi PII-si heç bir halda uzaqdan çıxarılmır. Sərbəst mətn/JSONB sütunu QƏSDƏN yoxdur.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `checked_in_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `app_version` | `TEXT` | bəli | `—` | — |  |
| `active_users` | `INTEGER` | XEYR | `0` | — |  |
| `store_count` | `INTEGER` | XEYR | `0` | — |  |
| `erp_server_count` | `INTEGER` | XEYR | `0` | — |  |
| `pending_sync_count` | `INTEGER` | XEYR | `0` | — |  |

**İndekslər:**

- `idx_check_ins_tenant_time` (tenant_id, checked_in_at DESC) — `database\migrations\005_license_client.sql:56`

**RLS siyasətləri:**

- `tenant_writes_own_check_in` — INSERT
  - `FOR INSERT WITH CHECK (tenant_id = license_scope_tenant_id())`
  - mənbə: `database\migrations\006_license_supabase_only.sql:133`

### `tenant_payments`

*Mənbə:* `database\migrations\vendor\001_vendor_schema.sql:121`

**Təyinat (`COMMENT ON TABLE`):** Ödəniş jurnalı. Düzəliş TERS sətirlə edilir — `UPDATE`/`DELETE` mühasibat izini pozardı (`ON DELETE RESTRICT` də buna görədir).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `tenants(tenant_id)` |  |
| `amount` | `NUMERIC(12,` | XEYR | `—` | — |  |
| `currency` | `TEXT` | XEYR | `'AZN'` | — |  |
| `paid_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `period_start` | `DATE` | XEYR | `—` | — |  |
| `period_end` | `DATE` | XEYR | `—` | — |  |
| `recorded_by` | `UUID` | XEYR | `—` | `vendor_accounts(id)` |  |
| `note` | `TEXT` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `CONSTRAINT chk_payment_period CHECK (period_end >= period_start)`

**İndekslər:**

- `idx_vendor_payments_tenant` (tenant_id, paid_at DESC) — `database\migrations\vendor\001_vendor_schema.sql:135`

**Trigger-lər:**

- `trg_vendor_payments_append_only` — BEFORE UPDATE OR DELETE → `enforce_vendor_append_only()` — `database\migrations\vendor\002_vendor_rls.sql:167`

### `tenants`

*Mənbə:* `database\migrations\vendor\001_vendor_schema.sql:87`

**Təyinat (`COMMENT ON TABLE`):** Abunə reyestri. Müştəri bazasındakı `license_tenants` ilə EYNİ `tenant_id`-ni daşıyır, lakin FK YOXDUR — ayrı bazadır.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | — |  |
| `company_name` | `TEXT` | XEYR | `—` | — |  |
| `license_key` | `TEXT` | XEYR | `—` | — |  |
| `status` | `TEXT` | XEYR | `'ODENIS_GOZLENILIR'` | — |  |
| `last_payment_date` | `DATE` | bəli | `—` | — |  |
| `next_payment_date` | `DATE` | bəli | `—` | — |  |
| `installed_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `last_checkin_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `supabase_ref` | `TEXT` | bəli | `—` | — |  |
| `contact_email` | `TEXT` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**İndekslər:**

- `idx_vendor_tenants_next_payment` (next_payment_date) WHERE status <> 'DEAKTIV' — `database\migrations\vendor\001_vendor_schema.sql:107`
- `idx_vendor_tenants_status` (status) — `database\migrations\vendor\001_vendor_schema.sql:106`

### `user_permission_overrides`

*Mənbə:* `database\schema.sql:359`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **4** istinad.
- SQL əməliyyatları: `DELETE FROM` ×1, `INSERT INTO` ×1, `FROM` ×1
- Ən çox toxunan modullar: `src\infrastructure\persistence\repositories.py` (3), `src\application\use_cases\permission_guards.py` (1)
- Nümunə istifadə:
  - `src\application\use_cases\permission_guards.py:182` — `entity_type="user_permission_overrides",`
  - `src\infrastructure\persistence\repositories.py:660` — `"DELETE FROM user_permission_overrides WHERE user_id = %s AND flag_code <> ALL(%s)",`
  - `src\infrastructure\persistence\repositories.py:666` — `INSERT INTO user_permission_overrides`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `user_id` | `UUID` | XEYR | `—` | — |  |
| `flag_code` | `TEXT` | XEYR | `—` | `permission_flags(code)` |  |
| `effect` | `permission_effect` | XEYR | `—` | — |  |
| `reason` | `TEXT` | bəli | `—` | — |  |
| `granted_by` | `UUID` | XEYR | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `expires_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (user_id, flag_code)`

**İndekslər:**

- `idx_overrides_user` (user_id) — `database\schema.sql:371`

**Trigger-lər:**

- `trg_anti_fraud_override` — BEFORE INSERT OR UPDATE → `enforce_anti_fraud_segregation()` — `database\schema.sql:1698`
- `trg_grantor_owns_flag_override` — BEFORE INSERT OR UPDATE → `enforce_grantor_owns_flag()` — `database\schema.sql:1984`
- `trg_grantor_owns_flag_override` — BEFORE INSERT OR UPDATE → `enforce_grantor_owns_flag()` — `database\migrations\014_self_escalation_db_parity.sql:278`
- `trg_hardlock_override` — BEFORE INSERT OR UPDATE → `enforce_permission_hardlock()` — `database\schema.sql:1802`
- `trg_hierarchy_guard` — BEFORE INSERT OR UPDATE → `enforce_hierarchy_guard()` — `database\schema.sql:2104`
- `trg_root_only_revoke_override` — BEFORE DELETE → `enforce_root_only_flag_revoke()` — `database\schema.sql:2053`
- `trg_root_only_revoke_override` — BEFORE DELETE → `enforce_root_only_flag_revoke()` — `database\migrations\076_root_only_flag_delete_guard.sql:134`
- `trg_self_escalation` — BEFORE INSERT OR UPDATE → `enforce_self_escalation_guard()` — `database\schema.sql:1835`
- `trg_self_escalation` — BEFORE INSERT OR UPDATE → `enforce_self_escalation_guard()` — `database\migrations\014_self_escalation_db_parity.sql:114`

### `user_preferences`

*Mənbə:* `database\schema.sql:502`

**Təyinat (`COMMENT ON TABLE` YOXDUR — İSTİFADƏ YERİNDƏN çıxarılıb):**

- Kodda **27** istinad.
- SQL əməliyyatları: `FROM` ×5, `INSERT INTO` ×4
- Ən çox toxunan modullar: `src\infrastructure\persistence\preferences.py` (11), `src\presentation\app.py` (3), `src\application\use_cases\dashboard_layout.py` (2), `src\presentation\controllers\dashboard_builder.py` (2)
- Nümunə istifadə:
  - `src\application\use_cases\dashboard_layout.py:34` — `GÖRÜNÜRLÜK və XƏTTİ SIRA var idi. Yerləşdirmə user_preferences.`
  - `src\application\use_cases\dashboard_layout.py:447` — `"""İstifadəçi üzrə düzülüşün saxlanması (user_preferences.dashboard_layout)."""`
  - `src\infrastructure\persistence\preferences.py:4` — `user_preferences cədvəlində saxlanılır və NÖVBƏTİ LOGIN-də tətbiq`

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `user_id` | `UUID` | bəli | `—` | `employees(id)` | **PK**  |
| `theme` | `theme_preference` | XEYR | `'SYSTEM'` | — |  |
| `language` | `TEXT` | XEYR | `'az'` | — | i18n arxitektura səviyyəsində hazırdır, lakin ilk buraxılışda YEGANƏ dil Azərbaycan dilidir (bax bölmə 9 və Faza 4). CHECK qəsdən dardır ki, tərcüməsi olmayan dil təsadüfən seçilməsin. |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `dashboard_layout` | `JSONB` | bəli | `—` | — | İstifadəçinin İdarə Paneli düzülüşü — JSONB SƏTİR MASSİVİ. İki format eyni sütunda yaşayır və hər ikisi qanunidir: (1) XƏTTİ — sadə widget açarı ("stat_tiles"), sıra massivin öz sırasıdır; (2) ŞƏBƏKƏ — "acar@setir,sutun,en" (məs. "stat_tiles@0,0,2"). Oxucu formatsız elementi tək sütunlu şəbəkə kimi  |
| `dashboard_updated_at` | `TIMESTAMPTZ` | bəli | `—` | — | _(əlavə: database\migrations\011_dashboard_layout.sql:43)_ |
| `notification_prefs` | `JSONB` | XEYR | `'{}'::jsonb` | — | Bildiriş kanallarının açıq/bağlı vəziyyəti: {"approvals": true, "server_alerts": false, …}. Açar YOXDURSA kanal AÇIQ sayılır — yəni boş obyekt bugünkü davranışdır və heç bir bildiriş sükutla kəsilmir. _(əlavə: database\migrations\058_notification_preferences.sql:38)_ |
| `kiosk_onboarding_done` | `BOOLEAN` | XEYR | `FALSE` | — | Faza 10 (v2backlog.md): Kiosk ilk-istifadə bələdçisinin bu istifadəçi üçün göstərilib-göstərilməməsi. «Keç» də QƏRDDİR — bayraq onsuz da qoyulur, çünki məqsəd məcburiyyət deyil, tanışlıqdır. Sətir yoxdursa «görməyib» sayılır (repo fail-safe oxuyur). _(əlavə: database\migrations\105_kiosk_onboarding. |

**Trigger-lər:**

- `trg_user_preferences_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:515`

### `vendor_accounts`

*Mənbə:* `database\migrations\vendor\001_vendor_schema.sql:57`

**Təyinat (`COMMENT ON TABLE`):** Təchizatçının öz konsol hesabları. Müştəri bazasındakı `employees` ilə HEÇ BİR əlaqəsi yoxdur — ayrı sistem, ayrı baza (bax fayl başlığı).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `email` | `TEXT` | XEYR | `—` | — |  |
| `password_hash` | `TEXT` | XEYR | `—` | — |  |
| `totp_secret` | `TEXT` | bəli | `—` | — | TOTP burada MƏCBURİDİR (bootstrap skripti qurur), tenant tərəfində isə SEC-016 ilə çıxarılıb — səbəb fərqi fayl başlığındadır. |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `last_login_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

### `vendor_audit_logs`

*Mənbə:* `database\migrations\vendor\001_vendor_schema.sql:203`

**Təyinat (`COMMENT ON TABLE`):** APPEND-ONLY (trigger vendor/002-də). Lisenziya söndürmək müştərinin işini dayandırır — səbəbi sonradan dəyişdirilə bilməz.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `vendor_account_id` | `UUID` | bəli | `—` | `vendor_accounts(id)` |  |
| `action` | `TEXT` | XEYR | `—` | — |  |
| `target_tenant_id` | `UUID` | bəli | `—` | — |  |
| `old_value` | `JSONB` | bəli | `—` | — |  |
| `new_value` | `JSONB` | bəli | `—` | — |  |
| `reason` | `TEXT` | bəli | `—` | — |  |
| `occurred_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**İndekslər:**

- `idx_vendor_audit_tenant` (target_tenant_id, occurred_at DESC) — `database\migrations\vendor\001_vendor_schema.sql:214`

**Trigger-lər:**

- `trg_vendor_audit_append_only` — BEFORE UPDATE OR DELETE → `enforce_vendor_append_only()` — `database\migrations\vendor\002_vendor_rls.sql:162`

### `webhook_endpoints`

*Mənbə:* `database\migrations\091_webhook_endpoints.sql:52`

**Təyinat (`COMMENT ON TABLE`):** Faza 12.2 (v2backlog.md): ümumi genişlənmə səthi — hansı hadisə baş verəndə hansı xarici URL-ə çağırış gedəcəyini saxlayır. İNDİ heç bir konkret inteqrasiya YAZILMIR, YALNIZ struktur (sənədin öz sözü). SSRF qorunması (localhost/daxili IP qadağan, yalnız HTTPS) ÇATDIRMA QATINDADIR, bu cədvəldə YOXDUR (migrations/091).

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `event_type` | `TEXT` | XEYR | `—` | — | SƏRBƏST NORMALLAŞDIRILMIŞ MƏTN, ENUM DEYİL — hansı hadisə tiplərinin mövcud olacağı bu miqrasiya anında MƏLUM DEYİL və PostgreSQL ENUM dəyəri SİLİNMİR (`field_report_types.code` ilə eyni naxış). Mövcudluğu tətbiq qatı yoxlayır. |
| `target_url` | `TEXT` | XEYR | `—` | — |  |
| `secret_encrypted` | `TEXT` | XEYR | `—` | — | HMAC imza açarı, Fernet ilə ŞİFRƏLİ (`telegram_config.bot_token_ encrypted` naxışı). Hədəf server bunu payload-un HƏQİQƏTƏN KompasOS-dan gəldiyini yoxlamaq üçün işlədir — imzasız webhook spoofing-ə açıqdır (`security`/sec-v2 tələbi, migrations/091). |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `created_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, event_type, target_url)`

**Trigger-lər:**

- `trg_webhook_endpoints_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\091_webhook_endpoints.sql:105`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\091_webhook_endpoints.sql:100`

### `whats_new_entries`

*Mənbə:* `database\migrations\104_whats_new_and_ui_language.sql:116`

**Təyinat (`COMMENT ON TABLE`):** Faza 8.2 (v2backlog.md): kirayəçi-daxili «Nə Yeni?» versiya-qeydləri. Müəllif kirayəçinin Root-udur; vendor buraxılış qeydləri `app_versions.release_notes_az`-dadır — iki fərqli müəllif, iki fərqli cədvəl.

**RLS:** aktivdir.

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `version_label` | `TEXT` | XEYR | `—` | — |  |
| `title_az` | `TEXT` | XEYR | `—` | — |  |
| `body_az` | `TEXT` | XEYR | `—` | — |  |
| `created_by` | `UUID` | XEYR | `—` | `employees(id)` |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `deactivated_at` | `TIMESTAMPTZ` | bəli | `—` | — |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**İndekslər:**

- `idx_whats_new_recent` (tenant_id, created_at DESC) — `database\migrations\104_whats_new_and_ui_language.sql:138`

**Trigger-lər:**

- `trg_whats_new_updated` — BEFORE UPDATE → `set_updated_at()` — `database\migrations\104_whats_new_and_ui_language.sql:154`

**RLS siyasətləri:**

- `tenant_isolation` — ALL
  - `USING (tenant_id = current_tenant_id()) WITH CHECK (tenant_id = current_tenant_id())`
  - mənbə: `database\migrations\104_whats_new_and_ui_language.sql:149`

### `work_modes`

*Mənbə:* `database\schema.sql:539`

**Təyinat (`COMMENT ON TABLE`):** İş Rejimləri Konstruktoru (bölmə 4). start_time "Gecikib" təyinetməsinin istinad nöqtəsidir — Morning Check-in VERIFIED vaxtı bundan gec olarsa, Gündəlik Tabeldə "Gecikib" işarələnir (ayrıca cərimə YARATMIR).

| Sütun | Tip | NULL | Default | FK | Qeyd |
|---|---|---|---|---|---|
| `id` | `UUID` | bəli | `gen_random_uuid()` | — | **PK**  |
| `tenant_id` | `UUID` | XEYR | `—` | `license_tenants(tenant_id)` |  |
| `name` | `TEXT` | XEYR | `—` | — |  |
| `start_time` | `TIME` | XEYR | `—` | — |  |
| `end_time` | `TIME` | XEYR | `—` | — |  |
| `is_overnight` | `BOOLEAN` | XEYR | `FALSE` | — |  |
| `is_active` | `BOOLEAN` | XEYR | `TRUE` | — |  |
| `created_by` | `UUID` | bəli | `—` | `employees(id)` |  |
| `created_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |
| `updated_at` | `TIMESTAMPTZ` | XEYR | `now()` | — |  |

**Cədvəl səviyyəsində məhdudiyyətlər:**

- `UNIQUE (tenant_id, name)`

**Trigger-lər:**

- `trg_work_modes_updated` — BEFORE UPDATE → `set_updated_at()` — `database\schema.sql:554`

---

# FAZA 2 — RBAC / İYERARXİYA / HARDLOCK (TAM)

> Mənbələr: `src/domain/value_objects/authorization.py`,
> `database/schema.sql` §22 və `permission_flags` seed miqrasiyaları.

## 2.1 Rollar və prioritet pillələri

`RolePriority` (`authorization.py:~85`) — **kiçik ədəd = YÜKSƏK səlahiyyət**:

| Pillə | Dəyər | Kim |
|---|---|---|
| `ROOT` | 0 | Root — kirayəçinin sistem sahibi, TƏK BAŞINA bu pillədə |
| `EXECUTIVE` | 1 | CEO — şirkət rəhbəri |
| `ADMIN` | 2 | Admin |
| `OPERATIONAL` | 3 | HR_Admin, Mağaza_Meneceri, Kamera_Nəzarətçisi |
| `STAFF` | 4 | Satıcı və digər personel |

`SystemRole` — **7 defolt rol** (`authorization.py:~100`):

| Rol (enum) | DB dəyəri | Defolt pillə |
|---|---|---|
| `ROOT` | `ROOT` | ROOT (0) |
| `CEO` | `CEO` | EXECUTIVE (1) |
| `ADMIN` | `ADMIN` | ADMIN (2) |
| `HR_ADMIN` | `HR_ADMIN` | OPERATIONAL (3) |
| `STORE_MANAGER` | `MAGAZA_MENECERI` | OPERATIONAL (3) |
| `CAMERA_OPERATOR` | `KAMERA_NEZARETCISI` | OPERATIONAL (3) |
| `SELLER` | `SATICI` | STAFF (4) |

**DB yarısı:** `positions.priority` CHECK-i 0..4 aralığındadır
(miqrasiya 049). Yeni pillə əlavəsi İKİ yerdə olmalıdır — enum VƏ CHECK.

## 2.2 Hardlock səviyyələri

`HardlockLevel(IntEnum)` — «bu flag KİMƏ verilə bilər» sualına cavab verir
(«kim kimə toxuna bilər» sualı AYRIDIR — bax 2.4):

| Səviyyə | Dəyər | İcazə verilən rollar |
|---|---|---|
| `NONE` | 0 | hamı (rol-defolt + fərdi override) |
| `ROOT_ONLY` | 1 | YALNIZ `Root` — CEO-ya belə verilmir |
| `ROOT_CEO` | 2 | `Root` və `CEO` |
| `DELEGABLE` | 3 | `ADMIN` pilləsi və ondan yuxarı |

`DELEGABLE` müqayisəsi ƏDƏDLƏ deyil, SİMVOLLA aparılır
(`role.default_priority <= RolePriority.ADMIN`) — prioritet dəyərləri
sürüşdükdə sətir olduğu kimi doğru qalır. DB qarşılığı
`enforce_permission_hardlock()`-dadır və ORADA ədəd yazılır (miqrasiya 048).

## 2.3 İcazə flag-ləri — TAM KATALOQ

**Cəmi 64 fərqli `can_*` flag.** Mənbələr üzrə bölgü:

| Fayl | Yeni flag |
|---|---|
| `schema.sql` | 36 |
| `021_rbac_flag_catalog_extension.sql` | 6 |
| `038_field_reports_and_hr_operations_permission_flags.sql` | 6 |
| `047_face_control_schema.sql` | 1 |
| `056_sync_conflict_resolution_flag.sql` | 1 |
| `063_device_registration.sql` | 1 |
| `068_support_channels_telegram.sql` | 3 |
| `072_session_limits_and_revoke_flag.sql` | 1 |
| `077_manage_roles_flag.sql` | 1 |
| `093_transfer_and_webhook_flags.sql` | 2 |
| `100_break_glass_flags_and_resilience_limits.sql` | 2 |
| `102_analytics_v2_sources_and_flags.sql` | 2 |
| `104_whats_new_and_ui_language.sql` | 2 |

**İki faylda seed edilən flag-lər** (qüsur DEYİL — CLAUDE.md §7:
`schema.sql` miqrasiyanın sətrini də daşıyır):

- `can_publish_fines` — `003_fine_review_and_profile.sql`, `schema.sql`
- `can_manage_drive_connection` — `002_drive_evidence_storage.sql`, `schema.sql`

| Flag | Kateqoriya | Hardlock | Kamera-only | Kameranı istisna edir | Kod istinadı | Etiket |
|---|---|---|---|---|---|---|
| `can_approve_break_glass` | ERP_INFRA | ROOT_CEO | — | — | 3 | Fövqəladə girişi təsdiqlə |
| `can_approve_dual_control_override` | KAMERA_CERIME | NONE | BƏLİ | — | 12 | Cüt nəzarət təsdiqi |
| `can_approve_leave_appeal` | HR | NONE | — | — | 6 | İcazə etirazını təsdiqlə |
| `can_approve_shift_swap` | HR | NONE | — | — | 12 | Növbə dəyişməni təsdiqlə |
| `can_approve_task_evidence` | TASK_DASHBOARD | NONE | — | — | 7 | Tapşırıq sübutunu təsdiqlə |
| `can_approve_transfer_request` | HR | NONE | — | — | 8 | Filial köçürmə sorğusunu təsdiqlə |
| `can_assign_tasks` | TASK_DASHBOARD | NONE | — | — | 6 | Tapşırıq təyin et |
| `can_broadcast_announcements` | HR | NONE | — | — | 4 | Elan yayımla |
| `can_conduct_performance_review` | HR | NONE | — | — | 5 | Performans qiymətləndirməsi apar |
| `can_conduct_store_audit` | HR | NONE | — | — | 6 | Mağaza auditi apar |
| `can_configure_executive_digest` | HR | ROOT_CEO | — | — | 3 | İcra xülasəsini konfiqurasiya et |
| `can_contact_support` | DESTEK | NONE | — | — | 5 | Texniki dəstəklə əlaqə |
| `can_control_user_permissions` | ICAZE | DELEGABLE | — | — | 4 | İstifadəçi icazələrini idarə et |
| `can_edit_dashboard_widgets` | TASK_DASHBOARD | NONE | — | — | 2 | Widget-ləri redaktə et |
| `can_export_reports` | SISTEM | NONE | — | — | 11 | Hesabatları export et |
| `can_fill_daily_attendance` | NOVBE | NONE | — | — | 7 | Gündəlik tabeli doldur |
| `can_issue_fines` | KAMERA_CERIME | NONE | BƏLİ | BƏLİ | 7 | Cərimə ver |
| `can_manage_backups` | SISTEM | ROOT_CEO | — | — | 4 | Ehtiyat nüsxə/bərpa |
| `can_manage_break_glass` | ERP_INFRA | ROOT_ONLY | — | — | 4 | Fövqəladə giriş reyestrini idarə et |
| `can_manage_campaign_periods` | HR | NONE | — | — | 2 | Kampaniya dövrlərini idarə et |
| `can_manage_devices` | ERP_INFRA | DELEGABLE | — | — | 4 | Cihazları idarə et |
| `can_manage_drive_connection` | ERP_INFRA | NONE | — | — | 6 | Drive bağlantısını idarə et |
| `can_manage_employee_documents` | HR | NONE | — | — | 3 | İşçi sənədlərini idarə et |
| `can_manage_employees` | HR | NONE | — | — | 19 | İşçiləri idarə et |
| `can_manage_erp_connections` | ERP_INFRA | NONE | — | — | 1 | ERP bağlantılarını idarə et |
| `can_manage_erp_servers` | ERP_INFRA | NONE | — | — | 6 | ERP serverlərini idarə et |
| `can_manage_export_corrections` | HR | NONE | — | — | 2 | Export düzəlişini idarə et |
| `can_manage_face_exemptions` | HR | ROOT_CEO | — | — | 9 | Üz təsdiqi istisnalarını idarə et |
| `can_manage_fine_types` | KAMERA_CERIME | NONE | — | — | 6 | Cərimə növlərini idarə et |
| `can_manage_leave_balances` | HR | NONE | — | — | 7 | İllik məzuniyyət balansını idarə et |
| `can_manage_leave_types` | HR | NONE | — | — | 6 | İcazə növlərini idarə et |
| `can_manage_license` | SISTEM | ROOT_ONLY | — | — | 5 | Lisenziya vəziyyətinə bax |
| `can_manage_permissions` | ICAZE | ROOT_ONLY | — | — | 7 | Yeni icazə flag-i yarat |
| `can_manage_plugins` | ERP_INFRA | ROOT_ONLY | — | — | 5 | Plugin-ləri idarə et |
| `can_manage_pos_thresholds` | HR | NONE | — | — | 2 | POS səlahiyyət həddini idarə et |
| `can_manage_positions` | ICAZE | ROOT_CEO | — | — | 4 | Rol/vəzifə yarat |
| `can_manage_roles` | ICAZE | DELEGABLE | — | — | 1 | İşçiyə rol təyin et |
| `can_manage_sales_points` | SATIS_MUKAFAT | NONE | — | — | 11 | Xalları idarə et |
| `can_manage_shifts` | HR | NONE | — | — | 11 | Növbələri planla |
| `can_manage_system_limits` | ICAZE | ROOT_ONLY | — | — | 9 | Sistem limitləri & Feature Toggle |
| `can_manage_telegram_config` | DESTEK | ROOT_ONLY | — | — | 1 | Telegram ayarlarını idarə et |
| `can_manage_webhooks` | ERP_INFRA | ROOT_ONLY | — | — | 3 | Webhook uc nöqtələrini idarə et |
| `can_manage_work_modes` | NOVBE | NONE | — | — | 9 | İş rejimlərini idarə et |
| `can_override_return_time` | KAMERA_CERIME | NONE | BƏLİ | BƏLİ | 5 | Vaxtı əllə təyin et |
| `can_perform_bulk_operations` | HR | DELEGABLE | — | — | 6 | Toplu əməliyyat apar |
| `can_publish_fines` | KAMERA_CERIME | NONE | BƏLİ | — | 11 | Cərimələri filiallara göndər |
| `can_publish_whats_new` | HR | NONE | — | — | 3 | "Nə Yeni?" qeydi nəşr et |
| `can_report_incident` | HR | NONE | — | — | 5 | İnsident bildir |
| `can_reset_password` | HR | NONE | — | — | 3 | Şifrə yenilə |
| `can_reset_pin` | HR | NONE | — | — | 2 | PIN sıfırla |
| `can_resolve_sync_conflicts` | ERP_INFRA | NONE | BƏLİ | — | 2 | Sinxronizasiya konfliktini həll et |
| `can_revoke_sessions` | HR | NONE | — | — | 1 | Sessiyaları uzaqdan ləğv et |
| `can_switch_db` | ERP_INFRA | ROOT_ONLY | — | — | 8 | Baza keçidi (DB switcher) |
| `can_verify_returns` | KAMERA_CERIME | NONE | BƏLİ | BƏLİ | 8 | Qayıdışları təsdiqlə |
| `can_view_attrition_risk` | HR | NONE | — | — | 9 | İşdən çıxma riskinə bax |
| `can_view_audit_logs` | SISTEM | NONE | — | — | 6 | Audit log-lara bax |
| `can_view_dashboard_builder` | TASK_DASHBOARD | NONE | — | — | 2 | Panel Qurucusuna bax |
| `can_view_employee_reports` | HR | NONE | — | — | 12 | İşçi hesabatlarına bax |
| `can_view_exceptions` | HR | NONE | — | — | 6 | İstisnalara bax |
| `can_view_internal_requests` | DESTEK | NONE | — | — | 4 | Daxili müraciətlərə bax |
| `can_view_operator_performance` | HR | NONE | — | — | 3 | Kamera operatoru performansına bax |
| `can_view_system_health` | ERP_INFRA | NONE | — | — | 6 | Sistem sağlamlığına bax |
| `can_view_technical_support` | DESTEK | DELEGABLE | — | — | 5 | Texniki dəstək növbəsinə bax |
| `can_view_whats_new` | HR | NONE | — | — | 3 | "Nə Yeni?" jurnalına bax |

## 2.4 Struktur zəmanətlər (heç vaxt söndürülə bilməyən)

Hamısı `authorization.py::PermissionFlag.assert_grantable_to()`-dadır və
SIRA İLƏ yoxlanır — ilk pozulan istisna atır:

1. **Anti-fraud vəzifə ayrılığı** — `is_anti_fraud` flag `Mağaza_Meneceri`/
   `Satıcı` daşıya bilən rola VERİLMİR (`ANTI_FRAUD_FORBIDDEN_ROLES`).
2. **`excludes_camera_role`** — kamera-tipli rola verilmir.
3. **`is_camera_only`** — YALNIZ kamera-tipli rola verilir.
4. **SEC-001** — `DUAL_CONTROL_APPROVAL_FLAG` kamera-tipli rola verilmir.
5. **Hardlock** — `self.hardlock.allows(role)`.

`__post_init__` iki uyğunsuzluğu QURULMA anında bloklayır: `is_camera_only`
və `excludes_camera_role` yalnız anti-fraud flag-lərdə mənalıdır.

Kataloqda kamera məhdudiyyəti daşıyan flag: **6**

- `can_approve_dual_control_override` — yalnız-kamera
- `can_issue_fines` — yalnız-kamera, kameranı istisna edir
- `can_override_return_time` — yalnız-kamera, kameranı istisna edir
- `can_publish_fines` — yalnız-kamera
- `can_resolve_sync_conflicts` — yalnız-kamera
- `can_verify_returns` — yalnız-kamera, kameranı istisna edir

**`ROOT_ONLY` (8):** `can_manage_break_glass`, `can_manage_license`, `can_manage_permissions`, `can_manage_plugins`, `can_manage_system_limits`, `can_manage_telegram_config`, `can_manage_webhooks`, `can_switch_db`

**`ROOT_CEO` (5):** `can_approve_break_glass`, `can_configure_executive_digest`, `can_manage_backups`, `can_manage_face_exemptions`, `can_manage_positions`

**`DELEGABLE` (5):** `can_control_user_permissions`, `can_manage_devices`, `can_manage_roles`, `can_perform_bulk_operations`, `can_view_technical_support`

## 2.5 Strict Hierarchy Guard və Self-Escalation Guard

**Strict Hierarchy Guard** — `RolePriority.outranks()`:

```
return self.value < other.value      # BƏRABƏR pillə False qaytarır
```

Yəni aktor YALNIZ CİDDİ ŞƏKİLDƏ aşağı pilləyə toxuna bilər. Bərabər
pillənin bloklanması qəsdlidir: iki `OPERATIONAL` rol bir-birinin
səlahiyyətini dəyişə bilməməlidir.

**Self-Escalation Guard** — aktor YALNIZ ÖZÜNDƏ OLAN flag-i verə bilər.
Testlə bağlanıb: `tests/unit/test_rbac_flag_catalog_extension.py::
test_self_escalation_guard_never_lets_actor_grant_flag_to_self`.

İki qat QƏSDƏN MÜSTƏQİLDİR: hardlock «kimə verilə bilər», hierarchy guard
«kim verə bilər» sualına cavab verir.

## 2.6 DB yarısı — `enforce_*` funksiyaları

Hər qayda İKİ yerdədir (CLAUDE.md §5). DB tərəfində **21**
`enforce_*` funksiyası var:

- `enforce_announcement_target_scope()` — `020_hr_lifecycle_tables.sql:277`
- `enforce_anti_fraud_segregation()` — `schema.sql:1618`
- `enforce_app_job_run_transition()` — `036_scheduled_jobs.sql:161`
- `enforce_append_only()` — `schema.sql:3043`
- `enforce_exemption_requires_compensation()` — `051_face_exemption_compensation_lock.sql:150`
- `enforce_face_exemption_compensation()` — `051_face_exemption_compensation_lock.sql:102`
- `enforce_flag_attributes_immutable()` — `schema.sql:1715`
- `enforce_grantor_owns_flag()` — `schema.sql:1869`
- `enforce_hierarchy_guard()` — `schema.sql:2059`
- `enforce_open_shift_claim_transition()` — `019_shift_intelligence_tables.sql:288`
- `enforce_permission_hardlock()` — `schema.sql:1741`
- `enforce_position_flag_hierarchy()` — `schema.sql:2121`
- `enforce_position_template_protection()` — `schema.sql:3184`
- `enforce_root_only_flag_revoke()` — `schema.sql:2005`
- `enforce_self_escalation_guard()` — `schema.sql:1818`
- `enforce_server_created_at()` — `schema.sql:2266`
- `enforce_server_employee_deactivated_at()` — `096_employee_deactivated_at_trigger.sql:71`
- `enforce_server_published_at()` — `schema.sql:2305`
- `enforce_store_face_throttle_lockout()` — `086_store_face_throttle.sql:125`
- `enforce_store_pin_throttle_lockout()` — `075_store_pin_throttle.sql:316`
- `enforce_support_chat_throttle_lockout()` — `090_support_chat_throttle.sql:104`

---

# FAZA 3 — BİZNES MƏNTİQİ VƏ VƏZİYYƏT MAŞINLARI (TAM)

> Hamısı AST ilə koddan çıxarılıb (`ast.parse`), qrep ilə yox — yəni
> şərhdə keçən ad ilə HƏQİQİ tərif qarışdırılmır.

## 3.0 Tamlıq

| Ölçü | Say |
|---|---|
| Python `Enum` (vəziyyət dəsti) | 101 |
| DB `CREATE TYPE ... AS ENUM` | 23 |
| Use case sinfi | 72 |
| Use case ictimai metodu (keçidlər) | 353 |
| Vəziyyət dəyişdirən entity | 30 |
| Entity mutator metodu | 93 |

## 3.1 `senedlesme.md`-nin adbaad tələb etdiyi axınlar — kod qarşılığı

| Tələb olunan axın | Tapılan modul | Hansı qatda |
|---|---|---|
| İşçi Ana Ekranı dövrəsi | `kiosk_self_service.py` | presentation |
| Morning Check-in | `morning_check_in.py` | application (use case) |
| STEP1/2/3 (icazə axını) | `leave_verification.py` | application (use case) |
| Şift Başlat/Sonlandır | `daily_attendance.py`, `open_shift_market.py`, `shift_handoff.py`, `shift_scheduling.py` | application (use case) |
| Cərimə düsturu | `fine_management.py`, `fine_review.py` | application (use case) |
| Face Control | `face_control.py` | application (use case) |
| Exception Engine | `exception_engine.py` | application (use case) |
| HR lifecycle | `annual_leave.py`, `attrition_risk.py`, `employee_documents.py`, `employee_transfer.py`, `performance_reviews.py` | application (use case) |
| Resilience | `backup_access.py`, `break_glass.py`, `sync_conflicts.py` | application (use case) |
| Advanced Fraud (collusion) | `behavior_baseline.py` | application (use case) |
| Deployment Safety (canary/rollback) | `__init__.py`, `console.py`, `ui.py`, `updates.py`, `vendor_maintenance.py` (+5) | developer_panel, domain, infrastructure |

## 3.2 Vəziyyət dəstləri — DB enum tipləri

Bunlar bazada MƏCBURİ tiplərdir: yanlış dəyər `INSERT` anında rədd olunur.

| Tip | Dəyərlər | Mənbə |
|---|---|---|
| `appeal_status` | `PENDING`, `APPROVED`, `REJECTED`, `EXPIRED` | `schema.sql:92` |
| `check_in_status` | `NOT_STARTED`, `PENDING_VERIFICATION`, `VERIFIED`, `REJECTED` | `schema.sql:61` |
| `drive_connection_status` | `ACTIVE` | `002_drive_evidence_storage.sql:33` |
| `employee_transfer_status` | `PENDING_APPROVAL`, `APPROVED`, `REJECTED` | `088_hr_lifecycle_v2_tables.sql:116` |
| `erp_server_status` | `ACTIVE`, `INACTIVE`, `ERROR` | `schema.sql:158` |
| `fine_source` | `AUTO_DELAY`, `MANUAL_CAMERA` | `schema.sql:82` |
| `fine_status` | `PENDING_REVIEW`, `PUBLISHED`, `REVERSED`, `REDUCED` | `schema.sql:87` |
| `fine_status_new` | `PENDING_REVIEW`, `PUBLISHED`, `REVERSED`, `REDUCED` | `003_fine_review_and_profile.sql:42` |
| `leave_status` | `OUTSIDE` | `schema.sql:71` |
| `license_status` | `AKTIV`, `ODENIS_GOZLENILIR`, `DEAKTIV` | `schema.sql:56` |
| `match_confidence` | `EXACT_MATCH`, `LOW_CONFIDENCE_MATCH`, `MANUAL_MATCH`, `UNASSIGNED` | `schema.sql:132` |
| `override_status` | `AUTO_APPROVED`, `PENDING_DUAL_CONTROL`, `APPROVED`, `REJECTED` | `schema.sql:109` |
| `permission_effect` | `GRANT`, `DENY` | `schema.sql:127` |
| `plugin_status` | `PENDING_APPROVAL`, `APPROVED`, `REJECTED`, `DISABLED` | `schema.sql:163` |
| `points_entry_status` | `ACTIVE`, `REVERSED`, `CORRECTED` | `schema.sql:139` |
| `redemption_status` | `REQUESTED`, `APPROVED`, `REJECTED`, `FULFILLED` | `010_reward_redemption_status.sql:51` |
| `saga_status` | `PENDING`, `RUNNING`, `COMPLETED`, `COMPENSATING`, `COMPENSATED`, `PENDING_RECONCILIATION`, `FAILED` | `schema.sql:119` |
| `shift_swap_status` | `PENDING_APPROVAL`, `APPROVED`, `REJECTED` | `schema.sql:97` |
| `support_channel` | `INTERNAL`, `TECHNICAL` | `068_support_channels_telegram.sql:69` |
| `sync_status` | `PENDING`, `SYNCED`, `CONFLICT` | `schema.sql:51` |
| `task_status` | `OPEN`, `EVIDENCE_SUBMITTED`, `APPROVED`, `REJECTED`, `OVERDUE`, `CANCELLED` | `schema.sql:102` |
| `theme_preference` | `LIGHT`, `DARK`, `SYSTEM` | `schema.sql:144` |
| `ticket_status` | `OPEN`, `IN_PROGRESS`, `WAITING_CUSTOMER`, `RESOLVED`, `CLOSED` | `schema.sql:152` |

## 3.3 Vəziyyət dəstləri — Python `Enum`-ları

**101 enum.** Layihə konvensiyası `str, Enum`-dur (CLAUDE.md §4):
`StrEnum`-a keçid `str(X.A)` nəticəsini dəyişər və audit/log çıxışına təsir
edərdi, ona görə açıq `.value` işlədilir.

### `AccrualPeriod` (str, Enum)

`ANNUAL_LEAVE_ACCRUAL_PERIOD` — haqqın hansı ritmlə qazanıldığı.

*Mənbə:* `src\domain\annual_leave_rules.py:76`

**Üzvlər (3):** `ANNUAL`, `QUARTERLY`, `MONTHLY`

### `AnnouncementScope` (str, Enum)

`announcements.scope` — DB `CHECK`-i ilə EYNİ iki dəyər.

*Mənbə:* `src\domain\entities\announcement.py:48`

**Üzvlər (2):** `ALL`, `STORE_LIST`

### `AnnualLeaveStatus` (str, Enum)

`annual_leave_requests.status` — DB `CHECK` siyahısı ilə EYNİ.

*Mənbə:* `src\domain\entities\annual_leave.py:139`

**Üzvlər (3):** `PENDING_APPROVAL`, `APPROVED`, `REJECTED`

### `AppealStatus` (str, Enum)

`fine_appeals.status` — DB `appeal_status` enum-u ilə EYNİ.

*Mənbə:* `src\domain\entities\appeal.py:71`

**Üzvlər (4):** `PENDING`, `APPROVED`, `REJECTED`, `EXPIRED`

### `AttritionSignal` (str, Enum)

`factors_json` açarları — `str, Enum` (CLAUDE.md §4: `.value` JSON-a düşür, `StrEnum`-a keçid saxlanmış keçmiş sətirləri sükutla dəyişərdi).

*Mənbə:* `src\domain\attrition_rules.py:117`

**Üzvlər (5):** `FINE_TREND`, `ATTENDANCE_VIOLATIONS`, `NEW_HIRE_TENURE`, `LEAVE_USAGE`, `SCORE_CAP`

### `AutoAttendanceStatus` (str, Enum)

`daily_attendance_sheet_lines.auto_status` — avtomatik təyin olunan vəziyyət.

*Mənbə:* `src\domain\entities\attendance_sheet.py:69`

**Üzvlər (8):** `VERIFIED`, `LATE`, `OUTSIDE`, `ABSENT`, `OFF_DAY`, `PENDING`, `UNPLANNED`, `ANNUAL_LEAVE`

### `BenchmarkMetric` (str, Enum)

Native metriklər (bax modul başlığı — 1C xam satış BURADA YOXDUR).

*Mənbə:* `src\application\use_cases\multi_store_benchmark.py:107`

**Üzvlər (6):** `FINE_COUNT`, `ATTENDANCE_RATE`, `POINTS_BALANCE`, `OVERTIME_HOURS`, `TURNOVER_RISK`, `AUDIT_SCORE`

### `BreakGlassStatus` (str, Enum)

`break_glass_grants.status` — DB `CHECK` siyahısı ilə EYNİ.

*Mənbə:* `src\domain\entities\break_glass.py:63`

**Üzvlər (5):** `PENDING_APPROVAL`, `ACTIVE`, `EXPIRED`, `REJECTED`, `REVOKED`

### `BreakKind` (str, Enum)

Sistem fasiləsinin növü — `leave_types.break_kind` ilə eyni siyahı.

*Mənbə:* `src\domain\policies.py:2015`

**Üzvlər (2):** `LUNCH`, `TEA`

### `CheckInStatus` (str, Enum)

Morning Check-in statusu (`attendance_records.check_in_status` ilə eyni).

*Mənbə:* `src\domain\entities\attendance_record.py:57`

**Üzvlər (4):** `NOT_STARTED`, `PENDING_VERIFICATION`, `VERIFIED`, `REJECTED`

### `ChecklistItemCategory` (str, Enum)

`employee_offboarding_checklist_items.category` — DB `CHECK` ilə EYNİ (migrations/088).

*Mənbə:* `src\domain\value_objects\catalogs.py:301`

**Üzvlər (3):** `EQUIPMENT`, `SETTLEMENT`, `EXIT_INTERVIEW`

### `ChecklistOwnerType` (str, Enum)

`checklist_item_templates.owner_type` — DB `CHECK` ilə EYNİ (migrations/088).

*Mənbə:* `src\domain\value_objects\catalogs.py:289`

**Üzvlər (2):** `FIELD_REPORT`, `OFFBOARDING`

### `CompensationOutcome` (str, Enum)

Kompensasiya mərhələsinin faktiki nəticəsi (reconciliation prioriteti üçün).

*Mənbə:* `src\shared\saga_orchestrator.py:80`

**Üzvlər (4):** `NOT_REQUIRED`, `FULLY_COMPENSATED`, `PARTIALLY_COMPENSATED`, `COMPENSATION_FAILED`

### `ConnectorType` (str, Enum)

`erp_servers.connector_type` — 1C ilə əlaqənin ÜSULU (1c.md).

*Mənbə:* `src\domain\value_objects\erp.py:219`

**Üzvlər (3):** `HTTP`, `COM`, `FILE_EXCHANGE`

### `DatabaseTarget` (str, Enum)

`db_migration_events.source_target` — DB CHECK-i ilə eyni dəyərlər.

*Mənbə:* `src\domain\value_objects\infrastructure.py:70`

**Üzvlər (2):** `CLOUD`, `PRIVATE_SERVER`

### `DeviceStatus` (str, Enum)

Cihazın qeydiyyat vəziyyəti.

*Mənbə:* `src\domain\value_objects\devices.py:83`

**Üzvlər (3):** `PENDING_APPROVAL`, `ACTIVE`, `BLOCKED`

### `DeviceType` (str, Enum)

Cihazın rolu — hansı ekranların açılacağını müəyyən edir.

*Mənbə:* `src\domain\value_objects\devices.py:68`

**Üzvlər (3):** `KIOSK`, `ADMIN_PC`, `CAMERA_OPERATOR`

### `DigestFrequency` (str, Enum)

`executive_digest_config.frequency` — DB CHECK-in güzgüsü.

*Mənbə:* `src\domain\value_objects\executive_digest.py:77`

**Üzvlər (3):** `DAILY`, `WEEKLY`, `MONTHLY`

### `DigestMetricKey` (str, Enum)

Xülasəyə daxil edilə bilən göstərici açarları.

*Mənbə:* `src\domain\value_objects\executive_digest.py:107`

**Üzvlər (5):** `FINE_COUNT`, `OPEN_EXCEPTION_COUNT`, `LATE_CHECK_IN_COUNT`, `OVERTIME_HOURS`, `TURNOVER_RISK`

### `DocumentRuleKind` (str, Enum)

`ScheduleConflict.kind` dəyəri kimi işlədilir (`LaborRuleKind` üslubu).

*Mənbə:* `src\domain\document_rules.py:79`

**Üzvlər (1):** `EXPIRED_BLOCKING_DOCUMENT`

### `DriveConnectionStatus` (str, Enum)

*Mənbə:* `src\infrastructure\storage\connections.py:49`

**Üzvlər (4):** `ACTIVE`, `ARCHIVED`, `QUOTA_EXCEEDED`, `REVOKED`

### `ErpServerStatus` (str, Enum)

`erp_servers.status` — DB enum-u ilə eyni dəyərlər.

*Mənbə:* `src\domain\value_objects\erp.py:461`

**Üzvlər (3):** `ACTIVE`, `INACTIVE`, `ERROR`

### `ExceptionSeverity` (str, Enum)

`exceptions.severity` — DB `CHECK` siyahısı ilə EYNİ.

*Mənbə:* `src\domain\value_objects\exception_signals.py:114`

**Üzvlər (4):** `LOW`, `MEDIUM`, `HIGH`, `CRITICAL`

### `ExceptionStatus` (str, Enum)

`exceptions.status` — iş axınının özü (OPEN → REVIEWED / DISMISSED).

*Mənbə:* `src\domain\value_objects\exception_signals.py:165`

**Üzvlər (3):** `OPEN`, `REVIEWED`, `DISMISSED`

### `ExportValidationCode` (str, Enum)

Doğrulama qaydasının açarı.

*Mənbə:* `src\domain\export_validation.py:62`

**Üzvlər (4):** `EXCESS_WORK_DAYS`, `INACTIVE_IN_SHEET`, `ZERO_ACTIVITY_CONFLICT`, `STORE_ABSENCE_ANOMALY`

### `FaceArchiveStatus` (str, Enum)

`face_embedding_history.status` — arxiv sətrinin iki mənası.

*Mənbə:* `src\domain\value_objects\face_recognition.py:189`

**Üzvlər (2):** `REPLACED`, `PURGED`

### `FaceExemptionStatus` (str, Enum)

`face_control_exemptions.status` — sxem `CHECK` siyahısı ilə EYNİ.

*Mənbə:* `src\domain\value_objects\face_recognition.py:177`

**Üzvlər (3):** `ACTIVE`, `EXPIRED`, `REVOKED`

### `FaceGateOutcome` (str, Enum)

Üz qapısının qərarı — kiosk kontrolleri (Faza 4) buna görə davranır.

*Mənbə:* `src\application\use_cases\face_control.py:296`

**Üzvlər (8):** `ALLOWED`, `ALLOWED_LOW_CONFIDENCE`, `RETRY`, `BLOCKED`, `LOCKED`, `MANUAL_APPROVAL_REQUIRED`, `DUAL_CONTROL_REQUIRED`, `NOT_APPLICABLE`

### `FaceTriggerContext` (str, Enum)

`face_verification_log.trigger_context` — üz təsdiqinin tətbiq nöqtəsi.

*Mənbə:* `src\domain\value_objects\face_recognition.py:100`

**Üzvlər (4):** `STEP_A`, `STEP_1`, `STEP_2`, `LOGIN`

### `FaceVerificationResult` (str, Enum)

`face_verification_log.result` — sxem `CHECK` siyahısı ilə EYNİ.

*Mənbə:* `src\domain\value_objects\face_recognition.py:75`

**Üzvlər (3):** `SUCCESS`, `NO_FACE_DETECTED`, `MISMATCH`

### `FeatureModule` (str, Enum)

`feature_toggles.module_key` — DB seed-i ilə eyni.

*Mənbə:* `src\domain\policies.py:2217`

**Üzvlər (8):** `CAMERA_VERIFICATION`, `DUAL_CONTROL`, `SHIFT_SWAP`, `FINE_MODULE`, `TASK_ENGINE`, `SALES_POINTS`, `DASHBOARD_BUILDER`, `SUPPORT_CHAT`

### `FieldReportStatus` (str, Enum)

`field_reports.status` — iş axınının ÖZÜ (037: siyahı SƏRTDİR).

*Mənbə:* `src\domain\value_objects\field_reports.py:50`

**Üzvlər (4):** `SUBMITTED`, `IN_PROGRESS`, `RESOLVED`, `DISMISSED`

### `FineSource` (str, Enum)

*Mənbə:* `src\domain\entities\fine.py:79`

**Üzvlər (2):** `AUTO_DELAY`, `MANUAL_CAMERA`

### `FineStatus` (str, Enum)

DB-dəki `fine_status` enum-u ilə eynidir.

*Mənbə:* `src\domain\entities\fine.py:84`

**Üzvlər (4):** `PENDING_REVIEW`, `PUBLISHED`, `REVERSED`, `REDUCED`

### `HardlockLevel` (IntEnum)

Dörd-səviyyəli hardlock iyerarxiyası (spesifikasiya bölmə 3).

*Mənbə:* `src\domain\value_objects\authorization.py:142`

**Üzvlər (4):** `NONE`, `ROOT_ONLY`, `ROOT_CEO`, `DELEGABLE`

### `HealthLevel` (str, Enum)

Göstəricinin vəziyyəti — ekranda rəng bunu izləyir.

*Mənbə:* `src\infrastructure\erp\system_health.py:88`

**Üzvlər (4):** `OK`, `WARNING`, `CRITICAL`, `UNKNOWN`

### `IdentitySource` (str, Enum)

Identifikatorun HARADAN gəldiyi — jurnal və sihirbaz qərarı üçün.

*Mənbə:* `src\shared\installation.py:75`

**Üzvlər (3):** `ENVIRONMENT`, `LOCAL`, `GENERATED`

### `ImageSize` (str, Enum)

Hansı ölçünün istənildiyi.

*Mənbə:* `src\domain\value_objects\storage.py:66`

**Üzvlər (2):** `THUMBNAIL`, `FULL`

### `JobCadence` (str, Enum)

İşin slot ritmi — `scheduled_for` dəyərinin necə hesablandığı.

*Mənbə:* `src\application\use_cases\job_runner.py:161`

**Üzvlər (2):** `DAILY`, `HOURLY`

### `JobOutcomeState` (str, Enum)

Bir işin BU çağırışdakı nəticəsi.

*Mənbə:* `src\application\use_cases\job_runner.py:177`

**Üzvlər (5):** `SUCCEEDED`, `FAILED`, `NOT_ACQUIRED`, `SKIPPED_HEAVY`, `DISABLED`

### `JobRunStatus` (str, Enum)

`app_scheduled_job_runs.status` — DB `CHECK` siyahısı ilə EYNİ.

*Mənbə:* `src\domain\value_objects\job_runs.py:94`

**Üzvlər (3):** `RUNNING`, `SUCCEEDED`, `FAILED`

### `JobWeight` (str, Enum)

İşin GUI axını üçün təhlükəlilik dərəcəsi.

*Mənbə:* `src\application\use_cases\job_runner.py:150`

**Üzvlər (2):** `LIGHT`, `HEAVY`

### `LaborRuleKind` (str, Enum)

Xəbərdarlığın növü — `ScheduleConflict.kind` dəyəri kimi işlədilir.

*Mənbə:* `src\domain\labor_rules.py:68`

**Üzvlər (3):** `MIN_REST`, `MANDATORY_BREAK`, `MAX_CONSECUTIVE_DAYS`

### `LayoutMode` (str, Enum)

Pəncərə eninə görə tərtibat rejimi.

*Mənbə:* `src\presentation\widgets\responsive.py:49`

**Üzvlər (2):** `WIDE`, `COMPACT`

### `LeaveAllowanceSource` (str, Enum)

`Total = Requested + 2 × Delay` düsturundakı `Requested` haradan gəlir.

*Mənbə:* `src\domain\policies.py:1855`

**Üzvlər (3):** `LEAVE_TYPE`, `FIXED`, `NONE`

### `LeaveDayCountMode` (str, Enum)

`ANNUAL_LEAVE_DAY_COUNT_MODE` — balansdan neçə gün çıxılır.

*Mənbə:* `src\domain\annual_leave_rules.py:122`

**Üzvlər (2):** `WORKING_DAYS`, `CALENDAR_DAYS`

### `LeaveStatus` (str, Enum)

İcazə sorğusunun vəziyyəti (`leave_requests.status` ilə eyni).

*Mənbə:* `src\domain\entities\leave_request.py:91`

**Üzvlər (5):** `OUTSIDE`, `PENDING_RETURN_VERIFICATION`, `VERIFIED`, `TIMEOUT_ESCALATED`, `CANCELLED`

### `LicenseStatus` (str, Enum)

`license_status` DB enum-u ilə eyni dəyərlər (bölmə 8).

*Mənbə:* `src\domain\value_objects\licensing.py:250`

**Üzvlər (3):** `AKTIV`, `ODENIS_GOZLENILIR`, `DEAKTIV`

### `Lifetime` (str, Enum)

Qeydiyyatın ömür modeli.

*Mənbə:* `src\shared\di_container.py:46`

**Üzvlər (3):** `SINGLETON`, `SCOPED`, `TRANSIENT`

### `LivenessGesture` (str, Enum)

Tələb oluna bilən canlılıq hərəkətləri (bənd 6).

*Mənbə:* `src\domain\value_objects\face_recognition.py:122`

**Üzvlər (3):** `BLINK`, `HEAD_TURN`, `SMILE`

### `LogChannel` (str, Enum)

Ayrı-ayrı fayllara yazan log kanalları.

*Mənbə:* `src\shared\logger.py:112`

**Üzvlər (4):** `AUDIT`, `SECURITY`, `ERROR`, `APP`

### `LoginStage` (str, Enum)

Girişin nəticə vəziyyəti.

*Mənbə:* `src\application\use_cases\authentication.py:167`

**Üzvlər (2):** `AUTHENTICATED`, `MUST_CHANGE_PASSWORD`

### `MatchConfidence` (str, Enum)

`sales_transactions.confidence` — DB enum-u ilə eyni dəyərlər.

*Mənbə:* `src\domain\value_objects\erp.py:479`

**Üzvlər (4):** `EXACT_MATCH`, `LOW_CONFIDENCE_MATCH`, `MANUAL_MATCH`, `UNASSIGNED`

### `MigrationPhase` (str, Enum)

Keçidin addımları — SIRASI dəyişdirilə bilməz.

*Mənbə:* `src\domain\value_objects\infrastructure.py:90`

**Üzvlər (7):** `OPEN_WINDOW`, `DRAIN_BUFFER`, `PREFLIGHT_CHECKSUM`, `COPY_DATA`, `POSTFLIGHT_CHECKSUM`, `SWITCH_CONNECTION`, `CLOSE_WINDOW`

### `MigrationStatus` (str, Enum)

`db_migration_events.status` — DB CHECK-i ilə eyni dəyərlər.

*Mənbə:* `src\domain\value_objects\infrastructure.py:138`

**Üzvlər (4):** `IN_PROGRESS`, `COMPLETED`, `ROLLED_BACK`, `FAILED`

### `NotificationCategory` (str, Enum)

`notifications.category` dəyərləri.

*Mənbə:* `src\domain\value_objects\notifications.py:33`

**Üzvlər (16):** `TIMEOUT_ESCALATION`, `DUAL_CONTROL_PENDING`, `PAYMENT_REMINDER`, `LICENSE_INACTIVE`, `TASK_DEADLINE`, `SAGA_PENDING_RECONCILIATION`, `FINE_ISSUED`, `LEAVE_DECISION`, `SHIFT_SWAP`, `POINTS_RESET_UPCOMING`, `ERP_SYNC_FAILED`, `OFFLINE_BACKLOG`, `HARDWARE_HEALTH`, `BREAK_GLASS_PENDING`, `BREAK_GLASS_DECIDED`, `BREAK_GLASS_TRUSTEE`

### `OffboardingStatus` (str, Enum)

`employee_offboarding_checklists.status` — DB `CHECK` ilə EYNİ.

*Mənbə:* `src\domain\entities\offboarding_checklist.py:65`

**Üzvlər (2):** `IN_PROGRESS`, `COMPLETED`

### `OpenShiftStatus` (str, Enum)

`open_shift_postings.status` — DB `CHECK`-i ilə EYNİ üç dəyər.

*Mənbə:* `src\domain\entities\open_shift.py:78`

**Üzvlər (3):** `OPEN`, `CLAIMED`, `CANCELLED`

### `Operation` (str, Enum)

*Mənbə:* `src\infrastructure\offline\buffer.py:172`

**Üzvlər (2):** `INSERT`, `UPDATE`

### `OvertimeSource` (str, Enum)

`overtime_log.source` — sətrin İDDİA SAHİBİ.

*Mənbə:* `src\domain\value_objects\overtime.py:69`

**Üzvlər (2):** `AUTO_ATTENDANCE`, `MANUAL_HR`

### `PerformanceReviewPeriodType` (str, Enum)

`SystemLimitKey.PERFORMANCE_REVIEW_PERIOD_TYPE` dəyərləri.

*Mənbə:* `src\domain\policies.py:2299`

**Üzvlər (2):** `MONTHLY`, `QUARTERLY`

### `PermissionEffect` (str, Enum)

Fərdi override effekti — rol-defoltdan ÜSTÜNDÜR.

*Mənbə:* `src\domain\value_objects\authorization.py:179`

**Üzvlər (2):** `GRANT`, `DENY`

### `PluginCapability` (str, Enum)

Whitelist API səthi — plugin YALNIZ bunları çağıra bilər.

*Mənbə:* `src\infrastructure\plugins\contracts.py:58`

**Üzvlər (5):** `READ_AGGREGATED_METRICS`, `RENDER_WIDGET`, `REGISTER_PAGE`, `ERP_TRANSFORM`, `REPORT_TRANSFORM`

### `PluginStatus` (str, Enum)

`plugins.status` ilə eyni.

*Mənbə:* `src\infrastructure\plugins\contracts.py:49`

**Üzvlər (4):** `PENDING_APPROVAL`, `APPROVED`, `REJECTED`, `DISABLED`

### `PointsAppealStatus` (str, Enum)

`points_appeals.status` — DB `appeal_status` enum-u ilə EYNİ.

*Mənbə:* `src\domain\value_objects\gamification.py:144`

**Üzvlər (4):** `PENDING`, `APPROVED`, `REJECTED`, `EXPIRED`

### `PointsEntryStatus` (str, Enum)

`points_ledger.status` — DB `points_entry_status` enum-u ilə EYNİ.

*Mənbə:* `src\domain\value_objects\gamification.py:113`

**Üzvlər (3):** `ACTIVE`, `CORRECTED`, `REVERSED`

### `RealtimeState` (str, Enum)

Kanalın cari vəziyyəti.

*Mənbə:* `src\infrastructure\realtime\channel.py:73`

**Üzvlər (3):** `LIVE`, `DEGRADED`, `STOPPED`

### `ReconciliationPolicy` (str, Enum)

`PENDING_RECONCILIATION` statusunun nə vaxt təyin olunacağı.

*Mənbə:* `src\shared\saga_orchestrator.py:89`

**Üzvlər (2):** `ON_ANY_FAILURE`, `ON_COMPENSATION_FAILURE`

### `RedemptionStatus` (str, Enum)

Mükafat mübadiləsinin vəziyyəti (bölmə 6, `can_manage_sales_points`).

*Mənbə:* `src\domain\value_objects\gamification.py:174`

**Üzvlər (4):** `REQUESTED`, `APPROVED`, `REJECTED`, `FULFILLED`

### `ReleaseChannel` (str, Enum)

Buraxılış kanalı — müştərilər `STABLE`, daxili sınaq `BETA`.

*Mənbə:* `src\domain\value_objects\updates.py:173`

**Üzvlər (2):** `STABLE`, `BETA`

### `Resolution` (str, Enum)

`sync_conflicts.resolution` — DB `CHECK` ilə EYNİ dəyərlər.

*Mənbə:* `src\application\use_cases\sync_conflicts.py:172`

**Üzvlər (3):** `KEPT_LOCAL`, `KEPT_REMOTE`, `MERGED`

### `RestrictionKind` (str, Enum)

Bölmə 8-dəki üç məhdud-rejim statusu.

*Mənbə:* `src\domain\value_objects\licensing.py:283`

**Üzvlər (3):** `TIME_DRIFT_DETECTED`, `LICENSE_UNVERIFIED`, `LICENSE_INACTIVE`

### `ReviewDecision` (str, Enum)

*Mənbə:* `src\application\use_cases\fine_review.py:90`

**Üzvlər (2):** `KEEP`, `DISCARD`

### `RolePriority` (IntEnum)

Rol iyerarxiyası — KİÇİK rəqəm DAHA YÜKSƏK səlahiyyət deməkdir.

*Mənbə:* `src\domain\value_objects\authorization.py:37`

**Üzvlər (5):** `ROOT`, `EXECUTIVE`, `ADMIN`, `OPERATIONAL`, `STAFF`

### `SagaStatus` (str, Enum)

Saga instansiyasının vəziyyəti (DB-dəki `saga_instances.status` ilə eyni).

*Mənbə:* `src\shared\saga_orchestrator.py:68`

**Üzvlər (7):** `PENDING`, `RUNNING`, `COMPLETED`, `COMPENSATING`, `COMPENSATED`, `PENDING_RECONCILIATION`, `FAILED`

### `ServerHealth` (str, Enum)

`v_erp_server_health.health` — görünüşdəki CASE ilə eyni dəyərlər.

*Mənbə:* `src\infrastructure\erp\health.py:63`

**Üzvlər (5):** `HEALTHY`, `DEGRADED`, `STALE`, `NEVER_SYNCED`, `INACTIVE`

### `SessionContext` (str, Enum)

`auth_sessions.context` `CHECK`-i ilə EYNİ üç dəyər (schema.sql §17b).

*Mənbə:* `src\domain\entities\auth_session.py:52`

**Üzvlər (3):** `ADMIN_PANEL`, `CAMERA_DASHBOARD`, `KIOSK`

### `ShiftSource` (str, Enum)

`shift_assignments.source` — dəyişikliyin MƏNBƏYİ.

*Mənbə:* `src\domain\entities\shift.py:64`

**Üzvlər (2):** `ADMIN_MATRIX`, `SHIFT_SWAP`

### `SlaState` (str, Enum)

Bir müraciətin SLA vəziyyəti.

*Mənbə:* `src\application\use_cases\developer_console.py:141`

**Üzvlər (4):** `ON_TRACK`, `AT_RISK`, `BREACHED`, `MET`

### `StartupFailureKind` (str, Enum)

Başlanğıc uğursuzluğunun NÖVÜ — ekran davranışını bu təyin edir (DB-4 Faza 4).

*Mənbə:* `src\presentation\composition.py:557`

**Üzvlər (4):** `DATABASE_UNREACHABLE`, `CREDENTIALS_MISSING`, `CREDENTIALS_INVALID`, `IDENTITY_UNAVAILABLE`

### `StartupRoute` (str, Enum)

Splash-dan sonrakı yol — üç halın hər biri fərqli ekrana aparır.

*Mənbə:* `src\presentation\app.py:110`

**Üzvlər (3):** `LOGIN`, `SETUP_WIZARD`, `SCHEMA_MISSING`

### `StorageProviderKind` (str, Enum)

Şəklin harada saxlandığı.

*Mənbə:* `src\domain\value_objects\storage.py:55`

**Üzvlər (2):** `GOOGLE_DRIVE`, `SUPABASE_STORAGE`

### `SupportChannel` (str, Enum)

Müraciətin marşrutu.

*Mənbə:* `src\domain\value_objects\support.py:50`

**Üzvlər (2):** `INTERNAL`, `TECHNICAL`

### `SupportTicketStatus` (str, Enum)

Müraciətin vəziyyəti — «KİM hərəkət etməlidir?» sualının cavabı.

*Mənbə:* `src\domain\value_objects\support.py:111`

**Üzvlər (4):** `OPEN`, `WAITING`, `RESOLVED`, `CLOSED`

### `SwapStatus` (str, Enum)

`shift_swap_requests.status` — DB `shift_swap_status` enum-u ilə EYNİ.

*Mənbə:* `src\domain\entities\shift.py:76`

**Üzvlər (3):** `PENDING_APPROVAL`, `APPROVED`, `REJECTED`

### `SyncStatus` (str, Enum)

`sync_status` enum-u — DB-dəki eyniadlı tiplə üst-üstə düşür.

*Mənbə:* `src\infrastructure\offline\buffer.py:164`

**Üzvlər (3):** `PENDING`, `SYNCED`, `CONFLICT`

### `SystemLimitKey` (str, Enum)

`system_limits.limit_key` dəyərləri — DB seed-i ilə eyni.

*Mənbə:* `src\domain\policies.py:39`

**Üzvlər (232):** `MONTHLY_LEAVE_MINUTES_LIMIT`, `FINE_APPEAL_WINDOW_HOURS`, `LATE_TOLERANCE_MINUTES`, `VERIFICATION_TIMEOUT_MINUTES`, `DUAL_CONTROL_THRESHOLD_MINUTES`, `DUAL_CONTROL_APPROVAL_TIMEOUT_MINUTES`, `PIN_MAX_FAILED_ATTEMPTS`, `PIN_LOCKOUT_MINUTES`, `NTP_MAX_DRIFT_SECONDS`, `MAX_UPLOAD_SIZE_BYTES`, `LEAVE_ALLOWANCE_SOURCE`, `LEAVE_ALLOWANCE_FIXED_MINUTES`, `ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY`, `DELAY_FINE_RATE_PER_MINUTE`, `EXCEPTION_PAGE_SIZE`, `EXCEPTION_MAX_FINDINGS_PER_RULE`, `EXCEPTION_NOTIFY_MIN_SEVERITY`, `EXCEPTION_REVIEW_NOTE_MIN_LENGTH`, `POS_MAX_DISCOUNT_PCT_CEILING`, `BEHAVIOR_BASELINE_WINDOW_DAYS`, `BEHAVIOR_ANOMALY_THRESHOLD_MINUTES`, `BEHAVIOR_BASELINE_MIN_SAMPLE_SIZE`, `BEHAVIOR_ANOMALY_SIGMA_MULTIPLIER`, `OVERTIME_DAILY_NORM_HOURS`, `OVERTIME_WEEKLY_NORM_HOURS`, `OVERTIME_NOTIFY_THRESHOLD_HOURS`, `LABOR_MIN_REST_HOURS`, `LABOR_MANDATORY_BREAK_MINUTES`, `LABOR_BREAK_REQUIRED_AFTER_HOURS`, `LABOR_MAX_CONSECUTIVE_WORK_DAYS`, `STAFFING_PATTERN_BASED_ON_WEEKS`, `STAFFING_CAMPAIGN_WEIGHT_MULTIPLIER`, `OPEN_SHIFT_MAX_LEAD_DAYS`, `OPEN_SHIFT_MAX_CLAIMS_PER_MONTH`, `EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS`, `ANNOUNCEMENT_VISIBILITY_DAYS`, `PERFORMANCE_REVIEW_PERIOD_TYPE`, `PERFORMANCE_REVIEW_KPI_CATALOG`, `ATTRITION_FINE_TREND_WEIGHT`, `ATTRITION_ATTENDANCE_VIOLATION_WEIGHT`, `ATTRITION_NEW_HIRE_RISK_POINTS`, `ATTRITION_NEW_HIRE_THRESHOLD_MONTHS`, `ATTRITION_LEAVE_USAGE_WEIGHT`, `ATTRITION_WINDOW_MONTHS`, `ATTRITION_HIGH_RISK_THRESHOLD`, `BENCHMARK_TREND_MONTHS`, `BENCHMARK_OUTLIER_SIGMA_MULTIPLIER`, `SALES_POINTS_CURRENCY_PER_POINT`, `SALES_POINTS_DISPUTE_WINDOW_HOURS`, `SALES_POINTS_RESET_NOTICE_DAYS`, `LICENSE_CHECK_IN_INTERVAL_SECONDS`, `LICENSE_RETRY_INTERVAL_SECONDS`, `LICENSE_BLOCKED_RECHECK_INTERVAL_SECONDS`, `LICENSE_MIN_OFFLINE_GRACE_DAYS`, `LICENSE_MAX_OFFLINE_GRACE_DAYS`, `LICENSE_DEFAULT_OFFLINE_GRACE_DAYS`, `LICENSE_EXTENSION_DAYS`, `LICENSE_CLOCK_ROLLBACK_TOLERANCE_SECONDS`, `LICENSE_EXPIRY_WARNING_DAYS`, `UPDATE_CHECK_INTERVAL_SECONDS`, `UPDATE_RETRY_INTERVAL_SECONDS`, `UPDATE_MAX_PACKAGE_BYTES`, `ERP_SYNC_PAGE_SIZE`, `ERP_NAME_MATCH_THRESHOLD`, `LEAVE_TYPE_MAX_DURATION_MINUTES`, `DB_MIGRATION_DRAIN_TIMEOUT_SECONDS`, `DB_MIGRATION_MAX_WINDOW_MINUTES`, `EVIDENCE_THUMBNAIL_MAX_EDGE_PX`, `EVIDENCE_FULL_MAX_EDGE_PX`, `PASSWORD_MIN_LENGTH`, `BACKUP_MIN_RETENTION_DAYS`, `BACKUP_RETENTION_DAYS`, `BACKUP_DUMP_TIMEOUT_SECONDS`, `HEALTH_DISK_WARNING_PERCENT`, `HEALTH_DISK_CRITICAL_PERCENT`, `HEALTH_DB_PING_SLOW_MS`, `HEALTH_MEMORY_WARNING_PERCENT`, `HEALTH_MEMORY_CRITICAL_PERCENT`, `HEALTH_HARDWARE_ALERT_COOLDOWN_HOURS`, `DRIVE_QUOTA_WARNING_RATIO`, `DRIVE_QUOTA_WARNING_COOLDOWN_DAYS`, `NTP_POLL_INTERVAL_SECONDS`, `NTP_QUERY_TIMEOUT_SECONDS`, `NTP_SAMPLE_TTL_SECONDS`, `NTP_MAX_ROUND_TRIP_SECONDS`, `SERVER_TIME_SYNC_INTERVAL_SECONDS`, `SERVER_TIME_MAX_OFFLINE_TRUST_SECONDS`, `LOCAL_CLOCK_MANIPULATION_THRESHOLD_SECONDS`, `LOCAL_CLOCK_MANIPULATION_NOTIFY`, `MAX_REGISTERED_DEVICES`, `DEVICE_APPROVAL_REQUIRED`, `DEVICE_INACTIVITY_DAYS`, `ERP_MATCH_AMBIGUITY_MARGIN`, `ERP_SYNC_MAX_PARALLEL_SERVERS`, `ERP_SYNC_MAX_PAGES_PER_RUN`, `ERP_REQUEST_TIMEOUT_SECONDS`, `ERP_MAX_RETRIES`, `ERP_FILE_EXCHANGE_SYNC_INTERVAL_SECONDS`, `KIOSK_RESTART_WINDOW_MINUTES`, `KIOSK_MAX_RESTARTS_PER_WINDOW`, `KIOSK_RESTART_BACKOFF_SECONDS`, `DEVELOPER_DIRECTORY_STALE_DAYS`, `NOTIFY_MAX_BATCH_SIZE`, `NOTIFY_MAX_ATTEMPTS`, `NOTIFY_RETRY_BACKOFF_MINUTES`, `NOTIFY_POLL_INTERVAL_SECONDS`, `EMAIL_SMTP_TIMEOUT_SECONDS`, `CRASH_MAX_REPORTS_PER_FINGERPRINT`, `REALTIME_POLL_INTERVAL_SECONDS`, `REALTIME_RECONNECT_BACKOFF_SECONDS`, `OFFLINE_SYNC_BATCH_SIZE`, `OFFLINE_RETRY_BACKOFF_SECONDS`, `OFFLINE_SQLITE_TIMEOUT_SECONDS`, `OFFLINE_BACKLOG_MAX_HOURS`, `OFFLINE_BACKLOG_MAX_ENTRIES`, `OFFLINE_BACKLOG_WARNING_COOLDOWN_HOURS`, `DB_POOL_MIN_SIZE`, `DB_POOL_MAX_SIZE`, `DB_CONNECT_TIMEOUT_SECONDS`, `DRIVE_TOKEN_REFRESH_MARGIN_SECONDS`, `DRIVE_REQUEST_TIMEOUT_SECONDS`, `DRIVE_MAX_RETRIES`, `DRIVE_OAUTH_FLOW_TIMEOUT_SECONDS`, `EVIDENCE_JPEG_QUALITY`, `UPLOAD_CLAIM_STALE_AFTER_SECONDS`, `IMAGE_CACHE_TTL_SECONDS`, `IMAGE_CACHE_MAX_BYTES`, `PLUGIN_SANDBOX_TIMEOUT_SECONDS`, `PLUGIN_SANDBOX_MAX_OUTPUT_BYTES`, `UPDATE_VERIFY_TIMEOUT_SECONDS`, `UPDATE_UPLOAD_TIMEOUT_SECONDS`, `UPDATE_DOWNLOAD_TIMEOUT_SECONDS`, `UPDATE_SIGNED_URL_TTL_SECONDS`, `UPDATE_CATALOG_FETCH_LIMIT`, `SUPPORT_FIRST_RESPONSE_SLA_HOURS`, `SUPPORT_RESOLUTION_SLA_HOURS`, `SUPPORT_SLA_AT_RISK_RATIO`, `CRASH_WIDESPREAD_INSTALLATION_THRESHOLD`, `CRASH_DASHBOARD_TOP_LIMIT`, `SHIFT_SWAP_MAX_LEAD_DAYS`, `LICENSE_PAYMENT_REMINDER_OFFSET_DAYS`, `SALES_REVIEW_QUEUE_PAGE_SIZE`, `AUDIT_LOG_MAX_PAGE_SIZE`, `AUDIT_LOG_DEFAULT_PAGE_SIZE`, `BACKUP_HISTORY_PAGE_SIZE`, `ANNOUNCEMENT_LIST_PAGE_SIZE`, `SUPPORT_THREAD_PAGE_SIZE`, `TELEGRAM_NOTIFY_MODE`, `TELEGRAM_REQUEST_TIMEOUT_SECONDS`, `TELEGRAM_POLL_INTERVAL_SECONDS`, `SUPPORT_AUTO_CLOSE_DAYS`, `SUPPORT_WAITING_REMINDER_DAYS`, `SYNC_CONFLICT_PAGE_SIZE`, `SHIFT_SWAP_HISTORY_PAGE_SIZE`, `FINE_APPEAL_HISTORY_PAGE_SIZE`, `SETUP_RECOMMENDED_ADMIN_COUNT`, `SHIFT_MATRIX_WINDOW_DAYS`, `EVIDENCE_UPLOAD_POLL_INTERVAL_SECONDS`, `EVIDENCE_UPLOAD_RETENTION_DAYS`, `FACE_ENROLLMENT_GRACE_DAYS`, `ERP_MATCH_LOW_CONFIDENCE_PERCENT`, `DEVELOPER_CRASH_ROW_LIMIT`, `DEVELOPER_TICKET_ROW_LIMIT`, `SCHEDULER_POLL_INTERVAL_MINUTES`, `SCHEDULER_NIGHTLY_HOUR`, `SCHEDULER_LEASE_MINUTES`, `SCHEDULER_MAX_ATTEMPTS`, `FIELD_REPORT_AUDIT_INTERVAL_DAYS`, `FIELD_REPORT_MAX_PHOTOS`, `FIELD_REPORT_MIN_DETAIL_LENGTH`, `FIELD_REPORT_TASK_DEADLINE_DAYS`, `FIELD_REPORT_TASK_ASSIGNEE_ROLE`, `ANNUAL_LEAVE_BASE_ENTITLEMENT_DAYS`, `ANNUAL_LEAVE_SENIORITY_PERIOD_YEARS`, `ANNUAL_LEAVE_SENIORITY_BONUS_DAYS`, `ANNUAL_LEAVE_SENIORITY_BONUS_MAX_DAYS`, `ANNUAL_LEAVE_CARRYOVER_MAX_DAYS`, `ANNUAL_LEAVE_CARRYOVER_DEADLINE_MONTH`, `ANNUAL_LEAVE_CARRYOVER_DEADLINE_DAY`, `ANNUAL_LEAVE_ACCRUAL_PERIOD`, `ANNUAL_LEAVE_ACCRUAL_RATE_DAYS_PER_PERIOD`, `ANNUAL_LEAVE_DAY_COUNT_MODE`, `BULK_IMPORT_MAX_ROWS`, `BULK_IMPORT_PREVIEW_ERROR_LIMIT`, `EXECUTIVE_DIGEST_DEFAULT_FREQUENCY`, `EXECUTIVE_DIGEST_METRIC_CATALOG`, `EXECUTIVE_DIGEST_WEEKLY_WEEKDAY`, `REPORT_RANGE_MAX_DAYS`, `EXPORT_STORE_ABSENCE_ANOMALY_PCT`, `EXPORT_STORE_ANOMALY_MIN_EMPLOYEES`, `EXPORT_PERIOD_DELTA_SIGNIFICANT`, `EXPORT_CORRECTION_REASON_MIN_LENGTH`, `LUNCH_BREAK_DURATION_MINUTES`, `LUNCH_BREAK_DAILY_COUNT`, `TEA_BREAK_DURATION_MINUTES`, `TEA_BREAK_DAILY_COUNT`, `FACE_ENROLLMENT_MIN_QUALITY`, `FACE_ENROLLMENT_FRAME_COUNT`, `FACE_MISMATCH_LOCKOUT_THRESHOLD`, `FACE_LIVENESS_ACTIONS`, `FACE_MATCH_TOLERANCE`, `FACE_LOW_CONFIDENCE_TOLERANCE`, `FACE_REENROLLMENT_REMINDER_MONTHS`, `FACE_EXEMPTION_MAX_DAYS`, `FACE_VERIFICATION_LOG_RETENTION_MONTHS`, `FACE_VERIFICATION_MAX_SECONDS`, `CAMERA_QUEUE_STORE_FILTER_THRESHOLD`, `DASHBOARD_GRID_COLUMNS`, `ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES`, `ADMIN_PANEL_SESSION_ABSOLUTE_TIMEOUT_HOURS`, `CAMERA_DASHBOARD_SESSION_ABSOLUTE_TIMEOUT_HOURS`, `KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS`, `KIOSK_STORE_PIN_LOCKOUT_MINUTES`, `FINE_APPEAL_ESCALATION_DAYS`, `FINE_REVIEW_OVERDUE_DAYS`, `FORMER_EMPLOYEE_DATA_RETENTION_MONTHS`, `EMPLOYEE_REFERRAL_BONUS_POINTS`, `SELF_CORRECTION_REQUEST_WINDOW_DAYS`, `SELF_CORRECTION_REQUEST_MAX_COUNT`, `SHIFT_HANDOFF_NOTE_MAX_CHARS`, `SHIFT_HANDOFF_VISIBILITY_HOURS`, `BREAK_GLASS_MAX_DURATION_MINUTES`, `BREAK_GLASS_APPROVAL_WINDOW_MINUTES`, `BREAK_GLASS_MAX_GRANTS_PER_MONTH`, `WORKLOAD_FAIRNESS_MAX_GAP`, `BEHAVIOR_PAIR_CORRELATION_THRESHOLD`, `BEHAVIOR_PAIR_MIN_SHARED_DAYS`, `BEHAVIOR_PAIR_SYNC_MINUTES`, `UI_LANGUAGE`, `UI_CARD_SHADOWS`, `SUPPORT_CHAT_MAX_MESSAGES_PER_MINUTE`, `SUPPORT_CHAT_LOCKOUT_MINUTES`

### `SystemRole` (str, Enum)

7 defolt sistem rolu (spesifikasiya bölmə 3).

*Mənbə:* `src\domain\value_objects\authorization.py:99`

**Üzvlər (7):** `ROOT`, `CEO`, `ADMIN`, `HR_ADMIN`, `STORE_MANAGER`, `CAMERA_OPERATOR`, `SELLER`

### `TaskPriority` (str, Enum)

*Mənbə:* `src\domain\entities\task.py:100`

**Üzvlər (3):** `LOW`, `NORMAL`, `HIGH`

### `TaskSource` (str, Enum)

`tasks.source` — tapşırığın MƏNBƏYİ (`v2backlog.md` Faza 4.2).

*Mənbə:* `src\domain\entities\task.py:106`

**Üzvlər (2):** `ASSIGNED`, `EMPLOYEE_SELF_CORRECTION`

### `TaskStatus` (str, Enum)

`tasks.status` — DB `task_status` enum-u ilə EYNİ dəyərlər.

*Mənbə:* `src\domain\entities\task.py:71`

**Üzvlər (6):** `OPEN`, `EVIDENCE_SUBMITTED`, `APPROVED`, `REJECTED`, `OVERDUE`, `CANCELLED`

### `TelegramNotifyMode` (str, Enum)

`SystemLimitKey.TELEGRAM_NOTIFY_MODE` dəyərləri (CHAT-1 Faza 7).

*Mənbə:* `src\domain\policies.py:2268`

**Üzvlər (3):** `ALL`, `URGENT_ONLY`, `DISABLED`

### `ThemeMode` (str, Enum)

İstifadəçinin Ayarlar ekranındakı seçimi (`user_preferences.theme`).

*Mənbə:* `src\presentation\theme\tokens.py:191`

**Üzvlər (3):** `LIGHT`, `DARK`, `SYSTEM`

### `TimeTrustLevel` (str, Enum)

Vaxt-möhürünün mənbəyi və etibarlılıq dərəcəsi.

*Mənbə:* `src\domain\value_objects\time_integrity.py:54`

**Üzvlər (3):** `SERVER_VERIFIED`, `MONOTONIC_ESTIMATE`, `UNTRUSTED`

### `TransferStatus` (str, Enum)

`employee_transfer_requests.status` — DB `employee_transfer_status` enum-u ilə EYNİ.

*Mənbə:* `src\domain\entities\employee_transfer.py:57`

**Üzvlər (3):** `PENDING_APPROVAL`, `APPROVED`, `REJECTED`

### `TrendDirection` (str, Enum)

Ötən dövrlə müqayisədə RƏQƏMİN xam istiqaməti (yaxşı/pis DEYİL).

*Mənbə:* `src\application\use_cases\multi_store_benchmark.py:196`

**Üzvlər (3):** `UP`, `DOWN`, `FLAT`

### `UpdateAction` (str, Enum)

`decide()` nəticəsi.

*Mənbə:* `src\domain\value_objects\updates.py:180`

**Üzvlər (4):** `UP_TO_DATE`, `OPTIONAL`, `MANDATORY`, `REFUSED_DOWNGRADE`

### `UploadOwnerType` (str, Enum)

Növbə elementinin hansı domen sətrinə aid olduğu (bax modul başlığı).

*Mənbə:* `src\infrastructure\storage\upload_queue.py:248`

**Üzvlər (5):** `FINE`, `EMPLOYEE_DOCUMENT`, `FIELD_REPORT`, `SUPPORT_MESSAGE`, `FINE_APPEAL`

### `UploadStatus` (str, Enum)

*Mənbə:* `src\infrastructure\storage\upload_queue.py:234`

**Üzvlər (5):** `PENDING`, `PROCESSING`, `UPLOADED`, `FAILED`, `REJECTED`

### `WorkerStatus` (Enum)

İşçi Ana Ekranındakı beş vəziyyət.

*Mənbə:* `src\presentation\widgets\worker_status.py:33`

**Üzvlər (5):** `NOT_STARTED`, `PENDING_CHECK_IN`, `VERIFIED`, `OUTSIDE`, `PENDING_RETURN`

### `_NetworkAggregation` (str, Enum)

Şəbəkə-miqyaslı dəyər CƏM (say/saat) yoxsa ORTALAMA (faiz/bal) olsun.

*Mənbə:* `src\application\use_cases\multi_store_benchmark.py:144`

**Üzvlər (2):** `SUM`, `AVERAGE`

## 3.4 Use case-lər — keçid cədvəli

Hər ictimai metod bir KEÇİDDİR. CLAUDE.md §6-nın naxışı: səlahiyyət →
domen qaydası entity-də → yazma → audit → bildiriş.

### `AdminLoginUseCase`

*Mənbə:* `src\application\use_cases\authentication.py:255`

İstifadəçi adı + şifrə girişi (bölmə 2, qərar SEC-016).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `login` | `tenant_id`, `username`, `password`, `stored_hash`, `pepper_version`, `ip_address`, `machine_name` | İstifadəçi adı + şifrə yoxlaması. |

### `AnnouncementUseCase`

*Mənbə:* `src\application\use_cases\announcements.py:108`

`can_broadcast_announcements` sahibi elan yazır/geri çəkir/oxuyur.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `broadcast` | `tenant_id`, `actor`, `draft` | `[Yayımla]` — yeni elan yaradır (redaktə YOXDUR, yalnız geri çəkmə). |
| `withdraw` | `tenant_id`, `actor`, `announcement_id` | `[Geri Çək]` — soft delete, sətir SİLİNMİR (`Announcement.withdraw` başlığı). |
| `list_recent` | `tenant_id`, `actor`, `limit` | Admin panelinin siyahısı — YARADAN görür, əhatədən ASILI OLMADAN. |
| `list_for_employee` | `tenant_id`, `employee` | İşçi Ana Ekranının "Elanlar" kartı. |

### `AnnualLeaveUseCase`

*Mənbə:* `src\application\use_cases\annual_leave.py:203`

İllik məzuniyyət haqqı, sorğusu və təsdiqi (#28).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `policy` | `tenant_id` | ROOT parametrlərindən qurulmuş siyasət — HƏR ÇAĞIRIŞDA yenidən oxunur. |
| `my_balance` | `tenant_id`, `employee` | İşçinin ÖZ balansı — səlahiyyət TƏLƏB OLUNMUR. |
| `balance_for` | `tenant_id`, `actor`, `employee`, `year` | HR panelinin "işçinin balansı" görünüşü — flag TƏLƏB OLUNUR. |
| `list_balances` | `tenant_id`, `actor`, `year` | HR panelinin il üzrə balans siyahısı. |
| `adjust_balance` | `tenant_id`, `actor`, `employee`, `year`, `entitled_days`, `carried_over_days`, `reason` | Balansın ƏL İLƏ düzəlişi (miras haqq, məhkəmə qərarı, idxal səhvi). |
| `submit` | `tenant_id`, `employee`, `start_date`, `end_date` | İşçi Ana Ekranındakı `[Məzuniyyət Sorğusu]`. |
| `pending_inbox` | `tenant_id`, `actor`, `limit` | `can_manage_leave_balances` sahibinin təsdiq növbəsi. |
| `my_requests` | `employee`, `limit` | İşçinin öz sorğu tarixçəsi — səlahiyyət tələb olunmur. |
| `approve` | `tenant_id`, `approver`, `request_id`, `employee` | `[Təsdiqlə]` — çıxılan gün DONDURULUR, balans DB qatında azalır. |
| `approve_sick_leave` | `tenant_id`, `approver`, `request_id`, `document_reference` | `[Xəstəlik İcazəsi Kimi Təsdiqlə]` — BALANSA TOXUNMUR (HR-5). |
| `reject` | `tenant_id`, `approver`, `request_id`, `reason` | `[Rədd Et]` — səbəb MƏCBURİDİR, balansa TOXUNULMUR. |
| `return_early` | `tenant_id`, `actor`, `request_id`, `reason`, `return_date` | İşçi məzuniyyətdən ERKƏN qayıdır — QALAN günlər balansa dönür. |
| `cancel` | `tenant_id`, `actor`, `request_id`, `reason` | Təsdiqlənmiş məzuniyyətin ləğvi — BALANS GERİ QAYTARILIR. |
| `run_year_rollover` | `tenant_id`, `now` | `ANNUAL_LEAVE_YEAR_ROLLOVER` — accrual + köçürmə + "istifadə et ya itir". |

### `AttritionRiskUseCase`

*Mənbə:* `src\application\use_cases\attrition_risk.py:194`

Gecəlik hesablama + `can_view_attrition_risk` sahibinin oxu yolu.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `recalculate_all` | `tenant_id`, `now` | Bütün işçilər üçün balı yenidən hesablayır (planlaşdırılmış iş). |
| `list_for_tenant` | `tenant_id`, `actor` | `can_view_attrition_risk` sahibinin "riskli işçilər" siyahısı. |

### `AuditQueryUseCase`

*Mənbə:* `src\application\use_cases\audit_query.py:166`

Audit Log Viewer-in arxa tərəfi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `search` | `tenant_id`, `actor`, `filters` | Süzülmüş audit səhifəsi qaytarır. |
| `available_actions` | `tenant_id`, `actor` | Süzgəc dropdown-u — baxış hüququ eynidir. |

### `BackupAccessUseCase`

*Mənbə:* `src\application\use_cases\backup_access.py:108`

«Ehtiyat Nüsxə və Bərpa» ekranının səlahiyyət qapısı.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `restore_points` | `tenant_id`, `actor` | Mövcud bərpa nöqtələri — ən yenidən köhnəyə. |
| `create_now` | `tenant_id`, `actor` | `[İndi Nüsxə Yarat]` — planlaşdırılmış gecə nüsxəsindən ƏLAVƏ. |
| `restore` | `tenant_id`, `actor`, `record`, `target_dsn`, `confirmation` | `[Əvvəlki tarixə Bərpa Et]` — yazılı təsdiq servisdə yoxlanılır. |

### `BehaviorBaselineUseCase`

*Mənbə:* `src\application\use_cases\behavior_baseline.py:103`

Hər işçi üçün son N günün orta check-in vaxtını/kənarlaşmasını yazır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `recalculate_all` | `tenant_id`, `now` | Bütün işçilər üçün baz xətti yenidən yazır (planlaşdırılmış iş). |

### `BreakGlassUseCase`

*Mənbə:* `src\application\use_cases\break_glass.py:111`

Ehtiyat-admin reyestri + vaxt-məhdud fövqəladə səlahiyyət.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `designate_trustee` | `tenant_id`, `actor`, `employee_id` | Root ehtiyat-admin təyin edir — BÖHRANDAN ƏVVƏL. |
| `revoke_trustee` | `tenant_id`, `actor`, `employee_id` | Root təyinatı ləğv edir — sətir soft-delete olur. |
| `trustees` | `tenant_id`, `actor` | Reyestrin oxunması — `can_manage_break_glass` VƏ ya təsdiqləyici görür. |
| `request_access` | `tenant_id`, `actor`, `reason` | Ehtiyat-admin fövqəladə səlahiyyət istəyir. |
| `approve` | `tenant_id`, `approver`, `grant_id` | İkinci-etibarlı şəxs təsdiqləyir — səlahiyyət BU ANDAN qüvvəyə minir. |
| `reject` | `tenant_id`, `approver`, `grant_id`, `reason` | İkinci-etibarlı şəxs rədd edir. |
| `revoke` | `tenant_id`, `actor`, `grant_id`, `reason` | Root qayıdıb aktiv səlahiyyəti vaxtından əvvəl dayandırır. |
| `pending_inbox` | `tenant_id`, `actor` | Təsdiq gözləyən sorğular. |
| `has_effective_root` | `tenant_id`, `employee_id`, `at` | Bu işçinin BU ANDA qüvvədə olan fövqəladə səlahiyyəti varmı. |
| `is_active_trustee` | `tenant_id`, `employee_id` | Bu işçi AKTİV ehtiyat-admindirmi — YALNIZ MARŞRUTLAMA üçün oxu. |
| `may_manage` | `tenant_id`, `actor` | Reyestr İDARƏETMƏSİnin görünürlük sualı (`trustees` ilə EYNİ qapı). |
| `open_grant_for` | `tenant_id`, `employee_id` | İşçinin açıq (gözləyən və ya aktiv) sorğusu — ÖZ status kartı üçün. |
| `active_grants` | `tenant_id`, `actor` | Qüvvədə olan fövqəladə səlahiyyətlər — təsdiqləyici görür. |
| `expire_due` | `tenant_id` | Vaxtı keçmiş sorğuları/səlahiyyətləri bağlayır. |
| `retry_vendor_reports` | `tenant_id` | Vendor bazasına çatmamış sətirləri yenidən göndərir. |

### `BulkEmployeeImportUseCase`

*Mənbə:* `src\application\use_cases\bulk_operations.py:410`

CSV-əsaslı toplu işçi idxalı (#29) — bax modul başlığı.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `preview_csv` | `tenant_id`, `actor`, `csv_bytes` | Fayl → sətir-sətir yoxlama, HEÇ NƏ YAZILMIR. |
| `import_employees` | `tenant_id`, `actor`, `csv_bytes`, `file_ref` | Fayl → TƏSDİQ → sətir-sətir yaratma (bax modul başlığı). |
| `recent_operations` | `tenant_id`, `actor`, `limit` | Root panelinin "son toplu əməliyyatlar" siyahısı. |

### `CampaignPeriodsUseCase`

*Mənbə:* `src\application\use_cases\campaign_periods.py:97`

Root/CEO kampaniya aralıqlarını daxil edir, siyahısını görür, söndürür.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `create_period` | `tenant_id`, `actor`, `name`, `start_date`, `end_date` | — |
| `periods` | `tenant_id`, `actor` | Siyahı EYNİ flag ilə açılır — kampaniya planı həssas HR məlumatıdır. |
| `deactivate_period` | `tenant_id`, `actor`, `period_id` | Soft-delete — köhnə kampaniya keçmiş nümunənin HİSSƏSİDİR (089). |

### `ChecklistItemTemplateUseCase`

*Mənbə:* `src\application\use_cases\catalog_management.py:337`

Checklist bənd şablonları kataloqu (Faza 3.4 + 4.1 ORTAQ) — Root idarə edir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_for_management` | `tenant_id`, `actor`, `owner_type`, `owner_key` | — |
| `list_for_instantiation` | `tenant_id`, `owner_type`, `owner_key` | Yeni checklist YARADILARKƏN köçürülən aktiv bəndlər. |
| `save` | `tenant_id`, `actor`, `entry` | — |
| `deactivate` | `tenant_id`, `actor`, `template_id` | — |

### `CredentialResetUseCase`

*Mənbə:* `src\application\use_cases\authentication.py:1042`

Şifrə/PIN sıfırlanması — E-POÇT TOKEN AXINI YOXDUR (bölmə 2).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `reset_password` | `actor`, `subject` | Admin-tier istifadəçi üçün müvəqqəti şifrə təyin edir. |
| `reset_pin` | `actor`, `subject` | İşçi üçün müvəqqəti PIN təyin edir. |

### `DailyAttendanceSheetUseCase`

*Mənbə:* `src\application\use_cases\daily_attendance.py:109`

Gündəlik Tabel — avtomatik ön-doldurma, müqayisə, təsdiq.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `open_sheet` | `tenant_id`, `actor`, `store_id`, `sheet_date` | Tabeli açır və avtomatik doldurur (bölmə 3). |
| `pending_sheets` | `tenant_id`, `actor` | Təsdiq gözləyən tabellər — HR nəzarəti üçün (bölmə 3). |
| `annotate_line` | `tenant_id`, `actor`, `store_id`, `sheet_date`, `employee_id`, `note` | Sətrə kontekst qeydi ("PIN sistemi işləmirdi, şifahi təsdiq"). |
| `save_draft_note` | `tenant_id`, `actor`, `store_id`, `note`, `sheet_date` | «Qaralama Saxla» — tabelə aid ümumi qeyd, TƏSDİQ ETMƏDƏN. |
| `confirm` | `tenant_id`, `actor`, `store_id`, `sheet_date`, `manager_note` | Store Manager tabeli təsdiqləyir; uyğunsuzluq varsa HR-a bildiriş. |
| `reopen` | `tenant_id`, `actor`, `approver`, `store_id`, `sheet_date`, `reason` | Təsdiqlənmiş tabeli yenidən açır — İKİ ŞƏXS, MƏCBURİ SƏBƏB, AUDİT. |
| `worked_days_in_period` | `tenant_id`, `store_id`, `start`, `end` | Dövr üzrə faktiki işlənilən gün sayı — Attendance Report üçün. |

### `DashboardLayoutUseCase`

*Mənbə:* `src\application\use_cases\dashboard_layout.py:503`

Düzülüşü yükləyir, süzür və saxlayır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `view_for` | `actor`, `tenant_id` | İstifadəçinin görə biləcəyi widget-lər + onun düzülüşü. |
| `save` | `actor`, `tenant_id`, `layout` | Yeni düzülüşü saxlayır — icazəsiz açarlar ATILIR. |
| `reset` | `actor`, `tenant_id` | Defolt düzülüşə qaytarır. |

### `DatabaseSwitchUseCase`

*Mənbə:* `src\application\use_cases\db_switch.py:120`

`[İnfrastruktur Və Baza Ayarları]` panelinin arxasındakı orkestrator.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `preflight` | `tenant_id`, `actor`, `plan` | Təsdiq modalından ƏVVƏL göstərilən xəbərdarlıqlar. |
| `execute` | `tenant_id`, `actor`, `plan` | Keçidi icra edir — heç vaxt yarımçıq vəziyyət qoymur. |
| `history` | `tenant_id`, `actor` | Keçid tarixçəsi — paneldəki jurnal cədvəli. |

### `DeviceRegistryUseCase`

*Mənbə:* `src\application\use_cases\device_registry.py:122`

Cihaz qeydiyyatı, təsdiqi və lisenziya sayğacı.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `register_self` | `tenant_id`, `device_id`, `fingerprint`, `machine_name`, `device_type` | Cihaz özünü tanıdır — ilk açılışda və hər sonrakı açılışda. |
| `approve` | `tenant_id`, `actor`, `device_id`, `store_id`, `device_name`, `device_type` | Admin cihazı təsdiqləyir və filiala təyin edir. |
| `block` | `tenant_id`, `actor`, `device_id`, `reason` | Cihazı bloklayır — oğurlanmış/çıxarılmış PC üçün. |
| `accept_fingerprint` | `tenant_id`, `actor`, `device_id` | Admin gözləyən aparat izini qəbul edir — xəbərdarlığı bağlayır. |
| `reactivate` | `tenant_id`, `actor`, `device_id` | Bloklanmış cihazı bərpa edir — limit YENİDƏN yoxlanılır. |
| `reassign_store` | `tenant_id`, `actor`, `device_id`, `store_id` | Cihazı başqa filiala köçürür (PC fiziki olaraq daşınıb). |
| `find_by_code` | `tenant_id`, `actor`, `code` | Admin telefonla eşitdiyi kodla cihazı tapır. |
| `list_pending` | `tenant_id`, `actor` | — |
| `list_all` | `tenant_id`, `actor` | — |
| `license_usage` | `tenant_id` | «12 / 25 cihaz istifadə olunur» sətri. |
| `block_inactive_devices` | `tenant_id` | Passivlik həddini keçmiş cihazları bloklayır (planlaşdırılmış iş). |

### `DualControlDeadlockGuardUseCase`

*Mənbə:* `src\application\use_cases\dual_control_guard.py:102`

Dual-control təsdiqçisinin mövcudluğunu yoxlayır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `check` | `tenant_id` | BÜTÜN kritik flagların örtüyünü yoxlayır və boşluq üçün xəbərdarlıq verir. |
| `check_before_flag_loss` | `tenant_id`, `losing_flags` | Subyektin DAŞIDIĞI kritik flaglar itirilməzdən ƏVVƏL yoxlayır (AF-1/AF-8). |
| `check_before_change` | `tenant_id`, `removing_approver` | İstifadəçi silinərkən/rolu dəyişərkən çağırılır (bölmə 3). |

### `EmergencyAccessRecoveryUseCase`

*Mənbə:* `src\application\use_cases\authentication.py:1200`

Son tədbir: tenant-ın BÜTÜN admin hesabları itirilibsə (bölmə 2).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `recover` | `tenant_id`, `target`, `developer_reference`, `active_admin_count`, `tenant_contact`, `verified_contact` | Args: active_admin_count: Tenant-da qalan aktiv admin-tier hesab sayı. |

### `EmployeeDocumentUseCase`

*Mənbə:* `src\application\use_cases\employee_documents.py:100`

`can_manage_employee_documents` sahibi sənəd qeydlərini yazır/oxuyur.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_for_employee` | `tenant_id`, `actor`, `employee_id`, `include_inactive` | İşçi redaktə ekranının "Sənədlər" bölməsi. |
| `create_document` | `tenant_id`, `actor`, `employee_id`, `draft` | Yeni sənəd sətri yaradır — UPSERT DEYİL (bir işçinin ÇOX sənədi ola bilər). |
| `update_document` | `tenant_id`, `actor`, `document_id`, `doc_number`, `expiry_date`, `is_blocking` | Redaktə edilə bilən sahələri yeniləyir (`doc_type` DƏYİŞMİR). |
| `attach_file` | `tenant_id`, `actor`, `document_id`, `file_ref` | Skanı bağlayır — `file_ref` NULL-dan dolur (HR faylı sonra əlavə edə bilər). |
| `attach_uploaded_file` | `tenant_id`, `document_id`, `file_ref` | Sübut yükləmə NÖVBƏSİ (`EvidenceUploadWorker`) bitdikdə çağırılır. |
| `deactivate_document` | `tenant_id`, `actor`, `document_id`, `reason` | Soft delete — sətir SİLİNMİR (migrations/020 başlığı). |
| `notify_expiring_documents` | `tenant_id` | Bitmə tarixinə 30/14/7 gün qalan sənədlər üçün xəbərdarlıq göndərir. |

### `EmployeeOffboardingChecklistUseCase`

*Mənbə:* `src\application\use_cases\offboarding_checklist.py:80`

Checklist-in başladılması, bəndlərin cavablanması, tamamlanması.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `start_checklist` | `tenant_id`, `initiated_by`, `employee_id` | Deaktivasiyadan SONRA çağırılır — Root şablonundan bəndləri köçürür. |
| `answer_item` | `tenant_id`, `actor`, `checklist_id`, `item_id`, `passed`, `notes` | — |
| `complete` | `tenant_id`, `actor`, `checklist_id` | `[Checklist-i Bağla]` — bloklayıcı bəndlər həll olunmayıbsa RƏDD edir. |
| `get_active_for_employee` | `actor`, `employee_id` | — |

### `EmployeeProfileAccessUseCase`

*Mənbə:* `src\application\use_cases\employee_profile.py:78`

Panelin açıla bilib-bilməyəcəyini həll edir və məzmunu qurur.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `can_view` | `viewer`, `subject` | — |
| `require_view` | `viewer`, `subject` | — |
| `build_view` | `viewer`, `subject` | Paneli qurur. |

### `ErpConnectionWizardUseCase`

*Mənbə:* `src\application\use_cases\erp_connection.py:134`

Server əlavə etmə/redaktə/geri qaytarma axını.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `test_connection` | `actor`, `draft`, `now` | `[Bağlantını Test Et]` — heç nə yazmır. |
| `save_new` | `actor`, `draft`, `now` | Yeni server — YALNIZ test uğurlu olduqda aktiv yaradılır. |
| `save_existing` | `actor`, `server_id`, `draft`, `now` | Mövcud serverin konfiqurasiyasını əvəz edir (əvvəlki backup-a düşür). |
| `rollback` | `actor`, `server_id`, `now` | «Bir kliklə geri qaytar» — sonuncu İŞLƏK konfiqurasiya bərpa olunur. |
| `set_status` | `actor`, `server_id`, `status`, `now`, `reason` | Aktivləşdirir/deaktiv edir — sətir SİLİNMİR (tarixi satışlar qalır). |
| `mappings_for` | `actor`, `now` | Cari xəritələmə siyahısı — «hansı mağaza hansı serverdən oxuyur». |
| `map_store` | `actor`, `server_id`, `store_id`, `one_c_store_code`, `now` | Mağazanı serverə bağlayır (və ya 1C kodunu yeniləyir). |
| `unmap_store` | `actor`, `server_id`, `store_id`, `now` | Bağlantını silir — TARİXİ satışlar toxunulmaz qalır. |

### `ExceptionEngineUseCase`

*Mənbə:* `src\application\use_cases\exception_engine.py:198`

Qaydaları işlədən, jurnalı yazan və oxuyan vahid motor.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `register_rule` | `rule` | Qaydanı motora bağlayır — GENİŞLƏNMƏ NÖQTƏSİ. |
| `registered_sources` | — | Qeydiyyatdan keçmiş mənbə kodları — icra sırası ilə. |
| `run` | `tenant_id`, `now` | Bütün qeydiyyatlı qaydaları işlədib tapıntıları jurnala yazır. |
| `list_open` | `tenant_id`, `actor`, `store_ids`, `limit` | Açıq istisnalar — "İstisnalar" ekranının məlumat mənbəyi. |
| `get_view` | `tenant_id`, `actor`, `exception_id` | Tək istisnanın detal görünüşü (ekranın yan paneli). |
| `mark_reviewed` | `tenant_id`, `actor`, `exception_id`, `note` | `[Nəzərdən Keçirildi]` — OPEN → REVIEWED. |
| `dismiss` | `tenant_id`, `actor`, `exception_id`, `note` | `[Rədd Et]` — OPEN → DISMISSED. |

### `ExecutiveDigestUseCase`

*Mənbə:* `src\application\use_cases\executive_digest.py:209`

#30 — konfiqurasiya YAZI/OXU yolu + planlayıcı girişi (`run`).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_for_management` | `tenant_id`, `actor` | İdarəetmə ekranı — deaktivlər DƏ görünür (yenidən aktivləşdirmək üçün). |
| `configure` | `tenant_id`, `actor`, `recipient_role`, `metrics`, `frequency` | Yeni konfiqurasiya yaradır/mövcudu redaktə edir (UPSERT). |
| `deactivate` | `tenant_id`, `actor`, `config_id` | — |
| `run` | `tenant_id`, `now`, `scheduled_for` | `EXECUTIVE_DIGEST_RUN` (DAILY, LIGHT) planlayıcı girişi. |

### `ExportPreflightUseCase`

*Mənbə:* `src\application\use_cases\export_preflight.py:271`

Pre-export doğrulama ekranının arxa tərəfi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `review` | `tenant_id`, `actor`, `rows`, `report_range`, `previous_rows`, `role_code`, `export_type`, `store_id` | Excel yaranmazdan ƏVVƏLKİ tam mənzərə. |
| `previous_range` | `report_range` | EYNİ UZUNLUQDA əvvəlki aralıq (bax modul başlığı). |
| `record_correction` | `tenant_id`, `actor`, `employee_id`, `target_date`, `field_code`, `old_value`, `new_value`, `reason`, `export_type` | Manual düzəlişi yazır (bənd D) — SƏBƏB MƏCBURİDİR. |
| `list_corrections` | `tenant_id`, `report_range`, `export_type` | Aralığın düzəlişləri — `review()`-dən AYRI oxu yolu. |

### `FaceControlExemptionUseCase`

*Mənbə:* `src\application\use_cases\face_control.py:2360`

PIN-only istisnasının təyinatı/uzadılması/ləğvi — YALNIZ Root/CEO.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `grant` | `tenant_id`, `actor`, `employee_id`, `reason`, `expires_at` | İstisna verir — müddət MƏCBURİDİR və tavanı aşa bilməz. |
| `extend` | `tenant_id`, `actor`, `exemption_id`, `new_expiry` | Müddəti uzadır — tavan YENİDƏN yoxlanılır. |
| `revoke` | `tenant_id`, `actor`, `exemption_id`, `reason` | Vaxtından əvvəl ləğv — İNSAN QƏRARI, səbəb məcburidir. |
| `expire_due` | `tenant_id`, `now` | Müddəti bitmiş istisnaları `EXPIRED`-ə keçirir — GECƏLİK İŞ (bənd 14). |
| `list_active` | `tenant_id`, `actor` | Aktiv istisnalar — Root/CEO idarəetmə ekranının siyahısı. |

### `FaceEnrollmentUseCase`

*Mənbə:* `src\application\use_cases\face_control.py:479`

Nəzarətli üz qeydiyyatı — SELF-SERVICE DEYİL (bənd 1).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `enroll_first_account` | `tenant_id`, `actor`, `subject_id`, `consent_file_ref` | SEC-025 — tenant-ın İLK admini öz üzünü qeydiyyata sala bilər. |
| `enroll` | `tenant_id`, `actor`, `subject_id`, `consent_file_ref` | İLK qeydiyyat. |
| `enrollment_grace` | `tenant_id`, `hire_date` | «Qeydiyyat üçün nə qədər vaxt qalıb?» — EKRANIN oxuduğu tək mənbə (UX-7). |
| `stale_enrollments` | `tenant_id` | «Üz-qeydiyyatı köhnəlib» siyahısı (bənd 13) — YALNIZ TÖVSİYƏ. |
| `assert_may_enroll` | `actor`, `subject_id` | Bənd 1: yalnız admin, VƏ İŞÇİ ÖZÜ ÜÇÜN YOX. |
| `capture_and_store` | `tenant_id`, `actor`, `subject_id`, `action`, `reason`, `archived`, `consent_file_ref` | Kadr çəkilişi → keyfiyyət süzgəci → orta vektor → yazı + audit. |

### `FaceLockReleaseUseCase`

*Mənbə:* `src\application\use_cases\face_control.py:2774`

Ardıcıl uyğunsuzluqdan doğan üz kilidini VAXTINDAN ƏVVƏL açır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `release` | `tenant_id`, `actor`, `subject_id`, `reason` | Sayğacı sıfırlayır və kilidi götürür — SƏBƏB MƏCBURİDİR. |

### `FaceReEnrollmentUseCase`

*Mənbə:* `src\application\use_cases\face_control.py:901`

Mövcud qeydiyyatın dəyişdirilməsi (bənd 2) — EYNİ nəzarətli proses.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `re_enroll` | `tenant_id`, `actor`, `subject_id`, `reason`, `consent_file_ref` | Köhnə vektoru ARXİVLƏYİR (`REPLACED`), sonra yenisini yazır. |

### `FaceVerificationLogRetentionUseCase`

*Mənbə:* `src\application\use_cases\face_control.py:3018`

`face_verification_log` saxlama müddəti təmizləməsi (bənd 17).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `purge` | `tenant_id`, `now` | Saxlama müddətindən köhnə sətirləri silir və audit yazır. |

### `FaceVerificationUseCase`

*Mənbə:* `src\application\use_cases\face_control.py:998`

PIN-dən SONRA işləyən üz qapısı — üç tətbiq nöqtəsi (STEP A/1/2).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `verify` | `tenant_id`, `employee`, `trigger_context` | Üz qapısı — PIN uğurlu olduqdan SONRA çağırılır. |
| `login_available` | `tenant_id`, `store_id` | Üzlə giriş bu mağazada MÜMKÜNDÜRMÜ — düymənin görünmə şərti. |
| `identify_for_login` | `tenant_id`, `store_id`, `machine_key`, `candidates`, `ip_address`, `machine_name` | Kioskda duran adamı MAĞAZA daxilində tanıyır (üzlə giriş). |

### `FieldReportUseCase`

*Mənbə:* `src\application\use_cases\field_reports.py:221`

#26 və #27-nin VAHİD nüvəsi — şablon fərqi kataloqdan oxunur.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_templates` | `tenant_id`, `actor` | Forma seçicisi — aktorun YAZA BİLDİYİ şablonlar. |
| `list_all_report_types` | `tenant_id` | Kataloqun TAM siyahısı — `checklist_item_templates` (owner_type= FIELD_REPORT) şablon ekranının `owner_key` seçicisi üçün (Faza 4.1, `ui`-nin tapdığı boşluq). |
| `list_categories` | `tenant_id`, `actor`, `report_type` | Seçilmiş şablonun AKTİV kateqoriyaları. |
| `checklist_draft_for_type` | `tenant_id`, `actor`, `report_type` | `v2backlog.md` Faza 4.1 — forma açılanda Root şablonundan bəndləri gətirir. |
| `list_open` | `tenant_id`, `actor`, `store_ids`, `report_type` | Açıq hesabatlar — YALNIZ həll edə bilən rol görür. |
| `submit` | `tenant_id`, `actor`, `draft` | Hesabatı yazır, düzəliş tapşırıqlarını yaradır və marşrutlayır. |
| `start_progress` | `tenant_id`, `actor`, `report_id` | "[İcraya götür]" — `SUBMITTED` → `IN_PROGRESS`. |
| `close` | `tenant_id`, `actor`, `report_id`, `status`, `note` | "[Həll edildi]" / "[Əsassızdır]" — TERMİNAL keçid. |
| `attach_uploaded_photo` | `tenant_id`, `owner_id`, `photo_ref` | Sübut yükləmə NÖVBƏSİ (`EvidenceUploadWorker`) bitdikdə çağırılır. |
| `notify_overdue_audits` | `tenant_id` | Audit intervalı keçmiş filiallar üçün xatırlatma göndərir. |

### `FineAppealUseCase`

*Mənbə:* `src\application\use_cases\fine_management.py:482`

72-saatlıq etiraz mexanizmi — hər iki cərimə mənbəyi üçün (bölmə 4).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `submit` | `tenant_id`, `employee`, `fine_id`, `reason`, `document_reference` | İşçi etiraz göndərir — YALNIZ öz cəriməsinə, YALNIZ pəncərə açıqkən. |
| `inbox` | `tenant_id`, `actor` | HR_Admin-in etiraz növbəsi — QƏRARSIZ hər şey (M-6). |
| `undecided_count` | `tenant_id` | Aylıq icmal ekranının xəbərdarlıq rəqəmi — «N etiraz hələ baxılmayıb». |
| `my_appeals` | `employee` | İşçinin öz etiraz tarixçəsi — səlahiyyət tələb olunmur. |
| `approve` | `tenant_id`, `actor`, `appeal_id`, `note`, `new_amount` | Etirazı qəbul edir — cərimə ləğv (`REVERSED`) və ya azaldılır (`REDUCED`). |
| `reject` | `tenant_id`, `actor`, `appeal_id`, `note` | Etirazı rədd edir — cərimə toxunulmaz qalır, qeyd audit-lənir. |
| `attach_uploaded_document` | `tenant_id`, `appeal_id`, `document_reference` | Sübut yükləmə NÖVBƏSİ bitdikdə çağırılır (UX-4). |
| `expire_stale` | `tenant_id` | Cavabsız qalmış etirazları SLA-pozuntusu kimi işarələyir (planlaşdırılmış iş). |

### `FineTypeCatalogUseCase`

*Mənbə:* `src\application\use_cases\catalog_management.py:195`

Cərimə Növləri kataloqu — anti-fraud nəzarətinin mərkəzi (bölmə 4).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_for_management` | `tenant_id`, `actor` | — |
| `list_for_selection` | `tenant_id` | Kamera Operatorunun cərimə ekranındakı açılan siyahı. |
| `save` | `tenant_id`, `actor`, `entry` | — |
| `deactivate` | `tenant_id`, `actor`, `fine_type_id` | — |

### `FirstRunSetupUseCase`

*Mənbə:* `src\application\use_cases\first_run_setup.py:211`

İlk quraşdırma — tenant-ı işlək vəziyyətə gətirir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_required` | `tenant_id` | Sihirbaz göstərilməlidirmi — tenant-da admin hesabı yoxdursa `True`. |
| `admin_count` | `tenant_id` | Mövcud Root/CEO sayı — ikinci hesab tövsiyəsi üçün. |
| `complete` | `tenant_id`, `root`, `stores`, `invites`, `provision_tenant` | Sihirbazın bütün addımlarını BİR əməliyyatda tətbiq edir. |

### `LeaveTypeCatalogUseCase`

*Mənbə:* `src\application\use_cases\catalog_management.py:278`

İcazə Növləri kataloqu — HR-ın idarə etdiyi kateqoriyalar (bölmə 4).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_for_management` | `tenant_id`, `actor` | — |
| `list_for_selection` | `tenant_id` | STEP 1 `[İcazə İstəyirəm]` ekranındakı seçim siyahısı. |
| `save` | `tenant_id`, `actor`, `entry` | — |
| `deactivate` | `tenant_id`, `actor`, `leave_type_id` | — |

### `LeaveVerificationUseCase`

*Mənbə:* `src\application\use_cases\leave_verification.py:178`

3-STEP axınının orkestrasiyası.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `request_leave` | `tenant_id`, `employee_id`, `store_id`, `leave_type_id`, `employee_is_in_store` | `[İcazə İstəyirəm]` — NTP-yə qarşı yoxlanılmış möhür yazılır. |
| `claim_return` | `tenant_id`, `employee_id` | `[Mən Qayıtdım]` — status `🟡 Gözləyir` olur. |
| `apply_override` | `tenant_id`, `operator_id`, `request_id`, `overridden_time`, `reason` | `[Vaxtı Əllə Təyin Et]` — 30+ dəqiqə dual-control-a düşür. |
| `approve_dual_control` | `tenant_id`, `approver_id`, `request_id` | İkinci təsdiq — təsdiqçinin flag-i və özünü-təsdiq qadağası yoxlanılır. |
| `reject_dual_control` | `tenant_id`, `approver_id`, `request_id`, `reason` | İkinci təsdiqin «yox» cavabı (M-5) — səbəb MƏCBURİDİR. |
| `expire_pending_overrides` | `tenant_id` | Təsdiqsiz qalmış vaxt düzəlişlərini ləğv edir (planlaşdırılmış iş, M-5). |
| `escalate_timeouts` | `tenant_id` | 45 dəqiqədən çox gözləyən sorğuları eskalasiya edir (bölmə 4). |
| `break_status` | `tenant_id`, `employee_id`, `on_date` | İşçi Ana Ekranının göstəricisi — HƏR İKİ növ, həmişə. |
| `break_overuse_for_day` | `tenant_id`, `on_date` | HR_Admin panelinin xəbərdarlıq siyahısı — YALNIZ həddi aşanlar. |
| `monthly_usage` | `tenant_id`, `employee_id`, `at` | Aylıq icazə istifadəsi vs ROOT limiti — ekranlar üçün açıq metod. |

### `LicenseStatusUseCase`

*Mənbə:* `src\application\use_cases\license_status.py:93`

Lisenziya statusuna baxış + əl ilə yoxlama.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `overview` | `actor`, `now` | Ekranın məzmunu. |
| `refresh` | `actor`, `now` | "İndi yoxla" — dərhal check-in edir, sonra yenilənmiş ekranı qaytarır. |

### `ManualFineUseCase`

*Mənbə:* `src\application\use_cases\fine_management.py:193`

"Cərimələr" modulu — Kamera Operatorunun `[+ Yeni Cərimə]` axını.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `allowed_stores` | `operator` | Mağaza dropdown-u — YALNIZ operatorun izlədiyi filiallar (bölmə 4). |
| `selectable_fine_types` | `tenant_id` | Cərimə Növü dropdown-u — yalnız aktiv kataloq sətirləri. |
| `issue` | `tenant_id`, `operator`, `employee_id`, `store_id`, `fine_type_id`, `evidence_reference`, `occurred_on`, `fine_id`, `idempotency_key` | `[+ Yeni Cərimə]` — manual cərimə qeydiyyatı. |
| `my_fines` | `employee`, `year`, `month` | İşçinin öz "Cərimələrim" görünüşü (İşçi Ana Ekranı, bölmə 3). |

### `MonthlyFineReviewUseCase`

*Mənbə:* `src\application\use_cases\fine_review.py:198`

Aylıq icmal + kütləvi nəşr.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `visible_to_employee` | `fines` | İşçinin "Cərimələrim" görünüşü — nəşr olunmayanlar süzülür. |
| `recorded_by_operator` | `fines`, `operator_id` | Kamera operatorunun ÖZ fəaliyyət siyahısı. |
| `publish_batch` | `actor`, `tenant_id`, `review_month`, `fines`, `decisions` | Bütün qərarları tətbiq edir. |

### `MonthlyReportUseCase`

*Mənbə:* `src\application\use_cases\reporting.py:515`

İki hesabatın sətirlərini hazırlayır — fayl yazmadan.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `resolve_month` | `year`, `month` | `[Tam Ay]` yolu — DAVRANIŞI DƏYİŞMƏYİB. |
| `resolve_range` | `tenant_id`, `start`, `end` | `[Xüsusi Aralıq]` yolu — ROOT həddi ilə birlikdə. |
| `build_attendance_rows` | `actor`, `facts`, `now` | Davamiyyət sətirləri — cərimə məlumatı QƏSDƏN daxil edilmir. |
| `build_attendance_rows_for_range` | `tenant_id`, `actor`, `facts`, `plans`, `report_range`, `now` | İxtiyari aralıq üçün davamiyyət sətirləri — DİNAMİK norma + pro-rata. |
| `norm_for` | `tenant_id`, `plan`, `report_range` | Tək işçinin norması — ekranın "niyə bu rəqəm?" izahı üçün. |
| `build_bonus_penalty` | `actor`, `facts`, `fines`, `now` | Premiya & Cərimə sətirləri — LOCK MEXANİZMİ ilə. |
| `mark_exported` | `selection`, `period`, `now` | Fayl UĞURLA yazıldıqdan SONRA çağırılır. |

### `MorningCheckInUseCase`

*Mənbə:* `src\application\use_cases\morning_check_in.py:93`

Günün başlanğıcı — işə giriş təsdiqi axını.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `start_day` | `tenant_id`, `employee_id`, `store_id`, `work_date` | `[İşə Başladım]` — status `🟡 Giriş Təsdiqi Gözləyir`. |
| `pending_queue` | `operator_id` | Kamera Operatorunun giriş-təsdiqi növbəsi. |
| `verify` | `tenant_id`, `operator_id`, `employee_id`, `work_date` | `[İşçini Təsdiqlə]` — günün rəsmi başlama vaxtı qeydə alınır. |
| `reject` | `tenant_id`, `operator_id`, `employee_id`, `reason`, `work_date` | `[Rədd Et]` — məs. |
| `reject_batch` | `tenant_id`, `operator_id`, `employee_ids`, `reason`, `notes`, `work_date` | `[Seçilmişləri Rədd Et]` — BİR qərar, N sətir, N audit yazısı (OP-7). |
| `escalate_timeouts` | `tenant_id`, `operator_id` | 45 dəqiqəlik timeout — status `🟡` QALIR (bölmə 4). |
| `escalate_timeouts_for_tenant` | `tenant_id` | AKTORSUZ eskalasiya — PLANLAYICININ çağırdığı variant (OP-2). |
| `detect_absences` | `tenant_id`, `work_date` | Gün sonunda "İcazəsiz Qayıb" təyinetməsi (bölmə 4). |
| `employee_can_request_leave` | `employee_id`, `work_date` | STEP 1 aktivdirmi — yalnız `🟢 Mağazada` statusundan (bölmə 4). |

### `MultiStoreBenchmarkUseCase`

*Mənbə:* `src\application\use_cases\multi_store_benchmark.py:359`

4 widget-in (ranking/store_vs_network/trend/outliers) OXU yolu.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `ranking` | `tenant_id`, `actor`, `metric`, `now` | Bütün filialları metrikə görə ƏN YAXŞIDAN ƏN PİSƏ sıralayır. |
| `store_vs_network` | `tenant_id`, `actor`, `metric`, `store_id`, `now` | Tək mağazanın dəyərini ŞƏBƏKƏ ORTALAMASI ilə yan-yana qoyur. |
| `trend` | `tenant_id`, `actor`, `metric`, `store_id`, `now` | Son N ayın dəyəri — `store_id=None` olduqda ŞƏBƏKƏ-miqyaslı. |
| `outliers` | `tenant_id`, `actor`, `metric`, `now` | Şəbəkə ortalamasından σ-hədddindən kənar mağazalar. |

### `OpenShiftMarketUseCase`

*Mənbə:* `src\application\use_cases\open_shift_market.py:184`

Admin elan edir, işçi tutur — təsdiq mərhələsi YOXDUR.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `post_open_shift` | `tenant_id`, `actor`, `store_id`, `shift_date`, `work_mode_id` | `[Açıq Növbə Elan Et]` — slot bazara çıxır (status `OPEN`). |
| `cancel_posting` | `tenant_id`, `actor`, `posting_id`, `reason` | `[Elanı Ləğv Et]` — YALNIZ hələ tutulmamış elan geri çəkilə bilər. |
| `list_active` | `tenant_id`, `actor`, `store_id` | Admin panelinin siyahısı — bütün açıq elanlar (bugündən etibarən). |
| `list_claimed_for_employee` | `tenant_id`, `employee` | «Tutduğum növbələr» — `[Geri Ver]` düyməsinin sətirləri (OP-4). |
| `list_claimed_for_store` | `tenant_id`, `actor`, `store_id` | Admin görünüşü — kirayəçidəki BÜTÜN tutulmuş, hələ baş verməmiş növbələr. |
| `release_claim` | `tenant_id`, `actor`, `posting_id`, `reason` | `[Növbəni Geri Ver]` — tutulmuş slot bazara QAYIDIR (OP-4). |
| `expire_stale_postings` | `tenant_id` | Tarixi KEÇMİŞ açıq elanları bağlayır (planlaşdırılmış iş, OP-4). |
| `list_for_employee` | `tenant_id`, `employee` | İşçi Ana Ekranındakı "Açıq Növbələr" siyahısı. |
| `claim` | `tenant_id`, `employee`, `posting_id` | `[Bu Növbəni Götür]` — İLK BASAN QAZANIR. |

### `OvertimeTrackingUseCase`

*Mənbə:* `src\application\use_cases\overtime_tracking.py:139`

Təsdiqlənmiş tabeldən norma üstü saatları çıxarır və jurnala yazır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `record_for_day` | `tenant_id`, `store_id`, `work_date` | Bir mağazanın bir günü üçün aşımı hesablayır və UPSERT edir. |
| `overtime_for_period` | `tenant_id`, `actor`, `start`, `end` | Dövr üzrə aşım sətirləri — HR hesabatı üçün (yalnız oxu). |

### `POSThresholdUseCase`

*Mənbə:* `src\application\use_cases\pos_threshold.py:86`

`can_manage_pos_thresholds` sahibi işçi başına POS həddini yazır/oxuyur.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `get_threshold` | `tenant_id`, `actor`, `employee_id` | Cari sənəd — dialoqun ilkin doldurulması üçün (sətir yoxdursa `None`). |
| `discount_ceiling` | `tenant_id` | Ekranın "hədd" ipucu üçün cari `POS_MAX_DISCOUNT_PCT_CEILING`. |
| `set_threshold` | `tenant_id`, `actor`, `subject`, `draft` | Həddi təyin edir/yeniləyir (yaradır YA DA UPSERT edir) — audit MƏCBURİ. |
| `revoke_threshold` | `tenant_id`, `actor`, `subject` | Səlahiyyəti geri alır (soft delete — sətir SİLİNMİR, migrations/018). |

### `PaymentReminderUseCase`

*Mənbə:* `src\application\use_cases\payment_reminders.py:183`

Gündəlik xatırlatma dövrü — idempotent və qismən uğursuzluğa dözümlü.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `run` | `tenants`, `now` | Bugünə düşən bütün xatırlatmaları göndərir. |

### `PerformanceReviewUseCase`

*Mənbə:* `src\application\use_cases\performance_reviews.py:117`

`can_conduct_performance_review` sahibi qiymətləndirmə yazır/oxuyur.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `kpi_catalog` | `tenant_id` | Formanın göstərəcəyi KPI siyahısı — koda HARDCODE EDİLMİR (ROOT parametri). |
| `default_period` | `tenant_id` | Formanın ilkin təklif etdiyi dövr — `PERFORMANCE_REVIEW_PERIOD_TYPE`-a görə. |
| `submit_review` | `tenant_id`, `actor`, `employee_id`, `period`, `ratings`, `notes` | Formanın `[Yadda Saxla]` düyməsi — yeni dövr YARADIR VƏ YA mövcudu YENİLƏYİR. |
| `list_own` | `tenant_id`, `employee` | Profil ekranının "Performans Tarixçəm" bölməsi. |
| `list_for_employee` | `tenant_id`, `actor`, `employee_id` | Composer ekranının keçmiş-dövrlər siyahısı — yeni forma açmazdan əvvəl. |

### `PermissionHierarchyGuardUseCase`

*Mənbə:* `src\application\use_cases\permission_guards.py:66`

İcazə dəyişikliyinin bütün struktur qaydalarını yoxlayır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `assert_allowed` | `request` | Bütün qoruyucuları sıra ilə tətbiq edir. |
| `is_allowed` | `request` | — |
| `apply` | `request`, `tenant_id` | Yoxlayır, override-ı tətbiq edir və AUDİT-ə yazır. |

### `PinHandshakeUseCase`

*Mənbə:* `src\application\use_cases\authentication.py:399`

Kiosk PIN yoxlaması + lockout (bölmə 2, 4).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `authenticate` | `tenant_id`, `store_id`, `machine_key`, `pin`, `pin_hashes`, `ip_address`, `machine_name` | Mağazadakı işçilər arasında PIN sahibini tapır. |
| `register_failure` | `tenant_id`, `employee`, `ip_address`, `machine_name` | Konkret işçi üçün səhv cəhdi qeyd edir (UI PIN sahibini bilirsə). |

### `PluginManagementUseCase`

*Mənbə:* `src\application\use_cases\plugin_management.py:139`

Quraşdırma, təsdiq, söndürmə və silmə — hamısı audit-lənir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_plugins` | `tenant_id`, `actor` | — |
| `install` | `tenant_id`, `actor`, `plugin_path`, `manifest`, `signature_hex` | Paketi quraşdırır — İMZA YOXLAMASI ÖN ŞƏRTDİR (modul başlığına bax). |
| `set_enabled` | `tenant_id`, `actor`, `plugin_id`, `enabled` | Plugin-i aktivləşdirir/söndürür. |
| `remove` | `tenant_id`, `actor`, `plugin_id` | Plugin-i silir. |

### `PositionManagementUseCase`

*Mənbə:* `src\application\use_cases\position_management.py:129`

Custom rol yaratma/redaktə — İcazə Matrisi ekranının arxa tərəfi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_roles` | `tenant_id`, `actor` | Aktorun TOXUNA BİLDİYİ rollar — sistem rolları ayrıca işarələnir. |
| `create_role` | `tenant_id`, `actor`, `draft` | Yeni custom rol yaradır və seçilmiş flag-ləri təyin edir. |
| `set_role_flags` | `tenant_id`, `actor`, `position_id`, `flag_codes` | Rolun flag dəstini TAM əvəzləyir (checkbox-grid-in "Yadda saxla"-sı). |
| `rename_role` | `tenant_id`, `actor`, `position_id`, `name_az` | Rolun görünən adını dəyişir — kod TOXUNULMAZ qalır. |
| `deactivate_role` | `tenant_id`, `actor`, `position_id` | Custom rolu deaktiv edir (sistem rolları üçün istisna atır). |

### `RootControlUseCase`

*Mənbə:* `src\application\use_cases\root_control.py:176`

Sistem limitləri, Feature Toggles və Permission Registry.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_limits` | `tenant_id`, `actor` | Limitləri göstərir — DB-də olmayanlar DEFOLT dəyərlə tamamlanır. |
| `set_limit` | `tenant_id`, `actor`, `key`, `value` | Limiti dəyişir — hər dəyişiklik audit-lənir. |
| `language` | `tenant_id` | Kirayəçinin cari interfeys dili — Faza 8.1 (Root panelinin «Dil» kartı). |
| `set_language` | `tenant_id`, `actor`, `language` | İnterfeys dilini dəyişir — YALNIZ kataloqda olan dilə. |
| `list_modules` | `tenant_id`, `actor` | Modul siyahısı — bazada sətri olmayan modul AÇIQ sayılır. |
| `set_module_enabled` | `tenant_id`, `actor`, `module_key`, `enabled`, `confirmation` | Modulu açır/söndürür. |
| `list_flags` | `actor` | İcazə kataloqu — matris ekranının sütun mənbəyi. |
| `create_flag` | `tenant_id`, `actor`, `flag` | Yeni icazə flag-i — YALNIZ `Root` (bölmə 3). |

### `SalesPointsUseCase`

*Mənbə:* `src\application\use_cases\sales_points.py:154`

Xal balansı, etiraz axını, mükafat mübadiləsi və sıfırlanma bildirişi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `balance_for` | `employee_id`, `tenant_id`, `period` | İşçinin cari dövr balansı — bloklanmış xallar çıxılmış. |
| `open_dispute` | `tenant_id`, `actor`, `entry_id`, `reason` | İşçi öz xal sətrinə 72 saat ərzində etiraz edir. |
| `decide_dispute` | `tenant_id`, `actor`, `entry_id`, `reason`, `corrected_points`, `reject` | `can_manage_sales_points` sahibinin qərarı. |
| `list_undecided_disputes` | `tenant_id`, `actor` | İdarəçinin etiraz gələnlər qutusu — `PENDING` + `EXPIRED` (M-6). |
| `expire_stale_disputes` | `tenant_id` | Pəncərəsi cavabsız bağlanan xal etirazlarını `EXPIRED` edir. |
| `request_reward` | `tenant_id`, `actor`, `reward_id`, `redemption_id` | İşçi mükafat istəyir — balans MÜBADİLƏ ANINDA yoxlanılır. |
| `decide_reward` | `tenant_id`, `actor`, `redemption_id`, `approve`, `reason` | `can_manage_sales_points` sahibi mübadiləni təsdiqləyir/rədd edir. |
| `list_pending_rewards` | `tenant_id`, `actor` | Təsdiq gözləyən mübadilə sorğuları — idarəetmə inbox-u. |
| `list_rewards_for_employee` | `tenant_id` | İşçinin gördüyü mükafat kataloqu — YALNIZ aktivlər. |
| `transfer_for_transaction` | `tenant_id`, `transaction_id`, `from_employee_id`, `to_employee_id`, `store_id`, `gross_amount`, `actor_id`, `reason` | «Şübhəli Satışlar» növbəsindən gələn yenidən-təyinat (bölmə 6). |
| `award_for_sale` | `tenant_id`, `employee_id`, `store_id`, `transaction_id`, `gross_amount`, `confidence`, `currency_per_point` | Sinxronlaşdırılmış satışdan xal yazır (bölmə 6). |
| `award_referral_bonus` | `tenant_id`, `referrer_id`, `referrer_store_id`, `new_employee_id` | `v2backlog.md` Faza 3.5 — yeni işçi tövsiyə edən işçiyə bonus-xal. |
| `send_reset_notices` | `tenant_id`, `employee_ids`, `notice_days` | 1 Yanvar / 1 İyul sıfırlanmasından 14 gün əvvəl xəbərdarlıq (bölmə 6). |

### `SalesReviewQueueUseCase`

*Mənbə:* `src\application\use_cases\sales_review_queue.py:174`

«Şübhəli Satışlar» ekranının arxa tərəfi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `queue` | `tenant_id`, `actor`, `server_id`, `limit` | Növbə siyahısı — server üzrə süzülə bilər (Faza 6.2: "per-server aware"). |
| `queue_size` | `tenant_id`, `actor` | Menyu nişanı üçün sayğac. |
| `reassign` | `tenant_id`, `actor`, `transaction_id`, `employee_id`, `reason` | Sətri BAŞQA işçiyə bağlayır və xalı köçürür. |
| `confirm` | `tenant_id`, `actor`, `transaction_id` | Sistemin təxminini təsdiqləyir — sətir növbədən çıxır, xal toxunulmur. |

### `SessionManagementUseCase`

*Mənbə:* `src\application\use_cases\authentication.py:854`

SEC-011 sessiya müddəti idarəsi — `auth_sessions` (schema.sql §17b).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `issue` | `tenant_id`, `employee`, `context`, `machine_name`, `ip_address` | Girişdən SONRA çağırılır — token yaradır, `token_hash`-i yazır. |
| `validate` | `tenant_id`, `token` | Hər qorunan sorğuda çağırılır. |
| `touch` | `tenant_id`, `session` | İstifadəçi fəaliyyəti — hərəkətsizlik pəncərəsini uzadır. |
| `revoke` | `tenant_id`, `actor`, `target`, `reason` | Çıxış (özü) və ya admin uzaqdan ləğvi. |

### `ShiftHandoffUseCase`

*Mənbə:* `src\application\use_cases\shift_handoff.py:76`

Növbə təhvili qeydinin yazılması və növbəti işçi tərəfindən qəbulu.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `leave_note` | `tenant_id`, `employee`, `note`, `store_id` | Növbəni bitirən işçi qeyd qoyur — İSTƏYƏ BAĞLI addımdır. |
| `pending_for_employee` | `tenant_id`, `employee`, `at` | `[İşə Başladım]` ekranında göstəriləcək qeydlər. |
| `acknowledge` | `tenant_id`, `employee`, `note_id` | Növbəti işçi `[Qəbul edirəm]` düyməsini basır. |

### `ShiftPlanningUseCase`

*Mənbə:* `src\application\use_cases\shift_scheduling.py:208`

Interactive Shift Matrix — admin-kontrollu növbə planlaması.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `view_matrix` | `tenant_id`, `actor`, `start`, `end`, `store_id` | Təqvim görünüşü — SCOPİNQ tətbiq olunur (bölmə 3). |
| `assign_work_day` | `tenant_id`, `actor`, `employee_id`, `shift_date`, `work_mode_id` | İş günü təyin edir (İş Rejimi şablonu ilə). |
| `assign_off_day` | `tenant_id`, `actor`, `employee_id`, `shift_date` | İstirahət günü (off-day) təyin edir. |
| `clear_day` | `tenant_id`, `actor`, `employee_id`, `shift_date` | Planı tamamilə silir — gün "planlaşdırılmamış" olur. |
| `assign_week` | `tenant_id`, `actor`, `employee_id`, `week_start`, `work_mode_id`, `off_day_weekdays` | Bütün həftəni bir şablonla planlaşdırır (bölmə 3). |
| `apply_assignment` | `tenant_id`, `actor_id`, `employee_id`, `shift_date`, `is_off_day`, `work_mode_id`, `source` | Shift Matrix-in YEGANƏ yazma nöqtəsi. |

### `ShiftSwapUseCase`

*Mənbə:* `src\application\use_cases\shift_scheduling.py:685`

Növbə Dəyişmə Sorğusu — işçi-tərəfi self-service (bölmə 3).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `submit` | `tenant_id`, `employee`, `target_date`, `reason`, `requested_mode_id` | İşçi Ana Ekranından `[Növbə Dəyişmə Sorğusu]`. |
| `pending_inbox` | `tenant_id`, `actor`, `store_id` | `can_approve_shift_swap` sahibinin təsdiq növbəsi. |
| `my_requests` | `employee` | İşçinin öz sorğu tarixçəsi — səlahiyyət tələb olunmur. |
| `add_manager_note` | `tenant_id`, `manager`, `request_id`, `note` | Store Manager-in tövsiyəsi — TƏSDİQ DEYİL (bölmə 3). |
| `approve` | `tenant_id`, `approver`, `request_id` | `[Təsdiqlə]` — Shift Matrix EYNİ funksiya ilə yenilənir. |
| `reject` | `tenant_id`, `approver`, `request_id`, `reason` | `[Rədd Et]` — işçiyə SƏBƏBLƏ bildiriş gedir (bölmə 3). |

### `StaffingPatternUseCase`

*Mənbə:* `src\application\use_cases\staffing_pattern.py:120`

"Bu mağaza bu həftə günündə orta hesabla neçə işçi ilə işləyib?" Metodlar səlahiyyət YOXLAMIR və bu, qəsdəndir: `recalculate_for_store()` aktoru olmayan planlaşdırılmış işdir, `suggestions_for()` isə Shift Matrix ekranının məsləhət kartıdır — matrisin öz görünmə scopinqi (`ShiftPlanningUseCase.view_matrix`) onsuz da kimin nəyi gördüyünü təyin edir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `recalculate_for_store` | `tenant_id`, `store_id`, `now` | Son N həftənin davamiyyətindən həftə-günü ortalarını yazır. |
| `suggestions_for` | `tenant_id`, `store_id` | Ekranın oxuduğu siyahı — həftə gününə görə sıralı (B.e → Bazar). |

### `StoreTemplateUseCase`

*Mənbə:* `src\application\use_cases\bulk_operations.py:724`

Mağaza şablonu — köçürmə + tətbiq (#29).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `capture` | `tenant_id`, `actor`, `name`, `source_store_id`, `config_snapshot` | Mövcud mağazanın quruluşunu adlandırılmış şablona ÇEVİRİR. |
| `list_templates` | `tenant_id`, `actor`, `include_inactive` | — |
| `deactivate` | `tenant_id`, `actor`, `template_id` | — |
| `apply` | `tenant_id`, `actor`, `template_id`, `new_store` | Şablonu ƏSAS GÖTÜRƏRƏK YENİ mağaza yaradır. |

### `SupportChatUseCase`

*Mənbə:* `src\application\use_cases\support_chat.py:615`

Diskret dəstək widget-inin arxa tərəfi — İŞÇİ ucu.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_available` | `tenant_id`, `actor` | Widget ümumiyyətlə render olunmalıdırmı (bölmə 8). |
| `threads` | `tenant_id`, `actor`, `channel` | İşçinin ÖZ söhbətləri. |
| `thread` | `tenant_id`, `actor`, `ticket_id` | — |
| `unread_count` | `tenant_id`, `actor` | Bildiriş nöqtəsi (badge) üçün — "kiçik, nəzakətli" (bölmə 8). |
| `send` | `tenant_id`, `actor`, `body`, `channel`, `subject`, `urgent`, `attachment`, `attachment_name` | Mesaj göndərir; həmin kanalda açıq müraciət yoxdursa yenisini açır. |
| `mark_read` | `tenant_id`, `actor`, `ticket_id` | İstifadəçi paneli açdı — badge sıfırlanır. |

### `SupportInboxUseCase`

*Mənbə:* `src\application\use_cases\support_chat.py:833`

«Daxili Müraciətlər» və «Texniki Dəstək» bölmələrinin arxa tərəfi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `visible_channels` | `tenant_id`, `actor` | Bu istifadəçinin naviqasiyasında hansı bölmələr görünür. |
| `can_view` | `tenant_id`, `actor`, `channel` | — |
| `threads` | `tenant_id`, `actor`, `channel`, `filters` | — |
| `status_counts` | `tenant_id`, `actor`, `channel`, `filters` | Süzgəc zolağındakı saylar. |
| `position_options` | `tenant_id`, `actor` | «Vəzifə üzrə» süzgəcinin siyahısı — səlahiyyətsiz aktorda boş. |
| `thread` | `tenant_id`, `actor`, `channel`, `ticket_id` | — |
| `actionable_count` | `tenant_id`, `actor`, `channel` | Naviqasiyadakı sayğac — YALNIZ `🔴 Açıq` (tg1.md Faza 6). |
| `reply` | `tenant_id`, `actor`, `channel`, `ticket_id`, `body` | Cavab yazır və (texniki kanalda) Telegram-da da göstərir. |
| `set_status` | `tenant_id`, `actor`, `channel`, `ticket_id`, `status` | Statusu dəyişir — AUDİT-LƏNİR (bax modul başlığı). |
| `run_maintenance` | `tenant_id`, `now` | İki avtomatik keçid (tg1.md Faza 6) — PLANLAYICI ÇAĞIRIR, EKRAN YOX. |
| `mark_read` | `tenant_id`, `actor`, `channel`, `ticket_id` | — |
| `deliver_telegram_reply` | `tenant_id`, `body`, `reference`, `telegram_message_id` | Telegram-dan gələn REPLY-ı söhbətə yazır (Faza 5). |

### `SyncConflictUseCase`

*Mənbə:* `src\application\use_cases\sync_conflicts.py:291`

HR-ın konflikt həlli inbox-u.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `inbox` | `tenant_id`, `actor` | Həll gözləyən konfliktlər — audit-kritik olanlar əvvəldə. |
| `open_count` | `tenant_id`, `actor` | Menyu nişanı üçün sayğac. |
| `resolve` | `tenant_id`, `actor`, `conflict_id`, `resolution`, `note` | Konflikti bağlayır VƏ seçilmiş versiyanı hədəf sətrə TƏTBİQ EDİR. |

### `TaskWorkflowUseCase`

*Mənbə:* `src\application\use_cases\task_workflow.py:107`

Tapşırığın bütün həyat dövrü — təyinat, sübut, qərar, eskalasiya.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `assign` | `tenant_id`, `actor`, `draft`, `task_id` | "[Tapşırıq Ver]" — `can_assign_tasks` sahibi yeni tapşırıq yaradır. |
| `request_self_correction` | `tenant_id`, `actor`, `title`, `description`, `deadline`, `task_id`, `evidence_urls` | `v2backlog.md` Faza 4.2 — işçi Kamera/Face Control uyğunsuzluğu üçün özü sorğu göndərir. |
| `withdraw_self_correction` | `tenant_id`, `actor`, `task_id` | İşçi öz-düzəliş sorğusunu, hələ qərar alınmayıbsa, geri çəkir. |
| `submit_evidence` | `tenant_id`, `actor`, `task_id`, `evidence_urls` | "[Tamamlandı Kimi İşarələ]" — yalnız TƏYİN OLUNAN işçi. |
| `approve` | `tenant_id`, `actor`, `task_id` | "[Təsdiqlə]" — `can_approve_task_evidence` sahibi. |
| `reject` | `tenant_id`, `actor`, `task_id`, `reason` | "[Rədd Et]" — tapşırıq yenidən açılır, işçiyə səbəb bildirilir. |
| `escalate_overdue` | `tenant_id` | Planlayıcı dövrü — son tarixi keçmiş tapşırıqları eskalasiya edir. |

### `TelegramConfigUseCase`

*Mənbə:* `src\application\use_cases\telegram_config.py:145`

«Telegram Bildirişləri» bölməsinin arxa tərəfi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `may_manage` | `actor` | Bölmə naviqasiyada görünsünmü. |
| `current` | `tenant_id`, `actor` | Cari ayarlar — token maskalanmış. |
| `settings_for_gateway` | `tenant_id` | Şlüzün oxuduğu AÇIQ ayarlar — AKTOR YOXDUR. |
| `save` | `tenant_id`, `actor`, `bot_token`, `chat_id`, `is_active` | Yeni token/chat ID yazır. |
| `set_active` | `tenant_id`, `actor`, `is_active` | Aktiv/Deaktiv keçidi — token TOXUNULMUR. |
| `send_test_message` | `tenant_id`, `actor`, `text` | `[Test Mesajı Göndər]` — qoşulmanın FAKTİKİ yoxlanması. |

### `TenantBrandingUseCase`

*Mənbə:* `src\application\use_cases\tenant_branding.py:67`

Şirkət adı, loqo və vurğu rənginin idarəsi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `current` | `tenant_id` | Cari brendinq — İCAZƏ TƏLƏB ETMİR (bax modul başlığı). |
| `update` | `tenant_id`, `actor`, `company_name`, `logo_png`, `accent_color`, `clear_logo`, `clear_accent` | Brendinqi yeniləyir. |

### `TransferRequestUseCase`

*Mənbə:* `src\application\use_cases\employee_transfer.py:75`

İşçi-tərəfi sorğu + HR_Admin təsdiqi — `ShiftSwapUseCase` ilə EYNİ forma.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `submit` | `tenant_id`, `employee`, `to_store_id`, `reason`, `effective_date` | İşçi Ana Ekranından `[Köçürmə Sorğusu]`. |
| `pending_inbox` | `tenant_id`, `actor`, `to_store_id` | `can_approve_transfer_request` sahibinin təsdiq növbəsi. |
| `my_requests` | `employee` | İşçinin öz sorğu tarixçəsi — səlahiyyət tələb olunmur. |
| `approve` | `tenant_id`, `approver`, `request_id` | `[Təsdiqlə]` — `effective_date IS NULL`-dursa `employees.store_id` DƏRHAL yenilənir. |
| `reject` | `tenant_id`, `approver`, `request_id`, `reason` | `[Rədd Et]` — səbəb MƏCBURİDİR (işçiyə bildirişdə göstərilir). |
| `withdraw` | `tenant_id`, `employee`, `request_id` | `[Sorğunu Geri Çək]` — `can_approve_transfer_request` DEADLOCK-CRITICAL-dır. |
| `apply_scheduled_transfers` | `tenant_id` | `effective_date` çatmış TƏSDİQLƏNMİŞ köçürmələri icra edir (Faza 3.3). |

### `UserManagementUseCase`

*Mənbə:* `src\application\use_cases\user_management.py:422`

İşçi yaratma/redaktə, şifrə & PIN sıfırlama, mağaza təyinatı.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `create_employee` | `tenant_id`, `actor`, `employee_id`, `draft`, `initial_password`, `initial_pin` | Yeni işçi — ən azı bir autentifikasiya vasitəsi ilə. |
| `update_employee` | `tenant_id`, `actor`, `employee_id`, `draft` | Mövcud işçini yeniləyir — rol dəyişikliyi də daxil. |
| `preview_offboarding` | `actor`, `employee_id` | Deaktivasiyadan ƏVVƏL açıq bağlantıların siyahısı (HR-4) — HEÇ NƏ DƏYİŞMİR. |
| `reactivate_employee` | `tenant_id`, `actor`, `employee_id`, `reason` | Deaktiv edilmiş işçini YENİDƏN aktivləşdirir (HR-4) — səbəb MƏCBURİDİR. |
| `deactivate_employee` | `tenant_id`, `actor`, `employee_id`, `reason` | İşçini deaktiv edir — SİLMİR (modul başlığına bax). |
| `deactivate_scheduled_employees` | `tenant_id` | `v2backlog.md` Faza 3.1 — `scheduled_deactivation_date` keçmiş işçiləri deaktiv edir. |
| `anonymize_former_employees` | `tenant_id` | `v2backlog.md` Faza 3.2 — retensiya müddəti keçmiş deaktiv işçilərin PII-ni təmizləyir. |
| `reset_password` | `tenant_id`, `actor`, `employee_id`, `new_password` | "[Şifrəni Yenilə]" — admin-vasitəçili sıfırlama (bölmə 2). |
| `reset_pin` | `tenant_id`, `actor`, `employee_id`, `new_pin` | PIN sıfırlama — YALNIZ HR_Admin/Root (bölmə 2). |
| `assign_camera_stores` | `tenant_id`, `actor`, `employee_id`, `store_ids` | Kamera Operatoruna mağaza(lar) təyin edir (bölmə 4, çox-seçimli). |

### `WebhookRegistryUseCase`

*Mənbə:* `src\application\use_cases\webhook_registry.py:151`

«Webhook Reyestri» kartının arxa tərəfi (ROOT İdarə Mərkəzi).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `may_manage` | `actor` | Kart ekranda görünsünmü. |
| `list_endpoints` | `tenant_id`, `actor` | Qeydiyyatdan keçmiş bütün hədəflər — DEAKTİVLƏR DƏ daxil. |
| `register` | `tenant_id`, `actor`, `event_type`, `target_url`, `secret` | Yeni hədəf əlavə edir — hadisə adı normallaşır, URL yoxlanılır. |
| `set_active` | `tenant_id`, `actor`, `endpoint_id`, `is_active` | Hədəfi açır/söndürür — SİLMİR (bax modul başlığı). |

### `WhatsNewUseCase`

*Mənbə:* `src\application\use_cases\whats_new.py:103`

Root versiya-qeydi yazır; CEO/HR_Admin siyahısını oxuyur.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `publish` | `tenant_id`, `actor`, `version_label`, `title_az`, `body_az` | — |
| `deactivate` | `tenant_id`, `actor`, `entry_id` | Soft-delete — köhnə qeyd dəyişiklik tarixçəsinin HİSSƏSİDİR. |
| `list_entries` | `tenant_id`, `actor`, `include_inactive` | Siyahı VIEW flag-ilə açılır — nəşr flag-i TƏLƏB OLUNMUR. |

### `WorkModeCatalogUseCase`

*Mənbə:* `src\application\use_cases\catalog_management.py:127`

İş Rejimləri kataloqu — Shift Matrix-in şablon mənbəyi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_for_management` | `tenant_id`, `actor` | İdarəetmə ekranı — deaktivlər DƏ görünür (yenidən aktivləşdirmək üçün). |
| `list_for_selection` | `tenant_id` | Növbə matrisi üçün — YALNIZ aktivlər, səlahiyyət tələb olunmur. |
| `save` | `tenant_id`, `actor`, `entry` | — |
| `deactivate` | `tenant_id`, `actor`, `work_mode_id` | — |

## 3.5 Entity-lər — vəziyyəti FAKTİKİ dəyişdirən metodlar

Domen qaydası entity-dədir; use case yalnız çağırır. Hadisə DƏRHAL
yayılmır — `AggregateRoot.record_event()` toplayır, use case commit-dən
SONRA `collect_events()` ilə götürür (rollback halında hadisə yayılmır).

### `AggregateRoot`

*Mənbə:* `src\domain\entities\base.py:36`

Domen hadisələrini toplayan aqreqat kökü.

| Metod | Nə edir |
|---|---|
| `record_event` | Hadisəni növbəyə qoyur — HƏLƏ yayımlamır. |

### `Announcement`

*Mənbə:* `src\domain\entities\announcement.py:65`

Bir elan sətri (`announcements`) + hədəf mağaza dəsti.

| Metod | Nə edir |
|---|---|
| `withdraw` | Admin elanı geri çəkir — sətir SİLİNMİR (modul başlığı). |

### `AnnualLeaveBalance`

*Mənbə:* `src\domain\entities\annual_leave.py:597`

İşçinin bir təqvim ilindəki haqqı və istifadəsi.

| Metod | Nə edir |
|---|---|
| `consume` | Balansdan gün çıxarır (bax sinif şərhi: həqiqi qapaq repo-dadır). |
| `release` | Ləğv edilmiş məzuniyyətin gününü GERİ QAYTARIR. |
| `set_entitlement` | Haqqı və köçürməni TƏYİN EDİR (ARTIRMIR) — idempotentliyin əsası. |
| `expire_carryover` | "İstifadə et ya itir" son tarixindən sonra qalan köçürməni SİLİR. |

### `AnnualLeaveRequest`

*Mənbə:* `src\domain\entities\annual_leave.py:156`

İşçinin illik məzuniyyət sorğusu (`annual_leave_requests` sətri).

| Metod | Nə edir |
|---|---|
| `approve` | `[Təsdiqlə]` — çıxılan gün TƏSDİQ ANINDA dondurulur. |
| `approve_as_sick_leave` | `[Xəstəlik İcazəsi Kimi Təsdiqlə]` — BALANSDAN GÜN ÇIXMIR (HR-5). |
| `cancel_approved` | Təsdiqlənmiş məzuniyyəti ləğv edir və GERİ QAYTARILACAQ günü verir. |
| `return_early` | ERKƏN QAYIDIŞ — işçi məzuniyyəti YARIMÇIQ kəsir, QALAN gün qayıdır. |

### `AttendanceRecord`

*Mənbə:* `src\domain\entities\attendance_record.py:87`

Bir işçinin bir günə aid davamiyyət qeydi.

| Metod | Nə edir |
|---|---|
| `request_check_in` | STEP A — Kiosk-da `[İşə Başladım]`. |
| `verify` | STEP C — `[İşçini Təsdiqlə]`. |
| `reject` | STEP C rədd yolu (bölmə 4, ROBUSTLUQ düzəlişi). |
| `escalate_timeout` | 45 dəqiqəlik timeout — STEP 2 ilə EYNİ mexanizm (bölmə 4). |
| `mark_unauthorized_absence` | Gün sonunda "İcazəsiz Qayıb" təyinetməsi (bölmə 4). |

### `AuthSession`

*Mənbə:* `src\domain\entities\auth_session.py:75`

`auth_sessions` sətrinin domen güzgüsü.

| Metod | Nə edir |
|---|---|
| `touch` | Hərəkətsizlik pəncərəsini UZADIR — `absolute_expiry`-ni ƏSLA UZATMIR. |
| `revoke` | Sessiyanı ləğv edir — özü tərəfindən (çıxış) və ya admin tərəfindən. |

### `BreakGlassGrant`

*Mənbə:* `src\domain\entities\break_glass.py:156`

Fövqəladə səlahiyyətin BİR istifadəsi.

| Metod | Nə edir |
|---|---|
| `approve` | İkinci-etibarlı şəxs təsdiqləyir — səlahiyyət BU ANDAN başlayır. |
| `reject` | İkinci-etibarlı şəxs RƏDD edir — sətir qalır, səbəb yazılır. |
| `expire_if_unapproved` | Təsdiq pəncərəsi keçmiş sorğunu bağlayır. |
| `expire_if_elapsed` | Vaxtı çatmış AKTİV səlahiyyəti bağlayır. |
| `revoke` | Root qayıdıb aktiv səlahiyyəti VAXTINDAN ƏVVƏL dayandırır. |
| `mark_vendor_synced` | Mərkəzi vendor bazasına yazıldı. |

### `BreakGlassTrustee`

*Mənbə:* `src\domain\entities\break_glass.py:90`

Reyestr sətri — «bu işçi böhran anında fövqəladə səlahiyyət istəyə bilər».

| Metod | Nə edir |
|---|---|
| `revoke` | Təyinatı ləğv edir — sətir SİLİNMİR (soft delete, `catalogs.py` naxışı). |

### `DailyAttendanceSheet`

*Mənbə:* `src\domain\entities\attendance_sheet.py:200`

Bir mağazanın bir gününə aid tabel (`daily_attendance_sheets`).

| Metod | Nə edir |
|---|---|
| `prefill` | Avtomatik doldurma — Morning Check-in + Leave qeydlərindən. |
| `set_manager_note` | Bütün tabelə aid ümumi qeyd. |
| `confirm` | Store Manager tabeli təsdiqləyir. |
| `reopen` | Təsdiqlənmiş tabeli YENİDƏN AÇIR — İKİ ŞƏXS + MƏCBURİ SƏBƏB. |

### `Employee`

*Mənbə:* `src\domain\entities\employee.py:78`

İşçi aqreqatı.

| Metod | Nə edir |
|---|---|
| `change_position` | Rolu dəyişir və YENİ rolda QADAĞAN olan override-ları silir. |
| `can_see_store` | DEFOLT-TƏHLÜKƏSİZ (bölmə 4): təyinat yoxdursa HEÇ NƏ görünmür. |
| `deactivate` | — |
| `activate` | İşçini YENİDƏN aktivləşdirir (HR-4) — qayıdan işçinin simmetriyası. |
| `anonymize_personal_data` | `v2backlog.md` Faza 3.2 — retensiya müddəti keçmiş PII-ni təmizləyir. |

### `EmployeeDocument`

*Mənbə:* `src\domain\entities\employee_document.py:55`

Bir işçinin bir sənəd/müqavilə sətri — işçi başına ÇOX sətir ola bilər.

| Metod | Nə edir |
|---|---|
| `update` | Redaktə edilə bilən sahələri yeniləyir (`doc_type` DƏYİŞMİR — bax başlıq). |
| `attach_file` | Skanı bağlayır. |
| `deactivate` | Soft delete — sətir SİLİNMİR (`migrations/020` başlığı). |

### `EmployeeOffboardingChecklist`

*Mənbə:* `src\domain\entities\offboarding_checklist.py:151`

Bir işdən-çıxma dövrünün checklist-i (`employee_offboarding_checklists`).

| Metod | Nə edir |
|---|---|
| `answer_item` | — |
| `complete` | Checklist-i bağlayır — `is_blocking` bəndlər HƏLL OLUNMAYIBSA rədd edir. |

### `EmployeeTransferRequest`

*Mənbə:* `src\domain\entities\employee_transfer.py:69`

Filiallar-arası daimi köçürmə sorğusu.

| Metod | Nə edir |
|---|---|
| `is_withdrawn` | `REJECTED`, LAKİN qərarı VERƏN sorğunu GÖNDƏRƏNİN ÖZÜDÜR. |
| `withdraw` | İşçi öz sorğusunu, təsdiq gözlədiyi müddətdə, ÖZÜ ləğv edir. |

### `FieldReport`

*Mənbə:* `src\domain\entities\field_report.py:214`

Bir sahə hesabatı — şablonu `report_type` sütununda yaşayır.

| Metod | Nə edir |
|---|---|
| `add_photo` | Hesabata foto istinadı əlavə edir (təkrar istinad SÜKUTLA atılır). |
| `start_progress` | `SUBMITTED` → `IN_PROGRESS` — "bunu mən götürdüm" siqnalı. |
| `close` | `RESOLVED` və ya `DISMISSED` — TERMİNAL keçid. |

### `FieldReportChecklistItem`

*Mənbə:* `src\domain\entities\field_report.py:83`

Auditin BİR checklist bəndi — `field_report_checklist_items` sətri.

| Metod | Nə edir |
|---|---|
| `answer` | Bəndi cavablayır (keçdi/keçmədi) — foto qaydası BURADA işləyir. |
| `attach_photo` | Drive istinadını yazır — növbə yükləməni bitirdikdə çağırılır. |

### `Fine`

*Mənbə:* `src\domain\entities\fine.py:104`

Cərimə qeydi.

| Metod | Nə edir |
|---|---|
| `publish` | "[Bütün Filiallara Göndər]" — cərimə işçiyə açılır. |
| `discard_in_review` | İcmalda "Sil" seçimi — qeyd FİZİKİ SİLİNMİR, `REVERSED` olur. |
| `mark_appeal_opened` | İşçi etiraz göndərdi — cərimə MÜBAHİSƏLİ olur (M-6). |
| `mark_appeal_decided` | Etiraza QƏRAR verildi (qəbul və ya rədd) — mübahisə bağlandı. |
| `reverse` | Etirazın nəticəsi: cərimə ləğv və ya azaldılır. |
| `mark_exported` | Export edilmiş kimi işarələyir (`YYYY-MM`) — təkrar tutulmanın qarşısını alır. |

### `FineAppeal`

*Mənbə:* `src\domain\entities\appeal.py:94`

İşçinin bir cəriməyə qarşı etirazı.

| Metod | Nə edir |
|---|---|
| `attach_document` | Yüklənmiş sənədin istinadını yazır — növbə bitdikdə çağırılır (UX-4). |
| `approve` | Etiraz qəbul edildi — cərimə ləğv və ya azaldılır. |
| `reject` | Etiraz rədd edildi — cərimə olduğu kimi qalır. |
| `expire` | Cavabsız qalmış etirazı bağlayır (planlaşdırılmış iş). |

### `LeaveRequest`

*Mənbə:* `src\domain\entities\leave_request.py:195`

İcazə sorğusu aqreqatı.

| Metod | Nə edir |
|---|---|
| `open` | STEP 1 — `[İcazə İstəyirəm]`. |
| `claim_return` | STEP 2 — `[Mən Qayıtdım]`. |
| `verify_return` | STEP 3, Option A — `[Təsdiqlə]`. |
| `apply_manual_override` | STEP 3, Option B — `[Vaxtı Əllə Təyin Et]`. |
| `escalate_timeout` | 45 dəqiqəlik timeout eskalasiyası (bölmə 4). |
| `cancel` | İcazəni ləğv edir (məs. |

### `ManualOverride`

*Mənbə:* `src\domain\entities\leave_request.py:111`

`[Vaxtı Əllə Təyin Et]` qeydi (bölmə 4, Option B).

| Metod | Nə edir |
|---|---|
| `reject` | Rədd/ləğv qeydini yazır — səbəb HƏR İKİ yolda məcburidir. |

### `OffboardingChecklistItem`

*Mənbə:* `src\domain\entities\offboarding_checklist.py:78`

Offboarding checklist-in BİR bəndi (`employee_offboarding_checklist_items`).

| Metod | Nə edir |
|---|---|
| `answer` | Bəndi cavablayır (tamamlandı/tamamlanmadı). |

### `OpenShiftPosting`

*Mənbə:* `src\domain\entities\open_shift.py:152`

Bir açıq növbə elanı (`open_shift_postings` sətri).

| Metod | Nə edir |
|---|---|
| `claim` | `[Bu Növbəni Götür]` — ilk basan qazanır. |
| `release` | Tutulmuş növbə bazara QAYTARILIR — `CLAIMED` → `OPEN` (OP-4). |
| `expire` | Tarixi KEÇMİŞ açıq elanı bağlayır (planlaşdırılmış iş, OP-4). |
| `cancel` | Admin elanı geri çəkir — SƏBƏB MƏCBURİDİR. |

### `POSPermissionThreshold`

*Mənbə:* `src\domain\entities\pos_threshold.py:54`

İşçinin rəsmi POS icazə həddi — bir işçiyə bir diri sətir (UPSERT).

| Metod | Nə edir |
|---|---|
| `set_threshold` | Həddi təyin edir/yeniləyir — YENİDƏN AKTİVLƏŞDİRİR (əvvəl geri alınıbsa). |
| `revoke` | Səlahiyyəti geri alır — soft delete, sətir SİLİNMİR (migrations/018). |

### `PerformanceReview`

*Mənbə:* `src\domain\entities\performance_review.py:61`

Bir işçinin bir dövrə aid qiymətləndirmə sətri (`performance_reviews`).

| Metod | Nə edir |
|---|---|
| `update_ratings` | Eyni dövr üçün TƏKRAR qiymətləndirmə — mövcud sətri YENİLƏYİR (modul başlığı). |

### `PointsEntry`

*Mənbə:* `src\domain\entities\sales_points.py:59`

`points_ledger` sətri — bir satışdan qazanılan xal.

| Metod | Nə edir |
|---|---|
| `open_dispute` | İşçi 72 saat ərzində etiraz göndərir (bölmə 6). |
| `expire_dispute` | Cavabsız qalmış etirazı `EXPIRED` işarələyir (planlaşdırılmış iş). |
| `correct` | Etiraz qəbul olunur, xal sayı DÜZƏLDİLİR — sətir qalır. |
| `reverse` | Xal TAM ləğv edilir — sətir silinmir, `REVERSED` olur. |
| `reject_dispute` | Etiraz rədd edilir — xal sətri OLDUĞU KİMİ qalır. |

### `Position`

*Mənbə:* `src\domain\entities\position.py:48`

Rol (vəzifə) — sistem və ya custom.

| Metod | Nə edir |
|---|---|
| `deactivate` | — |

### `RegisteredDevice`

*Mənbə:* `src\domain\entities\registered_device.py:75`

Bir PC-nin qeydiyyat sətri.

| Metod | Nə edir |
|---|---|
| `approve` | Cihazı təsdiqləyir və filiala təyin edir. |
| `block` | Cihazı bloklayır — admin qərarı və ya avtomatik passivləşmə. |
| `reactivate` | Bloklanmış cihazı yenidən işə salır. |
| `reassign_store` | Cihazı başqa filiala köçürür (PC fiziki olaraq daşınıb). |
| `touch` | Cihaz özünü göstərdi — `last_seen_at` yenilənir. |
| `verify_fingerprint` | Aparat izini müqayisə edir; fərq varsa hadisə yazır, BLOKLAMIR. |
| `accept_fingerprint` | Gözləyən izi qəbul edir və onu saxlanmış iz edir. |

### `RewardRedemption`

*Mənbə:* `src\domain\entities\sales_points.py:320`

Mükafat mübadiləsi — işçi xalını mükafata dəyişir (bölmə 6).

| Metod | Nə edir |
|---|---|
| `approve` | — |
| `reject` | Rədd — bloklanmış xallar işçiyə QAYTARILIR. |
| `fulfil` | Mükafat işçiyə təhvil verildi — terminal vəziyyət. |

### `ShiftHandoffNote`

*Mənbə:* `src\domain\entities\shift_handoff.py:49`

Bir növbənin növbətiyə qoyduğu qeyd.

| Metod | Nə edir |
|---|---|
| `acknowledge` | Növbəti işçi qeydi gördü və qəbul etdi. |

### `ShiftSwapRequest`

*Mənbə:* `src\domain\entities\shift.py:174`

İşçinin göndərdiyi növbə dəyişmə sorğusu.

| Metod | Nə edir |
|---|---|
| `attach_manager_note` | Store Manager-in tövsiyəsi — STATUSU DƏYİŞMİR (bölmə 3). |

### `Task`

*Mənbə:* `src\domain\entities\task.py:125`

Tapşırıq qeydi — sübutla tamamlanma və təsdiq axını.

| Metod | Nə edir |
|---|---|
| `submit_evidence` | "[Tamamlandı Kimi İşarələ]" — işçi sübutu yükləyir. |
| `approve` | "[Təsdiqlə]" — `can_approve_task_evidence` sahibinin qərarı. |
| `reject` | "[Rədd Et]" — tapşırıq YENİDƏN açılır (bölmə 6). |
| `cancel` | Tapşırıq təyin edən tərəfindən ləğv edilir (artıq lazım deyil). |
| `escalate` | Eskalasiya hadisəsini yazır (bildirişi `Notifier` göndərir). |

---

# FAZA 4 — EKRANLAR VƏ NAVİQASİYA (TAM SİYAHI)

> İKİ mənbədən: AST (sinif, `Signal`, ictimai API) və CANLI QURULMA
> (`QT_QPA_PLATFORM=offscreen`-də hər ekran həqiqətən qurulub və
> içindəki widget-lər sayılıb). Yalnız AST kifayət etmirdi — widget-lər
> dövrlə və köməkçi funksiyalarla yaradılır.

## 4.0 Tamlıq

| Ölçü | Say |
|---|---|
| Menyu açarı | 47 |
| Ekran sinfi (`Screen` törəməsi) — HAMISI quruldu | 48 |
| Açar → sinif bağlantısı | 44 |
| Açar → fabrik funksiyası | 3 |
| `Signal` (istifadəçi əməli) | 248 |
| Düymə (BOŞ vəziyyətdə) | 108 |
| Açılan siyahı (combo) | 28 |
| Giriş sahəsi | 60 |
| Checkbox | 3 |

**Düymə/sahə sayları BOŞ ekrana aiddir.** Cədvəl sətirləri ilə gələn
düymələr (məs. hər sətirdəki «Etiraz») burada SAYILMIR — onlar məlumatla
birlikdə yaranır. Bu, ölçünün hüdududur, əskiklik deyil.

## 4.1 Naviqasiya — açar, ekran, icazə qapısı

Görünmə qaydası: maddə YALNIZ `required_flag` (və varsa `required_flags`)
aktorda olduqda VƏ `feature_module` toggle-ı açıq olduqda görünür.
«GÖRMƏK = SƏLAHİYYƏTİN OLMASI» (CLAUDE.md) — görünən hər maddə basıla bilir.

| # | Açar | Başlıq | Ekran | İcazə flag-i | Modul toggle | Bölmə |
|---|---|---|---|---|---|---|
| 10 | `dashboard` | İdarə Paneli | `DashboardScreen` | — (hamı görür) | — | _(bölməsiz)_ |
| 20 | `live_queue` | Canlı Növbə | `OperatorQueueScreen` | `can_verify_returns` | `CAMERA_VERIFICATION` | Növbə & Davamiyyət |
| 30 | `daily_roster` | Gündəlik Tabel | `DailyRosterScreen` | `can_fill_daily_attendance` | `CAMERA_VERIFICATION` | Növbə & Davamiyyət |
| 40 | `shift_planning` | Növbə Planlama | `ShiftPlanningScreen` | `can_manage_shifts` | — | Növbə & Davamiyyət |
| 50 | `shift_swaps` | Növbə Dəyişmə | `ShiftSwapScreen` | `can_approve_shift_swap` | `SHIFT_SWAP` | Növbə & Davamiyyət |
| 52 | `annual_leave` | Məzuniyyət Sorğuları | `AnnualLeaveInboxScreen` | `can_manage_leave_balances` | — | İcazə & Qiymətləndirmə |
| 53 | `transfer_requests` | Köçürmə Sorğuları | `TransferRequestInboxScreen` | `can_approve_transfer_request` | — | Növbə & Davamiyyət |
| 60 | `fines` | Cərimələr | `FineEntryScreen` | `can_issue_fines` | `FINE_MODULE` | Maliyyə |
| 65 | `fine_review` | Aylıq Cərimə İcmalı | `MonthlyFineReviewScreen` | `can_publish_fines` | `FINE_MODULE` | Maliyyə |
| 70 | `fine_appeals` | Cərimə Etirazları | `FineAppealInboxScreen` | `can_approve_leave_appeal` | `FINE_MODULE` | Maliyyə |
| 80 | `tasks` | Tapşırıqlar | `TasksScreen` | `can_assign_tasks` | `TASK_ENGINE` | Əməliyyat |
| 82 | `store_audit` | Mağaza Auditi | `FieldReportScreen` | `can_conduct_store_audit` | — | Əməliyyat |
| 84 | `incident_report` | İnsident Bildirişi | `FieldReportScreen` | `can_report_incident` | — | Əməliyyat |
| 90 | `sales_points` | Satış Xalları | `SalesPointsScreen` | — (hamı görür) | `SALES_POINTS` | Maliyyə |
| 100 | `unassigned_sales` | Şübhəli Satışlar | `UnassignedSalesScreen` | `can_manage_sales_points` | `SALES_POINTS` | Maliyyə |
| 105 | `reports` | Hesabatlar | `ReportExportScreen` | `can_export_reports` | — | Maliyyə |
| 106 | `announcements` | Elanlar | `AnnouncementsScreen` | `can_broadcast_announcements` | — | Əməliyyat |
| 108 | `performance_reviews` | Performans Qiymətləndirmələri | `PerformanceReviewScreen` | `can_conduct_performance_review` | — | İcazə & Qiymətləndirmə |
| 110 | `users` | İstifadəçilər | `UsersScreen` | `can_manage_employees` | — | İşçilər |
| 112 | `bulk_operations` | Toplu Əməliyyatlar | `BulkOperationsScreen` | `can_perform_bulk_operations` | — | İşçilər |
| 114 | `face_enrollment` | Üz Qeydiyyatı | `FaceEnrollmentScreen` | `can_manage_employees` | — | İşçilər |
| 116 | `face_exemptions` | Üz Təsdiqi İstisnaları | `FaceExemptionScreen` | `can_manage_face_exemptions` | — | İşçilər |
| 120 | `permissions` | İcazə Matrisi | `PermissionMatrixScreen` | `can_manage_positions` | — | İşçilər |
| 130 | `erp_servers` | ERP / 1C Serverləri | `ErpServersScreen` | `can_manage_erp_servers` | — | Konfiqurasiya |
| 140 | `backups` | Ehtiyat Nüsxə və Bərpa | `BackupScreen` | `can_manage_backups` | — | Konfiqurasiya |
| 150 | `health` | Sistem Sağlamlığı | `HealthScreen` | `can_view_system_health` | — | Nəzarət |
| 152 | `sync_conflicts` | Sinxronizasiya Konfliktləri | `SyncConflictScreen` | `can_resolve_sync_conflicts` | — | Nəzarət |
| 160 | `audit` | Audit Jurnalı | `AuditScreen` | `can_view_audit_logs` | — | Nəzarət |
| 162 | `exceptions` | İstisnalar | `ExceptionsScreen` | `can_view_exceptions` | — | Nəzarət |
| 163 | `attrition_risk` | İşdən Çıxma Riski | `AttritionRiskScreen` | `can_view_attrition_risk` | — | Nəzarət |
| 165 | `drive_connection` | Drive Bağlantısı | `DriveConnectionScreen` | `can_manage_drive_connection` | — | Konfiqurasiya |
| 167 | `devices` | Cihazlar | `DeviceAdminScreen` | `can_manage_devices` | — | Konfiqurasiya |
| 168 | `break_glass` | Fövqəladə Giriş | `BreakGlassScreen` | `can_approve_break_glass` | — | Konfiqurasiya |
| 170 | `root_control` | ROOT İdarə Mərkəzi | `RootControlScreen` | `can_manage_system_limits` | — | Konfiqurasiya |
| 172 | `infrastructure` | İnfrastruktur | `InfrastructureScreen` | `can_switch_db` | — | Konfiqurasiya |
| 174 | `plugins` | Plugin-lər | `PluginScreen` | `can_manage_plugins` | — | Konfiqurasiya |
| 176 | `dashboard_builder` | Panel Qurucusu | `DashboardBuilderScreen` | `can_view_dashboard_builder` | `DASHBOARD_BUILDER` | Konfiqurasiya |
| 180 | `work_modes` | İş Rejimləri | `group_h.work_modes_screen` | `can_manage_work_modes` | — | Kataloqlar |
| 182 | `fine_types` | Cərimə Növləri | `group_h.fine_types_screen` | `can_manage_fine_types` | `FINE_MODULE` | Kataloqlar |
| 184 | `leave_types` | İcazə Növləri | `group_h.leave_types_screen` | `can_manage_leave_types` | `CAMERA_VERIFICATION` | Kataloqlar |
| 185 | `checklist_templates` | Checklist Şablonları | `ChecklistTemplateScreen` | `can_manage_employees` | — | Kataloqlar |
| 186 | `internal_requests` | Daxili Müraciətlər | `SupportInboxScreen` | `can_view_internal_requests` | `SUPPORT_CHAT` | Əməliyyat |
| 187 | `whats_new` | Nə Yeni? | `WhatsNewScreen` | `can_view_whats_new` | — | Şəxsi & Kömək |
| 188 | `technical_support` | Texniki Dəstək | `SupportInboxScreen` | `can_view_technical_support` | `SUPPORT_CHAT` | Şəxsi & Kömək |
| 190 | `help` | Yardım Mərkəzi | `HelpCenterScreen` | — (hamı görür) | — | Şəxsi & Kömək |
| 200 | `settings` | Ayarlar | `SettingsScreen` | — (hamı görür) | — | Şəxsi & Kömək |
| 210 | `profile` | Profil | `ProfileScreen` | — (hamı görür) | — | Şəxsi & Kömək |

## 4.2 Ekranlar — sahələr, düymələr, siqnallar

### `AnnouncementsScreen`

*Mənbə:* `src\presentation\screens\announcements.py:59`

*Menyu açarı:* `announcements` · *Başlıq:* Elanlar · *Flag:* `can_broadcast_announcements`

*Alt başlıq:* Bütün mağazalar · bir-tərəfli yayım

Elan siyahısı + "Yeni Elan" düyməsi.

*Minimum eni:* 243px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `create_requested` | `—` |
| `withdraw_requested` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yeni Elan | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_announcements` | `rows` | Siyahını yenidən çəkir. |

### `AnnualLeaveInboxScreen`

*Mənbə:* `src\presentation\screens\annual_leave.py:78`

*Menyu açarı:* `annual_leave` · *Başlıq:* Məzuniyyət Sorğuları · *Flag:* `can_manage_leave_balances`

*Alt başlıq:* İllik haqq · gündaxili icazədən AYRI mexanizm

HR-ın illik məzuniyyət təsdiq növbəsi — `can_manage_leave_balances`.

*Minimum eni:* 182px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `approve_requested` | `str` |
| `reject_requested` | `str` |
| `refresh_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_requests` | `rows` | Təsdiq gözləyən sorğuları göstərir. |
| `table_layout` | — | Cədvəl qabı — testlər sətir sayını buradan oxuyur. |

### `AttritionRiskScreen`

*Mənbə:* `src\presentation\screens\attrition_risk.py:59`

*Menyu açarı:* `attrition_risk` · *Başlıq:* İşdən Çıxma Riski · *Flag:* `can_view_attrition_risk`

*Alt başlıq:* Gecəlik hesablanır · yalnız məsləhət xarakterlidir

İşdən çıxma riski siyahısı + kampaniya dövrləri (`can_view_attrition_risk`).

*Minimum eni:* 182px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `refresh_requested` | `—` |
| `campaign_add_requested` | `str, str, str` |
| `campaign_deactivate_requested` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |
| Əlavə Et | — |

**Giriş sahələri:**

- `QLineEdit` — placeholder: «Kampaniyanın adını yazın»
- `QDateEdit`
- `QLineEdit`
- `QDateEdit`
- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_scores` | `rows` | Siyahını yenidən çəkir. |
| `set_campaigns_visible` | `visible` | Flag yoxdursa bölmə HEÇ render olunmur (boz kart deyil). |
| `set_campaign_message` | `text` | — |
| `set_campaigns` | `rows` | Kampaniya siyahısı — açarlar `controllers/attrition_risk.py:: _to_campaign_row` ilə EYNİDİR (CLAUDE.md §6). |

### `AuditScreen`

*Mənbə:* `src\presentation\screens\group_d.py:1552`

*Menyu açarı:* `audit` · *Başlıq:* Audit Jurnalı · *Flag:* `can_view_audit_logs`

Süzgəclənə bilən, DƏYİŞDİRİLƏ BİLMƏYƏN audit jurnalı.

*Minimum eni:* 647px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `export_requested` | `—` |
| `filters_changed` | `dict` |
| `page_changed` | `int` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Excel-ə İxrac Et | — |

**Açılan siyahılar:**

- `Bütün modullar`

**Giriş sahələri:**

- `QLineEdit` — placeholder: «İstifadəçi və ya əməliyyat»
- `QLineEdit` — placeholder: «Tarix aralığı»

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_total` | `text` | — |
| `set_entries` | `entries`, `result_text` | — |
| `set_pagination` | `current`, `total` | — |
| `table` | — | — |

### `BackupScreen`

*Mənbə:* `src\presentation\screens\group_d.py:1175`

*Menyu açarı:* `backups` · *Başlıq:* Ehtiyat Nüsxə və Bərpa · *Flag:* `can_manage_backups`

Ehtiyat nüsxə siyahısı, saxlama həcmi və cədvəl.

*Minimum eni:* 618px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `backup_now_requested` | `—` |
| `restore_requested` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| İndi Ehtiyat Nüsxə Al | — |

**Açılan siyahılar:**

- `00:00`, `01:00`, `02:00`, `03:00`, `04:00`

**Giriş sahələri:**

- `QSpinBox`
- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_schedule_label` | `text` | — |
| `set_backups` | `backups` | — |
| `set_storage` | `used_gb`, `total_gb`, `count` | — |
| `table` | — | — |

### `BreakGlassScreen`

*Mənbə:* `src\presentation\screens\break_glass.py:65`

*Menyu açarı:* `break_glass` · *Başlıq:* Fövqəladə Giriş · *Flag:* `can_approve_break_glass`

*Alt başlıq:* İkinci-etibarlı şəxs · vaxt-məhdud · hər addım auditdə

Fövqəladə giriş — sorğu / təsdiq / reyestr, auditoriyaya görə bölməli.

*Minimum eni:* 647px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `request_requested` | `str` |
| `approve_requested` | `str` |
| `reject_requested` | `str` |
| `revoke_grant_requested` | `str` |
| `designate_requested` | `str` |
| `trustee_revoke_requested` | `str` |
| `refresh_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |
| Fövqəladə Giriş İstə | — |
| Təyin Et | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_

**Giriş sahələri:**

- `QLineEdit` — placeholder: «Fövqəladə girişin səbəbini ətraflı yazın»

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_summary` | `text` | Alət zolağındakı qısa mesaj — əməliyyat nəticələri BURADA yaşayır. |
| `set_my_status` | `is_trustee`, `grant_row` | Vəziyyət kartının şəxsi sətri. |
| `set_request_form_visible` | `visible` | Sorğu forması YALNIZ aktiv ehtiyat-admindirsinizsə render olunur. |
| `set_pending_visible` | `visible` | — |
| `set_pending` | `rows` | Açarlar `controllers/break_glass.py::_to_inbox_row` ilə EYNİDİR: `id`, `requester`, `reason`, `requested`, `window_end`. |
| `set_active_visible` | `visible` | — |
| `set_active` | `rows` | Açarlar `_to_active_row` ilə EYNİDİR: `id`, `employee`, `approver`, `started`, `expires`, `revokable` ("1"/"0"). |
| `set_registry` | `rows`, `can_manage`, `employees` | Reyestr bölməsi — yalnız Root üçün tam; `can_manage=False` gizlədir. |

### `BulkOperationsScreen`

*Mənbə:* `src\presentation\screens\bulk_operations.py:134`

*Menyu açarı:* `bulk_operations` · *Başlıq:* Toplu Əməliyyatlar · *Flag:* `can_perform_bulk_operations`

*Alt başlıq:* CSV işçi idxalı · mağaza şablonu

CSV işçi idxalı kartı + mağaza şablonu kartı.

*Minimum eni:* 644px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `preview_requested` | `str` |
| `import_requested` | `str` |
| `capture_requested` | `—` |
| `apply_requested` | `str` |
| `deactivate_requested` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| CSV Faylı Seç | — |
| Önizlə | — |
| İdxal Et | — |
| Şablon Çıxar | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_preview` | `total_rows`, `valid_count`, `error_count`, `errors`, `truncated_extra` | Önizləmə nəticəsi — açarlar `controllers/bulk_operations.py:: _preview_payload` ilə EYNİDİR (CLAUDE.md §6). |
| `clear_preview` | `keep_file` | Önizləmə vəziyyətini sıfırlayır. |
| `set_import_message` | `message`, `error` | — |
| `set_templates` | `rows` | Şablon siyahısı — açarlar `controllers/bulk_operations.py:: _to_template_rows` ilə EYNİDİR (CLAUDE.md §6). |
| `set_template_message` | `message`, `error` | — |

### `CatalogScreen`

*Mənbə:* `src\presentation\screens\group_h.py:77`

*Menyuda birbaşa açarı YOXDUR* — alt-ekran, dialoq və ya başqa
ekranın içindən açılır.

İş Rejimləri / Cərimə Növləri / İcazə Növləri üçün ortaq ekran.

*Minimum eni:* 117px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `create_requested` | `—` |
| `edit_requested` | `str` |
| `toggle_requested` | `str` |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_entries` | `rows` | Sətirləri yenidən çəkir. |

### `ChecklistTemplateScreen`

*Mənbə:* `src\presentation\screens\checklist_templates.py:120`

*Menyu açarı:* `checklist_templates` · *Başlıq:* Checklist Şablonları · *Flag:* `can_manage_employees`

Checklist bənd şablonları — Root/HR (`can_manage_employees`).

*Minimum eni:* 555px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `owner_type_changed` | `str` |
| `owner_key_lookup_requested` | `str` |
| `create_requested` | `—` |
| `edit_requested` | `str` |
| `toggle_requested` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yeni Bənd | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_field_report_types` | `choices` | FIELD_REPORT `owner_key` seçicisi — `(kod, ad)` cütləri. |
| `owner_type` | — | Kontrollerin `create_requested`-i EMAL ETMƏK üçün oxuduğu cari filtr. |
| `set_entries` | `rows` | Cari `owner_type` üçün bəndləri göstərir. |
| `table_layout` | — | Cədvəl qabı — testlər sətir sayını buradan oxuyur. |

### `DailyRosterScreen`

*Mənbə:* `src\presentation\screens\group_c.py:3144`

*Menyu açarı:* `daily_roster` · *Başlıq:* Gündəlik Tabel · *Flag:* `can_fill_daily_attendance`

Avtomatik ön-doldurulmuş gündəlik tabel.

*Minimum eni:* 538px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `approve_requested` | `—` |
| `draft_saved` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Qaralama Saxla | — |
| Tabeli Təsdiqlə | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_stats` | `stats` | — |
| `set_mismatch` | `message` | HR planı ilə uyğunsuzluğu göstərir; boş mətn onu gizlədir. |
| `set_rows` | `rows` | — |
| `table` | — | — |
| `manager_note` | — | Rəhbər qeydinin CARİ mətni. |

### `DashboardBuilderScreen`

*Mənbə:* `src\presentation\screens\group_i.py:661`

*Menyu açarı:* `dashboard_builder` · *Başlıq:* Panel Qurucusu · *Flag:* `can_view_dashboard_builder`

İdarə Panelinin konfiqurasiya ekranı (bölmə 6).

*Minimum eni:* 514px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `layout_changed` | `list` |
| `reset_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Defolta qaytar | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `help_button` | — | Kontekstual kömək düyməsi — kontroller/testlər üçün. |
| `set_widgets` | `catalog`, `order`, `visible`, `placements`, `columns` | Kataloqu və cari düzülüşü göstərir. |
| `apply_layout_mode` | `mode` | Rejim dəyişdi — önizləmə yenidən çəkilir. |
| `current_layout` | — | Görünən widget-lər — SIRA ilə (şəbəkə varsa kodlanmış). |

### `DashboardScreen`

*Mənbə:* `src\presentation\screens\group_c.py:147`

*Menyu açarı:* `dashboard` · *Başlıq:* İdarə Paneli · *Flag:* `— (hamı görür)`

Konfiqurasiya edilə bilən widget şəbəkəsi.

*Minimum eni:* 959px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `ranking_metric_changed` | `str` |
| `ranking_row_selected` | `str` |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_layout` | `placements`, `columns` | Panel Qurucusunda seçilmiş şəbəkəni TƏTBİQ edir (audit G-5). |
| `apply_layout_mode` | `mode` | Pəncərə rejimi dəyişdi — şəbəkə yenidən yerləşdirilir. |
| `set_break_overuse` | `rows` | `rows`: (işçinin adı, xəbərdarlıq mətni) — boş siyahı kartı gizlədir. |
| `set_cost_center` | `data`, `period`, `bonus_note` | 6.1 — `data`: (mağaza adı, overtime saatı, göstərilən mətn). |
| `set_duplicate_faces` | `rows` | 6.2 — `(işçi, şübhəli cüt, məsafə, açılıb)`. |
| `set_operator_performance` | `rows` | 6.3 — `(operator, təsdiq sayı, orta cavab, gecikmə %)`. |
| `set_campaign_impact` | `rows` | 6.4 — `(kampaniya + tarixlər, fərq mətni)`; boş siyahıda gizlidir. |
| `set_workload_fairness` | `rows`, `hint` | 6.5 — `(işçi, mağaza, günlər, nişan)`; `hint` həddi izah edir. |
| `set_summary` | `in_store`, `planned`, `pending`, `longest_wait`, `fines_total`, `fines_delta`, `open_tasks`, `overdue_tasks` | — |
| `set_network_size` | `employees`, `stores` | «İşçilər» və «Filiallar» kartları — şəbəkənin cari ölçüsü. |
| `set_fines_by_branch` | `data`, `period` | — |
| `set_leave_usage` | `used`, `limit` | — |
| `set_leaders` | `leaders` | — |
| `set_server_health` | `servers` | `servers`: (ad, gecikmə mətni, ton) — ton: success/warning/danger. |
| `set_ranking_table` | `entries`, `metric_options`, `selected_metric` | Reytinq cədvəlini doldurur və bölməni GÖSTƏRİR. |
| `set_store_vs_network` | `metric_label`, `store_label`, `store_value`, `store_display`, `network_label`, `network_value`, `network_display` | — |
| `set_metric_trend` | `metric_label`, `points` | `points`: (dövr etiketi, dəyər, göstəriləcək mətn) — ay-ay ardıcıllıqla. |
| `set_outliers` | `summary_text`, `rows` | `rows`: (mağaza adı, "X.Xσ ortalamadan yuxarı/aşağı" mətni). |

### `DeviceAdminScreen`

*Mənbə:* `src\presentation\screens\devices.py:230`

*Menyu açarı:* `devices` · *Başlıq:* Cihazlar · *Flag:* `can_manage_devices`

*Alt başlıq:* Təsdiqlənmiş cihaz lisenziya yeri tutur

«Cihazlar» — təsdiq növbəsi, siyahı və lisenziya sayğacı.

*Minimum eni:* 384px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `approve_requested` | `dict` |
| `block_requested` | `str` |
| `reactivate_requested` | `str` |
| `reassign_requested` | `dict` |
| `accept_fingerprint_requested` | `str` |
| `refresh_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_stores` | `stores` | `(store_id, ad)` cütləri — təsdiq sətrindəki seçim üçün. |
| `set_usage` | `text` | «12 / 25 cihaz istifadə olunur». |
| `set_pending` | `devices` | Təsdiq gözləyən cihazlar — hər biri öz təsdiq forması ilə. |
| `set_devices` | `devices` | Tam siyahı. |

### `DevicePendingScreen`

*Mənbə:* `src\presentation\screens\devices.py:135`

*Menyuda birbaşa açarı YOXDUR* — alt-ekran, dialoq və ya başqa
ekranın içindən açılır.

Təsdiq gözləyən (və ya bloklanmış) cihazın gördüyü tam-ekran mane.

*Minimum eni:* 712px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `recheck_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenidən Yoxla | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_device` | `short_code`, `machine_name`, `status` | Ekranı cihazın vəziyyətinə görə qurur. |
| `set_busy` | `busy` | Yoxlama gedərkən düyməni deaktiv edir — ikiqat sorğu olmasın. |

### `DriveConnectionScreen`

*Mənbə:* `src\presentation\screens\group_d.py:2017`

*Menyu açarı:* `drive_connection` · *Başlıq:* Drive Bağlantısı · *Flag:* `can_manage_drive_connection`

Cərimə sübut şəkilləri üçün Google Drive hesabı (miqrasiya 002).

*Minimum eni:* 468px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `connect_requested` | `—` |
| `cancel_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Ləğv Et | — |
| Google Hesabı Qoş | — |

**Giriş sahələri:**

- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `help_button` | — | Kontekstual kömək düyməsi — kontroller/testlər üçün. |
| `set_active` | `account`, `status_text`, `tone`, `quota_text` | Aktiv bağlantı. |
| `set_history` | `rows` | `rows`: (hesab, status, tarix). |
| `show_pending` | `auth_url` | Razılıq gözləmə vəziyyəti — düymə bloklanır, ünvan göstərilir. |
| `clear_pending` | — | — |
| `set_connect_message` | `text`, `error` | Qoşulma cəhdinin KEÇİCİ nəticəsi — `_status_card` YERİNDƏ qalır. |

### `ErpServersScreen`

*Mənbə:* `src\presentation\screens\group_d.py:155`

*Menyu açarı:* `erp_servers` · *Başlıq:* ERP / 1C Serverləri · *Flag:* `can_manage_erp_servers`

1C serverləri, mağaza xəritələməsi və son sinxronizasiya.

*Minimum eni:* 820px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `test_all_requested` | `—` |
| `create_requested` | `—` |
| `server_selected` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Hamısını Yoxla | — |
| Yeni Server | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `help_button` | — | Kontekstual kömək düyməsi — kontroller/testlər üçün. |
| `set_servers` | `servers`, `mapped_stores` | Server siyahısı. |
| `set_mapping` | `mapping`, `note` | — |
| `set_last_sync` | `entries` | `entries`: (ad, vaxt/nəticə, ton). |
| `table` | — | Server cədvəli — testlərin sətir sayını (`row_count`) yoxlaması üçün. |

### `ExceptionsScreen`

*Mənbə:* `src\presentation\screens\group_i.py:1222`

*Menyu açarı:* `exceptions` · *Başlıq:* İstisnalar · *Flag:* `can_view_exceptions`

*Alt başlıq:* Davranış anomaliyaları · avtomatik aşkarlanır

Açıq davranış-anomaliyası siqnallarının jurnalı (`can_view_exceptions`).

*Minimum eni:* 480px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `reviewed_requested` | `str` |
| `dismissed_requested` | `str` |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_exceptions` | `rows` | Açıq istisnaları göstərir. |
| `table` | — | — |

### `FaceEnrollmentScreen`

*Mənbə:* `src\presentation\screens\face_control.py:141`

*Menyu açarı:* `face_enrollment` · *Başlıq:* Üz Qeydiyyatı · *Flag:* `can_manage_employees`

*Alt başlıq:* Nəzarətli proses · foto saxlanmır, yalnız riyazi təmsil

Nəzarətli üz qeydiyyatı — YALNIZ admin girişində (bənd 1).

*Minimum eni:* 366px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `subject_changed` | `str` |
| `capture_requested` | `str` |
| `re_enroll_requested` | `str, str` |
| `retake_requested` | `str` |
| `refresh_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |
| Yenidən Çək | — |
| Çək | — |
| Yadda Saxla | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_

**Giriş sahələri:**

- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_employees` | `rows` | Qeydiyyat aparıla bilən işçilər. |
| `set_camera` | `camera` | Kameranın vəziyyəti + ROOT-dan gələn kadr sayı. |
| `set_result` | `result` | Son cəhdin nəticəsi. |
| `set_frames` | `rows` | Kadr-kadr nəticə cədvəli. |
| `frames_layout` | — | Kadr cədvəlinin qabı — testlər sətir sayını buradan oxuyur. |
| `selected_employee_id` | — | — |
| `mode` | — | `ENROLL` və ya `RE_ENROLL` — testlər və kontroller üçün. |
| `reason_text` | — | Yenidən-qeydiyyat səbəbi — `[Yenidən Çək]` onu təkrar işlədir. |
| `set_busy` | `busy` | Kamera/DB əməliyyatı gedərkən ÜÇ əməliyyat düyməsi BAĞLANIR. |

### `FaceExemptionScreen`

*Mənbə:* `src\presentation\screens\face_control.py:557`

*Menyu açarı:* `face_exemptions` · *Başlıq:* Üz Təsdiqi İstisnaları · *Flag:* `can_manage_face_exemptions`

*Alt başlıq:* PIN-only istisnası · məcburi ikinci təsdiqlə əvəzlənir

PIN-only istisnalarının idarəsi (bənd 14) — `can_manage_face_exemptions`.

*Minimum eni:* 434px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `grant_requested` | `str, str, int` |
| `revoke_requested` | `str` |
| `refresh_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| İstisna Ver | — |
| Yenilə | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_

**Giriş sahələri:**

- `QLineEdit` — placeholder: «Tibbi və ya fiziki səbəbi yazın»
- `QSpinBox`
- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_employees` | `rows` | İstisna verilə bilən işçilər — `id`, `name` açarları. |
| `set_limits` | `limits` | ROOT tavanı + sxem məhdudiyyəti. |
| `set_exemptions` | `rows` | Aktiv istisnalar. |
| `table_layout` | — | Cədvəl qabı — testlər sətir sayını buradan oxuyur. |

### `FaceSetupRequiredScreen`

*Mənbə:* `src\presentation\screens\face_control.py:1015`

*Menyuda birbaşa açarı YOXDUR* — alt-ekran, dialoq və ya başqa
ekranın içindən açılır.

İLK GİRİŞ — üz qeydiyyatı tələb olunur (nəzarətli proses).

*Minimum eni:* 700px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `enroll_requested` | `str, str` |
| `skipped` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Sonra | — |
| Təsdiqlə və Çək | — |

**Giriş sahələri:**

- `QLineEdit`
- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_employee_name` | `name` | Kimin üzünün çəkiləcəyi AÇIQ yazılır. |
| `set_deadline_notice` | `text`, `overdue` | Möhlət sətrini yazır (DEEP-GAP UX-7); boş mətn onu GİZLƏDİR. |
| `set_busy` | `busy` | — |
| `set_error` | `message` | Sahə səviyyəsində xəta — `Screen.show_error()` DEYİL. |
| `clear_error` | — | — |

### `FieldReportScreen`

*Mənbə:* `src\presentation\screens\field_reports.py:159`

*Menyu açarı:* `incident_report` · *Başlıq:* İnsident Bildirişi · *Flag:* `can_report_incident`

*Alt başlıq:* Baş vermiş hadisə · kateqoriyaya görə marşrutlanır

Sahə hesabatı forması + həmin şablonun açıq hesabatları.

*Minimum eni:* 492px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `submit_requested` | `object` |
| `progress_requested` | `str` |
| `close_requested` | `str, str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Şəkil Seç | — |
| Təmizlə | — |
| Bənd Əlavə Et | — |
| ← Əvvəlki | — |
| Növbəti → | — |
| Formanı Təmizlə | — |
| Təqdim Et | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_
- _(boş — məlumatla dolur)_
- _(boş — məlumatla dolur)_

**Giriş sahələri:**

- `QLineEdit`

**Checkbox-lar:** «Bloklayıcı bənddir (uğursuzluq düzəliş tapşırığı yaradır)», «Bu bənd üçün foto-sübut məcburidir»

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_templates` | `templates` | Aktorun YAZA BİLDİYİ şablonlar (use case onsuz da süzür). |
| `set_checklist_drafts` | `drafts` | `v2backlog.md` Faza 4.1 — hər şablonun Root-dan gələn SABİT bəndləri. |
| `set_categories` | `categories` | BÜTÜN şablonların kateqoriyaları — süzgəc ekranda işləyir. |
| `set_stores` | `stores` | (mağaza id, ad) — `open_shift.OpenShiftPostDialog` ilə eyni forma. |
| `set_photo_limit` | `max_photos` | `system_limits.FIELD_REPORT_MAX_PHOTOS` — ekranda GÖRÜNÜR. |
| `set_detail_min_length` | `min_length` | `system_limits.FIELD_REPORT_MIN_DETAIL_LENGTH` (sxem döşəməsi ilə). |
| `set_open_reports` | `rows` | Açıq hesabatlar. |
| `set_list_notice` | `message` | Siyahının üstündəki izah/xəta sətri (boş sətir = gizlət). |
| `set_form_message` | `message`, `error` | Formanın altındakı nəticə sətri. |
| `clear_form` | — | Uğurlu təqdimatdan sonra formu boşaldır — kontroller çağırır. |
| `checklist_entries` | — | Cari checklist vəziyyəti — testlər və kontroller üçün. |
| `selected_template` | — | Seçilmiş şablonun kataloq sətri; seçim yoxdursa boş sözlük. |
| `requires_checklist` | — | Seçilmiş şablon checklist tələb edirmi (KATALOQDAN, `if` ilə yox). |
| `table` | — | — |
| `add_checklist_item` | — | «Bənd Əlavə Et» — mətn boşdursa əlavə etmir və səbəbi göstərir. |
| `select_answer` | `passed` | Cari bəndin cavabı — üç vəziyyətdən biri (bax modul başlığı). |
| `go_next` | — | Növbəti bənd. |
| `go_previous` | — | Əvvəlki bənd — GERİ dönüş foto qaydasına TABE DEYİL. |
| `pick_item_photo` | — | Cari checklist bəndi üçün şəkil seçir. |
| `pick_photos` | — | Hesabat səviyyəsindəki şəkillər — limit ROOT parametrindən. |
| `clear_photos` | — | — |

### `FineAppealInboxScreen`

*Mənbə:* `src\presentation\screens\group_f.py:1134`

*Menyu açarı:* `fine_appeals` · *Başlıq:* Cərimə Etirazları · *Flag:* `can_approve_leave_appeal`

HR_Admin tərəfi — gələn etirazlar, Qəbul/Rədd + səbəb.

*Minimum eni:* 66px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `accepted` | `str, str` |
| `rejected` | `str, str` |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_appeals` | `appeals` | — |

### `FineAppealScreen`

*Mənbə:* `src\presentation\screens\group_f.py:945`

*Menyuda birbaşa açarı YOXDUR* — alt-ekran, dialoq və ya başqa
ekranın içindən açılır.

İşçinin cərimə tarixçəsi + yeni etiraz forması.

*Minimum eni:* 274px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `appeal_started` | `str` |
| `appeal_submitted` | `dict` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Etirazı Göndər | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_summary` | `month_total`, `open_appeals` | — |
| `set_history` | `fines` | — |
| `start_appeal` | `fine_id`, `subject` | Etiraz formasını açır və hansı cərimə üçün olduğunu göstərir. |

### `FineEntryScreen`

*Mənbə:* `src\presentation\screens\group_b.py:984`

*Menyu açarı:* `fines` · *Başlıq:* Cərimələr · *Flag:* `can_issue_fines`

Manual cərimə qeydiyyatı + bu ayın cərimələri siyahısı.

*Minimum eni:* 583px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `submitted` | `dict` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Cəriməni Qeyd Et | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_
- _(boş — məlumatla dolur)_
- `— İşçi seçin —`

**Giriş sahələri:**

- `QDateEdit`
- `QLineEdit`
- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `showEvent` | `event` | Ekran açılanda fokus formanın ilk sahəsinə («Cərimə Növü») qoyulur. |
| `set_price` | `text` | Cərimə növü seçildikdə avtomatik doldurulur ("25 ₼ · avtomatik"). |
| `set_success_message` | `message` | Göndərişin nəticəsini bildirir (DEEP-GAP U1). |
| `clear_employee` | — | İşçi seçimini yer tutucuya qaytarır (DEEP-GAP OP-6). |
| `clear_photo` | — | Sübut şəklini TƏMİZLƏYİR (DEEP-GAP U1). |
| `set_fines` | `fines`, `period_text`, `total_text` | Bu ayın cərimələrini göstərir. |
| `table` | — | — |

### `HealthScreen`

*Mənbə:* `src\presentation\screens\group_d.py:1394`

*Menyu açarı:* `health` · *Başlıq:* Sistem Sağlamlığı · *Flag:* `can_view_system_health`

Diaqnostika — DB ping, disk, NTP sapması, 1C gecikməsi, xəbərdarlıqlar.

*Minimum eni:* 606px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `recheck_requested` | `—` |
| `conflicts_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenidən Yoxla | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_last_check` | `text` | — |
| `set_metrics` | `items` | `items`: (ad, dəyər, izah, ton). |
| `set_latencies` | `entries` | — |
| `set_alerts` | `alerts` | `alerts`: (mətn, vaxt, ton). |
| `set_conflict_action` | `count` | Konflikt xəbərdarlığının GEDƏCƏYİ yeri kartın altına əlavə edir. |

### `HelpCenterScreen`

*Mənbə:* `src\presentation\screens\group_h.py:1409`

*Menyu açarı:* `help` · *Başlıq:* Yardım Mərkəzi · *Flag:* `— (hamı görür)`

Kontekstli yardım və təlimatlar (5-ci faza, bənd 3).

*Minimum eni:* 492px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `topic_selected` | `str` |
| `support_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Dəstəyə yaz | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_visible_topics` | `keys` | Mövzuları süzür. |

### `InfrastructureScreen`

*Mənbə:* `src\presentation\screens\group_i.py:173`

*Menyu açarı:* `infrastructure` · *Başlıq:* İnfrastruktur · *Flag:* `can_switch_db`

*Alt başlıq:* Baza keçidi · texniki fasilə

Cloud ↔ Şəxsi Server keçidi + texniki fasilə gedişatı (bölmə 2).

*Minimum eni:* 763px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `switch_requested` | `str` |
| `history_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Şəxsi server-ə keç | — |
| Yenilə | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `help_button` | — | Kontekstual kömək düyməsi — kontroller/testlər üçün. |
| `set_active_target` | `target` | — |
| `set_warnings` | `warnings` | Ön yoxlama xəbərdarlıqları — boşdursa "hazırdır" yazılır. |
| `set_phase_state` | `phase`, `state` | — |
| `reset_phases` | — | — |
| `set_history` | `rows` | Keçid tarixçəsi (`db_migration_events`). |

### `MonthlyFineReviewScreen`

*Mənbə:* `src\presentation\screens\fine_review.py:212`

*Menyu açarı:* `fine_review` · *Başlıq:* Aylıq Cərimə İcmalı · *Flag:* `can_publish_fines`

*Alt başlıq:* Ayın əvvəli · göndərmə geri qaytarıla bilmir

Dövr seçimi + filial qrupları + TƏK «Bütün Filiallara Göndər» düyməsi.

*Minimum eni:* 444px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `period_selected` | `str` |
| `refresh_requested` | `—` |
| `decision_requested` | `str, str` |
| `group_decision_requested` | `str, str` |
| `publish_requested` | `list` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |
| Bütün Filiallara Göndər | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `help_button` | — | Kontekstual kömək düyməsi — kontroller/testlər üçün. |
| `set_periods` | `periods`, `selected` | Nəşr gözləyən dövrləri açılan siyahıya yazır. |
| `selected_period` | — | Hazırda seçilmiş dövr (`YYYY-MM`) — boş ola bilər. |
| `set_decision_options` | `options` | Sətir qərarlarının variantları — `code` və `label` açarları. |
| `set_groups` | `groups`, `summary_text` | Filial qruplarını göstərir və qərar vəziyyətini SIFIRLAYIR. |
| `groups_layout` | — | Qrup qabı — testlər qrup sayını buradan oxuyur. |
| `set_decision` | `fine_id`, `decision`, `reason` | Bir sətrin qərarını yazır və nişanı yeniləyir. |
| `decisions` | — | Nəşr yükü — sətirlərin QURULUŞ sırası ilə. |
| `publish_button` | — | TƏK nəşr düyməsi — testlər vəziyyəti buradan oxuyur. |
| `show_notice` | `message` | Sakit ton: "42 cərimə göndərildi" kimi nəticə mesajları. |
| `show_form_error` | `message` | Xəta sətri — domen `user_message`-i, xam istisna mətni YOX. |

### `OperatorQueueScreen`

*Mənbə:* `src\presentation\screens\group_b.py:295`

*Menyu açarı:* `live_queue` · *Başlıq:* Canlı Növbə · *Flag:* `can_verify_returns`

*Alt başlıq:* Avtomatik yenilənir · seçim varkən gözləyir

Birləşmiş canlı təsdiq növbəsi (giriş + qayıdış).

*Minimum eni:* 656px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `approve_requested` | `str` |
| `reject_requested` | `str` |
| `adjust_requested` | `str` |
| `filter_changed` | `str` |
| `store_filter_changed` | `str` |
| `bulk_reject_requested` | `list` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Seçilmiş 0 sorğunu rədd et | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_entries` | `entries` | Növbəni yeniləyir. |
| `selected_request_ids` | — | Seçilmiş GİRİŞ sətirlərinin açarları (DEEP-GAP OP-7). |
| `clear_selection` | — | Toplu əməliyyatdan sonra bütün qutuları boşaldır. |
| `set_filter` | `key` | Süzgəci dəyişir; aktiv çip dolu fon alır və SİYAHI yenidən süzülür. |
| `set_store_filter` | `store` | Mağaza süzgəcini dəyişir. |
| `active_filter` | — | — |
| `active_store` | — | Seçilmiş mağaza (`ALL_STORES` = təyin edilmişlərin hamısı). |
| `store_filter_visible` | — | Mağaza seçicisi QURULUBMU (görünürlük deyil, MÖVCUDLUQ). |
| `visible_rows` | — | — |

### `PerformanceReviewScreen`

*Mənbə:* `src\presentation\screens\performance_review.py:63`

*Menyu açarı:* `performance_reviews` · *Başlıq:* Performans Qiymətləndirmələri · *Flag:* `can_conduct_performance_review`

*Alt başlıq:* Dövri qiymətləndirmə · KPI + qeyd

Qiymətləndirmə forması + seçilmiş işçinin keçmiş dövrləri.

*Minimum eni:* 689px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `employee_selected` | `str` |
| `submit_requested` | `dict` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yadda Saxla | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_

**Giriş sahələri:**

- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_employees` | `employees` | `(id, ad)` cütləri — dropdown ilk elementlə açılır. |
| `set_kpi_catalog` | `kpis` | `(kod, etiket)` cütləri — Root-un CARİ kataloqu (modul başlığı). |
| `set_period` | `period` | Formanın DEFOLT dövr sətri — `PerformanceReviewUseCase.default_period`-dan. |
| `set_history` | `rows` | Seçilmiş işçinin keçmiş dövrləri. |
| `show_form_error` | `message` | — |
| `showEvent` | `event` | — |

### `PermissionMatrixScreen`

*Mənbə:* `src\presentation\screens\group_c.py:996`

*Menyu açarı:* `permissions` · *Başlıq:* İcazə Matrisi · *Flag:* `can_manage_positions`

Discord-tərzi icazə matrisi: solda vəzifələr, sağda kateqoriyalı grid.

*Minimum eni:* 733px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `role_selected` | `str` |
| `saved` | `str, dict` |
| `role_create_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| + Yeni Vəzifə | — |
| Ləğv Et | — |
| Yadda Saxla | — |

**Giriş sahələri:**

- `QLineEdit` — placeholder: «Vəzifə axtar»
- `QLineEdit` — placeholder: «İstifadəçi axtar»

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `help_button` | — | Kontekstual kömək düyməsi — kontroller/testlər üçün. |
| `showEvent` | `event` | Fokus vəzifə axtarışına qoyulur — matrisin GİRİŞ nöqtəsi budur. |
| `set_roles` | `roles` | `roles`: (açar, ad, istifadəçi sayı). |
| `select_role` | `key` | — |
| `set_active_role` | `key` | `select_role()`-un SİQNALSIZ forması (PERF-6 #6). |
| `set_matrix` | `role_name`, `groups` | Matrisi qurur. |
| `collected` | — | Hazırkı işarələmələr — hardlock olanlar DA daxil (dəyişməz). |

### `PluginPageScreen`

*Mənbə:* `src\presentation\screens\group_i.py:1124`

*Menyuda birbaşa açarı YOXDUR* — alt-ekran, dialoq və ya başqa
ekranın içindən açılır.

Plugin-in menyuya əlavə etdiyi səhifə (`PluginCapability.REGISTER_PAGE`).

*Minimum eni:* 236px

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_rows` | `rows` | Ad/dəyər sətirlərini göstərir. |

### `PluginScreen`

*Mənbə:* `src\presentation\screens\group_i.py:983`

*Menyu açarı:* `plugins` · *Başlıq:* Plugin-lər · *Flag:* `can_manage_plugins`

*Alt başlıq:* Sandbox-da işləyən genişləndirmələr

Quraşdırılmış plugin-lərin siyahısı (bölmə 1, `can_manage_plugins`).

*Minimum eni:* 315px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `install_requested` | `—` |
| `toggle_requested` | `str, bool` |
| `remove_requested` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Plugin Quraşdır | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_plugins` | `plugins` | Plugin siyahısını göstərir. |

### `ProfileScreen`

*Mənbə:* `src\presentation\screens\group_g.py:321`

*Menyu açarı:* `profile` · *Başlıq:* Profil · *Flag:* `— (hamı görür)`

Şəxsi məlumat, sessiya tarixçəsi, rol/səlahiyyət və təhlükəsizlik.

*Minimum eni:* 938px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `saved` | `dict` |
| `photo_change_requested` | `—` |
| `password_change_requested` | `—` |
| `close_other_sessions_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Ləğv Et | — |
| Yadda Saxla | — |
| Şəkli Dəyiş | — |
| Şifrəni Dəyiş | — |
| Digər sessiyaları bağla | — |

**Giriş sahələri:**

- `QLineEdit`
- `QLineEdit`
- `QLineEdit`
- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `showEvent` | `event` | Fokus ilk REDAKTƏ EDİLƏ BİLƏN sahəyə («Ad, Soyad») qoyulur. |
| `set_face_enrollment` | `enrollment` | Üz qeydiyyatının vəziyyəti (bənd 13). |
| `set_performance_history` | `rows` | Qiymətləndirmə tarixçəsini göstərir (#20). |
| `set_account` | `username`, `email`, `phone`, `password_note` | — |
| `set_role_info` | `rows` | — |
| `set_sessions` | `sessions` | `sessions`: (vaxt, cihaz, vəziyyət). |
| `set_identity` | `full_name` | Ad sahəsini yeniləyir — `set_account` ilə eyni «yüklənmiş» qeydə düşür. |
| `revert_edits` | — | «Ləğv Et» — sahələr son yüklənmiş dəyərlərə qayıdır. |
| `collected` | — | Yalnız DƏYİŞDİRİLƏ BİLƏN sahələr qaytarılır. |

### `RecoveryConsoleScreen`

*Mənbə:* `src\presentation\screens\recovery_console.py:76`

*Menyuda birbaşa açarı YOXDUR* — alt-ekran, dialoq və ya başqa
ekranın içindən açılır.

`Ctrl+Shift+K` ilə açılan texniki konsol.

*Minimum eni:* 116px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `test_requested` | `dict` |
| `save_requested` | `dict` |
| `check_tables_requested` | `dict` |
| `provision_requested` | `dict` |
| `open_logs_requested` | `—` |
| `open_config_requested` | `—` |
| `closed` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Bağlantını Test Et | — |
| Cədvəlləri Yoxla | — |
| Yadda Saxla | — |
| Bazanı Avtomatik Qur | — |
| Log Faylını Aç | — |
| Config Qovluğunu Aç | — |
| Bağla | — |

**Giriş sahələri:**

- `QLineEdit` — placeholder: «aws-0-eu-central-1.pooler.supabase.com»
- `QLineEdit` — placeholder: «5432»
- `QLineEdit` — placeholder: «postgres»
- `QLineEdit` — placeholder: «postgres.abcdefgh»
- `QLineEdit`
- `QLineEdit` — placeholder: «UUID»
- `QLineEdit` — placeholder: «https://<layihə>.supabase.co»
- `QLineEdit` — placeholder: «eyJhbGciOi…»
- `QLineEdit`
- `QLineEdit` — placeholder: «Məlumatlı bazada «QUR» sözünü yazın»

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `values` | — | Sahələrin cari dəyərləri — siqnalla kontrollerə gedir. |
| `populate` | `settings` | Mövcud dəyərləri göstərir — PAROL İSTİSNA. |
| `set_diagnostics` | `rows` | Diaqnostika sətirləri — `(etiket, dəyər)` cütləri. |
| `set_failure_reason` | `message` | Başlanğıc nasazlığının SƏBƏBİ — BOŞ mətn etiketi gizlədir. |
| `set_status` | `message` | Neytral vəziyyət mətni. |
| `set_error` | `message` | Xəta mətni — konkret olmalıdır (bax kontroller). |
| `set_busy` | `busy` | Uzun əməliyyat gedərkən düymələr bağlanır. |
| `require_confirmation` | `required` | Məlumatlı bazada təsdiq sahəsini AÇIR (bax sinif gövdəsi). |
| `set_progress` | `done`, `total`, `label` | «12/40 …» — quruluş gedişatı. |
| `clear_service_role` | — | `service_role` açarını EKRANDAN da silir. |
| `focus_first_field` | — | — |
| `keyPressEvent` | `event` | `Esc` konsolu bağlayır — qısayolla açılan ekran qısayolla da gedir. |

### `ReportExportScreen`

*Mənbə:* `src\presentation\screens\group_h.py:426`

*Menyu açarı:* `reports` · *Başlıq:* Hesabatlar · *Flag:* `can_export_reports`

*Alt başlıq:* İki ayrı fayl

İki AYRI Excel faylının ixracı + export-öncəsi doğrulama.

*Minimum eni:* 730px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `preflight_requested` | `str` |
| `export_requested` | `str` |
| `role_filter_changed` | `str` |
| `range_changed` | `str, str` |
| `correction_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Aralığı Tətbiq Et | Aralıq tətbiq olunanda doğrulama, dövr-müqayisəsi və qeydlər yenidən yüklənir. |
| Doğrula və Hazırla | Fayl HƏLƏ yaranmır: şübhəli sətirlər və keçən dövrlə fərq aşağıda göstərilir. |
| Doğrula və Hazırla | Fayl HƏLƏ yaranmır: şübhəli sətirlər və keçən dövrlə fərq aşağıda göstərilir. |
| Düzəliş Et | Düzəliş mənbə qeydini DƏYİŞMİR — export anında tətbiq olunan ayrıca audit sətridir. |
| Təsdiqlə və Export Et | — |

**Açılan siyahılar:**

- `Tam ay`, `Xüsusi aralıq`
- `Bütün rollar`

**Giriş sahələri:**

- `QLineEdit`
- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_period` | `label` | Cari dövrün ADI — YALNIZ göstərici. |
| `set_lock_summary` | `deferred_fines`, `already_exported`, `overlap_notice` | LOCK vəziyyəti — İKİ AYRI səbəb, İKİ AYRI cümlə. |
| `set_range_selection` | `custom`, `start`, `end` | Rejim + tarix sahələrini proqram yolu ilə qurur. |
| `selected_range` | — | (başlanğıc, bitmə) ISO mətnləri; İKİSİ DƏ BOŞ = `[Tam Ay]`. |
| `set_range_message` | `message`, `error` | Aralıq seçicisinin YANINDA göstərilən mesaj. |
| `set_role_options` | `options`, `selected` | Rol filtri seçimləri (bənd G) — açarlar `code` və `name`. |
| `selected_role` | — | Hazırda seçilmiş rol kodu (boş = bütün rollar). |
| `active_report` | — | Doğrulaması işlədilmiş hesabat açarı (boş = hələ seçilməyib). |
| `set_row_values` | `values` | Ekranda GÖRÜNƏN cari rəqəmlər — düzəliş dialoqunun «köhnə dəyəri». |
| `current_value` | `employee_id`, `field` | `set_row_values()` ilə verilmiş cari dəyər (tapılmasa `None`). |
| `set_validation_findings` | `rows` | Şübhəli sətirlər (bənd A) — açarlar `rule`, `subject`, `detail`. |
| `set_period_comparison` | `rows`, `caption` | Dövr-üzrə müqayisə (bənd F) — açarlar `metric`, `current`, `previous`, `delta`, `significant` (`"1"` = ROOT həddini aşır). |
| `set_corrections` | `rows` | Manual düzəliş jurnalı (bənd D) — açarlar `employee`, `date`, `change`, `reason`. |
| `set_correction_access` | `allowed` | `can_manage_export_corrections` yoxdursa bölmə GİZLƏNİR. |
| `set_preflight_message` | `message`, `error` | — |
| `show_preflight_section` | — | Doğrulama bölməsini görünən edir (kontroller xəta mesajı göstərəndə). |

### `RootControlScreen`

*Mənbə:* `src\presentation\screens\group_d.py:2255`

*Menyu açarı:* `root_control` · *Başlıq:* ROOT İdarə Mərkəzi · *Flag:* `can_manage_system_limits`

Dinamik limitlər, modul açarları və icazə registri.

*Minimum eni:* 590px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `applied` | `dict` |
| `module_toggled` | `str, bool, str` |
| `flag_created` | `str, str, bool` |
| `face_scope_changed` | `str, bool` |
| `branding_changed` | `dict` |
| `telegram_saved` | `dict` |
| `telegram_active_changed` | `bool` |
| `telegram_test_requested` | `—` |
| `webhook_registered` | `dict` |
| `webhook_active_changed` | `dict` |
| `language_changed` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Tətbiq Et | — |
| Yadda Saxla | — |
| Şirkət kimliyini yadda saxla | — |
| Dili Yadda Saxla | — |
| Test Mesajı Göndər | — |
| Botu Dəyiş | — |
| Webhook Əlavə Et | — |
| Yarat | — |

**Açılan siyahılar:**

- `Azərbaycan`
- `Standart`, `Hardlock`

**Giriş sahələri:**

- `QLineEdit`
- `QLineEdit`
- `QLineEdit` — placeholder: «Yeni bot token (dəyişmirsinizsə boş buraxın)»
- `QLineEdit` — placeholder: «Qrupun və ya kanalın chat ID-si»
- `QLineEdit` — placeholder: «FINE.PUBLISHED»
- `QLineEdit` — placeholder: «https://example.com/kompasos»
- `QLineEdit` — placeholder: «İmza açarı (minimum 16 simvol)»
- `QLineEdit` — placeholder: «İcazə açarı — `can_` ilə başlamalıdır»
- `QLineEdit` — placeholder: «Kateqoriya»

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `help_button` | — | Kontekstual kömək düyməsi — kontroller/testlər üçün. |
| `set_telegram` | `config` | Cari konfiqurasiyanı göstərir (token MASKALANMIŞ). |
| `set_telegram_message` | `text`, `error` | — |
| `set_telegram_busy` | `busy` | «Test Mesajı Göndər» fonda qaçarkən düymə söndürülür (UX-1/UI-4). |
| `telegram_inputs` | — | Sahələrin cari məzmunu — testlər və kontroller üçün. |
| `set_webhooks_visible` | `visible` | Kartı göstərir/gizlədir — bax `_build_webhook_card` başlığı. |
| `set_webhooks` | `endpoints` | Qeydiyyatdakı hədəflər — hər sətirdə aç/söndür açarı. |
| `set_webhook_message` | `text`, `error` | — |
| `set_language` | `code`, `message` | Cari dili seçir; `message` boşdursa status sətri gizli qalır. |
| `set_branding` | `company_name`, `accent_color`, `warning` | Cari brendinqi göstərir; `warning` boşdursa xəbərdarlıq gizlənir. |
| `set_branding_status` | `message` | Yazıdan sonrakı sakit məlumat sətri (boş = gizli). |
| `set_face_scope` | `stores` | Face Control-un mağaza əhatəsi (bənd 15). |
| `reject_face_scope_change` | `store_id` | Yazı rədd edildi — açar geri qaytarılır (siqnal təkrar yayılmadan). |
| `set_face_tolerance` | `tolerance` | Bənzərlik + aşağı-etibar həddi və TƏRS CÜT xəbərdarlığı. |
| `set_limits` | `limits` | `limits`: (açar, etiket, dəyər, min, max, şəkilçi). |
| `set_break_limits` | `limits` | «Fasilə Parametrləri» bölməsi — `set_limits` ilə EYNİ sətir formatı. |
| `set_modules` | `modules` | `modules`: (açar, etiket, aktiv, struktur-kritik). |
| `reject_module_change` | `key` | Use case dəyişikliyi rədd etdi — açar geri qaytarılır. |
| `set_module_message` | `text`, `error` | Modul yazı yolunun KEÇİCİ nəticəsi — kart YERİNDƏ qalır. |
| `set_registry` | `flags` | — |
| `collected` | — | — |

### `SalesPointsScreen`

*Mənbə:* `src\presentation\screens\group_f.py:642`

*Menyu açarı:* `sales_points` · *Başlıq:* Satış Xalları · *Flag:* `— (hamı görür)`

Xal balansı, tarixçə, mükafat kataloqu — VƏ menecerin etiraz növbəsi.

*Minimum eni:* 476px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `appeal_requested` | `str` |
| `reward_requested` | `str` |
| `dispute_decided` | `str, bool` |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_disputes` | `rows` | Qərar GÖZLƏYƏN etirazlar — YALNIZ menecer yolu (bax sinif başlığı). |
| `set_balance` | `balance`, `monthly_delta`, `to_next_reward`, `next_reward_cost`, `rank_text` | — |
| `set_history` | `entries`, `period` | — |
| `set_catalog` | `rewards`, `balance` | `rewards`: name, cost (int mətn olaraq). |

### `SettingsScreen`

*Mənbə:* `src\presentation\screens\group_d.py:1733`

*Menyu açarı:* `settings` · *Başlıq:* Ayarlar · *Flag:* `— (hamı görür)`

Görünüş, dil, bildirişlər və təhlükəsizlik.

*Minimum eni:* 540px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `theme_selected` | `str` |
| `notification_changed` | `str, bool` |
| `password_change_requested` | `—` |
| `sessions_close_requested` | `—` |
| `saved` | `dict` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yadda Saxla | — |
| İşıqlı | — |
| Qaranlıq | — |
| Sistemə uyğun | — |
| Şifrəni Dəyiş | — |
| Hamısını Bağla | — |

**Açılan siyahılar:**

- `5 dəq`, `10 dəq`, `15 dəq`, `30 dəq`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `select_theme` | `key` | — |
| `set_notification_prefs` | `prefs` | Saxlanmış açar vəziyyətlərini ekrana qaytarır (miqrasiya 058). |
| `set_security_info` | `password_age`, `sessions` | — |
| `set_notification` | `key`, `enabled` | — |
| `collected` | — | — |

### `ShiftPlanningScreen`

*Mənbə:* `src\presentation\screens\group_c.py:2687`

*Menyu açarı:* `shift_planning` · *Başlıq:* Növbə Planlama · *Flag:* `can_manage_shifts`

Aylıq növbə matrisi — işçi × gün.

*Minimum eni:* 1002px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `publish_requested` | `—` |
| `month_changed` | `int` |
| `open_shift_post_requested` | `—` |
| `open_shift_cancel_requested` | `str` |
| `open_shift_release_requested` | `str` |
| `work_mode_selected` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| ‹ | — |
| › | — |
| Açıq Növbə Elan Et | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_
- _(boş — məlumatla dolur)_

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_month` | `label`, `stores`, `mode` | DAVRANIŞI DƏYİŞMƏYİB — maket və canlı yol eyni imza ilə çağırır. |
| `set_window_label` | `label` | Toolbar-dakı «‹ [aralıq] ›» etiketi — CANLI yolun İŞLƏTDİYİ setter. |
| `set_work_modes` | `modes` | Dropdown-u kataloqdan doldurur — `(work_mode_id, etiket)`. |
| `selected_work_mode_id` | — | Cari seçim — növbə təyinetməsi bu dəyəri oxuyur (boşdursa `""`). |
| `select_work_mode` | `work_mode_id` | Seçimi PROQRAM YOLU ilə dəyişir; tapılmasa `False` qaytarır. |
| `set_work_mode_norm` | `text` | Seçilmiş rejimin gündəlik normasını nişanda göstərir. |
| `set_matrix` | `days`, `rows` | Matrisi qurur. |
| `set_summary` | `items` | — |
| `set_open_shift_postings` | `rows` | #16 — açıq elanlar. |
| `set_claimed_open_shifts` | `rows` | OP-4 — tutulmuş, hələ baş verməmiş elanlar (`employee` açarı ilə). |
| `set_staffing_pattern` | `items`, `store_name`, `based_on_weeks`, `calculated_label` | #13 — həftə günü üzrə tarixi kadr nümunəsi (məsləhət xarakterli). |

### `ShiftSwapScreen`

*Mənbə:* `src\presentation\screens\group_c.py:3271`

*Menyu açarı:* `shift_swaps` · *Başlıq:* Növbə Dəyişmə · *Flag:* `can_approve_shift_swap`

Növbə dəyişmə inbox-u — siyahı + detal paneli.

*Minimum eni:* 824px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `approved` | `str` |
| `rejected` | `str` |
| `selected` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Rədd Et | — |
| Təsdiqlə | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_counts` | `counts` | — |
| `set_requests` | `requests` | — |
| `select` | `request_id` | Kartı seçir VƏ detal panelini DƏRHAL doldurur (QA-FULL FAZA 3 düzəlişi). |
| `set_detail` | `title`, `rows` | Detal panelini doldurur. |
| `current_request` | — | — |

### `SupportInboxScreen`

*Mənbə:* `src\presentation\screens\support_inbox.py:137`

*Menyu açarı:* `technical_support` · *Başlıq:* Texniki Dəstək · *Flag:* `can_view_technical_support`

*Alt başlıq:* Hazırlayıcıya gedir · Telegram sinxronlaşdırılır

Dəstək söhbətlərinin idarə ekranı.

*Minimum eni:* 1058px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `thread_selected` | `str` |
| `reply_requested` | `dict` |
| `status_change_requested` | `dict` |
| `filters_changed` | `dict` |
| `refresh_requested` | `—` |
| `attachment_requested` | `dict` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |
| Hamısı | — |
| 🔴 Açıq (0) | — |
| 🟡 Gözləmədə (0) | — |
| 🟢 Həll olundu (0) | — |
| ⚫ Bağlandı (0) | — |
| Filtrləri Təmizlə | — |
| Gözləmədəyə Keç | — |
| Həll Olundu | — |
| Bağla | — |
| Yenidən Aç | — |
| Göndər | — |

**Açılan siyahılar:**

- _(boş — məlumatla dolur)_
- _(boş — məlumatla dolur)_
- `Bütün vaxtlar`, `Bu gün`, `Bu həftə`, `Bu ay`, `Xüsusi aralıq`
- `Ən yeni əvvəl`, `Ən köhnə əvvəl`

**Giriş sahələri:**

- `QLineEdit`
- `QLineEdit`
- `QDateEdit`
- `QLineEdit`
- `QDateEdit`
- `QLineEdit`
- `QLineEdit` — placeholder: «İşçi adı və ya mesaj mətni…»
- `QLineEdit` — placeholder: «Cavab yazın…»

**Checkbox-lar:** «Yalnız oxunmamışlar»

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_stores` | `stores` | `(store_id, ad)` cütləri — filial süzgəci üçün. |
| `set_positions` | `positions` | `(code, ad)` cütləri — vəzifə süzgəci üçün. |
| `set_status_counts` | `counts` | Status zolağındakı saylar. |
| `set_threads` | `threads` | Sol paneldəki söhbət siyahısı. |
| `set_thread` | `thread` | Sağ paneldəki söhbət. |
| `set_message` | `text`, `error` | Ekranın altındakı sistem sətri. |
| `selected_ticket_id` | — | — |
| `filters` | — | Bütün süzgəclər BİR sözlükdə — kontroller onları birlikdə ötürür. |
| `active_filter_labels` | — | Aktiv süzgəclərin «chip» mətnləri — testlər və ekran üçün. |
| `channel` | — | — |
| `clear_filters` | — | `[Filtrləri Təmizlə]` — HAMISI sıfırlanır, TƏK sorğu göndərilir. |
| `show_attachment` | `name`, `content` | Şəkli tam ölçüdə açır (Faza 6: «klik → böyüt»). |

### `SyncConflictScreen`

*Mənbə:* `src\presentation\screens\sync_conflicts.py:156`

*Menyu açarı:* `sync_conflicts` · *Başlıq:* Sinxronizasiya Konfliktləri · *Flag:* `can_resolve_sync_conflicts`

*Alt başlıq:* Offline rejimin izi · hər iki versiya saxlanılır

Konflikt siyahısı + LOKAL ↔ UZAQ müqayisəsi + qərar paneli.

*Minimum eni:* 820px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `conflict_selected` | `str` |
| `resolve_requested` | `dict` |
| `refresh_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `help_button` | — | Kontekstual kömək düyməsi — kontroller/testlər üçün. |
| `set_conflicts` | `rows` | Həll gözləyən konfliktləri göstərir. |
| `list_layout` | — | Siyahı qabı — testlər sətir sayını buradan oxuyur. |
| `set_comparison` | `detail`, `fields` | Seçilmiş konfliktin iki versiyasını yan-yana göstərir. |
| `field_layout` | — | Müqayisə sətirlərinin qabı — testlər üçün. |
| `set_resolutions` | `options` | Qərar variantları — `code`, `label`, `hint` açarları. |
| `set_note_min_length` | `value` | Səbəbin minimum uzunluğu — `MIN_NOTE_LENGTH` (tətbiq qatından). |
| `decision_buttons` | — | Qərar düymələri — testlər deaktiv vəziyyəti buradan yoxlayır. |
| `show_form_error` | `message` | Qərar panelindəki xəta sətri (domen `user_message`-i). |
| `show_notice` | `message` | Sakit tonlu məlumat — "bu konflikt artıq həll olunub" kimi hallar. |

### `TasksScreen`

*Mənbə:* `src\presentation\screens\group_f.py:487`

*Menyu açarı:* `tasks` · *Başlıq:* Tapşırıqlar · *Flag:* `can_assign_tasks`

Kanban: Açıq / Nəzərdən Keçirilir / Tamamlandı.

*Minimum eni:* 668px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `create_requested` | `—` |
| `approved` | `str` |
| `rejected` | `str` |
| `self_correction_requested` | `—` |
| `withdraw_requested` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yeni Tapşırıq | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_summary` | `text` | — |
| `set_tasks` | `column`, `tasks` | — |

### `TransferRequestInboxScreen`

*Mənbə:* `src\presentation\screens\transfer_requests.py:63`

*Menyu açarı:* `transfer_requests` · *Başlıq:* Köçürmə Sorğuları · *Flag:* `can_approve_transfer_request`

*Alt başlıq:* Filial dəyişikliyi daimi · HR_Admin təsdiqi tələb edir

HR_Admin-in köçürmə təsdiq növbəsi — `can_approve_transfer_request`.

*Minimum eni:* 182px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `approve_requested` | `str` |
| `reject_requested` | `str` |
| `refresh_requested` | `—` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_requests` | `rows` | Təsdiq gözləyən sorğuları göstərir. |
| `table_layout` | — | Cədvəl qabı — testlər sətir sayını buradan oxuyur. |

### `UnassignedSalesScreen`

*Mənbə:* `src\presentation\screens\group_f.py:1223`

*Menyu açarı:* `unassigned_sales` · *Başlıq:* Şübhəli Satışlar · *Flag:* `can_manage_sales_points`

1C-dən gələn, işçiyə bağlanmayan satışlar.

*Minimum eni:* 479px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `rematch_requested` | `—` |
| `assigned` | `str, str` |
| `bulk_assign_requested` | `list` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenidən Uyğunlaşdır | — |
| Seçilmişləri Toplu Təyin Et | — |

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_low_confidence_threshold` | `percent` | Xəbərdarlıq rənginin həddini ROOT dəyəri ilə əvəzləyir. |
| `set_sales` | `sales`, `total_amount` | — |
| `selections` | — | Seçilmiş (çek, işçi) cütləri — "İşçi seç" qalanlar buraxılır. |
| `table` | — | — |

### `UsersScreen`

*Mənbə:* `src\presentation\screens\group_c.py:1502`

*Menyu açarı:* `users` · *Başlıq:* İstifadəçilər · *Flag:* `can_manage_employees`

İşçi cədvəli — axtarış, yeni işçi, sətir əməliyyatları.

*Minimum eni:* 831px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `create_requested` | `—` |
| `action_requested` | `str, str` |
| `search_changed` | `str` |
| `status_filter_changed` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yeni İşçi | — |

**Açılan siyahılar:**

- `Aktiv`, `Deaktiv`, `Hamısı`

**Giriş sahələri:**

- `QLineEdit` — placeholder: «Ad, rol və ya mağaza»

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `help_button` | — | Kontekstual kömək düyməsi — kontroller/testlər üçün. |
| `search_field` | — | Axtarış sahəsi — kontroller/testlər üçün. |
| `status_filter_selector` | — | "Vəziyyət" seçicisi — kontroller/testlər üçün. |
| `status_filter` | — | Cari "Vəziyyət" seçimi (`"active"`/`"inactive"`/`"all"`). |
| `set_permitted_actions` | `keys` | "···" menyusunun cari aktora GÖRÜNƏN bəndlərini məhdudlaşdırır. |
| `set_users` | `users` | Siyahını təzələyir; aktiv axtarış şərti QORUNUR. |
| `table` | — | — |

### `WhatsNewScreen`

*Mənbə:* `src\presentation\screens\whats_new.py:38`

*Menyu açarı:* `whats_new` · *Başlıq:* Nə Yeni? · *Flag:* `can_view_whats_new`

Kirayəçi-daxili versiya-qeydləri (`can_view_whats_new`).

*Minimum eni:* 472px

**İstifadəçi əməlləri (`Signal`):**

| Siqnal | Yükü |
|---|---|
| `refresh_requested` | `—` |
| `publish_requested` | `str, str, str` |
| `deactivate_requested` | `str` |

**Düymələr:**

| Mətn | Tooltip |
|---|---|
| Yenilə | — |
| Nəşr Et | — |

**Giriş sahələri:**

- `QLineEdit` — placeholder: «0.2.0 (avqust)»
- `QLineEdit`

**Məlumat API-si (kontroller bunları çağırır):**

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_entries` | `rows` | Siyahını yenidən çəkir — açarlar `controllers/whats_new.py:: _to_row` ilə EYNİDİR (maket ilə birlikdə, CLAUDE.md §6). |
| `set_publish_visible` | `visible` | Nəşr flag-i yoxdursa forma HEÇ render olunmur. |
| `set_publish_message` | `text` | — |

---

# FAZA 5 — DİZAYN SİSTEMİ (DƏQİQ DƏYƏRLƏRLƏ)

> Rənglər `theme_tokens(mode)` ÇAĞIRILARAQ alınıb — yəni burada tətbiqin
> FAKTİKİ işlətdiyi dəyər durur, token faylındakı ifadə yox.

## 5.0 Tamlıq

| Ölçü | Say |
|---|---|
| Rəng tokeni (hər tema) | 99 |
| Ölçü tokeni (`METRICS`, QSS-ə gedir) | 28 |
| `metrics.py` sabiti (layout-a gedir) | 63 |
| QSS qaydası | 163 |
| İkon kataloqu | 56 |
| Animasiya qeydi | 8 |

## 5.1 Rəng palitrası — light / dark

Hər token İKİ temada AYRI dəyər daşıyır. «QSS istifadəsi» sütunu tokenin
hansı selektorlarda işləndiyini göstərir (boşdursa token yalnız Python
tərəfindən, `theme.color(...)` ilə oxunur).

| Token | Light | Dark | QSS istifadəsi |
|---|---|---|---|
| `--border-width` | `1` | `1` *(eyni)* | `QMenu::separator`, `QPushButton[variant="icon"]`, `background-color: {` |
| `--color-accent` | `#9A5F00` | `#F5A623` | `QMenu::item:selected`, `QProgressBar::chunk`, `QPushButton[variant="primary"]` |
| `--color-accent-hover` | `#824F00` | `#FFB944` | `QPushButton[variant="primary"]:hover`, `background-color: {` |
| `--color-accent-pressed` | `#6B4100` | `#D98E14` | `QPushButton[variant="primary"]:pressed`, `background-color: {` |
| `--color-accent-subtle` | `#FDF3E0` | `#2A2412` | `QFrame[variant="card"][selected="true"]` |
| `--color-action-bg` | `#0B1D3A` | `#F5A623` | `QPushButton[variant="action"]`, `QPushButton[variant="icon"][active="true"]`, `QPushButton[variant="secondary"][active="true"]` |
| `--color-action-hover` | `#16305C` | `#FFB944` | `QPushButton[variant="action"]:hover`, `background-color: {` |
| `--color-action-pressed` | `#071426` | `#D98E14` | `QPushButton[variant="action"]:pressed`, `background-color: {` |
| `--color-action-text` | `#FFFFFF` | `#0B1D3A` | `background-color: {`, `border: {` |
| `--color-bg-elevated` | `#FFFFFF` | `#22262F` | `QComboBox QAbstractItemView`, `QDateTimeEdit:focus`, `QDateTimeEdit[variant="form"]:focus` |
| `--color-bg-primary` | `#FFFFFF` | `#12151B` | `QWidget#KioskWindow`, `background-color: {`, `border: {` |
| `--color-bg-sunken` | `#E8E8EA` | `#0C0F14` | `QDateTimeEdit:disabled`, `QFrame[variant="card"][unavailable="true"]`, `QHeaderView::section` |
| `--color-bg-surface` | `#F2F2F4` | `#1B1F26` | `QDateTimeEdit`, `QDateTimeEdit[variant="form"]`, `QGroupBox` |
| `--color-border` | `#86868B` | `#787F8C` | `QScrollBar::handle:vertical, QScrollBar::handle:horizontal`, `border-bottom: {`, `border: {` |
| `--color-border-strong` | `#6E6E73` | `#8A919E` | `QDateTimeEdit:hover`, `QDateTimeEdit[variant="form"]:hover` |
| `--color-border-subtle` | `#DCDCE0` | `#2B303B` | `QScrollArea#KioskContentScroll QScrollBar::handle:vertical`, `QScrollArea#SidebarScroll QScrollBar::handle:vertical`, `border-radius: {` |
| `--color-brand-amber` | `#F5A623` | `#F5A623` *(eyni)* | `QWidget#TitleBarLogo` |
| `--color-brand-mark` | `#2DD4BF` | `#2DD4BF` *(eyni)* | — |
| `--color-brand-navy` | `#0B1D3A` | `#0B1D3A` *(eyni)* | — |
| `--color-card-bg` | `#FFFFFF` | `#16191F` | `QFrame[variant="card"]`, `QFrame[variant="modal"]`, `QFrame[variant="panel"]` |
| `--color-card-border` | `#EDEEF2` | `#1E222B` | `background-color: {`, `border: {` |
| `--color-chart-bar` | `#0B1D3A` | `#55719F` | — |
| `--color-content-bg` | `#F5F5F7` | `#0B0D11` | `QWidget#ScreenSurface` |
| `--color-danger` | `#B3261E` | `#EF5A5A` | `QComboBox[variant="form"][state="error"]`, `QLabel[badge="danger"]`, `QLabel[chip="danger"]  { background-color: {` |
| `--color-danger-bg` | `#FDF1F1` | `#3A1D1F` | `QLabel[chip="danger"]` |
| `--color-divider` | `#EFEFF1` | `#202430` | `QFrame[variant="divider"]`, `QFrame[variant="divider-v"]` |
| `--color-focus-ring` | `#9A5F00` | `#F5A623` | `QFrame[variant="card"]:focus`, `QLabel[chip="neutral"]:focus, QLabel[variant="link"]:focus`, `QPushButton[variant="keypad"]:focus` |
| `--color-focus-ring-on-dark` | `#F5A623` | `#F5A623` *(eyni)* | `border: {`, `font-weight: {` |
| `--color-header-bg` | `#FFFFFF` | `#101319` | `QWidget#PageHeader` |
| `--color-header-border` | `#E5E5EA` | `#262A33` | `border-bottom: {` |
| `--color-info` | `#1B5E9E` | `#6BA6E8` | `QLabel[badge="info"]`, `QLabel[chip="info"]    { background-color: {`, `QLabel[variant="info"]` |
| `--color-info-bg` | `#E8F2FB` | `#12293F` | `QLabel[chip="info"]` |
| `--color-nav-active-bg` | `#2E3440` | `#2E3440` *(eyni)* | `QPushButton[variant="nav"][active="true"]`, `QPushButton[variant="nav"][active="true"]:hover` |
| `--color-nav-active-text` | `#FFFFFF` | `#E8EDF5` | `background-color: {` |
| `--color-nav-item-icon` | `#7B8AA3` | `#98A0AD` | — |
| `--color-nav-item-text` | `#33405C` | `#C9CDD6` | `background-color: {`, `border-radius: {` |
| `--color-neutral-bg` | `#EFEFF1` | `#23272F` | `#TitleBar QPushButton[variant="icon"]:hover`, `QLabel[chip="neutral"]`, `QPushButton[variant="action"]:disabled` |
| `--color-overlay` | `#0B1D3A99` | `#000000AA` | — |
| `--color-pin-bg` | `#FFFFFF` | `#0C0F14` | `QLineEdit#PinInput`, `QPushButton[variant="keypad"]`, `QWidget#PinScreen` |
| `--color-pin-text` | `#0B1D3A` | `#F2F4F8` | `QWidget#PinScreen QLabel`, `background-color: {`, `border: {` |
| `--color-sidebar-bg` | `#FFFFFF` | `#16191F` | `QWidget#NavigationSidebar` |
| `--color-sidebar-border` | `#E5E5EA` | `#262A33` | `border-right: {` |
| `--color-skeleton` | `#E8E8EA` | `#1C2028` | `QWidget[variant="skeleton"]` |
| `--color-skeleton-alt` | `#F0F0F2` | `#171A21` | `QWidget[variant="skeleton-alt"]` |
| `--color-splash-bg` | `#FFFFFF` | `#0A2B29` | `QWidget#SplashScreen` |
| `--color-success` | `#1E7A46` | `#3FBF6E` | `QLabel[badge="success"]`, `QLabel[chip="success"] { background-color: {`, `QLabel[variant="success"]` |
| `--color-success-bg` | `#E4F4EC` | `#123527` | `QLabel[chip="success"]` |
| `--color-text-disabled` | `#6E7890` | `#868D99` | `QPushButton:disabled`, `QPushButton[variant="nav"]:disabled`, `QWidget:disabled` |
| `--color-text-muted` | `#5A6880` | `#9BA1AC` | `QLabel#PageSubtitle`, `QLabel#SectionLabel`, `QLabel[variant="mono-muted"]` |
| `--color-text-on-accent` | `#FFFFFF` | `#0B1D3A` | `background-color: {`, `selection-background-color: {` |
| `--color-text-placeholder` | `#677689` | `#7C838F` | `QLineEdit::placeholder` |
| `--color-text-primary` | `#0B1D3A` | `#F2F4F8` | `QLabel#PageTitle`, `QLabel[variant="mono"]`, `QPushButton[variant="nav-section"]:hover` |
| `--color-text-secondary` | `#4A5568` | `#ADB3BE` | `QLabel[variant="secondary"]`, `QPushButton[variant="ghost"]`, `QTabBar::tab` |
| `--color-titlebar-bg` | `#1D1F24` | `#101319` | `QWidget#TitleBar`, `border-bottom: {` |
| `--color-titlebar-control` | `#A9B6CB` | `#98A0AD` | `QPushButton[variant="window"]` |
| `--color-titlebar-control-hover` | `#2B2F36` | `#262A33` | `QPushButton[variant="window"][hover="true"]` |
| `--color-titlebar-text` | `#DCE4F0` | `#C9CDD6` | `QWidget#TitleBar QLabel`, `background-color: {`, `border: {` |
| `--color-warning` | `#A15C00` | `#F0B429` | `QLabel[badge="warning"]`, `QLabel[chip="warning"] { background-color: {`, `QLabel[variant="warning"]` |
| `--color-warning-bg` | `#FDF1DC` | `#3A2E12` | `QLabel[chip="warning"]` |
| `--focus-ring-width` | `2` | `2` *(eyni)* | `#Sidebar QPushButton[variant="icon"]:focus`, `#Sidebar QPushButton[variant="icon"][keyfocus="true"]`, `#TitleBar QPushButton[variant="icon"]:focus` |
| `--font-family` | `Inter, Segoe UI, Arial, sans-serif` | `Inter, Segoe UI, Arial, sans-serif` *(eyni)* | `color: {` |
| `--font-family-mono` | `"IBM Plex Mono", "Cascadia Mono", Consolas, monospace` | `"IBM Plex Mono", "Cascadia Mono", Consolas, monospace` *(eyni)* | `QLabel[variant="mono"], QLabel[variant="mono-muted"]`, `padding: {` |
| `--font-size-lg` | `19` | `19` *(eyni)* | `QLabel[variant="subtitle"]`, `border-radius: {` |
| `--font-size-md` | `15` | `15` *(eyni)* | `border-top-right-radius: {` |
| `--font-size-pin` | `40` | `40` *(eyni)* | `border-radius: {` |
| `--font-size-sm` | `13` | `13` *(eyni)* | `border-radius: {`, `color: {`, `font-family: {` |
| `--font-size-xl` | `26` | `26` *(eyni)* | `QLabel[variant="title"]` |
| `--font-size-xs` | `11` | `11` *(eyni)* | `font-family: {`, `font-weight: {`, `padding: {{--space-xs}} {` |
| `--font-weight-bold` | `700` | `700` *(eyni)* | `font-size: {` |
| `--font-weight-medium` | `600` | `600` *(eyni)* | `border-color: {`, `color: {`, `font-size: {` |
| `--font-weight-normal` | `400` | `400` *(eyni)* | `font-size: {`, `max-height: {`, `padding: 0 {` |
| `--icon-caret-down-rule` | `` | `` *(eyni)* | `QComboBox::down-arrow, QComboBox[variant="form"]::down-arrow`, `QDateTimeEdit::down-arrow, QDateTimeEdit[variant="form"]::down-arrow`, `QTimeEdit::down-arrow, QTimeEdit[variant="form"]::down-arrow` |
| `--icon-caret-up-rule` | `` | `` *(eyni)* | `QTimeEdit::up-arrow, QTimeEdit[variant="form"]::up-arrow` |
| `--nav-icon-gap` | `12` | `12` *(eyni)* | — |
| `--nav-item-gap` | `8` | `8` *(eyni)* | — |
| `--nav-item-height` | `44` | `44` *(eyni)* | `min-height: {`, `padding: 0 {` |
| `--nav-section-height` | `32` | `32` *(eyni)* | `min-height: {`, `padding: 0 {` |
| `--radius-badge` | `5` | `5` *(eyni)* | `QLabel[badge="success"], QLabel[badge="warning"], QLabel[badge="danger`, `background-color: {` |
| `--radius-cell` | `12` | `12` *(eyni)* | — |
| `--radius-control` | `10` | `10` *(eyni)* | `QPushButton[variant="nav"]`, `QPushButton[variant="nav-section"]`, `border-bottom: {{--border-width}} solid {` |
| `--radius-lg` | `12` | `12` *(eyni)* | `border: {{--border-width}} solid {` |
| `--radius-md` | `8` | `8` *(eyni)* | `border: {{--border-width}} solid {`, `border: {{--focus-ring-width}} solid {` |
| `--radius-modal` | `16` | `16` *(eyni)* | `border: {{--border-width}} solid {` |
| `--radius-panel` | `14` | `14` *(eyni)* | `border: {{--border-width}} solid {` |
| `--radius-pill` | `999` | `999` *(eyni)* | `border-color: {`, `border: {` |
| `--radius-sm` | `4` | `4` *(eyni)* | `background-color: {`, `background: {`, `border: {` |
| `--shadow-alpha` | `30` | `30` *(eyni)* | — |
| `--shadow-blur` | `24` | `24` *(eyni)* | — |
| `--shadow-offset-y` | `4` | `4` *(eyni)* | — |
| `--sidebar-toggle-size` | `28` | `28` *(eyni)* | `#Sidebar QPushButton[variant="icon"]`, `max-width: {`, `min-height: {` |
| `--space-lg` | `24` | `24` *(eyni)* | `QComboBox::drop-down`, `QComboBox[variant="form"]::drop-down`, `QDateTimeEdit[variant="form"]::drop-down` |
| `--space-md` | `16` | `16` *(eyni)* | `QDateTimeEdit::up-button, QDateTimeEdit::down-button`, `QGroupBox::title`, `QScrollBar:vertical, QScrollBar:horizontal` |
| `--space-ms` | `12` | `12` *(eyni)* | — |
| `--space-sm` | `8` | `8` *(eyni)* | `QCheckBox, QRadioButton`, `QScrollArea#KioskContentScroll QScrollBar:vertical`, `QScrollArea#SidebarScroll QScrollBar:vertical` |
| `--space-xl` | `32` | `32` *(eyni)* | — |
| `--space-xs` | `4` | `4` *(eyni)* | `QMenu::item`, `background-color: {`, `border-radius: {` |
| `--titlebar-height` | `38` | `38` *(eyni)* | `max-width: {`, `min-height: {` |
| `--touch-target-min` | `44` | `44` *(eyni)* | `font-weight: {`, `padding: {{--space-sm}} {` |
| `--window-button-width` | `46` | `46` *(eyni)* | `#TitleBar QPushButton[variant="icon"]`, `min-width: {` |

**53** token temaya görə DƏYİŞİR, **46** hər ikisində eynidir.

## 5.2 Tipoqrafiya

Şrift ailəsi `Inter` (`theme/fonts.py` qeydiyyatdan keçirir: `Inter`,
`Inter Medium`, `Inter SemiBold`). Monoaralıqlı rol ayrıca həll olunur —
`mono_label()` QSS-in `font-family`-sinə güvənmir, çünki generik
`monospace` adı bəzi Windows imicində proporsional şriftə düşür.

| Sabit | Dəyər (px) | İzah |
|---|---|---|
| `FONT_CAPTION` | 12 | Köməkçi/solğun mətn — 12.5px. |
| `FONT_CARD_TITLE` | 15 | Kart/bölmə başlığı — səhifə başlığından bir pillə aşağı (referanslarda 15px). |
| `FONT_KIOSK_TITLE` | 28 | Kiosk başlığı — 28px. |
| `FONT_NAV_ITEM` | 13 | Naviqasiya maddəsi — maketdə 13.5px. |
| `FONT_PAGE_TITLE` | 22 | Səhifə başlığı.  DESIGN.MD REDİZAYNI: 17 → 22. Referansların dördü də (`dashboard.jpg`, `tasks.jpg`, `notification.jpg`, `Login screen.jpg`) səhifə başlığı ilə kart başlığı arasınd |
| `FONT_SECTION_LABEL` | 11 | Bölmə etiketi (böyük hərflər) — 11px. |
| `FONT_STATE_TITLE` | 20 | Boş vəziyyət başlığı — 20px. |

QSS-dəki şrift tokenləri:

| Token | Dəyər |
|---|---|

## 5.3 Boşluq şəbəkəsi (8 punkt)

| Sabit | Dəyər | İzah |
|---|---|---|
| `SPACE_MS` | 12 | VİZUAL FAZA #5 — `tokens.METRICS["--space-ms"]` ilə EYNİ dəyər.  YENİ ölçü YARATMIR: `setSpacing(12)` kod bazasında ~175 yerdə ARTIQ işlədilirdi — `SIDEBAR_PADDING_H`/`NAV_ITEM_ICO |

Şəbəkədən KƏNAR, qəsdli istisnalar (`metrics.py` başlığında sənədləşdirilib):

- `44` (`NAV_ITEM_HEIGHT`, `ROW_HEIGHT_DENSE`) — toxunma hədəfinin minimumu,
  erqonomik hədd, ritm dəyəri deyil.
- Pəncərə çərçivəsinin ölçüləri (`TITLEBAR_HEIGHT` = 38, `WINDOW_BUTTON_WIDTH`
  = 46) — OS konvensiyasıdır.

### Bütün layout sabitləri

| Sabit | Dəyər |
|---|---|
| `AVATAR_SIZE` | `32` |
| `CARD_CONTENT_SPACING` | `16` |
| `CARD_PADDING` | `24` |
| `CARD_SPACING` | `16` |
| `CATALOG_ACTION_COLUMN_WIDTH` | `250` |
| `CONTENT_BOTTOM_SAFE_AREA` | `96` |
| `CONTENT_PADDING_H` | `24` |
| `CONTENT_PADDING_V` | `24` |
| `DASHBOARD_ROW_HEIGHT` | `132` |
| `DETAIL_PANEL_WIDTH` | `400` |
| `HEADER_HEIGHT` | `64` |
| `HEADER_ICON_BUTTON` | `34` |
| `HEADER_PADDING_H` | `24` |
| `HEADER_SPACING` | `16` |
| `KEYPAD_BUTTON_SIZE` | `88` |
| `KEYPAD_SPACING` | `16` |
| `KEYPAD_TEXT_BUTTON_WIDTH` | `124` |
| `KIOSK_CARDS_ROW_MIN_WIDTH` | `1656` |
| `LAYOUT_BREAKPOINT_COMPACT` | `700` |
| `LAYOUT_BREAKPOINT_WIDE` | `1280` |
| `NAV_ITEM_HEIGHT` | `44` |
| `NAV_ITEM_ICON_SPACING` | `12` |
| `NAV_ITEM_TEXT_INDENT` | `16` |
| `NAV_ITEM_TEXT_RESERVED_WIDTH` | `56` |
| `NOTIFICATION_PANEL_WIDTH` | `420` |
| `PIN_DOT_SIZE` | `18` |
| `ROW_HEIGHT_COMFORTABLE` | `56` |
| `ROW_HEIGHT_DENSE` | `44` |
| `SECTION_LABEL_LETTER_SPACING` | `0.66` |
| `SIDEBAR_COLLAPSED_WIDTH` | `64` |
| `SIDEBAR_ITEM_SPACING` | `8` |
| `SIDEBAR_LABEL_BOTTOM` | `8` |
| `SIDEBAR_PADDING_H` | `12` |
| `SIDEBAR_PADDING_V` | `24` |
| `SIDEBAR_SECTION_HEIGHT` | `32` |
| `SIDEBAR_TOGGLE_SIZE` | `28` |
| `SIDEBAR_WIDTH` | `244` |
| `STATE_ICON_BOX` | `76` |
| `STATE_ICON_BOX_RADIUS` | `22` |
| `STATE_ICON_SIZE` | `32` |
| `STATE_TEXT_MAX_WIDTH` | `440` |
| `STATE_TOP_MARGIN` | `96` |
| `STATUS_DOT_SIZE` | `8` |
| `SUPPORT_FAB_SIZE` | `54` |
| `SUPPORT_INBOX_LIST_WIDTH` | `340` |
| `SUPPORT_PANEL_HEIGHT` | `486` |
| `SUPPORT_PANEL_WIDTH` | `372` |
| `SUPPORT_ROW_HEIGHT` | `76` |
| `TITLEBAR_HEIGHT` | `38` |
| `TITLEBAR_LOGO_SIZE` | `16` |
| `WINDOW_BUTTON_WIDTH` | `46` |
| `WINDOW_HARD_MIN_HEIGHT` | `560` |
| `WINDOW_HARD_MIN_WIDTH` | `LAYOUT_BREAKPOINT_COMPACT` |
| `WINDOW_MIN_HEIGHT` | `800` |
| `WINDOW_MIN_WIDTH` | `1280` |

## 5.4 Komponent stilləri

### Düymə (`QPushButton`)

*54 QSS qaydası.*

- **`QPushButton`** (sətir 239) — `background-color: {{--color-bg-surface`
- **`QPushButton:hover`** (sətir 249) — `background-color: {{--color-bg-sunken`
- **`QPushButton:pressed`** (sətir 250) — `background-color: {{--color-bg-sunken`
- **`QPushButton:disabled`** (sətir 252) — `color: {{--color-text-disabled`
- **`QPushButton[variant="primary"]`** (sətir 257) — `background-color: {{--color-accent`
- **`QPushButton[variant="primary"]:hover`** (sətir 263) — `background-color: {{--color-accent-hover`
- **`QPushButton[variant="primary"]:pressed`** (sətir 268) — `background-color: {{--color-accent-pressed`
- **`QPushButton[variant="primary"]:disabled`** (sətir 282) — `background-color: {{--color-neutral-bg`
- **`QPushButton[variant="danger"]`** (sətir 288) — `background-color: {{--color-danger`
- **`QPushButton[variant="success"]`** (sətir 294) — `background-color: {{--color-success`
- **`QPushButton[variant="ghost"]`** (sətir 300) — `background-color: transparent`; `border-color: transparent`; `color: {{--color-text-secondary`
- **`QPushButton[variant="ghost"]:hover`** (sətir 306) — `background-color: {{--color-bg-surface`
- **`QPushButton[variant="window"]`** (sətir 747) — `background-color: transparent`; `border: none`; `border-radius: 0`; `color: {{--color-titlebar-control`
- **`QPushButton[variant="window"][hover="true"]`** (sətir 770) — `background-color: {{--color-titlebar-control-hover`
- … və daha 40 qayda

### Giriş sahəsi (`QLineEdit`)

*2 QSS qaydası.*

- **`QLineEdit::placeholder`** (sətir 436) — `color: {{--color-text-placeholder`
- **`QLineEdit#PinInput`** (sətir 1275) — `background-color: {{--color-pin-bg`

### Açılan siyahı (`QComboBox`)

*5 QSS qaydası.*

- **`QComboBox::drop-down`** (sətir 456) — `subcontrol-origin: padding`; `subcontrol-position: top right`; `border: none`; `background-color: transparent`; `width: {{--space-lg`
- **`QComboBox[variant="form"]::drop-down`** (sətir 471) — `subcontrol-origin: padding`; `subcontrol-position: top right`; `border: none`; `background-color: transparent`; `width: {{--space-lg`
- **`QComboBox[variant="form"]::down-arrow`** (sətir 589) — `subcontrol-origin: padding`; `subcontrol-position: center right`; `width: 10px`; `height: 10px`
- **`QComboBox QAbstractItemView`** (sətir 642) — `background-color: {{--color-bg-elevated`
- **`QComboBox[variant="form"][state="error"]`** (sətir 1183) — `border-bottom-color: {{--color-danger`

### Checkbox

*1 QSS qaydası.*

- **`QCheckBox:focus`** (sətir 323) — `outline: none`; `border: {{--focus-ring-width`

### Kart / səth (`QFrame`)

*8 QSS qaydası.*

- **`QFrame[variant="card"]`** (sətir 168) — `background-color: {{--color-card-bg`
- **`QFrame[variant="panel"]`** (sətir 177) — `background-color: {{--color-card-bg`
- **`QFrame[variant="modal"]`** (sətir 184) — `background-color: {{--color-card-bg`
- **`QFrame[variant="card"][selected="true"]`** (sətir 201) — `background-color: {{--color-accent-subtle`
- **`QFrame[variant="card"][unavailable="true"]`** (sətir 210) — `background-color: {{--color-bg-sunken`
- **`QFrame[variant="divider"]`** (sətir 1236) — `background-color: {{--color-divider`
- **`QFrame[variant="divider-v"]`** (sətir 1243) — `background-color: {{--color-divider`
- **`QFrame[variant="card"]:focus`** (sətir 1644) — `border-color: {{--color-focus-ring`

### Sol panel

*6 QSS qaydası.*

- **`QWidget#NavigationSidebar`** (sətir 788) — `background-color: {{--color-sidebar-bg`
- **`QScrollArea#SidebarScroll QScrollBar:vertical`** (sətir 1389) — `background: transparent`; `border: none`; `width: {{--space-sm`
- **`QScrollArea#SidebarScroll QScrollBar::handle:vertical`** (sətir 1395) — `background: {{--color-border-subtle`
- **`#Sidebar QPushButton[variant="icon"]`** (sətir 1579) — `min-width: {{--sidebar-toggle-size`
- **`#Sidebar QPushButton[variant="icon"][keyfocus="true"]`** (sətir 1602) — `border: {{--focus-ring-width`
- **`#Sidebar QPushButton[variant="icon"]:focus`** (sətir 1609) — `border: {{--focus-ring-width`

### Sürüşdürmə zolağı

*8 QSS qaydası.*

- **`QScrollBar:horizontal`** (sətir 1353) — `background: transparent`; `border: none`; `width: {{--space-md`
- **`QScrollBar::handle:horizontal`** (sətir 1360) — `background: {{--color-border`
- **`QScrollBar::sub-line`** (sətir 1367) — `height: 0`; `width: 0`
- **`QScrollBar::sub-page`** (sətir 1368) — `background: none`
- **`QScrollArea#SidebarScroll QScrollBar:vertical`** (sətir 1389) — `background: transparent`; `border: none`; `width: {{--space-sm`
- **`QScrollArea#SidebarScroll QScrollBar::handle:vertical`** (sətir 1395) — `background: {{--color-border-subtle`
- **`QScrollArea#KioskContentScroll QScrollBar:vertical`** (sətir 1408) — `background: transparent`; `border: none`; `width: {{--space-sm`
- **`QScrollArea#KioskContentScroll QScrollBar::handle:vertical`** (sətir 1414) — `background: {{--color-border-subtle`

### Kart kölgəsi — `QGraphicsDropShadowEffect` dəqiq parametrləri

| Parametr | Dəyər | Mənbə |
|---|---|---|
| `--shadow-blur` | `24` | `theme/tokens.py` |
| `--shadow-offset-y` | `4` | `theme/tokens.py` |
| `--shadow-alpha` | `30` | `theme/tokens.py` |
| rəng | `rgba(0, 0, 0, alpha)` — NEYTRAL qara, brend Navy-si DEYİL | `primitives.py` |

**Kölgə HƏR kartda tətbiq OLUNMUR (FPS-1):** `Card.showEvent` alt ağacı
sayır və 60 widget-dən ağır kartda effekti SÖNDÜRÜR — səbəb ölçülüb
(kölgəli kart + 40 sətirlik cədvəl: bir repaint 251 paint / 16.2 ms;
kölgəsiz: 4 paint / 0.2 ms). Root açarı: `UI_CARD_SHADOWS` (defolt `1`).

## 5.5 İkon sistemi

Kataloqda **56** ikon var (`icons.available()`).
**52**-i kodda adı ilə istinad edilir,
**4**-i heç yerdə: `login`, `power`, `slash`, `wifi_off`.

| İkon | Kodda istinad sayı |
|---|---|
| `activity` | 3 |
| `arrow_down` | 1 |
| `arrow_up` | 1 |
| `bell` | 4 |
| `calendar` | 3 |
| `chat` | 3 |
| `check` | 3 |
| `check_circle` | 7 |
| `checklist` | 7 |
| `chevron_down` | 3 |
| `chevron_left` | 2 |
| `chevron_right` | 2 |
| `chevron_up` | 1 |
| `clock` | 3 |
| `close` | 14 |
| `cloud` | 1 |
| `dashboard` | 11 |
| `database` | 27 |
| `desktop` | 2 |
| `download` | 3 |
| `edit` | 1 |
| `face_scan` | 3 |
| `file` | 29 |
| `fine` | 5 |
| `folder` | 8 |
| `folder_file` | 1 |
| `grid` | 4 |
| `help` | 9 |
| `image` | 3 |
| `list` | 3 |
| `lock` | 4 |
| `login` | 0 |
| `logout` | 1 |
| `moon` | 2 |
| `plus` | 11 |
| `power` | 0 |
| `queue` | 1 |
| `refresh` | 8 |
| `roster` | 1 |
| `search` | 5 |
| `send` | 2 |
| `server` | 13 |
| `server_off` | 4 |
| `settings` | 4 |
| `shield` | 7 |
| `slash` | 0 |
| `star` | 2 |
| `sun` | 1 |
| `tag` | 2 |
| `user` | 16 |
| `users` | 21 |
| `wifi_off` | 0 |
| `window_close` | 2 |
| `window_maximize` | 1 |
| `window_minimize` | 2 |
| `window_restore` | 1 |

**İkon ölçüləri:**

- `HEADER_ICON_BUTTON` = 34
- `NAV_ITEM_ICON_SPACING` = 12
- `STATE_ICON_BOX` = 76
- `STATE_ICON_BOX_RADIUS` = 22
- `STATE_ICON_SIZE` = 32

## 5.6 Naviqasiya paneli

*13 QSS qaydası.*

- **`QFrame[variant="card"][unavailable="true"]`** (sətir 210) — `background-color: {{--color-bg-sunken`
- **`QWidget#NavigationSidebar`** (sətir 788) — `background-color: {{--color-sidebar-bg`
- **`QPushButton[variant="nav"]`** (sətir 831) — `background-color: transparent`; `border: none`; `border-radius: {{--radius-control`
- **`QPushButton[variant="nav-section"]`** (sətir 859) — `background-color: transparent`; `border: none`; `border-radius: {{--radius-control`
- **`QPushButton[variant="nav-section"]:hover`** (sətir 872) — `color: {{--color-text-primary`
- **`QPushButton[variant="nav"][compact="true"]`** (sətir 876) — `text-align: center`; `padding: 0`
- **`QPushButton[variant="nav"]:hover`** (sətir 881) — `background-color: {{--color-neutral-bg`
- **`QPushButton[variant="nav"][active="true"]`** (sətir 895) — `background-color: {{--color-nav-active-bg`
- **`QPushButton[variant="nav"][active="true"]:hover`** (sətir 903) — `background-color: {{--color-nav-active-bg`
- **`QPushButton[variant="nav"][compact="true"][active="true"]`** (sətir 911) — `border-left: none`; `padding-left: 0`
- **`QPushButton[variant="nav"]:disabled`** (sətir 921) — `background-color: transparent`; `color: {{--color-text-disabled`
- **`QPushButton[variant="nav"]:focus`** (sətir 1529) — `border: {{--focus-ring-width`
- **`QPushButton[variant="nav"][active="true"]:focus`** (sətir 1536) — `border: {{--focus-ring-width`

**Qruplaşdırma strukturu (V2-dən sonra, `nav.md` FAZA 1):** 47 maddə
DOQQUZ bölmədədir — `Növbə & Davamiyyət`, `İcazə & Qiymətləndirmə`,
`Maliyyə`, `Əməliyyat`, `İşçilər`, `Kataloqlar`, `Nəzarət`,
`Konfiqurasiya`, `Şəxsi & Kömək`. `İdarə Paneli` bölməsizdir.
Defolt: YALNIZ cari ekranın bölməsi açıq (47 maddə → 7 görünən,
şaquli yer 2068px → 596px).

## 5.7 Animasiya və keçidlər

| Növ | Dəyər | Faktiki | Mənbə |
|---|---|---|---|
| easing | `OutCubic` | — | `src\presentation\screens\group_d.py:672` |
| duration | `_FIELD_FADE_MS` | **160 ms** (`screens/group_d.py:399`) | `src\presentation\screens\group_d.py:670` |
| easing | `OutCubic` | — | `src\presentation\theme\transition.py:103` |
| duration | `duration_ms` | **260 ms (defolt `DEFAULT_DURATION_MS`)** (`theme/transition.py:47`) | `src\presentation\theme\transition.py:93` |
| easing | `InOutSine` | — | `src\presentation\widgets\primitives.py:858` |
| duration | `self.DURATION_MS` | **1400 ms** (`widgets/primitives.py:832`) | `src\presentation\widgets\primitives.py:854` |
| easing | `OutCubic` | — | `src\presentation\widgets\toggle.py:68` |
| duration | `ANIMATION_MS` | **140 ms** (`widgets/toggle.py:40`) | `src\presentation\widgets\toggle.py:66` |

**Müddət kataloqu:**

| Sabit | Dəyər | Harada |
|---|---|---|
| `ANIMATION_MS` | 140 ms | `widgets/toggle.py:40` |
| `DEFAULT_DURATION_MS` | 260 ms | `theme/transition.py:47` |
| `SPLASH_DURATION_MS` | 1200 ms | `presentation/app.py:229` |
| `_FIELD_FADE_MS` | 160 ms | `screens/group_d.py:399` |
| `self.DURATION_MS` | 1400 ms | `widgets/primitives.py:832` |

**Əyri qərarı:** `OutCubic` (SÖNƏN) seçilib, `InOutCubic` DEYİL —
simmetrik əyri «mexaniki» oxunur, çünki real obyektlər belə hərəkət etmir.
İstifadəçinin əməli DƏRHAL cavab alır, dayanma isə yumşaq olur.
`InOutSine` YALNIZ skelet nəbzindədir (sonsuz dövrə — orada simmetriya
düzgündür, çünki heç bir istifadəçi əməli yoxdur).

---

# FAZA 6 — VİZUAL REFERANS (SKRİNŞOTLAR)

**96 PNG** — 48 ekran × (dark + light),
`docs/spec_screenshots/` qovluğunda.

Headless render (`QT_QPA_PLATFORM=offscreen` + `QWidget.grab()`) ilə
alınıb; məzmun `preview_screens.populate()` maket məlumatı ilə
doldurulub, yəni skrinşot boş cədvəl yox, real görünüş göstərir.

**Şriftlər `register_bundled_fonts()` ilə qeydiyyatdan keçirilməlidir**
— ilk cəhddə bu unudulmuşdu və bütün mətn kvadrat qutu (tofu) çıxmışdı.

| Ekran | Light | Dark |
|---|---|---|
| `announcements` | ![announcements light](spec_screenshots/announcements_light.png) | ![announcements dark](spec_screenshots/announcements_dark.png) |
| `annual_leave_inbox` | ![annual_leave_inbox light](spec_screenshots/annual_leave_inbox_light.png) | ![annual_leave_inbox dark](spec_screenshots/annual_leave_inbox_dark.png) |
| `attrition_risk` | ![attrition_risk light](spec_screenshots/attrition_risk_light.png) | ![attrition_risk dark](spec_screenshots/attrition_risk_dark.png) |
| `audit` | ![audit light](spec_screenshots/audit_light.png) | ![audit dark](spec_screenshots/audit_dark.png) |
| `backup` | ![backup light](spec_screenshots/backup_light.png) | ![backup dark](spec_screenshots/backup_dark.png) |
| `break_glass` | ![break_glass light](spec_screenshots/break_glass_light.png) | ![break_glass dark](spec_screenshots/break_glass_dark.png) |
| `bulk_operations` | ![bulk_operations light](spec_screenshots/bulk_operations_light.png) | ![bulk_operations dark](spec_screenshots/bulk_operations_dark.png) |
| `catalog` | ![catalog light](spec_screenshots/catalog_light.png) | ![catalog dark](spec_screenshots/catalog_dark.png) |
| `checklist_template` | ![checklist_template light](spec_screenshots/checklist_template_light.png) | ![checklist_template dark](spec_screenshots/checklist_template_dark.png) |
| `daily_roster` | ![daily_roster light](spec_screenshots/daily_roster_light.png) | ![daily_roster dark](spec_screenshots/daily_roster_dark.png) |
| `dashboard` | ![dashboard light](spec_screenshots/dashboard_light.png) | ![dashboard dark](spec_screenshots/dashboard_dark.png) |
| `dashboard_builder` | ![dashboard_builder light](spec_screenshots/dashboard_builder_light.png) | ![dashboard_builder dark](spec_screenshots/dashboard_builder_dark.png) |
| `device_admin` | ![device_admin light](spec_screenshots/device_admin_light.png) | ![device_admin dark](spec_screenshots/device_admin_dark.png) |
| `device_pending` | ![device_pending light](spec_screenshots/device_pending_light.png) | ![device_pending dark](spec_screenshots/device_pending_dark.png) |
| `drive_connection` | ![drive_connection light](spec_screenshots/drive_connection_light.png) | ![drive_connection dark](spec_screenshots/drive_connection_dark.png) |
| `erp_servers` | ![erp_servers light](spec_screenshots/erp_servers_light.png) | ![erp_servers dark](spec_screenshots/erp_servers_dark.png) |
| `exceptions` | ![exceptions light](spec_screenshots/exceptions_light.png) | ![exceptions dark](spec_screenshots/exceptions_dark.png) |
| `face_enrollment` | ![face_enrollment light](spec_screenshots/face_enrollment_light.png) | ![face_enrollment dark](spec_screenshots/face_enrollment_dark.png) |
| `face_exemption` | ![face_exemption light](spec_screenshots/face_exemption_light.png) | ![face_exemption dark](spec_screenshots/face_exemption_dark.png) |
| `face_setup_required` | ![face_setup_required light](spec_screenshots/face_setup_required_light.png) | ![face_setup_required dark](spec_screenshots/face_setup_required_dark.png) |
| `field_report` | ![field_report light](spec_screenshots/field_report_light.png) | ![field_report dark](spec_screenshots/field_report_dark.png) |
| `fine_appeal` | ![fine_appeal light](spec_screenshots/fine_appeal_light.png) | ![fine_appeal dark](spec_screenshots/fine_appeal_dark.png) |
| `fine_appeal_inbox` | ![fine_appeal_inbox light](spec_screenshots/fine_appeal_inbox_light.png) | ![fine_appeal_inbox dark](spec_screenshots/fine_appeal_inbox_dark.png) |
| `fine_entry` | ![fine_entry light](spec_screenshots/fine_entry_light.png) | ![fine_entry dark](spec_screenshots/fine_entry_dark.png) |
| `health` | ![health light](spec_screenshots/health_light.png) | ![health dark](spec_screenshots/health_dark.png) |
| `help_center` | ![help_center light](spec_screenshots/help_center_light.png) | ![help_center dark](spec_screenshots/help_center_dark.png) |
| `infrastructure` | ![infrastructure light](spec_screenshots/infrastructure_light.png) | ![infrastructure dark](spec_screenshots/infrastructure_dark.png) |
| `monthly_fine_review` | ![monthly_fine_review light](spec_screenshots/monthly_fine_review_light.png) | ![monthly_fine_review dark](spec_screenshots/monthly_fine_review_dark.png) |
| `operator_queue` | ![operator_queue light](spec_screenshots/operator_queue_light.png) | ![operator_queue dark](spec_screenshots/operator_queue_dark.png) |
| `performance_review` | ![performance_review light](spec_screenshots/performance_review_light.png) | ![performance_review dark](spec_screenshots/performance_review_dark.png) |
| `permission_matrix` | ![permission_matrix light](spec_screenshots/permission_matrix_light.png) | ![permission_matrix dark](spec_screenshots/permission_matrix_dark.png) |
| `plugin` | ![plugin light](spec_screenshots/plugin_light.png) | ![plugin dark](spec_screenshots/plugin_dark.png) |
| `plugin_page` | ![plugin_page light](spec_screenshots/plugin_page_light.png) | ![plugin_page dark](spec_screenshots/plugin_page_dark.png) |
| `profile` | ![profile light](spec_screenshots/profile_light.png) | ![profile dark](spec_screenshots/profile_dark.png) |
| `recovery_console` | ![recovery_console light](spec_screenshots/recovery_console_light.png) | ![recovery_console dark](spec_screenshots/recovery_console_dark.png) |
| `report_export` | ![report_export light](spec_screenshots/report_export_light.png) | ![report_export dark](spec_screenshots/report_export_dark.png) |
| `root_control` | ![root_control light](spec_screenshots/root_control_light.png) | ![root_control dark](spec_screenshots/root_control_dark.png) |
| `sales_points` | ![sales_points light](spec_screenshots/sales_points_light.png) | ![sales_points dark](spec_screenshots/sales_points_dark.png) |
| `settings` | ![settings light](spec_screenshots/settings_light.png) | ![settings dark](spec_screenshots/settings_dark.png) |
| `shift_planning` | ![shift_planning light](spec_screenshots/shift_planning_light.png) | ![shift_planning dark](spec_screenshots/shift_planning_dark.png) |
| `shift_swap` | ![shift_swap light](spec_screenshots/shift_swap_light.png) | ![shift_swap dark](spec_screenshots/shift_swap_dark.png) |
| `support_inbox` | ![support_inbox light](spec_screenshots/support_inbox_light.png) | ![support_inbox dark](spec_screenshots/support_inbox_dark.png) |
| `sync_conflict` | ![sync_conflict light](spec_screenshots/sync_conflict_light.png) | ![sync_conflict dark](spec_screenshots/sync_conflict_dark.png) |
| `tasks` | ![tasks light](spec_screenshots/tasks_light.png) | ![tasks dark](spec_screenshots/tasks_dark.png) |
| `transfer_request_inbox` | ![transfer_request_inbox light](spec_screenshots/transfer_request_inbox_light.png) | ![transfer_request_inbox dark](spec_screenshots/transfer_request_inbox_dark.png) |
| `unassigned_sales` | ![unassigned_sales light](spec_screenshots/unassigned_sales_light.png) | ![unassigned_sales dark](spec_screenshots/unassigned_sales_dark.png) |
| `users` | ![users light](spec_screenshots/users_light.png) | ![users dark](spec_screenshots/users_dark.png) |
| `whats_new` | ![whats_new light](spec_screenshots/whats_new_light.png) | ![whats_new dark](spec_screenshots/whats_new_dark.png) |

---

# FAZA 7 — İNTEQRASİYALAR (TAM)

> Modul səthləri AST ilə çıxarılıb; RLS siyasətləri `schema.sql` +
> miqrasiyaların parse edilməsindən gəlir.

## 7.0 Tamlıq

| Ölçü | Say |
|---|---|
| İnteqrasiya sahəsi | 11 |
| Modul (cəmi) | 42 |
| RLS siyasəti | 37 |
| RLS aktiv cədvəl | 31 |
| Xarici şəbəkə çağırışı | 14 |
| URL daşıyan fayl | 8 |

## 7.1 Supabase / PostgreSQL — RLS siyasətləri

Kirayəçi izolyasiyası İKİ QATLIDIR (CLAUDE.md §6): RLS siyasəti DB-də,
üstəlik hər repository `self._tenant` ilə AÇIQ `tenant_id` şərti qoyur.
Master Panel `mTLS` əvəzinə `service_role` + RLS işlədir (SEC qərarı).

**RLS aktiv olan 31 cədvəl:**

`app_releases`, `app_scheduled_job_runs`, `app_version_tenant_targets`, `app_versions`, `break_glass_events`, `break_glass_grants`, `break_glass_trustees`, `campaign_periods`, `checklist_item_templates`, `crash_reports`, `daily_break_usage`, `employee_offboarding_checklist_items`, `employee_offboarding_checklists`, `employee_transfer_requests`, `exception_sources`, `field_report_categories`, `field_report_types`, `license_audit_log`, `license_tenants`, `monthly_fine_review_batches`, `registered_devices`, `shift_handoff_notes`, `store_face_throttle`, `store_pin_throttle`, `support_chat_throttle`, `telegram_config`, `telegram_config_history`, `tenant_branding`, `tenant_check_ins`, `webhook_endpoints`, `whats_new_entries`

**Siyasətlərin əmr üzrə bölgüsü:** `ALL` × 27, `SELECT` × 7, `INSERT` × 3

| Siyasət | Cədvəl | Əmr | Rol | Mənbə |
|---|---|---|---|---|
| `vendor_only` | `` | ALL | — | `database\migrations\vendor\002_vendor_rls.sql:139` |
| `everyone_reads_releases` | `app_releases` | SELECT | — | `database\migrations\008_auto_update_and_backup.sql:95` |
| `tenant_isolation` | `app_scheduled_job_runs` | ALL | — | `database\migrations\036_scheduled_jobs.sql:247` |
| `tenant_reads_own_target` | `app_version_tenant_targets` | SELECT | — | `database\migrations\092_vendor_tier_and_release_targeting.sql:138` |
| `everyone_reads_app_versions` | `app_versions` | SELECT | — | `database\migrations\009_app_versions_and_update_bucket.sql:185` |
| `vendor_only` | `break_glass_events` | ALL | `kompasos_vendor` | `database\migrations\vendor\004_break_glass_events.sql:84` |
| `tenant_isolation` | `break_glass_grants` | ALL | — | `database\migrations\099_shift_handoff_and_break_glass.sql:243` |
| `tenant_isolation` | `break_glass_trustees` | ALL | — | `database\migrations\099_shift_handoff_and_break_glass.sql:177` |
| `tenant_isolation` | `campaign_periods` | ALL | — | `database\migrations\089_resilience_and_campaign_periods.sql:102` |
| `tenant_isolation` | `checklist_item_templates` | ALL | — | `database\migrations\088_hr_lifecycle_v2_tables.sql:274` |
| `anyone_writes_crash_report` | `crash_reports` | INSERT | — | `database\migrations\006_license_supabase_only.sql:141` |
| `tenant_isolation` | `daily_break_usage` | ALL | — | `database\migrations\045_break_parameters_and_daily_usage.sql:258` |
| `tenant_isolation` | `employee_offboarding_checklist_items` | ALL | — | `database\migrations\088_hr_lifecycle_v2_tables.sql:384` |
| `tenant_isolation` | `employee_offboarding_checklists` | ALL | — | `database\migrations\088_hr_lifecycle_v2_tables.sql:330` |
| `tenant_isolation` | `employee_transfer_requests` | ALL | — | `database\migrations\088_hr_lifecycle_v2_tables.sql:214` |
| `tenant_isolation` | `exception_sources` | ALL | — | `database\migrations\018_pos_policy_and_exception_engine.sql:435` |
| `tenant_isolation` | `field_report_categories` | ALL | — | `database\migrations\037_field_reports_and_hr_operations.sql:1126` |
| `tenant_isolation` | `field_report_types` | ALL | — | `database\migrations\037_field_reports_and_hr_operations.sql:1120` |
| `tenant_bootstraps_own_license` | `license_tenants` | INSERT | — | `database\migrations\065_self_hosted_tenant_bootstrap.sql:103` |
| `tenant_reads_own_license` | `license_tenants` | SELECT | — | `database\migrations\006_license_supabase_only.sql:120` |
| `tenant_isolation` | `monthly_fine_review_batches` | ALL | — | `database\migrations\003_fine_review_and_profile.sql:295` |
| `clients_read_app_updates` | `objects` | SELECT | `anon, authenticated` | `database\migrations\009_app_versions_and_update_bucket.sql:224` |
| `tenant_isolation_read` | `position_permissions` | SELECT | — | `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:127` |
| `tenant_isolation_write` | `position_permissions` | ALL | — | `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:136` |
| `tenant_isolation_read` | `positions` | SELECT | — | `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:110` |
| `tenant_isolation_write` | `positions` | ALL | — | `database\migrations\078_deep_gap_i5_i6_i7_hardening.sql:117` |
| `tenant_isolation` | `registered_devices` | ALL | — | `database\migrations\063_device_registration.sql:154` |
| `tenant_isolation` | `shift_handoff_notes` | ALL | — | `database\migrations\099_shift_handoff_and_break_glass.sql:116` |
| `tenant_isolation` | `store_face_throttle` | ALL | — | `database\migrations\086_store_face_throttle.sql:118` |
| `tenant_isolation` | `store_pin_throttle` | ALL | — | `database\migrations\075_store_pin_throttle.sql:309` |
| `tenant_isolation` | `support_chat_throttle` | ALL | — | `database\migrations\090_support_chat_throttle.sql:97` |
| `telegram_config_tenant_isolation` | `telegram_config` | ALL | — | `database\migrations\068_support_channels_telegram.sql:239` |
| `telegram_config_history_tenant_isolation` | `telegram_config_history` | ALL | — | `database\migrations\068_support_channels_telegram.sql:257` |
| `tenant_isolation` | `tenant_branding` | ALL | — | `database\migrations\064_tenant_branding.sql:123` |
| `tenant_writes_own_check_in` | `tenant_check_ins` | INSERT | — | `database\migrations\006_license_supabase_only.sql:133` |
| `tenant_isolation` | `webhook_endpoints` | ALL | — | `database\migrations\091_webhook_endpoints.sql:100` |
| `tenant_isolation` | `whats_new_entries` | ALL | — | `database\migrations\104_whats_new_and_ui_language.sql:149` |

**DİQQƏT — RLS aktiv, lakin siyasəti PARSE EDİLMƏYƏN cədvəllər:**

`license_audit_log`

Bu, «siyasət yoxdur» demək DEYİL: siyasət başqa faylda, `DO $$` blokunda
və ya fərqli sintaksisdə ola bilər — parserin hüdududur, əl ilə
yoxlanmalıdır.

## 7.2 İnteqrasiya sahələri — modul səthləri

### Supabase / PostgreSQL

#### `src\infrastructure\persistence\connection.py`

DB bağlantısı və Unit of Work (spesifikasiya bölmə 2, SEC-008) — Faza 3.1.

**Sabitlər:** `SCHEMA` = `kompasos`, `FALLBACK_POOL_MIN` = `fallback_int(SystemLimitKey.DB_POOL_MIN_SIZE)`, `FALLBACK_POOL_MAX` = `fallback_int(SystemLimitKey.DB_POOL_MAX_SIZE)`, `FALLBACK_TIMEOUT_SECONDS` = `fallback_float(SystemLimitKey.DB_CONNECT_TIMEOUT_SECONDS)`, `OWNER_ROLE_PREFIXES` = `['postgres', 'supabase_admin']`, `PRODUCTION_ENVS` = `frozenset({'PRODUCTION', 'STAGING'})`, `SYSTEM_SCOPE_TABLES` = `frozenset({'license_tenants', 'license_audit_log', 'permission_flags', 'scheduled_job_runs', 'crash_reports', 'app_versions', 'schema_migrations', 'system_limits'})`, `DEVELOPER_SCOPE_TABLES` = `frozenset({'employees', 'positions', 'stores', 'erp_servers', 'registered_devices', 'sync_conflicts', 'support_tickets', 'support_messages', 'tenant_check_ins'})`

**`DatabaseError`** (baza: KompasOSError, sətir 170)

> DB əməliyyatı uğursuz oldu.

**`TenantContextError`** (baza: KompasOSError, sətir 176)

> Tenant konteksti olmadan məlumata müraciət cəhdi.

**`TenantContext`** (baza: —, sətir 183)

> Bir tranzaksiyanın tenant/istifadəçi konteksti.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `as_settings` | — | — |

**`Database`** (baza: —, sətir 337)

> Bağlantı pool-unun sahibi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `apply_root_pool_limits` | `limits` | ROOT-dakı hovuz ölçüsünü CANLI hovuza tətbiq edir. |
| `pool_settings` | — | Qüvvədə olan `(min_size, max_size, timeout)` — diaqnostika üçün. |
| `open` | — | — |
| `close` | — | — |
| `has_admin_access` | — | — |
| `unit_of_work` | `tenant_id`, `user_id` | Tenant konteksti ilə yeni Unit of Work. |
| `system_scope` | `tables`, `cross_tenant` | Tenant-dan KƏNAR cədvəllər üçün bağlantı (RLS konteksti YOXDUR). |
| `health_check` | — | System Health Monitor üçün sadə DB ping (bölmə 6). |

**`PostgresUnitOfWork`** (baza: —, sətir 593)

> Tranzaksiya sərhədi + repository-lərə yeganə giriş nöqtəsi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `commit` | — | Dəyişiklikləri təsdiqləyir. |
| `rollback` | — | — |
| `employees` | — | — |
| `positions` | — | — |
| `leave_requests` | — | — |
| `attendance` | — | — |
| `fines` | — | — |
| `audit` | — | `AuditTrail` — bölmə 3/4/7-nin tələb etdiyi `audit_logs` yazıcısı. |
| `repository` | `name` | Ad ilə repo — Faza 5/6 qatlarının 20+ repo-su üçün. |
| `connection` | — | Xam bağlantı — yalnız repo-ların əhatə etmədiyi sorğular üçün. |
| `context` | — | — |

**Modul funksiyaları:**

- `build_dsn_from_env(—)` — DSN-i həll edir: `DATABASE_URL` → konfiqurasiya faylı (DB-4 Faza 2).
- `probe_dsn(`dsn`, `timeout`)` — Verilmiş DSN ilə TƏK bağlantı açıb dərhal bağlayır (DB-4 Faza 4).

#### `src\infrastructure\persistence\connection_types.py`

İKİ bazanın TİP SƏVİYYƏSİNDƏ ayrılması (DB-4 Faza 1).

**Sabitlər:** `VENDOR_DSN_ENV` = `KOMPASOS_VENDOR_DSN`, `_BYPASS_RLS_ROLES` = `['service_role', 'postgres', 'supabase_admin']`

**`VendorConnectionError`** (baza: KompasOSError, sətir 92)

> Vendor bağlantısı qurula bilmədi.

**`TenantDatabase`** (baza: Database, sətir 98)

> Müştərinin öz bazası — bütün iş məlumatı, RLS `tenant_id` üzrə.

**`VendorDatabase`** (baza: Database, sətir 107)

> Təchizatçının mərkəzi bazası — abunə/lisenziya reyestri.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `from_env` | `cls`, `open_pool` | `KOMPASOS_VENDOR_DSN` varsa bağlantı qurur, yoxdursa `None`. |

### 1C / ERP

#### `src\infrastructure\erp\com_connector.py`

1C:Enterprise COM/OLE konnektoru (`V83.COMConnector`) — 1c.md.

**Sabitlər:** `COM_CONNECTOR_PROG_ID` = `V83.COMConnector`, `COLUMN_DOCUMENT_ID` = `DocumentId`, `COLUMN_DOCUMENT_DATE` = `DocumentDate`, `COLUMN_SELLER_ID` = `SellerId`, `COLUMN_STORE_CODE` = `StoreCode`, `COLUMN_AMOUNT` = `Amount`, `COLUMN_SELLER_NAME` = `SellerName`, `_NEW_OBJECT_ALIASES` = `['NewObject', 'НовыйОбъект']`, `_QUERY_OBJECT_ALIASES` = `['Запрос', 'Query']`, `_QUERY_TEXT_ALIASES` = `['Текст', 'Text']`, `_SET_PARAMETER_ALIASES` = `['УстановитьПараметр', 'SetParameter']`, `_EXECUTE_ALIASES` = `['Выполнить', 'Execute']`

**`ComConnectionSettings`** (baza: —, sətir 132)

> `connector_config` sözlüyünün COM üzü.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `from_config` | `cls`, `config` | Sütunlar + `connector_config` → tam COM parametrləri. |
| `connection_string` | — | `V83.COMConnector.Connect()` sətri. |

**`OneCComConnector`** (baza: OneCConnectorBase, sətir 288)

> 1C bazasına COM/OLE üzərindən qoşulur (YALNIZ Windows).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_supported` | — | COM bu mühitdə ümumiyyətlə mümkündürmü. |
| `close` | — | COM seansını buraxır. |
| `config` | — | — |
| `test_connection` | — | Platforma + COM obyekti + bağlantı — BİR addımda. |
| `fetch_sales` | `cursor`, `page_size` | Kursordan sonrakı KEÇİRİLMİŞ satış sənədlərini gətirir. |

#### `src\infrastructure\erp\connector_base.py`

Üç 1C konnektorunun ORTAQ bazası və çevirmə köməkçiləri (1c.md).

**`OneCConnectorBase`** (baza: ABC, sətir 56)

> Bir 1C mənbəyinin nazik örtüyü — tipdən asılı olmayan hissə.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `test_connection` | — | Bağlantını yoxlayır və KONKRET texniki səbəb qaytarır. |
| `fetch_sales` | `cursor`, `page_size` | Kursordan sonrakı KEÇİRİLMİŞ satış sənədlərini gətirir. |
| `close` | — | Resursları buraxır. |

**Modul funksiyaları:**

- `elapsed_ms(`started`)` — `time.monotonic()` başlanğıcından keçən müddət (millisaniyə).
- `to_decimal(`raw`, `document_id`)` — Satış məbləğini oxuyur.
- `to_datetime(`raw`, `document_id`, `formats`)` — 1C sənəd vaxtını oxuyur.
- `optional_text(`row`, `field_name`)` — İSTƏYƏ BAĞLI sahəni oxuyur — boş dəyər `None` olur, boş sətir yox.

#### `src\infrastructure\erp\file_exchange_connector.py`

Fayl-mübadiləsi konnektoru (CSV/XML) — 1c.md.

**Sabitlər:** `FORMAT_CSV` = `CSV`, `FORMAT_XML` = `XML`, `SUPPORTED_FORMATS` = `(FORMAT_CSV, FORMAT_XML)`, `SYNTHETIC_ID_PREFIX` = `FX-`, `SYNTHETIC_ID_LENGTH` = `16`, `DEFAULT_ENCODING` = `utf-8-sig`, `DEFAULT_DELIMITER` = `;`, `DEFAULT_PATTERN` = `*.csv`, `DEFAULT_XML_RECORD_TAG` = `Документ`

**`FileExchangeSettings`** (baza: —, sətir 119)

> `connector_config` sözlüyünün fayl-mübadiləsi üzü.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `required_columns` | — | Faylda MÜTLƏQ olmalı sütunlar. |
| `date_formats` | — | — |
| `from_config` | `cls`, `config` | Sütunlar + `connector_config` → tam fayl parametrləri. |

**`OneCFileExchangeConnector`** (baza: OneCConnectorBase, sətir 197)

> Şəbəkə qovluğundakı CSV/XML ixracını oxuyur.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `config` | — | — |
| `test_connection` | — | Qovluq → fayl → sütunlar — üç addım, üç FƏRQLİ səbəb. |
| `fetch_sales` | `cursor`, `page_size` | Qovluqdakı fayllardan kursordan sonrakı satışları gətirir. |

#### `src\infrastructure\erp\health.py`

System Health Monitor — server üzrə sətirlər (bölmə 6, 7) — Faza 3.10.

**`ServerHealth`** (baza: str, Enum, sətir 63)

> `v_erp_server_health.health` — görünüşdəki CASE ilə eyni dəyərlər.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `needs_attention` | — | Monitor sətri diqqət çəkən rənglə göstərilirmi. |

**`ServerHealthRow`** (baza: —, sətir 84)

> Monitorun bir sətri — bir 1C serveri.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `address` | — | Ekranda göstərilən ünvan — port yalnız HTTP-də görünür. |
| `latency_meaning_az` | — | Ölçülən müddətin bu tip üçün MƏNASI (bax modul başlığı). |
| `diagnosis` | — | Texniki-olmayan dildə ehtimal olunan səbəb (bölmə 7). |
| `suggests_settings` | — | «[Bu Serverin Ayarlarını Aç]» düyməsi göstərilsinmi. |

**`ErpHealthMonitor`** (baza: —, sətir 181)

> `v_erp_server_health` görünüşünü oxuyur.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `rows` | — | — |
| `problems` | — | Yalnız diqqət tələb edən sətirlər — bildiriş üçün. |

#### `src\infrastructure\erp\matching.py`

1C sənədinin işçi və mağazaya bağlanması (bölmə 6) — Faza 3.10.

**Sabitlər:** `_TRANSLITERATION` = `{'ə': 'a', 'ı': 'i', 'ş': 's', 'ç': 'c', 'ğ': 'g', 'ö': 'o', 'ü': 'u'}`, `FALLBACK_AMBIGUITY_MARGIN` = `fallback_float(SystemLimitKey.ERP_MATCH_AMBIGUITY_MARGIN)`

**`MatchDirectory`** (baza: Protocol, sətir 93)

> Uyğunlaşma üçün lazım olan axtarışlar.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `store_for` | `server_id`, `store_code` | `store_server_mapping` üzrə mağaza kodunu həll edir. |
| `employee_by_seller_id` | `store_id`, `seller_id` | `employees.one_c_seller_id` üzrə dəqiq uyğunluq. |
| `employees_in_store` | `store_id` | Mağazanın AKTİV işçiləri: `(id, "Ad Soyad")`. |

**`_Candidate`** (baza: —, sətir 114)

**`SalesMatcher`** (baza: —, sətir 120)

> Bir serverin sənədlərini işçi/mağazaya bağlayır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `match` | `record`, `server_id` | — |

**Modul funksiyaları:**

- `normalize_name(`name`)` — Adı müqayisəyə hazır formaya salır.
- `name_similarity(`left`, `right`)` — 0.0–1.0 arası oxşarlıq (normalizasiyadan sonra).

#### `src\infrastructure\erp\one_c_connector.py`

1C:Enterprise 8.3 OData (HTTP) klienti və konnektor fabriki — Faza 3.10.

**Sabitlər:** `FALLBACK_TIMEOUT_SECONDS` = `fallback_float(SystemLimitKey.ERP_REQUEST_TIMEOUT_SECONDS)`, `RETRY_STATUS` = `frozenset({429, 500, 502, 503, 504})`, `FALLBACK_MAX_RETRIES` = `fallback_int(SystemLimitKey.ERP_MAX_RETRIES)`, `HTTP_UNAUTHORIZED` = `401`, `HTTP_FORBIDDEN` = `403`

**`OneCServerConfig`** (baza: —, sətir 110)

> Bir 1C mənbəyinin HƏLL EDİLMİŞ (deşifrə olunmuş) bağlantı parametrləri.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `from_draft` | `cls`, `draft` | Sihirbazdakı (hələ saxlanmamış) konfiqurasiyadan qurur. |
| `base_url` | — | — |

**`OneCHttpConnector`** (baza: OneCConnectorBase, sətir 180)

> Bir 1C serveri üçün nazik OData örtüyü.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `close` | — | — |
| `config` | — | — |
| `test_connection` | — | Host + autentifikasiya + infobase + sənəd adını BİR addımda yoxlayır. |
| `fetch_sales` | `cursor`, `page_size` | Kursordan sonrakı KEÇİRİLMİŞ satış sənədlərini gətirir. |

**`OneCConnectorFactory`** (baza: —, sətir 424)

> `ErpConnectorFactory` portunun tətbiqi — TİPƏ GÖRƏ konnektor seçir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `for_draft` | `draft` | — |
| `for_server` | `server_id` | — |

#### `src\infrastructure\erp\sales.py`

Satış sənədlərinin yazılması və uyğunlaşma axtarışları — Faza 3.10.

**`PostgresMatchDirectory`** (baza: —, sətir 58)

> `MatchDirectory` protokolunun DB tətbiqi (dövr ərzində keşlənir).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `store_for` | `server_id`, `store_code` | — |
| `employee_by_seller_id` | `store_id`, `seller_id` | — |
| `employees_in_store` | `store_id` | — |

**`SalesTransactionRepository`** (baza: —, sətir 125)

> `sales_transactions` cədvəlinə idempotent yazma.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `insert_batch` | `server_id`, `results` | Uyğunlaşdırılmış sətirləri yazır, TƏKRARLARI sükutla ötürür. |
| `insert_batch_returning` | `server_id`, `results` | Eyni yazma, lakin YENİ sətirlərin ID-lərini də qaytarır. |
| `review_queue_size` | — | "Təyin Olunmamış / Şübhəli Uyğunlaşma" növbəsindəki sətir sayı. |

**`PostgresSalesReviewRepository`** (baza: —, sətir 202)

> «Şübhəli Satışlar» növbəsinin oxu/yazma tərəfi (bölmə 6, Faza 6.2).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_queue` | `tenant_id`, `server_id`, `limit` | — |
| `get` | `transaction_id` | — |
| `queue_size` | `tenant_id` | — |
| `assign` | `transaction_id`, `employee_id`, `store_id`, `matched_by`, `matched_at` | — |
| `confirm` | `transaction_id`, `matched_by`, `matched_at` | İşçi DƏYİŞMİR — yalnız uyğunlaşma insan tərəfindən təsdiqlənir. |

#### `src\infrastructure\erp\servers.py`

1C server reyestri, konfiqurasiya backup-ı və rollback — Faza 3.10.

**`ErpServerNotFoundError`** (baza: ErpError, sətir 83)

> Göstərilən server qeydi yoxdur.

**`NoVerifiedBackupError`** (baza: ErpError, sətir 89)

> Geri qaytarılacaq işlək konfiqurasiya yoxdur.

**`ConfigBackup`** (baza: —, sətir 98)

> `erp_server_config_backups` sətri (məzmun DEŞİFRƏ EDİLMƏMİŞ).

**`ErpServerRepository`** (baza: —, sətir 108)

> `erp_servers` + `erp_server_config_backups` üzərində əməliyyatlar.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_all` | — | — |
| `get` | `server_id` | — |
| `require` | `server_id` | — |
| `syncable` | — | Sinxronizasiya dövrünə daxil olan serverlər. |
| `credentials_for` | `server_id` | Şifrəni və tipə xas konfiqurasiyanı deşifrə edib bağlantı qurur. |
| `create` | `draft`, `created_by`, `activate` | Yeni server qeydi yaradır (yalnız test uğurlu olduqdan sonra çağırılır). |
| `update` | `server_id`, `draft`, `updated_by`, `backup_previous` | Konfiqurasiyanı əvəz edir; əvvəlkini (işləkdirsə) backup-a yazır. |
| `set_status` | `server_id`, `status`, `changed_by`, `reason` | Aktivləşdirir/deaktiv edir. |
| `mark_sync_started` | `server_id`, `now` | — |
| `record_success` | `server_id`, `cursor`, `now` | Uğurlu dövr: kursor irəliləyir, xəta sayğacı sıfırlanır. |
| `record_failure` | `server_id`, `message`, `now` | Uğursuz dövr: sayğac artır, status `ERROR` olur. |
| `latest_verified_backup` | `server_id` | — |
| `rollback` | `server_id`, `actor_id` | "Bir kliklə geri qaytar" (bölmə 7) — sonuncu İŞLƏK konfiqurasiya. |

**`PostgresStoreServerMappingRepository`** (baza: —, sətir 648)

> `store_server_mapping` — mağaza ↔ 1C server bağlantısı (bölmə 7).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_all` | — | — |
| `upsert` | `store_id`, `server_id`, `one_c_store_code` | — |
| `delete` | `store_id`, `server_id` | — |

#### `src\infrastructure\erp\sync_worker.py`

Server-üzrə izolyasiya olunmuş sinxronizasiya worker-ləri — Faza 3.10.

**Sabitlər:** `FALLBACK_MAX_PARALLEL_SERVERS` = `fallback_int(SystemLimitKey.ERP_SYNC_MAX_PARALLEL_SERVERS)`, `FALLBACK_MAX_PAGES_PER_RUN` = `fallback_int(SystemLimitKey.ERP_SYNC_MAX_PAGES_PER_RUN)`, `_POOL_HEADROOM_CONNECTIONS` = `2`

**`SyncReport`** (baza: —, sətir 93)

> Bir serverin bir dövrünün nəticəsi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `needs_review` | — | "Şübhəli Uyğunlaşma" növbəsinə düşən sətir sayı (bölmə 6). |

**`SyncCycleReport`** (baza: —, sətir 117)

> Bütün serverlərin bir dövrü.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `failed` | — | — |
| `total_inserted` | — | — |
| `all_ok` | — | — |

**`PointsAwarder`** (baza: Protocol, sətir 138)

> Satışdan xal yazan tərəf — `SalesPointsUseCase` bunu ödəyir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `award_for_sale` | `tenant_id`, `employee_id`, `store_id`, `transaction_id`, `gross_amount`, `confidence` | — |

**`SalesSyncService`** (baza: —, sətir 158)

> BİR serveri sinxronlaşdırır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `sync` | `server`, `now` | — |

**`ErpSyncManager`** (baza: —, sətir 304)

> Bütün sinxronlaşdırıla bilən serverləri PARALEL və İZOLYASİYA ilə işlədir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `run_cycle` | `now`, `force` | Bir sinxronizasiya dövrü. |

#### `src\infrastructure\erp\system_health.py`

System Health Monitor — DB ping, disk istifadəsi, NTP sürüşməsi (bölmə 6).

**Sabitlər:** `FALLBACK_DISK_WARNING_PERCENT` = `fallback_float(SystemLimitKey.HEALTH_DISK_WARNING_PERCENT)`, `FALLBACK_DISK_CRITICAL_PERCENT` = `fallback_float(SystemLimitKey.HEALTH_DISK_CRITICAL_PERCENT)`, `FALLBACK_DB_PING_SLOW_MS` = `fallback_int(SystemLimitKey.HEALTH_DB_PING_SLOW_MS)`, `FALLBACK_MAX_DRIFT_SECONDS` = `fallback_int(SystemLimitKey.NTP_MAX_DRIFT_SECONDS)`, `FALLBACK_MEMORY_WARNING_PERCENT` = `fallback_float(SystemLimitKey.HEALTH_MEMORY_WARNING_PERCENT)`, `FALLBACK_MEMORY_CRITICAL_PERCENT` = `fallback_float(SystemLimitKey.HEALTH_MEMORY_CRITICAL_PERCENT)`

**`HealthLevel`** (baza: str, Enum, sətir 88)

> Göstəricinin vəziyyəti — ekranda rəng bunu izləyir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `needs_attention` | — | — |

**`HealthMetric`** (baza: —, sətir 102)

> Bir göstərici — ekranın bir sətri.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_ok` | — | — |

**`SystemHealthSnapshot`** (baza: —, sətir 117)

> Dörd göstəricinin bir anlıq mənzərəsi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `worst_level` | — | Ekranın başlığındakı ümumi vəziyyət. |
| `problem_count` | — | — |

**Modul funksiyaları:**

- `disk_metric(`path`, `limits`)` — Disk istifadəsi — tətbiqin yazdığı diskə görə.
- `read_memory_usage(—)` — (istifadə faizi, boş GB) və ya ölçülə bilmirsə `None`.
- `memory_metric(`limits`, `reader`)` — Yaddaş (RAM) istifadəsi — `v2backlog.md` Faza 5.2.
- `database_metric(`database`, `limits`)` — DB ping — bağlantı canlıdırmı və nə qədər gecikir.
- `ntp_metric(`drift_seconds`, `max_drift`, `limits`)` — NTP sürüşməsi — bölmə 2-dəki `TIME_DRIFT_DETECTED` həddi ilə eyni.
- `build_snapshot(`database`, `servers`, `drift_seconds`, `max_drift`, `disk_path`, `limits`, `memory_reader`)` — BEŞ göstəricini bir mənzərədə birləşdirir (bölmə 6 + Faza 5.2 RAM).

### Telegram

#### `src\infrastructure\notifications\telegram.py`

Telegram Bot API şlüzü — texniki dəstəyin XARİCİ ucu (CHAT-1 Faza 4-5).

**Sabitlər:** `API_ROOT` = `https://api.telegram.org`, `_REFERENCE_PATTERN` = `re.compile(f'{re.escape(MESSAGE_REF_PREFIX)}(\\d+)')`

**`TelegramApiError`** (baza: RuntimeError, sətir 80)

> Telegram cavabı uğursuzdur.

**`TelegramReply`** (baza: —, sətir 90)

> Telegram-dan gələn, MÜRACİƏTƏ BAĞLANA BİLƏN cavab.

**`TelegramApiClient`** (baza: —, sətir 162)

> Bot API-nin lazım olan ÜÇ metodu — artığı yazılmır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `send_message` | `token`, `chat_id`, `text` | Mesaj göndərir və Telegram-ın mesaj nömrəsini qaytarır. |
| `send_photo` | `token`, `chat_id`, `caption`, `content`, `filename` | Şəkli MƏTNLƏ BİRLİKDƏ göndərir (Faza 4: «şəkil əlavəsi varsa»). |
| `get_updates` | `token`, `offset` | Yeni yenilikləri gətirir. |

**`TelegramSupportGateway`** (baza: —, sətir 286)

> `SupportTelegramGateway` + `TelegramProbe` implementasiyası.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `send_support_message` | `payload` | — |
| `send_test_message` | `settings`, `text` | `[Test Mesajı Göndər]` — `is_active` YOXLANMIR (bax use case). |

**`TelegramReplyPoller`** (baza: —, sətir 349)

> Telegram-dan gələn REPLY-ları oxuyur (Faza 5).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `offset` | — | — |
| `poll` | — | Növbəti cavab paketi. |

**Modul funksiyaları:**

- `format_support_message(`payload`)` — Faza 4 formatı.
- `extract_reference(`text`)` — Mesaj mətnindən `#msg_XXXX` istinadını çıxarır.

### Bildiriş (e-poçt/SMS)

#### `src\infrastructure\notifications\notifier.py`

Bildiriş yazıcısı və e-poçt ehtiyat kanalı (bölmə 7) — Faza 3.12.

**Sabitlər:** `FALLBACK_MAX_BATCH` = `fallback_int(SystemLimitKey.NOTIFY_MAX_BATCH_SIZE)`, `FALLBACK_MAX_ATTEMPTS` = `fallback_int(SystemLimitKey.NOTIFY_MAX_ATTEMPTS)`, `FALLBACK_BACKOFF_MINUTES` = `fallback_int_tuple(SystemLimitKey.NOTIFY_RETRY_BACKOFF_MINUTES)`, `FALLBACK_POLL_SECONDS` = `fallback_float(SystemLimitKey.NOTIFY_POLL_INTERVAL_SECONDS)`

**`NotificationStatusWriteError`** (baza: KompasOSError, sətir 118)

> Bildirişin göndəriş vəziyyəti bazaya yazıla bilmədi.

**`PostgresNotifier`** (baza: —, sətir 131)

> `Notifier` portunun tətbiqi — in-app sətir + kritik hallarda e-poçt.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `notify` | `tenant_id`, `recipient_id`, `category`, `title_az`, `body_az`, `is_critical` | — |
| `deliver_email` | `tenant_id`, `notification_id`, `category`, `title_az`, `body_az`, `attempts` | Bir e-poçt cəhdi. |

**`EmailFallbackDispatcher`** (baza: —, sətir 416)

> Göndərilməmiş kritik bildirişləri arxa fonda təkrarlayır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `dispatch_once` | `tenant_id`, `now` | Bir dövr. |
| `start` | — | — |
| `stop` | `timeout` | — |

### Google Drive

#### `src\infrastructure\storage\connections.py`

Drive bağlantılarının reyestri — Faza 3.9.

**`DriveConnectionStatus`** (baza: str, Enum, sətir 49)

**`NoActiveDriveConnectionError`** (baza: StorageError, sətir 69)

> Tenant-da aktiv Drive bağlantısı yoxdur.

**`DriveConnection`** (baza: —, sətir 79)

> `drive_connections` sətri (refresh token DAXİL DEYİL).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `accepts_uploads` | — | — |
| `quota` | — | — |

**`DriveConnectionRepository`** (baza: —, sətir 111)

> `drive_connections` üzərindəki əməliyyatlar.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_all` | — | — |
| `get` | `connection_id` | — |
| `get_active` | — | — |
| `require_active` | — | — |
| `connect` | `google_account_email`, `refresh_token`, `encryption`, `connected_by`, `now` | Yeni hesabı qoşur və AKTİV edir; köhnəsi ARXİVLƏNİR. |
| `refresh_token_for` | `connection_id`, `encryption` | Şifrəli token-i deşifrə edir. |
| `update_quota` | `connection_id`, `quota`, `now`, `mark_exceeded` | — |
| `mark_revoked` | `connection_id`, `now` | Razılıq geri alınıb — bağlantını `REVOKED` edir. |
| `mark_quota_warning_sent` | `connection_id`, `now` | — |
| `set_root_folder` | `connection_id`, `folder_id` | — |
| `record_error` | `connection_id`, `message` | — |

**`DriveProviderFactory`** (baza: —, sətir 360)

> Bağlantı → hazır `GoogleDriveStorageProvider`.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `for_connection` | `connection_id` | — |
| `active` | — | — |
| `invalidate` | `connection_id` | — |

#### `src\infrastructure\storage\drive_api.py`

Google Drive API v3 üçün minimal klient — Faza 3.9.

**Sabitlər:** `TOKEN_ENDPOINT` = `https://oauth2.googleapis.com/token`, `DRIVE_API` = `https://www.googleapis.com/drive/v3`, `DRIVE_UPLOAD_API` = `https://www.googleapis.com/upload/drive/v3`, `FOLDER_MIME` = `application/vnd.google-apps.folder`, `FALLBACK_TOKEN_REFRESH_MARGIN_SECONDS` = `fallback_int(SystemLimitKey.DRIVE_TOKEN_REFRESH_MARGIN_SECONDS)`, `FALLBACK_TIMEOUT_SECONDS` = `fallback_float(SystemLimitKey.DRIVE_REQUEST_TIMEOUT_SECONDS)`, `RETRY_STATUS` = `frozenset({429, 500, 502, 503, 504})`, `FALLBACK_MAX_RETRIES` = `fallback_int(SystemLimitKey.DRIVE_MAX_RETRIES)`, `HTTP_UNAUTHORIZED` = `401`, `HTTP_NOT_FOUND` = `404`, `OAUTH_REVOKED_ERROR_CODE` = `invalid_grant`

**`DriveApiError`** (baza: StorageError, sətir 72)

> Drive API çağırışı uğursuz oldu.

**`DriveQuotaExceededError`** (baza: DriveApiError, sətir 76)

> Hesabda yer qalmayıb.

**`DriveConsentRevokedError`** (baza: DriveApiError, sətir 82)

> İstifadəçi Google-da razılığı GERİ ALIB — refresh token artıq işləmir.

**`OAuthClient`** (baza: —, sətir 106)

> Google Cloud layihəsinin OAuth klient məlumatları.

**`DriveApiClient`** (baza: —, sətir 118)

> Bir Drive hesabı üçün nazik REST örtüyü.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `close` | — | — |
| `find_folder` | `name`, `parent_id` | Ada görə qovluq axtarır. |
| `create_folder` | `name`, `parent_id` | — |
| `ensure_folder` | `name`, `parent_id` | Varsa tapır, yoxdursa yaradır. |
| `upload_file` | `filename`, `content`, `parent_id`, `mime_type` | Multipart yükləmə. |
| `download_file` | `file_id` | — |
| `delete_file` | `file_id` | — |
| `quota` | — | — |
| `account_email` | — | — |

#### `src\infrastructure\storage\folder_resolver.py`

Mağaza/ay qovluqlarının həlli və lazy yaradılması — Faza 3.9.

**`DriveFolderCache`** (baza: Protocol, sətir 60)

> `drive_folder_cache` cədvəlinin portu.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `get` | `connection_id`, `store_id`, `period` | — |
| `put` | `connection_id`, `store_id`, `period`, `folder_id` | — |

**`InMemoryDriveFolderCache`** (baza: —, sətir 68)

> Testlər və tək-maşınlı işləmə üçün.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `get` | `connection_id`, `store_id`, `period` | — |
| `put` | `connection_id`, `store_id`, `period`, `folder_id` | — |

**`PostgresDriveFolderCache`** (baza: —, sətir 84)

> `drive_folder_cache` cədvəli üzərində keş.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `get` | `connection_id`, `store_id`, `period` | — |
| `put` | `connection_id`, `store_id`, `period`, `folder_id` | — |

**`FolderResolver`** (baza: —, sətir 118)

> `KompasOS/{Mağaza}/{İl-Ay}/` qovluğunu tapır və ya yaradır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `root_folder_id` | — | Kök qovluğun ID-si — `drive_connections`-a geri yazmaq üçün. |
| `resolve` | `store_id`, `store_name`, `moment` | — |
| `prewarm` | `stores`, `moment` | Ayın qovluqlarını əvvəlcədən yaradır (İSTƏYƏ BAĞLI optimallaşdırma). |

**Modul funksiyaları:**

- `year_month(`moment`)` — `datetime` → `'YYYY-MM'` (DB-dəki `chk_folder_year_month` ilə eyni format).
- `sanitize_folder_name(`name`)` — Drive qovluq adı üçün təhlükəsiz ad.

#### `src\infrastructure\storage\google_drive.py`

`EvidenceStorageProvider`-in Google Drive implementasiyası — Faza 3.9.

**Sabitlər:** `FALLBACK_JPEG_QUALITY` = `fallback_int(SystemLimitKey.EVIDENCE_JPEG_QUALITY)`, `FINE_OWNER_TYPE` = `FINE`, `EMPLOYEE_DOCUMENT_OWNER_TYPE` = `EMPLOYEE_DOCUMENT`, `FIELD_REPORT_OWNER_TYPE` = `FIELD_REPORT`, `SUPPORT_MESSAGE_OWNER_TYPE` = `SUPPORT_MESSAGE`, `FINE_APPEAL_OWNER_TYPE` = `FINE_APPEAL`, `PDF_EXTENSION` = `.pdf`, `PDF_MIME_TYPE` = `application/pdf`, `IMAGE_EXTENSIONS` = `frozenset({'.jpg', '.jpeg', '.png', '.webp'})`, `DOCUMENT_EXTENSIONS` = `IMAGE_EXTENSIONS | {PDF_EXTENSION}`, `ALLOWED_EXTENSIONS` = `IMAGE_EXTENSIONS`, `_ALLOWED_BY_OWNER` = `{FINE_OWNER_TYPE: IMAGE_EXTENSIONS, SUPPORT_MESSAGE_OWNER_TYPE: IMAGE_EXTENSIONS, EMPLOYEE_DOCUMENT_OWNER_TYPE: DOCUMENT_EXTENSIONS, FIELD_REPORT_OWNER_TYPE: IMAGE_EXTENSIONS, FINE_APPEAL_OWNER_TYPE: DOCUMENT_EXTENSIONS}`

**`EvidenceValidationError`** (baza: StorageError, sətir 198)

> Fayl sübut şəkli ola bilməz — TƏKRAR CƏHD nəticəni dəyişməz.

**`StoreNameResolver`** (baza: —, sətir 320)

> `store_id → mağaza adı` — qovluq adı üçün.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `register` | `store_id`, `name` | — |
| `name_for` | `store_id` | — |

**`GoogleDriveStorageProvider`** (baza: —, sətir 337)

> Cərimə sübut şəkilləri üçün Drive saxlanması.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `upload` | `file_bytes`, `filename`, `store_id`, `taken_at`, `owner_type` | Args: owner_type: `UploadOwnerType.value` — icazəli formatı seçir (SEC-018). |
| `get_image_bytes` | `reference`, `size` | — |
| `delete` | `reference` | — |
| `quota` | — | — |

**Modul funksiyaları:**

- `allowed_extensions_for(`owner_type`)` — Sahib tipinin icazəli uzantıları — naməlum tip üçün ƏN DAR dəst.
- `is_pdf_upload(`filename`)` — Fayl PDF kimi yüklənirmi — kiçiltmə/MIME qərarı buna baxır.
- `validate_evidence_payload(`file_bytes`, `filename`, `max_bytes`, `owner_type`)` — Yükün ölçü/uzantı/imza yoxlaması — qayda BİR yerdədir.

#### `src\infrastructure\storage\image_cache.py`

Sübut şəkilləri üçün lokal fayl-keşi — Faza 3.9.

**Sabitlər:** `FALLBACK_TTL_SECONDS` = `fallback_int(SystemLimitKey.IMAGE_CACHE_TTL_SECONDS)`, `FALLBACK_MAX_BYTES` = `fallback_int(SystemLimitKey.IMAGE_CACHE_MAX_BYTES)`

**`CacheStats`** (baza: —, sətir 58)

**`ImageCache`** (baza: —, sətir 65)

> Sadə, thread-safe LRU fayl-keşi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `get` | `reference`, `size` | — |
| `put` | `reference`, `size`, `data` | — |
| `invalidate` | `reference` | — |
| `clear` | — | — |
| `stats` | — | — |

**Modul funksiyaları:**

- `default_cache_dir(—)` — `%APPDATA%/KompasOS/image_cache/` (Windows) və ya XDG ekvivalenti.

#### `src\infrastructure\storage\oauth_flow.py`

Google Drive razılıq (OAuth consent) axını — masaüstü tətbiq naxışı.

**Sabitlər:** `AUTH_ENDPOINT` = `https://accounts.google.com/o/oauth2/v2/auth`, `SCOPES` = `['https://www.googleapis.com/auth/drive.file', 'https://www.googleapis.com/auth/userinfo.email']`, `POLL_TIMEOUT_SECONDS` = `0.05`, `FLOW_TIMEOUT_SECONDS` = `fallback_float(SystemLimitKey.DRIVE_OAUTH_FLOW_TIMEOUT_SECONDS)`, `_HTML_OK` = `<html><head><meta charset='utf-8'><title>KompasOS</title></head><body style='font-family:sans-serif;text-align:center;padding-top:80px'><h2>Hesab qoşuldu</h2><p>Bu səhifəni bağlaya və KompasOS-a qayıda bilərsiniz.</p></body></html>`, `_HTML_FAIL` = `<html><head><meta charset='utf-8'><title>KompasOS</title></head><body style='font-family:sans-serif;text-align:center;padding-top:80px'><h2>Bağlantı tamamlanmadı</h2><p>KompasOS-a qayıdıb yenidən cəhd edin.</p></body></html>`

**`OAuthFlowError`** (baza: StorageError, sətir 115)

> Razılıq axını tamamlanmadı.

**`DriveCredentials`** (baza: —, sətir 122)

> Razılığın nəticəsi — bağlantı sətrini yaratmaq üçün lazım olan hər şey.

**`_CallbackHandler`** (baza: BaseHTTPRequestHandler, sətir 129)

> Yalnız `/` üzərindəki GET-i qəbul edir və nəticəni serverə yazır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `do_GET` | — | — |
| `log_message` | `format` | Standart stderr jurnalını söndürür — bizim öz jurnalımız var. |

**`_CallbackServer`** (baza: HTTPServer, sətir 156)

> Tək sorğuluq lokal server + axının vəziyyəti.

**`AuthorizationRequest`** (baza: —, sətir 165)

> Brauzerdə açılacaq ünvan və onunla bağlı birdəfəlik sirlər.

**`DriveOAuthFlow`** (baza: —, sətir 174)

> Razılıq axınının vəziyyət maşını: `start` → `poll`* → `exchange`.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `start` | — | Lokal serveri qaldırır və razılıq ünvanını qaytarır. |
| `open_browser` | `request` | Sistem brauzerini açır — uğursuzluqda `False`. |
| `poll` | — | Kod gəldisə qaytarır, gəlmədisə `None` (ən çoxu 50 ms gözləyir). |
| `cancel` | — | Serveri bağlayır — port sərbəst buraxılır. |
| `close` | — | — |
| `exchange` | `code` | Kodu `refresh_token`-ə dəyişir və hesabın e-poçtunu oxuyur. |

#### `src\infrastructure\storage\quota_monitor.py`

Drive kvota nəzarəti — Faza 3.9.

**Sabitlər:** `FALLBACK_WARNING_THRESHOLD` = `fallback_float(SystemLimitKey.DRIVE_QUOTA_WARNING_RATIO)`, `FALLBACK_WARNING_COOLDOWN_DAYS` = `fallback_int(SystemLimitKey.DRIVE_QUOTA_WARNING_COOLDOWN_DAYS)`

**`QuotaCheckResult`** (baza: —, sətir 66)

**`DriveQuotaMonitor`** (baza: —, sətir 76)

> Aktiv bağlantının kvotasını yoxlayır və lazım olduqda xəbərdarlıq edir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `check` | `now` | — |

**Modul funksiyaları:**

- `status_label(`status`)` — UI üçün Azərbaycanca etiket (bölmə 9: yeganə interfeys dili).

#### `src\infrastructure\storage\upload_queue.py`

Sübut şəkillərinin asinxron yüklənmə növbəsi — Faza 3.9.

**Sabitlər:** `_TABLE_SQL` = `
CREATE TABLE IF NOT EXISTS evidence_uploads (
    id              TEXT PRIMARY KEY,
    seq             INTEGER NOT NULL,
    tenant_id       TEXT NOT NULL,
    fine_id         TEXT NOT NULL,
    store_id        TEXT NOT NULL,
    filename        TEXT NOT NULL,
    spool_path      TEXT NOT NULL,
    taken_at        TEXT NOT NULL,
    status          TEXT NOT NULL DEFAULT 'PENDING'
                        CHECK (status IN ('PENDING', 'PROCESSING', 'UPLOADED',
                                          'FAILED', 'REJECTED')),
    attempts        INTEGER NOT NULL DEFAULT 0,
    last_error      TEXT,
    queued_at       TEXT NOT NULL,
    next_attempt_at TEXT NOT NULL,
    uploaded_at     TEXT,
    drive_file_id   TEXT,
    connection_id   TEXT,
    -- `owner_type`/`owner_id` (#17, Faza 7) — `fine_id`-in ÜMUMİLƏŞDİRİLMİŞ
    -- davamı. CHECK QƏSDƏN YOXDUR (bax modul başlığı): validasiya `enqueue()`-
    -- dəki `UploadOwnerType` enum-undadır, köhnə fayl köçürməsi isə YALNIZ
    -- sadə `ALTER TABLE ADD COLUMN`-la işləməlidir (bax `_ensure_owner_columns`).
    owner_type      TEXT,
    owner_id        TEXT
);
`, `_INDEX_SQL` = `
CREATE INDEX IF NOT EXISTS idx_evidence_ready
    ON evidence_uploads (status, next_attempt_at, seq);
-- SAAS-6: `_next_seq()` hər `enqueue()`-da `MAX(seq)`-i hesablayır. Kompozit
-- indeks (yuxarıdakı) bunun üçün İŞLƏMİR — onun BİRİNCİ sütunu `status`-dur,
-- yəni `MAX(seq)` tam cədvəl taraması tələb edirdi və növbə böyüdükcə HƏR
-- şəkil əlavəsi yavaşlayırdı. Ayrıca `seq` indeksi ilə SQLite indeksin son
-- yarpağını oxuyur (sabit vaxt). Sətir purge ilə azalsa da indeks qalır —
-- ona görə düzəliş retention-dan ASILI DEYİL.
CREATE INDEX IF NOT EXISTS idx_evidence_seq
    ON evidence_uploads (seq);
`, `_SCHEMA` = `_TABLE_SQL + _INDEX_SQL`, `_COLUMNS` = `id, seq, tenant_id, fine_id, store_id, filename, spool_path, taken_at, status, attempts, last_error, queued_at, next_attempt_at, uploaded_at, drive_file_id, connection_id`, `FALLBACK_CLAIM_STALE_AFTER_SECONDS` = `fallback_int(SystemLimitKey.UPLOAD_CLAIM_STALE_AFTER_SECONDS)`

**`UploadStatus`** (baza: str, Enum, sətir 234)

**`UploadOwnerType`** (baza: str, Enum, sətir 248)

> Növbə elementinin hansı domen sətrinə aid olduğu (bax modul başlığı).

**`PendingUpload`** (baza: —, sətir 295)

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `read_bytes` | — | Spool faylının XAM baytı — şifrələnibsə HƏLƏ ŞİFRƏLİDİR. |

**`UploadRunReport`** (baza: —, sətir 338)

**`EvidenceUploadQueue`** (baza: —, sətir 357)

> Yüklənməni gözləyən şəkillərin SQLite indeksi + disk spool-u.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `set_max_upload_bytes` | `value` | Ölçü həddini yeniləyir — Root paneldəki dəyişiklikdən sonra. |
| `close` | — | — |
| `enqueue` | `tenant_id`, `owner_type`, `owner_id`, `store_id`, `filename`, `content`, `taken_at`, `now` | Args: owner_type: Sətrin aid olduğu domen cədvəli (bax `UploadOwnerType`). |
| `pending` | `now`, `limit` | — |
| `claim_pending` | `now`, `limit` | `pending()`-in ATOMİK variantı — seçilən element `PROCESSING` olur. |
| `release` | `entry_ids`, `now` | Claim-i geri qaytarır — element DƏRHAL yenidən `PENDING` olur. |
| `get` | `entry_id` | — |
| `read_plaintext` | `item` | `item.read_bytes()`-in DEŞİFRƏ-BİLƏN variantı (SEC-4). |
| `counts` | — | — |
| `mark_uploaded` | `entry_id`, `reference`, `now`, `delete_spool` | — |
| `mark_link_pending` | `entry_id`, `error`, `now` | Fayl Drive-dadır, LAKİN sahib sətrinə istinad YAZILA BİLMƏDİ. |
| `mark_link_written` | `entry_id` | Bağlantı yazısı UĞURLA tamamlandı — bayraq düşür. |
| `claim_pending_links` | `now`, `limit` | Bağlantı yazısı gözləyən (fayl artıq Drive-da olan) elementlər. |
| `mark_failed` | `entry_id`, `error`, `now` | — |
| `mark_rejected` | `entry_id`, `error`, `now` | Elementi DAİMİ olaraq növbədən çıxarır — təkrar cəhd edilmir. |
| `requeue_rejected` | `entry_id`, `now` | Rədd edilmiş elementi yenidən növbəyə salır. |
| `purge_uploaded` | `older_than` | Tamamlanmış (`UPLOADED`) sətirləri silir. |

**`_Tx`** (baza: —, sətir 1318)

**`EvidenceUploadWorker`** (baza: —, sətir 1354)

> Növbəni boşaldan işçi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `run_once` | `now` | — |

### Vaxt (NTP / server)

#### `src\infrastructure\timekeeping\clock.py`

Vaxt mənbəyi (`Clock` portunun implementasiyası) — Faza 3.4.

**Sabitlər:** `BAKU_UTC_OFFSET` = `timedelta(hours=4)`

**`SystemClock`** (baza: —, sətir 27)

> OS saatı.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `now` | — | — |

**`NtpCorrectedClock`** (baza: —, sətir 34)

> OS saatı + NTP ilə ölçülmüş sürüşmə düzəlişi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `now` | — | — |

**Modul funksiyaları:**

- `to_baku(`moment`)` — UTC → Bakı yerli vaxtı (yalnız GÖSTƏRMƏK üçün).

#### `src\infrastructure\timekeeping\ntp.py`

SNTP klienti və saat-sürüşməsi nəzarətçisi (spesifikasiya bölmə 2) — Faza 3.4.

**Sabitlər:** `NTP_UNIX_DELTA` = `2208988800`, `NTP_PACKET_SIZE` = `48`, `NTP_CLIENT_HEADER` = `35`, `NTP_PORT` = `123`, `NTP_SERVER_MODE` = `4`, `MIN_STRATUM` = `1`, `MAX_STRATUM` = `15`, `FRACTION_DIVISOR` = `4294967296.0`, `ORIGINATE_TOLERANCE_SECONDS` = `0.001`, `DEFAULT_SERVERS` = `['pool.ntp.org', 'time.windows.com', 'time.google.com']`, `FALLBACK_MAX_DRIFT_SECONDS` = `fallback_float(SystemLimitKey.NTP_MAX_DRIFT_SECONDS)`, `FALLBACK_POLL_INTERVAL_SECONDS` = `fallback_float(SystemLimitKey.NTP_POLL_INTERVAL_SECONDS)`

**`NtpError`** (baza: Exception, sətir 104)

> SNTP sorğusu uğursuz oldu (daxili — istifadəçiyə çıxarılmır).

**`NtpSample`** (baza: —, sətir 109)

> Bir uğurlu SNTP ölçməsi.

**`SntpClient`** (baza: —, sətir 123)

> Asılılıqsız SNTP (RFC 4330) klienti.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `query` | `server`, `port` | Bir serverdən ölçmə alır. |

**`NtpDriftChecker`** (baza: —, sətir 210)

> `NtpVerifier` portunun implementasiyası + arxa fon yoxlaması.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `verified_now` | — | Düzəlişli indiki an və onun NTP ilə təsdiqlənib-təsdiqlənmədiyi. |
| `drift_seconds` | — | Ölçülmüş sürüşmə; heç ölçülməyibsə `None`. |
| `offset_seconds` | — | `NtpCorrectedClock` üçün — yalnız TƏZƏ ölçmənin düzəlişi. |
| `poll` | — | Serverləri sırayla yoxlayır; ilk uğurlu cavabı qəbul edir. |
| `set_max_drift_seconds` | `value` | Həddi `system_limits`-dən (NTP_MAX_DRIFT_SECONDS) yeniləyir. |
| `status` | — | System Health Monitor sətri (bölmə 6). |
| `start` | — | Periodik yoxlamanı başladır (daemon sap — bağlanmanı gecikdirmir). |
| `stop` | `timeout` | — |

#### `src\infrastructure\timekeeping\server_time.py`

Server-lövbərli vaxt — `Clock` portunun manipulyasiyaya davamlı mənbəyi (TIME-1).

**Sabitlər:** `SERVER_TIME_SQL` = `SELECT clock_timestamp()`, `FALLBACK_SYNC_INTERVAL_SECONDS` = `fallback_float(SystemLimitKey.SERVER_TIME_SYNC_INTERVAL_SECONDS)`, `FALLBACK_MAX_OFFLINE_TRUST_SECONDS` = `fallback_float(SystemLimitKey.SERVER_TIME_MAX_OFFLINE_TRUST_SECONDS)`, `FALLBACK_MANIPULATION_THRESHOLD_SECONDS` = `fallback_float(SystemLimitKey.LOCAL_CLOCK_MANIPULATION_THRESHOLD_SECONDS)`, `FRESHNESS_INTERVAL_MULTIPLIER` = `2.0`

**`ServerTimeProbe`** (baza: Protocol, sətir 102)

> Serverdən bir vaxt oxuyan mənbə.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `read_server_time` | — | Serverin cari vaxtı (tz-aware). |

**`ServerAnchor`** (baza: —, sətir 116)

> Bir uğurlu server oxuması — sonrakı bütün vaxt bundan törəyir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `extrapolate` | `monotonic_now` | Lövbərdən bu ana qədər keçən monotonic müddəti əlavə edir. |
| `age_seconds` | `monotonic_now` | — |

**`PostgresServerTimeProbe`** (baza: —, sətir 137)

> `ServerTimeProbe`-un Postgres implementasiyası.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `read_server_time` | — | — |

**`ServerTimeService`** (baza: —, sətir 175)

> Server lövbərini saxlayan və `Clock` portunu təmin edən servis.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `now` | — | Cari UTC vaxtı — lövbər varsa ondan, yoxsa fallback saatdan. |
| `status` | — | Vaxtın hazırkı etibarlılıq səviyyəsi (qeydlə birlikdə yazılır). |
| `health` | — | System Health Monitor sətri (bölmə 6) — `ntp.py::status` ilə eyni naxış. |
| `sync` | — | Serverdən bir vaxt oxuyur və lövbəri yeniləyir. |
| `start` | — | İlk sinxronizasiyanı edir və periodik yeniləməni başladır. |
| `stop` | `timeout` | — |

### Lisenziya / vendor

#### `src\infrastructure\licensing\break_glass_reporter.py`

Fövqəladə girişin mərkəzi vendor bazasına bildirilməsi — Faza 5.4.

**Sabitlər:** `_INSERT` = `
    INSERT INTO vendor.break_glass_events
        (tenant_id, grant_id, requested_by, approved_by, status, reason,
         requested_at, expires_at)
    VALUES (%s, %s, %s, %s, %s, %s, %s, %s)
    ON CONFLICT (grant_id) DO NOTHING
`

**`VendorGatewayBreakGlassReporter`** (baza: —, sətir 66)

> `vendor.break_glass_events`-ə APPEND-ONLY yazı.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `report` | `grant` | Qaytarır: sətir mərkəzi bazaya çatdımı. |

#### `src\infrastructure\licensing\client.py`

Lisenziya klienti — dövri yoxlama və məhdud-rejim vəziyyəti (bölmə 8).

**`LicenseClient`** (baza: —, sətir 60)

> Dövri yoxlama + cari məhdud-rejim vəziyyəti.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `current_state` | — | Cari məhdudiyyətlər — şəbəkə sorğusu YOXDUR, dərhal qayıdır. |
| `payment_banner` | — | Müddət xəbərdarlığı mətni; xəbərdarlıq lazım deyilsə boş sətir. |
| `snapshot` | — | — |
| `status` | — | System Health Monitor sətri (bölmə 6). |
| `check_in` | — | Bir yoxlama dövrü. |
| `report_crash` | `report` | Crash hesabatını göndərir. |
| `start` | — | — |
| `stop` | `timeout` | — |

#### `src\infrastructure\licensing\developer_directory.py`

Developer Panelinin məlumat qatı — `service_role` tərəfi (bölmə 8).

**Sabitlər:** `SERVICE_ROLE_ENV` = `KOMPASOS_SUPABASE_SERVICE_ROLE_KEY`, `DEVELOPER_MODE_ENV` = `KOMPASOS_DEVELOPER_MODE`, `FALLBACK_STALE_CHECK_IN_DAYS` = `fallback_int(SystemLimitKey.DEVELOPER_DIRECTORY_STALE_DAYS)`, `_LIST_SQL` = `
    SELECT t.tenant_id,
           t.tenant_name,
           t.status,
           t.expires_at,
           t.last_payment_date,
           t.next_payment_date,
           t.company_contact_email,
           t.company_contact_phone,
           t.app_version,
           t.service_tier,
           GREATEST(t.last_check_in_at, c.last_seen) AS last_check_in_at
      FROM license_tenants t
      LEFT JOIN (
            SELECT tenant_id, max(checked_in_at) AS last_seen
              FROM tenant_check_ins
             GROUP BY tenant_id
      ) c ON c.tenant_id = t.tenant_id
     ORDER BY t.tenant_name
`

**`DeveloperModeRequiredError`** (baza: KompasOSError, sətir 112)

> Developer Paneli konfiqurasiya edilmədən açılmağa çalışıldı.

**`TenantNotFoundError`** (baza: KompasOSError, sətir 120)

> Panel cədvəlində olmayan tenant üzərində əməliyyat cəhdi.

**`TenantRow`** (baza: —, sətir 127)

> Panel cədvəlinin bir sətri.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `days_left` | `now` | Qalan gün; müddət yoxdursa `None`, keçibsə mənfi. |
| `badge_az` | `now` | Status-nişanının mətni — panel cədvəlində göstərilir. |
| `is_expired` | `now` | — |
| `needs_attention` | `now`, `warn_days`, `limits` | Sətir vurğulanmalıdırmı (bitib, bitir, və ya uzun müddət səssiz). |

**`TenantTelemetry`** (baza: —, sətir 191)

> Bir tenant-ın aqreqasiya edilmiş texniki mənzərəsi (bölmə 8).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `needs_attention` | — | Panelin sətri vurğulasınmı. |
| `summary_az` | — | — |

**`ExtensionResult`** (baza: —, sətir 225)

> "[1 Ay Uzat]" əməliyyatının nəticəsi — təsdiq modalından sonra göstərilir.

**`DeveloperTenantDirectory`** (baza: —, sətir 235)

> Bütün tenant-ların siyahısı və `expires_at` idarəsi.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `list_tenants` | `search` | Bütün tenant-lar (istəyə görə ad/e-poçt üzrə süzgəc). |
| `get` | `tenant_id` | — |
| `extend_one_month` | `tenant_id`, `now` | `expires_at`-i 30 gün uzadır və statusu `AKTIV`-ə qaytarır. |
| `set_status` | `tenant_id`, `status`, `reason`, `now` | Tək `[Aktivləşdir / Deaktiv Et]` toggle-düyməsi (bölmə 8). |
| `set_forced_version` | `tenant_id`, `version`, `now` | Bu tenant üçün məcburi yenilənmə versiyası (bölmə 8). |
| `crash_records` | `days`, `limit` | Anonimləşdirilmiş çökmə hesabatları (bölmə 8). |
| `support_tickets` | `limit` | Bütün tenant-ların dəstək müraciətləri (bölmə 8). |
| `audit_trail` | `tenant_id`, `limit` | Tenant üzrə lisenziya əməliyyatları tarixçəsi. |
| `active_admin_count` | `tenant_id` | Tenant-da qalan AKTİV admin-tier hesabların sayı (bölmə 2). |
| `telemetry` | `days` | Tenant-üzrə AQREQASİYA edilmiş texniki göstəricilər (bölmə 8). |

**Modul funksiyaları:**

- `developer_mode_enabled(—)` — Developer rejimi konfiqurasiya edilibmi.

#### `src\infrastructure\licensing\gateway.py`

Lisenziya sətrinin Supabase-dən oxunması (müştəri tərəfi) — Faza 3.11.

**Sabitlər:** `_SELECT_OWN_ROW` = `
    SELECT tenant_id, tenant_name, status, expires_at,
           last_payment_date, next_payment_date,
           grace_period_days, offline_grace_days, deactivation_reason
      FROM license_tenants
     WHERE tenant_id = %s
`

**`SupabaseLicenseGateway`** (baza: —, sətir 57)

> `LicenseGateway` portunun tətbiqi — `license_tenants`-dən ÖZ sətri.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `check_in` | `request` | Sətri oxuyur və telemetriyanı qeyd edir. |
| `report_crash` | `report` | Anonim crash hesabatını `crash_reports`-a yazır (bölmə 8). |

#### `src\infrastructure\licensing\state_store.py`

Lisenziya vəziyyətinin yerli, şifrələnmiş keşi — Faza 3.11.

**Sabitlər:** `STATE_FILE_NAME` = `license_state.bin`, `STATE_VERSION` = `1`

**`EncryptedLicenseStateStore`** (baza: —, sətir 83)

> `LicenseStateStore` portunun tətbiqi — şifrələnmiş tək fayl.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `load` | — | — |
| `save` | `snapshot` | — |
| `first_run_at` | — | — |
| `clock_high_water` | — | İndiyədək görülmüş ən böyük an. |
| `clock_rollback_detected` | `now` | Saat əvvəl görülmüş ən yüksək andan geriyə çəkilibmi. |
| `path` | — | — |

**Modul funksiyaları:**

- `default_state_dir(—)` — Vəziyyət faylının qovluğu (`%APPDATA%\KompasOS` və ya XDG qarşılığı).

#### `src\infrastructure\licensing\vendor_maintenance.py`

Vendor tərəfi baxım əməliyyatları — `v2backlog.md` Faza 9.

**Sabitlər:** `ADMIN_URL_ENV` = `DATABASE_ADMIN_URL`, `_DISCOVERY_SQL` = `
SELECT table_schema, table_name
  FROM information_schema.columns
 WHERE column_name = 'tenant_id'
   AND table_schema NOT IN ('pg_catalog', 'information_schema')
 ORDER BY table_schema, table_name
`, `MIN_TARGET_REASON_LENGTH` = `5`

**`VendorMaintenanceError`** (baza: KompasOSError, sətir 69)

> Vendor baxım əməliyyatı icra edilə bilmədi.

**Modul funksiyaları:**

- `open_admin_connection(—)` — Admin DSN üzərindən TƏK bağlantı — ixrac/tier yazılarının qapısı.
- `discover_tenant_tables(`conn`)` — `tenant_id` sütunlu BÜTÜN cədvəllər — ixracın əhatəsi dinamikdir.
- `export_tenant_json(`conn`, `tenant_id`)` — Bir tenant-ın TAM datası — hər cədvəl ayrıca açar altında.
- `dumps_export(`document`, `indent`)` — İxrac sənədinin fayla yazıla bilən mətni — tip çevirmələri ilə.
- `set_service_tier(`conn`, `tenant_id`, `tier`)` — `license_tenants.service_tier`-i yeniləyir; sətir yoxdursa `False`.
- `apply_tier_toggle_defaults(`conn`, `tenant_id`, `tier`)` — Tier-in Feature Toggle defolt-dəstini YAZIR (spesifikasiya Faza 9.2).
- `find_version_id(`conn`, `version_number`, `channel`)` — Versiya nömrəsini `app_versions.id`-yə çevirir; yoxdursa `None`.
- `set_version_target(`conn`, `tenant_id`, `version_id`, `reason`, `set_by`)` — Kirayəçinin hədəf buraxılışını yazır — canary VƏ rollback EYNİ yol.
- `clear_version_target(`conn`, `tenant_id`)` — Hədəfi silir — tenant yenidən ÖZ KANALININ axınına qayıdır.

### Auto-update

#### `src\infrastructure\updates\catalog.py`

Buraxılış kataloqu və paket yükləməsi (Supabase) — Faza 3.13.

**Sabitlər:** `SUPABASE_URL_ENV` = `KOMPASOS_SUPABASE_URL`, `SUPABASE_ANON_KEY_ENV` = `KOMPASOS_SUPABASE_ANON_KEY`, `UPDATE_BUCKET_ENV` = `KOMPASOS_UPDATE_BUCKET`, `DEFAULT_BUCKET` = `app-updates`, `FALLBACK_DOWNLOAD_TIMEOUT_SECONDS` = `fallback_float(SystemLimitKey.UPDATE_DOWNLOAD_TIMEOUT_SECONDS)`, `DOWNLOAD_CHUNK` = `256 * 1024`, `FALLBACK_SIGNED_URL_TTL_SECONDS` = `fallback_int(SystemLimitKey.UPDATE_SIGNED_URL_TTL_SECONDS)`, `FALLBACK_CATALOG_FETCH_LIMIT` = `fallback_int(SystemLimitKey.UPDATE_CATALOG_FETCH_LIMIT)`, `_LATEST_SQL` = `
    SELECT version_number, channel, storage_path, sha256_hash, size_bytes,
           is_mandatory, mandatory_below, release_notes, release_date, published_at
      FROM app_versions
     WHERE channel = %s AND published_at IS NOT NULL
     ORDER BY published_at DESC
     LIMIT %s
`, `_TARGET_SQL` = `
    SELECT av.version_number, av.channel, av.storage_path, av.sha256_hash,
           av.size_bytes, av.is_mandatory, av.mandatory_below,
           av.release_notes, av.release_date, av.published_at
      FROM app_version_tenant_targets t
      JOIN app_versions av ON av.id = t.target_version_id
     WHERE t.tenant_id = %s
`, `_LATEST_SQL_LEGACY` = `
    SELECT version, channel, storage_path, sha256, size_bytes,
           mandatory_below, release_notes_az, published_at
      FROM app_releases
     WHERE channel = %s AND published_at IS NOT NULL
     ORDER BY published_at DESC
     LIMIT %s
`

**`SupabaseReleaseCatalog`** (baza: —, sətir 133)

> `app_versions` cədvəlini oxuyur və paketi Storage-dan yükləyir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `latest` | `tenant_id`, `channel` | Kanalın ən yeni ETİBARLI buraxılışı — HƏDƏF VARSASA O ÜSTÜNDƏDİR. |
| `forced_version` | `tenant_id` | Bu tenant üçün Developer Panelindən təyin edilmiş məcburi versiya. |
| `is_download_configured` | — | — |
| `download` | `release`, `destination` | Paketi Storage-dan `destination`-a yükləyir (axınla). |

#### `src\infrastructure\updates\client.py`

Avtomatik yenilənmə klienti: yoxla → yüklə → doğrula → tətbiq et — Faza 3.13.

**Sabitlər:** `STAGING_DIR_NAME` = `updates`, `PREVIOUS_DIR_NAME` = `previous`, `SILENT_ARGS` = `['/SILENT', '/NORESTART']`

**`PreparedUpdate`** (baza: —, sətir 83)

> Doğrulanmış, tətbiqə hazır paket.

**`AutoUpdateClient`** (baza: —, sətir 99)

> Arxa fon yoxlaması + hazırlıq + tətbiq + geri qaytarma.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `current_version` | — | — |
| `prepared` | — | Tətbiqə hazır paket (varsa) — UI "Yenilə və yenidən başlat" göstərir. |
| `should_restrict_features` | — | UI əsas funksiyaları məhdudlaşdırmalıdırmı (bax modul başlığı). |
| `status` | — | System Health Monitor sətri (bölmə 6). |
| `check` | — | Kataloqu oxuyur və qərar verir. |
| `prepare` | `decision` | Paketi yükləyir və DOĞRULAYIR. |
| `apply` | `prepared` | Quraşdırıcını səssiz rejimdə işə salır. |
| `rollback` | — | Əvvəlki versiyanın quraşdırıcısını yenidən icra edir. |
| `rollback_package` | — | Saxlanmış əvvəlki quraşdırıcı (varsa). |
| `run_once` | — | Bir dövr: yoxla → (lazımdırsa) hazırla. |
| `start` | — | — |
| `stop` | `timeout` | — |

#### `src\infrastructure\updates\publisher.py`

Buraxılışın yayımlanması — Developer Panelinin `service_role` tərəfi.

**Sabitlər:** `SERVICE_ROLE_ENV` = `KOMPASOS_SUPABASE_SERVICE_ROLE_KEY`, `FALLBACK_UPLOAD_TIMEOUT_SECONDS` = `fallback_float(SystemLimitKey.UPDATE_UPLOAD_TIMEOUT_SECONDS)`, `PACKAGE_CONTENT_TYPE` = `application/octet-stream`, `_INSERT_SQL` = `
    INSERT INTO app_versions
        (version_number, channel, storage_path, sha256_hash, size_bytes,
         is_mandatory, release_notes, release_date, published_at)
    VALUES (%s, %s, %s, %s, %s, %s, %s, %s, %s)
`, `_EXISTS_SQL` = `
    SELECT 1 FROM app_versions WHERE version_number = %s AND channel = %s
`

**`PublishError`** (baza: UpdateError, sətir 103)

> Yayım tamamlanmadı.

**`VersionAlreadyPublishedError`** (baza: PublishError, sətir 109)

> Bu versiya kataloqda artıq var.

**`PackageInspection`** (baza: —, sətir 119)

> Yayımdan ƏVVƏL hesablanan faktlar — təsdiq modalında göstərilir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `size_mb` | — | — |

**`PublishResult`** (baza: —, sətir 136)

> Yayımın nəticəsi — paneldə "yayımlandı" mesajının mənbəyi.

**`ReleasePublisher`** (baza: —, sətir 148)

> Quraşdırıcını `app-updates` bucket-inə yükləyir və kataloqa yazır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `inspect` | `package` | Faylı oxuyur: ölçü, SHA-256 və (mümkünsə) Authenticode imzası. |
| `publish` | `package`, `version`, `release_notes`, `is_mandatory`, `channel`, `inspection`, `now` | Faylı yükləyir, sonra kataloqa sətir əlavə edir. |
| `list_published` | `limit` | Son buraxılışlar — panelin "Yayımlanmış versiyalar" siyahısı. |

#### `src\infrastructure\updates\verification.py`

Yeniləmə paketinin doğrulanması: SHA-256 + Authenticode — Faza 3.13.

**Sabitlər:** `CHUNK_SIZE` = `1024 * 1024`, `FALLBACK_VERIFY_TIMEOUT_SECONDS` = `fallback_float(SystemLimitKey.UPDATE_VERIFY_TIMEOUT_SECONDS)`, `VALID_STATUS` = `Valid`, `VERIFY_PATH_ENV` = `KOMPASOS_VERIFY_PATH`, `_PS_SCRIPT` = `$ErrorActionPreference='Stop';[Console]::OutputEncoding=[System.Text.Encoding]::UTF8;$s = Get-AuthenticodeSignature -LiteralPath $env:KOMPASOS_VERIFY_PATH;$subject = ''; $thumb = '';if ($null -ne $s.SignerCertificate) { $subject = $s.SignerCertificate.Subject; $thumb = $s.SignerCertificate.Thumbprint };@{status=$s.Status.ToString(); subject=$subject; thumbprint=$thumb} | ConvertTo-Json -Compress`

**`AuthenticodeVerifier`** (baza: —, sətir 125)

> Windows Authenticode imzasını yoxlayır.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_supported` | — | Bu platformada Authenticode ümumiyyətlə mövcuddurmu. |
| `verify` | `path` | İmzanı yoxlayır və naşirin mövzusunu qaytarır. |

**Modul funksiyaları:**

- `file_sha256(`path`)` — Faylın SHA-256 daycesti (böyük fayllar üçün hissə-hissə).
- `verify_checksum(`path`, `expected`)` — SHA-256 uyğunluğunu yoxlayır.
- `verify_package(`path`, `expected_sha256`, `verifier`)` — Tam doğrulama: əvvəlcə hash, sonra imza (bax modul başlığı).

### Offline bufer

#### `src\infrastructure\offline\backlog.py`

Uzatılmış offline rejim nəzarəti — `v2backlog.md` Faza 5.1.

**Sabitlər:** `_ALERT_KEY_PREFIX` = `offline_backlog_alerted_at:`

**`BacklogAssessment`** (baza: —, sətir 56)

> Buferin bir anlıq ölçüsü və ondan çıxan qərar.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_exceeded` | — | — |
| `summary_az` | — | Bildiriş mətni — RƏQƏMLƏRLƏ, çünki «çox gözləyir» heç nə demir. |

**`OfflineBacklogMonitor`** (baza: —, sətir 90)

> Buferin yaşını/həcmini ölçür və təkrar-susma pəncərəsini idarə edir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `assess` | `tenant_id`, `now` | Ölçür — heç nə yazmır, heç nə göndərmir. |
| `should_alert` | `assessment`, `tenant_id`, `now` | Hədd aşılıb VƏ təkrar-susma pəncərəsi bitibmi. |
| `mark_alerted` | `tenant_id`, `now` | Xəbərdarlıq GÖNDƏRİLDİKDƏN SONRA çağırılır. |

#### `src\infrastructure\offline\buffer.py`

Lokal SQLite offline buffer (spesifikasiya bölmə 5) — Faza 3.5.

**Sabitlər:** `FALLBACK_BACKOFF_SCHEDULE_SECONDS` = `fallback_int_tuple(SystemLimitKey.OFFLINE_RETRY_BACKOFF_SECONDS)`, `FALLBACK_SQLITE_TIMEOUT_SECONDS` = `fallback_float(SystemLimitKey.OFFLINE_SQLITE_TIMEOUT_SECONDS)`, `AUDIT_CRITICAL_TABLES` = `frozenset({'leave_requests', 'fines', 'audit_logs', 'attendance_records', 'points_ledger', 'overtime_log', 'annual_leave_balances'})`, `_SCHEMA` = `
CREATE TABLE IF NOT EXISTS outbox (
    id                        TEXT PRIMARY KEY,
    seq                       INTEGER NOT NULL,
    tenant_id                 TEXT NOT NULL,
    table_name                TEXT NOT NULL,
    record_id                 TEXT NOT NULL,
    operation                 TEXT NOT NULL CHECK (operation IN ('INSERT', 'UPDATE')),
    payload_encrypted         TEXT NOT NULL,
    base_version              TEXT,
    sync_status               TEXT NOT NULL DEFAULT 'PENDING'
                                  CHECK (sync_status IN ('PENDING', 'SYNCED', 'CONFLICT')),
    attempts                  INTEGER NOT NULL DEFAULT 0,
    last_error                TEXT,
    queued_at                 TEXT NOT NULL,
    next_attempt_at           TEXT NOT NULL,
    synced_at                 TEXT,
    remote_version_encrypted  TEXT,
    -- TIME-1: yazının vaxt-möhürü hansı mənbədən gəldi. Oflayn növbənin
    -- MƏNASI budur ki, server əlçatmaz idi — yəni bu sütun tez-tez
    -- `SERVER_VERIFIED`-dən fərqli olacaq və bu, NORMALdır. Saxlanmasının
    -- səbəbi sonradan «bu qeyd nə vaxt yarandı» sualına dürüst cavab
    -- verməkdir: sinxronizasiya anındakı server vaxtı YARANMA anı DEYİL.
    time_trust_level          TEXT NOT NULL DEFAULT 'SERVER_VERIFIED'
);
CREATE INDEX IF NOT EXISTS idx_outbox_ready ON outbox (sync_status, next_attempt_at, seq);
CREATE INDEX IF NOT EXISTS idx_outbox_record ON outbox (table_name, record_id, sync_status);
CREATE TABLE IF NOT EXISTS outbox_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
`

**`SyncStatus`** (baza: str, Enum, sətir 164)

> `sync_status` enum-u — DB-dəki eyniadlı tiplə üst-üstə düşür.

**`Operation`** (baza: str, Enum, sətir 172)

**`BufferedWrite`** (baza: —, sətir 178)

> Növbədəki bir yazı (payload artıq deşifrə olunub).

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_audit_critical` | — | — |
| `has_approximate_time` | — | Vaxtı təxminidirsə `True` — HR_Admin siyahısı bunu soruşur. |
| `record_key` | — | Bloklama yoxlaması üçün açar — eyni sətrə aid yazılar birlikdə gedir. |

**`OfflineBuffer`** (baza: —, sətir 224)

> SQLite outbox — thread-safe, şifrəli payload.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `close` | — | — |
| `enqueue` | `tenant_id`, `table_name`, `record_id`, `operation`, `payload`, `base_version`, `now`, `time_trust` | Yazını növbəyə salır və onun `id`-sini qaytarır. |
| `pending` | `now`, `limit`, `tenant_id` | Sinxronizasiyaya HAZIR yazılar — FIFO sırası ilə. |
| `conflicts` | `tenant_id` | HR_Admin-in manual həlli gözləyən yazılar (bölmə 5). |
| `counts` | `tenant_id` | System Health Monitor üçün sayğaclar. |
| `oldest_pending_queued_at` | `tenant_id` | Ən köhnə GÖZLƏYƏN yazının növbəyə düşmə anı — Faza 5.1. |
| `read_meta` | `key` | `outbox_meta` — bufer faylının öz kiçik açar/dəyər yaddaşı. |
| `write_meta` | `key`, `value` | `outbox_meta`-ya UPSERT. |
| `get` | `entry_id` | — |
| `mark_synced` | `entry_id`, `now` | — |
| `mark_failed` | `entry_id`, `error`, `now` | Cəhdi artırır və eksponensial gözləmə təyin edir. |
| `mark_conflict` | `entry_id`, `remote_version`, `now` | Hər iki versiyanı saxlayır və manual həll üçün işarələyir (bölmə 5). |
| `resolve_conflict` | `entry_id`, `keep_local` | HR_Admin qərarını tətbiq edir. |
| `purge_synced` | `older_than`, `tenant_id` | Sinxronlaşmış yazıları silir — bufer PII-ni lazımsız saxlamamalıdır. |

**`_SqliteTransaction`** (baza: —, sətir 749)

> `BEGIN IMMEDIATE` — eyni faylı açan ikinci proses gözləsin, xəta verməsin.

**Modul funksiyaları:**

- `iter_backoff(`schedule`)` — Cədvəli verir, sonuncu dəyəri təkrarlayır (sonsuz geri çəkilmə yoxdur).

#### `src\infrastructure\offline\sync.py`

Offline buferin Supabase-ə köçürülməsi və konflikt aşkarlanması — Faza 3.5.

**Sabitlər:** `SYNCABLE_TABLES` = `frozenset({'attendance_records', 'leave_requests', 'fines', 'audit_logs'})`, `VERSION_COLUMN` = `{'attendance_records': 'updated_at', 'leave_requests': 'updated_at', 'fines': 'updated_at', 'audit_logs': None}`, `FALLBACK_BATCH_SIZE` = `fallback_int(SystemLimitKey.OFFLINE_SYNC_BATCH_SIZE)`

**`SyncError`** (baza: Exception, sətir 83)

> Bir yazının tətbiqi uğursuz oldu (növbədə qalır, təkrar cəhd olunur).

**`SyncReport`** (baza: —, sətir 142)

> Bir `run_once()` çağırışının nəticəsi — health monitor və testlər üçün.

**`OfflineSyncService`** (baza: —, sətir 161)

> Buferi boşaldan servis.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `run_once` | `now` | Hazır olan yazıları tətbiq etməyə cəhd edir. |

**Modul funksiyaları:**

- `cast_placeholder(`column_type`)` — `%s::tip` — JSON-dan gələn hər dəyər SƏTİRDİR.
- `table_columns(`conn`, `table_name`)` — Cədvəlin real sütunları və tipləri — sxem dəyişikliyi ilə sinxron qalır.

### Realtime

#### `src\infrastructure\realtime\channel.py`

Canlı yeniləmə kanalı — WebSocket + polling fallback (spesifikasiya bölmə 6).

**Sabitlər:** `FALLBACK_POLL_SECONDS` = `fallback_int(SystemLimitKey.REALTIME_POLL_INTERVAL_SECONDS)`, `FALLBACK_RECONNECT_BACKOFF_SECONDS` = `fallback_int_tuple(SystemLimitKey.REALTIME_RECONNECT_BACKOFF_SECONDS)`

**`RealtimeState`** (baza: str, Enum, sətir 73)

> Kanalın cari vəziyyəti.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `label_az` | — | — |
| `is_delayed` | — | İstifadəçiyə xəbərdarlıq nişanı göstərilməlidirmi. |

**`RealtimeTransport`** (baza: Protocol, sətir 95)

> Supabase Realtime abunəliyi — infrastruktur detalı.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `connect` | `channels`, `on_event` | — |
| `disconnect` | — | — |
| `is_connected` | — | — |

**`LiveUpdateChannel`** (baza: —, sətir 108)

> WebSocket-i idarə edir, qırıldıqda polling-ə keçir.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `state` | — | — |
| `poll_count` | — | Neçə dəfə polling sorğusu edilib — diaqnostika üçün. |
| `start` | — | Kanalı açır. |
| `stop` | — | — |
| `tick` | `seconds` | Xaricdən çağırılan saat addımı (modul başlığına bax). |

#### `src\infrastructure\realtime\supabase_transport.py`

Supabase Realtime nəqliyyatı — `RealtimeTransport` protokolunun tətbiqi.

**Sabitlər:** `SUPABASE_URL_ENV` = `KOMPASOS_SUPABASE_URL`, `SUPABASE_ANON_KEY_ENV` = `KOMPASOS_SUPABASE_ANON_KEY`, `WATCHED_EVENTS` = `['INSERT', 'UPDATE', 'DELETE']`

**`RealtimeConfigError`** (baza: KompasOSError, sətir 52)

> Supabase ünvanı və ya `anon` açarı təyin edilməyib.

**`SupabaseRealtimeTransport`** (baza: —, sətir 58)

> `RealtimeTransport` — Supabase Realtime kanallarına abunə.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_configured` | — | Konfiqurasiya tamdırmı — `LiveUpdateChannel` qurulmazdan əvvəl yoxlanır. |
| `connect` | `channels`, `on_event` | Verilmiş cədvəllərə abunə olur. |
| `disconnect` | — | Bütün abunəlikləri bağlayır — istisna ATMIR. |
| `is_connected` | — | — |

### Kamera / biometrik

#### `src\infrastructure\kiosk\camera.py`

Kiosk veb-kamerası — `CameraCapture` portunun tətbiqi (`facecontrol.md` Faza 3).

**Sabitlər:** `DEFAULT_WARMUP_FRAMES` = `5`, `DEFAULT_FRAME_INTERVAL_SECONDS` = `0.25`, `DEFAULT_GESTURE_WINDOW_SECONDS` = `1.5`, `DEFAULT_GESTURE_FRAMES` = `12`, `DEFAULT_LOCK_WAIT_SECONDS` = `8.0`

**`CameraUnavailableError`** (baza: KompasOSError, sətir 154)

> Kiosk kamerası açıla bilmir və ya çəkiliş ortasında itdi.

**`OpenCvCameraCapture`** (baza: —, sətir 201)

> USB/inteqrasiya olunmuş veb-kameradan kadr çəkir — DİSKƏ YAZMIR.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_available` | — | Kamera fiziki olaraq bağlıdır və açıla bilirmi. |
| `capture` | `count`, `gesture` | Kadr(lar) çəkir — YALNIZ YADDAŞDA, heç bir fayl yaranmır. |
| `close` | — | Cihaz tutacağını buraxır — tətbiq bağlananda çağırılır. |

**`UnavailableFaceEngine`** (baza: —, sətir 481)

> Mühərrik/kamera qurula bilmədikdə işə düşən FAIL-SAFE adapter.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `is_available` | — | HƏMİŞƏ `False` — çağıran tərəf eskalasiya edir (bənd 5). |
| `capture` | `count`, `gesture` | — |
| `extract` | `frame`, `gesture` | — |
| `distance` | `reference`, `candidate` | — |

**Modul funksiyaları:**

- `camera_available(—)` — `cv2` idxal oluna bildimi (`composition.py` bunu soruşur).

#### `src\infrastructure\security\face_matcher.py`

Üz-tanıma mühərriki — `FaceMatcher` portunun Dlib tətbiqi (`facecontrol.md` Faza 3).

**Sabitlər:** `_ENGINE_LOCK` = `threading.Lock()`, `FRAME_CHANNELS` = `3`, `EXPECTED_DIMENSION` = `128`, `QUALITY_SHARPNESS_REFERENCE` = `100.0`, `QUALITY_CONTRAST_REFERENCE` = `40.0`, `QUALITY_CLIPPING_TOLERANCE` = `0.1`, `_CLIP_LOW` = `2`, `_CLIP_HIGH` = `253`, `BLINK_ASPECT_THRESHOLD` = `0.2`, `SMILE_WIDTH_RATIO_THRESHOLD` = `1.4`, `HEAD_TURN_RATIO_THRESHOLD` = `1.6`, `MIN_ALIGNMENT_DEGREES` = `0.5`

**`FaceEngineUnavailableError`** (baza: KompasOSError, sətir 158)

> Üz-tanıma kitabxanası yüklənə bilmədi.

**`FaceFrameFormatError`** (baza: FaceControlError, sətir 173)

> Kadrın bayt uzunluğu elan edilmiş ölçü ilə uyğun gəlmir.

**`DlibFaceMatcher`** (baza: —, sətir 301)

> `FaceMatcher` portunun Dlib tətbiqi — ON-DEVICE, şəbəkəsiz.

| Metod | Arqumentlər | Nə edir |
|---|---|---|
| `extract` | `frame`, `gesture` | Kadr → (alignment) → vektor + keyfiyyət balı + canlılıq nəticəsi. |
| `distance` | `reference`, `candidate` | İki vektor arasındakı Evklid məsafəsi — kitabxananın öz vahidi. |

**Modul funksiyaları:**

- `engine_available(—)` — Kitabxana idxal oluna bildimi (`composition.py` bunu soruşur).

## 7.3 Xarici şəbəkə çağırışları — TAM SİYAHI

**14 çağırış.** Siyahı DAR tutulub: çılpaq `.get(`/`.post(`
axtarılmır, çünki onlar sözlük oxunuşunu da tutur (ilk ölçü 485 verirdi,
faktiki isə bu qədərdir).

| Çağırış | Mənbə | Sətir |
|---|---|---|
| `httpx.Client` | `src\infrastructure\erp\one_c_connector.py:210` | `self._http = transport or httpx.Client(` |
| `smtplib.SMTP_SSL` | `src\infrastructure\notifications\email.py:247` | `return smtplib.SMTP_SSL(config.host, config.port, timeout=timeout, context=context)` |
| `smtplib.SMTP` | `src\infrastructure\notifications\email.py:248` | `return smtplib.SMTP(config.host, config.port, timeout=timeout)` |
| `httpx.Client` | `src\infrastructure\notifications\telegram.py:190` | `client = self._client or httpx.Client(timeout=self._timeout())` |
| `client.post` | `src\infrastructure\notifications\telegram.py:192` | `response = client.post(url, json=payload)` |
| `httpx.Client` | `src\infrastructure\notifications\telegram.py:236` | `client = self._client or httpx.Client(timeout=self._timeout())` |
| `client.post` | `src\infrastructure\notifications\telegram.py:238` | `response = client.post(` |
| `httpx.Client` | `src\infrastructure\storage\drive_api.py:144` | `self._http = transport or httpx.Client(` |
| `httpx.Client` | `src\infrastructure\storage\oauth_flow.py:189` | `self._http = transport or httpx.Client(timeout=30.0)` |
| `socket.socket` | `src\infrastructure\timekeeping\ntp.py:159` | `sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)` |
| `httpx.Client` | `src\infrastructure\updates\catalog.py:295` | `client = self._http or httpx.Client(` |
| `client.post` | `src\infrastructure\updates\catalog.py:360` | `response = client.post(` |
| `httpx.Client` | `src\infrastructure\updates\publisher.py:369` | `client = self._http or httpx.Client(` |
| `client.post` | `src\infrastructure\updates\publisher.py:374` | `response = client.post(url, headers=headers, content=handle)` |

## 7.4 Kodda yazılmış URL-lər

| Fayl | URL |
|---|---|
| `src\application\use_cases\webhook_registry.py` | `http://169.254.169.254/...`` |
| `src\application\use_cases\webhook_registry.py` | `https://`` |
| `src\infrastructure\notifications\telegram.py` | `https://api.telegram.org` |
| `src\infrastructure\storage\drive_api.py` | `https://oauth2.googleapis.com/token` |
| `src\infrastructure\storage\drive_api.py` | `https://www.googleapis.com/drive/v3` |
| `src\infrastructure\storage\drive_api.py` | `https://www.googleapis.com/upload/drive/v3` |
| `src\infrastructure\storage\oauth_flow.py` | `http://127.0.0.1:<port>`` |
| `src\infrastructure\storage\oauth_flow.py` | `http://127.0.0.1:{server.server_address[1]}` |
| `src\infrastructure\storage\oauth_flow.py` | `https://accounts.google.com/o/oauth2/v2/auth` |
| `src\infrastructure\storage\oauth_flow.py` | `https://www.googleapis.com/auth/drive.file` |
| `src\infrastructure\storage\oauth_flow.py` | `https://www.googleapis.com/auth/userinfo.email` |
| `src\infrastructure\storage\oauth_flow.py` | `https://www.googleapis.com/drive/v3/about` |
| `src\presentation\preview_data.py` | `https://hooks.example.com/kompasos/fine` |
| `src\presentation\preview_data.py` | `https://hooks.example.com/kompasos/hr` |
| `src\presentation\screens\group_d.py` | `https://`` |
| `src\presentation\screens\group_d.py` | `https://example.com/kompasos` |
| `src\presentation\screens\recovery_console.py` | `https://<layihə>.supabase.co` |
| `src\presentation\widgets\icons.py` | `http://www.w3.org/2000/svg` |

---

# FAZA 8 — ROOT-İDARƏLİ PARAMETRLƏR (TAM SİYAHI)

> Üç mənbə birləşdirilib: `SystemLimitKey` + `DEFAULT_LIMITS`
> (`domain/policies.py`), SQL seed sətirləri (min/max + `description_az`)
> və hər açarı OXUYAN modul.

## 8.0 Tamlıq

| Ölçü | Say |
|---|---|
| `SystemLimitKey` üzvü | **232** |
| `DEFAULT_LIMITS` dəyəri | 232 |
| SQL-də seed edilən | 232 |
| Python modulunda oxunan | 230 |
| YALNIZ SQL trigger-i ilə işlənən | 2 |
| Heç yerdə oxunmayan | 0 |

`senedlesme.md` «40+ parametr» gözləyirdi — FAKTİKİ SAY **232**-dir.

**Parity:** `SystemLimitKey` üzvlərinin sayı `DEFAULT_LIMITS` sətirlərinin
sayına BƏRABƏRDİR və SQL-də artıq açar YOXDUR. Bu, təsadüf deyil —
`tests/unit/test_root_control_parameter_parity.py` hər üç tərəfi maşınla
tutuşdurur.

### Python-da oxunmayan, LAKİN canlı olan açarlar

Statik axtarış `SystemLimitKey.X` naxışını izləyir; aşağıdakı iki açarı
isə **SQL trigger-i** oxuyur, yəni Python-da izi yoxdur. Bu, ölü parametr
DEYİL — `pin_throttle.py:140` şərhi bunu açıq yazır: «real yol DB
trigger-idir (TIME-1)».

| Açar | Oxuyan |
|---|---|
| `KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS` | `migrations/075_store_pin_throttle.sql:347` |
| `KIOSK_STORE_PIN_LOCKOUT_MINUTES` | `migrations/075_store_pin_throttle.sql:347` |

## 8.1 Prefiks üzrə bölgü

| Prefiks | Açar sayı |
|---|---|
| `ANNUAL_*` | 11 |
| `FACE_*` | 11 |
| `LICENSE_*` | 10 |
| `ERP_*` | 9 |
| `UPDATE_*` | 8 |
| `SUPPORT_*` | 8 |
| `BEHAVIOR_*` | 7 |
| `ATTRITION_*` | 7 |
| `HEALTH_*` | 6 |
| `DRIVE_*` | 6 |
| `OFFLINE_*` | 6 |
| `NTP_*` | 5 |
| `DB_*` | 5 |
| `EVIDENCE_*` | 5 |
| `KIOSK_*` | 5 |
| `SHIFT_*` | 5 |
| `FIELD_*` | 5 |
| `FINE_*` | 4 |
| `EXCEPTION_*` | 4 |
| `LABOR_*` | 4 |
| `SALES_*` | 4 |
| `BACKUP_*` | 4 |
| `NOTIFY_*` | 4 |
| `SCHEDULER_*` | 4 |
| `EXPORT_*` | 4 |
| `LEAVE_*` | 3 |
| `OVERTIME_*` | 3 |
| `DEVELOPER_*` | 3 |
| `CRASH_*` | 3 |
| `TELEGRAM_*` | 3 |
| `EXECUTIVE_*` | 3 |
| `BREAK_*` | 3 |
| `DUAL_*` | 2 |
| `PIN_*` | 2 |
| `MAX_*` | 2 |
| `STAFFING_*` | 2 |
| `OPEN_*` | 2 |
| `EMPLOYEE_*` | 2 |
| `ANNOUNCEMENT_*` | 2 |
| `PERFORMANCE_*` | 2 |
| `BENCHMARK_*` | 2 |
| `SERVER_*` | 2 |
| `LOCAL_*` | 2 |
| `DEVICE_*` | 2 |
| `REALTIME_*` | 2 |
| `IMAGE_*` | 2 |
| `PLUGIN_*` | 2 |
| `AUDIT_*` | 2 |
| `BULK_*` | 2 |
| `LUNCH_*` | 2 |
| `TEA_*` | 2 |
| `CAMERA_*` | 2 |
| `ADMIN_*` | 2 |
| `SELF_*` | 2 |
| `UI_*` | 2 |
| `MONTHLY_*` | 1 |
| `LATE_*` | 1 |
| `VERIFICATION_*` | 1 |
| `DELAY_*` | 1 |
| `POS_*` | 1 |
| `PASSWORD_*` | 1 |
| `EMAIL_*` | 1 |
| `UPLOAD_*` | 1 |
| `SYNC_*` | 1 |
| `SETUP_*` | 1 |
| `REPORT_*` | 1 |
| `DASHBOARD_*` | 1 |
| `FORMER_*` | 1 |
| `WORKLOAD_*` | 1 |

## 8.2 Tam siyahı

| Açar | Defolt | Tip | Min | Maks | Nəyə təsir edir (`description_az`) | Oxuyan modul |
|---|---|---|---|---|---|---|
| `ADMIN_PANEL_SESSION_ABSOLUTE_TIMEOUT_HOURS` | `8` | INTEGER | 1 | 24 | Admin panel sessiyasının MÜTLƏQ tavanı (saat) (SEC-011) | `authentication.py`, `app.py` |
| `ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES` | `30` | INTEGER | 5 | 240 | Admin panelində hərəkətsizlik pəncərəsi (dəqiqə) (SEC-011) | `authentication.py`, `app.py` |
| `ANNOUNCEMENT_LIST_PAGE_SIZE` | `50` | INTEGER | 1 | 1000 | Elan admin siyahısının bir oxunuşda gətirdiyi sətir sayı | `root_limits.py`, `announcements.py` |
| `ANNOUNCEMENT_VISIBILITY_DAYS` | `14` | INTEGER | 1 | 90 | #19 — Elan İşçi Ana Ekranında NEÇƏ GÜN görünsün (geri çəkilməyibsə belə) | `announcements.py` |
| `ANNUAL_LEAVE_ACCRUAL_PERIOD` | `ANNUAL` | TEXT | — | — | Haqqın qazanılma dövrü (ANNUAL / QUARTERLY / MONTHLY) | `annual_leave_rules.py` |
| `ANNUAL_LEAVE_ACCRUAL_RATE_DAYS_PER_PERIOD` | `0.00` | DECIMAL | 0 | 31 | Dövr başına gün (0 = illik haqq ÷ dövr sayı) | `annual_leave_rules.py` |
| `ANNUAL_LEAVE_BASE_ENTITLEMENT_DAYS` | `21.00` | DECIMAL | 1 | 60 | Baza illik məzuniyyət haqqı (gün) | `annual_leave_rules.py`, `preview_data.py` |
| `ANNUAL_LEAVE_CARRYOVER_DEADLINE_DAY` | `31` | INTEGER | 1 | 31 | "İstifadə et ya itir" son tarixinin günü | `annual_leave_rules.py`, `preview_data.py` |
| `ANNUAL_LEAVE_CARRYOVER_DEADLINE_MONTH` | `3` | INTEGER | 1 | 12 | "İstifadə et ya itir" son tarixinin ayı | `annual_leave_rules.py`, `preview_data.py` |
| `ANNUAL_LEAVE_CARRYOVER_MAX_DAYS` | `5.00` | DECIMAL | 0 | 60 | Növbəti ilə köçürülə bilən maksimum gün | `annual_leave_rules.py` |
| `ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY` | `1` | INTEGER | 0 | 1 | Təsdiqlənmiş illik məzuniyyət günü Gündəlik Tabeldə «faktiki işlənilən gün» sayğacına daxil edilsinmi (1 = sayılır, 0 = yalnız fiziki iş günləri sayılır). Ekran etiketi dəyişmir — status həmişə «Məzuniyyətdə» | `daily_attendance.py`, `attendance_sheet.py` |
| `ANNUAL_LEAVE_DAY_COUNT_MODE` | `WORKING_DAYS` | TEXT | — | — | Gün sayma rejimi (WORKING_DAYS / CALENDAR_DAYS) | `annual_leave_rules.py` |
| `ANNUAL_LEAVE_SENIORITY_BONUS_DAYS` | `1.00` | DECIMAL | 0 | 10 | Hər staj dövrünə düşən əlavə gün | `annual_leave_rules.py` |
| `ANNUAL_LEAVE_SENIORITY_BONUS_MAX_DAYS` | `5.00` | DECIMAL | 0 | 30 | Staj əlavəsinin tavanı (gün) | `annual_leave_rules.py` |
| `ANNUAL_LEAVE_SENIORITY_PERIOD_YEARS` | `5` | INTEGER | 1 | 40 | Staj əlavəsinin dövrü (il) | `annual_leave_rules.py` |
| `ATTRITION_ATTENDANCE_VIOLATION_WEIGHT` | `8` | INTEGER | 0 | 100 | #21 — eyni pəncərədə hər icazəsiz davamiyyət pozuntusuna bal | `attrition_risk.py`, `attrition_rules.py` |
| `ATTRITION_FINE_TREND_WEIGHT` | `5` | INTEGER | 0 | 100 | #21 — son pəncərənin sonuncu yarımında ƏLAVƏ hər cərimə üçün bal (artım, mütləq say yox) | `attrition_risk.py`, `attrition_rules.py` |
| `ATTRITION_HIGH_RISK_THRESHOLD` | `70` | INTEGER | 0 | 100 | #21 — bu bal həddindən (daxil) yuxarı "yüksək risk" sayılır və Store Manager → HR_Admin bildiriş zəncirini işə salır | `attrition_risk.py`, `attrition_rules.py` |
| `ATTRITION_LEAVE_USAGE_WEIGHT` | `20` | INTEGER | 0 | 100 | #21 — aylıq icazə limitinin TAM (100%) istifadəsinə qarşılıq maksimum bal | `attrition_risk.py`, `attrition_rules.py` |
| `ATTRITION_NEW_HIRE_RISK_POINTS` | `15` | INTEGER | 0 | 100 | #21 — staj yeni-işçi həddindən az olduqda verilən sabit bal | `attrition_risk.py`, `attrition_rules.py` |
| `ATTRITION_NEW_HIRE_THRESHOLD_MONTHS` | `3` | INTEGER | 0 | 24 | #21 — bu neçə aydan az staj "yeni işçi" sayılır | `attrition_risk.py`, `attrition_rules.py` |
| `ATTRITION_WINDOW_MONTHS` | `3` | INTEGER | 1 | 24 | #21 — cərimə artımı/davamiyyət pozuntusu siqnallarının baxdığı ay sayı | `attrition_risk.py`, `attrition_rules.py` |
| `AUDIT_LOG_DEFAULT_PAGE_SIZE` | `100` | INTEGER | 1 | 5000 | Audit jurnalı ekranının başlanğıc səhifə ölçüsü | `root_limits.py`, `audit_query.py`, `audit_log.py` |
| `AUDIT_LOG_MAX_PAGE_SIZE` | `500` | INTEGER | 1 | 5000 | Audit jurnalı səhifəsinin TAVANI — ekranın donmasına qarşı qoruyucu | `root_limits.py`, `audit_query.py`, `audit_log.py` |
| `BACKUP_DUMP_TIMEOUT_SECONDS` | `3600` | INTEGER | 60 | 86400 | pg_dump bu müddətdən uzun çəkərsə dayandırılır (saniyə) | `service.py`, `limits.py` |
| `BACKUP_HISTORY_PAGE_SIZE` | `60` | INTEGER | 1 | 1000 | Bərpa nöqtələri siyahısının bir oxunuşda gətirdiyi sətir sayı | `root_limits.py`, `backup_access.py` |
| `BACKUP_MIN_RETENTION_DAYS` | `30` | INTEGER | 30 | 3650 | Ehtiyat nüsxə saxlama müddətinin döşəməsi — 30-dan aşağı düşə bilməz | `service.py`, `limits.py` |
| `BACKUP_RETENTION_DAYS` | `30` | INTEGER | 30 | 3650 | Ehtiyat nüsxələrin saxlanma müddəti (gün) | `service.py`, `limits.py` |
| `BEHAVIOR_ANOMALY_SIGMA_MULTIPLIER` | `2.0` | DECIMAL | 0.5 | 5.0 | #8 — Sapma işçinin öz standart kənarlaşmasının neçə qatını keçəndə ciddiyyət bir pillə yuxarı qalxsın | `behavior_baseline.py` |
| `BEHAVIOR_ANOMALY_THRESHOLD_MINUTES` | `45` | INTEGER | 5 | 240 | #8 — Bugünkü check-in baz xəttindən neçə dəqiqə sapanda anomaliya elan edilsin | `behavior_baseline.py` |
| `BEHAVIOR_BASELINE_MIN_SAMPLE_SIZE` | `5` | INTEGER | 1 | 90 | #8 — Anomaliya elan edilməzdən əvvəl baz xəttin minimum neçə günlük müşahidəyə əsaslanmalı olduğu | `behavior_baseline.py` |
| `BEHAVIOR_BASELINE_WINDOW_DAYS` | `30` | INTEGER | 7 | 90 | #8 — Davranış baz xəttinin hesablandığı gün sayı (son N gün) | `behavior_baseline.py`, `pair_correlation.py` |
| `BEHAVIOR_PAIR_CORRELATION_THRESHOLD` | `90` | INTEGER | 50 | 100 | Ortaq iş günlərinin bu faizində iki işçinin girişləri sinxron pəncərədə üst-üstə düşərsə, «davranış-cüt» istisnası yazılır (korrelyasiya-həddi, v2backlog.md Faza 7) | `pair_correlation.py` |
| `BEHAVIOR_PAIR_MIN_SHARED_DAYS` | `10` | INTEGER | 3 | 60 | Davranış-cüt tapıntısı üçün iki işçinin EYNİ mağazada işlədiyi minimum gün sayı — az nümunədən «cütlük» çıxarılmır | `pair_correlation.py` |
| `BEHAVIOR_PAIR_SYNC_MINUTES` | `5` | INTEGER | 1 | 120 | İki giriş anının arasındaki maksimum fərq ki, onlar «birlikdə giriş» sayılsın | `pair_correlation.py` |
| `BENCHMARK_OUTLIER_SIGMA_MULTIPLIER` | `2.0` | DECIMAL | 0.5 | 5.0 | #24 — Kritik-Kənar kartının şəbəkə ortalamasından kənarlaşma həddi (σ) | `multi_store_benchmark.py` |
| `BENCHMARK_TREND_MONTHS` | `6` | INTEGER | 1 | 24 | #24 — Zaman-üzrə Trend widget-inin geriyə baxdığı ay sayı | `multi_store_benchmark.py` |
| `BREAK_GLASS_APPROVAL_WINDOW_MINUTES` | `30` | INTEGER | 5 | 240 | İkinci-etibarlı şəxsin təsdiq verməsi üçün pəncərə (dəqiqə). Keçərsə sorğu ölür — unudulmuş sorğunun gecə təsdiqlənməsi təhlükəlidir | `root_limits.py`, `break_glass.py` |
| `BREAK_GLASS_MAX_DURATION_MINUTES` | `120` | INTEGER | 15 | 1440 | Fövqəladə (break-glass) səlahiyyətin maksimum yaşama müddəti (dəqiqə). 24 saatdan uzun «müvəqqəti» səlahiyyət artıq daimidir | `root_limits.py`, `break_glass.py` |
| `BREAK_GLASS_MAX_GRANTS_PER_MONTH` | `2` | INTEGER | 1 | 10 | Bir təqvim ayında verilə bilən fövqəladə səlahiyyət sayı. SIFIR icazəli deyil: mexanizmi söndürmək yolu reyestri boş saxlamaqdır, həddi sıfırlamaq deyil | `root_limits.py`, `break_glass.py` |
| `BULK_IMPORT_MAX_ROWS` | `300` | INTEGER | 10 | 5000 | CSV toplu işçi idxalının maksimum sətir sayı | `bulk_operations.py` |
| `BULK_IMPORT_PREVIEW_ERROR_LIMIT` | `50` | INTEGER | 5 | 500 | Önizləmədə göstərilən xəta sətri sayının tavanı | `bulk_operations.py`, `bulk_operations.py` |
| `CAMERA_DASHBOARD_SESSION_ABSOLUTE_TIMEOUT_HOURS` | `12` | INTEGER | 4 | 24 | Kamera Dashboard sessiyasının MÜTLƏQ tavanı (saat, bir növbə) (SEC-011) | `authentication.py`, `app.py` |
| `CAMERA_QUEUE_STORE_FILTER_THRESHOLD` | `3` | INTEGER | 1 | 100 | Növbədə mağaza süzgəcinin görünməsi üçün lazım olan mağaza sayı | `app.py` |
| `CRASH_DASHBOARD_TOP_LIMIT` | `10` | INTEGER | 1 | 500 | Çökmə panelində göstərilən ən yüksək prioritetli qrup sayı | `root_limits.py`, `developer_console.py` |
| `CRASH_MAX_REPORTS_PER_FINGERPRINT` | `3` | INTEGER | 1 | 100 | Eyni çökmə barmaq izi üçün bir sessiyada göndərilən hesabat tavanı | `limits.py`, `crash_reporter.py` |
| `CRASH_WIDESPREAD_INSTALLATION_THRESHOLD` | `3` | INTEGER | 2 | 1000 | Çökmə neçə fərqli quraşdırmada təkrarlananda «kütləvi» sayılsın | `root_limits.py`, `developer_console.py` |
| `DASHBOARD_GRID_COLUMNS` | `2` | INTEGER | 1 | 4 | İdarə Paneli widget şəbəkəsinin sütun sayı | `dashboard_layout.py` |
| `DB_CONNECT_TIMEOUT_SECONDS` | `15.0` | DECIMAL | 1.0 | 300.0 | Hovuzdan bağlantı gözləmə taymautu (saniyə) | `limits.py`, `connection.py` |
| `DB_MIGRATION_DRAIN_TIMEOUT_SECONDS` | `300` | INTEGER | 30 | 3600 | Offline buferin boşalmasını gözləmə həddi (saniyə) | `infrastructure.py` |
| `DB_MIGRATION_MAX_WINDOW_MINUTES` | `120` | INTEGER | 1 | 1440 | Texniki fasilə pəncərəsinin yuxarı həddi (dəqiqə) | `infrastructure.py` |
| `DB_POOL_MAX_SIZE` | `8` | INTEGER | 1 | 64 | PostgreSQL bağlantı hovuzunun maksimum ölçüsü | `limits.py`, `sync_worker.py`, `connection.py` |
| `DB_POOL_MIN_SIZE` | `1` | INTEGER | 1 | 32 | PostgreSQL bağlantı hovuzunun minimum ölçüsü | `limits.py`, `connection.py` |
| `DELAY_FINE_RATE_PER_MINUTE` | `0.00` | DECIMAL | 0 | 100 | Gecikmə dəqiqəsinin AZN dəyəri (BR-002). Defolt 0. | `root_control.py` |
| `DEVELOPER_CRASH_ROW_LIMIT` | `12` | INTEGER | 1 | 200 | Developer Panelindəki çökmə cədvəlinin sətir tavanı | `console.py`, `ui.py`, `root_control.py` |
| `DEVELOPER_DIRECTORY_STALE_DAYS` | `3` | INTEGER | 1 | 365 | Bu qədər gün check-in etməyən quraşdırma "səssiz" sayılır | `limits.py`, `developer_directory.py` |
| `DEVELOPER_TICKET_ROW_LIMIT` | `12` | INTEGER | 1 | 200 | Developer Panelindəki dəstək cədvəlinin sətir tavanı | `console.py`, `ui.py`, `root_control.py` |
| `DEVICE_APPROVAL_REQUIRED` | `1` | INTEGER | 0 | 1 | Yeni cihaz admin təsdiqi gözləsinmi (1) yoxsa avtomatik aktiv olsun (0) | `device_registry.py` |
| `DEVICE_INACTIVITY_DAYS` | `90` | INTEGER | 1 | 3650 | Bu qədər gün görünməyən cihaz avtomatik bloklanır və sayğacdan çıxır | `device_registry.py` |
| `DRIVE_MAX_RETRIES` | `3` | INTEGER | 1 | 10 | Drive API təkrar cəhd sayı (429/5xx cavablarında) | `limits.py`, `drive_api.py` |
| `DRIVE_OAUTH_FLOW_TIMEOUT_SECONDS` | `300.0` | DECIMAL | 30.0 | 1800.0 | Drive razılıq axını bu müddətdən sonra ləğv edilir (saniyə) | `limits.py`, `oauth_flow.py`, `drive_connection.py` |
| `DRIVE_QUOTA_WARNING_COOLDOWN_DAYS` | `7` | INTEGER | 1 | 90 | Kvota xəbərdarlığı bu qədər gündən tez təkrarlanmır | `limits.py`, `quota_monitor.py` |
| `DRIVE_QUOTA_WARNING_RATIO` | `0.90` | DECIMAL | 0.50 | 1.00 | Google Drive kvota xəbərdarlığının doluluq həddi (nisbət) | `limits.py`, `quota_monitor.py` |
| `DRIVE_REQUEST_TIMEOUT_SECONDS` | `30.0` | DECIMAL | 5.0 | 300.0 | Google Drive API sorğusunun taymautu (saniyə) | `limits.py`, `drive_api.py` |
| `DRIVE_TOKEN_REFRESH_MARGIN_SECONDS` | `60` | INTEGER | 10 | 600 | Access token bitməmişdən bu qədər əvvəl yenilənir (saniyə) | `limits.py`, `drive_api.py` |
| `DUAL_CONTROL_APPROVAL_TIMEOUT_MINUTES` | `480` | INTEGER | 30 | 1440 | Manual vaxt düzəlişinin ikinci təsdiqi ən çox neçə dəqiqə gözləyə bilər. Müddət dolanda sorğu LƏĞV olunur, orijinal vaxt qüvvədə qalır. | `leave_verification.py` |
| `DUAL_CONTROL_THRESHOLD_MINUTES` | `30` | INTEGER | 5 | 240 | Cüt nəzarət həddi (dəqiqə) | `leave_verification.py`, `camera_queue.py`, `root_control.py` (+1) |
| `EMAIL_SMTP_TIMEOUT_SECONDS` | `15.0` | DECIMAL | 1.0 | 300.0 | SMTP soket taymautu (saniyə) | `limits.py`, `email.py` |
| `EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS` | `30,14,7` | TEXT | — | — | #17 — Sənəd bitmə tarixinə neçə gün qalanda xəbərdarlıq göndərilsin (vergüllə ayrılmış tam ədədlər, məs. "30,14,7") | `employee_documents.py` |
| `EMPLOYEE_REFERRAL_BONUS_POINTS` | `50` | INTEGER | 0 | 1000 | Yeni işçini tövsiyə edən işçiyə yazılan bonus-xal sayı. Sıfır bonusu söndürür — tövsiyə sahəsi yenə doldurulur, sadəcə xal verilmir | `sales_points.py` |
| `ERP_FILE_EXCHANGE_SYNC_INTERVAL_SECONDS` | `86400` | INTEGER | 300 | 604800 | Fayl-mübadiləsi tipli 1C serverinin defolt sinxronizasiya dövrü (saniyə). Defolt 86400 = gündə bir dəfə, çünki fayl mübadiləsi real-vaxt deyil və yeni məlumat yalnız 1C-dəki gecəlik ixrac işlədikdə yaranır. Bu dəyər YALN | `erp_connection.py`, `erp.py` |
| `ERP_MATCH_AMBIGUITY_MARGIN` | `0.05` | DECIMAL | 0.01 | 0.50 | Ən yaxşı iki namizədin fərqi bundan azdırsa uyğunlaşma qəbul edilmir | `limits.py`, `matching.py` |
| `ERP_MATCH_LOW_CONFIDENCE_PERCENT` | `50` | INTEGER | 0 | 100 | Bu faizdən aşağı uyğunluq «zəif» sayılır və xəbərdarlıq rəngi alır | `root_control.py`, `sales_review.py`, `group_f.py` |
| `ERP_MAX_RETRIES` | `3` | INTEGER | 1 | 10 | 1C sorğusunun təkrar cəhd sayı (429/5xx cavablarında) | `limits.py`, `one_c_connector.py` |
| `ERP_NAME_MATCH_THRESHOLD` | `0.87` | DECIMAL | 0.70 | 1.00 | Ad-əsaslı uyğunlaşmanın qəbul həddi — aşağı hüdud SƏRTDİR | `erp.py` |
| `ERP_REQUEST_TIMEOUT_SECONDS` | `30.0` | DECIMAL | 5.0 | 300.0 | 1C OData sorğusunun taymautu (saniyə) | `limits.py`, `one_c_connector.py` |
| `ERP_SYNC_MAX_PAGES_PER_RUN` | `10` | INTEGER | 1 | 1000 | Bir dövrdə bir serverdən oxunan maksimum səhifə sayı | `limits.py`, `sync_worker.py` |
| `ERP_SYNC_MAX_PARALLEL_SERVERS` | `4` | INTEGER | 1 | 32 | Eyni anda sinxronlaşdırılan 1C serverlərinin sayı | `limits.py`, `sync_worker.py` |
| `ERP_SYNC_PAGE_SIZE` | `500` | INTEGER | 1 | 5000 | Bir 1C sorğusunda gətirilən sənəd sayı | `erp.py` |
| `EVIDENCE_FULL_MAX_EDGE_PX` | `1600` | INTEGER | 320 | 4096 | Açılan sübut şəklinin maksimum kənarı (piksel) | `storage.py`, `google_drive.py` |
| `EVIDENCE_JPEG_QUALITY` | `85` | INTEGER | 40 | 100 | Sübut şəklinin JPEG keyfiyyəti | `limits.py`, `google_drive.py` |
| `EVIDENCE_THUMBNAIL_MAX_EDGE_PX` | `320` | INTEGER | 64 | 1024 | Siyahıdakı kiçik sübut şəklinin maksimum kənarı (piksel) | `storage.py`, `google_drive.py` |
| `EVIDENCE_UPLOAD_POLL_INTERVAL_SECONDS` | `120` | INTEGER | 10 | 3600 | Sübut şəkli növbəsinin fon dövrəsi (saniyə) | `app.py`, `root_control.py` |
| `EVIDENCE_UPLOAD_RETENTION_DAYS` | `30` | INTEGER | 1 | 365 | Yüklənməsi tamamlanmış sübut sətri və həll edilmiş sinxronizasiya münaqişəsi bu terminalda neçə gün saxlanılsın. Sübut şəkli Google Drive-da QALIR — silinən yalnız yerli iz qeydidir | `composition.py` |
| `EXCEPTION_MAX_FINDINGS_PER_RULE` | `500` | INTEGER | 1 | 5000 | Bir qaydanın bir icrada yarada biləcəyi maksimum istisna sayı | `exception_engine.py` |
| `EXCEPTION_NOTIFY_MIN_SEVERITY` | `HIGH` | TEXT | — | — | Bu ciddiyyətdən yuxarı istisna dərhal bildiriş doğurur | `exception_engine.py` |
| `EXCEPTION_PAGE_SIZE` | `200` | INTEGER | 10 | 1000 | «İstisnalar» ekranının bir dəfəyə oxuduğu sətir sayı | `exception_engine.py`, `field_reports.py` |
| `EXCEPTION_REVIEW_NOTE_MIN_LENGTH` | `10` | INTEGER | 0 | 500 | İstisna qərarı üçün minimum izah uzunluğu | `exception_engine.py` |
| `EXECUTIVE_DIGEST_DEFAULT_FREQUENCY` | `DAILY` | TEXT | — | — | Yeni icra xülasəsi konfiqurasiyasının defolt tezliyi | `executive_digest.py` |
| `EXECUTIVE_DIGEST_METRIC_CATALOG` | `FINE_COUNT,OPEN_EXCEPTION_COUNT,LATE_CHECK_IN_COUNT,OVERTIME_HOURS,TURNOVER_RISK` | TEXT | — | — | Toggle-lənə bilən icra xülasəsi göstəricilərinin kataloqu | `executive_digest.py` |
| `EXECUTIVE_DIGEST_WEEKLY_WEEKDAY` | `1` | INTEGER | 1 | 7 | Həftəlik icra xülasəsinin göndərildiyi ISO həftə günü | `executive_digest.py` |
| `EXPORT_CORRECTION_REASON_MIN_LENGTH` | `10` | INTEGER | 10 | 500 | Manual export düzəlişində səbəbin minimum uzunluğu | `export_preflight.py`, `report_export.py` |
| `EXPORT_PERIOD_DELTA_SIGNIFICANT` | `3` | INTEGER | 1 | 1000 | Dövr-üzrə müqayisədə əhəmiyyətli fərq həddi | `export_preflight.py` |
| `EXPORT_STORE_ABSENCE_ANOMALY_PCT` | `15.0` | DECIMAL | 0.1 | 100 | Mağaza üzrə anomal icazəsiz-qayıb həddi (faiz) | `export_preflight.py` |
| `EXPORT_STORE_ANOMALY_MIN_EMPLOYEES` | `3` | INTEGER | 1 | 100 | Mağaza anomaliyası üçün minimum işçi sayı | `export_preflight.py` |
| `FACE_ENROLLMENT_FRAME_COUNT` | `5` | INTEGER | 3 | 15 | Üz qeydiyyatında çəkilən kadr sayı (orta vektor üçün) | `face_control.py`, `face_control.py`, `preview_data.py` |
| `FACE_ENROLLMENT_GRACE_DAYS` | `7` | INTEGER | 1 | 90 | İşə götürüldükdən sonra üz qeydiyyatı üçün verilən möhlət (gün). Möhlət bitəndə işçi BLOKLANMIR — sətir yalnız menecerin «İstisnalar» siyahısında görünür | `face_control.py` |
| `FACE_ENROLLMENT_MIN_QUALITY` | `0.50` | DECIMAL | 0.10 | 0.95 | Üz qeydiyyatı üçün minimum kadr keyfiyyəti | `face_control.py` |
| `FACE_EXEMPTION_MAX_DAYS` | `90` | INTEGER | 1 | 365 | Face Control istisnasının maksimum müddəti (gün) | `face_control.py`, `face_control.py`, `preview_data.py` |
| `FACE_LIVENESS_ACTIONS` | `BLINK,HEAD_TURN,SMILE` | TEXT | — | — | Aktiv liveness hərəkətlərinin kataloqu | `face_control.py` |
| `FACE_LOW_CONFIDENCE_TOLERANCE` | `0.50` | DECIMAL | 0.15 | 0.98 | Tam etibarlı uyğunluğun sərhədi (məsafə vahidi) | `face_control.py`, `root_control.py`, `preview_data.py` |
| `FACE_MATCH_TOLERANCE` | `0.60` | DECIMAL | 0.20 | 0.99 | Üz bənzərlik həddi (məsafə vahidi) | `face_control.py`, `face_duplicates.py`, `root_control.py` (+1) |
| `FACE_MISMATCH_LOCKOUT_THRESHOLD` | `3` | INTEGER | 1 | 10 | Ardıcıl üz uyğunsuzluğu həddi (PIN həddindən ayrı) | `face_control.py` |
| `FACE_REENROLLMENT_REMINDER_MONTHS` | `12` | INTEGER | 1 | 60 | Yenidən qeydiyyat tövsiyəsinin intervalı (ay) | `face_control.py`, `face_control.py`, `profile.py` (+1) |
| `FACE_VERIFICATION_LOG_RETENTION_MONTHS` | `12` | INTEGER | 1 | 60 | Doğrulama jurnalının saxlanma müddəti (ay) | `face_control.py` |
| `FACE_VERIFICATION_MAX_SECONDS` | `5` | INTEGER | 1 | 60 | Gözlənilən maksimum doğrulama vaxtı (saniyə) | `face_control.py` |
| `FIELD_REPORT_AUDIT_INTERVAL_DAYS` | `30` | INTEGER | 1 | 365 | Mağaza auditinin tezliyi (gün) — xatırlatma intervalı | `field_reports.py` |
| `FIELD_REPORT_MAX_PHOTOS` | `10` | INTEGER | 1 | 50 | Bir sahə hesabatına maksimum foto sayı | `field_reports.py`, `field_reports.py`, `preview_data.py` |
| `FIELD_REPORT_MIN_DETAIL_LENGTH` | `10` | INTEGER | 5 | 500 | Hesabat təsvirinin/bağlanma qeydinin minimum uzunluğu (simvol) | `field_reports.py`, `field_reports.py`, `preview_data.py` |
| `FIELD_REPORT_TASK_ASSIGNEE_ROLE` | `MAGAZA_MENECERI` | TEXT | — | — | Düzəliş tapşırığının təyin edildiyi rol (`positions.code`) | `field_reports.py` |
| `FIELD_REPORT_TASK_DEADLINE_DAYS` | `3` | INTEGER | 1 | 30 | Düzəliş tapşırığının möhləti (gün) | `field_reports.py` |
| `FINE_APPEAL_ESCALATION_DAYS` | `3` | INTEGER | 1 | 30 | Cavabsız qalan cərimə etirazı neçə gündən sonra İstisna Motoruna qaldırılsın. İşçinin etiraz vermə pəncərəsi ilə qarışdırılmır — bu, HR-ın cavab müddətidir | `fine_management.py` |
| `FINE_APPEAL_HISTORY_PAGE_SIZE` | `50` | INTEGER | 1 | 1000 | İşçinin cərimə-etirazı tarixçəsinin bir oxunuşda gətirdiyi sətir sayı | `fine_management.py`, `ports.py` |
| `FINE_APPEAL_WINDOW_HOURS` | `72` | INTEGER | 24 | 336 | Cərimə Etiraz Pəncərəsi (saat) | `fine_management.py`, `fine_review.py`, `leave_verification.py` (+3) |
| `FINE_REVIEW_OVERDUE_DAYS` | `30` | INTEGER | 7 | 180 | Cərimə nəşr gözləmə vəziyyətində («Aylıq Cərimə İcmalı») neçə gün qala bilər. Hədd aşılanda cərimə gecikmiş sayılır: işçi onu hələ görməyib, yəni etiraz müddəti də başlamayıb | `fine_review.py` |
| `FORMER_EMPLOYEE_DATA_RETENTION_MONTHS` | `24` | INTEGER | 1 | 120 | Deaktiv işçinin şəxsi sahələri (ad, telefon və s.) neçə ay sonra anonimləşdirilsin. Audit jurnalı bu həddən istisnadır — hüquqi tələb ola bilər, buradan idarə olunmur | `user_management.py` |
| `HEALTH_DB_PING_SLOW_MS` | `500` | INTEGER | 50 | 60000 | DB ping bu müddətdən uzun çəkərsə "yavaş" sayılır (millisaniyə) | `limits.py`, `system_health.py` |
| `HEALTH_DISK_CRITICAL_PERCENT` | `95.0` | DECIMAL | 55 | 100 | Disk doluluğu bu faizi keçəndə kritik vəziyyət | `limits.py`, `system_health.py` |
| `HEALTH_DISK_WARNING_PERCENT` | `85.0` | DECIMAL | 50 | 99 | Disk doluluğu bu faizi keçəndə xəbərdarlıq | `limits.py`, `system_health.py` |
| `HEALTH_HARDWARE_ALERT_COOLDOWN_HOURS` | `12` | INTEGER | 1 | 168 | Aparat-nasazlığı bildirişinin (disk/RAM) eyni mağaza üçün təkrar göndərilməsi arasında minimum müddət | `limits.py`, `composition.py` |
| `HEALTH_MEMORY_CRITICAL_PERCENT` | `95.0` | DECIMAL | 50.0 | 99.9 | Yaddaş (RAM) istifadəsinin KRİTİK həddi (faiz) | `limits.py`, `system_health.py` |
| `HEALTH_MEMORY_WARNING_PERCENT` | `85.0` | DECIMAL | 50.0 | 99.9 | Yaddaş (RAM) istifadəsinin XƏBƏRDARLIQ həddi (faiz). Disk həddi ilə eyni məntiq: 4 GB-lıq kioskda və 32 GB-lıq serverdə eyni faiz tamam fərqli qalıq deməkdir | `limits.py`, `system_health.py` |
| `IMAGE_CACHE_MAX_BYTES` | `268435456` | INTEGER | 16777216 | 8589934592 | Şəkil keşinin disk tavanı (bayt; defolt 256 MB) | `limits.py`, `image_cache.py` |
| `IMAGE_CACHE_TTL_SECONDS` | `2592000` | INTEGER | 3600 | 31536000 | Şəkil keşindəki faylın ömrü (saniyə; defolt 30 gün) | `limits.py`, `image_cache.py` |
| `KIOSK_MAX_RESTARTS_PER_WINDOW` | `5` | INTEGER | 1 | 100 | Pəncərə ərzində icazə verilən yenidən başlatma sayı | `limits.py`, `watchdog.py` |
| `KIOSK_RESTART_BACKOFF_SECONDS` | `2,4,8,16,30` | TEXT | 1 | 3600 | Kiosk yenidən başlatma gözləmə cədvəli (vergüllü; hüdud hər elementə) | `limits.py`, `watchdog.py` |
| `KIOSK_RESTART_WINDOW_MINUTES` | `10` | INTEGER | 1 | 1440 | Kiosk yenidən-başlatma fırtınası pəncərəsi (dəqiqə) | `limits.py`, `watchdog.py` |
| `KIOSK_STORE_PIN_LOCKOUT_MINUTES` | `15` | INTEGER | 1 | 60 | Terminal PIN throttle: pəncərə + kilid müddəti, dəqiqə (SEC-01/SEC-05) | **SQL trigger** — `migrations/075_store_pin_throttle.sql:347` |
| `KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS` | `20` | INTEGER | 5 | 50 | Terminal PIN throttle: pəncərədə icazə verilən ardıcıl uğursuz cəhd sayı (SEC-01/SEC-05) | **SQL trigger** — `migrations/075_store_pin_throttle.sql:347` |
| `LABOR_BREAK_REQUIRED_AFTER_HOURS` | `6` | INTEGER | 0 | 24 | #14 — Neçə saatdan uzun növbədə fasilə məcburi sayılsın. 0 = qayda susur | `labor_compliance.py`, `labor_rules.py` |
| `LABOR_MANDATORY_BREAK_MINUTES` | `60` | INTEGER | 0 | 240 | #14 — Uzun növbədə nəzərdə tutulmalı fasilənin müddəti (dəqiqə). 0 = qayda susur | `labor_compliance.py`, `labor_rules.py` |
| `LABOR_MAX_CONSECUTIVE_WORK_DAYS` | `6` | INTEGER | 0 | 31 | #14 — İstirahət günü olmadan ardıcıl neçə gün işləmək olar. 0 = qayda susur | `labor_compliance.py`, `labor_rules.py` |
| `LABOR_MIN_REST_HOURS` | `12` | INTEGER | 0 | 24 | #14 — İki ardıcıl növbə arasında minimum istirahət (saat). 0 = qayda susur | `labor_compliance.py`, `labor_rules.py` |
| `LATE_TOLERANCE_MINUTES` | `15` | INTEGER | 0 | 120 | Gecikmə Tolerantlığı (dəqiqə) | `morning_check_in.py`, `root_control.py`, `preview_screens.py` |
| `LEAVE_ALLOWANCE_FIXED_MINUTES` | `0` | INTEGER | 0 | 1440 | Sabit güzəşt müddəti — yalnız mənbə FIXED olduqda tətbiq olunur | `root_control.py` |
| `LEAVE_ALLOWANCE_SOURCE` | `LEAVE_TYPE` | TEXT | — | — | İcazə güzəştinin mənbəyi (BR-001): LEAVE_TYPE / FIXED / NONE | `root_control.py`, `preview_screens.py` |
| `LEAVE_TYPE_MAX_DURATION_MINUTES` | `720` | INTEGER | 1 | 1440 | İcazə Növünün tövsiyə olunan müddəti üçün yuxarı hədd (dəqiqə) | `catalogs.py`, `config_repositories.py`, `catalog_admin.py` |
| `LICENSE_BLOCKED_RECHECK_INTERVAL_SECONDS` | `900` | INTEGER | 60 | 86400 | Tətbiq bloklanmış vəziyyətdə yoxlama aralığı (saniyə) | `licensing.py`, `client.py` |
| `LICENSE_CHECK_IN_INTERVAL_SECONDS` | `86400` | INTEGER | 300 | 604800 | Lisenziya sətrinin dövri yoxlama aralığı (saniyə) | `licensing.py`, `client.py` |
| `LICENSE_CLOCK_ROLLBACK_TOLERANCE_SECONDS` | `300` | INTEGER | 30 | 900 | Saatın geri çəkilməsinin manipulyasiya sayılma həddi (saniyə) — tavan SƏRTDİR | `licensing.py`, `state_store.py` |
| `LICENSE_DEFAULT_OFFLINE_GRACE_DAYS` | `14` | INTEGER | 1 | 14 | Qrace dəyəri oxunmadıqda işlənən defolt (gün) | `licensing.py`, `client.py` |
| `LICENSE_EXPIRY_WARNING_DAYS` | `7` | INTEGER | 1 | 90 | Lisenziya müddətinin bitməsinə neçə gün qalanda xəbərdarlıq göstərilsin | `licensing.py`, `client.py` |
| `LICENSE_EXTENSION_DAYS` | `30` | INTEGER | 1 | 365 | Developer Panelindəki "1 Ay Uzat" düyməsinin əlavə etdiyi gün sayı | `licensing.py`, `client.py` |
| `LICENSE_MAX_OFFLINE_GRACE_DAYS` | `14` | INTEGER | 1 | 14 | Offline qrace bandının yuxarı ucu (gün) — DB CHECK-i ilə eyni tavan | `licensing.py`, `client.py` |
| `LICENSE_MIN_OFFLINE_GRACE_DAYS` | `7` | INTEGER | 1 | 14 | Offline qrace bandının aşağı ucu (gün) — DB CHECK-i ilə eyni tavan | `licensing.py`, `client.py` |
| `LICENSE_PAYMENT_REMINDER_OFFSET_DAYS` | `-7,-3,-1,1,7` | TEXT | — | — | Ödəniş xatırlatma cədvəli (gün): mənfi = bitmədən əvvəl, müsbət = sonra | `payment_reminders.py` |
| `LICENSE_RETRY_INTERVAL_SECONDS` | `3600` | INTEGER | 60 | 86400 | Uğursuz lisenziya yoxlamasından sonra növbəti cəhdə qədər gözləmə (saniyə) | `licensing.py`, `client.py` |
| `LOCAL_CLOCK_MANIPULATION_NOTIFY` | `1` | INTEGER | 0 | 1 | Saat manipulyasiyası aşkarlananda HR_Admin-ə bildiriş göndərilsinmi (1/0) | `limits.py`, `composition.py` |
| `LOCAL_CLOCK_MANIPULATION_THRESHOLD_SECONDS` | `60` | INTEGER | 5 | 3600 | PC saatının server vaxtından icazə verilən maksimum fərqi (saniyə) | `limits.py`, `server_time.py` |
| `LUNCH_BREAK_DAILY_COUNT` | `1` | INTEGER | 0 | 10 | Nahar fasiləsi gündə neçə dəfə — aşılma bloklamır, xəbərdarlıq edir | `root_control.py` |
| `LUNCH_BREAK_DURATION_MINUTES` | `60` | INTEGER | 1 | 480 | Nahar fasiləsinin müddəti (dəqiqə) — yalnız məlumatlandırıcı | `root_control.py` |
| `MAX_REGISTERED_DEVICES` | `25` | INTEGER | 1 | 10000 | Eyni vaxtda aktiv ola bilən maksimum cihaz sayı (lisenziya həddi) | `device_registry.py` |
| `MAX_UPLOAD_SIZE_BYTES` | `5242880` | INTEGER | 1048576 | 20971520 | Maksimum şəkil ölçüsü (bayt) | `composition.py`, `root_control.py` |
| `MONTHLY_LEAVE_MINUTES_LIMIT` | `240` | INTEGER | 0 | 1440 | Aylıq İcazə Müddəti Limiti (dəqiqə) | `attrition_risk.py`, `leave_verification.py`, `attrition_rules.py` (+3) |
| `NOTIFY_MAX_ATTEMPTS` | `5` | INTEGER | 1 | 20 | Bu qədər uğursuz cəhddən sonra bildiriş "göndərilməz" sayılır | `limits.py`, `notifier.py` |
| `NOTIFY_MAX_BATCH_SIZE` | `25` | INTEGER | 1 | 500 | Bir dövrdə göndərilən maksimum gözləyən bildiriş | `limits.py`, `notifier.py` |
| `NOTIFY_POLL_INTERVAL_SECONDS` | `120` | INTEGER | 5 | 3600 | Bildiriş növbəsinin dövr aralığı (saniyə) | `limits.py`, `notifier.py` |
| `NOTIFY_RETRY_BACKOFF_MINUTES` | `1,5,15,60,240` | TEXT | 1 | 10080 | Bildiriş cəhdləri arası gözləmə cədvəli (vergüllü; hüdud hər elementə) | `limits.py`, `notifier.py` |
| `NTP_MAX_DRIFT_SECONDS` | `60` | INTEGER | 10 | 300 | TIME_DRIFT_DETECTED həddi (saniyə) | `leave_verification.py`, `morning_check_in.py`, `system_health.py` (+3) |
| `NTP_MAX_ROUND_TRIP_SECONDS` | `2.0` | DECIMAL | 0.1 | 30.0 | Gediş-dönüş gecikməsi bundan böyükdürsə ölçmə etibarsızdır (saniyə) | `limits.py`, `ntp.py` |
| `NTP_POLL_INTERVAL_SECONDS` | `300` | INTEGER | 30 | 86400 | NTP ölçmələri arasındakı aralıq (saniyə) | `limits.py`, `ntp.py` |
| `NTP_QUERY_TIMEOUT_SECONDS` | `3.0` | DECIMAL | 1.0 | 30.0 | Bir SNTP sorğusunun taymautu (saniyə) | `limits.py`, `ntp.py` |
| `NTP_SAMPLE_TTL_SECONDS` | `1800` | INTEGER | 60 | 86400 | Ölçmə bu müddətdən sonra "təzə" sayılmır (saniyə) | `limits.py`, `ntp.py` |
| `OFFLINE_BACKLOG_MAX_ENTRIES` | `500` | INTEGER | 10 | 100000 | Offline buferdə gözləyən yazı sayı bu həddi aşarsa HR-ə xəbərdarlıq gedir. Yaş həddindən MÜSTƏQİLDİR: az sətirlə uzun offline ilə qısa müddətdə çox sətir fərqli nasazlıqlardır | `limits.py`, `backlog.py` |
| `OFFLINE_BACKLOG_MAX_HOURS` | `24` | INTEGER | 1 | 720 | Offline buferdəki ən köhnə yazı bu qədər saatdan artıq gözləyirsə, HR-ə «uzun-müddətli offline» xəbərdarlığı gedir. Giriş (PIN/Face) DAYANMIR — bu, yalnız xəbərdarlıqdır | `limits.py`, `backlog.py` |
| `OFFLINE_BACKLOG_WARNING_COOLDOWN_HOURS` | `12` | INTEGER | 1 | 168 | Eyni mağaza üçün offline xəbərdarlığının təkrar göndərilməsi arasında minimum müddət — hər saat təkrarlanan bildiriş oxunmağı dayandırır | `limits.py`, `backlog.py` |
| `OFFLINE_RETRY_BACKOFF_SECONDS` | `30,120,600` | TEXT | 1 | 86400 | Offline yazı təkrar cəhd cədvəli (vergüllü; hüdud hər elementə) | `limits.py`, `buffer.py`, `upload_queue.py` |
| `OFFLINE_SQLITE_TIMEOUT_SECONDS` | `10.0` | DECIMAL | 1.0 | 120.0 | Offline SQLite kilid gözləmə taymautu (saniyə) | `limits.py`, `buffer.py`, `upload_queue.py` |
| `OFFLINE_SYNC_BATCH_SIZE` | `100` | INTEGER | 1 | 5000 | Offline buferdən bir dövrdə sinxronlaşdırılan yazı sayı | `limits.py`, `sync.py` |
| `OPEN_SHIFT_MAX_CLAIMS_PER_MONTH` | `8` | INTEGER | 1 | 31 | #16 — Bir işçinin bir təqvim ayında götürə biləcəyi açıq növbə sayı | `open_shift_market.py` |
| `OPEN_SHIFT_MAX_LEAD_DAYS` | `30` | INTEGER | 1 | 90 | #16 — Açıq növbə elanı ən çox neçə gün irəli üçün verilə bilər | `open_shift_market.py`, `open_shift.py` |
| `OVERTIME_DAILY_NORM_HOURS` | `8.00` | DECIMAL | 1 | 24 | #15 — Gündəlik norma iş saatı; bundan çoxu `overtime_log`-a norma üstü kimi yazılır | `overtime_tracking.py`, `reporting.py`, `work_norm.py` (+1) |
| `OVERTIME_NOTIFY_THRESHOLD_HOURS` | `1.00` | DECIMAL | 0 | 24 | #15 — Bu hədddən böyük aşım HR_Admin-ə bildiriş doğurur | `overtime_tracking.py` |
| `OVERTIME_WEEKLY_NORM_HOURS` | `40.00` | DECIMAL | 1 | 168 | #15 — Həftəlik (Bazar ertəsi–Bazar) norma iş saatı | `overtime_tracking.py` |
| `PASSWORD_MIN_LENGTH` | `8` | INTEGER | 8 | 128 | Admin-tier şifrənin minimum uzunluğu (simvol) | `limits.py`, `hashing.py` |
| `PERFORMANCE_REVIEW_KPI_CATALOG` | `KEYFIYYET:İş Keyfiyyəti;MEHSULDARLIQ:Məhsuldarlıq;KOMANDA_ISI:Komanda İşi;MUSTERI_XIDMETI:Müştəri Xidməti` | — | — | — | _(seed forması fərqlidir: migrations/029:82 — çoxsətirli kataloq dəyəri)_ KPI KATALOQU — SƏRT SİYAHI KODA YAZILMIR (tapşırığın açıq tələbi). Format: "KOD:Ad;KOD:Ad;..." — `EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS`-in vergüllü siyahı naxışının İKİ SƏVİYYƏLİ variantı (KPI kodu VƏ Azərbaycanca etike | `performance_reviews.py` |
| `PERFORMANCE_REVIEW_PERIOD_TYPE` | `MONTHLY` | TEXT | — | — | #20 — Qiymətləndirmə formasının DEFOLT dövr granulyarlığı: MONTHLY (aylıq) və ya QUARTERLY (rüblük) | `performance_reviews.py` |
| `PIN_LOCKOUT_MINUTES` | `15` | INTEGER | 5 | 60 | PIN lockout müddəti (dəqiqə) | `authentication.py`, `face_control.py`, `hashing.py` (+2) |
| `PIN_MAX_FAILED_ATTEMPTS` | `5` | INTEGER | 3 | 10 | PIN lockout həddi | `authentication.py`, `hashing.py`, `root_control.py` (+1) |
| `PLUGIN_SANDBOX_MAX_OUTPUT_BYTES` | `1048576` | INTEGER | 65536 | 67108864 | Plugin prosesindən oxunan maksimum çıxış (bayt) | `limits.py`, `sandbox.py` |
| `PLUGIN_SANDBOX_TIMEOUT_SECONDS` | `10.0` | DECIMAL | 1.0 | 300.0 | Plugin sandbox icra taymautu (saniyə) | `limits.py`, `sandbox.py`, `plugin_page.py` |
| `POS_MAX_DISCOUNT_PCT_CEILING` | `100` | INTEGER | 0 | 100 | #7 — POS Səlahiyyət Siyasətində işçiyə təyin edilə biləcək maksimum endirim faizinin Root-dan idarə olunan yuxarı tavanı | `pos_threshold.py`, `pos_threshold.py` |
| `REALTIME_POLL_INTERVAL_SECONDS` | `30` | INTEGER | 5 | 3600 | Realtime kanalı polling rejimində sorğu aralığı (saniyə) | `limits.py`, `channel.py`, `app.py` |
| `REALTIME_RECONNECT_BACKOFF_SECONDS` | `5,15,30,60` | TEXT | 1 | 3600 | WebSocket yenidən qoşulma gözləmə cədvəli (vergüllü; hüdud hər elementə) | `limits.py`, `channel.py` |
| `REPORT_RANGE_MAX_DAYS` | `366` | INTEGER | 1 | 1100 | Hesabat export-unda seçilə bilən maksimum tarix aralığı (gün) | `reporting.py` |
| `SALES_POINTS_CURRENCY_PER_POINT` | `100` | DECIMAL | 1 | 100000 | Neçə AZN brutto satış 1 xal qazandırır | `sales_points.py`, `gamification.py` |
| `SALES_POINTS_DISPUTE_WINDOW_HOURS` | `72` | INTEGER | 1 | 8760 | Xal etirazı pəncərəsi (saat) — cərimə pəncərəsindən AYRI parametr | `sales_points.py`, `gamification.py` |
| `SALES_POINTS_RESET_NOTICE_DAYS` | `14` | INTEGER | 1 | 90 | 6 aylıq xal sıfırlanmasından neçə gün əvvəl bildiriş göndərilsin | `sales_points.py`, `gamification.py` |
| `SALES_REVIEW_QUEUE_PAGE_SIZE` | `200` | INTEGER | 1 | 5000 | «Şübhəli Satışlar» növbəsinin bir oxunuşda gətirdiyi sətir sayı | `root_limits.py`, `sales_review_queue.py` |
| `SCHEDULER_LEASE_MINUTES` | `30` | INTEGER | 5 | 720 | İcarənin ömrü (dəqiqə) — ən uzun işin icra müddətindən böyük olmalıdır | `job_runner.py` |
| `SCHEDULER_MAX_ATTEMPTS` | `3` | INTEGER | 1 | 10 | Uğursuz işin ümumi cəhd tavanı | `job_runner.py` |
| `SCHEDULER_NIGHTLY_HOUR` | `3` | INTEGER | 0 | 23 | Gecə işlərinin mağaza yerli saatı (0–23) | `job_runner.py` |
| `SCHEDULER_POLL_INTERVAL_MINUTES` | `15` | INTEGER | 1 | 1440 | Planlayıcının yoxlama aralığı (dəqiqə) | `job_runner.py`, `app.py` |
| `SELF_CORRECTION_REQUEST_MAX_COUNT` | `3` | INTEGER | 1 | 20 | Sayım pəncərəsi ərzində bir işçinin göndərə biləcəyi ən çox öz-düzəliş sorğusu. Hədd aşılanda yeni sorğu RƏDD olunur və işçiyə səbəb göstərilir — HR-a bildiriş gedən mövcud axın dəyişmir | `task_workflow.py` |
| `SELF_CORRECTION_REQUEST_WINDOW_DAYS` | `30` | INTEGER | 1 | 90 | İşçinin öz-düzəliş sorğusunda sui-istifadə tavanının sayım pəncərəsi (gün): bu müddət ərzində göndərilən sorğular sayılır. Tavanın ÖZÜ ayrıca açardır — bu, yalnız «nə vaxt» sualına cavab verir | `task_workflow.py` |
| `SERVER_TIME_MAX_OFFLINE_TRUST_SECONDS` | `14400` | INTEGER | 300 | 604800 | Server ilə əlaqəsiz qalındıqda vaxtın etibarlı sayıldığı maksimum müddət (saniyə) | `limits.py`, `server_time.py` |
| `SERVER_TIME_SYNC_INTERVAL_SECONDS` | `300` | INTEGER | 30 | 86400 | Server vaxtının nə qədər tez-tez soruşulması (saniyə) | `limits.py`, `server_time.py` |
| `SETUP_RECOMMENDED_ADMIN_COUNT` | `2` | INTEGER | 1 | 20 | Tövsiyə olunan minimum Root/CEO hesab sayı — BLOKLAMIR, xəbərdarlıq verir | `root_limits.py`, `first_run_setup.py` |
| `SHIFT_HANDOFF_NOTE_MAX_CHARS` | `1000` | INTEGER | 50 | 5000 | Şift-handoff qeydinin maksimum uzunluğu (simvol). Kiosk ekranının ölçüsü quraşdırmadan-quraşdırmaya dəyişir | `root_limits.py`, `shift_handoff.py` |
| `SHIFT_HANDOFF_VISIBILITY_HOURS` | `12` | INTEGER | 1 | 72 | Handoff qeydi növbəti işçiyə neçə saat ərzində göstərilir. Bundan sonra qeyd köhnədir və göstərilmir (sətir SİLİNMİR) | `root_limits.py`, `shift_handoff.py` |
| `SHIFT_MATRIX_WINDOW_DAYS` | `14` | INTEGER | 1 | 120 | Növbə matrisinin göstərdiyi gün sayı | `root_control.py`, `screen_data.py` |
| `SHIFT_SWAP_HISTORY_PAGE_SIZE` | `50` | INTEGER | 1 | 1000 | İşçinin növbə-dəyişmə tarixçəsinin bir oxunuşda gətirdiyi sətir sayı | `employee_transfer.py`, `shift_scheduling.py`, `ports.py` |
| `SHIFT_SWAP_MAX_LEAD_DAYS` | `90` | INTEGER | 1 | 365 | Növbə dəyişmə sorğusu ən çox neçə gün irəli üçün göndərilə bilər | `root_limits.py`, `shift_scheduling.py` |
| `STAFFING_CAMPAIGN_WEIGHT_MULTIPLIER` | `1.5` | DECIMAL | 1.0 | 5.0 | Kampaniya günlərinin növbə təklifindəki çəkisi. 1.5 = kampaniya günü adi gündən yarım qat çox sayılır; 1.0 çəkini tamamilə söndürür. Kampaniya tarixləri «Kampaniya Dövrləri» bölməsindən daxil edilir | `root_limits.py`, `staffing_pattern.py` |
| `STAFFING_PATTERN_BASED_ON_WEEKS` | `8` | INTEGER | 2 | 52 | #13 — Kadr təklifi neçə həftəlik tarixçəyə baxsın (yalnız KompasOS davamiyyət datası) | `staffing_pattern.py`, `screen_data.py`, `preview_screens.py` |
| `SUPPORT_AUTO_CLOSE_DAYS` | `3` | INTEGER | 1 | 90 | «Həll olundu» müraciət neçə gündən sonra avtomatik bağlansın | `root_limits.py`, `support_chat.py` |
| `SUPPORT_CHAT_LOCKOUT_MINUTES` | `5` | INTEGER | 1 | 60 | Mesaj həddi aşan işçinin dəstək-chatı neçə dəqiqə qiflənir | `root_limits.py` |
| `SUPPORT_CHAT_MAX_MESSAGES_PER_MINUTE` | `20` | INTEGER | 3 | 200 | Bir işçinin dəqiqədə göndərə biləcəyi maksimum dəstək mesajı (v2backlog.md Faza 12.1). Aşılırsa qiflənir. | `root_limits.py` |
| `SUPPORT_FIRST_RESPONSE_SLA_HOURS` | `24` | INTEGER | 1 | 720 | Dəstək müraciətinə ilk cavab üçün hədəf (saat) | `root_limits.py`, `developer_console.py` |
| `SUPPORT_RESOLUTION_SLA_HOURS` | `72` | INTEGER | 1 | 2160 | Dəstək müraciətinin tam həlli üçün hədəf (saat) | `root_limits.py`, `developer_console.py` |
| `SUPPORT_SLA_AT_RISK_RATIO` | `0.75` | DECIMAL | 0.10 | 0.99 | Hədəfin hansı hissəsindən sonra müraciət «risk altında» sayılsın | `root_limits.py`, `developer_console.py` |
| `SUPPORT_THREAD_PAGE_SIZE` | `20` | INTEGER | 1 | 500 | Dəstək widget-inin bir oxunuşda gətirdiyi mövzu sayı | `root_limits.py`, `support_chat.py` |
| `SUPPORT_WAITING_REMINDER_DAYS` | `2` | INTEGER | 1 | 90 | «Gözləmədə» müraciətdə işçiyə neçə gündən sonra xatırlatma getsin | `root_limits.py`, `support_chat.py` |
| `SYNC_CONFLICT_PAGE_SIZE` | `100` | INTEGER | 1 | 2000 | Sinxronizasiya konflikti inbox-unun bir oxunuşda gətirdiyi sətir sayı | `root_limits.py`, `sync_conflicts.py` |
| `TEA_BREAK_DAILY_COUNT` | `2` | INTEGER | 0 | 10 | Çay fasiləsi gündə neçə dəfə — aşılma bloklamır, xəbərdarlıq edir | `root_control.py` |
| `TEA_BREAK_DURATION_MINUTES` | `15` | INTEGER | 1 | 480 | Çay fasiləsinin müddəti (dəqiqə) — yalnız məlumatlandırıcı | `root_control.py` |
| `TELEGRAM_NOTIFY_MODE` | `HAMISI` | TEXT | — | — | Telegram bildiriş rejimi: HAMISI / YALNIZ TƏCİLİ / DEAKTİV (proqramdakı bölməyə müraciət hər halda düşür) | `support_chat.py` |
| `TELEGRAM_POLL_INTERVAL_SECONDS` | `20` | INTEGER | 5 | 3600 | Telegram cavablarının nə qədərdən bir yoxlanması (saniyə) | `root_limits.py`, `app.py` |
| `TELEGRAM_REQUEST_TIMEOUT_SECONDS` | `15` | INTEGER | 5 | 120 | Telegram sorğusunun gözləmə həddi (saniyə) | `root_limits.py`, `telegram.py`, `root_control.py` |
| `UI_CARD_SHADOWS` | `1` | INTEGER | 0 | 1 | Kart kölgələri göstərilsin (1) və ya söndürülsün (0). Zəif maşınlarda söndürmək render yükünü azaldır; ağır kartlarda proqram kölgəni onsuz da öz-özünə söndürür (fps.md FAZA 4). | `composition.py` |
| `UI_LANGUAGE` | `az` | — | — | — | _(seed forması fərqlidir: migrations/104:53 — `SELECT ... 'UI_LANGUAGE', ...` (mötərizəsiz))_ --- Lokallaşdırma (`v2backlog.md` Faza 8.1) ---  Kirayəçi-səviyyəli interfeys dili. DƏYƏR TƏK SÖZDÜR ("az") — açar indi yaradılır ki, ikinci dil gələndə KOD deyil, YALNIZ data dəyişsin: Root seçimi bu açara yazılır, `con | `root_control.py`, `translator.py` |
| `UPDATE_CATALOG_FETCH_LIMIT` | `20` | INTEGER | 1 | 500 | Buraxılış kataloğu sorğusunun oxuduğu sətir tavanı | `limits.py`, `catalog.py` |
| `UPDATE_CHECK_INTERVAL_SECONDS` | `86400` | INTEGER | 300 | 604800 | Yeni buraxılış kataloqunun arxa fon yoxlama aralığı (saniyə) | `updates.py`, `client.py` |
| `UPDATE_DOWNLOAD_TIMEOUT_SECONDS` | `300.0` | DECIMAL | 30.0 | 7200.0 | Yenilənmə paketinin endirilmə taymautu (saniyə) | `limits.py`, `catalog.py` |
| `UPDATE_MAX_PACKAGE_BYTES` | `536870912` | INTEGER | 1048576 | 1073741824 | Quraşdırıcı faylın maksimum ölçüsü (bayt) — diski dolduran fayla qarşı | `updates.py`, `catalog.py`, `publisher.py` |
| `UPDATE_RETRY_INTERVAL_SECONDS` | `7200` | INTEGER | 60 | 86400 | Uğursuz yenilənmə cəhdindən sonra gözləmə (saniyə) | `updates.py`, `client.py` |
| `UPDATE_SIGNED_URL_TTL_SECONDS` | `3600` | INTEGER | 60 | 86400 | İmzalı endirmə linkinin ömrü (saniyə) | `limits.py`, `catalog.py` |
| `UPDATE_UPLOAD_TIMEOUT_SECONDS` | `600.0` | DECIMAL | 30.0 | 7200.0 | Yeni buraxılışın Storage-ə yüklənmə taymautu (saniyə) | `limits.py`, `publisher.py` |
| `UPDATE_VERIFY_TIMEOUT_SECONDS` | `60.0` | DECIMAL | 5.0 | 600.0 | Authenticode imza yoxlamasının taymautu (saniyə) | `limits.py`, `verification.py` |
| `UPLOAD_CLAIM_STALE_AFTER_SECONDS` | `600` | INTEGER | 60 | 86400 | Claim edilmiş yükləmə elementinin köhnəlmə müddəti (saniyə) | `limits.py`, `upload_queue.py` |
| `VERIFICATION_TIMEOUT_MINUTES` | `45` | INTEGER | 5 | 240 | STEP2 / Morning Check-in timeout (dəqiqə) | `leave_verification.py`, `morning_check_in.py`, `root_control.py` (+2) |
| `WORKLOAD_FAIRNESS_MAX_GAP` | `4` | INTEGER | 1 | 60 | Son 30 gündə iki işçinin təyin olunmuş iş günü sayı arasındakı fərq bu həddi aşarsa, «İş-Yükü Ədalətliliyi» widget-ində «fərqli» nişanı alır (v2backlog.md Faza 6.5) | `screen_data.py` |

## 8.3 «Niyə belədir» — `policies.py` şərhləri

**147** açarın yanında qərarın səbəbi yazılıb. Bu, CLAUDE.md
§4-ün əsas üslub qaydasıdır: şərh NƏ-ni yox, NİYƏ-ni izah edir.

### `ADMIN_PANEL_SESSION_ABSOLUTE_TIMEOUT_HOURS`

Defolt: `8`

Mütləq tavan (`ADMIN_PANEL`) — hərəkətsizlik pəncərəsi nə qədər uzansa da bu andan sonra sessiya bitir. SEC-011-in bütün mənası bu iki həddin MÜSTƏQİL olmasıdır (biri "istifadəçi işləyirmi", digəri "nə qədər vaxtdır açıqdır" sualına cavab verir).

### `ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES`

Defolt: `30`

--- SEC-011 sessiya müddətləri (dövrə debatı, SEC-5 audit tapıntısı) --- #  `schema.sql` §17b (`auth_sessions` cədvəlinin şərhi) açıq deyir: "Dəyərlər system_limits-dən oxunur" — sənəd HƏMİŞƏ bunu vəd edib, kod isə sətri heç vaxt yazmamışdı (SEC-5 tapıntısı). ÜÇÜ DƏ ROOT PARAMETRİDİR: müştəridən müştəriyə (bank filialı vs kiçik mağaza) qəbul edilən risk fərqlənir, sabit ədəd bunu koda "yazılı qanuna" çevirərdi.  Hərəkətsizlik pəncərəsi (`ADMIN_PANEL`) — `touch()` bunu `last_seen_at`-ə görə uzadır, `absolute_expiry`-ni ƏSLA aşmır (`entities/auth_session.py`).

### `ANNOUNCEMENT_VISIBILITY_DAYS`

Defolt: `14`

--- #19 Elan (Broadcast) (kompasos11.md Faza 8) ------------------------- #  ROOT PARAMETRİDİR: elanın İşçi Ana Ekranında NEÇƏ GÜN görünəcəyi. Geri çəkmə (`withdraw`) əl ilədir və HƏMİŞƏ mövcuddur, lakin admin unudanda köhnə elan əbədi qalmamalıdır — kiosk ekranı köhnəlmiş göstərişlərlə dolardı. Sətir SİLİNMİR/deaktiv EDİLMİR: yalnız YENİ görüntülənmə dayanır (`is_active`-dan MÜSTƏQİL bir ölçüdür, `Announcement. is_within_visibility_window` başlığına bax).

### `ANNUAL_LEAVE_ACCRUAL_PERIOD`

Defolt: `ANNUAL`

Haqqın QAZANILMA (accrual) dövrü: `ANNUAL` = ilin əvvəlində tam verilir (işə yeni düşəndə işə qəbul tarixinə görə proporsional), `MONTHLY` / `QUARTERLY` = tamamlanmış dövr başına toplanır.

### `ANNUAL_LEAVE_ACCRUAL_RATE_DAYS_PER_PERIOD`

Defolt: `0.00`

Bir accrual dövrünə düşən gün (DƏRƏCƏ). `0` = AVTOMATİK: illik haqq ÷ dövr sayı. Sentinel qəsdəndir və sənədləşdirilib: defolt halda dərəcə baza haqqla HƏMİŞƏ uzlaşır (Root 21-i 24-ə qaldıranda dərəcə də özü dəyişir), lakin qeyri-standart cədvəl lazım olarsa açıq dəyər yazılır.

### `ANNUAL_LEAVE_BASE_ENTITLEMENT_DAYS`

Defolt: `21.00`

--- #28 İLLİK MƏZUNİYYƏT BALANSI (seed: migrations/040) ----------------- #  ON AÇAR DA ƏMƏLİYYAT PARAMETRİDİR, struktur zəmanət DEYİL (CLAUDE.md §5): heç biri anti-fraud, hardlock və ya vəzifə ayrılığı qaydası deyil. İllik məzuniyyət siyasəti ölkə qanunundan, kollektiv müqavilədən və şirkət praktikasından asılıdır — bir kirayəçinin 21 günü digərinin 28 günüdür.  DİQQƏT — BU AÇARLAR GÜNDAXİLİ İCAZƏYƏ AİD DEYİL: `MONTHLY_LEAVE_MINUTES_ LIMIT` (240 dəq.) STEP1/STEP2 axınının aylıq DƏQİQƏ tavanıdır və bura heç bir əlaqəsi yoxdur. Üç ayrı mexanizmin izahı üçün bax `domain/entities/annual_leave.py`

### `ANNUAL_LEAVE_CARRYOVER_DEADLINE_MONTH`

Defolt: `3`

"İSTİFADƏ ET YA İTİR" SON TARİXİ — ay + gün kimi İKİ açar, çünki HR siyasəti həmişə təqvim tarixi kimi ifadə olunur ("31 mart"), gün sayı kimi yox. Ayın uzunluğundan artıq gün nömrəsi (məs. fevralın 31-i) həmin ayın SON gününə sıxılır (bax `AnnualLeavePolicy.carryover_deadline`).

### `ANNUAL_LEAVE_CARRYOVER_MAX_DAYS`

Defolt: `5.00`

Keçən ildən növbəti ilə KÖÇÜRÜLƏ bilən maksimum gün. Tavanı aşan hissə İTİR — mənfi balans YARANMIR (bax `AnnualLeavePolicy.carry_over`).

### `ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY`

Defolt: `1`

--- DEEP-GAP D1: Gündəlik Tabeldə təsdiqlənmiş illik məzuniyyət ---  Təsdiqlənmiş illik məzuniyyət günü Attendance Report-un "faktiki işlənilən gün" sayğacına DÜŞSÜNMÜ? Bu, mühasibatlıq SİYASƏTİDİR: bəzi müəssisə ödənişli məzuniyyəti norma/bonus hesablamasında iş günü kimi sayır, bəzisi YALNIZ fiziki iş günlərini sayır. `AttendanceCountingPolicy` (bax `entities.attendance_sheet`) bu açarı oxuyur. EKRAN ETİKETİ bu açardan ASILI DEYİL — status HƏMİŞƏ "🟣 Məzuniyyətdə"dir və HEÇ VAXT "🔴 İcazəsiz qayıb" olmur (struktur zəmanət, §5-in xaricindədir çünki anti-fraud/hardlock deyil, lakin `derive_statu

### `ANNUAL_LEAVE_DAY_COUNT_MODE`

Defolt: `WORKING_DAYS`

Sorğunun neçə gün SAYILDIĞI: `WORKING_DAYS` (defolt) = Shift Matrix-də istirahət günü olmayan günlər, `CALENDAR_DAYS` = aralıqdakı bütün günlər. Defolt seçimin əsaslandırması `migrations/037`-dəki `deducted_days` şərhindədir və `AnnualLeaveUseCase._deducted_days`-də təkrarlanır.

### `ANNUAL_LEAVE_SENIORITY_PERIOD_YEARS`

Defolt: `5`

Staj əlavəsinin QAYDA FORMASI üç açarla ifadə olunur — məhz ona görə ki, "hər 5 ildə 1 gün, ən çoxu 5 gün" cümləsinin HƏR ÜÇ ədədi şirkətdən şirkətə dəyişir. Tək açar (məs. "bonus_days") formanı kodda dondurardı. Düstur: `min(maks, floor(staj_ili / dövr) * dövr_başına_gün)`.

### `ATTRITION_ATTENDANCE_VIOLATION_WEIGHT`

Defolt: `8`

Eyni pəncərədə hər icazəsiz davamiyyət pozuntusuna verilən bal.

### `ATTRITION_FINE_TREND_WEIGHT`

Defolt: `5`

--- #21 İşdən Çıxma Riski Balı (kompasos11.md Faza 9) ------------------- #  YEDDİSİ DƏ ROOT PARAMETRİDİR (tapşırığın açıq tələbi: "hər siqnalın çəkisi ... bunlar system_limits-də, kod-hardcode DEYİL"). Sinifdə (bax `domain.attrition_rules.AttritionWeights.defaults`) qalan ədəd YALNIZ `system_limits` sətri hələ seed edilməyibsə işə düşən fallback-dır (seed: migrations/030). "Yüksək risk" sayılan bal həddi də BURADADIR — sabit 70/80 kimi bir ədəd Root-un öz müəssisəsinin normal dövriyyə səviyyəsini bilmədən doğru olmazdı.  Son `ATTRITION_WINDOW_MONTHS` ayı iki yarıya bölüb sonuncu yarımdakı cər

### `ATTRITION_HIGH_RISK_THRESHOLD`

Defolt: `70`

Bu bal həddindən (daxil olmaqla) yuxarı "yüksək risk" sayılır və bildiriş zəncirini (Store Manager → HR_Admin) işə salır.

### `ATTRITION_LEAVE_USAGE_WEIGHT`

Defolt: `20`

Cari ay icazə istifadəsinin aylıq limitə (`MONTHLY_LEAVE_MINUTES_LIMIT`) nisbəti 100%-ə çatanda verilən MAKSİMUM bal (nisbətlə xətti miqyaslanır).

### `ATTRITION_NEW_HIRE_RISK_POINTS`

Defolt: `15`

Staj `ATTRITION_NEW_HIRE_THRESHOLD_MONTHS`-dan az olduqda verilən SABİT bal ("onboarding riski") — iki parametr AYRIDIR, çünki müəssisələr "nə qədər bal" və "neçə aya qədər yeni sayılır" suallarını müstəqil tənzimləyir (`LABOR_MANDATORY_BREAK_MINUTES`/`LABOR_BREAK_REQUIRED_AFTER_HOURS` cütü ilə eyni əsaslandırma).

### `ATTRITION_WINDOW_MONTHS`

Defolt: `3`

Cərimə artımı/davamiyyət pozuntusu siqnallarının baxdığı ay sayı — "son 3 ayda cərimə artımı" tapşırığın öz nümunəsidir, lakin ədəd koda yazılmır.

### `BACKUP_MIN_RETENTION_DAYS`

Defolt: `30`

Gecəlik ehtiyat nüsxə: saxlama müddətinin DÖŞƏMƏSİ, faktiki müddət və `pg_dump` taymautu. Döşəmə də parametrdir, çünki müəssisənin daxili saxlama siyasəti spesifikasiyanın 30 günündən UZUN ola bilər; aşağı hüdud (30) miqrasiyada kilidlənib, yəni Root onu 30-dan aşağı SALA BİLMƏZ — spesifikasiya tələbi qorunur.

### `BEHAVIOR_ANOMALY_SIGMA_MULTIPLIER`

Defolt: `2.0`

σ VURUĞU — sapmanın CİDDİYYƏTİNİ dərəcələndirmək üçün: kənarlaşma işçinin ÖZ standart kənarlaşmasının bu qat qədərini keçəndə ciddiyyət bir pillə yuxarı qalxır (statistik cəhətdən "adətdən çıxma" nə qədər ekstremdir). Əsas AÇMA/BAĞLAMA qapısı YENƏ DƏ dəqiqə həddidir — σ yalnız artıq aşkarlanmış anomaliyanın rəngini (LOW→CRITICAL) təyin edir.

### `BEHAVIOR_ANOMALY_THRESHOLD_MINUTES`

Defolt: `45`

Bugünkü check-in baz xəttindən neçə dəqiqə sapanda anomaliya elan edilsin. Spesifikasiyanın açıq tələbi (kompasos11.md Faza 5, addım 2).

### `BEHAVIOR_BASELINE_MIN_SAMPLE_SIZE`

Defolt: `5`

MİNİMUM NÜMUNƏ HƏDDİ — migrations/018 `sample_size` şərhinin açıq tələbi: "3 günlük müşahidədən çıxan baz xətt ilə anomaliya elan etmək yanlış ittihamdır". Bu hədddən az müşahidəsi olan işçi üçün qayda HEÇ NƏ elan etmir (baz xətti yenə də yazılır — yalnız istifadəsi bloklanır).

### `BEHAVIOR_BASELINE_WINDOW_DAYS`

Defolt: `30`

--- #8 İşçi Davranış Baz Xətti (kompasos11.md Faza 5) ---  DÖRDÜ DƏ ROOT PARAMETRİDİR (tapşırığın açıq tələbi). Sinifdə (bax `application.use_cases.behavior_baseline`) qalan ədəd YALNIZ `system_limits` sətri hələ seed edilməyibsə işə düşən fallback-dır (seed: migrations/024).  Baxılan gün sayı — kompasos11.md açıq şəkildə "son 30 günün orta check-in vaxtı" deyir, ona görə defolt 30-dur, lakin Root onu dəyişə bilməlidir (məs. mövsümi mağazada daha qısa pəncərə lazım ola bilər).

### `BEHAVIOR_PAIR_CORRELATION_THRESHOLD`

Defolt: `90`

--- İki-nəfərlik fırıldaqçılıq aşkarlaması (`v2backlog.md` Faza 7) ---  «Davranış-cüt» qaydasının ÜÇ açarı. `..._CORRELATION_THRESHOLD` spesifikasiyanın ÖZ işarələdiyi **ROOT PARAMETRİ**-dir (korrelyasiya- həddi): ortaq iş günlərinin neçə faizində iki işçi `SYNC_MINUTES` içində giriş edirsə, cüt Exception Engine-ə yazılır. Qalan ikisi yalan-pozitivi idarə edir: az ortaq gündən nümunə çıxmaq ittihamdır (`MIN_SHARED_DAYS`, BehaviorAnomalyRule-un min-sample qaydasının analoqu), sinxron pəncərəsi isə «birlikdə giriş» tərifidir.

### `BENCHMARK_OUTLIER_SIGMA_MULTIPLIER`

Defolt: `2.0`

Kritik-Kənar (Outlier) kartının standart-sapma həddi — `BEHAVIOR_ANOMALY_SIGMA_MULTIPLIER` ilə EYNİ statistik məntiq, fərqli domende (mağaza müqayisəsi, işçi baz xətti YOX).

### `BENCHMARK_TREND_MONTHS`

Defolt: `6`

--- #24 Çox-Mağaza Benchmark Dashboard (kompasos11.md Faza 9A) --------- #  İKİSİ DƏ ROOT PARAMETRİDİR (tapşırığın açıq tələbi: "6 ay/2σ hardcode edilməməlidir"). Sinifdə (bax `application.use_cases.multi_store_ benchmark`) qalan ədəd YALNIZ `system_limits` sətri hələ seed edilməyibsə işə düşən fallback-dır (seed: migrations/031).  Zaman-üzrə Trend widget-inin geriyə baxdığı ay sayı.

### `BREAK_GLASS_MAX_DURATION_MINUTES`

Defolt: `120`

 Break-glass fövqəladə giriş. ÜÇ açar, ÜÇ FƏRQLİ sual: * `..._MAX_DURATION_MINUTES` — səlahiyyət NƏ QƏDƏR yaşayır; * `..._APPROVAL_WINDOW_MINUTES` — ikinci-etibarlı şəxs təsdiqi NƏ QƏDƏR müddətdə verməlidir (verməzsə sorğu ölür); * `..._MAX_GRANTS_PER_MONTH` — ayda neçə dəfə. Sonuncu təhlükəsizlik həddidir: break-glass NADİR olmalıdır, tez-tez işlənirsə bu, artıq "fövqəladə hal" deyil, gizli daimi səlahiyyətdir. HEÇ BİRİ struktur zəmanət DEYİL (§5) — zəmanət olan hissə "ikinci şəxs TƏLƏB OLUNUR" və "hər istifadə audit olunur" qaydalarıdır, onlar KODDA sabitdir və Root tərəfindən söndürülə bilm

### `BULK_IMPORT_MAX_ROWS`

Defolt: `300`

--- #29 TOPLU ƏMƏLİYYATLAR (seed: migrations/041) ------------------------ #  İKİSİ DƏ ROOT PARAMETRİDİR, struktur zəmanət DEYİL (CLAUDE.md §5): nə anti-fraud, nə hardlock qaydası — `can_perform_bulk_operations`-un ÖZÜ artıq DELEGABLE hardlock (səviyyə 3) ilə qorunur (migrations/038); bu ikisi YALNIZ əməliyyat həcminin döşəməsidir.  MAKSIMUM FAYL ÖLÇÜSÜ ÜÇÜN AYRI AÇAR QƏSDƏN YOXDUR: mövcud `MAX_UPLOAD_SIZE_BYTES` (defolt 5 MB, `google_drive.MAX_UPLOAD_BYTES` fallback-ının güzgüsü) artıq sübut ŞƏKİLLƏRİ üçün Root-dan idarə olunan döşəmədir; CSV mətn faylı üçün fərqli (adətən daha kiçik) hədd la

### `BULK_IMPORT_PREVIEW_ERROR_LIMIT`

Defolt: `50`

Önizləmə ekranında göstərilən XƏTA sətri sayının tavanı. 300 sətirlik fayldan 250-si səhv poçt formatı ilə uğursuz olsa, ekranın 250 sətri BİRDƏN göstərməsi faydalı DEYİL — HR "ilk N səhv"i görüb faylın ÜMUMİ nasazlığını (məs. səhv ayırıcı seçilib) anlayır və faylı düzəldib YENİDƏN yükləyir. Aqreqat rəqəm (`error_count`) ISƏ HƏMİŞƏ TAM göstərilir — yalnız SƏTİR-SƏTİR siyahı kəsilir.

### `CAMERA_QUEUE_STORE_FILTER_THRESHOLD`

Defolt: `3`

--- G-5/G-6 audit boşluqları (seed: migrations/054) --------------------- #  HƏR İKİSİ GÖRÜNÜŞ PARAMETRİDİR, struktur zəmanət DEYİL (CLAUDE.md §5): nə anti-fraud vəzifə ayrılığına, nə hardlock iyerarxiyasına, nə də dual-control axınına toxunurlar. Heç biri SƏLAHİYYƏT genişləndirmir — ikisi də yalnız ARTIQ icazəli məlumatın necə göstərildiyini təyin edir.  Kamera Operatorunun mağaza süzgəci NEÇƏ MAĞAZADAN SONRA görünsün. Spesifikasiya "3-dən çox" deyir, lakin ədədin özü müəssisədən asılıdır: 21 filiallı şəbəkədə operatorun 6 mağazası ola bilər, kiçik müəssisədə isə 2. Sabit 3 birincidə süzgəci 

### `CRASH_DASHBOARD_TOP_LIMIT`

Defolt: `10`

Çökmə panelinin "ən çox təkrarlanan N qrup" siyahısının uzunluğu.

### `CRASH_MAX_REPORTS_PER_FINGERPRINT`

Defolt: `3`

Eyni çökmə barmaq izi üçün bir sessiyada göndərilən hesabat tavanı.

### `CRASH_WIDESPREAD_INSTALLATION_THRESHOLD`

Defolt: `3`

Çökmə neçə FƏRQLİ quraşdırmada təkrarlananda "kütləvi" sayılsın. Aşağı hüdud 2-dir: 1 yazılsaydı HƏR çökmə kütləvi görünərdi və nişan öz prioritetləşdirmə dəyərini itirərdi (bax `CrashGroup.is_widespread`).

### `DASHBOARD_GRID_COLUMNS`

Defolt: `2`

Panel Qurucusundakı şəbəkənin SÜTUN SAYI. Ekran ölçüsü müəssisədən müəssisəyə dəyişir: baş ofisdəki 27 düymlük monitorda üç sütun rahat oxunur, filialdakı 13 düymlük noutbukda isə iki sütun belə sıxdır. Sabit ədəd birində boş sahə, digərində kəsilmiş başlıq verərdi.  DAR PƏNCƏRƏ BU DƏYƏRDƏN ASILI DEYİL: `LayoutMode.COMPACT` şəbəkəni HƏMİŞƏ tək sütuna yığır (bax `dashboard_layout.collapse_to_single_column`) — yəni Root böyük ədəd yazsa belə dar ekranda düzülüş sınmır.

### `DB_MIGRATION_DRAIN_TIMEOUT_SECONDS`

Defolt: `300`

Baza keçidi (Cloud ↔ Şəxsi server). Hər iki dəyər TEXNİKİ FASİLƏ planlamasına aiddir və müəssisənin iş qrafikindən asılıdır: gecə bağlanan mağaza uzun pəncərə seçə bilər, 24 saat işləyən isə yox.

### `DB_POOL_MIN_SIZE`

Defolt: `1`

PostgreSQL bağlantı hovuzu. ƏN HƏSSAS ÜÇLÜKDÜR: hovuz ölçüsü 0 olsa tətbiq heç bir sorğu edə bilməz. Miqrasiyadakı aralıq (1–32 / 1–64 / 1–300 san) və koddakı klamp məhz buna görə SƏRTDİR.

### `DELAY_FINE_RATE_PER_MINUTE`

Defolt: `0.00`

--- BR-002 ilə əlavə olunan (bax aşağı) ---

### `DEVELOPER_CRASH_ROW_LIMIT`

Defolt: `12`

Developer Panelindəki iki diaqnostika cədvəlinin sətir tavanı. Kəsilmə SƏSSİZ deyil — status sətri "neçəsindən neçəsi göstərilir" sualını cavablandırır. Tətbiq qatındakı `CrashDashboard.top()` defoltundan AYRIDIR: ora "təhlil üçün ən çox təkrarlanan N qrup" deməkdir, bura isə "panel pəncərəsinə neçə sətir sığır" — biri analiz, digəri düzülüş.

### `DEVELOPER_DIRECTORY_STALE_DAYS`

Defolt: `3`

Developer Paneli: quraşdırmanın "səssiz" sayılma həddi.

### `DEVICE_APPROVAL_REQUIRED`

Defolt: `1`

Təsdiq məcburiliyi (1/0). Root söndürsə yeni cihaz DƏRHAL aktiv olur — kiçik müştəri üçün nəzərdə tutulub. Söndürmə RETROAKTİV DEYİL: artıq gözləyən cihazlar avtomatik təsdiqlənmir, çünki onların hansı filiala aid olduğunu sistem BİLMİR (filialı yalnız adam təyin edə bilər).

### `DRIVE_QUOTA_WARNING_RATIO`

Defolt: `0.90`

Google Drive kvota xəbərdarlığı: hansı doluluqda və nə qədər seyrək.

### `DRIVE_TOKEN_REFRESH_MARGIN_SECONDS`

Defolt: `60`

Google Drive API: tokenin vaxtından əvvəl yenilənmə marjası, HTTP taymautu, təkrar cəhd sayı, OAuth razılıq axınının ömrü, sübut şəklinin JPEG keyfiyyəti və növbədə "claim" edilmiş elementin köhnəlmə müddəti. `noqa: S105` — açar ADIDIR, token DEYİL (linter "TOKEN" sözünə reaksiya verir; eyni istisna `storage/drive_api.TOKEN_ENDPOINT`-də də var).

### `DUAL_CONTROL_APPROVAL_TIMEOUT_MINUTES`

Defolt: `480`

: İkinci təsdiq nə qədər gözləyə bilər (M-5). AYRI açardır, çünki : `DUAL_CONTROL_THRESHOLD_MINUTES` "hansı düzəliş təsdiq TƏLƏB EDİR" : sualına, bu isə "təsdiq NƏ QƏDƏR gözləyə bilər" sualına cavab verir — : biri hadisənin ölçüsü, digəri prosesin SLA-sıdır. Bir açara : bağlansaydılar, Root həddi 45-ə qaldıranda gözləmə müddəti də : sükutla dəyişərdi.

### `EMAIL_SMTP_TIMEOUT_SECONDS`

Defolt: `15.0`

SMTP soket taymautu (portlar 587/465 STANDARTDIR — onlar köçürülmür).

### `EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS`

Defolt: `30,14,7`

--- #17 İşçi Sənədləri (kompasos11.md Faza 7) --------------------------- #  ROOT PARAMETRİDİR (tapşırığın açıq tələbi: "bu gün ədədləri hardcode edilməməlidir"). ÜÇ AYRI AÇAR ƏVƏZİNƏ BİR SİYAHI-AÇAR seçildi: üç hədd BİRGƏ bir "xatırlatma cədvəli" təşkil edir (30 → 14 → 7 gün) və ayrı açarlarda Root onları YANLIŞ SIRAYA (məs. FAR=7, NEAR=30) yaza bilərdi — bu, "hansı ədəd hansı pillədir" sualını sükutla pozardı. Tək sətirdə (`"30,14,7"`) Root bir dəfəyə bütöv cədvəli görür və dəyişdirir; format `EXCEPTION_NOTIFY_MIN_SEVERITY` kimi digər `TEXT` limitlərlə eynidir — `min_value`/`max_value` mənas

### `EMPLOYEE_REFERRAL_BONUS_POINTS`

Defolt: `50`

: Faza 3.5 — yeni işçi `referred_by_employee_id` ilə yaradılanda tövsiyə : edən işçiyə yazılan bonus-xal sayı (mövcud `points_ledger`, : `SalesPointsUseCase.award_referral_bonus`). `0` = bonus SÖNDÜRÜLÜB — : sahə yenə doldurulur (kim tövsiyə etdiyi tarixi fakt kimi qalır), : yalnız xal YAZILMIR.

### `ERP_FILE_EXCHANGE_SYNC_INTERVAL_SECONDS`

Defolt: `86400`

Fayl-mübadiləsi tipli 1C serverinin DEFOLT sinxronizasiya dövrü.  NİYƏ AYRICA AÇAR — HTTP/COM üçün belə açar YOXDUR: onların dövrü `erp_servers.sync_interval_seconds` sütunundadır və sxem defolt 300 saniyə verir. Fayl mübadiləsi isə real-vaxt DEYİL (1c.md: "hər gecə bir dəfə sinxronlaşır") — 300 saniyəlik dövr həm mənasız fayl oxumaları yaradar, həm də sağlamlıq görünüşünü yanıldar: `v_erp_server_health` STALE həddini `interval * 3` kimi hesablayır, yəni gecəlik ixracı olan server 15 dəqiqədən sonra "köhnəlmiş" görünərdi.  Dəyər KİRAYƏÇİYƏ görə dəyişir (kimsə gündə iki dəfə ixrac edir), ona gö

### `ERP_MATCH_AMBIGUITY_MARGIN`

Defolt: `0.05`

1C: ad uyğunlaşmasının qərarsızlıq marjası, sinxronizasiya paralelliyi, dövr başına səhifə tavanı, HTTP taymautu və təkrar cəhd sayı.

### `ERP_MATCH_LOW_CONFIDENCE_PERCENT`

Defolt: `50`

«Şübhəli Satışlar» ekranında uyğunluq faizinin XƏBƏRDARLIQ rənginə keçdiyi hədd. `ERP_NAME_MATCH_THRESHOLD` (qəbul həddi) ilə QARIŞDIRILMIR: o, satışın işçiyə BAĞLANIB-bağlanmamasını həll edir, bu isə operatorun gözünə hansı sətrin şübhəli göründüyünü deyir — biri qərar, digəri rəng.

### `ERP_NAME_MATCH_THRESHOLD`

Defolt: `0.87`

Ad-əsaslı fallback uyğunlaşmasının qəbul həddi. AŞAĞI HÜDUD SƏRTDİR (0.70): ondan aşağı "Əliyev Elnur" ↔ "Əliyev Elvin" keçər və satış xalı SƏHV işçiyə yazılardı. Yuxarı hüdud 1.00 = yalnız hərfi bərabərlik.

### `ERP_SYNC_PAGE_SIZE`

Defolt: `500`

1C sinxronizasiyası. Səhifə ölçüsü mağaza PC-sinin yaddaşı və 1C serverinin yükü ilə balanslaşdırılır — 21 filialda eyni ədəd optimal olmaya bilər. (`ERP_SYNC_MAX_PAGES_PER_RUN` DÖVRDƏKİ SƏHİFƏ SAYIDIR, bu isə BİR səhifədəki sənəd sayı — iki fərqli ölçü.)

### `EVIDENCE_THUMBNAIL_MAX_EDGE_PX`

Defolt: `320`

Sübut şəklinin kiçildilmə kənarları (piksel). Drive kvotası, şəbəkə sürəti və ekran ölçüsü quraşdırmadan-quraşdırmaya fərqlənir; kiçik kənar kvotaya qənaət edir, böyük kənar mübahisədə şəklin oxunaqlığını saxlayır — bu balansı Root seçir.

### `EVIDENCE_UPLOAD_POLL_INTERVAL_SECONDS`

Defolt: `120`

Sübut şəkli növbəsinin FON dövrəsi. Hədd DEYİL, ritmdir: cərimə yaradılan anda növbə onsuz da bir dəfə boşaldılır (`FineEntryController._issue`) — bu dövrə yalnız şəbəkə qayıdanda qalanları götürür. Zəif internetli filialda daha seyrək, ofisdə daha sıx ritm seçilə bilər.

### `EVIDENCE_UPLOAD_RETENTION_DAYS`

Defolt: `30`

SAAS-6 — YÜKLƏNMİŞ sübut sətri və HƏLL EDİLMİŞ sinxronizasiya münaqişəsi lokal SQLite-da nə qədər saxlanılır. Hədd DEYİL, SAXLAMA MÜDDƏTİDİR: heç bir əməliyyat bloklanmır, yalnız artıq öz işini görmüş sətir təmizlənir.  NİYƏ HƏR İKİ CƏDVƏL ÜÇÜN TƏK AÇAR: ikisi də EYNİ sualın cavabıdır — «bu terminaldakı diaqnostika izi nə qədər lazımdır?». Ayrı açarlar olsaydı, Root birini dəyişib digərini unudar və eyni diskdə iki fərqli ritmlə böyüyən iki cədvəl qalardı.

### `EXCEPTION_PAGE_SIZE`

Defolt: `200`

--- Vahid İstisna Motoru (#9, kompasos11.md Faza 3) ---  DÖRDÜ DƏ ROOT PARAMETRİDİR. Motorda sabit ədəd QALMIR: hər biri `system_limits`-dən oxunur və `DEFAULT_LIMITS` yalnız DB sətri hələ seed edilməmiş yollar üçün fallback-dır (seed: migrations/022).

### `EXECUTIVE_DIGEST_DEFAULT_FREQUENCY`

Defolt: `DAILY`

--- #30 Planlaşdırılmış İcra Xülasəsi (seed: migrations/042) ------------- #  ÜÇÜ DƏ SİYASƏTDİR, `executive_digest_config` SƏTRİNİN SÜTUNU DEYİL — ətraflı əsaslandırma `domain/value_objects/executive_digest.py` modul başlığındadır ("İKİ HƏQİQƏT MƏNBƏYİ ARASINDAKI SƏRHƏD").  Yeni sətir yaradılanda `frequency` AÇIQ VERİLMƏSƏ tətbiq olunan defolt (`ExecutiveDigestUseCase._resolve_frequency`) — `LEAVE_ALLOWANCE_SOURCE` ilə EYNİ "defolt mənbə konfiqurasiya edilir" naxışı (BR-001, OQ-001).

### `EXECUTIVE_DIGEST_METRIC_CATALOG`

Defolt: `FINE_COUNT,OPEN_EXCEPTION_COUNT,LATE_CHECK_IN_COUNT,OVERTIME_HOURS,TURNOVER_RISK`

Toggle-lənə bilən metrik açarlarının KATALOQU — vergüllü siyahı naxışı `EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS` ilə EYNİDİR (kompas1.md açıq tələbi). `configure()` yalnız BU siyahıdakı açarları qəbul edir; `run()` göndərmə anında YENİDƏN yoxlayır — kataloqdan çıxmış açar mövcud sətirdə sükutla ATLANIR, sətir ÖZÜ pozulmur (Feature Toggle-ın retroaktiv təsir ETMƏMƏSİ qaydası ilə eyni fəlsəfə).

### `EXECUTIVE_DIGEST_WEEKLY_WEEKDAY`

Defolt: `1`

`JobCadence`-də `WEEKLY` YOXDUR (`job_runner.py`: "ÜÇÜNCÜ VARİANT YOXDUR") — HƏFTƏLİK tezlikli xülasə HANSI gün göndərilsin sualının YEGANƏ cavabı budur (ISO həftə günü, 1=Bazar ertəsi..7=Bazar).

### `EXPORT_CORRECTION_REASON_MIN_LENGTH`

Defolt: `10`

Manual düzəlişin səbəb sahəsinin MİNİMUM uzunluğu. DB-də `>= 10` CHECK-i var (migrations/037), lakin o, ABSURD cavabı kəsən DÖŞƏMƏDİR — həqiqi siyasət burada: audit tələbi sərtləşəndə Root onu 10-dan 40-a qaldıra bilməlidir, miqrasiya gözləmədən (`EXCEPTION_REVIEW_NOTE_MIN_LENGTH` ilə eyni naxış). DÖŞƏMƏDƏN AŞAĞI düşmək mümkün deyil: `min_value = 10`.

### `EXPORT_PERIOD_DELTA_SIGNIFICANT`

Defolt: `3`

Dövr-üzrə müqayisədə «ƏHƏMİYYƏTLİ fərq» sayılan hədd (mütləq say). kompas1.md Faza 8, bənd F-in AÇIQ ROOT tələbi. Hədd olmadan ekran hər ±1 fərqi qırmızı göstərərdi və HR onları görməzdən gəlməyə öyrəşərdi.

### `EXPORT_STORE_ABSENCE_ANOMALY_PCT`

Defolt: `15.0`

--- Faza 8 — EXPORT TƏCRÜBƏSİ (seed: migrations/044) --------------------- #  DÖRDÜ DƏ SİYASƏTDİR, struktur zəmanət DEYİL (CLAUDE.md §5): heç biri anti-fraud vəzifə ayrılığına, hardlock-a və ya Self-Escalation Guard-a toxunmur — export axınının HƏSSASLIĞINI tənzimləyir.  «Anomal yüksək icazəsiz-qayıb» faizi. HARDCODE QADAĞANDIR, çünki normal səviyyə quraşdırmadan asılıdır: mövsümi işçi ilə işləyən şəbəkədə 15% adi, sabit heyətli mağazada 5% artıq təhlükə siqnalıdır. Sabit ədəd birinci şəbəkədə hər ay yalançı siqnal, ikincidə isə SÜKUT verərdi.

### `EXPORT_STORE_ANOMALY_MIN_EMPLOYEES`

Defolt: `3`

Anomaliya hesablanması üçün mağazadakı MİNİMUM işçi sayı. Bir nəfərlik filialda tək işçinin bir günlük qayıbı nisbəti 100%-ə qaldırır və qayda hər ay «anomaliya» deyərdi — statistik cəhətdən mənasız siqnal isə bütün doğrulama ekranının etibarını aşındırır (`BEHAVIOR_BASELINE_MIN_SAMPLE_ SIZE` ilə eyni əsaslandırma).

### `FACE_ENROLLMENT_FRAME_COUNT`

Defolt: `5`

Enrollment-də çəkilən KADR SAYI (bənd 11 — çox-kadr orta alma). HARDCODE QADAĞANDIR VƏ BU, TAPŞIRIĞIN AÇIQ TƏLƏBİDİR: ədəd keyfiyyət ilə vaxt arasındakı MÜBADİLƏDİR və doğru nöqtəsi avadanlıqdan asılıdır. Zəif veb-kamerada beş kadrın ortası daha sabitdir; güclü kamerada isə üç kadr eyni nəticəni yarı vaxta verir və 235 işçilik şəbəkədə bu, real fərqdir. Kodda sabit ədəd hər iki quraşdırmanın birində səhv olardı.  BU PARAMETR HEÇ VAXT PERFORMANSA GÖRƏ AVTOMATİK AZALDILMIR (bənd 18-in kritik qaydası): doğrulama yavaşdırsa həll yolu hardware/optimallaşdırma olmalıdır — kadr sayının sükutla endiri

### `FACE_ENROLLMENT_GRACE_DAYS`

Defolt: `7`

UX-7 — işə götürüldükdən sonra üz qeydiyyatı üçün verilən möhlət (gün). BLOKLAMA HƏDDİ DEYİL, GÖRÜNMƏ həddidir: möhlət bitəndə işçiyə heç nə olmur, sətir menecerin «İstisnalar» siyahısına düşür (bax `OverdueFaceEnrollmentRule` — niyə bloklama seçilmədiyi orada yazılıb).

### `FACE_ENROLLMENT_MIN_QUALITY`

Defolt: `0.50`

--- FACE CONTROL — ÜZ TƏSDİQİ (facecontrol.md, seed: migrations/047) ---- #  ONU DA `facecontrol.md`-nin "ROOT PARAMETRİ" işarəli (və ya MƏRKƏZİ TƏLƏBİN əhatə etdiyi) dəyəridir və sənəd onların hardcode edilməsini AÇIQ şəkildə qadağan edir. Heç biri CLAUDE.md §5-dəki struktur zəmanət DEYİL: anti-fraud vəzifə ayrılığına, hardlock iyerarxiyasına və dual-control axınına toxunmurlar — biometrik qatın HƏSSASLIĞINI tənzimləyirlər. Səlahiyyət tərəfi isə struktur zəmanətdir və ayrıca yaşayır (`can_manage_face_exemptions`, hardlock 2).  Enrollment kadrının minimum keyfiyyət balı. HARDCODE QADAĞANDIR, ç

### `FACE_EXEMPTION_MAX_DAYS`

Defolt: `90`

İstisnanın maksimum ömrü (gün, bənd 14). Parametr olmasaydı, "müvəqqəti" istisna sükutla əbədiyə çevrilərdi — təhlükəsizlik aşınmasının ən çox rast gəlinən formasıdır.

### `FACE_LIVENESS_ACTIONS`

Defolt: `BLINK,HEAD_TURN,SMILE`

Aktiv liveness hərəkətlərinin VERGÜLLÜ kataloqu (bənd 6). Kataloq formatı `EXECUTIVE_DIGEST_METRIC_CATALOG` ilə eynidir: Root bir hərəkəti söndürmək üçün onu siyahıdan çıxarır, yeni buraxılış lazım deyil.

### `FACE_LOW_CONFIDENCE_TOLERANCE`

Defolt: `0.50`

Aşağı-etibar həddi (bənd 12) — nəticə BİNAR DEYİL. Bu qiymətlə `FACE_MATCH_TOLERANCE` arasındakı zolaq "icazə ver, amma nişanla" deməkdir. İki AYRI açar lazımdır, çünki tək hədd yalnız keç/keçmə verərdi və Kamera Operatoru sərhəd hallarını heç vaxt görməzdi.

### `FACE_MATCH_TOLERANCE`

Defolt: `0.60`

Bənzərlik həddi (bənd 7) — kitabxananın MƏSAFƏ vahidində (kiçik = daha oxşar). VAHİD SEÇİMİ QƏSDLİDİR: hədd faizə çevrilsəydi, Root-un gördüyü ədədlə kitabxananın cavabı arasında gizli bir çevirmə düsturu oturardı və həmin düstur özü hardcode edilmiş qərara çevrilərdi.

### `FACE_MISMATCH_LOCKOUT_THRESHOLD`

Defolt: `3`

Ardıcıl MISMATCH kilid həddi. PIN-in öz həddindən (`PIN_MAX_FAILED_ ATTEMPTS` = 5) AYRI açardır və bu, qəsdlidir: unudulmuş rəqəm ilə tanınmayan üz eyni ağırlıqda siqnal deyil. Kilidin MÜDDƏTİ üçün YENİ açar yaradılmır — `PIN_LOCKOUT_MINUTES` işlədilir, çünki facecontrol.md bənd 4 lockout mexanizminin təkrar yazılmasını qadağan edir.

### `FACE_REENROLLMENT_REMINDER_MONTHS`

Defolt: `12`

Yenidən-qeydiyyat tövsiyəsinin intervalı (ay, bənd 13). BLOKLAMIR — `MonthlyLeaveUsage` ilə eyni fəlsəfə: xəbərdarlıq göstərilir, iş davam edir. İnsan üzünün nə qədər sürətlə "köhnəldiyi" empirik sualdır.

### `FACE_VERIFICATION_LOG_RETENTION_MONTHS`

Defolt: `12`

Doğrulama jurnalının saxlanma müddəti (ay, bənd 17). Hüquqi tələb yurisdiksiyaya görə dəyişir; sabit ədəd bir müştəridə çox, digərində az olardı. 12 ay mövcud Davranış Anomaliyası aralığından (30 gün) qat-qat genişdir, yəni baseline hesablaması pozulmur.

### `FACE_VERIFICATION_MAX_SECONDS`

Defolt: `5`

Gözlənilən maksimum doğrulama vaxtı (saniyə, bənd 18). YALNIZ hardware diaqnostikasıdır: aşılma System Health Monitor-a xəbərdarlıq yazır və HEÇ VAXT keyfiyyət parametrlərini avtomatik zəiflətmir.

### `FIELD_REPORT_AUDIT_INTERVAL_DAYS`

Defolt: `30`

--- #26+#27 SAHƏ HESABATLARI (seed: migrations/039) --------------------- #  DÖRDÜ DƏ ƏMƏLİYYAT PARAMETRİDİR, struktur zəmanət DEYİL (CLAUDE.md §5): nə anti-fraud, nə hardlock, nə vəzifə ayrılığı. Hər biri şəbəkənin öz iş ritmindən asılıdır — 21 filialı olan kirayəçi ilə tək mağazalı kirayəçinin audit tezliyi eyni ola bilməz.  Mağazanın NEÇƏ GÜNDƏN BİR auditə çəkilməli olduğu. Bu ədəd auditi BLOKLAMIR (gec qalmış mağazada iş dayanmır) — yalnız `FIELD_REPORT_ AUDIT_REMINDER` gecəlik işinin "hansı filial gözdən qaçıb?" sualına cavabıdır. Bloklayıcı olsaydı, bayram/inventar dövründə normal iş day

### `FIELD_REPORT_MAX_PHOTOS`

Defolt: `10`

Bir hesabata əlavə edilə bilən maksimum foto sayı. `photo_refs` `TEXT[]` massivdir və hər element Drive-da BİR fayl deməkdir — tavansız massiv səhvən dövrəyə düşmüş yükləmə ilə kvotanı tək hesabatla yandırardı.

### `FIELD_REPORT_MIN_DETAIL_LENGTH`

Defolt: `10`

Hesabatın təsvirinin (və bağlanma qeydinin) minimum uzunluğu. `migrations/037`-dəki `CHECK (... >= 5)` bu dəyəri ƏVƏZ ETMİR: o, ABSURD sətri kəsən döşəmədir (miqrasiya başlığı bunu açıq yazır), siyasət isə buradadır. İKİ SAHƏ ÜÇÜN TƏK AÇAR qəsdəndir: hər ikisi "nə baş verdi / nə edildi" sualını cavablandırır və Root panelində iki ayrı ədəd saxlamaq eyni qərarı iki yerdə soruşmaq olardı.

### `FIELD_REPORT_TASK_ASSIGNEE_ROLE`

Defolt: `MAGAZA_MENECERI`

Düzəliş tapşırığının hansı ROLA təyin edildiyi (`positions.code`). `migrations/038` başlığı qaydanı yazır: "uğursuz bloklayıcı bənd mağaza rəhbərinə qarşı tapşırıq yaradır". Rol adı KODDA sabit olsaydı, öz struktura (məs. "Filial Direktoru", "Rayon Meneceri") uyğunlaşdırmaq buraxılış tələb edərdi — halbuki `positions` kataloqu onsuz da kirayəçi-spesifik rollara açıqdır. Boş dəyər = tapşırıq hesabatı YAZAN şəxsə qalır (tapşırıqsız qalmaq ən pis haldır).

### `FIELD_REPORT_TASK_DEADLINE_DAYS`

Defolt: `3`

Uğursuz BLOKLAYICI bənddən doğan düzəliş tapşırığının son tarixi (gün). Tapşırıq mövcud Tapşırıq Mühərrikində yaranır (Struktur Qərar B) və `Task.deadline` MƏCBURİDİR — yəni bu ədəd olmadan avtomatik tapşırıq ÜMUMİYYƏTLƏ yaradıla bilməz. Sinifdə sabit kimi yazılsaydı, "vitrin düzümü" ilə "yanğın çıxışının bağlı olması" eyni möhləti alardı.

### `FINE_APPEAL_ESCALATION_DAYS`

Defolt: `3`

: HR-1 — cavabsız cərimə etirazı neçə gün sonra İstisna Motoruna qalxır. : : `FINE_APPEAL_WINDOW_HOURS`-a BAĞLANMADI (xal pəncərəsi ilə eyni : əsaslandırma, yuxarıya bax): pəncərə İŞÇİNİN nə qədər vaxtı olduğunu : deyir, bu isə HR-ın cavabsızlığının nə vaxt PROBLEM sayıldığını. : Root birincisini uzadanda ikincisi sükutla sürüşməməlidir.

### `FINE_REVIEW_OVERDUE_DAYS`

Defolt: `30`

: HR-2 — cərimə nəşr gözləməkdə neçə gün qala bilər.

### `FORMER_EMPLOYEE_DATA_RETENTION_MONTHS`

Defolt: `24`

--- HR Lifecycle v2 (`v2backlog.md` Faza 3.2/3.5) ---  Faza 3.2 — keçmiş (DEAKTİV) işçinin PII sahələrinin (ad, telefon və s.) neçə AY sonra anonimləşdiriləcəyi. `audit_logs` bu həddən İSTİSNADIR (migrations/088 başlığı — hüquqi tələb ola bilər). Gecəlik cron bu müddəti keçmiş, hələ anonimləşdirilməmiş sətirləri tapır (`employees.data_anonymized_at IS NULL`).

### `HEALTH_DISK_WARNING_PERCENT`

Defolt: `85.0`

System Health Monitor hədləri. Disk faizi quraşdırmadan-quraşdırmaya fərqlənir (128 GB SSD-li kiosk ilə 2 TB serverdə "85% doludur" tamam fərqli qalıq yer deməkdir), DB ping həddi isə şəbəkə məsafəsindən asılıdır.

### `HEALTH_HARDWARE_ALERT_COOLDOWN_HOURS`

Defolt: `12`

Aparat-nasazlığı bildirişinin təkrar-susma pəncərəsi (Faza 5.2): `DRIVE_QUOTA_WARNING_COOLDOWN_DAYS` ilə eyni naxış, lakin SAAT vahidli — dolu disk gün ərzində həll olunmalı nasazlıqdır, kvota isə həftələrlə dözə bilər.

### `HEALTH_MEMORY_WARNING_PERCENT`

Defolt: `85.0`

Yaddaş (RAM) hədləri — `v2backlog.md` Faza 5.2. Disk ilə EYNİ səbəbdən Root parametridir: 4 GB RAM-lı kiosk ilə 32 GB-lıq mağaza serverində "85% doludur" tamam fərqli qalıq deməkdir. Disk hədləri ilə EYNİ defoltlar seçilib — ikisi də "faktiki tükənmədən xeyli əvvəl xəbər ver" məntiqindədir və fərqli ədəd seçmək üçün ölçülmüş səbəb yoxdur.

### `KIOSK_RESTART_WINDOW_MINUTES`

Defolt: `10`

Kiosk nəzarətçisi: yenidən-başlatma fırtınasının pəncərəsi, tavanı və artan gözləmə cədvəli.

### `KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS`

Defolt: `20`

--- SEC-01/SEC-05 terminal PIN throttle (dövrə 3-4 audit tapıntısı) --- #  `PIN_MAX_FAILED_ATTEMPTS`/`PIN_LOCKOUT_MINUTES` (yuxarıda) İŞÇİ-BAŞINA sayğacdır və PIN ANONİM olduğu üçün canlı kiosk axınında YAZILMIR (`PinHandshakeUseCase.authenticate()` "heç bir namizədə uyğun gəlmədi" halında HANSI işçinin cəhd etdiyini bilmir — bax `group_a_kiosk.py:364`). Bu İKİ açar AYRI, TERMİNAL-səviyyəli qoruma qatıdır: sayğac `(tenant_id, machine_guid_hash)` cütünə bağlıdır (SEC-05 — `store_id` admin hüququ olmadan dəyişdirilə bilən mühit dəyişənindən gəlir, açar ola bilməzdi, bax `MachineIdentityHash`-in 

### `LABOR_BREAK_REQUIRED_AFTER_HOURS`

Defolt: `6`

Fasilənin MƏCBURİ olduğu hədd (saat). Müddət və hədd AYRI parametrdir, çünki müəssisələr onları müstəqil təyin edir; tək parametr ya hər növbədə xəbərdarlıq verərdi (səs-küy), ya da heç vaxt.

### `LABOR_MANDATORY_BREAK_MINUTES`

Defolt: `60`

Uzun növbədə nəzərdə tutulmalı fasilənin MÜDDƏTİ (dəqiqə).

### `LABOR_MAX_CONSECUTIVE_WORK_DAYS`

Defolt: `6`

İstirahət günü olmadan ardıcıl neçə gün işləmək olar.

### `LABOR_MIN_REST_HOURS`

Defolt: `12`

--- #14 Əmək qanunu xəbərdarlığı (kompasos11.md Faza 6) ---  DÖRDÜ DƏ ROOT PARAMETRİDİR. Qayda BLOKLAMIR, yalnız xəbərdarlıq göstərir (bax `domain.labor_rules` başlığı) — ona görə hədlər "təhlükəsizlik zəmanəti" DEYİL və CLAUDE.md §5-ə görə yerləri məhz `system_limits`-dədir. `LaborLimits.defaults()` yalnız DB sətri hələ seed edilməyibsə işə düşür (seed: migrations/025).  İki ardıcıl növbə arasındakı minimum istirahət (saat). Gecə növbəsi nəzərə alınır: hesablama növbənin BİTMƏ ANINDAN aparılır, bitmə saatından yox.

### `LEAVE_ALLOWANCE_SOURCE`

Defolt: `LEAVE_TYPE`

--- BR-001 ilə əlavə olunanlar (bax aşağı) ---

### `LEAVE_TYPE_MAX_DURATION_MINUTES`

Defolt: `720`

İcazə Növü kataloqunda tövsiyə olunan müddətin tavanı. Sxem CHECK-i DEYİL (DB `default_duration_minutes` üçün belə hədd saxlamır) — bu, kataloq ekranının biznes qaydasıdır: müəssisə tam iş günü (12 saat) əvəzinə daha qısa/uzun tavan seçə bilər.

### `LICENSE_CHECK_IN_INTERVAL_SECONDS`

Defolt: `86400`

Lisenziya klienti (bölmə 8). Yoxlama ritmi kommersiya qərarıdır: sutkalıq dövr 21 filial üçün seçilib, lakin zəif internetli quraşdırmada seyrək, ödəniş gecikməsi olan müştəridə isə sıx ritm lazım ola bilər.

### `LICENSE_CLOCK_ROLLBACK_TOLERANCE_SECONDS`

Defolt: `300`

Saatın geri çəkilməsinin "manipulyasiya" sayılma həddi. TAVANI SƏRTDİR (migrations/033: 30–900 saniyə) — bu, müddət bitməsinin yeganə qoruyucu ölçüsüdür və böyük tolerantlıq onu faktiki söndürərdi: 6 saatlıq tolerantlıq hər gün 6 saat geri çəkilməyə icazə verərdi. Yuxarı hədd 15 dəqiqədir, çünki NTP düzəlişi saniyələrlə ölçülür və yay/qış saatı UTC-də sıçrayış YARATMIR (müqayisə tz-aware UTC anları üzərindədir).

### `LICENSE_EXPIRY_WARNING_DAYS`

Defolt: `7`

Müddətin bitməsinə neçə gün qalanda banner göstərilsin (bloklamır).

### `LICENSE_EXTENSION_DAYS`

Defolt: `30`

Developer Panelindəki "[1 Ay Uzat]" düyməsinin əlavə etdiyi gün sayı — kommersiya şərti (aylıq abunə) dəyişəndə kod buraxılışı gözlənilməməlidir.

### `LICENSE_MIN_OFFLINE_GRACE_DAYS`

Defolt: `7`

Offline qrace aralığı. Bu üç açar `license_tenants.offline_grace_days` CHECK-inin (7–14) GÜZGÜSÜDÜR, onun ƏVƏZİ DEYİL: sütun dəyəri onsuz da CHECK ilə bağlıdır, buradakı sıxma isə oxunan dəyəri həmin bandda saxlayır. Miqrasiyadakı `max_value` 14-də kilidlənib — Root bandı GENİŞLƏNDİRƏ bilməz (DB onsuz da 14-dən böyüyünü qəbul etməz), yalnız DARALDA bilər (daha sərt offline siyasəti).

### `LICENSE_PAYMENT_REMINDER_OFFSET_DAYS`

Defolt: `-7,-3,-1,1,7`

Lisenziya ödənişi xatırlatma cədvəli: MƏNFİ = bitmədən əvvəl, MÜSBƏT = sonra. Vergüllü siyahı naxışı `EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS` ilə eynidir: beş mərhələ BİRGƏ bir cədvəl təşkil edir və ayrı açarlarda Root onları yanlış sıraya yaza bilərdi. `min_value`/`max_value` mənasızdır (mənfi element var), ona görə `TEXT` tipindədir.

### `LOCAL_CLOCK_MANIPULATION_NOTIFY`

Defolt: `1`

Həmin bildirişin açıq/qapalı olması (1/0).  NİYƏ `FeatureModule` DEYİL: modul toggle-ı BİZNES modulunu söndürür və retroaktiv təsir etmir (`CLAUDE.md` §5) — burada isə söndürülən şey bir BİLDİRİŞ KANALIDIR, modul deyil. Ayrıca, aşkarlamanın özü (audit yazısı) bu açardan ASILI DEYİL və söndürülə bilməz: susdurula bilən şey yalnız xəbərdarlığın çatdırılmasıdır, faktın qeydə alınması yox.

### `LOCAL_CLOCK_MANIPULATION_THRESHOLD_SECONDS`

Defolt: `60`

Windows saatının server vaxtından icazə verilən maksimum fərqi. Aşılarsa audit yazısı + HR_Admin bildirişi (fırıldaqçılıq siqnalı), əməliyyat isə BLOKLANMIR — vaxt onsuz da serverdən gəlir.

### `LUNCH_BREAK_DAILY_COUNT`

Defolt: `1`

SAY-HƏDDİ BLOKLAMIR (nahar.md-nin açıq göstərişi): aşılanda yalnız xəbərdarlıq göstərilir, STEP1 davam edir. Eyni fəlsəfə layihədə artıq var — `MonthlyLeaveUsage` (aylıq 240 dəq.) da bloklamır.

### `LUNCH_BREAK_DURATION_MINUTES`

Defolt: `60`

--- NAHAR / ÇAY FASİLƏSİ (nahar.md, seed: migrations/045) --------------- #  DÖRDÜ DƏ ROOT PARAMETRİDİR VƏ BU, TAPŞIRIĞIN AÇIQ TƏLƏBİDİR: Nahar/Çay ümumi İcazə Növləri Kataloqundan (HR_Admin, `can_manage_leave_types`) FƏRQLİ olaraq sistemin təməlindədir və yalnız `can_manage_system_limits` sahibi — mövcud hardlock qaydasına görə YALNIZ Root — dəyişə bilər.  MÜDDƏT PARAMETRLƏRİ CƏRİMƏ DÜSTURUNA QOŞULMUR (nahar.md §MƏNTİQ, bənd 3 — əvvəlcədən verilmiş qərar): `Delay`/`Total` hesablaması mövcud qaydada `LeaveAllowancePolicy`-dən (BR-001) qidalanır. Buradakı dəqiqə yalnız İşçi Ana Ekranındakı «Nah

### `MAX_REGISTERED_DEVICES`

Defolt: `25`

Cihaz qeydiyyatı (DEVICE-1). `INFRA_LIMIT_BOUNDS`-a YAZILMIR: onlar `src/infrastructure/` modul sabitləridir, bunlar isə use case-in biznes qərarlarıdır (lisenziya həddi, təsdiq siyasəti) və `SystemLimits` portu ilə oxunur — `MONTHLY_LEAVE_MINUTES_LIMIT` ilə eyni kateqoriya.

### `NOTIFY_MAX_BATCH_SIZE`

Defolt: `25`

Bildiriş növbəsi: dövr başına paket ölçüsü, cəhd tavanı, cəhdlərarası artan gözləmə cədvəli və dövr aralığı.

### `NTP_POLL_INTERVAL_SECONDS`

Defolt: `300`

NTP ölçmə rejimi. `NTP_MAX_DRIFT_SECONDS` ARTIQ MÖVCUDDUR (yuxarıda) — burada təkrarlanmır; yalnız ölçmənin TEZLİYİ, taymautu, nümunənin köhnəlmə müddəti və qəbul edilən maksimum gediş-dönüş vaxtı əlavə olunur.

### `OFFLINE_BACKLOG_MAX_HOURS`

Defolt: `24`

Uzatılmış offline rejim (`v2backlog.md` Faza 5.1). Yuxarıdakı ÜÇ açar buferin NECƏ işlədiyini deyir (paket, təkrar cəhd, kilid) — bu ÜÇÜ isə "nə vaxt artıq NORMAL deyil" sualına cavab verir və HR-ə xəbərdarlıq göndərir. İKİ ayrı hədd QƏSDƏNDİR: bir kassa səhəri boyu şəbəkəsiz işlə- yən mağaza AZ sətirlə UZUN müddət (yaş həddi), bir günlük inventarizasiya isə QISA müddətdə ÇOX sətir (say həddi) yığır — biri digərini görmür.

### `OFFLINE_SYNC_BATCH_SIZE`

Defolt: `100`

Offline bufer: sinxronizasiya paketi, təkrar cəhd cədvəli və SQLite kilid gözləmə taymautu.

### `OPEN_SHIFT_MAX_CLAIMS_PER_MONTH`

Defolt: `8`

Bir işçinin BİR TƏQVİM AYINDA götürə biləcəyi açıq növbə sayı. Tavan olmasa açıq bazar sükutla "daimi əlavə iş" mexanizminə çevrilərdi: eyni işçi hər elanı tutar, norma üstü saatı (#15) və istirahət qaydası (#14) isə yalnız FAKT baş verdikdən SONRA xəbərdarlıq verərdi.

### `OPEN_SHIFT_MAX_LEAD_DAYS`

Defolt: `30`

--- #16 Açıq Növbə Bazarı (kompasos11.md Faza 6) ---  HƏR İKİSİ ROOT PARAMETRİDİR. `application.use_cases.open_shift_market` sinfindəki sabitlər YALNIZ `system_limits` sətri hələ seed edilməyibsə işə düşən fallback-dır (seed: migrations/027).  Elan neçə gün irəli üçün verilə bilər. Növbə DƏYİŞMƏ sorğusundakı 90 günlük pəncərədən (bax `shift_scheduling.MAX_SWAP_LEAD_DAYS`) qəsdən FƏRQLİDİR: orada işçi ÖZ mövcud gününü dəyişir, burada isə hələ heç kimə aid olmayan slot elan olunur. Üç ay əvvəldən "açıq" qalan elan bazarı yox, planlaşdırılmamış təqvimi göstərərdi — o iş Shift Matrix-indir.

### `OVERTIME_DAILY_NORM_HOURS`

Defolt: `8.00`

--- #15 Norma üstü iş saatlarının izlənməsi (kompasos11.md Faza 6) ---  ÜÇÜ DƏ ROOT PARAMETRİDİR. Norma saatı ƏMƏK QANUNVERİCİLİYİ dəyəridir və kirayəçidən kirayəçiyə (hətta mövsümdən mövsümə) fərqlənə bilər — onu koda yazmaq "8" rəqəmini dəyişdirmək üçün yeni buraxılış tələb edərdi. `application.use_cases.overtime_tracking`-dəki sabitlər YALNIZ `system_limits` sətri hələ seed edilməyibsə işə düşən fallback-dır (seed: migrations/026).  GÜNDƏLİK norma: bir iş gününün neçə saatdan sonra "norma üstü" saydığı.

### `OVERTIME_NOTIFY_THRESHOLD_HOURS`

Defolt: `1.00`

BİLDİRİŞ HƏDDİ — bu hədddən (daxil olmaqla) böyük aşım HR_Admin-ə bildiriş doğurur. Jurnala isə aşımın HAMISI yazılır: hədd yalnız bildiriş kanalının səs-küydən qorunmasıdır (15 dəqiqəlik aşıma görə hər gün e-poçt getsəydi, kanal bir həftədə görməzdən gəlinərdi).

### `OVERTIME_WEEKLY_NORM_HOURS`

Defolt: `40.00`

HƏFTƏLİK norma: gündəlik norma heç vaxt aşılmasa belə, həftədə çox GÜN işləmək aşım yaradır (6 × 7 saat = 42). İki norma bir-birini əvəz etmir, TAMAMLAYIR — ona görə hər ikisi ayrıca parametrdir.

### `PASSWORD_MIN_LENGTH`

Defolt: `8`

--- Faza 10.2 — İNFRASTRUKTUR ƏMƏLİYYAT PARAMETRLƏRİ ------------------- #  AŞAĞIDAKILARIN HAMISI `src/infrastructure/` qatındakı əməliyyat sabitləridir (taymaut, təkrar cəhd, hədd, dövr aralığı). Onlar CLAUDE.md §5-in "struktur təhlükəsizlik zəmanəti" siyahısına DAXİL DEYİL — heç biri anti-fraud, hardlock və ya guard qaydası deyil; hamısı müəssisənin şəbəkəsindən, disk sürətindən və 1C serverinin yükündən asılı olan ƏMƏLİYYAT dəyərləridir. Ona görə yerləri `system_limits`-dədir.  KÖÇÜRMƏ DAVRANIŞI DƏYİŞMİR: hər defolt aşağıda mövcud hardcode dəyərlə HƏRFƏN eynidir. Modul sabitləri `FALLBACK_*

### `PERFORMANCE_REVIEW_KPI_CATALOG`

Defolt: `KEYFIYYET:İş Keyfiyyəti;MEHSULDARLIQ:Məhsuldarlıq;KOMANDA_ISI:Komanda İşi;MUSTERI_XIDMETI:Müştəri Xidməti`

KPI KATALOQU — SƏRT SİYAHI KODA YAZILMIR (tapşırığın açıq tələbi). Format: "KOD:Ad;KOD:Ad;..." — `EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS`-in vergüllü siyahı naxışının İKİ SƏVİYYƏLİ variantı (KPI kodu VƏ Azərbaycanca etiketi birlikdə). Ayrı "KOD" və "ETİKET" açarları RƏDD EDİLDİ: onlar sıra ilə uyğunlaşdırılmalı olardı (n-ci kod → n-ci etiket) və Root iki siyahını fərqli uzunluqda saxlaya bilərdi — sükutla "hansı etiket hansı koda aiddir" sualını pozardı (`EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS`-in eyni əsaslandırması, migrations/028).

### `PERFORMANCE_REVIEW_PERIOD_TYPE`

Defolt: `MONTHLY`

--- #20 Performans Qiymətləndirməsi (kompasos11.md Faza 8) -------------- #  ROOT PARAMETRİ: dövr GRANULYARLIĞI (aylıq/rüblük) — tapşırığın açıq tələbi. Dəyər `PerformanceReviewPeriodType`-a uyğunlaşdırılır; forma bugünkü tarixdən DEFOLT dövr sətrini bu açara görə hesablayır, lakin `performance_reviews.period` sərbəst formatı (illik də) qəbul etməyə davam edir (bax `entities/performance_review.py`).

### `PLUGIN_SANDBOX_TIMEOUT_SECONDS`

Defolt: `10.0`

Plugin sandbox-u: icra taymautu və çıxış tavanı. BUNLAR ETİBAR SİYASƏTİ DEYİL — imza/nəşriyyatçı yoxlaması (fail-closed) toxunulmaz qalır; burada yalnız "nə qədər gözləyək, nə qədər oxuyaq" var.

### `POS_MAX_DISCOUNT_PCT_CEILING`

Defolt: `100`

--- #7 POS Səlahiyyət Siyasəti (kompasos11.md Faza 4, sənədləşdirmə) ---  YEGANƏ ROOT PARAMETRİ: DB `CHECK`-i (migrations/018) 0–100 sxem sərhədidir və dəyişməz; bu açar isə Root-un ONUN DA altında öz biznes siyasətini tətbiq edə biləcəyi ƏLAVƏ tavandır (məs. "heç bir işçiyə 40%-dən çox endirim səlahiyyəti verilməsin"). Defolt 100 = sxem sərhədi ilə eyni, yəni başlanğıcda ƏLAVƏ məhdudiyyət YOXDUR.

### `REALTIME_POLL_INTERVAL_SECONDS`

Defolt: `30`

Realtime kanalı: polling aralığı və yenidən-qoşulma gözləmə cədvəli.

### `REPORT_RANGE_MAX_DAYS`

Defolt: `366`

--- Faza 7 — HESABAT TARİX ARALIĞI (seed: migrations/043) --------------- #  PERFORMANS QORUYUCUSUDUR, struktur zəmanət DEYİL (CLAUDE.md §5): export ekranı `[Tam Ay]`-dan `[Xüsusi Aralıq]`-a genişləndikdə istifadəçi "2020-01-01 – 2030-12-31" yaza bilər. Həmin sorğu 21 filialın 235 işçisi üzrə ~2.5 milyon davamiyyət/plan sətrini bir aqreqasiyada tarayardı və GUI dondurardı.  HARDCODE QADAĞANDIR: hədd quraşdırmadan asılıdır — 3 mağazalı kirayəçi rahatlıqla iki illik aralıq çıxara bilər, 21 mağazalı isə yox. Ona görə ədəd kodda deyil, ROOT sətrindədir.  NİYƏ GÜN, NİYƏ AY: aralıq artıq günlə ifadə

### `SALES_POINTS_CURRENCY_PER_POINT`

Defolt: `100`

--- Faza 10.2 — DOMEN VALUE OBJECT PARAMETRLƏRİ ------------------------ #  AŞAĞIDAKI 22 AÇAR `src/domain/value_objects/` faylarında SABİT ƏDƏD kimi yaşayırdı. Heç biri CLAUDE.md §5-in struktur zəmanətlərinə aid deyil (anti-fraud, SEC-001, hierarchy/self-escalation guard, `HardlockLevel` toxunulmaz qalır) — hamısı müəssisənin şəbəkəsindən, kommersiya şərtindən və ya iş rejimindən asılı ƏMƏLİYYAT/SİYASƏT dəyəridir.  DAVRANIŞ DƏYİŞMİR: hər defolt köçürmədən ƏVVƏLKİ hardcode ilə HƏRFƏN eynidir. Value object-lərdəki sabitlər YERİNDƏ QALIR, lakin artıq ədəd SAXLAMIR — dəyəri `DEFAULT_LIMITS`-dən ox

### `SALES_POINTS_DISPUTE_WINDOW_HOURS`

Defolt: `72`

Xal etirazı pəncərəsi. `FINE_APPEAL_WINDOW_HOURS`-a BAĞLANMADI, AYRI AÇAR verildi — səbəb: (a) sayğaclar FƏRQLİ andan başlayır (xal `awarded_at`-dan, cərimə `publish()`-dan), (b) biri pul kəsintisi, digəri mükafat kursudur və müəssisə pul mübahisəsinə daha uzun müddət verə bilər, (c) bağlansaydı, Root cərimə pəncərəsini dəyişəndə xal pəncərəsi də SÜKUTLA dəyişərdi — ekranda isə yalnız bir sətir görünərdi. Defolt HƏR İKİSİNDƏ 72-dir (bölmə 6: "eyni məntiqlə").

### `SALES_POINTS_RESET_NOTICE_DAYS`

Defolt: `14`

6 aylıq sıfırlanmadan neçə gün əvvəl işçiyə bildiriş gedir. Sıfırlanma TARİXLƏRİ (1 Yanvar / 1 İyul) parametr DEYİL və qalır (bax `gamification` başlığı) — dəyişən yalnız xəbərdarlığın qabaqcadanlığıdır.

### `SALES_REVIEW_QUEUE_PAGE_SIZE`

Defolt: `200`

Ekran səhifə ölçüləri. HAMISININ AŞAĞI HÜDUDU 1-dir: 0 yazılsa siyahı HƏMİŞƏ boş qayıdardı və istifadəçi "məlumat yoxdur" ilə "limit sıfırdır" arasındakı fərqi heç bir ekranda görə bilməzdi.

### `SCHEDULER_LEASE_MINUTES`

Defolt: `30`

İcarənin ömrü (dəqiqə). SEÇİM QAYDASI: ƏN UZUN işin gözlənilən icra müddətindən BÖYÜK olmalıdır. Kiçik olsa, hələ işləyən instansiyanın icarəsi bitər və ikinci terminal EYNİ işi paralel başladar — yəni parametr yanlış seçiləndə qoruma özü yarış yaradır. Ona görə migrations/036 alt hüdudu 5 dəqiqədə saxlayır və `COMMENT` bu riski açıq yazır.

### `SCHEDULER_MAX_ATTEMPTS`

Defolt: `3`

Uğursuz (və ya icraçısı çökmüş) işin ümumi cəhd tavanı. Tavan MƏCBURİDİR: tətbiqi öldürən iş hər dəfə `RUNNING` qalıb icarəsi bitəcək və tavansız planlayıcı terminalı sonsuz yenidən-başlatma döngəsinə salardı (bax `ScheduledJobRun.is_reclaimable`).

### `SCHEDULER_NIGHTLY_HOUR`

Defolt: `3`

Gecə işlərinin MAĞAZA YERLİ saatı (0–23). Dəqiqə YOXDUR və bu qəsdəndir: slot sərhədi hər gün eyni yerdə olmalıdır ki, `scheduled_for` unikal açarı sabit qalsın; "03:17" kimi dəyər heç bir əməliyyat faydası vermir, lakin yay/qış və miqrasiya hesablarını çətinləşdirərdi.

### `SCHEDULER_POLL_INTERVAL_MINUTES`

Defolt: `15`

--- Faza 11 — PLANLANMIŞ İŞ PLANLAYICISI (seed: migrations/036) --------- #  DÖRDÜ DƏ ƏMƏLİYYAT PARAMETRİDİR, struktur zəmanət DEYİL (CLAUDE.md §5): nə anti-fraud, nə hardlock, nə guard qaydası. Hamısı quraşdırmanın RİTMİNƏ aiddir və 21 filialda eyni ola bilməz — gecə bağlanan mağazada ağır iş 03:00-da, 24 saat işləyəndə isə səhərə yaxın planlaşdırıla bilər.  Planlayıcı dövrəsinin YOXLAMA aralığı. Bu, işin nə vaxt işlədiyini DEYİL, "vaxtı çatıbmı?" sualının nə tezliklə verildiyini təyin edir: kiçik dəyər gecikmiş işi tez tutur, böyük dəyər bataryaya/şəbəkəyə qənaət edir.

### `SELF_CORRECTION_REQUEST_WINDOW_DAYS`

Defolt: `30`

--- HR Lifecycle v2 (`v2backlog.md` Faza 4.2) ---  İşçinin öz-düzəliş sorğusu (Kamera/Face Control uyğunsuzluğu). İKİSİ DƏ ROOT PARAMETRİDİR: pəncərə "hansı müddətdə sayılır", tavan isə "həmin müddətdə neçə sorğu icazəlidir" sualına cavab verir — `DUAL_CONTROL_ THRESHOLD_MINUTES`/`..._APPROVAL_TIMEOUT_MINUTES` cütü ilə EYNİ ayırma səbəbi (bir açar «nə vaxt», digəri «nə qədər»).

### `SERVER_TIME_MAX_OFFLINE_TRUST_SECONDS`

Defolt: `14400`

Bu müddətdən uzun server-siz qalmış quraşdırmanın qeydləri «vaxt-dəqiqliyi şübhəli» kimi işarələnir. BLOKLAMA DEYİL — bax `time_integrity.py`.

### `SERVER_TIME_SYNC_INTERVAL_SECONDS`

Defolt: `300`

Server-lövbərli vaxt (TIME-1). NTP açarlarından AYRIDIR və onları ƏVƏZ ETMİR: NTP lokal saatın yanlışlığını ÖLÇÜR, Postgres isə qeydin vaxtını YAZIR. İkisi fərqli tezliklərdə işləyə bilər — NTP şəbəkədən asılıdır, baza sorğusu isə onsuz da açıq bağlantı üzərindən gedir və ucuzdur.

### `SETUP_RECOMMENDED_ADMIN_COUNT`

Defolt: `2`

İlk quraşdırma sihirbazının "ən azı bu qədər admin olsun" TÖVSİYƏSİ. BLOKLAMIR — yalnız xəbərdarlıq göstərir (bax `first_run_setup`), ona görə struktur zəmanət deyil və yeri `system_limits`-dədir.

### `SHIFT_HANDOFF_NOTE_MAX_CHARS`

Defolt: `1000`

--- Sistem davamlılığı (`v2backlog.md` Faza 5.3/5.4) ---  Şift-handoff qeydi: mətn uzunluğu və qeydin növbəti işçiyə NEÇƏ SAAT göstərilməsi. Uzunluq Root parametridir, çünki kiosk ekranının ölçüsü quraşdırmadan-quraşdırmaya dəyişir (10" tablet ilə 24" monitor); görünmə pəncərəsi isə mağazanın növbə uzunluğunu izləyir — 24 saatlıq mağazada 8 saat, gündüz mağazasında 16 saat mənalıdır.

### `SHIFT_MATRIX_WINDOW_DAYS`

Defolt: `14`

--- Faza 10.2 — TƏQDİMAT QATININ (presentation) PARAMETRLƏRİ ----------- #  AŞAĞIDAKI BEŞ AÇAR `src/presentation/` və `src/developer_panel/` altında SABİT ƏDƏD idi: ekranın göstərdiyi pəncərə, fon dövrəsinin ritmi, "zəif uyğunluq" rəng həddi və panel cədvəllərinin sətir tavanı. Heç biri CLAUDE.md §5-in struktur zəmanətlərinə aid deyil — hamısı GÖRÜNÜŞ və ƏMƏLİYYAT dəyəridir, yəni yeri `system_limits`-dədir.  DAVRANIŞ DƏYİŞMİR: hər defolt köçürmədən ƏVVƏLKİ hardcode ilə eynidir; modul sabitləri `FALLBACK_*` adı ilə yerində qalır və dəyərini məhz `DEFAULT_LIMITS`-dən götürür (seed: migrations/03

### `SHIFT_SWAP_HISTORY_PAGE_SIZE`

Defolt: `50`

DB-2 hardcode auditinin tapdığı İKİ sabit (`workflow_repositories.py`).  Onlar digər səhifə ölçülərindən FƏRQLİ formada gizlənmişdi: dəyər repozitoriya metodunun DEFOLT ARQUMENTİ idi (`limit: int = 50`) və çağıran tərəf onu ötürmürdü. Yəni ekranda "səhifə ölçüsü" adlı bir parametr görünmürdü, faktiki hədd isə vardı — işçi 50-dən çox sorğusu olduqda tarixçəsinin qalanını HEÇ BİR yolla görə bilmirdi və bunun limitdən qaynaqlandığını da bilmirdi.

### `SHIFT_SWAP_MAX_LEAD_DAYS`

Defolt: `90`

Növbə DƏYİŞMƏ sorğusu neçə gün irəli üçün göndərilə bilər. Açıq növbə bazarının `OPEN_SHIFT_MAX_LEAD_DAYS` açarından QƏSDƏN AYRIDIR — səbəb həmin açarın şərhindədir (orada işçi ÖZ gününü dəyişir, burada hələ heç kimə aid olmayan slot elan olunur).

### `STAFFING_CAMPAIGN_WEIGHT_MULTIPLIER`

Defolt: `1.5`

--- Kampaniya günlərinin çəkisi (v2backlog.md Faza 6.4) ---  Kampaniya (endirim, satış aksiyası) günlərində mağaza daha çox işçi ilə işləyir. Adi orta bu günləri qalan günlərlə BƏRABƏR sayır, yəni növbəti kampaniyaya hazırlıq təklifi sistematik olaraq AZ göstərir.  Çarpan ROOT PARAMETRİDİR, çünki kampaniyanın yük fərqi biznesə görə kəskin dəyişir: mebel salonunda «Qara Cümə» ikiqat heyət tələb edə bilər, başqa bir şəbəkədə isə fərq cüzidir. `1.0` = çəki söndürülüb (BR-002-nin «defolt sıfırla söndür» naxışının eyni məntiqi, burada neytral element 1-dir).

### `STAFFING_PATTERN_BASED_ON_WEEKS`

Defolt: `8`

--- #13 Tarixi-nümunə əsaslı kadr təklifi (kompasos11.md Faza 6) ---  TAPŞIRIĞIN AÇIQ TƏLƏBİ: "neçə həftəlik tarixçəyə baxılsın" ROOT parametridir. Pəncərənin uzunluğu təklifin keyfiyyətini birbaşa təyin edir (qısa = təsadüfi, uzun = köhnəlmiş), yəni bu, müəssisənin öz mövsümi ritminə görə tənzimlədiyi dəyərdir — koda yazıla bilməz.

### `SUPPORT_AUTO_CLOSE_DAYS`

Defolt: `3`

: Status avtomatikası (tg1.md Faza 6) — ikisi də GÜN ölçüsündədir.

### `SUPPORT_CHAT_MAX_MESSAGES_PER_MINUTE`

Defolt: `20`

--- Dəstək-chat sui-istifadə qorunması (`v2backlog.md` Faza 12.1) ---  Spesifikasiyanın **ROOT PARAMETRİ**-dir («dəqiqədə maksimum mesaj sayı»). Qifləmə müddəti sənəddə AÇIQ yazılmayıb, amma «müvəqqəti məhdudlaşdırılır» ifadəsi müddət olmadan icra edilə bilməz — ona görə ikinci açar da buradadır (`security` təsdiqi, migrations/090 başlığı). Pəncərənin ÖZÜ sabit 1 dəqiqədir və Root-a VERİLMİR — o, tələbin «sözünün mənasıdır» (`_WEEKLY_DEDUPE_GAP_DAYS` kateqoriyası).

### `SUPPORT_FIRST_RESPONSE_SLA_HOURS`

Defolt: `24`

--- Faza 10.2 — TƏTBİQ QATININ (application) PARAMETRLƏRİ -------------- #  AŞAĞIDAKI 15 AÇAR `src/application/use_cases/` altında SABİT ƏDƏD kimi yaşayırdı: SLA hədəfləri, səhifə ölçüləri, xatırlatma cədvəli, növbə dəyişmə pəncərəsi və quraşdırma tövsiyəsi. Heç biri CLAUDE.md §5-in struktur zəmanətlərinə aid deyil (anti-fraud vəzifə ayrılığı, SEC-001, Strict Hierarchy / Self-Escalation Guard, dörd-səviyyəli `HardlockLevel` toxunulmaz qalır) — hamısı xidmət səviyyəsi, ekran həcmi və ya kommersiya ritmi ilə bağlı ƏMƏLİYYAT dəyəridir.  DAVRANIŞ DƏYİŞMİR: hər defolt köçürmədən ƏVVƏLKİ hardcode il

### `SUPPORT_SLA_AT_RISK_RATIO`

Defolt: `0.75`

Hədəfin son neçə hissəsi "risk altında" zolağıdır (0.75 = son 25%). AYRI AÇARDIR, çünki zolağın eni SLA-nın ÖZÜNDƏN müstəqil qərardır: 24 saatlıq hədəfdə 6 saatlıq xəbərdarlıq kifayətdir, 72 saatlıqda isə eyni nisbət 18 saat verir və komanda daha erkən siqnal istəyə bilər.

### `TELEGRAM_NOTIFY_MODE`

Defolt: `HAMISI`

: Telegram bildiriş rejimi — `TelegramNotifyMode` dəyərlərindən biri. : : SƏHİFƏ ÖLÇÜSÜ DEYİL, DAVRANIŞ AÇARIDIR: bu siyahıdakı yeganə mətn : dəyərlərindən biridir və qəsdən buradadır — Root onu digər limitlərlə : EYNİ ekranda görməlidir. Ayrıca «Telegram parametrləri» sahəsinə : qoysaydıq, bot konfiqurasiyası (token/chat) ilə bildiriş SİYASƏTİ : qarışardı: birincisi bağlantıdır, ikincisi seçimdir.

### `UI_CARD_SHADOWS`

Defolt: `1`

--- Render yükü (FPS-1) ---  Kart kölgələri qurulsunmu (1/0). **ROOT PARAMETRİDİR**, çünki qərar MAŞINDAN asılıdır: eyni proqram güclü ofis PC-sində və beş yaşlı kassa PC-sində işləyir və kölgə YALNIZ ikincisində hiss olunan yük yaradır.  NİYƏ HƏLƏ DƏ LAZIMDIR — AVTOMATİK QAPI VARKƏN: `Card.showEvent` yalnız AĞIR kartlardan kölgəni çıxarır (ölçülmüş hədd, bax `primitives.py`). Yüngül kartlarda kölgə QALIR və normal maşında onun qiyməti sıfıra yaxındır — lakin çox zəif GPU-suz maşında hər kiçik effekt də sayılır. Bu açar həmin son halın çıxışıdır; DEFOLT `1`, yəni dizayn dəyişmir.

### `UI_LANGUAGE`

Defolt: `az`

--- Lokallaşdırma (`v2backlog.md` Faza 8.1) ---  Kirayəçi-səviyyəli interfeys dili. DƏYƏR TƏK SÖZDÜR ("az") — açar indi yaradılır ki, ikinci dil gələndə KOD deyil, YALNIZ data dəyişsin: Root seçimi bu açara yazılır, `configure_i18n` isə yeganə oxu nöqtəsidir.

### `UPDATE_CHECK_INTERVAL_SECONDS`

Defolt: `86400`

Avtomatik yenilənmə klienti. Yoxlama/təkrar cəhd ritmi lisenziya ilə eyni səbəbdən parametrdir; paket tavanı isə fail-closed qoruyucudur (diski dolduran nəhəng fayl) — ona görə miqrasiyada 2 GB tavanı var.

### `UPDATE_VERIFY_TIMEOUT_SECONDS`

Defolt: `60.0`

Auto-update: imza yoxlaması, yayım yükləməsi və endirmə taymautları, imzalı linkin ömrü, kataloq sorğusunun sətir tavanı.

### `WORKLOAD_FAIRNESS_MAX_GAP`

Defolt: `4`

--- Analitika genişlənməsi (`v2backlog.md` Faza 6.5) ---  İş-Yükü Ədalətliliyi Göstəricisinin **ROOT PARAMETRİ** (spesifikasiyanın öz işarəsi): son 30 gündə iki işçinin təyin olunmuş iş günü sayı arasındakı fərq bu həddi aşarsa, sətir «fərqli» nişanı alır. Defolt 4: bir həftəlik növbə dövründə hiss edilən ədalətsizlik həddi; daha aşağı qiymət normal planlamada da siqnal verərdi.

---

# FAZA 9 — ASILILIQLAR / KİTABXANALAR (TAM SİYAHI)

**31** asılılıq: **19** istehsalat, **12** inkişaf.

«Kodda istifadə» sütunu `importlib.metadata.packages_distributions()` ilə
hesablanıb — yəni idxal adı ilə paket adı arasındakı bağ TƏXMİN DEYİL,
quraşdırılmış mühitin öz metadatasıdır.

## İstehsalat

| Paket | Versiya | İdxal adı | İstifadə edən modul | Nə üçün |
|---|---|---|---|---|
| `argon2-cffi` | `>=25.1,<26.0` | `argon2` | 1 modul | Şifrə hash-i (Argon2id) — giriş yolunda. |
| `cryptography` | `>=50.0,<51.0` | `cryptography` | 2 modul | Fernet şifrələmə — biometrik vektorlar, Telegram tokeni, ehtiyat nüsxə; `KOMPASOS_FERNET_KEY` ilə. |
| `dlib-bin` | `>=20.0,<21.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `face_recognition` | `>=1.2,<2.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `face_recognition_models` | `>=0.1,<1.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `httpx` | `>=0.28,<0.29` | `httpx` | 6 modul | Xarici HTTP — 1C HTTP servisi, Telegram Bot API, Google Drive, OAuth, auto-update kataloqu. |
| `numpy` | `>=2.4,<3.0` | `numpy` | 2 modul | Kadr massivləri, keyfiyyət/hərəkət statistikası, vektor məsafəsi. |
| `opencv-python-headless` | `>=4.13,<5.0` | `cv2` | 1 modul | Kameradan kadr çəkmə (`cv2.VideoCapture`, Windows-da DirectShow). `headless` QƏSDƏN: adi `opencv-python` öz Qt kitabxanalarını daşıyır və PySide6 plagin yolunu qırır. |
| `openpyxl` | `>=3.1,<4.0` | `openpyxl` | 1 modul | Excel ixracı (aylıq hesabatlar). |
| `Pillow` | `>=12.3,<13.0` | `pil` | 2 modul | Sübut şəkillərinin sıxılması (Drive-a yükləmədən əvvəl). |
| `pydantic` | `>=2.13,<3.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `PySide6` | `>=6.11,<7.0` | `pyside6` | 92 modul | GUI çərçivəsi — bütün təqdimat qatı. `QThreadPool` fon işi, `Signal/Slot` sap-arası körpü, QSS tema sistemi. |
| `PySideSix-Frameless-Window` | `>=0.8.2,<0.9; sys_platform == "win32"` | `qframelesswindow` | 1 modul | _(kod-əsaslı təyinat yazılmayıb)_ |
| `python-dotenv` | `>=1.2,<2.0` | — | — | `.env` yüklənməsi (yalnız skriptlər və dev paneli). |
| `pywin32` | `>=312,<400; sys_platform == "win32"` | `win32com`, `win32api`, `win32gui` | 3 modul | _(kod-əsaslı təyinat yazılmayıb)_ |
| `qtawesome` | `>=1.4.2,<2.0` | `qtawesome` | 1 modul | İkon dəsti (56 ikon) — rəngli, ölçülənən SVG render. |
| `setuptools` | `>=80.10,<81.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `supabase` | `>=2.31,<3.0` | `supabase` | 1 modul | _(kod-əsaslı təyinat yazılmayıb)_ |
| `tenacity` | `>=9.1,<10.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |

## İnkişaf / build

| Paket | Versiya | İdxal adı | İstifadə edən modul | Nə üçün |
|---|---|---|---|---|
| `cyclonedx-bom` | `>=7.3,<8.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `mypy` | `>=2.3,<3.0` | — | — | Strict tip yoxlaması, 411 fayl (DEV). |
| `pip-audit` | `>=2.7,<3.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `pyinstaller` | `>=6.22,<7.0` | — | — | `.exe` paketləmə (`--onedir`) (DEV/BUILD). |
| `pytest` | `>=9.1,<10.0` | — | — | Test icraçısı (DEV). |
| `pytest-asyncio` | `>=1.4,<2.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `pytest-cov` | `>=7.1,<8.0` | — | — | Coverage ölçüsü (DEV). |
| `pytest-qt` | `>=4.5,<5.0` | — | — | Qt widget testləri (DEV). |
| `pytest-timeout` | `>=2.4,<3.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `qt-material` | `>=2.17,<3.0` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |
| `ruff` | `>=0.16.2,<0.17` | — | — | Linter + formatlayıcı (DEV). |
| `types-openpyxl` | `>=3.1` | — | — | _(kod-əsaslı təyinat yazılmayıb)_ |

**Qeyd:** «—» yazılan paketlər ya tranzitiv asılılıqdır (başqa paketin
tələbi), ya da yalnız alət kimi işlədilir (`ruff`, `mypy`) — kodda `import`
edilmir. Bu, əskiklik deyil.

---

# FAZA 10 — TEST ƏHATƏSİ (TAM)

| Ölçü | Say |
|---|---|
| Test faylı | **304** |
| Test funksiyası | **5500** |
| — `tests/unit/` | 293 fayl |
| — `tests/e2e/` | 9 fayl |
| — `tests/integration/` | 2 fayl |

**Tam dəstin ÖLÇÜLMÜŞ nəticəsi:** 6994 keçir, 71 skip, 1 xfail —
`QT_QPA_PLATFORM=offscreen` altında **51 dəqiqə**. (Test FUNKSİYASI 5500,
icra olunan TEST 6994-dür: parametrləşdirilmiş testlər bir funksiyadan
çox halda qaçır.)

**Coverage qapısı:** domen üçün 85% (hazırda 94.22%) —
`pytest tests/unit --cov=src/domain --cov=src/shared --cov=src/infrastructure/security --cov-fail-under=85`.

Təqdimat qatı coverage-dən ÇIXARILMIR (`pyproject.toml` `omit` yalnız
`*/__init__.py`-dır). LAKİN ÖLÇÜLƏN ≠ ÖRTÜLƏN: kontroller qatı 57%-dir və
10 kontroller literal 0%-dir — onlardan 8-i `.commit()` çağıran YAZI yoludur.

## 10.1 Test faylları — nəyi sınayır

| Fayl | Test | Hədəf modul(lar) | Təsvir |
|---|---|---|---|
| `tests\unit\test_erp_pluggable_connectors.py` | 103 | `entities`, `erp`, `interfaces`, `policies`, `use_cases`, `value_objects` | Dəyişdirilə bilən (pluggable) 1C konnektorları — 1c.md. Bu fayl 1c.md-nin gətirdiyi ÜÇ bağlantı növünü və onların ətrafındakı qərarları qapı halına gə |
| `tests\unit\test_persistence_gap_coverage.py` | 89 | `entities`, `persistence`, `plugins`, `security`, `use_cases`, `value_objects` | Repository QƏRARLARI — tərcih, konflikt, dəstək, plugin, nüsxə kataloqu. ───────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_face_control.py` | 87 | `entities`, `policies`, `use_cases`, `value_objects` | Face Control (üz təsdiqi) domen/tətbiq qatının qapıları — `facecontrol.md` Faza 2. BAZA VƏ KİTABXANA LAZIM DEYİL: bütün portlar sahtə obyektlərlə əvəz |
| `tests\unit\test_licensing.py` | 82 | `console`, `entities`, `licensing`, `security`, `use_cases`, `value_objects` | Lisenziya klienti, yerli keş və Developer Paneli — Faza 3.11 testləri. Testlərin ağırlıq mərkəzi `licensing.evaluate()`-dədir: bütün kommersiya riski  |
| `tests\unit\test_annual_leave.py` | 78 | `annual_leave_rules`, `entities`, `policies`, `use_cases`, `value_objects` | İllik Məzuniyyət Balansı (#28) — kompas1.md Faza 4. ────────────────────────────────────────────────────────────────────────────── NƏ YOXLANILIR — VƏ  |
| `tests\unit\test_use_case_gap_coverage.py` | 76 | `entities`, `policies`, `use_cases`, `value_objects` | Tətbiq qatındakı ƏHATƏSİZ QALMIŞ qərar yolları — Faza 5/6 auditi. ────────────────────────────────────────────────────────────────────────────── NİYƏ  |
| `tests\unit\test_controller_gap_coverage.py` | 67 | `background_task`, `controllers`, `entities`, `exceptions`, `policies`, `use_cases` | Kontroller YAZI YOLLARININ əhatəsiz qalmış hissələri — Faza 5/6 auditi. ────────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_phase5_use_cases.py` | 67 | `entities`, `policies`, `use_cases`, `value_objects` | Faza 5/6 use case-lərinin QƏRARLARI — kataloq, tapşırıq, xal, ROOT, istifadəçi. BAZA LAZIM DEYİL: bütün portlar saxta obyektlə əvəz olunur və yalnız " |
| `tests\unit\test_authentication.py` | 66 | `entities`, `security`, `use_cases`, `value_objects` | Autentifikasiya use case testləri (Faza 2.6). |
| `tests\unit\test_notifications.py` | 65 | `notifications`, `value_objects` | E-poçt fallback və anonim crash reporting — Faza 3.12 testləri. İki müstəqil risk yoxlanılır: 1. BİLDİRİŞ İTMƏMƏLİDİR — SMTP bir saat işləmirsə kritik |
| `tests\unit\test_value_objects.py` | 65 | `value_objects` | Domen value object-lərinin testləri (Faza 2.1). |
| `tests\unit\test_export_preflight_screen.py` | 64 | `background_task`, `controllers`, `entities`, `exceptions`, `export_validation`, `policies` | Export təcrübəsinin GUI tərəfi — kompas1.md Faza 8 (A, D, E, F, G). İKİ təbəqə ayrıca yoxlanılır (`test_bulk_operations_screen.py` naxışı): * KÖMƏKÇİ  |
| `tests\unit\test_erp_connector.py` | 62 | `entities`, `erp`, `use_cases`, `value_objects` | Çoxsaylı 1C konnektoru, uyğunlaşma və sync worker testləri (Faza 3.10). Spesifikasiyanın bölmə 6 və 7 tələbləri burada yoxlanılır: * composite matchin |
| `tests\unit\test_report_range_norm.py` | 61 | `entities`, `policies`, `use_cases`, `value_objects`, `work_norm` | Tarix aralığı, dinamik norma və pro-rata — kompas1.md Faza 7. ────────────────────────────────────────────────────────────────────────────── BU FAYLIN |
| `tests\unit\test_field_reports.py` | 58 | `entities`, `policies`, `use_cases`, `value_objects` | Sahə hesabatları (#26 Mağaza Auditi + #27 İnsident) — kompas1.md Faza 3. ───────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_updates_and_backup.py` | 58 | `backup`, `exceptions`, `security`, `updates`, `value_objects` | Avtomatik yenilənmə və gecəlik ehtiyat nüsxə — Faza 3.13 testləri. İki fərqli risk profili yoxlanılır: YENİLƏNMƏ fail-CLOSED — şübhə varsa TƏTBİQ ETMƏ |
| `tests\unit\test_face_control_screen.py` | 57 | `background_task`, `controllers`, `entities`, `exceptions`, `policies`, `screens` | Face Control-un EKRAN qatı — `facecontrol.md` Faza 4. Testlər DÖRD təbəqəni ayrıca yoxlayır: * MENYU qapıları — «GÖRMƏK = SƏLAHİYYƏTİN OLMASI» (Qt təl |
| `tests\unit\test_drive_storage.py` | 56 | `storage`, `value_objects` | Cərimə sübut şəkillərinin Drive-da saxlanması testləri (Faza 3.9). Tələbin 6-cı bölməsindəki ssenarilər burada yoxlanılır: * qovluğun avtomatik yaradı |
| `tests\unit\test_entities.py` | 56 | `entities`, `events`, `value_objects` | Domen aqreqatlarının testləri (Faza 2.2) — vəziyyət maşınları və qaydalar. |
| `tests\unit\test_exception_engine.py` | 55 | `entities`, `exception_rules`, `policies`, `use_cases`, `value_objects` | Vahid İstisna Motorunun (#9, Faza 3) qapıları. BAZA LAZIM DEYİL: bütün portlar sahtə obyektlərlə əvəz olunur. ──────────────────────────────────────── |
| `tests\unit\test_break_parameters.py` | 54 | `controllers`, `persistence`, `policies`, `saga_orchestrator`, `screens`, `theme` | Nahar / Çay fasiləsi — ROOT parametrləri və gündəlik sayğac (nahar.md). ────────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_remaining_gaps.py` | 53 | `entities`, `plugins`, `policies`, `realtime`, `use_cases`, `value_objects` | Son dörd bəndin qərarları — baza keçidi, dashboard, plugin, xatırlatma. Bu fayl spesifikasiyanın ƏN GERİ QAYTARILMAZ əməliyyatlarını qoruyur: yarımçıq |
| `tests\unit\test_export_preflight.py` | 52 | `entities`, `export_validation`, `policies`, `reporting`, `use_cases`, `value_objects` | Export təcrübəsi — kompas1.md Faza 8 (A, D, E, F, G). Testlər ÜÇ təbəqəni ayrıca yoxlayır: * SAF DOMEN qaydaları (`domain/export_validation.py`) — dör |
| `tests\unit\test_fine_review_and_profile.py` | 50 | `entities`, `policies`, `use_cases`, `value_objects` | Aylıq Cərimə İcmalı + İşçi Detal Paneli testləri (qərar dəyişikliyi). Tələbin YOXLAMA bölmələrindəki hər bənd burada yoxlanılır. |
| `tests\unit\test_use_cases.py` | 47 | `entities`, `policies`, `saga_orchestrator`, `use_cases`, `value_objects` | Use case testləri (Faza 2.5) — 3-STEP axını, Saga, NTP, scope, timeout. |
| `tests\unit\test_face_control_schema.py` | 44 | `policies` | `facecontrol.md` Faza 1 — Face Control sxem qatının (miqrasiya 047) qapıları. ──────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_guards.py` | 44 | `entities`, `navigation`, `policies`, `use_cases`, `value_objects` | Guard use case-lərinin və NavigationRegistry-nin testləri (Faza 2.4, 2.8). |
| `tests\unit\test_job_runner.py` | 40 | `policies`, `use_cases`, `value_objects` | Planlanmış iş nüvəsi: icarə, gecikmiş icra, qismən uğur, ağır/yüngül ayrımı. ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_overtime.py` | 40 | `entities`, `policies`, `use_cases`, `value_objects` | Norma üstü iş saatlarının izlənməsi (#15, kompasos11.md Faza 6). SAHTƏLƏR BU FAYLDA YERLİDİR (`tests/fixtures/fakes.py`-a əlavə edilmir): modul üç par |
| `tests\unit\test_recovery_console.py` | 39 | `app`, `composition`, `config`, `controllers`, `persistence`, `screens` | Gizli bərpa konsolu — `Ctrl+Shift+K` (RECOVERY-1 Faza 2). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR  |
| `tests\unit\test_use_case_gap_coverage_second.py` | 39 | `entities`, `policies`, `use_cases`, `value_objects` | İkinci dalğa — istifadəçi idarəetməsi, 1C sihirbazı, dəstək chat-i. Birinci fayl (`test_use_case_gap_coverage.py`) kataloq/növbə/tabel tərəfini bağlad |
| `tests\unit\test_bulk_operations_screen.py` | 38 | `background_task`, `controllers`, `entities`, `exceptions`, `screens`, `shell` | Toplu Əməliyyatlar ekranı və kontrolleri — #29-un GUI tərəfi (kompas1.md Faza 5). Testlər İKİ təbəqəni ayrıca yoxlayır (`test_annual_leave_screen.py`/ |
| `tests\unit\test_fine_review_screen.py` | 38 | `composition`, `controllers`, `entities`, `screens`, `shell`, `theme` | Aylıq Cərimə İcmalı ekranı, kontrolleri və kompozisiya bağlantısı. ────────────────────────────────────────────────────────────────────────────── NİYƏ |
| `tests\unit\test_phase1_field_ops_schema.py` | 38 | — | `kompas1.md` Faza 1 sxem genişlənməsinin (miqrasiya 037) struktur qapıları. ────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_window_chrome.py` | 38 | `screens`, `shell`, `theme`, `widgets` | Pəncərə örtüyü: ikon düymələr, native Aero Snap qatı, tərtibat rejimi. `uxui.md` üç addım tələb edir və bu fayl onların PROQRAMLA yoxlana bilən hissəs |
| `tests\unit\test_encryption.py` | 37 | `exceptions`, `security` | Fernet şifrələmə və açar idarəetməsi testləri (spesifikasiya bölmə 2). |
| `tests\unit\test_onboarding_wizard.py` | 37 | `config` | ONBOARD-FINAL sihirbazının zəmanətləri (Faza 1 + Faza 2). ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TESTL |
| `tests\unit\test_resilience_phase5.py` | 37 | `entities`, `erp`, `offline`, `policies`, `use_cases`, `value_objects` | Sistem davamlılığı — `v2backlog.md` Faza 5 (5.1–5.4). ────────────────────────────────────────────────────────────────────────────── BU QAPININ SUALLA |
| `tests\unit\test_employee_documents.py` | 36 | `document_rules`, `entities`, `use_cases`, `value_objects` | İşçi Sənədləri (#17, kompasos11.md Faza 7) testləri. ────────────────────────────────────────────────────────────────────────────── NƏ YOXLANILIR — VƏ |
| `tests\unit\test_hashing.py` | 36 | `exceptions`, `security` | Argon2id hash-ləmə, pepper və PIN lockout testləri (spesifikasiya bölmə 2). |
| `tests\unit\test_frozen_packaging.py` | 35 | `config`, `data_paths`, `kiosk`, `plugins`, `runtime`, `security` | Paketlənmiş `.exe` rejiminin davranışı (PyInstaller `--onefile --windowed`). ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_sync_conflicts_screen.py` | 35 | `controllers`, `entities`, `screens`, `shell`, `theme`, `use_cases` | Sinxronizasiya konfliktləri ekranı və kontrolleri — G-1 (bölmə 5). ────────────────────────────────────────────────────────────────────────────── NİYƏ |
| `tests\unit\test_device_registry.py` | 34 | `entities`, `policies`, `use_cases`, `value_objects` | Cihaz qeydiyyatı qapısı (DEVICE-1). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR ────────────────────── |
| `tests\unit\test_infrastructure_limits_wiring.py` | 34 | `app`, `composition`, `config`, `controllers`, `entities`, `licensing` | ROOT limitlərinin FAKTİKİ istehlakçıya çatması (Faza 10.2, ikinci dalğa). ──────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_open_shift_market.py` | 34 | `entities`, `policies`, `use_cases`, `value_objects` | #16 Açıq Növbə Bazarı (kompasos11.md Faza 6) — "ilk basan qazanır". BAZA LAZIM DEYİL: bütün portlar sahtə obyektlərlə əvəz olunur. ─────────────────── |
| `tests\unit\test_support_channels.py` | 34 | `entities`, `notifications`, `use_cases`, `value_objects` | CHAT-1 — iki-kanallı dəstək, status sistemi və Telegram (tg1.md Faza 8). Spesifikasiyanın 12 test bəndi burada BİRƏ-BİR yoxlanılır. Sıra da onunla eyn |
| `tests\unit\test_task_and_points_entities.py` | 34 | `entities`, `value_objects` | Tapşırıq və xal aqreqatlarının vəziyyət maşınları — Faza 6. Bu testlər spesifikasiyanın İKİ kritik qaydasını qoruyur: * "rədd olunan tapşırıq yenidən  |
| `tests\unit\test_erp_connection_wizard.py` | 33 | `controllers`, `exceptions`, `screens`, `theme`, `value_objects`, `widgets` | 1C Bağlantı Sihirbazının üç-konnektorlu GUI-si — 1c.md «UX/UI TƏLƏBLƏRİ». ──────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_dashboard_grid.py` | 31 | `entities`, `policies`, `screens`, `theme`, `use_cases`, `value_objects` | Panel Qurucusunda ŞƏBƏKƏ yerləşdirməsi (audit G-5). ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TESTLƏR VAR |
| `tests\unit\test_annual_leave_screen.py` | 30 | `controllers`, `entities`, `exceptions`, `screens`, `shell`, `theme` | İllik məzuniyyət ekranı və kontrolleri — #28-in GUI tərəfi (kompas1.md Faza 4). Testlər İKİ təbəqəni ayrıca yoxlayır: * ekranların ÖZÜ (balans kartı,  |
| `tests\unit\test_design_system.py` | 30 | `entities`, `theme`, `widgets` | Dizayn sistemi — tokenlər, QSS və ikonlar — Faza 4.2. Bu testlər PySide6-SIZ işləyən hissələri yoxlayır (token bütövlüyü, QSS şablonu, statusun xəritə |
| `tests\unit\test_face_infrastructure.py` | 30 | `composition`, `interfaces`, `kiosk`, `security`, `value_objects` | Face Control İNFRASTRUKTUR adapterlərinin qapıları — `facecontrol.md` Faza 3. ──────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_labor_rules.py` | 30 | `entities`, `labor_rules`, `policies`, `use_cases`, `value_objects` | Əmək qanunu xəbərdarlıqlarının testləri (#14, Faza 6). ────────────────────────────────────────────────────────────────────────────── NƏ YOXLANILIR —  |
| `tests\unit\test_staffing_pattern.py` | 30 | `entities`, `policies`, `use_cases`, `value_objects` | Tarixi-nümunə əsaslı kadr təklifinin testləri (#13, Faza 6). ────────────────────────────────────────────────────────────────────────────── BİRİNCİ QA |
| `tests\unit\test_admin_controller_gap_coverage.py` | 29 | `controllers`, `exceptions`, `plugins`, `value_objects` | Plugin və İcazə Matrisi kontrollerlərinin əhatəsiz yolları — Faza 6 auditi. ────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_benchmark_widgets.py` | 29 | `controllers`, `entities`, `policies`, `screens`, `use_cases`, `value_objects` | Çox-Mağaza Benchmark Dashboard testləri (#24, kompasos11.md Faza 9A). ────────────────────────────────────────────────────────────────────────────── B |
| `tests\unit\test_catalogs_and_gamification.py` | 29 | `value_objects` | Kataloq və oyunlaşdırma value object-lərinin qərarları — Faza 5/6. Bu testlər İMPLEMENTASİYANI deyil, SPESİFİKASİYANIN QAYDALARINI qoruyur: soft delet |
| `tests\unit\test_developer_console.py` | 29 | `console`, `use_cases` | Çökmə paneli və dəstək inbox-unun sıralama/SLA qərarları — Faza 6. Bu oxu-modellərin bütün dəyəri PRİORİTETLƏŞDİRMƏDƏDİR: hansı çökmə əvvəl göstərilir |
| `tests\unit\test_field_reports_and_hr_operations_permission_flags.py` | 29 | `entities`, `use_cases`, `value_objects` | kompas1.md Faza 2 — icazə kataloquna əlavə edilən 6 yeni flag (#26-30, HR-D). ──────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_scheduled_job_wiring.py` | 29 | `app`, `composition`, `notifications`, `policies`, `runtime`, `storage` | Planlayıcının BAĞLANTI testləri: qeydiyyat, iki giriş nöqtəsi, çıxış kodu. `test_job_runner.py` NÜVƏNİ yoxlayır (icarə, yarış, slot sərhədi). Bu fayl  |
| `tests\unit\test_user_admin_screen_e2e.py` | 29 | `controllers`, `entities`, `exceptions`, `screens`, `theme`, `use_cases` | `UsersScreen` ↔ `controllers/user_admin.py` + `controllers/user_lifecycle.py` — REAL Qt e2e. ───────────────────────────────────────────────────────── |
| `tests\unit\test_application_root_limits.py` | 27 | `entities`, `policies`, `root_limits`, `use_cases`, `value_objects` | Tətbiq qatı ROOT parametrlərinin qapısı (Faza 10.2, ikinci dalğa). ────────────────────────────────────────────────────────────────────────────── BU F |
| `tests\unit\test_bulk_operations.py` | 27 | `entities`, `policies`, `security`, `use_cases`, `value_objects` | Toplu Əməliyyatlar (#29, kompas1.md Faza 5) — CSV işçi idxalı + mağaza şablonu. ────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_domain_value_object_limits.py` | 27 | `entities`, `policies`, `value_objects` | Domen value object sabitlərinin ROOT-a köçürülməsinin qapısı (Faza 10.2). ──────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_offline_buffer.py` | 27 | `exceptions`, `offline`, `security`, `value_objects` | SQLite offline bufer testləri (Faza 3.5). |
| `tests\unit\test_phase56_gaps.py` | 27 | `entities`, `use_cases`, `value_objects` | Faza 5/6 boşluqlarının testləri — rol idarəetməsi, audit baxışı, dəstək, sync konflikti, backup qapısı, satış növbəsi, ilk quraşdırma və xal düsturu.  |
| `tests\unit\test_role_priority_split.py` | 27 | `entities`, `use_cases`, `value_objects` | `Root` / `CEO` prioritet ayrılığı — domen ↔ DB pariteti (CLAUDE.md §5). ────────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_plugins.py` | 26 | `plugins`, `security` | Plugin sandbox və imza testləri (Faza 2.7). |
| `tests\unit\test_pos_threshold.py` | 26 | `entities`, `policies`, `use_cases`, `value_objects` | #7 POS Səlahiyyət Siyasəti (kompasos11.md Faza 4) — sənədləşdirmə qeydi. BAZA LAZIM DEYİL: bütün portlar sahtə obyektlərlə əvəz olunur. ────────────── |
| `tests\e2e\test_shell_e2e.py` | 25 | `app`, `controllers`, `policies`, `screens`, `shell`, `theme` | Örtük və ekranların uçdan-uca yoxlanması — Faza 4.2. Burada REAL widget-lər qurulur (offscreen platformada) və maketin əsas davranışları təsdiqlənir:  |
| `tests\unit\test_attrition_risk.py` | 25 | `attrition_rules`, `entities`, `policies`, `use_cases`, `value_objects` | İşdən Çıxma Riski Balı (#21, kompasos11.md Faza 9) testləri. ────────────────────────────────────────────────────────────────────────────── BİRİNCİ QA |
| `tests\unit\test_kiosk_face_login.py` | 25 | `controllers`, `screens`, `theme`, `use_cases`, `value_objects` | Kiosk girişi — numpad, «Üzlə daxil ol» və girişin ÖZÜNDƏ üz qapısı. ────────────────────────────────────────────────────────────────────────────── NİY |
| `tests\unit\test_open_shift_controller.py` | 25 | `controllers`, `exceptions`, `screens`, `use_cases`, `value_objects` | Açıq Növbə Bazarının YAZI yolu (`controllers/open_shift.py`, ARCH-04). ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_phase1_schema_extension.py` | 25 | — | Faza 1 sxem genişlənməsinin (miqrasiya 018–020) struktur qapıları. ────────────────────────────────────────────────────────────────────────────── NİYƏ |
| `tests\integration\test_repositories.py` | 24 | `entities`, `persistence`, `use_cases`, `value_objects` | Repository inteqrasiya testləri — REAL PostgreSQL-ə qarşı (Faza 3.3). Bu testlər `DATABASE_URL` təyin edilməyibsə ATLANIR — beləliklə unit test dəsti  |
| `tests\unit\test_employee_documents_controller.py` | 24 | `background_task`, `controllers`, `entities`, `exceptions`, `storage`, `value_objects` | `UsersEmployeeDocumentController` yazı yolu (`controllers/employee_documents.py`, ARCH-04). ────────────────────────────────────────────────────────── |
| `tests\unit\test_fine_management.py` | 24 | `entities`, `use_cases`, `value_objects` | Manual cərimə və 72-saatlıq etiraz testləri (bölmə 4) — Faza 5. |
| `tests\unit\test_infrastructure_root_limits.py` | 24 | `backup`, `config`, `data_paths`, `erp`, `kiosk`, `persistence` | İnfrastruktur ROOT parametrlərinin qapısı (Faza 10.2). ────────────────────────────────────────────────────────────────────────────── BU FAYL NƏYİ QOR |
| `tests\unit\test_performance_reviews.py` | 24 | `entities`, `policies`, `shell`, `use_cases`, `value_objects` | #20 Performans Qiymətləndirməsi — kompasos11.md Faza 8. BAZA LAZIM DEYİL: bütün portlar sahtə obyektlərlə əvəz olunur. ─────────────────────────────── |
| `tests\unit\test_release_publisher.py` | 24 | `console`, `updates`, `value_objects` | Buraxılışın yayımlanması — `ReleasePublisher` (Developer Paneli, service_role). Ən vacib test `test_yukleme_ugursuz_olarsa_kataloqa_setir_dusmur`-dur: |
| `tests\unit\test_executive_digest.py` | 23 | `entities`, `use_cases`, `value_objects` | Planlaşdırılmış İcra Xülasəsi (#30, kompas1.md Faza 6). ────────────────────────────────────────────────────────────────────────────── NƏ YOXLANILIR — |
| `tests\unit\test_offboarding_checklist.py` | 23 | `entities`, `use_cases`, `value_objects` | İşdən çıxma checklist-i — entity + `EmployeeOffboardingChecklistUseCase` + `ChecklistItemTemplateUseCase` (`v2backlog.md` Faza 3.4). ───────────────── |
| `tests\unit\test_root_control_screen_e2e.py` | 23 | `config`, `controllers`, `policies`, `screens`, `theme`, `use_cases` | `RootControlScreen` ↔ `controllers/root_control.py` — REAL Qt e2e sınaqları. ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_shift_scheduling.py` | 23 | `entities`, `policies`, `use_cases`, `value_objects` | Növbə planlaması və dəyişmə sorğusu testləri (bölmə 3) — Faza 5. |
| `tests\unit\test_startup_failure_handling.py` | 23 | `app`, `background_task`, `composition`, `config`, `controllers`, `exceptions` | Başlanğıc nasazlıqları — ÜÇ hal, ÜÇ ayrı davranış (DB-4 Faza 4). ────────────────────────────────────────────────────────────────────────────── NƏYİ Q |
| `tests\unit\test_timekeeping.py` | 23 | `timekeeping` | Saat və NTP sürüşmə nəzarətçisi testləri (Faza 3.4). |
| `tests\unit\test_field_report_screen.py` | 22 | `controllers`, `entities`, `exceptions`, `screens`, `shell`, `theme` | Sahə hesabatı ekranı və kontrolleri — #26+#27-nin GUI tərəfi (kompas1.md Faza 3). Testlər İKİ təbəqəni ayrıca yoxlayır: * ekranın ÖZÜ (üç vəziyyətli c |
| `tests\unit\test_reporting.py` | 22 | `entities`, `reporting`, `use_cases`, `value_objects` | Aylıq hesabat mühərriki və LOCK MEXANİZMİ — Faza 6. Bu faylın MƏRKƏZİ testi `test_fine_inside_the_appeal_window_is_excluded`-dır: spesifikasiya həmin  |
| `tests\unit\test_security_hardening.py` | 22 | `persistence`, `storage`, `use_cases`, `value_objects`, `widgets` | Təhlükəsizlik auditindən sonra bağlanan boşluqların reqressiya testləri. Hər test BİR konkret hücum girişini təsvir edir və onun artıq zərərsiz olduğu |
| `tests\unit\test_announcements.py` | 21 | `entities`, `policies`, `shell`, `use_cases`, `value_objects` | #19 Elan (Broadcast) — kompasos11.md Faza 8. BAZA LAZIM DEYİL: bütün portlar sahtə obyektlərlə əvəz olunur. ────────────────────────────────────────── |
| `tests\unit\test_behavior_baseline.py` | 21 | `entities`, `exception_rules`, `policies`, `use_cases`, `value_objects` | İşçi Davranış Baz Xətti (#8, kompasos11.md Faza 5) — hesablama + qayda. BAZA LAZIM DEYİL: bütün portlar sahtə obyektlərlə əvəz olunur (bu faylda YERLİ |
| `tests\unit\test_catalog_screen_e2e.py` | 21 | `controllers`, `exceptions`, `screens`, `theme`, `value_objects`, `widgets` | `CatalogScreen` (İş Rejimləri / Cərimə Növləri / İcazə Növləri) ↔ `CatalogAdminController` — REAL Qt e2e sınaqları. ────────────────────────────────── |
| `tests\unit\test_config_repositories.py` | 21 | `persistence`, `value_objects` | Konfiqurasiya repository-lərinin qərarları — Faza 5. BAZA LAZIM DEYİL: bağlantı saxta obyektlə əvəz olunur və yalnız QƏRARLAR yoxlanılır — sətir yoxdu |
| `tests\unit\test_race_condition_guards.py` | 21 | `entities`, `persistence`, `storage`, `use_cases`, `value_objects` | Yarış vəziyyəti (race condition) qapaqlarının testləri. Sərhəd-hal auditi altı boşluq aşkarladı; bu modul onlardan İKİSİNİ əhatə edir: * Sübut şəkli n |
| `tests\unit\test_shift_matrix_work_mode.py` | 21 | `controllers`, `exceptions`, `policies`, `screens`, `theme`, `value_objects` | Shift Matrix-in İŞ REJİMİ seçicisi — kompas1.md Faza 7, bənd 4. Testlər İKİ təbəqəni ayrıca yoxlayır (`test_exception_screen.py` naxışı): * ekranın ÖZ |
| `tests\unit\test_drive_connection_screen_e2e.py` | 20 | `app`, `background_task`, `controllers`, `exceptions`, `screens`, `storage` | `DriveConnectionScreen` ↔ `controllers/drive_connection.py` — REAL Qt e2e. ─────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_employee_transfer.py` | 20 | `entities`, `use_cases`, `value_objects` | Filiallar-arası köçürmə sorğusu — entity + `TransferRequestUseCase` (`v2backlog.md` Faza 3.3). BAZA LAZIM DEYİL — `test_phase5_use_cases.py`/`test_shi |
| `tests\unit\test_hierarchy_guard_role_flags.py` | 20 | `entities`, `logger`, `use_cases`, `value_objects` | ROL-FLAG yolunda Strict Hierarchy Guard + mütləq `ROOT_ONLY` qoruması. ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_camera_queue_screen_e2e.py` | 19 | `controllers`, `exceptions`, `screens`, `theme` | `OperatorQueueScreen` ↔ `controllers/camera_queue.py` — REAL Qt e2e sınaqları. ─────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_check_contrast.py` | 19 | — | WCAG kontrast hesablamasının testləri (spesifikasiya bölmə 9). |
| `tests\unit\test_dead_signal_wiring.py` | 19 | `controllers`, `screens`, `theme`, `use_cases` | Ekran-daxili süzgəclərin FAKTİKİ təsiri — «klikləyirəm, heç nə olmur» qüsuru. ──────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_developer_panel_diagnostics.py` | 19 | `console`, `exceptions`, `licensing`, `persistence`, `ui`, `use_cases` | Developer Panelinin çökmə/dəstək bölmələri — konsol və GUI — Faza 6. Panel `service_role` bağlantısı tələb edir, ona görə `DeveloperTenantDirectory` s |
| `tests\unit\test_notification_panel_wiring.py` | 19 | `controllers`, `persistence`, `value_objects` | Bildiriş panelinin CANLI yolu (bölmə 7) — Faza 5/6 bağlantısı. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU  |
| `tests\unit\test_attendance_sheet.py` | 18 | `entities`, `use_cases`, `value_objects` | Gündəlik Mağaza Tabeli testləri (bölmə 3) — Faza 5. |
| `tests\unit\test_connection_file.py` | 18 | `config`, `persistence`, `security` | Bağlantı konfiqurasiya faylı — parol diskdə AÇIQ qalmır (DB-4 Faza 2). ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_contextual_help.py` | 18 | `screens`, `theme`, `widgets` | Kontekstual «?» kömək düyməsi (audit G-4). ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TESTLƏR VAR ──────── |
| `tests\unit\test_plugin_surface.py` | 18 | `entities`, `navigation`, `plugin_surface`, `plugins`, `screens`, `shell` | Plugin interfeys səthi — səhifə və widget qeydiyyatı (audit G-3). ────────────────────────────────────────────────────────────────────────────── NİYƏ  |
| `tests\unit\test_rbac_flag_catalog_extension.py` | 18 | `entities`, `use_cases`, `value_objects` | Faza 2 (kompasos11.md) — icazə kataloquna əlavə edilən 6 yeni flag. ────────────────────────────────────────────────────────────────────────────── NİY |
| `tests\unit\test_tenant_isolation.py` | 18 | `use_cases`, `value_objects` | Çox-müştəri izolyasiyası və brendinq qapısı (TENANT-1). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR ── |
| `tests\e2e\test_accessibility.py` | 17 | `screens`, `theme`, `value_objects`, `widgets` | Klaviatura əlçatanlığı və fokus göstəricisi — WCAG AA davranış testləri. Bu fayl əlçatanlıq auditinin DAVRANIŞ tapıntılarını qapıya salır; RƏNG tapınt |
| `tests\unit\test_annual_leave_screen_e2e.py` | 17 | `controllers`, `entities`, `exceptions`, `screens`, `theme`, `use_cases` | `EmployeeHomeScreen`/`AnnualLeaveInboxScreen` ↔ `controllers/annual_leave.py` — REAL Qt e2e. ───────────────────────────────────────────────────────── |
| `tests\unit\test_camera_queue_store_filter.py` | 17 | `policies`, `screens`, `theme` | Kamera Operatorunun MAĞAZA SÜZGƏCİ (audit G-6). ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TESTLƏR VAR ─── |
| `tests\unit\test_database_provisioning.py` | 17 | `persistence` | Avtomatik baza quruluşunun NÜVƏSİ (RECOVERY-1 Faza 3). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR ─── |
| `tests\unit\test_evidence_and_override_wiring.py` | 17 | `background_task`, `composition`, `controllers`, `exceptions`, `storage`, `value_objects` | Sübut yükləməsi və manual vaxt düzəlişinin bağlantı testləri. Hər iki axın ROOT Control Center limitini işlədir və məhz ona görə burada yoxlanılır (bö |
| `tests\unit\test_server_time_integrity.py` | 17 | `config`, `policies`, `timekeeping`, `value_objects` | Server-lövbərli vaxt qapısı (TIME-1). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR ──────────────────── |
| `tests\e2e\test_developer_panel_ui.py` | 16 | `licensing`, `ui`, `updates`, `value_objects` | Developer Panelinin PySide6 ekranı — Faza 3.11 (spesifikasiya bölmə 8). Panel hazırlayıcının YERLİ alətidir: internetə host olunmur, `service_role` aç |
| `tests\unit\test_bulk_operations_screen_e2e.py` | 16 | `background_task`, `controllers`, `entities`, `exceptions`, `screens`, `theme` | `BulkOperationsScreen` ↔ `controllers/bulk_operations.py` — REAL Qt e2e (QA-FULL Faza 3). ──────────────────────────────────────────────────────────── |
| `tests\unit\test_field_report_screen_e2e.py` | 16 | `background_task`, `controllers`, `entities`, `exceptions`, `screens`, `theme` | `FieldReportScreen` ↔ `FieldReportsController` — REAL Qt e2e (#26+#27). ────────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_navigation_shell_ux.py` | 16 | `app`, `i18n`, `navigation`, `screens`, `shell`, `theme` | Sol naviqasiya: aralıq, aç/bağla düyməsi, responsivlik və başlıq mətni. ────────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_support_inbox_screen.py` | 16 | `controllers`, `screens`, `theme`, `value_objects`, `widgets` | Dəstək gələnlər qutusunun EKRAN davranışı (tg1.md Faza 6). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR |
| `tests\unit\test_unassigned_sales_screen_e2e.py` | 16 | `controllers`, `exceptions`, `screens`, `theme`, `use_cases`, `value_objects` | `UnassignedSalesScreen` ↔ `SalesReviewController` — REAL Qt e2e sınaqları. ─────────────────────────────────────────────────────────────────────────── |
| `tests\integration\test_drive_connections.py` | 15 | `exceptions`, `persistence`, `security`, `storage`, `value_objects` | Drive bağlantıları — REAL PostgreSQL-ə qarşı inteqrasiya testləri (Faza 3.9). Burada yoxlanılanlar məhz DB-nin təmin etməli olduğu zəmanətlərdir: * te |
| `tests\unit\test_audit_exceptions_screens_e2e.py` | 15 | `background_task`, `controllers`, `exceptions`, `policies`, `screens`, `theme` | `AuditScreen` + `ExceptionsScreen` ↔ kontrollerləri — REAL Qt e2e sınaqları. ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_di_container.py` | 15 | `di_container`, `exceptions` | DI Container testləri. |
| `tests\unit\test_drive_oauth_flow.py` | 15 | `storage` | Google Drive razılıq (OAuth consent) axını — Faza 3.9 / miqrasiya 002. Testlər REAL lokal server qaldırır və brauzerin edəcəyi GET sorğusunu `httpx` i |
| `tests\unit\test_face_login_screen.py` | 15 | `controllers`, `entities`, `exceptions`, `screens`, `theme`, `use_cases` | Panel girişindəki «Üzlə daxil ol» — düymə, kontroller və qapıları. İstifadəçi tələbi: «kiosk ekranında qeyd etdiyim facecontrol buttonu username passw |
| `tests\unit\test_logger.py` | 15 | `logger` | Struktur JSON loglama testləri (spesifikasiya bölmə 2). |
| `tests\unit\test_qa_infrastructure.py` | 15 | `app`, `stall_monitor` | QA-FULL ölçmə infrastrukturunun ÖZ testləri. ────────────────────────────────────────────────────────────────────────────── NİYƏ ALƏTİN ÖZÜ TEST OLUNU |
| `tests\unit\test_recovery_console_controller_e2e.py` | 15 | `composition`, `config`, `controllers`, `screens`, `theme`, `value_objects` | `RecoveryConsoleScreen` ↔ `RecoveryConsoleController` — REAL Qt e2e sınaqları. ─────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_report_export_screen_e2e.py` | 15 | `background_task`, `controllers`, `entities`, `export_validation`, `policies`, `screens` | `ReportExportScreen` ↔ `controllers/report_export.py` — REAL Qt e2e. ────────────────────────────────────────────────────────────────────────────── Nİ |
| `tests\unit\test_shift_planning_screen_e2e.py` | 15 | `controllers`, `exceptions`, `policies`, `screens`, `theme`, `value_objects` | `ShiftPlanningScreen` ↔ `controllers/{shift_matrix,shift_window}.py` — REAL Qt e2e. ────────────────────────────────────────────────────────────────── |
| `tests\unit\test_spec_audit_fixes.py` | 15 | `entities`, `screens`, `use_cases`, `value_objects` | Tam spesifikasiya auditində tapılan qüsurların reqressiya testləri. Hər test AUDİTDƏ TAPILMIŞ konkret bir boşluğu kilidləyir. Docstring-lər qüsurun nə |
| `tests\unit\test_pos_threshold_screen_e2e.py` | 14 | `controllers`, `exceptions`, `screens`, `theme` | `UsersScreen`/`PosThresholdDialog` ↔ `controllers/pos_threshold.py` — REAL Qt e2e. ─────────────────────────────────────────────────────────────────── |
| `tests\unit\test_support_inbox_controller_e2e.py` | 14 | `background_task`, `controllers`, `exceptions`, `screens`, `theme`, `use_cases` | `SupportInboxScreen` ↔ `SupportInboxController` — REAL Qt e2e sınaqları (CHAT-1). ──────────────────────────────────────────────────────────────────── |
| `tests\unit\test_user_admin_controller.py` | 14 | `controllers`, `entities`, `exceptions`, `value_objects` | `UserAdminController` yazı yolu (`controllers/user_admin.py`). ────────────────────────────────────────────────────────────────────────────── NİYƏ BU  |
| `tests\unit\test_webhook_registry_phase12.py` | 14 | `entities`, `use_cases`, `value_objects` | Webhook reyestri — `v2backlog.md` Faza 12.2 (Faza 16 tamamlaması). ────────────────────────────────────────────────────────────────────────────── BU F |
| `tests\unit\test_analytics_widgets_data_phase6.py` | 13 | `controllers` | Faza 6 widget-lərinin MƏLUMAT YOLU — `v2backlog.md` 6.1–6.5. ────────────────────────────────────────────────────────────────────────────── BU FAYL Nİ |
| `tests\unit\test_audit_and_queue_recovery.py` | 13 | `background_task`, `controllers`, `policies`, `storage` | Üç ayrı "vəd verilib, kod yerinə yetirmir" boşluğunun qapıları. 1. Drive razılığı — SEC-017 həssas əməliyyatı yalnız FAYL jurnalına düşürdü; `audit_lo |
| `tests\unit\test_employee_documents_screen_e2e.py` | 13 | `background_task`, `controllers`, `exceptions`, `screens`, `theme` | `UsersScreen`/`EmployeeDocumentDialog` ↔ `controllers/employee_documents.py` — REAL Qt e2e. ────────────────────────────────────────────────────────── |
| `tests\unit\test_employee_lifecycle_v2.py` | 13 | `entities`, `policies`, `use_cases`, `value_objects` | `v2backlog.md` Faza 3 HR-lifecycle: planlaşdırılmış deaktivasiya, anonimləşdirmə, işçi tövsiyəsi bonusu (`entities/employee.py`, `use_cases/user_manag |
| `tests\unit\test_erp_backup_screens_e2e.py` | 13 | `background_task`, `backup`, `controllers`, `exceptions`, `screens`, `theme` | `ErpServersScreen` + `BackupScreen` ↔ kontrollerləri — REAL Qt e2e sınaqları. ──────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_face_lock_release.py` | 13 | `entities`, `policies`, `use_cases`, `value_objects` | Üz kilidinin AÇILMA yolu (`FaceLockReleaseUseCase`) — facecontrol.md bənd 4. ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_face_setup_flow.py` | 13 | `app`, `controllers`, `policies`, `use_cases`, `value_objects` | Üz qeydiyyatının QEYDİYYAT AXINI — SEC-025 və ilk-giriş qapısı. ────────────────────────────────────────────────────────────────────────────── TƏLƏB V |
| `tests\unit\test_fine_appeals_controller.py` | 13 | `controllers`, `entities`, `exceptions` | `FineAppealInboxController` yazı yolu (`controllers/fine_appeals.py`). ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_shift_swap_screen_e2e.py` | 13 | `controllers`, `entities`, `exceptions`, `screens`, `theme` | `ShiftSwapScreen` ↔ `controllers/shift_swaps.py` — REAL Qt e2e. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU |
| `tests\e2e\test_antifraud_flow_e2e.py` | 12 | `app`, `screens`, `theme`, `widgets` | Anti-fraud axınının interfeys tərəfi — Faza 4.2. `test_qt_scaffolding.py`-dakı Faza 4 yer tutucularının təqdimat qatına aid hissəsi burada gerçəkləşdi |
| `tests\unit\test_daily_roster_screen_e2e.py` | 12 | `controllers`, `exceptions`, `screens`, `theme` | `DailyRosterScreen` ↔ `DailyRosterController` — REAL Qt e2e sınaqları. ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_fine_review_screen_e2e.py` | 12 | `controllers`, `exceptions`, `screens`, `theme` | `MonthlyFineReviewScreen` ↔ `controllers/fine_review.py` — REAL Qt e2e sınaqları. ──────────────────────────────────────────────────────────────────── |
| `tests\unit\test_i18n_no_english_leaks.py` | 12 | `i18n`, `shell` | İngiliscə sızmanın reqressiya qapısı — Faza 8 (lokalizasiya). Bölmə 9 yeganə interfeys dilini Azərbaycan dili kimi təyin edir. Buna baxmayaraq maketdə |
| `tests\unit\test_installation_identity.py` | 12 | `composition`, `installation`, `persistence` | Quraşdırma kimliyi — boş mühit dəyişəni XƏTA DEYİL, ilk açılışdır. Qüsurun forması bu testlərin nə ölçdüyünü izah edir: `KOMPASOS_TENANT_ID` boş olduq |
| `tests\unit\test_kiosk_self_service_controller_e2e.py` | 12 | `controllers`, `entities`, `exceptions`, `screens`, `storage`, `theme` | `EmployeeHomeScreen` ↔ `KioskSelfServiceController` — REAL düymə kliki ilə e2e. ────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_kiosk_watchdog.py` | 12 | `kiosk` | Kiosk Mode Watchdog — Faza 4/bölmə 5. REAL PROSES YARADILMIR və REAL SANİYƏ GÖZLƏNİLMİR: `runner`, `sleeper` və `monotonic` əvəzlənir. Beləliklə "sons |
| `tests\unit\test_menu_registry.py` | 12 | `policies`, `shell`, `use_cases`, `widgets` | Naviqasiya reyestrinin bütövlüyü — Faza 4.2. `shell/menu.py` sənədləşməsində vəd edilən yoxlama məhz budur: hər menyu maddəsinin `required_flag` dəyər |
| `tests\unit\test_pos_threshold_controller.py` | 12 | `controllers`, `exceptions` | `UsersPOSThresholdController` yazı yolu (`controllers/pos_threshold.py`, ARCH-04). ─────────────────────────────────────────────────────────────────── |
| `tests\unit\test_announcements_screen_e2e.py` | 11 | `controllers`, `exceptions`, `screens`, `theme`, `use_cases` | `AnnouncementsScreen` ↔ `AnnouncementsAdminController` — REAL Qt e2e sınaqları. ────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_catalog_admin_controller.py` | 11 | `controllers`, `exceptions`, `value_objects` | Kataloq ekranlarının YAZI yolu — `controllers/catalog_admin.py`. ────────────────────────────────────────────────────────────────────────────── NİYƏ B |
| `tests\unit\test_devices_screen_e2e.py` | 11 | `background_task`, `config`, `controllers`, `exceptions`, `screens`, `theme` | `DeviceAdminScreen`/`DevicePendingScreen` ↔ `controllers/devices.py` — REAL Qt e2e sınaqları. ──────────────────────────────────────────────────────── |
| `tests\unit\test_fine_appeal_inbox_screen_e2e.py` | 11 | `controllers`, `entities`, `exceptions`, `screens`, `theme` | `FineAppealInboxScreen` ↔ `controllers/fine_appeals.py` — REAL Qt e2e sınaqları. ───────────────────────────────────────────────────────────────────── |
| `tests\unit\test_kiosk_self_service.py` | 11 | `controllers`, `entities`, `screens`, `storage`, `theme` | İşçi Ana Ekranının üç öz-xidmət keçidi. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TESTLƏR VAR ─────────── |
| `tests\unit\test_performance_review_screen_e2e.py` | 11 | `controllers`, `exceptions`, `screens`, `theme`, `use_cases` | `PerformanceReviewScreen` ↔ `PerformanceReviewController` — REAL Qt e2e sınaqları. ─────────────────────────────────────────────────────────────────── |
| `tests\unit\test_phase56_write_controllers.py` | 11 | `controllers`, `entities`, `exceptions`, `plugins`, `use_cases`, `value_objects` | Faza 5/6 yazı kontrollerləri — profil, plugin, dashboard qurucusu, satış növbəsi. ──────────────────────────────────────────────────────────────────── |
| `tests\unit\test_plugin_page_screen_e2e.py` | 11 | `background_task`, `controllers`, `plugin_surface`, `plugins`, `screens`, `theme` | `PluginPageScreen` ↔ `controllers/plugin_page.py::attach_plugin_page` — REAL Qt e2e. ───────────────────────────────────────────────────────────────── |
| `tests\unit\test_brand_assets.py` | 10 | `screens`, `theme`, `widgets` | Loqo qatı — fayllar, boyama və tema keçidi (logo.md). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYURUQ ── |
| `tests\unit\test_connection_separation.py` | 10 | `composition`, `licensing`, `persistence` | İki bazanın ayrılığı — tip səviyyəsində və mətn səviyyəsində (DB-4 Faza 1). ────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_controller_dead_guards.py` | 10 | `controllers`, `entities` | ÖLÜ QORUYUCULAR — şərhin vəd etdiyi, kodun isə etmədiyi yoxlamalar. ────────────────────────────────────────────────────────────────────────────── NİY |
| `tests\unit\test_fine_entry_screen_e2e.py` | 10 | `background_task`, `controllers`, `exceptions`, `screens`, `theme`, `value_objects` | `FineEntryScreen` ↔ `controllers/fine_entry.py` — REAL Qt e2e sınaqları. ───────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_permission_matrix_screen_e2e.py` | 10 | `controllers`, `entities`, `screens`, `theme`, `use_cases`, `value_objects` | `PermissionMatrixScreen` ↔ `controllers/permission_matrix.py` — REAL Qt e2e. ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_sidebar_sections.py` | 10 | `shell`, `widgets` | Sol panelin BÖLMƏLƏRİ — `nav.md` FAZA 1/2/5-in reqressiyası. ────────────────────────────────────────────────────────────────────────────── HANSI HƏQİ |
| `tests\unit\test_tasks_screen_e2e.py` | 10 | `controllers`, `entities`, `exceptions`, `screens`, `theme` | `TasksScreen` ↔ `TaskReviewController` — REAL Qt e2e sınaqları. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU |
| `tests\unit\test_theme_switch_prelogin.py` | 10 | `screens`, `shell`, `theme`, `widgets` | Tema keçidi GİRİŞ-ÖNCƏSİ ekranlara da çatır — THEME-1. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ─── |
| `tests\unit\test_attrition_risk_screen_e2e.py` | 9 | `controllers`, `exceptions`, `screens`, `theme`, `use_cases` | `AttritionRiskScreen` ↔ `AttritionRiskController` — REAL Qt e2e sınaqları. ─────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_audit_export.py` | 9 | `controllers` | Audit jurnalının «Excel-ə İxrac Et» yolu (`controllers/audit_log.py`). ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_auth_controller.py` | 9 | `controllers`, `entities`, `security`, `use_cases`, `value_objects` | Giriş körpüsünün testləri — Faza 5. Qt LAZIM DEYİL: kontroller saf Python-dur, ekran yalnız onun nəticəsini göstərir. Beləliklə giriş qaydaları GUI ol |
| `tests\unit\test_dashboard_screen_e2e.py` | 9 | `controllers`, `screens`, `theme`, `use_cases` | `DashboardScreen` ↔ `controllers/screen_data.py::_dashboard` — REAL Qt e2e sınaqları. ──────────────────────────────────────────────────────────────── |
| `tests\unit\test_db_guard_parity.py` | 9 | `use_cases` | Domen ↔ DB trigger PARİTETİ — Self-Escalation Guard (CLAUDE.md §5). ────────────────────────────────────────────────────────────────────────────── NİY |
| `tests\unit\test_event_bus.py` | 9 | `event_bus` | Event Bus testləri. |
| `tests\unit\test_exception_screen.py` | 9 | `controllers`, `exceptions`, `screens`, `shell`, `theme`, `use_cases` | "İstisnalar" ekranı və kontrolleri — #9-un GUI tərəfi (kompasos11.md Faza 5). Testlər İKİ təbəqəni ayrıca yoxlayır: * ekranın ÖZÜ (boş vəziyyət, naməl |
| `tests\unit\test_infrastructure_controllers.py` | 9 | `background_task`, `backup`, `controllers`, `exceptions`, `use_cases`, `value_objects` | ERP, ehtiyat nüsxə, baza keçidi və diaqnostika ekranlarının canlı yolu. ────────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_notifications_panel_e2e.py` | 9 | `controllers`, `persistence`, `screens`, `theme`, `value_objects`, `widgets` | `NotificationPanel`/`PageHeader` ↔ `NotificationsController` — REAL Qt e2e sınaqları. ──────────────────────────────────────────────────────────────── |
| `tests\unit\test_open_shift_screen_e2e.py` | 9 | `controllers`, `exceptions`, `screens`, `theme`, `use_cases`, `value_objects` | `EmployeeHomeScreen`/`ShiftPlanningScreen` ↔ `controllers/open_shift.py` — REAL Qt e2e. ────────────────────────────────────────────────────────────── |
| `tests\unit\test_read_batch_scope.py` | 9 | `composition`, `value_objects` | Açılış oxularının BİR tranzaksiyada birləşməsi — PERF-3. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ─ |
| `tests\unit\test_root_control_parameter_parity.py` | 9 | `policies` | ROOT İdarə Mərkəzinin PARİTET qapısı (kompasos11.md Faza 10). ────────────────────────────────────────────────────────────────────────────── BU FAYL N |
| `tests\unit\test_sales_points_screen_e2e.py` | 9 | `controllers`, `exceptions`, `screens`, `theme` | `SalesPointsScreen` ↔ `SalesPointsController` — REAL Qt e2e sınaqları. ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_session_guard_e2e.py` | 9 | `controllers` | `SessionGuard` — REAL `QTimer`/`QApplication.eventFilter` e2e sınaqları. ───────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_settings_controller.py` | 9 | `controllers`, `entities`, `value_objects` | `SettingsController` üçün İLK test faylı — UI-2 reqressiyası. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ  |
| `tests\unit\test_setup_wizard_state.py` | 9 | `screens`, `theme` | Sihirbazın vəziyyəti və form sahələrinin BOŞLUĞU (istifadəçi hesabatı). ────────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_stress_extreme_input.py` | 9 | `background_task`, `controllers`, `entities`, `screens`, `text`, `theme` | QA-FULL FAZA 6 — Ekstremal/zərərli mətn sınaqları (real Qt e2e). ────────────────────────────────────────────────────────────────────────────── DÜZƏLD |
| `tests\unit\test_support_inbox_telegram_poll.py` | 9 | `background_task`, `controllers` | `SupportInboxController.poll_telegram` — D3-02 (dövrə 3 audit). ────────────────────────────────────────────────────────────────────────────── HANSI Q |
| `tests\unit\test_vendor_bootstrap.py` | 9 | `security` | Vendor hesabı bootstrap skripti — TOTP və paketləmə zəmanətləri. ────────────────────────────────────────────────────────────────────────────── NİYƏ R |
| `tests\unit\test_vendor_business_phase9.py` | 9 | `licensing`, `value_objects` | Vendor-tərəfi biznes funksiyaları — `v2backlog.md` Faza 9. Hər test funksiyanın BİR iddiasını sınayır: 9.1 — tam ixrac BÜTÜN `tenant_id`-li cədvəlləri |
| `tests\unit\test_background_task.py` | 8 | `background_task` | GUI fon-işçi naxışı — `presentation/background_task.py`. ────────────────────────────────────────────────────────────────────────────── NİYƏ BURADA HE |
| `tests\unit\test_connection_settings_screen_e2e.py` | 8 | `config`, `controllers`, `persistence`, `screens`, `theme` | `ConnectionSettingsScreen` ↔ `ConnectionSettingsController` — REAL Qt e2e. ─────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_daily_roster_controller.py` | 8 | `controllers`, `exceptions` | `DailyRosterController` yazı yolu (`controllers/daily_roster.py`). ────────────────────────────────────────────────────────────────────────────── NİYƏ |
| `tests\unit\test_dashboard_builder_screen_e2e.py` | 8 | `controllers`, `exceptions`, `screens`, `theme` | `DashboardBuilderScreen` ↔ `DashboardBuilderController` — REAL Qt e2e. ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_dependency_manifest.py` | 8 | — | Asılılıq manifestinin bütövlüyü. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TEST VACİBDİR ──────────────── |
| `tests\unit\test_device_identity.py` | 8 | `config` | Aparat izinin MƏNBƏLƏRİ — `device_identity` (DEVICE-1). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR ── |
| `tests\unit\test_domain_events.py` | 8 | `event_bus` | Domen hadisə müqavilələrinin (contract) testləri. Bu testlər hadisə sahələrinin adlarını və tiplərini "dondurur" — Faza 2-də use case-lər bu sahələrə  |
| `tests\unit\test_erp_and_health_bindings.py` | 8 | `controllers`, `use_cases`, `value_objects` | 1C server paneli və Sistem Sağlamlığı — canlı bağlama. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TESTLƏR  |
| `tests\unit\test_face_exemption_screen_e2e.py` | 8 | `controllers`, `entities`, `exceptions`, `screens`, `theme`, `use_cases` | `FaceExemptionScreen` ↔ `FaceExemptionController` — REAL Qt e2e sınaqları. ─────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_kiosk_face_busy.py` | 8 | `app`, `controllers`, `screens`, `theme`, `value_objects` | UX-1 — kiosk «Üzlə daxil ol» düyməsi ekranı DONDURMUR. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU FAYL VAR |
| `tests\unit\test_kiosk_setup_visibility.py` | 8 | `app`, `config`, `controllers`, `screens`, `theme`, `value_objects` | Kiosk kontrollerinin QURULA BİLMƏMƏSİ — SƏBƏB istifadəçiyə görünür (INF2-04/ui). ───────────────────────────────────────────────────────────────────── |
| `tests\unit\test_login_and_startup_recovery.py` | 8 | `app`, `background_task`, `composition`, `entities` | İSTEHSALAT QÜSURLARI — giriş çökməsi və quraşdırma sonrası ölü-son. ────────────────────────────────────────────────────────────────────────────── NİY |
| `tests\unit\test_new_task_dialog.py` | 8 | `controllers`, `entities`, `exceptions`, `screens` | «Yeni Tapşırıq» yolu — dialoq + `TaskReviewController._on_create`. ────────────────────────────────────────────────────────────────────────────── NİYƏ |
| `tests\unit\test_packaging_credentials.py` | 8 | — | Paketə credentials düşmür (DB-4 Faza 3). ────────────────────────────────────────────────────────────────────────────── NİYƏ MAŞINLA YOXLANILIR ────── |
| `tests\unit\test_plugin_screen_e2e.py` | 8 | `controllers`, `exceptions`, `plugins`, `screens`, `theme`, `use_cases` | `PluginScreen` ↔ `PluginAdminController` — REAL Qt e2e sınaqları. ────────────────────────────────────────────────────────────────────────────── NİYƏ  |
| `tests\unit\test_profile_screen_e2e.py` | 8 | `controllers`, `entities`, `exceptions`, `screens`, `theme`, `value_objects` | `ProfileScreen` ↔ `ProfileController` — REAL Qt e2e sınaqları. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU  |
| `tests\unit\test_shift_swap_controller.py` | 8 | `controllers`, `entities`, `exceptions` | `ShiftSwapController` yazı yolu (`controllers/shift_swaps.py`). ────────────────────────────────────────────────────────────────────────────── NİYƏ BU |
| `tests\unit\test_sync_conflicts_screen_e2e.py` | 8 | `controllers`, `exceptions`, `screens`, `theme`, `use_cases` | `SyncConflictScreen` ↔ `SyncConflictController` — REAL Qt e2e sınaqları. ───────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_vendor_rls_policy.py` | 8 | — | Vendor bazasının RLS zəmanətləri — SQL mənbəyindən yoxlanılır. ────────────────────────────────────────────────────────────────────────────── NİYƏ STA |
| `tests\unit\test_bundled_fonts.py` | 7 | `theme` | Paketlənmiş Inter şrifti — fayl, qeydiyyat, token sırası (`appl.md` FAZA 1). ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_first_install_key.py` | 7 | `config`, `controllers`, `exceptions`, `security` | Təmiz quraşdırmada şifrələmə açarı — SETUP-2. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ──────────── |
| `tests\unit\test_live_clock_widget.py` | 7 | `value_objects`, `widgets` | Başlıq zolağındakı canlı saat (TIME-1 Faza 2.3). Qapının səbəbi: saat qüsurları GÖZLƏ görünür, testlə yox. Yanlış mənbədən oxusa ekranda yenə də düzgü |
| `tests\unit\test_main_thread_watchdog.py` | 7 | `stall_monitor` | `MainThreadWatchdog` — BİTMƏYƏN donmanın görünən edilməsi (DEEP-3). ────────────────────────────────────────────────────────────────────────────── HAN |
| `tests\unit\test_onboarding_dev_deploy.py` | 7 | `config`, `installation`, `security` | `--dev` konfiqurasiya yerləşdirməsi və öz-özünü yoxlama (ONBOARD Faza 3/4). ────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_pair_correlation_phase7.py` | 7 | `use_cases`, `value_objects` | İki-nəfərlik fırıldaqçılıq aşkarlaması — `v2backlog.md` Faza 7. Hər test qaydanın BİR iddiasını sınayır: * sinxron cüt tapıntı verir; kontekstdə cütün |
| `tests\unit\test_permission_matrix_actor_flags.py` | 7 | `controllers`, `entities`, `preview_screens`, `screens`, `theme`, `value_objects` | İcazə matrisində AKTORDA OLMAYAN flag deaktiv göstərilir (audit tapıntısı D-3). ────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_permission_matrix_controller.py` | 7 | `controllers`, `entities`, `use_cases`, `value_objects` | İcazə Matrisinin yazı yolu — GUARD-lar HƏQİQƏTƏN işə düşürmü. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU T |
| `tests\unit\test_points_dispute_inbox.py` | 7 | `controllers`, `exceptions`, `screens`, `theme` | Xal etirazlarının MENECER növbəsi — `decide_dispute()` ARTIQ ÇAĞIRILIR. ────────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_session_roundtrips.py` | 7 | `persistence`, `value_objects` | Sessiyanın şəbəkə gediş-gəliş sayı — PERF-1. ────────────────────────────────────────────────────────────────────────────── NİYƏ SAYĞAC TESTİ, «SÜRƏT» |
| `tests\unit\test_settings_screen_e2e.py` | 7 | `controllers`, `screens`, `theme` | `SettingsScreen` ↔ `SettingsController` — REAL Qt e2e sınaqları. ────────────────────────────────────────────────────────────────────────────── NİYƏ B |
| `tests\unit\test_analytics_phase6.py` | 6 | `entities`, `use_cases`, `value_objects` | Analitika genişlənməsi — `v2backlog.md` Faza 6. Hər bölmə funksiyanın «əsas iddiasını» sınayır: 6.2 — dublikat qayda EYNİ toleransı işlədir ki, doğrul |
| `tests\unit\test_audit_trail.py` | 6 | `interfaces`, `persistence`, `value_objects` | `PostgresAuditTrail` — bölmə 3/4/7-nin tələb etdiyi `audit_logs` yazıcısı. Bu adapter əvvəllər YOX idi: `AuditTrail` portu 11 use case tərəfindən işlə |
| `tests\unit\test_break_glass_navigation_gate.py` | 6 | `entities`, `navigation`, `shell`, `use_cases`, `value_objects` | Fövqəladə giriş menyu marşrutu — `v2backlog.md` Faza 5.4. Ehtiyat-admin HEÇ BİR flag daşımır; maddənin görünürlüyü zəng edənin ötürdüyü `alternate_adm |
| `tests\unit\test_card_shadow_render_cost.py` | 6 | `policies`, `widgets` | Kart kölgəsinin render qiyməti — «1 FPS» şikayətinin reqressiyası (FPS-1). ─────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_deployment_safety_phase11.py` | 6 | `licensing`, `persistence`, `updates`, `value_objects` | Deployment təhlükəsizliyi — `v2backlog.md` Faza 11. 11.1 — canary: `app_version_tenant_targets`-də sətri olan tenant KANALINI deyil, HƏDƏFİ görür; sət |
| `tests\unit\test_face_enrollment_screen_e2e.py` | 6 | `background_task`, `controllers`, `entities`, `exceptions`, `screens`, `theme` | `FaceEnrollmentScreen` ↔ `FaceEnrollmentController` — REAL Qt e2e sınaqları. ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_header_account_menu.py` | 6 | `app`, `shell`, `theme`, `widgets` | Header-dəki hesab menyusu — «Çıxış» (RECOVERY-1 Faza 1). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR ─ |
| `tests\unit\test_help_center_screen_e2e.py` | 6 | `screens`, `theme` | `HelpCenterScreen` — REAL Qt e2e sınaqları (kontrollersiz ekran). ────────────────────────────────────────────────────────────────────────────── NİYƏ  |
| `tests\unit\test_infrastructure_screen_e2e.py` | 6 | `controllers`, `exceptions`, `screens`, `theme`, `use_cases`, `value_objects` | `InfrastructureScreen` ↔ `InfrastructureController` — REAL Qt e2e sınaqları. ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_live_read_only_bindings.py` | 6 | `controllers`, `policies`, `screens`, `value_objects` | Yeni yalnız-oxu bağlamaları: Dashboard, Yardım Mərkəzi, Satış Xalları. ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_migration_ledger.py` | 6 | — | Miqrasiya reyestri — «tətbiq olunub?» sualının maşınla oxunan cavabı. ────────────────────────────────────────────────────────────────────────────── N |
| `tests\unit\test_presentation_sql_schema_gate.py` | 6 | — | Təqdimat qatındakı SQL-in SXEMƏ uyğunluğu — statik qapı. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU QAPI V |
| `tests\unit\test_region_migration.py` | 6 | — | Region köçürməsinin qapıları — `scripts/migrate_region.py`. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU FAY |
| `tests\unit\test_saga_policies.py` | 6 | `saga_orchestrator` | Saga reconciliation siyasət reyestrinin testləri (qərar SEC-003). |
| `tests\unit\test_session_touch_guard.py` | 6 | `app`, `controllers`, `theme`, `use_cases` | Sessiya-toxunma zənciri — `KompasApplication` səviyyəsi (SEC-011 / SEC-5). ─────────────────────────────────────────────────────────────────────────── |
| `tests\e2e\test_qt_scaffolding.py` | 5 | `entities`, `offline`, `security`, `use_cases`, `value_objects` | pytest-qt karkasının smoke testi + tam-yığın E2E ssenariləri (bölmə 1, 5). Fayl iki işi görür: 1. `pytest-qt` karkasının işlək olduğunu təsdiqləyir (Q |
| `tests\e2e\test_widget_text_safety.py` | 5 | `widgets` | Etiket və tooltip mətninin HTML kimi şərh olunmadığının yoxlanması. Təhlükəsizlik auditinin 1-ci tapıntısı: `QLabel` defolt `Qt.AutoText` rejimindədir |
| `tests\unit\test_connection_diagnostics.py` | 5 | `config`, `controllers`, `screens`, `theme` | «Bağlantı Ayarları» ekranının Diaqnostika bölməsi (SETUP-1 Faza 2). ────────────────────────────────────────────────────────────────────────────── NƏY |
| `tests\unit\test_entity_persistence_parity.py` | 5 | `entities`, `persistence` | Aqreqat sahələri ↔ `save()` sütunları ↔ hidratasiya təyinatları — ÜMUMİLƏŞDİRİLMİŞ qapı. ───────────────────────────────────────────────────────────── |
| `tests\unit\test_face_login_background.py` | 5 | `app`, `controllers`, `theme` | «Üzlə daxil ol» — kamera + 1:1 doğrulama FON SAPINDA (`app.py::_on_face_login_requested`). ─────────────────────────────────────────────────────────── |
| `tests\unit\test_face_setup_deadline_notice.py` | 5 | `controllers`, `screens`, `theme` | DEEP-GAP UX-7 — «Sonra» möhləti EKRANDA görünür. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ───────── |
| `tests\unit\test_first_run_provisioning.py` | 5 | `entities`, `use_cases`, `value_objects` | Özünə-host edilən ilk quraşdırma tenant sətrini ÖZÜ yaradır. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU QA |
| `tests\unit\test_focus_ring_modality.py` | 5 | `widgets` | Fokus halqası siçan hərəkətindən SONRA yanmır — FOCUS-1. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ─ |
| `tests\unit\test_kiosk_onboarding_phase10.py` | 5 | `screens`, `theme`, `value_objects` | Kiosk ilk-istifadə bələdçisi — `v2backlog.md` Faza 10. Hər test funksiyanın BİR iddiasını sınayır: * üç əsas addım HƏMİŞƏ var; üz addımı yalnız bayraq |
| `tests\unit\test_kiosk_pin_pad_live_data_e2e.py` | 5 | `app`, `controllers`, `screens`, `theme`, `value_objects`, `widgets` | DEEP-GAP U5 (əlavə) — PIN ekranının mağaza adı və saatı SABİT DEYİL. ────────────────────────────────────────────────────────────────────────────── HA |
| `tests\unit\test_license_bootstrap_privilege.py` | 5 | `persistence` | Lisenziya sətrinin bootstrap icazəsi — SEC-023 qapısı. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TEST VAR |
| `tests\unit\test_migration_preamble.py` | 5 | — | Hər SQL faylının `search_path` preambulasını daşıdığını təsbit edir. NİYƏ BU TEST VAR — Bütün cədvəllər `kompasos` sxemindədir, `public`-də deyil. `ps |
| `tests\unit\test_ranking_drill_down_context.py` | 5 | `app`, `background_task`, `controllers`, `theme` | DEEP-GAP UX-8 — drill-down-dan GERİ yol. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ───────────────── |
| `tests\unit\test_root_ceo_separation.py` | 5 | `entities`, `value_objects` | SEC-024 — `Root` təchizatçının, `CEO` müştərinin pilləsidir. ────────────────────────────────────────────────────────────────────────────── İKİ QÜSUR, |
| `tests\unit\test_schema_migration_parity.py` | 5 | — | `schema.sql` ↔ miqrasiya paritesi — eyni obyekt İKİ yerdə EYNİ olmalıdır. ──────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_screen_binding_coverage.py` | 5 | `controllers` | Ekran açarlarının canlı bağlama ƏHATƏSİ — reqressiya qapısı. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TE |
| `tests\unit\test_screen_data_binding.py` | 5 | `screens` | Canlı doldurucuların ekran setter imzaları ilə uyğunluğu. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TEST  |
| `tests\unit\test_security_events.py` | 5 | `security_events`, `value_objects` | `FailSoftSecurityEventRecorder` testləri (SEC-7, `shared/security_events.py`). ─────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_setup_completion_gate.py` | 5 | `entities`, `use_cases`, `value_objects` | İlk quraşdırma sihirbazının BİTMƏ şərti — SETUP-3. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ─────── |
| `tests\unit\test_shift_window_controller.py` | 5 | `controllers`, `exceptions` | Ay oxları matris pəncərəsini FAKTİKİ olaraq sürüşdürür. Bu qapının səbəbi nasazlığın FORMASIDIR: oxlar ekranda vardı, siqnal yayılırdı, heç bir xəta ç |
| `tests\unit\test_startup_route.py` | 5 | `app`, `value_objects` | Splash-dan sonrakı marşrut — boş baza SİHİRBAZA, sxemsiz baza XƏTAYA. Qüsurun forması: «tenant yoxdur» halı «nasazlıq» kimi işlənirdi və istifadəçi da |
| `tests\unit\test_stress_connection_loss.py` | 5 | `background_task`, `controllers`, `entities`, `screens`, `theme`, `use_cases` | QA-FULL FAZA 6 — Şəbəkə kəsilməsi ƏMƏLİYYAT ORTASINDA (real Qt e2e). ────────────────────────────────────────────────────────────────────────────── DÜ |
| `tests\unit\test_stress_rapid_clicks.py` | 5 | `background_task`, `controllers`, `entities`, `exceptions`, `screens`, `theme` | QA-FULL FAZA 6 — Sürətli təkrar-klik (yarış şəraiti) stress sınaqları. ──────────────────────────────────────────────────────────────────────────────  |
| `tests\e2e\test_theme_coverage.py` | 4 | `theme`, `widgets` | Dark/Light rejimi HƏR ekranda FAKTİKİ işləyirmi. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TESTLƏR VAR ── |
| `tests\unit\test_data_table_bulk_update.py` | 4 | `theme`, `widgets` | `DataTable.bulk_update()` — böyük siyahıların donma payı (DEEP-4). ────────────────────────────────────────────────────────────────────────────── NƏ Ö |
| `tests\unit\test_device_pending_controller.py` | 4 | `background_task`, `controllers`, `exceptions`, `value_objects` | `DevicePendingController` — qeydiyyat FON SAPINDA (DÖVRƏ 5 audit tapıntısı). ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_evidence_upload_timer.py` | 4 | `app`, `theme` | Sübut yükləmə növbəsinin dövri boşaldılması — D3-01 (dövrə 3 audit). ────────────────────────────────────────────────────────────────────────────── HA |
| `tests\unit\test_health_screen_e2e.py` | 4 | `controllers`, `screens`, `theme`, `use_cases`, `widgets` | `HealthScreen` ↔ `ScreenDataBinder._health` — REAL Qt e2e sınaqları. ────────────────────────────────────────────────────────────────────────────── Nİ |
| `tests\unit\test_kiosk_status_poll.py` | 4 | `app`, `theme`, `widgets` | DEEP-GAP UX-2 — kioskda «təsdiq gözlənilir» vəziyyəti ÖZÜ yenilənir. ────────────────────────────────────────────────────────────────────────────── QÜ |
| `tests\unit\test_login_session_scope.py` | 4 | `controllers`, `entities`, `use_cases`, `value_objects` | Bir giriş cəhdi = BİR tranzaksiya — PERF-2. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ────────────── |
| `tests\unit\test_root_control_screen_limits.py` | 4 | `config`, `controllers`, `policies`, `screens`, `theme` | ROOT İdarə Mərkəzi hər limiti göstərə bilməlidir — biri belə paneli aparmır. ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_sales_points_controller.py` | 4 | `controllers` | `SalesPointsController` yazı yolu (`controllers/sales_points.py`) — DÖVRƏ 5 audit. ─────────────────────────────────────────────────────────────────── |
| `tests\unit\test_session_use_case_wiring.py` | 4 | `composition` | `Session` ↔ use case ↔ repo bağlantısının reqressiya qapısı. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU TE |
| `tests\unit\test_signal_wiring_gate.py` | 4 | — | Siqnal bağlantısı QAPISI — redizayn zamanı bağlantının itməsinin qarşısı. ──────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_task_review_controller.py` | 4 | `controllers` | `TaskReviewController` yazı yolu (`controllers/tasks.py`) — DÖVRƏ 5 audit. ─────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_telegram_active_state.py` | 4 | `entities`, `use_cases`, `value_objects` | Bot dəyişdirilməsi SÖNDÜRÜLMÜŞ inteqrasiyanı geri qaytarmır — TG-1. ────────────────────────────────────────────────────────────────────────────── QÜS |
| `tests\unit\test_whats_new_phase8.py` | 4 | `entities`, `use_cases`, `value_objects` | «Nə Yeni?» versiya-qeydləri — `v2backlog.md` Faza 8.2. Hər test funksiyanın BİR iddiasını sınayır: * nəşr YALNIZ `can_publish_whats_new` ilə, oxu YALN |
| `tests\unit\test_background_job_funnel.py` | 3 | `background_task` | Ortaq fon-iş funnel-i — `run_job` (SETUP-1 Faza 3). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR ────── |
| `tests\unit\test_benchmark_batched_reads.py` | 3 | `policies`, `use_cases`, `value_objects` | Benchmark widget-lərinin gediş-gəliş büdcəsi — PERF-5. ────────────────────────────────────────────────────────────────────────────── NİYƏ SAYĞAC TEST |
| `tests\unit\test_busy_feedback.py` | 3 | `background_task`, `controllers` | «Məşğulam» vəziyyəti bloklamadan ƏVVƏL çəkilir — UX-1. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ─── |
| `tests\unit\test_composition_optional_port_wiring.py` | 3 | — | Kompozisiya kökündə OPSİONAL portların bağlanması — «yaşıl test, ölü funksiya» qapısı. ─────────────────────────────────────────────────────────────── |
| `tests\unit\test_design_symmetry.py` | 3 | — | Dizayn simmetriyası qapısı — səpələnmə ARTA BİLMƏZ. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU QAPI VAR ── |
| `tests\unit\test_device_admin_screen.py` | 3 | `screens`, `theme`, `value_objects` | «Cihazlar» ekranının aparat izi qapısı (DEVICE-1). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR ─────── |
| `tests\unit\test_employee_creation_path.py` | 3 | `entities`, `use_cases`, `value_objects` | Yeni işçi `create()` ilə yaranır — `save()` ilə YOX. ────────────────────────────────────────────────────────────────────────────── QAPININ SƏBƏBİ — N |
| `tests\unit\test_env_example_contract.py` | 3 | — | `.env.example` yalnız KODUN OXUDUĞU açarları sənədləşdirməlidir. ────────────────────────────────────────────────────────────────────────────── NİYƏ B |
| `tests\unit\test_error_state_retry.py` | 3 | `screens`, `theme` | UI-R4-01 — «Yenidən Cəhd Et» düyməsi ya İŞLƏYİR, ya da ÇƏKİLMİR. ────────────────────────────────────────────────────────────────────────────── NİYƏ B |
| `tests\unit\test_face_engine_thread_safety.py` | 3 | `composition`, `kiosk` | Üz mühərrikinin SAP-TƏHLÜKƏSİZLİYİ — 0xc0000374 çökməsinin reqressiya testi. ───────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_face_enrollment_threading.py` | 3 | `controllers`, `entities`, `value_objects` | Üz qeydiyyatı UI sapını BLOKLAMIR (SETUP-1 Faza 3). ────────────────────────────────────────────────────────────────────────────── NƏYİ QORUYUR ────── |
| `tests\unit\test_i18n_catalog_migration.py` | 3 | `i18n` | Ekran mətnləri kataloqdan oxunur — `v2backlog.md` Faza 8.1-in qapısı. ────────────────────────────────────────────────────────────────────────────── B |
| `tests\unit\test_migration_reference_accuracy.py` | 3 | — | Koddakı `migrations/NNN` istinadları HƏQİQİ faylı göstərməlidir. ────────────────────────────────────────────────────────────────────────────── NİYƏ B |
| `tests\unit\test_profile_cancel.py` | 3 | `screens`, `theme` | «Ləğv Et» düyməsi — profil formasının ölü düyməsi (`screens/group_g.py`). ──────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_queue_auto_refresh.py` | 3 | `app`, `screens`, `theme` | DEEP-GAP OP-5 — təsdiq növbəsi HƏQİQƏTƏN canlıdır. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ─────── |
| `tests\unit\test_screen_construction_smoke.py` | 3 | `theme` | HƏR `Screen` törəməsi REAL qurulmalıdır — final-təhvil smoke qapısı. ────────────────────────────────────────────────────────────────────────────── Nİ |
| `tests\unit\test_startup_splash_loading.py` | 3 | `app`, `composition`, `theme` | Kontekst SPLASH ARXASINDA qurulur — açılışda ağ ekran yoxdur (SETUP-1). ────────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_support_rate_limit_phase12.py` | 3 | `entities`, `use_cases`, `value_objects` | Dəstək-chat sui-istifadə qorunması — `v2backlog.md` Faza 12.1. Hər test funksiyanın BİR iddiasını sınayır: * qiflənmiş istifadəçinin mesajı RƏDD edili |
| `tests\unit\test_user_status_filter_screen_e2e.py` | 3 | `controllers`, `screens`, `theme` | `UsersScreen` "Vəziyyət" seçicisi ↔ `UserStatusFilterController` — REAL Qt e2e. ────────────────────────────────────────────────────────────────────── |
| `tests\e2e\test_shadow_card_width_budget.py` | 2 | `screens`, `theme` | `shadow=True` daşıyan kartların HƏQİQİ eni 1400px büdcəsini keçməməlidir. ──────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_screen_data_thread_boundary.py` | 2 | — | FETCH/APPLY üç-mərhələli naxışın SAP SƏRHƏDİ (PERF-6 Faza B/C/D). ────────────────────────────────────────────────────────────────────────────── NİYƏ  |
| `tests\unit\test_screen_layout_ownership.py` | 2 | — | `Screen` törəməsi İKİNCİ layout qurmamalıdır — LAYOUT-1. ────────────────────────────────────────────────────────────────────────────── QÜSUR NƏ İDİ ─ |
| `tests\unit\test_stress_screen_cycles.py` | 2 | — | Ekran aç-bağla dövrləri və yaddaş-sızması — final-təhvil FAZA 3.4. ────────────────────────────────────────────────────────────────────────────── NİYƏ |
| `tests\unit\test_support_chat_controller.py` | 2 | `controllers`, `exceptions`, `value_objects` | Üzən dəstək panelinin canlı yolu — `controllers/support_chat.py`. ────────────────────────────────────────────────────────────────────────────── NİYƏ  |
| `tests\unit\test_surface_style_isolation.py` | 2 | `screens`, `theme`, `widgets` | Widget üslub cədvəlinin uşaqlara SIZMAMASI — qapı. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU QAPI VAR ─── |
| `tests\e2e\test_hr_operations_flow_e2e.py` | 1 | `export_validation`, `use_cases`, `value_objects`, `work_norm` | kompas1.md Faza 10 — genişlənmənin TAM AXINININ simulyasiyası. ────────────────────────────────────────────────────────────────────────────── BU FAYL  |
| `tests\unit\test_password_login_background.py` | 1 | `app`, `theme` | Şifrə ilə giriş FON SAPINDA icra olunur (PERF-6, `app.py::_authenticate`). ─────────────────────────────────────────────────────────────────────────── |
| `tests\unit\test_saga_orchestrator.py` | 1 | `event_bus`, `exceptions`, `saga_orchestrator` | Saga / Compensating Transaction testləri. Spesifikasiya bölmə 1-in əsas zəmanəti burada qorunur: audit-kritik zəncir yarımçıq qalarsa, əməliyyat `PEND |
| `tests\unit\test_shadow_card_width_gate.py` | 1 | — | `shadow=True` YENİ tam-enli kartda görünə bilməz — SÜRƏTLİ AST qapısı. ──────────────────────────────────────────────────────────────────────────────  |
| `tests\unit\test_type_checking_import_safety.py` | 1 | — | `TYPE_CHECKING` altında idxal olunan adın İCRA zamanı çağırılması (v2backlog Faza 15). ─────────────────────────────────────────────────────────────── |
| `tests\unit\test_type_checking_runtime_use.py` | 1 | — | `TYPE_CHECKING` adının İCRA ZAMANI işlədilməsi — reqressiya qapısı. ────────────────────────────────────────────────────────────────────────────── NİY |
| `tests\unit\test_ui_screen_regression_gate.py` | 1 | — | FINAL-UI vizual redizaynı — «heç nə itmədi» qapısı (baseline reqressiyası). ────────────────────────────────────────────────────────────────────────── |

---

# FAZA 11 — PAKETLƏMƏ VƏ YERLƏŞDİRMƏ

Bu bölmə Python-a XASDIR və birbaşa köçmür — məqsəd «gələcək platforma
bunun EKVİVALENTİNİ necə edəcək» sualına cavab verməkdir.

## 11.1 PyInstaller — `.exe`

*Fayl:* `src\KompasOS.spec` (457 sətir)

| Parametr | Dəyər |
|---|---|
| Nəticə adı | `KompasOS` |
| Rejim | `--onedir` (onefile: True) |
| Konsol | False |
| Data dəstləri | `_DATABASE_DATAS`, `_FACE_MODEL_DATAS`, `_ICON_FONT_DATAS`, `_ICON_LICENSE_DATAS` |

**`--onedir` QƏSDƏNDİR:** `--onefile` hər açılışda arxivi `%TEMP%`-ə
açırdı və müştəri maşınında 5–15 saniyə çəkirdi. Ölçülmüş isti açılış:
**0.7 s** (ilk açılış ~5 s — Defender 960 yeni faylı bir dəfəlik yoxlayır).

**`database/` PAKETƏ DÜŞÜR, `.env` DÜŞMÜR.** `provisioning.py` «Bazanı
Avtomatik Qur» axınında sxemi və miqrasiyaları PAKETİN İÇİNDƏN oxuyur.

Ekvivalent tələb: **tək qovluqlu, arxivsiz paket** + sxem/miqrasiya
fayllarının paketə daxil edilməsi + sirlərin paketdən KƏNARDA qalması.

## 11.2 Inno Setup — `Setup.exe`

*Fayl:* `installer\KompasOS.iss` (184 sətir)

| Parametr | Dəyər |
|---|---|
| Tətbiq adı | `{#MyAppName}` |
| Versiya | `{#MyAppVersion}` |
| Səlahiyyət | `admin` |
| Bölmələr | `[Code]`, `[CustomMessages]`, `[Dirs]`, `[Files]`, `[Icons]`, `[Languages]`, `[Run]`, `[Setup]`, `[Tasks]` |

## 11.3 Əməliyyat skriptləri

### `scripts/apply_migrations.py` (268 sətir)

Miqrasiya icraçısı — hansı faylın tətbiq olunduğunu REYESTRDƏ saxlayır. ────────────────────────────────────────────────────────────────────────────── NİYƏ BU SKRİPT LAZIM OLDU ────────────────────────────────────────────────────────────────────────────── DB-5 canlı bazaya qarşı işlədi və 60 miqrasiyadan **11-inin heç vaxt tətbiq olunmadığını** tapdı: 32 cədvəl bazada YOX idi, tətbiq isə onlara ya

**Arqumentlər:** `--all`, `--dry-run`, `--vendor`

### `scripts/check_contrast.py` (471 sətir)

WCAG AA rəng kontrastı yoxlayıcısı (spesifikasiya bölmə 9). QAYDA (spesifikasiyadan): "CI pipeline-a … avtomatik rəng kontrastı/əlçatanlıq (accessibility) yoxlaması daxil edilir; WCAG AA tələbinə cavab verməyən rəng cütü build-i uğursuz edir." "minimum 4.5:1 mətn üçün, 3:1 iri qrafik elementlər üçün" İSTİFADƏ: python scripts/check_contrast.py # tokenləri avtomatik tap python scripts/check_contrast

**Arqumentlər:** `--tokens`, `--pair`, `--include-high-contrast`

### `scripts/create_root_account.py` (293 sətir)

Təchizatçının `Root` hesabını yaradır — VENDOR ALƏTİ (SEC-024). ────────────────────────────────────────────────────────────────────────────── BOŞLUQ NƏ İDİ ────────────────────────────────────────────────────────────────────────────── `first_run_setup.complete()` şərhi belə deyirdi: «Təchizatçı öz hesabını `scripts/onboard_new_tenant.py` ilə açır». Həmin skript isə kimlik, vendor sətri, sxem, see

**Arqumentlər:** `--username`, `--first-name`, `--last-name`, `--tenant-id`, `--force`, `--dry-run`

### `scripts/dev_panel.py` (79 sətir)

Developer Panelini açır — `.env` YÜKLƏNMİŞ mühitdə. ────────────────────────────────────────────────────────────────────────────── NİYƏ AYRICA SKRİPT LAZIMDIR ────────────────────────────────────────────────────────────────────────────── `python -m src.main --gui --developer-mode` təkbaşına İŞLƏMİR və səbəb aşkar deyil: tətbiq `.env` faylını QƏSDƏN oxumur (`main.py::_check_dotenv` — istehsalat maş

### `scripts/migrate_region.py` (413 sətir)

Kirayəçi bazasını BAŞQA REGİONA köçürür (Sinqapur → Frankfurt). ────────────────────────────────────────────────────────────────────────────── NİYƏ BU SKRİPT VAR — ÖLÇÜLMÜŞ SƏBƏB ────────────────────────────────────────────────────────────────────────────── `docs/performance_notes.md`-in ən böyük leveri: baza Sinqapurdadır, istifadəçi Bakıda. TCP əl sıxma ölçüldü (bu maşından, 5 cəhdin ən yaxşısı)

**Arqumentlər:** `--source-dsn`, `--target-dsn`, `--dump-file`, `--dev`, `--dry-run`

### `scripts/onboard_new_tenant.py` (1977 sətir)

Yeni müştəri quraşdırması — bir əmrlə (TENANT-1 Faza 4). ────────────────────────────────────────────────────────────────────────────── BU SKRİPT `.exe`-YƏ PAKETLƏNMİR ────────────────────────────────────────────────────────────────────────────── `src/KompasOS.spec` yalnız `src/` altını yığır; `scripts/` ora düşmür. Bu, təsadüf deyil: skript VENDOR bazasına YAZIR (`tenants` sətri yaradır) və müştə

**Arqumentlər:** `--company`, `--tenant-dsn`, `--vendor-dsn`, `--supabase-ref`, `--anon-key`, `--contact-email`, `--out`, `--dry-run`, `--dev`, `--verify`, `--tenant-id`, `--license-key`

---

# FAZA 12 — KONKURRENSİYA VƏ TƏHLÜKƏSİZLİK QEYDLƏRİ (KRİTİK)

> **BU BÖLMƏ SƏNƏDİN ƏN VACİB HİSSƏSİDİR.** Aşağıdakı beş səhv HƏQİQƏTƏN
> baş verdi, ölçüldü və düzəldildi. Gələcək yenidən-qurmada — Python-da
> davam edilsə də, başqa dilə köçürülsə də — **onlar TƏKRARLANMAMALIDIR**.
>
> Hər biri üçün: NƏ oldu, NECƏ ölçüldü, NİYƏ yarandı, NƏ ilə bağlandı.

---

## 12.0 Niyə bu səhvlərin hamısı EYNİ KÖKDƏNDİR

Beşinin də arxasında bir mülahizə dayanır: **«bu iş fon sapına köçürülsün ki,
interfeys donmasın»**. Mülahizə DOĞRUDUR, lakin natamamdır — iş fon sapına
köçəndə həmin işin TOXUNDUĞU RESURS da paylaşılan olur. Layihədə resursların
üçü native idi (`cv2.VideoCapture`, dlib modelləri, sap hovuzu) və heç birinin
kilidi yox idi.

Ölçülən nəticə: proqram **hər dəqiqə çökürdü** (`0xc0000374`, heap
korrupsiyası) və **düymələr saatlarla cavab vermirdi**.

---

## 12.1 `cv2.VideoCapture` KİLİDSİZ PAYLAŞILIRDI (use-after-free)

**Nə oldu.** Windows Event Log, 26.08.2026 22:15:28:

```
Faulting application: KompasOS.exe      Faulting module: ntdll.dll
Exception code:       0xc0000374        (STATUS_HEAP_CORRUPTION)
```

`error.log`-da həmin an üçün **heç bir traceback yox idi** — bu, özü sübutdur:
çökmə native qatdadır və Python-un `try/except`-i ona ÇATMIR. `app.log`
xronologiyası günahkarı göstərdi: `face_enrollment` ekranı 22:15:10-da açıldı,
proses 18 saniyə sonra öldü.

**Necə yarandı.** `git log -S "_refresh_camera_state"` → commit `45720f3`
(PERF-6) kamera probunu fon sapına köçürdü; qeydiyyatın özü isə ARTIQ fon
sapında idi. Yəni o gündən İKİ `QThreadPool` sapı eyni cihaz obyektinə
toxunurdu:

```
Sap A (enroll):  capture() → _ensure_device() → D → D.read() gözləyir
Sap B (prob):    oxu uğursuz → _release() → D.release()   ← native azad
Sap A:           D.read()                                 ← ölü yaddaş
```

**Necə ölçüldü.** Həqiqi heap korrupsiyasını testdə təkrarlamaq mümkün deyil
(interpretatoru öldürərdi). Ona görə onun ŞƏRTİ ölçüldü: sahtə cihaz eyni anda
neçə sapın içəridə olduğunu sayır. **Kilidsiz: 4 sap** (üstəlik `_warm_up`-da
`NoneType.read` çökməsi). **Kilidlə: maksimum 1.**

**Nə ilə bağlandı.** `camera.py`-də nüsxəyə görə `threading.RLock`
(`is_available`, `capture`, `close`). `RLock`, çünki `capture()` →
`_ensure_device()` → `_warm_up()` zənciri adi kilidlə öz-özünü bloklayardı.
Kilid BÜTÜN kadr seriyasını əhatə edir — kadrlar arası `sleep` müddətində
buraxılma məhz ölü tutacağa qayıtmaq demək olardı.

**Qayda:** *bir native cihaz tutacağı ancaq bir sapın içində ola bilər; kilid
tək-tək çağırışı yox, BÜTÜN əməliyyat seriyasını əhatə etməlidir.*

---

## 12.2 TƏNBƏL SINGLETON İKİQAT QURULURDU

**Nə oldu.** `composition.py::face_engine()` kilidsiz lazy singleton idi:

```python
if self._face_engine is not None:      # ← yoxlama
    return self._face_engine
...                                     # ← ARADA sap dəyişə bilər
self._face_engine = (OpenCvCameraCapture(...), DlibFaceMatcher())
```

İki sap eyni anda `is None` görüb hər biri ÖZ `VideoCapture`-ını açırdı.
**Uduzan nüsxə heç bir dəyişəndə qalmır** — yəni `close_face_engine()` ona
ÇATMIR və native tutacaq yalnız GC-nin ixtiyari sapında buraxılır.

Şərh «TƏK NÜSXƏ olması MƏCBURİDİR» yazırdı — yəni tələb BİLİNİRDİ, sadəcə
kodda zəmanəti yox idi.

**Nə ilə bağlandı.** İkiqat-yoxlamalı kilid. `closer()` çağırışı QƏSDƏN
kiliddən KƏNARDADIR: o, cihaz kilidini gözləyə bilər və bunu mühərrik kilidi
altında etmək bağlanma yolunu tətbiq-geniş dondurardı.

**Qayda:** *şərhdə «tək nüsxə» yazmaq zəmanət deyil; tənbəl qurulma ya kilid
altında olmalı, ya da modul səviyyəsində (idxal anında) qurulmalıdır.*

---

## 12.3 `dlib` MODELLƏRİ QLOBALDIR VƏ SAP-TƏHLÜKƏSİZ DEYİL

**Nə oldu.** `face_recognition/api.py` model fayllarını **MODUL SƏVİYYƏSİNDƏ**
yükləyir (`shape_predictor`, `face_recognition_model_v1`). Yəni `DlibFaceMatcher`
nüsxələrinin sayından ASILI OLMAYARAQ bütün saplar EYNİ native obyekti işlədir.
`compute_face_descriptor` daxili buferlərdən istifadə edir — iki paralel çağırış
prosesin native çökməsi ilə nəticələnir.

Bu, nəzəri risk deyildi: `controllers/face_control.py` (qeydiyyat),
`controllers/kiosk.py` (doğrulama) və `controllers/face_login.py` (giriş) üçü də
işini qlobal `QThreadPool`-a verir.

**Nə ilə bağlandı.** Modul səviyyəsində `_ENGINE_LOCK`; `extract()`-in TAM
gövdəsi onun altındadır. Yalnız `face_encodings` sətrini kilidləmək kifayət
etmirdi — `_largest_face` da qlobal detektor/landmark modellərini çağırır.

**Qayda:** *üçüncü tərəf kitabxananın qlobal vəziyyəti sənin sinif nüsxələrinlə
ölçülmür; «neçə obyekt yaratdım» yox, «kitabxana nəyi paylaşır» soruşulmalıdır.*

---

## 12.4 SAP HOVUZUNUN TÜKƏNMƏSİ («düymələr saatlarla ölüdür»)

**Nə oldu.** Ölçüldü: `QThreadPool.globalInstance().maxThreadCount() == 16`.
Kamera probu hər `refresh()`-də YENİ buraxılırdı, `QRunnable` isə ləğv edilə
bilmir. İlişmiş DirectShow sürücüsündə `read()` native qatda bloklanır — yəni
hər ekran ziyarəti bir sapı ƏBƏDİ udurdu. On altıncıdan sonra tətbiqin BÜTÜN
fon işləri (giriş, ekran oxuma, sübut yükləmə) növbədə qalır.

**Nə ilə bağlandı — üç qat:**

1. Təkrar-buraxılış qapısı (`_camera_task.is_running`).
2. **Kamera üçün AYRILMIŞ, tək saplıq hovuz** (`camera_executor()`). Qapı tək
   başına kifayət etmirdi: o, kontrollerin sahəsindədir, kontroller isə ekranla
   ölür — istifadəçi ekrana qayıdanda yeni kontroller köhnə ilişmiş sap barədə
   heç nə bilmir.
3. Cihaz kilidinə **gözləmə tavanı** (8 s) — kilidin özü yeni risk gətirmişdi.

**Rədd edilən həll:** hovuzu kiçiltmək. 16 → 4 etsək, tükənmə üçün lazım olan
ilişmiş iş sayı da dördə düşərdi, yəni donma DAHA TEZ gələrdi. Problem sapların
çoxluğu deyil, **kamera işinin ümumi hovuzda olması** idi.

**Açıq etiraf:** bu, `QRunnable`-ın MƏCBURİ dayandırılması DEYİL — Python-da
bloklanmış native çağırışı kənardan kəsmək mümkün deyil. Azad edilən
GÖZLƏYƏNdir; ilişən sap sürücü qayıdana qədər qalır.

**Qayda:** *ləğv edilə bilməyən işi ümumi hovuza vermə; bloklana bilən xarici
resursun öz hovuzu olmalıdır.*

---

## 12.5 DONMA ÖLÇÜSÜNÜN ÖZ KOR NÖQTƏSİ

**Nə oldu.** `StallMonitor` əsas sapdakı `QTimer`-dir: donmanı BİTDİKDƏN sonra
ölçür. Əsas sap bir daha açılmasa, taymer heç vaxt işə düşmür — yəni **ən uzun
donma tamamilə görünməz qalır**.

Ölçülən fakt, 26.08.2026 sessiyası:

```
22:06:36  MAIN_THREAD_STALL 1208 ms   ← app.log-un SON sətri
22:06:36 → 22:07:53                    TAM SÜKUT
22:07:53  Windows: AppHangB1
```

77 saniyəlik donma haqqında jurnalda **bir sətir də yox idi**.

**Nə ilə bağlandı.** `MainThreadWatchdog` — nəbzi ƏSAS SAP vurur (mövcud
`QTimer`), yoxlamanı KƏNAR daemon sap aparır. Hədd (3 s) aşılanda əsas sapın
**Python yığınını** `error.log`-a yazır (`MAIN_THREAD_HANG`), donma bitəndə
`MAIN_THREAD_RECOVERED`.

Canlı sınaq: əsas sap 5 saniyə bloklandı, watchdog `hang_ms=1546` yazdı və
yığında dəqiq sətri göstərdi (`time.sleep(5)`).

Modulun başlığındakı «ayrı sap seçilmədi» qərarı AÇIQ şəkildə geri alındı:
onun əsası «dəqiqlik vacib deyil» idi və bu doğrudur — lakin buraxılan şey
dəqiqlik deyilmiş, BİTMƏYƏN donmanın görünməzliyi idi.

**Qayda:** *ölçü aləti ölçdüyü sistemin İÇİNDƏ olmamalıdır. Donmanı əsas sapdan
ölçmək, dayanmış saatla vaxt ölçmək kimidir.*

---

## 12.6 RENDER QATINDA EYNİ SİNİF SƏHVLƏR

Konkurrensiya deyil, lakin eyni «ölçmədən qərar vermə» kökündən:

### `QGraphicsDropShadowEffect` alt ağacı hər repaint-də render edir

Qt effektli widget-i birbaşa çəkmir — BÜTÜN ALT AĞACINI offscreen pixmap-a
render edir və bunu HƏR repaint-də təkrarlayır. Canlı saat saniyədə bir kiçik
repaint yaradırdı, qiyməti isə bütün cədvəllər ödəyirdi:

| Quruluş | Bir saat tiki |
|---|---|
| kölgəli kart + 40 sətirlik cədvəl | 251 paint, 16.2 ms |
| kölgəli kart BOŞ (cədvəl kənarda) | 5 paint, 0.8 ms |
| kölgəsiz | 4 paint, 0.2 ms |

120 sətirdə: 731 paint / 47.1 ms. İstifadəçinin «1 FPS» təsviri budur.

Düzəliş: `Card.showEvent` alt ağacı sayır və 60 widget-dən ağır kartda effekti
söndürür. Nəticə: **418 → 5.3 paint/saniyə**, tam kadr **91 ms → 36 ms**.

**Rədd edilən həll:** `setUpdatesEnabled(False)` və `QLayout.setEnabled(False)`
ayrıca ölçüldü — **hər ikisi 0%** verdi. Qiymət boyama və ya yerləşdirmə deyil,
hər widget-in POLISH-idir.

### Mətn-əsaslı `minimumSizeHint` ekranı genişləndirir

Sarma olmayan `QLabel` bütün cümləni bir sətirdə ölçür və həmin en ekranın
minimum eninə çevrilir. 40 ekranda **19-da 32 belə etiket** var idi, ən pisi
**2628px** tələb edirdi. Ekranlar bir `QStackedWidget` paylaşdığı üçün TƏK
ekran bütün interfeysdə üfüqi zolaq yaradırdı.

Eyni qüsur dörd yerdə üzə çıxdı: izahat etiketləri, `NavButton`, bölmə başlığı,
`DataTable` sütunları, `StatTile`. Hamısı eyni prinsiplə bağlandı — **minimum
en mətndən ASILI OLMAMALIDIR**, mətn isə «…» ilə kəsilib tooltip-də tam qalır.

**Qayda:** *`minimumSizeHint` müqavilədir: «bundan dar ola bilmərəm». Onu
mətnə bağlamaq ekranın enini tərcümə mətninin uzunluğuna bağlamaq deməkdir.*

---

## 12.7 Yenidən-qurma üçün YOXLAMA SİYAHISI

1. Hər **native/qlobal resurs** üçün: sahibi kimdir, kilidi haradadır?
2. Hər **tənbəl singleton** üçün: iki sap eyni anda çağırsa nə olur?
3. Hər **fon işi** üçün: ləğv edilə bilirmi? Bloklana bilərsə öz hovuzu varmı?
4. **Ölçü aləti** ölçdüyü sistemdən kənardadırmı?
5. Hər **effekt/animasiya** üçün: qiyməti ölçülübmü, yoxsa təxmin edilib?
6. Hər **minimum ölçü** üçün: mətndən asılıdırmı?
7. Üçüncü tərəf kitabxananın **qlobal vəziyyəti** varmı?

---
