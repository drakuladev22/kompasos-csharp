-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — RLS MASTER QOLU (vendor cross-tenant kanalının DB yarısı)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ SINMIŞDI — «KANAL BİR TƏRƏFDƏN AÇIQ, DİGƏRİNDƏN BAĞLI»
--  ────────────────────────────────────────────────────────────
--  Vendor (Root) əməliyyatları KOD tərəfdə tam qurulub:
--    `TenantScopedNpgsqlSession.OpenAsync` Root scope üçün
--      set_config('app.tenant_id', NULL)  +  set_config('app.is_master', 'true')
--    yazır və köməkçi funksiya `public.current_is_master()` də mövcuddur
--    (000-rls-helpers.sql), sənəd isə policy formasını AÇIQ təyin edir
--    (docs/DATABASE_RLS_SETUP.md sətir 104-105):
--
--      USING      (tenant_id = public.current_tenant_id() OR public.current_is_master())
--      WITH CHECK (tenant_id = public.current_tenant_id() OR public.current_is_master())
--
--  LAKİN canlı sxemdə (və ondan generasiya olunmuş 00-base-schema.sql-də) 104 policy-nin
--  HEÇ BİRİNDƏ bu qol YOXDUR — hamısı sadəcə:
--
--      USING (tenant_id = kompasos.current_tenant_id())
--
--  Root sessiyada `app.tenant_id` BOŞdur → `current_tenant_id()` NULL qaytarır →
--  `tenant_id = NULL` ifadəsi NULL verir → RLS sətri BURAXMIR. Yəni Root scope ilə
--  açılan HƏR sorğu RLS-li cədvəldə SIFIR sətir görür.
--
--  NƏTİCƏ (hamısı SÜKUTLA baş verir — heç bir xəta atılmır):
--    • `OneCSyncWorker` — server siyahısı həmişə boş → 1C sinxronu heç vaxt işləmir;
--    • `ExceptionDetectionWorker` və digər Root-scope işçilər — kirayəçi kəşfi boş;
--    • `PaymentReminderWorker` — müştəri siyahısı boş, üstəlik gün «icra olundu» kimi
--      MÖHÜRLƏNİR, yəni həmin günün xatırlatmaları itir;
--    • `NightlyJobWorker` çox-tenant qolu — heç bir tenant tapmır;
--    • vendor telemetriyası və Root Control cross-tenant oxunuşları — boş.
--
--  Bu, «məlumat sızması» deyil, ƏKSİdir: qoruma HƏDDƏN ARTIQ bağlıdır və məhsulun
--  sənədləşdirilmiş vendor kanalını tamamilə ölü edir. Təhlükə isə odur ki, boş nəticə
--  XƏTA kimi görünmür — hər şey «işləyir», sadəcə heç nə etmir.
--
--  NİYƏ `tenant_id IS NULL` DEYİL, AYRICA BOOLEAN
--  ──────────────────────────────────────────────
--  000-rls-helpers.sql-in öz şərhi bunu izah edir: NULL tenant həm «master», həm
--  «GUC ümumiyyətlə qurulmayıb» mənasını verərdi — yəni konfiqurasiya SƏHVİ özünü
--  tam səlahiyyət kimi göstərərdi. Açıq sentinel (`app.is_master`) iki halı ayırır və
--  funksiya oxuna bilməyəndə `false` qaytarır (fail-closed).
--
--  NİYƏ MÖVCUD İFADƏ QORUNUR (policy-lər yenidən YAZILMIR)
--  ──────────────────────────────────────────────────────
--  Bəzi cədvəllərin öz əlavə qolu var (məsələn `positions`-da «sistem rolları hamıya
--  görünür» üçün `tenant_id IS NULL`). Policy-ləri sabit şablonla əvəz etsəydik həmin
--  qollar SÜKUTLA itərdi. Ona görə aşağıdakı blok hər policy-nin MÖVCUD ifadəsini
--  `pg_policies`-dən oxuyur və yalnız `OR public.current_is_master()` əlavə edir.
--
--  İDEMPOTENT: ifadəsində artıq `current_is_master` olan policy ATLANIR, yəni fayl
--  istənilən sayda təkrar icra oluna bilər və ifadə iki dəfə uzanmır.
--
--  ÖN ŞƏRT: `000-rls-helpers.sql` tətbiq olunmuş olmalıdır (funksiya oradadır).
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ── HİSSƏ 0 — ön şərt: köməkçi funksiya mövcuddur? ────────────────────────
DO $pre$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        WHERE n.nspname = 'public' AND p.proname = 'current_is_master')
    THEN
        RAISE EXCEPTION
            'public.current_is_master() tapılmadı — əvvəlcə 000-rls-helpers.sql tətbiq edin. '
            'Master qolu funksiyasız policy-yə əlavə edilə bilməz.';
    END IF;
END
$pre$;


-- ── HİSSƏ 1 — ƏVVƏL: mövcud vəziyyəti oxu (heç nə dəyişmir) ───────────────
--
-- Gözlənilən (düzəlişdən ƏVVƏL): master qolu olan policy sayı = 0 və ya çox az.
SELECT count(*) FILTER (WHERE qual LIKE '%current_is_master%') AS master_qolu_var,
       count(*)                                                AS cemi_policy
  FROM pg_policies
 WHERE schemaname = 'kompasos';


-- ── HİSSƏ 2 — master qolunu əlavə et ──────────────────────────────────────
--
-- `pg_policies.qual` / `with_check` ifadələri MƏTN kimi qaytarır; onları olduğu kimi
-- saxlayıb üzərinə `OR public.current_is_master()` qoyuruq.
--
-- ⚠️ `vendor_only`, `master_only`, `everyone_reads_*`, `anyone_writes_*` policy-lərinə
--    TOXUNMURUQ: onlar tenant izolyasiyası policy-si deyil və onların semantikası
--    fərqlidir (bəziləri onsuz da yalnız master-a açıqdır).
DO $mig$
DECLARE
    r            RECORD;
    v_qual       TEXT;
    v_check      TEXT;
    v_cmd        TEXT;
    v_roles      TEXT;
    v_updated    INT := 0;
    v_skipped    INT := 0;
BEGIN
    FOR r IN
        SELECT schemaname, tablename, policyname, permissive, roles, cmd, qual, with_check
          FROM pg_policies
         WHERE schemaname = 'kompasos'
           AND policyname LIKE '%tenant_isolation%'
         ORDER BY tablename, policyname
    LOOP
        -- Artıq master qolu varsa toxunma (idempotentlik).
        IF coalesce(r.qual, '') LIKE '%current_is_master%'
           OR coalesce(r.with_check, '') LIKE '%current_is_master%'
        THEN
            v_skipped := v_skipped + 1;
            CONTINUE;
        END IF;

        -- `with_check` NULL ola bilər (yalnız USING ilə təyin olunmuş policy) —
        -- Postgres belə halda USING ifadəsini yazma üçün də tətbiq edir, ona görə
        -- eyni ifadəni açıq şəkildə təkrarlayırıq.
        v_qual  := coalesce(r.qual, 'true');
        v_check := coalesce(r.with_check, v_qual);
        v_cmd   := r.cmd;
        v_roles := array_to_string(r.roles, ', ');

        EXECUTE format('DROP POLICY IF EXISTS %I ON %I.%I',
                       r.policyname, r.schemaname, r.tablename);

        -- SELECT policy-si WITH CHECK qəbul etmir — komandaya görə ayrılır.
        IF v_cmd = 'SELECT' THEN
            EXECUTE format(
                'CREATE POLICY %I ON %I.%I AS %s FOR SELECT TO %s USING ((%s) OR public.current_is_master())',
                r.policyname, r.schemaname, r.tablename,
                CASE WHEN r.permissive = 'PERMISSIVE' THEN 'PERMISSIVE' ELSE 'RESTRICTIVE' END,
                v_roles, v_qual);
        ELSIF v_cmd = 'INSERT' THEN
            -- INSERT policy-sinin USING-i yoxdur, yalnız WITH CHECK.
            EXECUTE format(
                'CREATE POLICY %I ON %I.%I AS %s FOR INSERT TO %s WITH CHECK ((%s) OR public.current_is_master())',
                r.policyname, r.schemaname, r.tablename,
                CASE WHEN r.permissive = 'PERMISSIVE' THEN 'PERMISSIVE' ELSE 'RESTRICTIVE' END,
                v_roles, v_check);
        ELSIF v_cmd = 'DELETE' THEN
            EXECUTE format(
                'CREATE POLICY %I ON %I.%I AS %s FOR DELETE TO %s USING ((%s) OR public.current_is_master())',
                r.policyname, r.schemaname, r.tablename,
                CASE WHEN r.permissive = 'PERMISSIVE' THEN 'PERMISSIVE' ELSE 'RESTRICTIVE' END,
                v_roles, v_qual);
        ELSE
            -- ALL və UPDATE — hər ikisi USING + WITH CHECK qəbul edir.
            EXECUTE format(
                'CREATE POLICY %I ON %I.%I AS %s FOR %s TO %s USING ((%s) OR public.current_is_master()) WITH CHECK ((%s) OR public.current_is_master())',
                r.policyname, r.schemaname, r.tablename,
                CASE WHEN r.permissive = 'PERMISSIVE' THEN 'PERMISSIVE' ELSE 'RESTRICTIVE' END,
                v_cmd, v_roles, v_qual, v_check);
        END IF;

        v_updated := v_updated + 1;
    END LOOP;

    RAISE NOTICE 'RLS master qolu: % policy yeniləndi, % artıq düzgün idi.', v_updated, v_skipped;
END
$mig$;


-- ── HİSSƏ 3 — SONRA: nəticəni yoxla ──────────────────────────────────────
--
-- Gözlənilən: `master_qolu_yoxdur` = 0.
SELECT count(*) FILTER (WHERE coalesce(qual, '') NOT LIKE '%current_is_master%') AS master_qolu_yoxdur,
       count(*)                                                                   AS cemi_tenant_policy
  FROM pg_policies
 WHERE schemaname = 'kompasos'
   AND policyname LIKE '%tenant_isolation%';

COMMIT;
