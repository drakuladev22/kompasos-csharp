-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — YENİ BİLDİRİŞ SƏSİ AÇARI (NOTIFICATION_SOUND_ENABLED)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  Sahibin tələbi (2026-09-27): «notifications-a səs də əlavə et». Zəngə yeni
--  bildiriş düşəndə Windows-un bildiriş səsi çalınır. Açar Root panelindən səsi
--  söndürməyə imkan verir (məs. səssiz ofis və ya müştəri zalındakı kompüter).
--
--  NİYƏ AÇAR, SABİT DEYİL
--  ───────────────────────
--  Səs struktur zəmanət DEYİL — rahatlıqdır (CLAUDE.md §5: struktur zəmanət olmayan
--  hər şey soft-coded-dir). Qonşu `CHAT_NOTIFICATION_SOUND_ENABLED` eyni formadadır.
--
--  TƏTBİQ OLUNMASA
--  ───────────────
--  Davranış DƏYİŞMİR: kod `DefaultLimits`-ə (açıq) düşür. Yalnız Root-dan dəyişdirilən
--  dəyər bazada saxlanılacaq sətir tapmır.
--
--  NİYƏ 013 REDAKTƏ EDİLMİR
--  ─────────────────────────
--  `013-seed-root-catalog.sql` tətbiq olunub və çeksumu `schema_migrations`-dadır;
--  faylı dəyişsək qoşucu onu TƏKRAR İCRA ETMİR (`018` ilə eyni səbəb).
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

CREATE OR REPLACE FUNCTION kompasos.seed_notification_sound_flag(p_tenant_id uuid)
 RETURNS void
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO kompasos.system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES (p_tenant_id, 'NOTIFICATION_SOUND_ENABLED', '1', 'BOOLEAN', NULL, NULL,
            'Bildirişlər — yeni bildiriş səsi')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
END;
$function$;

-- Mövcud tenant-lar.
SELECT kompasos.seed_notification_sound_flag(t.tenant_id)
  FROM kompasos.license_tenants t;

-- Yeni tenant-lar.
CREATE OR REPLACE FUNCTION kompasos.seed_notification_sound_flag_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    PERFORM kompasos.seed_notification_sound_flag(NEW.tenant_id);
    RETURN NEW;
END;
$function$;

--  `CREATE TRIGGER ... IF NOT EXISTS` PostgreSQL-də yoxdur — əvvəlcə DROP.
DROP TRIGGER IF EXISTS trg_seed_notification_sound_flag ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_notification_sound_flag
    AFTER INSERT ON kompasos.license_tenants
    FOR EACH ROW EXECUTE FUNCTION kompasos.seed_notification_sound_flag_for_new_tenant();

COMMIT;
