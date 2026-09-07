-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
-- KompasOS — 000-rls-helpers.sql
-- TENANT İZOLYASİYASININ TƏMƏLİ: iki köməkçi funksiya
-- ─────────────────────────────────────────────────────────────────────────────
-- Məqsəd: `public.current_tenant_id()` və `public.current_is_master()`
--         funksiyalarını yaratmaq. BÜTÜN RLS policy-ləri onlara söykənir.
--
-- ⚠️ NİYƏ AYRICA FAYL: DDL `docs/DATABASE_RLS_SETUP.md` sənədinin İÇİNDƏ,
--    nəsr arasında kod bloku kimi yazılmışdı — icra oluna bilən miqrasiya
--    faylı kimi YOX. Nəticədə `installer/migrations/` qovluğunda 001, 002, 003
--    vardı, TƏMƏL addımı isə yox idi və 003 tətbiq ediləndə onun fail-closed
--    ön şərti işə düşüb bütün transaksiyanı geri qaytardı.
--
-- SIRA: bu fayl 003-dən ƏVVƏL icra olunmalıdır (ad da buna görə 000-dir).
--
-- İdempotentlik: `CREATE OR REPLACE` — təkrar icra təhlükəsizdir.
--
-- Necə icra etmək: Supabase Dashboard → SQL Editor (tək blok).
-- ═══════════════════════════════════════════════════════════════════════════


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 0 — ƏVVƏL: mövcud vəziyyət (heç nə dəyişmir)
-- ═══════════════════════════════════════════════════════════════════════════

-- Funksiyalar varmı? Gözlənilən: 0 sətir (ona görə buradasınız).
SELECT p.proname, pg_get_function_result(p.oid) AS returns
  FROM pg_proc p
  JOIN pg_namespace n ON n.oid = p.pronamespace
 WHERE n.nspname = 'public'
   AND p.proname IN ('current_tenant_id', 'current_is_master')
 ORDER BY p.proname;

-- ⚠️ VACİB NƏZARƏT SORĞUSU — `kompasos` cədvəllərində RLS AKTİVDİRMİ?
--
-- Funksiyalar yoxdursa, onlara istinad edən policy də mövcud OLA BİLMƏZ.
-- Yəni bu sorğu böyük ehtimalla RLS-siz cədvəllər göstərəcək. Bu, ayrıca və
-- CİDDİ məsələdir: RLS-siz cədvəldə bir şirkətin sətirləri digərinə açıqdır.
-- Nəticəni saxlayın — aşağıdakı HİSSƏ 3-ə baxın.
SELECT c.relname                                   AS table_name,
       c.relrowsecurity                            AS rls_enabled,
       c.relforcerowsecurity                       AS rls_forced,
       (SELECT COUNT(*) FROM pg_policies pol
         WHERE pol.schemaname = 'kompasos'
           AND pol.tablename = c.relname)          AS policy_count
  FROM pg_class c
  JOIN pg_namespace n ON n.oid = c.relnamespace
 WHERE n.nspname = 'kompasos'
   AND c.relkind = 'r'
 ORDER BY c.relrowsecurity, c.relname;


BEGIN;

-- ═══════════════════════════════════════════════════════════════════════════
-- 1) public.current_tenant_id()
-- ═══════════════════════════════════════════════════════════════════════════
--
-- `app.tenant_id` GUC-unu UUID-ə çevirir. C# tərəfi hər bağlantı açanda onu
-- doldurur (bax `TenantScopedNpgsqlSession`).
--
-- ⚠️ FAIL-CLOSED: setting yoxdursa və ya zədəlidirsə NULL qaytarır.
--    Policy-dəki `tenant_id = NULL` müqayisəsi UNKNOWN verir → sətir GİZLƏNİR.
--    Səhvən `TRUE` qaytarsaydı, GUC qurulmayan hər bağlantı BÜTÜN kirayəçiləri
--    görərdi.
--
-- `STABLE`: eyni statement daxilində dəfələrlə çağrıla bilər, planlayıcı
--    nəticəni təkrar hesablamır.
--
-- `SECURITY INVOKER` (defolt, açıq yazılıb): `SECURITY DEFINER` olsaydı funksiya
--    SAHİBİN səlahiyyəti ilə işləyərdi — RLS-i yan keçmək üçün istifadə edilə
--    bilən vektor. Bu funksiya yalnız GUC oxuyur, yüksək səlahiyyətə ehtiyacı yoxdur.
--
-- `SET search_path`: funksiyanın içindəki adlar İSTİFADƏÇİNİN search_path-ından
--    asılı olmasın. Bu iki funksiya bütün tenant izolyasiyasının dayaq nöqtəsidir,
--    ona görə ən müdafiəli formada yazılır.
CREATE OR REPLACE FUNCTION public.current_tenant_id()
RETURNS uuid
LANGUAGE plpgsql
STABLE
SECURITY INVOKER
SET search_path = pg_catalog, public
AS $$
BEGIN
  RETURN NULLIF(current_setting('app.tenant_id', true), '')::uuid;
EXCEPTION WHEN OTHERS THEN
  -- Zədəli UUID (boş sətir, format səhvi) də NULL — fail-closed.
  RETURN NULL;
END;
$$;

COMMENT ON FUNCTION public.current_tenant_id() IS
    'RLS: cari bağlantının tenant_id-si (app.tenant_id GUC). Qurulmayıbsa NULL — '
    'policy müqayisəsi UNKNOWN verir və sətir gizlənir (fail-closed).';


-- ═══════════════════════════════════════════════════════════════════════════
-- 2) public.current_is_master()
-- ═══════════════════════════════════════════════════════════════════════════
--
-- Vendor (Master) cross-tenant əməliyyatlarının BİRDƏNBİR açarı.
--
-- ⚠️ NİYƏ AYRICA BOOLEAN, «tenant_id NULL-dursa hər şeyi göster» DEYİL:
--    NULL tenant həm «master», həm «GUC qurulmayıb» mənasını verərdi — yəni
--    konfiqurasiya səhvi özünü tam səlahiyyət kimi göstərərdi. Açıq sentinel
--    bu iki halı ayırır.
CREATE OR REPLACE FUNCTION public.current_is_master()
RETURNS boolean
LANGUAGE plpgsql
STABLE
SECURITY INVOKER
SET search_path = pg_catalog, public
AS $$
BEGIN
  -- ⚠️ `coalesce` MƏCBURİDİR, bəzəkli deyil: GUC HEÇ VAXT qurulmayıbsa
  --    `current_setting(..., true)` NULL qaytarır və `NULL = 'true'` NULL verir —
  --    yəni funksiya `false` YOX, NULL qaytarardı. Bu, aşağıdakı öz-özünü yoxlamanı
  --    sındırırdı və faylın boş bazada HEÇ VAXT tətbiq oluna bilməməsinin səbəbi idi
  --    (istisna atılmadığı üçün EXCEPTION bloku da işə düşmürdü).
  RETURN coalesce(current_setting('app.is_master', true), '') = 'true';
EXCEPTION WHEN OTHERS THEN
  -- Oxuna bilmirsə master DEYİL — fail-closed.
  RETURN false;
END;
$$;

COMMENT ON FUNCTION public.current_is_master() IS
    'RLS: cari bağlantı vendor (Master) rejimindədirmi (app.is_master GUC). '
    'Oxuna bilmirsə false — fail-closed.';


-- ═══════════════════════════════════════════════════════════════════════════
-- 3) SONRA: yoxlama (uğursuzluqda transaksiya geri qayıdır)
-- ═══════════════════════════════════════════════════════════════════════════
DO $$
DECLARE
    v_count    bigint;
    v_tenant   uuid;
    v_master   boolean;
BEGIN
    SELECT COUNT(*) INTO v_count
      FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
     WHERE n.nspname = 'public'
       AND p.proname IN ('current_tenant_id', 'current_is_master');

    IF v_count <> 2 THEN
        RAISE EXCEPTION 'İki funksiyadan yalnız % yaradıldı.', v_count;
    END IF;

    -- DAVRANIŞ yoxlaması, sadəcə mövcudluq deyil: GUC qurulmayanda fail-closed
    -- dəyər qaytarmalıdır. Səhv yazılmış funksiya «mövcuddur» testini keçər,
    -- lakin bütün izolyasiyanı sındırardı.
    SELECT public.current_tenant_id() INTO v_tenant;
    SELECT public.current_is_master() INTO v_master;

    IF v_tenant IS NOT NULL THEN
        RAISE EXCEPTION 'current_tenant_id() GUC-suz NULL qaytarmalıdır, qaytardı: %', v_tenant;
    END IF;
    IF v_master IS NOT FALSE THEN
        RAISE EXCEPTION 'current_is_master() GUC-suz false qaytarmalıdır, qaytardı: %', v_master;
    END IF;

    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'RLS köməkçiləri TAMAMLANDI:';
    RAISE NOTICE '  public.current_tenant_id()  ✓ (GUC-suz → NULL)';
    RAISE NOTICE '  public.current_is_master()  ✓ (GUC-suz → false)';
    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'İNDİ 003-db-switch-and-reminders.sql icra edilə bilər.';
    RAISE NOTICE '';
    RAISE NOTICE '⚠️ AYRICA MƏSƏLƏ: yuxarıdakı nəzarət sorğusu RLS-siz cədvəl';
    RAISE NOTICE '   göstərdisə, docs/DATABASE_RLS_SETUP.md bölmə 3 tətbiq';
    RAISE NOTICE '   edilməlidir — funksiyalar tək başına heç nəyi qorumur.';
END $$;

COMMIT;


-- ═══════════════════════════════════════════════════════════════════════════
-- SONRAKI ADDIM — DİQQƏT
-- ─────────────────────────────────────────────────────────────────────────
-- Bu fayl yalnız İKİ FUNKSİYANI yaradır. Funksiyalar TƏK BAŞINA heç nəyi
-- qorumur — onlara istinad edən POLICY-lər də lazımdır.
--
-- Mövcud cədvəllərdə RLS vəziyyətini yuxarıdakı nəzarət sorğusu ilə yoxlayın:
--   rls_enabled = false  → həmin cədvəl cross-tenant AÇIQDIR
--   policy_count = 0     → RLS aktivdir, lakin policy yoxdur = HEÇ NƏ görünmür
--
-- Policy şablonu və cədvəl siyahısı: docs/DATABASE_RLS_SETUP.md bölmə 3.
--
-- Yeni cədvəllər (003 faylındakılar) RLS + policy ilə BİRLİKDƏ gəlir —
-- onlar üçün əlavə addım lazım deyil.
-- ═══════════════════════════════════════════════════════════════════════════


-- ═══════════════════════════════════════════════════════════════════════════
-- ROLLBACK
-- ─────────────────────────────────────────────────────────────────────────
-- ⚠️ Funksiyaları silmək onlara istinad edən BÜTÜN policy-ləri sındırır —
--    sorğular `function does not exist` ilə düşəcək. Yalnız policy-lər də
--    silinirsə mənalıdır.
--
-- BEGIN;
--   DROP FUNCTION IF EXISTS public.current_is_master();
--   DROP FUNCTION IF EXISTS public.current_tenant_id();
-- COMMIT;
-- ═══════════════════════════════════════════════════════════════════════════
