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
--
--    NİYƏ `to_regclass` YOXLAMASI: `vendor` sxemi hər quraşdırmada olmaya bilər
--    (yalnız vendor iş stansiyasında qurulur). Sabit `TRUNCATE` siyahısı belə
--    bazada 42P01 verib BÜTÜN transaksiyanı geri qaytarırdı — yəni hesabların
--    heç biri silinmirdi. Yoxlama sükutlu ATLAMA deyil: tapılmayan cədvəl
--    aşağıda NOTICE ilə AÇIQ bildirilir.
DO $$
DECLARE
    t text;
    v_skipped text[] := '{}';
BEGIN
    FOREACH t IN ARRAY ARRAY[
        'vendor.master_actors',
        'vendor.master_auth_events',
        'vendor.break_glass_events'
    ] LOOP
        IF to_regclass(t) IS NULL THEN
            v_skipped := v_skipped || t;
        ELSE
            EXECUTE format('TRUNCATE TABLE %s RESTART IDENTITY CASCADE', t);
        END IF;
    END LOOP;

    IF array_length(v_skipped, 1) IS NOT NULL THEN
        RAISE NOTICE 'QEYD: bu vendor cədvəlləri bu bazada YOXDUR, ötürüldü: %',
            array_to_string(v_skipped, ', ');
    END IF;
END $$;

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
    -- BUG FIX: burada `kompasos.tenants` yazılmışdı — CANLI SXEMDƏ BELƏ CƏDVƏL YOXDUR
    -- (tenant lövbəri `kompasos.license_tenants`-dır; bax `SupabaseRootControlTenantDirectory`
    -- şərhindəki eyni `42P01` hadisəsi). Yoxlama bloku transaksiyanın İÇİNDƏ olduğu üçün
    -- istisna BÜTÜN reset-i geri qaytarırdı: skript "işləmirdi" və heç bir hesab silinmirdi.
    SELECT COUNT(*) INTO v_emp    FROM kompasos.employees;
    SELECT COUNT(*) INTO v_ten    FROM kompasos.license_tenants;
    SELECT COUNT(*) INTO v_stores FROM kompasos.stores;
    SELECT COUNT(*) INTO v_perms  FROM kompasos.permission_flags;

    IF v_emp > 0 THEN
        RAISE EXCEPTION 'employees hələ də dolu (% sətir) — reset uğursuz', v_emp;
    END IF;

    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'Reset nəticəsi:';
    RAISE NOTICE '  employees:        %  (SIFIR olmalı)   ✓', v_emp;
    RAISE NOTICE '  license_tenants:  %  (qorunur)', v_ten;
    RAISE NOTICE '  stores:           %  (qorunur)', v_stores;
    RAISE NOTICE '  permission_flags: %  (qorunur)', v_perms;
    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'İndi app-i açın — First-Run Wizard açılacaq.';
    RAISE NOTICE 'Step 1-də "Provision Tenant" CHECKBOX-INI SÖNDÜRÜN.';
END $$;

COMMIT;
