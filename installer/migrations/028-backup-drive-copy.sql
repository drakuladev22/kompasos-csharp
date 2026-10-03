-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — EHTİYAT NÜSXƏNİN GOOGLE DRIVE-A İKİNCİ NÜSXƏSİ
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN (sahibin qərarı 2026-10-03)
--  ───────────────────────────────────
--  Nüsxə yalnız bir qovluqdadır — kompüter/server sıradan çıxsa nüsxə də gedir. İkinci
--  nüsxə şirkətin qoşulu Google Drive-ına yüklənir (bax docs/superpowers/specs/
--  2026-10-03-backup-drive-copy-design.md).
--
--  «GÖZLƏYİR» YAZILMIR, HESABLANIR: açar açıq ∧ created_at ≥ drive_copy_since ∧
--  drive_file_id IS NULL. Mövcud nüsxə SQL-i dəyişmir — bu fayl tətbiq olunmasa da lokal
--  nüsxə əvvəlki kimi işləyir, yalnız Drive açarı «028 tətbiq olunmayıb» deyir.
--
--  FK YOXDUR (drive_connection_id): bağlantı sətri silinsə belə qeyd qalmalıdır; silmə
--  yolu tapılmayan bağlantını «yetim fayl» kimi jurnala yazır.
--
--  İDEMPOTENT: ADD COLUMN IF NOT EXISTS, CREATE INDEX IF NOT EXISTS, şərti GRANT.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

ALTER TABLE kompasos.backup_settings
    ADD COLUMN IF NOT EXISTS drive_copy_enabled boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS drive_copy_since   timestamp with time zone;

ALTER TABLE kompasos.backup_records
    ADD COLUMN IF NOT EXISTS drive_file_id       text,
    ADD COLUMN IF NOT EXISTS drive_connection_id uuid,
    ADD COLUMN IF NOT EXISTS drive_uploaded_at   timestamp with time zone,
    ADD COLUMN IF NOT EXISTS drive_last_error    text,
    ADD COLUMN IF NOT EXISTS drive_attempts      integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS drive_claimed_at    timestamp with time zone,
    ADD COLUMN IF NOT EXISTS drive_claimed_by    text;

-- Götürmə sorğusu «bu şirkətin Drive-a hələ çatmamış nüsxələri»ni ən yenidən axtarır.
CREATE INDEX IF NOT EXISTS ix_backup_records_drive_pending
    ON kompasos.backup_records (tenant_id, created_at DESC)
    WHERE drive_file_id IS NULL;

-- Baza sxemi kompasos_app-a backup_records üzərində yalnız SELECT/INSERT/DELETE verir;
-- götürmə və «yükləndi» qeydi UPDATE-dir.
DO $mig$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kompasos_app') THEN
        GRANT UPDATE ON kompasos.backup_records TO kompasos_app;
    END IF;
END
$mig$;

COMMIT;
