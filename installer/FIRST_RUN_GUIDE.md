# KompasOS — First-Run Wizard Guide

Bu sənəd təzə install və ya `reset-user-data.sql` icra edildikdən sonra
proqramı ilk dəfə açanda görəcəyiniz **First-Run Setup Wizard**-ı addım-
addım izah edir.

---

## 0. Wizard nə zaman açılır?

App başladıqda `PostgresStartupRouteResolver` (bax `App.xaml.cs:185`) Supabase-ə
sorğu atır və 3 vəziyyətdən birinə düşür:

| DB vəziyyəti | Nəticə |
|---|---|
| Sxem yoxdur | `SchemaMissing` — quraşdırma tələb olunur |
| Sxem var, **`employees` cədvəli boşdur** | **`SetupWizard` — bu guide açılır** |
| Sxem var, ən azı 1 işçi var | `Login` — login ekranı açılır |

Reset script-i icra etsəniz `employees` boşalır → app avtomatik wizard-a düşür.

---

## 1. Ön hazırlıq (bir dəfəlik)

### 1.1 Supabase config məlumatları

Wizard Supabase-ə yazır, ona görə **connection string** artıq kompasos.config-də
olmalıdır. Config fayl `%ProgramData%\KompasOS\kompasos.config` (Argon2/Fernet
ilə şifrələnib, machine-key-ə bağlı).

**Əgər config yoxdursa və ya sıfırdan başlayırsınızsa**, terminaldan:

```powershell
$env:KOMPASOS_ONBOARD_SUPABASE_URL     = "https://xxxx.supabase.co"
$env:KOMPASOS_ONBOARD_SUPABASE_KEY     = "eyJhbGciOi..."   # service_role key
$env:KOMPASOS_ONBOARD_DB_HOST          = "db.xxxx.supabase.co"
$env:KOMPASOS_ONBOARD_DB_PORT          = "5432"
$env:KOMPASOS_ONBOARD_DB_NAME          = "postgres"
$env:KOMPASOS_ONBOARD_DB_USER          = "postgres"
$env:KOMPASOS_ONBOARD_DB_PASSWORD      = "..."

& "C:\Program Files\KompasOS\KompasOS.UI.exe" --onboard-config
```

`--onboard-config` bayrağı env-dən oxuyub konfiqurasiyanı şifrəli yazır və app-i
bağlayır. Sonra env dəyişənlərini silin:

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
| **Password** | ✅ | Argon2id ilə hash-lənir. Ən azı 12 simvol, hər PIN qaydası tətbiq olunur (bax `PinPolicy.cs`). |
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
1. `kompasos.tenants` — yeni tenant sətri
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
   SELECT id, name FROM kompasos.tenants;
   ```
   Sizin yeni tenant-ın `id` sütunundakı UUID-ni kopyalayın.

2. **`--seed-root` ilə Root yarat:**
   ```powershell
   $env:KOMPASOS_SEED_ROOT_PIN       = "9876"          # 4 rəqəm, weak PIN qadağandır
   $env:KOMPASOS_SEED_ROOT_FULLNAME  = "Developer Root"
   $env:KOMPASOS_SEED_ROOT_TENANT_ID = "<tenant-uuid>" # Adım 1-dəki UUID

   & "C:\Program Files\KompasOS\KompasOS.UI.exe" --seed-root
   Remove-Item Env:KOMPASOS_SEED_*
   ```

3. **Login ekranında:**
   - Username sahəsi boşdur (Root PIN-lə tanınır, username ilə yox)
   - **PIN 9876** daxil edin → Root Control Center açılır

### Weak PIN qadağan siyahısı

`PinPolicy.cs`-də qadağandır: `0000, 1111, 2222, ..., 9999, 1234, 4321, 1212,
0110`. Sıralı və təkrarlı PIN-lər rədd olunur.

### Root PIN-i itirsəniz

Config faylı silinməzsə: `Recovery` route-una girə bilərsiniz (Login ekranında
"Bərpa" düyməsi) — amma bu recovery başqa admin tələb edir. Real recovery
üçün: Supabase-də birbaşa `UPDATE kompasos.employees SET pin_hash = NULL,
must_reset_pin = true WHERE role = 'root';` sonra `--seed-root` təkrar.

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
1. `kompasos.tenants` — yeni tenant (şirkət)
2. `kompasos.stores` — mağaza(lar)
3. `kompasos.employees` — CEO (username + password)
4. `kompasos.employees` — Root (PIN) — opsional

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
    -RootFullName "ACME Root Operator"
```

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
    Root PIN: 9876  (Login-də username boş, birbaşa PIN)
```

Və `%USERPROFILE%\Documents\KompasOS\tenants.registry.txt` faylına
tenant qeydiyyatı əlavə olunur (audit üçün).

> ⚠ Registry faylı **git-ə commit olunmamalıdır** — `.gitignore`-a əlavə
> edilib. Password açıq şəkildə saxlanmır; itirsəniz `--seed-password`
> ilə yenidən təyin edin.

### İkiüzlü login — hansı hesabla girmək?

Script bir tenant üçün həm CEO həm də Root yaradır. Login ekranında:

| Hesab | Sahə | Giriş yolu |
|---|---|---|
| **CEO** | Username: `acme.ceo` + Password | Standart admin panelinə |
| **Root** | Username boş, **PIN: 9876** | Root Control Center-ə |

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

# 2. Lokal config-i sil (istəyə bağlı — Supabase URL/key də sıfırlansın)
Remove-Item "$env:ProgramData\KompasOS\kompasos.config" -Force

# 3. Log-ları təmizlə (opsional)
Remove-Item "$env:ProgramData\KompasOS\logs\*" -Force

# 4. App-i aç → onboarding-dən başlayacaq
& "C:\Program Files\KompasOS\KompasOS.UI.exe"
```
