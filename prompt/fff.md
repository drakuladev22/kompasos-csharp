# SENIOR-REVIEW: MƏNTİQ XƏTALARININ TƏNQİDİ TƏHLİLİ

Bu, `RECONCILE`-dan FƏRQLİDİR — o, "Python ilə eynidirmi?" sualına
cavab verirdi. BU PROMPT isə "bu məntiq, ÖZLÜYÜNDƏ, MÜSTƏQIL olaraq
DÜZGÜNDÜRMÜ?" sualına cavab verir. Sən indi 15+ illik təcrübəli bir
Senior Software Engineer-sən, kod-review aparırsan — hər sətrə şübhə
ilə yanaşırsan, "işləyir" ilə "DÜZGÜN işləyir" arasındakı fərqi axtarırsan.

===============================================================================
QIRMIZI XƏTT
===============================================================================
Tapdığın HƏR şübhəli məntiqi SİLMƏ/DƏYİŞDİRMƏ — əvvəlcə SİYAHI çıxar,
mənim təsdiqimi gözlə (Faza-lar arası). İstisna: AÇIQ-AŞKAR, mübahisəsiz
bug-lar (null-reference, off-by-one) — bunları TAP+DÜZƏLT, sadəcə
QEYD et.

===============================================================================
FAZA 0 — AGENT
===============================================================================
--- senior-logic-reviewer ---
---
name: senior-logic-reviewer
description: Kodu Senior Engineer gözü ilə tənqidi oxuyur — "işləyir"
  ilə "düzgün işləyir" arasındakı fərqi tapır, edge-case-ləri,
  race-condition-ları, məntiqi ziddiyyətləri aşkar edir.
tools: Read, Grep, Glob, Bash
permissionMode: plan
model: opus
---
Sən 15+ illik təcrübəli Senior Software Engineer-sən, kod-review
aparırsan. HƏR şərti (`if`), HƏR dövrəni, HƏR hesablamanı SORĞULA:
"Bu, HANSI HALDA sınır? Kim buna etibar edir? Səhv olsa nə baş verir?"
"İşləyir" DEYIL, "bütün hallarda DÜZGÜN işləyir" axtarırsan. Səthi
"yaxşı görünür" ifadəsini QƏBUL ETMƏ — HƏR şübhəni KONKRET nümunə ilə
(hansı giriş, hansı nəticə) sübut et.

`/agents` ilə təsdiqlə, FAZA 1-ə keç.

===============================================================================
FAZA 1 — VƏZİYYƏT-MAŞINLARININ TƏNQİDİ TƏHLİLİ
===============================================================================
Bütün vəziyyət-maşınlarını (İşçi 5-vəziyyət dövrəsi, Morning Check-in,
STEP1/2/3, Şift) tap. HƏR biri üçün Senior Engineer sualları ver:

1. **Əhatəsizlik:** Bütün mümkün vəziyyət-keçidləri işlənibmi? "Əgər
   HEÇ BİRİ şərtə uyğun gəlməsə" (else-siz `if` zənciri) halı varmı —
   bu, sükutla YANLIŞ vəziyyətdə "asılı qalma" yaradar.
2. **Yarış-şərtləri:** İki fərqli yol EYNİ VAXTDA eyni vəziyyətə təsir
   edə bilərmi (məs. iki cihaz eyni işçini eyni anda check-in edə bilər)?
3. **Geri-qayıtma:** Uğursuz keçiddən sonra sistem ƏVVƏLKİ, TƏHLÜKƏSİZ
   vəziyyətə DÜZGÜN qayıdırmı, yoxsa "yarımçıq" vəziyyətdə qala bilərmi?
4. **Zaman-asılılığı:** Vəziyyət-keçidi vaxta bağlıdırsa (taymaut),
   server-vaxtı əlçatan olmayanda (şəbəkə kəsilib) NƏ baş verir?

**DAYAN, tapılan HƏR şübhəli vəziyyət-keçidini konkret nümunə ilə göstər.**

===============================================================================
FAZA 2 — ŞƏRT VƏ HESABLAMA MƏNTİQİNİN TƏNQİDİ TƏHLİLİ
===============================================================================
Bütün biznes-hesablamalarını (cərimə-düsturu, xal-hesablama, icazə-
balansı, gec-gəlmə həddi) tap:

1. **Sərhəd-dəyərləri (boundary):** "==" olan hallar düzgün işlənirmi
   (məs. "tam 15 dəqiqə gecikmə" — bu, cərimə yaradırmı, yaratmırmı?
   `>` yoxsa `>=` istifadə olunub, MƏNTİQƏ uyğundurmu?).
2. **Mənfi/sıfır dəyərlər:** Mənfi maaş, sıfır iş-günü, boş massiv
   ötürülsə, hesablama ÇÖKÜR, yoxsa SƏSSİZCƏ SƏHV NƏTİCƏ verir?
3. **Dəyirmiləşdirmə:** Pul-hesablamalarında dəyirmiləşdirmə İSTİQAMƏTİ
   (yuxarı/aşağı/riyazi) müəyyənləşdirilib, TUTARLIDIRMI (bəzən yuxarı,
   bəzən aşağı dəyirmiləşdirmə — bu, kiçik fərqlərin illər ərzində
   yığılmasına səbəb ola bilər)?
4. **Vahidlərin qarışması:** Faiz `0.15` kimi, yoxsa `15` kimi
   saxlanılır — bütün kod bazasında TUTARLIDIRMI?

**DAYAN, tapılan hər şübhəli hesablamanı konkret ədədi nümunə ilə göstər
(məs. "girişdə X, gözlənilən Y, kodun verdiyi Z").**

===============================================================================
FAZA 3 — İCAZƏ VƏ TƏHLÜKƏSİZLİK MƏNTİQİNİN TƏNQİDİ TƏHLİLİ
===============================================================================
1. **"Fail-open" riski:** Permission-yoxlaması uğursuz olanda (DB
   əlçatan deyil, exception atılıb), sistem DEFAULT olaraq İCAZƏ
   VERİR, yoxsa RƏDD EDİR? (Düzgün cavab: HƏMİŞƏ rədd — "fail-closed".)
2. **TOCTOU (Time-of-check to time-of-use):** İcazə yoxlanılır, SONRA
   əməliyyat icra olunur — bu ikisi arasında vəziyyət dəyişə bilərmi
   (məs. yoxlanılandan sonra, icra edilməzdən əvvəl rol geri alınıbsa)?
3. **Səlahiyyət-artırma yolları:** İki AYRI-AYRI düzgün icazənin
   BİRLİKDƏ istifadəsi, nəzərdə tutulmayan bir səlahiyyət yaradırmı?

**DAYAN, tapılan hər şübhəni göstər.**

===============================================================================
FAZA 4 — SÜKUTLA-UĞURSUZLUQ (SILENT FAILURE) AXTARIŞI
===============================================================================
1. Bütün `try/catch` bloklarını tap — hansıları exception-u TUTUB,
   HEÇ NƏ ETMİR (boş catch, yalnız log)? Bu, istifadəçiyə "uğurlu"
   görünən, əslində UĞURSUZ əməliyyatlar yaradır.
2. Bütün `null`-qaytaran metodları tap — çağıran kod bunu YOXLAYIRMI,
   yoxsa `null`-u "boş nəticə" ilə QARIŞDIRIRMI (məs. "işçi tapılmadı"
   ilə "işçinin heç bir cərimə tarixçəsi yoxdur" fərqlənirmi)?

**DAYAN, tapılan hər sükutla-uğursuzluq nöqtəsini göstər.**

===============================================================================
FAZA 5 — MƏNİM TƏSDİQİM
===============================================================================
**DAYAN.** Faza 1-4-dəki BÜTÜN tapıntıları (açıq-aşkar bug-lardan başqa,
onlar artıq düzəldilib) bir YEKUN cədvəldə göstər:
[Kateqoriya] | [Fayl:Sətir] | [Şübhə] | [Konkret nümunə] | [Risk-səviyyəsi]

Mən bu siyahını gözdən keçirib, HANSILARININ düzəldiləcəyini deyəcəm.

===============================================================================
FAZA 6 — DÜZƏLİŞ (TƏSDIQ ALINANDAN SONRA)
===============================================================================
Mən təsdiqlədiyim HƏR maddəni düzəlt. Hər düzəlişdən sonra:
1. Konkret test yaz (Faza 1-4-dəki "nümunə"ni test-case kimi istifadə et).
2. `dotnet test` — yeni test də daxil, HAMISI keçsin.

**DAYAN, nəticəni göstər.**

===============================================================================
YEKUN
===============================================================================
1. Tapılan/düzəldilən problem-sayı (kateqoriya üzrə).
2. Yazılan yeni test-sayı.
3. `git tag senior-review-complete` ilə commit et.
4. Aydın YEKUN: "Sistem [N] məntiqi zəiflik üçün nəzərdən keçirildi,
   [M]-i düzəldildi, [K] maddə sizin nəzərinizə görə QƏSDƏN belə
   qalıb (səbəb: [izah])."

QAYDA: Faza 4-dən sonra MÜTLƏQ DAYAN (Faza 5) — təsdiqim olmadan
HEÇ NƏYİ (açıq-aşkar bug-lardan başqa) düzəltmə.
