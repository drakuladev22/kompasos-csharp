-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — HƏRƏKƏTSİZLİK HƏDDİ 30 → 15 DƏQİQƏ
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  Sahibin qərarı: proqram və ya kompüter 15 dəqiqə hərəkətsiz qalanda sessiya
--  bağlanmalı və giriş ekranı açılmalıdır. Əvvəlki dəyər 30 dəqiqə idi.
--
--  Dəyər ÜÇ yerdə yaşayır və üçü də eyni olmalıdır:
--    1. `RootControlParameter` kataloqu       → Root panelində görünən defolt
--    2. `DefaultLimits`                       → DB oxunmayanda işləyən fallback
--    3. `system_limits` sətri                 → faktiki tətbiq olunan dəyər
--  Birinci ikisi kodda dəyişdirildi; bu fayl üçüncünü gətirir.
--  `RootCatalogMatchesWiredLimitsTests` ilk ikisinin ayrılmasını bağlayır.
--
--
--  NİYƏ 013 REDAKTƏ EDİLMİR
--  ─────────────────────────
--  `013-seed-root-catalog.sql` artıq tətbiq olunub və `schema_migrations`
--  cədvəlində ÇEKSUMU var. Faylı dəyişsək miqrasiya qoşucusu «fayl tətbiqdən
--  sonra dəyişdirilib» xəbərdarlığı verir və onu TƏKRAR İCRA ETMİR — yəni
--  dəyişiklik heç bir bazaya çatmaz. Ona görə yeni fayl.
--
--
--  MÜŞTƏRİNİN ÖZ SEÇİMİ QORUNUR — QISMƏN
--  ──────────────────────────────────────
--  Yeniləmə YALNIZ hələ də köhnə defoltda (30) qalmış sətirlərə toxunur. Root
--  paneldən başqa rəqəm (məs. 20) təyin edilmiş quraşdırma OLDUĞU KİMİ qalır:
--  şüurlu seçimi məhsul yeniləməsi ilə əzmək sükutlu davranış dəyişikliyidir.
--  Toxunulmamış quraşdırma isə «defolt nə deyirsə o» gözləyir — ona görə 30-lar
--  15-ə keçir.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

UPDATE kompasos.system_limits
   SET limit_value = '15'
 WHERE limit_key = 'ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES'
   AND limit_value = '30';

-- Yeni tenant-lar üçün seed funksiyası da eyni dəyəri verməlidir; əks halda bu gün
-- qurulan müştəri yenə 30 ilə başlayardı və fərq yalnız aylar sonra üzə çıxardı.
CREATE OR REPLACE FUNCTION kompasos.seed_idle_timeout_default(p_tenant_id uuid)
 RETURNS void
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    INSERT INTO kompasos.system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    VALUES (p_tenant_id, 'ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES', '15', 'INTEGER', '5', '480',
            'Admin paneli — hərəkətsizlik həddi (dəq)')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;
END;
$function$;

CREATE OR REPLACE FUNCTION kompasos.seed_idle_timeout_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    PERFORM kompasos.seed_idle_timeout_default(NEW.tenant_id);
    RETURN NEW;
END;
$function$;

--  `CREATE TRIGGER ... IF NOT EXISTS` PostgreSQL-də yoxdur — əvvəlcə DROP.
DROP TRIGGER IF EXISTS trg_seed_idle_timeout ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_idle_timeout
    AFTER INSERT ON kompasos.license_tenants
    FOR EACH ROW EXECUTE FUNCTION kompasos.seed_idle_timeout_for_new_tenant();

COMMIT;
