-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — TAM SIFIRLAMA: istifadəçilər + filiallar + tenant
--  «Proqram 0-dan açılmış kimi olsun.»
-- ═══════════════════════════════════════════════════════════════════════════
--
--  BU FAYL `reset-user-data.sql`-DAN FƏRQLİDİR:
--    • `reset-user-data.sql` MİNİMALDIR — yalnız `employees`; stores və tenant QALIR.
--    • BU fayl tam sıfırlayır — sihirbaz şirkəti, mağazanı və CEO-nu yenidən yaradır.
--
--  ⚠️⚠️  ƏN VACİB XƏBƏRDARLIQ — OXUMADAN İŞLƏTMƏ  ⚠️⚠️
--
--  `TRUNCATE … CASCADE` uyğun SƏTİRLƏRİ deyil, ASILI CƏDVƏLİN HAMISINI boşaldır.
--  `kompasos.positions.tenant_id` → `license_tenants`-ə FK ilə bağlıdır, yəni
--
--      TRUNCATE kompasos.license_tenants CASCADE;
--
--  sistem vəzifələrini (7 sətir, `tenant_id IS NULL`) və onlarla birlikdə
--  `position_permissions`-u (176 sətir) DA silir — halbuki onlar sistem seed-idir və
--  heç bir tenant-a aid deyil.
--
--  Nəticə: sihirbaz «CEO vəzifəsi tapılmadı» ilə dayanır və quraşdırma mümkün olmur.
--  Bu, real olaraq baş verdi (2026-09-20) — ona görə bərpa BU FAYLIN İÇİNDƏDİR.
--
--  NƏ SAXLANILIR: sxem (cədvəl, funksiya, trigger, RLS), `permission_flags` (64),
--  və aşağıdakı 3-cü addımla BƏRPA olunan `positions` (7) + `position_permissions` (176).
--
--  GERİ QAYTARILMIR. Əvvəlcə nəyin silinəcəyini gör:
--      SELECT 'employees', count(*) FROM kompasos.employees
--      UNION ALL SELECT 'stores', count(*) FROM kompasos.stores
--      UNION ALL SELECT 'license_tenants', count(*) FROM kompasos.license_tenants;
--
--  İcra (tövsiyə edilən — search_path və sıra özü qurulur):
--      KompasOS.UI.exe --apply-migrations --migrations-dir "<bu faylın qovluğu>"
--  və ya Supabase SQL Editor → yapışdır → Run.
-- ═══════════════════════════════════════════════════════════════════════════

SET client_encoding = 'UTF8';

-- Köhnə (Python dövrü) bazalarda trigger funksiyalarında `SET search_path` yoxdur və
-- onlar cədvəllərə sxemsiz müraciət edir. SQL Editor-da bu sətir olmasa seed bərpası
-- `42P01: relation "permission_flags" does not exist` ilə dayanır.
SET search_path = kompasos, public;

BEGIN;

-- 1) İstifadəçilər — FK ilə bağlı hər şey (audit_logs, sessions, fines …) CASCADE ilə gedir.
TRUNCATE TABLE kompasos.employees CASCADE;

-- 2) Filiallar. AYRICA lazımdır: `stores` `employees`-dən asılı deyil.
TRUNCATE TABLE kompasos.stores CASCADE;

-- 3) Tenant lövbəri. ⚠️ Bu, yuxarıdakı xəbərdarlıqdakı sətirdir — `positions` və
--    `position_permissions` DA boşalır. Onlar 4-cü addımda bərpa olunur.
TRUNCATE TABLE kompasos.license_tenants CASCADE;

-- 4) Throttle/kilid qalıqları — cədvəl yoxdursa blok sınmasın deyə şərtli.
DO $reset$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.tables
                WHERE table_schema='kompasos' AND table_name='store_pin_throttle')
    THEN TRUNCATE TABLE kompasos.store_pin_throttle; END IF;

    IF EXISTS (SELECT 1 FROM information_schema.tables
                WHERE table_schema='kompasos' AND table_name='support_chat_throttle')
    THEN TRUNCATE TABLE kompasos.support_chat_throttle; END IF;
END
$reset$;

COMMIT;


-- ═══════════════════════════════════════════════════════════════════════════
--  5) SİSTEM SEED-İNİN BƏRPASI — MƏCBURİDİR, ATLANMAZ
--
--  Yuxarıdakı CASCADE `positions` və `position_permissions`-u apardı. Sihirbaz
--  CEO vəzifəsini `role_code = 'CEO'` ilə axtarır — bu sətirlər olmadan quraşdırma
--  MÜMKÜN DEYİL.
--
--  Mənbə: `installer/reseed-system-positions.sql` (00-base-schema.sql-dən çıxarılıb).
--  Həmin faylı BU FAYLDAN SONRA işlət:
--
--      KompasOS.UI.exe --apply-migrations --migrations-dir "<qovluq>"
--      (hər ikisi eyni qovluqda olsun — ad sırası düzgün icra verir)
--
--  və ya SQL Editor-da `reseed-system-positions.sql`-i ayrıca Run et.
-- ═══════════════════════════════════════════════════════════════════════════


-- ── YOXLAMA — 5-ci addımdan SONRA işlət ───────────────────────────────────
SELECT 'employees'            AS cedvel, count(*) AS say, '0'   AS gozlenilen FROM kompasos.employees
UNION ALL SELECT 'stores',            count(*), '0'   FROM kompasos.stores
UNION ALL SELECT 'license_tenants',   count(*), '0'   FROM kompasos.license_tenants
UNION ALL SELECT 'positions (sistem)',count(*), '7'   FROM kompasos.positions WHERE tenant_id IS NULL
UNION ALL SELECT 'permission_flags',  count(*), '64'  FROM kompasos.permission_flags
UNION ALL SELECT 'position_permissions', count(*), '176' FROM kompasos.position_permissions
ORDER BY 1;
