-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ════════════════════════════════════════════════════════════════════════════
-- 023 — VƏZİFƏ REDAKTƏSİ SÜKUTLA ATILMIR
-- ════════════════════════════════════════════════════════════════════════════
--
-- NƏ SINMIŞDI. `kompasos.positions` üzərindəki `trg_position_template_protection`
-- triggeri `BEFORE DELETE OR UPDATE`-dir və funksiyası HƏR halda `RETURN OLD`
-- edirdi. PL/pgSQL-də BEFORE UPDATE triggerinin qaytardığı sətir YAZILAN sətirdir:
-- `OLD` qaytarmaq «dəyişikliyi at, köhnəni saxla» deməkdir. Yəni cədvələ edilən
-- HƏR UPDATE sükutla ləğv olunurdu.
--
-- SÜKUTLA — çünki Postgres yenə «1 sətir» qaytarır. Tətbiq uğur görür, ekran
-- «yadda saxlanıldı» yazır, baza isə dəyişmir. Səhvin ən pis forması budur:
-- xəta yoxdur, ona görə heç kim axtarmır.
--
-- NECƏ TAPILDI (2026-09-21). Başqa bir qüsurun — korlanmış rol adlarının —
-- ardınca gedilirdi. `020-fix-position-text-encoding.sql` reyestrdə TƏTBİQ OLUNMUŞ
-- görünürdü, faylın SQL mətni təmiz UTF-8 idi, lakin bazadakı ad dəyişməmişdi.
-- Ölçü: təmiz C# sətri parametrli `UPDATE` ilə göndərildi → «1 sətir» qayıtdı,
-- dəyər isə eyni qaldı (21 simvol). Çatdırılma deyil, YAZMA bloklanırdı.
--
-- NƏ QƏDƏR GENİŞDİR. Bu trigger `positions`-ın yeganə yazma yoludur, yəni
-- «Rol İdarəetməsi» ekranının redaktə düyməsi bütün rollarda ölü idi: ad,
-- təsvir, aktivlik — heç biri yazılmırdı. Eyni naxış (BEFORE UPDATE + yalnız
-- `RETURN OLD`) bütün sxemdə yoxlandı; başqa cədvəldə YOXDUR.
--
-- QORUYUCU İTMİR. Triggerin əsl işi — kirayəçi sessiyasının QLOBAL şablon sətrinə
-- toxunmasının qarşısını almaq — olduğu kimi qalır. Dəyişən yalnız İCAZƏ VERİLƏN
-- halın nəticəsidir: `UPDATE` üçün `NEW`, `DELETE` üçün `OLD`. (DELETE-də `OLD`
-- qaytarmaq «silməyə davam et» deməkdir — orada davranış onsuz da düzgün idi,
-- səhv yalnız UPDATE yolunda idi.)
-- ════════════════════════════════════════════════════════════════════════════

CREATE OR REPLACE FUNCTION kompasos.enforce_position_template_protection()
RETURNS trigger
LANGUAGE plpgsql
SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    -- İ5 QORUYUCUSU (dəyişmədi): kirayəçi sessiyası qlobal şablona toxuna bilməz.
    -- Bu, RLS yazı siyasətinin İKİNCİ qatıdır; birincisi siyasətin özüdür.
    IF current_tenant_id() IS NOT NULL AND OLD.tenant_id IS NULL THEN
        RAISE EXCEPTION
            'İ5 QORUYUCUSU: qlobal şablon mövqe (id=%) kirayəçi sessiyasından '
            'dəyişdirilə/silinə bilməz', OLD.id;
    END IF;

    -- BEFORE DELETE: `OLD` qaytarmaq «silmə davam etsin» deməkdir.
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;

    -- BEFORE UPDATE: YAZILACAQ sətir budur. Əvvəlki `RETURN OLD` məhz burada
    -- dəyişikliyi sükutla udurdu.
    RETURN NEW;
END;
$function$;

-- ════════════════════════════════════════════════════════════════════════════
-- 020-nin İŞİ YENİDƏN GÖRÜLÜR
--
-- `020-fix-position-text-encoding.sql` reyestrdə «tətbiq olunub» kimi qeydlidir və
-- bir daha işə düşməyəcək, lakin təsiri trigger tərəfindən udulduğu üçün mətn hələ
-- korlanmış qalır. Düzəliş ona görə BURADA təkrarlanır — tətbiq olunmuş faylı
-- redaktə etmək olmaz (checksum reyestri onu qəbul etməz və tarix yalan olardı).
-- ════════════════════════════════════════════════════════════════════════════

WITH correct_text(code, name_az, description) AS (
    VALUES
        ('ROOT',               'Root',
         'Sistem sahibi — Permission Registry və sistem limitləri yalnız bu roldadır'),
        ('CEO',                'CEO',
         'Şirkət rəhbəri — rol yaratma və biznes konfiqurasiyası'),
        ('ADMIN',              'Admin',
         'CEO-dan bir pillə aşağı — gündəlik icazə idarəetməsi (həvalə edilmiş)'),
        ('HR_ADMIN',           'HR_Admin',
         'İşçi/növbə/cərimə/etiraz idarəetməsi'),
        ('KAMERA_NEZARETCISI', 'Kamera Nəzarətçisi',
         'iVMS-də görüntünü yoxlayıb təsdiq/vaxt düzəlişi/cərimə verir'),
        ('MAGAZA_MENECERI',    'Mağaza Meneceri',
         'Gündəlik Tabel + öz filialının tapşırıqları (növbə PLANLAMASI YOX)'),
        ('SATICI',             'Satıcı',
         'İşçi — Kiosk PIN handshake və İşçi Ana Ekranı')
)
UPDATE kompasos.positions p
   SET name_az     = c.name_az,
       description = c.description,
       updated_at  = now()
  FROM correct_text c
 WHERE p.code = c.code
   AND p.is_system = true
   AND (p.name_az IS DISTINCT FROM c.name_az
        OR p.description IS DISTINCT FROM c.description);
