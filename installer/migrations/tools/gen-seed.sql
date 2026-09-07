-- Sistem SEED sətirləri — yeni (boş) bazada quraşdırmanın işləməsi üçün MƏCBURİ.
\set QUIET on
\pset format unaligned
\pset tuples_only on
\pset footer off

WITH
pos AS (
    SELECT 1 AS sect, row_number() OVER (ORDER BY priority, code) AS ord,
           'INSERT INTO kompasos.positions (tenant_id, code, name_az, priority, is_system, is_camera_type, is_store_tier, description)'
           || ' VALUES (NULL, ' || quote_literal(code) || ', ' || quote_literal(name_az) || ', ' || priority
           || ', ' || is_system || ', ' || is_camera_type || ', ' || is_store_tier
           || ', ' || coalesce(quote_literal(description), 'NULL') || ')'
           || ' ON CONFLICT (code) WHERE tenant_id IS NULL DO NOTHING;' AS line
      FROM kompasos.positions WHERE tenant_id IS NULL
),
flags AS (
    SELECT 2 AS sect, row_number() OVER (ORDER BY category, code) AS ord,
           'INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role)'
           || ' VALUES (' || quote_literal(code) || ', ' || quote_literal(category) || ', ' || quote_literal(name_az)
           || ', ' || coalesce(quote_literal(description_az), 'NULL') || ', ' || hardlock_level
           || ', ' || is_anti_fraud || ', ' || is_camera_only || ', ' || is_system || ', ' || excludes_camera_role || ')'
           || ' ON CONFLICT (code) DO NOTHING;' AS line
      FROM kompasos.permission_flags
),
posperm AS (
    -- Rol → flag defoltları. `position_id` GUID-dir, ona görə koda görə axtarılır:
    -- yeni bazada sistem rollarının id-ləri BAŞQA olacaq.
    SELECT 3 AS sect, row_number() OVER (ORDER BY p.priority, p.code, pp.flag_code) AS ord,
           'INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)'
           || ' SELECT p.id, ' || quote_literal(pp.flag_code) || ', ' || pp.granted
           || ' FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = ' || quote_literal(p.code)
           || ' ON CONFLICT (position_id, flag_code) DO NOTHING;' AS line
      FROM kompasos.position_permissions pp
      JOIN kompasos.positions p ON p.id = pp.position_id
     WHERE p.tenant_id IS NULL
)
SELECT line FROM (
    SELECT sect, ord, line FROM pos
    UNION ALL SELECT sect, ord, line FROM flags
    UNION ALL SELECT sect, ord, line FROM posperm
) x ORDER BY sect, ord;
