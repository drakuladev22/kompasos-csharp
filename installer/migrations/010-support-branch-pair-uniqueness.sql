-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — FİLİAL DANIŞIĞI: EYNİ CÜTLÜK ÜÇÜN BİR AÇIQ BİLET
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ SINMIŞDI
--  ───────────
--  `SupportChatUseCase.SendToBranchAsync` filial danışığını belə qurur:
--
--      1) SELECT  — `FindOpenBranchTicketAsync(tenant, A, B)`
--      2) (null-dursa) INSERT — `OpenTicketAsync(...)`
--
--  İki addım arasında NƏ tranzaksiya, NƏ kilid, NƏ də DB müdafiəsi var idi; üstəlik
--  hər addım AYRI bağlantıda icra olunur. 009 miqrasiyası `support_tickets` üzərində
--  yalnız QEYRİ-UNİKAL iki indeks yaradırdı (`idx_support_tickets_to_store`,
--  `idx_support_tickets_from_store`) — mağaza cütlüyü üzrə heç bir unikal zəmanət YOX idi.
--
--  ULDUZLAR ÜST-ÜSTƏ DÜŞƏNDƏ: A filialındakı satıcı B-yə, EYNİ ANDA B filialındakı
--  satıcı A-ya yazır. Hər ikisinin SELECT-i `null` qaytarır, sonra hər ikisi öz biletini
--  INSERT edir → eyni cütlük üçün İKİ AÇIQ danışıq. Bundan sonra
--  `ORDER BY created_at DESC LIMIT 1` hər iki tərəfin sonrakı mesajlarını YALNIZ daha yeni
--  biletə yönəldir: köhnə biletdəki yazışma YETİM qalır, arxivdə eyni mövzu iki sətirlə
--  görünür və heç bir tərəf onları ayırd edə bilmir. «Bütün loglar bir yerdə» tələbi məhz
--  burada pozulur.
--
--
--  MÜDAFİƏ İKİ YERDƏDİR (CLAUDE.md §5 — «hər qayda İKİ yerdədir»)
--  ──────────────────────────────────────────────────────────────
--    • DB (bu fayl) — `uq_support_branch_open_pair` qismən unikal indeksi. Yarışı
--      FİZİKİ olaraq qeyri-mümkün edir: ikinci INSERT `23505` ilə rədd olunur.
--    • KOD — `SupportChatUseCase.SendToBranchAsync` həmin `23505`-i
--      `DuplicateBranchConversationException` kimi alır, mövcud bileti YENİDƏN OXUYUR və
--      ona qoşulur («oxu-yenidən» naxışı). Uduzan tərəf üçün heç nə sınmır.
--  Birini dəyişən DİGƏRİNİ də dəyişməlidir; indeksin adı kodda
--  `SupabaseSupportTicketRepository.BranchPairUniqueIndexName` sabitindədir.
--
--
--  AÇAR NİYƏ SİMMETRİKDİR
--  ──────────────────────
--  (A→B) və (B→A) EYNİ danışıqdır — `FindOpenBranchTicketAsync` onları məhz belə axtarır
--  (`(from=@a AND to=@b) OR (from=@b AND to=@a)`). İndeks açarını `(from_store_id,
--  to_store_id)` kimi qursaydıq, A→B ilə B→A iki FƏRQLİ açar verər və indeks tam bu
--  ssenarini — yəni düzəltmək istədiyimiz yeganə ssenarini — buraxardı.
--  Ona görə açar SIRALANMIŞ cütlükdür: kiçik uuid birinci, böyük uuid ikinci.
--
--  `LEAST`/`GREATEST` əvəzinə açıq `CASE` işlədilir: indeks ifadəsi İMMUTABLE olmalıdır və
--  `CASE ... uuid < uuid ...` bunun sübutu sadədir (`uuid_lt` immutable-dır). `LEAST`-in
--  volatillik təsnifatı Postgres versiyaları arasında mübahisəlidir — miqrasiyanın
--  «funksiya IMMUTABLE olmalıdır» xətası ilə dayanma riskini qəbul etmirik.
--
--
--  PREDİKAT NİYƏ `status <> 'CLOSED'`
--  ──────────────────────────────────
--  Kodun «açıq» tərifi ilə HƏRFƏN eynidir (`FindOpenBranchTicketAsync`: `status <>
--  'CLOSED'::kompasos.ticket_status`). Fərqli olsaydılar, indeks kodun tapa bilmədiyi bir
--  sətri qoruyar və istifadəçi «danışıq var, amma görünmür» vəziyyətinə düşərdi.
--  Bağlanmış danışıqlar QƏSDƏN indeksdən kənardadır: eyni iki filial il ərzində onlarla
--  danışıq bağlaya bilər və tarixçə silinmir.
--
--
--  İDEMPOTENT + MÖVCUD DUBLİKATLARA DÖZÜMLÜ
--  ────────────────────────────────────────
--  Fayl `IF NOT EXISTS` məntiqi ilə işləyir və istənilən sayda təkrar icra oluna bilər.
--  ⚠️ ƏGƏR BAZADA ARTIQ DUBLİKAT VARSA (qüsur istehsalatda işləyib), unikal indeks
--     qurula bilməz. Bu halda miqrasiya SINMIR — indeks ATLANIR və operator
--     `WARNING` mesajı alır. Yəni zəncirin qalan hissəsi tətbiq olunur, modul isə
--     düzəlişsiz-əvvəlki davranışla işləməyə davam edir (fail-open, sükutsuz).
--
--  ┌──────────────────────────────────────────────────────────────────────────┐
--  │ OPERATOR ÜÇÜN: WARNING aldınızsa nə etməli                               │
--  └──────────────────────────────────────────────────────────────────────────┘
--  1) DUBLİKATLARI GÖRÜN:
--
--       SELECT tenant_id,
--              CASE WHEN from_store_id < to_store_id THEN from_store_id ELSE to_store_id END AS store_a,
--              CASE WHEN from_store_id < to_store_id THEN to_store_id   ELSE from_store_id END AS store_b,
--              count(*) AS acik_bilet,
--              array_agg(id ORDER BY created_at) AS bilet_id
--         FROM kompasos.support_tickets
--        WHERE channel = 'BRANCH'::kompasos.support_channel
--          AND status <> 'CLOSED'::kompasos.ticket_status
--          AND from_store_id IS NOT NULL
--          AND to_store_id   IS NOT NULL
--        GROUP BY 1, 2, 3
--       HAVING count(*) > 1;
--
--  2) HƏR CÜTLÜKDƏ BİRİNİ SAXLAYIN. Tövsiyə: ƏN KÖHNƏSİNİ (`array_agg`-in birinci
--     elementi) saxlayın — söhbətin başlanğıcı orada olur. Mesajları birləşdirmək
--     istəsəniz, saxlanılan biletə köçürün (`support_messages.ticket_id` yenilənir),
--     ƏKS HALDA heç nə silmədən yalnız artıq bileti bağlayın:
--
--       UPDATE kompasos.support_tickets
--          SET status = 'CLOSED'::kompasos.ticket_status
--        WHERE id = '<saxlanılmayan-bilet-id>';
--
--     ⚠️ Bilet SİLİNMİR, BAĞLANIR: yazışma hüquqi izdir və arxivdən yoxa çıxmamalıdır.
--
--  3) Bu faylı YENİDƏN İCRA EDİN. Reyestr faylı «tətbiq olunub» saydığı üçün
--     `--apply-migrations` onu ATLAYACAQ — indeksi əl ilə qurun (aşağıdakı DO bloku
--     olduğu kimi psql-ə yapışdırıla bilər) və ya reyestr sətrini silin:
--
--       DELETE FROM kompasos.schema_migrations
--        WHERE filename = '010-support-branch-pair-uniqueness.sql';
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ── 0) Asılılıq qapısı — 009 tətbiq olunmalıdır ───────────────────────────
--
-- `from_store_id`/`to_store_id` sütunlarını 009 əlavə edir. Runner faylları ad sırası ilə
-- işlədiyi üçün normalda 009 onsuz da əvvəl gəlir; lakin fayl psql-ə ƏL İLƏ verilə bilər
-- və o zaman xəta `42703 column does not exist` kimi görünərdi — səbəbi gizlədən forma.
-- Fail-loud: səbəb ADI İLƏ deyilir.
DO $mig$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM information_schema.columns
         WHERE table_schema = 'kompasos'
           AND table_name   = 'support_tickets'
           AND column_name  IN ('from_store_id', 'to_store_id')
         GROUP BY table_name HAVING count(*) = 2)
    THEN
        RAISE EXCEPTION
            '010 miqrasiyası 009-dan asılıdır: kompasos.support_tickets.from_store_id / '
            'to_store_id sütunları yoxdur. Əvvəlcə 009-support-branch-channel.sql tətbiq edin.';
    END IF;
END
$mig$;


-- ── 1) Qismən unikal indeks — eyni cütlük üçün BİR açıq danışıq ───────────
--
-- Bütün məntiq bir DO blokundadır, çünki üç fərqli vəziyyəti AYIRD ETMƏK lazımdır:
--   (a) indeks artıq var        → NOTICE, heç nə edilmir (idempotentlik);
--   (b) bazada dublikat var     → WARNING + konkret təlimat, miqrasiya SINMIR;
--   (c) təmiz baza              → indeks qurulur.
--
-- Düz `CREATE UNIQUE INDEX IF NOT EXISTS` yazsaydıq, (b) halında bütün fayl `23505` ilə
-- dayanar və runner SONRAKI miqrasiyaları da buraxmazdı — bir tarixi qüsura görə
-- quraşdırmanın qalan hissəsi girov qalardı.
DO $mig$
DECLARE
    v_dup_pairs   bigint := 0;
    v_dup_tickets bigint := 0;
BEGIN
    IF EXISTS (
        SELECT 1
          FROM pg_class c
          JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'kompasos'
           AND c.relname = 'uq_support_branch_open_pair')
    THEN
        RAISE NOTICE '010: uq_support_branch_open_pair artıq mövcuddur — keçilir.';
        RETURN;
    END IF;

    -- Dublikat SAYIMI indeks cəhdindən ƏVVƏL: operatora «neçə cütlük, neçə bilet»
    -- deməyin yeganə yolu budur — `23505` yalnız İLK toqquşan sətri göstərir.
    SELECT count(*), coalesce(sum(d.cnt), 0)
      INTO v_dup_pairs, v_dup_tickets
      FROM (
            SELECT count(*) AS cnt
              FROM kompasos.support_tickets
             WHERE channel = 'BRANCH'::kompasos.support_channel
               AND status <> 'CLOSED'::kompasos.ticket_status
               AND from_store_id IS NOT NULL
               AND to_store_id   IS NOT NULL
             GROUP BY
                   tenant_id,
                   CASE WHEN from_store_id < to_store_id THEN from_store_id ELSE to_store_id END,
                   CASE WHEN from_store_id < to_store_id THEN to_store_id   ELSE from_store_id END
            HAVING count(*) > 1
           ) d;

    IF v_dup_pairs > 0 THEN
        RAISE WARNING
            '010 ATLANDI: kompasos.support_tickets-də % filial cütlüyü üzrə % açıq bilet '
            'dublikatdır — unikal indeks qurula bilməz. Faylın başlığındakı «OPERATOR ÜÇÜN» '
            'bölməsinə baxın: dublikatları görün, hər cütlükdə birini saxlayıb qalanını '
            'BAĞLAYIN (silmək YOX), sonra bu miqrasiyanı təkrar icra edin. '
            'Bu vaxta qədər filial danışığı əvvəlki (müdafiəsiz) davranışla işləyir.',
            v_dup_pairs, v_dup_tickets;
        RETURN;
    END IF;

    -- Açar: (tenant, kiçik_filial, böyük_filial) — simmetrik cütlük (bax fayl başlığı).
    -- `CONCURRENTLY` İŞLƏDİLMİR: tranzaksiya daxilində mümkün deyil, cədvəl isə kiçikdir
    -- (açıq filial danışıqları) — qısa ACCESS EXCLUSIVE kilidi operator pəncərəsində
    -- qəbul ediləndir.
    EXECUTE $ddl$
        CREATE UNIQUE INDEX uq_support_branch_open_pair
            ON kompasos.support_tickets USING btree (
                tenant_id,
                (CASE WHEN from_store_id < to_store_id THEN from_store_id ELSE to_store_id END),
                (CASE WHEN from_store_id < to_store_id THEN to_store_id   ELSE from_store_id END)
            )
            WHERE channel = 'BRANCH'::kompasos.support_channel
              AND status <> 'CLOSED'::kompasos.ticket_status
              AND from_store_id IS NOT NULL
              AND to_store_id   IS NOT NULL
    $ddl$;

    RAISE NOTICE '010: uq_support_branch_open_pair quruldu — filial yarışı bağlandı.';

EXCEPTION
    -- Sayım ilə CREATE arasındakı pəncərədə kimsə dublikat yaradıbsa (canlı sistemdə
    -- miqrasiya icra olunursa mümkündür) — yenə də DAYANMIRIQ, eyni təlimatı veririk.
    WHEN unique_violation THEN
        RAISE WARNING
            '010 ATLANDI: indeks qurularkən dublikat aşkarlandı (%). Faylın başlığındakı '
            '«OPERATOR ÜÇÜN» bölməsinə baxın və miqrasiyanı təkrar icra edin.',
            SQLERRM;
END
$mig$;

COMMIT;
