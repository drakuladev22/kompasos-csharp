# CSHARP-LOGIN-FIX: SUPABASE QOŞULMUR + ROOT HESABI + AÇILMAYAN BÖLMƏLƏR

C# versiyasında: (1) bəzi ekranlar/bölmələr açılmır (exception), (2) Login
ekranı Supabase-ə qoşulmur, (3) Root/Developer hesabına giriş işləmir
(Python-da bu, sərbəst işləyirdi). Konkret diaqnoz et, Python-un DƏQIQ
məntiqi ilə düzəlt.

===============================================================================
QIRMIZI XƏTT
===============================================================================
Təxmin ETMƏ — hər problemi REAL exception-mətni ilə tap. Python-dakı
autentifikasiya axınını (`src/application/use_cases/auth/`,
`src/infrastructure/persistence/`) MƏNBƏ kimi işlət.

===============================================================================
FAZA 0 — AGENT
===============================================================================
--- csharp-diagnostics-engineer ---
---
name: csharp-diagnostics-engineer
description: C# tətbiqinin başlanğıc/autentifikasiya axınını Python
  versiyası ilə müqayisəli şəkildə diaqnoz edir, real exception-lardan
  kök-səbəbi tapır.
tools: Read, Write, Edit, Bash, Grep, Glob
permissionMode: default
model: opus
---
Sən Senior .NET Debugging Engineer-sən. "Bəlkə budur" demə — hər
addımı FAKTİKİ İCRA EDİB, real exception/stack-trace gör. Python-un
NƏ ETDİYİNİ, C#-ın NƏ ETDİYİNİ YAN-YANA müqayisə et.

`/agents` ilə təsdiqlə, FAZA 1-ə keç.

===============================================================================
FAZA 1 — SUPABASE BAĞLANTISININ DƏQIQ SƏBƏBİ
===============================================================================
1. `SupabaseService`/`ISupabaseClient` konfiqurasiyasının HARADAN
   oxunduğunu tap (`kompasos.config`-dən URL+açar necə gəlir?).
2. Bağlantı-cəhdinə TAM try/catch əlavə et (müvəqqəti, diaqnostik) —
   real exception-un TAM mətnini (`.Message`, `.InnerException`,
   stack-trace) konsola/log-a yaz.
3. Real işə sal, Login ekranına qədər gəl — konsol-çıxışını TAM göstər.
4. Python versiyasında (`src/infrastructure/persistence/`) eyni
   bağlantı necə qurulur — YAN-YANA müqayisə et: URL-format, açar-
   oxunma üsulu, `Fernet`/`AES` şifrə açma məntiqi EYNİDİRMİ?

**DAYAN, real exception-mətnini VƏ Python-C# müqayisəsini göstər.**

===============================================================================
FAZA 2 — ROOT/DEVELOPER HESABINA GİRİŞ
===============================================================================
1. Python-da Root/Developer hesabına necə daxil olunurdu — `src/
   application/use_cases/auth/` və `src/presentation/screens/` (Login
   ekranı) kodunu TAM oxu, DƏQIQ axını çıxar (config OLMADAN necə
   Login açılır, vendor-hesabı necə TANINIR).
2. C#-dakı EYNİ axını tap — `LoginViewModel`/`AuthUseCase`.
3. YAN-YANA MÜQAYİSƏ: Python-da "config yoxdursa, Login göstər, vendor-
   hesabı ilə daxil olsun" məntiqi C#-da VARMI, DÜZGÜNDÜRMÜ?
4. Real sına: Root/Developer məlumatları ilə daxil olmağa cəhd et,
   TAM exception-mətnini göstər.

**DAYAN, Python-C# müqayisəsini VƏ real xəta-mətnini göstər.**

===============================================================================
FAZA 3 — AÇILMAYAN BÖLMƏLƏRİN TAPILMASI
===============================================================================
1. Tətbiqdəki BÜTÜN naviqasiya-maddələrini (sidebar) sadala.
2. HƏR birinə real klik et, açılır, ya açılmır — QEYD ET.
3. Açılmayan HƏR bölmə üçün TAM exception-mətnini (stack-trace daxil)
   tut.
4. Bu exception-ların ORTAQ bir səbəbi varmı (məs. hamısı eyni bir DI-
   servisi çağırır, o servis düzgün qeydiyyatdan keçməyib)?

**DAYAN, açılan/açılmayan bölmələrin CƏDVƏLİNİ göstər (hər açılmayanın
exception-mətni ilə).**

===============================================================================
FAZA 4 — KÖK-SƏBƏBİ DÜZƏLT (SORUŞMADAN DAVAM ET)
===============================================================================
Faza 1-3-dən tapılan HƏR problemi, Python-un DƏQIQ məntiqini əsas
götürərək düzəlt:
- Supabase-bağlantı-konfiqurasiyası səhvdirsə: Python-dakı format/
  şifrə-açma məntiqini DƏQIQ köçür.
- Root/Developer-giriş axını səhvdirsə: Python-dakı "config-siz →
  Login → vendor-hesabı → Vendor Konsolu" axınını DƏQIQ tətbiq et.
- Açılmayan bölmələr DI-registration səhvindən irəli gəlirsə: hər
  servisin `IServiceCollection`-da düzgün qeydiyyatdan keçdiyini
  təsdiqlə.

Hər düzəlişdən sonra EYNİ ssenarini YENİDƏN sına.

===============================================================================
FAZA 5 — TAM TƏSDİQ
===============================================================================
1. Login ekranı → Supabase-ə uğurla qoşulur (real bağlantı-testi).
2. Root/Developer hesabı ilə daxil olma → uğurlu, Vendor Konsolu/
   müvafiq panel açılır.
3. BÜTÜN naviqasiya-maddələrinə klik → HAMISI açılır, exception yoxdur.
4. Adi tenant-hesabı ilə də sına (Root-dan başqa) — bu da işləyir.
5. `dotnet test` — hamısı keçir.
6. Müvəqqəti diaqnostik try/catch-ləri (Faza 1) sil və ya DEBUG-
   bayraqla gizli et.
7. `git diff --stat`.

**DAYAN, tam nəticəni göstər.**

QAYDA: Faza 1-3-ü bitirdikdən sonra DAYAN, real exception-mətnlərini
göstər — bunlar mənim üçün ən vacib məlumatdır. SONRA Faza 4-5-ə
soruşmadan davam et.
