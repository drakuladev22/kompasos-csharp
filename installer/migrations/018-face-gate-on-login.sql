-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — GİRİŞDƏ ÜZ QAPISI AÇARI (FACE_GATE_ON_LOGIN_ENABLED)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  Parol doğrulandıqdan sonra üz təsdiqi istənilir. Bu açar həmin qapını Root
--  panelindən açıb-söndürməyə imkan verir.
--
--  NİYƏ AÇAR, SABİT DEYİL
--  ───────────────────────
--  Üz qeydiyyatı bütün işçilər üçün tamamlanmamış ola bilər. Qapını vaxtından
--  əvvəl məcburi etmək adamları öz proqramlarından kənarda qoyardı. Bu, struktur
--  zəmanət DEYİL — həqiqi qoruma onsuz da qeydiyyatı OLAN işçiyə tətbiq olunur
--  (CLAUDE.md §5: struktur zəmanət olmayan hər şey soft-coded-dir).
--
--  DEFOLT AÇIQDIR — və bu, heç kimi kilidləmir
--  ────────────────────────────────────────────
--  Üzü qeydiyyatdan keçməmiş işçi `FaceGateOutcome.NotApplicable` ilə buraxılır.
--  Yəni açar açıq olsa da, yalnız üzü qeydiyyatda olanlar yoxlanılır. Canlı bazada
--  ölçüldü (2026-09-21): `m.dev` — qeydiyyat YOXDUR, `r.adm` — VAR.
--
--  NİYƏ 013 REDAKTƏ EDİLMİR
--  ─────────────────────────
--  `013-seed-root-catalog.sql` tətbiq olunub və çeksumu `schema_migrations`-dadır;
--  faylı dəyişsək qoşucu onu TƏKRAR İCRA ETMİR və sətir heç bir bazaya çatmaz.
--  Eyni səbəblə `017` də toxunulmur — o da artıq tətbiq olunub.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

CREATE OR REPLACE FUNCTION kompasos.seed_face_gate_flag(p_tenant_id uuid)
 RETURNS void
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO kompasos.system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES (p_tenant_id, 'FACE_GATE_ON_LOGIN_ENABLED', '1', 'BOOLEAN', NULL, NULL,
            'Üz — girişdə təsdiq tələb olunsun')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
END;
$function$;

-- Mövcud tenant-lar.
SELECT kompasos.seed_face_gate_flag(t.tenant_id)
  FROM kompasos.license_tenants t;

-- Yeni tenant-lar.
CREATE OR REPLACE FUNCTION kompasos.seed_face_gate_flag_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    PERFORM kompasos.seed_face_gate_flag(NEW.tenant_id);
    RETURN NEW;
END;
$function$;

--  `CREATE TRIGGER ... IF NOT EXISTS` PostgreSQL-də yoxdur — əvvəlcə DROP.
DROP TRIGGER IF EXISTS trg_seed_face_gate_flag ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_face_gate_flag
    AFTER INSERT ON kompasos.license_tenants
    FOR EACH ROW EXECUTE FUNCTION kompasos.seed_face_gate_flag_for_new_tenant();

COMMIT;
