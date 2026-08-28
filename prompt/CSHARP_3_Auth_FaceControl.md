# CSHARP-3: AUTENTİFİKASİYA — PIN, 2FA, FACE CONTROL, SESSİYA

CSHARP-2 tamamlandıqdan sonra. Mənbə-həqiqət: SPEC Faza 3 (Face Control
18 anti-fraud bənd daxil) + Faza 12 (concurrency-qeydlər).

===============================================================================
QIRMIZI XƏTT
===============================================================================
Face Control üçün kamera-obyektini YALNIZ BİR sapda (dedicated thread)
idarə et — SPEC Faza 12-dəki "use-after-free" dərsini UNUTMA.

===============================================================================
FAZA 1 — PIN AUTENTİFİKASİYASI
===============================================================================
`KompasOS.Core/UseCases/Auth/PinAuthUseCase.cs`:
- Argon2id ilə hash-yoxlama (`dotnet add package Isopoh.Cryptography.Argon2`)
- Lockout məntiqi: **ROOT PARAMETRİ** (SPEC-dən `system_limits`-dən
  oxunan): `pin_max_attempts`, `pin_lockout_duration_minutes`
- 2FA TOTP-yoxlama (əgər aktivdirsə) (`dotnet add package Otp.NET`)
- Bütün autentifikasiya-hadisələri `audit_log`-a yazılır

WPF-də `PinInputView.xaml` — MaterialDesign `NumericTextBox`-ları ilə,
animasiyalı (uğursuz-cəhddə tərpənmə-animasiyası)

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 2 — FACE CONTROL (THREAD-TƏHLÜKƏSİZ, YÜKSƏK DƏQİQLİK)
===============================================================================
**Model seçimi — YÜKSƏK DƏQİQLİK üçün:**
- `dotnet add package Microsoft.ML.OnnxRuntime` — ONNX icra mühiti
- **RetinaFace (ONNX)** — üz-aşkarlama + alignment (dlib-dən dəqiq)
- **InsightFace ArcFace R100 (ONNX)** — 512-ölçülü embedding, LFW-də
  99.86% dəqiqlik (dlib-in ~99.38%-dən YÜKSƏKDİR)
- ONNX modelləri `assets/models/` qovluğunda, `.exe` ilə birlikdə paketlənir

**SPEC Faza 12-dəki kritik dərsi tətbiq et:**
Kamera-obyekti (`VideoCapture`) YALNIZ bir `Task` (dedicated thread) içindən
istifadə olunur — başqa heç bir yerə REF keçirilmir.

`KompasOS.Infrastructure/FaceControl/`:
```
FaceControlService.cs      ← açıq interfeys
CameraManager.cs           ← VideoCapture, TƏK THREAD (Channel<T> ilə)
FaceEnrollmentService.cs   ← enrollment axını
FaceVerificationService.cs ← doğrulama axını
FaceEncoder.cs             ← RetinaFace+ArcFace ONNX embedding-hesablama
AntiSpoofingService.cs     ← liveness detection (CNN+LSTM, çoxlu-kadr)
```

**Thread-təhlükəsizlik:**
```csharp
// YANLISH (Python-da etdiyimiz səhv):
// var frame = await Task.Run(() => camera.Read());  // FƏRQLI THREAD

// DÜZGÜN:
private readonly Channel<CameraRequest> _requests = Channel.CreateBounded<CameraRequest>(1);
// Kamera, yalnız bir consumer-thread içindən oxuyur
```

`Channel<T>` (System.Threading.Channels) istifadə et — bu, Python-dakı
queue-pattern-inin C# ekvivalentidir, heç bir kilid tələb etmir.

**SPEC-dəki 18 anti-fraud bəndi** (çoxlu-kadr ortalama, liveliness-check,
embedding-keyfiyyət-həddi, gün-limiti, sürət-monitorinqi, eskalasiya) —
HAMISI tətbiq olunmalıdır. SPEC Faza 3-ü tam oxuyub hər bəndi işarəllə.

**DAYAN, CameraManager-in thread-modeli şəklini (diaqram-mətnlə) göstər.**

===============================================================================
FAZA 3 — ENROLLMENT AXINİ (WPF UI)
===============================================================================
`EnrollmentView.xaml` — MaterialDesign ilə:
- Canlı kamera-kadrı (`Image` + `WriteableBitmap`, UI-thread-ə
  `Dispatcher.InvokeAsync` ilə)
- Keyfiyyət-göstəricisi (progress bar, SPEC-dəki hədddən aşağıdırsa qırmızı)
- 5-kadr-ortalama (SPEC tələbi)
- Yalnız Admin/HR_Admin tərəfindən (permission-yoxlama)

**DAYAN, enrollment axınının UML-şəklini (mətnlə) göstər.**

===============================================================================
FAZA 4 — SESSİYA İDARƏETMƏSİ
===============================================================================
`KompasOS.Core/Domain/Auth/Session.cs`:
- Sessiya-tokeni (GUID, şifrəli config-faylında saxlanmır — yalnız RAM-da)
- Vendor-sessiyası maksimum müddəti (ROOT PARAMETRİ)
- Avtomatik-bitirmə (`CancellationTokenSource` ilə)
- "Remember device" (istəyə-bağlı, ROOT-parametrli)

`ISessionService` + Supabase-implementasiya.

**DAYAN, nəticəni göstər.**

===============================================================================
FAZA 5 — TESTLƏR
===============================================================================
- PIN-lockout ssenarisi (N uğursuz → kilidlənir)
- 2FA uğurlu/uğursuz
- Kamera-olmayan mühitdə (CI/test-serverdə) FaceControlService-in
  möhtəşəm deqradasiyası (çökməsin, "kamera yoxdur" xətası versin)
- Enrollment-in çox-thread-dən paralel çağırıldıqda crash verMƏMƏSİ
  (regresiya-testi, Python-dakı bug üçün)

`dotnet test` — HAMISI KEÇSIN.
**DAYAN, nəticəni göstər.**
