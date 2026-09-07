-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — LİSENZİYA ZƏNCİRİ (vendor tərəf)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NİYƏ BU FAYL VAR
--  ────────────────
--  Master License Panel-in kodu TAM yazılmışdı, lakin altındakı YEDDİ cədvəl heç bir
--  yerdə yaradılmırdı:
--
--    vendor.tenant_subscriptions   ← panelin əsas siyahısı
--    vendor.kill_switch_orders     ← kill-switch sifarişi + audit möhürü
--    vendor.update_broadcasts      ← məcburi versiya əmri
--    vendor.tenant_telemetry       ← PII-siz istifadə metrikaları
--    vendor.master_actors          ← Master Root ağ siyahısı
--    vendor.master_certificates    ← mTLS sertifikat barmaq izləri
--    vendor.master_auth_events     ← hər Master yoxlamasının append-only izi
--
--  Repozitoriyalar fail-closed yazılıb — cədvəl yoxdursa `NotSupportedException` atırlar.
--  Yəni panel açılırdı, sonra HƏR əməliyyat istisna ilə dayanırdı. Lisenziya idarəsi
--  praktiki olaraq mövcud deyildi: müştərini bloklamaq/açmaq üçün baza sətrini ƏL İLƏ
--  redaktə etmək lazım idi.
--
--  ARXİTEKTURA — «PANEL MÜŞTƏRİ BAZASINA YAZIR»
--  ────────────────────────────────────────────
--  Müştəri tərəfi lisenziyanı ÖZ bazasından oxuyur (`kompasos.license_tenants`) —
--  bu oxu yolu DƏYİŞMİR, çünki o, oflayn işləməli və şəbəkədən asılı olmamalıdır.
--  Vendor paneli isə müştərinin bazasına QISA ÖMÜRLÜ bağlantı açıb həmin sətri yeniləyir.
--  Bunun üçün iki yeni cədvəl:
--
--    vendor.tenant_endpoints        ← hər müştərinin DSN-i, ŞİFRƏLİ (AES-256-GCM)
--    vendor.tenant_license_outbox   ← müştəri oflayndırsa növbəyə düşən yazı
--
--  <b>Niyə outbox:</b> müştəri bazası hər an əlçatan olmaya bilər (server söndürülüb,
--  şəbəkə kəsilib, Supabase layihəsi dayandırılıb). Outbox olmasa panel «bloklandı»
--  deyər, müştəri isə işləməyə davam edərdi — yəni panel YALAN danışardı. İndi sifariş
--  növbədə qalır, işçi onu təkrar cəhd edir və panel vəziyyəti AÇIQ göstərir.
--
--  <b>Niyə DSN şifrəli:</b> sətir vendor bazasında qalır və backup-lara düşür. Açar
--  `SecretCipher`-dədir (DPAPI ilə qorunan yerli fayl) — yəni bazanın nüsxəsi tək başına
--  müştəri parollarını AÇMIR.
--
--  İDEMPOTENTDİR — hər obyekt `IF NOT EXISTS` və ya `DROP … IF EXISTS` + `CREATE` ilə.
--
--  BU CƏDVƏLLƏR MÜŞTƏRİ BAZASINDA BOŞ QALIR. Fayl bütün quraşdırmalarda icra olunur
--  (sxem paritetini saxlamaq üçün), lakin sətirlər YALNIZ vendor bazasında yaranır.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

CREATE SCHEMA IF NOT EXISTS vendor;

-- ───────────────────── 1. ABUNƏLİK (panelin əsas cədvəli) ─────────────────────

CREATE TABLE IF NOT EXISTS vendor.tenant_subscriptions (
    id                    uuid PRIMARY KEY,
    tenant_id             uuid NOT NULL,
    -- Açar AES-256-GCM ilə şifrəli saxlanılır — plain-text lisenziya açarı bazanın
    -- nüsxəsini oğurlayana hazır «əbədi lisenziya» verərdi.
    license_key_encrypted text NOT NULL,
    activation_date       timestamptz NOT NULL,
    next_check_at         timestamptz NOT NULL,
    grace_days            integer NOT NULL DEFAULT 7,
    status                text NOT NULL,
    last_change_reason    text,
    last_changed_by       uuid,
    last_changed_at       timestamptz,
    killed_at             timestamptz,
    killed_reason         text,
    created_at            timestamptz NOT NULL DEFAULT now(),
    -- Dəyərlər `SupabaseVendorSubscriptionRepository.StatusToDb` ilə HƏRFİ-HƏRFİNƏ
    -- eynidir. Enum adları (`Active`) yazsaydıq, repozitoriyanın yazdığı `ACTIVE`
    -- hər dəfə 23514 ilə rədd edilərdi — panel açılar, hər əməliyyat düşərdi.
    CONSTRAINT chk_subscription_status
        CHECK (status IN ('ACTIVE', 'GRACE', 'EXPIRED', 'BLOCKED', 'KILL_SWITCHED')),
    CONSTRAINT chk_subscription_grace CHECK (grace_days BETWEEN 0 AND 365)
);

-- Bir tenant-in BİRDƏN ARTIQ abunəliyi ola bilməz: iki sətir olsaydı panel birini
-- göstərib digərini yeniləyər və nəticə «bloklandı, amma işləyir» olardı.
CREATE UNIQUE INDEX IF NOT EXISTS ux_tenant_subscriptions_tenant
    ON vendor.tenant_subscriptions (tenant_id);

CREATE INDEX IF NOT EXISTS idx_tenant_subscriptions_next_check
    ON vendor.tenant_subscriptions (next_check_at)
    WHERE status <> 'KILL_SWITCHED';

-- ───────────────────── 2. KILL-SWITCH SİFARİŞİ ─────────────────────

CREATE TABLE IF NOT EXISTS vendor.kill_switch_orders (
    id              uuid PRIMARY KEY,
    tenant_id       uuid NOT NULL,
    master_actor_id uuid NOT NULL,
    ordered_at      timestamptz NOT NULL,
    -- Sifariş DƏRHAL icra olunmur: `effective_at`-ə qədər müştəri məlumatını ixrac edə
    -- bilər. Bu gecikmə məhsulun vədidir, texniki detal deyil.
    effective_at    timestamptz NOT NULL,
    reason          text NOT NULL,
    data_export_url text NOT NULL,
    status          text NOT NULL,
    audit_sealed    boolean NOT NULL DEFAULT false,
    audit_sealed_at timestamptz,
    executed_at     timestamptz,
    CONSTRAINT chk_kill_switch_window CHECK (effective_at >= ordered_at)
);

CREATE INDEX IF NOT EXISTS idx_kill_switch_tenant
    ON vendor.kill_switch_orders (tenant_id, ordered_at DESC);

-- ───────────────────── 3. MƏCBURİ YENİLƏMƏ ─────────────────────

CREATE TABLE IF NOT EXISTS vendor.update_broadcasts (
    id               uuid PRIMARY KEY,
    tenant_id        uuid NOT NULL,
    target_version   text NOT NULL,
    issued_at        timestamptz NOT NULL,
    force_restart_at timestamptz NOT NULL,
    issued_by        uuid NOT NULL,
    acknowledged_at  timestamptz,
    CONSTRAINT chk_broadcast_window CHECK (force_restart_at >= issued_at)
);

CREATE INDEX IF NOT EXISTS idx_update_broadcasts_tenant
    ON vendor.update_broadcasts (tenant_id, issued_at DESC);

-- ───────────────────── 4. TELEMETRİYA (PII YOXDUR) ─────────────────────
--
-- Sütun siyahısı QƏSDƏN qısadır: işçi adı, telefon, employee_id BURAYA DÜŞMÜR.
-- `extras` jsonb-dir, lakin ora da yalnız aqreqat rəqəmlər yazılır (kod tərəfində
-- sabit siyahı ilə süzülür) — sxem səviyyəsində açıq qalması sonrakı metrikaların
-- miqrasiya tələb etməməsi üçündür.

CREATE TABLE IF NOT EXISTS vendor.tenant_telemetry (
    id                 uuid PRIMARY KEY,
    tenant_id          uuid NOT NULL,
    period_start       timestamptz NOT NULL,
    period_end         timestamptz NOT NULL,
    daily_active_users integer NOT NULL DEFAULT 0,
    total_fines_issued integer NOT NULL DEFAULT 0,
    sync_conflicts     integer NOT NULL DEFAULT 0,
    crash_count        integer NOT NULL DEFAULT 0,
    app_version        text NOT NULL,
    extras             jsonb NOT NULL DEFAULT '{}'::jsonb,
    received_at        timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT chk_telemetry_period CHECK (period_end >= period_start)
);

CREATE INDEX IF NOT EXISTS idx_tenant_telemetry_tenant_period
    ON vendor.tenant_telemetry (tenant_id, period_start DESC);

-- ───────────────────── 5. MASTER KİMLİYİ (mTLS) ─────────────────────

CREATE TABLE IF NOT EXISTS vendor.master_actors (
    id           uuid PRIMARY KEY,
    display_name text NOT NULL,
    added_at     timestamptz NOT NULL DEFAULT now(),
    revoked_at   timestamptz,
    revoke_reason text
);

CREATE TABLE IF NOT EXISTS vendor.master_certificates (
    id         uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    actor_id   uuid NOT NULL REFERENCES vendor.master_actors (id) ON DELETE RESTRICT,
    -- Barmaq izi UNİKAL olmalıdır: eyni sertifikat iki aktora bağlansaydı, birinin
    -- səlahiyyəti ləğv ediləndə digəri ilə giriş davam edərdi.
    thumbprint text NOT NULL UNIQUE,
    subject    text NOT NULL,
    not_before timestamptz,
    not_after  timestamptz,
    added_at   timestamptz NOT NULL DEFAULT now(),
    revoked_at timestamptz
);

CREATE INDEX IF NOT EXISTS idx_master_certificates_actor
    ON vendor.master_certificates (actor_id) WHERE revoked_at IS NULL;

-- Hər Master yoxlaması — icazə verilən də, rədd edilən də. APPEND-ONLY.
CREATE TABLE IF NOT EXISTS vendor.master_auth_events (
    id         uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    actor_id   uuid NOT NULL,
    outcome    text NOT NULL,
    -- TIME-1: client vaxtı QƏBUL EDİLMİR. Sütunun defoltu server saatıdır və aşağıdakı
    -- trigger client-in göndərdiyi dəyəri əvəz edir.
    created_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT chk_master_auth_outcome CHECK (outcome IN ('GRANTED', 'DENIED'))
);

CREATE INDEX IF NOT EXISTS idx_master_auth_events_actor
    ON vendor.master_auth_events (actor_id, created_at DESC);

-- ───────────────────── 6. MÜŞTƏRİ BAZASININ ÜNVANI (ŞİFRƏLİ) ─────────────────────
--
-- Panelin müştəri bazasına yaza bilməsi üçün ONUN DSN-i lazımdır. Sətir vendor
-- bazasında qalır və backup-lara düşür, ona görə DSN AES-256-GCM ilə şifrəlidir
-- (`SecretCipher`, açar DPAPI ilə qorunan yerli faylda) — bazanın nüsxəsi tək başına
-- müştəri parollarını AÇMIR.
--
-- `host_hint` QƏSDƏN açıq saxlanılır: operator siyahıda hansı müştərinin hansı serverə
-- bağlı olduğunu görməlidir, əks halda səhv müştərini bloklama riski yaranır. İpucunda
-- yalnız host:port var — istifadəçi adı və parol YOXDUR.

CREATE TABLE IF NOT EXISTS vendor.tenant_endpoints (
    id             uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id      uuid NOT NULL,
    dsn_encrypted  text NOT NULL,
    host_hint      text NOT NULL,
    created_at     timestamptz NOT NULL DEFAULT now(),
    created_by     uuid,
    last_attempt_at timestamptz,
    last_success_at timestamptz,
    last_error     text,
    revoked_at     timestamptz
);

-- Bir tenant üçün AKTİV yalnız bir ünvan ola bilər. Qismən unikal indeks seçilib ki,
-- köhnə (revoked) ünvanlar tarix kimi qalsın — «hansı serverə yazırdıq?» sualı
-- insidentdən sonra cavablanmalıdır.
CREATE UNIQUE INDEX IF NOT EXISTS ux_tenant_endpoints_active
    ON vendor.tenant_endpoints (tenant_id) WHERE revoked_at IS NULL;

-- ───────────────────── 7. OUTBOX — MÜŞTƏRİ OFLAYNDIRSA ─────────────────────
--
-- Panel əməliyyatı İKİ yazıdan ibarətdir: vendor tərəfdə abunəlik, müştəri tərəfdə
-- `kompasos.license_tenants`. İkincisi şəbəkədən asılıdır. Outbox olmasa panel
-- «bloklandı» deyər, müştəri isə işləməyə davam edərdi — yəni panel YALAN danışardı.
--
-- Sətir dərhal `PENDING` yaradılır; dərhal cəhd edilir; alınsa `DELIVERED`, alınmasa
-- növbədə qalır və işçi geometrik gecikmə ilə təkrar cəhd edir.

CREATE TABLE IF NOT EXISTS vendor.tenant_license_outbox (
    id              uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    tenant_id       uuid NOT NULL,
    desired_status  text NOT NULL,
    expires_at      timestamptz,
    grace_days      integer NOT NULL DEFAULT 7,
    reason          text NOT NULL,
    actor_id        uuid NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    attempts        integer NOT NULL DEFAULT 0,
    last_attempt_at timestamptz,
    last_error      text,
    delivered_at    timestamptz,
    CONSTRAINT chk_outbox_status CHECK (desired_status IN ('AKTIV', 'ODENIS_GOZLENILIR', 'DEAKTIV')),
    CONSTRAINT chk_outbox_grace CHECK (grace_days BETWEEN 0 AND 365)
);

-- İşçinin sorğusu: çatdırılmamış sətirlər, ən köhnədən. Qismən indeks çatdırılmışları
-- indeksdən kənarda saxlayır — onlar yalnız tarixdir və zamanla böyüyür.
CREATE INDEX IF NOT EXISTS idx_license_outbox_pending
    ON vendor.tenant_license_outbox (created_at)
    WHERE delivered_at IS NULL;

CREATE INDEX IF NOT EXISTS idx_license_outbox_tenant
    ON vendor.tenant_license_outbox (tenant_id, created_at DESC);

-- ───────────────────── 8. APPEND-ONLY + TIME-1 TRİGGERLƏRİ ─────────────────────
--
-- `vendor.enforce_vendor_append_only()` baza sxemində mövcuddur (mövcud vendor
-- cədvəlləri onu artıq işlədir). Burada yalnız YENİ cədvəllərə qoşulur.

DO $mig$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                    WHERE n.nspname = 'vendor' AND p.proname = 'enforce_vendor_append_only') THEN
        RAISE EXCEPTION
            'ÖN ŞƏRT ÇATIŞMIR: vendor.enforce_vendor_append_only() yoxdur. '
            'ƏVVƏLCƏ 00-base-schema.sql tətbiq edin, sonra bu faylı təkrar icra edin.';
    END IF;
END $mig$;

DROP TRIGGER IF EXISTS trg_master_auth_append_only ON vendor.master_auth_events;
CREATE TRIGGER trg_master_auth_append_only
    BEFORE DELETE OR UPDATE ON vendor.master_auth_events
    FOR EACH ROW EXECUTE FUNCTION vendor.enforce_vendor_append_only();

-- TIME-1: audit sətrinin vaxtını CLIENT təyin edə bilməz. Kod tərəfi `IServerClock`
-- işlədir — CLAUDE.md §4-ə görə HƏR İKİSİ zəruridir (bir tərəf sınsa digəri tutur).
CREATE OR REPLACE FUNCTION vendor.enforce_vendor_server_created_at()
RETURNS trigger
LANGUAGE plpgsql
SET search_path TO 'vendor', 'kompasos', 'public', 'pg_catalog'
AS $fn$
BEGIN
    NEW.created_at := now();
    RETURN NEW;
END;
$fn$;

DROP TRIGGER IF EXISTS trg_master_auth_server_time ON vendor.master_auth_events;
CREATE TRIGGER trg_master_auth_server_time
    BEFORE INSERT ON vendor.master_auth_events
    FOR EACH ROW EXECUTE FUNCTION vendor.enforce_vendor_server_created_at();

DROP TRIGGER IF EXISTS trg_license_outbox_server_time ON vendor.tenant_license_outbox;
CREATE TRIGGER trg_license_outbox_server_time
    BEFORE INSERT ON vendor.tenant_license_outbox
    FOR EACH ROW EXECUTE FUNCTION vendor.enforce_vendor_server_created_at();

-- ───────────────────── 9. RLS + QRANTLAR ─────────────────────
--
-- Vendor sxemi YALNIZ `kompasos_vendor` roluna açılır. Müştəri tətbiqinin rolu
-- (`kompasos_app`) buraya ümumiyyətlə USAGE almır — mövcud vendor cədvəllərində də
-- vəziyyət belədir.

DO $mig$
DECLARE
    t text;
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kompasos_vendor') THEN
        EXECUTE 'CREATE ROLE kompasos_vendor LOGIN NOINHERIT';
    END IF;

    EXECUTE 'GRANT USAGE ON SCHEMA vendor TO kompasos_vendor';

    FOREACH t IN ARRAY ARRAY[
        'tenant_subscriptions', 'kill_switch_orders', 'update_broadcasts',
        'tenant_telemetry', 'master_actors', 'master_certificates',
        'master_auth_events', 'tenant_endpoints', 'tenant_license_outbox']
    LOOP
        EXECUTE format('ALTER TABLE vendor.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('DROP POLICY IF EXISTS vendor_only ON vendor.%I', t);
        EXECUTE format(
            'CREATE POLICY vendor_only ON vendor.%I FOR ALL TO kompasos_vendor USING (true) WITH CHECK (true)', t);
        EXECUTE format('GRANT SELECT, INSERT, UPDATE ON TABLE vendor.%I TO kompasos_vendor', t);
    END LOOP;
END $mig$;

-- ───────────────────── 10. YOXLAMA ─────────────────────
--
-- Uğursuzluqda BÜTÜN tranzaksiya geri qayıdır — yarımçıq vendor sxemi ilə işləmək
-- «panel açılır, sonra hər əməliyyat düşür» vəziyyətinin özüdür.

DO $mig$
DECLARE
    v_missing text;
BEGIN
    SELECT string_agg(t, ', ')
      INTO v_missing
      FROM unnest(ARRAY[
            'vendor.tenant_subscriptions', 'vendor.kill_switch_orders',
            'vendor.update_broadcasts', 'vendor.tenant_telemetry',
            'vendor.master_actors', 'vendor.master_certificates',
            'vendor.master_auth_events', 'vendor.tenant_endpoints',
            'vendor.tenant_license_outbox']) t
     WHERE to_regclass(t) IS NULL;

    IF v_missing IS NOT NULL THEN
        RAISE EXCEPTION 'Bu cədvəllər yaradılmadı: %', v_missing;
    END IF;

    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'Lisenziya zənciri TAMAMLANDI: 9 vendor cədvəli hazırdır.';
    RAISE NOTICE '  Növbəti addım (yalnız VENDOR maşınında):';
    RAISE NOTICE '    1) Master aktoru + sertifikat barmaq izi əlavə et';
    RAISE NOTICE '       (vendor.master_actors / vendor.master_certificates)';
    RAISE NOTICE '    2) Hər müştəri üçün DSN qeydiyyatı — Master paneldən';
    RAISE NOTICE '       («Müştəri bazası» sahəsi; DSN şifrələnib yazılır)';
    RAISE NOTICE '─────────────────────────────────────────────';
END $mig$;

COMMIT;
