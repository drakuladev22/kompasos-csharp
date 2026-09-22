-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — SATICI VƏ MAĞAZA MENECERİ TEXNİKİ DƏSTƏYƏ YAZA BİLİR
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  Real iş günü ssenarisi (2026-09-22) ölçdü: satıcı texniki dəstəyə mesaj
--  göndərəndə `SupportChatUseCase.SendAsync` `Denied` qaytarır, çünki
--  `can_contact_support` defolt rolları yalnız Root/CEO/Admin/HR idi.
--
--  Bu, kanalın öz tərifi ilə ziddiyyətdədir: `SupportChannel.Technical`
--  «İşçi → hazırlayıcı» kimi sənədləşib. Praktikada nasazlığı GÖRƏN yeganə
--  adam kiosk terminalında dayanan satıcıdır — onu bildirə bilməsə, mesaj
--  rəhbərlikdən keçməli olur və hadisə anı itir.
--
--  Qonşu `can_use_branch_chat` eyni mülahizə ilə onsuz da mağaza pilləsini
--  daşıyır və kodda bunun səbəbi şərhdə yazılıb.
--
--  TƏHLÜKƏSİZLİK
--  ─────────────
--  Bu flag anti-fraud DEYİL (`is_anti_fraud = false`), kamera-only DEYİL və
--  hardlock daşımır (`hardlock_level = 0`). Yəni vəzifə ayrılığı zəmanətlərinə
--  (CLAUDE.md §5) TOXUNMUR. Dəstək NÖVBƏSİNƏ baxmaq ayrı flag-dir
--  (`can_view_technical_support`, hardlock 3, defolt yalnız Root) və bu
--  miqrasiya ona TOXUNMUR — yazmaq ilə oxumaq fərqli səlahiyyətlərdir.
--
--  KODLA CÜTLÜK
--  ────────────
--  `Core/Domain/Auth/PermissionCatalog.cs` → `Permission.CanContactSupport`
--  defolt rollarına `StoreManager` və `Seller` əlavə edildi. Qayda İKİ
--  yerdədir (CLAUDE.md §5) — birini dəyişəndə digəri də dəyişməlidir.
--
--  İDEMPOTENT: `ON CONFLICT DO NOTHING`. Təkrar qaçış heç nə dəyişmir.
--  Operatorun ƏL İLƏ geri aldığı qrant BƏRPA OLUNMUR: sətir varsa toxunulmur.
-- ═══════════════════════════════════════════════════════════════════════════

-- Sistem vəzifələri (tenant_id IS NULL) — yeni şirkətlərin seed mənbəyi.
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_contact_support', true
  FROM kompasos.positions p
 WHERE p.tenant_id IS NULL
   AND p.code IN ('SATICI', 'MAGAZA_MENECERI')
ON CONFLICT (position_id, flag_code) DO NOTHING;

-- MÖVCUD şirkətlərin vəzifələri.
--
-- Niyə ayrıca INSERT: yuxarıdakı yalnız sistem şablonunu düzəldir və o, artıq
-- qurulmuş şirkətlərə GERİYƏ tətbiq olunmur. Bu addım olmasaydı düzəliş yalnız
-- bundan SONRA yaradılan şirkətlərdə görünərdi — yəni mövcud müştəridə satıcı
-- yenə dəstəyə yaza bilməzdi və səbəb heç yerdə görünməzdi.
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, 'can_contact_support', true
  FROM kompasos.positions p
 WHERE p.tenant_id IS NOT NULL
   AND p.code IN ('SATICI', 'MAGAZA_MENECERI')
ON CONFLICT (position_id, flag_code) DO NOTHING;

-- ── YOXLAMA ───────────────────────────────────────────────────────────────
-- Qrantsız qalan vəzifə varsa miqrasiya SƏSSİZ keçməməlidir.
DO $check$
DECLARE
    missing integer;
BEGIN
    SELECT count(*) INTO missing
      FROM kompasos.positions p
     WHERE p.code IN ('SATICI', 'MAGAZA_MENECERI')
       AND NOT EXISTS (
           SELECT 1 FROM kompasos.position_permissions pp
            WHERE pp.position_id = p.id
              AND pp.flag_code = 'can_contact_support'
              AND pp.granted);

    IF missing > 0 THEN
        RAISE WARNING
            'can_contact_support: % vəzifədə qrant YOXDUR (operator əl ilə geri almış ola bilər).',
            missing;
    ELSE
        RAISE NOTICE 'can_contact_support: bütün SATICI/MAGAZA_MENECERI vəzifələri qrantlıdır.';
    END IF;
END
$check$;
