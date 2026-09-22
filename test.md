# REAL-SCENARIO-QA: HƏQIQI BİZNES-GÜNÜ SSENARİSİ İLƏ TAM TEST (C#)

KompasOS-u (daxili-nəzarət + işçi-nəzarəti + CRM sistemi) REAL bir
mağaza-şəbəkəsinin gündəlik həyatını simulyasiya edərək test edirik.
Məqsəd: bütün boşluqları, bütün qırıq düymələri, XÜSUSİLƏ **çarpaz-rol
görünməzlik** bug-larını (bir rolun etdiyi, başqa rolun ekranında
düzgün görünmür) tapmaq.

===============================================================================
🔴 ƏN VACİB QAYDA — SIRA İLƏ, PARALEL DEYİL
===============================================================================
BÜTÜN bu işi TƏK bir agent, TƏK sessiyada, FAZA-FAZA SIRA İLƏ icra edir.
30+ paralel alt-agent/audit BAŞLATMA — bu, həm token-israfı, həm
nəzarətsiz xaosdur. Bir fazanı bitir, DAYAN, sonra növbətiyə keç.

===============================================================================
QIRMIZI XƏTT
===============================================================================
Mövcud işləyən HEÇ BİR funksiyanı SİLMƏ. Tapılan bug-ları qeyd et,
AÇIQ-AŞKAR olanları (null-reference, bağlantısız düymə) DƏRHAL düzəlt,
mürəkkəb/arxitektura-səviyyəli tapıntıları mənim təsdiqim üçün SİYAHI et.

===============================================================================
FAZA 0 — TƏK AGENT
===============================================================================
--- real-scenario-tester ---
---
name: real-scenario-tester
description: KompasOS-u real biznes-ssenarisi ilə, sıra ilə (paralel
  YOX) test edir, çarpaz-rol görünməzlik bug-larına xüsusi fokuslanır.
tools: Read, Write, Edit, Bash, Grep, Glob
permissionMode: default
model: opus
---
Sən Senior QA Engineer-sən. HƏR addımı FAKTİKİ İCRA ET (təsvir etmə,
real sına). Paralel alt-tapşırıq BAŞLATMA — hər şeyi ÖZÜN, sıra ilə et.
"İşləyir" demə — REAL nəticəni göstər (ekran-təsviri, DB-sorğu-nəticəsi).

`/agents` ilə təsdiqlə (YALNIZ bu bir agenti), FAZA 1-ə keç.

===============================================================================
FAZA 1 — TEST MÜHİTİNİN AVTOMATİK QURULMASI
===============================================================================
Test-Supabase-ə (DİQQƏT: real müştəri bazası DEYİL, test-tenant)
qoşulub, aşağıdakıları YARAT:

1. **3 filial (mağaza)** — fərqli adlarla (məs. "Test Mağaza 1/2/3")
2. **Hər filialda:**
   - 1 Store Manager
   - 1 HR_Admin (mərkəzi, 1 dənə kifayətdir, filiala bağlı olmaya bilər)
   - 1 Camera Operator
   - 3-4 Seller (satıcı)
3. **1 CEO, 1 Admin** (mərkəzi səviyyə)
4. Hər işçiyə: PIN təyin et, Face Control enrollment-i **simulyasiya**
   et (real kamera yoxdursa, test-embedding istifadə et).

**DAYAN, yaradılan filial/işçi siyahısını göstər.**

===============================================================================
FAZA 2 — ÇARPAZ-ROL SSENARİLƏRİ (ƏN VACİB FAZA)
===============================================================================
Bunlar REAL iş-günü hərəkətləridir — HƏR addımı FAKTİKİ icra et, SONRA
digər rolun ekranında NƏTİCƏNİ yoxla:

**Ssenari A — Tapşırıq təyinatı:**
1. Store Manager kimi daxil ol → bir Seller-ə tapşırıq təyin et.
2. ÇIX, həmin Seller kimi daxil ol (kiosk) → tapşırıq ONUN ekranında
   GÖRÜNÜRMÜ? Məzmun DÜZGÜNDÜRMÜ (mətn, tarix, kim-təyin-edib)?

**Ssenari B — İcazə sorğusu (STEP1/2/3):**
1. Seller kimi icazə (məzuniyyət) sorğusu göndər.
2. Camera Operator/HR_Admin kimi daxil ol → sorğu KUYRUQDA görünürmü?
3. Təsdiqlə → Seller-in ekranında STATUS DƏYİŞİBMİ?

**Ssenari C — Cərimə:**
1. Admin/HR_Admin kimi bir işçiyə cərimə yaz.
2. Həmin işçi öz-payslip görünüşündə (əgər varsa) bunu GÖRÜRMÜ?
3. Aylıq hesabat export edəndə bu cərimə DÜZGÜN GÖRSƏNİRMİ?

**Ssenari D — Filiallar-arası mesaj:**
1. Filial 1-in meneceri Filial 2-yə mesaj göndərir.
2. Filial 2 görür, Filial 3 GÖRMÜR (RLS-təcrid doğrudurmu?).

**Ssenari E — Şift dövrəsi:**
1. Seller: Morning Check-in → PIN+Face → Şift Başlat.
2. Store Manager real-vaxtda bu Seller-in "aktiv" statusunu GÖRÜRMÜ?
3. Şift Sonlandır → status dəyişir, HR_Admin-in Gündəlik Tabel-ində
   DÜZGÜN görünür?

**Ssenari F — Texniki dəstək:**
1. Seller texniki-dəstək mesajı göndərir.
2. Root/Developer görünüşündə (Texniki Dəstək tabında) görünürmü?
3. Root cavab yazır → Seller-in ekranında cavab GÖRÜNÜRMÜ?

Hər ssenari üçün: **[Ssenari] | [Addım] | [Gözlənilən] | [Faktiki] |
[✅/🔴]**

**Hər ssenaridən sonra QISA status, DAYANMA.** Bütün 6 ssenari
bitəndə DAYAN, tam nəticə-cədvəlini göstər.

===============================================================================
FAZA 3 — DÜYMƏ-BƏ-DÜYMƏ AUDİT (BÜTÜN EKRANLAR)
===============================================================================
BÜTÜN ekranları (48+) SIRA İLƏ gəz (paralel YOX). Hər ekranda:
1. Bütün düymələrə klik et — `.Command`/`RelayCommand` bağlıdırmı?
2. Nəticə gözlənilənə uyğundurmu?
3. Boş/səhv input ilə sına (çökmür, düzgün xəbərdarlıq verir).

**Hər 6 ekrandan bir QISA status yaz, DAYANMA.** Tapılan AÇIQ-AŞKAR
bug-ları (bağlantısız düymə) DƏRHAL düzəlt, siyahıya əlavə et, davam et.

**Bütün ekranlar bitəndə DAYAN, tam bug-siyahısını göstər.**

===============================================================================
FAZA 4 — MƏNİM TƏSDİQİM
===============================================================================
**DAYAN.** Faza 2-3-dəki tam nəticəni (🔴 olan hər şeyi) göstər —
hansı problemlərin, hansı sırayla düzəldiləcəyini MƏN deyim.

===============================================================================
FAZA 5 — DÜZƏLİŞ (TƏSDIQ ALINANDAN SONRA)
===============================================================================
Təsdiqlədiyim hər problemi, sıra ilə (bir-bir, paralel yox) düzəlt.
Hər düzəlişdən sonra HƏMİN ssenarini/düyməni YENİDƏN sına.

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 6 — TEST-DATA TƏMİZLİYİ
===============================================================================
Faza 1-də yaradılan test-filial/işçiləri sil VƏ YA "TEST" prefiksi ilə
açıq işarələnmiş saxla (sənin qərarın, mənə de hansını seçdiyini).

===============================================================================
YEKUN
===============================================================================
1. `dotnet test` — hamısı keçir.
2. Neçə ssenari test edildi, neçə bug tapıldı/düzəldildi.
3. `git tag real-scenario-qa-v1` ilə commit et.
4. Aydın YEKUN: "6 çarpaz-rol ssenarisi + 48 ekranın düymə-auditi
   tamamlandı. [N] bug tapıldı, [M] düzəldildi."

QAYDA: HEÇ VAXT paralel alt-agent başlatma. Faza 2-3-dən sonra MÜTLƏQ
DAYAN (Faza 4). Hər addımı FAKTİKİ icra et, təsvir etmə.
