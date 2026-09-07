-- Canlı sxemdən İDEMPOTENT DDL generatoru.
-- YALNIZ OXU: pg_catalog funksiyaları (pg_get_constraintdef/indexdef/functiondef) heç bir
-- kilid tələb etmir — pg_dump-dan fərqli olaraq LOCK TABLE lazım deyil.
\set QUIET on
\pset format unaligned
\pset tuples_only on
\pset footer off

-- Tipləri/funksiyaları TAM ADLA yazdırmaq üçün: boş search_path-da `format_type` və
-- `pg_get_*def` hər qeyri-nüvə obyektini sxem adı ilə qaytarır. Əks halda generasiya edən
-- sessiyanın search_path-ı sızır və fayl BAŞQA bazada «type does not exist» ilə düşür.
SET search_path TO '';

WITH
exts AS (
    -- `citext` REAL asılılıqdır: `employees.username` və `notification_email` bu tipdədir.
    -- Qalan genişlənmələr (pgcrypto, uuid-ossp) sxemdə İSTİFADƏ OLUNMUR — `gen_random_uuid()`
    -- PostgreSQL 13-dən bəri nüvədədir, ona görə əlavə edilmir.
    SELECT 0 AS sect, 1 AS ord, 'CREATE EXTENSION IF NOT EXISTS citext WITH SCHEMA public;' AS line
),
roles AS (
    -- Rollar HƏR ŞEYDƏN ƏVVƏL yaradılır: siyasətlərin bir hissəsi `TO kompasos_vendor`
    -- yazır (rol olmasa `CREATE POLICY` düşür), qrant bölməsi isə hər ikisinə istinad edir.
    --
    -- PAROL YOXDUR — CLAUDE.md §5: sirr mənbə koduna yazılmır. Quraşdıran operator
    -- `ALTER ROLE kompasos_app WITH PASSWORD '…'` icra edənə qədər rol bağlana bilmir.
    SELECT 0 AS sect, row_number() OVER (ORDER BY r) + 1 AS ord,
           'DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = ' || quote_literal(r) || ')'
           || ' THEN EXECUTE ''CREATE ROLE '' || quote_ident(' || quote_literal(r) || ') || '' LOGIN NOINHERIT'';'
           || ' END IF; END $mig$;' AS line
      FROM (SELECT 'kompasos_app' AS r
            UNION SELECT 'kompasos_vendor'
            UNION SELECT unnest(p.roles) FROM pg_policies p
             WHERE p.schemaname IN ('kompasos','vendor')) z
     WHERE r <> 'public'
),
schemas AS (
    SELECT 1 AS sect, 0 AS ord, 'CREATE SCHEMA IF NOT EXISTS ' || quote_ident(nspname) || ';' AS line
      FROM pg_namespace WHERE nspname IN ('kompasos','vendor')
),
enums AS (
    SELECT 2 AS sect, row_number() OVER (ORDER BY n.nspname, t.typname) AS ord,
           'DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace'
           || ' WHERE ns.nspname=' || quote_literal(n.nspname) || ' AND ty.typname=' || quote_literal(t.typname) || ') THEN'
           || ' CREATE TYPE ' || quote_ident(n.nspname) || '.' || quote_ident(t.typname) || ' AS ENUM ('
           || string_agg(quote_literal(e.enumlabel), ', ' ORDER BY e.enumsortorder) || ');'
           || ' END IF; END $mig$;' AS line
      FROM pg_type t
      JOIN pg_namespace n ON n.oid = t.typnamespace
      JOIN pg_enum e ON e.enumtypid = t.oid
     WHERE t.typtype = 'e'
       AND (n.nspname IN ('kompasos','vendor')
            -- `public.employee_transfer_status` kompasos-dan KƏNARDA yaradılıb, amma
            -- `kompasos.employee_transfers.status` məhz onu istifadə edir. Sxem filtri ilə
            -- kifayətlənsək, fayl boş bazada «type does not exist» ilə düşür.
            OR EXISTS (SELECT 1 FROM pg_attribute a
                         JOIN pg_class c ON c.oid = a.attrelid
                         JOIN pg_namespace cn ON cn.oid = c.relnamespace
                        WHERE cn.nspname IN ('kompasos','vendor') AND c.relkind = 'r'
                          AND a.attnum > 0 AND NOT a.attisdropped
                          AND t.oid = (SELECT coalesce(nullif(bt.typelem, 0), bt.oid)
                                         FROM pg_type bt WHERE bt.oid = a.atttypid)))
     GROUP BY n.nspname, t.typname
),
seqs AS (
    -- Ardıcıllıqlar CƏDVƏLLƏRDƏN ƏVVƏL yaradılmalıdır: `bigint DEFAULT nextval('...')`
    -- sütun defoltu ardıcıllığın MÖVCUD olmasını tələb edir (əks halda «relation does not exist»).
    SELECT 3 AS sect, row_number() OVER (ORDER BY schemaname, sequencename) AS ord,
           'CREATE SEQUENCE IF NOT EXISTS ' || quote_ident(schemaname) || '.' || quote_ident(sequencename)
           || ' AS ' || data_type
           || ' INCREMENT BY ' || increment_by
           || ' MINVALUE ' || min_value || ' MAXVALUE ' || max_value
           || ' START WITH ' || start_value || ' CACHE ' || cache_size
           || CASE WHEN cycle THEN ' CYCLE' ELSE ' NO CYCLE' END || ';' AS line
      FROM pg_sequences WHERE schemaname IN ('kompasos','vendor')
),
tables AS (
    SELECT 4 AS sect, row_number() OVER (ORDER BY n.nspname, c.relname) AS ord,
           'CREATE TABLE IF NOT EXISTS ' || quote_ident(n.nspname) || '.' || quote_ident(c.relname) || ' (' || E'\n'
           || (SELECT string_agg('    ' || quote_ident(a.attname) || ' ' || format_type(a.atttypid, a.atttypmod)
                                 || CASE WHEN ad.adbin IS NOT NULL
                                         THEN ' DEFAULT ' || pg_get_expr(ad.adbin, ad.adrelid) ELSE '' END
                                 || CASE WHEN a.attnotnull THEN ' NOT NULL' ELSE '' END,
                                 ',' || E'\n' ORDER BY a.attnum)
                 FROM pg_attribute a
                 LEFT JOIN pg_attrdef ad ON ad.adrelid = a.attrelid AND ad.adnum = a.attnum
                WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped)
           || E'\n);' AS line
      FROM pg_class c
      JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE c.relkind = 'r' AND n.nspname IN ('kompasos','vendor')
),
seq_owned AS (
    -- Sahiblik cədvəldən SONRA verilir: cədvəl silinsə ardıcıllıq da silinsin (leak olmasın).
    SELECT 5 AS sect, row_number() OVER (ORDER BY sn.nspname, s.relname) AS ord,
           'ALTER SEQUENCE ' || quote_ident(sn.nspname) || '.' || quote_ident(s.relname)
           || ' OWNED BY ' || quote_ident(tn.nspname) || '.' || quote_ident(t.relname)
           || '.' || quote_ident(a.attname) || ';' AS line
      FROM pg_class s
      JOIN pg_namespace sn ON sn.oid = s.relnamespace
      JOIN pg_depend d ON d.objid = s.oid AND d.classid = 'pg_class'::regclass AND d.deptype = 'a'
      JOIN pg_class t ON t.oid = d.refobjid
      JOIN pg_namespace tn ON tn.oid = t.relnamespace
      JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = d.refobjsubid
     WHERE s.relkind = 'S' AND sn.nspname IN ('kompasos','vendor')
),
constraints AS (
    -- PK / UNIQUE / FK / CHECK — hamısı `pg_get_constraintdef` ilə HƏRFİ-HƏRFİNƏ.
    -- `NOT VALID` FK-lar da olduğu kimi köçürülür.
    SELECT 6 AS sect,
           row_number() OVER (ORDER BY CASE con.contype WHEN 'p' THEN 1 WHEN 'u' THEN 2
                                                        WHEN 'c' THEN 3 ELSE 4 END,
                              n.nspname, c.relname, con.conname) AS ord,
           'DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid'
           || ' JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname=' || quote_literal(n.nspname)
           || ' AND cl.relname=' || quote_literal(c.relname) || ' AND co.conname=' || quote_literal(con.conname) || ') THEN'
           || ' ALTER TABLE ' || quote_ident(n.nspname) || '.' || quote_ident(c.relname)
           || ' ADD CONSTRAINT ' || quote_ident(con.conname) || ' ' || pg_get_constraintdef(con.oid) || ';'
           || ' END IF; END $mig$;' AS line
      FROM pg_constraint con
      JOIN pg_class c ON c.oid = con.conrelid
      JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE n.nspname IN ('kompasos','vendor') AND con.contype IN ('p','u','f','c')
),
indexes AS (
    -- Yalnız məhdudiyyətə BAĞLI OLMAYAN indekslər — PK/UNIQUE onsuz da yuxarıda yaradılır.
    SELECT 7 AS sect, row_number() OVER (ORDER BY i.schemaname, i.tablename, i.indexname) AS ord,
           replace(i.indexdef, 'CREATE INDEX ', 'CREATE INDEX IF NOT EXISTS ') || ';' AS line
      FROM pg_indexes i
      JOIN pg_class ic ON ic.relname = i.indexname
      JOIN pg_namespace ins ON ins.oid = ic.relnamespace AND ins.nspname = i.schemaname
     WHERE i.schemaname IN ('kompasos','vendor')
       AND NOT EXISTS (SELECT 1 FROM pg_constraint co WHERE co.conindid = ic.oid)
       AND i.indexdef LIKE 'CREATE INDEX %'
),
uniq_indexes AS (
    SELECT 7 AS sect, 100000 + row_number() OVER (ORDER BY i.schemaname, i.tablename, i.indexname) AS ord,
           replace(i.indexdef, 'CREATE UNIQUE INDEX ', 'CREATE UNIQUE INDEX IF NOT EXISTS ') || ';' AS line
      FROM pg_indexes i
      JOIN pg_class ic ON ic.relname = i.indexname
      JOIN pg_namespace ins ON ins.oid = ic.relnamespace AND ins.nspname = i.schemaname
     WHERE i.schemaname IN ('kompasos','vendor')
       AND NOT EXISTS (SELECT 1 FROM pg_constraint co WHERE co.conindid = ic.oid)
       AND i.indexdef LIKE 'CREATE UNIQUE INDEX %'
)
SELECT line FROM (
    SELECT sect, ord, line FROM exts
    UNION ALL SELECT sect, ord, line FROM roles
    UNION ALL SELECT sect, ord, line FROM schemas
    UNION ALL SELECT sect, ord, line FROM enums
    UNION ALL SELECT sect, ord, line FROM seqs
    UNION ALL SELECT sect, ord, line FROM tables
    UNION ALL SELECT sect, ord, line FROM seq_owned
    UNION ALL SELECT sect, ord, line FROM constraints
    UNION ALL SELECT sect, ord, line FROM indexes
    UNION ALL SELECT sect, ord, line FROM uniq_indexes
) x ORDER BY sect, ord;
