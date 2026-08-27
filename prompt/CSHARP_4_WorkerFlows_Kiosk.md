# CSHARP-4: İŞÇİ ANA EKRANI, MORNING CHECK-İN, STEP1/2/3, ŞİFT

CSHARP-3 tamamlandıqdan sonra. Mənbə-həqiqət: SPEC Faza 3 (biznes-məntiqi
vəziyyət-maşınları).

===============================================================================
FAZA 1 — 5-VƏZİYYƏT DÖVRƏSİ
===============================================================================
SPEC-dəki İşçi Ana Ekranı 5-vəziyyət dövrəsini `WorkerStateMachine.cs`
kimi:
```csharp
public enum WorkerState
{
    Available,      // BAŞLANGİC
    CheckingIn,     // Morning Check-in prosesindədir
    OnDuty,         // Şift aktiv
    OnLeave,        // İcazədə
    Unavailable     // Kilidli/problem
}
```
Hər vəziyyət-keçidinin SPEC-dəki DƏQIQ şərtləri (server vaxtı ilə,
ROOT-parametr-uyğunluğu ilə) tətbiq olunur.

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 2 — MORNING CHECK-İN (STEP A/B/C)
===============================================================================
SPEC-dəki STEP A/B/C axınını `MorningCheckInUseCase.cs`-də tətbiq et:
- **STEP A:** Server vaxtı yoxlaması (lokal saata ETİBAR EDILMIR)
- **STEP B:** PIN + Face Control (SPEC-dəki anti-fraud qaydaları)
- **STEP C:** Kamera Operatoru təsdiqi (Dual-Control, SPEC-dən)
- Hər addım audit-log-a yazılır (server vaxtı ilə)
- "Unudulmuş şift" edge-case (ROOT-parametr: `forgotten_shift_timeout`)

WPF-də `MorningCheckInView.xaml` — MaterialDesign stepper ilə (3 addım
vizual olaraq göstərilir, hər birinin tamamlanma-vəziyyəti).

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 3 — STEP1/STEP2/STEP3 (İCAZƏ AXINI)
===============================================================================
SPEC-dəki tam icazə-axını:
- **STEP1:** İşçi icazə istəyir (məzuniyyət, gecikmə, erkən-çıxış)
- **STEP2:** Kamera Operatoru/HR onaylayır (unified queue)
- **STEP3:** Qayıdış təsdiqi

`PermissionRequestUseCase.cs`, `PermissionApprovalUseCase.cs`,
`ReturnConfirmationUseCase.cs` — hər birinin SPEC-dəki DƏQIQ vəziyyət-
keçidləri ilə.

**Dual-Control qaydası:** `can_approve_dual_control_override` hardlock-u
burada da tətbiq olunur — SPEC Faza 2-dəki `PermissionGuard`-ı çağır.

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 4 — ŞİFT BAŞLAT/SONLANDIR
===============================================================================
- Server vaxtı ilə (lokal saata ETİBAR EDILMIR — TIME1 promptu)
- Şift-handoff qeydi (V2 backlog-dan: növbəti işçiyə açıq-tapşırıqlar)
- Overlap-müddəti (ROOT-parametr)
- "Unudulmuş şift" halı (ROOT-parametr: `shift_auto_close_hours`)

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 5 — KİOSK-MOD WPF UI
===============================================================================
`KioskMainView.xaml` — işçi tərəfindən görülən ana ekran:
- Sol-alt küncdə chat-widget (float, Telegram-a bağlanmış)
- Vəziyyət-maşınının cari vəziyyətini göstərən panel
- Sağ-üstdə server-saatı (monotonic+server_offset, SPEC TIME1)
- MaterialDesign ilə tam responsive (Snap-layout)
- "First-time use" bələdçisi (V2: 3-4 addımlı, keçilə bilən)

**DAYAN, skrinşot/maketi göstər (dark-rejim).**

===============================================================================
FAZA 6 — TESTLƏR
===============================================================================
- Vəziyyət-keçidlərinin SPEC-ə uyğunluğu (state-machine unit testlər)
- Server-vaxtı-manipulyasiyasına qarşı dayanıqlılıq (lokal saatı dəyiş,
  sistem düzgün server-vaxtına etibar etməyə davam etsin)
- Dual-Control hardlock-unun işçi/Mağaza Meneceri tərəfindən yan keçilə
  bilmədiyinin testi

`dotnet test` — HAMISI KEÇSIN.
**DAYAN, nəticəni göstər.**
