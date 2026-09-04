# RECONCILE: PYTHON-C# TAM UYĞUNLAŞDIRMA (FAYL-BƏ-FAYL, FUNKSIYA-BƏ-FUNKSIYA)

C# versiyasının məntiqi Python versiyasından fərqlənir. Bunun səbəbi:
əvvəlki promptlar SPEC-in TƏSVIRINƏ əsaslanıb qurdu — təsvir isə əsl
koddan az dəqiqdir. Bu dəfə FƏRQLİ üsul: Python KODUNUN ÖZÜNÜ mənbə kimi
işlət, SPEC faylını YOX. Hər Python faylını, hər funksiyanı, C# ilə
BİRBAŞA müqayisə et, uyğunsuzluğu MEXANIKI şəkildə tap və düzəlt.

===============================================================================
QIRMIZI XƏTT
===============================================================================
Bu dəfə SPEC faylından İSTİFADƏ ETMƏ (o, artıq öz işini görüb, indi
əlavə itki mənbəyidir). YALNIZ `github.com/drakuladev22/kompas`-ın
ÖZÜNDƏN, FAYL-FAYL oxu.

===============================================================================
FAZA 0 — AGENT
===============================================================================
--- reconciliation-engineer ---
---
name: reconciliation-engineer
description: Python və C# kod bazalarını fayl-fayl, funksiya-funksiya
  müqayisə edir, uyğunsuzluğu MEXANIKI (təxminsiz) tapıb düzəldir.
tools: Read, Write, Edit, Bash, Grep, Glob
permissionMode: default
model: opus
---
Sən Senior Migration Auditor-san. "Bənzəyir" demə — HƏR funksiyanı
sətir-sətir oxu, Python-un NƏ ETDİYİNİ, C#-ın NƏ ETDİYİNİ AYRI-AYRI
yaz, sonra FƏRQİ göstər. Fərq tapmasan "İDENTİK" yaz, tapsan "FƏRQLİ:
[dəqiq nə]" yaz. Təxmin YOX, HƏR SƏTRİ oxu.

`/agents` ilə təsdiqlə, FAZA 1-ə keç.

===============================================================================
FAZA 1 — TAM FAYL SİYAHISI (İKİ TƏRƏF)
===============================================================================
1. `github.com/drakuladev22/kompas`-ın `src/` qovluğundakı BÜTÜN `.py`
   fayllarının siyahısını çıxar (tam yol ilə).
2. C# layihəsindəki BÜTÜN `.cs` fayllarının siyahısını çıxar.
3. Bir CƏDVƏL qur: [Python faylı] | [Uyğun C# faylı VARMI?] | [Fayl adı]
   - Uyğun fayl TAPILMAYAN Python faylları → "❌ ÇATIŞMIR" işarələ
   - Bu, Python-dakı HƏR MODULUN C#-da qarşılığı olduğunu təsdiqləyən
     ilk addımdır

**DAYAN, tam cədvəli göstər — "❌ ÇATIŞMIR" olan faylların sayını
xüsusi vurğula.**

===============================================================================
FAZA 2 — ÇATIŞMAYAN FAYLLARI YARAT
===============================================================================
Faza 1-də "❌ ÇATIŞMIR" işarələnən HƏR Python faylı üçün, onun C#
ekvivalentini YARAT (boş qabıq yox, TAM funksional, Python-dakı hər
metodu ehtiva edən).

**DAYAN, neçə yeni fayl yaradıldığını göstər.**

===============================================================================
FAZA 3 — FUNKSİYA-BƏ-FUNKSİYA MÜQAYİSƏ (ƏN VACİB FAZA)
===============================================================================
İNDİ, HƏR Python faylı üçün (Faza 1-dəki cədvəldəki sıra ilə, BAŞDAN
SONA, BİRİNİ BELƏ ATLAMADAN):

1. Python faylındakı HƏR funksiya/metodu sadala.
2. Uyğun C# metodunu tap.
3. HƏR İKİSİNİ YAN-YANA oxu:
   - Python NƏ EDİR (addım-addım, sənin öz sözlərinlə)
   - C# NƏ EDİR (addım-addım)
   - FƏRQ VARMI? Konkret hara: şərt (`if`) fərqlidir? sıra fərqlidir?
     hesablama-düsturu fərqlidir? edge-case işlənməyib?
4. Nəticəni QEYD ET: "✅ İDENTİK" və ya "🔴 FƏRQLİ: [dəqiq izah]"

Bunu HƏR faylın HƏR funksiyası üçün et. Bu, uzun bir prosesdir —
QISALTMA, "əsasən eynidir" demə, HƏR BİRİNİ ayrıca yoxla.

**Hər fayl bitəndə QISA status yaz** ("XxxService.cs: 12/12 funksiya
yoxlanıldı, 3 fərq tapıldı"), DAYANMA, növbəti faylа keç.

**Bütün fayllar bitəndə DAYAN, TAM "🔴 FƏRQLİ" siyahısını göstər**
(fayl+funksiya+fərqin izahı ilə). Bu, ən vacib çıxışdır.

===============================================================================
FAZA 4 — MƏNİM TƏSDİQİM
===============================================================================
**DAYAN.** Faza 3-dəki tam fərq-siyahısını mən gözdən keçirim. Bəzi
fərqlər QƏSDƏN ola bilər (C#-ın öz idiomu, dil-fərqi) — bunları
AYIRD ETMƏK üçün mənim təsdiqim lazımdır. Sən özün qərar VERMƏ.

===============================================================================
FAZA 5 — DÜZƏLİŞ (TƏSDIQ ALINANDAN SONRA)
===============================================================================
Mən "bunları düzəlt" dediyim HƏR fərqi, Python-dakı DƏQIQ məntiqlə
düzəlt (C#-ın öz sintaksisi ilə, amma NƏTİCƏ eyni olmalıdır).

Düzəltdikcə, HƏR düzəlişdən sonra Faza 3-dəki eyni funksiyanı YENİDƏN
yoxla — "✅ İDENTİK" olduğunu təsdiqlə.

**DAYAN, düzəldilmiş funksiyaların siyahısını göstər.**

===============================================================================
FAZA 6 — İKİNCİ TUR (TƏHLÜKƏSİZLİK ÜÇÜN)
===============================================================================
Faza 3-ü TAM TƏKRAR et (bütün fayllar, bütün funksiyalar) — bu dəfə
YALNIZ "🔴 FƏRQLİ" NƏTİCƏ QALMAMALIDIR. Əgər hələ fərq tapılırsa,
Faza 4-5-i o fərqlər üçün TƏKRARLA.

**DAYAN, ikinci turun nəticəsini göstər — "0 fərq" olana qədər bu
dövrəni təkrarla.**

===============================================================================
FAZA 7 — DAVRANIŞ TESTİ (SON TƏSDIQ)
===============================================================================
Sadəcə kodun "oxşar" olması kifayət deyil — REAL davranış eyni olmalıdır:

1. Python versiyasını (əgər hələ işə salına bilirsə) VƏ C# versiyasını
   EYNİ ssenari ilə sına (məs. eyni PIN, eyni cərimə-hesablama girişi).
2. Nəticələr EYNİDİRMİ? (rəqəmlər, mətn-mesajlar, vəziyyət-keçidləri)
3. Fərq tapsan, kök-səbəbi (çox güman Faza 3-də gözdən qaçmış bir
   detal) tap və düzəlt.

**DAYAN, davranış-test nəticələrini göstər.**

===============================================================================
YEKUN
===============================================================================
1. `dotnet test` — HAMISI keçsin.
2. Faza 1-dəki fayl-sayı ilə YEKUN vəziyyəti müqayisə et (heç bir
   Python faylı "unudulmayıb").
3. `git tag reconciliation-complete-v1` ilə commit et.
4. Aydın YEKUN: "Python-un [N] faylı, [M] funksiyası — C# ilə TAM
   uyğunlaşdırıldı, 2 tur təsdiqləndi, davranış-testi keçdi."

QAYDA: Faza 3-dən sonra MÜTLƏQ DAYAN (Faza 4) — mənim təsdiqim
olmadan HEÇ NƏ düzəltmə. Bu, əvvəlki cəhdlərdən FƏRQLİ olaraq,
NƏZARƏTLİ bir prosesdir.
