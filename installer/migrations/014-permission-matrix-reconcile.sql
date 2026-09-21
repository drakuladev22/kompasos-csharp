-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — SİSTEM ROLLARININ İCAZƏ MATRİSİ KODLA UYĞUNLAŞDIRILIR
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  «Açıq Sessiyalar» ekranı Root aktoru ilə belə «`can_revoke_sessions` icazəsi
--  tələb olunur» yazırdı. Səbəb məlum oldu: kodun kataloqu ilə bazanın qrant
--  matrisi bir-birindən sürüşmüşdü.
--
--  CLAUDE.md §5 açıq deyir: hər qayda İKİ yerdədir (kodda və DB-də) və biri
--  dəyişəndə DİGƏRİ də dəyişməlidir. Həmin qayda pozulmuşdu; bu fayl onu bərpa
--  edir. Mənbə-həqiqət `Core/Domain/Auth/PermissionCatalog.cs`-dir.
--
--
--  BU FAYL NƏ DƏYİŞİR
--  ───────────────────
--  VERİLİR (4):
--    ROOT, CEO            can_revoke_sessions
--        Kodda `R(Root, Ceo)`. Bazada isə YALNIZ ADMIN-də idi, yəni sessiya
--        ekranı sahibkar üçün tamamilə bağlı qalmışdı.
--    MAGAZA_MENECERI,
--    SATICI               can_use_branch_chat
--        009-da qrant `p.code IN (… 'STORE_MANAGER', 'SELLER')` yazılıb, real
--        vəzifə kodları isə `MAGAZA_MENECERI` və `SATICI`-dir. `IN` uyğunsuz
--        kodla sükutla BOŞ nəticə verir — xəta çıxmır, sadəcə qrant düşmür.
--        Filiallar arası söhbətin mövcud olmamasının səbəbi məhz budur.
--
--  GERİ ALINIR (6):
--    ROOT, CEO            can_approve_dual_control_override
--        Kodda `R(HrAdmin)` + `IsAntiFraud`. Cüt nəzarətin MƏNASI odur ki,
--        override İSTƏYƏN (adətən Root/CEO/Admin) ilə TƏSDİQLƏYƏN fərqli şəxs
--        olsun. Root/CEO-ya verilməsi həmin vəzifə ayrılığını ləğv edirdi.
--    ADMIN                can_manage_devices, can_revoke_sessions
--    HR_ADMIN             can_view_operator_performance, can_view_whats_new
--        Kodda hər dördü `R(Root, Ceo)`-dur.
--
--
--  GERİ ALMA NİYƏ TƏHLÜKƏSİZDİR
--  ─────────────────────────────
--  Bunlar YALNIZ sistem rollarının DEFOLT matrisidir. Konkret işçiyə verilmiş
--  fərdi icazələr (`user_permission_overrides`) və tenant-ın öz vəzifələri
--  (`positions.tenant_id IS NOT NULL`) TOXUNULMUR — aşağıdakı hər ifadə
--  `p.tenant_id IS NULL` ilə məhdudlaşır.
--
--  Üstəlik `can_manage_devices` `HardlockLevel.Delegable`-dır: Root onu Root
--  panelindən istədiyi rola yenidən verə bilər. Yəni bu, qapını bağlamır —
--  defoltu kodla eyniləşdirir.
--
--
--  SÜRÜŞMƏ BİR DAHA OLMASIN
--  ─────────────────────────
--  `PermissionMatrixContractTests` kodun kataloqu ilə miqrasiyalardakı qrant
--  ifadələrini tutuşdurur və hər iki istiqamətdə fərq tapsa sınır. Həmin test
--  `IN (...)` formasını da oxuyur, yəni 009-dakı səhv kod sinfi də tutulur.
--
--
--  BU FAYL TƏTBİQ OLUNMASA NƏ OLUR
--  ────────────────────────────────
--  «Açıq Sessiyalar» ekranı Root/CEO üçün bağlı qalır, filial söhbəti mağaza
--  meneceri və satıcıda görünmür, cüt nəzarət isə vəzifə ayrılığı olmadan
--  işləyir. Proqram çökmür — sadəcə həmin qapılar səhv yerdədir.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ───────────────────────────────────────────────────────────────────────────
--  1) ÇATIŞMAYAN QRANTLAR
-- ───────────────────────────────────────────────────────────────────────────
INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
SELECT p.id, v.flag_code, true
  FROM kompasos.positions p
  JOIN (VALUES
        ('ROOT',            'can_revoke_sessions'),
        ('CEO',             'can_revoke_sessions'),
        ('MAGAZA_MENECERI', 'can_use_branch_chat'),
        ('SATICI',          'can_use_branch_chat')
  ) AS v(position_code, flag_code) ON p.code = v.position_code
 WHERE p.tenant_id IS NULL
ON CONFLICT (position_id, flag_code) DO UPDATE SET granted = true;

-- ───────────────────────────────────────────────────────────────────────────
--  2) ARTIQ QRANTLAR
-- ───────────────────────────────────────────────────────────────────────────
--  DELETE, `granted = false` DEYİL: matris «defolt rol icazələri» siyahısıdır və
--  sətrin olmaması «defolt yoxdur» deməkdir. `false` sətri saxlasaydıq, Root
--  paneldən sonradan verilən icazə ilə qarışardı (hansı «yox» defolt, hansı
--  açıq qadağadır — ayırd edilməz olardı).
DELETE FROM kompasos.position_permissions pp
 USING kompasos.positions p,
       (VALUES
        ('ROOT',     'can_approve_dual_control_override'),
        ('CEO',      'can_approve_dual_control_override'),
        ('ADMIN',    'can_manage_devices'),
        ('ADMIN',    'can_revoke_sessions'),
        ('HR_ADMIN', 'can_view_operator_performance'),
        ('HR_ADMIN', 'can_view_whats_new')
       ) AS v(position_code, flag_code)
 WHERE pp.position_id = p.id
   AND p.tenant_id IS NULL
   AND p.code = v.position_code
   AND pp.flag_code = v.flag_code;

COMMIT;
