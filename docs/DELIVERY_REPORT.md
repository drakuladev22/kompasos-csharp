# KompasOS C# — Təhvil Hesabatı

> **Ölçmə tarixi:** cədvəldəki hər sətrin öz tarixi var (aşağıda). Rəqəmlər bu maşında
> İCRA EDİLİB — təxmin deyil. Köhnəldiyini görsəniz §7-dəki əmrləri yenidən qaçırın.

---

## 1. Bir cümlə ilə

Port **texniki olaraq tamamlanıb və işləyir**: build təmiz, 3257 test yaşıl,
tətbiq canlı Postgres-ə qoşulur, 66 ekranın 66-sı render olunur, quraşdırıcı yığılır.
Auditin tapdığı yeddi blocker-in hamısı bağlanıb (§5.1).
Satışa çıxmaq üçün qalan iş **kod deyil** — buraxılış prosesidir: kod imzalama
sertifikatı, miqrasiyaların (000→**007**) müştəri bazasına tətbiqi, lisenziya
sətrinin yazılması və ilk GitHub Release.

---

## 2. Ölçülmüş vəziyyət

| Yoxlama | Əmr | Nəticə |
|---|---|---|
| Build qapısı | `dotnet build KompasOS.sln -c Release -warnaserror` | ✅ 0 xəbərdarlıq, 0 xəta *(2026-09-08)* |
| Testlər | `dotnet test KompasOS.sln --no-build -c Release` | ✅ **3257 keçir, 0 uğursuz, 0 skip** *(2026-09-08)* |
| Publish | `dotnet publish src\KompasOS.UI -c Release` | ✅ single-file **335 MB** *(2026-09-07)* |
| Runtime | `Start-Process dist\KompasOS\KompasOS.UI.exe` | ✅ açılır, `Postgres HealthCheck OK` *(2026-09-07)* |
| Quraşdırıcı | `pwsh installer\build-setup.ps1` | ✅ **95.4 MB** Setup.exe *(2026-09-07)* |
| Ekran render | `--capture-screens … --capture-tenant <guid>` | ✅ **66 marşrutun 66-sı**, 0 SQL xətası *(2026-09-08)* |
| CI/CD (GitHub) | `ci.yml`, `testcontainers-postgres.yml` | ✅ son commit-də yaşıl |

**Test bölgüsü:** 1842 Core + 930 Infrastructure + 485 UI *(2026-09-08)*.

> **Skrinşotlar `screenshots/`-dədir** və hər marşrut üçün bir PNG saxlayır. Jurnalda
> görünən `audit_logs` xarici açar və «Hierarchy» istisnaları skrinşot ALƏTİNİN
> artefaktıdır (sintetik aktor ID-si real işçi deyil) — bax §7-dəki qeyd.

**Kod həcmi:** ~111 000 sətir C# (Core 39.5k, Infrastructure 40.5k, UI 31.5k),
104 XAML faylı, ~59 000 sətir test.

**Canlı baza:** 11 sxem, `kompasos` altında 106 cədvəl, **64 permission_flag**
(SPEC ilə üst-üstə düşür), `vendor` sxemi mövcuddur.

---

## 3. Faza statusu

| Faza | Ad | Status |
|------|-----|--------|
| CSHARP-1 | Layihə + dizayn + real Postgres | ✅ tam |
| CSHARP-2 | RBAC + 64 permission + 4-pilləli hardlock | ✅ tam |
| CSHARP-3 | PIN/2FA/Session + Face çərçivəsi | ✅ tam (ONNX model faylları gözlənilir — §5) |
| CSHARP-4 | Worker state machine + Kiosk ekranı | ✅ tam |
| CSHARP-5 | Cərimə hesablaması + Excel ixracı | ✅ tam (PDF payslip şablonu qalır) |
| CSHARP-6 | Root Control 23 parametr + WPF panel | ✅ tam |
| CSHARP-7 | 1C / Telegram / Webhook + Inno Setup | ✅ tam |
| CSHARP-8 | Publish + V2 (analitika, fraud, canary, a11y) | ✅ tam |

> Əvvəlki versiyada bu cədvəl «hissəvi» yazırdı və «Kiosk UI yoxdur»,
> «Root Control UI yoxdur» deyirdi. Hər ikisi **artıq mövcuddur** —
> `KioskMainView.xaml`, `RootControlCenterView.xaml`.

---

## 4. Təhlükəsizlik keçidi

| Zəmanət | Vəziyyət |
|---|---|
| `.exe`-də hardcode açar/token yoxdur | ✅ `ConfigManager` — AES-256-GCM |
| Argon2id PIN hash + pepper (cari/əvvəlki) | ✅ |
| SQL injection müdafiəsi | ✅ Npgsql parameterized |
| Server vaxtı (TIME-1) | ✅ `IServerClock` + DB trigger — iki qat |
| Self-Escalation + Strict Hierarchy Guard | ✅ |
| 4-pilləli hardlock (Root belə ROOT_ONLY-ni verə bilmir) | ✅ |
| Anti-fraud vəzifə ayrılığı (CameraOnly) | ✅ |
| Tenant izolyasiyası + RLS | ✅ regres testləri ilə sübut olunur |
| Kamera thread modeli (Python freeze dərsi) | ✅ dedicated `Task` + `Channel<T>` |
| Sirr repoda yoxdur | ✅ `.env` izlənmir, git tarixində yoxdur |

⚠️ **Rotasiya borcu:** onboarding zamanı `.env` chat-də paylaşılmışdı —
həmin Supabase parolu **exposed sayılır və dəyişdirilməlidir**.

---

## 5. Qalan iş — dürüst siyahı

### Satışa BLOK olanlar

| # | Nə | Niyə blok | Kimin işi |
|---|---|---|---|
| 1 | **Kod imzalama sertifikatı** | İmzasız Setup.exe müştəri maşınında SmartScreen «Unknown publisher» verir — alıcı «virus» deyə düşünür | Biznes (sertifikat alınmalı) |
| 2 | **Miqrasiyalar tətbiq olunmayıb** | Canlı bazada `db_endpoints`, `read_only_flags`, `offline_buffer`, `payment_reminders_log`, `public_holidays`, **`attendance_events`**, `whats_new_dismissals`+`target_roles`, **`smtp_config`** yoxdur → DB keçidi, offline bufer, Bayram Təqvimi, kiosk davamiyyət yazısı, «Nə Yeni?» və **ödəniş xatırlatmalarının e-poçtla çatdırılması** işləmir | Operator (SQL Editor, sıra: 000→007) |
| 3 | **Heç bir GitHub Release yoxdur** | `release.yml` bir dəfə də işləməyib — buraxılış boru xətti sınaqdan keçməyib | Developer |
| 4 | **`license_tenants` sətri yoxdur** | Lisenziya tətbiqi qoşulub, lakin bu tenant üçün sətir olmadığından quraşdırma «lisenziyasız rejimdə» qalır (bloklamır — fail-open). Satış üçün vendor sətri yazmalıdır | Vendor (`provision-tenant.ps1`) |

### Funksional qalıq (satışa blok DEYİL)

| # | Nə | Hazırkı davranış |
|---|---|---|
| 5 | ONNX model faylları (RetinaFace/ArcFace/MiniFASNet) | `IsReady=false` → `FaceGateOutcome.NotApplicable`; sənədləşdirilmiş deqradasiya |
| 6 | PDF payslip (QuestPDF) | Struktur hazır, şablon yazılmayıb |
| 7 | Real `pg_dump`/`pg_restore` boru xətti | Backup ekranı artıq **dürüst** davranır: «tələb qeydə alındı», fiziki nüsxəni ayrıca xidmət götürür |
| 8 | DB keçidi (Cloud ↔ Özəl Server) | `NpgsqlDatabaseMigrator` açıq `NotSupportedException` verir — saxta rollback əvəzinə dürüst uğursuzluq |
| 9 | Vendor mərkəzi DB + mTLS API | `VendorDataSource` DSN-i lazy oxuyur; vendor ekranları infrastruktur qurulana qədər açıq mesajla dayanır. **Müştəri tərəfli lisenziya tətbiqi buna söykənmir** |
| 10 | Ödəniş xatırlatmaları planlayıcısı | Məntiq və testlər var, planlayıcı **qəsdən** yazılmayıb (yarımçıq axını işə salmaq «göndərildi» illüziyası yaradardı) |
| 11 | Vendor çox-şirkət konsolu | Başlıqdakı şirkət seçici yalnız Root scope-da görünür, login isə həmişə real tenant verir (`employees.tenant_id` NOT NULL) — yəni axın hazırda **əlçatmazdır** |
| 12 | CodeQL | GitHub-da **Code scanning aktiv deyil** (private repo → GitHub Advanced Security tələb edir). Avtomatik tətik qəsdən söndürülüb, səbəb `codeql.yml` başlığında |

---

## 5.1 Bu sessiyada bağlanan blockerlər

| Blocker | Nə sınmışdı | Vəziyyət |
|---|---|---|
| `IHost` başladılmırdı | 7 arxa-fon servisi (offline drenaj, NTP, 1C, məzuniyyət provisioning) heç vaxt icra olunmurdu | ✅ `HOST_STARTED` |
| XAML resurs açarları | 5 ekran açılan kimi proses ölürdü (Kill-Switch sihirbazı daxil) | ✅ + struktur test |
| Custom vəzifə girişi | Fərdi rol yaradılan kimi o işçi nə parolla, nə PIN-lə girə bilmirdi | ✅ 4 yol |
| İlk quraşdırma | `role_code` (42703), provisioning scope, təsadüfi tenant GUID-i | ✅ 3 qüsur |
| Səhər check-in | Use-case-lərin çağıranı yox idi; gecikmə heç vaxt hesablanmırdı | ✅ + operator növbəsi ekranı |
| Lisenziya tətbiqi | Port implementasiyasız, use-case çağırışsız — monetizasiya zənciri yox idi | ✅ heartbeat + bloklama ekranı |
| Saxta uğur mesajları | «Bərpa tamamlandı» deyirdi, heç nə bərpa olunmurdu | ✅ dürüst mesajlar |

---

## 6. Buraxılış — necə

```powershell
pwsh installer\build-setup.ps1 -Sign
```

Skript: build+test qapısı → `dist\KompasOS` təmizlənir → single-file publish →
imza → ISCC → SHA256. Versiya qurulmuş `.exe`-dən oxunur.

Quraşdırıcı `.exe`-dən başqa `migrations\`, `docs\` və `scripts\` qovluqlarını
da daşıyır — əvvəl bunlar yalnız git repo-da idi və Setup.exe alan müştəri
bazanı **ümumiyyətlə qura bilmirdi**.

---

## 7. Yenidən ölçmək

```powershell
$env:PATH = "$env:PATH;C:\Program Files\dotnet"
dotnet build KompasOS.sln --no-restore -c Release -warnaserror
dotnet test  KompasOS.sln --no-build   -c Release --logger "console;verbosity=minimal"

# Ekranların real render sınağı (müştərinin gördüyü vəziyyət):
dist\KompasOS\KompasOS.UI.exe --capture-screens "C:\temp\shots" `
    --capture-tenant <tenant-guid> --capture-actor <employee-guid>
```

> `--capture-tenant` / `--capture-actor` verilməsə alət sintetik Root sessiyası
> qurur: tenant-a bağlı ekranlar data yükləyə bilmir və audit yazıları
> `audit_logs` xarici açarını pozur. Bu, **alətin artefaktıdır**, məhsul qüsuru
> deyil — diaqnostika üçün mütləq real ID verin.
