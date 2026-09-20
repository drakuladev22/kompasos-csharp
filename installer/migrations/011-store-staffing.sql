-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — FİLİAL BAŞINA TƏLƏB OLUNAN İŞÇİ SAYI
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  Növbə dəyişmə sorğusu təsdiqlənəndə həmin gün işçinin planı İSTİRAHƏTƏ çevrilir və
--  növbəni HEÇ KİM örtmür. Planlaşdırma indiyədək yalnız məzuniyyət üst-üstə düşməsini,
--  əmək qanunu və sənəd xəbərdarlıqlarını görürdü — İŞÇİ ÇATIŞMAZLIĞINI yox. Yəni CEO bir
--  günü təsdiqləyib mağazanı boş qoya bilirdi və heç bir yerdə xəbərdarlıq çıxmırdı.
--
--  Yoxlama üçün lazım olan yeganə məlumat «bu filialda gündə ən azı neçə işçi olmalıdır»
--  idi və o, bazada YOX idi. Bu fayl onu əlavə edir.
--
--
--  NİYƏ AYRICA CƏDVƏL, `stores`-a SÜTUN DEYİL
--  ───────────────────────────────────────────
--  İki səbəb:
--
--    1) `SupabaseStoreRepository.SelectColumns` sabit sütun siyahısıdır və mapper
--       (`Read`) ORDİNALLA oxuyur. Həmin faylın öz şərhi xəbərdarlıq edir: «sütun
--       əlavə/silinsə mapper səhv sahəni oxuyar və bu, HEÇ BİR xəta vermədən yanlış
--       data verərdi». Bir tamədəd üçün bu riski almağa dəyməz.
--
--    2) Tələb sonradan ölçü qazana bilər (şənbə günü daha çox işçi lazımdır). Ayrıca
--       cədvələ `weekday` sütunu əlavə etmək genişlənmədir; `stores`-a bir sütun daha
--       əlavə etmək isə yenidən eyni ordinal riskidir.
--
--
--  DAVRANIŞ: TƏLƏB QOYULMAYIBSA YOXLAMA DA YOXDUR
--  ───────────────────────────────────────────────
--  Sətir yoxdursa (və ya bu miqrasiya hələ tətbiq olunmayıbsa) filial üçün heç bir
--  xəbərdarlıq hesablanmır. Bu, SÜKUTLU deqradasiya DEYİL: xəbərdarlıq bloklayıcı deyil,
--  məsləhətçidir — mövcud olmayan rəqəmi uydurmaq («defolt 2 işçi») yanlış siqnal
--  yaradardı və planlayıcı ona inanmağı dayandırardı.
--
--  `required_staff_count = 0` da «yoxlama yoxdur» deməkdir — filialı açıq şəkildə
--  yoxlamadan çıxarmaq üçün.
-- ═══════════════════════════════════════════════════════════════════════════

CREATE TABLE IF NOT EXISTS kompasos.store_staffing_requirements (
    tenant_id             uuid    NOT NULL,
    store_id              uuid    NOT NULL,
    required_staff_count  integer NOT NULL DEFAULT 0,
    updated_at            timestamp with time zone NOT NULL DEFAULT now(),
    updated_by            uuid,
    CONSTRAINT pk_store_staffing PRIMARY KEY (tenant_id, store_id),
    -- Mənfi say mənasızdır; yuxarı hədd isə «səhvən 500 yazıldı» halını tutur —
    -- belə rəqəm hər gün xəbərdarlıq yağdırar və siqnal tamamilə dəyərsizləşərdi.
    CONSTRAINT chk_store_staffing_range CHECK (required_staff_count BETWEEN 0 AND 200),
    CONSTRAINT fk_store_staffing_store
        FOREIGN KEY (store_id) REFERENCES kompasos.stores (id) ON DELETE CASCADE
);

ALTER TABLE kompasos.store_staffing_requirements ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.store_staffing_requirements;
CREATE POLICY tenant_isolation ON kompasos.store_staffing_requirements FOR ALL TO public
    USING (public.current_is_master() OR tenant_id = kompasos.current_tenant_id())
    WITH CHECK (public.current_is_master() OR tenant_id = kompasos.current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE
    ON TABLE kompasos.store_staffing_requirements TO kompasos_app;

-- ── Server vaxtı (TIME-1) ───────────────────────────────────────────────────
-- `updated_at` client-dən QƏBUL EDİLMİR. Mövcud `enforce_server_created_at()`
-- İŞLƏDİLƏ BİLMƏZ: o, `NEW.created_at`-ə yazır, bu cədvəldə isə belə sütun yoxdur —
-- trigger «record NEW has no field created_at» ilə sınardı. Ona görə eyni fəlsəfə
-- ilə ayrıca, bir sətirlik funksiya.
--
-- `search_path` bəndi MƏCBURİDİR (`BaseSchemaMigrationContractTests` qapısı): onsuz
-- funksiya çağıranın axtarış yolunu miras alır və başqa sxemdəki eyniadlı obyekt
-- işlədilə bilər.
CREATE OR REPLACE FUNCTION kompasos.enforce_store_staffing_updated_at()
RETURNS trigger
LANGUAGE plpgsql
SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    NEW.updated_at := now();
    RETURN NEW;
END;
$function$;

DROP TRIGGER IF EXISTS trg_store_staffing_server_time ON kompasos.store_staffing_requirements;
CREATE TRIGGER trg_store_staffing_server_time
    BEFORE INSERT OR UPDATE ON kompasos.store_staffing_requirements
    FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_store_staffing_updated_at();
