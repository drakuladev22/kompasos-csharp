-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
--
-- This guard is exactly what was missing when the positions rows were first written:
-- the text below is the repair for that omission, so the guard is doubly required here.
SET client_encoding = 'UTF8';

-- ════════════════════════════════════════════════════════════════════════════
-- 020 — VƏZİFƏ ADLARININ KORLANMIŞ MƏTNİNİ BƏRPA EDİR
-- ════════════════════════════════════════════════════════════════════════════
--
-- NƏ SINMIŞDI (QA rol gəzintisində ekranda görüldü, 2026-09-21).
-- «Növbə Matrisi» ekranında işçinin vəzifəsi «Kamera NÉ™zarÉ™tÃ§isi» kimi
-- görünürdü. Bazada ölçüldü: `kompasos.positions` cədvəlində 21 təsvirin
-- 21-i və 21 addan 9-u korlanmışdır.
--
-- KORLANMANIN NÖVÜ: iki-qat kodlaşma. `ə` (U+0259) UTF-8-də `C9 99` baytlarıdır;
-- həmin baytlar CP1252 kimi oxunub yenidən UTF-8-ə yazılanda «É™» alınır. Eyni
-- şəkildə `ğ` → «ÄŸ», `ı` → «Ä±», `ç` → «Ã§».
--
-- NİYƏ `00-base-schema.sql` BUNU DÜZƏLTMİR: oradakı INSERT-lər
-- `ON CONFLICT (code) WHERE tenant_id IS NULL DO NOTHING` ilə yazılıb. Sətirlər
-- ARTIQ mövcud olduğu üçün (Python dövründən qalma, səhv client_encoding ilə
-- yazılmış) düzgün mətn heç vaxt tətbiq olunmadı — konflikt sükutla atlandı.
-- Tenant nüsxələri isə `seed_tenant_defaults()` ilə həmin şablondan KOPYALANIR,
-- ona görə korlanma hər yeni şirkətə də keçirdi.
--
-- ƏHATƏ: yalnız SİSTEM vəzifələri (`is_system = true`). Müştərinin öz yaratdığı
-- rol adlarına TOXUNULMUR — onlar bizim bilmədiyimiz mətndir və üzərinə yazmaq
-- məlumat itkisi olardı.
--
-- İDEMPOTENT: dəyər onsuz da düzgündürsə UPDATE heç nə dəyişmir (WHERE bəndi
-- fərqi yoxlayır), ona görə təkrar tətbiq təhlükəsizdir.
-- ════════════════════════════════════════════════════════════════════════════

BEGIN;

-- Düzgün mətn `00-base-schema.sql`-dəki seed sətirlərindən götürülüb (5739–5745).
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
   -- Yalnız FƏRQLİ olanlar — idempotentlik və lüzumsuz `updated_at` toxunuşunun
   -- qarşısını alır (audit/telemetriya sətirləri onu dəyişiklik kimi oxuyur).
   AND (p.name_az IS DISTINCT FROM c.name_az
        OR p.description IS DISTINCT FROM c.description);

COMMIT;
