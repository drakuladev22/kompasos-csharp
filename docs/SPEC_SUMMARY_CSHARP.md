# KompasOS SPEC — C# Miqrasiya İşçi Xülasəsi

> Bu, `KOMPASOS_FULL_SPEC_EXTRACTED.md`-in C#/WPF miqrasiyası üçün istinad
> xülasəsidir. Faktlar SPEC-dən çıxarılıb. Ziddiyyət halında SPEC üstünlük təşkil edir.

## 1. Miqyas Rəqəmləri
- **DB:** 105 cədvəl, 1193 sütun, 262 FK, 142 indeks, 147 trigger, 107 funksiya, 37 RLS siyasəti (31 cədvəldə)
- **Rollar:** 7 (`ROOT`, `CEO`, `ADMIN`, `HR_ADMIN`, `STORE_MANAGER`, `CAMERA_OPERATOR`, `SELLER`)
- **RolePriority pillələri:** 5 (`ROOT=0 < EXECUTIVE=1 < ADMIN=2 < OPERATIONAL=3 < STAFF=4`)
- **Permission-flag:** 64 `can_*`; **HardlockLevel** 4 pillə (`NONE`, `DELEGABLE`, `ROOT_CEO`, `ROOT_ONLY`)
- **ROOT_ONLY flag-lər (8):** `can_manage_system_limits`, `can_manage_root_control`, `can_manage_break_glass`, `can_switch_db`, `can_manage_developer_panel`, `can_manage_infrastructure`, `can_manage_vendor_maintenance`, `can_publish_app_releases`
- **Ekranlar:** 48 sinif, 47 menyu maddəsi 9 bölmədə
- **ROOT parametrləri:** 232 açar (68 prefiks) `system_limits` cədvəlində
- **Face Control anti-fraud bəndləri:** 18
- **FaceGateOutcome (8):** `ALLOWED`, `ALLOWED_LOW_CONFIDENCE`, `RETRY`, `BLOCKED`, `LOCKED`, `MANUAL_APPROVAL_REQUIRED`, `DUAL_CONTROL_REQUIRED`, `NOT_APPLICABLE`
- **Liveness hərəkətləri (3):** `BLINK`, `HEAD_TURN`, `SMILE`
- **Face tətbiq nöqtələri (4):** `STEP_A`, `STEP_1`, `STEP_2`, `LOGIN`

## 2. Dizayn Sistemi

### Brend Sabitləri (temadan asılı deyil)
| Ad     | Hex        |
|--------|------------|
| Navy   | `#0B1D3A`  |
| Amber  | `#F5A623`  |
| Mint   | `#2DD4BF`  |

### Rəng Rol Tokenləri
| Token          | Light      | Dark       |
|----------------|------------|------------|
| bg-primary     | `#FFFFFF`  | `#12151B`  |
| bg-surface     | `#F2F2F4`  | `#1B1F26`  |
| bg-content     | `#F5F5F7`  | `#0B0D11`  |
| bg-card        | `#FFFFFF`  | `#16191F`  |
| text-primary   | `#0B1D3A`  | `#F2F4F8`  |
| text-secondary | `#4A5568`  | `#ADB3BE`  |
| accent-primary | `#9A5F00`  | `#F5A623`  |
| danger         | `#B3261E`  | `#EF5A5A`  |
| success        | `#1E7A46`  | `#3FBF6E`  |
| warning        | `#A15C00`  | `#F0B429`  |
| info           | `#1B5E9E`  | `#6BA6E8`  |
| sidebar-bg     | `#FFFFFF`  | `#16191F`  |
| titlebar-bg    | `#1D1F24`  | `#101319`  |
| nav-active-bg  | `#2E3440`  | `#2E3440`  |

Cəmi 99 token hər tema. 53-ü tema arası dəyişir, 46-sı eynidir.

### Tipoqrafiya
- **Sans:** `Inter, Segoe UI, Arial, sans-serif` (Regular/Medium/SemiBold — bundle)
- **Mono:** `IBM Plex Mono, Cascadia Mono, Consolas`
- **Çəkilər:** 400 / 600 / 700
- **Ölçülər (px):** xs=11, sm=13, md=15, lg=19, xl=26, pin=40
  - Kiosk title 28, page title 22, state title 20, card title 15, nav item 13, caption 12, section label 11 (letter-spacing 0.66)

### Boşluq (8-pt şəbəkəsi)
| Token     | Piksel |
|-----------|--------|
| `--space-xs`   | 4  |
| `--space-sm`   | 8  |
| `--space-ms`   | 12 |
| `--space-md`   | 16 |
| `--space-lg`   | 24 |
| `--space-xl`   | 32 |

Qəsdli istisnalar: 44 (`--touch-target-min`, nav item hündürlüyü), 38 (titlebar), 46 (OS pəncərə düyməsi).

### Layout Sabitləri
- `CARD_PADDING` = 24
- `CARD_SPACING` = 16
- `HEADER_HEIGHT` = 64
- `SIDEBAR_WIDTH` = 244 (collapsed 64)
- `WINDOW_MIN` = 1280 × 800

### Radiuslar
sm=4, md=8, control=10, lg=12, cell=12, panel=14, modal=16, pill=999. Border 1px, focus ring 2px.

### Kart Kölgəsi
blur=24, offset-Y=4, alpha=30 (neytral qara). 60+ widget-də avtomatik söndürülür (Root açarı `UI_CARD_SHADOWS`).

### Animasiya
- Ümumi keçidlər 260 ms OutCubic
- Toggle 140 ms
- Sahə fade 160 ms
- Splash 1200 ms
- Skelet nəbz 1400 ms InOutSine

## 3. SPEC Faza Xəritəsi
1. Sxem və məlumat modeli
2. RBAC, iyerarxiya, hardlock
3. Biznes məntiqi (72 use-case sinfi, 353 metod, 101 Python + 23 DB enum-u)
4. Ekranlar və naviqasiya
5. Dizayn sistemi
6. Vizual referans (96 skrinşot)
7. İnteqrasiyalar (Supabase RLS, 14 xarici çağırış)
8. Root-idarəli parametrlər (232 açar)
9. Asılılıqlar (31 kitabxana)
10. Test əhatəsi (304 test faylı, 5500 test funksiyası)
11. Paketləmə (PyInstaller/Inno Setup, canary/rollback)
12. Konkurrensiya və təhlükəsizlik dərsləri

## 4. Ən Mürəkkəb 3 Biznes-Axını

### 4.1 Face Control
Rollar: İşçi (obyekt), Kamera Operatoru (təsdiq), Admin (enroll — özünə DEYİL), Root/CEO (istisna).
- Tolerans: `FACE_MATCH_TOLERANCE=0.60`
- MISMATCH sayğacı → `FACE_MISMATCH_LOCKOUT_THRESHOLD=3` → kilid
- Cross-check mağaza daxilində (`matched_other_employee_id`)
- Təsadüfi liveness: `BLINK` / `HEAD_TURN` / `SMILE`
- `face_verification_log` — nə vektor, nə kadr; yalnız nəticə/bal/kontekst
- Retensiya `FACE_VERIFICATION_LOG_RETENTION_MONTHS=12` sonra silinir
- Deaktivasiyada `employees.face_embedding` NULL VƏ `face_embedding_history.status='PURGED'` (CHECK `chk_face_history_purge`)
- Self-service DEYİL (bənd 1); NO_FACE_DETECTED sayğaca DAXİL OLMUR (bənd 3)
- `face_locked_until` PIN kilidindən müstəqildir

### 4.2 Morning Check-in
Rollar: İşçi, Kamera Operatoru, Store Manager (tabel təsdiqi), HR_Admin (rəyi).
1. Kioskda `[İşə Başladım]` → `attendance_records` = `PENDING_VERIFICATION`
2. STEP-A face verification (PIN-DƏN SONRA)
3. `pending_queue` operator ekranında
4. `verify` / `reject` (səbəb ≥10 simvol)
5. 45 dəq timeout → `escalate_timeouts` (status 🟡 qalır)
6. Gün sonu `detect_absences` → "İcazəsiz Qayıb"
7. STEP1 icazə YALNIZ 🟢 Mağazada statusundan aktivdir

**Hardlock:** PIN throttle terminal-səviyyəlidir (`machine_key = MachineGuid SHA-256`, `store_id` DEYİL). `KIOSK_STORE_PIN_MAX_FAILED_ATTEMPTS=20`, `KIOSK_STORE_PIN_LOCKOUT_MINUTES=15`. `verified_at`/`verified_by` MƏCBURİ (`chk_attendance_verified`). Server möhürü (`enforce_server_created_at`) — lokal saat susulur.

### 4.3 Break-Glass (Fövqəladə Root)
Rollar: Root (trustee reyestri — `can_manage_break_glass`, ROOT_ONLY), Trustee, İkinci-etibarlı, Vendor DB (sinxron).
1. `designate_trustee` böhrandan ƏVVƏL (böhran anında əlavə mümkün DEYİL)
2. `request_access` (səbəb məcburi)
3. `approve` / `reject` — `BREAK_GLASS_APPROVAL_WINDOW_MINUTES=30`
4. Müddət `BREAK_GLASS_MAX_DURATION_MINUTES=120`
5. `revoke` vaxtından əvvəl
6. Gecəlik `expire_due`
7. `retry_vendor_reports` mərkəzi vendor bazasına idempotent göndərmə

**Anti-fraud:** `chk_break_glass_not_self` (özünü təsdiq QADAĞAN). `BREAK_GLASS_MAX_GRANTS_PER_MONTH=2`. `break_glass_events` cədvəli PII-siz APPEND-ONLY (yalnız UUID). RLS `kompasos_vendor` roluna açıqdır.

## 5. Kritik Texniki Qeydlər (SPEC Faza 12 dərsləri)

### Thread-təhlükəsizlik
Ortaq kök: iş fon sapına köçürüləndə toxunduğu RESURS da paylaşılan olur. Native resurslar (VideoCapture, dlib, sap hovuzu) kilidsiz paylaşıldı → çökmə/donma.

- **Kamera use-after-free:** `VideoCapture` native cihaz sahibliyi TƏK dedicated `Task`-a bağlansın. `SemaphoreSlim`/`lock` ilə açma→oxu→bağlama seriyalaşdır. `IDisposable`-i istifadə edən metod bitmədən `Dispose` çağırılmasın.
- **Tənbəl singleton ikiqat qurulur:** `Lazy<T>` (`LazyThreadSafetyMode.ExecutionAndPublication`) və ya `static readonly`.
- **dlib/ONNX qlobal:** modul-səviyyəli `SemaphoreSlim` ilə seriyalaşdır.
- **Sap hovuzu tükənməsi:** kamera üçün ayrılmış TƏK-SAPLI hovuz. `CancellationToken` native çağırışı kəsMİR.
- **Donma ölçüsünün kor nöqtəsi:** UI Dispatcher heartbeat-i ayrı (STA olmayan) `Thread` izləsin.
- **Render:** WPF-də `DropShadowEffect`/`BlurEffect` ağır siyahılarda söndür. Minimum en mətndən asılı olmasın — mətn `…` ilə kəsilib tooltip-də qalsın.

### Serverə etibar (lokal saat DEYİL)
`enforce_server_created_at()` BEFORE INSERT trigger 10-a yaxın cədvəldə klient `created_at`-i `now()` ilə əvəzləyir. `time_trust_level` sütunu: `SERVER_VERIFIED`, `MONOTONIC_ESTIMATE`, `UNTRUSTED`. Biznes qərarı (cərimə, gecikmə) lokal `DateTime.Now` ilə verilmir.

### Şifrələmə/Təhlükəsizlik
- PIN hash: **Argon2id** (`Isopoh.Cryptography.Argon2`)
- `pepper_version` hər sətirdə (lazy migration)
- `face_embedding` AES-256-GCM şifrələnir (açıq mətn DEYİL)
- Employees CHECK: `pin_hash IS NOT NULL OR (username IS NOT NULL AND password_hash IS NOT NULL)`
- PIN lockout: 5 cəhd / 15 dəq
- Sessiyalar: `ADMIN_PANEL` 30 dəq idle / 8 saat mütləq; `CAMERA_DASHBOARD` 12 saat mütləq (idle YOX — operator ekrana baxır); `KIOSK` sessiya YOX (hər əməliyyat üçün PIN)

### GDPR
- `face_embedding` deaktivasiyada təmizlənir
- `face_embedding_history.status='PURGED'` sətirlərdə `face_embedding IS NULL` (CHECK)
- `face_verification_log` — nə vektor, nə kadr
- `FORMER_EMPLOYEE_DATA_RETENTION_MONTHS=24` (audit istisnadır — hüquqi tələb)
- `EVIDENCE_UPLOAD_RETENTION_DAYS=30` (yerli iz silinir, Drive-da qalır)
- `BACKUP_RETENTION_DAYS=30` (min 30, DB CHECK ilə kilidli)

## 6. Rollar və İyerarxiya — Qaydalar

### Strict Hierarchy Guard (`<`-strict)
Aktor B-yə əməliyyat edə bilsin: `priority(actor) < priority(B)` STRICT. Bərabər DEYİL.
Nəticə: ADMIN başqa ADMIN-i deaktiv edə bilmir; HR_ADMIN başqa HR_ADMIN-in balansını dəyişə bilmir. Horizontal sui-istifadə bloklanır.

### Self-Escalation Guard
Aktor öz `role`, `position`, `permission_overrides` sahələrini dəyişə bilmir — `can_manage_employees` olsa belə. Admin özünü Root edə bilmir.

### HardlockLevel-in Semantikası
- `NONE` — adi flag
- `DELEGABLE` — Root override ilə verə bilər
- `ROOT_CEO` — yalnız Root və CEO
- `ROOT_ONLY` — YALNIZ Root; override belə söndürə BİLMİR (8 flag)

### Struktur Zəmanətlər
Root-un özü belə söndürə bilmədiyi qaydalar: break-glass-də ikinci şəxs məcburi, hər audit hadisəsi append-only, `chk_break_glass_not_self` özünü təsdiqi qadağan edir. ROOT parametrləri yalnız ÖLÇÜNÜ (müddət, tavan) dəyişir, MƏCBURİYYƏTİ dəyişə BİLMİR.
