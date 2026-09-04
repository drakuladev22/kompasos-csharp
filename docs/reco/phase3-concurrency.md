# Faza 3 — Konkurrensiya auditi (senior-concurrency-reviewer)

**Tarix:** 2026-08-31
**Metod:** Yalnız KOD oxunub. `RECONCILIATION_PHASE1.md` yalnız fayl→fayl xəritəsi kimi işlədilib;
oradakı iddialar kodda təsdiqlənib. SPEC / `docs/*.md` / `RECONCILIATION_REPORT.md` istifadə edilməyib.
**Düzəliş edilməyib** — yalnız raport.

- **C# mənbəyi:** `C:\Users\Drakula\Desktop\kompasos c#\src`
- **Python mənbəyi:** `C:\Users\Drakula\Desktop\KompasOS\src`

---

## 0. Bütün raportu şərtləndirən FAKT

> `src/KompasOS.UI/App.xaml.cs:81` — `args.Handled = false;`

```csharp
DispatcherUnhandledException += (_, args) =>
{
    WriteCrash("Dispatcher.UnhandledException", args.Exception);
    args.Handled = false;      // ← proses ÖLÜR
};
```

Yəni UI thread-də tutulmayan HƏR istisna **prosesi öldürür** (crash faylı yazıldıqdan sonra).
Bu, `async void`-ları nəzəri risk olmaqdan çıxarıb **real çökmə vektoru** edir. Aşağıdakı bütün
`async void` tapıntıları bu fakt işığında qiymətləndirilib.

İkinci şərtləndirici fakt: **donma aşkarlanması yoxdur** (bax #12) — yəni bu sənəddəki
deadlock/freeze tapıntıları baş verəndə heç bir telemetriya siqnal vermir.

---

## 1. Əsas tapıntı cədvəli

| # | C# fayl:sətir | Python qarşılığı | Sual A/B | Tapıntı | Konkret nümunə (necə sınır) | Risk |
|---|---|---|---|---|---|---|
| 1 | `UI/ViewModels/Camera/CameraPickerViewModel.cs:246` + `UI/Views/Camera/CameraPickerView.xaml.cs:18` | `infrastructure/kiosk/camera.py` (`close()` sinxron, GIL altında) | **B** | **Sync-over-async DEADLOCK — determinist, yarış deyil.** `Unloaded += (_,_) => _vm.Dispose();` UI thread-də işləyir; `Dispose()` → `StopPreviewAsync().GetAwaiter().GetResult()`. `StopPreviewAsync():233` `await mgr.DisposeAsync()` **ConfigureAwait(false)-suz** → davamı `DispatcherSynchronizationContext`-ə Post olunur. UI thread `GetResult()`-də bloklanıb → davam heç vaxt işləmir. | İstifadəçi kamera seçim ekranında bir kamera seçir (preview başlayır), sonra başqa ekrana keçir → `Unloaded` → **bütün tətbiq əbədi donur**. `mgr != null` olduğu HƏR halda baş verir (yəni preview işləyəndə həmişə). `CameraManager.DisposeAsync():178` `await _worker` — worker canlı olduğu üçün ValueTask sinxron tamamlanmır, yəni await həqiqətən dayanır. | **Kritik** |
| 2 | `UI/ViewModels/KioskShellViewModel.cs:80` | `presentation/app.py::start_kiosk` (Qt signal → sinxron slot) | **A+B** | `_pinPadVm.PinCompleted += async (_, pin) => await OnPinCompletedAsync(pin);` — kompilyator `async void` yaradır. `OnPinCompletedAsync():84-138`-də **heç bir try/catch YOXDUR**, halbuki `_config.LoadAsync():86`, `_pinAuth.AuthenticateAsync():96` və `_attendance.LogAsync():118` şəbəkə/DB çağırışlarıdır. | Kioskda şəbəkə düşüb; işçi PIN yığır → `AuthenticateAsync` `NpgsqlException`/`TimeoutException` atır → `async void` → `DispatcherUnhandledException` → `Handled=false` → **kiosk terminalı çökür**. Bu, tətbiqin ən çox işlənən yoludur (hər növbədə hər işçi). Python tərəfdə eyni axın sinxron slot idi və istisna Qt tərəfindən udulurdu (çökmürdü). | **Kritik** |
| 3 | `UI/ViewModels/KioskShellViewModel.cs:170-171` | `presentation/app.py` break/logout slot-ları | **A+B** | `BreakRequested += async (_,_) => await OnBreakAsync();` və `LogoutRequested += async (_,_) => await OnLogoutAsync();` — hər ikisi `async void`. `OnBreakAsync():213-275` və `OnLogoutAsync():420-449` `try{...}finally{ _sessionGate.Release(); }` işlədir, **`catch` YOXDUR**. | Fasilə bitir, işçi PIN verir → `_attendance.LogAsync():266` DB xətası atır → `finally` semaforu buraxır, sonra istisna `async void`-dən sızır → **çökmə**. `OnBreakAsync` daxilində `TryOpenLeaveAsync`/`TryClaimReturnAsync` öz-özünə guard-lıdır, amma `LogAsync` çağırışları guard-sızdır. | **Kritik** |
| 4 | `UI/Services/ICurrentActorContext.cs:68-76,93-119` + `UI/Services/CurrentActorAmbientTenantContext.cs:33-42` | `shared/runtime.py` (❌ port edilməyib) | **B** | **Kilidsiz cross-thread auth oxunuşu.** Yazılar `lock(_lock)` altındadır (`SetAuthenticatedActor():93`, `SignOut():106`), lakin `IsAuthenticated`, `CurrentScope`, `ActorId`, `ActorRole` **kilidsiz, volatile-siz auto-property** kimi oxunur. `CurrentActorAmbientTenantContext.Current` bunları **arxa fon sapından** oxuyur (`Storage/EvidenceUploadDrainService.cs:103` → `DriveScopeFactory.CreateForCurrentTenant():195`). Üstəlik `IsAuthenticated` və `CurrentScope` **İKİ AYRI oxunuşdur** — arada atomiklik yoxdur. | Operator A tenant-ından çıxıb B tenant-ına girir. Drain sapı (hər 60 saniyədə) `IsAuthenticated=true` (yeni) oxuyur, amma `CurrentScope` hələ A-dır → `DriveScopeFactory.Create(scopeA, tenantA)` → **sübut şəkilləri SƏHV şirkətin Drive hesabına yüklənir** (CLAUDE.md vendor/tenant izolyasiya qırmızı xətti). İkinci ssenari: oxu `IsAuthenticated=true`-dan sonra `SignOut()` işə düşür → `CurrentScope` `TenantScope.ForTests(Guid.NewGuid())` (sətir 112) → uydurma tenant üçün `DriveScope` qurulur və `_scopes` keşində **əbədi qalır** (açıq SQLite bağlantısı ilə). | **Kritik** |
| 5 | `UI/ViewModels/AdminDashboardViewModel.cs:50-57` (+ `UI/Views/Admin/AdminDashboardView.xaml.cs:12`) | `presentation/controllers/*` | **B** | `public async Task LoadAsync()` — **try/catch tamamilə YOXDUR**. `Loaded += async (_,_) => await vm.LoadAsync();` ilə çağırılır → `async void`. Sətir 55 `await _dir.ListActiveAsync(_actor.CurrentScope)` guard-sızdır. | DB əlçatmaz ikən Admin Dashboard açılır → `NpgsqlException` → `async void` → `Handled=false` → **proses ölür**. Bu, məhz miqrasiyanı doğuran simptomdur («şəbəkə düşəndə tətbiq çökür»). Bonus: sətir 56 `Stats.Add(...)` — `Stats.Clear()` YOXDUR, `Loaded` hər re-attach-da işlədiyi üçün eyni kart təkrar-təkrar əlavə olunur (bu, #13-ün müstəqil sübutudur). | **Kritik** |
| 6 | `UI/ViewModels/Camera/CameraPickerViewModel.cs:64-70, 160-172` | `infrastructure/kiosk/camera.py:249` (`threading.RLock` + `acquire(timeout=…)`) | **A+B** | **Qapı YOXDUR.** `OnSelectedDeviceChanged` → `_ = SwitchPreviewAsync(...)` atəşlə-unut. `SwitchPreviewAsync():162` `_previewingIndex`-i yalnız `await StopPreviewAsync()`-dan SONRA (sətir 166) yazır → iki paralel çağırış hər ikisi guard-dan keçir. | A: `_previewingIndex=null`, guard-dan keçir, `await StopPreviewAsync()`-da dayanır. B başlayır: `_previewingIndex` hələ null → o da keçir. Hər ikisi `_previewManager`-ə yazır (sətir 170) — **ikinci birincini dispose ETMƏDƏN üstünə yazır**. Nəticə: yetim `CameraManager` öz worker sapı ilə əbədi kadr oxuyur, native `VideoCapture` handle-ı buraxılmır. Python `RLock` bunu ən azı seriallaşdırırdı — **C# burada Python-dan GERİ gedib**. `RefreshAsync():91` `SelectedDevice`-i set edir, yəni istifadəçinin sürətli klikləməsi tələb olunmur. | **Yüksək** |
| 7 | `UI/ViewModels/Camera/CameraPickerViewModel.cs:240-252` + `UI/Views/Camera/CameraPickerView.xaml.cs:15,18` + `UI/App.xaml.cs:281` | `infrastructure/kiosk/camera.py:350 close()` | **B** | **Dispose-dan sonra dirilmə.** `Dispose()`-da `_disposed` bayrağı YOXDUR. WPF `Loaded`/`Unloaded` **hər visual-tree attach/detach-də** işləyir (bir dəfə yox). VM `AddTransient` kimi qeydiyyatdadır, `NavigationService.NavigateTo():88` hər naviqasiyada YENİ instans qurur. | Naviqasiya: Kamera → başqa ekran → Kamera. `Unloaded` → `Dispose()` (deadlock, bax #1). Deadlock olmasa belə `Loaded` → `RefreshAsync()` → `SelectedDevice` set → `SwitchPreviewAsync` → **artıq dispose olunmuş VM yeni `CameraManager` qurur**. Ayrıca hər naviqasiya yeni VM+View yaradır, köhnəsi Dispose olunmasa native kamera handle-ı bağlı qalır və növbəti instans `VideoCapture` aça bilmir (`CameraManager.cs:149` «kamera artıq istifadədədir»). | **Yüksək** |
| 8 | `UI/ViewModels/KioskShellViewModel.cs:252-264` | `presentation/app.py` lock overlay | **B** | **Sərhədsiz `while(true)` UI thread-də.** `lockDlg.ShowDialog() == true` olana qədər dövr; cəhd limiti, gecikmə, ləğv yolu YOXDUR (`allowCancel:false`). | Tətbiq bağlanır (`Application.Shutdown` / owner pəncərə bağlanıb) ikən `ShowDialog()` dərhal `false` qaytarır (və ya `InvalidOperationException` atır) → **UI thread 100% CPU ilə sonsuz dövrə girir, tətbiq donur**. Bu, məhz Python-dan qaçmağa səbəb olan «donma» sinfidir və #12-ə görə heç bir monitor bunu görmür. | **Yüksək** |
| 9 | `UI/ViewModels/KioskShellViewModel.cs:72` (çağırış: `:448`) | `presentation/app.py::start_kiosk` | **A+B** | `public async void StartOnPinPad()` — **açıq elan edilmiş `async void`**. `await _config.LoadAsync():74` istisna atarsa (config faylı zədəli / IO xətası) heç kim tutmur. `OnLogoutAsync():448`-dən çağırılır, yəni logout yolunda da aktivdir. | Config faylı korlanıb (disk səhvi / natamam yazı) → logout-dan sonra `StartOnPinPad()` → `LoadAsync` `JsonException` atır → **çökmə**. `Task` qaytarsaydı çağıran (`OnLogoutAsync`) tuta bilərdi. | **Yüksək** |
| 10 | 48 fayl, 85 çağırış nöqtəsi: `Database/SupabaseAuditLog.cs:98`, `SupabaseWave3Repositories.cs` (11 dəfə), `SupabaseDbSwitchStores.cs` (5 dəfə), `Security/Argon2PasswordAuthenticator.cs:82` və s. | `infrastructure/persistence/connection.py` (1305 sətir — TƏK mərkəzi hovuz) | **A+B** | **Hovuz partlayışı.** Hər repozitoriya sinifi ÖZ `NpgsqlDataSource.Create(...)` çağırır → **hər biri öz bağlantı hovuzu** (Npgsql default `MaxPoolSize=100`). 48 sinif × 100 = nəzəri 4800 bağlantı. Ölçmə: `grep -c NpgsqlDataSource.Create` → **85**; `IDisposable/IAsyncDisposable` implement edən repo → **1**. Yəni **heç biri dispose olunmur**. Python tərəf tək mərkəzi `connection.py` hovuzu işlədirdi. | Supabase pooler-in sərt bağlantı limiti var (adətən 15–200). 5–6 ekran açıldıqdan sonra limit dolur; növbəti `OpenConnectionAsync` **hovuz timeout-una qədər (default 15 s) bloklanır** → hər sorğuda UI donur, sonra `NpgsqlException`. Bu, «tətbiq get-gedə yavaşlayır və donur» simptomunun birbaşa mexanizmidir. | **Yüksək** |
| 11 | `Database/SystemClock.cs:27,40,43,53` | `infrastructure/timekeeping/clock.py` | **A+B** | `private DateTimeOffset? _lastSyncUtc;` — **volatile deyil, kilid yoxdur**. `MarkSyncFailed()`/`MarkSyncSuccessful()` istənilən sapdan yazır, `NowAsync()` istənilən sapdan oxuyur. `DateTimeOffset?` çox-sözlü struct-dır (`_dateTime` + `_offsetMinutes` + `hasValue`) → **yazı atomik DEYİL**. | Arxa fon NTP monitoru `MarkSyncFailed()` çağırır (→ `null`) eyni anda cərimə hesablaması `NowAsync()` oxuyur → cırıq oxunuş: `hasValue=true`, `_dateTime` isə qismən yazılmış. Nəticə: `age` təsadüfi çıxır, `TimeTrustLevel.ServerVerified` qaytarıla bilər. Bu, CLAUDE.md-nin «cərimə həmişə VERIFIED vaxta əsaslanır» qaydasını sükutla pozur. Sətir 36 onsuz da boot-da `_lastSyncUtc = UtcNow` qoyur (yəni default «etibarlı»), bu isə problemi gizlədir. | **Yüksək** |
| 12 | `UI/Services/PerformanceMonitor.cs:35-37` | `presentation/stall_monitor.py:250 MainThreadWatchdog` + `infrastructure/kiosk/watchdog.py` (hər ikisi ❌) | **A** | **Donma aşkarlanması PORT EDİLMƏYİB.** C# monitor `CompositionTarget.Rendering`-ə abunədir — **bu, UI thread-in ÖZÜNDƏ işləyir**. Python `stall_monitor.py:45` bunu açıqca yazır: «QTimer əsas sapdadır, yəni əsas sap bir daha açılmasa taymer HEÇ VAXT işə düşmür». Python məhz buna görə `MainThreadWatchdog`-u **ayrıca daemon sapda** qurub (`stall_monitor.py:58-64`) və hədd aşılanda `sys._current_frames()` ilə əsas sapın yığınını jurnala yazır. C#-da bunun ekvivalenti YOXDUR. | #1 və #8 baş verəndə UI thread bloklanır → `CompositionTarget.Rendering` dayanır → `PerformanceMonitor` **susur**. Yəni miqrasiyanın qaçdığı simptomu görən yeganə alət port edilməyib: **Python-da donma jurnalda görünürdü, C#-da görünmür**. `infrastructure/kiosk/watchdog.py` (proses supervizoru, backoff + restart-storm) da ❌. | **Yüksək** |
| 13 | 40 fayl: `UI/Views/*/**.xaml.cs:12` (`Loaded += async (_, _) => await vm.LoadAsync();`) | Qt `showEvent` (bir dəfəlik) | **A+B** | İki ayrı qüsur: **(a)** hamısı kompilyator-generasiyalı `async void`-dir; `LoadAsync` guard-sız olan **2 ekran** var (#5 `AdminDashboardViewModel.cs:50`, #14 `RootControlViewModel.cs:149`). **(b)** WPF `Loaded` **hər re-attach-da** işləyir, `_loaded` bayrağı heç birində yoxdur. | (b) sübutu: `AdminDashboardViewModel.cs:56` `Stats.Add(...)` — `Clear()` olmadığı üçün geri-qayıt naviqasiyasında kartlar təkrarlanır. Ayrıca sürətli naviqasiyada iki `LoadAsync` üst-üstə düşür və eyni `ObservableCollection`-ı doldurur. | **Yüksək** |
| 14 | `UI/ViewModels/RootControlViewModel.cs:149-155` | `application/use_cases/root_control.py` | **B** | `LoadAsync()`-da try/catch YOXDUR. `await LoadTenantsAsync()` və `await PendingReload` — `PendingReload` faulted `Task`-dırsa await onu yenidən atır. `Loaded += async` ilə çağırılır → `async void`. | Root Control Center açılır, tenant siyahısı DB xətası ilə gəlir → çökmə. Root paneli bütün sistemin idarə nöqtəsidir. | **Yüksək** |
| 15 | `UI/Views/Positions/FlagGridWindow.xaml.cs:155-211` | `presentation/controllers/permission_matrix.py` | **B** | `private async void Save_Click(...)` — `try{...}finally{ SaveButton.IsEnabled = true; }`, **`catch` YOXDUR**. Daxili try/catch yalnız `GrantFlagAsync`/`RevokeFlagAsync` çağırışlarını əhatə edir (sətir 170-192); `DialogResult = ChangesApplied` (sətir 202) və `MessageBox.Show` (205) ondan KƏNARDADIR. | Pəncərə `ShowDialog()` ilə açılmayıbsa `DialogResult` setter-i `InvalidOperationException` atır — `await`-dan SONRA olduğu üçün istisna dispatcher-ə çıxır, `catch` yoxdur → **icazə matrisi ekranında çökmə** (yadda saxlanmamış icazə dəyişiklikləri itir). | **Yüksək** |
| 16 | 12 nöqtə: `Users/UserManagementViewModel.cs:100`, `Support/SupportInboxViewModel.cs:103,104`, `Documents/EmployeeDocumentsViewModel.cs:96`, `Compliance/DocumentComplianceViewModel.cs:76`, `Profile/EmployeeProfileViewModel.cs:97`, `PosThresholds/PosThresholdViewModel.cs:147`, `Benchmarks/MultiStoreBenchmarkViewModel.cs:65`, `Master/VendorTelemetryDashboardViewModel.cs:98,101`, `Attendance/DailyAttendanceSheetViewModel.cs:120,125` | — | **B** | `partial void OnXChanged(...) => _ = LoadAsync();` — **köhnəlmiş nəticə (stale-result) yarışı**. Ləğv token-i, ardıcıllıq nömrəsi və ya qapı YOXDUR. Yeganə istisna: `DailyAttendanceSheetViewModel` `_suppressAutoReload` bayrağı işlədir, amma o da yalnız proqram-daxili set-ləri bloklayır, yarışı həll etmir. | `UserManagementViewModel`: istifadəçi «abc» yazır → 3 paralel `LoadAsync()` başlayır. DB cavabları ixtiyari sırada gəlir; «a» sorğusunun cavabı «abc»-dən SONRA çatarsa `ObservableCollection` **istifadəçinin görmədiyi sorğunun nəticəsi ilə doldurulur**. İstifadəçi həmin sətrin üzərində rol/icazə redaktə edir → SƏHV işçiyə tətbiq olunur. | **Yüksək** |
| 17 | `Infrastructure/Storage/DriveScopeFactory.cs:91,132,136,183,207-211` | — | **B** | `private bool _disposed;` **volatile deyil**. `Create()`-də sıra: `ObjectDisposedException.ThrowIf(_disposed)` (132) → `_buildGate.Wait()` (136) → `_scopes[tenantId] = built` (183). `Dispose()`-da: `_disposed=true` (205) → `_scopes` boşaldılır (207) → `_buildGate.Dispose()` (211). Aralarında sinxronizasiya yoxdur. | Bağlanma anında drain sapı `Create()`-in ortasındadır: guard-dan keçib, `_buildGate.Wait()`-ə çatır → **`ObjectDisposedException`** (semafor dispose olunub); və ya guard-dan keçib qrafı qurur və `_scopes`-ə **dispose-dan SONRA** yazır → SQLite bağlantısı və `HttpClient` sızır. Ayrıca `_sharedTransport.Dispose()` (210) sorğu ortasında olan `DriveApiClient`-i qırır. | **Yüksək** |
| 18 | `Database/SupabaseService.cs:28,53` | `infrastructure/persistence/connection.py` (DB switch dəstəyi ilə) | **A+B** | `_pgSource ??= NpgsqlDataSource.Create(NormalizeDsn(cfg.PostgresDsn))` — bir dəfə qurulur, **heç vaxt yenidən qurulmur**. `SupabaseService` `IDisposable` DEYİL, `AddSingleton` kimi qeydiyyatdadır (`App.xaml.cs:212`). | **DB switch (Cloud ↔ Private Server) — CLAUDE.md-də birinci dərəcəli funksiya.** Switch-dən sonra config-də yeni DSN var, lakin `_pgSource` KÖHNƏ bazaya bağlıdır → `HealthCheckAsync` köhnə DB-nin sağlamlığını göstərir və operator switch-in uğurlu olduğunu sanır. Eyni naxış #10-dakı 48 repozitoriyanın hamısında var. | **Yüksək** |
| 19 | `Infrastructure/Vendor/VendorDataSource.cs:36,42,76-80` | `infrastructure/persistence/connection_types.py` | **B** | Kilidsiz ikiqat-yoxlama: `if (_source is not null) return _source;` (42) — `_source` **volatile deyil**. `DisposeAsync()` `_source`-u dispose edir amma **null-a qoymur** və `_gate`-i dispose edir. | (a) ARM64 maşınlarında (Snapdragon X Windows PC) yazı sırası dəyişə bilər — natamam qurulmuş `NpgsqlDataSource` görünə bilər. (b) Bağlanmadan sonra `GetAsync()` çağırılsa dispose olunmuş data source qaytarılır → Npgsql-in içində `ObjectDisposedException`; ya da `_gate.WaitAsync()` disposed semaforda partlayır. | **Orta** |
| 20 | `FaceControl/FaceEncoder.cs:80,155-160` və `FaceControl/AntiSpoofingService.cs:58,147-152` | `infrastructure/security/face_matcher.py` (❌ port edilməyib) | **B** | `_inferGate.Wait()` / `_gate.Wait()` — **bloklayıcı sinxron gözləmə**. `Encode`/`ScoreFrame` sinxron metodlardır, yəni UI thread-dən çağırıla bilər. `Dispose()` semaforu başqa sap onu tutarkən dispose edə bilər. | ONNX ArcFace R100 inference 150–400 ms sürür. UI thread-dən çağırılarsa ekran o müddət donur; `ScoreSequence():135-145` isə N kadr üçün dövrə vurur → N × 400 ms donma. Dispose yarışı: `_gate.Release()` (72) artıq dispose olunmuş semaforda → `ObjectDisposedException` fon sapında. | **Orta** |
| 21 | `UI/ViewModels/KioskShellViewModel.cs:215,228,252-264,274` | `presentation/app.py` break axını | **B** | `_sessionGate` **bütün fasilə müddəti boyu tutulur**: `WaitAsync()` (215) → `ShowDialog()` (228) → lock overlay dövrəsi (252-264) → `Release()` (274). Fasilə 30+ dəqiqə çəkə bilər. | `ShowDialog()` UI thread-də iç-içə mesaj dövrəsi işə salır. Həmin dövrədə istifadəçi Logout düyməsinə basa bilər → `OnLogoutAsync` `_sessionGate.WaitAsync()`-da növbəyə düşür. Fasilə bitəndə semafor buraxılır və **gözləyən logout dialoqu gözlənilmədən açılır** (istifadəçi artıq başqa işlə məşğuldur). Hard-deadlock deyil (async wait), lakin vəziyyət maşını pozulur. | **Orta** |
| 22 | `UI/App.xaml.cs:1161` | `shared/runtime.py` (❌) | **B** | `_host.StopAsync(ShutdownTimeout).GetAwaiter().GetResult()` — **UI thread-də sync-over-async**. Deadlock riski MS.Extensions.Hosting-in daxili `ConfigureAwait(false)` istifadəsi sayəsində praktikada realizə olunmur, lakin UI **5 saniyəyə qədər tam bloklanır**. | Pəncərə bağlanır, tətbiq 5 saniyə «cavab vermir» vəziyyətində qalır (Windows «Proqram cavab vermir» dialoqu çıxa bilər). Əgər gələcəkdə hər hansı hosted servisin `StopAsync`-i `Dispatcher.Invoke` işlədərsə — **tam deadlock**. Hazırda `EvidenceUploadDrainService`/`OfflineBufferDrainService` Dispatcher-ə toxunmur, yəni risk latentdir. | **Orta** |
| 23 | `Infrastructure/Storage/DriveScopeFactory.cs:136` | — | **B** | `_buildGate.Wait()` — sinxron blok. `Create()` sinxron metoddur; `MonthlyReportsViewModel` (`IAmbientTenantContext` istifadəçisi) onu UI thread-dən çağıra bilər. | Arxa fon drain sapı qrafı qurarkən (SQLite faylı açılır, sxem yaradılır — onlarla ms) UI thread `Wait()`-də bloklanır. Bu, `async` qat üzərində qurulmuş yeganə sinxron kilidləmə nöqtəsidir. | **Orta** |
| 24 | `Database/SupabaseAuditLog.cs:79` + 16 fayl (`SupabaseWave3Repositories.cs` 11×, `SupabaseBreakGlassRepository.cs` 6×, `SupabaseRootControlService.cs` 2×, `Argon2PasswordAuthenticator.cs` 2×, `SupabaseEmployeeDirectory.cs`, `SupabaseSystemLimits.cs`, `PostgresAttendanceEventLogger.cs`, `WebhookRegistryService.cs` və s.) | `infrastructure/persistence/connection.py:654-680` (SEC-008: hər bağlantıda `set_config`) | **A** | Layihədə `OpenScopedAsync` **206 yerdə** düzgün işlədilir, LAKİN **17 faylda çılpaq `OpenConnectionAsync`** qalıb — yəni həmin bağlantılarda `app.tenant_id` GUC-u **qurulmur**. `TenantScopedNpgsqlSession.cs` sənədləşdirdiyi müqavilə bu yollarda tətbiq olunmur. | `SupabaseAuditLog.WriteAsync():79` — audit yazısı tenant GUC-u olmayan bağlantı üzərində gedir. RLS policy `tenant_id = current_tenant_id()` NULL ilə müqayisə edir (UNKNOWN, fail-closed) → **audit INSERT-i RLS tərəfindən rədd edilə bilər** və ya (policy `WITH CHECK`-siz yazılıbsa) tenant sərhədi keçir. CLAUDE.md: «hər manual override, DB switch və appeal qərarı immutable audit log-a yazılır» — bu yol həmin zəmanətin altındadır. Sahə sərhədində olsa da konkurrensiya-mənşəlidir: paylaşılan hovuz bağlantısı əvvəlki icarədən qalan GUC vəziyyətini daşıya bilər. | **Orta** |
| 25 | `Database/TenantScopedNpgsqlSession.cs:85-99` (şərh: 42-48) | `infrastructure/persistence/connection.py:654-680` | **A+B** | `set_config('app.tenant_id', @tenantId, false)` — **`is_local=false` = session-scoped GUC**. Şərh (43-48) iddia edir ki, «Npgsql pool-a qayıdanda `DISCARD ALL` göndərir, GUC leak etmir». Bu, **yalnız Npgsql-in öz hovuzu üçün** doğrudur. Konfiqurasiya isə hər yerdə **«pooler» DSN**-i işlədir (`SupabaseService.cs:58` «Postgres pooler-i canlıdır»). | Supabase-in transaction-mode pooler-ində (port 6543) server bağlantısı **tranzaksiyalar arasında müxtəlif klientlər arasında paylaşılır** və session-səviyyəli GUC dəstəklənmir. Belə halda A tenant-inin qoyduğu `app.tenant_id` **B tenant-inin sorğusuna keçir** → RLS səhv tenant-i «current» sayır. Bu, kodda yox, **konfiqurasiyada** həll olunmalıdır (session-mode pooler / birbaşa bağlantı) — ona görə tapıntı «yoxlanmalı», «sübut olunmuş sınıq» deyil. Şərhdəki iddia isə yoxlanmadan yazılıb və növbəti oxucunu yanıldır. | **Orta** |
| 26 | `Security/InMemorySessionManager.cs:137,138-154` | `domain/entities/auth_session.py` | **B** | `private DateTimeOffset _lastCleanup` — **volatile deyil**, `CleanupOldRevokedIfNeeded()` (133) istənilən sapdan `TouchAsync` yolu ilə yazır. `DateTimeOffset` çox-sözlü struct → cırıq oxunuş mümkündür. Ayrıca 141-151 arası «check-then-act»-dir: iki sap eyni anda təmizləmə dövrəsinə girə bilər. | Təsir məhduddur (yalnız təmizləmə tezliyi), amma `_revoked` lüğətinin iki sap tərəfindən eyni anda 10 000 → 5 000-ə endirilməsi lazımsız CPU işi yaradır. Funksional pozuntu yoxdur. | **Orta** |
| 27 | `Persistence/SqliteOfflineBuffer.cs:25,38` | `infrastructure/offline/buffer.py` (782 sətir) | **A+B** | (a) `_writeGate` **heç vaxt dispose olunmur** (sinif `IDisposable` deyil). (b) `Cache = SqliteCacheMode.Shared` — WAL ilə birlikdə problemli kombinasiyadır: shared-cache rejimində eyni proses daxilindəki bağlantılar arasında **cədvəl-səviyyəli kilid** yaranır və `SQLITE_LOCKED` WAL-ın oxuyucu-yazıcı paralelliyini ləğv edir. (c) Oxu metodları (`ListPendingAsync`, `GetStatsAsync`) `_writeGate`-dən kənardır. | Kiosk yazma yükü altında `ListPendingAsync` `SQLITE_LOCKED` alır → `DrainOnceAsync` istisna atır → `OFFLINE_DRAIN_CYCLE_FAILED` loglanır və növbəti tura keçir. Sükutlu itki yoxdur (yaxşı), amma drain effektiv dayanır. `Cache=Shared` çıxarılsa (default `Private`) WAL öz işini görür. | **Orta** |
| 28 | `Infrastructure/FaceControl/CameraManager.cs:78,174-180` | `infrastructure/kiosk/camera.py:459 _release()` | **B** | `DisposeAsync()` `_shutdownCts.Dispose()` edir (179), lakin paralel `CaptureAsync` sətir 78-də `_shutdownCts.Token`-i `CreateLinkedTokenSource`-a ötürür. Dispose olunmuş CTS-in `Token` oxunuşu `ObjectDisposedException` atır. | Kamera picker bağlanarkən eyni anda preview dövrəsi `CaptureAsync` çağırırsa fon sapında tutulmayan `ObjectDisposedException`. `PreviewLoopAsync:186` ümumi `catch (Exception)` işlətdiyi üçün praktikada udulur — yəni hazırda zərərsizdir, lakin başqa çağırış yerində belə guard yoxdur. **Qeyd: `CameraManager`-in ÖZ modeli (tək-sahib Channel) Python-dakı `RLock`-lu modeldən STRUKTUR olaraq üstündür və doğrudur** — problem yalnız ömür dövrü sərhədindədir. | **Aşağı** |
| 29 | `Infrastructure/Vendor/CertificateMasterAuthGuard.cs:45,46,63,92` | — | **B** | `private bool? _tableExists;` volatile deyil. `_cache` `ConcurrentDictionary`-dir (yaxşı), lakin **hədsiz böyüyür** — eviction yoxdur, yalnız `ExpiresAt` yoxlanır, köhnə yazılar silinmir. `TryGetValue` → DB → `_cache[actorId] = ...` check-then-act-dir. | Yarış nəticəsi zərərsizdir (ən pisi iki eyni DB sorğusu + iki audit yazısı — audit dublikatı isə compliance hesabatını şişirdir). `_cache` uzun işləyən Master sessiyasında yaddaş sızması yaradır. | **Aşağı** |
| 30 | `Persistence/OfflineBufferDrainService.cs:121-126` | `infrastructure/offline/sync.py` | **B** | `ReplayAsync` uğurlu → `MarkSyncedAsync` — **atomik deyil**. Aralarında proses ölsə hadisə ikinci dəfə replay olunur. Şərh (170-172) bunu «`attendance_events` tərəfindəki unikal indekslə bağlanmalıdır» deyə etiraf edir — yəni indeksin varlığı **yoxlanmayıb**. | Kiosk terminalı elektrik kəsilməsi ilə söndü → yenidən açılanda eyni `SessionStart` iki dəfə yazılır → davamiyyət hesabatında ikiqat giriş. Unikal indeks yoxdursa sükutla baş verir. | **Aşağı** |
| 31 | `UI/Services/NavigationService.cs:19,33` | `presentation/controllers/*` | **B** | (a) `_routes` adi `Dictionary<>`-dir (thread-safe deyil) — praktikada yalnız açılışda UI thread-dən doldurulur, ona görə hazırda təhlükəsizdir, lakin müqavilə ilə qorunmur. (b) Konstruktorda `_actor.AuthChanged += OnAuthChanged` — **heç vaxt unsubscribe olunmur**. | (b) `NavigationService` singleton olduğu üçün hazırda sızma yaratmır. `SetAuthenticatedActor` fon sapından çağırılsa `OnAuthChanged:130` `dispatcher.CheckAccess()` ilə düzgün marshalinq edir — **bu hissə doğrudur**. | **Aşağı** |
| 32 | `UI/Views/Camera/CameraPickerView.xaml.cs:15` | — | **B** | `Loaded += async (_, _) => await _vm.RefreshAsync();` — `async void`. `RefreshAsync():75-99` daxili try/catch-lidir, lakin `catch` blokunun içindəki `await _notifications.ShowErrorAsync(...)` (97) istisna atarsa ondan çıxış yolu yoxdur. | Snackbar servisi (`MaterialDesignSnackbarNotificationService`) `Application.Current` null ikən (bağlanma anı) partlaya bilər → çökmə. Ehtimal aşağıdır. | **Aşağı** |

---

## 2. `async void` tam siyahısı (xüsusi mandat)

**Cəmi 48 nöqtə:** 5 açıq elan + 43 kompilyator-generasiyalı (event-handler lambda).
`App.xaml.cs:81` `args.Handled = false` olduğu üçün **guard-sız olan hər biri proses çökmə vektorudur**.

### 2.1 Açıq elan edilmiş `async void` (5)

| # | Fayl:Sətir | Metod | try/catch tam? | Nəticə |
|---|---|---|---|---|
| AV-1 | `UI/ViewModels/KioskShellViewModel.cs:72` | `StartOnPinPad()` | ❌ **YOX** | `_config.LoadAsync()` istisnası → çökmə. `Task` qaytarmalıdır. **Yüksək** |
| AV-2 | `UI/Views/Positions/FlagGridWindow.xaml.cs:155` | `Save_Click` | ⚠️ **QİSMƏN** — `try/finally`, `catch` yoxdur | `DialogResult` setter-i və `MessageBox` guard-sız. **Yüksək** |
| AV-3 | `UI/Views/Users/NewEmployeeWindow.xaml.cs:92` | `Create_Click` | ✅ BƏLİ (`catch` 137, `finally` 148) | Təhlükəsiz |
| AV-4 | `UI/Views/Shared/HelpButton.xaml.cs:36` | `Help_Click` | ✅ BƏLİ (`catch` 62) | Təhlükəsiz |
| AV-5 | `UI/Views/Login/LoginView.xaml.cs:24` | `OnLoaded` | ✅ BƏLİ (`catch` 36; şərh riski açıq etiraf edir) | Təhlükəsiz — **düzgün naxış nümunəsi** |

### 2.2 Kompilyator-generasiyalı `async void` — event lambda (43)

**Qrup A — Kiosk (3, hamısı guard-sız → Kritik):**

| # | Fayl:Sətir | Abunə | Hədəf metod | Guard |
|---|---|---|---|---|
| AV-6 | `KioskShellViewModel.cs:80` | `PinCompleted` | `OnPinCompletedAsync():84` | ❌ try/catch YOXDUR |
| AV-7 | `KioskShellViewModel.cs:170` | `BreakRequested` | `OnBreakAsync():213` | ❌ yalnız `finally` |
| AV-8 | `KioskShellViewModel.cs:171` | `LogoutRequested` | `OnLogoutAsync():420` | ❌ yalnız `finally` |

**Qrup B — `Loaded += async (_, _) => await vm.LoadAsync();` (40 fayl, hamısı `:12` və ya `:14/:16`):**

`Views/Admin/AdminDashboardView.xaml.cs:12` · `Analytics/AnalyticsView:12` · `Attendance/DailyAttendanceSheetView:14` ·
`Audit/AuditLogViewerView:12` · `Backup/BackupAccessView:12` · `Benchmarks/MultiStoreBenchmarkView:12` ·
`Branding/TenantBrandingView:12` · `Camera/CameraPickerView:15` · `Camera/LeaveVerificationQueueView:14` ·
`Campaigns/CampaignPeriodsView:12` · `Catalog/CatalogManagementView:12` · `Compliance/DocumentComplianceView:12` ·
`Dashboard/DashboardBuilderView:16` · `DbSwitch/DbSwitchView:12` · `Developer/DeveloperConsoleView:12` ·
`Digest/ExecutiveDigestConfigView:12` · `Documents/EmployeeDocumentsView:12` · `Employees/EmployeesListView:12` ·
`Erp/ErpConnectionView:12` · `Fines/FineManagementView:12` · `Fines/FinesReviewView:12` ·
`Master/KillSwitchOrderWizardWindow:16` · `Master/TenantSubscriptionListView:12` · `Master/UpdateBroadcastView:12` ·
`Master/VendorTelemetryDashboardView:12` · `Onboarding/FirstRunSetupWizard:16` · `Overtime/OvertimeTrackingView:12` ·
`Plugins/PluginManagementView:12` · `Positions/PositionManagementView:12` · `PosThresholds/PosThresholdView:12` ·
`Profile/EmployeeProfileView:12` · `Reports/MonthlyReportsView:12` · `RootControl/RootControlCenterView:12` ·
`SalesReview/SalesReviewQueueView:12` · `Staffing/StaffingPatternView:12` · `Support/SupportInboxView:12` ·
`SyncConflicts/SyncConflictsView:12` · `Telegram/TelegramConfigView:16` · `Users/UserManagementView:12` ·
`Webhooks/WebhookRegistryView:12`

**Mexaniki yoxlama nəticəsi (35 `public async Task LoadAsync` gövdəsi analiz edilib):**

| Vəziyyət | Say | Fayllar |
|---|---|---|
| ✅ Tam `try/catch`-li | 33 | — |
| ❌ **`catch` YOXDUR → çökmə vektoru** | **2** | `ViewModels/AdminDashboardViewModel.cs:50` (**Kritik**, #5) · `ViewModels/RootControlViewModel.cs:149` (**Yüksək**, #14) |

> `Camera/LeaveVerificationQueueViewModel.cs:98` ilkin heuristikada işarələnmişdi — **əl ilə yoxlanıb, guard-lıdır** (`catch` 144 və 151, `finally` 156). Tapıntı deyil.

### 2.3 «Atəşlə-unut» (`_ = SomethingAsync()`) — 21 nöqtə

`async void` deyil (istisna `Task`-da qalır və `TaskScheduler.UnobservedTaskException:83` tərəfindən GC anında loglanır),
lakin **istifadəçi heç bir xəta görmür** — ekran boş qalır.

- **Guard-lı və qəsdən (qəbul edilir):** `KioskShellViewModel.cs:178` (`LoadHomeAsync` tam try/catch-li, şərh səbəbi izah edir — **düzgün naxış**) · `Views/Shared/ChangePasswordWindow.xaml.cs:102,106` (`SaveAsync` tam guard-lı + `_busy` re-entrancy qapısı — **düzgün naxış**)
- **Yarış riski (bax #16):** 12 `partial void OnXChanged(...) => _ = LoadAsync();` nöqtəsi
- **Digər:** `App.xaml.cs:1086` (yalnız capture rejimi) · `DashboardBuilderViewModel.cs:59` (timer tick; `RefreshValuesAsync:191` `_cts` ilə əvvəlki çağırışı ləğv edir — **düzgün**) · `CameraPickerViewModel.cs:69,171` (bax #6)

---

## 3. Sual A cavabı — Python vs C# müqayisəsi (konkurrensiya modeli)

| Sahə | Python | C# | Qiymət |
|---|---|---|---|
| **Kamera resursu** | `threading.RLock` + `acquire(timeout=)` (`camera.py:249,262`); sənədləşdirilmiş use-after-free (`camera.py:100-106`: Sap A `read()` ↔ Sap B `release()`) | `Channel<CameraRequest>` + TƏK dedicated worker (`CameraManager.cs:28-37`); native obyekt yalnız bir sapda | ✅ **STRUKTUR ÜSTÜNLÜK** — bug sinfi kökündən aradan qaldırılıb |
| **Kamera ömür dövrü (üst qat)** | `close()` sinxron, GIL altında; `RLock` təkrar açılışı seriallaşdırırdı | `CameraPickerViewModel` — qapı YOXDUR (#6), `_disposed` YOXDUR (#7), sync-over-async deadlock (#1) | ❌ **REQRESSİYA** — Python-dan geri |
| **Kadr buferi** | numpy array, uzunluq yoxlanışı yoxdur | `CameraFrame` konstruktorunda məcburi `Width*Height*4` invariantı (`CameraManager.cs:208-224`), iki müdafiə qatı (`FaceEncoder.cs:105`, `AntiSpoofingService.cs:80`) | ✅ **ÜSTÜNLÜK** — `AccessViolationException` sinfi bağlanıb |
| **Donma aşkarlanması** | `StallMonitor` (QTimer, əsas sap) **+** `MainThreadWatchdog` (ayrı daemon sap, `sys._current_frames()` yığın dump-ı) (`stall_monitor.py:250-264`) | Yalnız `PerformanceMonitor` = `CompositionTarget.Rendering` (**UI thread-in özündə**) | ❌ **KRİTİK BOŞLUQ** — Python-un məhz donma üçün əlavə etdiyi ikinci sap port edilməyib (#12) |
| **Proses supervizoru** | `infrastructure/kiosk/watchdog.py` — restart + backoff + storm aşkarlaması | ❌ yoxdur | ❌ Boşluq |
| **DB bağlantı hovuzu** | TƏK mərkəzi `connection.py` (1305 sətir) | 48 sinif × ayrıca `NpgsqlDataSource` (85 `Create`), 1-i dispose olunur | ❌ **REQRESSİYA** (#10) |
| **Tenant GUC (SEC-008)** | `connection.py:654-680` — hər bağlantıda `set_config` | `OpenScopedAsync` 206 yerdə ✅, 17 faylda çılpaq `OpenConnectionAsync` ❌ | ⚠️ Qismən (#24) |
| **Sessiya vəziyyəti** | GIL — struct yazıları atomik | `CurrentActorContext` kilidsiz oxunur, `SystemClock._lastSyncUtc` volatile deyil | ❌ **YENİ BUG SİNFİ** — GIL-in pulsuz verdiyi zəmanət C#-da açıq şəkildə qurulmalı idi (#4, #11) |
| **İstisna udulması** | Qt slot-ları istisnanı udurdu (çökmürdü, amma səssiz idi) | `Handled=false` → guard-sız `async void` **prosesi öldürür** | ❌ **DAHA SƏRT** — Python-da səssiz xəta idi, C#-da çökmədir (#2, #3, #5) |
| **Saga / kompensasiya** | `shared/saga_orchestrator.py` (692), `saga_policies.py`, `saga_repository.py` | ❌ heç biri | ❌ Yarımçıq çoxaddımlı əməliyyat restart-dan sonra bərpa edilmir |
| **Fon servis dövrələri** | `presentation/background_task.py` (❌ port edilməyib) | `OfflineBufferDrainService` / `EvidenceUploadDrainService` — dövrə-başına try/catch, `ConfigureAwait(false)`, `stoppingToken` düzgün | ✅ **ÜSTÜNLÜK** — bu iki fayl auditdə ən təmiz koddur |

---

## 4. Sual B cavabı — «yarış-şərti YOXDUR» sübutu verilə bilən komponentlər

Bunlar **yoxlanıb və təmizdir** — sübut göstərilir:

| Komponent | Sübut |
|---|---|
| `FaceControl/CameraManager.cs` (daxili model) | `VideoCapture` yalnız `RunAsync()` gövdəsində lokal dəyişən kimi mövcuddur (99, `ref` ötürmə 110/137); başqa heç bir sap ona istinad ala bilmir. `Channel` `SingleReader=true` (29). `finally { cap?.Dispose(); }` (126) tək bağlanma nöqtəsi. `_nextOpenAttemptUtc` (134) yalnız worker sapından yazılır/oxunur. **Yarış yoxdur.** (Ömür dövrü sərhədi istisna — #28) |
| `Security/Argon2PinHasher.cs` | `PepperSet` tək immutable record; `Volatile.Write(ref _peppers, ...)` (105) / `Volatile.Read` (61,74,78,110). Yarımçıq vəziyyət (current yazılıb, previous yox) **struktur olaraq mümkün deyil**. `_initGate` ilə ikiqat-yoxlama düzgün. **Bu, layihədəki ən düzgün konkurrensiya kodudur.** |
| `Persistence/OfflineBufferDrainService.cs` | Fire-and-forget yoxdur; hər dövrə `await` edilir; `catch (OperationCanceledException) when (stoppingToken...)` (78) düzgün ayırd edir; ümumi `catch` (82) servisi öldürmür. `ConfigureAwait(false)` hər yerdə. **Yarış yoxdur.** |
| `Storage/EvidenceUploadDrainService.cs` | Eyni naxış (65-95). `_lastIdleReason`/`_lastIdleLogUtc` yalnız TƏK `ExecuteAsync` sapından yazılır. **Yarış yoxdur.** |
| `UI/Services/PerformanceMonitor.cs` | Bütün vəziyyət `CompositionTarget.Rendering`-in tək sapından; `FpsChanged` `d.CheckAccess()` ilə marshalinq olunur (100-101). **Yarış yoxdur** (funksional boşluq isə #12) |
| `UI/Services/ThemeService.cs` | `ApplyInternal():65-69` `CheckAccess()` yoxlayıb `Dispatcher.Invoke` ilə UI thread-ə keçir; bütün vəziyyət ondan sonra dəyişir. **Yarış yoxdur.** |
| `Database/InProcessDomainEventDispatcher.cs` | Vəziyyətsizdir; `_sp.GetService` MS.DI-də thread-safe. Handler istisnası digərlərini bloklamır (56-61). **Yarış yoxdur.** |
| `Persistence/SqliteOfflineBuffer.cs` yazı yolu | `_writeGate` bütün `INSERT`/`UPDATE`-ləri seriallaşdırır (75, 179, 195). Tək-yazıcı intizamı qorunur. (Konfiqurasiya problemi #27-də) |
| `UI/Views/Shared/ChangePasswordWindow.xaml.cs` | `_busy` re-entrancy qapısı (`if (_busy) return;`), tam `try/catch/finally`. **Düzgün naxış nümunəsi.** |

---

## 5. Nəticə — say cədvəli

| Risk | Say |
|---|---|
| **Kritik** | 5 |
| **Yüksək** | 12 |
| **Orta** | 9 |
| **Aşağı** | 6 |
| **CƏMİ** | **32** |

**`async void` cəmi:** 48 nöqtə (5 açıq elan + 43 lambda) → **guard-sız: 7** (AV-1, AV-2, AV-6, AV-7, AV-8, + `AdminDashboardViewModel`, `RootControlViewModel` üzərindən 2 `Loaded` lambda).

**Yoxlanmış fayl:** ~45 C# faylı tam və ya hissə-hissə oxunub; `src` ağacı üzrə naxış taramaları (48 `NpgsqlDataSource` faylı, 85 `Create` nöqtəsi, 206 `OpenScopedAsync`, 43 async lambda, 35 `LoadAsync` gövdəsi mexaniki analiz edilib). Python tərəfdən `infrastructure/kiosk/camera.py`, `infrastructure/kiosk/watchdog.py`, `presentation/stall_monitor.py` müqayisə üçün oxunub.

**Ən vacib bir cümlə:** miqrasiyanın hədəflədiyi bug sinfi (kamera use-after-free, native heap pozuntusu) **struktur olaraq həll edilib** — lakin donma aşkarlanması port edilmədiyi, `Handled=false` seçildiyi və UI qatında sync-over-async + kilidsiz paylaşılan vəziyyət yenidən yarandığı üçün **Python-era simptomları (çökmə + donma) yeni mexanizmlərlə geri qayıdıb və bu dəfə heç bir telemetriya onları görmür.**
