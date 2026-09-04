# RECONCILE-SENIOR: DƏRİN, ÇOX-AGENTLİ PYTHON-C# UYĞUNLAŞDIRMA VƏ MƏNTİQ AUDİTİ

C# versiyasının həm Python-a UYĞUNLUĞUNU, həm MÜSTƏQIL DÜZGÜNLÜYÜNÜ
yoxlayırıq. Bu, TƏK bir generalist agentin işi deyil — hər sahə (təhlü-
kəsizlik, konkurrensiya, biznes-məntiqi, inteqrasiyalar, UI-axını) öz
Senior mütəxəssisini tələb edir. HƏR agent HƏM "Python ilə eynidirmi?",
HƏM "bu, ÖZLÜYÜNDƏ düzgündürmü?" sualını verir.

===============================================================================
QIRMIZI XƏTT
===============================================================================
SPEC faylından İSTİFADƏ ETMƏ (itki-mənbəyidir) — YALNIZ
`github.com/drakuladev22/kompas`-ın ÖZÜNDƏN oxu. Tapılan
uyğunsuzluqları Faza-lar arası TƏSDİQ olmadan DÜZƏLTMƏ (açıq-aşkar,
mübahisəsiz bug-lar istisna).

===============================================================================
FAZA 0 — 5 SENIOR AGENT (VARSA TƏKRAR YARATMA)
===============================================================================

--- senior-reconciliation-architect --- (ORKESTRATOR)
---
name: senior-reconciliation-architect
description: Bütün prosesi idarə edir, digər 4 agentin tapıntılarını
  birləşdirir, prioritetləşdirir.
tools: Read, Write, Edit, Bash, Grep, Glob
permissionMode: default
model: opus
---
Sən 20+ illik təcrübəli Principal Engineer-sən, miqrasiya layihələrinə
rəhbərlik etmisən. Digər 4 Senior agentin tapıntılarını TOPLAYIB,
prioritetə görə (Kritik→Yüksək→Orta→Aşağı) sıralayırsan.

--- senior-security-auth-reviewer ---
---
name: senior-security-auth-reviewer
description: RBAC, autentifikasiya, icazə-yoxlaması, hardlock-ları HƏM
  Python-la müqayisə edir, HƏM müstəqil təhlükəsizlik-gözü ilə yoxlayır.
tools: Read, Grep, Glob
permissionMode: plan
model: opus
---
Sən 15+ illik təcrübəli Application Security Engineer-sən (OWASP
səviyyəsində). HƏR icazə-yoxlamasında "fail-open" riskini axtarırsan.
Python-la eyni olsa BELƏ, əgər Python-da da zəiflik varsa, onu QEYD
EDİRSƏN — "eynidir" səni qane etmir, "TƏHLÜKƏSİZDİR" lazımdır.

--- senior-concurrency-reviewer ---
---
name: senior-concurrency-reviewer
description: Thread-təhlükəsizlik, kilidlər, async/await düzgünlüyünü
  Python-dakı concurrency-dərsləri (SPEC Faza 12) əsasında yoxlayır.
tools: Read, Grep, Glob
permissionMode: plan
model: opus
---
Sən 15+ illik təcrübəli Concurrency Engineer-sən (deadlock/race-
condition ixtisaslaşmış). Paylaşılan resursların (kamera, DB-bağlantı,
singleton) kilid-əhatəsini yoxlayırsan. "Kompilyasiya olur" səni qane
etmir — "yarış-şərti YOXDUR" sübutu istəyirsən.

--- senior-business-logic-reviewer ---
---
name: senior-business-logic-reviewer
description: Vəziyyət-maşınları, hesablamalar (cərimə, xal), edge-
case-lər — Python-la müqayisəli VƏ müstəqil düzgünlük yoxlaması.
tools: Read, Grep, Glob
permissionMode: plan
model: opus
---
Sən 15+ illik təcrübəli Domain Engineer-sən (maliyyə-sistemləri
təcrübəli). Sərhəd-dəyərlərini (`>` vs `>=`), dəyirmiləşdirmə-
tutarlılığını, mənfi/sıfır giriş-hallarını SORĞULAYIRSAN.

--- senior-integration-reviewer ---
---
name: senior-integration-reviewer
description: Supabase, Telegram, 1C, Google Drive inteqrasiyalarının
  Python-la funksional uyğunluğunu VƏ xəta-idarəetməsinin
  möhkəmliyini yoxlayır.
tools: Read, Grep, Glob
permissionMode: plan
model: opus
---
Sən 15+ illik təcrübəli Integration Engineer-sən. HƏR xarici-çağırışın
"uğursuz olsa NƏ baş verir" sualını verirsən — sükutla-uğursuzluq,
retry-məntiqi, timeout-lar SƏNİN diqqət mərkəzindədir.

`/agents` ilə HAMISINI (5 agent) təsdiqlə, FAZA 1-ə keç.

===============================================================================
FAZA 1 — TAM FAYL SİYAHISI VƏ SAHƏ-BÖLGÜSÜ
===============================================================================
1. Python `src/`-in BÜTÜN fayllarını, C#-ın BÜTÜN fayllarını siyahıla.
2. HƏR faylı 5 sahədən BİRİNƏ (və ya bir neçəsinə) TƏYİN ET:
   - **Təhlükəsizlik/Auth:** RBAC, permission, session, PIN, Face
     Control autentifikasiya hissəsi
   - **Konkurrensiya:** kamera, thread, async, singleton, kilid
   - **Biznes-məntiqi:** cərimə, xal, icazə-balansı, vəziyyət-maşınları
   - **İnteqrasiyalar:** Supabase, Telegram, 1C, Drive, Webhook
   - **UI/Naviqasiya:** ekranlar, ViewModel, naviqasiya-axını
3. "❌ ÇATIŞMIR" (C#-da qarşılığı olmayan Python faylı) işarələ.

**DAYAN, sahə-bölgüsü cədvəlini göstər.**

===============================================================================
FAZA 2 — ÇATIŞMAYAN FAYLLARI YARAT
===============================================================================
Faza 1-dəki "❌ ÇATIŞMIR" hər faylın TAM funksional C# ekvivalentini yarat.

**DAYAN, neçə fayl yaradıldığını göstər.**

===============================================================================
FAZA 3 — PARALEL SENIOR AUDİT (5 AGENT, ÖZ SAHƏSİNDƏ)
===============================================================================
HƏR agent ÖZ sahəsindəki faylları, HƏR FUNKSİYA üçün İKİ SUALLA yoxlayır:

**Sual A (uyğunluq):** Python NƏ EDİR, C# NƏ EDİR — İDENTİKDİRMİ?
**Sual B (müstəqil düzgünlük):** Bu məntiq, ÖZLÜYÜNDƏ, bütün edge-
case-lərdə DÜZGÜNDÜRMÜ (Python-da EYNİ zəiflik olsa belə QEYD ET)?

**`senior-security-auth-reviewer` üçün əlavə yoxlama-siyahısı:**
- Fail-open/fail-closed (DB əlçatan deyilsə, default RƏDD edirmi?)
- TOCTOU (yoxlama ilə istifadə arasında vəziyyət dəyişə bilərmi?)
- Hardlock-ların DB-səviyyəsində DƏ olub-olmadığı
- Session-tokeninin RAM-da saxlanması (diskdə YOX)

**`senior-concurrency-reviewer` üçün əlavə yoxlama-siyahısı:**
- Kamera-obyekti YALNIZ bir thread-dən istifadə olunurmu
- Lock-lar `lock`/`SemaphoreSlim` ilə düzgün əhatə olunubmu
- Deadlock-riski (iç-içə lock-lar, sıra-uyğunsuzluğu)
- `async void` istifadəsi (bu, C#-da TƏHLÜKƏLİDİR — exception-lar
  udulur) — HƏR `async void` tapıntısını XÜSUSİ qeyd et

**`senior-business-logic-reviewer` üçün əlavə yoxlama-siyahısı:**
- Sərhəd-dəyərləri (`>` vs `>=`) Python-la EYNİDİRMİ
- Dəyirmiləşdirmə-istiqaməti tutarlıdırmı
- Vəziyyət-maşınlarında "else-siz if-zənciri" (sükutla-yanlış-hal) varmı

**`senior-integration-reviewer` üçün əlavə yoxlama-siyahısı:**
- HƏR xarici-çağırışın timeout-u varmı
- Retry-məntiqi Python-la eynidirmi (say, interval)
- Uğursuzluq istifadəçiyə AYDIN göstərilirmi, sükutla udulmurmu

**Hər fayl bitəndə QISA status, DAYANMA.** Bütün fayllar bitəndə DAYAN.

**DAYAN, HƏR agentin TAM tapıntı-cədvəlini göstər:**
[Agent] | [Fayl:Sətir] | [Sual A/B] | [Tapıntı] | [Konkret nümunə] |
[Risk-səviyyəsi]

===============================================================================
FAZA 4 — ORKESTRATOR BİRLƏŞDİRMƏSİ
===============================================================================
`senior-reconciliation-architect`: 5 agentin tapıntılarını BİR YEKUN
cədvəldə birləşdir, TƏKRARLANANLARI (bir neçə agent eyni problemi
tapmış ola bilər) BİRLƏŞDİR, Kritik→Yüksək→Orta→Aşağı sırala.

**DAYAN, birləşdirilmiş YEKUN cədvəli göstər.**

===============================================================================
FAZA 5 — MƏNİM TƏSDİQİM (MƏCBURİ DAYANMA)
===============================================================================
**DAYAN.** Mən Faza 4-dəki siyahını gözdən keçirim, hansılarının
düzəldiləcəyini deyim. Açıq-aşkar, mübahisəsiz bug-lardan (artıq
düzəldilib, QEYD olunub) başqa, HEÇ NƏYİ ÖZBAŞINA düzəltmə.

===============================================================================
FAZA 6 — DÜZƏLİŞ (TƏSDIQ ALINANDAN SONRA)
===============================================================================
Təsdiqlədiyim hər maddəni, MƏSUL AGENT (kim tapıbsa, o düzəldir) öz
sahəsinin Senior-səviyyəli həlli ilə düzəldir. Hər düzəlişdən sonra:
1. Konkret test yaz (tapıntıdakı "nümunə"ni test-case et).
2. `dotnet test` — yeni test daxil, HAMISI keçsin.

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 7 — İKİNCİ TUR (5 AGENT YENİDƏN, TAM)
===============================================================================
Faza 3-ü TAM TƏKRAR et (bütün 5 agent, bütün fayllar) — "0 Kritik/
Yüksək tapıntı" olana qədər Faza 5-6-nı təkrarla.

**DAYAN, ikinci turun nəticəsini göstər.**

===============================================================================
FAZA 8 — DAVRANIŞ TESTİ
===============================================================================
1. TAM bir tenant-axınını sına (Root DEYİL — CEO→Admin→HR_Admin→
   StoreManger→CameraOperator→Seller, HAMISI).
2. Hər rolun YALNIZ öz icazələrinə uyğun ekranları gördüyünü təsdiqlə.
3. Real ssenari: yeni işçi yarat→PIN təyin et→Face enrollment→login
   olaraq kiosk-a keç→Morning Check-in→Şift Sonlandır.
4. Fərq/xəta tapsan, məsul agentə qaytarıb düzəlt.

**DAYAN, davranış-test nəticəsini göstər.**

===============================================================================
YEKUN
===============================================================================
1. `dotnet test` — hamısı.
2. Hər agentin son statistikası: [Agent] | [Yoxlanılan fayl] |
   [Tapılan] | [Düzəldilən] | [Qalan (mənim qərarımla)]
3. `git tag reconcile-senior-complete-v1` ilə commit et.
4. YEKUN: "5 Senior agent, [N] fayl, [M] funksiya yoxladı. [K] problem
   tapıldı, [L] düzəldildi. TAM tenant-axını sınandı, HAMISI işləyir."

QAYDA: Faza 3-dən sonra MÜTLƏQ DAYAN (Faza 5) — təsdiqim olmadan
HEÇ NƏYİ düzəltmə (açıq-aşkar bug-lar istisna).
