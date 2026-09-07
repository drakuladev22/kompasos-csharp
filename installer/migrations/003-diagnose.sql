-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
-- 003 DİAQNOSTİKA — «tətbiq etdim, amma cədvəllər görünmür»
-- ─────────────────────────────────────────────────────────────────────────────
-- Bu fayl HEÇ NƏ DƏYİŞMİR. Yalnız oxuyur və 003-ün niyə işləmədiyini deyir.
-- Supabase Dashboard → SQL Editor-dan icra edin və NƏTİCƏNİ göndərin.
-- ═══════════════════════════════════════════════════════════════════════════

-- ── 1) HANSI BAZADAYAM? ────────────────────────────────────────────────────
-- SQL Editor ilə tətbiqin qoşulduğu baza EYNİ olmalıdır.
-- Tətbiq bunu gözləyir: database = postgres, user = kompasos_app.jivelnmjdqnvjxtqtopr
SELECT current_database()        AS db,
       current_user              AS "user",
       inet_server_addr()::text  AS server_ip,
       version()                 AS pg_version;


-- ── 2) CƏDVƏLLƏR YARANIBMI? ────────────────────────────────────────────────
-- Gözlənilən (uğurlu tətbiqdən sonra): 5 sətir.
-- 0 sətir → transaksiya GERİ QAYITDI (aşağıdakı 3-cü yoxlamaya bax).
SELECT table_name
  FROM information_schema.tables
 WHERE table_schema = 'kompasos'
   AND table_name IN ('db_endpoints', 'read_only_flags', 'offline_buffer',
                      'payment_reminders_log', 'public_holidays')
 ORDER BY table_name;


-- ── 3) ƏN EHTİMALLI SƏBƏB: RLS köməkçiləri yoxdur ──────────────────────────
--
-- 003-ün HİSSƏ 0.1-i FAIL-CLOSED ön şərtdir: bu iki funksiya yoxdursa
-- `RAISE EXCEPTION` atır və BÜTÜN transaksiya geri qayıdır — yəni SQL Editor
-- «xəta» göstərir, cədvəllərin heç biri yaranmır.
--
-- Gözlənilən: 2 sətir. 0 və ya 1 sətir → SƏBƏB BUDUR.
SELECT p.proname,
       pg_get_function_identity_arguments(p.oid) AS args
  FROM pg_proc p
  JOIN pg_namespace n ON n.oid = p.pronamespace
 WHERE n.nspname = 'public'
   AND p.proname IN ('current_tenant_id', 'current_is_master')
 ORDER BY p.proname;


-- ── 4) `kompasos` sxemi ümumiyyətlə varmı? ─────────────────────────────────
-- Gözlənilən: 1 sətir. 0 sətir → SQL Editor BAŞQA layihəyə/bazaya bağlıdır.
SELECT nspname AS schema_name
  FROM pg_namespace
 WHERE nspname = 'kompasos';


-- ── 5) Nəzarət ölçüsü: kompasos cədvəl sayı ────────────────────────────────
-- Tətbiqin gördüyü say: 106. Fərqli rəqəm → fərqli baza.
SELECT COUNT(*) AS kompasos_table_count
  FROM information_schema.tables
 WHERE table_schema = 'kompasos';
