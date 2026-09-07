-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
-- KompasOS — 003-db-switch-and-reminders.sql
-- FAZA 6 / Y-49 — BEŞ ÇATIŞMAYAN CƏDVƏL
-- ─────────────────────────────────────────────────────────────────────────────
-- Məqsəd: C# kod tərəfi bu beş cədvəl üçün TAM və DÜZGÜN yazılıb (tenant
--         filtri, fail-closed guard-lar, idempotent upsert-lər), lakin cədvəllər
--         canlı sxemdə YOXDUR. Nəticədə həmin axınlar runtime-da `NotSupportedException`
--         ilə dayanır:
--
--           kompasos.db_endpoints         → DB keçidi (Cloud ↔ Özəl Server) BAŞLAYA BİLMİR
--           kompasos.read_only_flags      → texniki xidmət pəncərəsində read-only rejim QURULA BİLMİR
--           kompasos.offline_buffer       → keçidin «tam boşaltma» ön şərti ÖLÇÜLƏ BİLMİR
--           kompasos.payment_reminders_log→ ödəniş xatırlatmalarının idempotentlik jurnalı YOXDUR
--           kompasos.public_holidays      → illik məzuniyyət sayımı bayram gününü İŞ GÜNÜ sayır
--
--         İlk dördü DB-keçid + ödəniş axınındadır; beşincisi sonradan (bayram
--         təqvimi) əlavə olundu və eyni fayla qoyuldu ki, canlı bazaya TƏK
--         icra ilə getsin — iki ayrı fayl birinin unudulmasına yol açardı.
--
-- ⚠️ NİYƏ SÜKUTLA DAVAM ETMƏK OLMAZDI (kod tərəfindəki qərarın izahı):
--   • `db_endpoints` yoxdursa və kod sükutla boş siyahı qaytarsaydı, operator
--     «endpoint yoxdur» görüb yenisini yaradardı və aktiv seanslar YANLIŞ bazaya
--     yönələrdi.
--   • `read_only_flags` yoxdursa və `EnterReadOnlyAsync` sükutla keçsəydi,
--     `DbSwitchUseCase` «read-only quruldu» sanıb miqrasiyaya başlayardı —
--     istifadəçilər köçürülən bazaya yazmağa DAVAM edərdi.
--   • `offline_buffer` yoxdursa və `PendingCountAsync` sükutla 0 qaytarsaydı,
--     «bufer tam boşaldı» qərarı verilər və SİNXRONLAŞMAMIŞ offline yazılar itərdi.
--   • `payment_reminders_log` yoxdursa və `WasSentAsync` sükutla `false` qaytarsaydı,
--     hər planlayıcı turunda MÜŞTƏRİYƏ TƏKRAR ödəniş xatırlatması gedərdi.
--   • `public_holidays` İSTİSNADIR — onun yoxluğu sükutla keçir və bu, QƏSDƏNdir:
--     bayramsız gün sayımı YENƏ DÜZGÜNDÜR (sadəcə işçiyə bir az az əlverişli),
--     istisna isə təqvimi doldurulmamış hər kirayəçidə məzuniyyət təsdiqini TAM
--     dayandırardı. Qoruma öz istifadəçisini cəzalandırmamalıdır.
--
-- İdempotentlik: bütün addımlar `IF NOT EXISTS` ilədir — fayl təkrar icra oluna
--   bilər, ikinci icra heç nə dəyişmir və SINMIR.
--
-- Ön şərt: `public.current_tenant_id()` və `public.current_is_master()`
--   funksiyaları mövcud olmalıdır (bax docs/DATABASE_RLS_SETUP.md). Aşağıda
--   HİSSƏ 0 bunu yoxlayır və yoxdursa miqrasiyanı DAYANDIRIR — RLS-siz yaradılmış
--   tenant cədvəli bütün kirayəçilərə açıq qalardı.
--
-- Necə icra etmək: Supabase Dashboard → SQL Editor (tək blok, transaksiyalı).
-- ═══════════════════════════════════════════════════════════════════════════


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 0 — ƏVVƏL: mövcud vəziyyəti oxu (heç nə dəyişmir)
-- ═══════════════════════════════════════════════════════════════════════════

-- Gözlənilən: 0 sətir (beş cədvəlin heç biri yoxdur)
SELECT table_name
  FROM information_schema.tables
 WHERE table_schema = 'kompasos'
   AND table_name IN ('db_endpoints', 'read_only_flags', 'offline_buffer',
                      'payment_reminders_log', 'public_holidays')
 ORDER BY table_name;

-- RLS köməkçiləri mövcuddurmu (gözlənilən: 2 sətir)
SELECT p.proname
  FROM pg_proc p
  JOIN pg_namespace n ON n.oid = p.pronamespace
 WHERE n.nspname = 'public'
   AND p.proname IN ('current_tenant_id', 'current_is_master')
 ORDER BY p.proname;


BEGIN;

-- ─────────────────────────────────────────────────────────────────────────
-- 0.1) FAIL-CLOSED ÖN ŞƏRT
--
-- RLS köməkçiləri yoxdursa miqrasiya DAYANIR. Cədvəlləri RLS-siz yaratmaq
-- «işlədi» görünərdi, amma A şirkətinin operatoru B şirkətinin DB endpoint
-- kataloqunu (masked connection string-lər daxil) oxuya bilərdi.
-- ─────────────────────────────────────────────────────────────────────────
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
         WHERE n.nspname = 'public' AND p.proname = 'current_tenant_id'
    ) OR NOT EXISTS (
        SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
         WHERE n.nspname = 'public' AND p.proname = 'current_is_master'
    ) THEN
        RAISE EXCEPTION
            'public.current_tenant_id() / public.current_is_master() yoxdur. '
            'Əvvəlcə docs/DATABASE_RLS_SETUP.md-dəki RLS quraşdırmasını icra edin — '
            'bu cədvəllər RLS-siz yaradıla bilməz (cross-tenant sızma riski).';
    END IF;
END $$;


-- ═══════════════════════════════════════════════════════════════════════════
-- 1) kompasos.db_endpoints — DB endpoint kataloqu (Cloud ↔ Özəl Server)
-- ═══════════════════════════════════════════════════════════════════════════
--
-- Sütunlar `SupabaseDbEndpointRepository`-nin SELECT/INSERT siyahısı ilə
-- HƏRFƏN uyğundur:
--   SELECT id, tenant_id, kind, display_name, masked_connection, is_active, created_at
--
-- ⚠️ `masked_connection` — MASKALANMIŞ sətirdir, tam DSN DEYİL. Həqiqi
--    bağlantı sətri `ConfigManager` tərəfindən yerli, şifrələnmiş konfiqurasiyada
--    saxlanılır (CLAUDE.md: sirr repoya və mərkəzi bazaya girmir). Bu sütuna
--    parol düşərsə, DB-yə oxu icazəsi olan hər kəs özəl serverə çıxış qazanar.
-- ─────────────────────────────────────────────────────────────────────────
CREATE TABLE IF NOT EXISTS kompasos.db_endpoints (
    id                 uuid        PRIMARY KEY,
    tenant_id          uuid        NOT NULL,
    kind               text        NOT NULL,
    display_name       text        NOT NULL,
    masked_connection  text        NOT NULL DEFAULT '',
    is_active          boolean     NOT NULL DEFAULT FALSE,
    created_at         timestamptz NOT NULL DEFAULT now(),

    -- Kod `KindToDb` ilə yalnız bu iki dəyəri yazır; CHECK üçüncü dəyərin
    -- əl ilə düşməsinin qarşısını alır (`KindFromDb` naməlum dəyərdə istisna atır,
    -- yəni belə sətir bütün siyahını sındırardı).
    CONSTRAINT chk_db_endpoints_kind CHECK (kind IN ('CLOUD', 'PRIVATE'))
);

COMMENT ON TABLE kompasos.db_endpoints IS
    'DB keçidi üçün endpoint kataloqu (Cloud / Özəl Server). masked_connection MASKALIDIR — '
    'həqiqi DSN yerli şifrələnmiş konfiqurasiyadadır.';

-- Bir kirayəçidə YALNIZ BİR aktiv endpoint.
-- Kod tərəfi `SaveAsync`-də əvvəl köhnəni deaktiv edir, sonra yenisini yazır —
-- ikisi də EYNİ transaksiyadadır. Bu qismən unikal indeks həmin niyyətin DB
-- yarısıdır: iki paralel operator eyni anda keçid etsə, ikincisi rədd olunur
-- (əks halda sistem iki «aktiv» baza ilə qalar və hansına yazdığı qeyri-müəyyən olar).
CREATE UNIQUE INDEX IF NOT EXISTS uq_db_endpoints_one_active_per_tenant
    ON kompasos.db_endpoints (tenant_id)
 WHERE is_active;

CREATE INDEX IF NOT EXISTS ix_db_endpoints_tenant_created
    ON kompasos.db_endpoints (tenant_id, created_at);

ALTER TABLE kompasos.db_endpoints ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.db_endpoints FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.db_endpoints;
CREATE POLICY tenant_isolation ON kompasos.db_endpoints
    USING      (tenant_id = public.current_tenant_id() OR public.current_is_master())
    WITH CHECK (tenant_id = public.current_tenant_id() OR public.current_is_master());


-- ═══════════════════════════════════════════════════════════════════════════
-- 2) kompasos.read_only_flags — texniki xidmət pəncərəsi
-- ═══════════════════════════════════════════════════════════════════════════
--
-- Kod: `INSERT … ON CONFLICT (tenant_id) DO UPDATE` → `tenant_id` PRIMARY KEY
-- olmalıdır (ayrıca surroqat id YOXDUR: bir kirayəçidə eyni anda yalnız bir
-- read-only vəziyyəti mövcud ola bilər — bu, sətir yox, VƏZİYYƏTDİR).
--
-- `LeaveReadOnlyAsync` sətri SİLİR — yəni «read-only deyil» halı sətrin
-- YOXLUĞU ilə ifadə olunur. Boolean sütun saxlamaq iki həqiqət mənbəyi
-- yaradardı (sətir var + flag false = hansı doğrudur?).
-- ─────────────────────────────────────────────────────────────────────────
CREATE TABLE IF NOT EXISTS kompasos.read_only_flags (
    tenant_id   uuid        PRIMARY KEY,
    reason      text        NOT NULL DEFAULT '',
    entered_at  timestamptz NOT NULL DEFAULT now()
);

COMMENT ON TABLE kompasos.read_only_flags IS
    'Read-only rejim VƏZİYYƏTİ. Sətrin MÖVCUDLUĞU = rejim aktivdir; çıxış sətri silir.';

ALTER TABLE kompasos.read_only_flags ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.read_only_flags FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.read_only_flags;
CREATE POLICY tenant_isolation ON kompasos.read_only_flags
    USING      (tenant_id = public.current_tenant_id() OR public.current_is_master())
    WITH CHECK (tenant_id = public.current_tenant_id() OR public.current_is_master());


-- ═══════════════════════════════════════════════════════════════════════════
-- 3) kompasos.offline_buffer — Postgres tərəfindəki sinxronizasiya növbəsi
-- ═══════════════════════════════════════════════════════════════════════════
--
-- ⚠️ Bu, LOKAL SQLite buferi (`SqliteOfflineBuffer`) DEYİL — o, ayrıca işləyir və
--    sağlamdır. Buradakı cədvəl DB keçidinin «tam boşaltma» ön şərtini ölçmək
--    üçündür: keçiddən əvvəl sinxronlaşmamış yazı qalmamalıdır.
--
-- Kodun toxunduğu sütunlar: tenant_id, sync_status, flush_requested_at.
-- Qalanları (operation_type, payload, enqueued_at, synced_at, last_error) sync
-- worker üçündür — onlarsız cədvəl «neçə qalıq var» sualına cavab verə bilər,
-- amma NƏYİN qaldığını deyə bilməzdi və qüsur araşdırıla bilməzdi.
-- ─────────────────────────────────────────────────────────────────────────
CREATE TABLE IF NOT EXISTS kompasos.offline_buffer (
    id                 bigserial   PRIMARY KEY,
    tenant_id          uuid        NOT NULL,
    operation_type     text        NOT NULL,
    payload            jsonb       NOT NULL,
    sync_status        text        NOT NULL DEFAULT 'PENDING',
    enqueued_at        timestamptz NOT NULL DEFAULT now(),
    flush_requested_at timestamptz,
    synced_at          timestamptz,
    attempt_count      integer     NOT NULL DEFAULT 0,
    last_error         text,

    -- Kod `sync_status IN ('PENDING','CONFLICT')` ilə qalıq sayır və
    -- `sync_status = 'PENDING'` ilə flush işarələyir. CHECK naməlum statusun
    -- sükutla «qalıq deyil» sayılmasının qarşısını alır.
    CONSTRAINT chk_offline_buffer_status
        CHECK (sync_status IN ('PENDING', 'CONFLICT', 'SYNCED', 'FAILED')),

    -- SYNCED sətrin vaxtı olmalıdır: «sinxronlaşdı, amma nə vaxt bilinmir»
    -- audit sualına cavabsız qalardı.
    CONSTRAINT chk_offline_buffer_synced_at
        CHECK (sync_status <> 'SYNCED' OR synced_at IS NOT NULL)
);

COMMENT ON TABLE kompasos.offline_buffer IS
    'Postgres tərəfindəki offline sinxronizasiya növbəsi. DB keçidinin «tam boşaltma» '
    'ön şərti buradan ölçülür. Lokal SQLite buferi ilə QARIŞDIRILMAMALIDIR.';

-- Qalıq sayımı sorğusunun indeksi — `WHERE sync_status IN ('PENDING','CONFLICT')`.
-- Qismən indeks: SYNCED sətirlər zamanla cədvəlin böyük hissəsini tutur, onları
-- indeksdə saxlamaq həm yeri, həm INSERT xərcini artırardı.
CREATE INDEX IF NOT EXISTS ix_offline_buffer_pending
    ON kompasos.offline_buffer (tenant_id, enqueued_at)
 WHERE sync_status IN ('PENDING', 'CONFLICT');

ALTER TABLE kompasos.offline_buffer ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.offline_buffer FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.offline_buffer;
CREATE POLICY tenant_isolation ON kompasos.offline_buffer
    USING      (tenant_id = public.current_tenant_id() OR public.current_is_master())
    WITH CHECK (tenant_id = public.current_tenant_id() OR public.current_is_master());


-- ═══════════════════════════════════════════════════════════════════════════
-- 4) kompasos.payment_reminders_log — ödəniş xatırlatması idempotentlik jurnalı
-- ═══════════════════════════════════════════════════════════════════════════
--
-- Kod: `INSERT … (stage_key, sent_at) … ON CONFLICT (stage_key) DO NOTHING`
--      `SELECT EXISTS(… WHERE stage_key = @k)`
--
-- ⚠️ TENANT SÜTUNU QƏSDƏN YOXDUR — bu, VENDOR (Master) səviyyəli jurnaldır.
--    Xatırlatma planlayıcısı vendor tərəfdə işləyir və Root scope ilə oxuyur;
--    kirayəçi kontekstini `stage_key`-in ÖZÜ daşıyır (məs.
--    "billing.tenant-<id>.30d"). Tenant sütunu əlavə etsəydik, RLS altında
--    vendor planlayıcısı öz yazdığı sətri görə bilməzdi.
--    Bunun əvəzinə cədvəl RLS ilə YALNIZ master-a açılır (aşağıdakı policy).
-- ─────────────────────────────────────────────────────────────────────────
CREATE TABLE IF NOT EXISTS kompasos.payment_reminders_log (
    stage_key  text        PRIMARY KEY,
    sent_at    timestamptz NOT NULL
);

COMMENT ON TABLE kompasos.payment_reminders_log IS
    'Ödəniş xatırlatmalarının idempotentlik jurnalı (vendor səviyyəli). stage_key '
    'kirayəçi kontekstini özü daşıyır — ayrıca tenant_id sütunu YOXDUR, cədvəl RLS ilə '
    'yalnız master-a açıqdır.';

ALTER TABLE kompasos.payment_reminders_log ENABLE ROW LEVEL SECURITY;
ALTER TABLE kompasos.payment_reminders_log FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS master_only ON kompasos.payment_reminders_log;
CREATE POLICY master_only ON kompasos.payment_reminders_log
    USING      (public.current_is_master())
    WITH CHECK (public.current_is_master());


-- ═══════════════════════════════════════════════════════════════════════════
-- 5) kompasos.public_holidays — rəsmi bayram təqvimi
-- ═══════════════════════════════════════════════════════════════════════════
--
-- ⚠️ NİYƏ LAZIMDIR: `AnnualLeavePolicy.CountLeaveDays` WORKING_DAYS rejimində
--    yalnız şənbə/bazarı çıxarırdı. Rəsmi bayram günü işçinin balansından
--    SİLİNİRDİ — yəni qayda işçinin ƏLEYHİNƏ səhv edirdi.
--
-- ⚠️ NİYƏ KODA YAZILMADI: Azərbaycanda bayram tarixləri hər il fərmanla təyin
--    olunur (Novruz/Qurban dəyişir, həftəsonuna düşən bayram iş gününə
--    KEÇİRİLİR). Koda yazılmış siyahı hər yanvar köhnələrdi və düzəlişi
--    hazırlayıcıdan asılı olardı.
--
-- Cədvəl BOŞ qalsa nə olur: heç nə sınmır — hesablama bayramsız davam edir
--   (mövcud davranışın eynisi). `SupabaseHolidayCalendar` qəsdən istisna ATMIR;
--   `IsConfiguredAsync` isə bu fərqi ekranda GÖRÜNƏN edir.
-- ─────────────────────────────────────────────────────────────────────────
CREATE TABLE IF NOT EXISTS kompasos.public_holidays (
    tenant_id    uuid        NOT NULL,
    holiday_date date        NOT NULL,
    title_az     text        NOT NULL,
    -- Həftəsonuna düşdüyü üçün KEÇİRİLMİŞ iş günü: audit «niyə məhz bu gün
    -- bayramdır?» sualına cavab tapmalıdır.
    is_observed  boolean     NOT NULL DEFAULT FALSE,
    created_at   timestamptz NOT NULL DEFAULT now(),
    created_by   uuid,

    -- PK-nin İÇİNDƏ tenant_id: eyni tarix müxtəlif kirayəçilərdə fərqli ola
    -- bilər (filial şəbəkəsi başqa ölkədə də işləyə bilər).
    CONSTRAINT public_holidays_pkey PRIMARY KEY (tenant_id, holiday_date),
    CONSTRAINT chk_public_holidays_title CHECK (char_length(TRIM(BOTH FROM title_az)) >= 2)
);

COMMENT ON TABLE kompasos.public_holidays IS
    'Rəsmi bayram təqvimi (per-tenant). Boş qalsa illik məzuniyyət gün sayımı '
    'bayramsız davam edir — bu, işçinin əleyhinədir, lakin heç nəyi sındırmır.';

-- Sorğu HƏMİŞƏ aralıq üzrədir (`holiday_date BETWEEN @from AND @to`) — PK
-- onsuz da bu formanı örtür, lakin açıq indeks niyyəti sənədləşdirir.
CREATE INDEX IF NOT EXISTS ix_public_holidays_tenant_date
    ON kompasos.public_holidays (tenant_id, holiday_date);

ALTER TABLE kompasos.public_holidays ENABLE ROW LEVEL SECURITY;
-- FORCE — qalan dörd cədvəllə EYNİ: onsuz cədvəlin SAHİBİ (Supabase-də `postgres`)
-- RLS-i yan keçir və bir kirayəçinin təqvimi digərinə görünə bilər.
ALTER TABLE kompasos.public_holidays FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.public_holidays;
CREATE POLICY tenant_isolation ON kompasos.public_holidays
    USING      (tenant_id = public.current_tenant_id() OR public.current_is_master())
    WITH CHECK (tenant_id = public.current_tenant_id() OR public.current_is_master());

-- ── TƏQVİMİN DOLDURULMASI ───────────────────────────────────────────────────
--
-- CƏDVƏL BOŞ YARADILIR. Doldurmanın İKİ yolu var:
--   1) Tətbiqdə «Bayram Təqvimi» ekranı (menyu → Təşkilat), səlahiyyət:
--      `can_manage_leave_balances`. Adi yol budur — hər dəyişiklik audit izi buraxır.
--   2) Aşağıdakı SQL şablonu — ilk quraşdırmada toplu doldurma üçün.
--
-- Boş qaldıqda nə olur: illik məzuniyyət `WORKING_DAYS` sayımı yalnız
--   şənbə/bazarı çıxarır (bayram günü balansdan silinir). Bu, işçinin
--   əleyhinədir, lakin heç nəyi sındırmır.
--
-- ⚠️ TARİXLƏR HƏR İL DƏYİŞİR: Novruz və Qurban bayramının günləri fərmanla
--    təyin olunur, həftəsonuna düşən bayram isə iş gününə KEÇİRİLİR
--    (`is_observed = TRUE`). Aşağıdakı siyahı ŞABLONDUR — icra etməzdən əvvəl
--    həmin ilin rəsmi fərmanı ilə tutuşdurun.
--
-- <TENANT-ID> yerinə öz kirayəçi ID-nizi yazın:
--   SELECT DISTINCT tenant_id FROM kompasos.employees WHERE is_active;
--
-- INSERT INTO kompasos.public_holidays (tenant_id, holiday_date, title_az) VALUES
--   ('<TENANT-ID>'::uuid, '2026-01-01', 'Yeni il'),
--   ('<TENANT-ID>'::uuid, '2026-01-02', 'Yeni il'),
--   ('<TENANT-ID>'::uuid, '2026-01-20', '20 Yanvar'),
--   ('<TENANT-ID>'::uuid, '2026-03-08', 'Qadınlar günü'),
--   ('<TENANT-ID>'::uuid, '2026-03-20', 'Novruz'),          -- ⚠️ il-il dəyişir
--   ('<TENANT-ID>'::uuid, '2026-03-21', 'Novruz'),          -- ⚠️ il-il dəyişir
--   ('<TENANT-ID>'::uuid, '2026-05-09', 'Qələbə günü'),
--   ('<TENANT-ID>'::uuid, '2026-05-28', 'Müstəqillik günü'),
--   ('<TENANT-ID>'::uuid, '2026-06-15', 'Milli Qurtuluş günü'),
--   ('<TENANT-ID>'::uuid, '2026-06-26', 'Silahlı Qüvvələr günü'),
--   ('<TENANT-ID>'::uuid, '2026-11-08', 'Zəfər günü'),
--   ('<TENANT-ID>'::uuid, '2026-11-09', 'Dövlət Bayrağı günü'),
--   ('<TENANT-ID>'::uuid, '2026-12-31', 'Həmrəylik günü')
-- ON CONFLICT (tenant_id, holiday_date) DO NOTHING;
--
-- Yoxlama:
--   SELECT holiday_date, title_az FROM kompasos.public_holidays
--    WHERE tenant_id = '<TENANT-ID>'::uuid ORDER BY holiday_date;


-- ═══════════════════════════════════════════════════════════════════════════
-- 6) SONRA: yoxlama (uğursuzluqda transaksiya geri qayıdır)
-- ═══════════════════════════════════════════════════════════════════════════
DO $$
DECLARE
    v_tables   bigint;
    v_rls      bigint;
    v_policies bigint;
    v_uq       bigint;
BEGIN
    SELECT COUNT(*) INTO v_tables
      FROM information_schema.tables
     WHERE table_schema = 'kompasos'
       AND table_name IN ('db_endpoints', 'read_only_flags', 'offline_buffer',
                          'payment_reminders_log', 'public_holidays');

    SELECT COUNT(*) INTO v_rls
      FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE n.nspname = 'kompasos'
       AND c.relname IN ('db_endpoints', 'read_only_flags', 'offline_buffer',
                         'payment_reminders_log', 'public_holidays')
       AND c.relrowsecurity;

    SELECT COUNT(*) INTO v_policies
      FROM pg_policies
     WHERE schemaname = 'kompasos'
       AND tablename IN ('db_endpoints', 'read_only_flags', 'offline_buffer',
                         'payment_reminders_log', 'public_holidays');

    SELECT COUNT(*) INTO v_uq
      FROM pg_indexes
     WHERE schemaname = 'kompasos'
       AND indexname = 'uq_db_endpoints_one_active_per_tenant';

    IF v_tables <> 5 THEN
        RAISE EXCEPTION 'Beş cədvəldən yalnız % yaradıldı.', v_tables;
    END IF;
    IF v_rls <> 5 THEN
        RAISE EXCEPTION 'RLS yalnız % cədvəldə aktivdir — RLS-siz cədvəl cross-tenant açıqdır!', v_rls;
    END IF;
    IF v_policies < 5 THEN
        RAISE EXCEPTION 'Policy sayı gözləniləndən azdır: %', v_policies;
    END IF;
    IF v_uq = 0 THEN
        RAISE EXCEPTION 'uq_db_endpoints_one_active_per_tenant indeksi yaradılmadı.';
    END IF;

    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'Y-49 miqrasiyası TAMAMLANDI:';
    RAISE NOTICE '  kompasos.db_endpoints          ✓ (RLS + bir aktiv endpoint indeksi)';
    RAISE NOTICE '  kompasos.read_only_flags       ✓ (RLS)';
    RAISE NOTICE '  kompasos.offline_buffer        ✓ (RLS + qismən indeks)';
    RAISE NOTICE '  kompasos.payment_reminders_log ✓ (RLS: yalnız master)';
    RAISE NOTICE '  kompasos.public_holidays       ✓ (RLS + aralıq indeksi)';
    RAISE NOTICE '─────────────────────────────────────────────';
    RAISE NOTICE 'İndi DB keçidi, read-only rejim, bufer ölçməsi və ödəniş';
    RAISE NOTICE 'xatırlatmaları runtime-da NotSupportedException atmır.';
    RAISE NOTICE 'Bayram təqvimi BOŞDUR — doldurulana qədər illik məzuniyyət';
    RAISE NOTICE 'sayımı bayramsız davam edir (səhv deyil, sadəcə az əlverişli).';
END $$;

COMMIT;


-- ═══════════════════════════════════════════════════════════════════════════
-- ROLLBACK
-- ─────────────────────────────────────────────────────────────────────────
-- ⚠️ Silməzdən ƏVVƏL məzmunu yoxlayın — `offline_buffer`-də sinxronlaşmamış
--    sətir varsa, cədvəli silmək HƏMİN YAZILARI İTİRİR:
--
--   SELECT sync_status, COUNT(*) FROM kompasos.offline_buffer GROUP BY 1;
--   SELECT COUNT(*) FROM kompasos.payment_reminders_log;
--   SELECT COUNT(*) FROM kompasos.public_holidays;
--
-- BEGIN;
--   DROP TABLE IF EXISTS kompasos.public_holidays;
--   DROP TABLE IF EXISTS kompasos.payment_reminders_log;
--   DROP TABLE IF EXISTS kompasos.offline_buffer;
--   DROP TABLE IF EXISTS kompasos.read_only_flags;
--   DROP TABLE IF EXISTS kompasos.db_endpoints;
-- COMMIT;
--
-- Geri qaytardıqdan sonra ilk dörd axın yenidən `NotSupportedException` atacaq —
-- bu, QƏSDƏN belədir (sükutla yanlış davranışdansa açıq dayanma). Bayram
-- təqviminin silinməsi isə heç nəyi dayandırmır, yalnız sayımı bayramsız edir.
-- ═══════════════════════════════════════════════════════════════════════════
