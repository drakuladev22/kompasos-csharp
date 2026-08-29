-- rls_setup.sql — Batch C RLS integration test schema + helper + policy quraşdırıcısı.
--
-- Bu SQL yalnız TEST məqsədli minimal `rls_test` schema-sını qaldırır. Real `kompasos`
-- schema-sına toxunmur — RLS test-lərin özəl seedi/policy-si production sxeması ilə
-- konflikt yaratmasın deyə ayrı namespace istifadə olunur. Real deployment SQL-i
-- `docs/DATABASE_RLS_SETUP.md`-də (Python installer və ya DBA tətbiq edir).
--
-- İdempotent: hər test session-ın başında yenidən icra edilə bilər.

CREATE SCHEMA IF NOT EXISTS rls_test;

-- Helper funksiyaları (real production ilə eyni imza — SPEC bölmə 5).
CREATE OR REPLACE FUNCTION rls_test.current_tenant_id() RETURNS uuid AS $$
BEGIN
  RETURN NULLIF(current_setting('app.tenant_id', true), '')::uuid;
EXCEPTION WHEN OTHERS THEN
  RETURN NULL;
END;
$$ LANGUAGE plpgsql STABLE;

CREATE OR REPLACE FUNCTION rls_test.current_is_master() RETURNS boolean AS $$
BEGIN
  RETURN current_setting('app.is_master', true) = 'true';
EXCEPTION WHEN OTHERS THEN
  RETURN false;
END;
$$ LANGUAGE plpgsql STABLE;

-- Test fixture cədvəli — fines-in miniaturu (yalnız tenant_id + id + amount).
-- Real `kompasos.fines` sxemasını təkrar etmir, RLS policy naxışını isbat edir.
DROP TABLE IF EXISTS rls_test.fines CASCADE;
CREATE TABLE rls_test.fines (
  id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  tenant_id uuid NOT NULL,
  amount numeric(10,2) NOT NULL,
  created_at timestamptz NOT NULL DEFAULT now()
);

-- RLS aktivləşdir + policy tətbiq et (SPEC-in tenant-scoped şablonu).
ALTER TABLE rls_test.fines ENABLE ROW LEVEL SECURITY;
-- FORCE: cədvəlin sahibi üçün də RLS-i tətbiq et — postgres/superuser default olaraq
-- policy-ni BYPASS edir, test-də service-role-nun eyni imtiyazına düşməmək üçün məcburidir.
ALTER TABLE rls_test.fines FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON rls_test.fines;
CREATE POLICY tenant_isolation ON rls_test.fines
  USING (tenant_id = rls_test.current_tenant_id() OR rls_test.current_is_master())
  WITH CHECK (tenant_id = rls_test.current_tenant_id() OR rls_test.current_is_master());
