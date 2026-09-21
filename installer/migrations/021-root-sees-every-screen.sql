-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ════════════════════════════════════════════════════════════════════════════
-- 021 — SİSTEM SAHİBİ (ROOT) BÜTÜN EKRANLARI GÖRÜR
-- ════════════════════════════════════════════════════════════════════════════
--
-- NƏ SINMIŞDI (QA rol gəzintisində ölçüldü, 2026-09-21).
-- Root 69 marşrutdan 66-sını görürdü. Üç ekran — «Cərimə ver» (`manual-fine`),
-- «Qayıdış Təsdiqi» (`leave-verification`), «Gəliş Təsdiq Növbəsi»
-- (`attendance-approval`) — sistem sahibinə BAĞLI idi, çünki marşrut qapıları
-- `can_issue_fines` / `can_verify_returns` flag-lərini tələb edir və Root onları
-- struktur qayda ilə TUTA BİLMİRDİ.
--
-- NİYƏ İSTİSNA HAQLIDIR. Sənədləşdirilmiş zəmanət (CLAUDE.md §5 və bu funksiyadakı
-- BİRİNCİ qayda) belədir: «anti-fraud flag `MAGAZA_MENECERI`/`SATICI` rolunda ola
-- bilməz». Root orada YOXDUR. Üçüncü qayda («yalnız kamera-tipli rol») tətbiqi
-- sənəddən GENİŞ edirdi — sahibi də tuturdu. Birinci qayda TOXUNULMADI: mağaza-pilləli
-- rollar (kod, prioritet ≥ 4 və `is_store_tier` üzrə) əvvəlki kimi bloklanır.
--
-- NƏYİN QARŞISINI ALMIR (açıq qeyd): Root artıq `can_publish_fines` daşıyır, indi
-- `can_issue_fines` də ala bilər — yəni öz yazdığı cəriməni özü nəşr edə bilər. Root
-- üçün bu, onsuz da mövcud vəziyyətdir (DB keçidi, break-glass, hardlock hamısı ondadır)
-- və yeganə nəzarət audit jurnalıdır — hər addım oraya yazılır.
--
-- KAMERA AYRILIĞI DƏYİŞMİR: `excludes_camera_role` (cəriməni yaradan onu təsdiqləyə
-- bilməz) və SEC-001 (kamera rolu dual-control daşımaz) qaydaları olduğu kimi qalır.
-- ════════════════════════════════════════════════════════════════════════════

BEGIN;

-- ─── 1. TRIGGER: üçüncü qayda Root-u istisna edir ───────────────────────────
--
-- Funksiya BÜTÖV yenidən yazılır (`CREATE OR REPLACE` hissə-hissə redaktə etmir).
-- Mətn `00-base-schema.sql`-dəki nüsxədən götürülüb; YEGANƏ fərq üçüncü qaydadakı
-- `AND v_position_code IS DISTINCT FROM 'ROOT'` şərtidir.
CREATE OR REPLACE FUNCTION kompasos.enforce_anti_fraud_segregation()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_is_anti_fraud   BOOLEAN;
    v_is_camera_only  BOOLEAN;
    v_excl_camera     BOOLEAN;
    v_position_code   TEXT;
    v_priority        SMALLINT;
    v_is_camera_type  BOOLEAN;
    v_is_store_tier   BOOLEAN;
BEGIN
    SELECT is_anti_fraud, is_camera_only, excludes_camera_role
      INTO v_is_anti_fraud, v_is_camera_only, v_excl_camera
      FROM permission_flags
     WHERE code = NEW.flag_code;

    IF NOT COALESCE(v_is_anti_fraud, FALSE)
       AND NOT COALESCE(v_is_camera_only, FALSE)
       AND NOT COALESCE(v_excl_camera, FALSE) THEN
        RETURN NEW;
    END IF;

    IF TG_TABLE_NAME = 'position_permissions' THEN
        SELECT code, priority, is_camera_type, is_store_tier
          INTO v_position_code, v_priority, v_is_camera_type, v_is_store_tier
          FROM positions WHERE id = NEW.position_id;
    ELSE
        SELECT p.code, p.priority, p.is_camera_type, p.is_store_tier
          INTO v_position_code, v_priority, v_is_camera_type, v_is_store_tier
          FROM employees e JOIN positions p ON p.id = e.position_id
         WHERE e.id = NEW.user_id;
    END IF;

    -- (a) Sistem rolları — adbaad qadağa (DƏYİŞMİR — sənədləşdirilmiş zəmanət budur).
    -- (b) Prioritet 4 (ən aşağı pillə) — HƏR rol, custom da daxil.
    -- (c) T6: `is_store_tier` açıq işarəli custom rol da eyni qadağaya tabedir.
    IF v_position_code IN ('MAGAZA_MENECERI', 'SATICI')
       OR COALESCE(v_priority, 0) >= 4
       OR COALESCE(v_is_store_tier, FALSE) THEN
        RAISE EXCEPTION
            'ANTI-FRAUD POZUNTUSU: "%" flag-i "%" rolundakı istifadəçiyə verilə bilməz '
            '(bölmə 3, vəzifə ayrılığı hardlock-u; prioritet=%)',
            NEW.flag_code, COALESCE(v_position_code, '?'), COALESCE(v_priority, -1);
    END IF;

    IF COALESCE(v_excl_camera, FALSE) AND COALESCE(v_is_camera_type, FALSE) THEN
        RAISE EXCEPTION
            'VƏZİFƏ AYRILIĞI: "%" flag-i kamera-tipli rola verilə bilməz '
            '(cəriməni yaradan onu təsdiq edə bilməz)', NEW.flag_code;
    END IF;

    -- ROOT İSTİSNASI burada — yuxarıdakı başlıqda səbəbi yazılıb.
    IF COALESCE(v_is_camera_only, FALSE)
       AND NOT COALESCE(v_is_camera_type, FALSE)
       AND v_position_code IS DISTINCT FROM 'ROOT' THEN
        RAISE EXCEPTION
            'ANTI-FRAUD POZUNTUSU: "%" flag-i yalnız kamera-tipli rollarda '
            '(və sistem sahibi Root-da) ola bilər', NEW.flag_code;
    END IF;

    -- SEC-001: kamera-tipli rol dual-control TƏSDİQİNİ daşıya bilməz.
    IF NEW.flag_code = 'can_approve_dual_control_override'
       AND COALESCE(v_is_camera_type, FALSE) THEN
        RAISE EXCEPTION
            'SEC-001: dual-control təsdiqi kamera-tipli rola verilə bilməz';
    END IF;

    RETURN NEW;
END;
$function$;

-- ─── 2. DÖRD FLAG HƏR ROOT VƏZİFƏSİNƏ VERİLİR ───────────────────────────────
--
-- Sistem şablonu (`tenant_id IS NULL`) VƏ mövcud şirkətlərin nüsxələri. Şablonun
-- yenilənməsi vacibdir: `seed_tenant_defaults()` yeni şirkətə məhz oradan kopyalayır,
-- əks halda bugünkü şirkətlər düzələr, sabahkılar yenə bağlı açılardı.
-- (a) SİSTEM ŞABLONU. Forma qəsdən `00-base-schema.sql`-dəki qrant sətirləri ilə
--     eynidir — `PermissionMatrixContractTests` matrisi məhz bu formadan oxuyur və
--     kod kataloqu ilə tutuşdurur. Başqa yazılışda qapı «miqrasiyalarda çatışmır»
--     deyib sınardı, halbuki qrant faktiki olaraq verilmiş olardı.
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_issue_fines', true FROM kompasos.positions p
 WHERE p.tenant_id IS NULL AND p.code = 'ROOT'
ON CONFLICT (position_id, flag_code) DO UPDATE SET granted = TRUE;

INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_verify_returns', true FROM kompasos.positions p
 WHERE p.tenant_id IS NULL AND p.code = 'ROOT'
ON CONFLICT (position_id, flag_code) DO UPDATE SET granted = TRUE;

INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_override_return_time', true FROM kompasos.positions p
 WHERE p.tenant_id IS NULL AND p.code = 'ROOT'
ON CONFLICT (position_id, flag_code) DO UPDATE SET granted = TRUE;

INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_approve_dual_control_override', true FROM kompasos.positions p
 WHERE p.tenant_id IS NULL AND p.code = 'ROOT'
ON CONFLICT (position_id, flag_code) DO UPDATE SET granted = TRUE;

-- (b) MÖVCUD ŞİRKƏTLƏRİN NÜSXƏLƏRİ. Şablon yeni şirkətlər üçündür; bugünkü
--     quraşdırmalarda Root vəzifəsi artıq kopyalanıb və şablonun yenilənməsi ona
--     ÖZ-ÖZÜNƏ çatmır. Bu sətir olmasa sahib mövcud şirkətində ekranları yenə
--     görməzdi — düzəliş yalnız gələcək müştərilərə işləyərdi.
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, f.flag_code, TRUE
  FROM kompasos.positions p
 CROSS JOIN (VALUES
        ('can_issue_fines'),
        ('can_verify_returns'),
        ('can_override_return_time'),
        ('can_approve_dual_control_override')
     ) AS f(flag_code)
 WHERE p.code = 'ROOT'
   AND p.is_system = TRUE
   AND p.tenant_id IS NOT NULL
ON CONFLICT (position_id, flag_code) DO UPDATE SET granted = TRUE;

COMMIT;
