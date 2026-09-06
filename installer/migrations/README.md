# Miqrasiyalar

DDL faylları. Hər biri Supabase Dashboard → **SQL Editor**-dan icra olunur.

> **Bu fayllar artıq quraşdırıcıya daxildir.** Setup.exe ilə quraşdırandan sonra
> `C:\Program Files\KompasOS\migrations\` qovluğunda olurlar (Start menyusunda
> «Miqrasiyalar (SQL)» qısayolu). Əvvəl yalnız git repo-da idilər və Setup.exe
> alan müştəri bazanı ümumiyyətlə qura bilmirdi.

---

## İCRADAN SONRA — «işlədimi?» yoxlaması

Miqrasiya icra edilib «uğurlu» yazsa belə, tranzaksiya geri qayıda bilər
(məs. `000` buraxılıbsa `003` fail-closed dayanır və heç bir cədvəl yaranmır —
aşağıdakı izaha bax). Ona görə **hər dəfə** bu sorğunu qaçırın:

```sql
-- Gözlənilən: 6 sətir, hamısında mövcud = true
SELECT t.name,
       to_regclass('kompasos.' || t.name) IS NOT NULL AS mövcud
FROM (VALUES ('db_endpoints'), ('read_only_flags'), ('offline_buffer'),
             ('payment_reminders_log'), ('public_holidays'),
             ('attendance_events')) AS t(name)
ORDER BY 1;

-- RLS köməkçiləri (000) — gözlənilən: 2 sətir
SELECT p.proname
FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
WHERE p.proname IN ('current_tenant_id', 'current_is_master')
ORDER BY 1;
```

`mövcud = false` görsəniz həmin miqrasiya **tətbiq olunmayıb** — proqramda
uyğun ekran `NotSupportedException` ilə «cədvəl canlı sxemdə mövcud deyil»
deyəcək. Sıranı əvvəldən təkrarlayın: `000` → `001` → `002` → `003`.

Tətbiqin özündən də yoxlaya bilərsiniz:

```powershell
"C:\Program Files\KompasOS\KompasOS.UI.exe" --dump-schema
# → C:\ProgramData\KompasOS\schema-snapshot.json  (`tables` massivinə baxın)
```

---

| Fayl | Nə gətirir | Canlı bazada |
|---|---|---|
| `000-rls-helpers.sql` | `current_tenant_id()` + `current_is_master()` — **bütün RLS-in təməli** | ⏳ **gözləyir** |
| `001-late-arrival-fine.sql` | Gecikmə cəriməsi sütunları | ✅ tətbiq olunub |
| `002-announcement-date-range.sql` | Elan tarix aralığı | ✅ tətbiq olunub |
| `003-db-switch-and-reminders.sql` | 5 cədvəl: `db_endpoints`, `read_only_flags`, `offline_buffer`, `payment_reminders_log`, `public_holidays` | ⏳ **gözləyir** (000-dən SONRA) |
| `004-attendance-events.sql` | `attendance_events` — **kiosk davamiyyət hadisələrinin hədəf cədvəli** | ⏳ **gözləyir** (000-dən SONRA) |

> **004 niyə ən vacibidir.** Bu cədvəl olmadan kiosk hadisələri (giriş / fasilə /
> çıxış) bazaya **ümumiyyətlə düşmür** — `PostgresAttendanceEventLogger`
> `to_regclass` probu ilə hədəfi tapmayıb hadisəni lokal offline buferdə saxlayır,
> drenaj isə hər turda eyni səbəblə uğursuz olur. Nəticə: işçilər hər gün işləyir,
> ayın sonunda davamiyyət hesabatı **boş** çıxır. Cədvəl nə canlı sxemdə, nə də
> 000–003-də var idi; onu yaradan heç nə yox idi.

## ⚠️ 000 niyə sonradan yarandı

`current_tenant_id()` / `current_is_master()` DDL-i `docs/DATABASE_RLS_SETUP.md`
sənədinin İÇİNDƏ, nəsr arasında kod bloku kimi yazılmışdı — icra oluna bilən
miqrasiya faylı kimi YOX. Ona görə bu qovluqda 001, 002, 003 vardı, təməl addım
isə yox idi.

Nəticə: `003` tətbiq ediləndə onun fail-closed ön şərti işə düşdü və **bütün
transaksiya geri qayıtdı** — beş cədvəlin heç biri yaranmadı. Bu, faylın
qəsdən belə yazılmasıdır: RLS-siz yaradılan tenant cədvəli bütün kirayəçilərə
açıq qalardı.

---

## 003 — tətbiqdən SONRAKI addımlar

Cədvəli yaratmaq işin YARISIDIR. Qalan üç addım buraxılsa, test **yaşıl qalır**
və artıq mövcud cədvəl əbədi «yoxdur» kimi sənədlənmiş qalır — növbəti oxucu
kodun fail-closed dayandığına inanar.

```powershell
# 0) ƏVVƏLCƏ RLS köməkçiləri — 000-rls-helpers.sql
#    Gözlənilən çıxış: "RLS köməkçiləri TAMAMLANDI".
#    Bu addım buraxılsa 003 fail-closed dayanır (yuxarıdakı izaha bax).

# 1) Sonra 003-db-switch-and-reminders.sql — Supabase SQL Editor
#    Faylı olduğu kimi yapışdır (BEGIN…COMMIT daxildir).
#    Gözlənilən çıxış: "Y-49 miqrasiyası TAMAMLANDI" + 5 cədvəl siyahısı.

# 2) Sxem snapshot-unu yenilə
.\KompasOS.exe --dump-schema
#    Nəticə: C:\ProgramData\KompasOS\schema-snapshot.json
#    Diaqnostika: C:\ProgramData\KompasOS\dump-schema.log

# 3) Test müqaviləsini yenilə (live-schema-tables.txt)
pwsh installer\refresh-schema-contract.ps1
#    Skript həm faylı yazır, HƏM DƏ 4-cü addımda nəyin siliniləcəyini sadalayır.

# 4) Skriptin sadaladığı sətirləri sil:
#    tests\KompasOS.Infrastructure.Tests\LiveSchemaTableContractTests.cs
#      → DocumentedMissingTables

dotnet test tests\KompasOS.Infrastructure.Tests
```

### Nə üçün 4-cü addım məcburidir

`DocumentedMissingTables` — «bu ad canlı sxemdə yoxdur və kod bunu bilir»
siyahısıdır. Cədvəl yaradıldıqdan sonra sətir orada qalsa:

- `Documented_Exceptions_Are_Really_Absent_From_The_Live_Schema` testi **qırmızı olur**
  (bu, qəsdən belədir — unudulmanı tutur);
- sətir silinməsə siyahı zamanla «hər şeyə icazə verən» filtrə çevrilir.

### 003-ün tətbiqi nəyi dəyişir

| Cədvəl | Nə açılır |
|---|---|
| `db_endpoints`, `read_only_flags`, `offline_buffer` | DB keçidi (Cloud ↔ Özəl Server) və read-only rejim artıq `NotSupportedException` atmır. Axın **operator tərəfindən başladılır**, avtomatik deyil. |
| `payment_reminders_log` | Davranış dəyişmir: `PaymentRemindersUseCase.RunAsync`-in hazırda **çağıranı yoxdur** (planlayıcı yazılmayıb). Cədvəl gələcək planlayıcı üçün idempotentlik bazasıdır. |
| `public_holidays` | Boş yaradılır → gün sayımı dəyişmir. Doldurulandan sonra illik məzuniyyət `WORKING_DAYS` rejimi bayram gününü balansdan çıxarmır. Doldurma **«Bayram Təqvimi» ekranından** (`can_manage_leave_balances`) və ya 003-ün sonundakı SQL şablonu ilə edilir. |

`PostgresOfflineBufferWorker` (hər 2 dəqiqə) `offline_buffer`-i boşaltmağa
başlayacaq. C# tətbiqi həmin cədvələ **yazmır** (lokal SQLite buferi ayrıdır),
ona görə worker 0 sətir tapacaq — bu, gözlənilən haldır.

### Geri qaytarma

`003-…sql` faylının sonundakı ROLLBACK bloku. **Silməzdən əvvəl** məzmunu
yoxlayın: `offline_buffer`-də sinxronlaşmamış sətir varsa, cədvəli silmək
həmin yazıları itirir.
