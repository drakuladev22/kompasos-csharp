-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
-- KompasOS — 004-attendance-events.sql
-- MƏHSULUN ƏSAS FUNKSİYASININ HƏDƏF CƏDVƏLİ
-- ─────────────────────────────────────────────────────────────────────────────
-- Məqsəd: `kompasos.attendance_events` cədvəlini yaratmaq.
--
-- ⚠️ BU CƏDVƏL OLMADAN MƏHSUL HEÇ NƏ TOPLAMIR.
--   Kiosk hər giriş/fasilə/çıxış hadisəsini `PostgresAttendanceEventLogger` ilə
--   yazmağa çalışır. Həmin sinif əvvəlcə prob edir:
--
--       SELECT to_regclass('kompasos.attendance_events') IS NOT NULL
--
--   Cədvəl yoxdursa hadisə DB-yə DÜŞMÜR — lokal offline buferdə qalır və orada
--   sonsuz gözləyir (drenaj hər turda eyni səbəblə uğursuz olur). Nəticə:
--   işçilər hər gün kioskda işləyir, ayın sonunda isə davamiyyət/iş saatı
--   hesabatı BOŞDUR. Müştəri bunu yalnız birinci ayın sonunda — artıq bir aylıq
--   məlumat itirdikdən sonra — görür.
--
--   Cədvəl nə canlı sxemdə, nə də 000-003 miqrasiyalarında var idi; onu yaradan
--   HEÇ NƏ yox idi. Bu fayl həmin boşluğu bağlayır.
--
-- ℹ️ `attendance_records` QARŞILIQ DEYİL: orada gündə işçi başına BİR sətir olur
--   (səhər check-in-in təsdiq axını) və hadisə növü sütunu yoxdur. Fasilə
--   başlanğıcı/sonu oraya yazıla bilməz.
--
-- İdempotentlik: bütün addımlar `IF NOT EXISTS` ilədir — fayl təkrar icra oluna
--   bilər, ikinci icra heç nə dəyişmir və SINMIR.
--
-- Ön şərt: `public.current_tenant_id()` və `public.current_is_master()`
--   (yəni `000-rls-helpers.sql` ƏVVƏLCƏ tətbiq olunmalıdır). Aşağıdakı HİSSƏ 0
--   bunu yoxlayır və yoxdursa miqrasiyanı DAYANDIRIR — RLS-siz yaradılmış
--   davamiyyət cədvəli bütün kirayəçilərin iş saatlarını bir-birinə açardı.
--
-- Necə icra etmək: Supabase Dashboard → SQL Editor (tək blok, transaksiyalı).
-- ═══════════════════════════════════════════════════════════════════════════


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 0 — ƏVVƏL: mövcud vəziyyəti oxu (heç nə dəyişmir)
-- ═══════════════════════════════════════════════════════════════════════════

-- Gözlənilən: 0 sətir (cədvəl hələ yoxdur)
SELECT table_name
  FROM information_schema.tables
 WHERE table_schema = 'kompasos'
   AND table_name = 'attendance_events';

-- RLS köməkçiləri mövcuddurmu (gözlənilən: 2 sətir)
SELECT p.proname
  FROM pg_proc p
  JOIN pg_namespace n ON n.oid = p.pronamespace
 WHERE n.nspname = 'public'
   AND p.proname IN ('current_tenant_id', 'current_is_master')
 ORDER BY p.proname;


BEGIN;

-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 1 — FAIL-CLOSED ÖN ŞƏRT
-- ═══════════════════════════════════════════════════════════════════════════
-- 000 tətbiq olunmayıbsa BURADA dayanırıq. Sükutla davam etsək cədvəl RLS-siz
-- yaranardı və hər kirayəçi digərinin iş saatlarını görərdi.
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
         WHERE n.nspname = 'public' AND p.proname = 'current_tenant_id')
       OR NOT EXISTS (
        SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
         WHERE n.nspname = 'public' AND p.proname = 'current_is_master')
    THEN
        RAISE EXCEPTION
            'ÖN ŞƏRT ÇATIŞMIR: public.current_tenant_id() / public.current_is_master() yoxdur. '
            'ƏVVƏLCƏ 000-rls-helpers.sql tətbiq edin, sonra bu faylı təkrar icra edin.';
    END IF;
END $$;


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 2 — kompasos.attendance_events
-- ═══════════════════════════════════════════════════════════════════════════
--
-- Sütun siyahısı `PostgresAttendanceEventLogger.InsertSql` ilə HƏRFƏN uyğundur:
--     (tenant_id, employee_id, store_id, event_type, occurred_at, device_uuid, note)
--
CREATE TABLE IF NOT EXISTS kompasos.attendance_events (
    id           bigserial   PRIMARY KEY,
    tenant_id    uuid        NOT NULL,
    employee_id  uuid        NOT NULL,

    -- Kiosk terminalı mağazaya bağlı olmaya bilər (dev/tək-mağaza quraşdırma),
    -- ona görə NULL qəbul edilir — kod da `DBNull` göndərə bilir.
    store_id     uuid,

    -- Dəyərlər `AttendanceEventType` enum adının BÖYÜK hərfli formasıdır
    -- (`evt.Type.ToString().ToUpperInvariant()`) — alt xətt YOXDUR.
    -- CHECK naməlum növün sükutla yazılmasının qarşısını alır: hesabat
    -- «SESSIONSTRAT» kimi bir yazını sadəcə saymazdı və fərq görünməzdi.
    event_type   text        NOT NULL,

    -- Hadisənin BAŞ VERDİYİ an — kiosk tərəfindən verilir və bu QƏSDƏNdir:
    -- offline rejimdə hadisə saatlarla sonra sinxronlaşa bilər, `now()` isə
    -- sinxronlaşma anını yazardı və iş saatı hesabı pozulardı.
    occurred_at  timestamptz NOT NULL,

    device_uuid  text,
    note         text,

    -- TIME-1: sətrin BAZAYA düşdüyü an — həmişə server saatı. `occurred_at`-dan
    -- fərqi məhz offline gecikməni ölçməyə imkan verir.
    created_at   timestamptz NOT NULL DEFAULT now(),

    CONSTRAINT chk_attendance_events_type
        CHECK (event_type IN ('SESSIONSTART', 'BREAKSTART', 'BREAKEND', 'SESSIONEND')),

    CONSTRAINT fk_attendance_events_employee
        FOREIGN KEY (employee_id) REFERENCES kompasos.employees (id),

    CONSTRAINT fk_attendance_events_store
        FOREIGN KEY (store_id) REFERENCES kompasos.stores (id)
);

COMMENT ON TABLE kompasos.attendance_events IS
    'Kiosk davamiyyət hadisələri (giriş/fasilə/çıxış). Gündə işçi başına ÇOX sətir. '
    '`attendance_records` ilə qarışdırılmamalıdır — o, gündə bir sətirlik təsdiq axınıdır.';

COMMENT ON COLUMN kompasos.attendance_events.occurred_at IS
    'Hadisənin kioskda baş verdiyi an. `created_at` isə bazaya düşdüyü an — '
    'ikisinin fərqi offline gecikməsidir.';


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 3 — İNDEKSLƏR
-- ═══════════════════════════════════════════════════════════════════════════

-- İşçinin gün/dövr üzrə hadisə lenti (aylıq hesabat və fasilə hesablaması).
CREATE INDEX IF NOT EXISTS ix_attendance_events_emp_time
    ON kompasos.attendance_events (tenant_id, employee_id, occurred_at DESC);

-- Mağaza üzrə gündəlik yığım (menecerin «bu gün kim işdədir» ekranı).
CREATE INDEX IF NOT EXISTS ix_attendance_events_store_time
    ON kompasos.attendance_events (tenant_id, store_id, occurred_at DESC);


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 4 — RLS (000-dakı köməkçilərə söykənir)
-- ═══════════════════════════════════════════════════════════════════════════
-- `FORCE` MƏCBURİDİR: DSN rolu cədvəlin sahibi olduqda adi `ENABLE` policy-ni
-- BYPASS edir və izolyasiya effektiv olmazdı (bax `SupabaseStoreRepository`
-- başlığındakı eyni izah).
ALTER TABLE kompasos.attendance_events ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.attendance_events FORCE  ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.attendance_events;
CREATE POLICY tenant_isolation ON kompasos.attendance_events
    USING      (tenant_id = public.current_tenant_id() OR public.current_is_master())
    WITH CHECK (tenant_id = public.current_tenant_id() OR public.current_is_master());


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 5 — SERVER VAXTI TRIGGER-İ (mövcuddursa)
-- ═══════════════════════════════════════════════════════════════════════════
-- TIME-1 zəmanəti iki yerdədir: kodda `IServerClock`, DB-də bu trigger. Funksiya
-- bu quraşdırmada varsa qoşulur; yoxdursa `DEFAULT now()` onsuz da server
-- saatını yazır — miqrasiya bu səbəbdən DAYANMIR.
DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
         WHERE n.nspname = 'kompasos' AND p.proname = 'enforce_server_created_at')
    THEN
        DROP TRIGGER IF EXISTS trg_attendance_events_created_at ON kompasos.attendance_events;
        CREATE TRIGGER trg_attendance_events_created_at
            BEFORE INSERT ON kompasos.attendance_events
            -- Sxem prefiksi MƏCBURİDİR: funksiya `kompasos`-dadır, tətbiq rolunun
            -- search_path-ı isə `"$user", public`. Prefikssiz variant yuxarıdakı
            -- mövcudluq yoxlamasını KEÇİRDİ, sonra `CREATE TRIGGER` «function does
            -- not exist» ilə düşürdü — bütün 004 miqrasiyası geri qayıdırdı.
            FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
        RAISE NOTICE 'enforce_server_created_at trigger-i qoşuldu.';
    ELSE
        RAISE NOTICE 'enforce_server_created_at funksiyası yoxdur — DEFAULT now() qalır.';
    END IF;
END $$;


COMMIT;


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 6 — SONRA: nəticəni yoxla
-- ═══════════════════════════════════════════════════════════════════════════

-- Gözlənilən: 1 sətir
SELECT table_name
  FROM information_schema.tables
 WHERE table_schema = 'kompasos' AND table_name = 'attendance_events';

-- Gözlənilən: rls_enabled = true, rls_forced = true
SELECT c.relname, c.relrowsecurity AS rls_enabled, c.relforcerowsecurity AS rls_forced
  FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
 WHERE n.nspname = 'kompasos' AND c.relname = 'attendance_events';

-- Gözlənilən: 1 sətir (tenant_isolation)
SELECT policyname FROM pg_policies
 WHERE schemaname = 'kompasos' AND tablename = 'attendance_events';

-- Tətbiqdən yoxlama:
--   KompasOS.UI.exe --dump-schema
--   → C:\ProgramData\KompasOS\schema-snapshot.json içində
--     "kompasos.attendance_events" görünməlidir.


-- ═══════════════════════════════════════════════════════════════════════════
-- GERİ QAYTARMA (yalnız zərurət olarsa)
-- ═══════════════════════════════════════════════════════════════════════════
-- ⚠️ SİLMƏZDƏN ƏVVƏL sətir sayını yoxlayın — bu cədvəldəki hər sətir bir işçinin
--    real iş anıdır və başqa yerdə TƏKRAR EDİLMİR (offline bufer artıq boşalıb).
--
--   SELECT count(*) FROM kompasos.attendance_events;
--   DROP TABLE IF EXISTS kompasos.attendance_events;
