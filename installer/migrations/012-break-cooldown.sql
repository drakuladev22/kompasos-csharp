-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — FASİLƏLƏR ARASI SOYUMA (ÜMUMİ + HƏR FASİLƏ NÖVÜ ÜÇÜN AYRI)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  İcazə axınında iki hədd var idi — gündəlik fasilə sayı (LUNCH_BREAK_DAILY_COUNT /
--  TEA_BREAK_DAILY_COUNT) və aylıq dəqiqə həddi (MONTHLY_LEAVE_MINUTES_LIMIT) — və hər
--  ikisi SPEC-ə görə (10843 / 10908 / 11530) YALNIZ XƏBƏRDARLIQ edir, heç nəyi bloklamır.
--  Nəticədə işçi qayıdan kimi «İcazə istəyirəm» düyməsini yenidən basa bilirdi: gün
--  ərzində 20 dəfə 3 dəqiqəlik çıxış heç bir həddə DƏYMİRDİ, çünki nə say bloklayırdı,
--  nə də iki çıxış arasında minimum ara vardı.
--
--
--  NİYƏ SOYUMA BLOKLAYIR, SAY VƏ AYLIQ HƏDD YOX
--  ────────────────────────────────────────
--  Say və aylıq dəqiqə keçmişə baxan MÜHASİBAT hədləridir: aşılması iş gününü
--  dayandırmamalıdır, çünki işçi onsuz da fiziki olaraq çıxıb. Soyuma isə DAVRANIŞ
--  qapısıdır — onun yeganə işi növbəti çıxışı gecikdirməkdir. Xəbərdarlığa çevrilsəydi
--  parametr tamamilə mənasız olardı.
--
--
--  ÜÇ HƏDD: ÜMUMİ + HƏR FASİLƏ NÖVÜ ÜÇÜN AYRI
--  ───────────────────────────────────────────
--    BREAK_COOLDOWN_MINUTES        10 dəq — BÜTÜN icazələr arasında (döşəmə qayda)
--    LUNCH_BREAK_COOLDOWN_MINUTES  240 dəq — yalnız iki NAHAR arasında
--    TEA_BREAK_COOLDOWN_MINUTES    60 dəq — yalnız iki ÇAY fasiləsi arasında
--
--  Növ qaydası ÖZ növünə baxır: nahar istəyən işçi çayın soyumasına düşmür və əksinə.
--
--  Ümumi qayda niyə QALIR: soyuma yalnız növ üzrə sayılsaydı, «nahar → çay → nahar →
--  çay» növbələşməsi qapını TAMAMİLƏ yan keçərdi, çünki hər dəfə başqa növün sayğacına
--  baxılardı. Gündəlik say bu boşluğu bağlamır — o, SPEC-ə görə yalnız xəbərdarlıq edir.
--
--  İki qayda eyni anda aktivdirsə UZUN olan tətbiq olunur; ekran hansı qaydanın
--  bloklandığını adı ilə göstərir.
--
--  Hər üçü üçün 0 = həmin qapı söndürülü (eyni qayda gündəlik sayda da var).
--
--
--  SOYUMA HANSI ANDAN SAYILIR
--  ───────────────────────────
--  İşçinin sonuncu QAYIDIŞINDAN: COALESCE(actual_return_time, return_claimed_time).
--  Başlanğıcdan saysaydıq, uzun nahardan qayıdan işçi dərhal yenidən çıxa bilərdi —
--  soyuma fasilənin ÖZ içində «keçmiş» olardı. Təsdiqlənməmiş qayıdış da sayılır, əks
--  halda kamera operatoru təsdiqi gecikdirəndə işçi əbədi soyumada qalardı.
--
--
--  BU FAYL TƏTBİQ OLUNMASA NƏ OLUR
--  ────────────────────────────────
--  Davranış DƏYİŞMİR və heç nə sınmır: `ISystemLimits` sətri tapmayanda
--  `DefaultLimits`-ə düşür və hər üç dəyər onsuz da orada var (10 / 240 / 60).
--  Bu fayl sətirləri bazada GÖRÜNƏN edir (min/max/izah ilə) və yeni tenant seed-inə
--  də əlavə edir — yəni parametri Root panelindən dəyişmək kalıcı olur.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ───────────────────────────────────────────────────────────────────────────
--  1) MÖVCUD TENANT-LAR
-- ───────────────────────────────────────────────────────────────────────────
--  Mənbə `license_tenants`-dır — yeni tenant seed trigger-i (`trg_seed_break_parameters`)
--  məhz həmin cədvələ bağlıdır, yəni «tenant siyahısı» anlayışının yeganə mənbəyi odur.
--  `system_limits`-in özündən DISTINCT çəksəydik, heç bir parametri olmayan tenant
--  sükutla kənarda qalardı.
--
--  `ON CONFLICT DO NOTHING`: operator faylı iki dəfə işlədəndə və ya Root artıq dəyəri
--  dəyişəndə HAZIRKI dəyər saxlanılır — təkrar icra sahibkarın seçimini geri qaytarmır.
INSERT INTO kompasos.system_limits
    (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
SELECT t.tenant_id, v.limit_key, v.limit_value, 'INTEGER', v.min_value, v.max_value, v.description_az
  FROM kompasos.license_tenants t
 CROSS JOIN (VALUES
        ('BREAK_COOLDOWN_MINUTES', '10', '0', '480',
         'Soyuma — bütün icazələr arasında minimum ara (dəq). BLOKLAYIR. 0 = söndürülü'),
        ('LUNCH_BREAK_COOLDOWN_MINUTES', '240', '0', '1440',
         'Soyuma — iki nahar arasında (dəq). Yalnız NAHAR-a tətbiq olunur. 0 = söndürülü'),
        ('TEA_BREAK_COOLDOWN_MINUTES', '60', '0', '1440',
         'Soyuma — iki çay fasiləsi arasında (dəq). Yalnız ÇAY-a tətbiq olunur. 0 = söndürülü')
 ) AS v(limit_key, limit_value, min_value, max_value, description_az)
ON CONFLICT (tenant_id, limit_key) DO NOTHING;

-- ───────────────────────────────────────────────────────────────────────────
--  2) YENİ TENANT SEED-İ
-- ───────────────────────────────────────────────────────────────────────────
--  Trigger funksiyası bütövlükdə yenidən yazılır (CREATE OR REPLACE) — mövcud dörd
--  sətir OLDUĞU KİMİ saxlanılır, üç soyuma sətri ƏLAVƏ olunur. Funksiyanı hissə-hissə
--  dəyişmək mümkün deyil, ona görə 00-base-schema.sql-dəki gövdə bura köçürülüb;
--  həmin faylı dəyişmirik, çünki o, YALNIZ boş bazada işləyir.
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
         'Çay fasiləsi gündə neçə dəfə — aşılma bloklamır, xəbərdarlıq edir'),
        (NEW.tenant_id, 'BREAK_COOLDOWN_MINUTES', '10', 'INTEGER', '0', '480',
         'Soyuma — bütün icazələr arasında minimum ara (dəq). BLOKLAYIR. 0 = söndürülü'),
        (NEW.tenant_id, 'LUNCH_BREAK_COOLDOWN_MINUTES', '240', 'INTEGER', '0', '1440',
         'Soyuma — iki nahar arasında (dəq). Yalnız NAHAR-a tətbiq olunur. 0 = söndürülü'),
        (NEW.tenant_id, 'TEA_BREAK_COOLDOWN_MINUTES', '60', 'INTEGER', '0', '1440',
         'Soyuma — iki çay fasiləsi arasında (dəq). Yalnız ÇAY-a tətbiq olunur. 0 = söndürülü')
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;

    INSERT INTO leave_types (tenant_id, name_az, default_duration_minutes, break_kind)
    VALUES
        (NEW.tenant_id, 'Nahar Fasiləsi', 60, 'LUNCH'),
        (NEW.tenant_id, 'Çay Fasiləsi',   15, 'TEA')
    ON CONFLICT (tenant_id, name_az) DO NOTHING;

    RETURN NEW;
END;
$function$;

-- ───────────────────────────────────────────────────────────────────────────
--  3) SORĞU DƏSTƏYİ
-- ───────────────────────────────────────────────────────────────────────────
--  Soyuma yoxlaması hər icazə açılışında «bu işçinin sonuncu qayıdışları nə vaxt idi»
--  sualını verir: MAX(COALESCE(actual_return_time, return_claimed_time)) — ümumi və
--  `FILTER (WHERE lt.break_kind = …)` ilə növ üzrə. Mövcud indekslər sorğunu
--  (tenant_id, employee_id) üzrə süzür, lakin sonra sətirləri sıralamalı olur. Bu qismi
--  indeks yalnız BAĞLANMIŞ sətirləri saxlayır — açıq icazələr bu sualın mövzusu deyil.
--  Növ ayrımı `leave_types`-a LEFT JOIN ilə gəlir, ona görə `leave_type_id` də indeksdədir.
CREATE INDEX IF NOT EXISTS ix_leave_requests_last_return
    ON kompasos.leave_requests (tenant_id, employee_id, leave_type_id,
        (COALESCE(actual_return_time, return_claimed_time)) DESC)
    WHERE COALESCE(actual_return_time, return_claimed_time) IS NOT NULL;

COMMIT;
