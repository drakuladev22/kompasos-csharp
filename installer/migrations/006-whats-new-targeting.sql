-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — «NƏ YENİ?» HƏDƏFLƏMƏSİ VƏ FƏRDİ RƏDD SƏTİRLƏRİ
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NİYƏ BU FAYL VAR
--  ────────────────
--  `WhatsNewUseCase` tam yazılmışdı və `whats_new_entries` cədvəli canlı sxemdə vardı,
--  LAKİN aqreqatın iki tələbi sxemdə YOX idi:
--
--    1) `target_roles` — qeydin hansı rollara göstəriləcəyi
--       (`WhatsNewEntry.VisibleTo(role)` məhz buna baxır);
--    2) `whats_new_dismissals` — işçinin qeydi FƏRDİ olaraq rədd etməsi
--       (`IWhatsNewRepository.SaveDismissalAsync` / `GetDismissedEntryIdsAsync`).
--
--  Nəticədə portun heç bir Postgres implementasiyası yazıla bilmirdi və modul
--  ekransız qalırdı: `can_publish_whats_new` və `can_view_whats_new` bayraqları
--  kataloqda vardı, praktikada isə heç nə etmirdi.
--
--  NİYƏ `target_roles` MASSİVDİR, AYRICA CƏDVƏL DEYİL
--  ──────────────────────────────────────────────────
--  Hədəf rollar SABİT, kiçik siyahıdır (7 sistem rolu) və qeydlə BİRLİKDƏ oxunur —
--  ayrıca cədvəl hər siyahı sorğusuna JOIN əlavə edərdi, halbuki heç vaxt rola görə
--  sorğu edilmir. `announcement_targets` isə mağaza-hədəfləmə üçün ayrıca cədvəldir,
--  çünki mağazalar dinamikdir və FK tələb edir — burada belə ehtiyac yoxdur.
--
--  BOŞ MASSİV = HƏR KƏSƏ GÖRÜNÜR
--  ─────────────────────────────
--  `WhatsNewEntry.VisibleTo` boş hədəf dəstini «hamı» kimi oxuyur. Defolt `'{}'`
--  məhz buna görə seçilib: hədəf verilməyən qeyd sükutla GİZLƏNMƏMƏLİDİR — əks halda
--  Root qeyd yazar, heç kim görməz və səbəbi bilinməz.
--
--  İDEMPOTENT: fayl təkrar-təkrar icra oluna bilər.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ── 1) Hədəf rollar sütunu ────────────────────────────────────────────────
ALTER TABLE kompasos.whats_new_entries
    ADD COLUMN IF NOT EXISTS target_roles text[] NOT NULL DEFAULT '{}'::text[];

COMMENT ON COLUMN kompasos.whats_new_entries.target_roles IS
    'Qeydin göstəriləcəyi rol kodları (SystemRole adları). BOŞ massiv = hər kəsə görünür.';

-- ── 2) Fərdi rədd sətirləri ───────────────────────────────────────────────
--
-- PK `(tenant_id, entry_id, employee_id)`: eyni işçi eyni qeydi iki dəfə rədd edə
-- bilməz və təkrar cəhd sükutla növbəti sətir yaratmır (`ON CONFLICT DO NOTHING`).
-- Surroqat `id` sütunu QƏSDƏN yoxdur — sətrin kimliyi elə bu üçlüyüdür.
CREATE TABLE IF NOT EXISTS kompasos.whats_new_dismissals (
    tenant_id    uuid NOT NULL,
    entry_id     uuid NOT NULL,
    employee_id  uuid NOT NULL,
    dismissed_at timestamp with time zone DEFAULT now() NOT NULL
);

DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos'
          AND cl.relname = 'whats_new_dismissals'
          AND co.conname = 'whats_new_dismissals_pkey')
    THEN
        ALTER TABLE kompasos.whats_new_dismissals
            ADD CONSTRAINT whats_new_dismissals_pkey PRIMARY KEY (tenant_id, entry_id, employee_id);
    END IF;
END
$mig$;

-- Qeyd silinsə (praktikada olmur — deaktivasiya var), rədd sətirləri sahibsiz qalmasın.
DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos'
          AND cl.relname = 'whats_new_dismissals'
          AND co.conname = 'whats_new_dismissals_entry_fkey')
    THEN
        ALTER TABLE kompasos.whats_new_dismissals
            ADD CONSTRAINT whats_new_dismissals_entry_fkey
            FOREIGN KEY (entry_id) REFERENCES kompasos.whats_new_entries(id) ON DELETE CASCADE;
    END IF;
END
$mig$;

-- Oxu naxışı HƏMİŞƏ «bu işçinin rədd etdikləri»dir — indeks məhz o formadadır.
CREATE INDEX IF NOT EXISTS idx_whats_new_dismissals_employee
    ON kompasos.whats_new_dismissals USING btree (tenant_id, employee_id);

-- ── 3) RLS — digər kirayəçi cədvəlləri ilə eyni siyasət ───────────────────
--
-- Siyasət ADI da eynidir (`tenant_isolation`): sxem generatoru onu tanıyır və
-- növbəti `00-base-schema.sql` yenidən qurulanda fərq yaranmır.
ALTER TABLE kompasos.whats_new_dismissals ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.whats_new_dismissals;
CREATE POLICY tenant_isolation ON kompasos.whats_new_dismissals
    FOR ALL TO public
    USING (tenant_id = kompasos.current_tenant_id())
    WITH CHECK (tenant_id = kompasos.current_tenant_id());

-- Tətbiq rolu bu cədvələ yazır (işçi öz qeydini rədd edir) və oxuyur.
DO $mig$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'kompasos_app') THEN
        GRANT SELECT, INSERT, DELETE ON kompasos.whats_new_dismissals TO kompasos_app;
    END IF;
END
$mig$;

COMMIT;
