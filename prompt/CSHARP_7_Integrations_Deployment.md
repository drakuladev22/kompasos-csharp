# CSHARP-7: İNTEQRASİYALAR — TELEGRAM, 1C, GOOGLE DRIVE, WEBHOOK, DEPLOYMENT

CSHARP-6 tamamlandıqdan sonra. Mənbə-həqiqət: SPEC Faza 7 (İnteqrasiyalar).

===============================================================================
FAZA 1 — TELEGRAM DƏSTƏK CHAT-İ
===============================================================================
`TelegramBotService.cs` (`dotnet add package Telegram.Bot`):
- Bot token + Chat ID → Supabase `telegram_config` cədvəlindən oxunur
  (KODDA HARDCODE DEYİL, ROOT-panel-dən idarə edilir)
- YALNIZ "Texniki Dəstək" tipli mesajlar Telegram-a gedir
- Mesaj formatı (SPEC-dən): filial, işçi adı, vəzifə, server vaxtı, `#msg_XXXX`
- Reply mexanizmi: `#msg_XXXX`-ə reply → düzgün işçiyə çatır
- Polling (webhook deyil — kiosk-mühitdə daha sadə, port-açmaq lazım yox)
- Status-dövrəsi: Açıq → Gözləmədə → Həll Olundu → Bağlandı
- Filtrlər: status, filial, vəzifə, tarix-aralığı, axtarış (kombinə işləyir)
- ROOT-panel-dən: `[Test Mesajı Göndər]`, `[Botu Dəyiş]`

`SupportCenterView.xaml` — iki-panelli (söhbət-siyahısı + seçilmiş söhbət),
MaterialDesign ilə.

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 2 — 1C CONNECTOR (PLUGGABLE, 3 TİP)
===============================================================================
Strategy Pattern:
```csharp
public interface IOneCConnector
{
    Task SyncSalesPointsAsync(Guid tenantId);
}

public class HttpOneCConnector : IOneCConnector { }   // HTTP/OData
public class ComOneCConnector : IOneCConnector { }    // COM
public class FileExchangeConnector : IOneCConnector { } // Fayl mübadiləsi
```

ROOT-panel-dən seçilən tip `system_limits`-də saxlanılır.
YALNIZ mövcud bal/satış-sinxronizasiyası — YENİ bağlantı nöqtəsi AÇILMIR
(SPEC-dəki 1C-SINIRI).

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 3 — GOOGLE DRIVE İNTEQRASİYASI
===============================================================================
`GoogleDriveService.cs` (`dotnet add package Google.Apis.Drive.v3`):
- OAuth2 Desktop App tipi (WPF üçün düzgün)
- Client ID + Secret: Supabase `google_config` cədvəlindən (ROOT-dan idarə)
- Cərimə-şəkillərinin yüklənməsi (Drive-a) + mövcud-qaldıqda görüntülənmə
- Köhnə hesab arxivlənir, yenisi qoşulduqda
- Offline-bufer: Drive qoşulmasa, şəkillər lokal gözləyir, çökmür

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 4 — WEBHOOK REJİSTRİ (V2-DƏN)
===============================================================================
`WebhookRegistryService.cs` (V2-nin "API/Webhook genişlənmə səthi"):
- `webhook_endpoints` Supabase cədvəli: hadisə-tipi, URL, aktiv/deaktiv
- ROOT-panel-dən idarə edilir
- Hadisə baş verəndə (məs. yeni cərimə, işçi köçürməsi) aktiv
  webhook-lara `HttpClient` ilə POST
- Sürət-limiti (ROOT-parametr: `webhook_rate_limit_per_minute`)
- Hər çağırış audit-log-a yazılır

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 5 — DEPLOYMENT (SETUP, CODE-SİGNİNG)
===============================================================================
`installer/KompasOS.iss` (Inno Setup — eyni Python-dakı kimi):
- `--self-contained` publish (`dotnet publish -r win-x64 --self-contained`)
- `C:\Program Files\KompasOS\` — proqram faylları
- `C:\ProgramData\KompasOS\` — config, log
- Masaüstündə YALNIZ qısayol
- Uninstaller

`kompasos.config` — AES-256 şifrəli (BouncyCastle ilə), Python-dakı
Fernet-ekvivalenti.

**Code-signing:** yer ayrılır (sertifikat hazır olanda `signtool` ilə).

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 6 — TESTLƏR
===============================================================================
- Telegram-da reply → düzgün işçiyə çatır
- 1C-connector-un Strategy Pattern-inin düzgün seçilməsi
- Drive qoşulmadan şəkillərin lokal gözləməsi (çökmür)
- Webhook rate-limit-in işləməsi

`dotnet test` — HAMISI KEÇSIN.
**DAYAN, nəticəni göstər.**
