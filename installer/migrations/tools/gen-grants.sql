-- Tətbiq rolları + qrantlar. Canlı bazadakı ACL-lərdən HƏRFİ-HƏRFİNƏ törədilir.
\set QUIET on
\pset format unaligned
\pset tuples_only on
\pset footer off
SET search_path TO '';

WITH
app_roles(r) AS (
    -- Rolların ÖZÜ 1-ci bölmədə yaradılır; burada yalnız onlara verilən icazələr törədilir.
    VALUES ('kompasos_app'), ('kompasos_vendor')
),
schema_grants AS (
    SELECT 2 AS sect, row_number() OVER (ORDER BY n.nspname, a.grantee::regrole::text, a.privilege_type) AS ord,
           'GRANT ' || a.privilege_type || ' ON SCHEMA ' || quote_ident(n.nspname)
           || ' TO ' || quote_ident(a.grantee::regrole::text) || ';' AS line
      FROM pg_namespace n
      CROSS JOIN LATERAL aclexplode(n.nspacl) a
     WHERE n.nspname IN ('kompasos','vendor')
       AND a.grantee::regrole::text IN (SELECT r FROM app_roles)
),
rel_grants AS (
    -- Cədvəl / görünüş / ardıcıllıq — hamısı eyni ACL mexanizmi ilə.
    SELECT 3 AS sect,
           row_number() OVER (ORDER BY n.nspname, c.relname, a.grantee::regrole::text, a.privilege_type) AS ord,
           'GRANT ' || a.privilege_type || ' ON '
           || CASE WHEN c.relkind = 'S' THEN 'SEQUENCE ' ELSE 'TABLE ' END
           || quote_ident(n.nspname) || '.' || quote_ident(c.relname)
           || ' TO ' || quote_ident(a.grantee::regrole::text) || ';' AS line
      FROM pg_class c
      JOIN pg_namespace n ON n.oid = c.relnamespace
      CROSS JOIN LATERAL aclexplode(c.relacl) a
     WHERE n.nspname IN ('kompasos','vendor')
       AND c.relkind IN ('r','v','S')
       AND a.grantee::regrole::text IN (SELECT r FROM app_roles)
)
SELECT line FROM (
    SELECT sect, ord, line FROM schema_grants
    UNION ALL SELECT sect, ord, line FROM rel_grants
) x ORDER BY sect, ord;
