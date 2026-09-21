-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — DƏSTƏK GENİŞLƏNDİRMƏSİ: FİLİALLAR-ARASI DANIŞIQ + TAM LOG
-- ═══════════════════════════════════════════════════════════════════════════
--
--  BU FAYL ÜÇ İŞ GÖRÜR
--  ───────────────────
--  (A) Mövcud dəstək axınının SINIQ yerlərini bağlayır;
--  (B) «filial → filial» danışıq kanalını əlavə edir;
--  (C) tam log-saxlama üçün mesaj cədvəlini genişləndirir (soft-delete, oxunma).
--
--  HEÇ NƏ SİLİNMİR. Telegram sütunları (`telegram_ref`, `telegram_message_id`,
--  `telegram_sent_at`, `from_telegram`) və CSHARP-7 inteqrasiyası olduğu kimi qalır —
--  filiallar-arası kanal ƏLAVƏ funksiyadır, əvəzləyici deyil.
--
--
--  ┌──────────────────────────────────────────────────────────────────────────┐
--  │ SPESİFİKASİYADAN QƏSDLİ KƏNARLAŞMA — YENİ CƏDVƏL YOX, MÖVCUDU GENİŞLƏNDİRMƏ│
--  └──────────────────────────────────────────────────────────────────────────┘
--  Tapşırıq `support_conversations` + `conversation_type TEXT` + `chat_messages`
--  təsvir edir. Bu sxemdə həmin anlayışlar ARTIQ VAR və enum ilə qorunur:
--
--      tapşırıq                    bu sxem
--      ─────────────────────────   ────────────────────────────────────────────
--      support_conversations       kompasos.support_tickets
--      conversation_type TEXT      kompasos.support_tickets.channel
--                                    (kompasos.support_channel ENUM)
--        'internal_support'    →      'INTERNAL'
--        'technical_support'   →      'TECHNICAL'
--        'inter_branch'        →      'BRANCH'      ← bu fayl əlavə edir
--      chat_messages               kompasos.support_messages
--      conversation_participants   kompasos.support_participants  ← bu fayl yaradır
--
--  NİYƏ paralel cədvəl YARADILMADI: iki cədvəl eyni danışığı saxlasaydı, «bütün
--  loglar qalmalıdır» tələbi məhz pozulardı — tarixçə iki yerə bölünər, arxiv
--  ekranı birini göstərib digərini buraxardı. Eyni səbəbdən `conversation_type`
--  ayrıca TEXT sütunu kimi əlavə edilmədi: `channel` ilə yanaşı yaşasaydı, iki
--  mənbə bir-birinə zidd düşə bilərdi. ENUM üstəlik CHECK-dən güclüdür — səhv
--  etiket INSERT anında deyil, PARSE anında rədd olunur.
--
--
--  (A) NƏ SINMIŞDI — dəstək modulu canlı bazada HEÇ VAXT işləməyib
--  ───────────────────────────────────────────────────────────────
--  1. `kompasos.record_support_message_throttle(...)` KODDA çağırılır
--     (`SupabaseSupportThrottleRepository`), sxemdə isə HEÇ YERDƏ YOXDUR. Kod
--     42883-ü udurdu → sürət-həddi sayğacı heç vaxt artmırdı, spam qapısı ölü idi.
--  2. Status lüğəti sxemə zidd idi: kod `'WAITING'` yazırdı, `ticket_status`
--     enum-unda isə belə etiket yoxdur → hər status keçidi 22P02 ilə düşürdü.
--     Bu, KOD tərəfdə düzəldildi (`WAITING_CUSTOMER` + `IN_PROGRESS`).
--  3. `channel`/`status` ENUM sütunlarına mətn parametri göndərilirdi →
--     42883 «operator does not exist: kompasos.support_channel = text».
--     Bu da KOD tərəfdə düzəldildi (açıq `::kompasos.…` cast).
--  Bu fayl yalnız çatışmayan SXEM hissəsini əlavə edir.
--
--  İDEMPOTENT: bütün addımlar `IF NOT EXISTS` / `ADD VALUE IF NOT EXISTS` ilədir.
--
--  ⚠️ FAYL İKİ HİSSƏYƏ BÖLÜNÜB (`@@KOMPASOS-SPLIT@@`): Postgres yeni enum dəyərini
--     ONU ƏLAVƏ EDƏN tranzaksiyada İSTİFADƏ ETMƏYƏ icazə vermir («unsafe use of new
--     value of enum type»). Birinci hissə dəyəri əlavə edir, ikinci hissə onu işlədir.
-- ═══════════════════════════════════════════════════════════════════════════


-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 1 — enum dəyəri (ayrıca tranzaksiya)
-- ═══════════════════════════════════════════════════════════════════════════

ALTER TYPE kompasos.support_channel ADD VALUE IF NOT EXISTS 'BRANCH';

-- @@KOMPASOS-SPLIT@@

-- ═══════════════════════════════════════════════════════════════════════════
-- HİSSƏ 2 — sütunlar, iştirakçılar, görünürlük, indeks, funksiya
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ── 1) Danışığın tərəfləri ────────────────────────────────────────────────
--
-- Filiallar-arası danışıqda İKİ tərəf var: HANSI filialdan, HANSI filiala. Bunu
-- `subject` mətninə yazmaq olardı — və bu, ən pis variant olardı: süzgəc, hesabat
-- və icazə yoxlaması sərbəst mətnə söykənə bilməz.
--
-- `from_store_id` NULL qala bilər: TECHNICAL/INTERNAL kanalında mənbə filial məcburi
-- deyil (işçi kioskdan yaza bilər). `to_store_id` YALNIZ BRANCH-də doldurulur.
ALTER TABLE kompasos.support_tickets
    ADD COLUMN IF NOT EXISTS from_store_id uuid,
    ADD COLUMN IF NOT EXISTS to_store_id   uuid;

COMMENT ON COLUMN kompasos.support_tickets.from_store_id IS
    'Danışığı başladan filial. TECHNICAL/INTERNAL kanalında NULL ola bilər.';
COMMENT ON COLUMN kompasos.support_tickets.to_store_id IS
    'Hədəf filial — YALNIZ BRANCH kanalında doldurulur.';

DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos' AND cl.relname = 'support_tickets'
          AND co.conname = 'support_tickets_from_store_fkey')
    THEN
        ALTER TABLE kompasos.support_tickets
            ADD CONSTRAINT support_tickets_from_store_fkey
            FOREIGN KEY (from_store_id) REFERENCES kompasos.stores(id) ON DELETE SET NULL;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos' AND cl.relname = 'support_tickets'
          AND co.conname = 'support_tickets_to_store_fkey')
    THEN
        ALTER TABLE kompasos.support_tickets
            ADD CONSTRAINT support_tickets_to_store_fkey
            FOREIGN KEY (to_store_id) REFERENCES kompasos.stores(id) ON DELETE SET NULL;
    END IF;
END
$mig$;

-- Qayda KODDA da var (`SupportChatUseCase`), lakin CLAUDE.md §5 prinsipi: struktur
-- qayda İKİ yerdə olmalıdır. Birbaşa SQL ilə yazılan sətir də hədəfsiz qala bilməz.
DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname = 'kompasos' AND cl.relname = 'support_tickets'
          AND co.conname = 'chk_support_branch_target')
    THEN
        ALTER TABLE kompasos.support_tickets
            ADD CONSTRAINT chk_support_branch_target CHECK (
                -- BRANCH: hər iki tərəf məlum və FƏRQLİ olmalıdır.
                (channel <> 'BRANCH'::kompasos.support_channel)
                OR (from_store_id IS NOT NULL
                    AND to_store_id IS NOT NULL
                    AND from_store_id <> to_store_id)
            );
    END IF;
END
$mig$;

CREATE INDEX IF NOT EXISTS idx_support_tickets_to_store
    ON kompasos.support_tickets USING btree (tenant_id, to_store_id)
    WHERE to_store_id IS NOT NULL;

CREATE INDEX IF NOT EXISTS idx_support_tickets_from_store
    ON kompasos.support_tickets USING btree (tenant_id, from_store_id)
    WHERE from_store_id IS NOT NULL;


-- ── 2) İştirakçı filiallar ────────────────────────────────────────────────
--
-- `from_store_id`/`to_store_id` İKİ tərəfi saxlayır və bugünkü tələb budur. Bu cədvəl
-- isə üçüncü filialın sonradan danışığa QOŞULMASINI mümkün edir (məs. anbar mağazası
-- mal ötürülməsi mövzusuna əlavə olunur) — həm də görünürlük qaydasının YEGANƏ
-- mənbəyidir, yəni RLS iki sütunu ayrıca yoxlamaq əvəzinə bir cədvələ baxır.
--
-- `tenant_id` QƏSDƏN dublikatdır (bileti də var): bu cədvəlin öz RLS siyasəti
-- `support_tickets`-ə MÜRACİƏT ETMƏMƏLİDİR, əks halda iki siyasət bir-birini çağırır
-- və Postgres «infinite recursion detected in policy» ilə dayanır.
CREATE TABLE IF NOT EXISTS kompasos.support_participants (
    id         uuid DEFAULT gen_random_uuid() NOT NULL,
    tenant_id  uuid NOT NULL,
    ticket_id  uuid NOT NULL,
    store_id   uuid NOT NULL,
    joined_at  timestamp with time zone DEFAULT now() NOT NULL,
    added_by   uuid
);

COMMENT ON TABLE kompasos.support_participants IS
    'Danışığa qoşulmuş filiallar. BRANCH kanalının görünürlük qaydasının mənbəyi.';

DO $mig$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname='kompasos' AND cl.relname='support_participants'
          AND co.conname='support_participants_pkey')
    THEN
        ALTER TABLE kompasos.support_participants
            ADD CONSTRAINT support_participants_pkey PRIMARY KEY (id);
    END IF;

    IF NOT EXISTS (SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname='kompasos' AND cl.relname='support_participants'
          AND co.conname='support_participants_ticket_fkey')
    THEN
        ALTER TABLE kompasos.support_participants
            ADD CONSTRAINT support_participants_ticket_fkey
            FOREIGN KEY (ticket_id) REFERENCES kompasos.support_tickets(id) ON DELETE CASCADE;
    END IF;

    IF NOT EXISTS (SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname='kompasos' AND cl.relname='support_participants'
          AND co.conname='support_participants_store_fkey')
    THEN
        ALTER TABLE kompasos.support_participants
            ADD CONSTRAINT support_participants_store_fkey
            FOREIGN KEY (store_id) REFERENCES kompasos.stores(id) ON DELETE CASCADE;
    END IF;

    IF NOT EXISTS (SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname='kompasos' AND cl.relname='support_participants'
          AND co.conname='support_participants_tenant_fkey')
    THEN
        ALTER TABLE kompasos.support_participants
            ADD CONSTRAINT support_participants_tenant_fkey
            FOREIGN KEY (tenant_id) REFERENCES kompasos.license_tenants(tenant_id) ON DELETE CASCADE;
    END IF;
END
$mig$;

-- Eyni filial eyni danışığa İKİ dəfə qoşula bilməz — əks halda oxunmamış sayğacı
-- və iştirakçı siyahısı dublikat göstərərdi.
CREATE UNIQUE INDEX IF NOT EXISTS uq_support_participants_ticket_store
    ON kompasos.support_participants USING btree (ticket_id, store_id);

CREATE INDEX IF NOT EXISTS idx_support_participants_store
    ON kompasos.support_participants USING btree (tenant_id, store_id);


-- ── 3) Mesaj cədvəli: tam log üçün üç sütun ───────────────────────────────
--
-- `sent_at` ƏLAVƏ EDİLMİR — mövcud `created_at` eyni işi görür və üzərində TIME-1
-- server-vaxtı triggeri var. İkinci vaxt sütunu yaratmaq iki həqiqət mənbəyi
-- deməkdir; arxiv ekranı hansına baxacağını bilməzdi.
ALTER TABLE kompasos.support_messages
    ADD COLUMN IF NOT EXISTS sender_store_id uuid,
    ADD COLUMN IF NOT EXISTS read_at         timestamp with time zone,
    ADD COLUMN IF NOT EXISTS is_deleted      boolean DEFAULT false NOT NULL;

COMMENT ON COLUMN kompasos.support_messages.sender_store_id IS
    'Göndərənin filialı — mesaj qabarcığının rəng-fərqləndirməsi və filial üzrə axtarış üçün.';
COMMENT ON COLUMN kompasos.support_messages.read_at IS
    'Qarşı tərəfin oxuduğu an. NULL = oxunmamış (badge sayğacı bunu sayır).';
COMMENT ON COLUMN kompasos.support_messages.is_deleted IS
    'SOFT-delete. Sətir HEÇ VAXT fiziki silinmir — log və audit izi qalır, yalnız adi söhbət görünüşündən gizlədilir. Root arxivi silinmişləri də göstərir.';

DO $mig$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint co
        JOIN pg_class cl ON cl.oid = co.conrelid
        JOIN pg_namespace ns ON ns.oid = cl.relnamespace
        WHERE ns.nspname='kompasos' AND cl.relname='support_messages'
          AND co.conname='support_messages_sender_store_fkey')
    THEN
        ALTER TABLE kompasos.support_messages
            ADD CONSTRAINT support_messages_sender_store_fkey
            FOREIGN KEY (sender_store_id) REFERENCES kompasos.stores(id) ON DELETE SET NULL;
    END IF;
END
$mig$;

-- Oxunmamış sayğacı hər poll dövründə işləyir — qismən indeks onu cədvəl
-- taramasından xilas edir.
CREATE INDEX IF NOT EXISTS idx_support_messages_unread
    ON kompasos.support_messages USING btree (ticket_id)
    WHERE read_at IS NULL AND is_deleted = false;

CREATE INDEX IF NOT EXISTS idx_support_messages_ticket_created
    ON kompasos.support_messages USING btree (ticket_id, created_at);


-- ── 4) Görünürlük köməkçiləri ─────────────────────────────────────────────
--
-- `app.user_id` GUC-i sessiya açılanda yazılır. Funksiya STABLE-dır ki, planlaşdırıcı
-- onu sətir başına deyil, sorğu başına hesablasın.
CREATE OR REPLACE FUNCTION kompasos.current_actor_id()
RETURNS uuid
LANGUAGE plpgsql
STABLE
SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_raw text := current_setting('app.user_id', TRUE);
BEGIN
    IF v_raw IS NULL OR v_raw = '' THEN
        RETURN NULL;
    END IF;
    RETURN v_raw::uuid;
EXCEPTION WHEN invalid_text_representation THEN
    RETURN NULL;
END;
$function$;

COMMENT ON FUNCTION kompasos.current_actor_id() IS
    'Sessiyanı açan işçinin id-si (app.user_id GUC). Qurulmayıbsa NULL — çağıran fail-closed davranmalıdır.';

-- SECURITY DEFINER QƏSDƏN: funksiya `employees` cədvəlini oxuyur, həmin cədvəlin isə
-- öz RLS siyasəti var. INVOKER hüququ ilə çağırılsaydı, siyasət-daxilində siyasət
-- işləyər və filial heç vaxt tapılmazdı (nəticə: BRANCH danışıqları hamıya görünməz).
-- Funksiya YALNIZ bir sütun qaytarır və parametr qəbul etmir — genişləndirilmiş
-- hüquqla oxuna bilən məlumat sahəsi bir uuid ilə məhdudlaşır.
CREATE OR REPLACE FUNCTION kompasos.current_actor_store_id()
RETURNS uuid
LANGUAGE plpgsql
STABLE
SECURITY DEFINER
SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_actor uuid := kompasos.current_actor_id();
    v_store uuid;
BEGIN
    IF v_actor IS NULL THEN
        RETURN NULL;
    END IF;
    SELECT e.store_id INTO v_store FROM kompasos.employees e WHERE e.id = v_actor;
    RETURN v_store;
END;
$function$;

COMMENT ON FUNCTION kompasos.current_actor_store_id() IS
    'Sessiyanı açan işçinin filialı. BRANCH danışıqlarının görünürlük qaydasının əsası.';


-- ── 5) RLS: filiallar-arası danışıq YALNIZ iştirakçı filiallara görünür ───
--
-- Üç qol:
--   1. `public.current_is_master()` — vendor (Root/Developer) kanalı. 008 miqrasiyası
--      bu qolu bütün siyasətlərə əlavə etdi; burada onu QORUYURUQ, yoxsa 009 onu
--      geri qaytarardı və Root yenidən sıfır sətir görərdi.
--   2. adi kirayəçi təcridi — dəyişmir.
--   3. BRANCH üçün ƏLAVƏ daralma — iştirakçı filial, hədəf filial, mənbə filial və
--      ya danışığı açan şəxs.
--
-- FAIL-CLOSED: `app.user_id` qurulmayıbsa `current_actor_store_id()` NULL qaytarır,
-- `store_id = NULL` isə NULL verir və sətir BURAXILMIR. Bu, BİLƏRƏKDƏN belədir —
-- BRANCH yeni kanaldır, yəni bağlı qalması heç nəyi geriyə sındırmır; TECHNICAL və
-- INTERNAL isə toxunulmamış qalır və bugünkü kimi işləməyə davam edir.
--
-- ⚠️ TECHNICAL kanalının «yalnız Root/Developer + göndərən» daralması BU FAYLDA
--    YOXDUR və bu, unudulma deyil: həmin qayda `app.user_id`-yə söykənir, kod isə
--    həmin GUC-i hələ hər sessiyada yazmır (açıq audit tapıntısı). İndi tətbiq
--    olunsaydı, MÖVCUD texniki dəstək biletlərinin hamısı bir anda görünməz olardı.
--    Daralma GUC bağlandıqdan sonra ayrıca miqrasiya ilə gələcək.
DROP POLICY IF EXISTS tenant_isolation ON kompasos.support_tickets;
CREATE POLICY tenant_isolation ON kompasos.support_tickets FOR ALL TO public
    USING (
        public.current_is_master()
        OR (
            tenant_id = kompasos.current_tenant_id()
            AND (
                channel <> 'BRANCH'::kompasos.support_channel
                OR from_store_id = kompasos.current_actor_store_id()
                OR to_store_id   = kompasos.current_actor_store_id()
                OR opened_by     = kompasos.current_actor_id()
                OR EXISTS (
                    SELECT 1 FROM kompasos.support_participants sp
                    WHERE sp.ticket_id = support_tickets.id
                      AND sp.store_id  = kompasos.current_actor_store_id())
            )
        )
    )
    WITH CHECK (
        public.current_is_master()
        OR tenant_id = kompasos.current_tenant_id()
    );

-- Mesajlar biletin görünürlüyünü MİRAS ALIR: alt-sorğu `support_tickets` üzərində
-- işləyir və orada yuxarıdakı siyasət yenidən tətbiq olunur. Yəni filial C, A↔B
-- söhbətinin mesajlarını ayrıca qayda yazmadan da görmür.
DROP POLICY IF EXISTS tenant_isolation ON kompasos.support_messages;
CREATE POLICY tenant_isolation ON kompasos.support_messages FOR ALL TO public
    USING (
        public.current_is_master()
        OR EXISTS (
            SELECT 1 FROM kompasos.support_tickets st
            WHERE st.id = support_messages.ticket_id
              AND st.tenant_id = kompasos.current_tenant_id())
    )
    WITH CHECK (
        public.current_is_master()
        OR EXISTS (
            SELECT 1 FROM kompasos.support_tickets st
            WHERE st.id = support_messages.ticket_id
              AND st.tenant_id = kompasos.current_tenant_id())
    );

ALTER TABLE kompasos.support_participants ENABLE ROW LEVEL SECURITY;

-- QƏSDƏN yalnız `tenant_id` — `support_tickets`-ə müraciət siyasət rekursiyası yaradardı.
DROP POLICY IF EXISTS tenant_isolation ON kompasos.support_participants;
CREATE POLICY tenant_isolation ON kompasos.support_participants FOR ALL TO public
    USING (public.current_is_master() OR tenant_id = kompasos.current_tenant_id())
    WITH CHECK (public.current_is_master() OR tenant_id = kompasos.current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE kompasos.support_participants TO kompasos_app;


-- ── 6) Çatışmayan sürət-həddi funksiyası ──────────────────────────────────
--
-- Kod bunu çağırırdı, sxemdə isə yox idi: sayğac heç vaxt artmırdı və spam qapısı
-- praktiki olaraq söndürülmüş qalırdı. Riyaziyyat QƏSDƏN DB tərəfindədir — iki
-- terminal eyni anda yazsa belə sayğac atomik artır.
CREATE OR REPLACE FUNCTION kompasos.record_support_message_throttle(
    p_tenant_id uuid,
    p_employee_id uuid,
    p_at timestamptz
)
RETURNS void
LANGUAGE plpgsql
SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_window_start timestamptz := date_trunc('minute', p_at);
BEGIN
    INSERT INTO kompasos.support_chat_throttle
        (tenant_id, employee_id, window_started_at, message_count, locked_until)
    VALUES (p_tenant_id, p_employee_id, v_window_start, 1, NULL)
    ON CONFLICT (tenant_id, employee_id) DO UPDATE SET
        -- Pəncərə dəyişibsə sayğac SIFIRLANIR; eynidirsə artır.
        message_count = CASE
            WHEN kompasos.support_chat_throttle.window_started_at = v_window_start
                THEN kompasos.support_chat_throttle.message_count + 1
            ELSE 1
        END,
        window_started_at = v_window_start,
        updated_at = p_at;
END;
$function$;

COMMENT ON FUNCTION kompasos.record_support_message_throttle(uuid, uuid, timestamptz) IS
    'Dəstək söhbətində göndərilən mesajı sürət-həddi sayğacına yazır (atomik).';


-- ── 7) 65-ci icazə flag-ı: can_use_branch_chat ────────────────────────────
--
-- NİYƏ YENİ FLAG, MÖVCUD `can_contact_support` DEYİL
-- ───────────────────────────────────────────────────
-- `can_contact_support` yalnız Root/CEO/Admin/HR_ADMIN-ə verilir və MƏQSƏDİ hazırlayıcı
-- ilə əlaqədir. Filiallar arası danışığı isə məhz MAĞAZA işçiləri (Mağaza Müdiri, Satıcı)
-- aparır. Marşrutu `can_contact_support`-a bağlasaydıq, funksiyanı işlədəcək adamlar
-- ekrana ümumiyyətlə girə bilməzdi; həmin flag-ı onlara versəydik isə hər satıcı eyni
-- zamanda hazırlayıcıya birbaşa müraciət kanalı da alardı. İki fərqli auditoriya —
-- iki fərqli flag.
--
-- ANTI-FRAUD: bu flag qadağan siyahısına DAXİL DEYİL (`is_anti_fraud = false`) —
-- yazışma nə cərimə yaradır, nə qayıdış təsdiqləyir, nə vaxt dəyişir. Kamera rolu üçün
-- də istisna qoyulmur (`excludes_camera_role = false`), lakin defolt dəstə də salınmır:
-- kamera operatorunun işi növbəyə baxmaqdır, filial yazışması deyil.
-- Bir sətirdə — baza sxemindəki seed üslubu ilə eyni. `BaseSchemaMigrationContractTests`
-- `VALUES ('<kod>',` naxışını axtarır; sətri bölsək flag «seed olunmayıb» kimi görünərdi.
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_use_branch_chat', 'DESTEK', 'Filiallar arası söhbət', 'Mağazaların bir-biri ilə birbaşa yazışması (BRANCH kanalı)', 0, false, false, true, false) ON CONFLICT (code) DO NOTHING;

-- Rol matrisi — kodla (`PermissionCatalog`) HƏRFİ-HƏRFİNƏ eyni olmalıdır.
--
-- DÜZƏLİŞ (2026-09-21): siyahıda `'STORE_MANAGER'` və `'SELLER'` yazılmışdı, lakin
-- `positions` seed-indəki HƏQİQİ kodlar `MAGAZA_MENECERI` və `SATICI`-dir. `IN` uyğun
-- gəlməyən koda SÜKUTLA sıfır sətir verir — nə xəta, nə xəbərdarlıq. Nəticədə mağaza
-- meneceri və satıcı filiallar arası söhbəti HEÇ VAXT almırdı və səbəb heç yerdə
-- görünmürdü. Artıq tətbiq olunmuş bazalar üçün eyni qrant `014`-də verilir; bu düzəliş
-- TƏMİZ quraşdırmaların qüsuru miras almaması üçündür.
--
-- Qeyd: bu fayl artıq tətbiq olunubsa `SqlMigrationRunner` checksum fərqini görüb
-- «fayl tətbiqdən SONRA dəyişdirilib» xəbərdarlığı yazacaq və TƏKRAR İCRA ETMƏYƏCƏK —
-- gözlənilən davranış budur, düzəliş 014-dən gəlir.
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_use_branch_chat', true
  FROM kompasos.positions p
 WHERE p.tenant_id IS NULL
   AND p.code IN ('ROOT', 'CEO', 'ADMIN', 'HR_ADMIN', 'MAGAZA_MENECERI', 'SATICI')
ON CONFLICT (position_id, flag_code) DO NOTHING;


-- ── 8) 66-cı icazə flag-ı: can_view_chat_archive (YALNIZ Root) ────────────
--
-- Söhbət Arxivi HƏR İKİ tipi (texniki + filiallar arası) və BÜTÜN filialları göstərir,
-- yəni gündəlik ekranların görünürlük qaydalarından KƏNARA çıxır. Ona görə flag
-- ROOT_ONLY-dir: Root onu CEO-ya belə verə bilmir.
--
-- ⚠️ `hardlock_level = 1` — `HardlockLevel.RootOnly`-nin ədədi qarşılığı. Enum sırası
--    intuisiyaya ZİDDİR (`None=0, RootOnly=1, RootCeo=2, Delegable=3`), yəni «ən sərt =
--    ən böyük ədəd» DEYİL. Burada 3 yazsaydıq, Root-only olması nəzərdə tutulan flag
--    tam PAYLANABİLƏN olardı və səhv heç bir xəta vermədən keçərdi.
--
-- ⚠️ Arxivə BAXMAQ auditlənir (`chat.archive.viewed:<ticket>`) — Root-un öz baxışı da
--    izlənilir. Bu, «şəffaflıq üçün» tələbidir: arxivin özü nəzarətsiz qalmamalıdır.
INSERT INTO kompasos.permission_flags (code, category, name_az, description_az, hardlock_level, is_anti_fraud, is_camera_only, is_system, excludes_camera_role) VALUES ('can_view_chat_archive', 'DESTEK', 'Söhbət arxivi', 'Bütün keçmiş söhbətlərə (texniki + filiallar arası) baxış', 1, false, false, true, false) ON CONFLICT (code) DO NOTHING;

INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_view_chat_archive', true
  FROM kompasos.positions p
 WHERE p.tenant_id IS NULL AND p.code = 'ROOT'
ON CONFLICT (position_id, flag_code) DO NOTHING;


-- ── 9) TIME-1: mesajın vaxtı SERVER vaxtıdır ──────────────────────────────
--
-- NƏ ÇATIŞMIRDI: `enforce_server_created_at` trigger-i on cədvəldə var
-- (`attendance_records`, `fines`, `leave_requests`, …), LAKİN `support_messages` və
-- `support_tickets` üzərində YOX idi. Praktikada vaxt düzgün alınırdı, çünki kod
-- `created_at` GÖNDƏRMİR və sütunun `DEFAULT now()`-u işləyir — amma bu, təsadüfi
-- qorumadır: birbaşa SQL yazan və ya gələcəkdə sütunu dolduran hər hansı yol client
-- vaxtını yerləşdirə bilərdi.
--
-- CLAUDE.md TIME-1 qaydası AÇIQ deyir: qayda İKİ yerdə olmalıdır — kodda `IServerClock`,
-- DB-də trigger. Söhbət tarixçəsi mübahisə halında sübutdur; vaxtına şübhə düşən log
-- sübut olmaqdan çıxır.
DROP TRIGGER IF EXISTS trg_support_messages_server_time ON kompasos.support_messages;
CREATE TRIGGER trg_support_messages_server_time
    BEFORE INSERT ON kompasos.support_messages
    FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();

DROP TRIGGER IF EXISTS trg_support_tickets_server_time ON kompasos.support_tickets;
CREATE TRIGGER trg_support_tickets_server_time
    BEFORE INSERT ON kompasos.support_tickets
    FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_server_created_at();

COMMIT;
