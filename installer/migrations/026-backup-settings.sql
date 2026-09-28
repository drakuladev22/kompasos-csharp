-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — EHTİYAT NÜSXƏ QURAŞDIRMASI (backup_settings)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  Canlı yoxlama (2026-09-27): «Ehtiyat Nüsxə» ekranı yalnız `pending://` sətri yazırdı,
--  faktiki nüsxə faylı YOX idi. Yeni mühərrik (TenantBackupService) şirkətin məlumatını
--  şifrəli fayla yazır. Bu cədvəl hər şirkətin:
--    • nüsxə qovluğunu (şəbəkə qovluğu / xarici disk),
--    • AÇIQ açarını (nüsxə yaratmaq üçün — insansız gecə işi bununla işləyir),
--    • bərpa şifrəsi ilə QORUNAN gizli açarını (Argon2id + AES-256-GCM; şifrəsiz açılmır),
--    • sonuncu uğur/xəta nəticəsini saxlayır.
--
--  TƏHLÜKƏSİZLİK
--  ─────────────
--  Cədvəldə açıq sirr YOXDUR: gizli açar yalnız bərpa şifrəsi ilə açılır, şifrənin özü
--  heç yerdə saxlanmır. Eyni qorunan açar HƏR nüsxə faylının başlığında da var — baza itsə
--  belə fayl + şifrə kifayətdir.
--
--  TƏTBİQ OLUNMASA
--  ───────────────
--  Ekran «026 miqrasiyasını tətbiq edin» deyir; gecə işçisi sükutla keçir. Heç bir mövcud
--  davranış dəyişmir.
--
--  İDEMPOTENT: CREATE IF NOT EXISTS + şərti məhdudiyyətlər; təkrar qaçış heç nə dəyişmir.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

CREATE TABLE IF NOT EXISTS kompasos.backup_settings (
    tenant_id              uuid NOT NULL,
    folder_path            text NOT NULL,
    public_key             bytea NOT NULL,
    protected_private_key  text NOT NULL,
    key_fingerprint        text NOT NULL,
    configured_by          uuid,
    configured_at          timestamp with time zone DEFAULT now() NOT NULL,
    updated_at             timestamp with time zone DEFAULT now() NOT NULL,
    last_success_at        timestamp with time zone,
    last_error             text,
    last_error_at          timestamp with time zone
);

COMMENT ON TABLE kompasos.backup_settings IS
    'Şirkətin ehtiyat nüsxə quraşdırması: qovluq, açıq açar və bərpa şifrəsi ilə qorunan gizli açar (Argon2id + AES-256-GCM). Açıq sirr saxlanmır.';

DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos'
          AND cl.relname = 'backup_settings'
          AND co.conname = 'backup_settings_pkey')
    THEN
        ALTER TABLE kompasos.backup_settings
            ADD CONSTRAINT backup_settings_pkey PRIMARY KEY (tenant_id);
    END IF;
END
$mig$;

DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos'
          AND cl.relname = 'backup_settings'
          AND co.conname = 'backup_settings_tenant_id_fkey')
    THEN
        ALTER TABLE kompasos.backup_settings
            ADD CONSTRAINT backup_settings_tenant_id_fkey
            FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE;
    END IF;
END
$mig$;

DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos'
          AND cl.relname = 'backup_settings'
          AND co.conname = 'backup_settings_configured_by_fkey')
    THEN
        ALTER TABLE kompasos.backup_settings
            ADD CONSTRAINT backup_settings_configured_by_fkey
            FOREIGN KEY (configured_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL;
    END IF;
END
$mig$;

ALTER TABLE kompasos.backup_settings ENABLE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON kompasos.backup_settings;
CREATE POLICY tenant_isolation ON kompasos.backup_settings
    FOR ALL TO public
    USING (tenant_id = kompasos.current_tenant_id())
    WITH CHECK (tenant_id = kompasos.current_tenant_id());

DO $mig$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kompasos_app') THEN
        GRANT SELECT, INSERT, UPDATE ON kompasos.backup_settings TO kompasos_app;
    END IF;
END
$mig$;

-- ───────────────────────────────────────────────────────────────────────────
--  ROOT PARAMETRLƏRİ: nüsxə mühərriki BACKUP_MIN_RETENTION_DAYS və
--  BACKUP_DUMP_TIMEOUT_SECONDS-u oxuyur — Root panelində görünməli və bazada sətri
--  olmalıdır. 013 tətbiq olunub (çeksum), ona görə ayrıca funksiya + trigger (018/025 kimi).
--  ON CONFLICT DO NOTHING: operatorun seçdiyi dəyər təkrar qaçışda qorunur.
-- ───────────────────────────────────────────────────────────────────────────
CREATE OR REPLACE FUNCTION kompasos.seed_backup_limits(p_tenant_id uuid)
 RETURNS void
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO kompasos.system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (p_tenant_id, 'BACKUP_MIN_RETENTION_DAYS', '30', 'INTEGER', '30', '3650',
         'Ehtiyat nüsxə — saxlanmanın döşəməsi (gün)'),
        (p_tenant_id, 'BACKUP_DUMP_TIMEOUT_SECONDS', '3600', 'INTEGER', '60', '86400',
         'Ehtiyat nüsxə — vaxt həddi (san)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
END;
$function$;

SELECT kompasos.seed_backup_limits(t.tenant_id)
  FROM kompasos.license_tenants t;

CREATE OR REPLACE FUNCTION kompasos.seed_backup_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    PERFORM kompasos.seed_backup_limits(NEW.tenant_id);
    RETURN NEW;
END;
$function$;

DROP TRIGGER IF EXISTS trg_seed_backup_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_backup_limits
    AFTER INSERT ON kompasos.license_tenants
    FOR EACH ROW EXECUTE FUNCTION kompasos.seed_backup_limits_for_new_tenant();

COMMIT;
