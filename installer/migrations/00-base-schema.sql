-- UTF-8. psql on Windows defaults client_encoding to the console codepage
-- (WIN1252) and then fails mid-file on the first non-convertible byte. This must be
-- the FIRST statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — BAZA SXEMİ (kompasos + vendor)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NİYƏ BU FAYL VAR
--  ────────────────
--  Bu fayla qədər məhsulun ƏSAS sxemi heç bir artefaktda mövcud deyildi. Repoda
--  yalnız ƏLAVƏ miqrasiyalar (000–004) var idi və onlar cəmi 6 köməkçi cədvəl
--  yaradırdı; `employees`, `positions`, `stores`, `system_limits`, `audit_logs`,
--  `license_tenants` və qalan ~100 cədvəl üçün isə HEÇ BİR `CREATE TABLE`
--  yazılmamışdı. CLAUDE.md §7 bunu «DB-ni Python quraşdırıcısı idarə edir» deyə
--  izah edirdi, lakin həmin Python layihəsi bu repoda yoxdur.
--
--  PRAKTİKİ NƏTİCƏSİ: Setup.exe alan müştərinin boş Supabase layihəsində proqram
--  qurula BİLMİRDİ. First-Run sihirbazı 4-cü addımda «DB seed tam deyil» deyib
--  dayanırdı, `--provision-tenant` isə «`positions`-da CEO kodu tapılmadı» ilə
--  düşürdü. Yəni hər yeni satış üçün bazanı ƏL İLƏ qurmaq lazım idi.
--
--  NECƏ YARANIB
--  ────────────
--  Fayl CANLI dev bazasının `pg_catalog` məlumatından generasiya olunub
--  (`pg_get_constraintdef` / `pg_get_indexdef` / `pg_get_functiondef` /
--  `pg_get_triggerdef` / `pg_policies`). `pg_dump` İŞLƏDİLMƏYİB, çünki o, bütün
--  cədvəllərə `LOCK TABLE` tələb edir və tətbiq rolunda həmin icazə yoxdur.
--
--  İDEMPOTENTDİR
--  ─────────────
--  Hər obyekt `IF NOT EXISTS` və ya `DO $mig$ … END $mig$` mühafizəsi ilə yaradılır;
--  triggerlər və siyasətlər üçün isə `DROP … IF EXISTS` + `CREATE` cütlüyü işlədilir
--  (PostgreSQL-də `CREATE TRIGGER IF NOT EXISTS` YOXDUR). Faylı MÖVCUD bazada təkrar
--  icra etmək təhlükəsizdir: heç bir sətir silinmir, heç bir sütun dəyişmir.
--
--  SIRA
--  ────
--  Ad qəsdən `00-` ilə başlayır: `SqlMigrationRunner` faylları `StringComparer.Ordinal`
--  ilə sıralayır və orada '-' (45) < '0' (48), yəni `00-` faylı `000-rls-helpers.sql`-dan
--  ƏVVƏL gəlir. Cədvəllər RLS köməkçi funksiyalarından əvvəl yaranmalıdır.
--
--  BU FAYLDA NƏ YOXDUR
--  ───────────────────
--  • İSTİFADƏÇİ MƏLUMATI (işçilər, cərimələr, davamiyyət) — yalnız sxem + sistem seed-i.
--  • PAROLLAR — `kompasos_app` rolu paroLSUZ yaradılır. Quraşdıran operator
--    `ALTER ROLE kompasos_app WITH PASSWORD '…'` icra etməlidir; sirr fayla yazılmır.
--  • `system_limits` sətirləri — defoltlar koddadır (`DefaultLimits`), sətir yaradılmır.
-- ═══════════════════════════════════════════════════════════════════════════

-- Funksiya gövdələri cədvəllərə istinad edə bilər; yaradılış sırasından asılılığı
-- aradan qaldırır.
SET check_function_bodies = off;



-- ───── 1. SXEMLƏR, TİPLƏR, CƏDVƏLLƏR, MƏHDUDİYYƏTLƏR, İNDEKSLƏR ─────

CREATE EXTENSION IF NOT EXISTS citext WITH SCHEMA public;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kompasos_app') THEN EXECUTE 'CREATE ROLE ' || quote_ident('kompasos_app') || ' LOGIN NOINHERIT'; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kompasos_vendor') THEN EXECUTE 'CREATE ROLE ' || quote_ident('kompasos_vendor') || ' LOGIN NOINHERIT'; END IF; END $mig$;
CREATE SCHEMA IF NOT EXISTS vendor;
CREATE SCHEMA IF NOT EXISTS kompasos;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='appeal_status') THEN CREATE TYPE kompasos.appeal_status AS ENUM ('PENDING', 'APPROVED', 'REJECTED', 'EXPIRED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='check_in_status') THEN CREATE TYPE kompasos.check_in_status AS ENUM ('NOT_STARTED', 'PENDING_VERIFICATION', 'VERIFIED', 'REJECTED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='drive_connection_status') THEN CREATE TYPE kompasos.drive_connection_status AS ENUM ('ACTIVE', 'ARCHIVED', 'QUOTA_EXCEEDED', 'REVOKED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='erp_server_status') THEN CREATE TYPE kompasos.erp_server_status AS ENUM ('ACTIVE', 'INACTIVE', 'ERROR'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='fine_source') THEN CREATE TYPE kompasos.fine_source AS ENUM ('AUTO_DELAY', 'MANUAL_CAMERA'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='fine_status') THEN CREATE TYPE kompasos.fine_status AS ENUM ('PENDING_REVIEW', 'PUBLISHED', 'REVERSED', 'REDUCED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='leave_status') THEN CREATE TYPE kompasos.leave_status AS ENUM ('OUTSIDE', 'PENDING_RETURN_VERIFICATION', 'VERIFIED', 'TIMEOUT_ESCALATED', 'CANCELLED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='license_status') THEN CREATE TYPE kompasos.license_status AS ENUM ('AKTIV', 'ODENIS_GOZLENILIR', 'DEAKTIV'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='match_confidence') THEN CREATE TYPE kompasos.match_confidence AS ENUM ('EXACT_MATCH', 'LOW_CONFIDENCE_MATCH', 'MANUAL_MATCH', 'UNASSIGNED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='override_status') THEN CREATE TYPE kompasos.override_status AS ENUM ('AUTO_APPROVED', 'PENDING_DUAL_CONTROL', 'APPROVED', 'REJECTED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='permission_effect') THEN CREATE TYPE kompasos.permission_effect AS ENUM ('GRANT', 'DENY'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='plugin_status') THEN CREATE TYPE kompasos.plugin_status AS ENUM ('PENDING_APPROVAL', 'APPROVED', 'REJECTED', 'DISABLED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='points_entry_status') THEN CREATE TYPE kompasos.points_entry_status AS ENUM ('ACTIVE', 'REVERSED', 'CORRECTED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='redemption_status') THEN CREATE TYPE kompasos.redemption_status AS ENUM ('REQUESTED', 'APPROVED', 'REJECTED', 'FULFILLED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='saga_status') THEN CREATE TYPE kompasos.saga_status AS ENUM ('PENDING', 'RUNNING', 'COMPLETED', 'COMPENSATING', 'COMPENSATED', 'PENDING_RECONCILIATION', 'FAILED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='shift_swap_status') THEN CREATE TYPE kompasos.shift_swap_status AS ENUM ('PENDING_APPROVAL', 'APPROVED', 'REJECTED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='support_channel') THEN CREATE TYPE kompasos.support_channel AS ENUM ('INTERNAL', 'TECHNICAL'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='sync_status') THEN CREATE TYPE kompasos.sync_status AS ENUM ('PENDING', 'SYNCED', 'CONFLICT'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='task_status') THEN CREATE TYPE kompasos.task_status AS ENUM ('OPEN', 'EVIDENCE_SUBMITTED', 'APPROVED', 'REJECTED', 'OVERDUE', 'CANCELLED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='theme_preference') THEN CREATE TYPE kompasos.theme_preference AS ENUM ('LIGHT', 'DARK', 'SYSTEM'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='kompasos' AND ty.typname='ticket_status') THEN CREATE TYPE kompasos.ticket_status AS ENUM ('OPEN', 'IN_PROGRESS', 'WAITING_CUSTOMER', 'CLOSED', 'RESOLVED'); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_type ty JOIN pg_namespace ns ON ns.oid=ty.typnamespace WHERE ns.nspname='public' AND ty.typname='employee_transfer_status') THEN CREATE TYPE public.employee_transfer_status AS ENUM ('PENDING_APPROVAL', 'APPROVED', 'REJECTED'); END IF; END $mig$;
CREATE SEQUENCE IF NOT EXISTS kompasos.audit_logs_id_seq AS bigint INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START WITH 1 CACHE 1 NO CYCLE;
CREATE SEQUENCE IF NOT EXISTS kompasos.scheduled_job_runs_id_seq AS bigint INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START WITH 1 CACHE 1 NO CYCLE;
CREATE SEQUENCE IF NOT EXISTS kompasos.security_events_id_seq AS bigint INCREMENT BY 1 MINVALUE 1 MAXVALUE 9223372036854775807 START WITH 1 CACHE 1 NO CYCLE;
CREATE SEQUENCE IF NOT EXISTS kompasos.support_message_ref_seq AS bigint INCREMENT BY 1 MINVALUE 1000 MAXVALUE 9223372036854775807 START WITH 1000 CACHE 1 NO CYCLE;
CREATE TABLE IF NOT EXISTS kompasos.announcement_targets (
    tenant_id uuid NOT NULL,
    announcement_id uuid NOT NULL,
    store_id uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.announcements (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    created_by uuid NOT NULL,
    title_az text NOT NULL,
    message text NOT NULL,
    scope text NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    deactivated_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.annual_leave_balances (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    year smallint NOT NULL,
    entitled_days numeric(5,2) DEFAULT 0 NOT NULL,
    used_days numeric(5,2) DEFAULT 0 NOT NULL,
    carried_over_days numeric(5,2) DEFAULT 0 NOT NULL,
    updated_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.annual_leave_requests (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    start_date date NOT NULL,
    end_date date NOT NULL,
    status text DEFAULT 'PENDING_APPROVAL'::text NOT NULL,
    deducted_days numeric(5,2),
    approved_by uuid,
    decided_at timestamp with time zone,
    decision_note text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.app_scheduled_job_runs (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    job_key text NOT NULL,
    scheduled_for timestamp with time zone NOT NULL,
    status text DEFAULT 'RUNNING'::text NOT NULL,
    leased_by text NOT NULL,
    leased_until timestamp with time zone NOT NULL,
    started_at timestamp with time zone NOT NULL,
    finished_at timestamp with time zone,
    attempts integer DEFAULT 1 NOT NULL,
    last_error text,
    result_detail text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.app_version_tenant_targets (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    target_version_id uuid NOT NULL,
    reason text NOT NULL,
    set_by uuid,
    set_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.app_versions (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    version_number text NOT NULL,
    channel text DEFAULT 'STABLE'::text NOT NULL,
    storage_path text NOT NULL,
    sha256_hash text NOT NULL,
    size_bytes bigint,
    mandatory_below text,
    release_notes text DEFAULT ''::text NOT NULL,
    published_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    release_date date DEFAULT CURRENT_DATE NOT NULL,
    is_mandatory boolean DEFAULT false NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.attendance_records (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    store_id uuid NOT NULL,
    work_date date NOT NULL,
    check_in_status kompasos.check_in_status DEFAULT 'NOT_STARTED'::kompasos.check_in_status NOT NULL,
    requested_at timestamp with time zone,
    verified_at timestamp with time zone,
    verified_by uuid,
    reject_reason text,
    rejected_at timestamp with time zone,
    is_late boolean DEFAULT false NOT NULL,
    late_minutes integer DEFAULT 0 NOT NULL,
    is_unauthorized_absence boolean DEFAULT false NOT NULL,
    ntp_verified boolean DEFAULT false NOT NULL,
    escalated_at timestamp with time zone,
    escalation_resolved_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL,
    time_trust_level text DEFAULT 'SERVER_VERIFIED'::text NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.attrition_risk_scores (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    score numeric(5,2) NOT NULL,
    factors_json jsonb NOT NULL,
    score_date date DEFAULT CURRENT_DATE NOT NULL,
    calculated_at timestamp with time zone DEFAULT now() NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.audit_logs (
    id bigint DEFAULT nextval('kompasos.audit_logs_id_seq'::regclass) NOT NULL,
    tenant_id uuid,
    occurred_at timestamp with time zone DEFAULT now() NOT NULL,
    actor_id uuid,
    actor_role text,
    action text NOT NULL,
    entity_type text NOT NULL,
    entity_id uuid,
    before_state jsonb,
    after_state jsonb,
    reason text,
    correlation_id uuid,
    ip_address inet,
    machine_name text,
    app_version text,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.auth_sessions (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    user_id uuid NOT NULL,
    token_hash text NOT NULL,
    context text NOT NULL,
    issued_at timestamp with time zone DEFAULT now() NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    last_seen_at timestamp with time zone DEFAULT now() NOT NULL,
    absolute_expiry timestamp with time zone NOT NULL,
    revoked_at timestamp with time zone,
    revoked_by uuid,
    revocation_reason text,
    machine_name text,
    ip_address inet
);
CREATE TABLE IF NOT EXISTS kompasos.backup_records (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    backup_type text NOT NULL,
    storage_ref text NOT NULL,
    size_bytes bigint,
    checksum text NOT NULL,
    retention_until date NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    restored_at timestamp with time zone,
    restored_by uuid
);
CREATE TABLE IF NOT EXISTS kompasos.break_glass_grants (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    requested_by uuid NOT NULL,
    approved_by uuid,
    reason text NOT NULL,
    status text DEFAULT 'PENDING_APPROVAL'::text NOT NULL,
    requested_at timestamp with time zone DEFAULT now() NOT NULL,
    approval_expires_at timestamp with time zone NOT NULL,
    approved_at timestamp with time zone,
    expires_at timestamp with time zone,
    revoked_at timestamp with time zone,
    revoked_by uuid,
    vendor_synced_at timestamp with time zone
);
CREATE TABLE IF NOT EXISTS kompasos.break_glass_trustees (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    designated_by uuid NOT NULL,
    designated_at timestamp with time zone DEFAULT now() NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    revoked_by uuid,
    revoked_at timestamp with time zone
);
CREATE TABLE IF NOT EXISTS kompasos.bulk_import_log (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    import_type text NOT NULL,
    performed_by uuid NOT NULL,
    file_ref text,
    row_count integer DEFAULT 0 NOT NULL,
    success_count integer DEFAULT 0 NOT NULL,
    error_count integer DEFAULT 0 NOT NULL,
    error_summary text,
    performed_at timestamp with time zone DEFAULT now() NOT NULL,
    finished_at timestamp with time zone
);
CREATE TABLE IF NOT EXISTS kompasos.camera_operator_store_assignment (
    operator_id uuid NOT NULL,
    store_id uuid NOT NULL,
    assigned_by uuid NOT NULL,
    assigned_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.campaign_periods (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    name text NOT NULL,
    start_date date NOT NULL,
    end_date date NOT NULL,
    created_by uuid NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.checklist_item_templates (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    owner_type text NOT NULL,
    owner_key text NOT NULL,
    position_no smallint NOT NULL,
    item_text text NOT NULL,
    is_blocking boolean DEFAULT false NOT NULL,
    photo_required boolean DEFAULT false NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    category text
);
CREATE TABLE IF NOT EXISTS kompasos.crash_reports (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    anonymous_tenant_ref text NOT NULL,
    app_version text NOT NULL,
    exception_type text NOT NULL,
    stack_trace text NOT NULL,
    fingerprint text NOT NULL,
    os_version text,
    occurred_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.daily_attendance_sheet_lines (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    sheet_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    auto_status text NOT NULL,
    planned_off boolean DEFAULT false NOT NULL,
    has_mismatch boolean DEFAULT false NOT NULL,
    manager_note text
);
CREATE TABLE IF NOT EXISTS kompasos.daily_attendance_sheets (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    store_id uuid NOT NULL,
    sheet_date date NOT NULL,
    is_confirmed boolean DEFAULT false NOT NULL,
    confirmed_by uuid,
    confirmed_at timestamp with time zone,
    manager_note text,
    mismatch_count smallint DEFAULT 0 NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.daily_break_usage (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    usage_date date NOT NULL,
    break_type text NOT NULL,
    count_used integer DEFAULT 0 NOT NULL,
    last_used_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.db_migration_events (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    initiated_by uuid NOT NULL,
    source_target text NOT NULL,
    destination_target text NOT NULL,
    maintenance_window_start timestamp with time zone NOT NULL,
    maintenance_window_end timestamp with time zone,
    preflight_checksum text,
    postflight_checksum text,
    checksum_matched boolean,
    pending_buffer_flushed boolean DEFAULT false NOT NULL,
    rolled_back boolean DEFAULT false NOT NULL,
    rollback_reason text,
    status text DEFAULT 'IN_PROGRESS'::text NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.drive_connections (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    google_account_email text NOT NULL,
    oauth_refresh_token text NOT NULL,
    root_folder_id text,
    status kompasos.drive_connection_status DEFAULT 'ACTIVE'::kompasos.drive_connection_status NOT NULL,
    quota_used_bytes bigint,
    quota_total_bytes bigint,
    quota_checked_at timestamp with time zone,
    quota_warning_sent_at timestamp with time zone,
    connected_by uuid,
    connected_at timestamp with time zone DEFAULT now() NOT NULL,
    archived_at timestamp with time zone,
    last_error text,
    last_error_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.drive_folder_cache (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    drive_connection_id uuid NOT NULL,
    store_id uuid NOT NULL,
    year_month text NOT NULL,
    drive_folder_id text NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.employee_behavior_baseline (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    avg_checkin_minutes numeric(6,2) NOT NULL,
    stddev_minutes numeric(6,2) DEFAULT 0 NOT NULL,
    sample_size integer DEFAULT 0 NOT NULL,
    last_calculated_at timestamp with time zone DEFAULT now() NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.employee_documents (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    doc_type text NOT NULL,
    file_ref text,
    expiry_date date,
    is_blocking boolean DEFAULT false NOT NULL,
    uploaded_by uuid,
    doc_number text,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    deactivated_by uuid,
    deactivation_reason text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.employee_offboarding_checklist_items (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    checklist_id uuid NOT NULL,
    position_no smallint NOT NULL,
    category text NOT NULL,
    item_text text NOT NULL,
    passed boolean,
    notes text,
    is_blocking boolean DEFAULT false NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.employee_offboarding_checklists (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    status text DEFAULT 'IN_PROGRESS'::text NOT NULL,
    initiated_by uuid NOT NULL,
    completed_by uuid,
    completed_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.employee_transfer_requests (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    from_store_id uuid NOT NULL,
    to_store_id uuid NOT NULL,
    effective_date date,
    reason text NOT NULL,
    status public.employee_transfer_status DEFAULT 'PENDING_APPROVAL'::public.employee_transfer_status NOT NULL,
    requested_by uuid NOT NULL,
    decided_by uuid,
    decision_reason text,
    decided_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.employees (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    store_id uuid,
    position_id uuid NOT NULL,
    first_name text NOT NULL,
    last_name text NOT NULL,
    employee_code text,
    notification_email public.citext,
    password_hash text,
    must_change_password boolean DEFAULT false NOT NULL,
    password_changed_at timestamp with time zone,
    pin_hash text,
    pin_failed_attempts smallint DEFAULT 0 NOT NULL,
    pin_locked_until timestamp with time zone,
    pin_last_reset_by uuid,
    pin_last_reset_at timestamp with time zone,
    profile_photo_url text,
    hire_date date,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    one_c_seller_id text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL,
    pepper_version smallint DEFAULT 1 NOT NULL,
    username public.citext,
    date_of_birth date,
    face_embedding text,
    face_enrolled_at timestamp with time zone,
    face_mismatch_attempts smallint DEFAULT 0 NOT NULL,
    face_locked_until timestamp with time zone,
    scheduled_deactivation_date date,
    data_anonymized_at timestamp with time zone,
    referred_by_employee_id uuid
);
CREATE TABLE IF NOT EXISTS kompasos.erp_server_config_backups (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    server_id uuid NOT NULL,
    config_json_encrypted text NOT NULL,
    backed_up_by uuid,
    backed_up_at timestamp with time zone DEFAULT now() NOT NULL,
    was_verified boolean DEFAULT true NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.erp_servers (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    server_name text NOT NULL,
    host text NOT NULL,
    port integer NOT NULL,
    username text NOT NULL,
    password_encrypted text NOT NULL,
    status kompasos.erp_server_status DEFAULT 'INACTIVE'::kompasos.erp_server_status NOT NULL,
    last_successful_sync timestamp with time zone,
    last_error text,
    last_error_at timestamp with time zone,
    sync_interval_seconds integer DEFAULT 300 NOT NULL,
    created_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    infobase text DEFAULT ''::text NOT NULL,
    use_https boolean DEFAULT false NOT NULL,
    document_mapping_json jsonb,
    sync_cursor_at timestamp with time zone,
    sync_cursor_document_ids text[] DEFAULT '{}'::text[] NOT NULL,
    last_sync_started_at timestamp with time zone,
    consecutive_failures integer DEFAULT 0 NOT NULL,
    connector_type text DEFAULT 'HTTP'::text NOT NULL,
    connector_config_encrypted text
);
CREATE TABLE IF NOT EXISTS kompasos.exception_sources (
    code text NOT NULL,
    tenant_id uuid,
    name_az text NOT NULL,
    description_az text,
    default_severity text DEFAULT 'MEDIUM'::text NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.exceptions (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    source text NOT NULL,
    employee_id uuid NOT NULL,
    store_id uuid NOT NULL,
    detail text NOT NULL,
    context_json jsonb DEFAULT '{}'::jsonb NOT NULL,
    severity text DEFAULT 'MEDIUM'::text NOT NULL,
    status text DEFAULT 'OPEN'::text NOT NULL,
    dedupe_key text,
    reviewed_by uuid,
    reviewed_at timestamp with time zone,
    review_note text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.executive_digest_config (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    recipient_role text NOT NULL,
    frequency text NOT NULL,
    metrics_included text[] NOT NULL,
    last_sent_at timestamp with time zone,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    created_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.export_manual_corrections (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    export_type text NOT NULL,
    employee_id uuid NOT NULL,
    target_date date NOT NULL,
    field text NOT NULL,
    old_value text,
    new_value text,
    reason text NOT NULL,
    corrected_by uuid NOT NULL,
    corrected_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.face_control_exemptions (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    granted_by uuid NOT NULL,
    reason text NOT NULL,
    granted_at timestamp with time zone DEFAULT now() NOT NULL,
    expires_at timestamp with time zone NOT NULL,
    status text DEFAULT 'ACTIVE'::text NOT NULL,
    revoked_by uuid,
    revoked_at timestamp with time zone,
    revoke_reason text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.face_control_store_scope (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    store_id uuid NOT NULL,
    added_by uuid,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    deactivated_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.face_embedding_history (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    face_embedding text,
    enrolled_at timestamp with time zone NOT NULL,
    archived_at timestamp with time zone DEFAULT now() NOT NULL,
    status text DEFAULT 'REPLACED'::text NOT NULL,
    archived_by uuid,
    reason text,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.face_verification_log (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    store_id uuid,
    occurred_at timestamp with time zone DEFAULT now() NOT NULL,
    result text NOT NULL,
    trigger_context text NOT NULL,
    matched_other_employee_id uuid,
    lockout_triggered boolean DEFAULT false NOT NULL,
    confidence_score numeric(5,2),
    is_low_confidence boolean DEFAULT false NOT NULL,
    liveness_action text,
    duration_ms integer,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.feature_toggles (
    tenant_id uuid NOT NULL,
    module_key text NOT NULL,
    is_enabled boolean DEFAULT true NOT NULL,
    is_structural boolean DEFAULT false NOT NULL,
    description_az text,
    changed_by uuid,
    changed_at timestamp with time zone DEFAULT now() NOT NULL,
    disable_confirmation text
);
CREATE TABLE IF NOT EXISTS kompasos.field_report_categories (
    code text NOT NULL,
    report_type text NOT NULL,
    tenant_id uuid,
    name_az text NOT NULL,
    description_az text,
    route_to_role text,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.field_report_checklist_items (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    report_id uuid NOT NULL,
    position_no smallint NOT NULL,
    item_text text NOT NULL,
    passed boolean,
    is_blocking boolean DEFAULT false NOT NULL,
    photo_required boolean DEFAULT false NOT NULL,
    photo_ref text,
    note text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.field_report_types (
    code text NOT NULL,
    tenant_id uuid,
    name_az text NOT NULL,
    description_az text,
    requires_checklist boolean DEFAULT false NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    once_per_day boolean DEFAULT false NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.field_reports (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    type text NOT NULL,
    category text NOT NULL,
    store_id uuid NOT NULL,
    reported_by uuid NOT NULL,
    detail text NOT NULL,
    photo_refs text[] DEFAULT '{}'::text[] NOT NULL,
    status text DEFAULT 'SUBMITTED'::text NOT NULL,
    resolved_by uuid,
    resolved_at timestamp with time zone,
    resolution_note text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.fine_appeals (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    fine_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    reason text NOT NULL,
    status kompasos.appeal_status DEFAULT 'PENDING'::kompasos.appeal_status NOT NULL,
    decided_by uuid,
    decision_note text,
    decided_at timestamp with time zone,
    new_amount numeric(10,2),
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL,
    document_ref text
);
CREATE TABLE IF NOT EXISTS kompasos.fine_types (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    name_az text NOT NULL,
    standard_amount numeric(10,2) NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    created_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.fines (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    store_id uuid NOT NULL,
    source kompasos.fine_source NOT NULL,
    fine_type_id uuid,
    leave_request_id uuid,
    amount numeric(10,2) NOT NULL,
    fine_date date DEFAULT CURRENT_DATE NOT NULL,
    issued_by uuid,
    photo_evidence_url text,
    status kompasos.fine_status DEFAULT 'PENDING_REVIEW'::kompasos.fine_status NOT NULL,
    reversed_by uuid,
    reversed_at timestamp with time zone,
    reversal_reason text,
    appeal_window_closes_at timestamp with time zone,
    exported_period text,
    exported_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL,
    evidence_drive_file_id text,
    evidence_drive_connection_id uuid,
    evidence_upload_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL,
    published_at timestamp with time zone,
    reviewed_by uuid,
    review_decision_reason text,
    review_batch_id uuid,
    idempotency_key uuid
);
CREATE TABLE IF NOT EXISTS kompasos.leave_requests (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    store_id uuid NOT NULL,
    leave_type_id uuid,
    requested_time timestamp with time zone NOT NULL,
    requested_ntp_verified boolean DEFAULT false NOT NULL,
    return_claimed_time timestamp with time zone,
    actual_return_time timestamp with time zone,
    verified_at timestamp with time zone,
    verified_by uuid,
    status kompasos.leave_status DEFAULT 'OUTSIDE'::kompasos.leave_status NOT NULL,
    requested_minutes integer DEFAULT 0 NOT NULL,
    delay_minutes integer DEFAULT 0 NOT NULL,
    total_minutes integer DEFAULT 0 NOT NULL,
    was_manual_override boolean DEFAULT false NOT NULL,
    escalated_at timestamp with time zone,
    escalation_resolved_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.leave_types (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    name_az text NOT NULL,
    default_duration_minutes integer NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    created_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    break_kind text
);
CREATE TABLE IF NOT EXISTS kompasos.license_audit_log (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    action text NOT NULL,
    old_expires_at timestamp with time zone,
    new_expires_at timestamp with time zone,
    note text,
    performed_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.license_tenants (
    tenant_id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_name text NOT NULL,
    license_key_hash text NOT NULL,
    install_date timestamp with time zone DEFAULT now() NOT NULL,
    last_payment_date date,
    next_payment_date date,
    status kompasos.license_status DEFAULT 'ODENIS_GOZLENILIR'::kompasos.license_status NOT NULL,
    grace_period_days smallint DEFAULT 7 NOT NULL,
    offline_grace_days smallint DEFAULT 14 NOT NULL,
    last_check_in_at timestamp with time zone,
    company_contact_email text NOT NULL,
    company_contact_phone text,
    deactivation_reason text,
    deactivated_at timestamp with time zone,
    app_version text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    expires_at timestamp with time zone,
    forced_update_version text,
    service_tier text DEFAULT 'ESAS'::text NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.manual_time_overrides (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    leave_request_id uuid,
    attendance_record_id uuid,
    operator_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    system_time timestamp with time zone NOT NULL,
    overridden_time timestamp with time zone NOT NULL,
    delta_minutes integer NOT NULL,
    reason text NOT NULL,
    status kompasos.override_status DEFAULT 'AUTO_APPROVED'::kompasos.override_status NOT NULL,
    approved_by uuid,
    approved_at timestamp with time zone,
    rejection_reason text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.monthly_fine_review_batches (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    reviewed_by uuid NOT NULL,
    review_month text NOT NULL,
    pushed_at timestamp with time zone DEFAULT now() NOT NULL,
    total_kept_count integer DEFAULT 0 NOT NULL,
    total_reversed_count integer DEFAULT 0 NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.notifications (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    recipient_id uuid,
    category text NOT NULL,
    title_az text NOT NULL,
    body_az text NOT NULL,
    is_critical boolean DEFAULT false NOT NULL,
    email_sent boolean DEFAULT false NOT NULL,
    email_sent_at timestamp with time zone,
    read_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    email_attempts smallint DEFAULT 0 NOT NULL,
    email_error text,
    email_next_attempt_at timestamp with time zone
);
CREATE TABLE IF NOT EXISTS kompasos.open_shift_postings (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    store_id uuid NOT NULL,
    shift_date date NOT NULL,
    work_mode_id uuid NOT NULL,
    status text DEFAULT 'OPEN'::text NOT NULL,
    posted_by uuid,
    claimed_by uuid,
    claimed_at timestamp with time zone,
    cancelled_by uuid,
    cancelled_at timestamp with time zone,
    cancel_reason text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.overtime_log (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    work_date date NOT NULL,
    norm_hours numeric(5,2) NOT NULL,
    actual_hours numeric(5,2) NOT NULL,
    hours_over_norm numeric(5,2) NOT NULL,
    source text DEFAULT 'AUTO_ATTENDANCE'::text NOT NULL,
    recorded_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.performance_reviews (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    reviewer_id uuid NOT NULL,
    period text NOT NULL,
    ratings_json jsonb DEFAULT '{}'::jsonb NOT NULL,
    overall_score numeric(5,2),
    notes text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.permission_flags (
    code text NOT NULL,
    category text NOT NULL,
    name_az text NOT NULL,
    description_az text,
    hardlock_level smallint DEFAULT 0 NOT NULL,
    is_anti_fraud boolean DEFAULT false NOT NULL,
    is_camera_only boolean DEFAULT false NOT NULL,
    is_system boolean DEFAULT true NOT NULL,
    created_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    excludes_camera_role boolean DEFAULT false NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.plugins (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    name text NOT NULL,
    version text NOT NULL,
    publisher text,
    signature text NOT NULL,
    signature_verified boolean DEFAULT false NOT NULL,
    status kompasos.plugin_status DEFAULT 'PENDING_APPROVAL'::kompasos.plugin_status NOT NULL,
    approved_by uuid,
    approved_at timestamp with time zone,
    manifest jsonb DEFAULT '{}'::jsonb NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    package_path text DEFAULT ''::text NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.points_appeals (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    ledger_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    reason text NOT NULL,
    status kompasos.appeal_status DEFAULT 'PENDING'::kompasos.appeal_status NOT NULL,
    window_closes_at timestamp with time zone NOT NULL,
    decided_by uuid,
    decision_note text,
    decided_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.points_ledger (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    delta_points integer NOT NULL,
    reason text NOT NULL,
    source_transaction_id uuid,
    period_start date NOT NULL,
    status kompasos.points_entry_status DEFAULT 'ACTIVE'::kompasos.points_entry_status NOT NULL,
    corrected_by uuid,
    corrected_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.pos_permission_thresholds (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    max_discount_pct numeric(5,2) DEFAULT 0 NOT NULL,
    can_void boolean DEFAULT false NOT NULL,
    can_refund boolean DEFAULT false NOT NULL,
    note text,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    deactivated_by uuid,
    updated_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.position_permissions (
    position_id uuid NOT NULL,
    flag_code text NOT NULL,
    granted boolean DEFAULT true NOT NULL,
    granted_by uuid,
    granted_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.positions (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid,
    code text NOT NULL,
    name_az text NOT NULL,
    priority smallint NOT NULL,
    is_system boolean DEFAULT false NOT NULL,
    is_camera_type boolean DEFAULT false NOT NULL,
    description text,
    is_active boolean DEFAULT true NOT NULL,
    created_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    is_store_tier boolean DEFAULT false NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.registered_devices (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    hardware_fingerprint text NOT NULL,
    short_code text NOT NULL,
    machine_name text DEFAULT ''::text NOT NULL,
    device_name text DEFAULT ''::text NOT NULL,
    store_id uuid,
    device_type text DEFAULT 'ADMIN_PC'::text NOT NULL,
    status text DEFAULT 'PENDING_APPROVAL'::text NOT NULL,
    block_reason text DEFAULT ''::text NOT NULL,
    registered_at timestamp with time zone DEFAULT now() NOT NULL,
    approved_by uuid,
    approved_at timestamp with time zone,
    last_seen_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    pending_fingerprint text
);
CREATE TABLE IF NOT EXISTS kompasos.reward_redemptions (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    reward_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    points_spent integer NOT NULL,
    approved_by uuid,
    approved_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    status kompasos.redemption_status DEFAULT 'REQUESTED'::kompasos.redemption_status NOT NULL,
    decision_note text,
    fulfilled_at timestamp with time zone,
    reward_name_snapshot text
);
CREATE TABLE IF NOT EXISTS kompasos.rewards (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    name_az text NOT NULL,
    cost_points integer NOT NULL,
    stock integer,
    is_active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.saga_instances (
    saga_id uuid NOT NULL,
    tenant_id uuid,
    saga_name text NOT NULL,
    status kompasos.saga_status NOT NULL,
    compensation_outcome text,
    failed_step text,
    error_message text,
    correlation_id uuid,
    step_log jsonb DEFAULT '[]'::jsonb NOT NULL,
    started_at timestamp with time zone NOT NULL,
    finished_at timestamp with time zone,
    reconciled_by uuid,
    reconciled_at timestamp with time zone,
    reconciliation_note text
);
CREATE TABLE IF NOT EXISTS kompasos.sales_transactions (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    server_id uuid NOT NULL,
    one_c_seller_id text NOT NULL,
    one_c_store_code text NOT NULL,
    one_c_document_id text NOT NULL,
    employee_id uuid,
    store_id uuid,
    gross_amount numeric(14,2) NOT NULL,
    transaction_date date NOT NULL,
    confidence kompasos.match_confidence DEFAULT 'UNASSIGNED'::kompasos.match_confidence NOT NULL,
    matched_by uuid,
    matched_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL,
    match_reason text,
    one_c_seller_name text
);
CREATE TABLE IF NOT EXISTS kompasos.scheduled_job_runs (
    id bigint DEFAULT nextval('kompasos.scheduled_job_runs_id_seq'::regclass) NOT NULL,
    job_name text NOT NULL,
    started_at timestamp with time zone DEFAULT now() NOT NULL,
    finished_at timestamp with time zone,
    affected_rows integer,
    succeeded boolean,
    error_message text
);
CREATE TABLE IF NOT EXISTS kompasos.schema_migrations (
    filename text NOT NULL,
    checksum text NOT NULL,
    applied_at timestamp with time zone DEFAULT now() NOT NULL,
    applied_by text DEFAULT CURRENT_USER NOT NULL,
    duration_ms integer
);
CREATE TABLE IF NOT EXISTS kompasos.security_events (
    id bigint DEFAULT nextval('kompasos.security_events_id_seq'::regclass) NOT NULL,
    tenant_id uuid,
    occurred_at timestamp with time zone DEFAULT now() NOT NULL,
    event_type text NOT NULL,
    employee_id uuid,
    username_attempt public.citext,
    ip_address inet,
    machine_name text,
    details jsonb
);
CREATE TABLE IF NOT EXISTS kompasos.shift_assignments (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    shift_date date NOT NULL,
    work_mode_id uuid,
    is_off_day boolean DEFAULT false NOT NULL,
    assigned_by uuid,
    source text DEFAULT 'ADMIN_MATRIX'::text NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.shift_handoff_notes (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    store_id uuid NOT NULL,
    author_employee_id uuid NOT NULL,
    note text NOT NULL,
    work_date date NOT NULL,
    acknowledged_by uuid,
    acknowledged_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.shift_swap_requests (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    target_date date NOT NULL,
    requested_mode_id uuid,
    reason text NOT NULL,
    status kompasos.shift_swap_status DEFAULT 'PENDING_APPROVAL'::kompasos.shift_swap_status NOT NULL,
    manager_note text,
    manager_id uuid,
    decided_by uuid,
    decision_reason text,
    decided_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.staffing_pattern_suggestions (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    store_id uuid NOT NULL,
    weekday smallint NOT NULL,
    avg_historical_headcount numeric(5,2) NOT NULL,
    based_on_weeks smallint NOT NULL,
    calculated_at timestamp with time zone DEFAULT now() NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    campaign_adjusted_headcount numeric(5,2)
);
CREATE TABLE IF NOT EXISTS kompasos.store_face_throttle (
    tenant_id uuid NOT NULL,
    machine_key text NOT NULL,
    store_id uuid NOT NULL,
    failed_count integer DEFAULT 0 NOT NULL,
    window_started_at timestamp with time zone,
    locked_until timestamp with time zone,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.store_pin_throttle (
    tenant_id uuid NOT NULL,
    machine_key text NOT NULL,
    store_id uuid NOT NULL,
    failed_count integer DEFAULT 0 NOT NULL,
    window_started_at timestamp with time zone,
    locked_until timestamp with time zone,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.store_server_mapping (
    store_id uuid NOT NULL,
    server_id uuid NOT NULL,
    one_c_store_code text NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.store_templates (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    name text NOT NULL,
    based_on_store_id uuid,
    config_snapshot jsonb NOT NULL,
    created_by uuid,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.stores (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    code text NOT NULL,
    name text NOT NULL,
    brand text NOT NULL,
    address text,
    timezone text DEFAULT 'Asia/Baku'::text NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    technical_contact_employee_id uuid
);
CREATE TABLE IF NOT EXISTS kompasos.support_chat_throttle (
    tenant_id uuid NOT NULL,
    employee_id uuid NOT NULL,
    message_count integer DEFAULT 0 NOT NULL,
    window_started_at timestamp with time zone,
    locked_until timestamp with time zone,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.support_messages (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    ticket_id uuid NOT NULL,
    sender_id uuid,
    is_from_developer boolean DEFAULT false NOT NULL,
    body text NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    telegram_ref text,
    telegram_message_id bigint,
    telegram_sent_at timestamp with time zone,
    from_telegram boolean DEFAULT false NOT NULL,
    attachment_ref text,
    attachment_name text
);
CREATE TABLE IF NOT EXISTS kompasos.support_tickets (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    opened_by uuid NOT NULL,
    subject text NOT NULL,
    status kompasos.ticket_status DEFAULT 'OPEN'::kompasos.ticket_status NOT NULL,
    first_response_at timestamp with time zone,
    closed_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    customer_last_read_at timestamp with time zone,
    channel kompasos.support_channel DEFAULT 'TECHNICAL'::kompasos.support_channel NOT NULL,
    is_urgent boolean DEFAULT false NOT NULL,
    staff_last_read_at timestamp with time zone,
    resolved_at timestamp with time zone,
    waiting_since timestamp with time zone,
    reminded_at timestamp with time zone
);
CREATE TABLE IF NOT EXISTS kompasos.sync_conflicts (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    table_name text NOT NULL,
    record_id uuid NOT NULL,
    local_version jsonb NOT NULL,
    remote_version jsonb NOT NULL,
    detected_at timestamp with time zone DEFAULT now() NOT NULL,
    resolved_by uuid,
    resolved_at timestamp with time zone,
    resolution text,
    resolution_note text
);
CREATE TABLE IF NOT EXISTS kompasos.system_limits (
    tenant_id uuid NOT NULL,
    limit_key text NOT NULL,
    limit_value text NOT NULL,
    value_type text DEFAULT 'INTEGER'::text NOT NULL,
    min_value text,
    max_value text,
    description_az text,
    changed_by uuid,
    changed_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.task_evidence (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    task_id uuid NOT NULL,
    file_url text NOT NULL,
    file_size integer,
    mime_type text,
    uploaded_by uuid NOT NULL,
    uploaded_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.tasks (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    store_id uuid,
    title text NOT NULL,
    description text,
    assignee_id uuid NOT NULL,
    assigned_by uuid NOT NULL,
    deadline timestamp with time zone NOT NULL,
    status kompasos.task_status DEFAULT 'OPEN'::kompasos.task_status NOT NULL,
    completed_at timestamp with time zone,
    reviewed_by uuid,
    reviewed_at timestamp with time zone,
    reject_reason text,
    escalated_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    sync_status kompasos.sync_status DEFAULT 'SYNCED'::kompasos.sync_status NOT NULL,
    source text DEFAULT 'ASSIGNED'::text NOT NULL,
    priority text DEFAULT 'NORMAL'::text NOT NULL,
    requires_evidence boolean DEFAULT true NOT NULL,
    submitted_at timestamp with time zone,
    cancelled_at timestamp with time zone
);
CREATE TABLE IF NOT EXISTS kompasos.telegram_config (
    tenant_id uuid NOT NULL,
    bot_token_encrypted text NOT NULL,
    chat_id text NOT NULL,
    is_active boolean DEFAULT false NOT NULL,
    updated_by uuid,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.telegram_config_history (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    bot_token_encrypted text NOT NULL,
    chat_id text NOT NULL,
    replaced_by uuid,
    replaced_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.tenant_branding (
    tenant_id uuid NOT NULL,
    company_name text DEFAULT ''::text NOT NULL,
    logo_png bytea,
    accent_color text,
    updated_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.tenant_check_ins (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    checked_in_at timestamp with time zone DEFAULT now() NOT NULL,
    app_version text,
    active_users integer DEFAULT 0 NOT NULL,
    store_count integer DEFAULT 0 NOT NULL,
    erp_server_count integer DEFAULT 0 NOT NULL,
    pending_sync_count integer DEFAULT 0 NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.user_permission_overrides (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    user_id uuid NOT NULL,
    flag_code text NOT NULL,
    effect kompasos.permission_effect NOT NULL,
    reason text,
    granted_by uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    expires_at timestamp with time zone
);
CREATE TABLE IF NOT EXISTS kompasos.user_preferences (
    user_id uuid NOT NULL,
    theme kompasos.theme_preference DEFAULT 'SYSTEM'::kompasos.theme_preference NOT NULL,
    language text DEFAULT 'az'::text NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL,
    dashboard_layout jsonb,
    dashboard_updated_at timestamp with time zone,
    notification_prefs jsonb DEFAULT '{}'::jsonb NOT NULL,
    kiosk_onboarding_done boolean DEFAULT false NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.webhook_endpoints (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    event_type text NOT NULL,
    target_url text NOT NULL,
    secret_encrypted text NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    created_by uuid NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.whats_new_entries (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    version_label text NOT NULL,
    title_az text NOT NULL,
    body_az text NOT NULL,
    created_by uuid NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    deactivated_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS kompasos.work_modes (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    name text NOT NULL,
    start_time time without time zone NOT NULL,
    end_time time without time zone NOT NULL,
    is_overnight boolean DEFAULT false NOT NULL,
    is_active boolean DEFAULT true NOT NULL,
    created_by uuid,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS vendor.crash_reports (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_ref text NOT NULL,
    app_version text NOT NULL,
    exception_type text DEFAULT ''::text NOT NULL,
    stack_trace text NOT NULL,
    fingerprint text NOT NULL,
    os_version text,
    occurrence_count integer DEFAULT 1 NOT NULL,
    first_seen_at timestamp with time zone DEFAULT now() NOT NULL,
    occurred_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS vendor.support_tickets (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    message text NOT NULL,
    sender_role text DEFAULT ''::text NOT NULL,
    is_from_vendor boolean DEFAULT false NOT NULL,
    status text DEFAULT 'OPEN'::text NOT NULL,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS vendor.tenant_payments (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    amount numeric(12,2) NOT NULL,
    currency text DEFAULT 'AZN'::text NOT NULL,
    paid_at timestamp with time zone DEFAULT now() NOT NULL,
    period_start date NOT NULL,
    period_end date NOT NULL,
    recorded_by uuid NOT NULL,
    note text,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS vendor.tenants (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id uuid NOT NULL,
    company_name text NOT NULL,
    license_key text NOT NULL,
    status text DEFAULT 'ODENIS_GOZLENILIR'::text NOT NULL,
    last_payment_date date,
    next_payment_date date,
    installed_at timestamp with time zone DEFAULT now() NOT NULL,
    last_checkin_at timestamp with time zone,
    supabase_ref text,
    contact_email text,
    created_at timestamp with time zone DEFAULT now() NOT NULL,
    updated_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS vendor.vendor_accounts (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    email text NOT NULL,
    password_hash text NOT NULL,
    totp_secret text,
    is_active boolean DEFAULT true NOT NULL,
    last_login_at timestamp with time zone,
    created_at timestamp with time zone DEFAULT now() NOT NULL
);
CREATE TABLE IF NOT EXISTS vendor.vendor_audit_logs (
    id uuid DEFAULT gen_random_uuid() NOT NULL,
    vendor_account_id uuid,
    action text NOT NULL,
    target_tenant_id uuid,
    old_value jsonb,
    new_value jsonb,
    reason text,
    occurred_at timestamp with time zone DEFAULT now() NOT NULL
);
ALTER SEQUENCE kompasos.audit_logs_id_seq OWNED BY kompasos.audit_logs.id;
ALTER SEQUENCE kompasos.scheduled_job_runs_id_seq OWNED BY kompasos.scheduled_job_runs.id;
ALTER SEQUENCE kompasos.security_events_id_seq OWNED BY kompasos.security_events.id;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcement_targets' AND co.conname='announcement_targets_pkey') THEN ALTER TABLE kompasos.announcement_targets ADD CONSTRAINT announcement_targets_pkey PRIMARY KEY (announcement_id, store_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcements' AND co.conname='announcements_pkey') THEN ALTER TABLE kompasos.announcements ADD CONSTRAINT announcements_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='annual_leave_balances_pkey') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT annual_leave_balances_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_requests' AND co.conname='annual_leave_requests_pkey') THEN ALTER TABLE kompasos.annual_leave_requests ADD CONSTRAINT annual_leave_requests_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_scheduled_job_runs' AND co.conname='app_scheduled_job_runs_pkey') THEN ALTER TABLE kompasos.app_scheduled_job_runs ADD CONSTRAINT app_scheduled_job_runs_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_version_tenant_targets' AND co.conname='app_version_tenant_targets_pkey') THEN ALTER TABLE kompasos.app_version_tenant_targets ADD CONSTRAINT app_version_tenant_targets_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_versions' AND co.conname='app_releases_pkey') THEN ALTER TABLE kompasos.app_versions ADD CONSTRAINT app_releases_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='attendance_records_pkey') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT attendance_records_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attrition_risk_scores' AND co.conname='attrition_risk_scores_pkey') THEN ALTER TABLE kompasos.attrition_risk_scores ADD CONSTRAINT attrition_risk_scores_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='audit_logs' AND co.conname='audit_logs_pkey') THEN ALTER TABLE kompasos.audit_logs ADD CONSTRAINT audit_logs_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='auth_sessions' AND co.conname='auth_sessions_pkey') THEN ALTER TABLE kompasos.auth_sessions ADD CONSTRAINT auth_sessions_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='backup_records' AND co.conname='backup_records_pkey') THEN ALTER TABLE kompasos.backup_records ADD CONSTRAINT backup_records_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_grants' AND co.conname='break_glass_grants_pkey') THEN ALTER TABLE kompasos.break_glass_grants ADD CONSTRAINT break_glass_grants_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_trustees' AND co.conname='break_glass_trustees_pkey') THEN ALTER TABLE kompasos.break_glass_trustees ADD CONSTRAINT break_glass_trustees_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='bulk_import_log' AND co.conname='bulk_import_log_pkey') THEN ALTER TABLE kompasos.bulk_import_log ADD CONSTRAINT bulk_import_log_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='camera_operator_store_assignment' AND co.conname='camera_operator_store_assignment_pkey') THEN ALTER TABLE kompasos.camera_operator_store_assignment ADD CONSTRAINT camera_operator_store_assignment_pkey PRIMARY KEY (operator_id, store_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='campaign_periods' AND co.conname='campaign_periods_pkey') THEN ALTER TABLE kompasos.campaign_periods ADD CONSTRAINT campaign_periods_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='checklist_item_templates' AND co.conname='checklist_item_templates_pkey') THEN ALTER TABLE kompasos.checklist_item_templates ADD CONSTRAINT checklist_item_templates_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='crash_reports' AND co.conname='crash_reports_pkey') THEN ALTER TABLE kompasos.crash_reports ADD CONSTRAINT crash_reports_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_attendance_sheet_lines' AND co.conname='daily_attendance_sheet_lines_pkey') THEN ALTER TABLE kompasos.daily_attendance_sheet_lines ADD CONSTRAINT daily_attendance_sheet_lines_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_attendance_sheets' AND co.conname='daily_attendance_sheets_pkey') THEN ALTER TABLE kompasos.daily_attendance_sheets ADD CONSTRAINT daily_attendance_sheets_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_break_usage' AND co.conname='daily_break_usage_pkey') THEN ALTER TABLE kompasos.daily_break_usage ADD CONSTRAINT daily_break_usage_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='db_migration_events' AND co.conname='db_migration_events_pkey') THEN ALTER TABLE kompasos.db_migration_events ADD CONSTRAINT db_migration_events_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_connections' AND co.conname='drive_connections_pkey') THEN ALTER TABLE kompasos.drive_connections ADD CONSTRAINT drive_connections_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_folder_cache' AND co.conname='drive_folder_cache_pkey') THEN ALTER TABLE kompasos.drive_folder_cache ADD CONSTRAINT drive_folder_cache_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_behavior_baseline' AND co.conname='employee_behavior_baseline_pkey') THEN ALTER TABLE kompasos.employee_behavior_baseline ADD CONSTRAINT employee_behavior_baseline_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_documents' AND co.conname='employee_documents_pkey') THEN ALTER TABLE kompasos.employee_documents ADD CONSTRAINT employee_documents_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklist_items' AND co.conname='employee_offboarding_checklist_items_pkey') THEN ALTER TABLE kompasos.employee_offboarding_checklist_items ADD CONSTRAINT employee_offboarding_checklist_items_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklists' AND co.conname='employee_offboarding_checklists_pkey') THEN ALTER TABLE kompasos.employee_offboarding_checklists ADD CONSTRAINT employee_offboarding_checklists_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='employee_transfer_requests_pkey') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT employee_transfer_requests_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='employees_pkey') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT employees_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_server_config_backups' AND co.conname='erp_server_config_backups_pkey') THEN ALTER TABLE kompasos.erp_server_config_backups ADD CONSTRAINT erp_server_config_backups_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_servers' AND co.conname='erp_servers_pkey') THEN ALTER TABLE kompasos.erp_servers ADD CONSTRAINT erp_servers_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exception_sources' AND co.conname='exception_sources_pkey') THEN ALTER TABLE kompasos.exception_sources ADD CONSTRAINT exception_sources_pkey PRIMARY KEY (code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_pkey') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='executive_digest_config' AND co.conname='executive_digest_config_pkey') THEN ALTER TABLE kompasos.executive_digest_config ADD CONSTRAINT executive_digest_config_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='export_manual_corrections' AND co.conname='export_manual_corrections_pkey') THEN ALTER TABLE kompasos.export_manual_corrections ADD CONSTRAINT export_manual_corrections_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_exemptions' AND co.conname='face_control_exemptions_pkey') THEN ALTER TABLE kompasos.face_control_exemptions ADD CONSTRAINT face_control_exemptions_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_store_scope' AND co.conname='face_control_store_scope_pkey') THEN ALTER TABLE kompasos.face_control_store_scope ADD CONSTRAINT face_control_store_scope_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_embedding_history' AND co.conname='face_embedding_history_pkey') THEN ALTER TABLE kompasos.face_embedding_history ADD CONSTRAINT face_embedding_history_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='face_verification_log_pkey') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT face_verification_log_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='feature_toggles' AND co.conname='feature_toggles_pkey') THEN ALTER TABLE kompasos.feature_toggles ADD CONSTRAINT feature_toggles_pkey PRIMARY KEY (tenant_id, module_key); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_categories' AND co.conname='field_report_categories_pkey') THEN ALTER TABLE kompasos.field_report_categories ADD CONSTRAINT field_report_categories_pkey PRIMARY KEY (code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_checklist_items' AND co.conname='field_report_checklist_items_pkey') THEN ALTER TABLE kompasos.field_report_checklist_items ADD CONSTRAINT field_report_checklist_items_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_types' AND co.conname='field_report_types_pkey') THEN ALTER TABLE kompasos.field_report_types ADD CONSTRAINT field_report_types_pkey PRIMARY KEY (code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_pkey') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_appeals' AND co.conname='fine_appeals_pkey') THEN ALTER TABLE kompasos.fine_appeals ADD CONSTRAINT fine_appeals_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_types' AND co.conname='fine_types_pkey') THEN ALTER TABLE kompasos.fine_types ADD CONSTRAINT fine_types_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_pkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_pkey') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_types' AND co.conname='leave_types_pkey') THEN ALTER TABLE kompasos.leave_types ADD CONSTRAINT leave_types_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='license_audit_log' AND co.conname='license_audit_log_pkey') THEN ALTER TABLE kompasos.license_audit_log ADD CONSTRAINT license_audit_log_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='license_tenants' AND co.conname='license_tenants_pkey') THEN ALTER TABLE kompasos.license_tenants ADD CONSTRAINT license_tenants_pkey PRIMARY KEY (tenant_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='manual_time_overrides_pkey') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT manual_time_overrides_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='monthly_fine_review_batches' AND co.conname='monthly_fine_review_batches_pkey') THEN ALTER TABLE kompasos.monthly_fine_review_batches ADD CONSTRAINT monthly_fine_review_batches_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='notifications' AND co.conname='notifications_pkey') THEN ALTER TABLE kompasos.notifications ADD CONSTRAINT notifications_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='open_shift_postings_pkey') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT open_shift_postings_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='overtime_log_pkey') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT overtime_log_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='performance_reviews' AND co.conname='performance_reviews_pkey') THEN ALTER TABLE kompasos.performance_reviews ADD CONSTRAINT performance_reviews_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='permission_flags' AND co.conname='permission_flags_pkey') THEN ALTER TABLE kompasos.permission_flags ADD CONSTRAINT permission_flags_pkey PRIMARY KEY (code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='plugins' AND co.conname='plugins_pkey') THEN ALTER TABLE kompasos.plugins ADD CONSTRAINT plugins_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_appeals' AND co.conname='points_appeals_pkey') THEN ALTER TABLE kompasos.points_appeals ADD CONSTRAINT points_appeals_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_ledger' AND co.conname='points_ledger_pkey') THEN ALTER TABLE kompasos.points_ledger ADD CONSTRAINT points_ledger_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='pos_permission_thresholds' AND co.conname='pos_permission_thresholds_pkey') THEN ALTER TABLE kompasos.pos_permission_thresholds ADD CONSTRAINT pos_permission_thresholds_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='position_permissions' AND co.conname='position_permissions_pkey') THEN ALTER TABLE kompasos.position_permissions ADD CONSTRAINT position_permissions_pkey PRIMARY KEY (position_id, flag_code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='positions' AND co.conname='positions_pkey') THEN ALTER TABLE kompasos.positions ADD CONSTRAINT positions_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='registered_devices' AND co.conname='registered_devices_pkey') THEN ALTER TABLE kompasos.registered_devices ADD CONSTRAINT registered_devices_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='reward_redemptions' AND co.conname='reward_redemptions_pkey') THEN ALTER TABLE kompasos.reward_redemptions ADD CONSTRAINT reward_redemptions_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='rewards' AND co.conname='rewards_pkey') THEN ALTER TABLE kompasos.rewards ADD CONSTRAINT rewards_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='saga_instances' AND co.conname='saga_instances_pkey') THEN ALTER TABLE kompasos.saga_instances ADD CONSTRAINT saga_instances_pkey PRIMARY KEY (saga_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sales_transactions' AND co.conname='sales_transactions_pkey') THEN ALTER TABLE kompasos.sales_transactions ADD CONSTRAINT sales_transactions_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='scheduled_job_runs' AND co.conname='scheduled_job_runs_pkey') THEN ALTER TABLE kompasos.scheduled_job_runs ADD CONSTRAINT scheduled_job_runs_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='schema_migrations' AND co.conname='schema_migrations_pkey') THEN ALTER TABLE kompasos.schema_migrations ADD CONSTRAINT schema_migrations_pkey PRIMARY KEY (filename); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='security_events' AND co.conname='security_events_pkey') THEN ALTER TABLE kompasos.security_events ADD CONSTRAINT security_events_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_assignments' AND co.conname='shift_assignments_pkey') THEN ALTER TABLE kompasos.shift_assignments ADD CONSTRAINT shift_assignments_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_handoff_notes' AND co.conname='shift_handoff_notes_pkey') THEN ALTER TABLE kompasos.shift_handoff_notes ADD CONSTRAINT shift_handoff_notes_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_swap_requests' AND co.conname='shift_swap_requests_pkey') THEN ALTER TABLE kompasos.shift_swap_requests ADD CONSTRAINT shift_swap_requests_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='staffing_pattern_suggestions' AND co.conname='staffing_pattern_suggestions_pkey') THEN ALTER TABLE kompasos.staffing_pattern_suggestions ADD CONSTRAINT staffing_pattern_suggestions_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_face_throttle' AND co.conname='store_face_throttle_pkey') THEN ALTER TABLE kompasos.store_face_throttle ADD CONSTRAINT store_face_throttle_pkey PRIMARY KEY (tenant_id, machine_key); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_pin_throttle' AND co.conname='store_pin_throttle_pkey') THEN ALTER TABLE kompasos.store_pin_throttle ADD CONSTRAINT store_pin_throttle_pkey PRIMARY KEY (tenant_id, machine_key); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_server_mapping' AND co.conname='store_server_mapping_pkey') THEN ALTER TABLE kompasos.store_server_mapping ADD CONSTRAINT store_server_mapping_pkey PRIMARY KEY (store_id, server_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_templates' AND co.conname='store_templates_pkey') THEN ALTER TABLE kompasos.store_templates ADD CONSTRAINT store_templates_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='stores' AND co.conname='stores_pkey') THEN ALTER TABLE kompasos.stores ADD CONSTRAINT stores_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='support_chat_throttle' AND co.conname='support_chat_throttle_pkey') THEN ALTER TABLE kompasos.support_chat_throttle ADD CONSTRAINT support_chat_throttle_pkey PRIMARY KEY (tenant_id, employee_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='support_messages' AND co.conname='support_messages_pkey') THEN ALTER TABLE kompasos.support_messages ADD CONSTRAINT support_messages_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='support_tickets' AND co.conname='support_tickets_pkey') THEN ALTER TABLE kompasos.support_tickets ADD CONSTRAINT support_tickets_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sync_conflicts' AND co.conname='sync_conflicts_pkey') THEN ALTER TABLE kompasos.sync_conflicts ADD CONSTRAINT sync_conflicts_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='system_limits' AND co.conname='system_limits_pkey') THEN ALTER TABLE kompasos.system_limits ADD CONSTRAINT system_limits_pkey PRIMARY KEY (tenant_id, limit_key); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='task_evidence' AND co.conname='task_evidence_pkey') THEN ALTER TABLE kompasos.task_evidence ADD CONSTRAINT task_evidence_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tasks' AND co.conname='tasks_pkey') THEN ALTER TABLE kompasos.tasks ADD CONSTRAINT tasks_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='telegram_config' AND co.conname='telegram_config_pkey') THEN ALTER TABLE kompasos.telegram_config ADD CONSTRAINT telegram_config_pkey PRIMARY KEY (tenant_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='telegram_config_history' AND co.conname='telegram_config_history_pkey') THEN ALTER TABLE kompasos.telegram_config_history ADD CONSTRAINT telegram_config_history_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_branding' AND co.conname='tenant_branding_pkey') THEN ALTER TABLE kompasos.tenant_branding ADD CONSTRAINT tenant_branding_pkey PRIMARY KEY (tenant_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_check_ins' AND co.conname='tenant_check_ins_pkey') THEN ALTER TABLE kompasos.tenant_check_ins ADD CONSTRAINT tenant_check_ins_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='user_permission_overrides' AND co.conname='user_permission_overrides_pkey') THEN ALTER TABLE kompasos.user_permission_overrides ADD CONSTRAINT user_permission_overrides_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='user_preferences' AND co.conname='user_preferences_pkey') THEN ALTER TABLE kompasos.user_preferences ADD CONSTRAINT user_preferences_pkey PRIMARY KEY (user_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='webhook_endpoints' AND co.conname='webhook_endpoints_pkey') THEN ALTER TABLE kompasos.webhook_endpoints ADD CONSTRAINT webhook_endpoints_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='whats_new_entries' AND co.conname='whats_new_entries_pkey') THEN ALTER TABLE kompasos.whats_new_entries ADD CONSTRAINT whats_new_entries_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='work_modes' AND co.conname='work_modes_pkey') THEN ALTER TABLE kompasos.work_modes ADD CONSTRAINT work_modes_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='crash_reports' AND co.conname='crash_reports_pkey') THEN ALTER TABLE vendor.crash_reports ADD CONSTRAINT crash_reports_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='support_tickets' AND co.conname='support_tickets_pkey') THEN ALTER TABLE vendor.support_tickets ADD CONSTRAINT support_tickets_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenant_payments' AND co.conname='tenant_payments_pkey') THEN ALTER TABLE vendor.tenant_payments ADD CONSTRAINT tenant_payments_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenants' AND co.conname='tenants_pkey') THEN ALTER TABLE vendor.tenants ADD CONSTRAINT tenants_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='vendor_accounts' AND co.conname='vendor_accounts_pkey') THEN ALTER TABLE vendor.vendor_accounts ADD CONSTRAINT vendor_accounts_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='vendor_audit_logs' AND co.conname='vendor_audit_logs_pkey') THEN ALTER TABLE vendor.vendor_audit_logs ADD CONSTRAINT vendor_audit_logs_pkey PRIMARY KEY (id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcements' AND co.conname='announcements_tenant_id_id_key') THEN ALTER TABLE kompasos.announcements ADD CONSTRAINT announcements_tenant_id_id_key UNIQUE (tenant_id, id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='annual_leave_balances_tenant_id_employee_id_year_key') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT annual_leave_balances_tenant_id_employee_id_year_key UNIQUE (tenant_id, employee_id, year); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_scheduled_job_runs' AND co.conname='app_scheduled_job_runs_tenant_id_job_key_scheduled_for_key') THEN ALTER TABLE kompasos.app_scheduled_job_runs ADD CONSTRAINT app_scheduled_job_runs_tenant_id_job_key_scheduled_for_key UNIQUE (tenant_id, job_key, scheduled_for); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_version_tenant_targets' AND co.conname='app_version_tenant_targets_tenant_id_key') THEN ALTER TABLE kompasos.app_version_tenant_targets ADD CONSTRAINT app_version_tenant_targets_tenant_id_key UNIQUE (tenant_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_versions' AND co.conname='app_releases_version_channel_key') THEN ALTER TABLE kompasos.app_versions ADD CONSTRAINT app_releases_version_channel_key UNIQUE (version_number, channel); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='attendance_records_employee_id_work_date_key') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT attendance_records_employee_id_work_date_key UNIQUE (employee_id, work_date); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attrition_risk_scores' AND co.conname='attrition_risk_scores_tenant_id_employee_id_score_date_key') THEN ALTER TABLE kompasos.attrition_risk_scores ADD CONSTRAINT attrition_risk_scores_tenant_id_employee_id_score_date_key UNIQUE (tenant_id, employee_id, score_date); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='auth_sessions' AND co.conname='auth_sessions_token_hash_key') THEN ALTER TABLE kompasos.auth_sessions ADD CONSTRAINT auth_sessions_token_hash_key UNIQUE (token_hash); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='checklist_item_templates' AND co.conname='checklist_item_templates_tenant_id_owner_type_owner_key_pos_key') THEN ALTER TABLE kompasos.checklist_item_templates ADD CONSTRAINT checklist_item_templates_tenant_id_owner_type_owner_key_pos_key UNIQUE (tenant_id, owner_type, owner_key, position_no); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_attendance_sheet_lines' AND co.conname='daily_attendance_sheet_lines_sheet_id_employee_id_key') THEN ALTER TABLE kompasos.daily_attendance_sheet_lines ADD CONSTRAINT daily_attendance_sheet_lines_sheet_id_employee_id_key UNIQUE (sheet_id, employee_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_attendance_sheets' AND co.conname='daily_attendance_sheets_store_id_sheet_date_key') THEN ALTER TABLE kompasos.daily_attendance_sheets ADD CONSTRAINT daily_attendance_sheets_store_id_sheet_date_key UNIQUE (store_id, sheet_date); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_break_usage' AND co.conname='daily_break_usage_employee_id_usage_date_break_type_key') THEN ALTER TABLE kompasos.daily_break_usage ADD CONSTRAINT daily_break_usage_employee_id_usage_date_break_type_key UNIQUE (employee_id, usage_date, break_type); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_folder_cache' AND co.conname='drive_folder_cache_drive_connection_id_store_id_year_month_key') THEN ALTER TABLE kompasos.drive_folder_cache ADD CONSTRAINT drive_folder_cache_drive_connection_id_store_id_year_month_key UNIQUE (drive_connection_id, store_id, year_month); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_behavior_baseline' AND co.conname='employee_behavior_baseline_tenant_id_employee_id_key') THEN ALTER TABLE kompasos.employee_behavior_baseline ADD CONSTRAINT employee_behavior_baseline_tenant_id_employee_id_key UNIQUE (tenant_id, employee_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklist_items' AND co.conname='employee_offboarding_checklist_ite_checklist_id_position_no_key') THEN ALTER TABLE kompasos.employee_offboarding_checklist_items ADD CONSTRAINT employee_offboarding_checklist_ite_checklist_id_position_no_key UNIQUE (checklist_id, position_no); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklists' AND co.conname='employee_offboarding_checklists_tenant_id_id_key') THEN ALTER TABLE kompasos.employee_offboarding_checklists ADD CONSTRAINT employee_offboarding_checklists_tenant_id_id_key UNIQUE (tenant_id, id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='employees_tenant_id_employee_code_key') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT employees_tenant_id_employee_code_key UNIQUE (tenant_id, employee_code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_servers' AND co.conname='erp_servers_tenant_id_server_name_key') THEN ALTER TABLE kompasos.erp_servers ADD CONSTRAINT erp_servers_tenant_id_server_name_key UNIQUE (tenant_id, server_name); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='executive_digest_config' AND co.conname='executive_digest_config_tenant_id_recipient_role_frequency_key') THEN ALTER TABLE kompasos.executive_digest_config ADD CONSTRAINT executive_digest_config_tenant_id_recipient_role_frequency_key UNIQUE (tenant_id, recipient_role, frequency); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_store_scope' AND co.conname='face_control_store_scope_tenant_id_store_id_key') THEN ALTER TABLE kompasos.face_control_store_scope ADD CONSTRAINT face_control_store_scope_tenant_id_store_id_key UNIQUE (tenant_id, store_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_categories' AND co.conname='field_report_categories_report_type_code_key') THEN ALTER TABLE kompasos.field_report_categories ADD CONSTRAINT field_report_categories_report_type_code_key UNIQUE (report_type, code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_checklist_items' AND co.conname='field_report_checklist_items_report_id_position_no_key') THEN ALTER TABLE kompasos.field_report_checklist_items ADD CONSTRAINT field_report_checklist_items_report_id_position_no_key UNIQUE (report_id, position_no); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_tenant_id_id_key') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_tenant_id_id_key UNIQUE (tenant_id, id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_appeals' AND co.conname='fine_appeals_fine_id_key') THEN ALTER TABLE kompasos.fine_appeals ADD CONSTRAINT fine_appeals_fine_id_key UNIQUE (fine_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_types' AND co.conname='fine_types_tenant_id_name_az_key') THEN ALTER TABLE kompasos.fine_types ADD CONSTRAINT fine_types_tenant_id_name_az_key UNIQUE (tenant_id, name_az); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_types' AND co.conname='leave_types_tenant_id_name_az_key') THEN ALTER TABLE kompasos.leave_types ADD CONSTRAINT leave_types_tenant_id_name_az_key UNIQUE (tenant_id, name_az); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='overtime_log_tenant_id_employee_id_work_date_key') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT overtime_log_tenant_id_employee_id_work_date_key UNIQUE (tenant_id, employee_id, work_date); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='performance_reviews' AND co.conname='performance_reviews_tenant_id_employee_id_period_key') THEN ALTER TABLE kompasos.performance_reviews ADD CONSTRAINT performance_reviews_tenant_id_employee_id_period_key UNIQUE (tenant_id, employee_id, period); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='plugins' AND co.conname='plugins_tenant_id_name_version_key') THEN ALTER TABLE kompasos.plugins ADD CONSTRAINT plugins_tenant_id_name_version_key UNIQUE (tenant_id, name, version); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_appeals' AND co.conname='points_appeals_ledger_id_key') THEN ALTER TABLE kompasos.points_appeals ADD CONSTRAINT points_appeals_ledger_id_key UNIQUE (ledger_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='pos_permission_thresholds' AND co.conname='pos_permission_thresholds_tenant_id_employee_id_key') THEN ALTER TABLE kompasos.pos_permission_thresholds ADD CONSTRAINT pos_permission_thresholds_tenant_id_employee_id_key UNIQUE (tenant_id, employee_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='positions' AND co.conname='positions_tenant_id_code_key') THEN ALTER TABLE kompasos.positions ADD CONSTRAINT positions_tenant_id_code_key UNIQUE (tenant_id, code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='registered_devices' AND co.conname='registered_devices_tenant_id_short_code_key') THEN ALTER TABLE kompasos.registered_devices ADD CONSTRAINT registered_devices_tenant_id_short_code_key UNIQUE (tenant_id, short_code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sales_transactions' AND co.conname='sales_transactions_server_id_one_c_document_id_key') THEN ALTER TABLE kompasos.sales_transactions ADD CONSTRAINT sales_transactions_server_id_one_c_document_id_key UNIQUE (server_id, one_c_document_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_assignments' AND co.conname='shift_assignments_employee_id_shift_date_key') THEN ALTER TABLE kompasos.shift_assignments ADD CONSTRAINT shift_assignments_employee_id_shift_date_key UNIQUE (employee_id, shift_date); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='staffing_pattern_suggestions' AND co.conname='staffing_pattern_suggestions_tenant_id_store_id_weekday_key') THEN ALTER TABLE kompasos.staffing_pattern_suggestions ADD CONSTRAINT staffing_pattern_suggestions_tenant_id_store_id_weekday_key UNIQUE (tenant_id, store_id, weekday); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_templates' AND co.conname='store_templates_tenant_id_name_key') THEN ALTER TABLE kompasos.store_templates ADD CONSTRAINT store_templates_tenant_id_name_key UNIQUE (tenant_id, name); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='stores' AND co.conname='stores_tenant_id_code_key') THEN ALTER TABLE kompasos.stores ADD CONSTRAINT stores_tenant_id_code_key UNIQUE (tenant_id, code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='user_permission_overrides' AND co.conname='user_permission_overrides_user_id_flag_code_key') THEN ALTER TABLE kompasos.user_permission_overrides ADD CONSTRAINT user_permission_overrides_user_id_flag_code_key UNIQUE (user_id, flag_code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='webhook_endpoints' AND co.conname='webhook_endpoints_tenant_id_event_type_target_url_key') THEN ALTER TABLE kompasos.webhook_endpoints ADD CONSTRAINT webhook_endpoints_tenant_id_event_type_target_url_key UNIQUE (tenant_id, event_type, target_url); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='work_modes' AND co.conname='work_modes_tenant_id_name_key') THEN ALTER TABLE kompasos.work_modes ADD CONSTRAINT work_modes_tenant_id_name_key UNIQUE (tenant_id, name); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='crash_reports' AND co.conname='crash_reports_tenant_ref_fingerprint_app_version_key') THEN ALTER TABLE vendor.crash_reports ADD CONSTRAINT crash_reports_tenant_ref_fingerprint_app_version_key UNIQUE (tenant_ref, fingerprint, app_version); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenants' AND co.conname='tenants_tenant_id_key') THEN ALTER TABLE vendor.tenants ADD CONSTRAINT tenants_tenant_id_key UNIQUE (tenant_id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='vendor_accounts' AND co.conname='vendor_accounts_email_key') THEN ALTER TABLE vendor.vendor_accounts ADD CONSTRAINT vendor_accounts_email_key UNIQUE (email); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcements' AND co.conname='announcements_message_check') THEN ALTER TABLE kompasos.announcements ADD CONSTRAINT announcements_message_check CHECK ((char_length(TRIM(BOTH FROM message)) >= 5)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcements' AND co.conname='announcements_scope_check') THEN ALTER TABLE kompasos.announcements ADD CONSTRAINT announcements_scope_check CHECK ((scope = ANY (ARRAY['ALL'::text, 'STORE_LIST'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcements' AND co.conname='announcements_title_az_check') THEN ALTER TABLE kompasos.announcements ADD CONSTRAINT announcements_title_az_check CHECK ((char_length(TRIM(BOTH FROM title_az)) >= 3)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcements' AND co.conname='chk_announcement_deactivation') THEN ALTER TABLE kompasos.announcements ADD CONSTRAINT chk_announcement_deactivation CHECK ((is_active OR (deactivated_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='annual_leave_balances_carried_over_days_check') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT annual_leave_balances_carried_over_days_check CHECK ((carried_over_days >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='annual_leave_balances_entitled_days_check') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT annual_leave_balances_entitled_days_check CHECK ((entitled_days >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='annual_leave_balances_used_days_check') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT annual_leave_balances_used_days_check CHECK ((used_days >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='annual_leave_balances_year_check') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT annual_leave_balances_year_check CHECK (((year >= 2000) AND (year <= 2100))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='chk_annual_leave_balance_not_negative') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT chk_annual_leave_balance_not_negative CHECK ((used_days <= (entitled_days + carried_over_days))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_requests' AND co.conname='annual_leave_requests_deducted_days_check') THEN ALTER TABLE kompasos.annual_leave_requests ADD CONSTRAINT annual_leave_requests_deducted_days_check CHECK (((deducted_days IS NULL) OR (deducted_days >= (0)::numeric))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_requests' AND co.conname='annual_leave_requests_status_check') THEN ALTER TABLE kompasos.annual_leave_requests ADD CONSTRAINT annual_leave_requests_status_check CHECK ((status = ANY (ARRAY['PENDING_APPROVAL'::text, 'APPROVED'::text, 'REJECTED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_requests' AND co.conname='chk_annual_leave_request_decision') THEN ALTER TABLE kompasos.annual_leave_requests ADD CONSTRAINT chk_annual_leave_request_decision CHECK (((status = 'PENDING_APPROVAL'::text) OR ((approved_by IS NOT NULL) AND (decided_at IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_requests' AND co.conname='chk_annual_leave_request_deduction') THEN ALTER TABLE kompasos.annual_leave_requests ADD CONSTRAINT chk_annual_leave_request_deduction CHECK (((status <> 'APPROVED'::text) OR (deducted_days IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_requests' AND co.conname='chk_annual_leave_request_range') THEN ALTER TABLE kompasos.annual_leave_requests ADD CONSTRAINT chk_annual_leave_request_range CHECK ((end_date >= start_date)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_scheduled_job_runs' AND co.conname='app_scheduled_job_runs_attempts_check') THEN ALTER TABLE kompasos.app_scheduled_job_runs ADD CONSTRAINT app_scheduled_job_runs_attempts_check CHECK ((attempts >= 1)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_scheduled_job_runs' AND co.conname='app_scheduled_job_runs_job_key_check') THEN ALTER TABLE kompasos.app_scheduled_job_runs ADD CONSTRAINT app_scheduled_job_runs_job_key_check CHECK (((job_key = upper(job_key)) AND (char_length(TRIM(BOTH FROM job_key)) >= 3))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_scheduled_job_runs' AND co.conname='app_scheduled_job_runs_leased_by_check') THEN ALTER TABLE kompasos.app_scheduled_job_runs ADD CONSTRAINT app_scheduled_job_runs_leased_by_check CHECK ((char_length(TRIM(BOTH FROM leased_by)) > 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_scheduled_job_runs' AND co.conname='app_scheduled_job_runs_status_check') THEN ALTER TABLE kompasos.app_scheduled_job_runs ADD CONSTRAINT app_scheduled_job_runs_status_check CHECK ((status = ANY (ARRAY['RUNNING'::text, 'SUCCEEDED'::text, 'FAILED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_scheduled_job_runs' AND co.conname='chk_job_run_error') THEN ALTER TABLE kompasos.app_scheduled_job_runs ADD CONSTRAINT chk_job_run_error CHECK (((status <> 'FAILED'::text) OR ((last_error IS NOT NULL) AND (char_length(TRIM(BOTH FROM last_error)) > 0)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_scheduled_job_runs' AND co.conname='chk_job_run_finished') THEN ALTER TABLE kompasos.app_scheduled_job_runs ADD CONSTRAINT chk_job_run_finished CHECK ((((status = 'RUNNING'::text) AND (finished_at IS NULL)) OR ((status <> 'RUNNING'::text) AND (finished_at IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_version_tenant_targets' AND co.conname='app_version_tenant_targets_reason_check') THEN ALTER TABLE kompasos.app_version_tenant_targets ADD CONSTRAINT app_version_tenant_targets_reason_check CHECK ((char_length(TRIM(BOTH FROM reason)) >= 5)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_versions' AND co.conname='app_releases_channel_check') THEN ALTER TABLE kompasos.app_versions ADD CONSTRAINT app_releases_channel_check CHECK ((channel = ANY (ARRAY['STABLE'::text, 'BETA'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_versions' AND co.conname='app_releases_sha256_check') THEN ALTER TABLE kompasos.app_versions ADD CONSTRAINT app_releases_sha256_check CHECK ((sha256_hash ~ '^[0-9a-f]{64}$'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_versions' AND co.conname='app_releases_size_bytes_check') THEN ALTER TABLE kompasos.app_versions ADD CONSTRAINT app_releases_size_bytes_check CHECK (((size_bytes IS NULL) OR (size_bytes > 0))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='attendance_records_late_minutes_check') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT attendance_records_late_minutes_check CHECK ((late_minutes >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='chk_attendance_rejected') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT chk_attendance_rejected CHECK (((check_in_status <> 'REJECTED'::kompasos.check_in_status) OR ((reject_reason IS NOT NULL) AND (char_length(TRIM(BOTH FROM reject_reason)) >= 10)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='chk_attendance_time_trust_level') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT chk_attendance_time_trust_level CHECK ((time_trust_level = ANY (ARRAY['SERVER_VERIFIED'::text, 'MONOTONIC_ESTIMATE'::text, 'UNTRUSTED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='chk_attendance_verified') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT chk_attendance_verified CHECK (((check_in_status <> 'VERIFIED'::kompasos.check_in_status) OR ((verified_at IS NOT NULL) AND (verified_by IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attrition_risk_scores' AND co.conname='attrition_risk_scores_factors_json_check') THEN ALTER TABLE kompasos.attrition_risk_scores ADD CONSTRAINT attrition_risk_scores_factors_json_check CHECK (((jsonb_typeof(factors_json) = 'object'::text) AND (factors_json <> '{}'::jsonb))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attrition_risk_scores' AND co.conname='attrition_risk_scores_score_check') THEN ALTER TABLE kompasos.attrition_risk_scores ADD CONSTRAINT attrition_risk_scores_score_check CHECK (((score >= (0)::numeric) AND (score <= (100)::numeric))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='auth_sessions' AND co.conname='auth_sessions_context_check') THEN ALTER TABLE kompasos.auth_sessions ADD CONSTRAINT auth_sessions_context_check CHECK ((context = ANY (ARRAY['ADMIN_PANEL'::text, 'CAMERA_DASHBOARD'::text, 'KIOSK'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='auth_sessions' AND co.conname='chk_session_expiry') THEN ALTER TABLE kompasos.auth_sessions ADD CONSTRAINT chk_session_expiry CHECK ((expires_at <= absolute_expiry)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='backup_records' AND co.conname='backup_records_backup_type_check') THEN ALTER TABLE kompasos.backup_records ADD CONSTRAINT backup_records_backup_type_check CHECK ((backup_type = ANY (ARRAY['NIGHTLY_AUTO'::text, 'PRE_MIGRATION'::text, 'MANUAL'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_grants' AND co.conname='break_glass_grants_reason_check') THEN ALTER TABLE kompasos.break_glass_grants ADD CONSTRAINT break_glass_grants_reason_check CHECK ((char_length(TRIM(BOTH FROM reason)) >= 10)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_grants' AND co.conname='break_glass_grants_status_check') THEN ALTER TABLE kompasos.break_glass_grants ADD CONSTRAINT break_glass_grants_status_check CHECK ((status = ANY (ARRAY['PENDING_APPROVAL'::text, 'ACTIVE'::text, 'EXPIRED'::text, 'REJECTED'::text, 'REVOKED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_grants' AND co.conname='chk_break_glass_approval') THEN ALTER TABLE kompasos.break_glass_grants ADD CONSTRAINT chk_break_glass_approval CHECK ((((status = 'PENDING_APPROVAL'::text) AND (approved_by IS NULL) AND (approved_at IS NULL) AND (expires_at IS NULL)) OR ((status = 'REJECTED'::text) AND (approved_by IS NOT NULL) AND (expires_at IS NULL)) OR ((status = ANY (ARRAY['ACTIVE'::text, 'EXPIRED'::text, 'REVOKED'::text])) AND (approved_by IS NOT NULL) AND (approved_at IS NOT NULL) AND (expires_at IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_grants' AND co.conname='chk_break_glass_not_self') THEN ALTER TABLE kompasos.break_glass_grants ADD CONSTRAINT chk_break_glass_not_self CHECK (((approved_by IS NULL) OR (approved_by <> requested_by))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_trustees' AND co.conname='chk_trustee_revocation') THEN ALTER TABLE kompasos.break_glass_trustees ADD CONSTRAINT chk_trustee_revocation CHECK (((is_active AND (revoked_at IS NULL)) OR ((NOT is_active) AND (revoked_at IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='bulk_import_log' AND co.conname='bulk_import_log_error_count_check') THEN ALTER TABLE kompasos.bulk_import_log ADD CONSTRAINT bulk_import_log_error_count_check CHECK ((error_count >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='bulk_import_log' AND co.conname='bulk_import_log_import_type_check') THEN ALTER TABLE kompasos.bulk_import_log ADD CONSTRAINT bulk_import_log_import_type_check CHECK (((import_type = upper(import_type)) AND (char_length(TRIM(BOTH FROM import_type)) >= 3))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='bulk_import_log' AND co.conname='bulk_import_log_row_count_check') THEN ALTER TABLE kompasos.bulk_import_log ADD CONSTRAINT bulk_import_log_row_count_check CHECK ((row_count >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='bulk_import_log' AND co.conname='bulk_import_log_success_count_check') THEN ALTER TABLE kompasos.bulk_import_log ADD CONSTRAINT bulk_import_log_success_count_check CHECK ((success_count >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='bulk_import_log' AND co.conname='chk_bulk_import_counts') THEN ALTER TABLE kompasos.bulk_import_log ADD CONSTRAINT chk_bulk_import_counts CHECK (((success_count + error_count) <= row_count)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='bulk_import_log' AND co.conname='chk_bulk_import_error_detail') THEN ALTER TABLE kompasos.bulk_import_log ADD CONSTRAINT chk_bulk_import_error_detail CHECK (((error_count = 0) OR ((error_summary IS NOT NULL) AND (char_length(TRIM(BOTH FROM error_summary)) > 0)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='campaign_periods' AND co.conname='campaign_periods_name_check') THEN ALTER TABLE kompasos.campaign_periods ADD CONSTRAINT campaign_periods_name_check CHECK ((char_length(TRIM(BOTH FROM name)) >= 2)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='campaign_periods' AND co.conname='chk_campaign_period_dates') THEN ALTER TABLE kompasos.campaign_periods ADD CONSTRAINT chk_campaign_period_dates CHECK ((end_date >= start_date)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='checklist_item_templates' AND co.conname='checklist_item_templates_item_text_check') THEN ALTER TABLE kompasos.checklist_item_templates ADD CONSTRAINT checklist_item_templates_item_text_check CHECK ((char_length(TRIM(BOTH FROM item_text)) >= 3)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='checklist_item_templates' AND co.conname='checklist_item_templates_owner_key_check') THEN ALTER TABLE kompasos.checklist_item_templates ADD CONSTRAINT checklist_item_templates_owner_key_check CHECK ((char_length(TRIM(BOTH FROM owner_key)) >= 2)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='checklist_item_templates' AND co.conname='checklist_item_templates_owner_type_check') THEN ALTER TABLE kompasos.checklist_item_templates ADD CONSTRAINT checklist_item_templates_owner_type_check CHECK ((owner_type = ANY (ARRAY['FIELD_REPORT'::text, 'OFFBOARDING'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='checklist_item_templates' AND co.conname='checklist_item_templates_position_no_check') THEN ALTER TABLE kompasos.checklist_item_templates ADD CONSTRAINT checklist_item_templates_position_no_check CHECK ((position_no >= 1)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='checklist_item_templates' AND co.conname='chk_checklist_template_category_by_owner') THEN ALTER TABLE kompasos.checklist_item_templates ADD CONSTRAINT chk_checklist_template_category_by_owner CHECK ((((owner_type = 'OFFBOARDING'::text) AND (category = ANY (ARRAY['EQUIPMENT'::text, 'SETTLEMENT'::text, 'EXIT_INTERVIEW'::text]))) OR ((owner_type = 'FIELD_REPORT'::text) AND (category IS NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_break_usage' AND co.conname='daily_break_usage_break_type_check') THEN ALTER TABLE kompasos.daily_break_usage ADD CONSTRAINT daily_break_usage_break_type_check CHECK ((break_type = ANY (ARRAY['LUNCH'::text, 'TEA'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_break_usage' AND co.conname='daily_break_usage_count_used_check') THEN ALTER TABLE kompasos.daily_break_usage ADD CONSTRAINT daily_break_usage_count_used_check CHECK ((count_used >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='db_migration_events' AND co.conname='db_migration_events_status_check') THEN ALTER TABLE kompasos.db_migration_events ADD CONSTRAINT db_migration_events_status_check CHECK ((status = ANY (ARRAY['IN_PROGRESS'::text, 'COMPLETED'::text, 'ROLLED_BACK'::text, 'FAILED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_connections' AND co.conname='chk_drive_archived') THEN ALTER TABLE kompasos.drive_connections ADD CONSTRAINT chk_drive_archived CHECK (((status <> 'ARCHIVED'::kompasos.drive_connection_status) OR (archived_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_connections' AND co.conname='chk_drive_email') THEN ALTER TABLE kompasos.drive_connections ADD CONSTRAINT chk_drive_email CHECK ((google_account_email ~* '^[^@\s]+@[^@\s]+\.[^@\s]+$'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_connections' AND co.conname='chk_drive_quota') THEN ALTER TABLE kompasos.drive_connections ADD CONSTRAINT chk_drive_quota CHECK (((quota_used_bytes IS NULL) OR (quota_used_bytes >= 0))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_folder_cache' AND co.conname='chk_folder_year_month') THEN ALTER TABLE kompasos.drive_folder_cache ADD CONSTRAINT chk_folder_year_month CHECK ((year_month ~ '^\d{4}-(0[1-9]|1[0-2])$'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_behavior_baseline' AND co.conname='employee_behavior_baseline_avg_checkin_minutes_check') THEN ALTER TABLE kompasos.employee_behavior_baseline ADD CONSTRAINT employee_behavior_baseline_avg_checkin_minutes_check CHECK (((avg_checkin_minutes >= (0)::numeric) AND (avg_checkin_minutes < (1440)::numeric))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_behavior_baseline' AND co.conname='employee_behavior_baseline_sample_size_check') THEN ALTER TABLE kompasos.employee_behavior_baseline ADD CONSTRAINT employee_behavior_baseline_sample_size_check CHECK ((sample_size >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_behavior_baseline' AND co.conname='employee_behavior_baseline_stddev_minutes_check') THEN ALTER TABLE kompasos.employee_behavior_baseline ADD CONSTRAINT employee_behavior_baseline_stddev_minutes_check CHECK ((stddev_minutes >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_documents' AND co.conname='chk_employee_document_deactivation') THEN ALTER TABLE kompasos.employee_documents ADD CONSTRAINT chk_employee_document_deactivation CHECK ((is_active OR (deactivated_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_documents' AND co.conname='employee_documents_doc_type_check') THEN ALTER TABLE kompasos.employee_documents ADD CONSTRAINT employee_documents_doc_type_check CHECK (((doc_type = upper(doc_type)) AND (char_length(TRIM(BOTH FROM doc_type)) >= 2))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklist_items' AND co.conname='employee_offboarding_checklist_items_category_check') THEN ALTER TABLE kompasos.employee_offboarding_checklist_items ADD CONSTRAINT employee_offboarding_checklist_items_category_check CHECK ((category = ANY (ARRAY['EQUIPMENT'::text, 'SETTLEMENT'::text, 'EXIT_INTERVIEW'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklist_items' AND co.conname='employee_offboarding_checklist_items_item_text_check') THEN ALTER TABLE kompasos.employee_offboarding_checklist_items ADD CONSTRAINT employee_offboarding_checklist_items_item_text_check CHECK ((char_length(TRIM(BOTH FROM item_text)) >= 3)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklist_items' AND co.conname='employee_offboarding_checklist_items_position_no_check') THEN ALTER TABLE kompasos.employee_offboarding_checklist_items ADD CONSTRAINT employee_offboarding_checklist_items_position_no_check CHECK ((position_no >= 1)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklists' AND co.conname='chk_offboarding_completion') THEN ALTER TABLE kompasos.employee_offboarding_checklists ADD CONSTRAINT chk_offboarding_completion CHECK (((status <> 'COMPLETED'::text) OR ((completed_at IS NOT NULL) AND (completed_by IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklists' AND co.conname='employee_offboarding_checklists_status_check') THEN ALTER TABLE kompasos.employee_offboarding_checklists ADD CONSTRAINT employee_offboarding_checklists_status_check CHECK ((status = ANY (ARRAY['IN_PROGRESS'::text, 'COMPLETED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='chk_transfer_decision') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT chk_transfer_decision CHECK ((((status = 'PENDING_APPROVAL'::public.employee_transfer_status) AND (decided_by IS NULL)) OR ((status <> 'PENDING_APPROVAL'::public.employee_transfer_status) AND (decided_by IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='chk_transfer_different_store') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT chk_transfer_different_store CHECK ((from_store_id <> to_store_id)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='employee_transfer_requests_reason_check') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT employee_transfer_requests_reason_check CHECK ((char_length(TRIM(BOTH FROM reason)) >= 5)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='chk_employee_auth') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT chk_employee_auth CHECK (((pin_hash IS NOT NULL) OR ((username IS NOT NULL) AND (password_hash IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='chk_employee_face_enrollment_pair') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT chk_employee_face_enrollment_pair CHECK (((face_embedding IS NULL) = (face_enrolled_at IS NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='chk_employee_face_mismatch_attempts') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT chk_employee_face_mismatch_attempts CHECK ((face_mismatch_attempts >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='chk_employee_notification_email') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT chk_employee_notification_email CHECK (((notification_email IS NULL) OR (notification_email OPERATOR(public.~*) '^[^@\s]+@[^@\s]+\.[^@\s]+$'::public.citext))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='chk_employee_pepper_version') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT chk_employee_pepper_version CHECK ((pepper_version >= 1)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='chk_employee_username') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT chk_employee_username CHECK (((username IS NULL) OR (username OPERATOR(public.~*) '^[a-z0-9][a-z0-9._-]{2,31}$'::public.citext))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='employees_pin_failed_attempts_check') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT employees_pin_failed_attempts_check CHECK ((pin_failed_attempts >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_servers' AND co.conname='chk_erp_active_requires_config') THEN ALTER TABLE kompasos.erp_servers ADD CONSTRAINT chk_erp_active_requires_config CHECK (((status <> 'ACTIVE'::kompasos.erp_server_status) OR ((connector_type = 'FILE_EXCHANGE'::text) AND (length(TRIM(BOTH FROM host)) > 0)) OR ((connector_type <> 'FILE_EXCHANGE'::text) AND (length(TRIM(BOTH FROM infobase)) > 0)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_servers' AND co.conname='chk_erp_connector_type') THEN ALTER TABLE kompasos.erp_servers ADD CONSTRAINT chk_erp_connector_type CHECK ((connector_type = ANY (ARRAY['HTTP'::text, 'COM'::text, 'FILE_EXCHANGE'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_servers' AND co.conname='chk_erp_port_matches_connector_type') THEN ALTER TABLE kompasos.erp_servers ADD CONSTRAINT chk_erp_port_matches_connector_type CHECK ((((connector_type = 'HTTP'::text) AND ((port >= 1) AND (port <= 65535))) OR ((connector_type <> 'HTTP'::text) AND (port = 0)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_servers' AND co.conname='erp_servers_consecutive_failures_check') THEN ALTER TABLE kompasos.erp_servers ADD CONSTRAINT erp_servers_consecutive_failures_check CHECK ((consecutive_failures >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_servers' AND co.conname='erp_servers_sync_interval_seconds_check') THEN ALTER TABLE kompasos.erp_servers ADD CONSTRAINT erp_servers_sync_interval_seconds_check CHECK ((sync_interval_seconds >= 30)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exception_sources' AND co.conname='chk_exception_source_deactivation') THEN ALTER TABLE kompasos.exception_sources ADD CONSTRAINT chk_exception_source_deactivation CHECK ((is_active OR (deactivated_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exception_sources' AND co.conname='exception_sources_code_check') THEN ALTER TABLE kompasos.exception_sources ADD CONSTRAINT exception_sources_code_check CHECK (((code = upper(code)) AND (char_length(TRIM(BOTH FROM code)) >= 3))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exception_sources' AND co.conname='exception_sources_default_severity_check') THEN ALTER TABLE kompasos.exception_sources ADD CONSTRAINT exception_sources_default_severity_check CHECK ((default_severity = ANY (ARRAY['LOW'::text, 'MEDIUM'::text, 'HIGH'::text, 'CRITICAL'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='chk_exception_review') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT chk_exception_review CHECK (((status = 'OPEN'::text) OR ((reviewed_by IS NOT NULL) AND (reviewed_at IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_context_json_check') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_context_json_check CHECK ((jsonb_typeof(context_json) = 'object'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_detail_check') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_detail_check CHECK ((char_length(TRIM(BOTH FROM detail)) >= 5)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_severity_check') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_severity_check CHECK ((severity = ANY (ARRAY['LOW'::text, 'MEDIUM'::text, 'HIGH'::text, 'CRITICAL'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_status_check') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_status_check CHECK ((status = ANY (ARRAY['OPEN'::text, 'REVIEWED'::text, 'DISMISSED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='executive_digest_config' AND co.conname='chk_executive_digest_deactivation') THEN ALTER TABLE kompasos.executive_digest_config ADD CONSTRAINT chk_executive_digest_deactivation CHECK ((is_active OR (deactivated_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='executive_digest_config' AND co.conname='executive_digest_config_frequency_check') THEN ALTER TABLE kompasos.executive_digest_config ADD CONSTRAINT executive_digest_config_frequency_check CHECK ((frequency = ANY (ARRAY['DAILY'::text, 'WEEKLY'::text, 'MONTHLY'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='executive_digest_config' AND co.conname='executive_digest_config_metrics_included_check') THEN ALTER TABLE kompasos.executive_digest_config ADD CONSTRAINT executive_digest_config_metrics_included_check CHECK (((cardinality(metrics_included) >= 1) AND (NOT (''::text = ANY (metrics_included))))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='executive_digest_config' AND co.conname='executive_digest_config_recipient_role_check') THEN ALTER TABLE kompasos.executive_digest_config ADD CONSTRAINT executive_digest_config_recipient_role_check CHECK (((recipient_role = upper(recipient_role)) AND (char_length(TRIM(BOTH FROM recipient_role)) >= 2))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='export_manual_corrections' AND co.conname='chk_export_correction_changes') THEN ALTER TABLE kompasos.export_manual_corrections ADD CONSTRAINT chk_export_correction_changes CHECK ((old_value IS DISTINCT FROM new_value)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='export_manual_corrections' AND co.conname='export_manual_corrections_export_type_check') THEN ALTER TABLE kompasos.export_manual_corrections ADD CONSTRAINT export_manual_corrections_export_type_check CHECK (((export_type = upper(export_type)) AND (char_length(TRIM(BOTH FROM export_type)) >= 3))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='export_manual_corrections' AND co.conname='export_manual_corrections_field_check') THEN ALTER TABLE kompasos.export_manual_corrections ADD CONSTRAINT export_manual_corrections_field_check CHECK ((char_length(TRIM(BOTH FROM field)) >= 2)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='export_manual_corrections' AND co.conname='export_manual_corrections_reason_check') THEN ALTER TABLE kompasos.export_manual_corrections ADD CONSTRAINT export_manual_corrections_reason_check CHECK ((char_length(TRIM(BOTH FROM reason)) >= 10)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_exemptions' AND co.conname='chk_face_exemption_revocation') THEN ALTER TABLE kompasos.face_control_exemptions ADD CONSTRAINT chk_face_exemption_revocation CHECK (((status <> 'REVOKED'::text) OR ((revoked_by IS NOT NULL) AND (revoked_at IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_exemptions' AND co.conname='chk_face_exemption_window') THEN ALTER TABLE kompasos.face_control_exemptions ADD CONSTRAINT chk_face_exemption_window CHECK ((expires_at > granted_at)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_exemptions' AND co.conname='face_control_exemptions_reason_check') THEN ALTER TABLE kompasos.face_control_exemptions ADD CONSTRAINT face_control_exemptions_reason_check CHECK ((char_length(TRIM(BOTH FROM reason)) >= 10)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_exemptions' AND co.conname='face_control_exemptions_status_check') THEN ALTER TABLE kompasos.face_control_exemptions ADD CONSTRAINT face_control_exemptions_status_check CHECK ((status = ANY (ARRAY['ACTIVE'::text, 'EXPIRED'::text, 'REVOKED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_store_scope' AND co.conname='chk_face_scope_deactivation') THEN ALTER TABLE kompasos.face_control_store_scope ADD CONSTRAINT chk_face_scope_deactivation CHECK ((is_active OR (deactivated_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_embedding_history' AND co.conname='chk_face_history_purge') THEN ALTER TABLE kompasos.face_embedding_history ADD CONSTRAINT chk_face_history_purge CHECK (((status = 'PURGED'::text) = (face_embedding IS NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_embedding_history' AND co.conname='face_embedding_history_status_check') THEN ALTER TABLE kompasos.face_embedding_history ADD CONSTRAINT face_embedding_history_status_check CHECK ((status = ANY (ARRAY['REPLACED'::text, 'PURGED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='chk_face_log_lockout_only_on_mismatch') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT chk_face_log_lockout_only_on_mismatch CHECK (((NOT lockout_triggered) OR (result = 'MISMATCH'::text))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='chk_face_log_low_confidence_only_on_success') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT chk_face_log_low_confidence_only_on_success CHECK (((NOT is_low_confidence) OR (result = 'SUCCESS'::text))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='chk_face_log_match_is_another_person') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT chk_face_log_match_is_another_person CHECK (((matched_other_employee_id IS NULL) OR (matched_other_employee_id <> employee_id))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='chk_face_log_match_only_on_mismatch') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT chk_face_log_match_only_on_mismatch CHECK (((matched_other_employee_id IS NULL) OR (result = 'MISMATCH'::text))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='chk_face_log_no_face_has_no_score') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT chk_face_log_no_face_has_no_score CHECK (((result <> 'NO_FACE_DETECTED'::text) OR (confidence_score IS NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='face_verification_log_confidence_score_check') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT face_verification_log_confidence_score_check CHECK (((confidence_score IS NULL) OR ((confidence_score >= (0)::numeric) AND (confidence_score <= (100)::numeric)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='face_verification_log_duration_ms_check') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT face_verification_log_duration_ms_check CHECK (((duration_ms IS NULL) OR (duration_ms >= 0))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='face_verification_log_result_check') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT face_verification_log_result_check CHECK ((result = ANY (ARRAY['SUCCESS'::text, 'NO_FACE_DETECTED'::text, 'MISMATCH'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='face_verification_log_trigger_context_check') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT face_verification_log_trigger_context_check CHECK ((trigger_context = ANY (ARRAY['STEP_A'::text, 'STEP_1'::text, 'STEP_2'::text, 'LOGIN'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_categories' AND co.conname='chk_field_report_category_deactivation') THEN ALTER TABLE kompasos.field_report_categories ADD CONSTRAINT chk_field_report_category_deactivation CHECK ((is_active OR (deactivated_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_categories' AND co.conname='field_report_categories_code_check') THEN ALTER TABLE kompasos.field_report_categories ADD CONSTRAINT field_report_categories_code_check CHECK (((code = upper(code)) AND (char_length(TRIM(BOTH FROM code)) >= 3))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_categories' AND co.conname='field_report_categories_name_az_check') THEN ALTER TABLE kompasos.field_report_categories ADD CONSTRAINT field_report_categories_name_az_check CHECK ((char_length(TRIM(BOTH FROM name_az)) >= 2)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_categories' AND co.conname='field_report_categories_route_to_role_check') THEN ALTER TABLE kompasos.field_report_categories ADD CONSTRAINT field_report_categories_route_to_role_check CHECK (((route_to_role IS NULL) OR ((route_to_role = upper(route_to_role)) AND (char_length(TRIM(BOTH FROM route_to_role)) >= 2)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_checklist_items' AND co.conname='field_report_checklist_items_item_text_check') THEN ALTER TABLE kompasos.field_report_checklist_items ADD CONSTRAINT field_report_checklist_items_item_text_check CHECK ((char_length(TRIM(BOTH FROM item_text)) >= 3)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_checklist_items' AND co.conname='field_report_checklist_items_position_no_check') THEN ALTER TABLE kompasos.field_report_checklist_items ADD CONSTRAINT field_report_checklist_items_position_no_check CHECK ((position_no >= 1)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_types' AND co.conname='chk_field_report_type_deactivation') THEN ALTER TABLE kompasos.field_report_types ADD CONSTRAINT chk_field_report_type_deactivation CHECK ((is_active OR (deactivated_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_types' AND co.conname='field_report_types_code_check') THEN ALTER TABLE kompasos.field_report_types ADD CONSTRAINT field_report_types_code_check CHECK (((code = upper(code)) AND (char_length(TRIM(BOTH FROM code)) >= 3))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_types' AND co.conname='field_report_types_name_az_check') THEN ALTER TABLE kompasos.field_report_types ADD CONSTRAINT field_report_types_name_az_check CHECK ((char_length(TRIM(BOTH FROM name_az)) >= 2)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='chk_field_report_resolution') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT chk_field_report_resolution CHECK (((status = ANY (ARRAY['SUBMITTED'::text, 'IN_PROGRESS'::text])) OR ((resolved_by IS NOT NULL) AND (resolved_at IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_detail_check') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_detail_check CHECK ((char_length(TRIM(BOTH FROM detail)) >= 5)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_photo_refs_check') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_photo_refs_check CHECK ((NOT (''::text = ANY (photo_refs)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_status_check') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_status_check CHECK ((status = ANY (ARRAY['SUBMITTED'::text, 'IN_PROGRESS'::text, 'RESOLVED'::text, 'DISMISSED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_appeals' AND co.conname='fine_appeals_new_amount_check') THEN ALTER TABLE kompasos.fine_appeals ADD CONSTRAINT fine_appeals_new_amount_check CHECK (((new_amount IS NULL) OR (new_amount >= (0)::numeric))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_appeals' AND co.conname='fine_appeals_reason_check') THEN ALTER TABLE kompasos.fine_appeals ADD CONSTRAINT fine_appeals_reason_check CHECK ((char_length(TRIM(BOTH FROM reason)) >= 10)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_types' AND co.conname='fine_types_standard_amount_check') THEN ALTER TABLE kompasos.fine_types ADD CONSTRAINT fine_types_standard_amount_check CHECK ((standard_amount >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='chk_fine_auto_requires_leave') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT chk_fine_auto_requires_leave CHECK (((source <> 'AUTO_DELAY'::kompasos.fine_source) OR (leave_request_id IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='chk_fine_manual_requires_evidence') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT chk_fine_manual_requires_evidence CHECK (((source <> 'MANUAL_CAMERA'::kompasos.fine_source) OR ((fine_type_id IS NOT NULL) AND (issued_by IS NOT NULL) AND ((photo_evidence_url IS NOT NULL) OR (evidence_drive_file_id IS NOT NULL) OR (evidence_upload_status = 'PENDING'::kompasos.sync_status))))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='chk_fine_published') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT chk_fine_published CHECK ((((status = 'PENDING_REVIEW'::kompasos.fine_status) OR ((published_at IS NOT NULL) AND (appeal_window_closes_at IS NOT NULL)) OR ((status = 'REVERSED'::kompasos.fine_status) AND (published_at IS NULL))) AND ((status <> ALL (ARRAY['PUBLISHED'::kompasos.fine_status, 'REDUCED'::kompasos.fine_status])) OR (source <> 'MANUAL_CAMERA'::kompasos.fine_source) OR (evidence_drive_file_id IS NOT NULL) OR (photo_evidence_url ~~ 'http%'::text)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='chk_fine_reversal') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT chk_fine_reversal CHECK (((status <> 'REVERSED'::kompasos.fine_status) OR ((reversed_by IS NOT NULL) AND (reversal_reason IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_amount_check') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_amount_check CHECK ((amount >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='chk_return_after_request') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT chk_return_after_request CHECK (((actual_return_time IS NULL) OR (actual_return_time >= requested_time))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='chk_verified_complete') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT chk_verified_complete CHECK (((status <> 'VERIFIED'::kompasos.leave_status) OR ((actual_return_time IS NOT NULL) AND (verified_by IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_delay_minutes_check') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_delay_minutes_check CHECK ((delay_minutes >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_requested_minutes_check') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_requested_minutes_check CHECK ((requested_minutes >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_total_minutes_check') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_total_minutes_check CHECK ((total_minutes >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_types' AND co.conname='leave_types_break_kind_check') THEN ALTER TABLE kompasos.leave_types ADD CONSTRAINT leave_types_break_kind_check CHECK (((break_kind IS NULL) OR (break_kind = ANY (ARRAY['LUNCH'::text, 'TEA'::text])))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_types' AND co.conname='leave_types_default_duration_minutes_check') THEN ALTER TABLE kompasos.leave_types ADD CONSTRAINT leave_types_default_duration_minutes_check CHECK ((default_duration_minutes > 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='license_tenants' AND co.conname='chk_tenant_company_contact_email') THEN ALTER TABLE kompasos.license_tenants ADD CONSTRAINT chk_tenant_company_contact_email CHECK ((company_contact_email ~* '^[^@\s]+@[^@\s]+\.[^@\s]+$'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='license_tenants' AND co.conname='license_tenants_grace_period_days_check') THEN ALTER TABLE kompasos.license_tenants ADD CONSTRAINT license_tenants_grace_period_days_check CHECK (((grace_period_days >= 0) AND (grace_period_days <= 30))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='license_tenants' AND co.conname='license_tenants_offline_grace_days_check') THEN ALTER TABLE kompasos.license_tenants ADD CONSTRAINT license_tenants_offline_grace_days_check CHECK (((offline_grace_days >= 7) AND (offline_grace_days <= 14))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='license_tenants' AND co.conname='license_tenants_service_tier_check') THEN ALTER TABLE kompasos.license_tenants ADD CONSTRAINT license_tenants_service_tier_check CHECK ((service_tier = ANY (ARRAY['ESAS'::text, 'TAM'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='chk_override_dual_control') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT chk_override_dual_control CHECK (((status <> 'APPROVED'::kompasos.override_status) OR (approved_by IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='chk_override_not_future') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT chk_override_not_future CHECK ((overridden_time <= (system_time + '00:01:00'::interval))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='chk_override_self_approval') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT chk_override_self_approval CHECK (((approved_by IS NULL) OR (approved_by <> operator_id))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='chk_override_target') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT chk_override_target CHECK ((num_nonnulls(leave_request_id, attendance_record_id) = 1)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='manual_time_overrides_reason_check') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT manual_time_overrides_reason_check CHECK ((char_length(TRIM(BOTH FROM reason)) >= 10)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='monthly_fine_review_batches' AND co.conname='chk_batch_month') THEN ALTER TABLE kompasos.monthly_fine_review_batches ADD CONSTRAINT chk_batch_month CHECK ((review_month ~ '^\d{4}-(0[1-9]|1[0-2])$'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='monthly_fine_review_batches' AND co.conname='monthly_fine_review_batches_total_kept_count_check') THEN ALTER TABLE kompasos.monthly_fine_review_batches ADD CONSTRAINT monthly_fine_review_batches_total_kept_count_check CHECK ((total_kept_count >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='monthly_fine_review_batches' AND co.conname='monthly_fine_review_batches_total_reversed_count_check') THEN ALTER TABLE kompasos.monthly_fine_review_batches ADD CONSTRAINT monthly_fine_review_batches_total_reversed_count_check CHECK ((total_reversed_count >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='notifications' AND co.conname='chk_notifications_email_attempts') THEN ALTER TABLE kompasos.notifications ADD CONSTRAINT chk_notifications_email_attempts CHECK (((email_attempts >= 0) AND (email_attempts <= 20))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='chk_open_shift_cancel') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT chk_open_shift_cancel CHECK ((((status = 'CANCELLED'::text) AND (cancelled_at IS NOT NULL)) OR ((status <> 'CANCELLED'::text) AND (cancelled_by IS NULL) AND (cancelled_at IS NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='chk_open_shift_claim') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT chk_open_shift_claim CHECK ((((status = 'CLAIMED'::text) AND (claimed_by IS NOT NULL) AND (claimed_at IS NOT NULL)) OR ((status <> 'CLAIMED'::text) AND (claimed_by IS NULL) AND (claimed_at IS NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='open_shift_postings_status_check') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT open_shift_postings_status_check CHECK ((status = ANY (ARRAY['OPEN'::text, 'CLAIMED'::text, 'CANCELLED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='chk_overtime_manual_author') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT chk_overtime_manual_author CHECK (((source <> 'MANUAL_HR'::text) OR (recorded_by IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='overtime_log_actual_hours_check') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT overtime_log_actual_hours_check CHECK ((actual_hours >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='overtime_log_hours_over_norm_check') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT overtime_log_hours_over_norm_check CHECK ((hours_over_norm >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='overtime_log_norm_hours_check') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT overtime_log_norm_hours_check CHECK ((norm_hours >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='overtime_log_source_check') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT overtime_log_source_check CHECK ((source = ANY (ARRAY['AUTO_ATTENDANCE'::text, 'MANUAL_HR'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='performance_reviews' AND co.conname='chk_review_not_self') THEN ALTER TABLE kompasos.performance_reviews ADD CONSTRAINT chk_review_not_self CHECK ((employee_id <> reviewer_id)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='performance_reviews' AND co.conname='performance_reviews_overall_score_check') THEN ALTER TABLE kompasos.performance_reviews ADD CONSTRAINT performance_reviews_overall_score_check CHECK (((overall_score IS NULL) OR ((overall_score >= (0)::numeric) AND (overall_score <= (100)::numeric)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='performance_reviews' AND co.conname='performance_reviews_period_check') THEN ALTER TABLE kompasos.performance_reviews ADD CONSTRAINT performance_reviews_period_check CHECK ((period ~ '^\d{4}(-(0[1-9]|1[0-2]|Q[1-4]))?$'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='performance_reviews' AND co.conname='performance_reviews_ratings_json_check') THEN ALTER TABLE kompasos.performance_reviews ADD CONSTRAINT performance_reviews_ratings_json_check CHECK ((jsonb_typeof(ratings_json) = 'object'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='permission_flags' AND co.conname='permission_flags_hardlock_level_check') THEN ALTER TABLE kompasos.permission_flags ADD CONSTRAINT permission_flags_hardlock_level_check CHECK (((hardlock_level >= 0) AND (hardlock_level <= 3))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='plugins' AND co.conname='chk_plugin_approved') THEN ALTER TABLE kompasos.plugins ADD CONSTRAINT chk_plugin_approved CHECK (((status <> 'APPROVED'::kompasos.plugin_status) OR (signature_verified AND (approved_by IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_appeals' AND co.conname='points_appeals_reason_check') THEN ALTER TABLE kompasos.points_appeals ADD CONSTRAINT points_appeals_reason_check CHECK ((char_length(TRIM(BOTH FROM reason)) >= 10)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='pos_permission_thresholds' AND co.conname='chk_pos_threshold_deactivation') THEN ALTER TABLE kompasos.pos_permission_thresholds ADD CONSTRAINT chk_pos_threshold_deactivation CHECK ((is_active OR (deactivated_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='pos_permission_thresholds' AND co.conname='pos_permission_thresholds_max_discount_pct_check') THEN ALTER TABLE kompasos.pos_permission_thresholds ADD CONSTRAINT pos_permission_thresholds_max_discount_pct_check CHECK (((max_discount_pct >= (0)::numeric) AND (max_discount_pct <= (100)::numeric))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='positions' AND co.conname='chk_camera_role_priority') THEN ALTER TABLE kompasos.positions ADD CONSTRAINT chk_camera_role_priority CHECK (((NOT is_camera_type) OR (priority <= 3))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='positions' AND co.conname='chk_positions_priority_range') THEN ALTER TABLE kompasos.positions ADD CONSTRAINT chk_positions_priority_range CHECK (((priority >= 0) AND (priority <= 4))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='registered_devices' AND co.conname='chk_device_active_has_store') THEN ALTER TABLE kompasos.registered_devices ADD CONSTRAINT chk_device_active_has_store CHECK (((status <> 'ACTIVE'::text) OR (store_id IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='registered_devices' AND co.conname='registered_devices_device_type_check') THEN ALTER TABLE kompasos.registered_devices ADD CONSTRAINT registered_devices_device_type_check CHECK ((device_type = ANY (ARRAY['KIOSK'::text, 'ADMIN_PC'::text, 'CAMERA_OPERATOR'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='registered_devices' AND co.conname='registered_devices_status_check') THEN ALTER TABLE kompasos.registered_devices ADD CONSTRAINT registered_devices_status_check CHECK ((status = ANY (ARRAY['PENDING_APPROVAL'::text, 'ACTIVE'::text, 'BLOCKED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='reward_redemptions' AND co.conname='chk_redemption_fulfilled') THEN ALTER TABLE kompasos.reward_redemptions ADD CONSTRAINT chk_redemption_fulfilled CHECK (((status <> 'FULFILLED'::kompasos.redemption_status) OR (fulfilled_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='reward_redemptions' AND co.conname='chk_redemption_reject') THEN ALTER TABLE kompasos.reward_redemptions ADD CONSTRAINT chk_redemption_reject CHECK (((status <> 'REJECTED'::kompasos.redemption_status) OR (char_length(TRIM(BOTH FROM COALESCE(decision_note, ''::text))) >= 10))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='reward_redemptions' AND co.conname='reward_redemptions_points_spent_check') THEN ALTER TABLE kompasos.reward_redemptions ADD CONSTRAINT reward_redemptions_points_spent_check CHECK ((points_spent > 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='rewards' AND co.conname='rewards_cost_points_check') THEN ALTER TABLE kompasos.rewards ADD CONSTRAINT rewards_cost_points_check CHECK ((cost_points > 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sales_transactions' AND co.conname='sales_transactions_gross_amount_check') THEN ALTER TABLE kompasos.sales_transactions ADD CONSTRAINT sales_transactions_gross_amount_check CHECK ((gross_amount >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_assignments' AND co.conname='chk_shift_mode') THEN ALTER TABLE kompasos.shift_assignments ADD CONSTRAINT chk_shift_mode CHECK (((is_off_day AND (work_mode_id IS NULL)) OR ((NOT is_off_day) AND (work_mode_id IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_assignments' AND co.conname='shift_assignments_source_check') THEN ALTER TABLE kompasos.shift_assignments ADD CONSTRAINT shift_assignments_source_check CHECK ((source = ANY (ARRAY['ADMIN_MATRIX'::text, 'SHIFT_SWAP'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_handoff_notes' AND co.conname='chk_handoff_ack') THEN ALTER TABLE kompasos.shift_handoff_notes ADD CONSTRAINT chk_handoff_ack CHECK ((((acknowledged_by IS NULL) AND (acknowledged_at IS NULL)) OR ((acknowledged_by IS NOT NULL) AND (acknowledged_at IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_handoff_notes' AND co.conname='shift_handoff_notes_note_check') THEN ALTER TABLE kompasos.shift_handoff_notes ADD CONSTRAINT shift_handoff_notes_note_check CHECK ((char_length(TRIM(BOTH FROM note)) >= 1)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_swap_requests' AND co.conname='chk_swap_decision') THEN ALTER TABLE kompasos.shift_swap_requests ADD CONSTRAINT chk_swap_decision CHECK ((((status = 'PENDING_APPROVAL'::kompasos.shift_swap_status) AND (decided_by IS NULL)) OR ((status <> 'PENDING_APPROVAL'::kompasos.shift_swap_status) AND (decided_by IS NOT NULL)))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_swap_requests' AND co.conname='shift_swap_requests_reason_check') THEN ALTER TABLE kompasos.shift_swap_requests ADD CONSTRAINT shift_swap_requests_reason_check CHECK ((char_length(TRIM(BOTH FROM reason)) >= 5)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='staffing_pattern_suggestions' AND co.conname='chk_staffing_campaign_adjusted_nonneg') THEN ALTER TABLE kompasos.staffing_pattern_suggestions ADD CONSTRAINT chk_staffing_campaign_adjusted_nonneg CHECK (((campaign_adjusted_headcount IS NULL) OR (campaign_adjusted_headcount >= (0)::numeric))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='staffing_pattern_suggestions' AND co.conname='staffing_pattern_suggestions_avg_historical_headcount_check') THEN ALTER TABLE kompasos.staffing_pattern_suggestions ADD CONSTRAINT staffing_pattern_suggestions_avg_historical_headcount_check CHECK ((avg_historical_headcount >= (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='staffing_pattern_suggestions' AND co.conname='staffing_pattern_suggestions_based_on_weeks_check') THEN ALTER TABLE kompasos.staffing_pattern_suggestions ADD CONSTRAINT staffing_pattern_suggestions_based_on_weeks_check CHECK ((based_on_weeks > 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='staffing_pattern_suggestions' AND co.conname='staffing_pattern_suggestions_weekday_check') THEN ALTER TABLE kompasos.staffing_pattern_suggestions ADD CONSTRAINT staffing_pattern_suggestions_weekday_check CHECK (((weekday >= 1) AND (weekday <= 7))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_face_throttle' AND co.conname='store_face_throttle_machine_key_check') THEN ALTER TABLE kompasos.store_face_throttle ADD CONSTRAINT store_face_throttle_machine_key_check CHECK ((machine_key ~ '^[0-9a-f]{64}$'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_pin_throttle' AND co.conname='store_pin_throttle_machine_key_check') THEN ALTER TABLE kompasos.store_pin_throttle ADD CONSTRAINT store_pin_throttle_machine_key_check CHECK ((machine_key ~ '^[0-9a-f]{64}$'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_templates' AND co.conname='chk_store_template_deactivation') THEN ALTER TABLE kompasos.store_templates ADD CONSTRAINT chk_store_template_deactivation CHECK ((is_active OR (deactivated_at IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_templates' AND co.conname='store_templates_config_snapshot_check') THEN ALTER TABLE kompasos.store_templates ADD CONSTRAINT store_templates_config_snapshot_check CHECK (((jsonb_typeof(config_snapshot) = 'object'::text) AND (config_snapshot <> '{}'::jsonb))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_templates' AND co.conname='store_templates_name_check') THEN ALTER TABLE kompasos.store_templates ADD CONSTRAINT store_templates_name_check CHECK ((char_length(TRIM(BOTH FROM name)) >= 2)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sync_conflicts' AND co.conname='sync_conflicts_resolution_check') THEN ALTER TABLE kompasos.sync_conflicts ADD CONSTRAINT sync_conflicts_resolution_check CHECK ((resolution = ANY (ARRAY['KEPT_LOCAL'::text, 'KEPT_REMOTE'::text, 'MERGED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='system_limits' AND co.conname='system_limits_value_type_check') THEN ALTER TABLE kompasos.system_limits ADD CONSTRAINT system_limits_value_type_check CHECK ((value_type = ANY (ARRAY['INTEGER'::text, 'DECIMAL'::text, 'BOOLEAN'::text, 'TEXT'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='task_evidence' AND co.conname='task_evidence_file_size_check') THEN ALTER TABLE kompasos.task_evidence ADD CONSTRAINT task_evidence_file_size_check CHECK (((file_size IS NULL) OR (file_size <= 5242880))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='task_evidence' AND co.conname='task_evidence_mime_type_check') THEN ALTER TABLE kompasos.task_evidence ADD CONSTRAINT task_evidence_mime_type_check CHECK ((mime_type = ANY (ARRAY['image/jpeg'::text, 'image/png'::text, 'image/webp'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tasks' AND co.conname='chk_task_reject') THEN ALTER TABLE kompasos.tasks ADD CONSTRAINT chk_task_reject CHECK (((status <> 'REJECTED'::kompasos.task_status) OR (reject_reason IS NOT NULL))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tasks' AND co.conname='tasks_priority_check') THEN ALTER TABLE kompasos.tasks ADD CONSTRAINT tasks_priority_check CHECK ((priority = ANY (ARRAY['LOW'::text, 'NORMAL'::text, 'HIGH'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tasks' AND co.conname='tasks_source_check') THEN ALTER TABLE kompasos.tasks ADD CONSTRAINT tasks_source_check CHECK ((source = ANY (ARRAY['ASSIGNED'::text, 'EMPLOYEE_SELF_CORRECTION'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_branding' AND co.conname='tenant_branding_accent_color_check') THEN ALTER TABLE kompasos.tenant_branding ADD CONSTRAINT tenant_branding_accent_color_check CHECK (((accent_color IS NULL) OR (accent_color ~ '^#[0-9A-Fa-f]{6}$'::text))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_branding' AND co.conname='tenant_branding_company_name_check') THEN ALTER TABLE kompasos.tenant_branding ADD CONSTRAINT tenant_branding_company_name_check CHECK ((char_length(company_name) <= 80)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_branding' AND co.conname='tenant_branding_logo_png_check') THEN ALTER TABLE kompasos.tenant_branding ADD CONSTRAINT tenant_branding_logo_png_check CHECK (((logo_png IS NULL) OR (octet_length(logo_png) <= 262144))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_check_ins' AND co.conname='tenant_check_ins_active_users_check') THEN ALTER TABLE kompasos.tenant_check_ins ADD CONSTRAINT tenant_check_ins_active_users_check CHECK ((active_users >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_check_ins' AND co.conname='tenant_check_ins_erp_server_count_check') THEN ALTER TABLE kompasos.tenant_check_ins ADD CONSTRAINT tenant_check_ins_erp_server_count_check CHECK ((erp_server_count >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_check_ins' AND co.conname='tenant_check_ins_pending_sync_count_check') THEN ALTER TABLE kompasos.tenant_check_ins ADD CONSTRAINT tenant_check_ins_pending_sync_count_check CHECK ((pending_sync_count >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_check_ins' AND co.conname='tenant_check_ins_store_count_check') THEN ALTER TABLE kompasos.tenant_check_ins ADD CONSTRAINT tenant_check_ins_store_count_check CHECK ((store_count >= 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='user_preferences' AND co.conname='chk_dashboard_layout_is_array') THEN ALTER TABLE kompasos.user_preferences ADD CONSTRAINT chk_dashboard_layout_is_array CHECK (((dashboard_layout IS NULL) OR (jsonb_typeof(dashboard_layout) = 'array'::text))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='user_preferences' AND co.conname='user_preferences_language_check') THEN ALTER TABLE kompasos.user_preferences ADD CONSTRAINT user_preferences_language_check CHECK ((language = 'az'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='webhook_endpoints' AND co.conname='webhook_endpoints_event_type_check') THEN ALTER TABLE kompasos.webhook_endpoints ADD CONSTRAINT webhook_endpoints_event_type_check CHECK (((event_type = upper(event_type)) AND (char_length(TRIM(BOTH FROM event_type)) >= 3))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='webhook_endpoints' AND co.conname='webhook_endpoints_target_url_check') THEN ALTER TABLE kompasos.webhook_endpoints ADD CONSTRAINT webhook_endpoints_target_url_check CHECK ((char_length(TRIM(BOTH FROM target_url)) >= 8)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='whats_new_entries' AND co.conname='whats_new_entries_body_az_check') THEN ALTER TABLE kompasos.whats_new_entries ADD CONSTRAINT whats_new_entries_body_az_check CHECK ((char_length(TRIM(BOTH FROM body_az)) >= 10)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='whats_new_entries' AND co.conname='whats_new_entries_title_az_check') THEN ALTER TABLE kompasos.whats_new_entries ADD CONSTRAINT whats_new_entries_title_az_check CHECK ((char_length(TRIM(BOTH FROM title_az)) >= 3)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='whats_new_entries' AND co.conname='whats_new_entries_version_label_check') THEN ALTER TABLE kompasos.whats_new_entries ADD CONSTRAINT whats_new_entries_version_label_check CHECK (((char_length(TRIM(BOTH FROM version_label)) >= 1) AND (char_length(TRIM(BOTH FROM version_label)) <= 40))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='crash_reports' AND co.conname='crash_reports_occurrence_count_check') THEN ALTER TABLE vendor.crash_reports ADD CONSTRAINT crash_reports_occurrence_count_check CHECK ((occurrence_count > 0)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='support_tickets' AND co.conname='support_tickets_message_check') THEN ALTER TABLE vendor.support_tickets ADD CONSTRAINT support_tickets_message_check CHECK ((btrim(message) <> ''::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='support_tickets' AND co.conname='support_tickets_status_check') THEN ALTER TABLE vendor.support_tickets ADD CONSTRAINT support_tickets_status_check CHECK ((status = ANY (ARRAY['OPEN'::text, 'ANSWERED'::text, 'CLOSED'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenant_payments' AND co.conname='chk_payment_period') THEN ALTER TABLE vendor.tenant_payments ADD CONSTRAINT chk_payment_period CHECK ((period_end >= period_start)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenant_payments' AND co.conname='tenant_payments_amount_check') THEN ALTER TABLE vendor.tenant_payments ADD CONSTRAINT tenant_payments_amount_check CHECK ((amount <> (0)::numeric)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenant_payments' AND co.conname='tenant_payments_currency_check') THEN ALTER TABLE vendor.tenant_payments ADD CONSTRAINT tenant_payments_currency_check CHECK ((char_length(currency) = 3)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenants' AND co.conname='tenants_contact_email_check') THEN ALTER TABLE vendor.tenants ADD CONSTRAINT tenants_contact_email_check CHECK (((contact_email IS NULL) OR (contact_email ~* '^[^@\s]+@[^@\s]+\.[^@\s]+$'::text))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenants' AND co.conname='tenants_status_check') THEN ALTER TABLE vendor.tenants ADD CONSTRAINT tenants_status_check CHECK ((status = ANY (ARRAY['AKTIV'::text, 'ODENIS_GOZLENILIR'::text, 'DEAKTIV'::text]))); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='vendor_accounts' AND co.conname='vendor_accounts_email_check') THEN ALTER TABLE vendor.vendor_accounts ADD CONSTRAINT vendor_accounts_email_check CHECK ((email ~* '^[^@\s]+@[^@\s]+\.[^@\s]+$'::text)); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcement_targets' AND co.conname='announcement_targets_store_id_fkey') THEN ALTER TABLE kompasos.announcement_targets ADD CONSTRAINT announcement_targets_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcement_targets' AND co.conname='announcement_targets_tenant_id_announcement_id_fkey') THEN ALTER TABLE kompasos.announcement_targets ADD CONSTRAINT announcement_targets_tenant_id_announcement_id_fkey FOREIGN KEY (tenant_id, announcement_id) REFERENCES kompasos.announcements(tenant_id, id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcement_targets' AND co.conname='announcement_targets_tenant_id_fkey') THEN ALTER TABLE kompasos.announcement_targets ADD CONSTRAINT announcement_targets_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcements' AND co.conname='announcements_created_by_fkey') THEN ALTER TABLE kompasos.announcements ADD CONSTRAINT announcements_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcements' AND co.conname='announcements_deactivated_by_fkey') THEN ALTER TABLE kompasos.announcements ADD CONSTRAINT announcements_deactivated_by_fkey FOREIGN KEY (deactivated_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='announcements' AND co.conname='announcements_tenant_id_fkey') THEN ALTER TABLE kompasos.announcements ADD CONSTRAINT announcements_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='annual_leave_balances_employee_id_fkey') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT annual_leave_balances_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='annual_leave_balances_tenant_id_fkey') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT annual_leave_balances_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_balances' AND co.conname='annual_leave_balances_updated_by_fkey') THEN ALTER TABLE kompasos.annual_leave_balances ADD CONSTRAINT annual_leave_balances_updated_by_fkey FOREIGN KEY (updated_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_requests' AND co.conname='annual_leave_requests_approved_by_fkey') THEN ALTER TABLE kompasos.annual_leave_requests ADD CONSTRAINT annual_leave_requests_approved_by_fkey FOREIGN KEY (approved_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_requests' AND co.conname='annual_leave_requests_employee_id_fkey') THEN ALTER TABLE kompasos.annual_leave_requests ADD CONSTRAINT annual_leave_requests_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='annual_leave_requests' AND co.conname='annual_leave_requests_tenant_id_fkey') THEN ALTER TABLE kompasos.annual_leave_requests ADD CONSTRAINT annual_leave_requests_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_scheduled_job_runs' AND co.conname='app_scheduled_job_runs_tenant_id_fkey') THEN ALTER TABLE kompasos.app_scheduled_job_runs ADD CONSTRAINT app_scheduled_job_runs_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_version_tenant_targets' AND co.conname='app_version_tenant_targets_set_by_fkey') THEN ALTER TABLE kompasos.app_version_tenant_targets ADD CONSTRAINT app_version_tenant_targets_set_by_fkey FOREIGN KEY (set_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_version_tenant_targets' AND co.conname='app_version_tenant_targets_target_version_id_fkey') THEN ALTER TABLE kompasos.app_version_tenant_targets ADD CONSTRAINT app_version_tenant_targets_target_version_id_fkey FOREIGN KEY (target_version_id) REFERENCES kompasos.app_versions(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='app_version_tenant_targets' AND co.conname='app_version_tenant_targets_tenant_id_fkey') THEN ALTER TABLE kompasos.app_version_tenant_targets ADD CONSTRAINT app_version_tenant_targets_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='attendance_records_employee_id_fkey') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT attendance_records_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='attendance_records_escalation_resolved_by_fkey') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT attendance_records_escalation_resolved_by_fkey FOREIGN KEY (escalation_resolved_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='attendance_records_store_id_fkey') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT attendance_records_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='attendance_records_tenant_id_fkey') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT attendance_records_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attendance_records' AND co.conname='attendance_records_verified_by_fkey') THEN ALTER TABLE kompasos.attendance_records ADD CONSTRAINT attendance_records_verified_by_fkey FOREIGN KEY (verified_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attrition_risk_scores' AND co.conname='attrition_risk_scores_employee_id_fkey') THEN ALTER TABLE kompasos.attrition_risk_scores ADD CONSTRAINT attrition_risk_scores_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='attrition_risk_scores' AND co.conname='attrition_risk_scores_tenant_id_fkey') THEN ALTER TABLE kompasos.attrition_risk_scores ADD CONSTRAINT attrition_risk_scores_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='audit_logs' AND co.conname='audit_logs_actor_id_fkey') THEN ALTER TABLE kompasos.audit_logs ADD CONSTRAINT audit_logs_actor_id_fkey FOREIGN KEY (actor_id) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='auth_sessions' AND co.conname='auth_sessions_revoked_by_fkey') THEN ALTER TABLE kompasos.auth_sessions ADD CONSTRAINT auth_sessions_revoked_by_fkey FOREIGN KEY (revoked_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='auth_sessions' AND co.conname='auth_sessions_tenant_id_fkey') THEN ALTER TABLE kompasos.auth_sessions ADD CONSTRAINT auth_sessions_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='auth_sessions' AND co.conname='auth_sessions_user_id_fkey') THEN ALTER TABLE kompasos.auth_sessions ADD CONSTRAINT auth_sessions_user_id_fkey FOREIGN KEY (user_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='backup_records' AND co.conname='backup_records_restored_by_fkey') THEN ALTER TABLE kompasos.backup_records ADD CONSTRAINT backup_records_restored_by_fkey FOREIGN KEY (restored_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='backup_records' AND co.conname='backup_records_tenant_id_fkey') THEN ALTER TABLE kompasos.backup_records ADD CONSTRAINT backup_records_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_grants' AND co.conname='break_glass_grants_approved_by_fkey') THEN ALTER TABLE kompasos.break_glass_grants ADD CONSTRAINT break_glass_grants_approved_by_fkey FOREIGN KEY (approved_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_grants' AND co.conname='break_glass_grants_requested_by_fkey') THEN ALTER TABLE kompasos.break_glass_grants ADD CONSTRAINT break_glass_grants_requested_by_fkey FOREIGN KEY (requested_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_grants' AND co.conname='break_glass_grants_revoked_by_fkey') THEN ALTER TABLE kompasos.break_glass_grants ADD CONSTRAINT break_glass_grants_revoked_by_fkey FOREIGN KEY (revoked_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_grants' AND co.conname='break_glass_grants_tenant_id_fkey') THEN ALTER TABLE kompasos.break_glass_grants ADD CONSTRAINT break_glass_grants_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_trustees' AND co.conname='break_glass_trustees_designated_by_fkey') THEN ALTER TABLE kompasos.break_glass_trustees ADD CONSTRAINT break_glass_trustees_designated_by_fkey FOREIGN KEY (designated_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_trustees' AND co.conname='break_glass_trustees_employee_id_fkey') THEN ALTER TABLE kompasos.break_glass_trustees ADD CONSTRAINT break_glass_trustees_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_trustees' AND co.conname='break_glass_trustees_revoked_by_fkey') THEN ALTER TABLE kompasos.break_glass_trustees ADD CONSTRAINT break_glass_trustees_revoked_by_fkey FOREIGN KEY (revoked_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='break_glass_trustees' AND co.conname='break_glass_trustees_tenant_id_fkey') THEN ALTER TABLE kompasos.break_glass_trustees ADD CONSTRAINT break_glass_trustees_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='bulk_import_log' AND co.conname='bulk_import_log_performed_by_fkey') THEN ALTER TABLE kompasos.bulk_import_log ADD CONSTRAINT bulk_import_log_performed_by_fkey FOREIGN KEY (performed_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='bulk_import_log' AND co.conname='bulk_import_log_tenant_id_fkey') THEN ALTER TABLE kompasos.bulk_import_log ADD CONSTRAINT bulk_import_log_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='camera_operator_store_assignment' AND co.conname='camera_operator_store_assignment_assigned_by_fkey') THEN ALTER TABLE kompasos.camera_operator_store_assignment ADD CONSTRAINT camera_operator_store_assignment_assigned_by_fkey FOREIGN KEY (assigned_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='camera_operator_store_assignment' AND co.conname='camera_operator_store_assignment_operator_id_fkey') THEN ALTER TABLE kompasos.camera_operator_store_assignment ADD CONSTRAINT camera_operator_store_assignment_operator_id_fkey FOREIGN KEY (operator_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='camera_operator_store_assignment' AND co.conname='camera_operator_store_assignment_store_id_fkey') THEN ALTER TABLE kompasos.camera_operator_store_assignment ADD CONSTRAINT camera_operator_store_assignment_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='campaign_periods' AND co.conname='campaign_periods_created_by_fkey') THEN ALTER TABLE kompasos.campaign_periods ADD CONSTRAINT campaign_periods_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='campaign_periods' AND co.conname='campaign_periods_tenant_id_fkey') THEN ALTER TABLE kompasos.campaign_periods ADD CONSTRAINT campaign_periods_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='checklist_item_templates' AND co.conname='checklist_item_templates_tenant_id_fkey') THEN ALTER TABLE kompasos.checklist_item_templates ADD CONSTRAINT checklist_item_templates_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_attendance_sheet_lines' AND co.conname='daily_attendance_sheet_lines_employee_id_fkey') THEN ALTER TABLE kompasos.daily_attendance_sheet_lines ADD CONSTRAINT daily_attendance_sheet_lines_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_attendance_sheet_lines' AND co.conname='daily_attendance_sheet_lines_sheet_id_fkey') THEN ALTER TABLE kompasos.daily_attendance_sheet_lines ADD CONSTRAINT daily_attendance_sheet_lines_sheet_id_fkey FOREIGN KEY (sheet_id) REFERENCES kompasos.daily_attendance_sheets(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_attendance_sheets' AND co.conname='daily_attendance_sheets_confirmed_by_fkey') THEN ALTER TABLE kompasos.daily_attendance_sheets ADD CONSTRAINT daily_attendance_sheets_confirmed_by_fkey FOREIGN KEY (confirmed_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_attendance_sheets' AND co.conname='daily_attendance_sheets_store_id_fkey') THEN ALTER TABLE kompasos.daily_attendance_sheets ADD CONSTRAINT daily_attendance_sheets_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_attendance_sheets' AND co.conname='daily_attendance_sheets_tenant_id_fkey') THEN ALTER TABLE kompasos.daily_attendance_sheets ADD CONSTRAINT daily_attendance_sheets_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_break_usage' AND co.conname='daily_break_usage_employee_id_fkey') THEN ALTER TABLE kompasos.daily_break_usage ADD CONSTRAINT daily_break_usage_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='daily_break_usage' AND co.conname='daily_break_usage_tenant_id_fkey') THEN ALTER TABLE kompasos.daily_break_usage ADD CONSTRAINT daily_break_usage_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='db_migration_events' AND co.conname='db_migration_events_initiated_by_fkey') THEN ALTER TABLE kompasos.db_migration_events ADD CONSTRAINT db_migration_events_initiated_by_fkey FOREIGN KEY (initiated_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='db_migration_events' AND co.conname='db_migration_events_tenant_id_fkey') THEN ALTER TABLE kompasos.db_migration_events ADD CONSTRAINT db_migration_events_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_connections' AND co.conname='drive_connections_connected_by_fkey') THEN ALTER TABLE kompasos.drive_connections ADD CONSTRAINT drive_connections_connected_by_fkey FOREIGN KEY (connected_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_connections' AND co.conname='drive_connections_tenant_id_fkey') THEN ALTER TABLE kompasos.drive_connections ADD CONSTRAINT drive_connections_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_folder_cache' AND co.conname='drive_folder_cache_drive_connection_id_fkey') THEN ALTER TABLE kompasos.drive_folder_cache ADD CONSTRAINT drive_folder_cache_drive_connection_id_fkey FOREIGN KEY (drive_connection_id) REFERENCES kompasos.drive_connections(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_folder_cache' AND co.conname='drive_folder_cache_store_id_fkey') THEN ALTER TABLE kompasos.drive_folder_cache ADD CONSTRAINT drive_folder_cache_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='drive_folder_cache' AND co.conname='drive_folder_cache_tenant_id_fkey') THEN ALTER TABLE kompasos.drive_folder_cache ADD CONSTRAINT drive_folder_cache_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_behavior_baseline' AND co.conname='employee_behavior_baseline_employee_id_fkey') THEN ALTER TABLE kompasos.employee_behavior_baseline ADD CONSTRAINT employee_behavior_baseline_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_behavior_baseline' AND co.conname='employee_behavior_baseline_tenant_id_fkey') THEN ALTER TABLE kompasos.employee_behavior_baseline ADD CONSTRAINT employee_behavior_baseline_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_documents' AND co.conname='employee_documents_deactivated_by_fkey') THEN ALTER TABLE kompasos.employee_documents ADD CONSTRAINT employee_documents_deactivated_by_fkey FOREIGN KEY (deactivated_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_documents' AND co.conname='employee_documents_employee_id_fkey') THEN ALTER TABLE kompasos.employee_documents ADD CONSTRAINT employee_documents_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_documents' AND co.conname='employee_documents_tenant_id_fkey') THEN ALTER TABLE kompasos.employee_documents ADD CONSTRAINT employee_documents_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_documents' AND co.conname='employee_documents_uploaded_by_fkey') THEN ALTER TABLE kompasos.employee_documents ADD CONSTRAINT employee_documents_uploaded_by_fkey FOREIGN KEY (uploaded_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklist_items' AND co.conname='employee_offboarding_checklist_item_tenant_id_checklist_id_fkey') THEN ALTER TABLE kompasos.employee_offboarding_checklist_items ADD CONSTRAINT employee_offboarding_checklist_item_tenant_id_checklist_id_fkey FOREIGN KEY (tenant_id, checklist_id) REFERENCES kompasos.employee_offboarding_checklists(tenant_id, id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklist_items' AND co.conname='employee_offboarding_checklist_items_tenant_id_fkey') THEN ALTER TABLE kompasos.employee_offboarding_checklist_items ADD CONSTRAINT employee_offboarding_checklist_items_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklists' AND co.conname='employee_offboarding_checklists_completed_by_fkey') THEN ALTER TABLE kompasos.employee_offboarding_checklists ADD CONSTRAINT employee_offboarding_checklists_completed_by_fkey FOREIGN KEY (completed_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklists' AND co.conname='employee_offboarding_checklists_employee_id_fkey') THEN ALTER TABLE kompasos.employee_offboarding_checklists ADD CONSTRAINT employee_offboarding_checklists_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklists' AND co.conname='employee_offboarding_checklists_initiated_by_fkey') THEN ALTER TABLE kompasos.employee_offboarding_checklists ADD CONSTRAINT employee_offboarding_checklists_initiated_by_fkey FOREIGN KEY (initiated_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_offboarding_checklists' AND co.conname='employee_offboarding_checklists_tenant_id_fkey') THEN ALTER TABLE kompasos.employee_offboarding_checklists ADD CONSTRAINT employee_offboarding_checklists_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='employee_transfer_requests_decided_by_fkey') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT employee_transfer_requests_decided_by_fkey FOREIGN KEY (decided_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='employee_transfer_requests_employee_id_fkey') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT employee_transfer_requests_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='employee_transfer_requests_from_store_id_fkey') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT employee_transfer_requests_from_store_id_fkey FOREIGN KEY (from_store_id) REFERENCES kompasos.stores(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='employee_transfer_requests_requested_by_fkey') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT employee_transfer_requests_requested_by_fkey FOREIGN KEY (requested_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='employee_transfer_requests_tenant_id_fkey') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT employee_transfer_requests_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employee_transfer_requests' AND co.conname='employee_transfer_requests_to_store_id_fkey') THEN ALTER TABLE kompasos.employee_transfer_requests ADD CONSTRAINT employee_transfer_requests_to_store_id_fkey FOREIGN KEY (to_store_id) REFERENCES kompasos.stores(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='employees_position_id_fkey') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT employees_position_id_fkey FOREIGN KEY (position_id) REFERENCES kompasos.positions(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='employees_referred_by_employee_id_fkey') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT employees_referred_by_employee_id_fkey FOREIGN KEY (referred_by_employee_id) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='employees_store_id_fkey') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT employees_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='employees' AND co.conname='employees_tenant_id_fkey') THEN ALTER TABLE kompasos.employees ADD CONSTRAINT employees_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_server_config_backups' AND co.conname='erp_server_config_backups_backed_up_by_fkey') THEN ALTER TABLE kompasos.erp_server_config_backups ADD CONSTRAINT erp_server_config_backups_backed_up_by_fkey FOREIGN KEY (backed_up_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_server_config_backups' AND co.conname='erp_server_config_backups_server_id_fkey') THEN ALTER TABLE kompasos.erp_server_config_backups ADD CONSTRAINT erp_server_config_backups_server_id_fkey FOREIGN KEY (server_id) REFERENCES kompasos.erp_servers(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_servers' AND co.conname='erp_servers_created_by_fkey') THEN ALTER TABLE kompasos.erp_servers ADD CONSTRAINT erp_servers_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='erp_servers' AND co.conname='erp_servers_tenant_id_fkey') THEN ALTER TABLE kompasos.erp_servers ADD CONSTRAINT erp_servers_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exception_sources' AND co.conname='exception_sources_tenant_id_fkey') THEN ALTER TABLE kompasos.exception_sources ADD CONSTRAINT exception_sources_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_employee_id_fkey') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_reviewed_by_fkey') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_reviewed_by_fkey FOREIGN KEY (reviewed_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_source_fkey') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_source_fkey FOREIGN KEY (source) REFERENCES kompasos.exception_sources(code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_store_id_fkey') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='exceptions' AND co.conname='exceptions_tenant_id_fkey') THEN ALTER TABLE kompasos.exceptions ADD CONSTRAINT exceptions_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='executive_digest_config' AND co.conname='executive_digest_config_created_by_fkey') THEN ALTER TABLE kompasos.executive_digest_config ADD CONSTRAINT executive_digest_config_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='executive_digest_config' AND co.conname='executive_digest_config_tenant_id_fkey') THEN ALTER TABLE kompasos.executive_digest_config ADD CONSTRAINT executive_digest_config_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='export_manual_corrections' AND co.conname='export_manual_corrections_corrected_by_fkey') THEN ALTER TABLE kompasos.export_manual_corrections ADD CONSTRAINT export_manual_corrections_corrected_by_fkey FOREIGN KEY (corrected_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='export_manual_corrections' AND co.conname='export_manual_corrections_employee_id_fkey') THEN ALTER TABLE kompasos.export_manual_corrections ADD CONSTRAINT export_manual_corrections_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='export_manual_corrections' AND co.conname='export_manual_corrections_tenant_id_fkey') THEN ALTER TABLE kompasos.export_manual_corrections ADD CONSTRAINT export_manual_corrections_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_exemptions' AND co.conname='face_control_exemptions_employee_id_fkey') THEN ALTER TABLE kompasos.face_control_exemptions ADD CONSTRAINT face_control_exemptions_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_exemptions' AND co.conname='face_control_exemptions_granted_by_fkey') THEN ALTER TABLE kompasos.face_control_exemptions ADD CONSTRAINT face_control_exemptions_granted_by_fkey FOREIGN KEY (granted_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_exemptions' AND co.conname='face_control_exemptions_revoked_by_fkey') THEN ALTER TABLE kompasos.face_control_exemptions ADD CONSTRAINT face_control_exemptions_revoked_by_fkey FOREIGN KEY (revoked_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_exemptions' AND co.conname='face_control_exemptions_tenant_id_fkey') THEN ALTER TABLE kompasos.face_control_exemptions ADD CONSTRAINT face_control_exemptions_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_store_scope' AND co.conname='face_control_store_scope_added_by_fkey') THEN ALTER TABLE kompasos.face_control_store_scope ADD CONSTRAINT face_control_store_scope_added_by_fkey FOREIGN KEY (added_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_store_scope' AND co.conname='face_control_store_scope_deactivated_by_fkey') THEN ALTER TABLE kompasos.face_control_store_scope ADD CONSTRAINT face_control_store_scope_deactivated_by_fkey FOREIGN KEY (deactivated_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_store_scope' AND co.conname='face_control_store_scope_store_id_fkey') THEN ALTER TABLE kompasos.face_control_store_scope ADD CONSTRAINT face_control_store_scope_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_control_store_scope' AND co.conname='face_control_store_scope_tenant_id_fkey') THEN ALTER TABLE kompasos.face_control_store_scope ADD CONSTRAINT face_control_store_scope_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_embedding_history' AND co.conname='face_embedding_history_archived_by_fkey') THEN ALTER TABLE kompasos.face_embedding_history ADD CONSTRAINT face_embedding_history_archived_by_fkey FOREIGN KEY (archived_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_embedding_history' AND co.conname='face_embedding_history_employee_id_fkey') THEN ALTER TABLE kompasos.face_embedding_history ADD CONSTRAINT face_embedding_history_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_embedding_history' AND co.conname='face_embedding_history_tenant_id_fkey') THEN ALTER TABLE kompasos.face_embedding_history ADD CONSTRAINT face_embedding_history_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='face_verification_log_employee_id_fkey') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT face_verification_log_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='face_verification_log_matched_other_employee_id_fkey') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT face_verification_log_matched_other_employee_id_fkey FOREIGN KEY (matched_other_employee_id) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='face_verification_log_store_id_fkey') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT face_verification_log_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='face_verification_log' AND co.conname='face_verification_log_tenant_id_fkey') THEN ALTER TABLE kompasos.face_verification_log ADD CONSTRAINT face_verification_log_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='feature_toggles' AND co.conname='feature_toggles_changed_by_fkey') THEN ALTER TABLE kompasos.feature_toggles ADD CONSTRAINT feature_toggles_changed_by_fkey FOREIGN KEY (changed_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='feature_toggles' AND co.conname='feature_toggles_tenant_id_fkey') THEN ALTER TABLE kompasos.feature_toggles ADD CONSTRAINT feature_toggles_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_categories' AND co.conname='field_report_categories_report_type_fkey') THEN ALTER TABLE kompasos.field_report_categories ADD CONSTRAINT field_report_categories_report_type_fkey FOREIGN KEY (report_type) REFERENCES kompasos.field_report_types(code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_categories' AND co.conname='field_report_categories_tenant_id_fkey') THEN ALTER TABLE kompasos.field_report_categories ADD CONSTRAINT field_report_categories_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_checklist_items' AND co.conname='field_report_checklist_items_tenant_id_fkey') THEN ALTER TABLE kompasos.field_report_checklist_items ADD CONSTRAINT field_report_checklist_items_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_checklist_items' AND co.conname='field_report_checklist_items_tenant_id_report_id_fkey') THEN ALTER TABLE kompasos.field_report_checklist_items ADD CONSTRAINT field_report_checklist_items_tenant_id_report_id_fkey FOREIGN KEY (tenant_id, report_id) REFERENCES kompasos.field_reports(tenant_id, id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_report_types' AND co.conname='field_report_types_tenant_id_fkey') THEN ALTER TABLE kompasos.field_report_types ADD CONSTRAINT field_report_types_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_reported_by_fkey') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_reported_by_fkey FOREIGN KEY (reported_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_resolved_by_fkey') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_resolved_by_fkey FOREIGN KEY (resolved_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_store_id_fkey') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_tenant_id_fkey') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_type_category_fkey') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_type_category_fkey FOREIGN KEY (type, category) REFERENCES kompasos.field_report_categories(report_type, code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='field_reports' AND co.conname='field_reports_type_fkey') THEN ALTER TABLE kompasos.field_reports ADD CONSTRAINT field_reports_type_fkey FOREIGN KEY (type) REFERENCES kompasos.field_report_types(code); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_appeals' AND co.conname='fine_appeals_decided_by_fkey') THEN ALTER TABLE kompasos.fine_appeals ADD CONSTRAINT fine_appeals_decided_by_fkey FOREIGN KEY (decided_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_appeals' AND co.conname='fine_appeals_employee_id_fkey') THEN ALTER TABLE kompasos.fine_appeals ADD CONSTRAINT fine_appeals_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_appeals' AND co.conname='fine_appeals_fine_id_fkey') THEN ALTER TABLE kompasos.fine_appeals ADD CONSTRAINT fine_appeals_fine_id_fkey FOREIGN KEY (fine_id) REFERENCES kompasos.fines(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_appeals' AND co.conname='fine_appeals_tenant_id_fkey') THEN ALTER TABLE kompasos.fine_appeals ADD CONSTRAINT fine_appeals_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_types' AND co.conname='fine_types_created_by_fkey') THEN ALTER TABLE kompasos.fine_types ADD CONSTRAINT fine_types_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fine_types' AND co.conname='fine_types_tenant_id_fkey') THEN ALTER TABLE kompasos.fine_types ADD CONSTRAINT fine_types_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_employee_id_fkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) DEFERRABLE INITIALLY DEFERRED; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_evidence_drive_connection_id_fkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_evidence_drive_connection_id_fkey FOREIGN KEY (evidence_drive_connection_id) REFERENCES kompasos.drive_connections(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_fine_type_id_fkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_fine_type_id_fkey FOREIGN KEY (fine_type_id) REFERENCES kompasos.fine_types(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_issued_by_fkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_issued_by_fkey FOREIGN KEY (issued_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_leave_request_id_fkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_leave_request_id_fkey FOREIGN KEY (leave_request_id) REFERENCES kompasos.leave_requests(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_reversed_by_fkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_reversed_by_fkey FOREIGN KEY (reversed_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_reviewed_by_fkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_reviewed_by_fkey FOREIGN KEY (reviewed_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_store_id_fkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fines_tenant_id_fkey') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fines_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='fines' AND co.conname='fk_fines_review_batch') THEN ALTER TABLE kompasos.fines ADD CONSTRAINT fk_fines_review_batch FOREIGN KEY (review_batch_id) REFERENCES kompasos.monthly_fine_review_batches(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_employee_id_fkey') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_escalation_resolved_by_fkey') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_escalation_resolved_by_fkey FOREIGN KEY (escalation_resolved_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_leave_type_id_fkey') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_leave_type_id_fkey FOREIGN KEY (leave_type_id) REFERENCES kompasos.leave_types(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_store_id_fkey') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_tenant_id_fkey') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_requests' AND co.conname='leave_requests_verified_by_fkey') THEN ALTER TABLE kompasos.leave_requests ADD CONSTRAINT leave_requests_verified_by_fkey FOREIGN KEY (verified_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_types' AND co.conname='leave_types_created_by_fkey') THEN ALTER TABLE kompasos.leave_types ADD CONSTRAINT leave_types_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='leave_types' AND co.conname='leave_types_tenant_id_fkey') THEN ALTER TABLE kompasos.leave_types ADD CONSTRAINT leave_types_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='license_audit_log' AND co.conname='license_audit_log_tenant_id_fkey') THEN ALTER TABLE kompasos.license_audit_log ADD CONSTRAINT license_audit_log_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='manual_time_overrides_approved_by_fkey') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT manual_time_overrides_approved_by_fkey FOREIGN KEY (approved_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='manual_time_overrides_attendance_record_id_fkey') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT manual_time_overrides_attendance_record_id_fkey FOREIGN KEY (attendance_record_id) REFERENCES kompasos.attendance_records(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='manual_time_overrides_employee_id_fkey') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT manual_time_overrides_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='manual_time_overrides_leave_request_id_fkey') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT manual_time_overrides_leave_request_id_fkey FOREIGN KEY (leave_request_id) REFERENCES kompasos.leave_requests(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='manual_time_overrides_operator_id_fkey') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT manual_time_overrides_operator_id_fkey FOREIGN KEY (operator_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='manual_time_overrides' AND co.conname='manual_time_overrides_tenant_id_fkey') THEN ALTER TABLE kompasos.manual_time_overrides ADD CONSTRAINT manual_time_overrides_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='monthly_fine_review_batches' AND co.conname='monthly_fine_review_batches_reviewed_by_fkey') THEN ALTER TABLE kompasos.monthly_fine_review_batches ADD CONSTRAINT monthly_fine_review_batches_reviewed_by_fkey FOREIGN KEY (reviewed_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='monthly_fine_review_batches' AND co.conname='monthly_fine_review_batches_tenant_id_fkey') THEN ALTER TABLE kompasos.monthly_fine_review_batches ADD CONSTRAINT monthly_fine_review_batches_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='notifications' AND co.conname='notifications_recipient_id_fkey') THEN ALTER TABLE kompasos.notifications ADD CONSTRAINT notifications_recipient_id_fkey FOREIGN KEY (recipient_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='notifications' AND co.conname='notifications_tenant_id_fkey') THEN ALTER TABLE kompasos.notifications ADD CONSTRAINT notifications_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='open_shift_postings_cancelled_by_fkey') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT open_shift_postings_cancelled_by_fkey FOREIGN KEY (cancelled_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='open_shift_postings_claimed_by_fkey') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT open_shift_postings_claimed_by_fkey FOREIGN KEY (claimed_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='open_shift_postings_posted_by_fkey') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT open_shift_postings_posted_by_fkey FOREIGN KEY (posted_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='open_shift_postings_store_id_fkey') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT open_shift_postings_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='open_shift_postings_tenant_id_fkey') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT open_shift_postings_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='open_shift_postings' AND co.conname='open_shift_postings_work_mode_id_fkey') THEN ALTER TABLE kompasos.open_shift_postings ADD CONSTRAINT open_shift_postings_work_mode_id_fkey FOREIGN KEY (work_mode_id) REFERENCES kompasos.work_modes(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='overtime_log_employee_id_fkey') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT overtime_log_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='overtime_log_recorded_by_fkey') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT overtime_log_recorded_by_fkey FOREIGN KEY (recorded_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='overtime_log' AND co.conname='overtime_log_tenant_id_fkey') THEN ALTER TABLE kompasos.overtime_log ADD CONSTRAINT overtime_log_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='performance_reviews' AND co.conname='performance_reviews_employee_id_fkey') THEN ALTER TABLE kompasos.performance_reviews ADD CONSTRAINT performance_reviews_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='performance_reviews' AND co.conname='performance_reviews_reviewer_id_fkey') THEN ALTER TABLE kompasos.performance_reviews ADD CONSTRAINT performance_reviews_reviewer_id_fkey FOREIGN KEY (reviewer_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='performance_reviews' AND co.conname='performance_reviews_tenant_id_fkey') THEN ALTER TABLE kompasos.performance_reviews ADD CONSTRAINT performance_reviews_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='plugins' AND co.conname='plugins_approved_by_fkey') THEN ALTER TABLE kompasos.plugins ADD CONSTRAINT plugins_approved_by_fkey FOREIGN KEY (approved_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='plugins' AND co.conname='plugins_tenant_id_fkey') THEN ALTER TABLE kompasos.plugins ADD CONSTRAINT plugins_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_appeals' AND co.conname='points_appeals_decided_by_fkey') THEN ALTER TABLE kompasos.points_appeals ADD CONSTRAINT points_appeals_decided_by_fkey FOREIGN KEY (decided_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_appeals' AND co.conname='points_appeals_employee_id_fkey') THEN ALTER TABLE kompasos.points_appeals ADD CONSTRAINT points_appeals_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_appeals' AND co.conname='points_appeals_ledger_id_fkey') THEN ALTER TABLE kompasos.points_appeals ADD CONSTRAINT points_appeals_ledger_id_fkey FOREIGN KEY (ledger_id) REFERENCES kompasos.points_ledger(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_appeals' AND co.conname='points_appeals_tenant_id_fkey') THEN ALTER TABLE kompasos.points_appeals ADD CONSTRAINT points_appeals_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_ledger' AND co.conname='points_ledger_corrected_by_fkey') THEN ALTER TABLE kompasos.points_ledger ADD CONSTRAINT points_ledger_corrected_by_fkey FOREIGN KEY (corrected_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_ledger' AND co.conname='points_ledger_employee_id_fkey') THEN ALTER TABLE kompasos.points_ledger ADD CONSTRAINT points_ledger_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_ledger' AND co.conname='points_ledger_source_transaction_id_fkey') THEN ALTER TABLE kompasos.points_ledger ADD CONSTRAINT points_ledger_source_transaction_id_fkey FOREIGN KEY (source_transaction_id) REFERENCES kompasos.sales_transactions(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='points_ledger' AND co.conname='points_ledger_tenant_id_fkey') THEN ALTER TABLE kompasos.points_ledger ADD CONSTRAINT points_ledger_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='pos_permission_thresholds' AND co.conname='pos_permission_thresholds_deactivated_by_fkey') THEN ALTER TABLE kompasos.pos_permission_thresholds ADD CONSTRAINT pos_permission_thresholds_deactivated_by_fkey FOREIGN KEY (deactivated_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='pos_permission_thresholds' AND co.conname='pos_permission_thresholds_employee_id_fkey') THEN ALTER TABLE kompasos.pos_permission_thresholds ADD CONSTRAINT pos_permission_thresholds_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='pos_permission_thresholds' AND co.conname='pos_permission_thresholds_tenant_id_fkey') THEN ALTER TABLE kompasos.pos_permission_thresholds ADD CONSTRAINT pos_permission_thresholds_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='pos_permission_thresholds' AND co.conname='pos_permission_thresholds_updated_by_fkey') THEN ALTER TABLE kompasos.pos_permission_thresholds ADD CONSTRAINT pos_permission_thresholds_updated_by_fkey FOREIGN KEY (updated_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='position_permissions' AND co.conname='position_permissions_flag_code_fkey') THEN ALTER TABLE kompasos.position_permissions ADD CONSTRAINT position_permissions_flag_code_fkey FOREIGN KEY (flag_code) REFERENCES kompasos.permission_flags(code) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='position_permissions' AND co.conname='position_permissions_position_id_fkey') THEN ALTER TABLE kompasos.position_permissions ADD CONSTRAINT position_permissions_position_id_fkey FOREIGN KEY (position_id) REFERENCES kompasos.positions(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='positions' AND co.conname='positions_tenant_id_fkey') THEN ALTER TABLE kompasos.positions ADD CONSTRAINT positions_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='registered_devices' AND co.conname='registered_devices_approved_by_fkey') THEN ALTER TABLE kompasos.registered_devices ADD CONSTRAINT registered_devices_approved_by_fkey FOREIGN KEY (approved_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='registered_devices' AND co.conname='registered_devices_store_id_fkey') THEN ALTER TABLE kompasos.registered_devices ADD CONSTRAINT registered_devices_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE RESTRICT; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='registered_devices' AND co.conname='registered_devices_tenant_id_fkey') THEN ALTER TABLE kompasos.registered_devices ADD CONSTRAINT registered_devices_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='reward_redemptions' AND co.conname='reward_redemptions_approved_by_fkey') THEN ALTER TABLE kompasos.reward_redemptions ADD CONSTRAINT reward_redemptions_approved_by_fkey FOREIGN KEY (approved_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='reward_redemptions' AND co.conname='reward_redemptions_employee_id_fkey') THEN ALTER TABLE kompasos.reward_redemptions ADD CONSTRAINT reward_redemptions_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='reward_redemptions' AND co.conname='reward_redemptions_reward_id_fkey') THEN ALTER TABLE kompasos.reward_redemptions ADD CONSTRAINT reward_redemptions_reward_id_fkey FOREIGN KEY (reward_id) REFERENCES kompasos.rewards(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='reward_redemptions' AND co.conname='reward_redemptions_tenant_id_fkey') THEN ALTER TABLE kompasos.reward_redemptions ADD CONSTRAINT reward_redemptions_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='rewards' AND co.conname='rewards_tenant_id_fkey') THEN ALTER TABLE kompasos.rewards ADD CONSTRAINT rewards_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='saga_instances' AND co.conname='saga_instances_reconciled_by_fkey') THEN ALTER TABLE kompasos.saga_instances ADD CONSTRAINT saga_instances_reconciled_by_fkey FOREIGN KEY (reconciled_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='saga_instances' AND co.conname='saga_instances_tenant_id_fkey') THEN ALTER TABLE kompasos.saga_instances ADD CONSTRAINT saga_instances_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sales_transactions' AND co.conname='sales_transactions_employee_id_fkey') THEN ALTER TABLE kompasos.sales_transactions ADD CONSTRAINT sales_transactions_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sales_transactions' AND co.conname='sales_transactions_matched_by_fkey') THEN ALTER TABLE kompasos.sales_transactions ADD CONSTRAINT sales_transactions_matched_by_fkey FOREIGN KEY (matched_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sales_transactions' AND co.conname='sales_transactions_server_id_fkey') THEN ALTER TABLE kompasos.sales_transactions ADD CONSTRAINT sales_transactions_server_id_fkey FOREIGN KEY (server_id) REFERENCES kompasos.erp_servers(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sales_transactions' AND co.conname='sales_transactions_store_id_fkey') THEN ALTER TABLE kompasos.sales_transactions ADD CONSTRAINT sales_transactions_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sales_transactions' AND co.conname='sales_transactions_tenant_id_fkey') THEN ALTER TABLE kompasos.sales_transactions ADD CONSTRAINT sales_transactions_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='security_events' AND co.conname='security_events_employee_id_fkey') THEN ALTER TABLE kompasos.security_events ADD CONSTRAINT security_events_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='security_events' AND co.conname='security_events_tenant_id_fkey') THEN ALTER TABLE kompasos.security_events ADD CONSTRAINT security_events_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_assignments' AND co.conname='shift_assignments_assigned_by_fkey') THEN ALTER TABLE kompasos.shift_assignments ADD CONSTRAINT shift_assignments_assigned_by_fkey FOREIGN KEY (assigned_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_assignments' AND co.conname='shift_assignments_employee_id_fkey') THEN ALTER TABLE kompasos.shift_assignments ADD CONSTRAINT shift_assignments_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_assignments' AND co.conname='shift_assignments_tenant_id_fkey') THEN ALTER TABLE kompasos.shift_assignments ADD CONSTRAINT shift_assignments_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_assignments' AND co.conname='shift_assignments_work_mode_id_fkey') THEN ALTER TABLE kompasos.shift_assignments ADD CONSTRAINT shift_assignments_work_mode_id_fkey FOREIGN KEY (work_mode_id) REFERENCES kompasos.work_modes(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_handoff_notes' AND co.conname='shift_handoff_notes_acknowledged_by_fkey') THEN ALTER TABLE kompasos.shift_handoff_notes ADD CONSTRAINT shift_handoff_notes_acknowledged_by_fkey FOREIGN KEY (acknowledged_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_handoff_notes' AND co.conname='shift_handoff_notes_author_employee_id_fkey') THEN ALTER TABLE kompasos.shift_handoff_notes ADD CONSTRAINT shift_handoff_notes_author_employee_id_fkey FOREIGN KEY (author_employee_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_handoff_notes' AND co.conname='shift_handoff_notes_store_id_fkey') THEN ALTER TABLE kompasos.shift_handoff_notes ADD CONSTRAINT shift_handoff_notes_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_handoff_notes' AND co.conname='shift_handoff_notes_tenant_id_fkey') THEN ALTER TABLE kompasos.shift_handoff_notes ADD CONSTRAINT shift_handoff_notes_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_swap_requests' AND co.conname='shift_swap_requests_decided_by_fkey') THEN ALTER TABLE kompasos.shift_swap_requests ADD CONSTRAINT shift_swap_requests_decided_by_fkey FOREIGN KEY (decided_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_swap_requests' AND co.conname='shift_swap_requests_employee_id_fkey') THEN ALTER TABLE kompasos.shift_swap_requests ADD CONSTRAINT shift_swap_requests_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_swap_requests' AND co.conname='shift_swap_requests_manager_id_fkey') THEN ALTER TABLE kompasos.shift_swap_requests ADD CONSTRAINT shift_swap_requests_manager_id_fkey FOREIGN KEY (manager_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_swap_requests' AND co.conname='shift_swap_requests_requested_mode_id_fkey') THEN ALTER TABLE kompasos.shift_swap_requests ADD CONSTRAINT shift_swap_requests_requested_mode_id_fkey FOREIGN KEY (requested_mode_id) REFERENCES kompasos.work_modes(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='shift_swap_requests' AND co.conname='shift_swap_requests_tenant_id_fkey') THEN ALTER TABLE kompasos.shift_swap_requests ADD CONSTRAINT shift_swap_requests_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='staffing_pattern_suggestions' AND co.conname='staffing_pattern_suggestions_store_id_fkey') THEN ALTER TABLE kompasos.staffing_pattern_suggestions ADD CONSTRAINT staffing_pattern_suggestions_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='staffing_pattern_suggestions' AND co.conname='staffing_pattern_suggestions_tenant_id_fkey') THEN ALTER TABLE kompasos.staffing_pattern_suggestions ADD CONSTRAINT staffing_pattern_suggestions_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_face_throttle' AND co.conname='store_face_throttle_store_id_fkey') THEN ALTER TABLE kompasos.store_face_throttle ADD CONSTRAINT store_face_throttle_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_face_throttle' AND co.conname='store_face_throttle_tenant_id_fkey') THEN ALTER TABLE kompasos.store_face_throttle ADD CONSTRAINT store_face_throttle_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_pin_throttle' AND co.conname='store_pin_throttle_store_id_fkey') THEN ALTER TABLE kompasos.store_pin_throttle ADD CONSTRAINT store_pin_throttle_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_pin_throttle' AND co.conname='store_pin_throttle_tenant_id_fkey') THEN ALTER TABLE kompasos.store_pin_throttle ADD CONSTRAINT store_pin_throttle_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_server_mapping' AND co.conname='store_server_mapping_server_id_fkey') THEN ALTER TABLE kompasos.store_server_mapping ADD CONSTRAINT store_server_mapping_server_id_fkey FOREIGN KEY (server_id) REFERENCES kompasos.erp_servers(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_server_mapping' AND co.conname='store_server_mapping_store_id_fkey') THEN ALTER TABLE kompasos.store_server_mapping ADD CONSTRAINT store_server_mapping_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_templates' AND co.conname='store_templates_based_on_store_id_fkey') THEN ALTER TABLE kompasos.store_templates ADD CONSTRAINT store_templates_based_on_store_id_fkey FOREIGN KEY (based_on_store_id) REFERENCES kompasos.stores(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_templates' AND co.conname='store_templates_created_by_fkey') THEN ALTER TABLE kompasos.store_templates ADD CONSTRAINT store_templates_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='store_templates' AND co.conname='store_templates_tenant_id_fkey') THEN ALTER TABLE kompasos.store_templates ADD CONSTRAINT store_templates_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='stores' AND co.conname='stores_technical_contact_employee_id_fkey') THEN ALTER TABLE kompasos.stores ADD CONSTRAINT stores_technical_contact_employee_id_fkey FOREIGN KEY (technical_contact_employee_id) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='stores' AND co.conname='stores_tenant_id_fkey') THEN ALTER TABLE kompasos.stores ADD CONSTRAINT stores_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='support_chat_throttle' AND co.conname='support_chat_throttle_employee_id_fkey') THEN ALTER TABLE kompasos.support_chat_throttle ADD CONSTRAINT support_chat_throttle_employee_id_fkey FOREIGN KEY (employee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='support_chat_throttle' AND co.conname='support_chat_throttle_tenant_id_fkey') THEN ALTER TABLE kompasos.support_chat_throttle ADD CONSTRAINT support_chat_throttle_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='support_messages' AND co.conname='support_messages_sender_id_fkey') THEN ALTER TABLE kompasos.support_messages ADD CONSTRAINT support_messages_sender_id_fkey FOREIGN KEY (sender_id) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='support_messages' AND co.conname='support_messages_ticket_id_fkey') THEN ALTER TABLE kompasos.support_messages ADD CONSTRAINT support_messages_ticket_id_fkey FOREIGN KEY (ticket_id) REFERENCES kompasos.support_tickets(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='support_tickets' AND co.conname='support_tickets_opened_by_fkey') THEN ALTER TABLE kompasos.support_tickets ADD CONSTRAINT support_tickets_opened_by_fkey FOREIGN KEY (opened_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='support_tickets' AND co.conname='support_tickets_tenant_id_fkey') THEN ALTER TABLE kompasos.support_tickets ADD CONSTRAINT support_tickets_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sync_conflicts' AND co.conname='sync_conflicts_resolved_by_fkey') THEN ALTER TABLE kompasos.sync_conflicts ADD CONSTRAINT sync_conflicts_resolved_by_fkey FOREIGN KEY (resolved_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='sync_conflicts' AND co.conname='sync_conflicts_tenant_id_fkey') THEN ALTER TABLE kompasos.sync_conflicts ADD CONSTRAINT sync_conflicts_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='system_limits' AND co.conname='system_limits_changed_by_fkey') THEN ALTER TABLE kompasos.system_limits ADD CONSTRAINT system_limits_changed_by_fkey FOREIGN KEY (changed_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='system_limits' AND co.conname='system_limits_tenant_id_fkey') THEN ALTER TABLE kompasos.system_limits ADD CONSTRAINT system_limits_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='task_evidence' AND co.conname='task_evidence_task_id_fkey') THEN ALTER TABLE kompasos.task_evidence ADD CONSTRAINT task_evidence_task_id_fkey FOREIGN KEY (task_id) REFERENCES kompasos.tasks(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='task_evidence' AND co.conname='task_evidence_uploaded_by_fkey') THEN ALTER TABLE kompasos.task_evidence ADD CONSTRAINT task_evidence_uploaded_by_fkey FOREIGN KEY (uploaded_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tasks' AND co.conname='tasks_assigned_by_fkey') THEN ALTER TABLE kompasos.tasks ADD CONSTRAINT tasks_assigned_by_fkey FOREIGN KEY (assigned_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tasks' AND co.conname='tasks_assignee_id_fkey') THEN ALTER TABLE kompasos.tasks ADD CONSTRAINT tasks_assignee_id_fkey FOREIGN KEY (assignee_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tasks' AND co.conname='tasks_reviewed_by_fkey') THEN ALTER TABLE kompasos.tasks ADD CONSTRAINT tasks_reviewed_by_fkey FOREIGN KEY (reviewed_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tasks' AND co.conname='tasks_store_id_fkey') THEN ALTER TABLE kompasos.tasks ADD CONSTRAINT tasks_store_id_fkey FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tasks' AND co.conname='tasks_tenant_id_fkey') THEN ALTER TABLE kompasos.tasks ADD CONSTRAINT tasks_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='telegram_config' AND co.conname='telegram_config_tenant_id_fkey') THEN ALTER TABLE kompasos.telegram_config ADD CONSTRAINT telegram_config_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='telegram_config' AND co.conname='telegram_config_updated_by_fkey') THEN ALTER TABLE kompasos.telegram_config ADD CONSTRAINT telegram_config_updated_by_fkey FOREIGN KEY (updated_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='telegram_config_history' AND co.conname='telegram_config_history_replaced_by_fkey') THEN ALTER TABLE kompasos.telegram_config_history ADD CONSTRAINT telegram_config_history_replaced_by_fkey FOREIGN KEY (replaced_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='telegram_config_history' AND co.conname='telegram_config_history_tenant_id_fkey') THEN ALTER TABLE kompasos.telegram_config_history ADD CONSTRAINT telegram_config_history_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_branding' AND co.conname='tenant_branding_tenant_id_fkey') THEN ALTER TABLE kompasos.tenant_branding ADD CONSTRAINT tenant_branding_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_branding' AND co.conname='tenant_branding_updated_by_fkey') THEN ALTER TABLE kompasos.tenant_branding ADD CONSTRAINT tenant_branding_updated_by_fkey FOREIGN KEY (updated_by) REFERENCES kompasos.employees(id) ON DELETE SET NULL; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='tenant_check_ins' AND co.conname='tenant_check_ins_tenant_id_fkey') THEN ALTER TABLE kompasos.tenant_check_ins ADD CONSTRAINT tenant_check_ins_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='user_permission_overrides' AND co.conname='fk_override_granted_by') THEN ALTER TABLE kompasos.user_permission_overrides ADD CONSTRAINT fk_override_granted_by FOREIGN KEY (granted_by) REFERENCES kompasos.employees(id) DEFERRABLE INITIALLY DEFERRED; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='user_permission_overrides' AND co.conname='fk_override_user') THEN ALTER TABLE kompasos.user_permission_overrides ADD CONSTRAINT fk_override_user FOREIGN KEY (user_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='user_permission_overrides' AND co.conname='user_permission_overrides_flag_code_fkey') THEN ALTER TABLE kompasos.user_permission_overrides ADD CONSTRAINT user_permission_overrides_flag_code_fkey FOREIGN KEY (flag_code) REFERENCES kompasos.permission_flags(code) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='user_preferences' AND co.conname='user_preferences_user_id_fkey') THEN ALTER TABLE kompasos.user_preferences ADD CONSTRAINT user_preferences_user_id_fkey FOREIGN KEY (user_id) REFERENCES kompasos.employees(id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='webhook_endpoints' AND co.conname='webhook_endpoints_created_by_fkey') THEN ALTER TABLE kompasos.webhook_endpoints ADD CONSTRAINT webhook_endpoints_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='webhook_endpoints' AND co.conname='webhook_endpoints_tenant_id_fkey') THEN ALTER TABLE kompasos.webhook_endpoints ADD CONSTRAINT webhook_endpoints_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='whats_new_entries' AND co.conname='whats_new_entries_created_by_fkey') THEN ALTER TABLE kompasos.whats_new_entries ADD CONSTRAINT whats_new_entries_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='whats_new_entries' AND co.conname='whats_new_entries_tenant_id_fkey') THEN ALTER TABLE kompasos.whats_new_entries ADD CONSTRAINT whats_new_entries_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='work_modes' AND co.conname='work_modes_created_by_fkey') THEN ALTER TABLE kompasos.work_modes ADD CONSTRAINT work_modes_created_by_fkey FOREIGN KEY (created_by) REFERENCES kompasos.employees(id); END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='kompasos' AND cl.relname='work_modes' AND co.conname='work_modes_tenant_id_fkey') THEN ALTER TABLE kompasos.work_modes ADD CONSTRAINT work_modes_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='support_tickets' AND co.conname='support_tickets_tenant_id_fkey') THEN ALTER TABLE vendor.support_tickets ADD CONSTRAINT support_tickets_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES vendor.tenants(tenant_id) ON DELETE CASCADE; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenant_payments' AND co.conname='tenant_payments_recorded_by_fkey') THEN ALTER TABLE vendor.tenant_payments ADD CONSTRAINT tenant_payments_recorded_by_fkey FOREIGN KEY (recorded_by) REFERENCES vendor.vendor_accounts(id) ON DELETE RESTRICT; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='tenant_payments' AND co.conname='tenant_payments_tenant_id_fkey') THEN ALTER TABLE vendor.tenant_payments ADD CONSTRAINT tenant_payments_tenant_id_fkey FOREIGN KEY (tenant_id) REFERENCES vendor.tenants(tenant_id) ON DELETE RESTRICT; END IF; END $mig$;
DO $mig$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_constraint co JOIN pg_class cl ON cl.oid=co.conrelid JOIN pg_namespace ns ON ns.oid=cl.relnamespace WHERE ns.nspname='vendor' AND cl.relname='vendor_audit_logs' AND co.conname='vendor_audit_logs_vendor_account_id_fkey') THEN ALTER TABLE vendor.vendor_audit_logs ADD CONSTRAINT vendor_audit_logs_vendor_account_id_fkey FOREIGN KEY (vendor_account_id) REFERENCES vendor.vendor_accounts(id) ON DELETE SET NULL; END IF; END $mig$;
CREATE INDEX IF NOT EXISTS idx_announcement_targets_store ON kompasos.announcement_targets USING btree (tenant_id, store_id);
CREATE INDEX IF NOT EXISTS idx_announcements_active ON kompasos.announcements USING btree (tenant_id, created_at DESC) WHERE is_active;
CREATE INDEX IF NOT EXISTS idx_annual_leave_balances_year ON kompasos.annual_leave_balances USING btree (tenant_id, year);
CREATE INDEX IF NOT EXISTS idx_annual_leave_requests_employee ON kompasos.annual_leave_requests USING btree (employee_id, start_date DESC);
CREATE INDEX IF NOT EXISTS idx_annual_leave_requests_pending ON kompasos.annual_leave_requests USING btree (tenant_id, start_date) WHERE (status = 'PENDING_APPROVAL'::text);
CREATE INDEX IF NOT EXISTS idx_app_job_runs_stale ON kompasos.app_scheduled_job_runs USING btree (tenant_id, leased_until) WHERE (status = 'RUNNING'::text);
CREATE INDEX IF NOT EXISTS idx_app_versions_channel_published ON kompasos.app_versions USING btree (channel, published_at DESC) WHERE (published_at IS NOT NULL);
CREATE INDEX IF NOT EXISTS idx_attendance_date ON kompasos.attendance_records USING btree (work_date);
CREATE INDEX IF NOT EXISTS idx_attendance_pending ON kompasos.attendance_records USING btree (store_id, check_in_status) WHERE (check_in_status = 'PENDING_VERIFICATION'::kompasos.check_in_status);
CREATE INDEX IF NOT EXISTS idx_attendance_time_trust_suspect ON kompasos.attendance_records USING btree (tenant_id, work_date DESC) WHERE (time_trust_level <> 'SERVER_VERIFIED'::text);
CREATE INDEX IF NOT EXISTS idx_attrition_scores_employee ON kompasos.attrition_risk_scores USING btree (employee_id, score_date DESC);
CREATE INDEX IF NOT EXISTS idx_attrition_scores_ranking ON kompasos.attrition_risk_scores USING btree (tenant_id, score_date DESC, score DESC);
CREATE INDEX IF NOT EXISTS idx_audit_actor ON kompasos.audit_logs USING btree (actor_id, occurred_at DESC);
CREATE INDEX IF NOT EXISTS idx_audit_correlation ON kompasos.audit_logs USING btree (correlation_id) WHERE (correlation_id IS NOT NULL);
CREATE INDEX IF NOT EXISTS idx_audit_entity ON kompasos.audit_logs USING btree (entity_type, entity_id);
CREATE INDEX IF NOT EXISTS idx_audit_tenant_time ON kompasos.audit_logs USING btree (tenant_id, occurred_at DESC);
CREATE INDEX IF NOT EXISTS idx_sessions_active ON kompasos.auth_sessions USING btree (user_id, expires_at DESC) WHERE (revoked_at IS NULL);
CREATE INDEX IF NOT EXISTS idx_sessions_cleanup ON kompasos.auth_sessions USING btree (absolute_expiry);
CREATE INDEX IF NOT EXISTS idx_backups_tenant ON kompasos.backup_records USING btree (tenant_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_break_glass_active ON kompasos.break_glass_grants USING btree (tenant_id, requested_by, expires_at DESC) WHERE (status = 'ACTIVE'::text);
CREATE INDEX IF NOT EXISTS idx_break_glass_pending ON kompasos.break_glass_grants USING btree (tenant_id, approval_expires_at) WHERE (status = 'PENDING_APPROVAL'::text);
CREATE INDEX IF NOT EXISTS idx_break_glass_requested_at ON kompasos.break_glass_grants USING btree (tenant_id, requested_at DESC);
CREATE INDEX IF NOT EXISTS idx_break_glass_vendor_pending ON kompasos.break_glass_grants USING btree (tenant_id, requested_at) WHERE (vendor_synced_at IS NULL);
CREATE INDEX IF NOT EXISTS idx_bulk_import_log_recent ON kompasos.bulk_import_log USING btree (tenant_id, performed_at DESC);
CREATE INDEX IF NOT EXISTS idx_camera_assignment_store ON kompasos.camera_operator_store_assignment USING btree (store_id);
CREATE INDEX IF NOT EXISTS idx_campaign_periods_range ON kompasos.campaign_periods USING btree (tenant_id, start_date, end_date) WHERE is_active;
CREATE INDEX IF NOT EXISTS idx_crash_fingerprint ON kompasos.crash_reports USING btree (fingerprint, occurred_at DESC);
CREATE INDEX IF NOT EXISTS ix_daily_break_usage_tenant_date ON kompasos.daily_break_usage USING btree (tenant_id, usage_date DESC);
CREATE INDEX IF NOT EXISTS idx_drive_connections_tenant ON kompasos.drive_connections USING btree (tenant_id, status);
CREATE INDEX IF NOT EXISTS idx_drive_folder_cache_lookup ON kompasos.drive_folder_cache USING btree (drive_connection_id, store_id, year_month);
CREATE INDEX IF NOT EXISTS idx_behavior_baseline_stale ON kompasos.employee_behavior_baseline USING btree (tenant_id, last_calculated_at);
CREATE INDEX IF NOT EXISTS idx_employee_documents_blocking ON kompasos.employee_documents USING btree (employee_id, expiry_date) WHERE (is_active AND is_blocking);
CREATE INDEX IF NOT EXISTS idx_employee_documents_expiring ON kompasos.employee_documents USING btree (tenant_id, expiry_date) WHERE (is_active AND (expiry_date IS NOT NULL));
CREATE INDEX IF NOT EXISTS idx_transfer_pending ON kompasos.employee_transfer_requests USING btree (tenant_id, status) WHERE (status = 'PENDING_APPROVAL'::public.employee_transfer_status);
CREATE INDEX IF NOT EXISTS idx_employees_1c ON kompasos.employees USING btree (one_c_seller_id) WHERE (one_c_seller_id IS NOT NULL);
CREATE INDEX IF NOT EXISTS idx_employees_face_enrolled ON kompasos.employees USING btree (tenant_id, store_id, face_enrolled_at) WHERE (face_embedding IS NOT NULL);
CREATE INDEX IF NOT EXISTS idx_employees_position ON kompasos.employees USING btree (position_id);
CREATE INDEX IF NOT EXISTS idx_employees_store ON kompasos.employees USING btree (store_id) WHERE is_active;
CREATE INDEX IF NOT EXISTS idx_employees_tenant ON kompasos.employees USING btree (tenant_id) WHERE is_active;
CREATE INDEX IF NOT EXISTS idx_erp_backup_server ON kompasos.erp_server_config_backups USING btree (server_id, backed_up_at DESC);
CREATE INDEX IF NOT EXISTS idx_erp_servers_syncable ON kompasos.erp_servers USING btree (tenant_id, status) WHERE (status <> 'INACTIVE'::kompasos.erp_server_status);
CREATE INDEX IF NOT EXISTS idx_exceptions_employee ON kompasos.exceptions USING btree (employee_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_exceptions_open ON kompasos.exceptions USING btree (tenant_id, created_at DESC) WHERE (status = 'OPEN'::text);
CREATE INDEX IF NOT EXISTS idx_exceptions_store ON kompasos.exceptions USING btree (store_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_executive_digest_due ON kompasos.executive_digest_config USING btree (tenant_id, frequency, last_sent_at) WHERE is_active;
CREATE INDEX IF NOT EXISTS idx_export_corrections_employee ON kompasos.export_manual_corrections USING btree (employee_id, target_date DESC);
CREATE INDEX IF NOT EXISTS idx_export_corrections_lookup ON kompasos.export_manual_corrections USING btree (tenant_id, export_type, target_date);
CREATE INDEX IF NOT EXISTS idx_face_exemption_expiry ON kompasos.face_control_exemptions USING btree (tenant_id, expires_at) WHERE (status = 'ACTIVE'::text);
CREATE INDEX IF NOT EXISTS idx_face_history_employee ON kompasos.face_embedding_history USING btree (employee_id, archived_at DESC);
CREATE INDEX IF NOT EXISTS idx_face_verification_log_employee ON kompasos.face_verification_log USING btree (employee_id, occurred_at DESC);
CREATE INDEX IF NOT EXISTS idx_face_verification_log_mismatch ON kompasos.face_verification_log USING btree (tenant_id, occurred_at DESC) WHERE (result = 'MISMATCH'::text);
CREATE INDEX IF NOT EXISTS idx_face_verification_log_retention ON kompasos.face_verification_log USING btree (tenant_id, occurred_at);
CREATE INDEX IF NOT EXISTS idx_field_report_categories_type ON kompasos.field_report_categories USING btree (report_type) WHERE is_active;
CREATE INDEX IF NOT EXISTS idx_field_report_items_failed_blocking ON kompasos.field_report_checklist_items USING btree (tenant_id, report_id) WHERE ((passed IS FALSE) AND is_blocking);
CREATE INDEX IF NOT EXISTS idx_field_reports_open ON kompasos.field_reports USING btree (tenant_id, created_at DESC) WHERE (status = ANY (ARRAY['SUBMITTED'::text, 'IN_PROGRESS'::text]));
CREATE INDEX IF NOT EXISTS idx_field_reports_store ON kompasos.field_reports USING btree (store_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_field_reports_type_period ON kompasos.field_reports USING btree (tenant_id, type, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_appeals_pending ON kompasos.fine_appeals USING btree (tenant_id, status) WHERE (status = 'PENDING'::kompasos.appeal_status);
CREATE INDEX IF NOT EXISTS idx_fines_employee ON kompasos.fines USING btree (employee_id, fine_date DESC);
CREATE INDEX IF NOT EXISTS idx_fines_evidence_pending ON kompasos.fines USING btree (created_at) WHERE (evidence_upload_status = 'PENDING'::kompasos.sync_status);
CREATE INDEX IF NOT EXISTS idx_fines_export_ready ON kompasos.fines USING btree (tenant_id, published_at) WHERE ((status = 'PUBLISHED'::kompasos.fine_status) AND (exported_period IS NULL));
CREATE INDEX IF NOT EXISTS idx_fines_pending_review ON kompasos.fines USING btree (tenant_id, fine_date) WHERE (status = 'PENDING_REVIEW'::kompasos.fine_status);
CREATE INDEX IF NOT EXISTS idx_fines_store_month ON kompasos.fines USING btree (store_id, fine_date);
CREATE INDEX IF NOT EXISTS idx_leave_employee ON kompasos.leave_requests USING btree (employee_id, requested_time DESC);
CREATE INDEX IF NOT EXISTS idx_leave_pending_queue ON kompasos.leave_requests USING btree (store_id, status) WHERE (status = 'PENDING_RETURN_VERIFICATION'::kompasos.leave_status);
CREATE INDEX IF NOT EXISTS idx_license_audit_tenant ON kompasos.license_audit_log USING btree (tenant_id, performed_at DESC);
CREATE INDEX IF NOT EXISTS idx_tenants_expires_at ON kompasos.license_tenants USING btree (expires_at) WHERE (status <> 'DEAKTIV'::kompasos.license_status);
CREATE INDEX IF NOT EXISTS idx_tenants_next_payment ON kompasos.license_tenants USING btree (next_payment_date) WHERE (status <> 'DEAKTIV'::kompasos.license_status);
CREATE INDEX IF NOT EXISTS idx_tenants_status ON kompasos.license_tenants USING btree (status);
CREATE INDEX IF NOT EXISTS idx_override_pending ON kompasos.manual_time_overrides USING btree (tenant_id, status) WHERE (status = 'PENDING_DUAL_CONTROL'::kompasos.override_status);
CREATE INDEX IF NOT EXISTS idx_review_batches_tenant ON kompasos.monthly_fine_review_batches USING btree (tenant_id, review_month DESC);
CREATE INDEX IF NOT EXISTS idx_notifications_email_pending ON kompasos.notifications USING btree (email_next_attempt_at NULLS FIRST, created_at) WHERE (is_critical AND (NOT email_sent) AND (email_attempts < 5));
CREATE INDEX IF NOT EXISTS idx_notifications_panel_priority ON kompasos.notifications USING btree (tenant_id, ((read_at IS NULL)) DESC, is_critical DESC, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_notifications_unread ON kompasos.notifications USING btree (recipient_id, created_at DESC) WHERE (read_at IS NULL);
CREATE INDEX IF NOT EXISTS idx_open_shift_postings_open ON kompasos.open_shift_postings USING btree (tenant_id, store_id, shift_date) WHERE (status = 'OPEN'::text);
CREATE INDEX IF NOT EXISTS idx_overtime_employee_date ON kompasos.overtime_log USING btree (employee_id, work_date DESC);
CREATE INDEX IF NOT EXISTS idx_overtime_tenant_date ON kompasos.overtime_log USING btree (tenant_id, work_date DESC) WHERE (hours_over_norm > (0)::numeric);
CREATE INDEX IF NOT EXISTS idx_performance_reviews_employee ON kompasos.performance_reviews USING btree (employee_id, period DESC);
CREATE INDEX IF NOT EXISTS idx_performance_reviews_period ON kompasos.performance_reviews USING btree (tenant_id, period DESC);
CREATE INDEX IF NOT EXISTS idx_points_employee_period ON kompasos.points_ledger USING btree (employee_id, period_start) WHERE (status = 'ACTIVE'::kompasos.points_entry_status);
CREATE INDEX IF NOT EXISTS idx_pos_thresholds_tenant ON kompasos.pos_permission_thresholds USING btree (tenant_id) WHERE is_active;
CREATE INDEX IF NOT EXISTS idx_devices_active ON kompasos.registered_devices USING btree (tenant_id, store_id) WHERE (status = 'ACTIVE'::text);
CREATE INDEX IF NOT EXISTS idx_devices_pending ON kompasos.registered_devices USING btree (tenant_id, registered_at DESC) WHERE (status = 'PENDING_APPROVAL'::text);
CREATE INDEX IF NOT EXISTS idx_redemptions_holding ON kompasos.reward_redemptions USING btree (employee_id) WHERE (status = ANY (ARRAY['REQUESTED'::kompasos.redemption_status, 'APPROVED'::kompasos.redemption_status, 'FULFILLED'::kompasos.redemption_status]));
CREATE INDEX IF NOT EXISTS idx_redemptions_pending ON kompasos.reward_redemptions USING btree (tenant_id, created_at DESC) WHERE (status = 'REQUESTED'::kompasos.redemption_status);
CREATE INDEX IF NOT EXISTS idx_saga_pending ON kompasos.saga_instances USING btree (tenant_id, status) WHERE (status = 'PENDING_RECONCILIATION'::kompasos.saga_status);
CREATE INDEX IF NOT EXISTS idx_sales_employee_date ON kompasos.sales_transactions USING btree (employee_id, transaction_date);
CREATE INDEX IF NOT EXISTS idx_sales_review_queue ON kompasos.sales_transactions USING btree (tenant_id, confidence) WHERE (confidence = ANY (ARRAY['LOW_CONFIDENCE_MATCH'::kompasos.match_confidence, 'UNASSIGNED'::kompasos.match_confidence]));
CREATE INDEX IF NOT EXISTS idx_job_runs_name_time ON kompasos.scheduled_job_runs USING btree (job_name, started_at DESC);
CREATE INDEX IF NOT EXISTS idx_security_events_employee ON kompasos.security_events USING btree (employee_id, occurred_at DESC);
CREATE INDEX IF NOT EXISTS idx_security_events_time ON kompasos.security_events USING btree (tenant_id, occurred_at DESC);
CREATE INDEX IF NOT EXISTS idx_shift_date ON kompasos.shift_assignments USING btree (shift_date);
CREATE INDEX IF NOT EXISTS idx_shift_employee_date ON kompasos.shift_assignments USING btree (employee_id, shift_date DESC);
CREATE INDEX IF NOT EXISTS idx_handoff_store_date ON kompasos.shift_handoff_notes USING btree (tenant_id, store_id, work_date DESC);
CREATE INDEX IF NOT EXISTS idx_handoff_unacknowledged ON kompasos.shift_handoff_notes USING btree (tenant_id, store_id, created_at DESC) WHERE (acknowledged_at IS NULL);
CREATE INDEX IF NOT EXISTS idx_swap_pending ON kompasos.shift_swap_requests USING btree (tenant_id, status) WHERE (status = 'PENDING_APPROVAL'::kompasos.shift_swap_status);
CREATE INDEX IF NOT EXISTS idx_staffing_suggestions_store ON kompasos.staffing_pattern_suggestions USING btree (store_id, weekday);
CREATE INDEX IF NOT EXISTS idx_store_server_mapping_code ON kompasos.store_server_mapping USING btree (server_id, one_c_store_code);
CREATE INDEX IF NOT EXISTS idx_stores_tenant ON kompasos.stores USING btree (tenant_id) WHERE is_active;
CREATE INDEX IF NOT EXISTS idx_support_messages_telegram_id ON kompasos.support_messages USING btree (telegram_message_id) WHERE (telegram_message_id IS NOT NULL);
CREATE INDEX IF NOT EXISTS idx_support_messages_ticket ON kompasos.support_messages USING btree (ticket_id, created_at);
CREATE INDEX IF NOT EXISTS idx_support_messages_unread ON kompasos.support_messages USING btree (ticket_id, created_at) WHERE is_from_developer;
CREATE INDEX IF NOT EXISTS idx_support_tickets_channel ON kompasos.support_tickets USING btree (tenant_id, channel, status, updated_at DESC);
CREATE INDEX IF NOT EXISTS idx_support_tickets_status_timers ON kompasos.support_tickets USING btree (tenant_id, status, resolved_at, waiting_since);
CREATE INDEX IF NOT EXISTS idx_sync_conflicts_open ON kompasos.sync_conflicts USING btree (tenant_id) WHERE (resolved_at IS NULL);
CREATE INDEX IF NOT EXISTS idx_task_evidence_task ON kompasos.task_evidence USING btree (task_id);
CREATE INDEX IF NOT EXISTS idx_tasks_assignee ON kompasos.tasks USING btree (assignee_id, status);
CREATE INDEX IF NOT EXISTS idx_tasks_overdue ON kompasos.tasks USING btree (deadline) WHERE (status = ANY (ARRAY['OPEN'::kompasos.task_status, 'EVIDENCE_SUBMITTED'::kompasos.task_status]));
CREATE INDEX IF NOT EXISTS idx_check_ins_tenant_time ON kompasos.tenant_check_ins USING btree (tenant_id, checked_in_at DESC);
CREATE INDEX IF NOT EXISTS idx_overrides_user ON kompasos.user_permission_overrides USING btree (user_id);
CREATE INDEX IF NOT EXISTS idx_whats_new_recent ON kompasos.whats_new_entries USING btree (tenant_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_vendor_crash_fingerprint ON vendor.crash_reports USING btree (fingerprint, occurred_at DESC);
CREATE INDEX IF NOT EXISTS idx_vendor_tickets_tenant ON vendor.support_tickets USING btree (tenant_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_vendor_payments_tenant ON vendor.tenant_payments USING btree (tenant_id, paid_at DESC);
CREATE INDEX IF NOT EXISTS idx_vendor_tenants_next_payment ON vendor.tenants USING btree (next_payment_date) WHERE (status <> 'DEAKTIV'::text);
CREATE INDEX IF NOT EXISTS idx_vendor_tenants_status ON vendor.tenants USING btree (status);
CREATE INDEX IF NOT EXISTS idx_vendor_audit_tenant ON vendor.vendor_audit_logs USING btree (target_tenant_id, occurred_at DESC);
CREATE UNIQUE INDEX IF NOT EXISTS uq_break_glass_trustee_active ON kompasos.break_glass_trustees USING btree (tenant_id, employee_id) WHERE is_active;
CREATE UNIQUE INDEX IF NOT EXISTS uq_drive_one_active_per_tenant ON kompasos.drive_connections USING btree (tenant_id) WHERE (status = 'ACTIVE'::kompasos.drive_connection_status);
CREATE UNIQUE INDEX IF NOT EXISTS uq_offboarding_active_per_employee ON kompasos.employee_offboarding_checklists USING btree (tenant_id, employee_id) WHERE (status = 'IN_PROGRESS'::text);
CREATE UNIQUE INDEX IF NOT EXISTS uq_employees_tenant_username ON kompasos.employees USING btree (tenant_id, username) WHERE (username IS NOT NULL);
CREATE UNIQUE INDEX IF NOT EXISTS uq_exceptions_dedupe ON kompasos.exceptions USING btree (tenant_id, source, dedupe_key) WHERE (dedupe_key IS NOT NULL);
CREATE UNIQUE INDEX IF NOT EXISTS ux_face_exemption_active ON kompasos.face_control_exemptions USING btree (tenant_id, employee_id) WHERE (status = 'ACTIVE'::text);
CREATE UNIQUE INDEX IF NOT EXISTS uq_field_reports_once_per_day ON kompasos.field_reports USING btree (tenant_id, store_id, type, (((created_at AT TIME ZONE 'UTC'::text))::date)) WHERE (type = ANY (ARRAY['DAILY_OPEN'::text, 'DAILY_CLOSE'::text]));
CREATE UNIQUE INDEX IF NOT EXISTS uq_fines_manual_camera_idempotency_key ON kompasos.fines USING btree (tenant_id, idempotency_key) WHERE ((source = 'MANUAL_CAMERA'::kompasos.fine_source) AND (idempotency_key IS NOT NULL));
CREATE UNIQUE INDEX IF NOT EXISTS uq_fines_one_live_auto_delay_per_leave ON kompasos.fines USING btree (leave_request_id) WHERE ((source = 'AUTO_DELAY'::kompasos.fine_source) AND (leave_request_id IS NOT NULL) AND (status = ANY (ARRAY['PENDING_REVIEW'::kompasos.fine_status, 'PUBLISHED'::kompasos.fine_status, 'REDUCED'::kompasos.fine_status])));
CREATE UNIQUE INDEX IF NOT EXISTS uq_leave_one_open_per_employee ON kompasos.leave_requests USING btree (employee_id) WHERE (status = ANY (ARRAY['OUTSIDE'::kompasos.leave_status, 'PENDING_RETURN_VERIFICATION'::kompasos.leave_status, 'TIMEOUT_ESCALATED'::kompasos.leave_status]));
CREATE UNIQUE INDEX IF NOT EXISTS ux_leave_types_break_kind ON kompasos.leave_types USING btree (tenant_id, break_kind) WHERE (break_kind IS NOT NULL);
CREATE UNIQUE INDEX IF NOT EXISTS uq_open_shift_one_claim_per_employee_day ON kompasos.open_shift_postings USING btree (tenant_id, claimed_by, shift_date) WHERE (status = 'CLAIMED'::text);
CREATE UNIQUE INDEX IF NOT EXISTS uq_open_shift_one_open_per_slot ON kompasos.open_shift_postings USING btree (tenant_id, store_id, shift_date, work_mode_id) WHERE (status = 'OPEN'::text);
CREATE UNIQUE INDEX IF NOT EXISTS uq_positions_system_code ON kompasos.positions USING btree (code) WHERE (tenant_id IS NULL);
CREATE UNIQUE INDEX IF NOT EXISTS idx_support_messages_telegram_ref ON kompasos.support_messages USING btree (telegram_ref) WHERE (telegram_ref IS NOT NULL);


-- ───── 2. FUNKSİYALAR, GÖRÜNÜŞLƏR, TRİGGERLƏR, RLS SİYASƏTLƏRİ ─────
--
-- TIME-1 STRUKTUR ZƏMANƏTİ məhz buradadır: `enforce_server_created_at` trigger-i
-- client-in göndərdiyi `created_at`-i `now()` ilə əvəzləyir. Kod tərəfi eyni qaydanı
-- `IServerClock` ilə tətbiq edir — CLAUDE.md-yə görə HƏR İKİSİ zəruridir.

CREATE OR REPLACE FUNCTION kompasos.calculate_leave_penalty(p_requested_time timestamp with time zone, p_actual_return_time timestamp with time zone, p_requested_minutes integer)
 RETURNS TABLE(delay_minutes integer, total_minutes integer)
 LANGUAGE plpgsql
 IMMUTABLE
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_delay INTEGER;
BEGIN
    IF p_actual_return_time IS NULL THEN
        RETURN QUERY SELECT 0, COALESCE(p_requested_minutes, 0);
        RETURN;
    END IF;

    -- Delay = max(0, Verified_Actual_Time − Requested_Time) — mənfi ola bilməz
    v_delay := GREATEST(
        0,
        CEIL(EXTRACT(EPOCH FROM (p_actual_return_time - p_requested_time)) / 60.0)::INTEGER
             - COALESCE(p_requested_minutes, 0)
    );

    -- Total = Requested + 2 × Delay
    RETURN QUERY SELECT v_delay, COALESCE(p_requested_minutes, 0) + 2 * v_delay;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_close_expired_appeals()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_count INTEGER;
BEGIN
    WITH expired AS (
        UPDATE fine_appeals
        SET status = 'EXPIRED'
        WHERE status = 'PENDING'
          AND fine_id IN (SELECT id FROM fines WHERE appeal_window_closes_at <= now())
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM expired;
    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_detect_unauthorized_absences(p_date date DEFAULT (CURRENT_DATE - 1))
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_count INTEGER;
BEGIN
    WITH expected AS (
        SELECT sa.employee_id, sa.tenant_id, e.store_id
        FROM shift_assignments sa
        JOIN employees e ON e.id = sa.employee_id
        WHERE sa.shift_date = p_date
          AND NOT sa.is_off_day
          AND e.is_active
    ),
    missing AS (
        SELECT ex.*
        FROM expected ex
        LEFT JOIN attendance_records ar
               ON ar.employee_id = ex.employee_id
              AND ar.work_date = p_date
              AND ar.check_in_status = 'VERIFIED'
        WHERE ar.id IS NULL
    ),
    inserted AS (
        INSERT INTO attendance_records
            (tenant_id, employee_id, store_id, work_date,
             check_in_status, is_unauthorized_absence)
        SELECT m.tenant_id, m.employee_id, m.store_id, p_date, 'NOT_STARTED', TRUE
        FROM missing m
        WHERE m.store_id IS NOT NULL
        ON CONFLICT (employee_id, work_date)
        DO UPDATE SET is_unauthorized_absence = TRUE
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM inserted;

    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_escalate_task_deadlines()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_count INTEGER;
BEGIN
    WITH overdue AS (
        UPDATE tasks
        SET status = 'OVERDUE', escalated_at = now()
        WHERE status IN ('OPEN', 'EVIDENCE_SUBMITTED')
          AND deadline < now()
          AND escalated_at IS NULL
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM overdue;
    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_escalate_verification_timeouts()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_count INTEGER := 0;
BEGIN
    WITH limits AS (
        SELECT tenant_id,
               COALESCE(MAX(limit_value::INTEGER), 45) AS timeout_minutes
        FROM system_limits
        WHERE limit_key = 'VERIFICATION_TIMEOUT_MINUTES'
        GROUP BY tenant_id
    ),
    escalated_leaves AS (
        UPDATE leave_requests lr
        SET status = 'TIMEOUT_ESCALATED', escalated_at = now()
        FROM limits l
        WHERE lr.tenant_id = l.tenant_id
          AND lr.status = 'PENDING_RETURN_VERIFICATION'
          AND lr.escalated_at IS NULL
          AND lr.return_claimed_time < now() - make_interval(mins => l.timeout_minutes)
        RETURNING 1
    ),
    escalated_checkins AS (
        UPDATE attendance_records ar
        SET escalated_at = now()
        FROM limits l
        WHERE ar.tenant_id = l.tenant_id
          AND ar.check_in_status = 'PENDING_VERIFICATION'
          AND ar.escalated_at IS NULL
          AND ar.requested_at < now() - make_interval(mins => l.timeout_minutes)
        RETURNING 1
    )
    SELECT (SELECT count(*) FROM escalated_leaves)
         + (SELECT count(*) FROM escalated_checkins) INTO v_count;

    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_notify_points_reset_upcoming()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_next_reset DATE;
    v_count INTEGER;
BEGIN
    v_next_reset := CASE
        WHEN CURRENT_DATE < make_date(EXTRACT(YEAR FROM CURRENT_DATE)::INT, 7, 1)
            THEN make_date(EXTRACT(YEAR FROM CURRENT_DATE)::INT, 7, 1)
        ELSE make_date(EXTRACT(YEAR FROM CURRENT_DATE)::INT + 1, 1, 1)
    END;

    IF v_next_reset - CURRENT_DATE <> 14 THEN
        RETURN 0;
    END IF;

    WITH notified AS (
        INSERT INTO notifications (tenant_id, recipient_id, category, title_az, body_az)
        SELECT DISTINCT pl.tenant_id, pl.employee_id, 'POINTS_RESET_UPCOMING',
               'Xal balansınız 14 gün sonra sıfırlanacaq',
               'İstifadə olunmamış satış xallarınız ' || v_next_reset ||
               ' tarixində sıfırlanacaq. Mükafat mübadiləsi üçün son fürsət.'
        FROM points_ledger pl
        WHERE pl.status = 'ACTIVE'
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM notified;
    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_prune_check_ins()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_count INTEGER;
BEGIN
    WITH pruned AS (
        DELETE FROM tenant_check_ins
        WHERE checked_in_at < now() - INTERVAL '180 days'
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM pruned;
    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_prune_expired_backups()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_count INTEGER;
BEGIN
    WITH pruned AS (
        DELETE FROM backup_records
        WHERE retention_until < CURRENT_DATE AND restored_at IS NULL
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM pruned;
    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_prune_expired_sessions()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_count INTEGER;
BEGIN
    WITH pruned AS (
        DELETE FROM auth_sessions
        WHERE absolute_expiry < now() - INTERVAL '7 days'
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM pruned;
    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_prune_notifications()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_count INTEGER;
BEGIN
    WITH pruned AS (
        DELETE FROM notifications
        WHERE created_at < now() - INTERVAL '90 days'
          AND read_at IS NOT NULL
          AND NOT is_critical
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM pruned;
    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_reset_sales_points()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_period_start DATE;
    v_count INTEGER;
BEGIN
    IF NOT ((EXTRACT(MONTH FROM CURRENT_DATE) = 1 OR EXTRACT(MONTH FROM CURRENT_DATE) = 7)
            AND EXTRACT(DAY FROM CURRENT_DATE) = 1) THEN
        RETURN 0;
    END IF;

    v_period_start := CURRENT_DATE;

    WITH reset_rows AS (
        UPDATE points_ledger
        SET status = 'REVERSED', corrected_at = now()
        WHERE status = 'ACTIVE' AND period_start < v_period_start
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM reset_rows;

    INSERT INTO audit_logs (action, entity_type, reason, after_state)
    VALUES ('SALES_POINTS_SEMIANNUAL_RESET', 'points_ledger',
            '6 aylıq hard-reset (bölmə 6)',
            jsonb_build_object('period_start', v_period_start, 'reset_rows', v_count));

    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.cron_update_license_payment_status()
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_count INTEGER;
BEGIN
    WITH overdue AS (
        UPDATE license_tenants
        SET status = 'ODENIS_GOZLENILIR'
        WHERE status = 'AKTIV'
          AND next_payment_date IS NOT NULL
          AND next_payment_date < CURRENT_DATE
        RETURNING 1
    )
    SELECT count(*) INTO v_count FROM overdue;
    RETURN v_count;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.current_tenant_id()
 RETURNS uuid
 LANGUAGE plpgsql
 STABLE
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_raw TEXT := current_setting('app.tenant_id', TRUE);
BEGIN
    IF v_raw IS NULL OR v_raw = '' THEN
        RETURN NULL;
    END IF;
    RETURN v_raw::UUID;
EXCEPTION WHEN invalid_text_representation THEN
    RETURN NULL;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_announcement_target_scope()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_scope TEXT;
BEGIN
    SELECT scope INTO v_scope FROM announcements WHERE id = NEW.announcement_id;
    IF v_scope IS DISTINCT FROM 'STORE_LIST' THEN
        RAISE EXCEPTION
            'ELAN ƏHATƏSİ ZİDDİYYƏTİ: "%" əhatəli elana mağaza hədəfi əlavə '
            'edilə bilməz — hədəf yalnız STORE_LIST əhatəsində mənalıdır (#19)',
            COALESCE(v_scope, 'NAMƏLUM');
    END IF;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_anti_fraud_segregation()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_is_anti_fraud   BOOLEAN;
    v_is_camera_only  BOOLEAN;
    v_excl_camera     BOOLEAN;
    v_position_code   TEXT;
    v_priority        SMALLINT;
    v_is_camera_type  BOOLEAN;
    v_is_store_tier   BOOLEAN;
BEGIN
    SELECT is_anti_fraud, is_camera_only, excludes_camera_role
      INTO v_is_anti_fraud, v_is_camera_only, v_excl_camera
      FROM permission_flags
     WHERE code = NEW.flag_code;

    IF NOT COALESCE(v_is_anti_fraud, FALSE)
       AND NOT COALESCE(v_is_camera_only, FALSE)
       AND NOT COALESCE(v_excl_camera, FALSE) THEN
        RETURN NEW;
    END IF;

    IF TG_TABLE_NAME = 'position_permissions' THEN
        SELECT code, priority, is_camera_type, is_store_tier
          INTO v_position_code, v_priority, v_is_camera_type, v_is_store_tier
          FROM positions WHERE id = NEW.position_id;
    ELSE
        SELECT p.code, p.priority, p.is_camera_type, p.is_store_tier
          INTO v_position_code, v_priority, v_is_camera_type, v_is_store_tier
          FROM employees e JOIN positions p ON p.id = e.position_id
         WHERE e.id = NEW.user_id;
    END IF;

    -- (a) Sistem rolları — adbaad qadağa (dəyişmir).
    -- (b) Prioritet 4 (ən aşağı pillə, `RolePriority.STAFF`) — HƏR rol,
    --     custom da daxil. Domen `_PRIORITY_TO_ROLE[STAFF] = SELLER` ilə
    --     eyni nəticəni verir. 048-ə qədər burada 3 yazılırdı.
    -- (c) T6: `is_store_tier` — custom rol AÇIQ ŞƏKİLDƏ "mağaza-pilləli"
    --     işarələnibsə, kodundan/prioritetindən ASILI OLMAYARAQ (a)/(b) ilə
    --     EYNİ qadağaya tabedir (bax `positions.is_store_tier` sütun şərhi,
    --     §3; domen qarşılığı `PermissionFlag.assert_grantable_to`-dakı
    --     `is_store_tier_role`).
    IF v_position_code IN ('MAGAZA_MENECERI', 'SATICI')
       OR COALESCE(v_priority, 0) >= 4
       OR COALESCE(v_is_store_tier, FALSE) THEN
        RAISE EXCEPTION
            'ANTI-FRAUD POZUNTUSU: "%" flag-i "%" rolundakı istifadəçiyə verilə bilməz '
            '(bölmə 3, vəzifə ayrılığı hardlock-u; prioritet=%)',
            NEW.flag_code, COALESCE(v_position_code, '?'), COALESCE(v_priority, -1);
    END IF;

    IF COALESCE(v_excl_camera, FALSE) AND COALESCE(v_is_camera_type, FALSE) THEN
        RAISE EXCEPTION
            'VƏZİFƏ AYRILIĞI: "%" flag-i kamera-tipli rola verilə bilməz '
            '(cəriməni yaradan onu təsdiq edə bilməz)', NEW.flag_code;
    END IF;

    IF COALESCE(v_is_camera_only, FALSE) AND NOT COALESCE(v_is_camera_type, FALSE) THEN
        RAISE EXCEPTION
            'ANTI-FRAUD POZUNTUSU: "%" flag-i yalnız kamera-tipli rollarda ola bilər',
            NEW.flag_code;
    END IF;

    -- SEC-001: kamera-tipli rol dual-control TƏSDİQİNİ daşıya bilməz.
    IF NEW.flag_code = 'can_approve_dual_control_override'
       AND COALESCE(v_is_camera_type, FALSE) THEN
        RAISE EXCEPTION
            'SEC-001: dual-control təsdiqi kamera-tipli rola verilə bilməz';
    END IF;

    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_app_job_run_transition()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    IF OLD.status = 'SUCCEEDED' AND NEW.status <> 'SUCCEEDED' THEN
        RAISE EXCEPTION
            'PLANLAYICI POZUNTUSU: tamamlanmış icra yenidən açıla bilməz '
            '(iş %, slot %) — idempotentlik zəmanəti',
            OLD.job_key, OLD.scheduled_for;
    END IF;
    -- Slotun kimliyi DONDURULUR: `job_key`/`scheduled_for` dəyişsəydi, sətir
    -- BAŞQA slotun qeydinə çevrilər və unikal açar öz mənasını itirərdi.
    IF NEW.job_key IS DISTINCT FROM OLD.job_key
       OR NEW.scheduled_for IS DISTINCT FROM OLD.scheduled_for THEN
        RAISE EXCEPTION
            'PLANLAYICI POZUNTUSU: icra qeydinin kimliyi (iş açarı / slot) '
            'dəyişdirilə bilməz (iş %)', OLD.job_key;
    END IF;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_append_only()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    RAISE EXCEPTION
        'APPEND-ONLY POZUNTUSU: "%" cədvəlində % əməliyyatı qadağandır — '
        'audit izi dəyişdirilə və ya silinə bilməz (bölmə 4)',
        TG_TABLE_NAME, TG_OP;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_exemption_requires_compensation()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_enabled BOOLEAN;
BEGIN
    IF NEW.status <> 'ACTIVE' THEN
        RETURN NEW;
    END IF;

    SELECT is_enabled INTO v_enabled
      FROM feature_toggles
     WHERE tenant_id = NEW.tenant_id
       AND module_key = 'DUAL_CONTROL';

    -- Sətir YOXDURSA modul AÇIQ sayılır (fayl başlığındakı izah) — `FOUND`
    -- yoxlaması `v_enabled IS NULL` ilə eyni nəticəni verir, çünki sütun
    -- `NOT NULL`-dur.
    IF v_enabled IS NOT NULL AND NOT v_enabled THEN
        RAISE EXCEPTION
            'KOMPENSASİYA KİLİDİ (SEC-020): "DUAL_CONTROL" modulu söndürülüb — '
            'Face Control istisnası kompensasiya edici nəzarət olmadan aktiv ola '
            'bilməz (facecontrol.md bənd 14). Əvvəlcə modulu aktivləşdirin.';
    END IF;

    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_face_exemption_compensation()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_active INTEGER;
BEGIN
    IF NEW.module_key <> 'DUAL_CONTROL' OR NEW.is_enabled THEN
        RETURN NEW;
    END IF;

    -- HƏM statusa, HƏM `expires_at`-a baxılır — `FaceExemptionRepository.
    -- list_active` ilə EYNİ meyar. Yalnız statusa baxsaydıq, gecəlik iş
    -- işləməyəndə (terminal söndürülüb) faktiki olaraq bitmiş istisna modulu
    -- əbədi kilidləyərdi: qoruma öz sahibini bloklayardı.
    SELECT COUNT(*) INTO v_active
      FROM face_control_exemptions
     WHERE tenant_id = NEW.tenant_id
       AND status = 'ACTIVE'
       AND expires_at > now();

    IF v_active > 0 THEN
        RAISE EXCEPTION
            'KOMPENSASİYA KİLİDİ (SEC-020): "DUAL_CONTROL" modulu % aktiv üz-təsdiqi '
            'istisnasının YEGANƏ kompensasiya edici nəzarətidir (facecontrol.md bənd 14) '
            've söndürülə bilməz. Əvvəlcə həmin istisnaları ləğv edin.', v_active;
    END IF;

    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_flag_attributes_immutable()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    IF NEW.is_anti_fraud       IS DISTINCT FROM OLD.is_anti_fraud
    OR NEW.is_camera_only      IS DISTINCT FROM OLD.is_camera_only
    OR NEW.excludes_camera_role IS DISTINCT FROM OLD.excludes_camera_role
    OR NEW.hardlock_level      IS DISTINCT FROM OLD.hardlock_level THEN
        RAISE EXCEPTION
            'DƏYİŞMƏZ ATRİBUT: "%" flag-inin təhlükəsizlik atributları '
            'dəyişdirilə bilməz (bölmə 3 — struktur zəmanət, konfiqurasiya deyil). '
            'Fərqli davranış lazımdırsa YENİ flag yaradın.', OLD.code;
    END IF;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_grantor_owns_flag()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_actor        UUID;
    v_actor_code   TEXT;
    v_actor_effect permission_effect;
    v_role_granted BOOLEAN;
    v_owns         BOOLEAN;
BEGIN
    -- (1) Yalnız VERMƏ halı — geri alma yoxlanılmır.
    IF TG_TABLE_NAME = 'position_permissions' THEN
        IF NOT NEW.granted THEN
            RETURN NEW;
        END IF;
    ELSE  -- user_permission_overrides
        IF NEW.effect <> 'GRANT' THEN
            RETURN NEW;
        END IF;
    END IF;

    -- (1a) İDEMPOTENT TƏKRAR YAZILIŞ — YENİ səlahiyyət qərarı deyil.
    --      `EmployeeRepository._sync_overrides()` işçinin HƏR yazılışında bütün
    --      override sətirlərini yenidən UPSERT edir (`ON CONFLICT DO UPDATE`),
    --      `PositionRepository._sync_flags()` isə rolun bütün flag-lərini. Yəni
    --      bu trigger köhnə, ARTIQ TƏSDİQLƏNMİŞ sətirlər üçün də işə düşür və
    --      onun nəticəsi ÜÇÜNCÜ şəxsin (səlahiyyət verənin) sonrakı vəziyyətindən
    --      asılıdır. İstisna olmasaydı belə hal yaranardı: Admin qanuni şəkildə
    --      flag verir → sonra Admin-in həmin flag-i geri alınır → artıq
    --      SATICI-nın adını redaktə etmək belə mümkün olmur, çünki dəyişməyən
    --      override sətri trigger-ə ilişir.
    --
    --      Domen də məhz belə davranır: `apply_override()` YALNIZ yeni qərarı
    --      yoxlayır, mövcud sətrin təkrar yazılışını yox. Sətir hərfi-hərfinə
    --      eyni qaldıqda əlavə hüquq yaranmır — istisna boşluq açmır.
    --
    --      `ON CONFLICT DO UPDATE`-də BEFORE INSERT trigger-i KONFLİKT AŞKAR
    --      EDİLMƏZDƏN ƏVVƏL işə düşür, ona görə yoxlama `TG_OP`-a görə deyil,
    --      cədvəldə eyni sətrin MÖVCUDLUĞUNA görə aparılır.
    IF TG_TABLE_NAME = 'position_permissions' THEN
        IF EXISTS (
            SELECT 1 FROM position_permissions pp
             WHERE pp.position_id = NEW.position_id
               AND pp.flag_code   = NEW.flag_code
               AND pp.granted     = NEW.granted
               AND pp.granted_by IS NOT DISTINCT FROM NEW.granted_by
        ) THEN
            RETURN NEW;
        END IF;
    ELSIF EXISTS (
        SELECT 1 FROM user_permission_overrides upo
         WHERE upo.user_id    = NEW.user_id
           AND upo.flag_code  = NEW.flag_code
           AND upo.effect     = NEW.effect
           AND upo.granted_by IS NOT DISTINCT FROM NEW.granted_by
           AND upo.expires_at IS NOT DISTINCT FROM NEW.expires_at
    ) THEN
        RETURN NEW;
    END IF;

    v_actor := NEW.granted_by;

    -- (2) SEED / BOOTSTRAP İSTİSNASI — MƏCBURİDİR.
    --     `schema.sql` §23 (rol → flag defolt təyinatı), §24
    --     (`seed_tenant_defaults`) və §25 (DEV tenant) `position_permissions`
    --     sətirlərini `granted_by` OLMADAN yazır: o anda hələ heç bir işçi
    --     mövcud deyil, yəni "verən" də yoxdur. Bu istisna olmasaydı tenant
    --     ümumiyyətlə qurula bilməzdi (ilk Root da daxil olmaqla — onun rolu
    --     seed-dən flag alır). `user_permission_overrides` tərəfində sütun
    --     `NOT NULL`-dur, ona görə istisna yalnız rol cədvəlinə aiddir.
    IF v_actor IS NULL THEN
        RETURN NEW;
    END IF;

    SELECT p.code INTO v_actor_code
      FROM employees e
      JOIN positions p ON p.id = e.position_id
     WHERE e.id = v_actor;

    -- (3) Aktor işçi cədvəlində tapılmadı. `position_permissions.granted_by`
    --     sütununda FK YOXDUR (silinmiş işçinin ID-si qala bilər), həmçinin
    --     RLS aktorun sətrini gizlədə bilər. `enforce_hierarchy_guard` eyni
    --     vəziyyətdə `RETURN NEW` edir — davranışı ondan fərqləndirmək iki
    --     trigger-in eyni yazıya fərqli qərar verməsi demək olardı.
    IF v_actor_code IS NULL THEN
        RETURN NEW;
    END IF;

    -- (4) Root istisnası (yuxarıdakı 2-ci bənd).
    IF v_actor_code = 'ROOT' THEN
        RETURN NEW;
    END IF;

    -- (5) Effektiv sahiblik: fərdi override → rol-defolt → FALSE.
    SELECT upo.effect INTO v_actor_effect
      FROM user_permission_overrides upo
     WHERE upo.user_id = v_actor
       AND upo.flag_code = NEW.flag_code
       AND (upo.expires_at IS NULL OR upo.expires_at > now());

    IF v_actor_effect IS NOT NULL THEN
        v_owns := (v_actor_effect = 'GRANT');
    ELSE
        SELECT COALESCE(pp.granted, FALSE) INTO v_role_granted
          FROM employees e
          LEFT JOIN position_permissions pp
                 ON pp.position_id = e.position_id
                AND pp.flag_code = NEW.flag_code
         WHERE e.id = v_actor;
        v_owns := COALESCE(v_role_granted, FALSE);
    END IF;

    IF NOT v_owns THEN
        RAISE EXCEPTION
            'SELF-ESCALATION GUARD: "%" flag-i səlahiyyəti verən istifadəçidə '
            '(%) aktiv deyil — özündə olmayan icazə başqasına və ya rola '
            'verilə bilməz (bölmə 3)', NEW.flag_code, v_actor;
    END IF;

    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_hierarchy_guard()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_actor_priority   SMALLINT;
    v_subject_priority SMALLINT;
    v_actor_code       TEXT;
BEGIN
    SELECT p.priority INTO v_actor_priority
    FROM employees e JOIN positions p ON p.id = e.position_id WHERE e.id = NEW.granted_by;

    SELECT p.priority INTO v_subject_priority
    FROM employees e JOIN positions p ON p.id = e.position_id WHERE e.id = NEW.user_id;

    IF v_actor_priority IS NULL OR v_subject_priority IS NULL THEN
        RETURN NEW;
    END IF;

    SELECT p.code INTO v_actor_code
    FROM employees e JOIN positions p ON p.id = e.position_id WHERE e.id = NEW.granted_by;

    -- QƏRAR SEC-006: YALNIZ `Root` bərabər-pillə qaydasından azaddır.
    -- `CEO` də priority 0-dadır, lakin bölmə 3 "eyni pillədəki istifadəçilərin
    -- icazələrinə HEÇ VAXT müdaxilə edə bilməz" deyir — ona görə CEO ↔ CEO
    -- (və CEO → Root) müdaxiləsi bloklanır. Əks halda bir CEO digərinin
    -- səlahiyyətlərini sükutla ala bilərdi.
    -- Root istisnası zəruridir: əks halda tenant-ın ilk Root-u heç kimə
    -- (o cümlədən digər Root-a) icazə verə bilməzdi və sistem kilidlənərdi.
    IF v_actor_code = 'ROOT' THEN
        RETURN NEW;
    END IF;

    IF v_subject_priority <= v_actor_priority THEN
        RAISE EXCEPTION
            'STRICT HIERARCHY GUARD: yalnız öz iyerarxiya pilləsindən CİDDİ ŞƏKİLDƏ '
            'aşağı istifadəçilərin icazələrinə toxunmaq olar (aktor priority=%, '
            'hədəf priority=%) (bölmə 3)', v_actor_priority, v_subject_priority;
    END IF;

    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_open_shift_claim_transition()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    -- GERİ BURAXMA (OP-4): YALNIZ bu keçiddə sahiblik silinə bilər.
    -- Blok birinci gəlir, çünki aşağıdakı «sahib dondurulur» yoxlaması
    -- `claimed_by`-ın NULL-a düşməsini də sahib dəyişikliyi sayardı.
    IF OLD.status = 'CLAIMED' AND NEW.status = 'OPEN' THEN
        IF NEW.claimed_by IS NOT NULL OR NEW.claimed_at IS NOT NULL THEN
            RAISE EXCEPTION
                'AÇIQ NÖVBƏ POZUNTUSU: geri buraxılan elanda tutulma sahələri '
                'təmizlənməlidir (elan %) — OPEN sətirdə sahib ola bilməz (#16, OP-4)',
                OLD.id;
        END IF;
        RETURN NEW;
    END IF;

    -- Qalibin sahibliyi dondurulur: status dəyişməsə də `claimed_by` redaktə
    -- edilə bilməz.
    IF OLD.status = 'CLAIMED' AND NEW.claimed_by IS DISTINCT FROM OLD.claimed_by THEN
        RAISE EXCEPTION
            'AÇIQ NÖVBƏ POZUNTUSU: tutulmuş elanın sahibi dəyişdirilə bilməz '
            '(elan %, mövcud sahib %) — ilk basan qazanır (#16)',
            OLD.id, OLD.claimed_by;
    END IF;

    IF NEW.status = OLD.status THEN
        RETURN NEW;
    END IF;

    IF OLD.status <> 'OPEN' THEN
        RAISE EXCEPTION
            'AÇIQ NÖVBƏ KEÇİDİ RƏDD EDİLDİ: "%" statusundakı elan "%" statusuna '
            'keçə bilməz — yalnız OPEN elan tutula və ya ləğv edilə bilər, '
            'tutulmuş elan isə YALNIZ geri buraxıla bilər (#16, OP-4)',
            OLD.status, NEW.status;
    END IF;

    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_permission_hardlock()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_level SMALLINT;
    v_priority SMALLINT;
    v_position_code TEXT;
BEGIN
    SELECT hardlock_level INTO v_level FROM permission_flags WHERE code = NEW.flag_code;
    IF COALESCE(v_level, 0) = 0 THEN
        RETURN NEW;
    END IF;

    IF TG_TABLE_NAME = 'position_permissions' THEN
        IF NOT NEW.granted THEN
            RETURN NEW;
        END IF;
        SELECT code, priority INTO v_position_code, v_priority
        FROM positions WHERE id = NEW.position_id;
    ELSE
        IF NEW.effect <> 'GRANT' THEN
            RETURN NEW;
        END IF;
        SELECT p.code, p.priority INTO v_position_code, v_priority
        FROM employees e JOIN positions p ON p.id = e.position_id
        WHERE e.id = NEW.user_id;
    END IF;

    -- Səviyyə 1: YALNIZ Root (CEO-ya belə verilmir)
    IF v_level = 1 AND v_position_code <> 'ROOT' THEN
        RAISE EXCEPTION
            'HARDLOCK POZUNTUSU: "%" flag-i YALNIZ Root roluna məxsusdur (bölmə 3, '
            'dörd-səviyyəli hardlock iyerarxiyası, səviyyə 1)', NEW.flag_code;
    END IF;

    -- Səviyyə 2: Root VƏ CEO. Prioritet ayrılığından SONRA da qayda EYNİDİR:
    -- hardlock "flag kimə VERİLƏ BİLƏR" sualına cavabdır, "kim kimə toxuna
    -- bilər" sualına yox — ikincisi Strict Hierarchy Guard-ındır.
    IF v_level = 2 AND v_position_code NOT IN ('ROOT', 'CEO') THEN
        RAISE EXCEPTION
            'HARDLOCK POZUNTUSU: "%" flag-i yalnız Root/CEO rollarına verilə bilər '
            '(bölmə 3, səviyyə 2)', NEW.flag_code;
    END IF;

    -- Səviyyə 3: Admin-ə həvalə edilə bilər, amma operativ rollardan aşağı YOX.
    -- 048: hədd 1-dən 2-yə qalxdı — yeni modeldə Root=0, CEO=1, Admin=2.
    -- Domen qarşılığı `HardlockLevel.allows()` və orada müqayisə SİMVOLLADIR
    -- (`role.default_priority <= RolePriority.ADMIN`), yəni sürüşməni özü udur.
    IF v_level = 3 AND COALESCE(v_priority, 9) > 2 THEN
        RAISE EXCEPTION
            'HARDLOCK POZUNTUSU: "%" flag-i yalnız priority <= 2 olan rollara '
            '(Root/CEO/Admin) verilə bilər (bölmə 3, səviyyə 3)', NEW.flag_code;
    END IF;

    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_position_flag_hierarchy()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_result           position_permissions%ROWTYPE;
    v_position_id      UUID;
    v_flag_code        TEXT;
    v_actor            UUID;
    v_actor_code       TEXT;
    v_actor_priority   SMALLINT;
    v_target_code      TEXT;
    v_target_priority  SMALLINT;
    v_hardlock         SMALLINT;
BEGIN
    -- BEFORE trigger-i sətri qaytarmalıdır; `DELETE` üçün bu, `OLD`-dur.
    IF TG_OP = 'DELETE' THEN
        v_result      := OLD;
        v_position_id := OLD.position_id;
        v_flag_code   := OLD.flag_code;
        -- Silmədə aktor yalnız sessiya kontekstindən bilinir (fayl başlığına bax).
        -- Pozulmuş GUC dəyəri `current_tenant_id()` (§27) ilə EYNİ cür udulur:
        -- kontekst oxuna bilmirsə "aktor naməlumdur" halına düşürük, çünki
        -- `::uuid` çevirmə xətası bütün texniki silmə əməliyyatlarını
        -- (miqrasiya 003-dəki təmizləmə kimi) anlaşılmaz şəkildə çökdürərdi.
        BEGIN
            v_actor := NULLIF(current_setting('app.user_id', TRUE), '')::uuid;
        EXCEPTION WHEN invalid_text_representation THEN
            v_actor := NULL;
        END;
    ELSE
        v_result      := NEW;
        v_position_id := NEW.position_id;
        v_flag_code   := NEW.flag_code;
        -- INSERT/UPDATE-də `granted_by` avtoritetdir: digər üç trigger də
        -- (anti-fraud, hardlock, sahiblik) qərarını məhz ona görə verir.
        v_actor       := NEW.granted_by;
    END IF;

    -- Sistem seed-i / kontekstsiz texniki yazı — fayl başlığındakı izaha bax.
    IF v_actor IS NULL THEN
        RETURN v_result;
    END IF;

    SELECT p.code, p.priority INTO v_actor_code, v_actor_priority
      FROM employees e
      JOIN positions p ON p.id = e.position_id
     WHERE e.id = v_actor;

    -- Aktor tapılmadı: `position_permissions.granted_by`-da FK yoxdur, həmçinin
    -- RLS aktorun sətrini gizlədə bilər. `enforce_hierarchy_guard` eyni halda
    -- sətri buraxır — iki trigger eyni yazıya fərqli qərar verməməlidir.
    IF v_actor_code IS NULL THEN
        RETURN v_result;
    END IF;

    SELECT p.code, p.priority INTO v_target_code, v_target_priority
      FROM positions p
     WHERE p.id = v_position_id;

    IF v_target_priority IS NULL THEN
        RETURN v_result;
    END IF;

    SELECT hardlock_level INTO v_hardlock
      FROM permission_flags
     WHERE code = v_flag_code;

    -- (b) MÜTLƏQ ROOT_ONLY — iyerarxiya müqayisəsindən AYRI və ona BAXMAYARAQ.
    --     `ROOT` üçün SEC-006 istisnası BURADA tətbiq olunmur: bu, pillə
    --     müqayisəsi deyil, mütləq sahiblik qaydasıdır.
    IF COALESCE(v_hardlock, 0) = 1 THEN
        IF v_actor_code <> 'ROOT' THEN
            RAISE EXCEPTION
                'HARDLOCK POZUNTUSU (səviyyə 1): "%" flag-inə YALNIZ Root toxuna '
                'bilər — verilməsi də, geri alınması da (bölmə 3). Aktor rolu: %',
                v_flag_code, v_actor_code;
        END IF;
        IF v_target_code <> 'ROOT' THEN
            RAISE EXCEPTION
                'HARDLOCK POZUNTUSU (səviyyə 1): "%" flag-i yalnız Root rolunda '
                'ola bilər — "%" roluna əlavə edilə və oradan götürülə bilməz '
                '(bölmə 3)', v_flag_code, v_target_code;
        END IF;
    END IF;

    -- (a) STRICT HIERARCHY GUARD.
    -- QƏRAR SEC-006: YALNIZ `Root` bərabər-pillə qaydasından azaddır — bölmə 3
    -- eyni pilləyə müdaxiləni qadağan edir (CEO ↔ CEO, Admin ↔ Admin).
    -- Root istisnası zəruridir: əks halda Root ÖZ rolunun flag dəstini redaktə
    -- edə bilməzdi (`v_target_priority <= v_actor_priority` özünə də düşür).
    --
    -- SEC-019 QEYDİ (miqrasiya 048): bu fayl yazılanda `CEO` də priority
    -- 0-da idi, yəni «CEO Root roluna toxuna bilmir» nəticəsi bərabər-pillə
    -- şərtindən çıxırdı. 048 modeli düzəltdi (`Root`=0, `CEO`=1) və AŞAĞIDAKI
    -- SQL DƏYİŞMƏDİ: müqayisə NİSBİDİR, `ROOT` istisnası isə rol KODU ilə
    -- verilir — hər ikisi sürüşmədən asılı deyil. `0 <= 1` şərti indi
    -- iyerarxiyanın təbii nəticəsi kimi işə düşür.
    IF v_actor_code = 'ROOT' THEN
        RETURN v_result;
    END IF;

    IF v_target_priority <= v_actor_priority THEN
        RAISE EXCEPTION
            'STRICT HIERARCHY GUARD: yalnız öz iyerarxiya pilləsindən CİDDİ '
            'ŞƏKİLDƏ aşağı rolun icazələrinə toxunmaq olar (aktor priority=%, '
            'hədəf rol=%, hədəf priority=%) (bölmə 3)',
            v_actor_priority, v_target_code, v_target_priority;
    END IF;

    RETURN v_result;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_position_template_protection()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    IF current_tenant_id() IS NULL THEN
        RETURN OLD;
    END IF;

    IF OLD.tenant_id IS NULL THEN
        RAISE EXCEPTION
            'İ5 QORUYUCUSU: qlobal şablon mövqe (id=%) kirayəçi sessiyasından '
            'dəyişdirilə/silinə bilməz — bu RLS yazı siyasətinin ARTIQ '
            'bloklaması lazım olan hərəkətin İKİNCİ qatıdır', OLD.id;
    END IF;

    RETURN OLD;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_root_only_flag_revoke()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_level      SMALLINT;
    v_actor_code TEXT;
BEGIN
    SELECT hardlock_level INTO v_level FROM permission_flags WHERE code = OLD.flag_code;
    -- Flag artıq kataloqdan silinibsə (`ON DELETE CASCADE`) `v_level` NULL
    -- olur — `COALESCE(..., 0)` bunu "adi flag" kimi oxuyur, bloklamır.
    IF COALESCE(v_level, 0) <> 1 THEN
        RETURN OLD;
    END IF;

    SELECT p.code INTO v_actor_code
      FROM employees e
      JOIN positions p ON p.id = e.position_id
     WHERE e.id = NULLIF(current_setting('app.user_id', TRUE), '')::uuid;

    -- Sessiya kontekstsiz (seed/planlayıcı/DOWN-rollback) — digər üç
    -- qoruyucu ilə EYNİ qərar (bax modul başlığı).
    IF v_actor_code IS NULL THEN
        RETURN OLD;
    END IF;

    IF v_actor_code <> 'ROOT' THEN
        RAISE EXCEPTION
            'HARDLOCK (səviyyə 1): ROOT_ONLY flag-in "%" geri alınması '
            'yalnız Root tərəfindən edilə bilər (bölmə 3)', OLD.flag_code;
    END IF;

    RETURN OLD;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_self_escalation_guard()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    IF NEW.granted_by = NEW.user_id THEN
        RAISE EXCEPTION
            'SELF-ESCALATION GUARD: istifadəçi öz icazə sətrinə toxuna bilməz '
            '(effekt: % — GRANT və DENY üçün eyni qayda, bölmə 3)', NEW.effect;
    END IF;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_server_created_at()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    -- Şərtsiz təyinat: `IS NULL` yoxlaması qoyulsaydı, client sadəcə dəyər
    -- göndərməklə qapını yan keçərdi — halbuki qapının SƏBƏBİ məhz odur.
    NEW.created_at := now();
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_server_employee_deactivated_at()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    IF NOT NEW.is_active AND OLD.is_active THEN
        NEW.deactivated_at := now();
    ELSIF NEW.is_active AND NOT OLD.is_active THEN
        NEW.deactivated_at := NULL;
    END IF;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_server_published_at()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    IF NEW.published_at IS NOT NULL AND OLD.published_at IS NULL THEN
        NEW.published_at := now();
    END IF;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_store_face_throttle_lockout()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_max_attempts    INTEGER;
    v_lockout_minutes INTEGER;
BEGIN
    NEW.updated_at := now();

    IF TG_OP = 'INSERT' THEN
        NEW.window_started_at := now();
        NEW.failed_count := 1;
        NEW.locked_until := NULL;
        RETURN NEW;
    END IF;

    -- BUDAQLANMA SİQNALI (bax başlıq): sayğaca toxunmayan yazı sayğacı
    -- irəli aparmır. Üz repozitoriyasında belə çağırış HAZIRDA YOXDUR —
    -- qol İKİ trigger-in eyni qalması üçün saxlanılır.
    IF NEW.failed_count = OLD.failed_count THEN
        RETURN NEW;
    END IF;

    -- HƏDD PIN KANALI İLƏ ORTAQDIR (bax başlıq) — yeni açar oxunmur.
    SELECT COALESCE(
             (SELECT limit_value::INTEGER FROM system_limits
               WHERE tenant_id = NEW.tenant_id
                 AND limit_key = 'KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS'),
             20
           ) INTO v_max_attempts;
    SELECT COALESCE(
             (SELECT limit_value::INTEGER FROM system_limits
               WHERE tenant_id = NEW.tenant_id
                 AND limit_key = 'KIOSK_STORE_PIN_LOCKOUT_MINUTES'),
             15
           ) INTO v_lockout_minutes;

    -- PƏNCƏRƏ BİTİBMİ — 075-dəki DÜZƏLDİLMİŞ qayda: `locked_until` doludursa
    -- YEGANƏ etibarlı mənbə ODUR (kilid həddin AŞILDIĞI anda hesablanır və
    -- `window_started_at + lockout`-dan SONRA bitir); `NULL` isə pəncərənin
    -- öz sərhədi ilə yoxlanılır.
    IF (OLD.locked_until IS NOT NULL AND now() >= OLD.locked_until)
       OR (OLD.locked_until IS NULL
           AND OLD.window_started_at IS NOT NULL
           AND now() >= OLD.window_started_at + make_interval(mins => v_lockout_minutes))
    THEN
        NEW.window_started_at := now();
        NEW.failed_count := 1;
        NEW.locked_until := NULL;
        RETURN NEW;
    END IF;

    NEW.window_started_at := COALESCE(OLD.window_started_at, now());
    NEW.failed_count := OLD.failed_count + 1;
    IF NEW.failed_count >= v_max_attempts THEN
        NEW.locked_until := now() + make_interval(mins => v_lockout_minutes);
    ELSE
        NEW.locked_until := OLD.locked_until;
    END IF;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_store_pin_throttle_lockout()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_max_attempts    INTEGER;
    v_lockout_minutes INTEGER;
BEGIN
    -- TIME-1: sütun ŞƏRTSİZ server vaxtına məcbur edilir (bax modul başlığı,
    -- `enforce_server_created_at()` ilə eyni fəlsəfə).
    NEW.updated_at := now();

    -- `TG_OP = 'INSERT'` AYRICA, BİRİNCİ yoxlanılır: `OLD` INSERT trigger-ində
    -- TƏYİN OLUNMAYIB (bağlanmamış sətirdir, sadəcə `NULL` skalyar DEYİL) —
    -- İKİ AYRI budaq, birinci `OLD`-a HEÇ TOXUNMUR.
    IF TG_OP = 'INSERT' THEN
        NEW.window_started_at := now();
        NEW.failed_count := 1;
        NEW.locked_until := NULL;
        RETURN NEW;
    END IF;

    -- BUDAQLANMA SİQNALI (bax modul başlığı): bu, `update_last_seen_store()`
    -- çağırışıdır (YALNIZ `store_id` dəyişir, sayğac/kilid TOXUNULMUR).
    IF NEW.failed_count = OLD.failed_count THEN
        RETURN NEW;
    END IF;

    -- Bu nöqtədən sonra `record_failure()`-dir — `OLD` TƏHLÜKƏSİZ istinad
    -- edilə bilər.
    SELECT COALESCE(
             (SELECT limit_value::INTEGER FROM system_limits
               WHERE tenant_id = NEW.tenant_id
                 AND limit_key = 'KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS'),
             20
           ) INTO v_max_attempts;
    SELECT COALESCE(
             (SELECT limit_value::INTEGER FROM system_limits
               WHERE tenant_id = NEW.tenant_id
                 AND limit_key = 'KIOSK_STORE_PIN_LOCKOUT_MINUTES'),
             15
           ) INTO v_lockout_minutes;

    -- PƏNCƏRƏ BİTİBMİ — DÜZƏLİŞ (team-lead-in tapdığı dizayn qüsuru,
    -- dövrə 3 çarpaz-sual): SƏHV versiya YALNIZ `window_started_at +
    -- lockout_minutes`-i yoxlayırdı. Bu, `locked_until`-dan SİSTEMATİK
    -- FƏRQLİDİR: `locked_until` HƏDD AŞILAN ANDA (`now() + lockout`)
    -- hesablanır, `window_started_at` isə pəncərənin BİRİNCİ uğursuz
    -- cəhdinin anıdır — ARADA vaxt keçə bilər (məs. sayğac 10-cu dəqiqədə
    -- həddə çatır, kilid 25-ci dəqiqəyə qədər davam edir), yəni
    -- `locked_until` HƏMİŞƏ `window_started_at + lockout`-dan SONRA və ya
    -- ONA BƏRABƏRDİR. Köhnə şərt kilid HƏLƏ QÜVVƏDƏYKƏN (15-ci dəqiqədə)
    -- pəncərəni "bitmiş" sayıb sayğacı VAXTINDAN ƏVVƏL sıfırlayırdı —
    -- terminalı FAKTİKİ kilid müddətindən TEZ açırdı.
    --
    -- DOĞRU QAYDA: `locked_until` DOLUDURSA (kilid BAŞ VERİB), YEGANƏ
    -- etibarlı mənbə ODUR. `locked_until` HƏLƏ NULL-dırsa (bu pəncərədə
    -- HƏLƏ hədd aşılmayıb), pəncərənin ÖZÜ `window_started_at + lockout`
    -- ilə bitir.
    --
    -- SƏRHƏD (`now() = locked_until`): domendəki `TerminalPinThrottle.
    -- is_locked()` `now < locked_until` (SƏRT) işlədir — yəni `now =
    -- locked_until` ANINDA artıq "bloklanmayıb". Bura görə `<=` (bərabərlik
    -- DAXİL) işlədilir ki, EYNİ ANDA iki qərar TOQQUŞMASIN: `is_locked()`
    -- `False` deyirsə, trigger DƏ pəncərəni "bitib" saymalıdır — əks halda
    -- domen "açıqdır" deyər, DB isə köhnə sayğacı SAXLAYIB YENİ cəhdi
    -- artırar, nəticədə sayğac HƏDDİ DƏRHAL YENİDƏN AŞAR (əbədi-kilid
    -- riski, `qa`-nın tapdığı sərhəd ssenarisi).
    --
    -- QƏSDƏN İKİQAT QAYDA (CLAUDE.md §5): bu SƏRT sərhəd EYNİ ZAMANDA
    -- `TerminalPinThrottle.advance_after_failure()`-də (Python, dövrə 4,
    -- `value_objects/pin_throttle.py`) TƏKRARLANIR — o, `InMemoryPinThrottle`
    -- sınaq sahtəsinin icra etdiyi spesifikasiyadır. BİRİNİ dəyişən DİGƏRİNİ
    -- DƏ dəyişməlidir, əks halda SQL və Python fərqli anda fərqli qərar verər.
    IF OLD.window_started_at IS NULL
       OR (OLD.locked_until IS NOT NULL AND OLD.locked_until <= now())
       OR (OLD.locked_until IS NULL
           AND OLD.window_started_at + make_interval(mins => v_lockout_minutes) <= now()) THEN
        NEW.window_started_at := now();
        NEW.failed_count := 1;
        NEW.locked_until := NULL;
        RETURN NEW;
    END IF;

    -- ARTIQ KİLİDLİDİR (`locked_until` doludur VƏ hələ keçməyib — yuxarıdakı
    -- pəncərə-bitmə şərti bunu artıq İSTİSNA edib) — DÜZƏLİŞ (team-lead-in
    -- tapdığı İKİNCİ qüsur): SƏHV versiya bu halda da sayğacı artırır VƏ
    -- `locked_until`-u HƏR YENİ cəhddə YENİDƏN hesablayırdı — nəticə, davam
    -- edən hücumçu kilidi SONSUZA qədər UZADA bilirdi (hər cəhd növbəti
    -- `lockout_minutes`-i sıfırdan başladırdı). DOĞRU DAVRANIŞ: kilid MÜDDƏTİ
    -- artıq TƏYİN OLUNUB — sayğac DONUR, `locked_until` UZANMIR. Yeni cəhd
    -- YALNIZ `updated_at`-ı görür (yuxarıda artıq tətbiq olunub).
    IF OLD.locked_until IS NOT NULL AND OLD.locked_until > now() THEN
        NEW.window_started_at := OLD.window_started_at;
        NEW.failed_count := OLD.failed_count;
        NEW.locked_until := OLD.locked_until;
        RETURN NEW;
    END IF;

    -- EYNİ pəncərədə DAVAM, HƏLƏ KİLİDLİ DEYİL — sayğac OLD-dan artırılır
    -- (client-in göndərdiyi dəyər YOX), həddə YENİ çatanda kilid TƏYİN olunur.
    NEW.window_started_at := OLD.window_started_at;
    NEW.failed_count := OLD.failed_count + 1;
    IF NEW.failed_count >= v_max_attempts THEN
        NEW.locked_until := now() + make_interval(mins => v_lockout_minutes);
    ELSE
        NEW.locked_until := OLD.locked_until;
    END IF;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.enforce_support_chat_throttle_lockout()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_max_per_minute  INTEGER;
    v_lockout_minutes INTEGER;
BEGIN
    NEW.updated_at := now();

    IF TG_OP = 'INSERT' THEN
        NEW.window_started_at := now();
        NEW.message_count := 1;
        NEW.locked_until := NULL;
        RETURN NEW;
    END IF;

    -- BUDAQLANMA SİQNALI (`store_face_throttle` ilə eyni naxış): sayğaca
    -- toxunmayan yazı sayğacı irəli aparmır.
    IF NEW.message_count = OLD.message_count THEN
        RETURN NEW;
    END IF;

    -- Açarlar YALNIZ bu cədvəl üçündür — `SUPPORT_CHAT_*` heç bir başqa
    -- kanalla PAYLAŞILMIR (bax fayl başlığı, `store_face_throttle`-dan fərq).
    SELECT COALESCE(
             (SELECT limit_value::INTEGER FROM system_limits
               WHERE tenant_id = NEW.tenant_id
                 AND limit_key = 'SUPPORT_CHAT_MAX_MESSAGES_PER_MINUTE'),
             20
           ) INTO v_max_per_minute;
    SELECT COALESCE(
             (SELECT limit_value::INTEGER FROM system_limits
               WHERE tenant_id = NEW.tenant_id
                 AND limit_key = 'SUPPORT_CHAT_LOCKOUT_MINUTES'),
             5
           ) INTO v_lockout_minutes;

    -- PƏNCƏRƏ BİTİBMİ — SABİT 1 DƏQİQƏ (bax fayl başlığı: bu, tələbin
    -- TƏRİFİDİR, Root parametri DEYİL). `store_pin_throttle`-un "düzəldilmiş
    -- qayda"sı ilə eyni: `locked_until` doludursa YEGANƏ etibarlı mənbə
    -- ODUR.
    IF (OLD.locked_until IS NOT NULL AND now() >= OLD.locked_until)
       OR (OLD.locked_until IS NULL
           AND OLD.window_started_at IS NOT NULL
           AND now() >= OLD.window_started_at + INTERVAL '1 minute')
    THEN
        NEW.window_started_at := now();
        NEW.message_count := 1;
        NEW.locked_until := NULL;
        RETURN NEW;
    END IF;

    NEW.window_started_at := COALESCE(OLD.window_started_at, now());
    NEW.message_count := OLD.message_count + 1;
    IF NEW.message_count >= v_max_per_minute THEN
        NEW.locked_until := now() + make_interval(mins => v_lockout_minutes);
    ELSE
        NEW.locked_until := OLD.locked_until;
    END IF;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.license_scope_tenant_id()
 RETURNS uuid
 LANGUAGE plpgsql
 STABLE
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_claim TEXT;
BEGIN
    IF current_tenant_id() IS NOT NULL THEN
        RETURN current_tenant_id();
    END IF;
    -- PostgREST claim-ləri JSON kimi ötürülür; sahə yoxdursa NULL qayıdır.
    v_claim := current_setting('request.jwt.claims', TRUE);
    IF v_claim IS NULL OR v_claim = '' THEN
        RETURN NULL;
    END IF;
    RETURN (v_claim::JSONB ->> 'tenant_id')::UUID;
EXCEPTION WHEN OTHERS THEN
    -- Yararsız claim → NULL → heç bir sətir görünmür (fail-closed).
    RETURN NULL;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.run_all_scheduled_jobs()
 RETURNS TABLE(job_name text, affected_rows integer)
 LANGUAGE plpgsql
 SECURITY DEFINER
 SET search_path TO 'kompasos', 'pg_temp'
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    RETURN QUERY
    SELECT 'escalate_verification_timeouts'::TEXT,
           run_scheduled_job('escalate_verification_timeouts',
                             'kompasos.cron_escalate_verification_timeouts()');
    RETURN QUERY
    SELECT 'escalate_task_deadlines'::TEXT,
           run_scheduled_job('escalate_task_deadlines',
                             'kompasos.cron_escalate_task_deadlines()');
    RETURN QUERY
    SELECT 'close_expired_appeals'::TEXT,
           run_scheduled_job('close_expired_appeals',
                             'kompasos.cron_close_expired_appeals()');
    RETURN QUERY
    SELECT 'detect_unauthorized_absences'::TEXT,
           run_scheduled_job('detect_unauthorized_absences',
                             'kompasos.cron_detect_unauthorized_absences()');
    RETURN QUERY
    SELECT 'reset_sales_points'::TEXT,
           run_scheduled_job('reset_sales_points', 'kompasos.cron_reset_sales_points()');
    RETURN QUERY
    SELECT 'notify_points_reset_upcoming'::TEXT,
           run_scheduled_job('notify_points_reset_upcoming',
                             'kompasos.cron_notify_points_reset_upcoming()');
    RETURN QUERY
    SELECT 'update_license_payment_status'::TEXT,
           run_scheduled_job('update_license_payment_status',
                             'kompasos.cron_update_license_payment_status()');
    RETURN QUERY
    SELECT 'prune_expired_backups'::TEXT,
           run_scheduled_job('prune_expired_backups',
                             'kompasos.cron_prune_expired_backups()');
    RETURN QUERY
    SELECT 'prune_expired_sessions'::TEXT,
           run_scheduled_job('prune_expired_sessions',
                             'kompasos.cron_prune_expired_sessions()');
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.run_scheduled_job(p_job_name text, p_sql text)
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_id      BIGINT;
    v_result  INTEGER;
BEGIN
    INSERT INTO scheduled_job_runs (job_name) VALUES (p_job_name) RETURNING id INTO v_id;
    BEGIN
        EXECUTE 'SELECT ' || p_sql INTO v_result;
        UPDATE scheduled_job_runs
        SET finished_at = now(), affected_rows = v_result, succeeded = TRUE
        WHERE id = v_id;
        RETURN v_result;
    EXCEPTION WHEN OTHERS THEN
        UPDATE scheduled_job_runs
        SET finished_at = now(), succeeded = FALSE,
            error_message = 'SQLSTATE ' || SQLSTATE || ' (' || p_job_name || ')'
        WHERE id = v_id;
        RAISE WARNING 'Planlaşdırılmış job uğursuz oldu (%): %', p_job_name, SQLERRM;
        RETURN -1;
    END;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_analytics_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('WORKLOAD_FAIRNESS_MAX_GAP', '4', 'INTEGER', '1', '60',
         'Son 30 gündə iki işçinin təyin olunmuş iş günü sayı arasındakı fərq bu '
         'həddi aşarsa, «İş-Yükü Ədalətliliyi» widget-ində «fərqli» nişanı alır '
         '(v2backlog.md Faza 6.5)')
     ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_annual_leave_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'ANNUAL_LEAVE_BASE_ENTITLEMENT_DAYS', '21.00', 'DECIMAL', '1', '60',
         'Baza illik məzuniyyət haqqı (gün)'),
        (NEW.tenant_id, 'ANNUAL_LEAVE_SENIORITY_PERIOD_YEARS', '5', 'INTEGER', '1', '40',
         'Staj əlavəsinin dövrü (il)'),
        (NEW.tenant_id, 'ANNUAL_LEAVE_SENIORITY_BONUS_DAYS', '1.00', 'DECIMAL', '0', '10',
         'Hər staj dövrünə düşən əlavə gün'),
        (NEW.tenant_id, 'ANNUAL_LEAVE_SENIORITY_BONUS_MAX_DAYS', '5.00', 'DECIMAL', '0', '30',
         'Staj əlavəsinin tavanı (gün)'),
        (NEW.tenant_id, 'ANNUAL_LEAVE_CARRYOVER_MAX_DAYS', '5.00', 'DECIMAL', '0', '60',
         'Növbəti ilə köçürülə bilən maksimum gün'),
        (NEW.tenant_id, 'ANNUAL_LEAVE_CARRYOVER_DEADLINE_MONTH', '3', 'INTEGER', '1', '12',
         '"İstifadə et ya itir" son tarixinin ayı'),
        (NEW.tenant_id, 'ANNUAL_LEAVE_CARRYOVER_DEADLINE_DAY', '31', 'INTEGER', '1', '31',
         '"İstifadə et ya itir" son tarixinin günü'),
        (NEW.tenant_id, 'ANNUAL_LEAVE_ACCRUAL_PERIOD', 'ANNUAL', 'TEXT', NULL, NULL,
         'Haqqın qazanılma dövrü (ANNUAL / QUARTERLY / MONTHLY)'),
        (NEW.tenant_id, 'ANNUAL_LEAVE_ACCRUAL_RATE_DAYS_PER_PERIOD', '0.00', 'DECIMAL', '0', '31',
         'Dövr başına gün (0 = illik haqq ÷ dövr sayı)'),
        (NEW.tenant_id, 'ANNUAL_LEAVE_DAY_COUNT_MODE', 'WORKING_DAYS', 'TEXT', NULL, NULL,
         'Gün sayma rejimi (WORKING_DAYS / CALENDAR_DAYS)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_application_layer_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'SUPPORT_FIRST_RESPONSE_SLA_HOURS', '24', 'INTEGER', '1', '720',
         'Dəstək müraciətinə ilk cavab üçün hədəf (saat)'),
        (NEW.tenant_id, 'SUPPORT_RESOLUTION_SLA_HOURS', '72', 'INTEGER', '1', '2160',
         'Dəstək müraciətinin tam həlli üçün hədəf (saat)'),
        (NEW.tenant_id, 'SUPPORT_SLA_AT_RISK_RATIO', '0.75', 'DECIMAL', '0.10', '0.99',
         'Hədəfin hansı hissəsindən sonra müraciət «risk altında» sayılsın'),
        (NEW.tenant_id, 'CRASH_WIDESPREAD_INSTALLATION_THRESHOLD', '3', 'INTEGER', '2', '1000',
         'Çökmə neçə fərqli quraşdırmada təkrarlananda «kütləvi» sayılsın'),
        (NEW.tenant_id, 'CRASH_DASHBOARD_TOP_LIMIT', '10', 'INTEGER', '1', '500',
         'Çökmə panelində göstərilən ən yüksək prioritetli qrup sayı'),
        (NEW.tenant_id, 'SHIFT_SWAP_MAX_LEAD_DAYS', '90', 'INTEGER', '1', '365',
         'Növbə dəyişmə sorğusu ən çox neçə gün irəli üçün göndərilə bilər'),
        (NEW.tenant_id, 'LICENSE_PAYMENT_REMINDER_OFFSET_DAYS', '-7,-3,-1,1,7', 'TEXT',
         NULL, NULL,
         'Ödəniş xatırlatma cədvəli (gün): mənfi = bitmədən əvvəl, müsbət = sonra'),
        (NEW.tenant_id, 'SALES_REVIEW_QUEUE_PAGE_SIZE', '200', 'INTEGER', '1', '5000',
         '«Şübhəli Satışlar» növbəsinin bir oxunuşda gətirdiyi sətir sayı'),
        (NEW.tenant_id, 'AUDIT_LOG_MAX_PAGE_SIZE', '500', 'INTEGER', '1', '5000',
         'Audit jurnalı səhifəsinin TAVANI — ekranın donmasına qarşı qoruyucu'),
        (NEW.tenant_id, 'AUDIT_LOG_DEFAULT_PAGE_SIZE', '100', 'INTEGER', '1', '5000',
         'Audit jurnalı ekranının başlanğıc səhifə ölçüsü'),
        (NEW.tenant_id, 'BACKUP_HISTORY_PAGE_SIZE', '60', 'INTEGER', '1', '1000',
         'Bərpa nöqtələri siyahısının bir oxunuşda gətirdiyi sətir sayı'),
        (NEW.tenant_id, 'ANNOUNCEMENT_LIST_PAGE_SIZE', '50', 'INTEGER', '1', '1000',
         'Elan admin siyahısının bir oxunuşda gətirdiyi sətir sayı'),
        (NEW.tenant_id, 'SUPPORT_THREAD_PAGE_SIZE', '20', 'INTEGER', '1', '500',
         'Dəstək widget-inin bir oxunuşda gətirdiyi mövzu sayı'),
        (NEW.tenant_id, 'SYNC_CONFLICT_PAGE_SIZE', '100', 'INTEGER', '1', '2000',
         'Sinxronizasiya konflikti inbox-unun bir oxunuşda gətirdiyi sətir sayı'),
        (NEW.tenant_id, 'SETUP_RECOMMENDED_ADMIN_COUNT', '2', 'INTEGER', '1', '20',
         'Tövsiyə olunan minimum Root/CEO hesab sayı — BLOKLAMIR, xəbərdarlıq verir')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_attendance_counting_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY', '1', 'INTEGER', '0', '1',
         'Təsdiqlənmiş illik məzuniyyət günü Gündəlik Tabeldə «faktiki işlənilən '
         'gün» sayğacına daxil edilsinmi (1 = sayılır, 0 = yalnız fiziki iş '
         'günləri sayılır). Ekran etiketi dəyişmir — status həmişə «Məzuniyyətdə»')
      ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_attrition_risk_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'ATTRITION_FINE_TREND_WEIGHT', '5', 'INTEGER', '0', '100',
         '#21 — son pəncərənin sonuncu yarımında ƏLAVƏ hər cərimə üçün bal '
         '(artım, mütləq say yox)'),
        (NEW.tenant_id, 'ATTRITION_ATTENDANCE_VIOLATION_WEIGHT', '8', 'INTEGER', '0', '100',
         '#21 — eyni pəncərədə hər icazəsiz davamiyyət pozuntusuna bal'),
        (NEW.tenant_id, 'ATTRITION_NEW_HIRE_RISK_POINTS', '15', 'INTEGER', '0', '100',
         '#21 — staj yeni-işçi həddindən az olduqda verilən sabit bal'),
        (NEW.tenant_id, 'ATTRITION_NEW_HIRE_THRESHOLD_MONTHS', '3', 'INTEGER', '0', '24',
         '#21 — bu neçə aydan az staj "yeni işçi" sayılır'),
        (NEW.tenant_id, 'ATTRITION_LEAVE_USAGE_WEIGHT', '20', 'INTEGER', '0', '100',
         '#21 — aylıq icazə limitinin TAM (100%) istifadəsinə qarşılıq maksimum bal'),
        (NEW.tenant_id, 'ATTRITION_WINDOW_MONTHS', '3', 'INTEGER', '1', '24',
         '#21 — cərimə artımı/davamiyyət pozuntusu siqnallarının baxdığı ay sayı'),
        (NEW.tenant_id, 'ATTRITION_HIGH_RISK_THRESHOLD', '70', 'INTEGER', '0', '100',
         '#21 — bu bal həddindən (daxil) yuxarı "yüksək risk" sayılır və Store '
         'Manager → HR_Admin bildiriş zəncirini işə salır')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_behavior_baseline_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'BEHAVIOR_BASELINE_WINDOW_DAYS', '30', 'INTEGER', '7', '90',
         '#8 — Davranış baz xəttinin hesablandığı gün sayı (son N gün)'),
        (NEW.tenant_id, 'BEHAVIOR_ANOMALY_THRESHOLD_MINUTES', '45', 'INTEGER', '5', '240',
         '#8 — Bugünkü check-in baz xəttindən neçə dəqiqə sapanda anomaliya '
         'elan edilsin'),
        (NEW.tenant_id, 'BEHAVIOR_BASELINE_MIN_SAMPLE_SIZE', '5', 'INTEGER', '1', '90',
         '#8 — Anomaliya elan edilməzdən əvvəl baz xəttin minimum neçə günlük '
         'müşahidəyə əsaslanmalı olduğu'),
        (NEW.tenant_id, 'BEHAVIOR_ANOMALY_SIGMA_MULTIPLIER', '2.0', 'DECIMAL', '0.5', '5.0',
         '#8 — Sapma işçinin öz standart kənarlaşmasının neçə qatını keçəndə '
         'ciddiyyət bir pillə yuxarı qalxsın')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_behavior_pair_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('BEHAVIOR_PAIR_CORRELATION_THRESHOLD', '90', 'INTEGER', '50', '100',
         'Ortaq iş günlərinin bu faizində iki işçinin girişləri sinxron pəncərədə '
         'üst-üstə düşərsə, «davranış-cüt» istisnası yazılır (korrelyasiya-həddi, '
         'v2backlog.md Faza 7)'),
        ('BEHAVIOR_PAIR_MIN_SHARED_DAYS', '10', 'INTEGER', '3', '60',
         'Davranış-cüt tapıntısı üçün iki işçinin EYNİ mağazada işlədiyi minimum '
         'gün sayı — az nümunədən «cütlük» çıxarılmır'),
        ('BEHAVIOR_PAIR_SYNC_MINUTES', '5', 'INTEGER', '1', '120',
         'İki giriş anının arasındaki maksimum fərq ki, onlar «birlikdə giriş» '
         'sayılsın')
     ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_br_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'LEAVE_ALLOWANCE_SOURCE', 'LEAVE_TYPE', 'TEXT', NULL, NULL,
         'İcazə güzəştinin mənbəyi (BR-001): LEAVE_TYPE / FIXED / NONE'),
        (NEW.tenant_id, 'LEAVE_ALLOWANCE_FIXED_MINUTES', '0', 'INTEGER', '0', '1440',
         'Sabit güzəşt müddəti — yalnız mənbə FIXED olduqda tətbiq olunur'),
        (NEW.tenant_id, 'DELAY_FINE_RATE_PER_MINUTE', '0.00', 'DECIMAL', '0', '100',
         'Gecikmə dəqiqəsinin AZN dəyəri (BR-002). Defolt 0.')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_branding_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO tenant_branding (tenant_id)
    VALUES (NEW.tenant_id)
    ON CONFLICT (tenant_id) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_break_parameters_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'LUNCH_BREAK_DURATION_MINUTES', '60', 'INTEGER', '1', '480',
         'Nahar fasiləsinin müddəti (dəqiqə) — yalnız məlumatlandırıcı'),
        (NEW.tenant_id, 'LUNCH_BREAK_DAILY_COUNT', '1', 'INTEGER', '0', '10',
         'Nahar fasiləsi gündə neçə dəfə — aşılma bloklamır, xəbərdarlıq edir'),
        (NEW.tenant_id, 'TEA_BREAK_DURATION_MINUTES', '15', 'INTEGER', '1', '480',
         'Çay fasiləsinin müddəti (dəqiqə) — yalnız məlumatlandırıcı'),
        (NEW.tenant_id, 'TEA_BREAK_DAILY_COUNT', '2', 'INTEGER', '0', '10',
         'Çay fasiləsi gündə neçə dəfə — aşılma bloklamır, xəbərdarlıq edir')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;

    INSERT INTO leave_types (tenant_id, name_az, default_duration_minutes, break_kind)
    VALUES
        (NEW.tenant_id, 'Nahar Fasiləsi', 60, 'LUNCH'),
        (NEW.tenant_id, 'Çay Fasiləsi',   15, 'TEA')
    ON CONFLICT (tenant_id, name_az) DO NOTHING;

    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_bulk_operations_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'BULK_IMPORT_MAX_ROWS', '300', 'INTEGER', '10', '5000',
         'CSV toplu işçi idxalının maksimum sətir sayı'),
        (NEW.tenant_id, 'BULK_IMPORT_PREVIEW_ERROR_LIMIT', '50', 'INTEGER', '5', '500',
         'Önizləmədə göstərilən xəta sətri sayının tavanı')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_campaign_weight_limit_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('STAFFING_CAMPAIGN_WEIGHT_MULTIPLIER', '1.5', 'DECIMAL', '1.0', '5.0',
         'Kampaniya günlərinin növbə təklifindəki çəkisi. 1.5 = kampaniya günü '
         'adi gündən yarım qat çox sayılır; 1.0 çəkini tamamilə söndürür. '
         'Kampaniya tarixləri «Kampaniya Dövrləri» bölməsindən daxil edilir')
     ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_communication_performance_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'ANNOUNCEMENT_VISIBILITY_DAYS', '14', 'INTEGER', '1', '90',
         '#19 — Elan İşçi Ana Ekranında NEÇƏ GÜN görünsün (geri çəkilməyibsə belə)'),
        (NEW.tenant_id, 'PERFORMANCE_REVIEW_PERIOD_TYPE', 'MONTHLY', 'TEXT', NULL, NULL,
         '#20 — Qiymətləndirmə formasının DEFOLT dövr granulyarlığı: '
         'MONTHLY (aylıq) və ya QUARTERLY (rüblük)'),
        (NEW.tenant_id, 'PERFORMANCE_REVIEW_KPI_CATALOG',
         'KEYFIYYET:İş Keyfiyyəti;MEHSULDARLIQ:Məhsuldarlıq;'
         'KOMANDA_ISI:Komanda İşi;MUSTERI_XIDMETI:Müştəri Xidməti',
         'TEXT', NULL, NULL,
         '#20 — Qiymətləndirmə formasının KPI siyahısı ("KOD:Ad;KOD:Ad" formatı)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_device_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('MAX_REGISTERED_DEVICES', '25', 'INTEGER', '1', '10000',
         'Eyni vaxtda aktiv ola bilən maksimum cihaz sayı (lisenziya həddi)'),
        ('DEVICE_APPROVAL_REQUIRED', '1', 'INTEGER', '0', '1',
         'Yeni cihaz admin təsdiqi gözləsinmi (1) yoxsa avtomatik aktiv olsun (0)'),
        ('DEVICE_INACTIVITY_DAYS', '90', 'INTEGER', '1', '3650',
         'Bu qədər gün görünməyən cihaz avtomatik bloklanır və sayğacdan çıxır')
      ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_domain_value_object_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'SALES_POINTS_CURRENCY_PER_POINT', '100', 'DECIMAL', '1', '100000',
         'Neçə AZN brutto satış 1 xal qazandırır'),
        (NEW.tenant_id, 'SALES_POINTS_DISPUTE_WINDOW_HOURS', '72', 'INTEGER', '1', '8760',
         'Xal etirazı pəncərəsi (saat) — cərimə pəncərəsindən AYRI parametr'),
        (NEW.tenant_id, 'SALES_POINTS_RESET_NOTICE_DAYS', '14', 'INTEGER', '1', '90',
         '6 aylıq xal sıfırlanmasından neçə gün əvvəl bildiriş göndərilsin'),
        (NEW.tenant_id, 'LICENSE_CHECK_IN_INTERVAL_SECONDS', '86400', 'INTEGER', '300', '604800',
         'Lisenziya sətrinin dövri yoxlama aralığı (saniyə)'),
        (NEW.tenant_id, 'LICENSE_RETRY_INTERVAL_SECONDS', '3600', 'INTEGER', '60', '86400',
         'Uğursuz lisenziya yoxlamasından sonra növbəti cəhdə qədər gözləmə (saniyə)'),
        (NEW.tenant_id, 'LICENSE_BLOCKED_RECHECK_INTERVAL_SECONDS', '900', 'INTEGER',
         '60', '86400',
         'Tətbiq bloklanmış vəziyyətdə yoxlama aralığı (saniyə)'),
        (NEW.tenant_id, 'LICENSE_MIN_OFFLINE_GRACE_DAYS', '7', 'INTEGER', '1', '14',
         'Offline qrace bandının aşağı ucu (gün) — DB CHECK-i ilə eyni tavan'),
        (NEW.tenant_id, 'LICENSE_MAX_OFFLINE_GRACE_DAYS', '14', 'INTEGER', '1', '14',
         'Offline qrace bandının yuxarı ucu (gün) — DB CHECK-i ilə eyni tavan'),
        (NEW.tenant_id, 'LICENSE_DEFAULT_OFFLINE_GRACE_DAYS', '14', 'INTEGER', '1', '14',
         'Qrace dəyəri oxunmadıqda işlənən defolt (gün)'),
        (NEW.tenant_id, 'LICENSE_EXTENSION_DAYS', '30', 'INTEGER', '1', '365',
         'Developer Panelindəki "1 Ay Uzat" düyməsinin əlavə etdiyi gün sayı'),
        (NEW.tenant_id, 'LICENSE_CLOCK_ROLLBACK_TOLERANCE_SECONDS', '300', 'INTEGER',
         '30', '900',
         'Saatın geri çəkilməsinin manipulyasiya sayılma həddi (saniyə) — tavan SƏRTDİR'),
        (NEW.tenant_id, 'LICENSE_EXPIRY_WARNING_DAYS', '7', 'INTEGER', '1', '90',
         'Lisenziya müddətinin bitməsinə neçə gün qalanda xəbərdarlıq göstərilsin'),
        (NEW.tenant_id, 'UPDATE_CHECK_INTERVAL_SECONDS', '86400', 'INTEGER', '300', '604800',
         'Yeni buraxılış kataloqunun arxa fon yoxlama aralığı (saniyə)'),
        (NEW.tenant_id, 'UPDATE_RETRY_INTERVAL_SECONDS', '7200', 'INTEGER', '60', '86400',
         'Uğursuz yenilənmə cəhdindən sonra gözləmə (saniyə)'),
        (NEW.tenant_id, 'UPDATE_MAX_PACKAGE_BYTES', '536870912', 'INTEGER',
         '1048576', '1073741824',
         'Quraşdırıcı faylın maksimum ölçüsü (bayt) — diski dolduran fayla qarşı'),
        (NEW.tenant_id, 'ERP_SYNC_PAGE_SIZE', '500', 'INTEGER', '1', '5000',
         'Bir 1C sorğusunda gətirilən sənəd sayı'),
        (NEW.tenant_id, 'ERP_NAME_MATCH_THRESHOLD', '0.87', 'DECIMAL', '0.70', '1.00',
         'Ad-əsaslı uyğunlaşmanın qəbul həddi — aşağı hüdud SƏRTDİR'),
        (NEW.tenant_id, 'LEAVE_TYPE_MAX_DURATION_MINUTES', '720', 'INTEGER', '1', '1440',
         'İcazə Növünün tövsiyə olunan müddəti üçün yuxarı hədd (dəqiqə)'),
        (NEW.tenant_id, 'DB_MIGRATION_DRAIN_TIMEOUT_SECONDS', '300', 'INTEGER', '30', '3600',
         'Offline buferin boşalmasını gözləmə həddi (saniyə)'),
        (NEW.tenant_id, 'DB_MIGRATION_MAX_WINDOW_MINUTES', '120', 'INTEGER', '1', '1440',
         'Texniki fasilə pəncərəsinin yuxarı həddi (dəqiqə)'),
        (NEW.tenant_id, 'EVIDENCE_THUMBNAIL_MAX_EDGE_PX', '320', 'INTEGER', '64', '1024',
         'Siyahıdakı kiçik sübut şəklinin maksimum kənarı (piksel)'),
        (NEW.tenant_id, 'EVIDENCE_FULL_MAX_EDGE_PX', '1600', 'INTEGER', '320', '4096',
         'Açılan sübut şəklinin maksimum kənarı (piksel)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_dual_control_timeout_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'DUAL_CONTROL_APPROVAL_TIMEOUT_MINUTES', '480', 'INTEGER', '30', '1440',
         'Manual vaxt düzəlişinin ikinci təsdiqi ən çox neçə dəqiqə gözləyə bilər. '
         'Müddət dolanda sorğu LƏĞV olunur, orijinal vaxt qüvvədə qalır.')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_employee_document_expiry_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS', '30,14,7', 'TEXT', NULL, NULL,
         '#17 — Sənəd bitmə tarixinə neçə gün qalanda xəbərdarlıq göndərilsin '
         '(vergüllə ayrılmış tam ədədlər, məs. "30,14,7")')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_erp_connector_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'ERP_FILE_EXCHANGE_SYNC_INTERVAL_SECONDS', '86400', 'INTEGER',
         '300', '604800',
         'Fayl-mübadiləsi tipli 1C serverinin defolt sinxronizasiya dövrü (saniyə). '
         'Defolt 86400 = gündə bir dəfə, çünki fayl mübadiləsi real-vaxt deyil və '
         'yeni məlumat yalnız 1C-dəki gecəlik ixrac işlədikdə yaranır. Bu dəyər '
         'YALNIZ yeni serverin defoltudur — mövcud serverin dövrü sətrin öz '
         'sahəsindədir və sihirbazdan dəyişdirilir. HTTP/COM serverlərinə TƏSİR '
         'ETMİR (onların defoltu 300 saniyədir)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;

    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_exception_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'EXCEPTION_PAGE_SIZE', '200', 'INTEGER', '10', '1000',
         '«İstisnalar» ekranının bir dəfəyə oxuduğu sətir sayı'),
        (NEW.tenant_id, 'EXCEPTION_MAX_FINDINGS_PER_RULE', '500', 'INTEGER', '1', '5000',
         'Bir qaydanın bir icrada yarada biləcəyi maksimum istisna sayı'),
        (NEW.tenant_id, 'EXCEPTION_NOTIFY_MIN_SEVERITY', 'HIGH', 'TEXT', NULL, NULL,
         'Bu ciddiyyətdən yuxarı istisna dərhal bildiriş doğurur'),
        (NEW.tenant_id, 'EXCEPTION_REVIEW_NOTE_MIN_LENGTH', '10', 'INTEGER', '0', '500',
         'İstisna qərarı üçün minimum izah uzunluğu')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_executive_digest_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'EXECUTIVE_DIGEST_DEFAULT_FREQUENCY', 'DAILY', 'TEXT', NULL, NULL,
         'Yeni icra xülasəsi konfiqurasiyasının defolt tezliyi'),
        (NEW.tenant_id, 'EXECUTIVE_DIGEST_METRIC_CATALOG',
         'FINE_COUNT,OPEN_EXCEPTION_COUNT,LATE_CHECK_IN_COUNT,OVERTIME_HOURS,TURNOVER_RISK',
         'TEXT', NULL, NULL, 'Toggle-lənə bilən icra xülasəsi göstəricilərinin kataloqu'),
        (NEW.tenant_id, 'EXECUTIVE_DIGEST_WEEKLY_WEEKDAY', '1', 'INTEGER', '1', '7',
         'Həftəlik icra xülasəsinin göndərildiyi ISO həftə günü')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_export_preflight_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'EXPORT_STORE_ABSENCE_ANOMALY_PCT', '15.0', 'DECIMAL', '0.1', '100',
         'Mağaza üzrə anomal icazəsiz-qayıb həddi (faiz)'),
        (NEW.tenant_id, 'EXPORT_STORE_ANOMALY_MIN_EMPLOYEES', '3', 'INTEGER', '1', '100',
         'Mağaza anomaliyası üçün minimum işçi sayı'),
        (NEW.tenant_id, 'EXPORT_PERIOD_DELTA_SIGNIFICANT', '3', 'INTEGER', '1', '1000',
         'Dövr-üzrə müqayisədə əhəmiyyətli fərq həddi'),
        (NEW.tenant_id, 'EXPORT_CORRECTION_REASON_MIN_LENGTH', '10', 'INTEGER', '10', '500',
         'Manual export düzəlişində səbəbin minimum uzunluğu')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_face_control_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'FACE_ENROLLMENT_MIN_QUALITY', '0.50', 'DECIMAL', '0.10', '0.95',
         'Üz qeydiyyatı üçün minimum kadr keyfiyyəti'),
        (NEW.tenant_id, 'FACE_ENROLLMENT_FRAME_COUNT', '5', 'INTEGER', '3', '15',
         'Üz qeydiyyatında çəkilən kadr sayı (orta vektor üçün)'),
        (NEW.tenant_id, 'FACE_MISMATCH_LOCKOUT_THRESHOLD', '3', 'INTEGER', '1', '10',
         'Ardıcıl üz uyğunsuzluğu həddi (PIN həddindən ayrı)'),
        (NEW.tenant_id, 'FACE_LIVENESS_ACTIONS', 'BLINK,HEAD_TURN,SMILE', 'TEXT', NULL, NULL,
         'Aktiv liveness hərəkətlərinin kataloqu'),
        (NEW.tenant_id, 'FACE_MATCH_TOLERANCE', '0.60', 'DECIMAL', '0.20', '0.99',
         'Üz bənzərlik həddi (məsafə vahidi)'),
        (NEW.tenant_id, 'FACE_LOW_CONFIDENCE_TOLERANCE', '0.50', 'DECIMAL', '0.15', '0.98',
         'Tam etibarlı uyğunluğun sərhədi (məsafə vahidi)'),
        (NEW.tenant_id, 'FACE_REENROLLMENT_REMINDER_MONTHS', '12', 'INTEGER', '1', '60',
         'Yenidən qeydiyyat tövsiyəsinin intervalı (ay)'),
        (NEW.tenant_id, 'FACE_EXEMPTION_MAX_DAYS', '90', 'INTEGER', '1', '365',
         'Face Control istisnasının maksimum müddəti (gün)'),
        (NEW.tenant_id, 'FACE_VERIFICATION_LOG_RETENTION_MONTHS', '12', 'INTEGER', '1', '60',
         'Doğrulama jurnalının saxlanma müddəti (ay)'),
        (NEW.tenant_id, 'FACE_VERIFICATION_MAX_SECONDS', '5', 'INTEGER', '1', '60',
         'Gözlənilən maksimum doğrulama vaxtı (saniyə)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_field_report_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'FIELD_REPORT_AUDIT_INTERVAL_DAYS', '30', 'INTEGER', '1', '365',
         'Mağaza auditinin tezliyi (gün) — xatırlatma intervalı'),
        (NEW.tenant_id, 'FIELD_REPORT_MAX_PHOTOS', '10', 'INTEGER', '1', '50',
         'Bir sahə hesabatına maksimum foto sayı'),
        (NEW.tenant_id, 'FIELD_REPORT_MIN_DETAIL_LENGTH', '10', 'INTEGER', '5', '500',
         'Hesabat təsvirinin/bağlanma qeydinin minimum uzunluğu (simvol)'),
        (NEW.tenant_id, 'FIELD_REPORT_TASK_DEADLINE_DAYS', '3', 'INTEGER', '1', '30',
         'Düzəliş tapşırığının möhləti (gün)'),
        (NEW.tenant_id, 'FIELD_REPORT_TASK_ASSIGNEE_ROLE', 'MAGAZA_MENECERI', 'TEXT',
         NULL, NULL, 'Düzəliş tapşırığının təyin edildiyi rol (`positions.code`)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_history_page_size_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'SHIFT_SWAP_HISTORY_PAGE_SIZE', '50', 'INTEGER', '1', '1000',
         'İşçinin növbə-dəyişmə tarixçəsinin bir oxunuşda gətirdiyi sətir sayı'),
        (NEW.tenant_id, 'FINE_APPEAL_HISTORY_PAGE_SIZE', '50', 'INTEGER', '1', '1000',
         'İşçinin cərimə-etirazı tarixçəsinin bir oxunuşda gətirdiyi sətir sayı')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_hr_and_retention_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('EVIDENCE_UPLOAD_RETENTION_DAYS', '30', 'INTEGER', '1', '365',
         'Yüklənməsi tamamlanmış sübut sətri və həll edilmiş sinxronizasiya '
         'münaqişəsi bu terminalda neçə gün saxlanılsın. Sübut şəkli Google '
         'Drive-da QALIR — silinən yalnız yerli iz qeydidir'),
        ('FACE_ENROLLMENT_GRACE_DAYS', '7', 'INTEGER', '1', '90',
         'İşə götürüldükdən sonra üz qeydiyyatı üçün verilən möhlət (gün). '
         'Möhlət bitəndə işçi BLOKLANMIR — sətir yalnız menecerin «İstisnalar» '
         'siyahısında görünür'),
        ('FINE_APPEAL_ESCALATION_DAYS', '3', 'INTEGER', '1', '30',
         'Cavabsız qalan cərimə etirazı neçə gündən sonra İstisna Motoruna '
         'qaldırılsın. İşçinin etiraz vermə pəncərəsi ilə qarışdırılmır — bu, '
         'HR-ın cavab müddətidir'),
        ('FINE_REVIEW_OVERDUE_DAYS', '30', 'INTEGER', '7', '180',
         'Cərimə nəşr gözləmə vəziyyətində («Aylıq Cərimə İcmalı») neçə gün qala '
         'bilər. Hədd aşılanda cərimə gecikmiş sayılır: işçi onu hələ görməyib, '
         'yəni etiraz müddəti də başlamayıb')
      ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_hr_lifecycle_v2_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('FORMER_EMPLOYEE_DATA_RETENTION_MONTHS', '24', 'INTEGER', '1', '120',
         'Deaktiv işçinin şəxsi sahələri (ad, telefon və s.) neçə ay sonra '
         'anonimləşdirilsin. Audit jurnalı bu həddən istisnadır — hüquqi tələb '
         'ola bilər, buradan idarə olunmur'),
        ('EMPLOYEE_REFERRAL_BONUS_POINTS', '50', 'INTEGER', '0', '1000',
         'Yeni işçini tövsiyə edən işçiyə yazılan bonus-xal sayı. Sıfır bonusu '
         'söndürür — tövsiyə sahəsi yenə doldurulur, sadəcə xal verilmir')
     ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_infrastructure_runtime_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('PASSWORD_MIN_LENGTH', '8', 'INTEGER', '8', '128',
         'Admin-tier şifrənin minimum uzunluğu (simvol)'),
        ('BACKUP_MIN_RETENTION_DAYS', '30', 'INTEGER', '30', '3650',
         'Ehtiyat nüsxə saxlama müddətinin döşəməsi — 30-dan aşağı düşə bilməz'),
        ('BACKUP_RETENTION_DAYS', '30', 'INTEGER', '30', '3650',
         'Ehtiyat nüsxələrin saxlanma müddəti (gün)'),
        ('BACKUP_DUMP_TIMEOUT_SECONDS', '3600', 'INTEGER', '60', '86400',
         'pg_dump bu müddətdən uzun çəkərsə dayandırılır (saniyə)'),
        ('HEALTH_DISK_WARNING_PERCENT', '85.0', 'DECIMAL', '50', '99',
         'Disk doluluğu bu faizi keçəndə xəbərdarlıq'),
        ('HEALTH_DISK_CRITICAL_PERCENT', '95.0', 'DECIMAL', '55', '100',
         'Disk doluluğu bu faizi keçəndə kritik vəziyyət'),
        ('HEALTH_DB_PING_SLOW_MS', '500', 'INTEGER', '50', '60000',
         'DB ping bu müddətdən uzun çəkərsə "yavaş" sayılır (millisaniyə)'),
        ('DRIVE_QUOTA_WARNING_RATIO', '0.90', 'DECIMAL', '0.50', '1.00',
         'Google Drive kvota xəbərdarlığının doluluq həddi (nisbət)'),
        ('DRIVE_QUOTA_WARNING_COOLDOWN_DAYS', '7', 'INTEGER', '1', '90',
         'Kvota xəbərdarlığı bu qədər gündən tez təkrarlanmır'),
        ('NTP_POLL_INTERVAL_SECONDS', '300', 'INTEGER', '30', '86400',
         'NTP ölçmələri arasındakı aralıq (saniyə)'),
        ('NTP_QUERY_TIMEOUT_SECONDS', '3.0', 'DECIMAL', '1.0', '30.0',
         'Bir SNTP sorğusunun taymautu (saniyə)'),
        ('NTP_SAMPLE_TTL_SECONDS', '1800', 'INTEGER', '60', '86400',
         'Ölçmə bu müddətdən sonra "təzə" sayılmır (saniyə)'),
        ('NTP_MAX_ROUND_TRIP_SECONDS', '2.0', 'DECIMAL', '0.1', '30.0',
         'Gediş-dönüş gecikməsi bundan böyükdürsə ölçmə etibarsızdır (saniyə)'),
        ('ERP_MATCH_AMBIGUITY_MARGIN', '0.05', 'DECIMAL', '0.01', '0.50',
         'Ən yaxşı iki namizədin fərqi bundan azdırsa uyğunlaşma qəbul edilmir'),
        ('ERP_SYNC_MAX_PARALLEL_SERVERS', '4', 'INTEGER', '1', '32',
         'Eyni anda sinxronlaşdırılan 1C serverlərinin sayı'),
        ('ERP_SYNC_MAX_PAGES_PER_RUN', '10', 'INTEGER', '1', '1000',
         'Bir dövrdə bir serverdən oxunan maksimum səhifə sayı'),
        ('ERP_REQUEST_TIMEOUT_SECONDS', '30.0', 'DECIMAL', '5.0', '300.0',
         '1C OData sorğusunun taymautu (saniyə)'),
        ('ERP_MAX_RETRIES', '3', 'INTEGER', '1', '10',
         '1C sorğusunun təkrar cəhd sayı (429/5xx cavablarında)'),
        ('KIOSK_RESTART_WINDOW_MINUTES', '10', 'INTEGER', '1', '1440',
         'Kiosk yenidən-başlatma fırtınası pəncərəsi (dəqiqə)'),
        ('KIOSK_MAX_RESTARTS_PER_WINDOW', '5', 'INTEGER', '1', '100',
         'Pəncərə ərzində icazə verilən yenidən başlatma sayı'),
        ('KIOSK_RESTART_BACKOFF_SECONDS', '2,4,8,16,30', 'TEXT', '1', '3600',
         'Kiosk yenidən başlatma gözləmə cədvəli (vergüllü; hüdud hər elementə)'),
        ('DEVELOPER_DIRECTORY_STALE_DAYS', '3', 'INTEGER', '1', '365',
         'Bu qədər gün check-in etməyən quraşdırma "səssiz" sayılır'),
        ('NOTIFY_MAX_BATCH_SIZE', '25', 'INTEGER', '1', '500',
         'Bir dövrdə göndərilən maksimum gözləyən bildiriş'),
        ('NOTIFY_MAX_ATTEMPTS', '5', 'INTEGER', '1', '20',
         'Bu qədər uğursuz cəhddən sonra bildiriş "göndərilməz" sayılır'),
        ('NOTIFY_RETRY_BACKOFF_MINUTES', '1,5,15,60,240', 'TEXT', '1', '10080',
         'Bildiriş cəhdləri arası gözləmə cədvəli (vergüllü; hüdud hər elementə)'),
        ('NOTIFY_POLL_INTERVAL_SECONDS', '120', 'INTEGER', '5', '3600',
         'Bildiriş növbəsinin dövr aralığı (saniyə)'),
        ('EMAIL_SMTP_TIMEOUT_SECONDS', '15.0', 'DECIMAL', '1.0', '300.0',
         'SMTP soket taymautu (saniyə)'),
        ('CRASH_MAX_REPORTS_PER_FINGERPRINT', '3', 'INTEGER', '1', '100',
         'Eyni çökmə barmaq izi üçün bir sessiyada göndərilən hesabat tavanı'),
        ('REALTIME_POLL_INTERVAL_SECONDS', '30', 'INTEGER', '5', '3600',
         'Realtime kanalı polling rejimində sorğu aralığı (saniyə)'),
        ('REALTIME_RECONNECT_BACKOFF_SECONDS', '5,15,30,60', 'TEXT', '1', '3600',
         'WebSocket yenidən qoşulma gözləmə cədvəli (vergüllü; hüdud hər elementə)'),
        ('OFFLINE_SYNC_BATCH_SIZE', '100', 'INTEGER', '1', '5000',
         'Offline buferdən bir dövrdə sinxronlaşdırılan yazı sayı'),
        ('OFFLINE_RETRY_BACKOFF_SECONDS', '30,120,600', 'TEXT', '1', '86400',
         'Offline yazı təkrar cəhd cədvəli (vergüllü; hüdud hər elementə)'),
        ('OFFLINE_SQLITE_TIMEOUT_SECONDS', '10.0', 'DECIMAL', '1.0', '120.0',
         'Offline SQLite kilid gözləmə taymautu (saniyə)'),
        ('DB_POOL_MIN_SIZE', '1', 'INTEGER', '1', '32',
         'PostgreSQL bağlantı hovuzunun minimum ölçüsü'),
        ('DB_POOL_MAX_SIZE', '8', 'INTEGER', '1', '64',
         'PostgreSQL bağlantı hovuzunun maksimum ölçüsü'),
        ('DB_CONNECT_TIMEOUT_SECONDS', '15.0', 'DECIMAL', '1.0', '300.0',
         'Hovuzdan bağlantı gözləmə taymautu (saniyə)'),
        ('DRIVE_TOKEN_REFRESH_MARGIN_SECONDS', '60', 'INTEGER', '10', '600',
         'Access token bitməmişdən bu qədər əvvəl yenilənir (saniyə)'),
        ('DRIVE_REQUEST_TIMEOUT_SECONDS', '30.0', 'DECIMAL', '5.0', '300.0',
         'Google Drive API sorğusunun taymautu (saniyə)'),
        ('DRIVE_MAX_RETRIES', '3', 'INTEGER', '1', '10',
         'Drive API təkrar cəhd sayı (429/5xx cavablarında)'),
        ('DRIVE_OAUTH_FLOW_TIMEOUT_SECONDS', '300.0', 'DECIMAL', '30.0', '1800.0',
         'Drive razılıq axını bu müddətdən sonra ləğv edilir (saniyə)'),
        ('EVIDENCE_JPEG_QUALITY', '85', 'INTEGER', '40', '100',
         'Sübut şəklinin JPEG keyfiyyəti'),
        ('UPLOAD_CLAIM_STALE_AFTER_SECONDS', '600', 'INTEGER', '60', '86400',
         'Claim edilmiş yükləmə elementinin köhnəlmə müddəti (saniyə)'),
        ('IMAGE_CACHE_TTL_SECONDS', '2592000', 'INTEGER', '3600', '31536000',
         'Şəkil keşindəki faylın ömrü (saniyə; defolt 30 gün)'),
        ('IMAGE_CACHE_MAX_BYTES', '268435456', 'INTEGER', '16777216', '8589934592',
         'Şəkil keşinin disk tavanı (bayt; defolt 256 MB)'),
        ('PLUGIN_SANDBOX_TIMEOUT_SECONDS', '10.0', 'DECIMAL', '1.0', '300.0',
         'Plugin sandbox icra taymautu (saniyə)'),
        ('PLUGIN_SANDBOX_MAX_OUTPUT_BYTES', '1048576', 'INTEGER', '65536', '67108864',
         'Plugin prosesindən oxunan maksimum çıxış (bayt)'),
        ('UPDATE_VERIFY_TIMEOUT_SECONDS', '60.0', 'DECIMAL', '5.0', '600.0',
         'Authenticode imza yoxlamasının taymautu (saniyə)'),
        ('UPDATE_UPLOAD_TIMEOUT_SECONDS', '600.0', 'DECIMAL', '30.0', '7200.0',
         'Yeni buraxılışın Storage-ə yüklənmə taymautu (saniyə)'),
        ('UPDATE_DOWNLOAD_TIMEOUT_SECONDS', '300.0', 'DECIMAL', '30.0', '7200.0',
         'Yenilənmə paketinin endirilmə taymautu (saniyə)'),
        ('UPDATE_SIGNED_URL_TTL_SECONDS', '3600', 'INTEGER', '60', '86400',
         'İmzalı endirmə linkinin ömrü (saniyə)'),
        ('UPDATE_CATALOG_FETCH_LIMIT', '20', 'INTEGER', '1', '500',
         'Buraxılış kataloğu sorğusunun oxuduğu sətir tavanı')
      ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_labor_and_staffing_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'LABOR_MIN_REST_HOURS', '12', 'INTEGER', '0', '24',
         '#14 — İki ardıcıl növbə arasında minimum istirahət (saat). '
         '0 = qayda susur'),
        (NEW.tenant_id, 'LABOR_MANDATORY_BREAK_MINUTES', '60', 'INTEGER', '0', '240',
         '#14 — Uzun növbədə nəzərdə tutulmalı fasilənin müddəti (dəqiqə). '
         '0 = qayda susur'),
        (NEW.tenant_id, 'LABOR_BREAK_REQUIRED_AFTER_HOURS', '6', 'INTEGER', '0', '24',
         '#14 — Neçə saatdan uzun növbədə fasilə məcburi sayılsın. '
         '0 = qayda susur'),
        (NEW.tenant_id, 'LABOR_MAX_CONSECUTIVE_WORK_DAYS', '6', 'INTEGER', '0', '31',
         '#14 — İstirahət günü olmadan ardıcıl neçə gün işləmək olar. '
         '0 = qayda susur'),
        (NEW.tenant_id, 'STAFFING_PATTERN_BASED_ON_WEEKS', '8', 'INTEGER', '2', '52',
         '#13 — Kadr təklifi neçə həftəlik tarixçəyə baxsın (yalnız KompasOS '
         'davamiyyət datası)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_multi_store_benchmark_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'BENCHMARK_TREND_MONTHS', '6', 'INTEGER', '1', '24',
         '#24 — Zaman-üzrə Trend widget-inin geriyə baxdığı ay sayı'),
        (NEW.tenant_id, 'BENCHMARK_OUTLIER_SIGMA_MULTIPLIER', '2.0', 'DECIMAL', '0.5', '5.0',
         '#24 — Kritik-Kənar kartının şəbəkə ortalamasından kənarlaşma həddi (σ)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_open_shift_market_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'OPEN_SHIFT_MAX_LEAD_DAYS', '30', 'INTEGER', '1', '90',
         '#16 — Açıq növbə elanı ən çox neçə gün irəli üçün verilə bilər'),
        (NEW.tenant_id, 'OPEN_SHIFT_MAX_CLAIMS_PER_MONTH', '8', 'INTEGER', '1', '31',
         '#16 — Bir işçinin bir təqvim ayında götürə biləcəyi açıq növbə sayı')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_overtime_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'OVERTIME_DAILY_NORM_HOURS', '8.00', 'DECIMAL', '1', '24',
         '#15 — Gündəlik norma iş saatı; bundan çoxu `overtime_log`-a norma '
         'üstü kimi yazılır'),
        (NEW.tenant_id, 'OVERTIME_WEEKLY_NORM_HOURS', '40.00', 'DECIMAL', '1', '168',
         '#15 — Həftəlik (Bazar ertəsi–Bazar) norma iş saatı'),
        (NEW.tenant_id, 'OVERTIME_NOTIFY_THRESHOLD_HOURS', '1.00', 'DECIMAL', '0', '24',
         '#15 — Bu hədddən böyük aşım HR_Admin-ə bildiriş doğurur')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_pin_throttle_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS', '20', 'INTEGER', '5', '50',
         'Terminal PIN throttle: pəncərədə icazə verilən ardıcıl uğursuz cəhd '
         'sayı (SEC-01/SEC-05)'),
        (NEW.tenant_id, 'KIOSK_STORE_PIN_LOCKOUT_MINUTES', '15', 'INTEGER', '1', '60',
         'Terminal PIN throttle: pəncərə + kilid müddəti, dəqiqə (SEC-01/SEC-05)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_pos_threshold_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'POS_MAX_DISCOUNT_PCT_CEILING', '100', 'INTEGER', '0', '100',
         '#7 — POS Səlahiyyət Siyasətində işçiyə təyin edilə biləcək maksimum '
         'endirim faizinin Root-dan idarə olunan yuxarı tavanı')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_presentation_runtime_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('SHIFT_MATRIX_WINDOW_DAYS', '14', 'INTEGER', '1', '120',
         'Növbə matrisinin göstərdiyi gün sayı'),
        ('EVIDENCE_UPLOAD_POLL_INTERVAL_SECONDS', '120', 'INTEGER', '10', '3600',
         'Sübut şəkli növbəsinin fon dövrəsi (saniyə)'),
        ('ERP_MATCH_LOW_CONFIDENCE_PERCENT', '50', 'INTEGER', '0', '100',
         'Bu faizdən aşağı uyğunluq «zəif» sayılır və xəbərdarlıq rəngi alır'),
        ('DEVELOPER_CRASH_ROW_LIMIT', '12', 'INTEGER', '1', '200',
         'Developer Panelindəki çökmə cədvəlinin sətir tavanı'),
        ('DEVELOPER_TICKET_ROW_LIMIT', '12', 'INTEGER', '1', '200',
         'Developer Panelindəki dəstək cədvəlinin sətir tavanı')
      ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_report_range_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'REPORT_RANGE_MAX_DAYS', '366', 'INTEGER', '1', '1100',
         'Hesabat export-unda seçilə bilən maksimum tarix aralığı (gün)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_resilience_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('OFFLINE_BACKLOG_MAX_HOURS', '24', 'INTEGER', '1', '720',
         'Offline buferdəki ən köhnə yazı bu qədər saatdan artıq gözləyirsə, '
         'HR-ə «uzun-müddətli offline» xəbərdarlığı gedir. Giriş (PIN/Face) '
         'DAYANMIR — bu, yalnız xəbərdarlıqdır'),
        ('OFFLINE_BACKLOG_MAX_ENTRIES', '500', 'INTEGER', '10', '100000',
         'Offline buferdə gözləyən yazı sayı bu həddi aşarsa HR-ə xəbərdarlıq '
         'gedir. Yaş həddindən MÜSTƏQİLDİR: az sətirlə uzun offline ilə qısa '
         'müddətdə çox sətir fərqli nasazlıqlardır'),
        ('OFFLINE_BACKLOG_WARNING_COOLDOWN_HOURS', '12', 'INTEGER', '1', '168',
         'Eyni mağaza üçün offline xəbərdarlığının təkrar göndərilməsi arasında '
         'minimum müddət — hər saat təkrarlanan bildiriş oxunmağı dayandırır'),
        ('HEALTH_MEMORY_WARNING_PERCENT', '85.0', 'DECIMAL', '50.0', '99.9',
         'Yaddaş (RAM) istifadəsinin XƏBƏRDARLIQ həddi (faiz). Disk həddi ilə '
         'eyni məntiq: 4 GB-lıq kioskda və 32 GB-lıq serverdə eyni faiz tamam '
         'fərqli qalıq deməkdir'),
        ('HEALTH_MEMORY_CRITICAL_PERCENT', '95.0', 'DECIMAL', '50.0', '99.9',
         'Yaddaş (RAM) istifadəsinin KRİTİK həddi (faiz)'),
        ('HEALTH_HARDWARE_ALERT_COOLDOWN_HOURS', '12', 'INTEGER', '1', '168',
         'Aparat-nasazlığı bildirişinin (disk/RAM) eyni mağaza üçün təkrar '
         'göndərilməsi arasında minimum müddət'),
        ('SHIFT_HANDOFF_NOTE_MAX_CHARS', '1000', 'INTEGER', '50', '5000',
         'Şift-handoff qeydinin maksimum uzunluğu (simvol). Kiosk ekranının '
         'ölçüsü quraşdırmadan-quraşdırmaya dəyişir'),
        ('SHIFT_HANDOFF_VISIBILITY_HOURS', '12', 'INTEGER', '1', '72',
         'Handoff qeydi növbəti işçiyə neçə saat ərzində göstərilir. Bundan '
         'sonra qeyd köhnədir və göstərilmir (sətir SİLİNMİR)'),
        ('BREAK_GLASS_MAX_DURATION_MINUTES', '120', 'INTEGER', '15', '1440',
         'Fövqəladə (break-glass) səlahiyyətin maksimum yaşama müddəti '
         '(dəqiqə). 24 saatdan uzun «müvəqqəti» səlahiyyət artıq daimidir'),
        ('BREAK_GLASS_APPROVAL_WINDOW_MINUTES', '30', 'INTEGER', '5', '240',
         'İkinci-etibarlı şəxsin təsdiq verməsi üçün pəncərə (dəqiqə). '
         'Keçərsə sorğu ölür — unudulmuş sorğunun gecə təsdiqlənməsi '
         'təhlükəlidir'),
        ('BREAK_GLASS_MAX_GRANTS_PER_MONTH', '2', 'INTEGER', '1', '10',
         'Bir təqvim ayında verilə bilən fövqəladə səlahiyyət sayı. SIFIR '
         'icazəli deyil: mexanizmi söndürmək yolu reyestri boş saxlamaqdır, '
         'həddi sıfırlamaq deyil')
     ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_scheduler_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'SCHEDULER_POLL_INTERVAL_MINUTES', '15', 'INTEGER', '1', '1440',
         'Planlayıcının yoxlama aralığı (dəqiqə)'),
        (NEW.tenant_id, 'SCHEDULER_NIGHTLY_HOUR', '3', 'INTEGER', '0', '23',
         'Gecə işlərinin mağaza yerli saatı (0–23)'),
        (NEW.tenant_id, 'SCHEDULER_LEASE_MINUTES', '30', 'INTEGER', '5', '720',
         'İcarənin ömrü (dəqiqə) — ən uzun işin icra müddətindən böyük olmalıdır'),
        (NEW.tenant_id, 'SCHEDULER_MAX_ATTEMPTS', '3', 'INTEGER', '1', '10',
         'Uğursuz işin ümumi cəhd tavanı')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_self_correction_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('SELF_CORRECTION_REQUEST_WINDOW_DAYS', '30', 'INTEGER', '1', '90',
         'İşçinin öz-düzəliş sorğusunda sui-istifadə tavanının sayım pəncərəsi '
         '(gün): bu müddət ərzində göndərilən sorğular sayılır. Tavanın ÖZÜ '
         'ayrıca açardır — bu, yalnız «nə vaxt» sualına cavab verir'),
        ('SELF_CORRECTION_REQUEST_MAX_COUNT', '3', 'INTEGER', '1', '20',
         'Sayım pəncərəsi ərzində bir işçinin göndərə biləcəyi ən çox öz-düzəliş '
         'sorğusu. Hədd aşılanda yeni sorğu RƏDD olunur və işçiyə səbəb '
         'göstərilir — HR-a bildiriş gedən mövcud axın dəyişmir')
      ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_server_time_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('SERVER_TIME_SYNC_INTERVAL_SECONDS', '300', 'INTEGER', '30', '86400',
         'Server vaxtının nə qədər tez-tez soruşulması (saniyə)'),
        ('SERVER_TIME_MAX_OFFLINE_TRUST_SECONDS', '14400', 'INTEGER', '300', '604800',
         'Server ilə əlaqəsiz qalındıqda vaxtın etibarlı sayıldığı maksimum müddət (saniyə)'),
        ('LOCAL_CLOCK_MANIPULATION_THRESHOLD_SECONDS', '60', 'INTEGER', '5', '3600',
         'PC saatının server vaxtından icazə verilən maksimum fərqi (saniyə)'),
        ('LOCAL_CLOCK_MANIPULATION_NOTIFY', '1', 'INTEGER', '0', '1',
         'Saat manipulyasiyası aşkarlananda HR_Admin-ə bildiriş göndərilsinmi (1/0)')
      ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_session_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES', '30', 'INTEGER', '5', '240',
         'Admin panelində hərəkətsizlik pəncərəsi (dəqiqə) (SEC-011)'),
        (NEW.tenant_id, 'ADMIN_PANEL_SESSION_ABSOLUTE_TIMEOUT_HOURS', '8', 'INTEGER', '1', '24',
         'Admin panel sessiyasının MÜTLƏQ tavanı (saat) (SEC-011)'),
        (NEW.tenant_id, 'CAMERA_DASHBOARD_SESSION_ABSOLUTE_TIMEOUT_HOURS', '12', 'INTEGER', '4', '24',
         'Kamera Dashboard sessiyasının MÜTLƏQ tavanı (saat, bir növbə) (SEC-011)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_support_chat_throttle_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT NEW.tenant_id, v.limit_key, v.limit_value, v.value_type,
           v.min_value, v.max_value, v.description_az
      FROM (VALUES
        ('SUPPORT_CHAT_MAX_MESSAGES_PER_MINUTE', '20', 'INTEGER', '3', '200',
         'Bir işçinin dəqiqədə göndərə biləcəyi maksimum dəstək mesajı '
         '(v2backlog.md Faza 12.1). Aşılırsa qiflənir.'),
        ('SUPPORT_CHAT_LOCKOUT_MINUTES', '5', 'INTEGER', '1', '60',
         'Mesaj həddi aşan işçinin dəstək-chatı neçə dəqiqə qiflənir')
     ) AS v(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_telegram_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'TELEGRAM_NOTIFY_MODE', 'HAMISI', 'TEXT', NULL, NULL,
         'Telegram bildiriş rejimi: HAMISI / YALNIZ TƏCİLİ / DEAKTİV '
         '(proqramdakı bölməyə müraciət hər halda düşür)'),
        (NEW.tenant_id, 'TELEGRAM_REQUEST_TIMEOUT_SECONDS', '15', 'INTEGER', '5', '120',
         'Telegram sorğusunun gözləmə həddi (saniyə)'),
        (NEW.tenant_id, 'TELEGRAM_POLL_INTERVAL_SECONDS', '20', 'INTEGER', '5', '3600',
         'Telegram cavablarının nə qədərdən bir yoxlanması (saniyə)'),
        (NEW.tenant_id, 'SUPPORT_AUTO_CLOSE_DAYS', '3', 'INTEGER', '1', '90',
         '«Həll olundu» müraciət neçə gündən sonra avtomatik bağlansın'),
        (NEW.tenant_id, 'SUPPORT_WAITING_REMINDER_DAYS', '2', 'INTEGER', '1', '90',
         '«Gözləmədə» müraciətdə işçiyə neçə gündən sonra xatırlatma getsin')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_tenant_defaults(p_tenant_id uuid)
 RETURNS void
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    -- Sistem rollarının tenant-a kopyalanması
    INSERT INTO positions (tenant_id, code, name_az, priority, is_system, is_camera_type, description)
    SELECT p_tenant_id, code, name_az, priority, is_system, is_camera_type, description
    FROM positions WHERE tenant_id IS NULL
    ON CONFLICT (tenant_id, code) DO NOTHING;

    -- Rol → flag təyinatının kopyalanması
    INSERT INTO position_permissions (position_id, flag_code, granted)
    SELECT tp.id, pp.flag_code, pp.granted
    FROM position_permissions pp
    JOIN positions sp ON sp.id = pp.position_id AND sp.tenant_id IS NULL
    JOIN positions tp ON tp.code = sp.code AND tp.tenant_id = p_tenant_id
    ON CONFLICT DO NOTHING;

    -- DİNAMİK LİMİTLƏR (bölmə 3, ROOT CONTROL CENTER)
    INSERT INTO system_limits (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (p_tenant_id, 'MONTHLY_LEAVE_MINUTES_LIMIT', '240', 'INTEGER', '0',  '1440', 'Aylıq İcazə Müddəti Limiti (dəqiqə)'),
        (p_tenant_id, 'FINE_APPEAL_WINDOW_HOURS',    '72',  'INTEGER', '24', '336',  'Cərimə Etiraz Pəncərəsi (saat)'),
        (p_tenant_id, 'LATE_TOLERANCE_MINUTES',      '15',  'INTEGER', '0',  '120',  'Gecikmə Tolerantlığı (dəqiqə)'),
        (p_tenant_id, 'VERIFICATION_TIMEOUT_MINUTES','45',  'INTEGER', '5',  '240',  'STEP2 / Morning Check-in timeout (dəqiqə)'),
        (p_tenant_id, 'DUAL_CONTROL_THRESHOLD_MINUTES','30','INTEGER', '5',  '240',  'Dual-Control həddi (dəqiqə)'),
        (p_tenant_id, 'PIN_MAX_FAILED_ATTEMPTS',     '5',   'INTEGER', '3',  '10',   'PIN lockout həddi'),
        (p_tenant_id, 'PIN_LOCKOUT_MINUTES',         '15',  'INTEGER', '5',  '60',   'PIN lockout müddəti (dəqiqə)'),
        (p_tenant_id, 'NTP_MAX_DRIFT_SECONDS',       '60',  'INTEGER', '10', '300',  'TIME_DRIFT_DETECTED həddi (saniyə)'),
        (p_tenant_id, 'MAX_UPLOAD_SIZE_BYTES',       '5242880', 'INTEGER', '1048576', '20971520', 'Maksimum şəkil ölçüsü (bayt)')
    ON CONFLICT DO NOTHING;

    -- FEATURE TOGGLE-LAR (bölmə 3)
    INSERT INTO feature_toggles (tenant_id, module_key, is_enabled, is_structural, description_az)
    VALUES
        (p_tenant_id, 'CAMERA_VERIFICATION', TRUE, TRUE,  'Kamera Təsdiqi — STEP1-3 və Morning Check-in-in struktur əsası'),
        (p_tenant_id, 'DUAL_CONTROL',        TRUE, FALSE, 'Dual-Control əlavə təsdiq qatı'),
        (p_tenant_id, 'SHIFT_SWAP',          TRUE, FALSE, 'Növbə Dəyişmə Sorğusu (işçi self-service)'),
        (p_tenant_id, 'FINE_MODULE',         TRUE, FALSE, 'Cərimə Modulu (manual + avtomatik)'),
        (p_tenant_id, 'TASK_ENGINE',         TRUE, FALSE, 'Task & Workflow Engine'),
        (p_tenant_id, 'SALES_POINTS',        TRUE, FALSE, 'Gamified satış xalları və mükafat'),
        (p_tenant_id, 'DASHBOARD_BUILDER',   TRUE, FALSE, 'Custom Dashboard Builder'),
        (p_tenant_id, 'SUPPORT_CHAT',        TRUE, FALSE, 'Diskret texniki dəstək chat-i')
    ON CONFLICT DO NOTHING;

    -- Defolt İcazə Növləri
    INSERT INTO leave_types (tenant_id, name_az, default_duration_minutes)
    VALUES
        (p_tenant_id, 'Nahar Fasiləsi',   60),
        (p_tenant_id, 'Siqaret Fasiləsi', 10),
        (p_tenant_id, 'Şəxsi İş',         30)
    ON CONFLICT DO NOTHING;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_ui_language_limit_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, description_az)
    VALUES (NEW.tenant_id, 'UI_LANGUAGE', 'az', 'TEXT',
            'Kirayəçinin interfeys dili (v2backlog.md Faza 8.1). Yalnız '
            'kataloqda olan dil kodu yazıla bilər.')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.seed_ui_surface_limits_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES
        (NEW.tenant_id, 'CAMERA_QUEUE_STORE_FILTER_THRESHOLD', '3', 'INTEGER', '1', '100',
         'Növbədə mağaza süzgəcinin görünməsi üçün lazım olan mağaza sayı'),
        (NEW.tenant_id, 'DASHBOARD_GRID_COLUMNS', '2', 'INTEGER', '1', '4',
         'İdarə Paneli widget şəbəkəsinin sütun sayı')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.set_fine_appeal_window()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_hours INTEGER;
BEGIN
    -- (a) Artıq təyin olunub — DONDURULMUŞ dəyər dəyişdirilmir.
    IF NEW.appeal_window_closes_at IS NOT NULL THEN
        RETURN NEW;
    END IF;

    -- (b) Hələ nəşr olunmayıb — sayğac BAŞLAMIR (72 saat nəşrdən sayılır).
    --     Sütun QƏSDƏN NULL saxlanılır: `Fine.is_appeal_window_open` NULL-u
    --     "hələ açıq" kimi oxuyur, yəni export bloklanır (fail-safe).
    IF NEW.published_at IS NULL THEN
        RETURN NEW;
    END IF;

    SELECT COALESCE(limit_value::INTEGER, 72) INTO v_hours
    FROM system_limits
    WHERE tenant_id = NEW.tenant_id AND limit_key = 'FINE_APPEAL_WINDOW_HOURS';

    NEW.appeal_window_closes_at :=
        NEW.published_at + make_interval(hours => COALESCE(v_hours, 72));
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION kompasos.set_updated_at()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    NEW.updated_at := now();
    RETURN NEW;
END;
$function$
;
CREATE OR REPLACE FUNCTION vendor.check_license_status(p_tenant_id uuid, p_license_key text)
 RETURNS TABLE(status text, next_payment_date date)
 LANGUAGE plpgsql
 SECURITY DEFINER
 SET search_path TO 'vendor', 'pg_temp'
 SET search_path TO 'vendor', 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    RETURN QUERY
    SELECT t.status, t.next_payment_date
      FROM vendor.tenants t
     WHERE t.tenant_id = p_tenant_id
       AND t.license_key = p_license_key;

    IF NOT FOUND THEN
        -- «Tapılmadı» ilə «açar səhvdir» AYIRD EDİLMİR — bax fayl başlığı.
        RETURN QUERY SELECT 'UNKNOWN'::TEXT, NULL::DATE;
    END IF;
END;
$function$
;
CREATE OR REPLACE FUNCTION vendor.enforce_vendor_append_only()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'vendor', 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    RAISE EXCEPTION
        'APPEND-ONLY POZUNTUSU: "%" cədvəlində % əməliyyatı qadağandır — '
        'lisenziya/ödəniş izi dəyişdirilə bilməz (DB-3).',
        TG_TABLE_NAME, TG_OP;
END;
$function$
;
CREATE OR REPLACE VIEW kompasos.v_backup_health WITH (security_invoker=true) AS
 SELECT tenant_id,
    max(created_at) AS last_backup_at,
    count(*) FILTER (WHERE created_at > (now() - '7 days'::interval)) AS backups_last_7_days,
    max(size_bytes) FILTER (WHERE created_at > (now() - '2 days'::interval)) AS latest_size_bytes,
    bool_or(created_at > (now() - '36:00:00'::interval)) AS is_fresh,
    min(retention_until) AS earliest_retention_until
   FROM kompasos.backup_records b
  GROUP BY tenant_id;
CREATE OR REPLACE VIEW kompasos.v_camera_verification_queue AS
 SELECT 'CHECK_IN'::text AS request_kind,
    ar.id AS request_id,
    ar.tenant_id,
    ar.store_id,
    s.name AS store_name,
    ar.employee_id,
    e.first_name,
    e.last_name,
    e.profile_photo_url,
    ar.requested_at AS waiting_since,
    ar.escalated_at
   FROM kompasos.attendance_records ar
     JOIN kompasos.stores s ON s.id = ar.store_id
     JOIN kompasos.employees e ON e.id = ar.employee_id
  WHERE ar.check_in_status = 'PENDING_VERIFICATION'::kompasos.check_in_status
UNION ALL
 SELECT 'RETURN'::text AS request_kind,
    lr.id AS request_id,
    lr.tenant_id,
    lr.store_id,
    s.name AS store_name,
    lr.employee_id,
    e.first_name,
    e.last_name,
    e.profile_photo_url,
    lr.return_claimed_time AS waiting_since,
    lr.escalated_at
   FROM kompasos.leave_requests lr
     JOIN kompasos.stores s ON s.id = lr.store_id
     JOIN kompasos.employees e ON e.id = lr.employee_id
  WHERE lr.status = 'PENDING_RETURN_VERIFICATION'::kompasos.leave_status;
CREATE OR REPLACE VIEW kompasos.v_effective_permissions AS
 SELECT e.id AS user_id,
    e.tenant_id,
    pf.code AS flag_code,
    pf.category,
    COALESCE(
        CASE upo.effect
            WHEN 'GRANT'::kompasos.permission_effect THEN true
            WHEN 'DENY'::kompasos.permission_effect THEN false
            ELSE NULL::boolean
        END, pp.granted, false) AS is_granted,
    upo.id IS NOT NULL AS is_overridden,
    p.priority AS actor_priority
   FROM kompasos.employees e
     JOIN kompasos.positions p ON p.id = e.position_id
     CROSS JOIN kompasos.permission_flags pf
     LEFT JOIN kompasos.position_permissions pp ON pp.position_id = e.position_id AND pp.flag_code = pf.code
     LEFT JOIN kompasos.user_permission_overrides upo ON upo.user_id = e.id AND upo.flag_code = pf.code AND (upo.expires_at IS NULL OR upo.expires_at > now())
  WHERE e.is_active;
CREATE OR REPLACE VIEW kompasos.v_erp_server_health WITH (security_invoker=true) AS
 SELECT id AS server_id,
    tenant_id,
    server_name,
    host,
    port,
    connector_type,
    status,
    last_successful_sync,
    last_error,
    last_error_at,
    consecutive_failures,
    sync_interval_seconds,
    EXTRACT(epoch FROM now() - last_successful_sync)::bigint AS sync_delay_seconds,
        CASE
            WHEN status = 'INACTIVE'::kompasos.erp_server_status THEN 'INACTIVE'::text
            WHEN last_successful_sync IS NULL THEN 'NEVER_SYNCED'::text
            WHEN (now() - last_successful_sync) > ((sync_interval_seconds * 3)::double precision * '00:00:01'::interval) THEN 'STALE'::text
            WHEN consecutive_failures > 0 THEN 'DEGRADED'::text
            ELSE 'HEALTHY'::text
        END AS health,
    ( SELECT count(*) AS count
           FROM kompasos.store_server_mapping m
          WHERE m.server_id = s.id) AS mapped_stores
   FROM kompasos.erp_servers s;
CREATE OR REPLACE VIEW kompasos.v_exportable_fines AS
 SELECT id,
    tenant_id,
    employee_id,
    store_id,
    source,
    fine_type_id,
    leave_request_id,
    amount,
    fine_date,
    issued_by,
    photo_evidence_url,
    status,
    reversed_by,
    reversed_at,
    reversal_reason,
    appeal_window_closes_at,
    exported_period,
    exported_at,
    created_at,
    updated_at,
    sync_status,
    evidence_drive_file_id,
    evidence_drive_connection_id,
    evidence_upload_status,
    published_at,
    reviewed_by,
    review_decision_reason,
    review_batch_id
   FROM kompasos.fines f
  WHERE (status = ANY (ARRAY['PUBLISHED'::kompasos.fine_status, 'REDUCED'::kompasos.fine_status])) AND published_at IS NOT NULL AND appeal_window_closes_at IS NOT NULL AND appeal_window_closes_at <= now() AND exported_period IS NULL AND NOT (EXISTS ( SELECT 1
           FROM kompasos.fine_appeals fa
          WHERE fa.fine_id = f.id AND (fa.status = ANY (ARRAY['PENDING'::kompasos.appeal_status, 'EXPIRED'::kompasos.appeal_status]))));
CREATE OR REPLACE VIEW kompasos.v_license_payment_reminders WITH (security_invoker=true) AS
 SELECT tenant_id,
    tenant_name,
    status,
    last_payment_date,
    next_payment_date,
    grace_period_days,
    company_contact_email,
    last_check_in_at,
    next_payment_date - CURRENT_DATE AS days_until_due,
    GREATEST(0, CURRENT_DATE - next_payment_date) AS days_overdue,
    next_payment_date IS NOT NULL AND (CURRENT_DATE - next_payment_date) > grace_period_days AS grace_exhausted,
        CASE
            WHEN status = 'DEAKTIV'::kompasos.license_status THEN 'DEAKTIV'::text
            WHEN next_payment_date IS NULL THEN 'TARIX_YOXDUR'::text
            WHEN CURRENT_DATE > next_payment_date THEN 'GECIKIB'::text
            WHEN (next_payment_date - CURRENT_DATE) <= 1 THEN 'SON_GUN'::text
            WHEN (next_payment_date - CURRENT_DATE) <= 3 THEN 'UC_GUN'::text
            WHEN (next_payment_date - CURRENT_DATE) <= 7 THEN 'YEDDI_GUN'::text
            ELSE 'NORMAL'::text
        END AS reminder_stage,
    last_check_in_at IS NULL OR last_check_in_at < (now() - '3 days'::interval) AS check_in_stale
   FROM kompasos.license_tenants t
  WHERE status <> 'DEAKTIV'::kompasos.license_status OR deactivated_at > (now() - '90 days'::interval);
CREATE OR REPLACE VIEW kompasos.v_scheduled_job_health AS
 SELECT job_name,
    max(started_at) AS last_run_at,
    now() - max(started_at) AS since_last_run,
    bool_and(COALESCE(succeeded, false)) FILTER (WHERE started_at > (now() - '1 day'::interval)) AS all_ok_last_24h,
    (now() - max(started_at)) > '02:00:00'::interval AS is_stale
   FROM kompasos.scheduled_job_runs j
  GROUP BY job_name;
DROP TRIGGER IF EXISTS trg_announcement_target_scope ON kompasos.announcement_targets;
CREATE TRIGGER trg_announcement_target_scope BEFORE INSERT OR UPDATE ON kompasos.announcement_targets FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_announcement_target_scope();
DROP TRIGGER IF EXISTS trg_announcements_updated ON kompasos.announcements;
CREATE TRIGGER trg_announcements_updated BEFORE UPDATE ON kompasos.announcements FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_annual_leave_balances_updated ON kompasos.annual_leave_balances;
CREATE TRIGGER trg_annual_leave_balances_updated BEFORE UPDATE ON kompasos.annual_leave_balances FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_annual_leave_requests_updated ON kompasos.annual_leave_requests;
CREATE TRIGGER trg_annual_leave_requests_updated BEFORE UPDATE ON kompasos.annual_leave_requests FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_app_job_run_transition ON kompasos.app_scheduled_job_runs;
CREATE TRIGGER trg_app_job_run_transition BEFORE UPDATE ON kompasos.app_scheduled_job_runs FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_app_job_run_transition();
DROP TRIGGER IF EXISTS trg_app_job_runs_updated ON kompasos.app_scheduled_job_runs;
CREATE TRIGGER trg_app_job_runs_updated BEFORE UPDATE ON kompasos.app_scheduled_job_runs FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_attendance_updated ON kompasos.attendance_records;
CREATE TRIGGER trg_attendance_updated BEFORE UPDATE ON kompasos.attendance_records FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_server_created_at_attendance ON kompasos.attendance_records;
CREATE TRIGGER trg_server_created_at_attendance BEFORE INSERT ON kompasos.attendance_records FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_attrition_scores_updated ON kompasos.attrition_risk_scores;
CREATE TRIGGER trg_attrition_scores_updated BEFORE UPDATE ON kompasos.attrition_risk_scores FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_audit_logs_append_only ON kompasos.audit_logs;
CREATE TRIGGER trg_audit_logs_append_only BEFORE DELETE OR UPDATE ON kompasos.audit_logs FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_append_only();
DROP TRIGGER IF EXISTS trg_server_created_at_break_glass ON kompasos.break_glass_grants;
CREATE TRIGGER trg_server_created_at_break_glass BEFORE INSERT ON kompasos.break_glass_grants FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_campaign_periods_updated ON kompasos.campaign_periods;
CREATE TRIGGER trg_campaign_periods_updated BEFORE UPDATE ON kompasos.campaign_periods FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_checklist_item_templates_updated ON kompasos.checklist_item_templates;
CREATE TRIGGER trg_checklist_item_templates_updated BEFORE UPDATE ON kompasos.checklist_item_templates FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_sheets_updated ON kompasos.daily_attendance_sheets;
CREATE TRIGGER trg_sheets_updated BEFORE UPDATE ON kompasos.daily_attendance_sheets FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_daily_break_usage_updated ON kompasos.daily_break_usage;
CREATE TRIGGER trg_daily_break_usage_updated BEFORE UPDATE ON kompasos.daily_break_usage FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_drive_connections_updated ON kompasos.drive_connections;
CREATE TRIGGER trg_drive_connections_updated BEFORE UPDATE ON kompasos.drive_connections FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_behavior_baseline_updated ON kompasos.employee_behavior_baseline;
CREATE TRIGGER trg_behavior_baseline_updated BEFORE UPDATE ON kompasos.employee_behavior_baseline FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_employee_documents_updated ON kompasos.employee_documents;
CREATE TRIGGER trg_employee_documents_updated BEFORE UPDATE ON kompasos.employee_documents FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_offboarding_items_updated ON kompasos.employee_offboarding_checklist_items;
CREATE TRIGGER trg_offboarding_items_updated BEFORE UPDATE ON kompasos.employee_offboarding_checklist_items FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_offboarding_checklists_updated ON kompasos.employee_offboarding_checklists;
CREATE TRIGGER trg_offboarding_checklists_updated BEFORE UPDATE ON kompasos.employee_offboarding_checklists FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_server_created_at_offboarding ON kompasos.employee_offboarding_checklists;
CREATE TRIGGER trg_server_created_at_offboarding BEFORE INSERT ON kompasos.employee_offboarding_checklists FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_server_created_at_transfer_requests ON kompasos.employee_transfer_requests;
CREATE TRIGGER trg_server_created_at_transfer_requests BEFORE INSERT ON kompasos.employee_transfer_requests FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_employees_updated ON kompasos.employees;
CREATE TRIGGER trg_employees_updated BEFORE UPDATE ON kompasos.employees FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_server_employee_deactivated_at ON kompasos.employees;
CREATE TRIGGER trg_server_employee_deactivated_at BEFORE UPDATE ON kompasos.employees FOR EACH ROW WHEN ((new.is_active IS DISTINCT FROM old.is_active)) EXECUTE FUNCTION kompasos.enforce_server_employee_deactivated_at();
DROP TRIGGER IF EXISTS trg_erp_servers_updated ON kompasos.erp_servers;
CREATE TRIGGER trg_erp_servers_updated BEFORE UPDATE ON kompasos.erp_servers FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_exception_sources_updated ON kompasos.exception_sources;
CREATE TRIGGER trg_exception_sources_updated BEFORE UPDATE ON kompasos.exception_sources FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_exceptions_updated ON kompasos.exceptions;
CREATE TRIGGER trg_exceptions_updated BEFORE UPDATE ON kompasos.exceptions FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_executive_digest_updated ON kompasos.executive_digest_config;
CREATE TRIGGER trg_executive_digest_updated BEFORE UPDATE ON kompasos.executive_digest_config FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_exemption_requires_compensation ON kompasos.face_control_exemptions;
CREATE TRIGGER trg_exemption_requires_compensation BEFORE INSERT OR UPDATE ON kompasos.face_control_exemptions FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_exemption_requires_compensation();
DROP TRIGGER IF EXISTS trg_face_exemptions_updated ON kompasos.face_control_exemptions;
CREATE TRIGGER trg_face_exemptions_updated BEFORE UPDATE ON kompasos.face_control_exemptions FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_face_store_scope_updated ON kompasos.face_control_store_scope;
CREATE TRIGGER trg_face_store_scope_updated BEFORE UPDATE ON kompasos.face_control_store_scope FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_dual_control_compensation_lock ON kompasos.feature_toggles;
CREATE TRIGGER trg_dual_control_compensation_lock BEFORE INSERT OR UPDATE ON kompasos.feature_toggles FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_face_exemption_compensation();
DROP TRIGGER IF EXISTS trg_field_report_categories_updated ON kompasos.field_report_categories;
CREATE TRIGGER trg_field_report_categories_updated BEFORE UPDATE ON kompasos.field_report_categories FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_field_report_items_updated ON kompasos.field_report_checklist_items;
CREATE TRIGGER trg_field_report_items_updated BEFORE UPDATE ON kompasos.field_report_checklist_items FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_field_report_types_updated ON kompasos.field_report_types;
CREATE TRIGGER trg_field_report_types_updated BEFORE UPDATE ON kompasos.field_report_types FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_field_reports_updated ON kompasos.field_reports;
CREATE TRIGGER trg_field_reports_updated BEFORE UPDATE ON kompasos.field_reports FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_server_created_at_fine_appeals ON kompasos.fine_appeals;
CREATE TRIGGER trg_server_created_at_fine_appeals BEFORE INSERT ON kompasos.fine_appeals FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_fine_appeal_window ON kompasos.fines;
CREATE TRIGGER trg_fine_appeal_window BEFORE INSERT OR UPDATE ON kompasos.fines FOR EACH ROW EXECUTE FUNCTION kompasos.set_fine_appeal_window();
DROP TRIGGER IF EXISTS trg_fines_updated ON kompasos.fines;
CREATE TRIGGER trg_fines_updated BEFORE UPDATE ON kompasos.fines FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_server_created_at_fines ON kompasos.fines;
CREATE TRIGGER trg_server_created_at_fines BEFORE INSERT ON kompasos.fines FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_server_published_at_fines ON kompasos.fines;
CREATE TRIGGER trg_server_published_at_fines BEFORE UPDATE ON kompasos.fines FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_published_at();
DROP TRIGGER IF EXISTS trg_leave_requests_updated ON kompasos.leave_requests;
CREATE TRIGGER trg_leave_requests_updated BEFORE UPDATE ON kompasos.leave_requests FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_server_created_at_leave_requests ON kompasos.leave_requests;
CREATE TRIGGER trg_server_created_at_leave_requests BEFORE INSERT ON kompasos.leave_requests FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_license_tenants_updated ON kompasos.license_tenants;
CREATE TRIGGER trg_license_tenants_updated BEFORE UPDATE ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_seed_analytics_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_analytics_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_analytics_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_annual_leave_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_annual_leave_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_annual_leave_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_application_layer_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_application_layer_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_application_layer_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_attendance_counting_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_attendance_counting_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_attendance_counting_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_attrition_risk_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_attrition_risk_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_attrition_risk_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_behavior_baseline_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_behavior_baseline_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_behavior_baseline_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_behavior_pair_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_behavior_pair_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_behavior_pair_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_br_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_br_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_br_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_break_parameters ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_break_parameters AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_break_parameters_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_bulk_operations_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_bulk_operations_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_bulk_operations_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_campaign_weight_limit ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_campaign_weight_limit AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_campaign_weight_limit_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_communication_performance_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_communication_performance_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_communication_performance_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_device_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_device_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_device_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_domain_value_object_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_domain_value_object_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_domain_value_object_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_dual_control_timeout ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_dual_control_timeout AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_dual_control_timeout_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_employee_document_expiry_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_employee_document_expiry_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_employee_document_expiry_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_erp_connector_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_erp_connector_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_erp_connector_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_exception_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_exception_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_exception_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_executive_digest_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_executive_digest_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_executive_digest_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_export_preflight_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_export_preflight_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_export_preflight_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_face_control_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_face_control_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_face_control_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_field_report_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_field_report_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_field_report_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_history_page_size_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_history_page_size_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_history_page_size_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_hr_and_retention_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_hr_and_retention_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_hr_and_retention_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_hr_lifecycle_v2_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_hr_lifecycle_v2_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_hr_lifecycle_v2_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_infrastructure_runtime_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_infrastructure_runtime_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_infrastructure_runtime_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_labor_and_staffing_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_labor_and_staffing_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_labor_and_staffing_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_multi_store_benchmark_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_multi_store_benchmark_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_multi_store_benchmark_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_open_shift_market_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_open_shift_market_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_open_shift_market_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_overtime_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_overtime_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_overtime_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_pin_throttle_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_pin_throttle_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_pin_throttle_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_pos_threshold_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_pos_threshold_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_pos_threshold_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_presentation_runtime_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_presentation_runtime_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_presentation_runtime_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_report_range_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_report_range_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_report_range_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_resilience_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_resilience_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_resilience_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_scheduler_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_scheduler_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_scheduler_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_self_correction_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_self_correction_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_self_correction_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_server_time_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_server_time_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_server_time_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_session_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_session_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_session_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_support_chat_throttle_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_support_chat_throttle_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_support_chat_throttle_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_telegram_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_telegram_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_telegram_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_tenant_branding ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_tenant_branding AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_branding_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_ui_language_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_ui_language_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_ui_language_limit_for_new_tenant();
DROP TRIGGER IF EXISTS trg_seed_ui_surface_limits ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_ui_surface_limits AFTER INSERT ON kompasos.license_tenants FOR EACH ROW EXECUTE FUNCTION kompasos.seed_ui_surface_limits_for_new_tenant();
DROP TRIGGER IF EXISTS trg_open_shift_claim_transition ON kompasos.open_shift_postings;
CREATE TRIGGER trg_open_shift_claim_transition BEFORE UPDATE ON kompasos.open_shift_postings FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_open_shift_claim_transition();
DROP TRIGGER IF EXISTS trg_open_shift_postings_updated ON kompasos.open_shift_postings;
CREATE TRIGGER trg_open_shift_postings_updated BEFORE UPDATE ON kompasos.open_shift_postings FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_overtime_log_updated ON kompasos.overtime_log;
CREATE TRIGGER trg_overtime_log_updated BEFORE UPDATE ON kompasos.overtime_log FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_performance_reviews_updated ON kompasos.performance_reviews;
CREATE TRIGGER trg_performance_reviews_updated BEFORE UPDATE ON kompasos.performance_reviews FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_flag_attributes_immutable ON kompasos.permission_flags;
CREATE TRIGGER trg_flag_attributes_immutable BEFORE UPDATE ON kompasos.permission_flags FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_flag_attributes_immutable();
DROP TRIGGER IF EXISTS trg_pos_thresholds_updated ON kompasos.pos_permission_thresholds;
CREATE TRIGGER trg_pos_thresholds_updated BEFORE UPDATE ON kompasos.pos_permission_thresholds FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_anti_fraud_position ON kompasos.position_permissions;
CREATE TRIGGER trg_anti_fraud_position BEFORE INSERT OR UPDATE ON kompasos.position_permissions FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_anti_fraud_segregation();
DROP TRIGGER IF EXISTS trg_grantor_owns_flag_position ON kompasos.position_permissions;
CREATE TRIGGER trg_grantor_owns_flag_position BEFORE INSERT OR UPDATE ON kompasos.position_permissions FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_grantor_owns_flag();
DROP TRIGGER IF EXISTS trg_hardlock_position ON kompasos.position_permissions;
CREATE TRIGGER trg_hardlock_position BEFORE INSERT OR UPDATE ON kompasos.position_permissions FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_permission_hardlock();
DROP TRIGGER IF EXISTS trg_position_flag_hierarchy ON kompasos.position_permissions;
CREATE TRIGGER trg_position_flag_hierarchy BEFORE INSERT OR DELETE OR UPDATE ON kompasos.position_permissions FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_position_flag_hierarchy();
DROP TRIGGER IF EXISTS trg_root_only_revoke_position ON kompasos.position_permissions;
CREATE TRIGGER trg_root_only_revoke_position BEFORE DELETE ON kompasos.position_permissions FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_root_only_flag_revoke();
DROP TRIGGER IF EXISTS trg_position_template_protection ON kompasos.positions;
CREATE TRIGGER trg_position_template_protection BEFORE DELETE OR UPDATE ON kompasos.positions FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_position_template_protection();
DROP TRIGGER IF EXISTS trg_positions_updated ON kompasos.positions;
CREATE TRIGGER trg_positions_updated BEFORE UPDATE ON kompasos.positions FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_registered_devices_updated ON kompasos.registered_devices;
CREATE TRIGGER trg_registered_devices_updated BEFORE UPDATE ON kompasos.registered_devices FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_server_created_at_devices ON kompasos.registered_devices;
CREATE TRIGGER trg_server_created_at_devices BEFORE INSERT ON kompasos.registered_devices FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_scheduled_job_runs_append_only ON kompasos.scheduled_job_runs;
CREATE TRIGGER trg_scheduled_job_runs_append_only BEFORE DELETE ON kompasos.scheduled_job_runs FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_append_only();
DROP TRIGGER IF EXISTS trg_security_events_append_only ON kompasos.security_events;
CREATE TRIGGER trg_security_events_append_only BEFORE UPDATE ON kompasos.security_events FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_append_only();
DROP TRIGGER IF EXISTS trg_shift_assignments_updated ON kompasos.shift_assignments;
CREATE TRIGGER trg_shift_assignments_updated BEFORE UPDATE ON kompasos.shift_assignments FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_server_created_at_handoff_notes ON kompasos.shift_handoff_notes;
CREATE TRIGGER trg_server_created_at_handoff_notes BEFORE INSERT ON kompasos.shift_handoff_notes FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_staffing_suggestions_updated ON kompasos.staffing_pattern_suggestions;
CREATE TRIGGER trg_staffing_suggestions_updated BEFORE UPDATE ON kompasos.staffing_pattern_suggestions FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_store_face_throttle_lockout ON kompasos.store_face_throttle;
CREATE TRIGGER trg_store_face_throttle_lockout BEFORE INSERT OR UPDATE ON kompasos.store_face_throttle FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_store_face_throttle_lockout();
DROP TRIGGER IF EXISTS trg_store_pin_throttle_lockout ON kompasos.store_pin_throttle;
CREATE TRIGGER trg_store_pin_throttle_lockout BEFORE INSERT OR UPDATE ON kompasos.store_pin_throttle FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_store_pin_throttle_lockout();
DROP TRIGGER IF EXISTS trg_store_templates_updated ON kompasos.store_templates;
CREATE TRIGGER trg_store_templates_updated BEFORE UPDATE ON kompasos.store_templates FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_stores_updated ON kompasos.stores;
CREATE TRIGGER trg_stores_updated BEFORE UPDATE ON kompasos.stores FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_support_chat_throttle_lockout ON kompasos.support_chat_throttle;
CREATE TRIGGER trg_support_chat_throttle_lockout BEFORE INSERT OR UPDATE ON kompasos.support_chat_throttle FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_support_chat_throttle_lockout();
DROP TRIGGER IF EXISTS trg_tickets_updated ON kompasos.support_tickets;
CREATE TRIGGER trg_tickets_updated BEFORE UPDATE ON kompasos.support_tickets FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_tasks_updated ON kompasos.tasks;
CREATE TRIGGER trg_tasks_updated BEFORE UPDATE ON kompasos.tasks FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_telegram_config_updated ON kompasos.telegram_config;
CREATE TRIGGER trg_telegram_config_updated BEFORE UPDATE ON kompasos.telegram_config FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_server_created_at_branding ON kompasos.tenant_branding;
CREATE TRIGGER trg_server_created_at_branding BEFORE INSERT ON kompasos.tenant_branding FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();
DROP TRIGGER IF EXISTS trg_tenant_branding_updated ON kompasos.tenant_branding;
CREATE TRIGGER trg_tenant_branding_updated BEFORE UPDATE ON kompasos.tenant_branding FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_anti_fraud_override ON kompasos.user_permission_overrides;
CREATE TRIGGER trg_anti_fraud_override BEFORE INSERT OR UPDATE ON kompasos.user_permission_overrides FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_anti_fraud_segregation();
DROP TRIGGER IF EXISTS trg_grantor_owns_flag_override ON kompasos.user_permission_overrides;
CREATE TRIGGER trg_grantor_owns_flag_override BEFORE INSERT OR UPDATE ON kompasos.user_permission_overrides FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_grantor_owns_flag();
DROP TRIGGER IF EXISTS trg_hardlock_override ON kompasos.user_permission_overrides;
CREATE TRIGGER trg_hardlock_override BEFORE INSERT OR UPDATE ON kompasos.user_permission_overrides FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_permission_hardlock();
DROP TRIGGER IF EXISTS trg_hierarchy_guard ON kompasos.user_permission_overrides;
CREATE TRIGGER trg_hierarchy_guard BEFORE INSERT OR UPDATE ON kompasos.user_permission_overrides FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_hierarchy_guard();
DROP TRIGGER IF EXISTS trg_root_only_revoke_override ON kompasos.user_permission_overrides;
CREATE TRIGGER trg_root_only_revoke_override BEFORE DELETE ON kompasos.user_permission_overrides FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_root_only_flag_revoke();
DROP TRIGGER IF EXISTS trg_self_escalation ON kompasos.user_permission_overrides;
CREATE TRIGGER trg_self_escalation BEFORE INSERT OR UPDATE ON kompasos.user_permission_overrides FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_self_escalation_guard();
DROP TRIGGER IF EXISTS trg_user_preferences_updated ON kompasos.user_preferences;
CREATE TRIGGER trg_user_preferences_updated BEFORE UPDATE ON kompasos.user_preferences FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_webhook_endpoints_updated ON kompasos.webhook_endpoints;
CREATE TRIGGER trg_webhook_endpoints_updated BEFORE UPDATE ON kompasos.webhook_endpoints FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_whats_new_updated ON kompasos.whats_new_entries;
CREATE TRIGGER trg_whats_new_updated BEFORE UPDATE ON kompasos.whats_new_entries FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_work_modes_updated ON kompasos.work_modes;
CREATE TRIGGER trg_work_modes_updated BEFORE UPDATE ON kompasos.work_modes FOR EACH ROW EXECUTE FUNCTION kompasos.set_updated_at();
DROP TRIGGER IF EXISTS trg_vendor_payments_append_only ON vendor.tenant_payments;
CREATE TRIGGER trg_vendor_payments_append_only BEFORE DELETE OR UPDATE ON vendor.tenant_payments FOR EACH ROW EXECUTE FUNCTION vendor.enforce_vendor_append_only();
DROP TRIGGER IF EXISTS trg_vendor_audit_append_only ON vendor.vendor_audit_logs;
CREATE TRIGGER trg_vendor_audit_append_only BEFORE DELETE OR UPDATE ON vendor.vendor_audit_logs FOR EACH ROW EXECUTE FUNCTION vendor.enforce_vendor_append_only();
ALTER TABLE kompasos.announcement_targets ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.announcements ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.annual_leave_balances ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.annual_leave_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.app_scheduled_job_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.app_version_tenant_targets ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.app_versions ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.attendance_records ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.attrition_risk_scores ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.audit_logs ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.auth_sessions ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.backup_records ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.break_glass_grants ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.break_glass_trustees ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.bulk_import_log ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.camera_operator_store_assignment ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.campaign_periods ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.checklist_item_templates ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.crash_reports ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.daily_attendance_sheet_lines ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.daily_attendance_sheets ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.daily_break_usage ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.db_migration_events ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.drive_connections ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.drive_folder_cache ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.employee_behavior_baseline ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.employee_documents ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.employee_offboarding_checklist_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.employee_offboarding_checklists ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.employee_transfer_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.employees ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.erp_server_config_backups ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.erp_servers ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.exception_sources ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.exceptions ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.executive_digest_config ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.export_manual_corrections ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.face_control_exemptions ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.face_control_store_scope ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.face_embedding_history ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.face_verification_log ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.feature_toggles ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.field_report_categories ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.field_report_checklist_items ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.field_report_types ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.field_reports ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.fine_appeals ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.fine_types ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.fines ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.leave_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.leave_types ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.license_audit_log ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.license_tenants ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.manual_time_overrides ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.monthly_fine_review_batches ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.notifications ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.open_shift_postings ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.overtime_log ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.performance_reviews ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.plugins ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.points_appeals ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.points_ledger ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.pos_permission_thresholds ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.position_permissions ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.positions ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.registered_devices ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.reward_redemptions ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.rewards ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.saga_instances ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.sales_transactions ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.security_events ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.shift_assignments ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.shift_handoff_notes ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.shift_swap_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.staffing_pattern_suggestions ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.store_face_throttle ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.store_pin_throttle ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.store_server_mapping ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.store_templates ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.stores ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.support_chat_throttle ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.support_messages ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.support_tickets ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.sync_conflicts ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.system_limits ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.task_evidence ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.tasks ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.telegram_config ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.telegram_config_history ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.tenant_branding ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.tenant_check_ins ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.user_permission_overrides ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.user_preferences ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.webhook_endpoints ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.whats_new_entries ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.work_modes ENABLE ROW LEVEL SECURITY;
ALTER TABLE vendor.crash_reports ENABLE ROW LEVEL SECURITY;
ALTER TABLE vendor.crash_reports FORCE ROW LEVEL SECURITY;
ALTER TABLE vendor.support_tickets ENABLE ROW LEVEL SECURITY;
ALTER TABLE vendor.support_tickets FORCE ROW LEVEL SECURITY;
ALTER TABLE vendor.tenant_payments ENABLE ROW LEVEL SECURITY;
ALTER TABLE vendor.tenant_payments FORCE ROW LEVEL SECURITY;
ALTER TABLE vendor.tenants ENABLE ROW LEVEL SECURITY;
ALTER TABLE vendor.tenants FORCE ROW LEVEL SECURITY;
ALTER TABLE vendor.vendor_accounts ENABLE ROW LEVEL SECURITY;
ALTER TABLE vendor.vendor_accounts FORCE ROW LEVEL SECURITY;
ALTER TABLE vendor.vendor_audit_logs ENABLE ROW LEVEL SECURITY;
ALTER TABLE vendor.vendor_audit_logs FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS tenant_isolation ON kompasos.announcement_targets;
CREATE POLICY tenant_isolation ON kompasos.announcement_targets FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.announcements;
CREATE POLICY tenant_isolation ON kompasos.announcements FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.annual_leave_balances;
CREATE POLICY tenant_isolation ON kompasos.annual_leave_balances FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.annual_leave_requests;
CREATE POLICY tenant_isolation ON kompasos.annual_leave_requests FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.app_scheduled_job_runs;
CREATE POLICY tenant_isolation ON kompasos.app_scheduled_job_runs FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_reads_own_target ON kompasos.app_version_tenant_targets;
CREATE POLICY tenant_reads_own_target ON kompasos.app_version_tenant_targets FOR SELECT TO public USING ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS everyone_reads_app_versions ON kompasos.app_versions;
CREATE POLICY everyone_reads_app_versions ON kompasos.app_versions FOR SELECT TO public USING ((published_at IS NOT NULL));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.attendance_records;
CREATE POLICY tenant_isolation ON kompasos.attendance_records FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.attrition_risk_scores;
CREATE POLICY tenant_isolation ON kompasos.attrition_risk_scores FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.audit_logs;
CREATE POLICY tenant_isolation ON kompasos.audit_logs FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.auth_sessions;
CREATE POLICY tenant_isolation ON kompasos.auth_sessions FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.backup_records;
CREATE POLICY tenant_isolation ON kompasos.backup_records FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.break_glass_grants;
CREATE POLICY tenant_isolation ON kompasos.break_glass_grants FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.break_glass_trustees;
CREATE POLICY tenant_isolation ON kompasos.break_glass_trustees FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.bulk_import_log;
CREATE POLICY tenant_isolation ON kompasos.bulk_import_log FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.camera_operator_store_assignment;
CREATE POLICY tenant_isolation ON kompasos.camera_operator_store_assignment FOR ALL TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.employees e
  WHERE ((e.id = camera_operator_store_assignment.operator_id) AND (e.tenant_id = kompasos.current_tenant_id()))))) WITH CHECK ((EXISTS ( SELECT 1
   FROM kompasos.employees e
  WHERE ((e.id = camera_operator_store_assignment.operator_id) AND (e.tenant_id = kompasos.current_tenant_id())))));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.campaign_periods;
CREATE POLICY tenant_isolation ON kompasos.campaign_periods FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.checklist_item_templates;
CREATE POLICY tenant_isolation ON kompasos.checklist_item_templates FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS anyone_writes_crash_report ON kompasos.crash_reports;
CREATE POLICY anyone_writes_crash_report ON kompasos.crash_reports FOR INSERT TO public WITH CHECK (true);
DROP POLICY IF EXISTS tenant_isolation ON kompasos.daily_attendance_sheet_lines;
CREATE POLICY tenant_isolation ON kompasos.daily_attendance_sheet_lines FOR ALL TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.daily_attendance_sheets d
  WHERE ((d.id = daily_attendance_sheet_lines.sheet_id) AND (d.tenant_id = kompasos.current_tenant_id()))))) WITH CHECK ((EXISTS ( SELECT 1
   FROM kompasos.daily_attendance_sheets d
  WHERE ((d.id = daily_attendance_sheet_lines.sheet_id) AND (d.tenant_id = kompasos.current_tenant_id())))));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.daily_attendance_sheets;
CREATE POLICY tenant_isolation ON kompasos.daily_attendance_sheets FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.daily_break_usage;
CREATE POLICY tenant_isolation ON kompasos.daily_break_usage FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.db_migration_events;
CREATE POLICY tenant_isolation ON kompasos.db_migration_events FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.drive_connections;
CREATE POLICY tenant_isolation ON kompasos.drive_connections FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.drive_folder_cache;
CREATE POLICY tenant_isolation ON kompasos.drive_folder_cache FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.employee_behavior_baseline;
CREATE POLICY tenant_isolation ON kompasos.employee_behavior_baseline FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.employee_documents;
CREATE POLICY tenant_isolation ON kompasos.employee_documents FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.employee_offboarding_checklist_items;
CREATE POLICY tenant_isolation ON kompasos.employee_offboarding_checklist_items FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.employee_offboarding_checklists;
CREATE POLICY tenant_isolation ON kompasos.employee_offboarding_checklists FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.employee_transfer_requests;
CREATE POLICY tenant_isolation ON kompasos.employee_transfer_requests FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.employees;
CREATE POLICY tenant_isolation ON kompasos.employees FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.erp_server_config_backups;
CREATE POLICY tenant_isolation ON kompasos.erp_server_config_backups FOR ALL TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.erp_servers s
  WHERE ((s.id = erp_server_config_backups.server_id) AND (s.tenant_id = kompasos.current_tenant_id()))))) WITH CHECK ((EXISTS ( SELECT 1
   FROM kompasos.erp_servers s
  WHERE ((s.id = erp_server_config_backups.server_id) AND (s.tenant_id = kompasos.current_tenant_id())))));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.erp_servers;
CREATE POLICY tenant_isolation ON kompasos.erp_servers FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.exception_sources;
CREATE POLICY tenant_isolation ON kompasos.exception_sources FOR ALL TO public USING (((tenant_id = kompasos.current_tenant_id()) OR (tenant_id IS NULL))) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.exceptions;
CREATE POLICY tenant_isolation ON kompasos.exceptions FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.executive_digest_config;
CREATE POLICY tenant_isolation ON kompasos.executive_digest_config FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.export_manual_corrections;
CREATE POLICY tenant_isolation ON kompasos.export_manual_corrections FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.face_control_exemptions;
CREATE POLICY tenant_isolation ON kompasos.face_control_exemptions FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.face_control_store_scope;
CREATE POLICY tenant_isolation ON kompasos.face_control_store_scope FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.face_embedding_history;
CREATE POLICY tenant_isolation ON kompasos.face_embedding_history FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.face_verification_log;
CREATE POLICY tenant_isolation ON kompasos.face_verification_log FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.feature_toggles;
CREATE POLICY tenant_isolation ON kompasos.feature_toggles FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.field_report_categories;
CREATE POLICY tenant_isolation ON kompasos.field_report_categories FOR ALL TO public USING (((tenant_id = kompasos.current_tenant_id()) OR (tenant_id IS NULL))) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.field_report_checklist_items;
CREATE POLICY tenant_isolation ON kompasos.field_report_checklist_items FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.field_report_types;
CREATE POLICY tenant_isolation ON kompasos.field_report_types FOR ALL TO public USING (((tenant_id = kompasos.current_tenant_id()) OR (tenant_id IS NULL))) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.field_reports;
CREATE POLICY tenant_isolation ON kompasos.field_reports FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.fine_appeals;
CREATE POLICY tenant_isolation ON kompasos.fine_appeals FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.fine_types;
CREATE POLICY tenant_isolation ON kompasos.fine_types FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.fines;
CREATE POLICY tenant_isolation ON kompasos.fines FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.leave_requests;
CREATE POLICY tenant_isolation ON kompasos.leave_requests FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.leave_types;
CREATE POLICY tenant_isolation ON kompasos.leave_types FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_bootstraps_own_license ON kompasos.license_tenants;
CREATE POLICY tenant_bootstraps_own_license ON kompasos.license_tenants FOR INSERT TO public WITH CHECK (((tenant_id = kompasos.license_scope_tenant_id()) AND (license_key_hash = 'SELF_HOSTED_NO_LICENSE_KEY'::text)));
DROP POLICY IF EXISTS tenant_reads_own_license ON kompasos.license_tenants;
CREATE POLICY tenant_reads_own_license ON kompasos.license_tenants FOR SELECT TO public USING ((tenant_id = kompasos.license_scope_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.manual_time_overrides;
CREATE POLICY tenant_isolation ON kompasos.manual_time_overrides FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.monthly_fine_review_batches;
CREATE POLICY tenant_isolation ON kompasos.monthly_fine_review_batches FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.notifications;
CREATE POLICY tenant_isolation ON kompasos.notifications FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.open_shift_postings;
CREATE POLICY tenant_isolation ON kompasos.open_shift_postings FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.overtime_log;
CREATE POLICY tenant_isolation ON kompasos.overtime_log FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.performance_reviews;
CREATE POLICY tenant_isolation ON kompasos.performance_reviews FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.plugins;
CREATE POLICY tenant_isolation ON kompasos.plugins FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.points_appeals;
CREATE POLICY tenant_isolation ON kompasos.points_appeals FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.points_ledger;
CREATE POLICY tenant_isolation ON kompasos.points_ledger FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.pos_permission_thresholds;
CREATE POLICY tenant_isolation ON kompasos.pos_permission_thresholds FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation_read ON kompasos.position_permissions;
CREATE POLICY tenant_isolation_read ON kompasos.position_permissions FOR SELECT TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.positions p
  WHERE ((p.id = position_permissions.position_id) AND ((p.tenant_id = kompasos.current_tenant_id()) OR (p.tenant_id IS NULL))))));
DROP POLICY IF EXISTS tenant_isolation_write ON kompasos.position_permissions;
CREATE POLICY tenant_isolation_write ON kompasos.position_permissions FOR ALL TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.positions p
  WHERE ((p.id = position_permissions.position_id) AND (p.tenant_id = kompasos.current_tenant_id()))))) WITH CHECK ((EXISTS ( SELECT 1
   FROM kompasos.positions p
  WHERE ((p.id = position_permissions.position_id) AND (p.tenant_id = kompasos.current_tenant_id())))));
DROP POLICY IF EXISTS tenant_isolation_read ON kompasos.positions;
CREATE POLICY tenant_isolation_read ON kompasos.positions FOR SELECT TO public USING (((tenant_id = kompasos.current_tenant_id()) OR (tenant_id IS NULL)));
DROP POLICY IF EXISTS tenant_isolation_write ON kompasos.positions;
CREATE POLICY tenant_isolation_write ON kompasos.positions FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.registered_devices;
CREATE POLICY tenant_isolation ON kompasos.registered_devices FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.reward_redemptions;
CREATE POLICY tenant_isolation ON kompasos.reward_redemptions FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.rewards;
CREATE POLICY tenant_isolation ON kompasos.rewards FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.saga_instances;
CREATE POLICY tenant_isolation ON kompasos.saga_instances FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.sales_transactions;
CREATE POLICY tenant_isolation ON kompasos.sales_transactions FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.security_events;
CREATE POLICY tenant_isolation ON kompasos.security_events FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.shift_assignments;
CREATE POLICY tenant_isolation ON kompasos.shift_assignments FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.shift_handoff_notes;
CREATE POLICY tenant_isolation ON kompasos.shift_handoff_notes FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.shift_swap_requests;
CREATE POLICY tenant_isolation ON kompasos.shift_swap_requests FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.staffing_pattern_suggestions;
CREATE POLICY tenant_isolation ON kompasos.staffing_pattern_suggestions FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.store_face_throttle;
CREATE POLICY tenant_isolation ON kompasos.store_face_throttle FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.store_pin_throttle;
CREATE POLICY tenant_isolation ON kompasos.store_pin_throttle FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.store_server_mapping;
CREATE POLICY tenant_isolation ON kompasos.store_server_mapping FOR ALL TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.stores s
  WHERE ((s.id = store_server_mapping.store_id) AND (s.tenant_id = kompasos.current_tenant_id()))))) WITH CHECK ((EXISTS ( SELECT 1
   FROM kompasos.stores s
  WHERE ((s.id = store_server_mapping.store_id) AND (s.tenant_id = kompasos.current_tenant_id())))));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.store_templates;
CREATE POLICY tenant_isolation ON kompasos.store_templates FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.stores;
CREATE POLICY tenant_isolation ON kompasos.stores FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.support_chat_throttle;
CREATE POLICY tenant_isolation ON kompasos.support_chat_throttle FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.support_messages;
CREATE POLICY tenant_isolation ON kompasos.support_messages FOR ALL TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.support_tickets st
  WHERE ((st.id = support_messages.ticket_id) AND (st.tenant_id = kompasos.current_tenant_id()))))) WITH CHECK ((EXISTS ( SELECT 1
   FROM kompasos.support_tickets st
  WHERE ((st.id = support_messages.ticket_id) AND (st.tenant_id = kompasos.current_tenant_id())))));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.support_tickets;
CREATE POLICY tenant_isolation ON kompasos.support_tickets FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.sync_conflicts;
CREATE POLICY tenant_isolation ON kompasos.sync_conflicts FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.system_limits;
CREATE POLICY tenant_isolation ON kompasos.system_limits FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.task_evidence;
CREATE POLICY tenant_isolation ON kompasos.task_evidence FOR ALL TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.tasks t
  WHERE ((t.id = task_evidence.task_id) AND (t.tenant_id = kompasos.current_tenant_id()))))) WITH CHECK ((EXISTS ( SELECT 1
   FROM kompasos.tasks t
  WHERE ((t.id = task_evidence.task_id) AND (t.tenant_id = kompasos.current_tenant_id())))));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.tasks;
CREATE POLICY tenant_isolation ON kompasos.tasks FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS telegram_config_tenant_isolation ON kompasos.telegram_config;
CREATE POLICY telegram_config_tenant_isolation ON kompasos.telegram_config FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS telegram_config_history_tenant_isolation ON kompasos.telegram_config_history;
CREATE POLICY telegram_config_history_tenant_isolation ON kompasos.telegram_config_history FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.tenant_branding;
CREATE POLICY tenant_isolation ON kompasos.tenant_branding FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_writes_own_check_in ON kompasos.tenant_check_ins;
CREATE POLICY tenant_writes_own_check_in ON kompasos.tenant_check_ins FOR INSERT TO public WITH CHECK ((tenant_id = kompasos.license_scope_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.user_permission_overrides;
CREATE POLICY tenant_isolation ON kompasos.user_permission_overrides FOR ALL TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.employees e
  WHERE ((e.id = user_permission_overrides.user_id) AND (e.tenant_id = kompasos.current_tenant_id()))))) WITH CHECK ((EXISTS ( SELECT 1
   FROM kompasos.employees e
  WHERE ((e.id = user_permission_overrides.user_id) AND (e.tenant_id = kompasos.current_tenant_id())))));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.user_preferences;
CREATE POLICY tenant_isolation ON kompasos.user_preferences FOR ALL TO public USING ((EXISTS ( SELECT 1
   FROM kompasos.employees e
  WHERE ((e.id = user_preferences.user_id) AND (e.tenant_id = kompasos.current_tenant_id()))))) WITH CHECK ((EXISTS ( SELECT 1
   FROM kompasos.employees e
  WHERE ((e.id = user_preferences.user_id) AND (e.tenant_id = kompasos.current_tenant_id())))));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.webhook_endpoints;
CREATE POLICY tenant_isolation ON kompasos.webhook_endpoints FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.whats_new_entries;
CREATE POLICY tenant_isolation ON kompasos.whats_new_entries FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS tenant_isolation ON kompasos.work_modes;
CREATE POLICY tenant_isolation ON kompasos.work_modes FOR ALL TO public USING ((tenant_id = kompasos.current_tenant_id())) WITH CHECK ((tenant_id = kompasos.current_tenant_id()));
DROP POLICY IF EXISTS vendor_only ON vendor.crash_reports;
CREATE POLICY vendor_only ON vendor.crash_reports FOR ALL TO kompasos_vendor USING (true) WITH CHECK (true);
DROP POLICY IF EXISTS vendor_only ON vendor.support_tickets;
CREATE POLICY vendor_only ON vendor.support_tickets FOR ALL TO kompasos_vendor USING (true) WITH CHECK (true);
DROP POLICY IF EXISTS vendor_only ON vendor.tenant_payments;
CREATE POLICY vendor_only ON vendor.tenant_payments FOR ALL TO kompasos_vendor USING (true) WITH CHECK (true);
DROP POLICY IF EXISTS vendor_only ON vendor.tenants;
CREATE POLICY vendor_only ON vendor.tenants FOR ALL TO kompasos_vendor USING (true) WITH CHECK (true);
DROP POLICY IF EXISTS vendor_only ON vendor.vendor_accounts;
CREATE POLICY vendor_only ON vendor.vendor_accounts FOR ALL TO kompasos_vendor USING (true) WITH CHECK (true);
DROP POLICY IF EXISTS vendor_only ON vendor.vendor_audit_logs;
CREATE POLICY vendor_only ON vendor.vendor_audit_logs FOR ALL TO kompasos_vendor USING (true) WITH CHECK (true);


-- ───── 3. SİSTEM SEED-i ─────
--
-- Bunlarsız quraşdırma DAYANIR: `FirstRunSetupUseCase` CEO rolunu, `--provision-tenant`
-- isə CEO/ROOT rolunu `positions` cədvəlində AXTARIR və tapmasa fail-closed dayanır.
-- Sətirlər GLOBAL-dır (`tenant_id IS NULL`) — bütün kirayəçilər üçün ortaqdır.

INSERT INTO kompasos.positions (tenant_id, code, name_az, priority, is_system, is_camera_type, is_store_tier, description) VALUES (NULL, 'ROOT', 'Root', 0, true, false, false, 'Sistem sahibi — Permission Registry və sistem limitləri yalnız bu roldadır') ON CONFLICT (code) WHERE tenant_id IS NULL DO NOTHING;
INSERT INTO kompasos.positions (tenant_id, code, name_az, priority, is_system, is_camera_type, is_store_tier, description) VALUES (NULL, 'CEO', 'CEO', 1, true, false, false, 'Şirkət rəhbəri — rol yaratma və biznes konfiqurasiyası') ON CONFLICT (code) WHERE tenant_id IS NULL DO NOTHING;
INSERT INTO kompasos.positions (tenant_id, code, name_az, priority, is_system, is_camera_type, is_store_tier, description) VALUES (NULL, 'ADMIN', 'Admin', 2, true, false, false, 'CEO-dan bir pillə aşağı — gündəlik icazə idarəetməsi (həvalə edilmiş)') ON CONFLICT (code) WHERE tenant_id IS NULL DO NOTHING;
INSERT INTO kompasos.positions (tenant_id, code, name_az, priority, is_system, is_camera_type, is_store_tier, description) VALUES (NULL, 'HR_ADMIN', 'HR_Admin', 3, true, false, false, 'İşçi/növbə/cərimə/etiraz idarəetməsi') ON CONFLICT (code) WHERE tenant_id IS NULL DO NOTHING;
INSERT INTO kompasos.positions (tenant_id, code, name_az, priority, is_system, is_camera_type, is_store_tier, description) VALUES (NULL, 'KAMERA_NEZARETCISI', 'Kamera Nəzarətçisi', 3, true, true, false, 'iVMS-də görüntünü yoxlayıb təsdiq/vaxt düzəlişi/cərimə verir') ON CONFLICT (code) WHERE tenant_id IS NULL DO NOTHING;
INSERT INTO kompasos.positions (tenant_id, code, name_az, priority, is_system, is_camera_type, is_store_tier, description) VALUES (NULL, 'MAGAZA_MENECERI', 'Mağaza Meneceri', 3, true, false, false, 'Gündəlik Tabel + öz filialının tapşırıqları (növbə PLANLAMASI YOX)') ON CONFLICT (code) WHERE tenant_id IS NULL DO NOTHING;
INSERT INTO kompasos.positions (tenant_id, code, name_az, priority, is_system, is_camera_type, is_store_tier, description) VALUES (NULL, 'SATICI', 'Satıcı', 4, true, false, false, 'İşçi — Kiosk PIN handshake və İşçi Ana Ekranı') ON CONFLICT (code) WHERE tenant_id IS NULL DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_contact_support', 'DESTEK', 'Texniki dəstəklə əlaqə', 'Diskret in-app dəstək chat-i', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_telegram_config', 'DESTEK', 'Telegram ayarlarını idarə et', 'Bot token-i, chat ID və aktivlik. Token şirkətin adından mesaj göndərmək hüququdur — ona görə YALNIZ Root (hardlock 1).', 1, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_internal_requests', 'DESTEK', 'Daxili müraciətlərə bax', 'İşçilərin ŞİRKƏTƏ yazdığı müraciətlər (növbə, cərimə, kadr, məzuniyyət). Texniki dəstək növbəsi AYRIDIR və bu flag onu açmır.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_technical_support', 'DESTEK', 'Texniki dəstək növbəsinə bax', 'İşçilərin HAZIRLAYICIYA yazdığı texniki mesajlar. Defolt yalnız Root-dadır; Root onu açıq şəkildə həvalə edə bilər.', 3, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_approve_break_glass', 'ERP_INFRA', 'Fövqəladə girişi təsdiqlə', 'Ehtiyat-adminin fövqəladə səlahiyyət sorğusunu ikinci-etibarlı şəxs kimi təsdiqləmək. Root VƏ CEO (hardlock=2): mexanizmin səbəbi Root-un əlçatmazlığıdır, ona görə təsdiq YALNIZ Root-da qala bilməz. Özünü təsdiq DB-də və tətbiqdə qadağandır.', 2, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_break_glass', 'ERP_INFRA', 'Fövqəladə giriş reyestrini idarə et', 'Ehtiyat-adminlər reyestrini (`break_glass_trustees`, migrations/099) təyin/ləğv etmək və aktiv fövqəladə səlahiyyəti dayandırmaq. YALNIZ Root: bu flag «böhran anında kim Root ola bilər» sualının cavabını yazır.', 1, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_devices', 'ERP_INFRA', 'Cihazları idarə et', 'Qeydiyyat gözləyən PC-ləri təsdiqləmək, filiala təyin etmək, bloklamaq və filialını dəyişmək (DEVICE-1). Təsdiqlənmiş cihaz lisenziya sayğacına düşdüyü üçün bu, sadə konfiqurasiya deyil — ona görə həvalə edilə bilən (səviyyə 3) hardlock daşıyır.', 3, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_drive_connection', 'ERP_INFRA', 'Drive bağlantısını idarə et', 'Cərimə sübut şəkilləri üçün Google Drive hesabı', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_erp_connections', 'ERP_INFRA', 'ERP bağlantılarını idarə et', 'Bağlantı Sihirbazı', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_erp_servers', 'ERP_INFRA', 'ERP serverlərini idarə et', 'Çoxsaylı 1C server siyahısı', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_plugins', 'ERP_INFRA', 'Plugin-ləri idarə et', 'İmzalanmış plugin təsdiqi/yüklənməsi', 1, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_webhooks', 'ERP_INFRA', 'Webhook uc nöqtələrini idarə et', 'Ümumi genişlənmə səthinin (`webhook_endpoints`, migrations/091) qeydiyyatı/redaktəsi — ixtiyari xarici URL-ə hadisə göndərmə icazəsi. YALNIZ Root: `can_switch_db`/`can_manage_plugins` səviyyəli sızma səthi (sec-v2 qərarı).', 1, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_resolve_sync_conflicts', 'ERP_INFRA', 'Sinxronizasiya konfliktini həll et', 'Offline rejimdə yaranan konfliktin manual həlli (bölmə 5). «Mağazadakı versiya saxlanıldı» seçimi hədəf sətri (cərimə/icazə/davamiyyət) FAKTİKİ olaraq yerli versiya ilə əvəz edir — ona görə bu, BAXIŞ deyil, YAZI səlahiyyətidir. Anti-fraud: Mağaza Meneceri və Satıcı bu flag-i nə rol, nə də fərdi override ilə ala bilməz.', 0, true, false, true, true) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_switch_db', 'ERP_INFRA', 'Baza keçidi (DB switcher)', 'Cloud ↔ Private Server keçidi', 1, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_system_health', 'ERP_INFRA', 'Sistem sağlamlığına bax', 'Yalnız monitorinq, konfiqurasiyasız', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_approve_leave_appeal', 'HR', 'İcazə etirazını təsdiqlə', 'Cərimə/icazə etirazına qərar vermək', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_approve_shift_swap', 'HR', 'Növbə dəyişməni təsdiqlə', 'Shift Swap sorğusunu təsdiq/rədd etmək', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_approve_transfer_request', 'HR', 'Filial köçürmə sorğusunu təsdiqlə', 'Filiallar-arası daimi köçürmə sorğusunu (`employee_transfer_requests`, migrations/088) təsdiq/rədd etmək — təsdiqdən sonra `employees.store_id` yenilənir. `can_approve_shift_swap`-ın struktur analoqu.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_broadcast_announcements', 'HR', 'Elan yayımla', '#19 — bütün mağazalara və ya seçilmiş mağaza siyahısına (STORE_LIST) elan göndərmək.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_conduct_performance_review', 'HR', 'Performans qiymətləndirməsi apar', '#20 — işçi üçün dövri performans qiymətləndirməsi yaratmaq/yeniləmək. Öz-özünü qiymətləndirmə DB səviyyəsində bloklanır (`chk_review_not_self`, migrations/020); yuxarı pilləni qiymətləndirmə isə Strict Hierarchy Guard vasitəsilə Faza 8 use case-ində bloklanacaq.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_conduct_store_audit', 'HR', 'Mağaza auditi apar', '#26 — strukturlaşdırılmış checklist üzrə mağaza ziyarəti/auditi (`field_reports`, `field_report_checklist_items`, migrations/037). Uğursuz bloklayıcı bənd mövcud Tapşırıq Mühərrikində avtomatik düzəliş-tapşırığı yaradır (Struktur Qərar B).', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_configure_executive_digest', 'HR', 'İcra xülasəsini konfiqurasiya et', '#30 — planlaşdırılmış gündəlik/həftəlik icra xülasəsinin tezliyi və daxil olan metriklərin ayarları (`executive_digest_config`, migrations/037). ROOT_CEO hardlock (səviyyə 2) ilə strukturca YALNIZ Root/CEO-ya məhdudlaşdırılıb.', 2, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_campaign_periods', 'HR', 'Kampaniya dövrlərini idarə et', 'v2backlog.md Faza 6.4 - promosyon/kampaniya tarix-aralıqlarının daxil edilməsi. Bu tarixlər heyət-planlama tövsiyələrinə ƏLAVƏ ÇƏKİ verir, ona görə giriş planlama qərarıdır; defolt yalnız Root/CEO.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_employee_documents', 'HR', 'İşçi sənədlərini idarə et', '#17 — işçi sənəd/müqavilə qeydlərini yaratmaq, bitmə tarixini izləmək. Fayl özü mövcud Google Drive kanalındadır (migrations/002).', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_employees', 'HR', 'İşçiləri idarə et', 'İşçi yaratmaq/redaktə/deaktiv etmək', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_export_corrections', 'HR', 'Export düzəlişini idarə et', 'HR-yaxşılaşdırması D — export-öncəsi konkret gün/işçi sətrinə manual düzəliş (`export_manual_corrections`, migrations/037). Səbəb-sahəsi məcburi, tam audit-lənir.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_face_exemptions', 'HR', 'Üz təsdiqi istisnalarını idarə et', 'facecontrol.md bənd 14 — işçini Face Control-dan azad edən müvəqqəti PIN-only istisnasını təyin/uzatma/ləğv etmək. YALNIZ Root/CEO (hardlock səviyyə 2): mövcud `can_manage_employees` KİFAYƏT ETMİR, çünki onun hardlock səviyyəsi 0-dır və adi HR-səviyyəli admin-ə həvalə edilə bilər. İstisna üz təsdiqi qatını söndürür, yəni özü bir aldatma yoluna çevrilə bilər — ona görə səlahiyyət yuxarı qaldırılır.', 2, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_leave_balances', 'HR', 'İllik məzuniyyət balansını idarə et', '#28 — işçinin illik məzuniyyət haqqı/istifadəsi (`annual_leave_balances`) və sorğularının (`annual_leave_requests`) təsdiqi (migrations/037). Mövcud GÜNDAXİLİ icazə sistemi (`leave_requests`) ilə QARIŞDIRILMASIN — ayrı flag, ayrı konsept.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_leave_types', 'HR', 'İcazə növlərini idarə et', 'İcazə Növləri kataloqu', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_pos_thresholds', 'HR', 'POS səlahiyyət həddini idarə et', '#7 — işçi üçün endirim/ləğv/geri-qaytarma səlahiyyət qeydini təyin etmək. YALNIZ sənədləşdirmə: 1C-yə bağlantı yoxdur, avtomatik yoxlama aparılmır (kompasos11.md struktur qərarı A).', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_shifts', 'HR', 'Növbələri planla', 'Interactive Shift Matrix redaktəsi', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_perform_bulk_operations', 'HR', 'Toplu əməliyyat apar', '#29 — CSV-əsaslı toplu işçi idxalı və mağaza-şablon köçürməsi (`bulk_import_log`, `store_templates`, migrations/037). Yüksək-təsirli əməliyyat: DELEGABLE hardlock (səviyyə 3) ilə strukturca YALNIZ Root/CEO/Admin-ə məhdudlaşdırılıb — HR_Admin/Mağaza Meneceri fərdi override ilə belə ala bilməz.', 3, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_publish_whats_new', 'HR', '"Nə Yeni?" qeydi nəşr et', 'v2backlog.md Faza 8.2 - Root panelindən versiya-qeydinin əlavə edilməsi/söndürülməsi. Daxili rəsmi ünsiyyətdir; defolt yalnız Root/CEO.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_report_incident', 'HR', 'İnsident bildir', '#27 — oğurluq/qəza/avadanlıq/şikayət kimi hadisələri bildirmək (`field_reports`, migrations/037). Defolt BÜTÜN rollara verilir: hər kəs insident bildirə bilməlidir — YALNIZ HƏLLİ (bağlanma qərarı) məhduddur, bildirmə deyil (kompas1.md Faza 2).', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_reset_password', 'HR', 'Şifrə yenilə', 'Admin-tier istifadəçiyə müvəqqəti şifrə təyin etmək', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_reset_pin', 'HR', 'PIN sıfırla', 'İşçinin 4-rəqəmli PIN-ini sıfırlamaq', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_revoke_sessions', 'HR', 'Sessiyaları uzaqdan ləğv et', 'Başqa istifadəçinin açıq admin/kamera sessiyasını məcburi bağlamaq (SEC-011) — şifrəni SIFIRLAMIR, YALNIZ yenidən-girişə məcbur edir', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_attrition_risk', 'HR', 'İşdən çıxma riskinə bax', '#21 — işçi üzrə hesablanmış işdən çıxma riski balına və izahedici amillərinə (`factors_json`) baxış. Həssas HR datası — defolt heç bir operativ rola verilmir, yalnız HR_Admin/CEO.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_employee_reports', 'HR', 'İşçi hesabatlarına bax', 'Fərdi performans/cərimə tarixçəsinə yalnız-baxış', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_exceptions', 'HR', 'İstisnalara bax', '#9 — "İstisnalar" ekranı: Davranış Anomaliyası və gələcək mənbələrdən gələn tapıntılara baxış (Vahid İstisna Motoru, Faza 3/5).', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_operator_performance', 'HR', 'Kamera operatoru performansına bax', 'v2backlog.md Faza 6.3 - operatorların orta cavab vaxtı və gecikmə tezliyi üzrə widget. Spesifikasiya AÇIQ qadağan edir: OPERATOR ÖZÜ bu göstəricini GÖRMƏMƏLİDİR - `can_verify_returns` daşıyan rol buraya defolt almır. Defolt: Root/CEO/HR_Admin.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_whats_new', 'HR', '"Nə Yeni?" jurnalına bax', 'v2backlog.md Faza 8.2 - kirayəçi-daxili versiya-qeydlərinin siyahısı. Spesifikasiya: CEO/HR_Admin görünüşündə. Defolt: Root/CEO/HR_Admin.', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_control_user_permissions', 'ICAZE', 'İstifadəçi icazələrini idarə et', 'Fərdi grant/deny — Hierarchy + Self-Escalation Guard-a tabe', 3, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_permissions', 'ICAZE', 'Yeni icazə flag-i yarat', 'System Permission Registry — YALNIZ Root', 1, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_positions', 'ICAZE', 'Rol/vəzifə yarat', 'Mövcud flag-lərdən yeni rol tərtib etmək — Root VƏ CEO', 2, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_roles', 'ICAZE', 'İşçiyə rol təyin et', 'Mövcud işçiyə mövcud rolu TƏYİN etmək — `can_manage_positions`-dan FƏRQİ: yeni rol YARATMAQ DEYİL, mövcud rolu mövcud işçiyə bağlamaqdır. Strict Hierarchy + Self-Escalation Guard-a tabedir.', 3, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_system_limits', 'ICAZE', 'Sistem limitləri & Feature Toggle', 'ROOT İdarə Mərkəzi — YALNIZ Root', 1, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_approve_dual_control_override', 'KAMERA_CERIME', 'Cüt nəzarət təsdiqi', '30+ dəqiqəlik vaxt düzəlişinə ikinci təsdiq (HR_Admin/CEO)', 0, true, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_issue_fines', 'KAMERA_CERIME', 'Cərimə ver', 'Manual cərimə qeydiyyatı', 0, true, true, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_fine_types', 'KAMERA_CERIME', 'Cərimə növlərini idarə et', 'Cərimə Növləri kataloqu (ad + standart qiymət)', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_override_return_time', 'KAMERA_CERIME', 'Vaxtı əllə təyin et', 'Manual vaxt düzəlişi', 0, true, true, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_publish_fines', 'KAMERA_CERIME', 'Cərimələri filiallara göndər', 'Aylıq Cərimə İcmalından təsdiqlənmiş cərimələri işçilərə açır', 0, true, false, true, true) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_verify_returns', 'KAMERA_CERIME', 'Qayıdışları təsdiqlə', 'STEP 3 və Morning Check-in təsdiqi', 0, true, true, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_fill_daily_attendance', 'NOVBE', 'Gündəlik tabeli doldur', 'Gündəlik Mağaza Tabeli — öz mağazası', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_work_modes', 'NOVBE', 'İş rejimlərini idarə et', 'İş Rejimləri kataloqu', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_sales_points', 'SATIS_MUKAFAT', 'Xalları idarə et', 'Xal korreksiyası, mükafat mübadiləsi təsdiqi', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_export_reports', 'SISTEM', 'Hesabatları export et', 'Attendance + Bonus&Penalty Excel export', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_backups', 'SISTEM', 'Ehtiyat nüsxə/bərpa', 'Nöqtə-zamanlı bərpa funksiyası', 2, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_manage_license', 'SISTEM', 'Lisenziya vəziyyətinə bax', 'Lokal lisenziya vəziyyəti + aktivasiya açarı (aktiv/deaktiv etmə YOX)', 1, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_audit_logs', 'SISTEM', 'Audit log-lara bax', 'Audit Log Viewer', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_approve_task_evidence', 'TASK_DASHBOARD', 'Tapşırıq sübutunu təsdiqlə', 'Yüklənmiş sübutu təsdiq/rədd etmək', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_assign_tasks', 'TASK_DASHBOARD', 'Tapşırıq təyin et', 'Tapşırıq yaratmaq/təyin etmək', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_edit_dashboard_widgets', 'TASK_DASHBOARD', 'Widget-ləri redaktə et', 'İdarə Paneli widget konfiqurasiyası', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_dashboard_builder', 'TASK_DASHBOARD', 'Panel Qurucusuna bax', 'Panel Qurucusu ekranı', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_break_glass', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_dual_control_override', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_leave_appeal', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_shift_swap', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_task_evidence', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_transfer_request', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_assign_tasks', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_broadcast_announcements', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_conduct_performance_review', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_conduct_store_audit', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_configure_executive_digest', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_contact_support', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_control_user_permissions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_edit_dashboard_widgets', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_export_reports', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_fill_daily_attendance', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_backups', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_break_glass', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_campaign_periods', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_devices', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_drive_connection', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_employee_documents', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_employees', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_erp_connections', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_erp_servers', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_export_corrections', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_face_exemptions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_fine_types', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_leave_balances', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_leave_types', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_license', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_permissions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_plugins', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_pos_thresholds', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_positions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_roles', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_sales_points', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_shifts', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_system_limits', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_telegram_config', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_webhooks', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_work_modes', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_perform_bulk_operations', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_publish_fines', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_publish_whats_new', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_report_incident', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_reset_password', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_reset_pin', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_resolve_sync_conflicts', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_switch_db', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_attrition_risk', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_audit_logs', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_dashboard_builder', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_employee_reports', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_exceptions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_internal_requests', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_operator_performance', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_system_health', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_technical_support', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_whats_new', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ROOT' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_break_glass', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_dual_control_override', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_leave_appeal', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_shift_swap', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_task_evidence', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_transfer_request', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_assign_tasks', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_broadcast_announcements', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_conduct_performance_review', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_conduct_store_audit', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_configure_executive_digest', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_contact_support', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_control_user_permissions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_edit_dashboard_widgets', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_export_reports', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_fill_daily_attendance', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_backups', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_campaign_periods', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_devices', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_drive_connection', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_employee_documents', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_employees', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_erp_connections', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_erp_servers', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_export_corrections', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_face_exemptions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_fine_types', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_leave_balances', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_leave_types', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_pos_thresholds', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_positions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_roles', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_sales_points', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_shifts', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_work_modes', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_perform_bulk_operations', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_publish_fines', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_publish_whats_new', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_report_incident', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_reset_password', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_reset_pin', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_resolve_sync_conflicts', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_attrition_risk', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_audit_logs', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_dashboard_builder', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_employee_reports', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_exceptions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_internal_requests', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_operator_performance', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_system_health', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_whats_new', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'CEO' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_leave_appeal', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_shift_swap', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_task_evidence', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_transfer_request', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_assign_tasks', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_conduct_store_audit', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_contact_support', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_control_user_permissions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_edit_dashboard_widgets', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_export_reports', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_devices', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_employees', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_leave_balances', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_pos_thresholds', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_shifts', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_perform_bulk_operations', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_publish_fines', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_report_incident', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_reset_password', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_reset_pin', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_resolve_sync_conflicts', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_revoke_sessions', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_audit_logs', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_dashboard_builder', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_employee_reports', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_internal_requests', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_system_health', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_dual_control_override', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_leave_appeal', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_shift_swap', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_task_evidence', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_transfer_request', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_assign_tasks', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_broadcast_announcements', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_conduct_performance_review', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_conduct_store_audit', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_contact_support', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_export_reports', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_employees', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_export_corrections', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_leave_balances', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_leave_types', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_pos_thresholds', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_manage_shifts', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_publish_fines', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_report_incident', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_reset_pin', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_resolve_sync_conflicts', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_attrition_risk', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_audit_logs', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_employee_reports', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_internal_requests', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_operator_performance', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_whats_new', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'HR_ADMIN' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_issue_fines', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'KAMERA_NEZARETCISI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_override_return_time', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'KAMERA_NEZARETCISI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_report_incident', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'KAMERA_NEZARETCISI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_verify_returns', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'KAMERA_NEZARETCISI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_approve_task_evidence', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'MAGAZA_MENECERI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_assign_tasks', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'MAGAZA_MENECERI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_conduct_performance_review', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'MAGAZA_MENECERI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_fill_daily_attendance', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'MAGAZA_MENECERI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_report_incident', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'MAGAZA_MENECERI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_view_employee_reports', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'MAGAZA_MENECERI' ON CONFLICT (position_id, flag_code) DO NOTHING;
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted) SELECT p.id, 'can_report_incident', true FROM kompasos.positions p WHERE p.tenant_id IS NULL AND p.code = 'SATICI' ON CONFLICT (position_id, flag_code) DO NOTHING;


-- ───── 4. ROL İCAZƏLƏRİ (GRANT) ─────
--
-- Bunlarsız tətbiq bağlanır, amma HEÇ NƏ oxuya bilmir: `kompasos_app` üçün sxem
-- USAGE-i və cədvəl-cədvəl SELECT/INSERT/UPDATE/DELETE icazəsi lazımdır. Matris
-- canlı bazadakı ACL-dən hərfi-hərfinə törədilib — yeni müştəri eyni səthi alır.
-- `vendor` sxemi yalnız `kompasos_vendor`-a açılır (lisenziya paneli).

GRANT USAGE ON SCHEMA kompasos TO kompasos_app;
GRANT USAGE ON SCHEMA vendor TO kompasos_vendor;
GRANT DELETE ON TABLE kompasos.announcement_targets TO kompasos_app;
GRANT INSERT ON TABLE kompasos.announcement_targets TO kompasos_app;
GRANT SELECT ON TABLE kompasos.announcement_targets TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.announcement_targets TO kompasos_app;
GRANT INSERT ON TABLE kompasos.announcements TO kompasos_app;
GRANT SELECT ON TABLE kompasos.announcements TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.announcements TO kompasos_app;
GRANT INSERT ON TABLE kompasos.annual_leave_balances TO kompasos_app;
GRANT SELECT ON TABLE kompasos.annual_leave_balances TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.annual_leave_balances TO kompasos_app;
GRANT INSERT ON TABLE kompasos.annual_leave_requests TO kompasos_app;
GRANT SELECT ON TABLE kompasos.annual_leave_requests TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.annual_leave_requests TO kompasos_app;
GRANT INSERT ON TABLE kompasos.app_scheduled_job_runs TO kompasos_app;
GRANT SELECT ON TABLE kompasos.app_scheduled_job_runs TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.app_scheduled_job_runs TO kompasos_app;
GRANT DELETE ON TABLE kompasos.app_version_tenant_targets TO kompasos_app;
GRANT INSERT ON TABLE kompasos.app_version_tenant_targets TO kompasos_app;
GRANT SELECT ON TABLE kompasos.app_version_tenant_targets TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.app_version_tenant_targets TO kompasos_app;
GRANT SELECT ON TABLE kompasos.app_versions TO kompasos_app;
GRANT DELETE ON TABLE kompasos.attendance_records TO kompasos_app;
GRANT INSERT ON TABLE kompasos.attendance_records TO kompasos_app;
GRANT SELECT ON TABLE kompasos.attendance_records TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.attendance_records TO kompasos_app;
GRANT DELETE ON TABLE kompasos.attrition_risk_scores TO kompasos_app;
GRANT INSERT ON TABLE kompasos.attrition_risk_scores TO kompasos_app;
GRANT SELECT ON TABLE kompasos.attrition_risk_scores TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.attrition_risk_scores TO kompasos_app;
GRANT INSERT ON TABLE kompasos.audit_logs TO kompasos_app;
GRANT SELECT ON TABLE kompasos.audit_logs TO kompasos_app;
GRANT SELECT ON SEQUENCE kompasos.audit_logs_id_seq TO kompasos_app;
GRANT USAGE ON SEQUENCE kompasos.audit_logs_id_seq TO kompasos_app;
GRANT DELETE ON TABLE kompasos.auth_sessions TO kompasos_app;
GRANT INSERT ON TABLE kompasos.auth_sessions TO kompasos_app;
GRANT SELECT ON TABLE kompasos.auth_sessions TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.auth_sessions TO kompasos_app;
GRANT DELETE ON TABLE kompasos.backup_records TO kompasos_app;
GRANT INSERT ON TABLE kompasos.backup_records TO kompasos_app;
GRANT SELECT ON TABLE kompasos.backup_records TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.backup_records TO kompasos_app;
GRANT DELETE ON TABLE kompasos.break_glass_grants TO kompasos_app;
GRANT INSERT ON TABLE kompasos.break_glass_grants TO kompasos_app;
GRANT SELECT ON TABLE kompasos.break_glass_grants TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.break_glass_grants TO kompasos_app;
GRANT DELETE ON TABLE kompasos.break_glass_trustees TO kompasos_app;
GRANT INSERT ON TABLE kompasos.break_glass_trustees TO kompasos_app;
GRANT SELECT ON TABLE kompasos.break_glass_trustees TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.break_glass_trustees TO kompasos_app;
GRANT INSERT ON TABLE kompasos.bulk_import_log TO kompasos_app;
GRANT SELECT ON TABLE kompasos.bulk_import_log TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.bulk_import_log TO kompasos_app;
GRANT DELETE ON TABLE kompasos.camera_operator_store_assignment TO kompasos_app;
GRANT INSERT ON TABLE kompasos.camera_operator_store_assignment TO kompasos_app;
GRANT SELECT ON TABLE kompasos.camera_operator_store_assignment TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.camera_operator_store_assignment TO kompasos_app;
GRANT DELETE ON TABLE kompasos.campaign_periods TO kompasos_app;
GRANT INSERT ON TABLE kompasos.campaign_periods TO kompasos_app;
GRANT SELECT ON TABLE kompasos.campaign_periods TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.campaign_periods TO kompasos_app;
GRANT DELETE ON TABLE kompasos.checklist_item_templates TO kompasos_app;
GRANT INSERT ON TABLE kompasos.checklist_item_templates TO kompasos_app;
GRANT SELECT ON TABLE kompasos.checklist_item_templates TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.checklist_item_templates TO kompasos_app;
GRANT INSERT ON TABLE kompasos.crash_reports TO kompasos_app;
GRANT DELETE ON TABLE kompasos.daily_attendance_sheet_lines TO kompasos_app;
GRANT INSERT ON TABLE kompasos.daily_attendance_sheet_lines TO kompasos_app;
GRANT SELECT ON TABLE kompasos.daily_attendance_sheet_lines TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.daily_attendance_sheet_lines TO kompasos_app;
GRANT DELETE ON TABLE kompasos.daily_attendance_sheets TO kompasos_app;
GRANT INSERT ON TABLE kompasos.daily_attendance_sheets TO kompasos_app;
GRANT SELECT ON TABLE kompasos.daily_attendance_sheets TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.daily_attendance_sheets TO kompasos_app;
GRANT INSERT ON TABLE kompasos.daily_break_usage TO kompasos_app;
GRANT SELECT ON TABLE kompasos.daily_break_usage TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.daily_break_usage TO kompasos_app;
GRANT DELETE ON TABLE kompasos.db_migration_events TO kompasos_app;
GRANT INSERT ON TABLE kompasos.db_migration_events TO kompasos_app;
GRANT SELECT ON TABLE kompasos.db_migration_events TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.db_migration_events TO kompasos_app;
GRANT DELETE ON TABLE kompasos.drive_connections TO kompasos_app;
GRANT INSERT ON TABLE kompasos.drive_connections TO kompasos_app;
GRANT SELECT ON TABLE kompasos.drive_connections TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.drive_connections TO kompasos_app;
GRANT DELETE ON TABLE kompasos.drive_folder_cache TO kompasos_app;
GRANT INSERT ON TABLE kompasos.drive_folder_cache TO kompasos_app;
GRANT SELECT ON TABLE kompasos.drive_folder_cache TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.drive_folder_cache TO kompasos_app;
GRANT DELETE ON TABLE kompasos.employee_behavior_baseline TO kompasos_app;
GRANT INSERT ON TABLE kompasos.employee_behavior_baseline TO kompasos_app;
GRANT SELECT ON TABLE kompasos.employee_behavior_baseline TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.employee_behavior_baseline TO kompasos_app;
GRANT INSERT ON TABLE kompasos.employee_documents TO kompasos_app;
GRANT SELECT ON TABLE kompasos.employee_documents TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.employee_documents TO kompasos_app;
GRANT DELETE ON TABLE kompasos.employee_offboarding_checklist_items TO kompasos_app;
GRANT INSERT ON TABLE kompasos.employee_offboarding_checklist_items TO kompasos_app;
GRANT SELECT ON TABLE kompasos.employee_offboarding_checklist_items TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.employee_offboarding_checklist_items TO kompasos_app;
GRANT DELETE ON TABLE kompasos.employee_offboarding_checklists TO kompasos_app;
GRANT INSERT ON TABLE kompasos.employee_offboarding_checklists TO kompasos_app;
GRANT SELECT ON TABLE kompasos.employee_offboarding_checklists TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.employee_offboarding_checklists TO kompasos_app;
GRANT DELETE ON TABLE kompasos.employee_transfer_requests TO kompasos_app;
GRANT INSERT ON TABLE kompasos.employee_transfer_requests TO kompasos_app;
GRANT SELECT ON TABLE kompasos.employee_transfer_requests TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.employee_transfer_requests TO kompasos_app;
GRANT DELETE ON TABLE kompasos.employees TO kompasos_app;
GRANT INSERT ON TABLE kompasos.employees TO kompasos_app;
GRANT SELECT ON TABLE kompasos.employees TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.employees TO kompasos_app;
GRANT DELETE ON TABLE kompasos.erp_server_config_backups TO kompasos_app;
GRANT INSERT ON TABLE kompasos.erp_server_config_backups TO kompasos_app;
GRANT SELECT ON TABLE kompasos.erp_server_config_backups TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.erp_server_config_backups TO kompasos_app;
GRANT DELETE ON TABLE kompasos.erp_servers TO kompasos_app;
GRANT INSERT ON TABLE kompasos.erp_servers TO kompasos_app;
GRANT SELECT ON TABLE kompasos.erp_servers TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.erp_servers TO kompasos_app;
GRANT INSERT ON TABLE kompasos.exception_sources TO kompasos_app;
GRANT SELECT ON TABLE kompasos.exception_sources TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.exception_sources TO kompasos_app;
GRANT INSERT ON TABLE kompasos.exceptions TO kompasos_app;
GRANT SELECT ON TABLE kompasos.exceptions TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.exceptions TO kompasos_app;
GRANT INSERT ON TABLE kompasos.executive_digest_config TO kompasos_app;
GRANT SELECT ON TABLE kompasos.executive_digest_config TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.executive_digest_config TO kompasos_app;
GRANT INSERT ON TABLE kompasos.export_manual_corrections TO kompasos_app;
GRANT SELECT ON TABLE kompasos.export_manual_corrections TO kompasos_app;
GRANT INSERT ON TABLE kompasos.face_control_exemptions TO kompasos_app;
GRANT SELECT ON TABLE kompasos.face_control_exemptions TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.face_control_exemptions TO kompasos_app;
GRANT INSERT ON TABLE kompasos.face_control_store_scope TO kompasos_app;
GRANT SELECT ON TABLE kompasos.face_control_store_scope TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.face_control_store_scope TO kompasos_app;
GRANT INSERT ON TABLE kompasos.face_embedding_history TO kompasos_app;
GRANT SELECT ON TABLE kompasos.face_embedding_history TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.face_embedding_history TO kompasos_app;
GRANT DELETE ON TABLE kompasos.face_verification_log TO kompasos_app;
GRANT INSERT ON TABLE kompasos.face_verification_log TO kompasos_app;
GRANT SELECT ON TABLE kompasos.face_verification_log TO kompasos_app;
GRANT DELETE ON TABLE kompasos.feature_toggles TO kompasos_app;
GRANT INSERT ON TABLE kompasos.feature_toggles TO kompasos_app;
GRANT SELECT ON TABLE kompasos.feature_toggles TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.feature_toggles TO kompasos_app;
GRANT INSERT ON TABLE kompasos.field_report_categories TO kompasos_app;
GRANT SELECT ON TABLE kompasos.field_report_categories TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.field_report_categories TO kompasos_app;
GRANT INSERT ON TABLE kompasos.field_report_checklist_items TO kompasos_app;
GRANT SELECT ON TABLE kompasos.field_report_checklist_items TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.field_report_checklist_items TO kompasos_app;
GRANT INSERT ON TABLE kompasos.field_report_types TO kompasos_app;
GRANT SELECT ON TABLE kompasos.field_report_types TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.field_report_types TO kompasos_app;
GRANT INSERT ON TABLE kompasos.field_reports TO kompasos_app;
GRANT SELECT ON TABLE kompasos.field_reports TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.field_reports TO kompasos_app;
GRANT DELETE ON TABLE kompasos.fine_appeals TO kompasos_app;
GRANT INSERT ON TABLE kompasos.fine_appeals TO kompasos_app;
GRANT SELECT ON TABLE kompasos.fine_appeals TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.fine_appeals TO kompasos_app;
GRANT DELETE ON TABLE kompasos.fine_types TO kompasos_app;
GRANT INSERT ON TABLE kompasos.fine_types TO kompasos_app;
GRANT SELECT ON TABLE kompasos.fine_types TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.fine_types TO kompasos_app;
GRANT DELETE ON TABLE kompasos.fines TO kompasos_app;
GRANT INSERT ON TABLE kompasos.fines TO kompasos_app;
GRANT SELECT ON TABLE kompasos.fines TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.fines TO kompasos_app;
GRANT DELETE ON TABLE kompasos.leave_requests TO kompasos_app;
GRANT INSERT ON TABLE kompasos.leave_requests TO kompasos_app;
GRANT SELECT ON TABLE kompasos.leave_requests TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.leave_requests TO kompasos_app;
GRANT DELETE ON TABLE kompasos.leave_types TO kompasos_app;
GRANT INSERT ON TABLE kompasos.leave_types TO kompasos_app;
GRANT SELECT ON TABLE kompasos.leave_types TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.leave_types TO kompasos_app;
GRANT INSERT ON TABLE kompasos.license_tenants TO kompasos_app;
GRANT SELECT ON TABLE kompasos.license_tenants TO kompasos_app;
GRANT DELETE ON TABLE kompasos.manual_time_overrides TO kompasos_app;
GRANT INSERT ON TABLE kompasos.manual_time_overrides TO kompasos_app;
GRANT SELECT ON TABLE kompasos.manual_time_overrides TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.manual_time_overrides TO kompasos_app;
GRANT DELETE ON TABLE kompasos.monthly_fine_review_batches TO kompasos_app;
GRANT INSERT ON TABLE kompasos.monthly_fine_review_batches TO kompasos_app;
GRANT SELECT ON TABLE kompasos.monthly_fine_review_batches TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.monthly_fine_review_batches TO kompasos_app;
GRANT DELETE ON TABLE kompasos.notifications TO kompasos_app;
GRANT INSERT ON TABLE kompasos.notifications TO kompasos_app;
GRANT SELECT ON TABLE kompasos.notifications TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.notifications TO kompasos_app;
GRANT INSERT ON TABLE kompasos.open_shift_postings TO kompasos_app;
GRANT SELECT ON TABLE kompasos.open_shift_postings TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.open_shift_postings TO kompasos_app;
GRANT INSERT ON TABLE kompasos.overtime_log TO kompasos_app;
GRANT SELECT ON TABLE kompasos.overtime_log TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.overtime_log TO kompasos_app;
GRANT INSERT ON TABLE kompasos.performance_reviews TO kompasos_app;
GRANT SELECT ON TABLE kompasos.performance_reviews TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.performance_reviews TO kompasos_app;
GRANT INSERT ON TABLE kompasos.permission_flags TO kompasos_app;
GRANT SELECT ON TABLE kompasos.permission_flags TO kompasos_app;
GRANT DELETE ON TABLE kompasos.plugins TO kompasos_app;
GRANT INSERT ON TABLE kompasos.plugins TO kompasos_app;
GRANT SELECT ON TABLE kompasos.plugins TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.plugins TO kompasos_app;
GRANT DELETE ON TABLE kompasos.points_appeals TO kompasos_app;
GRANT INSERT ON TABLE kompasos.points_appeals TO kompasos_app;
GRANT SELECT ON TABLE kompasos.points_appeals TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.points_appeals TO kompasos_app;
GRANT DELETE ON TABLE kompasos.points_ledger TO kompasos_app;
GRANT INSERT ON TABLE kompasos.points_ledger TO kompasos_app;
GRANT SELECT ON TABLE kompasos.points_ledger TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.points_ledger TO kompasos_app;
GRANT INSERT ON TABLE kompasos.pos_permission_thresholds TO kompasos_app;
GRANT SELECT ON TABLE kompasos.pos_permission_thresholds TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.pos_permission_thresholds TO kompasos_app;
GRANT DELETE ON TABLE kompasos.position_permissions TO kompasos_app;
GRANT INSERT ON TABLE kompasos.position_permissions TO kompasos_app;
GRANT SELECT ON TABLE kompasos.position_permissions TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.position_permissions TO kompasos_app;
GRANT DELETE ON TABLE kompasos.positions TO kompasos_app;
GRANT INSERT ON TABLE kompasos.positions TO kompasos_app;
GRANT SELECT ON TABLE kompasos.positions TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.positions TO kompasos_app;
GRANT DELETE ON TABLE kompasos.registered_devices TO kompasos_app;
GRANT INSERT ON TABLE kompasos.registered_devices TO kompasos_app;
GRANT SELECT ON TABLE kompasos.registered_devices TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.registered_devices TO kompasos_app;
GRANT DELETE ON TABLE kompasos.reward_redemptions TO kompasos_app;
GRANT INSERT ON TABLE kompasos.reward_redemptions TO kompasos_app;
GRANT SELECT ON TABLE kompasos.reward_redemptions TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.reward_redemptions TO kompasos_app;
GRANT DELETE ON TABLE kompasos.rewards TO kompasos_app;
GRANT INSERT ON TABLE kompasos.rewards TO kompasos_app;
GRANT SELECT ON TABLE kompasos.rewards TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.rewards TO kompasos_app;
GRANT DELETE ON TABLE kompasos.saga_instances TO kompasos_app;
GRANT INSERT ON TABLE kompasos.saga_instances TO kompasos_app;
GRANT SELECT ON TABLE kompasos.saga_instances TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.saga_instances TO kompasos_app;
GRANT DELETE ON TABLE kompasos.sales_transactions TO kompasos_app;
GRANT INSERT ON TABLE kompasos.sales_transactions TO kompasos_app;
GRANT SELECT ON TABLE kompasos.sales_transactions TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.sales_transactions TO kompasos_app;
GRANT SELECT ON SEQUENCE kompasos.scheduled_job_runs_id_seq TO kompasos_app;
GRANT USAGE ON SEQUENCE kompasos.scheduled_job_runs_id_seq TO kompasos_app;
GRANT INSERT ON TABLE kompasos.security_events TO kompasos_app;
GRANT SELECT ON TABLE kompasos.security_events TO kompasos_app;
GRANT SELECT ON SEQUENCE kompasos.security_events_id_seq TO kompasos_app;
GRANT USAGE ON SEQUENCE kompasos.security_events_id_seq TO kompasos_app;
GRANT DELETE ON TABLE kompasos.shift_assignments TO kompasos_app;
GRANT INSERT ON TABLE kompasos.shift_assignments TO kompasos_app;
GRANT SELECT ON TABLE kompasos.shift_assignments TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.shift_assignments TO kompasos_app;
GRANT DELETE ON TABLE kompasos.shift_handoff_notes TO kompasos_app;
GRANT INSERT ON TABLE kompasos.shift_handoff_notes TO kompasos_app;
GRANT SELECT ON TABLE kompasos.shift_handoff_notes TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.shift_handoff_notes TO kompasos_app;
GRANT DELETE ON TABLE kompasos.shift_swap_requests TO kompasos_app;
GRANT INSERT ON TABLE kompasos.shift_swap_requests TO kompasos_app;
GRANT SELECT ON TABLE kompasos.shift_swap_requests TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.shift_swap_requests TO kompasos_app;
GRANT DELETE ON TABLE kompasos.staffing_pattern_suggestions TO kompasos_app;
GRANT INSERT ON TABLE kompasos.staffing_pattern_suggestions TO kompasos_app;
GRANT SELECT ON TABLE kompasos.staffing_pattern_suggestions TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.staffing_pattern_suggestions TO kompasos_app;
GRANT DELETE ON TABLE kompasos.store_face_throttle TO kompasos_app;
GRANT INSERT ON TABLE kompasos.store_face_throttle TO kompasos_app;
GRANT SELECT ON TABLE kompasos.store_face_throttle TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.store_face_throttle TO kompasos_app;
GRANT DELETE ON TABLE kompasos.store_pin_throttle TO kompasos_app;
GRANT INSERT ON TABLE kompasos.store_pin_throttle TO kompasos_app;
GRANT SELECT ON TABLE kompasos.store_pin_throttle TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.store_pin_throttle TO kompasos_app;
GRANT DELETE ON TABLE kompasos.store_server_mapping TO kompasos_app;
GRANT INSERT ON TABLE kompasos.store_server_mapping TO kompasos_app;
GRANT SELECT ON TABLE kompasos.store_server_mapping TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.store_server_mapping TO kompasos_app;
GRANT INSERT ON TABLE kompasos.store_templates TO kompasos_app;
GRANT SELECT ON TABLE kompasos.store_templates TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.store_templates TO kompasos_app;
GRANT DELETE ON TABLE kompasos.stores TO kompasos_app;
GRANT INSERT ON TABLE kompasos.stores TO kompasos_app;
GRANT SELECT ON TABLE kompasos.stores TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.stores TO kompasos_app;
GRANT DELETE ON TABLE kompasos.support_chat_throttle TO kompasos_app;
GRANT INSERT ON TABLE kompasos.support_chat_throttle TO kompasos_app;
GRANT SELECT ON TABLE kompasos.support_chat_throttle TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.support_chat_throttle TO kompasos_app;
GRANT DELETE ON TABLE kompasos.support_messages TO kompasos_app;
GRANT INSERT ON TABLE kompasos.support_messages TO kompasos_app;
GRANT SELECT ON TABLE kompasos.support_messages TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.support_messages TO kompasos_app;
GRANT DELETE ON TABLE kompasos.support_tickets TO kompasos_app;
GRANT INSERT ON TABLE kompasos.support_tickets TO kompasos_app;
GRANT SELECT ON TABLE kompasos.support_tickets TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.support_tickets TO kompasos_app;
GRANT DELETE ON TABLE kompasos.sync_conflicts TO kompasos_app;
GRANT INSERT ON TABLE kompasos.sync_conflicts TO kompasos_app;
GRANT SELECT ON TABLE kompasos.sync_conflicts TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.sync_conflicts TO kompasos_app;
GRANT DELETE ON TABLE kompasos.system_limits TO kompasos_app;
GRANT INSERT ON TABLE kompasos.system_limits TO kompasos_app;
GRANT SELECT ON TABLE kompasos.system_limits TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.system_limits TO kompasos_app;
GRANT DELETE ON TABLE kompasos.task_evidence TO kompasos_app;
GRANT INSERT ON TABLE kompasos.task_evidence TO kompasos_app;
GRANT SELECT ON TABLE kompasos.task_evidence TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.task_evidence TO kompasos_app;
GRANT DELETE ON TABLE kompasos.tasks TO kompasos_app;
GRANT INSERT ON TABLE kompasos.tasks TO kompasos_app;
GRANT SELECT ON TABLE kompasos.tasks TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.tasks TO kompasos_app;
GRANT DELETE ON TABLE kompasos.telegram_config TO kompasos_app;
GRANT INSERT ON TABLE kompasos.telegram_config TO kompasos_app;
GRANT SELECT ON TABLE kompasos.telegram_config TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.telegram_config TO kompasos_app;
GRANT DELETE ON TABLE kompasos.telegram_config_history TO kompasos_app;
GRANT INSERT ON TABLE kompasos.telegram_config_history TO kompasos_app;
GRANT SELECT ON TABLE kompasos.telegram_config_history TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.telegram_config_history TO kompasos_app;
GRANT DELETE ON TABLE kompasos.tenant_branding TO kompasos_app;
GRANT INSERT ON TABLE kompasos.tenant_branding TO kompasos_app;
GRANT SELECT ON TABLE kompasos.tenant_branding TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.tenant_branding TO kompasos_app;
GRANT INSERT ON TABLE kompasos.tenant_check_ins TO kompasos_app;
GRANT DELETE ON TABLE kompasos.user_permission_overrides TO kompasos_app;
GRANT INSERT ON TABLE kompasos.user_permission_overrides TO kompasos_app;
GRANT SELECT ON TABLE kompasos.user_permission_overrides TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.user_permission_overrides TO kompasos_app;
GRANT DELETE ON TABLE kompasos.user_preferences TO kompasos_app;
GRANT INSERT ON TABLE kompasos.user_preferences TO kompasos_app;
GRANT SELECT ON TABLE kompasos.user_preferences TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.user_preferences TO kompasos_app;
GRANT DELETE ON TABLE kompasos.v_backup_health TO kompasos_app;
GRANT INSERT ON TABLE kompasos.v_backup_health TO kompasos_app;
GRANT SELECT ON TABLE kompasos.v_backup_health TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.v_backup_health TO kompasos_app;
GRANT DELETE ON TABLE kompasos.v_camera_verification_queue TO kompasos_app;
GRANT INSERT ON TABLE kompasos.v_camera_verification_queue TO kompasos_app;
GRANT SELECT ON TABLE kompasos.v_camera_verification_queue TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.v_camera_verification_queue TO kompasos_app;
GRANT DELETE ON TABLE kompasos.v_effective_permissions TO kompasos_app;
GRANT INSERT ON TABLE kompasos.v_effective_permissions TO kompasos_app;
GRANT SELECT ON TABLE kompasos.v_effective_permissions TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.v_effective_permissions TO kompasos_app;
GRANT DELETE ON TABLE kompasos.v_erp_server_health TO kompasos_app;
GRANT INSERT ON TABLE kompasos.v_erp_server_health TO kompasos_app;
GRANT SELECT ON TABLE kompasos.v_erp_server_health TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.v_erp_server_health TO kompasos_app;
GRANT DELETE ON TABLE kompasos.v_exportable_fines TO kompasos_app;
GRANT INSERT ON TABLE kompasos.v_exportable_fines TO kompasos_app;
GRANT SELECT ON TABLE kompasos.v_exportable_fines TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.v_exportable_fines TO kompasos_app;
GRANT DELETE ON TABLE kompasos.v_license_payment_reminders TO kompasos_app;
GRANT INSERT ON TABLE kompasos.v_license_payment_reminders TO kompasos_app;
GRANT SELECT ON TABLE kompasos.v_license_payment_reminders TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.v_license_payment_reminders TO kompasos_app;
GRANT DELETE ON TABLE kompasos.v_scheduled_job_health TO kompasos_app;
GRANT INSERT ON TABLE kompasos.v_scheduled_job_health TO kompasos_app;
GRANT SELECT ON TABLE kompasos.v_scheduled_job_health TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.v_scheduled_job_health TO kompasos_app;
GRANT DELETE ON TABLE kompasos.webhook_endpoints TO kompasos_app;
GRANT INSERT ON TABLE kompasos.webhook_endpoints TO kompasos_app;
GRANT SELECT ON TABLE kompasos.webhook_endpoints TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.webhook_endpoints TO kompasos_app;
GRANT DELETE ON TABLE kompasos.whats_new_entries TO kompasos_app;
GRANT INSERT ON TABLE kompasos.whats_new_entries TO kompasos_app;
GRANT SELECT ON TABLE kompasos.whats_new_entries TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.whats_new_entries TO kompasos_app;
GRANT DELETE ON TABLE kompasos.work_modes TO kompasos_app;
GRANT INSERT ON TABLE kompasos.work_modes TO kompasos_app;
GRANT SELECT ON TABLE kompasos.work_modes TO kompasos_app;
GRANT UPDATE ON TABLE kompasos.work_modes TO kompasos_app;
GRANT INSERT ON TABLE vendor.crash_reports TO kompasos_vendor;
GRANT SELECT ON TABLE vendor.crash_reports TO kompasos_vendor;
GRANT UPDATE ON TABLE vendor.crash_reports TO kompasos_vendor;
GRANT INSERT ON TABLE vendor.support_tickets TO kompasos_vendor;
GRANT SELECT ON TABLE vendor.support_tickets TO kompasos_vendor;
GRANT UPDATE ON TABLE vendor.support_tickets TO kompasos_vendor;
GRANT INSERT ON TABLE vendor.tenant_payments TO kompasos_vendor;
GRANT SELECT ON TABLE vendor.tenant_payments TO kompasos_vendor;
GRANT INSERT ON TABLE vendor.tenants TO kompasos_vendor;
GRANT SELECT ON TABLE vendor.tenants TO kompasos_vendor;
GRANT UPDATE ON TABLE vendor.tenants TO kompasos_vendor;
GRANT INSERT ON TABLE vendor.vendor_accounts TO kompasos_vendor;
GRANT SELECT ON TABLE vendor.vendor_accounts TO kompasos_vendor;
GRANT UPDATE ON TABLE vendor.vendor_accounts TO kompasos_vendor;
GRANT INSERT ON TABLE vendor.vendor_audit_logs TO kompasos_vendor;
GRANT SELECT ON TABLE vendor.vendor_audit_logs TO kompasos_vendor;

