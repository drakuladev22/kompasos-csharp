# REAL-SCENARIO-QA — tapıntılar

Mənbə: `test.md` (real biznes-günü ssenarisi ilə tam test).
Hədəf şirkət: **QA Test Sebekesi** `0acfb881-e084-41f0-80cc-e7fc90950142` — müştəri bazası DEYİL.
Qaçış: 2026-09-22. Qapılar: build 0 warning, **3924 test yaşıl, 0 skip**.

Mühit: 4 filial, 36 işçi, hər filialda menecer + kamera nəzarətçisi + 3 satıcı,
mərkəzi HR/Admin/CEO/Root. Üz qeydiyyatı 36/36 (sintetik vektor, real şifrələmə yolu).

Ssenari — düzəlişlərdən ƏVVƏL (`qa-evidence/workday-final.txt`): 342 addım, 241 keçdi, **2 TAPINTI**.
Ssenari — düzəlişlərdən SONRA (`qa-evidence/workday-final.txt`): **342 addım, 242 keçdi, 1 TAPINTI**,
24 atlandı, 75 icazəsiz (rol sərhədi — tapıntı deyil).

Qalan tək TAPINTI — satıcının dəstəyə yazması — **kod tərəfdə bağlanıb**; miqrasiya 024
tətbiq olunan kimi yox olacaq (icazə runtime-da `position_permissions`-dan oxunur).
Düymə auditi (`qa-evidence/`): **345 düymə basıldı, 0 istisna, ölü düymə YOXDUR**.

---

## ✅ DÜZƏLDİLDİ — TAPINTI 1: filiallararası sızma

**Ciddiyyət:** yüksək (filial izolyasiyasının pozulması).
**Status:** **BAĞLANDI** — canlı bazada təsdiqləndi: **8 sətir → 0 sətir**
(`qa-evidence/workday-final.txt`: «port bağlıdır — nəticə Ok, 0 sətir»).
**Ölçüldü:** `qa-evidence/workday-final.txt` → «Yad işçinin şəxsi siyahısı BAĞLIDIR» →
`SIZMA: yad işçinin şəxsi siyahısından 8 sətir oxundu`.

### Kök səbəb

`TaskWorkflowUseCase.ListMyOpenTasksAsync` aktor hədəfdən fərqlidirsə
`can_view_employee_reports` tələb edir:

```csharp
if (actorId != employeeId)
{
    var granted = await _permissions.HasPermissionAsync(tenantScope, actorId, StoreBoardKey, ct);
    if (!granted) return PermissionDenied;
}
var tasks = await _repo.ListOpenForAssigneeAsync(tenantScope, employeeId, ct);
```

İki problem:

1. Yoxlama **TENANT** səviyyəsindədir, **FİLİAL** səviyyəsində deyil.
2. `can_view_employee_reports` defolt olaraq **`StoreManager`-dədir**
   (`PermissionCatalog.cs:90`).

Nəticə: hər hansı filialın meneceri bayrağı daşıyır → qapı açılır → sorğu isə
filiala görə süzülmür (`ListOpenForAssigneeAsync`-də yalnız `tenantScope` var).
Yəni **A filialının meneceri B filialının satıcısının şəxsi işlərini görür**.

Qonşu metod `ListForStoreScopeAsync` bunu DÜZGÜN edir — `actorStoreScope` ilə
filial süzgəci tətbiq olunur. Yəni naxış layihədə var, sadəcə bu metoda
tətbiq olunmayıb.

### Tətbiq edilən düzəliş

İmza `TenantScope` → **`StoreScope`** oldu (qonşu `ListForStoreScopeAsync` ilə eyni).
Aktor hədəfdən fərqlidirsə oxu artıq **filial portundan** gedir:

- **ÖZ siyahısı** — bayraqsız və filial süzgəcsiz (köçürülmüş işçi öz işini itirməsin).
- **YAD siyahı** — `can_view_employee_reports` + oxu `ListForStoreScopeAsync`-dən,
  sonra `assignee_id` üzrə süzgəc. Yəni sərhəd SORĞUDA-dır, yaddaşda deyil: yad sətirlər
  ümumiyyətlə bazadan ÇIXMIR.

Testlər: `MyTasks_Foreign_Employee_Is_Limited_To_Actor_Stores` (scope porta olduğu kimi
ötürülür, genişlənmir), `MyTasks_Own_List_Is_Not_Store_Filtered`,
`MyTasks_Foreign_Employee_Without_Flag_Is_Denied`, `..._With_Flag_Is_Allowed`.

> **Qeyd:** bu qapının BİRİNCİ yarısı (aktor yoxlaması) əvvəlki sessiyada əlavə
> olunmuşdu, lakin yarımçıq idi — kod kompilyasiya OLUNMURDU (aşağı bax,
> DÜZƏLDİLDİ-2). Yəni sızma indiyə qədər heç vaxt ölçülməmişdi.

---

## ✅ DÜZƏLDİLDİ (miqrasiya gözləyir) — TAPINTI 2: satıcı dəstəyə yaza bilmirdi

**Ciddiyyət:** orta.
**Status:** kod BAĞLANDI; **DB yarısı sizin tətbiqinizi gözləyir**
(`installer/migrations/024-store-tier-can-contact-support.sql`).
**Ölçüldü:** `SupportChatUseCase.SendAsync` → `Denied`.

`can_contact_support` defolt rolları: **Root, CEO, Admin, HR_Admin**
(`PermissionCatalog.cs:40`). `StoreManager` və `Seller` YOXDUR.

Uyğunsuzluq: `SupportChannel.Technical` enum şərhi kanalı **«İşçi → hazırlayıcı»**
kimi təsvir edir, yəni işçi üçün nəzərdə tutulub. Həmçinin qonşu bayraq
`can_use_branch_chat` mağaza pilləsini QƏSDƏN daxil edir və şərhi bunu izah edir:

> «Mağaza pilləsi DƏ daxildir — funksiyanın bütün mənası filialların bir-biri ilə
> yazışmasıdır. Mağaza Müdiri/Satıcı olmadan bu flag mənasız qalardı.»

Dəstək bayrağında belə bir mülahizə yoxdur. Praktiki sual: **kiosk terminalında
işləyən satıcı nasazlığı kimə bildirsin?**

### Tətbiq edilən düzəliş — (a) yolu

`Seller` və `StoreManager` `can_contact_support` defolt rollarına əlavə edildi.
**Qayda iki yerdədir**, ona görə hər ikisi dəyişdi:

| Yer | Nə |
|---|---|
| `Core/Domain/Auth/PermissionCatalog.cs` | defolt rollara `StoreManager` + `Seller` |
| `installer/migrations/024-...sql` | `position_permissions` sətirləri (sistem şablonu + MÖVCUD şirkətlər) |

**Dəstək NÖVBƏSİNƏ baxmaq açılmadı** — o, ayrı flag-dir
(`can_view_technical_support`, hardlock 3, defolt yalnız Root). Yazmaq ilə oxumaq
fərqli səlahiyyətlərdir.

`SellerDefaults_ContainOnlyOne` testi qəsdən «dəftər»dir — satıcıya hər əlavə orada
açıq sadalanır; 2 → 3 oldu və səbəbi yazıldı.

> ⚠️ **Miqrasiya tətbiq olunana qədər davranış DƏYİŞMİR** — icazə runtime-da
> `position_permissions`-dan oxunur.
>
> **YENİ quraşdırmalarda iş tələb olunmur:** `024` Setup.exe-nin içindədir və DSN
> veriləndən sonra `SqlMigrationRunner` onu avtomatik tətbiq edir (CLAUDE.md §7).
> Yalnız MÖVCUD bazalarda (bu maşındakı dev/QA daxil) operator addımı qalır:
>
> ```powershell
> KompasOS.UI.exe --apply-migrations --migrations-dir installer\migrations
> ```

---

## ✅ DÜZƏLDİLDİ-1 — Manual cərimə canlı bazada HEÇ VAXT yazılmırdı

**Ciddiyyət:** yüksək. **Ölçüldü və düzəldildi.**

```
42804: column "source" is of type fine_source but expression is of type text
```

`SupabaseFineRepository.SaveValuesCore`-da `fines` cədvəlinin **üç** enum
sütunundan yalnız biri (`evidence_upload_status`) açıq cast alırdı; `source`
(`fine_source`) və `status` (`fine_status`) mətn kimi gedirdi. PostgreSQL mətn
parametrinin enum sütununa mənimsəmə cast-ını qəbul etmir → **hər manual cərimə
yazılışı dayanırdı**.

Şərh qaydanı düzgün izah edirdi, sadəcə üç sütundan birinə tətbiq olunmuşdu.

Vahid testlər tuta bilmirdi: in-memory adapter enum tipi tanımır. Ona görə qapı
**SQL formasında** qoyuldu:
`FineReviewHoldPortsSqlShapeTests.Cerime_INSERT_i_Butun_Enum_Sutunlarini_Acig_Cast_Ile_Yazir`.

Düzəlişdən sonra real bazada cərimə yazılışı **keçdi** (`qa-evidence/`).

---

## ✅ DÜZƏLDİLDİ-2 — Yarımçıq dəyişiklik: kod kompilyasiya olunmurdu

Əvvəlki sessiyadan `TaskWorkflowUseCase.ListMyOpenTasksAsync` yeni `actorId`
parametri almışdı, lakin **dörd çağıranın heç biri yenilənməmişdi**. İş ağacı
qurulmurdu, yəni qapının işləyib-işləmədiyi heç vaxt ölçülməmişdi.

Tamamlandı: 3 çağıran + test yeniləndi, QA zondu «sızma var» sənədləşdirməsindən
«qapı bağlıdır» yoxlamasına çevrildi, 2 regressiya testi əlavə edildi
(`MyTasks_Foreign_Employee_Without_Flag_Is_Denied` / `..._With_Flag_Is_Allowed`).

Məhz bu tamamlama AÇIQ TAPINTI 1-i görünən etdi.

---

## ✅ DÜZƏLDİLDİ-3 — Seeder slot-u AD üzrə dolu sayırdı

Köhnə sxemdə `qa.kamera2` «ikinci nəzarətçi», yenidə «ikinci FİLİALIN
nəzarətçisi» deməkdir. Ad üst-üstə düşdüyü üçün slot dolu sayılır, hesab isə
BAŞQA filialda qalırdı → həmin filial o rolsuz qalır və ssenari addımı «belə rol
yoxdur» deyə **sükutla atlanırdı**.

Ölçüldü: `qa.kamera2` «QA İkinci Mağaza» yerinə «QA Mərkəz»də idi.
Düzəliş: yer yoxlaması; uyğunsuzluqda filiala məxsus hesab yaradılır
(`qa.kamera2.f2`). Mərkəzi rollar (HR/Admin/CEO/Root) azaddır.

---

## ✅ BAĞLANDI — BACKLOG-1: kamera nəzarətçisinə filial təyinatı

**Status:** **ZƏNCİR BAĞLANDI** (2026-09-22) və canlı bazada təsdiqləndi.
**Sahibin tələbi:** «hər kamera nəzarətçisi 3-4 filialın işçilərinə baxacaq».

| Pillə | Vəziyyət |
|---|---|
| DB cədvəli `camera_operator_store_assignment` (çox-çoxa) + RLS + qrant | ✅ var |
| `Employee.AssignStore()` / `UnassignStore()` / `CanSeeStore()` | ✅ var |
| Repozitoriya **OXU** (`SelectStoreAssignmentsSql`) | ✅ var |
| Repozitoriya **YAZI** | ✅ `ReplaceCameraStoreAssignmentsAsync` (tranzaksiyalı) |
| Use-case + RBAC + audit | ✅ `CameraOperatorAssignmentUseCase` |
| UI ekranı | ✅ `camera-operator-stores` marşrutu |

Cədvəl bütün `src/` boyu **cəmi bir dəfə** keçir — o da `SELECT`.
`CanSeeStore` defolt-təhlükəsizdir (təyinat yoxdursa → heç nə), yəni **hər
quraşdırmada hər kamera nəzarətçisi heç nə görmür** və proqramın içindən
düzəldilə bilmir. `AssignStore()` hazırda ölü koddur.

**Əlavə ziddiyyət:** `StoreScope.cs:224` nəzarətçini «kioskun bağlı olduğu TƏK
mağaza» kimi təsvir edir — çox-mağazalı modellə ziddir. Zəncir bağlananda şərh
də düzəldilməlidir.

**Bağlamaq üçün:** ① yazı portu → ② RBAC-lı use-case + audit → ③ UI →
④ `StoreScope` şərhi → ⑤ regressiya testi (təyinatsız operator heç nə görmür;
3 filial təyin olunanda məhz onları görür, dördüncünü yox).

### Nə edildi

1. **Yazı portu** — `IEmployeeRepository.ReplaceCameraStoreAssignmentsAsync`.
   Tam əvəzləmə, BİR tranzaksiyada (`DELETE` + `INSERT`): silmə keçib əlavə sınsaydı
   nəzarətçi BÜTÜN əhatəsini itirərdi və fail-closed qayda onu tam kor edərdi.
2. **Use-case** — `CameraOperatorAssignmentUseCase`, `can_manage_employees` qapısı +
   `camera.stores.assigned` / `camera.stores.denied` audit açarları.
   **Yeni bayraq yaradılmadı** — mövcud bayraq məhz bunu ifadə edir. Həmin bayraq
   Mağaza Menecerində YOXDUR və bu təsadüf deyil: filial meneceri öz filialına baxan
   nəzarətçini çıxara bilsəydi, öz üzərindəki nəzarəti söndürərdi.
3. **UI** — «Kamera Nəzarəti — Filiallar» ekranı (menyu + marşrut qapısı EYNİ bayraqda,
   `MenuRouteParityTests` bunu tələb edir).
4. **`StoreScope.cs:224` şərhi düzəldildi** — nəzarətçi artıq «tək mağaza» kimi
   təsvir olunmur.
5. **QA fixture SİLİNDİ** — seeder artıq xam `INSERT` etmir, məhsulun öz use-case-indən
   keçir, yəni doldurma özü də RBAC/audit yolunun testidir.

**9 regressiya testi** (`CameraOperatorAssignmentTests`): bayraqsız rədd + audit,
boş dəst = tam ləğv, dublikatın yığılması, kamera olmayan hədəfin rəddi, tapılmayan
hədəf, və fail-closed domen zəmanəti (təyinatsız → heç nə; təyin olunanı görür,
olunmayanı YOX).

**Canlı yoxlama:** seeder 6 nəzarətçiyə 3-ər filial yazdı, xəta yoxdur; hər nəzarətçi
üçün bir filial QƏSDƏN görünməz qalır ki, «görmür» tərəfi də sınana bilsin.

---

## 📋 QALAN İŞ — «dərc → işçi cəriməni görür» ayağı QAÇMADI

Ssenari C-nin son ayağı bu mühitdə icra oluna bilmir (hesabatda **atlandı** kimi,
səbəbi ilə):

1. Şəkilsiz manual cərimə mümkün deyil — `Manual cərimə üçün foto sübutu MƏCBURİDİR`.
2. Şəkilli cərimə `evidence_upload_status = PENDING` doğulur və dərc qapısı onu
   **SAXLAYIR** (bu, düzgün zəmanətdir və ssenaridə ayrıca yoxlanılır — keçdi).
3. Statusu `SYNCED`-ə yalnız Drive yükləməsindən sonra `PostgresUploadOwnerLinkWriter`
   keçirir; QA-da Drive bağlantısı qurulmayıb.

Bu ayağı qaçırmaq üçün sübut-yükləmə zənciri konfiqurasiya olunmalıdır.
**Məhsul qüsuru deyil — mühit çatışmazlığıdır.**

---

## 🔍 MÜŞAHİDƏLƏR (aşağı prioritet)

1. ~~**`annual-leave-approvals` → «Yenilə» 6 saniyəyə bitmir.**~~ **DÜZƏLDİLDİ.**
   Kök səbəb N+1 idi: sətir başına ÜÇ gediş-gəliş (bayram təqvimi, növbə matrisi, balans).
   Əlavə olundu `CountDeductibleDaysBatchAsync` (birləşmiş tarix aralığı + işçi massivi ilə
   iki sorğu) və `IAnnualLeaveRepository.ListBalancesAsync` (`= ANY(@ids)`).
   **Ölçüldü:** `public_holidays` 3→1, `shift_assignments` 3→1, `annual_leave_balances` 3→1,
   «6 saniyəyə sığmayan düymə» **1→0**. Sorğu sayı artıq sətir sayından ASILI DEYİL.
2. **1 bağlantı xətası:** `ComboBox.Foreground` üçün `RelativeSource FindAncestor`
   mənbəni tapmır (`qa-evidence/binding-errors.txt`). **Araşdırıldı — bizim kod deyil:**
   `src/KompasOS.UI` boyu heç bir öz stilimiz `ComboBox.Foreground` bağlamır; iz
   MaterialDesignThemes-in öz şablonundandır (`Path=(0)`, `DataItem=null` — element hələ
   vizual ağacda deyilkən). Kitabxana stilini kor-koranə dəyişmək düzəliş yox, ixtira
   olardı. Kosmetikdir, açıq saxlanılır.
3. **30 düymə «təhlükəli» sayılıb basılmadı** — audit dizaynıdır, qüsur deyil.

---

## ✅ UÇDAN-UCA KEÇƏN ÇARPAZ-ROL AXINLARI

| Ssenari | Nəticə |
|---|---|
| A — Tapşırıq: menecer təyin edir → işçi öz siyahısında görür → sübut göndərir | ✅ |
| B — İllik məzuniyyət: satıcı istəyir → HR növbəsində görür → təsdiqləyir | ✅ |
| C — Cərimə: nəzarətçi yazır → dərcdən əvvəl işçi GÖRMÜR → sübutsuz sətir SAXLANILIR | ✅ (son ayaq atlandı, yuxarı bax) |
| D — Filiallararası mesaj: A→B gedir, B görür, **C GÖRMÜR** (RLS izolyasiyası) | ✅ |
| E — Şift dövrəsi: davamiyyət + kamera təsdiqi + gündəlik tabel | ✅ |
| F — Texniki dəstək: göndərilir → Root qutusunda görünür → cavab → göndərən görür | ✅ (satıcı ilə yox — TAPINTI 2) |
| Filial izolyasiyası: yad menecer tapşırıq təyin edə bilmir, lövhədə yad sətir yoxdur | ✅ |
| Filial izolyasiyası: yad işçinin ŞƏXSİ siyahısı | 🔴 **TAPINTI 1** |


---

## 📦 BURAXILIŞ

`installer/build-setup.ps1` ilə qurulub (publish → ISCC → SHA256):

| Artefakt | Ölçü |
|---|---|
| `dist/KompasOS/KompasOS.UI.exe` (single-file, self-contained, win-x64) | 336.6 MB |
| `dist/KompasOS-Setup-1.0.0.exe` | 264.3 MB |

SHA256 (Setup): `682ECEF0B4DA39B808C02174BFCCA5ABB79BDEFCA91BF15D42CDCBF5448D4607`

**İMZASIZ** — sertifikat yoxdur, müştəri maşınında SmartScreen «Unknown publisher»
xəbərdarlığı verəcək. Sertifikat olduqda `installer/build-setup.ps1 -Sign` ilə yenidən
qurulmalıdır.

Runtime duman testi: proses 12 saniyə canlı qaldı, log-da
`Postgres HealthCheck OK (SELECT 1 → 1)`.

Miqrasiyalar (`00`…`024`) paketin içindədir — boş bazada tam sxem, dolu bazada yalnız
artımlı fayllar tətbiq olunur.
