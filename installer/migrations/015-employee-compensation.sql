-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — İŞÇİ MAAŞI (employee_compensation)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  «Toplu Əməliyyatlar» ekranında «İcra et» düyməsi «Əməliyyat alınmadı, loga
--  baxın» verirdi. Jurnalda səbəb tam aydın idi:
--
--    System.NotSupportedException: Toplu maaş dəyişikliyi icra oluna bilmədi:
--    verilənlər bazasında maaş/kompensasiya cədvəli yoxdur (sxem miqrasiyası
--    tələb olunur). Köçürmə və rol dəyişikliyi toplu əməliyyatları işləyir.
--      at UnavailableEmployeeCompensationStore.UpdateMonthlyAsync(...)
--
--  Yoxlandı: canlı sxemdə maaşla bağlı CƏDVƏL DƏ, SÜTUN DA yoxdur. Kod isə
--  `IEmployeeCompensationStore` portunu tələb edir və DI-da yalnız fail-loud
--  stub qeydiyyatdadır. Bu fayl həmin boşluğu bağlayır.
--
--
--  NİYƏ AYRICA CƏDVƏL, `employees`-ə SÜTUN DEYİL
--  ──────────────────────────────────────────────
--  İki səbəb:
--
--    1) `SupabaseEmployeeRepository` sabit sütun siyahısı ilə oxuyur və mapper
--       ORDİNALLA işləyir. `employees`-ə sütun əlavə etmək həmin mapper-i səhv
--       sahəyə sürüşdürə bilər — və bu, HEÇ BİR xəta vermədən yanlış data verər.
--       Eyni mülahizə `011-store-staffing.sql`-də də yazılıb.
--
--    2) Maaş HƏSSAS məlumatdır. Ayrıca cədvəl ona ayrıca qrant/RLS vermək imkanı
--       verir: işçi siyahısını oxuyan hər sorğu maaşı da gətirməməlidir.
--
--
--  MƏBLƏĞ NİYƏ `numeric`, `float` DEYİL
--  ─────────────────────────────────────
--  Pul ikilik sürüşən nöqtədə saxlanmır — 0.1 + 0.2 kimi xətalar maaş
--  hesablamasında birbaşa pul fərqidir. `numeric(12,2)` 10 milyarda qədər
--  məbləği qəpik dəqiqliyi ilə saxlayır.
--
--
--  TARİXÇƏ BURADA YOXDUR — QƏSDƏN
--  ───────────────────────────────
--  Cədvəl işçinin CARİ maaşını saxlayır. «Kim nə vaxt dəyişdi» sualı
--  `audit_logs`-dadır: `BulkOperationsUseCase` hər dəyişikliyi oraya yazır və
--  audit yazısı uğursuz olarsa əməliyyat geri qaytarılır (CLAUDE.md §5).
--  Burada ikinci tarixçə qursaydıq, iki mənbə bir-birindən sürüşərdi.
--  `changed_by`/`changed_at` yalnız «sonuncu toxunuş» üçündür.
--
--
--  BU FAYL TƏTBİQ OLUNMASA NƏ OLUR
--  ────────────────────────────────
--  Davranış İNDİKİ kimi qalır: toplu maaş dəyişikliyi açıq səbəblə rədd edilir
--  (indi həmin səbəb ekranda da görünür), köçürmə və rol dəyişikliyi isə işləyir.
--  Sükutlu data itkisi YOXDUR.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

CREATE TABLE IF NOT EXISTS kompasos.employee_compensation (
    tenant_id       uuid NOT NULL,
    employee_id     uuid NOT NULL,
    monthly_amount  numeric(12,2) NOT NULL,
    -- Valyuta kodu sətirdir, enum deyil: yeni valyuta əlavə etmək sxem
    -- dəyişikliyi tələb etməməlidir (Root paneli onsuz da kodu idarə edir).
    currency        text NOT NULL DEFAULT 'AZN',
    changed_at      timestamp with time zone NOT NULL DEFAULT now(),
    changed_by      uuid,

    CONSTRAINT pk_employee_compensation PRIMARY KEY (tenant_id, employee_id),

    -- Mənfi maaş mənasızdır. Yuxarı hədd «səhvən sıfır artıq yazıldı» halını
    -- tutur — 1 milyon AZN aylıq maaş real deyil və belə sətir sükutla
    -- keçsəydi, hesabatlar tamamilə yararsız olardı.
    CONSTRAINT chk_employee_compensation_amount
        CHECK (monthly_amount >= 0 AND monthly_amount <= 1000000),

    CONSTRAINT chk_employee_compensation_currency
        CHECK (char_length(currency) BETWEEN 3 AND 8),

    CONSTRAINT fk_employee_compensation_employee
        FOREIGN KEY (employee_id) REFERENCES kompasos.employees (id) ON DELETE CASCADE
);

ALTER TABLE kompasos.employee_compensation ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON kompasos.employee_compensation;
CREATE POLICY tenant_isolation ON kompasos.employee_compensation FOR ALL TO public
    USING (public.current_is_master() OR tenant_id = kompasos.current_tenant_id())
    WITH CHECK (public.current_is_master() OR tenant_id = kompasos.current_tenant_id());

GRANT SELECT, INSERT, UPDATE, DELETE
    ON TABLE kompasos.employee_compensation TO kompasos_app;

-- Server vaxtı (TIME-1): `changed_at` klientdən qəbul edilmir.
CREATE OR REPLACE FUNCTION kompasos.enforce_compensation_changed_at()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    NEW.changed_at := now();
    RETURN NEW;
END;
$function$;

DROP TRIGGER IF EXISTS trg_compensation_changed_at ON kompasos.employee_compensation;
CREATE TRIGGER trg_compensation_changed_at
    BEFORE INSERT OR UPDATE ON kompasos.employee_compensation
    FOR EACH ROW EXECUTE FUNCTION kompasos.enforce_compensation_changed_at();

COMMIT;
