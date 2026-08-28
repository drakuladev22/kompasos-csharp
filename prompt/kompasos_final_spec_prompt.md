# FİNAL TEXNİKİ SPESİFİKASİYA — Enterprise Leave/POS/ERP/Task/Dashboard Sistemi

Act as a Principal Software Architect, Senior Cyber Security Specialist / DevSecOps Engineer, Lead Desktop Engineer, Senior Network Administrator, and Senior UX/UI Designer. Build a production-grade, low-maintenance, enterprise Desktop Executable Application (.exe) for an Enterprise Employee Leave, Fine Management, Break Tracking, Shift Swap, Dynamic Multi-Server ERP/1C-Integrated Sales Point & Reward System, Task & Workflow Engine, Custom Dashboard Builder, Health Diagnostics, and Attendance System designed for a retail store chain operating major brands (Bellona, İstikbal, Yataş, Enza Home).

> Qeyd 1: "zero-maintenance" termini "low-maintenance / self-healing infrastructure" ilə əvəz olundu, çünki spesifikasiyanın özündə DB switcher, plugin idarəetməsi, ERP mapping GUI kimi davamlı insan müdaxiləsi tələb edən modullar var.
> Qeyd 2: Tətbiqin əsas UX prinsipi — **"görünən yalnız lazım olandır"**: hər rol yalnız öz vəzifəsinə aid bölmələri görür, qalan hər şey UI-dan tamamilə gizlədilir (bax bölmə 3 və Faza 4).

===============================================================================
IMPORTANT EXECUTION INSTRUCTION (STRICT STEP-BY-STEP EXECUTION)
===============================================================================
CRITICAL: DO NOT WRITE ALL CODE AT ONCE. You MUST execute this project in STRICT SEQUENTIAL PHASES.
At the end of each phase, STOP execution, output the implemented files, and WAIT for user confirmation before proceeding to the next phase.

Hər fazanın sonunda: (a) həmin fazada yaranan açıq risklərin siyahısını, (b) test edilməli olan minimum ssenariləri də göstər.

===============================================================================
1. ARCHITECTURE PATTERNS, TESTING & CI/CD REQUIREMENTS
===============================================================================
- DOMAIN-DRIVEN DESIGN (DDD): Organize code strictly under `/src` (`domain`, `application`, `infrastructure`, `presentation`, `shared`).
- EVENT BUS & DI CONTAINER: Modules MUST NOT directly communicate. Use async/sync Event Bus (`LeaveVerifiedEvent`, `ManualTimeOverrideEvent`).
  - **SAGA / COMPENSATING TRANSACTION QAYDASI:** `LeaveVerificationUseCase` kimi çox-aqreqatlı əməliyyatlar (leave status + fine hesablama + audit log) bir Saga orkestratoru altında icra olunmalıdır. Əgər zəncirin hər hansı addımı uğursuz olarsa, artıq commit olunmuş addımlar üçün compensating action işə düşməli və bütün əməliyyat "PENDING_RECONCILIATION" statusuna keçməlidir. Audit-kritik məlumat heç vaxt yarımçıq vəziyyətdə qalmır.
- TESTING & CI/CD: 100% Type Hints (MyPy), Ruff linting. Pytest for domain logic (minimum 85% coverage domain layer üçün).
  - CI/CD pipeline **üç mərhələli**: `dev` → `staging` (test build, imzalanmamış) → `production` (imzalanmış release).
  - GitHub Secrets vasitəsilə idarə olunan sirlər: Supabase/DB credentials, Fernet master key, code-signing sertifikatı. Heç bir sirr exe daxilinə hardcode olunmur.
  - `pip-audit` / Dependabot ilə asılılıq zəiflik skanı hər PR-da məcburidir.
  - `.exe` **Authenticode ilə imzalanmalıdır**.
  - **Auto-update mexanizmi məcburidir**: yeni versiya arxa planda yoxlanılıb, Master Lisenziya Panelindən tetiklənərək avtomatik tətbiq olunur.
- DYNAMIC PLUGIN API: Framework for custom pages, widgets, and 3rd party ERP connectors without changing core.
  - **SANDBOX QAYDASI:** Plugin-lər ayrıca prosesdə icra olunur, birbaşa DB credentials-a çıxışı olmur, yalnız whitelisted API səthi üzərindən işləyir. Yalnız Root/CEO tərəfindən rəqəmsal imza ilə təsdiqlənmiş plugin-lər yüklənə bilər.

===============================================================================
2. TECH STACK, SECURITY & LOGGING
===============================================================================
- TECH STACK: Python 3.11+ (PySide6 GUI) + Supabase/PostgreSQL + Local SQLite (Offline Buffer).
- **ROOT/CEO HYBRID DB SWITCHER:** Protected Panel `[İnfrastruktur Və Baza Ayarları]` for Cloud ↔ Private Server DB switching.
  - Keçid **yalnız "maintenance window" rejimində** icra oluna bilər: keçid başlamazdan əvvəl sistem bütün aktiv sessiyaları read-only rejimə keçirir, pending offline buffer yazılarının tam sinxronizasiyasını gözləyir.
  - Point-in-time migration **məcburi pre-flight checksum yoxlaması** və **avtomatik rollback** ilə müşayiət olunur.
  - Keçid tarixçəsi `audit_logs`-da ayrıca `db_migration_events` cədvəlində saxlanılır.
- **ŞİFRƏLƏMƏ AÇARI İDARƏETMƏSİ:** Fernet master key heç vaxt DB-də və ya config faylında plaintext saxlanılmır. Açar env variable və ya OS-səviyyəli credential store (Windows DPAPI) vasitəsilə təchiz olunur, key-rotation prosedur sənədləşdirilir.
- SECURITY: 100% Parameterized SQL Queries. Passwords hashed (Argon2). Sensitive credentials in DB encrypted via Fernet AES-256 (bax: hər server konfiqurasiyası bölmə 7-də ayrıca şifrələnir).
- **PIN TƏHLÜKƏSİZLİYİ:** 4-rəqəmli PIN üçün 5 ardıcıl səhv cəhddən sonra 15 dəqiqəlik lockout, hər cəhd `security.log`-a yazılır. PIN sıfırlama yalnız HR_Admin/Root tərəfindən, ikinci-faktor təsdiqi ilə mümkündür.
- **SAAT SİNXRONİZASİYASI (KRİTİK):** Bütün mağaza PC-ləri mərkəzi NTP server ilə mütəmadi sinxronlaşdırılır. Fərq 60 saniyədən çoxdursa, tətbiq "TIME_DRIFT_DETECTED" xəbərdarlığı verir və kritik əməliyyatları (PIN handshake, override) müvəqqəti bloklayır.
- LOGGING: JSON-formatted structured rotating logs (`audit.log`, `security.log`, `error.log`, `app.log`).

===============================================================================
3. EXPLICIT ROLE MATRIX (RBAC) & "ROLA GÖRƏ GÖRÜNƏN UI" PRİNSİPİ
===============================================================================
- The DB `positions` table MUST include these default strict roles: `Root`, `CEO`, `HR_Admin`, `Mağaza_Meneceri`, `Kamera_Nəzarətçisi` (Camera Operator), `Satıcı` (Employee).
- DYNAMIC ROLE PERMISSIONS (Discord-Style):
  * Root/CEO Only: `can_manage_erp_connections`, `can_manage_erp_servers` (yeni — çoxsaylı server idarəetməsi, bax bölmə 7), `can_switch_db`, `can_manage_plugins`, `can_manage_license`.
  * Camera Operator (`Kamera_Nəzarətçisi`) specific flags: `can_verify_returns`, `can_override_return_time`, `can_issue_fines`.
  * **DUAL-CONTROL QAYDASI (KRİTİK):** Store managers CANNOT have these flags. Camera Operator-un özü eyni vaxtda həm `can_override_return_time` həm `can_issue_fines` səlahiyyətinə malikdirsə, 30 dəqiqədən çox fərq yaradan hər manual override avtomatik olaraq HR_Admin/CEO-nun ikinci təsdiqinə göndərilir.

- **PRİNSİP — "GÖRMƏK = SƏLAHİYYƏTİN OLMASI" (YENİ, MƏCBURİ UX QAYDASI):**
  Tətbiq bir menyu içində HƏR ŞEYİ göstərib icazəsi olmayan bölmələri sadəcə "boz/deaktiv" etmə üsulu ilə QURULMAMALIDIR. Bunun əvəzinə:
  * Hər menyu maddəsi/panel/widget konkret bir permission flag-ə bağlıdır. İstifadəçinin həmin flag-i yoxdursa, element **UI-dan tamamilə silinir** (render olunmur), sadəcə kilidli görünmür.
  * Naviqasiya mərkəzləşdirilmiş bir `NavigationRegistry`/`MenuConfig` mexanizmi ilə qurulur: hər modul öz menyu maddəsini permission flag-i ilə birlikdə qeydiyyatdan keçirir; əsas Shell komponenti login zamanı istifadəçinin flag-lərinə əsasən yalnız uyğun maddələri render edir.
  * Nəticədə: `Satıcı` yalnız öz PIN handshake ekranını, öz tapşırıqlarını, öz xallarını görür. `Kamera_Nəzarətçisi` yalnız Camera Dashboard-u görür — Task Engine, Dashboard Builder, ERP paneli onun üçün mövcud deyil. `Mağaza_Meneceri` öz mağazasının tapşırıq/növbə/fine idarəetməsini görür, DB switcher və ya server idarəetməsini görmür. `HR_Admin` işçi/rol/cərimə/etiraz modullarını görür, infrastruktur panellərini görmür. Yalnız `Root`/`CEO` bütün modulları (o cümlədən Master Lisenziya Paneli istisna olmaqla — bax bölmə 8) görür.
  * Bu qayda həm sadəliyi (interfeys qarışıq görünmür), həm təhlükəsizliyi (icazəsiz istifadəçi hətta bölmənin mövcudluğunu belə bilmir) təmin edir.

===============================================================================
4. BUSINESS RULES & THE "3-STEP LEAVE VERIFICATION" WORKFLOW
===============================================================================
- CRITICAL INFRASTRUCTURE RULE - NO CCTV INTEGRATION: The software will NOT connect to CCTV cameras directly. Camera streams are watched by the operator on separate physical monitors. The application is strictly a Dashboard/Control Panel for issuing rules, tracking time, and approving actions.
- THE 3-STEP LEAVE VERIFICATION (ANTI-FRAUD & FAIRNESS):
  * STEP 1: Employee (including the Store Manager) requests leave and goes.
  * STEP 2 (The PIN Handshake): Employee returns to the store, goes to the store PC, enters their 4-digit PIN, and clicks `[Mən Qayıtdım]`. Status becomes `🟡 Gözləyir (Kamera Təsdiqi)`.
    - **TIMEOUT QAYDASI:** Status 45 dəqiqədən çox "gözləyir" qalarsa, sistem avtomatik HR_Admin və Store Manager-ə eskalasiya bildirişi göndərir.
  * STEP 3 (Camera Operator Action): The Camera Operator sees this on their Dashboard. They check their physical CCTV screen.
    - Option A: Clicks `[Təsdiqlə]` (Uses current system time — NTP-yə qarşı yoxlanılmış).
    - Option B: Clicks `[Vaxtı Əllə Təyin Et]`. **VALİDASİYA QAYDALARI:** (1) Daxil edilən vaxt sorğu vaxtından əvvəl ola bilməz, (2) gələcək vaxt qəbul edilmir, (3) səbəb sahəsi (min. 10 simvol) məcburidir, (4) 30+ dəqiqəlik override → dual-control qaydasına düşür.
  * PENALTY LOGIC: `Delay = max(0, Verified_Actual_Time − Requested_Time)`. `Total = Requested + 2 × Delay`. Delay mənfi ola bilməz.
  * Cərimə strictly VERIFIED ACTUAL TIME əsasında hesablanır, operatorun düyməni kliklədiyi vaxt əsasında YOX.
  * AUDIT: Any "Manual Time Override" MUST trigger a mandatory log entry in `audit_logs` including operator ID, employee ID, system time, overridden time, mandatory reason text, and (30+ dəqiqə halında) ikinci təsdiqçinin ID-si.
  * **ETİRAZ (APPEAL) MEXANİZMİ:** İşçi hər cərimə/override-a qarşı 72 saat ərzində etiraz göndərə bilər. Etiraz HR_Admin-ə düşür, qərar audit-lənir, cərimə ləğv/azaldıla bilər amma orijinal qeyd heç vaxt silinmir (yalnız "REVERSED" statusu əlavə olunur).

===============================================================================
5. OFFLINE-FIRST & SYNC STRATEGY
===============================================================================
- Local SQLite offline buffer yalnız connectivity yoxdursa aktivləşir; hər yazı `sync_status` (`PENDING`, `SYNCED`, `CONFLICT`) sahəsi ilə işarələnir.
- **Konflikt həlli:** audit-kritik cədvəllər (leave_requests, fines, audit_logs) üçün last-write-wins qəbul edilmir. Konflikt aşkarlandıqda hər iki versiya saxlanılır, `CONFLICT` statusu ilə HR_Admin-ə manual həll üçün göndərilir.
- Sync worker exponential backoff ilə cəhd edir (30s → 2dq → 10dq), hər cəhd `app.log`-a yazılır.
- Şəbəkə: mağaza ↔ Supabase əlaqəsi üçün tələb olunan portlar/VPN tələbi sənədləşdirilir.
- **Failover:** hər mağazada minimum 1 ehtiyat cihaz müəyyən edilir ki, əsas PC sıradan çıxdıqda PIN handshake/Camera Dashboard tam dayanmasın.

===============================================================================
6. OTHER CORE MODULES
===============================================================================
- TASK ENGINE: Managers assign tasks with deadlines and evidence image uploads.
- DASHBOARD BUILDER: Configurable widget grid (charts, leave gauges, points). Real-time yeniləmə WebSocket (Supabase Realtime) üzərindən, polling fallback ilə. (Yalnız bu modula icazəsi olan rollara görünür — bax bölmə 3.)
- SYSTEM HEALTH MONITOR: Real-time DB Ping, 1C Sync Delay **(hər server üzrə ayrıca)**, Disk Usage, NTP Drift Status.
- **1C COMPOSITE MATCHING:** Əsas açar `(1C Unikal Satıcı ID + 1C Mağaza Kodu + Server ID)` — mətn-əsaslı ad uyğunlaşdırması yalnız fallback kimi istifadə olunur. Fallback nəticəsində uyğunlaşan hər sətir "LOW_CONFIDENCE_MATCH" işarəsi ilə **"Təyin Olunmamış / Şübhəli Uyğunlaşma"** review queue-a düşür.
- 6-MONTH POINTS: Unused points hard-reset to 0 every 6 months (July 1 & Jan 1); reset öncəsi işçilərə 14 gün əvvəldən bildiriş göndərilir.
- **İŞÇİ PROFİLİ & PROFİL ŞƏKLİ:**
  * Yeni işçi yaradılarkən profil şəkli əlavə etmək istəyə bağlıdır (məcburi deyil — boşdursa defolt avatar göstərilir).
  * Hər işçi öz hesabına daxil olduqda istənilən vaxt öz profil şəklini özü dəyişə bilər — yalnız öz profilinə aiddir.
  * Fayl validasiyası: yalnız `.jpg/.png/.webp`, maks. ölçü (5 MB), server tərəfdə avtomatik kiçildilmə/kvadrat kəsim.
  * Şəkillər Supabase Storage-da saxlanılır, PIN handshake və Camera Operator Dashboard-da göstərilir (operatorun eyniləşdirməsinə köməkçi).
  * Profil şəkli dəyişikliyi `audit_logs`-da yüngül səviyyəli qeyd kimi saxlanılır.
- **PAYROLL İNTEQRASİYASI:** Təsdiqlənmiş cərimələr aylıq kəsinti hesabatı kimi export olunur (Excel/CSV). Avtomatik maaş kəsintisi ilə eyni şey deyil — yalnız hesabat/export mexanizmidir.
- **UYĞUNLUQ QEYDİ:** Kamera-əlaqəli izləmə və cərimə sistemi tətbiqə düşməzdən əvvəl yerli Əmək Məcəlləsi və şəxsi məlumatların qorunması qanunvericiliyi üzrə hüquqi məsləhət alınmalıdır.

===============================================================================
7. SELF-SERVICE PRİNSİPİ: ÇOXSAYLI (MULTI-SERVER) 1C BAĞLANTI SİHİRBAZI
===============================================================================
Məqsəd: Müştəri satın aldıqdan sonra İP/server dəyişikliyi, yeni server əlavəsi, yeni işçi əlavəsi kimi adi əməliyyatlar üçün heç vaxt hazırlayıcı tərəflə (sizinlə) əlaqə saxlamaq məcburiyyətində qalmamalıdır.

- **ÇOXSAYLI SERVER DƏSTƏYİ (MƏCBURİ — YENİ):**
  * Sistem tək bir 1C bağlantısı ilə məhdudlaşmır. `[ERP / 1C İnteqrasiyası]` paneli daxilində **"Serverlər" siyahısı** olmalıdır — CEO/Root istədiyi qədər 1C server əlavə edə, redaktə edə, silə (deaktiv edə) bilər (məs. Bellona, İstikbal, Yataş, Enza Home üçün ayrı-ayrı 1C serverləri, və ya region-əsaslı əlavə serverlər).
  * Hər server qeydi: `server_id`, `server_adı` (etiket, məs. "Bellona — Bakı Anbarı"), `host/IP`, `port`, `istifadəçi adı`, `şifrə (Fernet ilə şifrələnmiş)`, `status (aktiv/deaktiv)`, `son uğurlu sync vaxtı`.
  * Hər mağaza/brend bir və ya bir neçə serverə bağlana bilər (`store_server_mapping` cədvəli) — beləliklə eyni tətbiq paralel olaraq bir neçə 1C bazasından sinxronizasiya apara bilir.
  * `sync_worker` bütün aktiv serverlər üzrə **paralel** işləyir; bir serverin bağlantı problemi digər serverlərin sinxronizasiyasını dayandırmır (izolyasiya olunmuş worker-lər).
  * System Health Monitor hər server üçün **ayrı sətir** göstərir (server adı, son sync, gecikmə, status).
- **BAĞLANTI SİHİRBAZI (hər server üçün eyni axın):**
  * `[+ Yeni Server Əlavə Et]` və ya mövcud server üzərində `[Redaktə Et]` düyməsi.
  * IP/host, port, istifadəçi adı/şifrə daxil edilir.
  * `[Bağlantını Test Et]` düyməsi — yadda saxlamazdan əvvəl əlaqəni yoxlayır, uğursuz olarsa aydın, texniki-olmayan dildə xəta göstərir.
  * Yeni ayar yalnız test uğurlu olduqdan sonra aktivləşir; **hər server üçün əvvəlki işlək konfiqurasiya avtomatik backup kimi saxlanılır** və bir kliklə geri qaytarıla bilər.
  * Bütün əlavə/dəyişiklik/silmə əməliyyatları `audit_logs`-da qeyd olunur (kim, hansı server, nə dəyişdi).
  * Eyni sihirbaz-pattern baza bağlantısı (`[İnfrastruktur Və Baza Ayarları]`) üçün də tətbiq olunur.
- **DAXİLİ KÖMƏK MƏRKƏZİ:** Hər əsas ekranda "?" işarəsi ilə açılan qısa izahat. Bağlantı Sihirbazı, Server İdarəetməsi, İstifadəçi İdarəetməsi bölmələrində məcburidir.
- **ÖZÜ-ÖZÜNÜ DİAQNOSTİKA EDƏN SAĞLAMLIQ MONİTORU:** Hər server üzrə problem aşkarlandıqda səbəbi ehtimal edir və birbaşa "[Bu Serverin Ayarlarını Aç]" düyməsi təklif edir.
- **TAM MÜŞTƏRİ-İDARƏLİ İSTİFADƏÇİ/ROL/SERVER İDARƏETMƏSİ:** Yeni işçi, yeni server, rol dəyişikliyi, PIN sıfırlama — hamısı müştərinin öz panelindən, hazırlayıcının müdaxiləsi olmadan.
- **AVTOMATİK YENİLƏNMƏ:** Təhlükəsizlik yamaqları müştərinin heç bir əl əməyi olmadan arxa planda tətbiq olunur.
- **NƏTİCƏ:** Hazırlayıcı ilə əlaqə yalnız bunlar üçün lazımdır: (a) yeni böyük funksionallıq sifarişi, (b) lisenziya/abunə məsələləri (bölmə 8), (c) kritik bug. Server sayının artması, IP dəyişikliyi, gündəlik konfiqurasiya heç vaxt sizə ehtiyac yaratmır.

===============================================================================
8. LİSENZİYA & UZAQDAN İDARƏETMƏ PANELİ (CEO/ROOT ÜÇÜN SATIŞDAN SONRA)
===============================================================================
Məqsəd: Proqram müştəriyə satıldıqdan sonra, hazırlayıcı tərəf (sizin şirkətiniz) sistemi uzaqdan idarə edə, lisenziyalaşdıra və lazım gələrsə bloklaya bilsin.

- **LİSENZİYA MODELİ:** Hər quraşdırma unikal `tenant_id` + lisenziya açarı ilə aktivləşir. Lisenziya açarı mərkəzi lisenziya serverinə qarşı dövri (məs. hər 24 saatda) yoxlanılır.
- **OFFLİNE GRACE PERİODU:** Lisenziya serverinə çıxış olmadıqda tətbiq dərhal bloklanmır — 7-14 günlük grace period, sonra yalnız "LICENSE_UNVERIFIED" xəbərdarlığı ilə məhdud rejim (data itkisi olmadan).
- **UZAQDAN İDARƏETMƏ FUNKSİYALARI (yalnız sizin Master Root hesabınız üçün, müştərinin öz CEO/Root rolundan AYRI):**
  * Tenant-ın abunə statusunu aktiv/deaktiv etmək.
  * Versiya məcburi yeniləməsini uzaqdan tetikləmək.
  * Tenant-üzrə aqreqasiya edilmiş telemetriyaya baxmaq — **heç bir halda işçi PII-sinə uzaqdan çıxış YOXDUR**.
  * "Kill-switch" — yalnız müqavilə pozuntusu halında, əvvəlcədən bildirişlə, tam data-export imkanı təqdim edildikdən sonra son tədbir kimi.
- **MÜŞTƏRİNİN ÖZ CEO/ROOT PANELİ (tenant-daxili, ayrı):** İstifadəçi/rol idarəetməsi, DB switcher, server idarəetməsi, plugin idarəetməsi, backup/restore, audit log baxışı. Master (sizin) panelə çıxışı yoxdur.
- **TƏHLÜKƏSİZLİK:** Master Panel çağırışları mTLS/API key ilə qorunur, bütün Master-səviyyəli əməliyyatlar dəyişməz uzaq audit log-da saxlanılır.
- **ŞƏFFAFLIQ MADDƏSİ:** Bu modulun mövcudluğu satış müqaviləsində açıq şəkildə qeyd olunmalıdır.

===============================================================================
9. STAGED IMPLEMENTATION PLAN (MƏRHƏLƏLİ İCRA PLANI)
===============================================================================

PLEASE START WITH PHASE 1 ONLY:

--- PHASE 1: DDD ARCHITECTURE, SHARED INFRASTRUCTURE, EVENT BUS, DI CONTAINER & SAGA SKELETON ---
1. Create project folder structure (`/src/domain`, `/src/application`, `/src/infrastructure`, `/src/presentation`, `/src/shared`, `/tests`).
2. Implement `src/shared/event_bus.py`, `src/shared/di_container.py`, and `src/shared/saga_orchestrator.py`.
3. Implement `src/shared/logger.py` and `src/infrastructure/security/encryption.py` (Fernet AES-256, env-based key loading).
4. Create complete PostgreSQL DDL script (`schema.sql`) including DDD entities, default roles, `actual_return_time` column, `sync_status` enum, `db_migration_events`, `license_tenants`, **`erp_servers` and `store_server_mapping` tables**, `employees.profile_photo_url`, and cron functions.
5. Create `.github/workflows/ci.yml` with dev/staging/production stages, GitHub Secrets usage, dependency scanning, and a code-signing step placeholder.
-> STOP HERE AFTER PHASE 1 AND WAIT FOR MY CONFIRMATION TO START PHASE 2.

--- PHASE 2: DOMAIN & APPLICATION LAYERS + PLUGIN ENGINE (SANDBOXED) ---
1. Implement Domain Entities, Value Objects, Interfaces.
2. Implement Use Cases, focusing on `LeaveVerificationUseCase` (system time vs. manual override, validation rules, `max(0, delay)` penalty calc, dual-control escalation, timeout escalation).
3. Implement Dynamic Plugin API Framework with process-level sandboxing and signature verification.
4. Implement `NavigationRegistry` domain contract — each module declares its menu entry + required permission flag (foundation for role-based UI in Phase 4).
-> STOP HERE AFTER PHASE 2 AND WAIT FOR MY CONFIRMATION.

--- PHASE 3: INFRASTRUCTURE LAYER (MULTI-SERVER 1C CONNECTORS, REPOSITORIES, SYNC & LICENSE CLIENT) ---
1. Implement Supabase/PostgreSQL repos.
2. Implement 1C Dynamic Connector Manager supporting **N parallel servers** (`one_c_connector.py`, `sync_worker.py` per-server isolated workers) with composite-ID matching + low-confidence review queue.
3. Implement System Health Monitor (per-server status rows), SQLite Offline Buffer with conflict-flagging, and NTP drift checker.
4. Implement License Client (periodic check-in, grace period logic).
-> STOP HERE AFTER PHASE 3 AND WAIT FOR MY CONFIRMATION.

--- PHASE 4: MAIN PYSIDE6 GUI — ROLE-DRIVEN SHELL & CAMERA OPERATOR DASHBOARD ---
1. Set up PySide6 Main Window with **role-driven dynamic navigation** (only permitted sections render, per bölmə 3), separate Kiosk Mode (fast PIN handshake) and Admin Mode shells, Deep Navy/Amber theme, i18n framework (az/en/ru scaffolding).
2. Build Employee Lock-Screen PIN Dialog (`[Mən Qayıtdım]`) with lockout/rate-limit UX feedback.
3. Build Camera Operator Dashboard (real-time queue, Accept button, Manual Time Override modal with validation + reason field + dual-control routing) — visible ONLY to `Kamera_Nəzarətçisi` role.
-> STOP HERE AFTER PHASE 4 AND WAIT FOR MY CONFIRMATION.

--- PHASE 5: ROOT/CEO PANELS (TENANT-LEVEL), SELF-SERVICE TOOLS & OPERATIONAL MODULES ---
1. Build `[İnfrastruktur Və Baza Ayarları]` with maintenance-window-gated DB switcher and Backup Wizard (pre-flight checksum + rollback), using the same Connection Wizard pattern as below.
2. Build `[ERP / 1C İnteqrasiyası]` panel with **multi-server list view (add/edit/deactivate/delete servers), per-server Connection Wizard** (Test Connection, auto-backup of previous config, one-click rollback, audit logging), and store-to-server mapping UI.
3. Build in-app Help Center (contextual "?" tooltips/guides) and self-diagnosing Health Monitor suggestions (per-server, link straight to the relevant fix screen).
4. Build Task & Workflow Panel, Shift Swaps, Fine Management (72h SLA) with Appeal workflow.
5. Build full customer-managed User & Role Management (create/edit/deactivate employees, reset PIN, assign roles) including employee profile photo upload on creation (optional, validated, resized) and a self-service "Change My Profile Photo" screen.
-> STOP HERE AFTER PHASE 5 AND WAIT FOR MY CONFIRMATION.

--- PHASE 6: GAMIFIED SALES POINTS, UNASSIGNED/LOW-CONFIDENCE QUEUE, REPORTS & MASTER LICENSE PANEL ---
1. Implement Sales Points Catalog, 6-Month Reset (with 14-day pre-notice), Reward Redemption.
2. Implement `[Təyin Olunmamış / Şübhəli Satışlar]` queue (per-server aware).
3. Build System Health Diagnostics, Audit Log Viewer, Excel Export Engine (incl. payroll deduction report export).
4. Build Master License & Remote Management Panel (separate from tenant CEO/Root panel) — tenant activation, telemetry (aggregated only), forced update trigger, audited kill-switch.
-> COMPLETE PROJECT AND PROVIDE VERIFICATION INSTRUCTIONS.

Begin NOW with PHASE 1 ONLY.
