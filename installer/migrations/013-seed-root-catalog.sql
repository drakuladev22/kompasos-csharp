-- UTF-8. psql on Windows defaults client_encoding to the console codepage (WIN1252)
-- and then fails mid-file on the first non-convertible byte. This must be the FIRST
-- statement, before any non-ASCII comment text reaches the server.
SET client_encoding = 'UTF8';

-- ═══════════════════════════════════════════════════════════════════════════
--  KompasOS — ROOT KATALOQUNUN TAM SEED-İ (system_limits)
-- ═══════════════════════════════════════════════════════════════════════════
--
--  NƏ ÜÇÜN
--  ───────
--  Canlı bazada `system_limits` faktiki olaraq BOŞ idi. Kod bunu görmürdü, çünki
--  `SupabaseSystemLimits` sətri tapmayanda `DefaultLimits`-ə düşür — yəni sistem
--  işləyirdi, lakin Root panelindəki HƏR parametr «defolt» idi və operator dəyəri
--  dəyişənə qədər bazada heç bir iz yox idi.
--
--  Bunun iki əməli nəticəsi vardı:
--    1) Bazaya baxan adam (dəstək, audit, migrasiya yazan) sistemin hansı hədlərlə
--       işlədiyini GÖRƏ bilmirdi — cədvəl boş idi, cavab kodun içində idi.
--    2) `min_value` / `max_value` / `description_az` sütunları boş qalırdı, halbuki
--       onlar məhz bazadan oxunan sərhədlərdir.
--
--
--  BU FAYL NƏ EDİR
--  ────────────────
--  `RootControlCatalog`-un BÜTÜN parametrlərini hər tenant üçün `system_limits`-ə
--  yazır — defolt dəyər, tip, min/max və Azərbaycanca izahla birlikdə.
--
--  `ON CONFLICT DO NOTHING`: mövcud sətir HEÇ VAXT üzərinə yazılmır. Operatorun
--  seçdiyi dəyər faylın təkrar icrasında da qorunur — seed «bərpa» deyil, yalnız
--  ÇATIŞMAYANI tamamlayır.
--
--
--  NİYƏ FUNKSİYA, DÜZ INSERT DEYİL
--  ────────────────────────────────
--  Eyni siyahı iki yerdə lazımdır: mövcud tenant-lar üçün indi, yeni tenant üçün isə
--  `license_tenants`-a INSERT anında. Siyahını iki dəfə yazsaydıq, növbəti parametr
--  əlavə edən şəxs birini yeniləyib digərini unudardı — və bu, yalnız aylar sonra
--  yaradılan tenant-da üzə çıxardı. Ona görə siyahı BİR funksiyadadır, hər iki yol
--  onu çağırır.
--
--
--  SÜRÜŞMƏ QAPISI
--  ───────────────
--  Fayl `RootControlCatalog`-dan generasiya olunub. Kodda parametr əlavə/silinəndə
--  `RootCatalogSeedMigrationTests` sınır və faylı yeniləməyi tələb edir — yəni bu
--  siyahı sükutla köhnələ bilməz.
--
--
--  «HƏR PARAMETR OXUNURMU?» — XEYR, VƏ BU QƏSDƏNDİR
--  ──────────────────────────────────────────────────
--  Kataloqdakı parametrlərin bir hissəsini hələ heç bir kod oxumur (bax
--  `SystemLimitUsage`). Onlar da seed olunur, çünki Root paneli onları ONSUZ DA
--  göstərir: sətri yazmamaq «görünür, amma yaddaşda qalmır» halını yaradardı, yəni
--  mövcud problemi gizlətmək olardı. Panel hansının həqiqətən işlədiyini ayrıca
--  nişanla bildirir (`RootControlCatalog.IsReadByCode`).
--
--
--  BU FAYL TƏTBİQ OLUNMASA NƏ OLUR
--  ────────────────────────────────
--  Heç nə sınmır: kod `DefaultLimits`-ə düşür və dəyərlər eynidir. Fayl yalnız onları
--  bazada GÖRÜNƏN və Root panelindən KALICI edir.
-- ═══════════════════════════════════════════════════════════════════════════

BEGIN;

-- ───────────────────────────────────────────────────────────────────────────
--  1) KATALOQ — TƏK MƏNBƏ
-- ───────────────────────────────────────────────────────────────────────────
--  `SET search_path` bəndi MƏCBURİDİR: funksiya trigger-dən də çağırılır və Supabase
--  pooler-də defolt `search_path` `"$user", public`-dir — sxemsiz müraciət
--  `42P01: relation "system_limits" does not exist` verərdi.
CREATE OR REPLACE FUNCTION kompasos.seed_root_catalog(p_tenant_id uuid)
 RETURNS integer
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
DECLARE
    v_inserted integer;
BEGIN
    INSERT INTO system_limits
        (tenant_id, limit_key, limit_value, value_type, min_value, max_value, description_az)
    SELECT p_tenant_id, c.limit_key, c.limit_value, c.value_type, c.min_value, c.max_value, c.description_az
      FROM (VALUES
        ('PIN_MAX_FAILED_ATTEMPTS', '5', 'INTEGER', '3', '20', 'PIN — kilidlənməyə qədər cəhd sayı — Bu qədər ardıcıl səhv PIN-dən sonra hesab müvəqqəti kilidlənir.'),
        ('PIN_LOCKOUT_MINUTES', '15', 'INTEGER', '1', '180', 'PIN — kilid müddəti (dəq) — Kilidlənmiş hesab bu qədər dəqiqədən sonra özü açılır.'),
        ('PIN_MIN_LENGTH', '4', 'INTEGER', '4', '12', 'PIN — minimum rəqəm sayı — Həm HR-in yaratdığı PIN, həm kiosk klaviaturası bu hədləri işlədir.'),
        ('PIN_MAX_LENGTH', '4', 'INTEGER', '4', '12', 'PIN — maksimum rəqəm sayı — Kiosk pad-i bu uzunluğa çatanda PIN-i avtomatik göndərir.'),
        ('KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS', '20', 'INTEGER', '3', '100', 'Kiosk mağaza PIN-i — cəhd sayı — Kiosk terminalının mağaza PIN-i üçün ayrıca hədd (işçi PIN-indən fərqli).'),
        ('KIOSK_STORE_PIN_LOCKOUT_MINUTES', '15', 'INTEGER', '1', '180', 'Kiosk mağaza PIN-i — kilid müddəti (dəq)'),
        ('VERIFICATION_TIMEOUT_MINUTES', '45', 'INTEGER', '5', '480', 'Qayıdış təsdiqi — eskalasiya həddi (dəq) — Kamera operatoru bu qədər dəqiqə təsdiqləməsə, sətir HR/CEO-ya keçir.'),
        ('DUAL_CONTROL_THRESHOLD_MINUTES', '30', 'INTEGER', '1', '480', 'Vaxt düzəlişi — ikinci təsdiq həddi (dəq) — Sistem vaxtı ilə bu qədərdən çox fərqlənən düzəliş ikinci şəxsin təsdiqini tələb edir.'),
        ('DUAL_CONTROL_APPROVAL_TIMEOUT_MINUTES', '480', 'INTEGER', '30', '10080', 'Vaxt düzəlişi — ikinci təsdiq gözləmə müddəti (dəq) — Bu müddətdə təsdiqlənməyən düzəliş ləğv olunur, orijinal vaxt qüvvədə qalır.'),
        ('LATE_TOLERANCE_MINUTES', '15', 'INTEGER', '0', '120', 'İşə gecikmə güzəşti (dəq) — Bu qədər gecikmə cərimə sayılmır.'),
        ('ADMIN_PANEL_SESSION_IDLE_TIMEOUT_MINUTES', '30', 'INTEGER', '5', '480', 'Admin paneli — hərəkətsizlik həddi (dəq)'),
        ('ADMIN_PANEL_SESSION_ABSOLUTE_TIMEOUT_HOURS', '8', 'INTEGER', '1', '24', 'Admin paneli — maksimum sessiya (saat)'),
        ('CAMERA_DASHBOARD_SESSION_ABSOLUTE_TIMEOUT_HOURS', '12', 'INTEGER', '1', '24', 'Kamera paneli — maksimum sessiya (saat)'),
        ('DELAY_FINE_RATE_PER_MINUTE', '0.00', 'DECIMAL', '0', '100', 'Fasilədən gecikmə — dəqiqə dəyəri (AZN) — 0 = fasilədən gecikməyə görə pul cəriməsi YARANMIR (yalnız dəqiqə qeyd olunur).'),
        ('DELAY_FINE_MAX_PER_INCIDENT', '0.00', 'DECIMAL', '0', '10000', 'Fasilədən gecikmə — hadisə üzrə tavan (AZN) — 0 = tavansız. Uzun gecikmənin nəhəng məbləğə çevrilməsinin qarşısını alır.'),
        ('LATE_ARRIVAL_FINE_RATE_PER_MINUTE', '0.00', 'DECIMAL', '0', '100', 'İşə gecikmə — dəqiqə dəyəri (AZN) — 0 = işə gecikməyə görə pul cəriməsi YARANMIR.'),
        ('LATE_ARRIVAL_FINE_MAX_PER_INCIDENT', '0.00', 'DECIMAL', '0', '10000', 'İşə gecikmə — hadisə üzrə tavan (AZN) — 0 = tavansız.'),
        ('FINE_APPEAL_WINDOW_HOURS', '72', 'INTEGER', '24', '336', 'Cərimə etiraz pəncərəsi (saat) — Cərimə dərc olunandan sonra işçinin etiraz edə biləcəyi müddət.'),
        ('FINE_OWNER_SHARE_PERCENT', '0', 'DECIMAL', '0', '100', 'Cərimədən sahibkar payı (%) — İşçidən tutulan məbləği DƏYİŞMİR — yalnız hesabata bölgü sütunları əlavə edir. 0 = göstərilmir.'),
        ('LUNCH_BREAK_DURATION_MINUTES', '60', 'INTEGER', '0', '180', 'Nahar fasiləsi (dəq) — İcazə növü seçilmədikdə tətbiq olunan güzəşt müddəti.'),
        ('LUNCH_BREAK_DAILY_COUNT', '1', 'INTEGER', '0', '10', 'Nahar fasiləsi — gündəlik say — Aşılma BLOKLAMIR — işçi xəbərdarlıq görür, rəhbərə bildirilir. 0 = hədd yoxdur.'),
        ('TEA_BREAK_DAILY_COUNT', '2', 'INTEGER', '0', '20', 'Çay fasiləsi — gündəlik say — Aşılma BLOKLAMIR — xəbərdarlıq edilir. 0 = hədd yoxdur.'),
        ('MONTHLY_LEAVE_MINUTES_LIMIT', '240', 'INTEGER', '0', '10000', 'Aylıq icazə həddi (dəq) — Aşılma BLOKLAMIR — xəbərdarlıq edilir. 0 = hədd yoxdur.'),
        ('BREAK_COOLDOWN_MINUTES', '10', 'INTEGER', '0', '480', 'Soyuma — bütün icazələr arasında (dəq) — Yuxarıdakı hədlərdən FƏRQLİ olaraq bu, icazəni BLOKLAYIR: işçi qayıdandan sonra bu qədər dəqiqə keçməsə HEÇ BİR növdə yenidən çıxa bilmir. Aşağıdakı növ soyumaları bunun ÜSTÜNƏ əlavə olunur. 0 = söndürülü.'),
        ('LUNCH_BREAK_COOLDOWN_MINUTES', '240', 'INTEGER', '0', '1440', 'Soyuma — iki nahar arasında (dəq) — Yalnız NAHAR fasiləsinə tətbiq olunur — çay fasiləsini bloklamır. «Gündəlik say» xəbərdarlıq edir, bu isə BLOKLAYIR. 0 = söndürülü.'),
        ('TEA_BREAK_COOLDOWN_MINUTES', '60', 'INTEGER', '0', '1440', 'Soyuma — iki çay fasiləsi arasında (dəq) — Yalnız ÇAY fasiləsinə tətbiq olunur — naharı bloklamır. «Gündəlik say» xəbərdarlıq edir, bu isə BLOKLAYIR. 0 = söndürülü.'),
        ('LEAVE_ALLOWANCE_SOURCE', 'LEAVE_TYPE', 'TEXT', NULL, NULL, 'Güzəşt müddətinin mənbəyi — LEAVE_TYPE = seçilmiş icazə növünün müddəti; FIXED = aşağıdakı sabit dəyər; NONE = güzəşt yoxdur.'),
        ('LEAVE_ALLOWANCE_FIXED_MINUTES', '0', 'INTEGER', '0', '480', 'Sabit güzəşt (dəq) — Yalnız yuxarıdakı mənbə FIXED olduqda işləyir.'),
        ('ANNUAL_LEAVE_BASE_ENTITLEMENT_DAYS', '21.00', 'DECIMAL', '0', '60', 'Baza illik məzuniyyət (gün) — İşə qəbul ilində işlənmiş günlərə görə PROPORSİONAL verilir.'),
        ('ANNUAL_LEAVE_SENIORITY_PERIOD_YEARS', '5', 'INTEGER', '0', '50', 'Staj əlavəsi — dövr (il) — 0 = staj əlavəsi yoxdur.'),
        ('ANNUAL_LEAVE_SENIORITY_BONUS_DAYS', '1.00', 'DECIMAL', '0', '30', 'Staj əlavəsi — hər dövrə gün'),
        ('ANNUAL_LEAVE_SENIORITY_BONUS_MAX_DAYS', '5.00', 'DECIMAL', '0', '60', 'Staj əlavəsi — tavan (gün) — 0 = tavansız.'),
        ('ANNUAL_LEAVE_CARRYOVER_MAX_DAYS', '5.00', 'DECIMAL', '0', '60', 'Növbəti ilə köçürmə tavanı (gün) — 0 = köçürmə yoxdur, istifadə olunmayan günlər yanır.'),
        ('ANNUAL_LEAVE_CARRYOVER_DEADLINE_MONTH', '3', 'INTEGER', '1', '12', 'Köçürmənin son tarixi — ay — «İstifadə et ya itir»: bu tarixdən sonra istifadə olunmamış köçürmə silinir.'),
        ('ANNUAL_LEAVE_CARRYOVER_DEADLINE_DAY', '31', 'INTEGER', '1', '31', 'Köçürmənin son tarixi — gün — Ayın uzunluğundan artıq gün nömrəsi həmin ayın son gününə sıxılır.'),
        ('ANNUAL_LEAVE_ACCRUAL_PERIOD', 'ANNUAL', 'TEXT', NULL, NULL, 'Toplanma dövrü — ANNUAL = ilin əvvəlində tam verilir; MONTHLY/QUARTERLY = tamamlanmış dövr başına toplanır.'),
        ('ANNUAL_LEAVE_ACCRUAL_RATE_DAYS_PER_PERIOD', '0.00', 'DECIMAL', '0', '10', 'Toplanma — dövr başına gün — Yalnız MONTHLY/QUARTERLY dövründə işləyir.'),
        ('ANNUAL_LEAVE_DAY_COUNT_MODE', 'WORKING_DAYS', 'TEXT', NULL, NULL, 'Gün sayma rejimi — WORKING_DAYS = Növbə Matrisində istirahət olmayan günlər sayılır.'),
        ('ANNUAL_LEAVE_COUNTS_AS_WORKED_DAY', '1', 'BOOLEAN', NULL, NULL, 'Məzuniyyət günü işlənmiş sayılır — Hesabatlarda və normalarda məzuniyyət gününün necə sayılacağı.'),
        ('LABOR_MIN_REST_HOURS', '12', 'INTEGER', '0', '48', 'İki növbə arası minimum istirahət (saat) — Növbə planlaşdırılanda pozuntu xəbərdarlığı verilir.'),
        ('LABOR_MAX_CONSECUTIVE_WORK_DAYS', '6', 'INTEGER', '1', '31', 'Ardıcıl maksimum iş günü'),
        ('LABOR_BREAK_REQUIRED_AFTER_HOURS', '6', 'INTEGER', '1', '24', 'Bu qədər saatdan sonra fasilə məcburidir'),
        ('LABOR_MANDATORY_BREAK_MINUTES', '60', 'INTEGER', '0', '240', 'Məcburi fasilənin müddəti (dəq)'),
        ('OVERTIME_DAILY_NORM_HOURS', '8.00', 'DECIMAL', '1', '24', 'Gündəlik iş norması (saat) — Bu normadan artığı əlavə iş saatı sayılır.'),
        ('OVERTIME_WEEKLY_NORM_HOURS', '40.00', 'DECIMAL', '1', '168', 'Həftəlik iş norması (saat)'),
        ('OVERTIME_NOTIFY_THRESHOLD_HOURS', '1.00', 'DECIMAL', '0', '24', 'Əlavə iş bildiriş həddi (saat) — Bu qədər əlavə saatdan sonra rəhbərə bildiriş gedir.'),
        ('SHIFT_SWAP_MAX_LEAD_DAYS', '90', 'INTEGER', '1', '365', 'Növbə dəyişmə — maksimum irəli gün — Bu qədər gündən uzağa sorğu qəbul edilmir.'),
        ('SHIFT_HANDOFF_VISIBILITY_HOURS', '12', 'INTEGER', '1', '168', 'Növbə təhvili qeydinin görünmə müddəti (saat)'),
        ('SHIFT_HANDOFF_NOTE_MAX_CHARS', '1000', 'INTEGER', '100', '10000', 'Növbə təhvili qeydi — maksimum simvol'),
        ('FACE_MATCH_TOLERANCE', '0.60', 'DECIMAL', '0.30', '0.99', 'Üz — uyğunluq həddi — Aşağı dəyər daha çox üzü qəbul edir (yanlış müsbət riski), yüksək dəyər daha sərtdir (işçi tanınmaya bilər).'),
        ('FACE_MISMATCH_LOCKOUT_THRESHOLD', '3', 'INTEGER', '1', '20', 'Üz — ardıcıl uyğunsuzluq həddi — Bu qədər ardıcıl uğursuzluqdan sonra işçi müvəqqəti kilidlənir.'),
        ('FACE_DAILY_FAIL_LIMIT', '5', 'INTEGER', '1', '50', 'Üz — gündəlik uğursuzluq limiti — Gün ərzində bu qədər uğursuzluqdan sonra üz yoxlaması dayandırılır.'),
        ('FACE_ENROLLMENT_FRAME_COUNT', '5', 'INTEGER', '1', '20', 'Üz qeydiyyatı — kadr sayı — Qeydiyyatda neçə kadrın ortalaması götürülür. Çox kadr = daha dəqiq, daha uzun.'),
        ('FACE_ENROLLMENT_MIN_QUALITY', '0.50', 'DECIMAL', '0.10', '0.99', 'Üz qeydiyyatı — minimum keyfiyyət — Bundan aşağı keyfiyyətli kadr qeydiyyata qəbul edilmir.'),
        ('FACE_MIN_LIVENESS_SCORE', '0.75', 'DECIMAL', '0.10', '0.99', 'Üz — minimum canlılıq balı — Anti-spoofing həddi: şəkil/video ilə aldatma cəhdini bloklayır.'),
        ('FACE_VERIFICATION_LOG_RETENTION_MONTHS', '12', 'INTEGER', '1', '120', 'Üz — jurnal saxlama müddəti (ay) — Üz yoxlama jurnalının saxlanma müddəti (biometrik məlumatın saxlanması).'),
        ('FACE_ENROLLMENT_GRACE_DAYS', '7', 'INTEGER', '0', '90', 'Üz qeydiyyatı üçün möhlət (gün) — Yeni işçi bu müddət ərzində üz qeydiyyatısız işləyə bilər.'),
        ('REPORT_RANGE_MAX_DAYS', '366', 'INTEGER', '1', '1830', 'Hesabat aralığı — maksimum gün — Daha uzun aralıq sorğusu rədd edilir (baza yükünün qorunması).'),
        ('DASHBOARD_GRID_COLUMNS', '2', 'INTEGER', '1', '6', 'Dashboard sütun sayı'),
        ('ANNOUNCEMENT_VISIBILITY_DAYS', '14', 'INTEGER', '1', '365', 'Elanın görünmə müddəti (gün)'),
        ('SALES_POINTS_DISPUTE_WINDOW_HOURS', '72', 'INTEGER', '1', '720', 'Satış xalı — etiraz pəncərəsi (saat)'),
        ('EXCEPTION_MAX_FINDINGS_PER_RULE', '500', 'INTEGER', '10', '10000', 'İstisna motoru — qayda başına maksimum tapıntı'),
        ('ATTRITION_WINDOW_MONTHS', '3', 'INTEGER', '1', '24', 'İşçi itkisi riski — baxılan aylar'),
        ('ATTRITION_ATTENDANCE_VIOLATION_WEIGHT', '8', 'INTEGER', '0', '100', 'Risk çəkisi — davamiyyət pozuntusu'),
        ('ATTRITION_FINE_TREND_WEIGHT', '5', 'INTEGER', '0', '100', 'Risk çəkisi — cərimə tendensiyası'),
        ('ATTRITION_LEAVE_USAGE_WEIGHT', '20', 'INTEGER', '0', '100', 'Risk çəkisi — icazə istifadəsi'),
        ('ATTRITION_NEW_HIRE_RISK_POINTS', '15', 'INTEGER', '0', '100', 'Risk balı — yeni işçi'),
        ('ATTRITION_NEW_HIRE_THRESHOLD_MONTHS', '3', 'INTEGER', '1', '24', '«Yeni işçi» həddi (ay)'),
        ('ATTRITION_HIGH_RISK_THRESHOLD', '70', 'INTEGER', '1', '100', 'Yüksək risk həddi (bal)'),
        ('BEHAVIOR_BASELINE_WINDOW_DAYS', '30', 'INTEGER', '7', '365', 'Davranış təhlili — baza pəncərəsi (gün)'),
        ('BEHAVIOR_PAIR_CORRELATION_THRESHOLD', '90', 'INTEGER', '50', '100', 'Cüt davranış — korrelyasiya həddi (%) — İki işçinin hərəkətlərinin bu qədər üst-üstə düşməsi sui-istifadə siqnalıdır.'),
        ('BEHAVIOR_PAIR_MIN_SHARED_DAYS', '10', 'INTEGER', '1', '365', 'Cüt davranış — minimum ortaq gün'),
        ('BEHAVIOR_PAIR_SYNC_MINUTES', '5', 'INTEGER', '1', '120', 'Cüt davranış — sinxronluq pəncərəsi (dəq)'),
        ('LICENSE_DEFAULT_OFFLINE_GRACE_DAYS', '14', 'INTEGER', '1', '90', 'Lisenziya — defolt oflayn möhləti (gün) — Şəbəkə olmadan proqramın işləməyə davam etdiyi müddət.'),
        ('LICENSE_MIN_OFFLINE_GRACE_DAYS', '7', 'INTEGER', '1', '90', 'Lisenziya — minimum oflayn möhləti (gün)'),
        ('LICENSE_MAX_OFFLINE_GRACE_DAYS', '14', 'INTEGER', '1', '365', 'Lisenziya — maksimum oflayn möhləti (gün)'),
        ('max_devices_per_tenant', '10', 'INTEGER', '1', '500', 'Maksimum cihaz sayı — Bu tenant üçün qeydiyyatdan keçə bilən terminal sayı.'),
        ('auto_update_enabled', 'false', 'BOOLEAN', NULL, NULL, 'Avtomatik yeniləmə aktivdir — Söndürülü olduqda proqram yeni versiyanı ARAŞDIRMIR (VDI/kiosk mühitləri üçün). Yandırmaq üçün aşağıdakı tenant kimliyi də doldurulmalıdır.'),
        ('auto_update_tenant_id', '', 'TEXT', NULL, NULL, 'Avtomatik yeniləmə — tenant kimliyi — Yeniləmə manifestinin hansı şirkət üçün oxunacağını göstərir (UUID). Boş qalsa yoxlama «tenant_id_missing» ilə dayanır.'),
        ('auto_update_check_interval_hours', '6', 'DECIMAL', '0.25', '168', 'Avtomatik yeniləmə — yoxlama tezliyi (saat) — Ölçülü kanalda işləyən müştəri üçün seyrəkləşdirilə bilər. Söndürmək üçün yuxarıdakı açar istifadə olunur — interval deyil.'),
        ('POS_MAX_DISCOUNT_PCT_CEILING', '100', 'DECIMAL', '0.01', '100', 'POS — maksimum endirim tavanı (%) — Satıcıya təyin edilə bilən ƏN YÜKSƏK endirim faizi. Əvvəl praktikada həmişə 100% idi — siyasət tətbiq olunmurdu.'),
        ('BENCHMARK_TREND_MONTHS', '6', 'INTEGER', '1', '36', 'Benchmark — trend pəncərəsi (ay) — Mağazalararası müqayisədə neçə aylıq tarixçə götürülür.'),
        ('BENCHMARK_OUTLIER_SIGMA_MULTIPLIER', '2.0', 'DECIMAL', '0.5', '5', 'Benchmark — kənarlaşma həddi (σ) — Neçə standart kənarlaşmadan sonra filial «kənarlaşma» sayılır. Kiçik şəbəkədə 2σ demək olar heç nə tapmır.'),
        ('AUDIT_LOG_DEFAULT_PAGE_SIZE', '100', 'INTEGER', '10', '500', 'Audit jurnalı — defolt səhifə ölçüsü'),
        ('AUDIT_LOG_MAX_PAGE_SIZE', '500', 'INTEGER', '10', '2000', 'Audit jurnalı — maksimum səhifə ölçüsü — Bir sorğuda oxunan maksimum sətir sayı — böyük dəyər UI-ni yavaşladır.'),
        ('EMAIL_SMTP_TIMEOUT_SECONDS', '15.0', 'DECIMAL', '3', '120', 'E-poçt — SMTP taymautu (saniyə) — Poçt serverinin cavabını neçə saniyə gözləyək. Kiçik dəyər yavaş provayderdə xatırlatmanı uğursuz edir; böyük dəyər fon işçisini kilidləyir.'),
        ('LICENSE_PAYMENT_REMINDER_OFFSET_DAYS', '-7,-3,-1,1,7', 'TEXT', NULL, NULL, 'Ödəniş xatırlatma cədvəli (gün) — Vergüllə ayrılmış günlər: mənfi = ödənişdən ƏVVƏL, müsbət = SONRA. Məsələn «-14,-7,-1» üç dəfə əvvəlcədən xəbərdarlıq deməkdir.'),
        ('SUPPORT_FIRST_RESPONSE_SLA_HOURS', '24', 'INTEGER', '1', '168', 'Dəstək — ilk cavab SLA-sı (saat) — Bu müddətdən sonra müraciət «SLA pozuldu» sayılır.'),
        ('SUPPORT_RESOLUTION_SLA_HOURS', '72', 'INTEGER', '1', '720', 'Dəstək — həll SLA-sı (saat)'),
        ('SUPPORT_SLA_AT_RISK_RATIO', '0.75', 'DECIMAL', '0.1', '1', 'Dəstək — «risk altında» nisbəti — SLA-nın bu hissəsi keçəndə müraciət «risk altında» kimi işarələnir.'),
        ('EMPLOYEE_DOCUMENT_EXPIRY_WARNING_DAYS', '30,14,7', 'TEXT', NULL, NULL, 'Sənəd bitməsi — xəbərdarlıq günləri — Vergüllə ayrılmış pillələr. Ekran ən böyük dəyəri pəncərə kimi götürür — ilk xəbərdarlıq ən erkən pillədə görünməlidir.'),
        ('PERFORMANCE_REVIEW_KPI_CATALOG', 'KEYFIYYET:İş Keyfiyyəti;MEHSULDARLIQ:Məhsuldarlıq;', 'TEXT', NULL, NULL, 'Performans — KPI kataloqu — Format: KOD:Etiket;KOD2:Etiket2. Kod dəyişsə köhnə qiymətləndirmələr həmin göstərici üzrə oxunmaz qalır.'),
        ('CURRENCY_CODE', 'AZN', 'TEXT', NULL, NULL, 'Valyuta kodu (ISO-4217) — Məbləğlərin yanında görünən üç hərfli kod: AZN, TRY, USD. Dəyişiklik proqram yenidən açılanda tətbiq olunur.'),
        ('MAX_UPLOAD_SIZE_BYTES', '5242880', 'INTEGER', '65536', '67108864', 'Yükləmə — maksimum fayl ölçüsü (bayt) — Sübut şəkli və aylıq hesabat faylına aiddir. Çox böyük hədd zəif kanalda yükləməni sonsuzlaşdırır.'),
        ('BACKUP_RETENTION_DAYS', '30', 'INTEGER', '7', '3650', 'Ehtiyat nüsxə — saxlanma müddəti (gün) — Bu müddətdən köhnə nüsxələr təmizlənir. Auditin tələb etdiyi minimumdan aşağı salmayın.'),
        ('WORKER_ABSENCE_SCAN_MINUTES', '60', 'INTEGER', '5', '1440', 'İşçi — icazəsiz qayıb skanı (dəq) — Qərar gün sərhədinə bağlıdır; daha tez skan yalnız gecikməni azaldır.'),
        ('WORKER_EXCEPTION_SCAN_MINUTES', '15', 'INTEGER', '5', '1440', 'İşçi — istisna skanı (dəq)'),
        ('WORKER_ANNUAL_LEAVE_SCAN_MINUTES', '30', 'INTEGER', '5', '1440', 'İşçi — illik məzuniyyət skanı (dəq)'),
        ('WORKER_LEAVE_ESCALATION_SCAN_MINUTES', '2', 'INTEGER', '1', '120', 'İşçi — qayıdış eskalasiyası (dəq) — Gecikən qayıdış təsdiqi bu tezlikdə yoxlanılır — kiçik dəyər daha cəld reaksiya.'),
        ('NTP_POLL_INTERVAL_SECONDS', '300', 'INTEGER', '30', '86400', 'NTP — sorğu intervalı (san) — Server saatının doğrulanma tezliyi. Cərimə hesablaması buna bağlıdır.'),
        ('NTP_QUERY_TIMEOUT_SECONDS', '3.0', 'DECIMAL', '0.5', '60', 'NTP — sorğu taymautu (san)'),
        ('NTP_MAX_DRIFT_SECONDS', '60', 'INTEGER', '1', '3600', 'NTP — maksimum icazəli sürüşmə (san) — Bundan çox fərq olsa saat «doğrulanmamış» sayılır və vaxt-kritik əməliyyatlar bloklanır.'),
        ('NTP_MAX_ROUND_TRIP_SECONDS', '2.0', 'DECIMAL', '0.1', '30', 'NTP — maksimum gediş-gəliş (san)'),
        ('NTP_SAMPLE_TTL_SECONDS', '1800', 'INTEGER', '60', '86400', 'NTP — nümunənin etibarlılıq müddəti (san)'),
        ('ERP_SYNC_PAGE_SIZE', '500', 'INTEGER', '10', '10000', '1C — səhifə ölçüsü'),
        ('ERP_SYNC_MAX_PAGES_PER_RUN', '10', 'INTEGER', '1', '1000', '1C — turda maksimum səhifə'),
        ('ERP_SYNC_MAX_PARALLEL_SERVERS', '4', 'INTEGER', '1', '32', '1C — paralel server sayı'),
        ('ERP_NAME_MATCH_THRESHOLD', '0.87', 'DECIMAL', '0.5', '1', '1C — ad uyğunluq həddi — 1C-dəki satıcı adının sistemdəki işçi ilə uyğunlaşma həddi.'),
        ('ERP_MATCH_AMBIGUITY_MARGIN', '0.05', 'DECIMAL', '0', '0.5', '1C — qeyri-müəyyənlik marjası — İki namizədin fərqi bundan azdırsa uyğunlaşma ŞÜBHƏLİ sayılır və əl ilə həll edilir.'),
        ('ERP_REQUEST_TIMEOUT_SECONDS', '30.0', 'DECIMAL', '1', '600', '1C — sorğu taymautu (san)'),
        ('DRIVE_MAX_RETRIES', '3', 'INTEGER', '0', '10', 'Google Drive — təkrar cəhd sayı'),
        ('DRIVE_REQUEST_TIMEOUT_SECONDS', '30.0', 'DECIMAL', '1', '600', 'Google Drive — sorğu taymautu (san)'),
        ('DRIVE_TOKEN_REFRESH_MARGIN_SECONDS', '60', 'INTEGER', '10', '3600', 'Google Drive — token yeniləmə marjası (san)'),
        ('TELEGRAM_REQUEST_TIMEOUT_SECONDS', '15', 'INTEGER', '1', '300', 'Telegram — sorğu taymautu (san)'),
        ('INTER_BRANCH_CHAT_ENABLED', '1', 'BOOLEAN', NULL, NULL, 'Filiallar arası danışıq — Söndürüldükdə YENİ filial danışığı başlamır. MÖVCUD yazışmalar SİLİNMİR və arxivdə oxunmağa açıq qalır — bu açar tarixçəyə toxunmur.'),
        ('INTER_BRANCH_ALLOWED_ROLES', 'HAMISI', 'TEXT', NULL, NULL, 'Filiallar arası danışığı kim başlada bilər — Seçilən roldan YUXARI olanlar da başlada bilər. Bu hədd «Dəstəklə əlaqə» icazəsini ƏVƏZ ETMİR, onun üstünə gəlir.'),
        ('CHAT_LOG_RETENTION_DAYS', '730', 'INTEGER', '30', '3650', 'Söhbət jurnalı — saxlanma müddəti (gün) — Söhbət Arxivi defolt olaraq bu müddəti göstərir və bundan köhnə yazışmaları «müddəti keçib» kimi nişanlayır. MESAJ SİLİNMİR — arxivdə tarix aralığını genişləndirməklə hamısı oxunur.'),
        ('CHAT_NOTIFICATION_SOUND_ENABLED', '1', 'BOOLEAN', NULL, NULL, 'Söhbət — yeni mesaj səsi — Yeni mesaj gələndə sistem bildiriş səsi çalınır. Səs ƏLAVƏDİR — söndürülsə də mesaj ekranda görünür və sayğac artır.'),
        ('CHAT_POLL_INTERVAL_SECONDS', '15', 'INTEGER', '5', '300', 'Söhbət — yenilənmə aralığı (san) — Söhbət ekranı yeni mesajları bu aralıqla soruşur. Qısa aralıq daha cəld görünür, lakin hər terminal üçün sorğu sayını artırır.'),
        ('TELEGRAM_NOTIFY_MODE', 'HAMISI', 'TEXT', NULL, NULL, 'Telegram — texniki dəstək bildirişi — YALNIZ TELEGRAM-A TƏSİR EDİR. Müraciət hər rejimdə proqramdakı «Texniki Dəstək» bölməsinə düşür — bu parametr mesajı SİLMİR, yalnız telefona bildiriş gedib-getməyəcəyini təyin edir. «DEAKTİV» seçən Root mesajları itirmir, sadəcə onları proqramdan oxuyur.'),
        ('UPDATE_DOWNLOAD_TIMEOUT_SECONDS', '300.0', 'DECIMAL', '30', '7200', 'Yeniləmə — endirmə taymautu (san)'),
        ('SCHEDULER_NIGHTLY_HOUR', '3', 'INTEGER', '0', '23', 'Planlayıcı — gecə işlərinin saatı — Ağır gecə işləri (hesabat, təmizləmə) bu saatda başlayır.'),
        ('SCHEDULER_POLL_INTERVAL_MINUTES', '15', 'INTEGER', '1', '1440', 'Planlayıcı — yoxlama intervalı (dəq)'),
        ('SCHEDULER_LEASE_MINUTES', '30', 'INTEGER', '1', '1440', 'Planlayıcı — icra kilidi (dəq) — Eyni işin iki terminalda paralel başlamasının qarşısını alır.'),
        ('SCHEDULER_MAX_ATTEMPTS', '3', 'INTEGER', '1', '20', 'Planlayıcı — maksimum təkrar cəhd'),
        ('SHIFT_SWAP_HISTORY_PAGE_SIZE', '50', 'INTEGER', '10', '500', 'Növbə dəyişmə tarixçəsi — səhifə ölçüsü')
      ) AS c(limit_key, limit_value, value_type, min_value, max_value, description_az)
    ON CONFLICT (tenant_id, limit_key) DO NOTHING;

    GET DIAGNOSTICS v_inserted = ROW_COUNT;
    RETURN v_inserted;
END;
$function$;

-- ───────────────────────────────────────────────────────────────────────────
--  2) MÖVCUD TENANT-LAR
-- ───────────────────────────────────────────────────────────────────────────
--  Mənbə `license_tenants`-dır — «tenant siyahısı» anlayışının yeganə mənbəyi odur
--  (yeni tenant trigger-i də ona bağlıdır). `system_limits`-in özündən DISTINCT
--  çəksəydik, heç bir parametri olmayan tenant — yəni məhz bu faylın hədəfi —
--  sükutla kənarda qalardı.
SELECT kompasos.seed_root_catalog(t.tenant_id)
  FROM kompasos.license_tenants t;

-- ───────────────────────────────────────────────────────────────────────────
--  3) YENİ TENANT-LAR
-- ───────────────────────────────────────────────────────────────────────────
--  `seed_break_parameters_for_new_tenant` (00-base-schema + 012) QALIR: o, fasilə
--  parametrləri ilə yanaşı `leave_types` sətirlərini də yaradır, yəni bu funksiya
--  onu əvəz etmir. İkisi eyni açarlara toxunsa da `ON CONFLICT DO NOTHING` sayəsində
--  sıradan asılı deyil.
CREATE OR REPLACE FUNCTION kompasos.seed_root_catalog_for_new_tenant()
 RETURNS trigger
 LANGUAGE plpgsql
 SET search_path TO 'kompasos', 'public', 'pg_catalog'
AS $function$
BEGIN
    PERFORM kompasos.seed_root_catalog(NEW.tenant_id);
    RETURN NEW;
END;
$function$;

--  `CREATE TRIGGER ... IF NOT EXISTS` PostgreSQL-də yoxdur, ona görə əvvəlcə DROP.
--  Faylın təkrar icrası bu səbəbdən təhlükəsizdir.
DROP TRIGGER IF EXISTS trg_seed_root_catalog ON kompasos.license_tenants;
CREATE TRIGGER trg_seed_root_catalog
    AFTER INSERT ON kompasos.license_tenants
    FOR EACH ROW EXECUTE FUNCTION kompasos.seed_root_catalog_for_new_tenant();

COMMIT;
