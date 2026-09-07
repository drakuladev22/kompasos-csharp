-- Funksiyalar + görünüşlər + triggerlər + RLS siyasətləri. Cədvəllərdən SONRA icra olunmalıdır.
\set QUIET on
\pset format unaligned
\pset tuples_only on
\pset footer off

-- Tipləri/funksiyaları TAM ADLA yazdırmaq üçün: boş search_path-da `format_type` və
-- `pg_get_*def` hər qeyri-nüvə obyektini sxem adı ilə qaytarır. Əks halda generasiya edən
-- sessiyanın search_path-ı sızır və fayl BAŞQA bazada «type does not exist» ilə düşür.
SET search_path TO '';

WITH
funcs AS (
    -- `CREATE OR REPLACE` onsuz da idempotentdir. Trigger funksiyaları da buradadır.
    --
    -- NİYƏ `SET search_path` ƏLAVƏ EDİLİR: canlı bazada 86 funksiyanın HEÇ BİRİNDƏ bu bənd
    -- yoxdur, gövdələr isə cədvəllərə PREFİKSSİZ müraciət edir (məs. `enforce_anti_fraud_
    -- segregation` → `FROM permission_flags`). Tətbiq rolunun search_path-ı isə `"$user",
    -- public` — orada `kompasos` YOXDUR. Nəticədə həmin triggerlər «relation does not exist»
    -- ilə düşür; bu, boş bazada seed addımında AŞKAR OLUNDU. Bənd əlavə etmək funksiyanın
    -- məntiqini dəyişmir, yalnız ad həllini deterministik edir (eyni zamanda SECURITY DEFINER
    -- funksiyalar üçün search_path-hijack müdafiəsidir).
    SELECT 1 AS sect, row_number() OVER (ORDER BY n.nspname, p.proname, p.oid) AS ord,
           regexp_replace(
               pg_get_functiondef(p.oid),
               chr(10) || 'AS \$',
               chr(10) || ' SET search_path TO '
                       || CASE WHEN n.nspname = 'vendor' THEN '''vendor'', ' ELSE '' END
                       || '''kompasos'', ''public'', ''pg_catalog'''
                       || chr(10) || 'AS $'
           ) || ';' AS line
      FROM pg_proc p
      JOIN pg_namespace n ON n.oid = p.pronamespace
     WHERE n.nspname IN ('kompasos','vendor')
       AND p.prokind IN ('f','p')
),
views AS (
    -- Görünüşlər FUNKSİYALARDAN SONRA gəlir: 34 sütun ifadəsi `kompasos.*` funksiyalarını çağırır,
    -- funksiya olmasa `CREATE VIEW` düşür. Görünüşlər arasında qarşılıqlı asılılıq YOXDUR (yoxlanılıb),
    -- ona görə əlifba sırası kifayətdir.
    SELECT 2 AS sect, row_number() OVER (ORDER BY n.nspname, c.relname) AS ord,
           'CREATE OR REPLACE VIEW ' || quote_ident(n.nspname) || '.' || quote_ident(c.relname)
           || CASE WHEN c.reloptions IS NOT NULL
                   THEN ' WITH (' || array_to_string(c.reloptions, ', ') || ')' ELSE '' END
           || ' AS' || E'\n' || pg_get_viewdef(c.oid, true) AS line
      FROM pg_class c
      JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE c.relkind = 'v' AND n.nspname IN ('kompasos','vendor')
),
trigs AS (
    -- DROP + CREATE: `CREATE TRIGGER IF NOT EXISTS` PostgreSQL-də YOXDUR, ona görə
    -- idempotentlik yalnız bu cütlüklə alınır.
    SELECT 3 AS sect, row_number() OVER (ORDER BY n.nspname, c.relname, t.tgname) AS ord,
           'DROP TRIGGER IF EXISTS ' || quote_ident(t.tgname) || ' ON '
           || quote_ident(n.nspname) || '.' || quote_ident(c.relname) || ';' || E'\n'
           || pg_get_triggerdef(t.oid) || ';' AS line
      FROM pg_trigger t
      JOIN pg_class c ON c.oid = t.tgrelid
      JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE n.nspname IN ('kompasos','vendor') AND NOT t.tgisinternal
),
rls AS (
    SELECT 4 AS sect, row_number() OVER (ORDER BY n.nspname, c.relname) AS ord,
           'ALTER TABLE ' || quote_ident(n.nspname) || '.' || quote_ident(c.relname)
           || ' ENABLE ROW LEVEL SECURITY;'
           || CASE WHEN c.relforcerowsecurity
                   THEN E'\n' || 'ALTER TABLE ' || quote_ident(n.nspname) || '.' || quote_ident(c.relname)
                        || ' FORCE ROW LEVEL SECURITY;'
                   ELSE '' END AS line
      FROM pg_class c
      JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE c.relkind = 'r' AND n.nspname IN ('kompasos','vendor') AND c.relrowsecurity
),
policies AS (
    SELECT 5 AS sect, row_number() OVER (ORDER BY p.schemaname, p.tablename, p.policyname) AS ord,
           'DROP POLICY IF EXISTS ' || quote_ident(p.policyname) || ' ON '
           || quote_ident(p.schemaname) || '.' || quote_ident(p.tablename) || ';' || E'\n'
           || 'CREATE POLICY ' || quote_ident(p.policyname) || ' ON '
           || quote_ident(p.schemaname) || '.' || quote_ident(p.tablename)
           || CASE WHEN p.permissive = 'RESTRICTIVE' THEN ' AS RESTRICTIVE' ELSE '' END
           || ' FOR ' || p.cmd
           || ' TO ' || array_to_string(coalesce(p.roles, ARRAY['public']), ', ')
           || CASE WHEN p.qual IS NOT NULL THEN ' USING (' || p.qual || ')' ELSE '' END
           || CASE WHEN p.with_check IS NOT NULL THEN ' WITH CHECK (' || p.with_check || ')' ELSE '' END
           || ';' AS line
      FROM pg_policies p
     WHERE p.schemaname IN ('kompasos','vendor')
)
SELECT line FROM (
    SELECT sect, ord, line FROM funcs
    UNION ALL SELECT sect, ord, line FROM views
    UNION ALL SELECT sect, ord, line FROM trigs
    UNION ALL SELECT sect, ord, line FROM rls
    UNION ALL SELECT sect, ord, line FROM policies
) x ORDER BY sect, ord;
