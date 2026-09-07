-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
-- KompasOS — 002-announcement-date-range.sql
-- ELANLARA TARİX ARALIĞI (bayram günləri üçün)
-- ─────────────────────────────────────────────────────────────────────────────
-- Məqsəd: «filan tarixdən filan tarixə bayram günləridir» tipli elan yaratmaq.
--         `kompasos.announcements` cədvəlində tarix sahəsi YOX idi (yalnız
--         title_az, message, scope, is_active), ona görə bayram aralığı yalnız
--         mətnin içində saxlanıla bilərdi — yəni proqram «bu gün bayramdırmı?»
--         sualına cavab verə bilmir və bayram bitəndə elan öz-özünə yox olmurdu.
--
-- Niyə ayrıca cədvəl DEYİL: bayram elanının bütün digər sahələri (kim yaratdı,
--   başlıq, mətn, hansı filiallara, deaktivasiya izi) elan sətrində ONSUZ DA var.
--   Ayrıca `holidays` cədvəli həmin sahələri təkrarlayar və «elan» ilə «bayram»
--   iki ayrı axın kimi idarə olunardı — istifadəçi üçün hər ikisi «bildiriş»dir.
--
-- Nə dəyişir:
--   1) `kompasos.announcements`-ə `starts_on date NULL` sütunu
--   2) `kompasos.announcements`-ə `ends_on   date NULL` sütunu
--   3) `chk_announcements_date_range` CHECK — bitmə başlanğıcdan əvvəl ola bilməz
--   4) `ix_announcements_active_range` qismən indeks — «bu gün aktiv elanlar»
--
-- ✅ MÖVCUD SƏTİRLƏRƏ TƏSİRİ YOXDUR. Hər iki sütun NULL qəbul edir və köhnə
--    sətirlərdə NULL qalır. NULL = «tarixsiz elan» — yəni indiki davranış:
--    əl ilə deaktiv edilənə qədər görünür. Heç bir sətir yenilənmir.
--
-- ✅ GERİ QAYTARILA BİLƏR (aşağıda ROLLBACK bölməsi). 001-dən fərqli olaraq
--    burada enum dəyişikliyi YOXDUR.
--
-- İdempotentlik: bütün addımlar `IF NOT EXISTS` / `DROP … IF EXISTS` ilədir —
--   fayl təkrar icra oluna bilər, ikinci icra heç nə dəyişmir və SINMIR.
--
-- Necə icra etmək:
--   Supabase → SQL Editor → bu faylın məzmununu yapışdır → Run.
--   Sonra tətbiqi YENİDƏN AÇ (sütun mövcudluğu açılışda bir dəfə yoxlanılır).
--
-- ⚠️ Bu miqrasiya İCRA EDİLMƏSƏ proqram SINMIR: elan yaratma ekranı sütunların
--    olmadığını aşkar edir, tarix sahələrini bağlayır və səbəbi ekranda yazır.
--    Yəni bayramsız elanlar (adi bildirişlər) miqrasiyasız da işləyir.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ─────────────────────────────────────────────────────────────────────────────
-- 1-2) Tarix sütunları
-- ─────────────────────────────────────────────────────────────────────────────
ALTER TABLE kompasos.announcements
    ADD COLUMN IF NOT EXISTS starts_on date NULL;

ALTER TABLE kompasos.announcements
    ADD COLUMN IF NOT EXISTS ends_on date NULL;

COMMENT ON COLUMN kompasos.announcements.starts_on IS
    'Elanın (bayram aralığının) BAŞLANĞIC günü, DAXİLDİR. NULL = tarixsiz elan.';
COMMENT ON COLUMN kompasos.announcements.ends_on IS
    'Elanın (bayram aralığının) BİTMƏ günü, DAXİLDİR. NULL = tarixsiz elan.';

-- ─────────────────────────────────────────────────────────────────────────────
-- 3) Aralıq özü-özünə zidd ola bilməz.
--
--    «Hər ikisi dolu, ya hər ikisi boş» TƏLƏB EDİLMİR: yalnız başlanğıcı olan
--    («bu tarixdən etibarən») elan real haldır. Yalnız bitməsi olan da elədir
--    («bu tarixə qədər»). Qadağan olunan YEGANƏ hal — bitmənin başlanğıcdan
--    ƏVVƏL olmasıdır, çünki belə aralıq HEÇ BİR günü əhatə etmir və elan
--    yaradıldığı andan görünməz olardı (istifadəçi üçün «düymə işləmir» kimi).
-- ─────────────────────────────────────────────────────────────────────────────
ALTER TABLE kompasos.announcements
    DROP CONSTRAINT IF EXISTS chk_announcements_date_range;

ALTER TABLE kompasos.announcements
    ADD CONSTRAINT chk_announcements_date_range
    CHECK (starts_on IS NULL OR ends_on IS NULL OR ends_on >= starts_on);

-- ─────────────────────────────────────────────────────────────────────────────
-- 4) «Bu gün görünən elanlar» sorğusu üçün qismən indeks.
--    Yalnız aktiv sətirlər indekslənir — deaktiv elanlar heç vaxt sorğulanmır,
--    onları indeksə salmaq indeksi lazımsız böyüdərdi.
-- ─────────────────────────────────────────────────────────────────────────────
DROP INDEX IF EXISTS kompasos.ix_announcements_active_range;

CREATE INDEX IF NOT EXISTS ix_announcements_active_range
    ON kompasos.announcements (tenant_id, starts_on, ends_on)
    WHERE is_active;

COMMIT;

-- ═══════════════════════════════════════════════════════════════════════════
-- YOXLAMA — miqrasiyadan sonra icra et, üç sətir qayıtmalıdır.
-- ═══════════════════════════════════════════════════════════════════════════
-- SELECT column_name, data_type, is_nullable
--   FROM information_schema.columns
--  WHERE table_schema = 'kompasos'
--    AND table_name   = 'announcements'
--    AND column_name IN ('starts_on', 'ends_on');
--
-- SELECT conname FROM pg_constraint WHERE conname = 'chk_announcements_date_range';

-- ═══════════════════════════════════════════════════════════════════════════
-- ROLLBACK — yalnız lazım olsa. Tarix aralığı ilə yaradılmış elanlar
-- TARİXLƏRİNİ İTİRİR (sətirlər qalır, aralıq silinir).
-- ═══════════════════════════════════════════════════════════════════════════
-- BEGIN;
-- DROP INDEX IF EXISTS kompasos.ix_announcements_active_range;
-- ALTER TABLE kompasos.announcements DROP CONSTRAINT IF EXISTS chk_announcements_date_range;
-- ALTER TABLE kompasos.announcements DROP COLUMN IF EXISTS ends_on;
-- ALTER TABLE kompasos.announcements DROP COLUMN IF EXISTS starts_on;
-- COMMIT;
