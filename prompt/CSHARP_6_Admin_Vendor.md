# CSHARP-6: ADMİN PANELİ, ROOT CONTROL CENTER, 232 PARAMETR, VENDOR KONSOLU

CSHARP-5 tamamlandıqdan sonra. Mənbə-həqiqət: SPEC Faza 6 (ROOT-parametrlər),
Faza 7 (inteqrasiyalar-vendor hissəsi), Faza 4 (admin ekranları).

===============================================================================
FAZA 1 — ROOT CONTROL CENTER (232 PARAMETRİN HAMISI)
===============================================================================
SPEC Faza 6-dakı BÜTÜN 232 ROOT-parametri `SystemLimitsService.cs`-ə
yüklə — bunlar `system_limits` Supabase cədvəlindən oxunur, KODDA
HARDCODE EDİLMİR.

`RootControlCenterView.xaml` — MaterialDesign Tab ilə bölmələrə bölünmüş:
- **Vaxt & Davamiyyət:** PIN-lockout, gecikmə-həddi, şift-taymaut...
- **Face Control:** keyfiyyət-həddi, gün-limiti, sürət-monitorinqi...
- **Cərimə & Mükafat:** max cərimə %, bonus-bal qaydaları...
- **Bildirişlər:** Telegram-rejimi, heartbeat-intervalı...
- **Təhlükəsizlik:** session-müddəti, rate-limit dəyərləri...
- **Sistem:** offline-bufer-həddi, data-saxlama-müddəti...

Hər parametr-dəyişikliyi DƏRHAL `audit_log`-a yazılır (kim, nə dəyişdi,
nə vaxt).

**DAYAN, tab-strukturunu göstər (bölmə adları + neçə parametr hər birindədir).**

===============================================================================
FAZA 2 — GİZLİ BƏRPA EKRANI (CTRL+SHIFT+K)
===============================================================================
`RecoveryView.xaml` — hər vizual ipucu OLMADAN açılan gizli ekran:

**Bölmə 1 (müştəri görür):**
- Aydın mesaj + `[Yenidən Cəhd Et]` + dəstək əlaqəsi

**Bölmə 2 (Ctrl+Shift+K, Root üçün):**
- Tenant ID, Supabase URL, Anon Açarı
- `[Bağlantını Test Et]` — KONKRET xəta mesajları
- `[Cədvəlləri Yoxla]` — `information_schema` sorğusu
- `[Bazanı Avtomatik Qur]` — service_role açarı MÜVƏQQƏTİ soruşur,
  RAM-da saxlayır, miqrasiyaları tətbiq edir, YADDA SAXLAMADAN ATAR
- `[Log Faylını Aç]`, `[Config Qovluğunu Aç]`

Yalnız Root-a açılır (konfiqurasiya olunmuş rejimdə).

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 3 — VENDOR KONSOLU VƏ TENANT KEÇİDİ
===============================================================================
`VendorConsoleView.xaml`:
- Bütün tenant-ların siyahısı (mərkəzi vendor-DB-dən canlı)
- Hər tenant: status (Aktiv/Deaktiv), ödəniş-tarixi, `[Bağlan]`, `[Deaktiv Et]`
- Header-də sürətli tenant-keçid dropdown-u (VENDOR-3 promptu)
- Audit: hər keçid, həm mərkəzi, həm tenant-ın öz log-una yazılır

**Mütləq: config-faylsız açılış → Login → Vendor-hesabı → Vendor Konsolu**
(config OLMADAN vendor-hesabı daxil olanda, Vendor Konsolu açılmalıdır)

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 4 — CİHAZ QEYDİYYATI VƏ LİSENZİYA
===============================================================================
`DeviceRegistrationService.cs`:
- UUID-əsaslı cihaz-tanıma (IP-əsaslı DEYİL)
- PENDING_APPROVAL → Admin təsdiqi → store-a təyin
- ROOT-parametr: `max_devices_per_tenant`
- `check_license_status` RPC-si (mərkəzi vendor-DB-ə hər açılışda)
- Lisenziya bitəndə aydın "deaktiv" ekranı

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 5 — OTOMATİK ONBOARDING SKRİPTİ (C#-DA)
===============================================================================
`scripts/OnboardNewTenant.cs` (CLI tool, `dotnet run`-la işlədilir):
- İnteraktiv sual-cavab (şirkət adı, Supabase ref, parol, anon açar)
- Vendor DSN bir dəfə soruşulur, şifrəli `.onboard_config`-də saxlanır
- Birbaşa bağlantı formatı: `Host=db.<ref>.supabase.co` (region-asılı yox)
- Miqrasiyaları tətbiq edir, seed data yükləyir, config yaradır
- `--verify <tenant-id>` seçimi
- `switch.exe` — tenant-lar arasında keçid

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 6 — TESTLƏR
===============================================================================
- Root-dan başqa heç kimin ROOT_ONLY parametrləri dəyişdirə bilməməsi
- Vendor Konsolunun yalnız vendor-hesabı ilə açılması
- Lisenziya-bitiminin düzgün işlənməsi
- Gizli bərpa ekranının `Ctrl+Shift+K` ilə açılması, başqa yolla AÇILMAMASI

`dotnet test` — HAMISI KEÇSIN.
**DAYAN, nəticəni göstər.**
