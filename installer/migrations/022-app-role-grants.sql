-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ════════════════════════════════════════════════════════════════════════════
-- 022 — `kompasos_app` ROLU: ÇATIŞMAYAN DÖRD HÜQUQ
-- ════════════════════════════════════════════════════════════════════════════
--
-- NİYƏ BU FAYL VAR.
-- Tətbiq bu gün `postgres` rolu ilə qoşulur. O rolda `rolbypassrls = true` —
-- yəni bazadakı 104 RLS siyasəti həmin bağlantı üçün MÖVCUD DEYİL. Şirkətlər
-- arası izolyasiya yalnız kodun `WHERE tenant_id = @tenant` bəndlərinə söykənir;
-- bir sorğuda həmin bənd unudulsa baza mane olmur.
--
-- ÖLÇÜLDÜ (2026-09-21, canlı baza, müvəqqəti üzvlüklə). `SET ROLE kompasos_app`
-- altında:
--   • görünən işçi 7/7 — yad şirkətin 2 işçisi GİZLƏNDİ;
--   • `attendance_records`, `fines`, `audit_logs`, `leave_requests`,
--     `system_limits`, `positions`, `stores` — yad şirkətdən sızma YOX;
--   • öz şirkətinə audit yazısı KEÇDİ;
--   • yad şirkətə audit yazısı `42501` ilə RƏDD OLUNDU.
-- Yəni siyasətlər düzgündür və tətbiq onların altında işləyir — səhv olan
-- yeganə şey DSN-dəki istifadəçidir.
--
-- ONDA NİYƏ HƏLƏ KEÇİD EDİLMİR? Rolun hüquq matrisi natamam idi. Kodun toxunduğu
-- 108 cədvəl rolun hüquqları ilə üzləşdirildi; `kompasos` sxemində DÖRD boşluq
-- tapıldı. Boşluq qalarkən DSN dəyişilsəydi tətbiq açılışda sınardı — bu fayl
-- məhz həmin dördünü bağlayır.
--
-- HƏR SƏTRİN NƏYİ QORUDUĞU:
--   schema_migrations  — miqrasiya reyestri. Bu olmadan avtomatik sxem quruluşu
--                        (`OnboardingConfigService.ApplyAsync`) reyestri oxuya da,
--                        yaza da bilməz; yəni YENİ MÜŞTƏRİ quraşdıra bilməz.
--   license_tenants    — lisenziya uzadılması (UPDATE) lisenziya ekranının yeganə
--                        yazma yoludur.
--   crash_reports      — çökmə hesabatları ekranı (yalnız OXUYUR; INSERT artıq var).
--   app_versions       — avtomatik yeniləmə manifestinin yazılması.
--
-- VENDOR SXEMİ QƏSDƏN VERİLMİR. Kod 12 `vendor.*` cədvəlinə toxunur, lakin onlar
-- MƏRKƏZİ satıcı bazasındadır (ayrıca `VENDOR_DB_DSN`). Müştəri bazasında həmin
-- sxemə giriş rolun işi deyil — `USAGE` verilməməsi qüsur yox, əlavə qatdır.
--
-- BU FAYL TƏTBİQ OLUNSA NƏ DƏYİŞİR? Heç nə — hazırkı bağlantı `postgres`-dir və
-- ona toxunulmur. Fayl yalnız keçidi MÜMKÜN edir. Keçid operator addımıdır:
--     ALTER ROLE kompasos_app WITH PASSWORD '<güclü parol>';
--     -- sonra DSN-də  user=postgres  →  user=kompasos_app
-- Parol bu fayla YAZILMIR (sirr repoya düşməz, CLAUDE.md §5).
-- ════════════════════════════════════════════════════════════════════════════

-- Bəzi cədvəllər sonrakı miqrasiyalarla gəlir (`003-db-switch-and-reminders.sql`
-- hələ tətbiq olunmaya bilər). Olmayan cədvələ `GRANT` bütün faylı dayandırardı,
-- ona görə mövcudluq yoxlanılır. Köməkçi işini bitirəndən sonra SİLİNİR — sxemdə
-- qalsaydı adı gizli API kimi görünərdi.
CREATE OR REPLACE FUNCTION kompasos.__grant_if_exists(p_table text, p_privs text)
RETURNS void
LANGUAGE plpgsql
SET search_path = kompasos, pg_catalog
AS $fn$
BEGIN
    IF to_regclass('kompasos.' || quote_ident(p_table)) IS NULL THEN
        RAISE NOTICE '022: kompasos.% yoxdur — atlanır', p_table;
        RETURN;
    END IF;
    EXECUTE format('GRANT %s ON TABLE kompasos.%I TO kompasos_app', p_privs, p_table);
END
$fn$;

DO $mig$
BEGIN
    -- Rol boş bazada `00-base-schema.sql` tərəfindən yaradılır. Bu fayl ondan
    -- ƏVVƏL işlədilə bilməz, lakin köhnə quraşdırmada rol olmaya bilər — onda
    -- sakitcə atlanır, çünki verilməli hüququn sahibi yoxdur.
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kompasos_app') THEN
        RAISE NOTICE '022: kompasos_app rolu yoxdur — atlanır';
        RETURN;
    END IF;

    EXECUTE 'GRANT USAGE ON SCHEMA kompasos TO kompasos_app';

    -- ── A. CANLI BAZADA ÖLÇÜLƏN DÖRD BOŞLUQ ──────────────────────────────
    EXECUTE 'GRANT SELECT, INSERT ON TABLE kompasos.schema_migrations TO kompasos_app';
    EXECUTE 'GRANT UPDATE        ON TABLE kompasos.license_tenants    TO kompasos_app';
    EXECUTE 'GRANT SELECT        ON TABLE kompasos.crash_reports      TO kompasos_app';
    EXECUTE 'GRANT INSERT        ON TABLE kompasos.app_versions       TO kompasos_app';

    -- ── B. YALNIZ YENİ MÜŞTƏRİDƏ GÖRÜNƏN ALTI BOŞLUQ ─────────────────────
    --
    -- Bunlar bu maşındakı bazada İŞLƏYİR, ona görə canlı yoxlama onları görmədi:
    -- həmin hüquqlar oraya repodan KƏNAR yolla düşüb. Miqrasiya fayllarında isə
    -- heç bir `GRANT` yoxdur — yəni Setup.exe ilə sıfırdan qurulan müştəri
    -- bazasında olmayacaqdı. Fərqi `AppRoleCanReachEveryTableTheCodeUsesTests`
    -- tapdı: qapı kodu miqrasiya MƏTNİ ilə üzləşdirir, işləyən baza ilə deyil.
    --
    -- Hüquqlar KODUN faktiki istifadəsindən çıxarılıb, «hər ehtimala qarşı hamısı»
    -- deyil: `offline_buffer`-a yazan ayrı yoldur, ona görə orada INSERT yoxdur.
    PERFORM kompasos.__grant_if_exists('attendance_events',     'INSERT');
    PERFORM kompasos.__grant_if_exists('db_endpoints',          'SELECT, INSERT, UPDATE');
    PERFORM kompasos.__grant_if_exists('offline_buffer',        'SELECT, UPDATE');
    PERFORM kompasos.__grant_if_exists('payment_reminders_log', 'SELECT, INSERT');
    PERFORM kompasos.__grant_if_exists('public_holidays',       'SELECT, INSERT, DELETE');
    PERFORM kompasos.__grant_if_exists('read_only_flags',       'SELECT, INSERT, DELETE');

    -- Ardıcıllıqlar: `schema_migrations.id` kimi `serial` sütunlar üçün.
    EXECUTE 'GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA kompasos TO kompasos_app';

    -- GƏLƏCƏK CƏDVƏLLƏR. Bunsuz növbəti miqrasiya yeni cədvəl yaradanda rol onu
    -- GÖRMÜR və qüsur yalnız istehsalatda, «cədvəl yoxdur» kimi görünən icazə
    -- xətası şəklində üzə çıxır. `pg_default_acl` boş idi — məhz bu boşluq.
    EXECUTE 'ALTER DEFAULT PRIVILEGES IN SCHEMA kompasos '
         || 'GRANT SELECT, INSERT, UPDATE ON TABLES TO kompasos_app';
    EXECUTE 'ALTER DEFAULT PRIVILEGES IN SCHEMA kompasos '
         || 'GRANT USAGE, SELECT ON SEQUENCES TO kompasos_app';
END
$mig$;

DROP FUNCTION IF EXISTS kompasos.__grant_if_exists(text, text);
