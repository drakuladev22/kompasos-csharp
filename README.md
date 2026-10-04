# KompasOS

Pərakəndə satış şəbəkəsi üçün masaüstü idarəetmə sistemi — icazə/fasilə uçotu,
cərimələr və etirazlar, növbə dəyişiklikləri, çoxserverli 1C ERP inteqrasiyası,
tapşırıq mühərriki, dashboard qurucusu və sağlamlıq diaqnostikası.

**Texnologiya:** C# / .NET 8 · WPF · PostgreSQL (Supabase) · Npgsql · Argon2id · SQLite (offline bufer)

> Python (PySide6) versiyasından köçürülüb. Köçürmənin əsas səbəbi Python
> versiyasındakı həll olunmamış davamlılıq problemləri (çökmə, donma) idi —
> ona görə **konkurrentlik/async koduna toxunan hər dəyişiklik həmin xəta
> sinfinin təkrarlanmamasını sübut etməlidir**.

---

## Mündəricat

| Bölmə | |
|---|---|
| [★ Yeni müştəri + Root — ƏSAS YOL](#-yeni-müştəri--root-hesabı--əsas-yol-2026-10-04) | **Müştərini qoşmaq, Root yaratmaq — buradan başla** |
| [0. Sıfırdan — addım-addım](#0-sıfırdan--addım-addım-heç-nə-bilmədən) | Köhnə bələdçi (bəzi hissələri köhnəlib) |
| [★ Müştəriyə necə verilir](#müştəriyə-necə-verilir--satış-axını) | **Setup hazırdır — indi nə edim?** |
| [1. Tez başlanğıc](#1-tez-başlanğıc) | 6 addımda işlək sistem |
| [2. Ön şərtlər](#2-ön-şərtlər) | Maşın, şəbəkə, baza |
| [3. Quraşdırma](#3-quraşdırma) | Setup.exe və fayl yerləri |
| [4. Verilənlər bazası](#4-verilənlər-bazası--miqrasiyalar) | Miqrasiya sırası |
| [5. Konfiqurasiya](#5-konfiqurasiya--kompasosconfig) | `--onboard-config`, pepper |
| [6. İlk hesab](#6-i̇lk-hesab--first-run-wizard) | Wizard, 4 addım |
| [7. Root və vendor](#7-root-və-vendor-hesabları) | Root yaratmaq, Master panel |
| [8. Skriptlər və əmrlər](#8-skriptlər-və-əmrlər--tam-i̇stinad) | **Hamısı bir yerdə** |
| [9. Diaqnostika](#9-diaqnostika) | Problem → səbəb → həll |
| [10. Tam reset](#10-tam-reset) | Sıfırdan başlamaq |
| [11. Developer](#11-developer--build-test-paketləmə) | Build, test, paketləmə |
| [12. Layihə strukturu](#12-layihə-strukturu) | Qatlar və qaydalar |
| [13. Sənədlər](#13-sənədlər) | Daha dərin oxu |

---

## ★ Yeni müştəri + Root hesabı — ƏSAS YOL (2026-10-04)

> **Tam bələdçi, sadə dildə, hər addımda «nə edirsən / nə görəcəksən / nə yazırsan»:**
> [`MUSTERI-QOSMA-ADDIM-ADDIM.txt`](MUSTERI-QOSMA-ADDIM-ADDIM.txt) — çap edib müştərinin yanına apar.
> Aşağıdakı xülasə yaddaş üçündür.

| # | Harada | Nə edirsən |
|---|---|---|
| A | sənin kompüterin | Supabase-də **müştəri üçün AYRI** layihə — region **Frankfurt**, **Session pooler** sətri (parolda yalnız hərf+rəqəm) |
| B | müştəri kompüteri | Setup → proqram Bərpa ekranını özü açır → DSN → «Yoxla» → «Saxla və davam et» (sxem özü qurulur) |
| B5 | | Sihirbaz açılır → **DOLDURMA, bağla** |
| C | PowerShell (admin) | `powershell -ExecutionPolicy Bypass -File "C:\Program Files\KompasOS\scripts\provision-tenant.ps1"` → suallar: şirkət, mağaza, CEO, **Root PIN + Root parolu** |
| C4 | | **Tenant ID** və **lisenziya açarını** yaz; `Documents\KompasOS\tenants.registry.txt`-i köçür və **sil** (Root PIN açıq yazılıb) |
| D | proqram | Ctrl+Shift+K → eyni DSN + **Tenant ID** → «Saxla və davam et» → Login |
| E | proqram | `root` + Root parolu → «Root Control» → parametrlər (cərimə dərəcəsi defolt **0**) |
| F | proqram (CEO) | İşçilər → «Yeni işçi əlavə et»; «Ehtiyat Nüsxə» → qovluq + bərpa şifrəsi (≥ 12) |
| G | 2-ci kompüter | DSN YAZMA → 1-ci kompüterdə «Cihazlar → Yeni kompüter üçün quraşdırma paketi» → yenisində «Paketdən quraşdır» |
| H | yeniləmə | Setup-ı üstündən qur → Root kimi gir → zolaq → «Miqrasiyaları tətbiq et» (yeniləmə bazanı ÖZÜ dəyişmir) |

**Niyə sihirbaz yox, skript:** sihirbaz Root yaratmır və şirkəti `vendor.tenants`-a yazmır —
sonra Root panelində şirkət siyahısı boş qalır və parametrləri saxlamaq olmur.
`provision-tenant.ps1` şirkət, mağaza, CEO, Root və həmin qeydi BİR tranzaksiyada yaradır.

**Niyə 2-ci kompüterdə DSN yazılmır:** parol/PIN hash-ları kompüterin config-indəki «pepper»
ilə yaradılır. Şirkətdə artıq hesab varsa onboarding yeni pepper yaratmağı RƏDD EDİR —
yeganə yol quraşdırma paketidir (`.kinstall`, pepper + sirr açarı 20 simvollu kodla qorunur).

---

## 0. Sıfırdan — addım-addım (heç nə bilmədən)

> ⚠️ **KÖHNƏLİB (2026-10-04).** Yeni müştəri üçün yuxarıdakı [ƏSAS YOL](#-yeni-müştəri--root-hesabı--əsas-yol-2026-10-04)-a bax.
> Bu bölmədə kodla uyğun gəlməyən yerlər: ADDIM 3 (`kompasos_app` parolu — sxem qurulmamış bazada
> rol hələ yoxdur, proqrama isə sahib sətri verilir), ADDIM 6–7 (sihirbaz + `--seed-root` yolunda
> Root panelində şirkət görünmür), ADDIM 9 («Kiosk» menyusu silinib).

> Bu bölmə **sıfır texniki bilik** üçün yazılıb. Hər addımda: **nə edirsən**, **niyə edirsən**,
> **necə bilirsən ki, alındı**. Sıranı pozmayın — hər addım əvvəlkindən asılıdır.
> Ümumi vaxt: **20–40 dəqiqə**.

### Nə lazımdır (başlamazdan əvvəl masanın üstündə olsun)

| Nə | Haradan | Nümunə |
|---|---|---|
| Windows 10/11 kompüter | müştərinin kassa/ofis maşını | — |
| Administrator hüququ | həmin maşında | — |
| İnternet | Supabase-ə çıxmaq üçün | — |
| Supabase hesabı | supabase.com (pulsuz plan bəs edir) | — |
| `KompasOS-Setup-1.1.0.exe` | `dist\` qovluğu | 95 MB |

---

### ADDIM 1 — Baza yaratmaq (Supabase)

**Nə edirsən:** müştəri üçün boş verilənlər bazası açırsan.

1. [supabase.com](https://supabase.com) → **Sign in** → **New project**.
2. Ad yaz (məs. `kompasos-mehmet-market`), **Database Password** üçün güclü parol seç və
   **onu bir yerə yaz** — bir daha göstərilmir.
3. Region: müştəriyə ən yaxın olanı seç (məs. `Frankfurt`).
4. **Create new project** → 2 dəqiqə gözlə.
5. Layihə açılanda: **Settings** (dişli) → **Database** → **Connection string** → **URI**.
   Sətri kopyala. Belə görünür:

```
postgresql://postgres.abcdefgh:PAROL@aws-0-eu-central-1.pooler.supabase.com:5432/postgres
```

> Bu sətir **açardır** — kim onu görsə bazaya tam giriş alır. WhatsApp/e-poçtla göndərmə.

**Necə bilirsən ki, alındı:** Supabase panelində layihə yaşıl «Healthy» göstərir.

---

### ADDIM 2 — Sxemi qurmaq (cədvəlləri yaratmaq)

> **✅ BU ADDIMI ATLAYA BİLƏRSƏN — proqram sxemi ÖZÜ qurur.**
>
> DSN-i **ADDIM 5**-də verən kimi tətbiq miqrasiyaları avtomatik icra edir. Aşağıdakı
> əl ilə üsul yalnız **ehtiyat yoldur**: proqram hələ quraşdırılmayıbsa, sxemi
> əvvəlcədən hazırlamaq istəyirsənsə, və ya avtomatik qurulma xəta verirsə.
>
> *(2026-09-20-dək qayda əksinə idi — operator faylları əl ilə yapışdırmalı idi. Səbəb
> və qoruyucular üçün bax [§4 Verilənlər bazası](#4-verilənlər-bazası--miqrasiyalar).)*

**Nə olur:** boş bazaya proqramın cədvəlləri, funksiyaları və başlanğıc məlumatı
(7 vəzifə, 64 icazə, 176 defolt) yüklənir.

**Niyə lazımdır:** bunsuz proqram açılır, amma «DB seed tam deyil» deyib dayanır.

#### Avtomatik (tövsiyə edilən)

Heç nə etmə. **ADDIM 4 → ADDIM 5**-ə keç; DSN-i yazan kimi sxem qurulacaq və ekranda
tətbiq olunan miqrasiyaların siyahısı görünəcək.

#### Əl ilə (ehtiyat yolu)

1. Supabase panelində **SQL Editor** → **New query**.
2. `C:\Program Files\KompasOS\migrations\` qovluğunu aç (quraşdırmadan sonra; hələ
   quraşdırmamısansa repo-dakı `installer/migrations/`).
3. Faylları **AD SIRASI İLƏ** aç, məzmununu kopyala, yapışdır, **Run** bas:

```
1)  00-base-schema.sql       ← ƏN BÖYÜK fayl, 1–2 dəqiqə. YALNIZ BOŞ bazada!
2)  000-rls-helpers.sql      ← public.current_tenant_id() + current_is_master()
3)  001-late-arrival-fine.sql
4)  002-announcement-date-range.sql
5)  003-db-switch-and-reminders.sql
6)  004-attendance-events.sql
7)  005-vendor-license-chain.sql
8)  006-whats-new-targeting.sql
9)  007-smtp-delivery.sql
10) 008-rls-master-branch.sql
11) 009-support-branch-channel.sql   ← filiallar arası söhbət
12) 010-support-branch-pair-uniqueness.sql
13) 011-store-staffing.sql          ← filial başına tələb olunan işçi sayı
```

> **Sıra vacibdir.** `000` faylı `003`-dən əvvəl getməsə, `003` özünü ləğv edir.
> `009` isə `000`-siz `42883: function public.current_is_master() does not exist`
> ilə dayanır.

> ⚠️ **`00-base-schema.sql`-i YALNIZ BOŞ bazada işlət.** O, 86 funksiyanı
> `CREATE OR REPLACE` edir və 104 policy-ni `DROP`/yenidən yaradır. Artıq işləyən
> bazada bu, mövcud davranışı sükutla əvəz edər. (Avtomatik qurulma bunu özü yoxlayır
> və doldurulmuş bazada həmin faylı atlayır — əl ilə işlədəndə qərar SƏNİNDİR.)

> ⚠️ **`009` iki hissədə işlədilməlidir.** Fayl `-- @@KOMPASOS-SPLIT@@` markeri ilə
> bölünüb: Postgres yeni enum dəyərini onu əlavə edən tranzaksiyada işlətməyə icazə
> vermir. Markerdən əvvəlki hissəni **Run**, sonra qalanını ayrıca **Run** et.
> (Avtomatik qurulma və `--apply-migrations` bunu özü edir.)

**Necə bilirsən ki, alındı:** SQL Editor-da bunu qaçır — hər üç rəqəm göstərilən kimi olmalıdır:

```sql
SELECT (SELECT count(*) FROM kompasos.positions WHERE tenant_id IS NULL) AS vezifeler,  -- 7
       (SELECT count(*) FROM kompasos.permission_flags)                  AS icazeler,   -- 64
       (SELECT count(*) FROM kompasos.position_permissions)              AS defoltlar;  -- 176
```

---

### ADDIM 3 — Tətbiq rolunun parolu

**Nə edirsən:** proqramın bazaya girmək üçün işlədəcəyi istifadəçiyə parol qoyursan.

**Niyə:** sxem faylı `kompasos_app` rolunu **parolsuz** yaradır — sirr fayla yazılmır.

SQL Editor-da:

```sql
ALTER ROLE kompasos_app WITH PASSWORD 'buraya-guclu-parol-yaz';
```

Bu parolu da yaz — növbəti addımda lazım olacaq. Bağlantı sətrin belə olacaq:

```
postgresql://kompasos_app:buraya-guclu-parol-yaz@aws-0-eu-central-1.pooler.supabase.com:5432/postgres
```

> **Fərq:** ADDIM 1-dəki sətir **sahib** (postgres) sətridir — miqrasiyalar üçün.
> Bu isə **tətbiq** sətridir — gündəlik iş üçün. Proqrama İKİNCİSİNİ verirsən.

---

### ADDIM 4 — Proqramı quraşdırmaq

1. `KompasOS-Setup-1.1.0.exe` faylına **sağ klik** → **Run as administrator**.
2. Windows «Unknown publisher» xəbərdarlığı verəcək → **More info** → **Run anyway**.

> Bu normaldır: paket rəqəmsal sertifikatla imzalanmayıb. Sertifikat alınandan sonra
> xəbərdarlıq itəcək.

3. Quraşdırma bitəndə proqram açılır.

**Necə bilirsən ki, alındı:** masaüstündə KompasOS ikonu var və proqram açılır.

---

### ADDIM 5 — Bazanı proqrama tanıtmaq (sxem BURADA qurulur)

**Nə edirsən:** ADDIM 3-dəki bağlantı sətrini proqrama verirsən. **Sxem də məhz burada
avtomatik qurulur** — ayrıca addım yoxdur.

1. Proqram açılanda **avtomatik** «Bərpa Ekranı» görünəcək (config yoxdur deyə).
   Görünmürsə: <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>K</kbd> bas.
2. **«Bağlantı quraşdırması»** kartına bağlantı sətrini yapışdır.
3. **«Yoxla»** düyməsi — proqram özü sınayır (bu addım heç nə yazmır).
4. **«Saxla və davam et»** — config yazılır, sonra miqrasiyalar icra olunur.

Uğurlu halda diaqnostika panelində belə sətirlər görünür:

```
✓ Konfiqurasiya yazıldı.
    Config yazıldı: C:\ProgramData\KompasOS\kompasos.config
    Bağlantı hovuzu yeni DSN ilə yenidən quruldu.
    TƏTBİQ OLUNDU  00-base-schema.sql
    TƏTBİQ OLUNDU  000-rls-helpers.sql
    …
    Baza sxemi hazırdır — 13 yeni miqrasiya tətbiq olundu, 0 artıq mövcud idi.
```

> **✓ nişanı yalnız HƏR ŞEY keçəndə çıxır.** Config yazılıb, sxem qurulmayıbsa nişan
> ✗ olur və səbəb ayrıca sətirdə təkrarlanır — «yazıldı» sözünü uğur kimi oxumaq olmaz.

| Gördüyün mesaj | Mənası | Nə etməli |
|---|---|---|
| `✓ Konfiqurasiya yazıldı` + miqrasiya siyahısı | hər şey hazırdır | ADDIM 6-ya keç |
| `Baza BOŞ DEYİL — 00-base-schema.sql ATLANDI` | mövcud bazaya qoşulursan | **normaldır**, qoruyucudur |
| `✗ … baza sxemi qurulmadı: …` | config var, sxem yox | səbəbi düzəlt, DSN-i təkrar tətbiq et |
| `… hovuz yenidən qurulmadı — sxem TOXUNULMADI` | köhnə bağlantı qalıb | **proqramı yenidən başlat**, təkrar et |
| `miqrasiya qovluğu tapılmadı` | natamam quraşdırma | `{app}\migrations` qovluğunu yoxla |
| `İstifadəçi adı və ya parol səhvdir` | sətirdə səhv var | ADDIM 3-ü təkrar yoxla |
| `Bağlantı qurulmadı` | internet/host problemi | şəbəkəni yoxla |

> **Niyə «hovuz yenidən qurulmadı» halında sxem toxunulmur:** bağlantı hovuzu hələ
> KÖHNƏ DSN-ə baxır, yəni DDL səhv bazaya — əvvəlki müştərinin bazasına — düşə bilərdi.
> Şübhə halında heç nə etmirik; restart itkisizdir.

---

### ADDIM 6 — İlk hesabı yaratmaq (şirkət + mağaza + CEO)

ADDIM 5-dən sonra proqram **avtomatik** İlk-Quraşdırma sihirbazını açır.

1. **Şirkət adı** — müştərinin şirkəti (məs. «Mehmet Market MMC»).
2. **Mağaza** — kod (məs. `M01`), ad, ünvan.
3. **CEO** — ad, soyad, istifadəçi adı (kiçik hərflə, məs. `mehmet`), parol (≥8 simvol).
4. **Bitir**.

**Necə bilirsən ki, alındı:** Login ekranı açılır və CEO istifadəçi adı + parolla girə bilirsən.

---

### ADDIM 7 — Root hesabı (yalnız sən — texniki sahib)

**Nə edirsən:** özün üçün ən yüksək səlahiyyətli hesab yaradırsan.

**Niyə:** CEO müştərinin hesabıdır. Root — səninkidir: Root paneli, gizli parametrlər,
lisenziya idarəsi ona bağlıdır.

PowerShell-i **administrator kimi** aç:

```powershell
$env:KOMPASOS_SEED_ROOT_PIN       = "4271"
$env:KOMPASOS_SEED_ROOT_FULLNAME  = "Texniki Sahib"
$env:KOMPASOS_SEED_ROOT_TENANT_ID = "<ADDIM 6-da yaranan tenant UUID>"
$env:KOMPASOS_SEED_ROOT_PASSWORD  = "guclu-root-parolu"

& "C:\Program Files\KompasOS\KompasOS.UI.exe" --seed-root

Remove-Item Env:KOMPASOS_SEED_ROOT_*      # sirr mühitdə qalmasın
```

Tenant UUID-ni haradan tapırsan: `%ProgramData%\KompasOS\onboard.log` faylında və ya
SQL Editor-da `SELECT tenant_id, tenant_name FROM kompasos.license_tenants;`

**Necə bilirsən ki, alındı:** `%ProgramData%\KompasOS\seed-root.log` faylında `STATUS=OK`.

---

### ADDIM 8 — Lisenziya (yalnız sən satırsansa)

Bu addım **müştəridə deyil, sənin öz kompüterində** edilir — Master paneldə.

1. Vendor bazasının bağlantısını təyin et (bir dəfə):

```powershell
$env:VENDOR_DB_DSN = "postgresql://postgres:PAROL@vendor-host:5432/postgres"
```

2. Master paneli aç: `KompasOS.UI.exe --master`
3. Müştərini seç → **«Müştəri bazası»** sahəsinə ADDIM 1-dəki **sahib** sətrini yaz →
   **«ÜNVANI QEYD ET»**.
4. İndi **«AKTIVLƏŞDIR» / «DEAKTIVLƏŞDIR»** düymələri həqiqətən müştərinin proqramına
   təsir edir. Nəticə ekranda görünür:
   - `✓ Müştəri bazasında qüvvəyə mindi` — oldu;
   - `⏳ NÖVBƏDƏDİR` — müştərinin serveri sönülüdür, proqram özü təkrar cəhd edəcək;
   - `✗ ...` — səbəb yazılır.

> **Vacib:** «Müştəri bazası» sahəsinə **sahib (postgres)** sətrini yaz, tətbiq sətrini yox.
> Səbəb: müştərinin öz rolu lisenziyanı dəyişə bilməsin deyə qəsdən icazəsi yoxdur —
> əks halda bloklanan müştəri özünü açardı.

---

### ADDIM 9 — Gündəlik iş üçün son yoxlama

| Yoxla | Necə | Gözlənilən |
|---|---|---|
| Giriş | CEO adı + parolu ilə daxil ol | Dashboard açılır |
| Kiosk | menyudan «Kiosk» | PIN pad görünür |
| İşçi əlavə | «İşçilər» → yeni | siyahıda görünür |
| Növbə planı | «Növbə Matrisi» | işçi × 7 gün cədvəli |
| Baza sağlamlığı | sağ aşağıda yaşıl **DB** | yaşıl |

---

### Bir şey alınmadı? — sürətli cədvəl

| Simptom | Ən çox rast gəlinən səbəb | Həll |
|---|---|---|
| «Konfiqurasiya faylı yoxdur» | ADDIM 5 edilməyib | Ctrl+Shift+K → bağlantı quraşdırması |
| «Baza sxemi tətbiq olunmayıb» | ADDIM 2 yarımçıq | miqrasiyaları sıra ilə təkrarla |
| Login qəbul etmir, parol düzdür | tenant kimliyi yoxdur | Bərpa ekranı → tenant UUID yaz |
| Kioskda PIN işləmir | PIN uzunluğu fərqlidir | Root panel → `PIN_MIN_LENGTH`/`PIN_MAX_LENGTH` |
| Panel «bloklandı» deyir, müştəri işləyir | müştəri bazasının ünvanı qeyd olunmayıb | ADDIM 8, punkt 3 |
| Proqram açılmır | quraşdırma zədəli | `%ProgramData%\KompasOS\logs\` sonuncu fayla bax |

### Nəyi HEÇ VAXT etmə

- Bağlantı sətrini (DSN) mesajlaşma proqramları ilə göndərmə — o, tam giriş açarıdır.
- Miqrasiya fayllarını əl ilə redaktə etmə — onlar generasiya olunur (`migrations/tools/`).
- `%ProgramData%\KompasOS\kompasos.config` faylını kopyalayıb başqa maşına atma —
  o, həmin maşına bağlı şifrələnib, digərində açılmır.
- Bazadan cədvəl silmə: `audit_logs`, `fines`, `leave_requests` **append-only**-dir və
  silinməsi auditi pozur.

---

## Müştəriyə necə verilir — satış axını

> Bu bölmə bir sualı cavablandırır: **«Setup.exe hazırdır. İndi nə edim?»**
> Texniki bilik tələb olunmur; hər addımda kimin nə etdiyi açıq yazılıb.

> ⚠️ **KÖHNƏLİB (2026-10-04)** — addımlar üçün [ƏSAS YOL](#-yeni-müştəri--root-hesabı--əsas-yol-2026-10-04)-a
> bax. Burada «iki adam» izahı və «hər müştərinin ayrı bazası» qaydası doğrudur; ADDIM A-dakı
> `db.xxxx.supabase.co` sətri (Direct connection) çox şəbəkədə işləmir — **Session pooler** götür;
> ADDIM D-dəki sihirbaz yolu Root panelini şirkətsiz qoyur.

### Əvvəlcə: iki fərqli adam var

Bütün çaşqınlıq bunları qarışdırmaqdan doğur:

| | **SƏN** (satıcı / texniki sahib) | **MÜŞTƏRİ** (mağaza sahibi) |
|---|---|---|
| Kim | proqramı satırsan | proqramı işlədir |
| Bazası | **onun öz bazası** — sənin deyil | öz məlumatı, öz bazasında |
| Root hesabı | **səndədir** | yoxdur, olmamalıdır |
| Nə alır | — | Setup.exe + bağlantı sətri |

**Hər müştərinin AYRI bazası olur.** İki müştərini bir bazaya qoymaq — məlumatlarının
qarışması deməkdir. Ucuz görünür, sonra geri qaytarmaq mümkün olmur.

---

### ADDIM A — Müştəri üçün baza yarat (5 dəqiqə, SƏN edirsən)

1. [supabase.com](https://supabase.com) → **New project**.
2. Ad: müştərinin adı (məs. `mehmet-market`) — sonra qarışmasın.
3. **Database Password** qoy və onu **parol menecerinə yaz**. Bir daha göstərilmir.
4. Region: müştəriyə ən yaxını.
5. Layihə hazır olanda: **Settings → Database → Connection string → URI**.

Aldığın sətir belə görünür:

```
postgresql://postgres:PAROL@db.xxxxxxxx.supabase.co:5432/postgres
```

> ⚠️ Bu sətir **tam giriş açarıdır** — bütün məlumatı oxuyub silə bilər.
> WhatsApp/Telegram ilə göndərmə. Parol meneceri, şifrəli arxiv, ya da telefonla oxu.

---

### ADDIM B — Setup.exe hazırla (SƏN edirsən)

Artıq hazırdırsa keç. Yoxdursa:

```powershell
dotnet publish src/KompasOS.UI -c Release
Copy-Item "src\KompasOS.UI\bin\Release\net8.0-windows\win-x64\publish\*" "dist\KompasOS" -Recurse -Force
& "C:\Program Files\Inno Setup 6\ISCC.exe" "installer\KompasOS.iss"
```

Nəticə: `dist\KompasOS-Setup-1.1.0.exe` (~96 MB).

**Bir Setup.exe bütün müştərilər üçün eynidir.** Müştəriyə görə dəyişən tək şey
bağlantı sətridir — o, proqramın içindən verilir, pakete girmir.

---

### ADDIM C — Müştəriyə nə göndərirsən

| Nə | Necə |
|---|---|
| `KompasOS-Setup-1.1.0.exe` | USB, Google Drive, WeTransfer — fərqi yoxdur |
| Bağlantı sətri (DSN) | **ayrıca kanalla** — parol meneceri və ya telefon |

Bu ikisi **ayrı yollarla** getməlidir. Biri ələ keçsə, o biri olmadan işə yaramır.

---

### ADDIM D — Müştəri quraşdırır (10 dəqiqə, MÜŞTƏRİ edir)

Ona bu dörd cümləni göndər, kifayətdir:

1. `KompasOS-Setup-1.1.0.exe` → **sağ klik** → **Run as administrator**.
2. «Windows protected your PC» çıxsa → **More info** → **Run anyway**.
   *(Normaldır — paket sertifikatla imzalanmayıb, virus deyil.)*
3. Proqram açılanda **Bərpa ekranı** görünəcək → göndərdiyin bağlantı sətrini yapışdır
   → **«Saxla və davam et»**.
4. Proqram **cədvəlləri özü yaradır** (1–2 dəqiqə, ekranda siyahı axır), sonra
   **İlk-Quraşdırma sihirbazı** açılır: şirkət adı, mağaza, CEO hesabı.

Bitdi. Müştəri CEO istifadəçi adı və parolu ilə girir.

> Müştərinin heç bir SQL işlətməsinə, heç bir fayl kopyalamasına ehtiyac yoxdur.
> Sxem avtomatik qurulur (§4-A).

---

### ADDIM E — Sən özün üçün Root hesabı yaradırsan

CEO müştərinindir. **Root sənindir** — dəstək, diaqnostika, parametrlər üçün.

Bax: [§7 Root və vendor hesabları](#7-root-və-vendor-hesabları).

> Müştəriyə Root vermə. Root bütün limitləri dəyişə, audit görə, bazanı keçirə bilər.
> Müştəriyə CEO kifayətdir — o, öz şirkətinin hər şeyini idarə edir.

---

### Nə səhv gedə bilər — və cavabı

| Müştəri deyir | Səbəb | Nə deyirsən |
|---|---|---|
| «Virus xəbərdarlığı verir» | imzasız paket | More info → Run anyway |
| «Bağlantı qurulmadı» | səhv/köhnə DSN | sətri təkrar göndər, boşluq olmasın |
| «Cədvəllər yaranmadı» | ekranda ✗ var | ekran şəklini istə — səbəb orada yazılıb |
| «Giriş olmur, parol düzgündür» | 5 səhv cəhd → kilid | 15 dəqiqə gözləsin, kilid özü açılır |
| «Şirkət seçilməyib deyir» | Root sessiyası | başlıqdan şirkəti seçsin |

---

### Sonra: yeniləmə və dəstək

**Yeniləmə.** Yeni Setup.exe göndərirsən, müştəri üstündən quraşdırır — məlumat
itmir, baza toxunulmur. **Yeni miqrasiyanı proqram ÖZÜ TƏTBİQ ETMİR:** Root kimi gir —
gözləyən miqrasiya varsa yuxarıda zolaq çıxır → «Root panelinə keç» → «Miqrasiyaları
tətbiq et» (bir bazada bir dəfə).

**Dəstək.** Müştəri proqramın içindən «Texniki dəstək» kanalı ilə sənə yazır
(Telegram körpüsü qurulubsa mesaj sənin qrupuna düşür).

**Problemi uzaqdan görmək.** Müştəridən bu faylı istə — sirr saxlamır, yalnız
diaqnostika:

```
%ProgramData%\KompasOS\logs\kompasos-<TARİX>.log
```

**Lisenziya.** Ödənişli satırsansa: [§7](#7-root-və-vendor-hesabları) → Master panel.
Lisenziyasız da tam işləyir — məhdudiyyət yoxdur.

---
## 1. Tez başlanğıc

```
┌─ 1. Quraşdır ────────── KompasOS-Setup-1.1.0.exe   (admin hüququ ilə)
│
├─ 2. Baza sxemi ──────── --apply-migrations         (və ya SQL Editor: 00→005, §4)
│                          SIRA MƏCBURİDİR (§4)
│
├─ 3. Config ──────────── --onboard-config           (DSN + TenantId; pepper burada yaranır)
│
├─ 4. İlk hesab ───────── Proqramı aç → First-Run Wizard → CEO + mağaza
│                          VƏ YA provision-tenant.ps1 (vendor üçün)
│
├─ 5. Root (opsional) ─── --seed-root                (PIN + PAROL)
│
└─ 6. Giriş ───────────── Login: username + parol
```

### Beş kritik şey

Biri əskikdirsə **proqram açılır, amma heç kim daxil ola bilmir** — və səbəbi
dərhal görünmür:

1. Miqrasiyalar tətbiq olunub (`00-base-schema.sql` mütləq birinci)
2. `kompasos.config` → **PostgresDsn**
3. `kompasos.config` → **TenantId** — bunsuz hər giriş fail-closed rədd edilir
4. `kompasos.config` → **HashPepper** — bunsuz PIN girişi və Kiosk işləmir
5. Aktiv **ROOT və ya CEO** hesabı (`position_id` düzgün bağlanmış)

---

## 2. Ön şərtlər

| Şərt | Detal |
|---|---|
| **OS** | Windows 10/11 x64. ARM64-də x64 emulyasiyası ilə işləyir |
| **Admin hüququ** | Quraşdırıcı `PrivilegesRequired=admin` tələb edir |
| **.NET runtime** | **LAZIM DEYİL** — paket self-contained, single-file |
| **Disk** | ~400 MB |
| **Baza** | PostgreSQL / Supabase; `kompasos` + `vendor` sxemləri |
| **Şəbəkə** | Postgres pooler portu (5432/6543) + NTP üçün UDP 123 |

**Offline iş:** bağlantı kəsiləndə yazılar lokal SQLite buferinə düşür və
bağlantı qayıdanda boşalır. Lakin **ilk quraşdırma onlayn olmalıdır**.

---

## 3. Quraşdırma

```powershell
# Quraşdırıcını admin hüququ ilə işə salın
.\KompasOS-Setup-1.1.0.exe
```

### Nə yaradılır

```
C:\Program Files\KompasOS\KompasOS.UI.exe        proqram
C:\ProgramData\KompasOS\                         yazılabilən data qovluğu
C:\ProgramData\KompasOS\logs\                    jurnallar
```

### Fayl yerləri — cəld arayış

```
%ProgramData%\KompasOS\kompasos.config            şifrəli konfiqurasiya (AES-256-GCM)
%ProgramData%\KompasOS\kompasos.config.key        DPAPI açar zərfi
%ProgramData%\KompasOS\offline.db                 lokal SQLite bufer
%ProgramData%\KompasOS\vendor-client.pfx          vendor sertifikatı (yalnız vendor PC)
%ProgramData%\KompasOS\schema-snapshot.json       --dump-schema nəticəsi
%ProgramData%\KompasOS\logs\kompasos-<tarix>.log  əsas jurnal
%ProgramData%\KompasOS\logs\startup-crash.log     açılış çökməsi
%USERPROFILE%\Documents\KompasOS\tenants.registry.txt   vendor tenant reyestri
```

> ⚠️ Config açarı **bu maşına** bağlıdır (DPAPI). `kompasos.config` faylını
> başqa kompüterə köçürmək işləmir — hər maşında `--onboard-config` yenidən
> işlədilir.

---

## 4. Verilənlər bazası — miqrasiyalar

**Üç yol var:**

| Yol | Nə vaxt | Sıra/bölmə idarəsi |
|---|---|---|
| **A. Avtomatik — DSN verəndə** *(defolt)* | adi quraşdırma | proqram özü |
| **B. `--apply-migrations`** | operator aləti, CI, toplu iş | proqram özü |
| **C. SQL Editor-dan əl ilə** | ehtiyat, audit, proqramsız mühit | **SƏNİN üzərinə düşür** |

**Sıra hər üç halda məcburidir.**

### A. Avtomatik — DSN verəndə (defolt)

`kompasos.config`-ə DSN yazılan kimi tətbiq miqrasiyaları özü icra edir. Hər iki
quraşdırma yolu eyni qıfdan keçir:

- Bərpa ekranı → «Bağlantı quraşdırması» (<kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>K</kbd>)
- `--onboard-config` (§5-B)

Nəticə ekranda və `%ProgramData%\KompasOS\logs\` jurnalında görünür.

**İki qoruyucu var — hər ikisi qəsdən:**

1. **`00-base-schema.sql` yalnız BOŞ bazada işləyir.** Ölçü meyarı `kompasos`
   sxemindəki cədvəl sayıdır (reyestr DEYİL — başqa quraşdırıcı ilə qurulmuş bazada
   reyestr fərqli adlandırma daşıyır və «boş» kimi oxunardı). Doldurulmuş bazada fayl
   atlanır, çünki o, 86 funksiyanı `CREATE OR REPLACE` edir və 104 policy-ni yenidən
   yaradır — mövcud davranışın sükutla əvəzlənməsi olardı. Şübhə halında «boş deyil»
   qəbul edilir.

2. **Hovuz yeni DSN-ə baxmırsa heç nə edilmir.** Config yazıldıqdan sonra bağlantı
   hovuzu yenidən qurulur; bu alınmasa DDL hələ KÖHNƏ bazaya — əvvəlki müştərinin
   bazasına — düşə bilərdi. Belə halda əməliyyat dayanır və operator restart-a
   yönləndirilir.

**Uğursuzluq `Saved`-i aşağı salmır:** config yazılıb, yalnız sxem qurulmayıb. Səbəb
`OnboardingApplyResult.SchemaError`-dadır və ekranda ✗ nişanı ilə göstərilir. İkisini
birləşdirsəydik, operator düzgün DSN-i təkrar-təkrar yazardı.

> *Əvvəllər (2026-09-20-dək) qayda «tətbiq öz-özünə DDL icra ETMİR» idi. Nəticədə
> müştəri DSN-i verirdi, config yazılırdı, proqram isə boş bazada açılıb heç kimi login
> edə bilmirdi və səbəb heç yerdə görünmürdü — satış yolunun ən böyük maneəsi.*

> **Boş bazada birinci fayl `00-base-schema.sql`-dir** — məhsulun bütün sxemini o yaradır.
> Adı qəsdən bir sıfırla başlayır: ordinal sıralamada `'-'` (45) < `'0'` (48), yəni
> `000-`-dan ƏVVƏL gəlir. O, həm də `kompasos_app` / `kompasos_vendor` rollarını yaradır —
> **parolsuz**. Quraşdırandan sonra parolu siz təyin edirsiniz:
> `ALTER ROLE kompasos_app WITH PASSWORD '…'` (sirr fayla yazılmır, CLAUDE.md §5).

> Bütün zəncir təmiz PostgreSQL klasterində **iki dəfə** icra edilib yoxlanılıb —
> hər ikisi uğurlu, seed dublikatsız. Detallar: `installer/migrations/README.md`.

| № | Fayl | Nə gətirir |
|---|---|---|
| **00** | `installer/migrations/00-base-schema.sql` | **BÜTÜN sxem** — 105 cədvəl, 86 funksiya, 130 trigger, 104 RLS siyasəti, 7 görünüş + sistem seed-i (7 vəzifə, 64 icazə flag-i, 176 rol defoltu) + rol/qrant matrisi |
| 0 | `installer/migrations/000-rls-helpers.sql` | `current_tenant_id()`, `current_is_master()` — **bütün RLS-in təməli** |
| 1 | `installer/migrations/001-late-arrival-fine.sql` | İşə gecikmə cəriməsi |
| 2 | `installer/migrations/002-announcement-date-range.sql` | Elan tarix aralığı |
| 3 | `installer/migrations/003-db-switch-and-reminders.sql` | `db_endpoints`, `read_only_flags`, `offline_buffer`, `payment_reminders_log`, `public_holidays` |
| 4 | `installer/migrations/004-attendance-events.sql` | `attendance_events` — **kiosk davamiyyət hadisələrinin hədəf cədvəli** |
| 5 | `installer/migrations/005-vendor-license-chain.sql` | **Lisenziya zənciri** — 9 vendor cədvəli (abunəlik, kill-switch, telemetriya, Master kimliyi) + müştəri bazasının şifrəli ünvanı və çatdırılma növbəsi |
| 6 | `installer/migrations/006-whats-new-targeting.sql` | «Nə yenilik var» — rol üzrə hədəfləmə (`target_roles`), `whats_new_dismissals` |
| 7 | `installer/migrations/007-smtp-delivery.sql` | `smtp_config` — ödəniş xatırlatmalarının e-poçt kanalı (şifrəli parol) |
| 8 | `installer/migrations/008-rls-master-branch.sql` | **Master kanalı** — hər RLS siyasətinə `OR public.current_is_master()` qolu əlavə edir. Siyasəti sabit mətnlə ƏVƏZ ETMİR: mövcud ifadəni kataloqdan oxuyub `(<mövcud>) OR …` kimi yenidən qurur, yəni ad, rol, komanda və şərt qorunur — **ciddi superset** |
| 9 | `installer/migrations/009-support-branch-channel.sql` | **Filiallar arası söhbət** — `BRANCH` enum dəyəri, `from_store_id`/`to_store_id`, `support_participants`, görünürlük siyasətləri |
| 10 | `installer/migrations/010-support-branch-pair-uniqueness.sql` | Filial yarışının qapağı — `uq_support_branch_open_pair` qismən unikal indeksi (eyni cütlük üçün BİR açıq danışıq) |
| 11 | `installer/migrations/011-store-staffing.sql` | **Filial başına tələb olunan işçi sayı** — `store_staffing_requirements`. Növbə planında filialın həmin gün işçisiz qalması xəbərdarlıq kimi çıxır. Tətbiq olunmayana qədər «Filiallar» ekranındakı sahə GİZLİDİR və xəbərdarlıq hesablanmır (jurnalda bir dəfə WARNING) |

### B. Bir əmrlə tətbiq et (operator aləti)

```powershell
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --apply-migrations
```

Bütün faylları **düzgün sıra ilə** tətbiq edir və `kompasos.schema_migrations`
reyestrində qeyd edir. Təkrar çağırış artıq tətbiq olunanları **atlayır** — əmr
istənilən sayda təhlükəsiz təkrarlana bilər. Nəticə:

```
%ProgramData%\KompasOS\apply-migrations.log
```

Şərt: `kompasos.config` artıq qurulmuş olmalıdır (§5) — DSN oradan oxunur.
Başqa qovluqdan işlətmək üçün: `--apply-migrations --migrations-dir "D:\yol"`.

> **`001` və `009` iki hissədir** və icraçı onları `-- @@KOMPASOS-SPLIT@@` markerinə görə
> avtomatik ayırır (`ALTER TYPE … ADD VALUE` ilə əlavə edilən enum dəyəri eyni
> transaksiyada istifadə edilə bilmir).
> ⚠️ **Əl ilə icra edəndə marker sadəcə şərhdir** — faylı bütöv yapışdırsan
> `unsafe use of new value of enum type` ilə sınacaq. Hissələri AYRI **Run** et.

> **Yalnız filial söhbətini işə salmaq üçün** (000 → 009 → 010) hazır skript var:
> ```powershell
> powershell -ExecutionPolicy Bypass -File "installer\apply-branch-chat.ps1"
> ```
> Üç faylı müvəqqəti qovluğa yığıb sıra ilə tətbiq edir. `.exe` WinExe olduğu üçün
> konsola heç nə yazmır — skript log-un tarix möhürünü müqayisə edib prosesin
> həqiqətən başladığını yoxlayır və başlamayıbsa açıq xəta verir.

Köməkçi: `003-diagnose.sql` — 003-ün tətbiq olunub-olunmadığını yoxlayır (DDL yazmır).
İcraçı onu **qəsdən atlayır** (adında `-diagnose` var) — diaqnostikadır, miqrasiya deyil.

> **`004` buraxılmamalıdır.** Bu cədvəl olmadan kiosk hadisələri (giriş/fasilə/çıxış)
> bazaya **düşmür** — lokal offline buferdə qalır və heç vaxt sinxronlaşmır. Proqram
> normal işləyir, xəta göstərmir, ayın sonunda isə davamiyyət hesabatı **boş** olur.

Quraşdırıcı bu faylları `{app}\migrations\` qovluğuna qoyur (Start menyusunda
«Miqrasiyalar (SQL)» qısayolu) — Setup.exe alan müştəri onlara repo olmadan çatır.

### Bilməli olduğunuz dörd tələ

**`001` iki hissədir və hissələr AYRI-AYRI icra olunur.** PostgreSQL yeni enum
dəyərini onu əlavə edən transaksiyada işlətməyə imkan vermir.
⚠️ **Hissə 1 geri qaytarılmır** — `ALTER TYPE … ADD VALUE` geri alına bilmir.

**`003` fail-closed işləyir.** `000` tətbiq olunmayıbsa bütün transaksiya geri
qayıdır və 5 cədvəlin **heç biri** yaranmır. Bu, qəsdəndir: RLS-siz yaradılan
tenant cədvəli bütün şirkətlərə açıq qalardı.

**Hər miqrasiyadan sonra proqramı yenidən başladın.** Sxem yoxlaması proses
ömrü boyu bir dəfə aparılıb yaddaşda saxlanılır — SQL-i proqram açıq ikən icra
etsəniz funksiya yenidən başladana qədər aktivləşmir.

**Windows-da `psql` ilə icra edirsinizsə kodlaşdırma.** `psql` client_encoding-i
konsol kod səhifəsindən (WIN1252) götürür və faylın **ortasında**, ilk çevrilə
bilməyən baytda düşür — göstərilən sətirdə isə tamamilə düzgün SQL olur. Hər fayl
artıq ilk əməliyyat kimi `SET client_encoding = 'UTF8'` yazır, ona görə əlavə heç nə
lazım deyil; köhnə nüsxə işlədirsinizsə `$env:PGCLIENTENCODING = "UTF8"` qoyun.

### Miqrasiyadan sonra (developer)

```powershell
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --dump-schema   # snapshot yenilə
pwsh installer\refresh-schema-contract.ps1                    # test müqaviləsini yenilə
```

Sonra skriptin sadaladığı sətirləri `LiveSchemaTableContractTests.cs` →
`DocumentedMissingTables` siyahısından **əl ilə silin**. Unudulsa test yaşıl
qalır və artıq mövcud cədvəl əbədi «yoxdur» kimi sənədlənmiş olur.

---

## 5. Konfiqurasiya — `kompasos.config`

Bu fayl olmadan proqram heç nə edə bilmir. **İki yol var** — hər ikisi EYNİ servisdən
(`OnboardingConfigService`) keçir, yəni nəticə eynidir: config yazılır, bağlantı hovuzu
yenilənir və **baza sxemi avtomatik qurulur** (§4-A).

### A) Proqramın içindən — Bərpa ekranı (tövsiyə edilən)

Proqramı aç → <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>K</kbd> (config yoxdursa ekran
AVTOMATİK açılır) → **«Bağlantı quraşdırması»** kartı:

1. Postgres bağlantı sətrini yaz.
2. **«Yoxla»** — bağlantı, sxem və seed sınanılır. Yoxlanılmamış sətir YAZILMIR.
   Bu addım bazaya **heç nə yazmır** (birbaşa bağlantı açır, hovuza toxunmur).
3. **«Saxla və davam et»** — config yazılır, hovuz yenilənir, **miqrasiyalar tətbiq
   olunur**, sonra növbəti ekran açılır (tenant yoxdursa sihirbaz, varsa Login).

> ✓ nişanı yalnız config **və** sxem — hər ikisi keçəndə çıxır. Config yazılıb, sxem
> qurulmayıbsa nişan ✗ olur, mesaj səbəbi deyir və ayrıca xəbərdarlıq sətri əlavə
> olunur. «Konfiqurasiya yazıldı» sözünü tək başına uğur kimi oxumaq olmaz.

> **Panel yalnız sistem sınıq olanda açılır** — config yoxdur, DSN yoxdur, bağlantı
> alınmır və ya TenantId təyin edilməyib. Sağlam quraşdırmada bağlıdır və səbəbi
> yazılır: Bərpa ekranı giriş TƏLƏB ETMİR, ona görə işləyən sistemdə DSN-i pre-auth
> dəyişməyə icazə vermək maşına fiziki çıxışı olan şəxsə tətbiqi öz bazasına
> yönləndirmə imkanı verərdi. İşləyən sistemdə baza «DB Keçidi» ekranından dəyişilir.

### B) Terminaldan — `--onboard-config` (vendor/skript üçün)

```powershell
# MƏCBURİ
$env:KOMPASOS_ONBOARD_PG_DSN    = "postgresql://postgres:PAROL@db.xxxx.supabase.co:5432/postgres"
$env:KOMPASOS_ONBOARD_TENANT_ID = "550e8400-e29b-41d4-a716-446655440000"

# OPSİONAL (Supabase REST lazımdırsa)
$env:KOMPASOS_ONBOARD_SUPABASE_URL  = "https://xxxx.supabase.co"
$env:KOMPASOS_ONBOARD_SUPABASE_ANON = "eyJhbGciOi..."   # anon key (service_role DEYİL)
$env:KOMPASOS_ONBOARD_DEVICE_UUID   = ""                # boş → avtomatik yaradılır

& "C:\Program Files\KompasOS\KompasOS.UI.exe" --onboard-config

Remove-Item Env:KOMPASOS_ONBOARD_*
```

Nəticə jurnalı: `%ProgramData%\KompasOS\onboard.log`

Bu rejim də sxemi avtomatik qurur (§4-A) — quraşdırıcının çağırdığı yol məhz budur.

### Köhnə (Python dövrü) bazaya qoşulursan?

Bu repo-dan ƏVVƏLKİ quraşdırıcı ilə qurulmuş bazalarda `kompasos.license_tenants`
üzərində onlarla seed trigger-i var və həmin funksiyalarda **`SET search_path` bəndi
yoxdur** — gövdələri isə cədvəllərə sxemsiz müraciət edir. Supabase pooler-də sessiyanın
defolt `search_path`-ı `"$user", public`-dir, yəni `kompasos` orada YOXDUR. Nəticədə
İlk-Quraşdırma sihirbazı belə dayanırdı:

```
42P01: relation "system_limits" does not exist
```

**Həll edilib, əlavə addım tələb olunmur:** tətbiq artıq hər sessiyada
`search_path = kompasos, public` qurur (GUC-larla eyni çağırışda). Bu, həmin köhnə
funksiyaların hamısını eyni anda düzəldir. Tətbiqin öz SQL-i 100% sxem-kvalifikasiyalı
olduğu üçün dəyişiklik başqa heç nəyə toxunmur.

> Bazanın hansı quraşdırıcı ilə qurulduğunu belə bilirsən:
> `SELECT filename FROM kompasos.schema_migrations ORDER BY 1;`
> Adlar `001_username_auth.sql` formasındadırsa — Python dövrü; `000-rls-helpers.sql`
> formasındadırsa — bu repo.

**Rejim nə edir:**
- DSN verilibsə **əvvəlcə YOXLAYIR** (bağlantı + sxem + seed) və nəticəni jurnala yazır.
  Yoxlama uğursuz olsa da yazı davam edir — operator şəbəkəsiz maşında config hazırlaya
  bilər — lakin jurnalda açıq xəbərdarlıq qalır.
- Mövcud config varsa oxuyur və **verilməyən sahələri saxlayır** — yəni yalnız
  `TenantId` dəyişmək üçün də çağırıla bilər. `DeviceUuid` də saxlanılır (əvvəl hər
  çağırışda yenisi yazılırdı və maşın DB-də yeni cihaz kimi görünürdü).
- Nə yeni açar, nə yararlı köhnə config varsa açıq xəta ilə dayanır.

Hər iki yol EYNİ kodu işlədir (`OnboardingConfigService`) — davranış fərqi yoxdur.

### HashPepper — burada yaranır

PIN/parol Argon2id hash-larının «pepper»i (SEC-005) məhz bu rejimdə törədilir:

- Pepper **yoxdursa** → 32 baytlıq CSPRNG dəyər yaradılır.
- Pepper **varsa** → toxunulmur (sükutlu rotasiya bütün hash-ları öldürərdi).
- Config **əvvəlcədən mövcud idisə** → `HashPepperPrevious=""` yazılır ki,
  pepper-siz dövrdə yaradılmış hash-lar işləməyə davam etsin.

Pepper yoxdursa jurnalda:
```
[FTL] KOMPASOS_HASH_PEPPER boşdur — production-da qəbul edilmir (SEC-005)
```
və **PIN girişi + Kiosk işləmir** (parol girişi işləyir).

### TenantId olmadan giriş mümkün deyil

Config yazılır, amma `Argon2PasswordAuthenticator` cross-tenant giriş riskinə
görə **hər girişi fail-closed rədd edir**; proqram da Login əvəzinə Setup
Wizard-a yönləndirir.

---

## 6. İlk hesab — First-Run Wizard

### Wizard nə vaxt açılır

Açılışda qərar **sıra ilə** verilir — ilk uyğun gələn qazanır:

| # | Vəziyyət | Nəticə |
|---|---|---|
| 1 | Config yoxdur / `PostgresDsn` boşdur | `ConfigMissing` — **Bərpa ekranı avtomatik açılır** (bağlantı quraşdırması) |
| 2 | Config-də **`TenantId` yoxdur** | **`SetupWizard`** |
| 3 | Cədvəl yoxdur (`42P01`) | `SchemaMissing` — miqrasiyalar tətbiq olunmayıb; **Bərpa ekranı avtomatik açılır** |
| 4 | DB bağlantı xətası (`08xxx`) | `ConfigMissing` — Bərpa ekranı |
| 5 | **Aktiv ROOT/CEO sayı = 0** | **`SetupWizard`** |
| 6 | Əks halda | `Login` |

> Şərt «`employees` cədvəli boşdur» **deyil** — sayğac `positions`-a JOIN edib
> yalnız aktiv ROOT/CEO sayır.

### 4 addım

| Addım | Nə edir | Qeyd |
|---|---|---|
| **1/4 Mağazalar** | Ən azı 1 mağaza | Kod + ad + brend məcburi |
| **2/4 Executive** | **CEO** hesabı | ⚠️ **Root DEYİL** — SEC-024; `store_id` qəsdən NULL (CEO bütün şəbəkəyə baxır) |
| **3/4 Dəvətlər** | HR_Admin və s. | Opsional; `MustChangePassword = true` ilə doğulur |
| **4/4 Tamamlama** | Bir atomic tranzaksiya | Uğursuz olsa tam rollback |

**«Provision Tenant» seçimi:** tam yeni deploy-da **açıq**; tenant artıq varsa
(reset etmisiniz, ya mövcud tenant-a CEO əlavə edirsiniz) **söndürün** — yoxsa
unikal açar konflikti olur.

Tamamlama zamanı yoxlanılır: mağaza var? · admin sayı 0-dır? · saat etibarlıdır?
(NTP sürüşməsi 60 s-i keçirsə bloklanır) · CEO vəzifəsi mövcuddur?

---

## 7. Root və vendor hesabları

### Rol iyerarxiyası — dəyişməz

```
Root   = 0   ← təchizatçı (biz). TƏK BAŞINA bu pillədə
CEO    = 1   ← müştəri sahibi. Root-dan DƏRHAL aşağı, AYRI pillə
Admin  = 2
HR_Admin / Mağaza Meneceri / Kamera Nəzarətçisi = 3   ← ÜÇÜ DƏ eyni pillədə
Satıcı və digər personal = 4
```

Kiçik rəqəm = yüksək səlahiyyət. **Strict Hierarchy Guard:** aktor yalnız
ciddi şəkildə aşağı pilləyə toxuna bilər — bərabər pilləyə yox.

### Root sizə lazımdırmı?

Əksər hallarda **xeyr** — CEO kifayətdir. Yalnız 8 flag Root-a xasdır:
`can_manage_break_glass`, `can_manage_license`, `can_manage_permissions`,
`can_manage_plugins`, `can_manage_system_limits`, `can_manage_telegram_config`,
`can_manage_webhooks`, `can_switch_db`.

> Naməlum/tanınmayan icazə avtomatik `RootOnly` sayılır (fail-closed).

### Root yaratmaq

```powershell
$env:KOMPASOS_SEED_ROOT_PIN       = "9876"            # DƏQİQ 4 rəqəm
$env:KOMPASOS_SEED_ROOT_FULLNAME  = "Developer Root"
$env:KOMPASOS_SEED_ROOT_TENANT_ID = "<tenant-uuid>"
$env:KOMPASOS_SEED_ROOT_PASSWORD  = "<güclü-parol>"   # ≥8 — LOGIN ÜÇÜN LAZIMDIR
$env:KOMPASOS_SEED_ROOT_USERNAME  = "root"            # opsional

& "C:\Program Files\KompasOS\KompasOS.UI.exe" --seed-root
Remove-Item Env:KOMPASOS_SEED_*
```

UPSERT-dir → **eyni əmr həm yaradır, həm bərpa edir**. Parol verilməsə mövcud
parol qorunur. `positions`-da `code='ROOT'` yoxdursa **fail-closed dayanır**
(rolsuz işçi sistemdə «Satıcı» kimi görünərdi).

### ⚠️ Login yalnız username + parol qəbul edir

PIN **admin girişi vasitəsi deyil** — o, yalnız gün ərzində fasilə/qayıdış
modalında (`BreakPinDialog`) və Kiosk rejimində işlədilir. Parolsuz Root heç
bir ekrandan daxil ola bilmir.

```
Root girişi:  Username: root  +  Parol: <KOMPASOS_SEED_ROOT_PASSWORD>
```

PIN siyasəti: uzunluq **4–8 rəqəm**, **5 uğursuz cəhd → 15 dəqiqə kilid**.
Zəif PIN qara siyahısı **yoxdur** — `1234`, `0000` qəbul edilir; seçim
operatorun məsuliyyətidir.

### Vendor Master Panel — `--master`

```powershell
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --master
```

Lisenziya, kill-switch, abunələr, telemetriya, yayım.

**Menyuda bənd yoxdur — qəsdən.** Müştəri kassa PC-sində «Master Panel» adlı
bənd görünməməlidir, nə aktiv, nə sönük: görünən bənd özü informasiyadır.

**İki addımlı icazə:**
1. `%ProgramData%\KompasOS\vendor-client.pfx` sertifikatı kimliyi **iddia edir**
   (aktor ID-si CN sahəsindən oxunur).
2. Vendor bazası həmin iddianı **təsdiqləyir** (aktor qeydiyyatdadır, ləğv
   edilməyib).

Yalnız birincisi olsaydı, sertifikat faylını ələ keçirən hər kəs Master olardı.

### Root Control Center — şirkət seçicisi

`system_limits` cədvəlinin açarı `(tenant_id, limit_key)`-dir, yəni **hər
şirkətin öz parametrləri var**. Vendor Root hesabı konkret şirkətə bağlı deyil,
ona görə bu ekranda şirkət aktordan yox, **sizin açıq seçiminizdən** gəlir.
Seçim edilməyibsə «Yadda saxla» bağlıdır.

---

## 8. Skriptlər və əmrlər — tam istinad

> **Ortaq qayda:** sirlər (parol, PIN, DSN) heç vaxt əmr sətrinə yazılmır —
> proses siyahısında görünərdi. Hamısı mühit dəyişəni ilə ötürülür və işdən
> sonra silinir: `Remove-Item Env:KOMPASOS_*`

### 8.1 PowerShell skriptləri

| Skript | Nə edir | Nə vaxt |
|---|---|---|
| `installer/provision-tenant.ps1` | Tenant + mağaza + CEO (+ Root) — **bir atomic tranzaksiyada** | Vendor bir PC-dən çoxlu müştəri idarə edəndə |
| `installer/sign-artifacts.ps1` | Authenticode imzalama (Azure Trusted Signing və ya `.pfx`/HSM) | Müştəriyə paket verməzdən **əvvəl** |
| `installer/refresh-schema-contract.ps1` | `live-schema-tables.txt`-i snapshot-dan qurur | Miqrasiyadan **sonra**. DDL icra etmir |

#### `provision-tenant.ps1`

```powershell
cd installer

# İnteraktiv — hər şeyi növbə ilə soruşur (parollar gizli)
.\provision-tenant.ps1

# Avtomatlaşdırma üçün
.\provision-tenant.ps1 `
    -CompanyName  "ACME Retail LLC" `
    -ContactEmail "info@acme.az" `          # MƏCBURİ (lisenziya sətri NOT NULL)
    -StoreCode "ACM-01" -StoreName "Bakı filialı" -StoreBrand "ACME" `
    -CeoFullName "Elçin Əliyev" -CeoUsername "acme.ceo" -CeoPassword "..." `
    -RootPin "9876" -RootFullName "ACME Root" -RootPassword "R00t!Pass"
```

**Ön şərt:** KompasOS quraşdırılıb **və** `kompasos.config` hazırdır.
**Nəticə:** `provision-tenant.log` + `.result` (TENANT_ID / STORE_ID / CEO_ID /
ROOT_ID / LICENSE_KEY / STATUS) + `tenants.registry.txt`.

⚠️ Reyestr faylı **git-ə commit olunmamalıdır**.

#### `sign-artifacts.ps1`

```powershell
.\sign-artifacts.ps1                      # publish çıxışını imzala
.\sign-artifacts.ps1 -IncludeInstaller    # publish + Setup.exe
.\sign-artifacts.ps1 -VerifyOnly          # yalnız yoxla
```

⚠️ **Sıra vacibdir:** əvvəlcə `dist\KompasOS` içindəki binarlar imzalanır,
**sonra** ISCC çağırılır — Setup.exe-ni imzalamaq içindəki faylları imzalamır.
Sertifikat yoxdursa skript aydın mesajla dayanır; self-signed imza yaratmır
(o, SmartScreen-i keçmir, yalnız yanıldır).

### 8.2 CLI rejimləri

Hamısı `KompasOS.UI.exe` ilə çağırılır, nəticə `%ProgramData%\KompasOS\`-dadır.

| Əmr | Nə edir | Jurnal |
|---|---|---|
| `--onboard-config` | Config yazır/yeniləyir; **HashPepper yaradır** | `onboard.log` |
| `--apply-migrations` | `migrations\*.sql`-i sıra ilə tətbiq edir (idempotent) | `apply-migrations.log` |
| `--seed-root` | Root yaradır / PIN-parol yeniləyir (UPSERT) | `seed-root.log` |
| `--seed-password` | İstənilən istifadəçinin parolunu sıfırlayır | `seed-password.log` |
| `--provision-tenant` | Tam tenant provisioning | `provision-tenant.log` |
| `--dump-employees` | İşçilər + rollar + TenantId/HashPepper vəziyyəti | `employees-dump.log` |
| `--dump-schema` | DB metadata → `schema-snapshot.json` | `dump-schema.log` |
| `--master` | Vendor Master Panel | əsas jurnal |

#### Unudulmuş parolu sıfırlamaq

```powershell
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --dump-employees   # username-i tap

$env:KOMPASOS_SEED_PASSWORD_USERNAME  = "<username>"
$env:KOMPASOS_SEED_PASSWORD           = "<yeni-parol>"    # ən azı 4 simvol
$env:KOMPASOS_SEED_PASSWORD_TENANT_ID = "<tenant-uuid>"   # opsional filtr
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --seed-password
Remove-Item Env:KOMPASOS_SEED_*
```

Yalnız `is_active = TRUE` işçini yeniləyir; `must_change_password` FALSE olur.
Sətir tapılmasa jurnalda açıq yazılır — sükutla «uğur» demir.

#### `--provision-tenant` env dəyişənləri (skriptsiz çağırış)

| Dəyişən | Məcburi? |
|---|---|
| `KOMPASOS_PROVISION_COMPANY_NAME` | ✅ |
| `KOMPASOS_PROVISION_CONTACT_EMAIL` | ✅ |
| `KOMPASOS_PROVISION_STORE_CODE` / `_STORE_NAME` / `_STORE_BRAND` | ✅ |
| `KOMPASOS_PROVISION_STORE_ADDRESS` | — |
| `KOMPASOS_PROVISION_CEO_FULLNAME` | ✅ |
| `KOMPASOS_PROVISION_CEO_USERNAME` | ✅ (`^[a-z0-9][a-z0-9._-]{2,31}$`) |
| `KOMPASOS_PROVISION_CEO_PASSWORD` | ✅ (≥8) |
| `KOMPASOS_PROVISION_CEO_EMAIL` | — |
| `KOMPASOS_PROVISION_LICENSE_KEY` | — (boş → yeni açar) |
| `KOMPASOS_PROVISION_ROOT_PIN` | — (4 rəqəm; verilirsə Root da yaranır) |
| `KOMPASOS_PROVISION_ROOT_FULLNAME` | Root varsa ✅ |
| `KOMPASOS_PROVISION_ROOT_PASSWORD` | — (≥8; **verilməsə Root Login-ə girə bilmir**) |

### 8.3 Developer mühit dəyişənləri — production-da işlətməyin

| Dəyişən | Nə edir | Risk |
|---|---|---|
| `KOMPASOS_DEV_MASTER_KEY` | Config açarını MachineGuid əvəzinə env-dən götürür | Bütün maşınlarda eyni açar → oğurlanmış config hər yerdə açılır |
| `KOMPASOS_DEV_PEPPER_OK=1` | Boş pepper ilə işə salmağa icazə verir | 4 rəqəmli PIN-lərin offline brute-force-u saniyələr çəkir |

Hər ikisi **aşkar seçimdir**, sükutlu fallback deyil — qoyulmasa proqram
fail-closed dayanır.

---

## 9. Diaqnostika

| Simptom | Səbəb | Həll |
|---|---|---|
| `KOMPASOS_HASH_PEPPER boşdur` | Pepper yaradılmayıb | `--onboard-config` |
| `STARTUP_NO_TENANT` | Config-də TenantId yoxdur | `KOMPASOS_ONBOARD_TENANT_ID` ilə `--onboard-config` |
| `42P01` / `SchemaMissing` | Miqrasiyalar tətbiq olunmayıb | §4 sıra ilə |
| Login açılır, düzgün parol qəbul olunmur | TenantId yoxdur, ya config-in tenant-i işçinin tenant-i ilə uyğun deyil | `--dump-employees` ikisini də göstərir |
| Root yaradıldı, girə bilmir | Parol təyin olunmayıb (PIN Login üçün deyil) | `--seed-root` parolla, ya `--seed-password` |
| `--dump-employees`-də rol `?`/`SELLER` | `position_id` bağlanmayıb | `--seed-root`-u eyni username ilə təkrar |
| Master panel açılmır | `vendor-client.pfx` yoxdur, ya aktor Master deyil | Jurnalda `MASTER_PANEL_NOT_OPENED` səbəbi |

### Sağlam açılış jurnalı belə görünür

```
[INF] KompasOS UI başladıldı. Config: C:\ProgramData\KompasOS\kompasos.config
[INF] UI_WATCHDOG_STARTED probe="00:00:02" threshold="00:00:05"
[INF] DB_POOL_OPENED — mərkəzi Postgres hovuzu quruldu: ...
[INF] Postgres HealthCheck OK (SELECT 1 → 1)
[INF] Supabase HealthCheck: healthy=true
[INF] Admin (ROOT/CEO) sayı: 3 (tenant=...)
[INF] Startup route resolved: "Login"
```

---

## 10. Tam reset

```powershell
# 1. User data-nı sil — Supabase SQL Editor → installer\reset-user-data.sql
#    (sxem, permission-lar və positions saxlanılır)

# 2. Config-i VƏ DPAPI açarını sil — İKİSİNİ BİRLİKDƏ
#    Yalnız .key silinsə köhnə config bir daha açılmır
Remove-Item "$env:ProgramData\KompasOS\kompasos.config"     -Force -ErrorAction SilentlyContinue
Remove-Item "$env:ProgramData\KompasOS\kompasos.config.key" -Force -ErrorAction SilentlyContinue

# 3. Offline bufer (OPSİONAL — sinxronlaşmamış yazı varsa İTİR)
Remove-Item "$env:ProgramData\KompasOS\offline.db" -Force -ErrorAction SilentlyContinue

# 4. Config-i yenidən yaz (§5) — pepper də burada yaranır
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --onboard-config

# 5. Aç → wizard-dan başlayacaq
& "C:\Program Files\KompasOS\KompasOS.UI.exe"
```

---

## 11. Developer — build, test, paketləmə

### Buraxılış paketi — bir əmr

```powershell
pwsh installer\build-setup.ps1          # imzasız (yalnız daxili test)
pwsh installer\build-setup.ps1 -Sign    # müştəriyə veriləcək paket
```

Skript zənciri **məcburi sıraya** salır və hər addımı yoxlayır:
build + test qapısı → `dist\KompasOS` təmizlənir → single-file publish →
(imza) → ISCC → SHA256. Versiya qurulmuş `.exe`-nin `ProductVersion`-undan
oxunur, ona görə Setup ilə proqramın versiyası **ayrı sürüşə bilmir**.

Addımları əl ilə etmək lazım gələrsə:

```powershell
dotnet test KompasOS.sln -c Release
dotnet publish src\KompasOS.UI -c Release -r win-x64 --self-contained -o dist\KompasOS
.\installer\sign-artifacts.ps1 -Path dist\KompasOS      # installer-dən ƏVVƏL
& "C:\Program Files\Inno Setup 7\ISCC.exe" installer\KompasOS.iss
# → dist\KompasOS-Setup-<versiya>.exe
```

> `dist\KompasOS` təmizlənmədən publish edilsə köhnə binar paketə düşə bilər —
> skript məhz buna görə qovluğu hər dəfə silib yenidən yaradır.

### Quraşdırıcı nə daşıyır

`.exe`-dən başqa: `migrations\` (00→005 + README + `tools/`), `docs\`
(FIRST_RUN_GUIDE, README, DATABASE_RLS_SETUP) və `scripts\`
(provision-tenant, refresh-schema-contract, reset-user-data).
Bunlarsız müştəri bazanı qura bilmirdi — fayllar yalnız git repo-da idi.

**Cari vəziyyət:** 3062 test keçir, 0 uğursuz, 0 skip · Release build
`-warnaserror` ilə 0 xəbərdarlıq.

`Release` konfiqurasiyasında `.pdb` yaradılmır (`Directory.Build.props`) —
debug simvolları müştəri paketinə düşmür.

---

## 12. Layihə strukturu

```
src/
  KompasOS.Core/            domen + application (biznes qaydaları, use case-lər)
  KompasOS.Infrastructure/  repozitoriyalar, Supabase/Postgres, 1C, təhlükəsizlik
  KompasOS.UI/              WPF — ekranlar, ViewModel-lər, naviqasiya
tests/
  KompasOS.Core.Tests/            1818 test
  KompasOS.Infrastructure.Tests/   920 test
  KompasOS.UI.Tests/               476 test
installer/                  quraşdırıcı, miqrasiyalar, provisioning skriptləri
docs/                       spesifikasiya, RLS quraşdırması, təhlükəsizlik modeli
```

### Pozulmaz qaydalar

- **Qat sırası:** `domain ← application ← infrastructure`; `presentation` hamısına baxır.
  Domen heç vaxt Npgsql/Supabase/WPF idxal etmir.
- **Sirlər** mənbə koduna, XAML-a və commit olunan config-ə **heç vaxt** düşmür.
- **Audit-kritik data** (`leave_requests`, `fines`, `audit_logs`) last-write-wins
  ilə həll edilmir — konflikt gizlədilmir, üzə çıxarılır.
- **«Görmək = səlahiyyət»** — icazəsi olmayan bölmə render **olunmur**, sönük halda belə.
- **Cərimə düsturu:** `max(0, delay) * 2 + requested`, **VERIFIED** vaxta görə —
  operatorun klik anına görə yox.
- **Anti-fraud:** `can_verify_returns`, `can_override_return_time`, `can_issue_fines`
  Mağaza Menecerinə və Satıcıya **heç vaxt** verilmir — Root-un özü belə verə bilməz.
  Gedişi qeyd edən şəxs onu təsdiqləyən şəxs ola bilməz.
- **Vaxt:** kritik möhürlər DB trigger-i ilə server vaxtına məcbur edilir; NTP
  sürüşməsi 60 s-i keçirsə vaxt-kritik əməliyyatlar bloklanır.
- Hər manual override, DB keçidi və etiraz qərarı **dəyişməz audit jurnalına** yazılır.

---

## 13. Sənədlər

| Fayl | Nə haqqındadır |
|---|---|
| [`installer/FIRST_RUN_GUIDE.md`](installer/FIRST_RUN_GUIDE.md) | Ekran-ekran wizard təlimatı + skriptlərin genişləndirilmiş istinadı + cərimə sisteminin qurulması |
| [`KOMPASOS-ISE-SALMA-TELIMATI.txt`](KOMPASOS-ISE-SALMA-TELIMATI.txt) | İzahlı arxa plan — «niyə belədir»: qərar ağacları, hardlock cədvəlləri, offline bufer, lisenziya məntiqi |
| [`docs/DATABASE_RLS_SETUP.md`](docs/DATABASE_RLS_SETUP.md) | RLS quraşdırması |
| [`docs/DEPLOYMENT.md`](docs/DEPLOYMENT.md) | Yayım |
| [`docs/RELEASE_PROCESS.md`](docs/RELEASE_PROCESS.md) | Buraxılış prosesi |
| [`docs/THREAT_MODEL.md`](docs/THREAT_MODEL.md) | Təhlükə modeli |
| [`SECURITY.md`](SECURITY.md) | Təhlükəsizlik siyasəti |
| [`CLAUDE.md`](CLAUDE.md) | Köçürmə agentləri və qaydalar |

> Bu README ilə digər sənədlər arasında ziddiyyət görsəniz — **kod haqlıdır**.
> Sənədlərdəki hər əmr və mühit dəyişəni kod bazasına qarşı yoxlanılıb.
