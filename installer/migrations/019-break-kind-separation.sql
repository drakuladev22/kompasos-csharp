-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — NAHAR/ÇAY FASİLƏSİ İLƏ ŞƏXSİ İCAZƏ AYRILIR (`leave_types.break_kind`)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ SINMIŞDI
--  ───────────
--  Canlı bazada `leave_types.break_kind` BÜTÜN sətirlərdə NULL idi — «Nahar Fasiləsi»
--  daxil olmaqla. Kod tərəfi növü məhz bu sütundan oxuyur
--  (`BreakKindExtensions.FromDbLabel`), NULL isə `BreakKind.None` deməkdir. Nəticədə:
--
--    • nahar/çay üçün GÜNDƏLİK SAY həddi (`LUNCH_BREAK_DAILY_COUNT`,
--      `TEA_BREAK_DAILY_COUNT`) heç vaxt tətbiq olunmurdu;
--    • növ-spesifik SOYUMA (`LUNCH_BREAK_COOLDOWN_MINUTES` 240 dəq,
--      `TEA_BREAK_COOLDOWN_MINUTES` 60 dəq) heç vaxt işləmirdi;
--    • bütün fasilələr «şəxsi icazə» sayılıb AYLIQ 4 SAATLIQ həddə
--      (`MONTHLY_LEAVE_MINUTES_LIMIT` = 240 dəq) yazılırdı.
--
--  İkinci nəticə ən ağırıdır: bir nahar 60 dəqiqədir, ayda ~22 iş günü var — yəni
--  yalnız naharlar ~1320 dəqiqə edir. 240 dəqiqəlik aylıq hədd ayın İKİNCİ günündə
--  dolurdu və işçi bundan sonra hər fasilədə «aylıq hədd aşıldı» xəbərdarlığı alırdı.
--
--  İKİ AYRI MƏNTİQ (sahibin qeydi, 2026-09-21)
--  ────────────────────────────────────────────
--    • Aylıq 4 saat  → ŞƏXSİ İCAZƏ (işdən şəxsi səbəblə çıxmaq). `break_kind IS NULL`.
--    • Günlük nahar/çay → AYRI rejim: öz müddəti, öz gündəlik sayı, öz soyuması.
--      Aylıq şəxsi icazə hesabına YAZILMIR.
--
--  Bu fayl birinci hissəni (məlumat) düzəldir; ikinci hissə — aylıq cəmi sorğusundan
--  fasilələrin çıxarılması — koddadır (`SupabaseLeaveQuotaReader.SelectMonthlyUsedSql`).
--
--  UYĞUNLAŞDIRMA ADA GÖRƏDİR, ÇÜNKİ BAŞQA AÇAR YOXDUR
--  ───────────────────────────────────────────────────
--  `leave_types` cədvəlində `code` sütunu YOXDUR (yoxlanıldı: id, tenant_id, name_az,
--  default_duration_minutes, is_active, created_by, created_at, break_kind). Ona görə
--  uyğunlaşdırma adın normallaşdırılmış formasına görə aparılır. Yalnız HƏLƏ NULL olan
--  sətirlər yenilənir: operatorun əl ilə təyin etdiyi dəyər üstündən yazılmır.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- Nahar: adında «nahar» və ya «lunch» keçən növlər.
UPDATE kompasos.leave_types
   SET break_kind = 'LUNCH'
 WHERE break_kind IS NULL
   AND (lower(name_az) LIKE '%nahar%' OR lower(name_az) LIKE '%lunch%');

-- Qısa fasilə: çay, siqaret, «qısa». Enum-da qısa fasilənin yeganə növü `TEA`-dır
-- (bax `BreakKind`), ona görə siqaret fasiləsi də ora düşür — hər ikisi eyni rejimlə
-- idarə olunur: qısa müddət, günlük say, qısa soyuma.
UPDATE kompasos.leave_types
   SET break_kind = 'TEA'
 WHERE break_kind IS NULL
   AND (lower(name_az) LIKE '%çay%' OR lower(name_az) LIKE '%cay%'
     OR lower(name_az) LIKE '%tea%'
     OR lower(name_az) LIKE '%siqaret%' OR lower(name_az) LIKE '%tütün%'
     OR lower(name_az) LIKE '%qısa%');

-- «Şəxsi İş» və qalanları QƏSDƏN NULL saxlanılır: onlar şəxsi icazədir və aylıq
-- 4 saatlıq həddə məhz onlar yazılmalıdır.

-- ─────────────────────────────────────────────────────────────────────────
--  YENİ TENANT ÜÇÜN: seed funksiyası artıq növü təyin edir.
--
--  `016` bu üç növü `break_kind` VERMƏDƏN yaradırdı — yəni hər yeni müştəri eyni
--  qüsurla başlayırdı. Funksiya burada YENİDƏN yazılır (016 çeksumludur).
-- ─────────────────────────────────────────────────────────────────────────
CREATE OR REPLACE FUNCTION kompasos.seed_break_kinds(p_tenant_id uuid)
 RETURNS void
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    UPDATE kompasos.leave_types
       SET break_kind = 'LUNCH'
     WHERE tenant_id = p_tenant_id
       AND break_kind IS NULL
       AND (lower(name_az) LIKE '%nahar%' OR lower(name_az) LIKE '%lunch%');

    UPDATE kompasos.leave_types
       SET break_kind = 'TEA'
     WHERE tenant_id = p_tenant_id
       AND break_kind IS NULL
       AND (lower(name_az) LIKE '%çay%' OR lower(name_az) LIKE '%cay%'
         OR lower(name_az) LIKE '%tea%'
         OR lower(name_az) LIKE '%siqaret%' OR lower(name_az) LIKE '%tütün%'
         OR lower(name_az) LIKE '%qısa%');
END;
$function$;

CREATE OR REPLACE FUNCTION kompasos.seed_break_kinds_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    PERFORM kompasos.seed_break_kinds(NEW.tenant_id);
    RETURN NEW;
END;
$function$;

--  `CREATE TRIGGER ... IF NOT EXISTS` PostgreSQL-də yoxdur — əvvəlcə DROP.
--  Trigger `AFTER INSERT`-dir və `016`-nın seed trigger-indən SONRA işləməlidir ki,
--  yeniləyəcəyi sətirlər artıq mövcud olsun. PostgreSQL eyni hadisənin trigger-lərini
--  AD sırası ilə işlədir: `trg_seed_operational_catalogs` < `trg_seed_break_kinds_z`.
DROP TRIGGER IF EXISTS trg_seed_break_kinds_z ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_break_kinds_z
    AFTER INSERT ON kompasos.license_tenants
    FOR EACH ROW EXECUTE FUNCTION kompasos.seed_break_kinds_for_new_tenant();

COMMIT;
