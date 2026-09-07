# -*- coding: utf-8 -*-
"""Generatorların çıxışını bir idempotent miqrasiya faylına yığır."""
import io, os

SP = os.path.dirname(os.path.abspath(__file__))
OUT = 'installer/migrations/00-base-schema.sql'

HEADER = """-- UTF-8. psql on Windows defaults client_encoding to the console codepage
-- (WIN1252) and then fails mid-file on the first non-convertible byte. This must be
-- the FIRST statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — BAZA SXEMİ (kompasos + vendor)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NİYƏ BU FAYL VAR
--  ────────────────
--  Bu fayla qədər məhsulun ƏSAS sxemi heç bir artefaktda mövcud deyildi. Repoda
--  yalnız ƏLAVƏ miqrasiyalar (000–004) var idi və onlar cəmi 6 köməkçi cədvəl
--  yaradırdı; `employees`, `positions`, `stores`, `system_limits`, `audit_logs`,
--  `license_tenants` və qalan ~100 cədvəl üçün isə HEÇ BİR `CREATE TABLE`
--  yazılmamışdı. CLAUDE.md §7 bunu «DB-ni Python quraşdırıcısı idarə edir» deyə
--  izah edirdi, lakin həmin Python layihəsi bu repoda yoxdur.
--
--  PRAKTİKİ NƏTİCƏSİ: Setup.exe alan müştərinin boş Supabase layihəsində proqram
--  qurula BİLMİRDİ. First-Run sihirbazı 4-cü addımda «DB seed tam deyil» deyib
--  dayanırdı, `--provision-tenant` isə «`positions`-da CEO kodu tapılmadı» ilə
--  düşürdü. Yəni hər yeni satış üçün bazanı ƏL İLƏ qurmaq lazım idi.
--
--  NECƏ YARANIB
--  ────────────
--  Fayl CANLI dev bazasının `pg_catalog` məlumatından generasiya olunub
--  (`pg_get_constraintdef` / `pg_get_indexdef` / `pg_get_functiondef` /
--  `pg_get_triggerdef` / `pg_policies`). `pg_dump` İŞLƏDİLMƏYİB, çünki o, bütün
--  cədvəllərə `LOCK TABLE` tələb edir və tətbiq rolunda həmin icazə yoxdur.
--
--  İDEMPOTENTDİR
--  ─────────────
--  Hər obyekt `IF NOT EXISTS` və ya `DO $mig$ … END $mig$` mühafizəsi ilə yaradılır;
--  triggerlər və siyasətlər üçün isə `DROP … IF EXISTS` + `CREATE` cütlüyü işlədilir
--  (PostgreSQL-də `CREATE TRIGGER IF NOT EXISTS` YOXDUR). Faylı MÖVCUD bazada təkrar
--  icra etmək təhlükəsizdir: heç bir sətir silinmir, heç bir sütun dəyişmir.
--
--  SIRA
--  ────
--  Ad qəsdən `00-` ilə başlayır: `SqlMigrationRunner` faylları `StringComparer.Ordinal`
--  ilə sıralayır və orada '-' (45) < '0' (48), yəni `00-` faylı `000-rls-helpers.sql`-dan
--  ƏVVƏL gəlir. Cədvəllər RLS köməkçi funksiyalarından əvvəl yaranmalıdır.
--
--  BU FAYLDA NƏ YOXDUR
--  ───────────────────
--  • İSTİFADƏÇİ MƏLUMATI (işçilər, cərimələr, davamiyyət) — yalnız sxem + sistem seed-i.
--  • PAROLLAR — `kompasos_app` rolu paroLSUZ yaradılır. Quraşdıran operator
--    `ALTER ROLE kompasos_app WITH PASSWORD '…'` icra etməlidir; sirr fayla yazılmır.
--  • `system_limits` sətirləri — defoltlar koddadır (`DefaultLimits`), sətir yaradılmır.
-- ═══════════════════════════════════════════════════════════════════════════

-- Funksiya gövdələri cədvəllərə istinad edə bilər; yaradılış sırasından asılılığı
-- aradan qaldırır.
SET check_function_bodies = off;

"""

SECTIONS = [
    ('base-body.sql',
     '-- ───── 1. SXEMLƏR, TİPLƏR, CƏDVƏLLƏR, MƏHDUDİYYƏTLƏR, İNDEKSLƏR ─────'),
    ('logic-body.sql',
     '-- ───── 2. FUNKSİYALAR, GÖRÜNÜŞLƏR, TRİGGERLƏR, RLS SİYASƏTLƏRİ ─────\n'
     '--\n'
     '-- TIME-1 STRUKTUR ZƏMANƏTİ məhz buradadır: `enforce_server_created_at` trigger-i\n'
     '-- client-in göndərdiyi `created_at`-i `now()` ilə əvəzləyir. Kod tərəfi eyni qaydanı\n'
     '-- `IServerClock` ilə tətbiq edir — CLAUDE.md-yə görə HƏR İKİSİ zəruridir.'),
    ('seed-body.sql',
     '-- ───── 3. SİSTEM SEED-i ─────\n'
     '--\n'
     '-- Bunlarsız quraşdırma DAYANIR: `FirstRunSetupUseCase` CEO rolunu, `--provision-tenant`\n'
     '-- isə CEO/ROOT rolunu `positions` cədvəlində AXTARIR və tapmasa fail-closed dayanır.\n'
     '-- Sətirlər GLOBAL-dır (`tenant_id IS NULL`) — bütün kirayəçilər üçün ortaqdır.'),
    ('grants-body.sql',
     '-- ───── 4. ROL İCAZƏLƏRİ (GRANT) ─────\n'
     '--\n'
     '-- Bunlarsız tətbiq bağlanır, amma HEÇ NƏ oxuya bilmir: `kompasos_app` üçün sxem\n'
     '-- USAGE-i və cədvəl-cədvəl SELECT/INSERT/UPDATE/DELETE icazəsi lazımdır. Matris\n'
     '-- canlı bazadakı ACL-dən hərfi-hərfinə törədilib — yeni müştəri eyni səthi alır.\n'
     '-- `vendor` sxemi yalnız `kompasos_vendor`-a açılır (lisenziya paneli).'),
]

parts = [HEADER]
for fname, title in SECTIONS:
    body = io.open(os.path.join(SP, fname), encoding='utf-8').read().strip()
    parts.append(title + '\n\n' + body + '\n')

text = '\n\n'.join(parts) + '\n'
io.open(OUT, 'w', encoding='utf-8', newline='\n').write(text)
print('yazildi:', OUT, len(text.splitlines()), 'setir')
