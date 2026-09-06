# KompasOS — Quraşdırma, İlk İşəsalma və Skriptlər Təlimatı

Bu sənəd proqramı **sıfırdan işlək vəziyyətə** gətirməyin tam zəncirini,
**First-Run Setup Wizard**-ı və əməliyyat zamanı lazım olacaq **bütün
skriptləri/əmrləri** izah edir.

## Mündəricat

| Bölmə | Nə haqqındadır |
|---|---|
| **[A. Quraşdırma yolu](#a-quraşdırma--sıfırdan-işlək-sistemə)** | 0-dan işlək sistemə — 6 addım |
| [0. Wizard nə zaman açılır](#0-wizard-nə-zaman-açılır) | Açılış marşrutunun qərar ağacı |
| [1. Ön hazırlıq](#1-ön-hazırlıq-bir-dəfəlik) | Config + reset |
| [2–3. Wizard addımları](#2-wizard-ı-açmaq) | Mağaza → CEO → dəvətlər → tamamlama |
| [4. Root hesabı](#4-root-hesabı-lazımdırsa-vendor-əməliyyatı) | Root yaratmaq, PIN/parol bərpası |
| [5. Diaqnostika](#5-diaqnostika) | Loglar, dump əmrləri |
| [6. Vendor multi-tenant](#6-vendor-multi-tenant-workflow-tək-pc-də-çoxlu-şirkət) | `provision-tenant.ps1` |
| [6.5 Cərimə sistemi](#65-cərimə-sistemini-işə-salmaq-hər-şirkət-üçün-ayri) | Miqrasiya + Root parametrləri |
| [7. Tam reset](#7-sıfırdan-başlamaq-tam-reset) | Hər şeyi silib yenidən |
| **[B. Skriptlər və əmrlər — tam istinad](#b-skriptlər-və-əmrlər--tam-i̇stinad)** | **Hər skript: nə edir, nə vaxt, necə** |

---

## A. Quraşdırma — sıfırdan işlək sistemə

Bu ardıcıllıq **məcburidir**. Addımı atlasanız proqram açılır, amma heç kim
daxil ola bilmir — və səbəbi dərhal aydın olmur.

```
┌─ 1. Quraşdır ────────── KompasOS-Setup-1.0.0.exe (admin hüququ ilə)
│
├─ 2. Baza sxemi ──────── Supabase SQL Editor → migrations 000 → 001 → 002 → 003 → 004
│                          (SIRA MƏCBURİDİR — §B.2)
│
├─ 3. Config ──────────── --onboard-config  (DSN + TenantId; pepper burada yaranır)
│
├─ 4. İlk hesab ───────── Proqramı aç → First-Run Wizard → CEO + mağaza
│                          VƏ YA provision-tenant.ps1 (vendor üçün, §6)
│
├─ 5. Root (opsional) ─── --seed-root  (PIN + PAROL — parol Login üçün MƏCBURİDİR)
│
└─ 6. Giriş ───────────── Login: username + parol
```

**Nə lazımdır:**

| Şərt | Detal |
|---|---|
| Windows | 10/11 x64 (ARM64-də x64 emulyasiyası ilə işləyir) |
| Admin hüququ | Quraşdırıcı `PrivilegesRequired=admin` tələb edir |
| .NET runtime | **LAZIM DEYİL** — paket self-contained single-file |
| Disk | ~400 MB |
| Baza | PostgreSQL / Supabase; `kompasos` + `vendor` sxemləri |
| Şəbəkə | Postgres pooler portu (5432/6543) + NTP üçün UDP 123 |

**Beş kritik şey — biri əskikdirsə giriş mümkün olmur:**

1. Miqrasiyalar tətbiq olunub (`000` mütləq birinci)
2. `kompasos.config`-də **PostgresDsn**
3. `kompasos.config`-də **TenantId** ← bunsuz hər giriş fail-closed rədd edilir
4. `kompasos.config`-də **HashPepper** ← bunsuz PIN/Kiosk işləmir
5. Aktiv **ROOT və ya CEO** hesabı (`position_id` düzgün bağlanmış)

---

## 0. Wizard nə zaman açılır?

App başladıqda `PostgresStartupRouteResolver` config-i oxuyur və Supabase-ə
sorğu atır. Qərar SIRA ilə verilir — ilk uyğun gələn qazanır:

| # | Vəziyyət | Nəticə |
|---|---|---|
| 1 | Config yoxdur / `PostgresDsn` boşdur | `ConfigMissing` — Ctrl+Shift+K ilə Bərpa |
| 2 | Config-də **`TenantId` yoxdur** | **`SetupWizard`** |
| 3 | Cədvəl yoxdur (SQLSTATE `42P01`) | `SchemaMissing` — miqrasiyalar tətbiq olunmayıb |
| 4 | DB bağlantı xətası (`08xxx`, socket/IO) | `ConfigMissing` — Bərpa ekranı |
| 5 | **Aktiv ROOT/CEO sayı = 0** | **`SetupWizard` — bu guide açılır** |
| 6 | Əks halda | `Login` |

> ⚠️ Şərt «`employees` cədvəli boşdur» DEYİL — sayğac `positions`-a JOIN edib
> yalnız **aktiv ROOT/CEO** rolları sayır. Yəni cədvəldə onlarla satıcı olsa
> belə, ROOT/CEO yoxdursa wizard açılır.

Reset script-i icra etsəniz ROOT/CEO silinir → app avtomatik wizard-a düşür.

---

## 1. Ön hazırlıq (bir dəfəlik)

### 1.1 Supabase config məlumatları

Wizard Supabase-ə yazır, ona görə **connection string** artıq kompasos.config-də
olmalıdır. Config fayl `%ProgramData%\KompasOS\kompasos.config` — **AES-256-GCM**
ilə şifrələnib; açar təsadüfi 32 baytdır və diskdə yalnız **Windows DPAPI**
zərfində (`kompasos.config.key`) saxlanılır.

> ⚠️ Açar bu MAŞINA bağlıdır. `kompasos.config` faylını başqa kompüterə
> köçürmək İŞLƏMİR — hər maşında `--onboard-config` yenidən işlədilir.

**Əgər config yoxdursa və ya sıfırdan başlayırsınızsa**, terminaldan:

```powershell
# MƏCBURİ
$env:KOMPASOS_ONBOARD_PG_DSN    = "postgresql://postgres:PAROL@db.xxxx.supabase.co:5432/postgres"
$env:KOMPASOS_ONBOARD_TENANT_ID = "550e8400-e29b-41d4-a716-446655440000"

# OPSİONAL (Supabase REST lazımdırsa)
$env:KOMPASOS_ONBOARD_SUPABASE_URL  = "https://xxxx.supabase.co"
$env:KOMPASOS_ONBOARD_SUPABASE_ANON = "eyJhbGciOi..."   # anon key (service_role DEYİL)
$env:KOMPASOS_ONBOARD_DEVICE_UUID   = ""                # boş → avtomatik yaradılır

& "C:\Program Files\KompasOS\KompasOS.UI.exe" --onboard-config
```

> ⚠️ **Dəyişən adları budur və yalnız budur** (`App.xaml.cs`, `RunOnboardMode`).
> Bu sənədin köhnə versiyasında `KOMPASOS_ONBOARD_SUPABASE_KEY`,
> `_DB_HOST`, `_DB_PORT`, `_DB_NAME`, `_DB_USER`, `_DB_PASSWORD` yazılmışdı —
> **belə dəyişənlər kodda yoxdur** və o adlarla config ÜMUMİYYƏTLƏ yazılmır.

> ⚠️ **TenantId olmadan heç kim login ola bilmir.** Config yazılır, amma
> `Argon2PasswordAuthenticator` cross-tenant giriş riskinə görə hər girişi
> fail-closed rədd edir; proqram da Login əvəzinə Setup Wizard-a yönləndirir.

`--onboard-config` env-dən oxuyub konfiqurasiyanı şifrəli yazır və app-i
bağlayır. **Eyni zamanda `HashPepper` yoxdursa onu CSPRNG ilə yaradır**
(SEC-005) — pepper olmadan PIN girişi və Kiosk rejimi işləmir. Mövcud pepper
HEÇ VAXT sükutla dəyişdirilmir.

Sonra env dəyişənlərini silin:

```powershell
Remove-Item Env:KOMPASOS_ONBOARD_*
```

### 1.2 User məlumatlarını sıfırlayın

Supabase Dashboard → SQL Editor → `installer\reset-user-data.sql` faylının
məzmununu yapışdırın → **Run**. Nəticədə `NOTICE: Reset uğurludur — bütün
user data silindi, sxem/permission/positions saxlanıldı.` görməlisiniz.

---

## 2. Wizard-ı açmaq

App-i normal başladın:

```powershell
& "C:\Program Files\KompasOS\KompasOS.UI.exe"
```

Splash → `FirstRunSetupWizard` avtomatik açılır. **4 addımlı** proses:

---

## Addım 0 / 4 — Mağazalar (Stores)

Ən azı **1 mağaza** əlavə etməlisiniz, yoxsa `Next` düyməsi bloklanır.

| Sahə | Məcburi? | İzah |
|---|---|---|
| **Store Code** | ✅ | Qısa unikal kod (məs. `BAKU-01`, `GNJ-02`). Log/audit-də görünür. |
| **Store Name** | ✅ | Uzun ad (məs. `Bakı Nizami filialı`). UI-də göstərilir. |
| **Store Brand** | ✅ | Brand ID (məs. `KompasRetail`). Multi-brand üçün. |
| **Store Address** | opsional | Poçt ünvanı. |

`Add Store` düyməsi ilə əlavə edin. Bir neçə mağaza əlavə etmək olar.
Yanlış qeydi `Remove` ilə silin.

➡️ `Next` → Addım 1.

---

## Addım 1 / 4 — Executive Hesabı (CEO)

> ⚠️ **Vacib:** Bu addım **Root** yox, **CEO** hesabı yaradır (SEC-024 tələbi —
> Root vendor tərəfindən `--seed-root` ilə yaradılır, wizard-dan yox).
> Root sizə lazımdırsa Bölmə §4-ə baxın — wizard bitdikdən sonra əlavə edirsiniz.

| Sahə | Məcburi? | Qeyd |
|---|---|---|
| **First Name / Last Name** | ✅ | Ad, soyad |
| **Username** | ✅ | Login üçün — unikal, lowercase tövsiyə edilir (`e.aliyev`) |
| **Password** | ✅ | Argon2id + pepper ilə hash-lənir. (`PinPolicy` PAROLA aid DEYİL — o, yalnız PIN uzunluğu 4–8 və kilid 5 cəhd/15 dəq qaydasıdır.) |
| **Recovery Email** | ✅ (əgər ProvisionTenant açıqdırsa) | Reset üçün |

### `Provision Tenant` checkbox — nə vaxt açıq/söndürülü?

| Ssenari | Açıq / Söndürülü |
|---|---|
| **Tam yeni deploy** — Supabase boşdur, tenant heç yaradılmayıb | ✅ **AÇIQ** |
| **`reset-user-data.sql` icra etdiniz** — tenant/store qalır, yalnız user silindi | ⛔ **SÖNDÜRÜN** — yoxsa unique-key konflikti |
| **Mövcud tenant-a yeni CEO əlavə etmək** | ⛔ **SÖNDÜRÜN** |

Söndürüldükdə wizard mövcud tenant-ı istifadə edir və yalnız CEO işçisini
INSERT edir.

➡️ `Next` → Addım 2.

---

## Addım 2 / 4 — Əlavə İstifadəçi Dəvətləri (opsional)

Wizard-dan sonra manual əlavə edə bilərsiniz, ona görə **bu addımı boş
keçmək olar**. Amma başlanğıc üçün minimum bir HR admin dəvət etmək
məsləhətdir.

| Sahə | İzah |
|---|---|
| **First / Last Name** | Ad, soyad |
| **Username** | Login |
| **Role Code** | `HR_ADMIN`, `ADMIN`, `CAMERA_OPERATOR`, `EMPLOYEE`, `STORE_MANAGER`, `ACCOUNTANT` — bax `PermissionCatalog.cs`. |
| **Temporary Password** | İlk girişdə istifadəçi məcburi dəyişməli olacaq (`MustChangePassword = true`). |
| **Email** | Bildiriş üçün (opsional) |

> ⚠️ **Store Manager qeyd:** CLAUDE.md qaydasına görə Store Manager rolu heç
> vaxt fine-issuing, time-override və return-verification permission-larına
> sahib ola bilməz. Wizard bu rolu təklif etsə də, sonrakı əməliyyatlarda
> domain-level bu qadağa məcburidir.

`Add Invite` → bir neçə istifadəçi əlavə edin. ➡️ `Next` → Addım 3.

---

## Addım 3 / 4 — Provisioning & Tamamlama

Bu addımda wizard yığdığı bütün məlumatı bir **atomic transaction**-da yazır:
1. `kompasos.license_tenants` — tenant lövbəri (+ `vendor.tenants` reyestri)
2. `kompasos.stores` — Addım 0-dakı mağazalar
3. `kompasos.employees` — CEO + dəvətlər (password `argon2id$...` hash-i ilə)
4. `vendor.tenant_subscriptions` — trial subscription (əgər `ProvisionTenant` açıqdırsa)
5. `kompasos.audit_logs` — `TENANT_PROVISIONED` və `EMPLOYEE_CREATED` qeydləri

`Complete` düyməsinə basın. Nəticə:
- **Uğur** → `IsCompleted = true` → app avtomatik `login` route-a keçir.
- **Xəta** → `StatusMessage` qırmızı rəngdə göstərir (məs. "username already
  exists"). Xətanı düzəldib təkrar `Complete` basın. Tranzaksiya rollback
  olduğu üçün qismən yazma olmur.

---

## 3. Wizard-dan sonra ilk giriş

Login ekranında:
- **Username**: Addım 1-dəki CEO username
- **Password**: Addım 1-dəki password

CEO paneli açılır. Buradan:
- HR paneli → əlavə işçilər əlavə etmək
- ERP config → 1C serverlərini qoşmaq
- Positions → vəzifə permission-larını fərdiləşdirmək
- Telegram/Webhook → notification qaynaqları
- Backup → ilk backup planı

---

## 4. Root hesabı lazımdırsa (vendor əməliyyatı)

**Əvvəl qərar verin:** Root sizə həqiqətən lazımdırmı?
- **Əksər hallarda CEO kifayətdir.** `PermissionCatalog.cs`-də permission-ların
  təxminən 99%-i `R(SystemRole.Root, SystemRole.Ceo, SystemRole.Admin)` kimi
  paylaşılıb — CEO ilə HR paneli, ERP config, fine appeals, backup, kamera,
  telegram, webhook — hər şey əlçatandır.
- Yalnız bir neçə vendor-səviyyəli əməliyyat (system_limits dəyişmək, DB
  switch, tenant kill-switch, master license paneli) Root-a xasdır.

### Wizard bitdikdən sonra Root əlavə etmək

1. **Tenant ID-ni tap** — Supabase SQL Editor-də:
   ```sql
   SELECT tenant_id, tenant_name FROM kompasos.license_tenants;
   -- vendor reyestri: SELECT id, name FROM vendor.tenants;
   ```
   > ⚠️ `kompasos.tenants` adlı cədvəl YOXDUR. Tenant lövbəri
   > `kompasos.license_tenants`, vendor reyestri isə `vendor.tenants`-dır.

2. **`--seed-root` ilə Root yarat:**
   ```powershell
   $env:KOMPASOS_SEED_ROOT_PIN       = "9876"            # DƏQİQ 4 rəqəm
   $env:KOMPASOS_SEED_ROOT_FULLNAME  = "Developer Root"
   $env:KOMPASOS_SEED_ROOT_TENANT_ID = "<tenant-uuid>"   # Addım 1-dəki UUID
   $env:KOMPASOS_SEED_ROOT_PASSWORD  = "<güclü-parol>"   # ≥8 simvol — LOGIN ÜÇÜN LAZIMDIR
   $env:KOMPASOS_SEED_ROOT_USERNAME  = "root"            # opsional, defolt "root"

   & "C:\Program Files\KompasOS\KompasOS.UI.exe" --seed-root
   Remove-Item Env:KOMPASOS_SEED_*
   ```
   Nəticə jurnalı: `%ProgramData%\KompasOS\seed-root.log`

   Rejim UPSERT-dir: eyni username+tenant varsa PIN, `position_id` və (parol
   verilibsə) parol yenilənir, kilid sayğacları sıfırlanır. Yəni **PIN və ya
   parol dəyişmək üçün də eyni əmr işlədilir**.

   `positions` cədvəlində `code='ROOT'` sətri yoxdursa rejim **dayanır** və
   heç nə yazmır — rolsuz işçi yaratmaq sistemdə onu «Satıcı» kimi göstərərdi.

3. **Login ekranında:**
   - **Username: `root`** + **Addım 2-dəki parol**
   - Root Control Center açılır

> ⚠️ **Login ekranı YALNIZ username + parol qəbul edir.**
> Bu sənədin köhnə versiyasında «username sahəsi boşdur, PIN daxil edin»
> yazılmışdı — belə giriş yolu **yoxdur** (`LoginView.xaml`). PIN yalnız
> gün ərzində fasilə/qayıdış modalında (`BreakPinDialog`) və Kiosk rejimində
> işlədilir. Parol verilməmiş Root heç bir ekrandan daxil ola bilmir.

### PIN qaydaları

`PinPolicy` yalnız **uzunluq (4–8 rəqəm)** və **kilid (5 uğursuz cəhd → 15
dəqiqə)** təyin edir.

> ⚠️ Bu sənədin köhnə versiyasında «weak PIN qadağan siyahısı (`0000`, `1234`
> …)» yazılmışdı — **kodda belə siyahı yoxdur**. `--seed-root` yalnız «4
> rəqəmdirmi» yoxlayır. Zəif PIN seçməmək operatorun məsuliyyətidir.

### Root PIN-ini və ya parolunu itirsəniz

Sadəcə `--seed-root`-u yeni dəyərlərlə TƏKRAR işlədin (yuxarıdakı Addım 2) —
UPSERT olduğu üçün mövcud sətir yenilənir. Əl ilə SQL yazmağa ehtiyac yoxdur.

Yalnız parolu dəyişmək üçün `--seed-password` da işləyir:
```powershell
$env:KOMPASOS_SEED_PASSWORD_USERNAME = "root"
$env:KOMPASOS_SEED_PASSWORD          = "<yeni-parol>"
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --seed-password
```

### Root göründüyü halda «tanınmırsa»

`--dump-employees` işlədin və `employees-dump.log`-da həmin sətrin **ROL**
sütununa baxın. `?` və ya `SELLER` görünürsə, sətir köhnə (qüsurlu) rejimlə
`position_id` təyin edilmədən yaradılıb. Düzəlişi: `--seed-root`-u eyni
username ilə təkrar işlədin — indi `position_id` də yenilənir.

---

## 5. Diaqnostika

Wizard işləmirsə:

```powershell
# Config oxunulanmı, DB açılırmı — schema dump edir (sirlər yoxdur)
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --dump-schema

# employees cədvəlində nələr var (pin_hash <redacted>)
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --dump-employees
```

Log fayllar: `%ProgramData%\KompasOS\logs\kompasos-<date>.log`
Startup crash: `%ProgramData%\KompasOS\logs\startup-crash.log`

---

## 6. Vendor Multi-Tenant Workflow (tək PC-də çoxlu şirkət)

Əgər vendor operatorsunuz və tək Windows PC-də bir neçə müştəri şirkətin
lisenziyasını idarə edirsinizsə, hər yeni müştəri üçün wizard-ı əl ilə
doldurmaq praktik deyil. `provision-tenant.ps1` script tam avtomatlaşdırılmış
alternativdir.

### Necə işləyir

Script `--provision-tenant` CLI mode-una əsaslanır (bax
`App.xaml.cs:RunProvisionTenantMode`). Bir atomic tranzaksiyada YARADIR:
1. `kompasos.license_tenants` + `vendor.tenants` — tenant (şirkət)
2. `kompasos.stores` — mağaza(lar)
3. `kompasos.employees` — CEO (username + password)
4. `kompasos.employees` — Root (PIN + Login parolu) — opsional

Xəta halında hamısı **rollback** olur (ya hər şey, ya heç nə).

### İstifadə — interactive rejim

```powershell
cd "C:\Users\<siz>\Desktop\kompasos c#\installer"
.\provision-tenant.ps1
```

Script sizdən növbə ilə soruşur:
- Şirkət adı
- Mağaza kodu + adı + brand + ünvan
- CEO tam adı + username + password (SecureString — ekrana yazılmır)
- CEO email (opsional)
- Root PIN (4 rəqəm — boş qoysanız Root yaradılmır)
- Root tam adı (əgər PIN verilibsə)
- **Root LOGIN parolu** (əgər PIN verilibsə) — boş qoysanız Root Login-ə girə bilmir

Sonra xülasə göstərir → təsdiq → provisioning işə düşür → 5-10 saniyədə hazır olur.

### İstifadə — CLI parametrləri (avtomatlaşdırma üçün)

```powershell
.\provision-tenant.ps1 `
    -CompanyName  "ACME Retail LLC" `
    -StoreCode    "ACM-01" `
    -StoreName    "Bakı Nizami filialı" `
    -StoreBrand   "ACME" `
    -StoreAddress "Nizami küç. 42" `
    -CeoFullName  "Elçin Əliyev" `
    -CeoUsername  "acme.ceo" `
    -CeoPassword  "Str0ngP@ssw0rd!" `
    -CeoEmail     "elchin@acme.az" `
    -RootPin      "9876" `
    -RootFullName "ACME Root Operator" `
    -RootPassword "R00t!Str0ngPass"
```

> ⚠️ `-RootPassword` verilməsə Root yaradılır, amma **Login ekranından girə
> bilmir** (Login yalnız username+parol qəbul edir). İnteraktiv rejimdə skript
> bunu ayrıca soruşur.

Batch üçün `.csv`-dən oxuyub loop-da çağıra bilərsiniz.

### Nəticə

Uğur halında script göstərir:
```
UĞUR — tenant hazırdır
  Tenant ID:    550e8400-e29b-41d4-a716-446655440000
  Store ID:     ...
  CEO ID:       ...
  Root ID:      ...

  Giriş:
    Username: acme.ceo
    Password: <sizin təyin etdiyiniz>

    Root username: root
    Root parolu:   <sizin təyin etdiyiniz>   <- Login bununla olur
    Root PIN:      9876                      (yalniz fasile modali ve Kiosk)
```

Və `%USERPROFILE%\Documents\KompasOS\tenants.registry.txt` faylına
tenant qeydiyyatı əlavə olunur (audit üçün).

> ⚠ Registry faylı **git-ə commit olunmamalıdır** — `.gitignore`-a əlavə
> edilib. Password açıq şəkildə saxlanmır; itirsəniz `--seed-password`
> ilə yenidən təyin edin.

### İkiüzlü login — hansı hesabla girmək?

Script bir tenant üçün həm CEO həm də Root yaradır. Login ekranında:

| Hesab | Login sahələri | Hara düşür |
|---|---|---|
| **CEO** | Username `acme.ceo` + parol | Standart admin paneli |
| **Root** | Username `root` + **Root parolu** | Root Control Center |

> ⚠️ Root **PIN-i Login üçün deyil**. PIN yalnız gün ərzində fasilə/qayıdış
> modalında və Kiosk rejimində işlədilir. `-RootPassword` verilməyibsə Root
> heç bir ekrandan daxil ola bilmir — bu halda `--seed-password` ilə parol
> təyin edin (§4).

### Diaqnostika

Uğursuz olsa: `%ProgramData%\KompasOS\provision-tenant.log` faylını oxuyun.
Hər çağırış bir sətir "başladı" + status + səhv detalları yazır.

---

## 6.5 Cərimə sistemini işə salmaq (HƏR ŞİRKƏT ÜÇÜN AYRI)

Cərimə mexanizmi quraşdırmadan sonra **söndürülmüş vəziyyətdə** gəlir: bütün
dərəcələr `0.00`-dır, yəni gecikməyə görə **pul cəriməsi yaranmır**. Bu, qəsdəndir
(BR-002) — təyin edilməmiş dərəcə ilə avtomatik pul kəsmək hüquqi riskdir. Dərəcəni
təyin etmək **biznes qərarıdır və sizin əlinizdədir**.

### Addım A — miqrasiya (yalnız BİR DƏFƏ, bütün şirkətlər üçün ortaq)

İşə gecikmə cəriməsi sxem genişlənməsi tələb edir:

```
Supabase Dashboard → SQL Editor → installer/migrations/001-late-arrival-fine.sql
```

⚠️ Fayl **İKİ HİSSƏDƏN** ibarətdir və hissələr **AYRI-AYRI icra olunur** —
PostgreSQL yeni enum dəyərini onu əlavə edən transaksiyada istifadə etməyə imkan
vermir. Faylda hər hissənin başlığında bu izah var.

⚠️ **HİSSƏ 1 geri qaytarılmır** — `ALTER TYPE … ADD VALUE` icra olunduqdan sonra
`AUTO_LATE_ARRIVAL` dəyəri tipdə əbədi qalır (Postgres enum-dan dəyər silməyi
dəstəkləmir). Hissə 2 geri qaytarıla bilər, faylın sonundakı ROLLBACK bölməsinə baxın.

Miqrasiyadan **əvvəl** proqram normal işləyir — cərimə icmalı, aylıq icmal, Excel ixracı,
işçi kartı hamısı açılır; sadəcə işə gecikmə cəriməsi yaranmır (cəhd edilsə açıq xəta mətni
verilir və davamiyyət təsdiqi geri qaytarılır, yəni gecikmə itmir).

⚠️ **Miqrasiyadan sonra proqramı YENİDƏN BAŞLADIN.** Sxem yoxlaması proses ömrü boyu bir dəfə
aparılıb yaddaşda saxlanılır (hər sorğuda `information_schema`-ya getmək lazımsız yükdür).
SQL-i proqram açıq ikən icra etsəniz, işə gecikmə cəriməsi yenidən başladana qədər aktivləşməyəcək.

### Addım B — Root parametrləri (HƏR ŞİRKƏT ÜÇÜN AYRICA)

`Root Control Center` → yuxarıdakı **«Şirkət:»** seçicisindən şirkəti seçin →
**Cərimələr** tab-ı.

> Şirkət seçicisi ona görə var ki, `system_limits` cədvəlinin açarı
> `(tenant_id, limit_key)`-dir — **hər şirkətin öz dəyərləri var**. Seçim etmədən
> «Yadda saxla» düyməsi bağlıdır; sağ üstdə «Redaktə edilir: <şirkət adı>» yazısı
> həmişə görünür ki, səhv şirkətə yazmayasınız.

| Parametr | Nə edir | Defolt |
|---|---|---|
| `DELAY_FINE_RATE_PER_MINUTE` | **Fasilədən** gecikmənin dəqiqə dəyəri (AZN) | `0.00` = söndürülüb |
| `DELAY_FINE_MAX_PER_INCIDENT` | Fasilə gecikməsində bir hadisə üzrə tavan | `0.00` = tavansız |
| `LATE_ARRIVAL_FINE_RATE_PER_MINUTE` | **İşə** gecikmənin dəqiqə dəyəri (AZN) | `0.00` = söndürülüb |
| `LATE_ARRIVAL_FINE_MAX_PER_INCIDENT` | İşə gecikmədə bir hadisə üzrə tavan | `0.00` = tavansız |
| `LATE_TOLERANCE_MINUTES` | Bu dəqiqələr gecikmə sayılmır | `15` |
| `FINE_APPEAL_WINDOW_HOURS` | İşçinin etiraz müddəti (nəşrdən sonra) | `72` |
| `FINE_OWNER_SHARE_PERCENT` | **Cərimənin neçə faizi sahibkar hesabına köçür** | `0` = bölgü göstərilmir |

**Tavan haqqında:** dərəcədə `0` «söndürülüb» deməkdir, tavanda `0` isə «tavansız».
Tavansız 8 saatlıq gecikmə 2.50 AZN/dəq ilə 1200 AZN verər — tavan qoymağı tövsiyə edirik.

**Sahibkar payı haqqında:** bu parametr **işçidən tutulan məbləği DƏYİŞMİR**. 100 AZN
cərimə + 70% → işçinin premiyasından yenə 100 AZN tutulur, hesabatda isə əlavə olaraq
70 AZN «sahibkar payı» və 30 AZN «qalıq» sütunları görünür.

### Addım C — cərimə növləri və qiymətləri

`Kataloqlar` → **Cərimə Növləri** tab-ı. Hər sətirdə «Düzəliş» düyməsi ilə **adı və
standart məbləği** dəyişə bilərsiniz.

Qiymət dəyişikliyi **yalnız bundan sonra yazılacaq cərimələrə** şamil olunur —
keçmiş cərimələr öz məbləğini saxlayır (cərimə yaradılarkən məbləğ sətrə köçürülür).
Silmə yoxdur, yalnız «Deaktiv» — keçmiş cərimənin səbəbini «naməlum»a çevirmək audit
izini qırardı.

### Addım D — aylıq Excel hesabatı

`Aylıq Hesabatlar` bölməsi (`can_export_reports` səlahiyyəti tələb olunur). İki **AYRI**
fayl çıxır və qəsdən birləşdirilmir:

- **`Davamiyyet_YYYY-MM.xlsx`** — yalnız fiks maaş uçotu, cərimə məlumatı YOXDUR.
- **`Premiya_Cerime_YYYY-MM.xlsx`** — cərimələr **əsas maaşdan deyil, premiyadan** tutulur.
  Sütunlar: … `G` = tam cərimə məbləği, `J` = sahibkar payı %, `K` = sahibkar payına
  köçən məbləğ, `L` = qalıq. **`K + L = G`** hər sətirdə zəmanətlidir.

Fayl **diskə yazıldıqdan SONRA** cərimələr «ixrac olundu» işarələnir — yazma uğursuz
olsa heç nə işarələnmir və cərimələr növbəti hesabatda yenə namizəd olur.

---

## 6.7 DB keçidi və ödəniş xatırlatmaları (yalnız BİR DƏFƏ, bütün şirkətlər üçün ortaq)

Dörd funksiya sxem genişlənməsi tələb edir və onsuz **açıq xəta ilə dayanır** (sükutla
yanlış davranmır):

| Funksiya | Cədvəl | Miqrasiyasız nə olur |
|---|---|---|
| DB keçidi (Cloud ↔ Özəl Server) | `db_endpoints` | Keçid başlaya bilmir |
| Texniki xidmət read-only rejimi | `read_only_flags` | Rejim qurula bilmir |
| Keçid öncəsi bufer yoxlaması | `offline_buffer` | Qalıq sayı ölçülə bilmir |
| Ödəniş xatırlatmaları | `payment_reminders_log` | İdempotentlik jurnalı yoxdur |

```
Supabase Dashboard → SQL Editor → installer/migrations/003-db-switch-and-reminders.sql
```

⚠️ **Ön şərt:** `public.current_tenant_id()` və `public.current_is_master()` funksiyaları
mövcud olmalıdır (`docs/DATABASE_RLS_SETUP.md`). Miqrasiya onları yoxlayır və yoxdursa
**dayanır** — RLS-siz yaradılmış cədvəl bütün şirkətlərə açıq qalardı.

Fayl **idempotentdir** (təkrar icra oluna bilər) və tək transaksiyadadır. Sonda `NOTICE`
sətirləri hansı cədvəlin yaradıldığını göstərir.

⚠️ **Miqrasiyadan sonra proqramı YENİDƏN BAŞLADIN** — sxem yoxlaması proses ömrü boyu bir
dəfə aparılıb yaddaşda saxlanılır.

---

## 6.6 Gündəlik Tabel (Mağaza Menecerinin gündəlik işi)

`Gündəlik Tabel` bölməsi — `can_fill_daily_attendance` səlahiyyəti tələb olunur.
Menyuda yalnız həmin flag olan istifadəçidə görünür.

### Statuslar ƏL İLƏ dəyişdirilmir

Sətirlərin statusu **avtomatik** çıxarılır və ekranda «bu adamı gəldi elə» düyməsi
**qəsdən yoxdur**. Mənbələr:

| Status | Haradan gəlir |
|---|---|
| Gəlib (təsdiqlənib) | `attendance_records.check_in_status = VERIFIED` |
| Gecikib | eyni sətir + `is_late` |
| Təsdiq gözləyir | `check_in_status = PENDING_VERIFICATION` |
| İcazədə (bayırda) | həmin günə aid açıq icazə sətri |
| Məzuniyyətdə | təsdiqlənmiş illik məzuniyyət tarixə düşür |
| İstirahət günü | növbə cədvəlində `is_off_day` |
| Gəlməyib | plan «iş günü», heç bir qeyd yoxdur, **gün bitib** |
| Plansız işdə | plan «istirahət», amma check-in var |

Status əl ilə dəyişdirilə bilsəydi, tabel davamiyyət faktının **üzərinə** yazılan
sərbəst sənədə çevrilərdi və cərimə/maaş hesablamasının əsası itərdi.

### Uyğunsuzluq (mismatch)

İki hal qırmızı işarələnir: **plan «iş günü» + qeyd yox** (gəlməyib) və
**plan «istirahət» + işdə görünüb** (plansız işdə). İmzalamazdan əvvəl bunlara qeyd
yazın — imza HR-a «hər şeyi gördüm və qəbul edirəm» siqnalı verir.

### Təsdiq və geri açma

- **«Tabeli təsdiqlə»** — imza tarixi **server saatından** götürülür, düymənin basıldığı
  andan yox (iş masasının saatını dəyişərək tarixi geri çəkmək mümkün deyil).
- **«Təsdiqi geri al»** — **İKİ ŞƏXS** tələb olunur: ikinci şəxs siyahıdan seçilir,
  **öz PIN kodunu** daxil edir və ən az **10 simvolluq səbəb** yazılır. İkinci şəxsdə
  `can_approve_dual_control_override` flag-i olmalıdır; eyni adam hər iki tərəf ola
  bilməz (hər iki flag-i daşısa belə). Hər geri açılış dəyişməz audit jurnalına düşür.
- Geri açıldıqdan sonra tabel **cari faktlarla yenidən doldurulur** — məsələn check-in
  sonradan təsdiqlənibsə status özü düzəlir.

### Gün bitibmi?

«Gəlməyib» qərarı yalnız gün bitdikdən sonra verilir; gün davam edirsə status
«Təsdiq gözləyir» qalır (işçi hələ gələ bilər). Bu qərar **mağazanın saat qurşağına**
(`stores.timezone`, defolt `Asia/Baku`) və server saatına görə verilir.

### Nə saxlanılır

Yalnız **imzalanmış surət** saxlanılır: işçi, status, plan, menecer qeydi. Gecikmə
dəqiqəsi tabel cədvəlində saxlanmır — onun daimi mənbəyi `attendance_records`-dur və
ekran hər açılışda oradan oxuyur.

---

## 7. Sıfırdan başlamaq (tam reset)

```powershell
# 1. Bütün user data-nı Supabase-dən sil
#    Supabase Dashboard → SQL Editor → reset-user-data.sql

# 2. Lokal config-i VƏ onun DPAPI açarını sil — İKİSİNİ BİRLİKDƏ.
#    Yalnız .key silinsə köhnə config bir daha açılmır (şifrə açarı itir).
Remove-Item "$env:ProgramData\KompasOS\kompasos.config"     -Force -ErrorAction SilentlyContinue
Remove-Item "$env:ProgramData\KompasOS\kompasos.config.key" -Force -ErrorAction SilentlyContinue

# 3. Offline buferi sil (OPSİONAL — sinxronlaşmamış yazı varsa İTİR)
Remove-Item "$env:ProgramData\KompasOS\offline.db" -Force -ErrorAction SilentlyContinue

# 4. Log-ları təmizlə (opsional)
Remove-Item "$env:ProgramData\KompasOS\logs\*" -Force -ErrorAction SilentlyContinue

# 5. Config-i yenidən yaz (§1.1) — pepper də burada yaranır
#    ... $env:KOMPASOS_ONBOARD_PG_DSN / _TENANT_ID ...
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --onboard-config

# 6. App-i aç → wizard-dan başlayacaq
& "C:\Program Files\KompasOS\KompasOS.UI.exe"
```
---

## B. Skriptlər və əmrlər — tam istinad

Burada layihədəki **hər** skript və CLI rejimi var: nə edir, nə vaxt işlədilir,
necə çağırılır, nəticəni harada görürsünüz.

> **Ortaq qayda:** sirlər (parol, PIN, DSN) HEÇ VAXT əmr sətrinə yazılmır —
> proses siyahısında görünərdi. Hamısı mühit dəyişəni ilə ötürülür və işdən
> sonra silinir: `Remove-Item Env:KOMPASOS_*`

### B.1 PowerShell skriptləri (`installer\`)

#### `provision-tenant.ps1` — yeni şirkəti bir əmrlə qurmaq

| | |
|---|---|
| **Nə edir** | Tenant + mağaza + CEO (+ opsional Root) — **bir atomic tranzaksiyada** |
| **Nə vaxt** | Vendor bir PC-dən çoxlu müştəri idarə edəndə; wizard-ı bypass edir |
| **Ön şərt** | KompasOS quraşdırılıb **və** `kompasos.config` hazırdır (`--onboard-config`) |
| **Nəticə** | `%ProgramData%\KompasOS\provision-tenant.log` + `.result` faylı |
| **Reyestr** | `%USERPROFILE%\Documents\KompasOS\tenants.registry.txt` (git-ə commit ETMƏYİN) |

```powershell
cd "C:\Users\<siz>\Desktop\kompasos c#\installer"

# İnteraktiv — hər şeyi növbə ilə soruşur (parollar gizli daxil edilir)
.\provision-tenant.ps1

# Avtomatlaşdırma üçün — tam parametrlərlə
.\provision-tenant.ps1 `
    -CompanyName  "ACME Retail LLC" `
    -ContactEmail "info@acme.az" `          # MƏCBURİ (lisenziya sətri NOT NULL)
    -StoreCode "ACM-01" -StoreName "Bakı filialı" -StoreBrand "ACME" `
    -CeoFullName "Elçin Əliyev" -CeoUsername "acme.ceo" -CeoPassword "..." `
    -RootPin "9876" -RootFullName "ACME Root" -RootPassword "R00t!Pass"
```

⚠️ `-RootPassword` olmadan Root Login-ə girə bilmir. Xəta halında **hamısı
rollback** olur — yarımçıq şirkət qalmır.

---

#### `sign-artifacts.ps1` — buraxılışı imzalamaq (yalnız developer)

| | |
|---|---|
| **Nə edir** | `KompasOS.UI.exe`, `KompasOS.*.dll` və installer-i Authenticode ilə imzalayır |
| **Nə vaxt** | Müştəriyə paket verməzdən ƏVVƏL. İmzasız build yalnız daxili testdir |
| **Rejimlər** | (a) Azure Trusted Signing, (b) `.pfx` / HSM / USB token |
| **Təhlükəsizlik** | Parol/thumbprint hardcode EDİLMİR; `.pfx` parolu signtool-un əmr sətrinə ötürülmür |

```powershell
.\sign-artifacts.ps1                      # publish çıxışını imzala
.\sign-artifacts.ps1 -IncludeInstaller    # publish + Setup.exe
.\sign-artifacts.ps1 -VerifyOnly          # yalnız yoxla, imzalama
```

⚠️ **Sıra vacibdir:** əvvəlcə `dist\KompasOS` içindəki binarlar imzalanır,
SONRA `ISCC.exe` çağırılır. Setup.exe-ni imzalamaq içindəki faylları imzalamır.
Sertifikat yoxdursa skript aydın mesajla dayanır — self-signed imza yaratmır
(o, SmartScreen-i keçmir, yalnız yanıldır).

---

#### `refresh-schema-contract.ps1` — miqrasiyadan sonrakı test müqaviləsi

| | |
|---|---|
| **Nə edir** | `live-schema-tables.txt`-i snapshot-dan yenidən qurur və `DocumentedMissingTables`-dən silinməli sətirləri sadalayır |
| **Nə vaxt** | Canlı bazaya yeni miqrasiya tətbiq etdikdən SONRA |
| **DDL icra edir?** | **XEYR** — yalnız oxuyur və mətn faylı yazır |

```powershell
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --dump-schema   # 1) snapshot yenilə
pwsh installer\refresh-schema-contract.ps1                      # 2) müqaviləni yenilə
pwsh installer\refresh-schema-contract.ps1 -Check               # yalnız yoxla (fərq varsa exit 1)
```

⚠️ 3-cü addımı **əl ilə** edin: skriptin sadaladığı sətirləri
`tests\KompasOS.Infrastructure.Tests\LiveSchemaTableContractTests.cs` →
`DocumentedMissingTables` siyahısından silin. Unudulsa test **yaşıl qalır** və
artıq mövcud cədvəl əbədi «yoxdur» kimi sənədlənmiş olur.

---

### B.2 SQL faylları (`installer\migrations\` və `installer\`)

Hamısı **Supabase Dashboard → SQL Editor**-dan icra olunur.

| Fayl | Nə gətirir | Qeyd |
|---|---|---|
| `000-rls-helpers.sql` | `current_tenant_id()`, `current_is_master()` | **BÜTÜN RLS-in təməli — BİRİNCİ icra edin** |
| `001-late-arrival-fine.sql` | İşə gecikmə cəriməsi | **İKİ hissə, ayrı-ayrı icra**; Hissə 1 geri qaytarılmır |
| `002-announcement-date-range.sql` | Elan tarix aralığı | — |
| `003-db-switch-and-reminders.sql` | `db_endpoints`, `read_only_flags`, `offline_buffer`, `payment_reminders_log`, `public_holidays` | 000-dən SONRA; idempotent |
| `003-diagnose.sql` | 003-ün tətbiq olunub-olunmadığını yoxlayır | Diaqnostika, DDL yazmır |
| `reset-user-data.sql` | User data-nı silir, sxem/permission/positions saxlayır | §7 |

⚠️ **Hər miqrasiyadan sonra proqramı YENİDƏN BAŞLADIN** — sxem yoxlaması proses
ömrü boyu bir dəfə aparılıb yaddaşda saxlanılır.

⚠️ `003` fail-closed işləyir: `000` tətbiq olunmayıbsa **bütün transaksiya geri
qayıdır** və 5 cədvəlin heç biri yaranmır.

---

### B.3 CLI rejimləri (`KompasOS.UI.exe --...`)

Hamısı `C:\Program Files\KompasOS\KompasOS.UI.exe` ilə çağırılır və nəticəni
`%ProgramData%\KompasOS\` içindəki `.log` faylına yazır.

| Əmr | Nə edir | Jurnal |
|---|---|---|
| `--onboard-config` | Config yazır/yeniləyir; **HashPepper yaradır** | `onboard.log` |
| `--seed-root` | Root yaradır / PIN-parol yeniləyir (UPSERT) | `seed-root.log` |
| `--seed-password` | İstənilən istifadəçinin parolunu sıfırlayır | `seed-password.log` |
| `--provision-tenant` | Tam tenant provisioning (bir tranzaksiya) | `provision-tenant.log` |
| `--dump-employees` | İşçilər + rolları + config.TenantId/HashPepper vəziyyəti | `employees-dump.log` |
| `--dump-schema` | DB metadata → `schema-snapshot.json` | `dump-schema.log` |
| `--master` | Vendor Master Panel (sertifikat tələb olunur) | əsas jurnal |

#### `--onboard-config` — config + pepper

```powershell
$env:KOMPASOS_ONBOARD_PG_DSN    = "postgresql://postgres:PAROL@host:5432/postgres"
$env:KOMPASOS_ONBOARD_TENANT_ID = "<tenant-uuid>"
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --onboard-config
Remove-Item Env:KOMPASOS_ONBOARD_*
```
Mövcud dəyərləri **qoruyur** — yalnız TenantId dəyişmək üçün də çağırıla bilər.
Mövcud pepper HEÇ VAXT sükutla dəyişdirilmir.

#### `--seed-root` — Root yaratmaq / PIN-parol dəyişmək

```powershell
$env:KOMPASOS_SEED_ROOT_PIN       = "9876"            # dəqiq 4 rəqəm
$env:KOMPASOS_SEED_ROOT_FULLNAME  = "Developer Root"
$env:KOMPASOS_SEED_ROOT_TENANT_ID = "<tenant-uuid>"
$env:KOMPASOS_SEED_ROOT_PASSWORD  = "<güclü-parol>"   # ≥8 — LOGIN ÜÇÜN
$env:KOMPASOS_SEED_ROOT_USERNAME  = "root"            # opsional
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --seed-root
Remove-Item Env:KOMPASOS_SEED_*
```
UPSERT-dir → **eyni əmr həm yaradır, həm bərpa edir**. Parol verilməsə mövcud
parol qorunur. `positions`-da `code='ROOT'` yoxdursa fail-closed dayanır.

#### `--seed-password` — unudulmuş parolu sıfırlamaq

```powershell
$env:KOMPASOS_SEED_PASSWORD_USERNAME  = "acme.ceo"
$env:KOMPASOS_SEED_PASSWORD           = "<yeni-parol>"
$env:KOMPASOS_SEED_PASSWORD_TENANT_ID = "<tenant-uuid>"   # opsional filtr
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --seed-password
Remove-Item Env:KOMPASOS_SEED_*
```
Yalnız `is_active = TRUE` işçini yeniləyir; `must_change_password` FALSE olur.
Sətir tapılmasa jurnalda açıq yazılır (sükutla «uğur» demir).

#### `--provision-tenant` — skriptsiz, birbaşa çağırış

Adətən `provision-tenant.ps1` işlədilir (§B.1). Skriptsiz çağırmaq lazımdırsa
env dəyişənləri bunlardır:

| Dəyişən | Məcburi? | Qeyd |
|---|---|---|
| `KOMPASOS_PROVISION_COMPANY_NAME` | ✅ | Şirkət/tenant adı |
| `KOMPASOS_PROVISION_CONTACT_EMAIL` | ✅ | `license_tenants` NOT NULL + e-poçt CHECK |
| `KOMPASOS_PROVISION_STORE_CODE` / `_STORE_NAME` / `_STORE_BRAND` | ✅ | Mağaza |
| `KOMPASOS_PROVISION_STORE_ADDRESS` | — | Ünvan |
| `KOMPASOS_PROVISION_CEO_FULLNAME` | ✅ | «Ad Soyad» — ilk boşluqdan bölünür |
| `KOMPASOS_PROVISION_CEO_USERNAME` | ✅ | `^[a-z0-9][a-z0-9._-]{2,31}$` |
| `KOMPASOS_PROVISION_CEO_PASSWORD` | ✅ | ≥8 simvol |
| `KOMPASOS_PROVISION_CEO_EMAIL` | — | Bildiriş üçün |
| `KOMPASOS_PROVISION_LICENSE_KEY` | — | Boş → yeni açar yaradılır |
| `KOMPASOS_PROVISION_ROOT_PIN` | — | 4 rəqəm; verilirsə Root da yaradılır |
| `KOMPASOS_PROVISION_ROOT_FULLNAME` | Root varsa ✅ | |
| `KOMPASOS_PROVISION_ROOT_PASSWORD` | — | ≥8. **Verilməsə Root Login-ə girə bilmir** |

Nəticə `%ProgramData%\KompasOS\provision-tenant.result` faylına yazılır:
`TENANT_ID` / `STORE_ID` / `CEO_ID` / `ROOT_ID` / `LICENSE_KEY` / `STATUS=OK|FAILED`.

#### `--dump-employees` — «kim var, rolu nədir, niyə girə bilmir»

Ən faydalı diaqnostika. `employees-dump.log`-da göstərir:
`config.TenantId`, `config.HashPepper təyin edilib: true/false`, hər işçinin
username/rol/aktivlik/tenant və PIN-i olub-olmadığı.

**Giriş problemlərinin 90%-i buradan görünür:** TenantId `NULL`-dur, pepper
boşdur, yaxud işçinin rolu `?`/`SELLER` görünür (rol bağlanmayıb).

#### `--master` — Vendor Master Panel

```powershell
& "C:\Program Files\KompasOS\KompasOS.UI.exe" --master
```
Menyuda bənd YOXDUR — qəsdən: müştəri PC-sində belə bir panelin varlığı belə
görünməməlidir. İki addımlı icazə: `%ProgramData%\KompasOS\vendor-client.pfx`
sertifikatı kimliyi **iddia edir**, vendor bazası isə onu **təsdiqləyir**.
Sertifikat yoxdursa jurnalda `MASTER_PANEL_NOT_OPENED` + səbəb yazılır.

---

### B.4 Build və paketləmə (developer)

```powershell
# 1) Testlər
dotnet test KompasOS.sln -c Debug

# 2) Publish (self-contained, single-file)
dotnet publish src\KompasOS.UI -c Release -r win-x64 --self-contained -o dist\KompasOS

# 3) İmzala (sertifikat varsa) — installer-dən ƏVVƏL
.\installer\sign-artifacts.ps1 -Path dist\KompasOS

# 4) Quraşdırıcını qur
& "C:\Program Files\Inno Setup 7\ISCC.exe" installer\KompasOS.iss
# → dist\KompasOS-Setup-1.0.0.exe
```

---

### B.5 Developer mühit dəyişənləri — PRODUCTION-DA İŞLƏTMƏYİN

| Dəyişən | Nə edir | Risk |
|---|---|---|
| `KOMPASOS_DEV_MASTER_KEY` | Config açarını reyestrdəki MachineGuid əvəzinə env-dən götürür | Bütün maşınlarda eyni açar → oğurlanmış config hər yerdə açılır |
| `KOMPASOS_DEV_PEPPER_OK=1` | Boş pepper ilə işə salmağa icazə verir | 4 rəqəmli PIN-lərin offline brute-force-u saniyələr çəkir |

Hər ikisi **aşkar seçimdir**, sükutlu fallback deyil — qoyulmasa proqram
fail-closed dayanır.

---

### B.6 Tez-tez rast gəlinən problemlər

| Simptom | Səbəb | Həll |
|---|---|---|
| Jurnal: `KOMPASOS_HASH_PEPPER boşdur` | Pepper yaradılmayıb | `--onboard-config` işlədin |
| Jurnal: `STARTUP_NO_TENANT` | Config-də TenantId yoxdur | `KOMPASOS_ONBOARD_TENANT_ID` ilə `--onboard-config` |
| `42P01` / `SchemaMissing` | Miqrasiyalar tətbiq olunmayıb | §B.2 sıra ilə |
| Login açılır, düzgün parol qəbul olunmur | TenantId yoxdur, ya config-in tenant-i işçinin tenant-i ilə uyğun deyil | `--dump-employees` ikisini də göstərir |
| Root yaradıldı, amma girə bilmir | Parol təyin olunmayıb (PIN Login üçün deyil) | `--seed-root` parolla, ya `--seed-password` |
| `--dump-employees`-də rol `?`/`SELLER` | `position_id` bağlanmayıb | `--seed-root`-u eyni username ilə təkrar işlədin |
| Master panel açılmır | `vendor-client.pfx` yoxdur, ya aktor Master deyil | Jurnalda `MASTER_PANEL_NOT_OPENED` səbəbi |

---

### B.7 Fayl yerləri — cəld arayış

```
C:\Program Files\KompasOS\KompasOS.UI.exe        proqram
%ProgramData%\KompasOS\kompasos.config            şifrəli konfiqurasiya
%ProgramData%\KompasOS\kompasos.config.key        DPAPI açarı (config ilə birlikdə silinir)
%ProgramData%\KompasOS\offline.db                 lokal SQLite bufer
%ProgramData%\KompasOS\vendor-client.pfx          vendor sertifikatı (yalnız vendor PC)
%ProgramData%\KompasOS\schema-snapshot.json       --dump-schema nəticəsi
%ProgramData%\KompasOS\logs\kompasos-<tarix>.log  əsas jurnal
%ProgramData%\KompasOS\logs\startup-crash.log     açılış çökməsi
%USERPROFILE%\Documents\KompasOS\tenants.registry.txt   vendor tenant reyestri
```
