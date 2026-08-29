# CSHARP-COMPLETE-FIX: MƏNTİQ + VİZUAL UYĞUNLAŞDIRMA + BENTO/LIQUID GLASS/HAULIX DİZAYN

C# versiyasında 3 əsas problem var:
1. DB-yə qoşulmadan açılır, autentifikasiya olmadan hər şey hamıya açıqdır
2. Login, Kiosk məntiqi Python versiyasına oxşamır
3. Dizayn sistemi yoxdur — Bento Grid + Liquid Glass + Haulix Lojistik
   stilini tətbiq etmək lazımdır

Bu 3-ü BİR promptda həll edirik. ARDICIILIQ MƏCBURİDİR:
Hissə 1 (məntiq) → Hissə 2 (Python vizual uyğunlaşdırma) → Hissə 3 (dizayn sistemi)

===============================================================================
MƏNBƏ-HƏQİQƏT FİLAYLARI (HAMISI OX)
===============================================================================
1. `github.com/drakuladev22/kompas` — Python repo-su (birbaşa oxu)
   XÜSUSİLƏ: `src/presentation/screens/`, `src/application/use_cases/auth/`,
   `src/infrastructure/persistence/`, `CLAUDE.md`, `design_reference/`,
   `theme/tokens.py`
2. `docs/KOMPASOS_FULL_SPEC_EXTRACTED.md` — tam spesifikasiya

===============================================================================
🔴 HİSSƏ 1 — KRİTİK MƏNTİQ XƏTALARININ DÜZƏLİŞİ
===============================================================================

--- FAZA 1 — DB QOŞULMASI VƏ BAŞLANĞIC AXINİ ---

PROBLEM: Tətbiq açılır, DB-yə qoşulmadan bütün funksiyalar hamıya açıqdır.

TAPŞIRIQ — bu MƏCBURI ardıcıllığı tətbiq et:

```
Tətbiq başladı
    ↓
kompasos.config VARMI? (C:\ProgramData\KompasOS\)
    ├── YOX → "Sistem qurulmayıb" ekranı (Ctrl+Shift+K bərpa)
    └── VAR → config-i şifrəsizləşdir (BouncyCastle AES)
            ↓
        Supabase-ə qoşul → check_license_status RPC
            ├── UĞURSUZ → "Bağlantı xətası" ekranı
            └── UĞURLU → Lisenziya aktivdirmi?
                    ├── XEYİR → "Lisenziya bitib" ekranı
                    └── BƏLİ → Login ekranı
                                ↓
                            Rol müəyyənləşdi
                                ↓
                            HƏMIN ROLA UYĞUN ekran
```

HEÇ BİR ekran bu axından KƏNARDA açıla bilməz. NavigationService-ə
"auth guard" əlavə et — autentifikasiya olmadan HEÇ BİR View açılmasın.

**DAYAN, startup axınının kodunu göstər.**

--- FAZA 2 — ROL-ƏSASLI EKRAN İDARƏETMƏSİ ---

PROBLEM: Bütün funksiyalar hamıya açıqdır.

1. NavigationService-ə `[RequirePermission]` attribute əlavə et.
2. HƏR View/ViewModel üçün SPEC Faza 2-dəki icazəyə uyğun:
   - Root → hər şeyə giriş
   - CEO → öz tenant-ının hər şeyinə
   - Admin → mağaza-səviyyəsi idarəetmə
   - HR_Admin → HR funksiyaları
   - StoreManger → öz mağazası
   - CameraOperator → yalnız kamera paneli
   - Seller → YALNIZ kiosk ekranı
3. İcazəsiz ekrana keçid → Login-ə yönləndir + mesaj.
4. NavigationMenu-dan icazəsiz maddələr GÖRÜNMƏZ (disabled deyil).

**DAYAN, nəticəni göstər.**

--- FAZA 3 — KİOSK MƏNTİQİ ---

Python repo-sundan `src/presentation/screens/group_a.py` VƏ
`src/application/use_cases/auth/` oxu. C#-da EYNI axını tətbiq et:

1. Seller daxil olduqda YALNIZ Kiosk View açılır.
2. Kiosk View: PIN → Face Control → Vəziyyət maşını (5 vəziyyət).
3. Kiosk-da sidebar YOX, menyu YOX — tam-ekran, locked rejim.
4. PIN lockout məntiqi (SPEC ROOT-parametrləri ilə).
5. Face Control → InsightFace/ArcFace ONNX.

**DAYAN, nəticəni göstər.**

--- FAZA 4 — DİGƏR MƏNTİQ XƏTALARININ TAPILMASI ---

Python `src/application/use_cases/` ilə C# versiyasını müqayisə et.
HƏR use case üçün cədvəl:
[Use Case] | [Python-da] | [C#-da] | [Problem] | [Həll]

**DAYAN, tam müqayisə cədvəlini göstər. Mən "davam et" deməyincə düzəltmə.**

--- FAZA 5 — MƏNTİQ XƏTALARINI DÜZƏLT ---

Faza 4-dəki cədvəli TƏSDİQLƏDİKDƏN sonra hər xətanı Python-dakı
DƏQIQ məntiqlə düzəlt. Şübhəli halda Python kodunu istinad kimi işlət.

**DAYAN, nəticəni göstər.**

===============================================================================
🎨 HİSSƏ 2 — PYTHON VİZUAL UYĞUNLAŞDIRMA
===============================================================================
Bu hissəni YALNIZ Hissə 1 tamamlandıqdan sonra başlat.

--- FAZA 6 — PYTHON VİZUAL REFERANSININ OXUNMASI ---

1. `design_reference/` qovluğunu TAM oxu.
2. `theme/tokens.py`-dakı BÜTÜN tokenları oxu.
3. HƏR ekranın layout məntiqini (widget mövqeyi, ölçü, rəng) oxu.
4. C# versiyası ilə müqayisə:
   [Ekran] | [Python-da nə var] | [C#-da nə var] | [Fərq]

**DAYAN, müqayisə siyahısını göstər.**

===============================================================================
🖥️ HİSSƏ 3 — BENTO GRID + LIQUID GLASS + HAULIX DİZAYN SİSTEMİ
===============================================================================
Bu hissəni YALNIZ Hissə 2 tamamlandıqdan sonra başlat.

--- FAZA 7 — DİZAYN DİLLƏRİNİN TƏNİMİ VƏ QƏRAR MATRİSİ ---

AGENT hər ekran üçün hansı dizayn dilinin uyğun olduğunu ÖZÜ qərar
verir. Aşağıdakı prinsiplərə görə:

**BENTO GRID** — məlumat-ağır dashboard ekranları:
- Ana Dashboard (CEO/Admin), Benchmark Dashboard, Kamera Dashboard, HR
  Hesabatlar — müxtəlif ölçülü məlumat kartları
- Kart ölçüləri: Micro(1×1), Small(1×1), Medium(2×1), Wide(3×1),
  Large(2×2), Hero(3×2) — 8px şəbəkəsinə görə

**LIQUID GLASS** — ikinci plan, az-yenilənən elementlər:
- Modal/dialog (PIN giriş, təsdiq), Bildirim paneli, Kiosk chat widget,
  Sidebar, Toast bildirişlər
- ⚠️ Real-vaxt yenilənən elementlərə (saat, canlı data) YOXA
- 45 FPS-dən aşağı düşərsə: blur söndür, solid rəngə keç (avtomatik)

**HAULIX LOJİSTİK STİLİ** — operativ iş ekranları:
- İşçi siyahısı, Shift Matrix, Camera Queue, Exception Engine,
  Mağaza Audit — sıx məlumat, rəng-kodlanmış statuslar
- Status rəngləri: Aktiv=#22C55E, Diqqət=#F59E0B, Problem=#EF4444,
  Gözləmə=#6B7280, Məlumat=#3B82F6

HƏR 48+ ekran üçün matris doldur:
| Ekran | Əsas stil | Bento? | Liquid? | Haulix? | Səbəb |

**DAYAN, tam matrixi göstər.**

--- FAZA 8 — KOMPONENT KİTABXANASININ QURULMASI ---

`KompasOS.UI/Controls/` qovluğunda:

**BentoGrid/**
```csharp
BentoGrid.cs      ← custom WPF Panel (row/column span dəstəyi)
BentoCard.cs      ← ContentControl, CardSize enum ilə
BentoAnimations.cs ← staggered yükləmə (50ms arayla)
```

**LiquidGlass/**
```xml
GlassModal.xaml   ← blur + translucent modal
GlassPanel.xaml   ← yarı-şəffaf panel
GlassToast.xaml   ← bildiriş (3sn, sağ-alt)
GlassFloat.xaml   ← üzmə widget
```

```xml
<!-- Dark rejim -->
GlassBackground: #1A0B1D3A | GlassBorder: #330B1D3A
GlassBlur: BlurRadius=24   | GlassHighlight: #20FFFFFF
<!-- Light rejim -->
GlassBackground: #CCF5F5F7 | GlassBorder: #40000000
```

**HaulixShell/**
```xml
AppHeader.xaml    ← 56px: logo + axtarış + bildiriş + avatar
AppSidebar.xaml   ← collapsible (240px↔64px, 200ms CubicEaseInOut)
AppStatusBar.xaml ← 32px: server saatı + tenant + DB statusu
StatusBadge.xaml  ← rəng-kodlanmış vəziyyət badge-i
TrendBadge.xaml   ← ↑↓ ox + faiz
CountBadge.xaml   ← rəqəm badge-i (bildiriş sayı)
```

**ANİMASİYA SİSTEMİ:**
- Ekran keçidi: Fade+Slide, 180ms, CubicEaseOut
- Bento kart yüklənməsi: staggered, 50ms arayla
- Düymə hover: scale(1.02) + rəng, 100ms
- Kart hover: kölgə + translateY(-2px), 150ms
- Modal açılışı: blur+opacity, 200ms

**DAYAN, hər komponentin boş demo-sunu göstər.**

--- FAZA 9 — EKRAN-BE-EKRAN TƏTBİQ ---

Faza 7-dəki matrisin ardıcıllığına görə HƏR ekranı yenidən qur.
Əvvəlcə: Ana Dashboard → Kiosk → HR → Admin → Root → Vendor → qalanlar.

**HƏR ekran üçün:**
1. XAML-i yenidən qur (Hissə 2-nin Python uyğunlaşdırmasını da nəzərə al)
2. ViewModel-ə toxunma (məntiq Hissə 1-də düzəldilib)
3. Dark + Light skrinşot
4. Agent dizayn qərarını bir cümlə ilə izah edir
5. Animasiyaları əlavə et

**DAYAN, HƏR EKRANDAN SONRA skrinşot göstər.**

--- FAZA 10 — PERFORMANS VƏ YEKUN TƏSDİQ ---

1. HƏR ekranın FPS-ini ölç (hədəf: 60FPS, minimum: 45FPS).
2. 45 FPS-dən aşağı: blur söndür, avtomatik solid rəngə keç.
3. DataGrid virtual rendering aktiv (VirtualizingPanel).
4. Startup axını: config YOX → bərpa ✓, config VAR → login ✓
5. Seller → yalnız kiosk ✓, Admin → tam panel ✓
6. `dotnet test` — HAMISI KEÇSIN ✓
7. `git tag design-complete-v1` ilə commit et ✓

**DAYAN, FPS cədvəlini + yekun nəticəni göstər.**

QAYDA: Hər fazadan sonra DAYAN. Hissə 2-yə Hissə 1 bitmədən,
Hissə 3-ə Hissə 2 bitmədən KEÇMƏ. AGENT dizayn qərarlarını ÖZÜ verir,
amma hər qərarını bir cümlə ilə izah edir.
