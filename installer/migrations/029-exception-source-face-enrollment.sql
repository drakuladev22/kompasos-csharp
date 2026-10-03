-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — İSTİSNA MƏNBƏYİ: FACE_ENROLLMENT_OVERDUE
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ SINMIŞDI (canlı QA, 2026-10-03)
--  ──────────────────────────────────
--  `exceptions.source` → `exception_sources(code)` xarici açardır (qəsdən: mənbə reyestri
--  istisna növlərinin kanonik siyahısıdır). Yeganə istisna qaydası — «üz qeydiyyatı
--  gecikib» (`OverdueFaceEnrollmentRule.SourceCode`) — kataloqa HEÇ VAXT yazılmamışdı.
--  Real şirkətdə qayda qeydiyyatı gecikmiş işçi tapanda hər yazı `23503
--  exceptions_source_fkey` ilə rədd olunurdu: menecer xəbərdarlığı görmürdü, jurnala
--  hər gecə EXCEPTION_DETECTION_TENANT_FAILED düşürdü.
--
--  Qlobal sətir (`tenant_id IS NULL`) — mənbə kodu tərifdir, şirkətə aid deyil.
--  Qapı: `ExceptionSourcesAreSeededTests` — hər qaydanın SourceCode-u bir miqrasiyada olmalıdır.
--
--  İDEMPOTENT: ON CONFLICT (code) DO NOTHING — operatorun dəyişdiyi ad/ciddilik qorunur.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

INSERT INTO kompasos.exception_sources (code, tenant_id, name_az, description_az, default_severity)
VALUES ('FACE_ENROLLMENT_OVERDUE', NULL, 'Üz qeydiyyatı gecikib',
        'İşçinin üzü möhlət müddətində (FACE_ENROLLMENT_GRACE_DAYS) qeydiyyata salınmayıb — üz qapısı onun üçün açıq qalır.',
        'MEDIUM')
ON CONFLICT (code) DO NOTHING;

COMMIT;
