-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
-- KompasOS — 001-late-arrival-fine.sql
-- İŞƏ GECİKMƏ (AUTO_LATE_ARRIVAL) cəriməsi üçün sxem genişlənməsi
-- ─────────────────────────────────────────────────────────────────────────────
-- Məqsəd: `attendance_records.late_minutes` artıq yazılır, amma PUL tərəfi yox
--         idi. Bu miqrasiya cərimə sətrinin davamiyyət qeydinə bağlanmasını və
--         ikiqat cərimənin DB səviyyəsində bloklanmasını təmin edir.
--
-- Nə dəyişir:
--   1) `kompasos.fine_source` enum-una `AUTO_LATE_ARRIVAL` dəyəri
--   2) `kompasos.fines`-ə `attendance_record_id uuid` sütunu (FK)
--   3) `chk_fine_auto_requires_leave` CHECK-i genişlənir
--   4) `uq_fines_one_live_auto_late_arrival_per_attendance` qismən unikal indeks
--
-- ⚠️ ⚠️ ⚠️  GERİ QAYTARILMIR  ⚠️ ⚠️ ⚠️
--   PostgreSQL enum-dan dəyər SİLMƏYİ DƏSTƏKLƏMİR. `ALTER TYPE … ADD VALUE`
--   icra olunduqdan sonra `AUTO_LATE_ARRIVAL` tipdə ƏBƏDİ qalır. Geri dönüş
--   yalnız tipi yenidən yaratmaqla (bütün asılı sütunları köçürməklə) mümkündür
--   — yəni praktikada MÜMKÜN DEYİL. Addım 2-4 geri qaytarıla bilər (aşağıda
--   ROLLBACK bölməsi), addım 1 QAYTARILA BİLMƏZ.
--
-- İdempotentlik: bütün addımlar `IF NOT EXISTS` / `DROP … IF EXISTS` ilədir —
--   fayl təkrar icra oluna bilər, ikinci icra heç nə dəyişmir və SINMIR.
--
-- Necə icra etmək:
--   Supabase Dashboard → SQL Editor
--   ⚠️ İKİ HİSSƏ AYRI-AYRI İCRA OLUNUR (səbəb HİSSƏ 2-nin başlığında izah olunub).
-- ═══════════════════════════════════════════════════════════════════════════


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 0 — ƏVVƏL: mövcud vəziyyəti oxu (heç nə dəyişmir)
-- ═══════════════════════════════════════════════════════════════════════════

-- Enum-un cari dəyərləri (gözlənilən: AUTO_DELAY, MANUAL_CAMERA)
SELECT e.enumlabel AS fine_source_deyerleri
  FROM pg_enum e
  JOIN pg_type t ON t.oid = e.enumtypid
  JOIN pg_namespace n ON n.oid = t.typnamespace
 WHERE n.nspname = 'kompasos' AND t.typname = 'fine_source'
 ORDER BY e.enumsortorder;

-- `attendance_record_id` sütunu varmı (gözlənilən: 0 sətir)
SELECT column_name, data_type
  FROM information_schema.columns
 WHERE table_schema = 'kompasos' AND table_name = 'fines'
   AND column_name = 'attendance_record_id';

-- Mövcud CHECK-in mətni (gözlənilən: source <> 'AUTO_DELAY' OR leave_request_id IS NOT NULL)
SELECT conname, pg_get_constraintdef(oid) AS taerif
  FROM pg_constraint
 WHERE conrelid = 'kompasos.fines'::regclass AND contype = 'c'
 ORDER BY conname;

-- Mövcud unikal indekslər
SELECT indexname, indexdef
  FROM pg_indexes
 WHERE schemaname = 'kompasos' AND tablename = 'fines'
 ORDER BY indexname;


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 1 — ENUM DƏYƏRİ  (⚠️ GERİ QAYTARILMIR — yuxarıdakı xəbərdarlığa bax)
--
-- BU HİSSƏ TƏK BAŞINA, TRANSAKSİYASIZ İCRA OLUNUR.
-- Səbəb: PostgreSQL-də transaksiya daxilində əlavə edilmiş enum dəyəri EYNİ
-- transaksiyada İSTİFADƏ OLUNA BİLMİR ("unsafe use of new value of enum type").
-- HİSSƏ 2-dəki CHECK və indeks predikatı məhz həmin dəyəri istifadə edir, ona
-- görə iki hissə AYRI icra olunmalıdır — birləşdirilsə HİSSƏ 2 xəta verər.
-- ═══════════════════════════════════════════════════════════════════════════

ALTER TYPE kompasos.fine_source ADD VALUE IF NOT EXISTS 'AUTO_LATE_ARRIVAL';

-- Yoxlama: indi 3 dəyər olmalıdır
SELECT e.enumlabel
  FROM pg_enum e
  JOIN pg_type t ON t.oid = e.enumtypid
  JOIN pg_namespace n ON n.oid = t.typnamespace
 WHERE n.nspname = 'kompasos' AND t.typname = 'fine_source'
 ORDER BY e.enumsortorder;


-- @@KOMPASOS-SPLIT@@
-- ↑ Bu marker `--apply-migrations` avtomatik icraçısı üçündür (`SqlMigrationRunner`):
--   faylı burada İKİ AYRI çağırışa bölür. Səbəb HİSSƏ 2-nin başlığında izah olunub —
--   `ALTER TYPE … ADD VALUE` ilə əlavə edilən enum dəyəri EYNİ transaksiyada
--   İSTİFADƏ EDİLƏ BİLMİR. SQL Editor-dan əl ilə icra edəndə marker sadəcə şərhdir;
--   siz onsuz da iki hissəni ayrı-ayrı işlədirsiniz.

-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 2 — SÜTUN + CHECK + İNDEKS  (HİSSƏ 1 UĞURLA BİTDİKDƏN SONRA icra et)
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ─────────────────────────────────────────────────────────────────────────
-- 2.1) `attendance_record_id` sütunu
--
-- Niyə AYRI sütun (mövcud `leave_request_id` təkrar istifadə olunmur):
--   AUTO_DELAY fasilədən gecikmədir və `leave_requests` sətrinə bağlanır;
--   AUTO_LATE_ARRIVAL isə İŞƏ gecikmədir və `attendance_records` sətrinə
--   bağlanır. İki fərqli mənbəni bir sütunda saxlamaq FK-nı imkansız edərdi
--   (bir sütun iki cədvələ eyni anda istinad edə bilməz) — audit-kritik
--   cədvəldə "hansı sətrə istinad edir?" sualı sxemadan cavablanmalıdır.
--
-- ON DELETE RESTRICT: davamiyyət sətri, ona bağlı canlı cərimə varkən
--   silinməməlidir — əks halda cərimənin SÜBUT bazası itərdi (CLAUDE.md:
--   audit-kritik data sükutla itmir).
-- ─────────────────────────────────────────────────────────────────────────
ALTER TABLE kompasos.fines
    ADD COLUMN IF NOT EXISTS attendance_record_id uuid;

DO $$
BEGIN
    -- FK ayrıca əlavə olunur ki, təkrar icrada "constraint already exists"
    -- xətası verməsin (ADD COLUMN IF NOT EXISTS FK-nı təkrar yaratmır).
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
         WHERE conrelid = 'kompasos.fines'::regclass
           AND conname  = 'fk_fines_attendance_record'
    ) THEN
        ALTER TABLE kompasos.fines
            ADD CONSTRAINT fk_fines_attendance_record
            FOREIGN KEY (attendance_record_id)
            REFERENCES kompasos.attendance_records(id)
            ON DELETE RESTRICT;
    END IF;
END $$;

COMMENT ON COLUMN kompasos.fines.attendance_record_id IS
    'AUTO_LATE_ARRIVAL cəriməsinin bağlandığı davamiyyət sətri (işə gecikmə). '
    'AUTO_DELAY üçün NULL — o, leave_request_id-yə bağlanır.';

-- ─────────────────────────────────────────────────────────────────────────
-- 2.2) CHECK genişlənməsi
--
-- ƏVVƏL:  source <> 'AUTO_DELAY' OR leave_request_id IS NOT NULL
-- İNDİ:   həmin qayda OLDUĞU KİMİ QALIR (AUTO_DELAY hələ də icazə sorğusu
--         tələb edir) + AUTO_LATE_ARRIVAL üçün attendance_record_id tələbi.
--
-- Yəni köhnə davranış TOXUNULMAZDIR — sadəcə ikinci avtomatik mənbə üçün
-- eyni sərtlikdə qayda əlavə olunur: avtomatik cərimə HƏMİŞƏ mənbə sətrinə
-- bağlı olmalıdır, yoxsa "haradan gəldi?" sualı auditdə cavabsız qalar.
--
-- MANUAL_CAMERA hər iki şərtdən azaddır (onun məcburi sahələri ayrı
-- CHECK-lərdədir: foto sübutu + fine_type_id + issued_by).
-- ─────────────────────────────────────────────────────────────────────────
ALTER TABLE kompasos.fines
    DROP CONSTRAINT IF EXISTS chk_fine_auto_requires_leave;

ALTER TABLE kompasos.fines
    ADD CONSTRAINT chk_fine_auto_requires_leave CHECK (
        (source <> 'AUTO_DELAY'::kompasos.fine_source
             OR leave_request_id IS NOT NULL)
        AND
        (source <> 'AUTO_LATE_ARRIVAL'::kompasos.fine_source
             OR attendance_record_id IS NOT NULL)
    );

COMMENT ON CONSTRAINT chk_fine_auto_requires_leave ON kompasos.fines IS
    'Avtomatik cərimə mənbə sətrinə bağlı olmalıdır: AUTO_DELAY → leave_request_id, '
    'AUTO_LATE_ARRIVAL → attendance_record_id.';

-- ─────────────────────────────────────────────────────────────────────────
-- 2.3) İKİQAT CƏRİMƏ QAPAĞI — qismən unikal indeks
--
-- Mövcud `uq_fines_one_live_auto_delay_per_leave` ilə EYNİ naxış:
-- bir davamiyyət sətri üçün eyni anda YALNIZ BİR canlı işə-gecikmə cəriməsi.
--
-- Niyə `status IN (...)` predikatı: REVERSED (ləğv edilmiş) cərimə "canlı"
-- deyil — HR səhvən yazılmış cəriməni ləğv etdikdən sonra düzgün cərimənin
-- yenidən yazıla bilməsi lazımdır. Ləğv edilmiş sətir indeksdən çıxır,
-- orijinal qeyd isə cədvəldə QALIR (dəyişməzlik qaydası, CLAUDE.md §4).
--
-- Bu indeks tətbiq qatındakı determinist idempotency açarının DB YARISIDIR:
-- `FineIssuanceUseCase.LateArrivalIdempotencyKey` təkrar cəhddə eyni açarı
-- verir, indeks isə yarış (TOCTOU) halında ikinci INSERT-i rədd edir.
-- ─────────────────────────────────────────────────────────────────────────
CREATE UNIQUE INDEX IF NOT EXISTS uq_fines_one_live_auto_late_arrival_per_attendance
    ON kompasos.fines (attendance_record_id)
 WHERE source = 'AUTO_LATE_ARRIVAL'::kompasos.fine_source
   AND attendance_record_id IS NOT NULL
   AND status IN ('PENDING_REVIEW', 'PUBLISHED', 'REDUCED');

COMMENT ON INDEX kompasos.uq_fines_one_live_auto_late_arrival_per_attendance IS
    'Bir davamiyyət sətrinə yalnız bir CANLI işə-gecikmə cəriməsi (ikiqat kəsintinin '
    'qarşısı). REVERSED sətirlər predikatdan kənardadır — düzəliş mümkün qalır.';

-- ─────────────────────────────────────────────────────────────────────────
-- 2.4) SONRA: yoxlama (uğursuzluqda transaksiya geri qayıdır)
-- ─────────────────────────────────────────────────────────────────────────
DO $$
DECLARE
    v_enum      bigint;
    v_column    bigint;
    v_check     text;
    v_index     bigint;
    v_fk        bigint;
BEGIN
    SELECT COUNT(*) INTO v_enum
      FROM pg_enum e
      JOIN pg_type t ON t.oid = e.enumtypid
      JOIN pg_namespace n ON n.oid = t.typnamespace
     WHERE n.nspname = 'kompasos' AND t.typname = 'fine_source'
       AND e.enumlabel = 'AUTO_LATE_ARRIVAL';

    SELECT COUNT(*) INTO v_column
      FROM information_schema.columns
     WHERE table_schema = 'kompasos' AND table_name = 'fines'
       AND column_name = 'attendance_record_id';

    SELECT pg_get_constraintdef(oid) INTO v_check
      FROM pg_constraint
     WHERE conrelid = 'kompasos.fines'::regclass
       AND conname  = 'chk_fine_auto_requires_leave';

    SELECT COUNT(*) INTO v_index
      FROM pg_indexes
     WHERE schemaname = 'kompasos'
       AND indexname  = 'uq_fines_one_live_auto_late_arrival_per_attendance';

    SELECT COUNT(*) INTO v_fk
      FROM pg_constraint
     WHERE conrelid = 'kompasos.fines'::regclass
       AND conname  = 'fk_fines_attendance_record';

    IF v_enum = 0 THEN
        RAISE EXCEPTION 'AUTO_LATE_ARRIVAL enum dəyəri yoxdur — HİSSƏ 1 icra olunmayıb!';
    END IF;
    IF v_column = 0 THEN
        RAISE EXCEPTION 'attendance_record_id sütunu yaradılmadı.';
    END IF;
    IF v_fk = 0 THEN
        RAISE EXCEPTION 'fk_fines_attendance_record FK-si yaradılmadı.';
    END IF;
    IF v_check IS NULL OR v_check NOT LIKE '%AUTO_LATE_ARRIVAL%' THEN
        RAISE EXCEPTION 'chk_fine_auto_requires_leave yenilənmədi: %', COALESCE(v_check, '(yoxdur)');
    END IF;
    IF v_index = 0 THEN
        RAISE EXCEPTION 'uq_fines_one_live_auto_late_arrival_per_attendance indeksi yaradılmadı.';
    END IF;

    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'İşə gecikmə cəriməsi miqrasiyası TAMAMLANDI:';
    RAISE NOTICE '  enum AUTO_LATE_ARRIVAL           ✓';
    RAISE NOTICE '  sütun attendance_record_id       ✓';
    RAISE NOTICE '  FK   fk_fines_attendance_record  ✓';
    RAISE NOTICE '  CHECK chk_fine_auto_requires_leave yeniləndi ✓';
    RAISE NOTICE '  indeks uq_fines_one_live_auto_late_arrival_per_attendance ✓';
    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'Növbəti addım: Root Control → LATE_ARRIVAL_FINE_RATE_PER_MINUTE';
    RAISE NOTICE 'dərəcəsini təyin edin. Dərəcə 0 qalarsa cərimə YARANMIR (BR-002).';
END $$;

COMMIT;


-- ═══════════════════════════════════════════════════════════════════════════
-- ROLLBACK (QISMƏN — enum dəyəri qaytarıla BİLMƏZ)
-- ─────────────────────────────────────────────────────────────────────────
-- Aşağıdakılar HİSSƏ 2-ni geri qaytarır. Əvvəlcə yazılmış işə-gecikmə
-- cərimələrini nə edəcəyinizə qərar verin — sütunu silmək onların mənbə
-- bağını PERMANENT itirər, ona görə əvvəlcə sayı yoxlayın:
--
--   SELECT COUNT(*) FROM kompasos.fines WHERE source = 'AUTO_LATE_ARRIVAL';
--
-- BEGIN;
--   DROP INDEX IF EXISTS kompasos.uq_fines_one_live_auto_late_arrival_per_attendance;
--   ALTER TABLE kompasos.fines DROP CONSTRAINT IF EXISTS chk_fine_auto_requires_leave;
--   ALTER TABLE kompasos.fines
--       ADD CONSTRAINT chk_fine_auto_requires_leave CHECK (
--           source <> 'AUTO_DELAY'::kompasos.fine_source OR leave_request_id IS NOT NULL);
--   ALTER TABLE kompasos.fines DROP CONSTRAINT IF EXISTS fk_fines_attendance_record;
--   ALTER TABLE kompasos.fines DROP COLUMN IF EXISTS attendance_record_id;
-- COMMIT;
--
-- `kompasos.fine_source` enum-undan 'AUTO_LATE_ARRIVAL' SİLİNMİR — Postgres
-- bunu dəstəkləmir. Kod tərəfi dəyəri istifadə etməyəndə o, sadəcə istifadəsiz
-- qalır (zərərsizdir).
-- ═══════════════════════════════════════════════════════════════════════════
