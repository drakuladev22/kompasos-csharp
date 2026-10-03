# Ehtiyat nüsxənin Google Drive-a ikinci nüsxəsi — dizayn

**Tarix:** 2026-10-03 · **Status:** sahib dizaynı söhbətdə təsdiqləyib; bu sənəd yazılı təsdiq gözləyir.

## 1. Məqsəd

Ehtiyat nüsxə (`.kbak`) bu gün YALNIZ bir qovluqdadır (lokal disk və ya server). Kompüter/server
sıradan çıxsa, oğurlansa və ya disk silinsə nüsxə də onunla gedir — yəni nüsxə ən lazım olduğu
anda yoxdur. İkinci nüsxə **fiziki olaraq başqa yerdə** — şirkətin Google Drive-ında — olmalıdır.

**Uğur meyarı:** «Drive-a da yüklə» açıqdırsa, hər uğurlu nüsxə 26 saat ərzində Drive-da da olur;
olmursa, buna səlahiyyəti olan adam səbəbi ilə birlikdə bunu görür. Fəlakət halında fayl
drive.google.com-dan endirilib mövcud «Nüsxədən bərpa» ekranına verilir və bərpa olunur.

## 2. Sahibin qərarları (2026-10-03)

| Sual | Qərar |
|---|---|
| Hansı Google hesabı | Şirkətin artıq qoşulu Drive-ı (sübut şəkillərinin hesabı) — yeni quraşdırma yoxdur |
| Drive-dakı köhnə nüsxələr | Lokal ilə EYNİ saxlama: lokal nüsxənin müddəti bitəndə Drive-dakı da silinir |
| Necə açılır | «Ehtiyat Nüsxə» ekranında açar; Drive qoşulu deyilsə açar deaktiv + səbəb |
| Yanaşma | Növbə (outbox): lokal nüsxə əvvəlki kimi yazılır, Drive-a yükləmə ayrıca addımdır |

## 3. Əhatə

**Daxildir:** açar; avtomatik yükləmə (gecə turu + «İndi Nüsxə Yarat»); hissə-hissə yükləmə +
MD5 yoxlaması; lokal ilə eyni saxlama; ekranda hər nüsxənin Drive vəziyyəti; gecikmə bildirişi;
miqrasiya `028`.

**Daxil DEYİL (YAGNI):** proqramın içindən Drive-dan bərpa (brauzerdən endirmək kifayətdir);
ayrıca Google hesabı; Drive-a yalnız yükləmə rejimi (lokal olmadan); köhnə nüsxələrin toplu
yüklənməsi (açar açılanda yalnız ƏN SON nüsxə növbəyə düşür).

## 4. Komponentlər

Qat sırası dəyişmir: Core ← Infrastructure ← UI.

| Komponent | Qat | Məsuliyyət |
|---|---|---|
| `BackupDriveCopy.cs` (`BackupDriveAvailability`, `BackupDriveCopyState`, `BackupDriveStatus`, `BackupDriveRecordState`, `BackupDrivePolicy`) | Core (domen) | Vəziyyət tipləri; saf qaydalar: «gözləyir» hesablaması, gecikmə (`BackupSchedule.StaleAfter` = 26 saat — mövcud tərif), ekran mətni |
| `IBackupDriveCopy` | Core port | Status, sətir vəziyyətləri, açar, yükləmə turu — use-case Infrastructure-a birbaşa bağlanmasın deyə |
| `BackupAccessUseCase` | Core (use-case) | Səlahiyyət (`can_manage_backups`) → açar → audit `backup.drive_copy.enabled/disabled`; «indi yüklə» |
| `IDriveApi.UploadFileResumableAsync` | Core port + Infrastructure | Hissə-hissə yükləmə, Drive-ın `md5Checksum`-unu qaytarır |
| `BackupDriveCopyStore` | Infrastructure | Yalnız SQL; `028` yoxdursa (`42703`) «miqrasiya yoxdur» qaytarır, istisna atmır |
| `BackupDriveClientFactory` | Infrastructure | Şirkətin (aktiv və ya qeyddəki) bağlantısı üçün qısaömürlü `DriveApiClient` |
| `BackupDriveCopyService` | Infrastructure | `IBackupDriveCopy`: götür → yüklə → MD5 yoxla → qeyd et; saxlamada Drive faylını sil |
| `TenantBackupService` | Infrastructure | Mövcud SQL-ə TOXUNULMUR; saxlamada Drive-dakını ƏVVƏL silir |
| `BackupSchedulerWorker` | Infrastructure | Hər turda şirkət üzrə yükləmə turu + gecikmə bildirişi |
| `BackupAccessView(Model)` | UI | Açar, hesab e-poçtu, sətirdə Drive vəziyyəti |
| `028-backup-drive-copy.sql` | DB | Yeni sütunlar |

**Niyə ayrıca `BackupDriveClientFactory`, mövcud `DriveProviderFactory` deyil:** sonuncu
QURAŞDIRMANIN tək şirkətinə bağlıdır (config-dəki tenant), gecə işçisi isə bazadakı BÜTÜN
şirkətləri gəzir. Yeni fabrik hər şirkət üçün o şirkətin bağlantısından qısaömürlü
`DriveApiClient` qurur və işdən sonra atır. Sübut-şəkli keşinə, qovluq həlledicisinə ehtiyac yoxdur.

## 5. Məlumat modeli — miqrasiya `028-backup-drive-copy.sql`

```
backup_settings
  drive_copy_enabled      boolean NOT NULL DEFAULT false
  drive_copy_since        timestamptz NULL   -- açar açılanda: o andakı ən son nüsxənin vaxtı (yoxdursa now())

backup_records
  drive_file_id           text NULL          -- dolu = Drive-da var
  drive_connection_id     uuid NULL          -- yükləndiyi bağlantı; hesab dəyişsə silmə köhnə bağlantı ilə
  drive_uploaded_at       timestamptz NULL
  drive_last_error        text NULL
  drive_attempts          integer NOT NULL DEFAULT 0
  drive_claimed_at        timestamptz NULL
  drive_claimed_by        text NULL          -- kompüter adı, diaqnostika üçün
```

**«Gözləyir» YAZILMIR, HESABLANIR** (plan mərhələsində düzəliş, 2026-10-03): nüsxə Drive-a
gözləyir ⇔ açar açıqdır ∧ `created_at ≥ drive_copy_since` ∧ `drive_file_id IS NULL`. Səbəb:
`PENDING` işarəsini qeyd yazan sorğuya əlavə etmək `TenantBackupService`-in mövcud SQL-ini
dəyişərdi — `028` tətbiq olunmayan bazada hər nüsxə `42703` ilə sınardı (lokal nüsxə də!).
Ayrıca «işarələ» addımı isə sükutla sına və nüsxəni Drive-sız qoya bilərdi. Qayda İKİ yerdədir:
götürmə SQL-i və `BackupDrivePolicy.StateFor` (ekran) — `BackupDriveCopyStoreSqlTests` ikisini tutuşdurur.

İdempotent (`ADD COLUMN IF NOT EXISTS`). RLS dəyişmir — mövcud `tenant_isolation` siyasəti yeni
sütunları da əhatə edir. `kompasos_app`-a `backup_records` üzərində `UPDATE` verilir (baza sxemi
yalnız `SELECT/INSERT/DELETE` verir). `00-base-schema.sql`-ə TOXUNULMUR — `026` kimi, `028` də
artımlı miqrasiyadır. Tətbiq olunmasa: ekranda açar deaktivdir və səbəbi yazılır, lokal nüsxə
əvvəlki kimi işləyir (mövcud SQL dəyişmir). Root-un zolağı faylın gözlədiyini onsuz da göstərir.

## 6. Axınlar

**6.1 Yeni nüsxə.** Açar açıqdırsa yeni qeyd avtomatik «gözləyir» sayılır (§5 — heç nə yazılmır).
İşçi yükləmə turunu HƏR TURDA hər şirkət üçün çağırır (yeni nüsxə olmasa da — uğursuz yükləmə
belə təkrarlanır); «İndi Nüsxə Yarat»-dan sonra ekran turu dərhal başladır, amma onu gözləmir —
nəticə sətirdə görünür.

**6.2 Götürmə (atomik).** Bir neçə kompüter eyni qovluğu görə bilər. Tək sorğu:

```sql
UPDATE kompasos.backup_records r
   SET drive_claimed_at = now(), drive_claimed_by = @machine, drive_attempts = r.drive_attempts + 1
 WHERE r.id = (SELECT c.id FROM kompasos.backup_records c
                 JOIN kompasos.backup_settings s ON s.tenant_id = c.tenant_id
                WHERE c.tenant_id = @t AND s.drive_copy_enabled AND c.created_at >= s.drive_copy_since
                  AND c.drive_file_id IS NULL AND c.storage_ref NOT LIKE 'pending://%'
                  AND NOT (c.id = ANY(@skip))
                  AND (c.drive_claimed_at IS NULL OR c.drive_claimed_at < now() - @lease)
                ORDER BY c.created_at DESC LIMIT 1
                FOR UPDATE OF c SKIP LOCKED)
RETURNING r.id, r.storage_ref;
```

`@skip` — bu turda artıq cəhd olunmuş qeydlər: uğursuz nüsxə buraxılandan sonra eyni turda
yenidən götürülməsin (növbəti turda götürülür).

Götürmə müddəti (`@lease`) 30 dəqiqədir: ölmüş prosesin götürdüyü nüsxə bundan sonra başqasına
keçir. Turda şirkət başına ən çox **3** nüsxə (ən yenidən başlayaraq) — bir tur kompüteri
saatlarla tutmur, ən vacib (ən son) nüsxə isə həmişə birinci gedir. Bu rəqəm də §9-dakı sabitlərə
aiddir.

**6.3 Yükləmə.**
1. Lokal fayl yoxdursa / oxunmursa → xəta qeyd olunur, götürmə buraxılır (bu kompüter qovluğu
   görməyə bilər, başqası görə bilər — gecə nüsxəsindəki qayda ilə eyni).
2. Şirkətin aktiv Drive bağlantısı (`IDriveConnectionRepository.RequireActiveAsync`) + OAuth
   klienti + refresh token → `DriveApiClient`. Bağlantı yoxdursa / ləğv olunubsa → xəta mətni.
3. Qovluq: bağlantının kök qovluğunda `Ehtiyat nüsxələr` (`EnsureFolderAsync`).
4. Resumable sessiya (`uploadType=resumable`), fayl **2 MiB**-lıq hissələrlə AXINDAN oxunur —
   bütün fayl yaddaşa yüklənmir. Hissə uğursuz olsa, sessiyadan qəbul olunmuş bayt soruşulur
   və oradan davam edilir; sessiya itibsə (404/410) yükləmə yenidən başlayır.
5. **Yoxlama:** Drive-ın `md5Checksum`-u yükləmə zamanı hesablanan lokal MD5 ilə müqayisə olunur.
   Uyğun gəlmirsə Drive faylı silinir, xəta yazılır, nüsxə «gözləyir» qalır.
6. Uğur: `drive_file_id`, `drive_connection_id`, `drive_uploaded_at` yazılır;
   `drive_last_error` və götürmə təmizlənir.

**DB bağlantısı yükləmə zamanı TUTULMUR:** götürmə və qeyd ayrı qısa sorğulardır — pooler-in 15
bağlantısından biri dəqiqələrlə məşğul qalmamalıdır (CLAUDE.md §7).

**6.4 Açar açılanda** `drive_copy_since` = o andakı ən son nüsxənin vaxtı — yəni ən son nüsxə
də «gözləyir» olur və Drive-da elə ilk gündən nüsxə olur (nüsxə yoxdursa `now()`). Artıq açıq
olan açarı yenidən «aç»maq `since`-i dəyişmir. **Bağlananda** heç nə «gözləmir» (qayda açara
baxır); artıq yüklənmişlər Drive-da qalır və saxlama qaydası ilə silinir.

**6.5 Saxlama.** `PruneExpiredAsync` hər vaxtı keçmiş nüsxə üçün:
- `drive_file_id` varsa ƏVVƏL Drive faylı silinir — **qeyddəki `drive_connection_id` ilə**:
  mirror həmin bağlantı üçün klient qurur (`IDriveConnectionRepository.GetAsync` +
  `GetRefreshTokenAsync`). Hesab dəyişibsə bu, köhnə, ARXİVLƏNMİŞ bağlantıdır — onun tokeni
  razılıq geri alınmayıbsa hələ işləyir.
- Müvəqqəti xəta (şəbəkə, 5xx, 429) → bu nüsxə bu turda SİLİNMİR (lokal fayl və qeyd qalır),
  növbəti turda təkrar. Belə olmasa Drive-da yetim fayl qalar və kvota sızar.
- Qalıcı hal (bağlantı ləğv olunub, fayl artıq yoxdur — 404) → jurnala yazılır, lokal silmə
  davam edir.

## 7. Xətalar və bildirişlər

- Lokal nüsxə Drive-dan HEÇ VAXT asılı deyil: Drive xətası nüsxəni «uğursuz» etmir.
- Drive-da TƏZƏ nüsxə yoxdursa — ən köhnə «gözləyən» nüsxə `BackupSchedule.StaleAfter`
  (26 saat) qədər gözləyir VƏ ondan yeni yüklənmiş nüsxə yoxdur — `can_manage_backups`
  sahiblərinə gündə BİR bildiriş (`onceSince` = günün başlanğıcı, mövcud naxış):
  «Ehtiyat nüsxə Drive-a yüklənmir — səbəb: …». Köhnə bir nüsxə ilişib qalıb, amma ondan
  yeniləri Drive-dadırsa, bu, bildiriş DEYİL — Drive-da təzə nüsxə var (eyni məntiq: lokal
  `IsStale` sonuncu uğura baxır).
- İstifadəçi mətnləri: bağlantı yoxdur; razılıq geri alınıb (yenidən qoşulun); kvota dolub
  (`DriveQuotaExceededException`); fayl bu kompüterdən oxunmur; yoxlama uyğun gəlmədi.

## 8. Təhlükəsizlik

- `.kbak` onsuz da AES-256-GCM ilə şifrəlidir; açar bərpa şifrəsindədir (Argon2id). Google
  məzmunu görmür. Fayl paylaşılmır (`GrantReaderAsync` çağırılmır).
- Refresh token deşifrəsi mövcud repozitoriya metodu ilə — təhlükəsizlik jurnalına düşür.
- Sorğular `tenant_id` süzgəcli + RLS; jurnala token, DSN, fayl məzmunu yazılmır.
- Açar dəyişikliyi auditdədir; audit istisnası udulmur (CLAUDE.md §5 — atomiklik fərz edilmir).

## 9. Yeni sabitlər — SAHİBİN TƏSDİQİ LAZIMDIR

CLAUDE.md §5: yeni sabit ya Root parametridir, ya fallback-dır, ya da bağlı «Root parametri
DEYİL» siyahısına yalnız sahibin razılığı ilə düşür. Təklif — siyahıya əlavə:

| Sabit | Yer | Niyə Root parametri deyil |
|---|---|---|
| Hissə ölçüsü 2 MiB | `DriveApiClient` | Google tələbi (256 KiB-ın misli); hər hissə sorğusu defolt 60 s taymautun içində qalsın (512 kbit/s-də ~33 s). Plan mərhələsində 8 → 2 MiB: 8 MiB yavaş mağaza kanalında taymauta düşərdi |
| Götürmə müddəti 30 dəq | `BackupDrivePolicy` | Ölmüş prosesin işini azad etmə tərifidir; Root azaltsa iki kompüter eyni faylı yükləyərdi |
| Turda şirkət başına 3 nüsxə | `BackupDrivePolicy` | Gecə işçisinin bir turunun sərhədi (kompüter saatlarla tutulmasın); gecikmə növbəti turda düzəlir, biznes mənası yoxdur |

HTTP taymautu və təkrar cəhd sayı mövcud `DriveApiOptions`-dan (artıq `system_limits`-dən) gəlir.

## 10. Testlər

- **Core:** `BackupDrivePolicy` (müddət, gecikmə, mətn); `SetDriveCopyAsync` (səlahiyyət, audit,
  ən son nüsxənin növbəyə düşməsi, bağlıykən yeni qeyd `NULL`).
- **Infrastructure:** resumable yükləmə saxta `HttpMessageHandler` ilə — hissə sərhədləri
  (`Content-Range`), 308 davamı, kəsilmədən sonra bərpa, MD5 uyğunsuzluğunda silmə; götürmə SQL-in
  forması; saxlamada sıra (Drive → lokal) və müvəqqəti xətada nüsxənin qalması; işçinin mirror-u
  çağırması.
- **Miqrasiya:** `BaseSchemaMigrationContractTests` + `SqlMigrationRunnerTests` sırası (`028`).
- **UI:** açarın deaktiv halları (Drive yoxdur / miqrasiya yoxdur / icazə yoxdur), sətir mətni.
- **Canlı:** atılacaq lokal Postgres-də (bax yaddaş) `028` + götürmə SQL-i real bazada.
  **Real Drive-a yükləmə mənim tərəfimdən sınanmır** (canlı bazadakı Drive tokeninə toxunulmur) —
  sahib quraşdırmadan sonra yoxlayır: açar → «İndi Nüsxə Yarat» → Drive-da fayl.

## 11. Operator işi

1. Paket quraşdırılır → Root zolağı `028`-i göstərir → Root panelində «Miqrasiyaları tətbiq et».
2. «Ehtiyat Nüsxə» ekranında «Drive-a da yüklə» açılır.
