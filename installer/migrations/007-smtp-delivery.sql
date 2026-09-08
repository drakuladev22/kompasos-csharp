-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — SMTP GÖNDƏRİŞ QURAŞDIRMASI (ödəniş xatırlatmalarının ÇATDIRILMASI)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NİYƏ BU FAYL VAR
--  ────────────────
--  Ödəniş xatırlatması zəncirinin son halqası çatışmırdı. `ReminderMessage` müştərinin
--  əlaqə e-poçtunu (`license_tenants.company_contact_email`) DAŞIYIRDI, lakin onu
--  istifadə edən göndərici yox idi: mesaj yalnız jurnala və sahibkarın öz Telegram
--  qrupuna gedirdi. Yəni «xatırlatma göndərildi» sətri yazılırdı, MÜŞTƏRİYƏ isə heç nə
--  çatmırdı — bu, ən pis uğursuzluq növüdür, çünki səssizdir.
--
--  NİYƏ AYRI CƏDVƏL (system_limits DEYİL)
--  ──────────────────────────────────────
--  Quraşdırmanın içində PAROL var. `system_limits` Root panelində sətir-sətir göstərilir
--  və `kompasos_app` roluna tam oxunandır — sirr ora yazılsaydı ekranda görünərdi
--  (CLAUDE.md §5: «sirlər mənbədə, log-da və diaqnostikada olmur»). Ona görə naxış
--  `telegram_config` ilə EYNİDİR: sirr ayrıca sütunda, AES-256-GCM ilə şifrəli
--  (`SecretCipher`), master açar isə DPAPI ilə qorunan fayldadır.
--
--  NİYƏ PER-TENANT
--  ───────────────
--  Hər quraşdırma öz poçt provayderini işlədir (şirkətin öz domeni). Qlobal tək sətir
--  olsaydı, çox-kirayəçili serverdə bir müştərinin məktubu başqasının domenindən
--  gedərdi və SPF/DKIM onu spam-a atardı.
--
--  ÖN ŞƏRT: `003-db-switch-and-reminders.sql` DA TƏTBİQ EDİLMƏLİDİR
--  ───────────────────────────────────────────────────────────────
--  Xatırlatma axını iki cədvəldən asılıdır: bu fayldakı `smtp_config` (ÇATDIRILMA) və
--  003-dəki `payment_reminders_log` (İDEMPOTENTLİK). İkincisi olmadan `SupabaseSentReminderLog`
--  QƏSDƏN `NotSupportedException` atır — jurnalsız işləmək hər turda müştəriyə TƏKRAR
--  məktub göndərmək demək olardı. Yəni yalnız bu faylı tətbiq etmək kifayət DEYİL.
--
--  İDEMPOTENT: fayl təkrar-təkrar icra oluna bilər.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ── 1) Quraşdırma cədvəli ─────────────────────────────────────────────────
--
-- `password_encrypted` NULL ola bilər: autentifikasiyasız daxili relay (məsələn şirkət
-- şəbəkəsindəki Postfix) real haldır və onu «parol məcburidir» deyə bloklamaq operatoru
-- uydurma parol yazmağa məcbur edərdi.
CREATE TABLE IF NOT EXISTS kompasos.smtp_config (
    tenant_id          uuid NOT NULL,
    host               text NOT NULL,
    port               integer NOT NULL DEFAULT 587,
    use_starttls       boolean NOT NULL DEFAULT true,
    from_address       text NOT NULL,
    from_name          text,
    username           text,
    password_encrypted text,
    is_active          boolean NOT NULL DEFAULT false,
    updated_by         uuid,
    updated_at         timestamp with time zone DEFAULT now() NOT NULL,
    created_at         timestamp with time zone DEFAULT now() NOT NULL
);

COMMENT ON TABLE kompasos.smtp_config IS
    'Kirayəçinin e-poçt göndəriş quraşdırması. Parol AES-256-GCM ilə şifrəlidir (SecretCipher) — plain-text saxlanmır.';

DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos'
          AND cl.relname = 'smtp_config'
          AND co.conname = 'smtp_config_pkey')
    THEN
        ALTER TABLE kompasos.smtp_config
            ADD CONSTRAINT smtp_config_pkey PRIMARY KEY (tenant_id);
    END IF;
END
$mig$;

-- Port aralığı DB tərəfdə də yoxlanılır: kod tərəfi yoxlaması (SmtpSettings.IsUsable)
-- tək qat olsaydı, birbaşa SQL ilə yazılan sətir göndərişi runtime-da sındırardı.
DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos'
          AND cl.relname = 'smtp_config'
          AND co.conname = 'chk_smtp_config_port')
    THEN
        ALTER TABLE kompasos.smtp_config
            ADD CONSTRAINT chk_smtp_config_port CHECK (port BETWEEN 1 AND 65535);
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
          AND cl.relname = 'smtp_config'
          AND co.conname = 'smtp_config_tenant_id_fkey')
    THEN
        ALTER TABLE kompasos.smtp_config
            ADD CONSTRAINT smtp_config_tenant_id_fkey
            FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE;
    END IF;
END
$mig$;

-- ── 2) RLS — digər kirayəçi cədvəlləri ilə eyni siyasət ───────────────────
ALTER TABLE kompasos.smtp_config ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.smtp_config;
CREATE POLICY tenant_isolation ON kompasos.smtp_config
    FOR ALL TO public
    USING (tenant_id = kompasos.current_tenant_id())
    WITH CHECK (tenant_id = kompasos.current_tenant_id());

DO $mig$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kompasos_app') THEN
        GRANT SELECT, INSERT, UPDATE, DELETE ON kompasos.smtp_config TO kompasos_app;
    END IF;
END
$mig$;

COMMIT;
