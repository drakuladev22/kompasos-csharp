-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — KPI XALLARI VƏ HƏDİYYƏLƏR
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN (sahibin qərarı 2026-09-28)
--  ───────────────────────────────────
--  «1C üzərindən KPI balları aylıq satışa uyğun bal sistemi ilə hesablanacaq; hər ay bu
--  ballara əsasən hədiyyələr olacaq; satıcı istəməsə xallar olduğu kimi qalacaq, sonrakı
--  ayın xalı üstünə gələcək; hədiyyə əlavə etmək üçün Root təyin etsin kim əlavə etsin;
--  satışların və balların təsdiqi üçün də Root təyin etsin kim təsdiqləyəcək; bal Root
--  parametri olsun — tutaq ki 1000 AZN satış 1 baldır».
--
--  BU FAYL NƏ EDİR
--  ────────────────
--  1) Üç yeni icazə flag-i (67–69) — «kim» sualının cavabı:
--       can_approve_sales_points — aylıq satış xallarını təsdiqləyir
--       can_manage_rewards       — hədiyyə kataloqunu idarə edir
--       can_fulfil_rewards       — hədiyyə sorğularını icra edir (yeni sorğu bildirişi ona)
--     Defolt: ROOT və CEO. Root onları vəzifə matrisində istənilən rola açır
--     (`PermissionCatalog.IsAdjustableOnSystemRoles`).
--  2) `SALES_POINTS_CURRENCY_PER_POINT` Root parametri — defolt 1000 AZN = 1 xal.
--  3) 6 aylıq xal sıfırlaması SÖNDÜRÜLÜR — xal aydan-aya köçür.
--
--  TƏHLÜKƏSİZLİK
--  ─────────────
--  Üç flag anti-fraud DEYİL, kamera-only DEYİL, hardlock daşımır (`hardlock_level = 0`) —
--  vəzifə ayrılığı zəmanətlərinə (CLAUDE.md §5) toxunmur. Qərar verdikləri üçün öz-özünə
--  qadağa DOMENDƏDİR: öz aylıq xalını təsdiqləmək (`MonthlySalesPointsUseCase`) və öz hədiyyə
--  sorğusunu icra etmək (`RewardRedemption.EnsureNotSelf`) bloklanır.
--
--  TƏTBİQ OLUNMASA
--  ───────────────
--  Kod işləyir, lakin flag-lər bazada olmadığı üçün HEÇ KİM (CEO da) üç ekranı görmür —
--  icazələr bazadan oxunur. Satıcının «Hədiyyələr» bölməsi açılır, kataloq isə boş qalır.
--  Dərəcə kodun fallback-ından (1000) oxunur.
--
--  İDEMPOTENT: hər INSERT `ON CONFLICT DO NOTHING`, funksiyalar `CREATE OR REPLACE`.
--  Operatorun ƏL İLƏ geri aldığı qrant BƏRPA OLUNMUR, seçdiyi dərəcə ÜZƏRİNƏ YAZILMIR.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ── 1) İcazə flag-ləri ────────────────────────────────────────────────────
-- Bir sətirdə — `BaseSchemaMigrationContractTests` `VALUES ('<kod>',` naxışını axtarır.
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_approve_sales_points', 'SATIS_MUKAFAT', 'Aylıq satış xallarını təsdiqlə', '1C satışından hesablanan aylıq xalı işçilərə yazır (öz xalı istisna)', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_rewards', 'SATIS_MUKAFAT', 'Hədiyyə kataloqunu idarə et', 'Hədiyyə əlavə et, qiymət/stok dəyiş, passivləşdir', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_fulfil_rewards', 'SATIS_MUKAFAT', 'Hədiyyə sorğularını icra et', 'Hədiyyə sorğusunu təsdiqlə / göndərildi / rədd (öz sorğusu istisna)', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;

-- Rol matrisi — kodla (`PermissionCatalog`) eyni: ROOT və CEO.
-- Sistem şablonu (tenant_id IS NULL) — yeni şirkətlərin mənbəyi. Hər flag AYRI ifadədədir:
-- `PermissionMatrixContractTests` qrantı məhz bu formada oxuyub kataloqla tutuşdurur.
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_approve_sales_points', true
  FROM kompasos.positions p
 WHERE p.tenant_id IS NULL
   AND p.code IN ('ROOT', 'CEO')
ON CONFLICT (position_id, flag_code) DO NOTHING;

INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_manage_rewards', true
  FROM kompasos.positions p
 WHERE p.tenant_id IS NULL
   AND p.code IN ('ROOT', 'CEO')
ON CONFLICT (position_id, flag_code) DO NOTHING;

INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_fulfil_rewards', true
  FROM kompasos.positions p
 WHERE p.tenant_id IS NULL
   AND p.code IN ('ROOT', 'CEO')
ON CONFLICT (position_id, flag_code) DO NOTHING;

-- MÖVCUD şirkətlərin vəzifələri. Ayrıca INSERT olmasaydı qrant yalnız bundan SONRA yaradılan
-- şirkətlərdə olardı — mövcud müştəridə CEO ekranları görməzdi (024 ilə eyni səbəb).
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, f.flag_code, true
  FROM kompasos.positions p
 CROSS JOIN (VALUES ('can_approve_sales_points'), ('can_manage_rewards'), ('can_fulfil_rewards')) AS f(flag_code)
 WHERE p.tenant_id IS NOT NULL
   AND p.code IN ('ROOT', 'CEO')
ON CONFLICT (position_id, flag_code) DO NOTHING;

-- ── 2) Root parametri: neçə AZN satış = 1 xal ────────────────────────────
-- Mövcud şirkətlər. Sətir baza sxemi ilə artıq yaranıbsa (köhnə defolt 100) ÜZƏRİNƏ
-- YAZILMIR — operatorun seçimi ilə köhnə defoltu ayırmaq mümkün deyil; dəyər Root
-- panelindən dəyişdirilir («Satış xalları & Hədiyyə» bölməsi).
CREATE OR REPLACE FUNCTION kompasos.seed_sales_points_rate(p_tenant_id uuid)
 RETURNS void
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO kompasos.system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (p_tenant_id, 'SALES_POINTS_CURRENCY_PER_POINT', '1000', 'DECIMAL', '1', '100000',
         'Satış xalı — neçə AZN satış = 1 xal (aylıq cəm aşağı yuvarlaqlaşdırılır)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
END;
$function$;

SELECT kompasos.seed_sales_points_rate(t.tenant_id)
  FROM kompasos.license_tenants t;

CREATE OR REPLACE FUNCTION kompasos.seed_sales_points_rate_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    PERFORM kompasos.seed_sales_points_rate(NEW.tenant_id);
    RETURN NEW;
END;
$function$;

-- AD QƏSDƏN «trg_seed_a_…»-dır. Postgres eyni hadisənin trigger-lərini AD SIRASI ilə işlədir;
-- baza sxemindəki `trg_seed_domain_value_object_limits` eyni açarı KÖHNƏ defoltla (100) yazır.
-- Bu trigger ondan ƏVVƏL işləyir, 1000 yazır, o isə `ON CONFLICT DO NOTHING` ilə keçir. Böyük
-- baza funksiyasını bütöv köçürüb bir rəqəmi dəyişmək (012/021 üsulu) burada 30+ açarı
-- ikinci yerdə saxlamaq olardı.
DROP TRIGGER IF EXISTS trg_seed_a_sales_points_rate ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_a_sales_points_rate
    AFTER INSERT ON kompasos.license_tenants
    FOR EACH ROW EXECUTE FUNCTION kompasos.seed_sales_points_rate_for_new_tenant();

-- ── 3) 6 aylıq xal sıfırlaması SÖNDÜRÜLÜR ────────────────────────────────
-- Sahibin qaydası: xal aydan-aya köçür. Köhnə funksiya 1 Yanvar / 1 İyul-da BÜTÜN aktiv
-- xalları REVERSED edirdi — hədiyyəyə xərclənmiş (FULFILLED) sorğular isə qalırdı, yəni
-- sıfırlamadan sonra işçinin balansı mənfiyə düşüb 0-da ilişərdi. C# kodu bu funksiyanı
-- ÇAĞIRMIR (`run_all_scheduled_jobs` heç yerdə planlaşdırılmayıb), lakin xarici pg_cron
-- quraşdırması çağırsa yığılmış xal itərdi. Funksiya imzası saxlanılır (çağıran sınmasın),
-- gövdə heç nə etmir.
CREATE OR REPLACE FUNCTION kompasos.cron_reset_sales_points()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    -- 027: xal kumulyativdir — sıfırlama yoxdur (sahibin qərarı 2026-09-28).
    RETURN 0;
END;
$function$;

-- Sıfırlama yoxdursa «xallarınız sıfırlanacaq» bildirişi yalan olardı.
CREATE OR REPLACE FUNCTION kompasos.cron_notify_points_reset_upcoming()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    -- 027: xal kumulyativdir — sıfırlama xəbərdarlığı yoxdur.
    RETURN 0;
END;
$function$;

-- ── 4) Sorğu dəstəyi ──────────────────────────────────────────────────────
-- Aylıq təsdiq «bu ay üçün artıq verilmiş xal»ı hər işçi üçün (tenant, ay) üzrə soruşur.
CREATE INDEX IF NOT EXISTS ix_points_ledger_month
    ON kompasos.points_ledger (tenant_id, period_start, employee_id)
    WHERE status <> 'REVERSED'::kompasos.points_entry_status;

-- Aylıq satış cəmi (tenant, tarix) üzrə süzülür.
CREATE INDEX IF NOT EXISTS ix_sales_transactions_tenant_date
    ON kompasos.sales_transactions (tenant_id, transaction_date);

-- ── YOXLAMA ───────────────────────────────────────────────────────────────
DO $check$
DECLARE
    missing integer;
BEGIN
    SELECT count(*) INTO missing
      FROM kompasos.positions p
     CROSS JOIN (VALUES ('can_approve_sales_points'), ('can_manage_rewards'), ('can_fulfil_rewards')) AS f(flag_code)
     WHERE p.code = 'CEO'
       AND NOT EXISTS (
           SELECT 1 FROM kompasos.position_permissions pp
            WHERE pp.position_id = p.id AND pp.flag_code = f.flag_code AND pp.granted);

    IF missing > 0 THEN
        RAISE WARNING 'KPI/hədiyyə flag-ləri: % CEO qrantı YOXDUR (operator əl ilə geri almış ola bilər).', missing;
    ELSE
        RAISE NOTICE 'KPI/hədiyyə flag-ləri: bütün CEO vəzifələri qrantlıdır.';
    END IF;
END
$check$;

COMMIT;
