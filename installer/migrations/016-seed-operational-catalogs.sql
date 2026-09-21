-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — ƏMƏLİYYAT KATALOQLARININ SEED-i (iş rejimləri + tenant defoltları)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ SINMIŞDI
--  ───────────
--  «Növbə matrisi işləmir. Sadəcə adamı görə bilirəm, nə işdə olduğunu, nə də
--  istirahət günü olduğunu təyin edə bilmirəm.»
--
--  Ekran, ViewModel və use-case TAM idi: `AssignWorkDayAsync`, `AssignOffDayAsync`,
--  `ClearDayAsync` — hamısı yazılmış və XAML-də düymələrə bağlanmışdı. Qüsur
--  DATADAYDI. Canlı bazada (tenant konteksti qurulmuş halda) ölçüldü:
--
--      work_modes  = 0       ← «İş rejimi» açılan siyahısı BOŞ
--      leave_types = 0
--      fine_types  = 0
--      positions (tenant-a aid) = 0   (yalnız 7 SİSTEM rolu, tenant_id IS NULL)
--
--  «İŞ GÜNÜ» düyməsi `SelectedWorkMode is null` olanda
--  «Əvvəlcə iş rejimi seçin» atır — seçiləcək rejim OLMADIĞI üçün bu, həmişə
--  baş verirdi. Yəni iş günü təyinatı bu quraşdırmada HEÇ VAXT mümkün deyildi.
--
--
--  NİYƏ KATALOQLAR BOŞ QALMIŞDI
--  ─────────────────────────────
--  `kompasos.seed_tenant_defaults(uuid)` mövcuddur və məhz bunun üçün yazılıb
--  (tenant rollarının kopyalanması + `leave_types` + defolt limitlər). LAKİN onu
--  ÇAĞIRAN heç kim yoxdur:
--
--    • `license_tenants` üzərində 44 seed trigger-i var — hamısı `system_limits`
--      və `tenant_branding` yazır; `seed_tenant_defaults` onların HEÇ BİRİNDƏ yoxdur
--      (`pg_trigger` ilə yoxlandı).
--    • `src/` ağacında da sıfır çağırış var (`grep`).
--
--  Yəni funksiya yazılıb, sonra qoşulmaq unudulub. Nəticə sükutlu idi: ekranlar
--  boş siyahı göstərir, heç bir xəta çıxmır.
--
--  `work_modes` isə `seed_tenant_defaults`-da ÜMUMİYYƏTLƏ yoxdur — o cədvəl sonra
--  əlavə olunub və seed-ə heç vaxt daxil edilməyib.
--
--
--  BU FAYL NƏ EDİR
--  ────────────────
--    1) `seed_operational_catalogs(tenant)` — `seed_tenant_defaults`-i çağırır və
--       üstünə `work_modes` sətirlərini əlavə edir.
--    2) MÖVCUD tenant-lar üçün geriyə doldurur.
--    3) YENİ tenant üçün trigger qoşur — eyni boşluq bir daha yaranmasın.
--
--
--  NİYƏ `fine_types` SEED EDİLMİR
--  ───────────────────────────────
--  O cədvəlin `standard_amount` sütunu PULDUR (AZN). Cərimə məbləğini uydurmaq
--  biznes qərarı verməkdir və səhv rəqəm sükutla işçilərə tətbiq olunardı.
--  Cərimə növləri «Kataloq İdarəetməsi» ekranından müştəri tərəfindən yaradılır.
--  `work_modes` fərqlidir: saatlar pul deyil, operativ şablondur və onsuz növbə
--  matrisi ÜMUMİYYƏTLƏ işləmir.
--
--
--  NİYƏ BU SAATLAR
--  ────────────────
--  Pərakəndə mağaza üçün ən çox rast gəlinən dörd şablon. Bunlar SABİT QAYDA
--  DEYİL — `work_modes` müştərinin redaktə etdiyi kataloqdur (`can_manage_work_modes`),
--  yəni bu sətirlər yalnız BAŞLANĞIC nöqtəsidir: adı, saatı dəyişilə, sətir
--  deaktiv edilə bilər. Məqsəd «düzgün cədvəl vermək» deyil, ekranı işlək
--  vəziyyətdə təhvil verməkdir.
--
--
--  TƏKRAR İCRA TƏHLÜKƏSİZDİR
--  ──────────────────────────
--  Hər INSERT `ON CONFLICT DO NOTHING`-dir və unikal açar (tenant_id, name)
--  mövcuddur. Müştərinin redaktə etdiyi sətir ÜZƏRİNƏ YAZILMIR.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ───────────────────────────────────────────────────────────────────────────
--  1) FUNKSİYA
-- ───────────────────────────────────────────────────────────────────────────
CREATE OR REPLACE FUNCTION kompasos.seed_operational_catalogs(p_tenant_id uuid)
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_inserted integer;
BEGIN
    IF p_tenant_id IS NULL THEN
        RETURN 0;
    END IF;

    -- Mövcud (lakin heç vaxt çağırılmamış) seed: tenant rolları + `leave_types`
    -- + baza limitləri. Onu burada təkrar yazmırıq — iki nüsxə zamanla sürüşərdi.
    PERFORM kompasos.seed_tenant_defaults(p_tenant_id);

    -- `is_overnight` gecəyə keçidi bildirir: bitmə saatı başlanğıcdan KİÇİKDİRSƏ
    -- növbə ertəsi günə keçir. «Axşam» 16:00→00:00 belədir; «Gecə» 00:00→08:00
    -- isə eyni gün içindədir və overnight DEYİL.
    INSERT INTO kompasos.work_modes (tenant_id, name, start_time, end_time, is_overnight)
    VALUES
        (p_tenant_id, 'Səhər növbəsi',   TIME '08:00', TIME '16:00', FALSE),
        (p_tenant_id, 'Günorta növbəsi', TIME '12:00', TIME '20:00', FALSE),
        (p_tenant_id, 'Axşam növbəsi',   TIME '16:00', TIME '00:00', TRUE),
        (p_tenant_id, 'Tam gün',         TIME '09:00', TIME '18:00', FALSE)
    ON CONFLICT (tenant_id, name) DO NOTHING;

    GET DIAGNOSTICS v_inserted = ROW_COUNT;
    RETURN v_inserted;
END;
$function$;

COMMENT ON FUNCTION kompasos.seed_operational_catalogs(uuid) IS
    'Tenant-in emeliyyat kataloqlarini (rollar, leave_types, work_modes) qurur. '
    'Idempotentdir: musterinin redakte etdiyi setirlere toxunmur.';

-- ───────────────────────────────────────────────────────────────────────────
--  2) MÖVCUD TENANT-LAR
-- ───────────────────────────────────────────────────────────────────────────
--  Mənbə `license_tenants`-dır: `work_modes.tenant_id` FK ilə məhz ona bağlıdır
--  (`work_modes_tenant_id_fkey`), yəni orada olmayan tenant üçün sətir onsuz da
--  yazıla bilməzdi. `employees`-dən DISTINCT çəkmək eyni nəticəni verərdi, çünki
--  o cədvəlin FK-si də eyni yerə gedir — sadə olanı seçirik.
SELECT kompasos.seed_operational_catalogs(t.tenant_id)
  FROM kompasos.license_tenants t;

-- ───────────────────────────────────────────────────────────────────────────
--  3) YENİ TENANT-LAR
-- ───────────────────────────────────────────────────────────────────────────
CREATE OR REPLACE FUNCTION kompasos.seed_operational_catalogs_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    PERFORM kompasos.seed_operational_catalogs(NEW.tenant_id);
    RETURN NEW;
END;
$function$;

--  `CREATE TRIGGER ... IF NOT EXISTS` PostgreSQL-də yoxdur, ona görə əvvəlcə DROP.
--  Faylın təkrar icrası bu səbəbdən təhlükəsizdir.
DROP TRIGGER IF EXISTS trg_seed_operational_catalogs ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_operational_catalogs
    AFTER INSERT ON kompasos.license_tenants
    FOR EACH ROW EXECUTE FUNCTION kompasos.seed_operational_catalogs_for_new_tenant();

COMMIT;
