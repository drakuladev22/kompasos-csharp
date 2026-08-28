# CSHARP-8: V2-NİN QALAN FUNKSİYALARI, TAM QA, PAKETLƏMƏ, TƏHVİL

CSHARP-7 tamamlandıqdan sonra. Son fazadır — bütün V2 funksiyaları,
tam QA, və müştəriyə təhvil-qərarı.

===============================================================================
FAZA 1 — QALAN V2 FUNKSİYALARI
===============================================================================
SPEC-in V2 backlog-undan HƏLƏ tamamlanmayanları əlavə et:

**Analitika (Benchmark Dashboard genişləndirməsi):**
- Mağaza-üzrə xərc-mərkəzi (overtime+bonus cəmi)
- Duplicate-işçi aşkarlaması (üz-embedding oxşarlığı ilə)
- Kamera Operatoru performans-izləməsi
- İş-yükü ədalətliliyi göstəricisi (ROOT-parametr: əhəmiyyətli fərq həddi)
- MaterialDesign Card + Chart (`dotnet add package LiveChartsCore.SkiaSharpView.WPF`)

**Frauda (İki-nəfərlik collusion aşkarlaması):**
- Davranış-cütü korrelyasiyası (ROOT-parametr: korrelyasiya həddi)
- Exception Engine-ə "davranış-cütü" tipli yeni qeyd

**Canary Rollout + Rollback:**
- Vendor Konsolundan "bu versiyanı YALNIZ seçilmiş tenant-lara göndər"
- Əvvəlki versiyaya geri-qayıtma düyməsi

**Əlçatanlıq (Accessibility):**
- Tab-naviqasiyası (admin-ekranların HAMISI klaviatura ilə tam idarə)
- `AutomationProperties.Name` hər interaktiv elementə

**DAYAN, hansı V2 maddələrinin tamamlandığını siyahı kimi göstər.**

===============================================================================
FAZA 2 — TAM FUNKSİONAL QA
===============================================================================
1. BÜTÜN ekranların (48+) siyahısını çıxar.
2. HƏR ekranı real aç, HƏR düymə/sahə sına (uğurlu + səhv-input +
   icazəsiz-çıxış).
3. BAŞDAN-SONA ssenarilər:
   - First-Run Wizard → Root yarat → mağaza əlavə et
   - PIN → Face Control → Morning Check-in → STEP1/2/3 → Şift Sonlandır
   - Admin: işçi yarat → icazə ver → işçi öz işini görür
   - Camera Op: queue → təsdiq/rədd
   - HR: Gündəlik Tabel → export
   - Dəstək chat: Daxili/Texniki → status-dövrəsi
   - Vendor: tenant-a bağlan → qayıt → başqa tenant-a keç

Tapılan HƏR bug-ı DƏRHAL düzəlt.
**Hər 8 ekrandan bir QISA status, DAYANMA.**

===============================================================================
FAZA 3 — SÜRƏT VƏ SABİTLİK
===============================================================================
**Sürət hədəfləri (SPEC-dən öyrənilmiş dərslər):**
- Splash → Dashboard: <3san
- Login: <2san
- Düymə-klik: <200ms (millisaniyələr, 10-15san DEYİL)
- Scroll: ani (<50ms)
- Face Control doğrulama: <3san

**Thread-təhlükəsizlik sınaqları (SPEC Faza 12-nin dərsləri):**
- Kamera-thread eyni anda yalnız bir yerə bağlıdır
- Enrollment 10+ dəfə ardıcıl — SIFIR çökmə
- 20+ dəqiqəlik davamlı istifadə — SIFIR "Not Responding"

Tapılan hər yavaşlığı düzəlt, ölçülü nəticə göstər.
**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 4 — TƏHLÜKƏSİZLİK (SPEC FAZA 12-DƏN)
===============================================================================
- `.exe`-də hardcode açar/token yoxdur
- RLS bütün cədvəllərdə aktivdir
- Server-tərəfi permission-yoxlama (yalnız UI-da deyil)
- Argon2id düzgün parametrlərlə (SPEC-dən)
- SQL-injection yoxdur (EF Core parametrized-sorğular istifadə edir)
- face_embedding deaktiv işçidən silinir (GDPR)
- Audit-log HAMISI üçün (server vaxtı ilə)

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 5 — SON PAKET VƏ SETUP
===============================================================================
1. `dotnet publish -r win-x64 --self-contained -c Release`
2. Inno Setup ilə Setup.exe yarat
3. Təmiz bir PC-də quraşdır, tam sına:
   - Masaüstündə YALNIZ qısayol
   - `C:\Program Files\KompasOS\` — proqram
   - `C:\ProgramData\KompasOS\` — config/log
   - Açılma vaxtı <3san
4. `docs/build_and_release.md` yenilə (C#-a uyğun addımlar)

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 5B — ÇOX-DİL DƏSTƏYİ (AZƏRBAYCAN + RUS + İNGİLİS)
===============================================================================
WPF-in `.resx` lokalizasiya sistemindən istifadə et:

**Fayl strukturu:**
```
KompasOS.UI/Resources/Localization/
  Strings.az.resx    ← Azərbaycan (əsas dil, TAM doldurulur)
  Strings.ru.resx    ← Rus (TAM doldurulur)
  Strings.en.resx    ← İngilis (TAM doldurulur)
```

**Tətbiq qaydaları:**
1. Kodda/XAML-də HEÇ BİR hardcode mətn QALMAMALIDIR — HAMISI `.resx`-ə
   köçür. Bütün ekranları tara, hardcode mətn tapan yerdə `.resx`-ə əlavə et.
2. XAML-də istifadə:
   ```xml
   xmlns:res="clr-namespace:KompasOS.UI.Resources.Localization"
   <Button Content="{x:Static res:Strings.LoginButton}"/>
   ```
3. ROOT panelinin "Sistem & Lisenziya" tabına **"İnterfeys dili"** seçimi
   əlavə et (Azərbaycan / Русский / English). Seçim dəyişəndə proqram
   yenidən açılmadan interfeys yenilənsin (`ResourceDictionary` hot-swap).
4. Seçilən dil `system_limits`-də `ui_language` kimi saxlanır.
5. Tarix/vaxt formatları da dil-uyğun olsun:
   - Azərbaycan: `dd.MM.yyyy`
   - Rus: `dd.MM.yyyy`
   - İngilis: `MM/dd/yyyy`

**Üç dil eyni anda TAM DOLDURULUR** — heç biri "sonra" saxlanılmır.
Əgər bir mətni rus/ingiliscə necə deyəcəyini bilmirsənsə, professional
tərcümə istifadə et (DeepL API və ya ekvivalent), "TODO" kimi buraxma.

**DAYAN, nəticəni göstər (hər dildə 5 nümunə mətn cütü).**


YEKUN HESABAT:
- Neçə ekran/funksiya tamamlandı (SPEC-in TAM siyahısı ilə müqayisə)
- Sürət: konkret ölçülmüş rəqəmlər
- Sabitlik: donma/çökmə sıfırdırmı?
- Təhlükəsizlik: SPEC Faza 12-nin bütün tövsiyələri tətbiq olunubmu?

Git-də "v1.0-csharp" tag-i ilə commit et.

**AYDIM QƏRAR:**
"✅ KompasOS C# versiyası müştəriyə TƏHVİL VERİLMƏYƏ HAZIRDIR" —
VƏ YA hələ nəyin qaldığını dəqiq siyahıla.

QAYDA: Hər fazadan sonra DAYAN, mən "davam et" deməyincə keçmə.
