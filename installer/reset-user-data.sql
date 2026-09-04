-- ═══════════════════════════════════════════════════════════════════════════
-- KompasOS — reset-user-data.sql  (MINIMAL versiya)
-- ─────────────────────────────────────────────────────────────────────────────
-- Məqsəd: Yalnız USER hesablarını sil (employees + vendor master actors).
--         Tenants, stores, audit_logs, fines, attendance, permission catalog —
--         HAMISI SAXLANIR.
--
-- Necə işləyir:
--   • TRUNCATE ... CASCADE — employees-ə FK ilə bağlı sətirlər avtomatik silinir
--     (attendance_events.employee_id, fines.subject_employee_id, sessions və s.).
--     Bu tənzimlənməyib — user-a bağlı olmayan data qalır (tenants, stores,
--     permission_flags, positions, system_limits, catalog_items, campaigns).
--   • Wizard route resolver `count(ROOT+CEO)==0` yoxlayır (bax
--     `PostgresStartupRouteResolver.cs:17,104`) — employees boşalınca wizard
--     avtomatik açılır.
--
-- Wizard-da nə etmək:
--   ⚠️ Step 1-də "Provision Tenant" CHECKBOX-INI SÖNDÜRÜN — çünki tenant artıq
--   var, wizard yenidən yaratmağa çalışsa unique-key konflikti verər.
--
-- Necə icra etmək:
--   Supabase Dashboard → SQL Editor → yapışdır → Run
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;
SET LOCAL row_security = off;

-- 1) Vendor tərəfli operator hesabları ("root/developer qarışıq")
TRUNCATE TABLE
    vendor.master_actors,
    vendor.master_auth_events,
    vendor.break_glass_events
RESTART IDENTITY CASCADE;

-- 2) Tenant tərəfli işçi hesabları
--    CASCADE avtomat: user_permission_overrides, sessions, dashboard_layouts,
--    attendance_events, audit_logs.actor_id (əgər FK CASCADE-dırsa),
--    face_embeddings, points_entries, fines.subject_employee_id, və s.
--    → hamısı silinir. Amma TENANTS, STORES, POSITIONS, PERMISSION_FLAGS,
--      SYSTEM_LIMITS və digər metadata TOXUNULMUR.
TRUNCATE TABLE kompasos.employees RESTART IDENTITY CASCADE;

-- Yoxlama
DO $$
DECLARE
    v_emp bigint;
    v_ten bigint;
    v_stores bigint;
    v_perms bigint;
BEGIN
    SELECT COUNT(*) INTO v_emp    FROM kompasos.employees;
    SELECT COUNT(*) INTO v_ten    FROM kompasos.tenants;
    SELECT COUNT(*) INTO v_stores FROM kompasos.stores;
    SELECT COUNT(*) INTO v_perms  FROM kompasos.permission_flags;

    IF v_emp > 0 THEN
        RAISE EXCEPTION 'employees hələ də dolu (% sətir) — reset uğursuz', v_emp;
    END IF;

    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'Reset nəticəsi:';
    RAISE NOTICE '  employees:        %  (SIFIR olmalı)   ✓', v_emp;
    RAISE NOTICE '  tenants:          %  (qorunur)', v_ten;
    RAISE NOTICE '  stores:           %  (qorunur)', v_stores;
    RAISE NOTICE '  permission_flags: %  (qorunur)', v_perms;
    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'İndi app-i açın — First-Run Wizard açılacaq.';
    RAISE NOTICE 'Step 1-də "Provision Tenant" CHECKBOX-INI SÖNDÜRÜN.';
END $$;

COMMIT;
