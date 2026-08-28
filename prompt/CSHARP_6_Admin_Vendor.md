# CSHARP-6: ADMİN PANELİ, ROOT CONTROL CENTER, 232 PARAMETR, VENDOR KONSOLU

CSHARP-5 tamamlandıqdan sonra. Mənbə-həqiqət: SPEC Faza 6 (ROOT-parametrlər),
Faza 7 (inteqrasiyalar-vendor hissəsi), Faza 4 (admin ekranları).

===============================================================================
FAZA 1 — ROOT CONTROL CENTER (SADƏLƏŞDİRİLMİŞ — ~25 REAL PARAMETR)
===============================================================================
Əvvəlki Python versiyasında 232 parametr var idi — bunların 200-dən çoxu
texniki idi (thread sayı, timeout, batch ölçüsü). Bu parametrlər KOD-DA
SABİT qalır, ROOT panelindən idarə OLUNMUR.

ROOT panelindən idarə OLUNAN parametrlər — YALNIZ bunlar
(`system_limits` Supabase cədvəlindən oxunur, kodda hardcode edilmir):

**Vaxt & Giriş:**
- `late_arrival_threshold_minutes` — gec-gəlmə həddi (dəqiqə)
- `pin_max_attempts` — PIN kilidlənmə cəhd-sayı
- `pin_lockout_duration_minutes` — kilidlənmə müddəti
- `shift_start_time`, `shift_end_time` — standart şift saatları
- `lunch_break_minutes`, `tea_break_minutes` — fasilə müddətləri
- `shift_auto_close_hours` — unudulmuş şift avtomatik-bağlanma

**Cərimə:**
- `late_fine_percentage` — gecikmə cərimə faizi (maaşdan %)
- `max_monthly_fine_percentage` — maksimum aylıq cərimə həddi
- `auto_fine_triggers` — avtomatik cərimə yaradan pozuntu tipləri (JSON-siyahı)

**Üz-tanıma:**
- `face_quality_threshold` — doğrulama keyfiyyət-həddi (0.0-1.0)
- `face_daily_fail_limit` — gündəlik uğursuz cəhd limiti
- `face_data_retention_days` — üz-datasının saxlama müddəti (GDPR)

**Sistem funksiyaları (aktiv/deaktiv toggle-lar):**
- `sales_points_enabled` — satış xalı sistemi
- `google_drive_enabled` — Google Drive bağlantısı
- `telegram_notifications_enabled` + `telegram_bot_token` + `telegram_chat_id`
- `one_c_connector_type` — 1C connector tipi (HTTP/COM/File)
- `one_c_sync_interval_minutes`

**Lisenziya & Cihaz:**
- `max_devices_per_tenant` — maksimum cihaz sayı
- `subscription_start_date`

`RootControlCenterView.xaml` — MaterialDesign Tab ilə 4 bölmə:
**"Vaxt & Giriş"** | **"Cərimə"** | **"Üz-tanıma"** | **"Sistem & Lisenziya"**

Hər parametr-dəyişikliyi `audit_log`-a yazılır (kim, nə dəyişdi, əvvəl/sonra).

**DAYAN, tab-strukturunu göstər (parametr adları UI-da Azərbaycanca görünsün).**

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
