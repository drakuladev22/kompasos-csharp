# SENIOR CODE REVIEW REPORT — KompasOS C# Port

Rəyçi: 15+ illik Senior Software Engineer (Fix ETMİR — yalnız raport).
Nəzər salınan qollar: Faza 1 (state maşınları), Faza 2 (hesablama), Faza 3 (icazə), Faza 4 (sükutla-uğursuzluq).
Bütün sətir istinadları `C:\Users\Drakula\Desktop\kompasos c#\` bazasındadır.

---

## Faza 1 — Vəziyyət-maşınları

### 1.1  Kiosk PIN handshake — production-a düşən test PIN-i
Fayl: `src/KompasOS.UI/ViewModels/KioskShellViewModel.cs:65`
```csharp
if (pin != "1234")
```
`OnPinCompletedAsync` metodu `PinAuthUseCase`-ı ya `IPasswordAuthenticator`-u ÇAĞIRMIR — DI vasitəsilə `_auth` inject edilib (sətir 26) amma istifadə olunmur. `_session` sətir 72-də `Guid.NewGuid()` ilə saxta `TenantId`/`EmployeeId` yaradır, ardınca `_attendance.LogAsync(...)` DB-yə həmin uydurma GUID-lər ilə `SessionStart` yazır. State machine hər yerdə "authenticated" statusuna keçir amma sistemdə real bir istifadəçi yoxdur.

### 1.2  BreakEnd dialoq nəticəsi yoxlanılmır — fake "işə qayıt"
Fayl: `src/KompasOS.UI/ViewModels/KioskShellViewModel.cs:129-133`
```csharp
lockDlg.ShowDialog();       // return dəyəri yoxdur

await _attendance.LogAsync(new AttendanceEvent(
    _session.TenantId, _session.EmployeeId, _session.StoreId,
    AttendanceEventType.BreakEnd, DateTimeOffset.UtcNow));
```
`allowCancel: false` yalnız `CancelButton`-u gizlədir (`BreakPinDialog.xaml.cs:40`), Alt+F4 / kod-yolu ilə pəncərə bağlanışı bloklanmır. Dialoq hər hansı yolla bağlansa (PIN doğrulanmadan, DialogResult=null belə) BREAK_END yazısı gedir. Nəticə: fasilə hesabatında işçi PIN-siz "qayıdıb" görünür.

### 1.3  Kiosk sessiya vəziyyəti thread-safe deyil — NRE riski
Fayl: `src/KompasOS.UI/ViewModels/KioskShellViewModel.cs:97-98,111,154`
`_homeVm.BreakRequested`/`LogoutRequested` `async void` lambda-larına bağlıdır (`await OnBreakAsync()` / `await OnLogoutAsync()`). Sürətli klikləmə: `OnLogoutAsync` sətir 154-də `_session = null` qoyur, eyni anda hələ tamamlanmamış `OnBreakAsync` sətir 111-də `pin == _session.Pin` ilə NRE atır. Kilid, `Interlocked`, ya da bir-dəfəlik command guard yoxdur.

### 1.4  Kiosk PIN yaddaşda düz mətn saxlanır
Fayl: `src/KompasOS.UI/ViewModels/KioskShellViewModel.cs:78, 111, 127, 146` + `ActiveSession` record 162-164
`Pin` sətri kimi saxlanılır, break/logout dialoqlarında `pin == _session.Pin` müqayisəsi olur. Argon2 hasher (`IPinHasher`) bütün kiosk axınında istifadə edilmir; RAM dump / crash dump PIN-i şəffaf aşkar edir.

### 1.5  `PinAuthUseCase`: TOTP failed attempt-ə saymır — lockout defeat
Fayl: `src/KompasOS.Core/UseCases/PinAuthUseCase.cs:70-80`
```csharp
if (creds.TotpSecret is not null) {
    if (string.IsNullOrEmpty(totpCode)) return new AuthAttemptResult(AuthOutcome.TotpRequired, null, null);
    if (!_totp.Verify(creds.TotpSecret, totpCode)) {
        await _audit.WriteAsync("auth.totp.invalid", ...);
        return new AuthAttemptResult(AuthOutcome.TotpInvalid, null, null);
    }
}
```
TOTP səhv olsa `FailedAttempts` inkrement OLMUR, `LockedUntilUtc` yenilənmir. PIN-i bilən attacker (məs. çiyin oğurluğu) 6 rəqəmli TOTP-ni maneəsiz brute-force edir — 10⁶ variant, mühafizə "audit yazısı"-dan artıq deyil.

### 1.6  `PinAuthUseCase`: FailedAttempts inkrementi TOCTOU-ludur
Fayl: `src/KompasOS.Core/UseCases/PinAuthUseCase.cs:56-66`
`creds.FailedAttempts` oxunur, `+1` edilir, `UpdateAttemptsAsync` ilə yazılır. Eyni işçi üçün iki paralel yanlış PIN cəhdi: hər ikisi `FailedAttempts=3` oxuyur, hər ikisi 4 yazır — real cəhdlər 5-ə çatmadan sayılır 4. Şərti UPDATE (`WHERE failed_attempts = @expected`) və ya DB-side `failed_attempts + 1` yoxdur.

### 1.7  `InMemorySessionManager`: Kiosk sessiyası dogum anında ölür
Fayl: `src/KompasOS.Infrastructure/Security/InMemorySessionManager.cs:167`
```csharp
SessionProfile.Kiosk => (TimeSpan.Zero, TimeSpan.Zero), // sessiya saxlanmır
```
`IssueAsync` sətir 56: `AbsoluteExpiryUtc: now + absolute` = `now + 0` = `now`. `ValidateAsync` sətir 91: `if (now >= s.AbsoluteExpiryUtc)` → dərhal true → evict. `IssueAsync` isə caller-ə "sağ" görünən `IssuedSession` obyektini qaytarır — çağıran token-i istifadə edir, hər Validate `null` verir. Yarımçıq state: "issued but never valid".

### 1.8  `InMemorySessionManager`: təmizlənməyən yaddaş
Fayl: `src/KompasOS.Infrastructure/Security/InMemorySessionManager.cs:33-35`
`_byTokenHash` və `_lastActivity` yalnız `Validate` və ya `Revoke` çağırılanda evict olunur. Terminal Validate çağırmadan sessiyanı tərk edərsə (məs. tab yenidən açılır, yeni token verilir, köhnə istinad edilməz) girişlər əbədi qalır. Uzun-müddətli admin proses = yaddaş sızması.

### 1.9  `InMemorySessionManager.TouchAsync`: expiry yoxlanılmır
Fayl: `src/KompasOS.Infrastructure/Security/InMemorySessionManager.cs:117-124`
Yalnız `_byTokenHash.ContainsKey(hash)` yoxlanır. Absolute-expired amma hələ evict edilməmiş sessiyaya Touch gedə bilər — `_lastActivity` yenilənir. Sonrakı Validate absoluteExpiryUtc-dən keçib evict edir, amma bu ara «monitoring» görünüşü təhrif edir (last activity real deyil).

### 1.10  `InMemoryPinThrottle.CheckAsync`: lock-dan kənar `now` oxusu
Fayl: `src/KompasOS.Infrastructure/Security/InMemoryPinThrottle.cs:42-43`
`GetOrAdd` və `var now = DateTimeOffset.UtcNow;` `lock (s)` blokundan KƏNARDIR. Klassik iki-vaxt problemi: iki paralel çağırış eyni `s` obyektinə fərqli `now`-la daxil olur, `LockedUntil` müqayisəsi ardıcıl deyil. Praktikada minor drift, amma "sabit pəncərə" invariantını pozur.

### 1.11  `PostgresStartupRouteResolver`: Naməlum xətada Login-ə fallback
Fayl: `src/KompasOS.Infrastructure/Database/PostgresStartupRouteResolver.cs:111-118`
`catch (Exception ex)` → `StartupRoute.Login`. Real səbəb (auth failure, network, TLS handshake) log-dan başqa yerə çatmır. Yeni yığılıb heç-vaxt işə salınmamış sistemdə DBA sxemi yaradanda gecikirsə, istifadəçi Recovery / SchemaMissing ekranını görməli olduğu halda "wrong password" tsiklinə düşür.

### 1.12  `PostgresStartupRouteResolver`: sxem-discovery bir dəfə cache olunur
Fayl: `src/KompasOS.Infrastructure/Database/PostgresStartupRouteResolver.cs:43,57`
`_cachedSql` proses ömrü boyu qalır. Rol sütunu (`role_code`/`role`/`system_role`) yoxdursa null qaytarılır və `_cachedSql` null olaraq qalmır (sadəcə return edilir) — hər çağırışda yenidən discovery. Bu yaxşı; problem başqadır: sxemdə fərqli sütun adı varsa (məs. `role_id` FK), `SetupWizard` heç vaxt açılmır, «boş sistem» silent-Login-ə düşür.

---

## Faza 2 — Şərt və hesablama məntiqi

### 2.1  `LeavePenalty.Calculate` — 1 saniyəlik gecikmə 1 dəqiqə cərimələnir
Fayl: `src/KompasOS.Core/Domain/Leaves/LeavePenalty.cs:44-48`
```csharp
var elapsedMinutes = (int)Math.Ceiling(elapsedSeconds / 60d);
var delay = Math.Max(0, elapsedMinutes - allowanceMinutes);
var total = allowanceMinutes + 2 * delay;
```
Nümunə: `requested = 15:00:00`, `actual = 15:15:01`, `allowance = 15` dq → `elapsedSeconds = 901`, `elapsedMinutes = Math.Ceiling(15.0166…) = 16`, `delay = 1`, `total = 15 + 2*1 = 17` dq. Gözlənilən (SPEC bölmə 4 tolerans): 15 dq daxilində qayıtdı, 1 saniyəlik dqiqələmə tolerans əvəzinə cəza yaradır. Boundary `>` deyil `>=` semantikasında — 1 s tolerans yoxdur.

### 2.2  `LeavePenalty.Calculate` — integer overflow qorunmayıb
Fayl: `src/KompasOS.Core/Domain/Leaves/LeavePenalty.cs:48`
`total = allowanceMinutes + 2 * delay` — `int` arifmetikası, `checked` konteksti yoxdur. `allowanceMinutes` və/yaxud `delay` böyük dəyər olsa (məs. NTP yanlış olub gündən sonrakı ayı hesablayır — `elapsedSeconds`-də `long` istifadə olunur amma `elapsedMinutes` int-ə cast edilir) silent overflow olur. `int.MaxValue = 2 147 483 647` dq ≈ 4085 il, real riski aşağı, amma NTP-drift araşdırması aparanda `elapsedSeconds` millard olarsa cast atır.

### 2.3  `FineCalculationUseCase`: vahid qarışması yoxlanılmır
Fayl: `src/KompasOS.Core/UseCases/FineCalculationUseCase.cs:44`
```csharp
var amount = monthlySalary * (rule.PercentOfSalary / 100m);
```
`FineRule.PercentOfSalary` decimal-dır, sərhəd yoxdur. DB-də admin "15% cərimə" niyyəti ilə `0.15` yazsa (əvəzinə `15`), `0.15 / 100 = 0.0015` → cərimə həqiqi 15% əvəzinə 0.015%-lik. Əks halda 15 → 15%, admin `1500` yazsa (typo) → 1500%. Sərhəd (`0 <= PercentOfSalary <= 100`) yoxlaması nə use-case-də, nə də (görünən) `FineRule` konstruktorunda var — vahid qarışması sükutlu keçir.

### 2.4  `FineCalculationUseCase`: işçi tapılmama davranışı IEmployeeSalaryStore-a etibarlanır
Fayl: `src/KompasOS.Core/UseCases/FineCalculationUseCase.cs:43, 59-63`
`GetMonthlyAsync(employeeId)` interface-i `Task<Money>` qaytarır — `Money?` deyil. İmpl işçi tapılmadıqda nə edir? `Money.Zero` qaytarırsa `amount = 0` → "0 AZN cərimə tətbiq olundu" mesajı çıxır, halbuki əsl səbəb "işçi tapılmadı"dır. "İşçi tapılmadı" ilə "sıfır məbləğ" fərqi məlum bug səbəbindən dublikat qorxusu — kontrakt fərqi tələb edir (məs. `Result<Money, NotFound>` və ya throw).

### 2.5  `AnnualLeaveUseCase.ApproveInternalAsync`: kompensasiya iki-fazalı deyil
Fayl: `src/KompasOS.Core/UseCases/AnnualLeaveUseCase.cs:193-204`
`ConsumeBalanceAsync` uğur qaytarır → `request.Approve` throw edir → `RestoreBalanceAsync` çağırılır. Amma `RestoreBalanceAsync` özü DB xətasına düşsə (network flake, tranzaksiya deadlock) exception qat-qat yuxarı qalxır, balans consumed qalır, request PENDING statusunda qalır. Kompensasiya-üçün-kompensasiya (retry queue, ya da DB tərəfli tranzaksiya wrapper) yoxdur. Silent inkonsistent state.

### 2.6  `AnnualLeaveUseCase.ApproveInternalAsync`: audit save-dən sonra, dispatch-dən sonradır
Fayl: `src/KompasOS.Core/UseCases/AnnualLeaveUseCase.cs:206-208`
Sırası: `SaveAsync` → `DispatchAllAsync` → `WriteAsync("annual.approve.granted", ...)`. `InProcessDomainEventDispatcher.DispatchAllAsync` handler xətalarını yığır və sona kimi throw edir — bu halda audit yazısı ATILMIR. Aggregate müstəsna qatlar boyunca qalxır və caller-də "InvalidState" kimi görünmür (audit isə "granted" heç vaxt yazılmaz). CLAUDE.md §5 pozuntusu: "Every ... appeal decision is written to an immutable audit log."

### 2.7  `SalesPointsUseCase`: `AwardAsync` heç bir range check etmir
Fayl: `src/KompasOS.Core/UseCases/SalesPointsUseCase.cs:63-90`
`points: int` konstruktora ötürülür; validasiya `PointsEntry` konstruktorunun `InvalidPointsException`-a bağlıdır. Amma `int.MinValue`-a yaxın dəyər ötürüldükdə `PointsEntry` içində 2 * points və ya cəmləmə aşqar overflow atarsa (görünə bilməyən nüans) — use-case səviyyəsində defense yoxdur. Sərhəd nümunəsi: `points = int.MinValue` → `PointsEntry` "InvalidPoints" throw etsə tutulur (sətir 84), etməsə silent overflow.

---

## Faza 3 — İcazə/təhlükəsizlik

### 3.1  `NavigationService.HasPermission` yalnız rol-defolt üzərindən işləyir
Fayl: `src/KompasOS.UI/Services/NavigationService.cs:108-110`
```csharp
private bool HasPermission(Permission perm)
    => PermissionCatalog.DefaultsByRole.TryGetValue(_actor.ActorRole, out var defaults)
    && defaults.Contains(perm);
```
Şərh (sətir 103-107) etiraf edir ki, per-işçi override oxunmur. Nəticə iki tərəfli səhv:
* **Fail-open**: rol defoltuna daxil olan `perm` üçün UI icazə verir, hətta HR həmin işçidən flag-i geri alsa da.
* **Fail-closed**: `SupabasePermissionService.GrantAsync` ilə fərdi verilmiş flag UI tərəfindən heç zaman görünmür — verilən icazə yalan.
İkiüzlü nəticə: DB-də "revoke" edilmiş icazə UI-da hələ görünür (silent bypass); DB-də verilmiş yeni icazə UI-da görünmür (istifadəçi "səlahiyyətiniz yoxdur" alır). CLAUDE.md non-negotiable: "seeing a section = having permission for it".

### 3.2  `NavigationService.NavigateTo<TView>()` guard bypass
Fayl: `src/KompasOS.UI/Services/NavigationService.cs:51-56`
```csharp
public void NavigateTo<TView>() where TView : UserControl {
    // Tip-ilə naviqasiya adətən developer-triggered — auth guard-a düşmür.
    var view = _sp.GetRequiredService<TView>();
    SetCurrent(view, typeof(TView).Name);
}
```
Kod bazasında hər hansı yer `nav.NavigateTo<AdminDashboardView>()` çağırsa (grep tələb olunmadan hazır bypass) rol/icazə yoxlaması ATLANIR. "Adətən developer-triggered" komment texniki qadağa deyil. Structural fail-open.

### 3.3  `NavigationService.CanAccess`: boş policy açıq buraxır
Fayl: `src/KompasOS.UI/Services/NavigationService.cs:81-101`
Ssenari: `RouteAccessPolicy` `AllowedRoles=[]`, `AnyOfPermissions=[]`, `PreAuthAllowed=false`. Xətt 88 keçilir (Count>0 deyil), xətt 97 keçilir (Count>0 deyil), sətir 100 `return (true, "")`. Auth olunmuş istənilən istifadəçi (`Seller` daxil) route-a girə bilir. `Register(route, viewType, RouteAccessPolicy)`-a səhvən boş policy verilsə silent xəta — heç bir kompilyator/runtime warning.

### 3.4  `PermissionGuard.CanGrant`: naməlum permission ilə uncaught KeyNotFound
Fayl: `src/KompasOS.Core/Domain/Auth/PermissionGuard.cs:33` + `src/KompasOS.Infrastructure/Database/SupabasePermissionService.cs:108,140`
```csharp
var descriptor = PermissionCatalog.ByPermission[permission];
```
`SupabasePermissionService.GrantAsync/RevokeAsync` bu çağırışı wrap etmir. DB-də (mövcud tenant-də) legacy `Permission` enum dəyəri varsa (məs. C# enum-dan çıxarılmış), `KeyNotFoundException` runtime-a çatır → UI-də görünən modal ilə deyil, log-a düşən crash. Fail-open deyil, amma silent-qırılma.

### 3.5  Argon2 pepper boş qəbul olunur (SEC risk təsdiqləndi)
Fayl: `src/KompasOS.Infrastructure/Security/Argon2PinHasher.cs:41-46`
```csharp
_pepper = cfg?.HashPepper ?? string.Empty;
_pepperPrevious = cfg?.HashPepperPrevious;
if (string.IsNullOrEmpty(_pepper))
    _log.LogWarning("KOMPASOS_HASH_PEPPER təyin olunmayıb — PIN hash yalnız salt-la (zəif konfiqurasiya).");
```
Warning-dən sonra `Hash` normal davam edir. `pepper=""` ilə hash-lənmiş PIN yalnız Argon2 (`m=65536, t=3, p=1`) qorunur — 4 rəqəmli PIN 10⁴ variantdır, offline GPU brute-force dəqiqələrlə həll edir. Log-a `pepper_len=0` (`App.xaml.cs:1077` `seed-root.log`) yazılması operator üçün ipucu ola bilər, amma proses işlədilməyə davam edir.

### 3.6  `Argon2PinHasher.IsUsingCurrentPepper` həmişə `true`
Fayl: `src/KompasOS.Infrastructure/Security/Argon2PinHasher.cs:64-71`
Metod həmişə `true` qaytarır ("Bu Argon2 formatında pepper görünmür"), amma şərh "re-hash strategiyası PinAuthUseCase-də tətbiq olunur" deyir. `PinAuthUseCase`-də bu metod ÇAĞIRILMIR (grep təsdiq etdi). Pepper rotasiya olsa, köhnə pepper-lə keçən hash-lər heç vaxt yenilənmir → `HashPepperPrevious` müddətsiz uzanır → 3.5-dəki riskə əlavə surface.

### 3.7  `Argon2PasswordAuthenticator.ParseRole` — naməlum rol SELLER-ə düşür
Fayl: `src/KompasOS.Infrastructure/Security/Argon2PasswordAuthenticator.cs:155-164`
```csharp
_ => SystemRole.Seller,
```
DB-də `role_code = 'SUPER_ADMIN'` (typo, yaxud yeni rol, yaxud kütləvi INSERT-da səhv) olsa, istifadəçi Seller kimi giriş edir. Bu fail-CLOSED (privilege downgrade), amma silent-misconfig — operator "rol niyə göstərilmir?" deyə baş sındırır, `role_code` normalizasiyası olmadığı ortaya çıxmır.

### 3.8  Kiosk səlahiyyət yoxlaması yoxdur
Fayl: `src/KompasOS.UI/ViewModels/KioskShellViewModel.cs:71-82`
PIN "1234" doğrulandıqdan sonra `_session` `Guid.NewGuid()` ilə uydurulur — real işçi rolu, tenant scope, kiosk-icazəsi (məs. `Permission.CanUseKiosk`) heç bir yerdə oxunmur. Bir işçinin kiosk terminalında çalışmağa səlahiyyəti olub-olmaması kontrolsuzdur. Bütün attendance yazıları uydurma tenant-ə gedir — audit-in tenant sərhədi ilə əlaqəsi qırılır.

---

## Faza 4 — Sükutla-uğursuzluq

### 4.1  `PostgresAttendanceEventLogger.LogAsync`: fail-open ALL exceptions
Fayl: `src/KompasOS.Infrastructure/Database/PostgresAttendanceEventLogger.cs:87-91`
```csharp
catch (Exception ex) {
    _log.LogError(ex, "ATTENDANCE_LOG_FAILED {Type} emp={Emp}", evt.Type, evt.EmployeeId);
}
```
Şərh açıq deyir: "fail-open — vaxt ölçmə xətası tətbiqi çökdürməməli". Sonra CLAUDE.md §5: "Every manual override, DB switch, and appeal decision is written to an immutable audit log". `SessionStart`/`BreakStart`/`SessionEnd` audit-critical-dir — DB qısamüddətli düşəndə session start silent itir, işçi sabah maaş hesabında görmür. `_tableExists is null` yolunda (sətir 58-66) da eyni: cədvəl yoxdursa yalnız warning, sonra hər çağırış `_tableExists == true` şaxəsinə yıxılmır, event yalnız app log-a düşür.

### 4.2  `PostgresAttendanceEventLogger`: `_tableExists` invalidation yoxdur
Fayl: `src/KompasOS.Infrastructure/Database/PostgresAttendanceEventLogger.cs:23,58-66`
`_tableExists` bir dəfə cache olunur (heç bir concurrency guard da yoxdur — iki paralel çağırış eyni anda check edə bilər, minor amma qeyd). DBA sonradan sxemi tətbiq etsə, proses restart olmadan cədvəl "hələ də yoxdur" hesab olunur. Silent audit gap.

### 4.3  `PostgresStartupRouteResolver`: kritik xətanı `Login`-lə maskələyir
Fayl: `src/KompasOS.Infrastructure/Database/PostgresStartupRouteResolver.cs:111-118`
Auth failure, TLS xətası, DNS problemi — hamısı `StartupRoute.Login`. İstifadəçi Recovery / ConfigMissing ekranını görməli olduğu halda giriş ekranında "wrong credentials" tsiklinə düşür. Log-a baxmasa səbəbi tapa bilməz — dəstək bileti sayı artır.

### 4.4  `SystemClock.NowAsync` həmişə `ServerVerified` qaytarır
Fayl: `src/KompasOS.Infrastructure/Database/SystemClock.cs:17-18`
```csharp
public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(...)
    => Task.FromResult((DateTimeOffset.UtcNow, TimeTrustLevel.ServerVerified));
```
`LeaveVerificationUseCase`, `AnnualLeaveUseCase`, `SalesPointsUseCase`, `FineIssuanceUseCase` — hamısı `TimeTrustLevel.Untrusted` üzərindən "vaxt-kritik əməliyyat bloklama" məntiqinə güvənir. Impl heç vaxt Untrusted qaytarmadığından bütün NTP/monotonic mühafizələr ölü koddur. CLAUDE.md non-negotiable: "based on VERIFIED time, never the operator's click timestamp" — clock skew olduqda cərimələr yanlış vaxta bağlanır və biri fərqinə varmır.

### 4.5  `SupabaseAuditLog.WriteAsync`: bootstrap-da sükutla Serilog-a düşür
Fayl: `src/KompasOS.Infrastructure/Database/SupabaseAuditLog.cs:60-68`
`_source is null` halında (config yoxdur) audit yazısı yalnız Serilog-a `INFO` səviyyəsində düşür və method uğurla qayıdır. Şərh "İstifadəçi PIN daxil etməyə çatanda config artıq var olacaq" iddia edir, amma runtime-da config faylının intermittent problemi (icazə xətası, disk dolu) eyni yola düşür — audit sükutla bir sətir INFO log-a çevrilir. Konfiqurasiya varsa istisna qaldırıldığı üçün rollback işləyir (yaxşı), amma "bootstrap" şərtinin qapıçısı yalnız DSN-dir; DB down olub source null qaytarırsa yenə "bootstrap" kimi hesab olunacaqmı — GetSourceAsync-də DSN yoxdursa null qaytarır, DB down deyilsə source yaradılır və çağırış sonra istisna atır. Marjin xətası: DSN-in intermittent oxunması hallarında.

### 4.6  `Argon2PasswordAuthenticator.LoginAsync`: SQL exception `Error`-lə maskələnir
Fayl: `src/KompasOS.Infrastructure/Security/Argon2PasswordAuthenticator.cs:148-152`
```csharp
catch (Exception ex) {
    _log.LogError(ex, "PasswordLogin exception");
    return new(PasswordLoginOutcome.Error, DiagnosticMessage: "Xəta baş verdi. Log-a baxın.");
}
```
İstifadəçi "Xəta baş verdi" görüb parolunu yenidən yığır. SQL syntax error, tenant filter mismatch, network xətası — hamısı eyni. `LoginViewModel` bunu snackbar-a çıxarır, amma səbəb log-a məhdurdur (istifadəçi log göndərmək məcburiyyətində qalır).

### 4.7  `InProcessDomainEventDispatcher`: aggregate throw audit-i pozur
Fayl: `src/KompasOS.Infrastructure/Database/InProcessDomainEventDispatcher.cs:44-52`
Handler istisnası tutulur, aggregate edilir, sona kimi throw edilir. Use-case-lər (`AnnualLeaveUseCase:206-208`, `LeaveVerificationUseCase:205-208`, `SalesPointsUseCase:87-88`) `Dispatch` sonra `Audit` çağırır — aggregate throw edilsə audit yazısı ATILMIR. `Save` isə artıq baş verib. Sıra `Save → Audit → Dispatch` olsa problem olmazdı, amma indi əksinədir.

### 4.8  `App.xaml.cs` diaqnostika `catch { }`-ları
Fayl: `src/KompasOS.UI/App.xaml.cs:1046, 1164, 1217`
```csharp
finally { try { File.WriteAllLines(diagPath, diag); } catch { } }
```
Diaqnostik faylın yazılması disk dolu / icazə xətası ilə silent uğursuz. Bug araşdırması üçün lazım olan log kalsının özü qeyd olunmadan itir. Kiçik risk, amma model olaraq təkrarlanır.

### 4.9  `SupabaseFineRepository`, `SupabaseEmployeeCredentialsStore`, `SupabaseOpsRepositories` — `return null` "not-found" ilə "no-source" fərqləndirmir
Fayl: `src/KompasOS.Infrastructure/Database/SupabaseEmployeeCredentialsStore.cs:48, 64, 76`; `SupabaseFineRepository.cs:120, 153`; `SupabaseOpsRepositories.cs:97, 111, 169, 182, 239, 252, 382, ...`
`GetSourceAsync` DSN yoxsa `null` qaytarır; `Get*Async` metodu `null` alanda erkən `return null`. `Reader.Read` false olsa da `return null`. Çağıran (məs. `PinAuthUseCase.AuthenticateAsync` sətir 41: `if (creds is null || creds.IsDeactivated)`) hər iki halı eyni cür `Deactivated` kimi rəhbər tutur. "Config yoxdur" istisna daha yüksək səviyyəyə qaldırılmalı idi (fail-fast). İndi kiosk pin girişində "hesab deaktivdir" görünəcək — istifadəçi əvəzinə admin-i axtaracaq.

### 4.10  `Argon2PinHasher.EnsureLoaded` sync-over-async
Fayl: `src/KompasOS.Infrastructure/Security/Argon2PinHasher.cs:36-46`
```csharp
_initGate.Wait();
var cfg = _config.LoadAsync().GetAwaiter().GetResult();
```
UI thread-də çağırılsa (Hash/Verify sync API-dir), `LoadAsync` I/O-suna bloklanır — deadlock potensialı SynchronizationContext-lı mühitdə. Python versiyasının məlum "freeze" bug-larının reintroduksiyası riski (CLAUDE.md xəbərdarlıq). Async konfiq oxumaq iddiası var, amma sinxron çıxış yolu istisna riski daşıyır.

---

## Yekun cədvəl

| # | Kateqoriya | Fayl:Sətir | Şübhə | Konkret nümunə | Risk |
|---|---|---|---|---|---|
| 1 | State | KompasOS.UI/ViewModels/KioskShellViewModel.cs:65 | Kiosk-da hardcoded PIN "1234" | Prod-a düşən placeholder | Kritik |
| 2 | State | KompasOS.UI/ViewModels/KioskShellViewModel.cs:129 | `lockDlg.ShowDialog()` return-i yoxlanılmır | Alt+F4 → BreakEnd audit-ə saxta yazılır | Kritik |
| 3 | State | KompasOS.UI/ViewModels/KioskShellViewModel.cs:97-154 | async event handler-lər `_session`-a lock-suz toxunur | Break + Logout race → NRE, kiosk crash | Yüksək |
| 4 | State | KompasOS.UI/ViewModels/KioskShellViewModel.cs:78,111 | PIN plaintext yaddaşda | Crash dump PIN-i açır | Yüksək |
| 5 | State | KompasOS.Core/UseCases/PinAuthUseCase.cs:70-80 | TOTP failure FailedAttempts-i artırmır | 10⁶ TOTP brute-force sərbəst | Kritik |
| 6 | State | KompasOS.Core/UseCases/PinAuthUseCase.cs:56-66 | FailedAttempts read-modify-write TOCTOU | 2 paralel bad PIN → 1 increment | Orta |
| 7 | State | KompasOS.Infrastructure/Security/InMemorySessionManager.cs:167 | Kiosk profili anında expire olur | Issue sonra hər Validate `null` | Yüksək |
| 8 | State | KompasOS.Infrastructure/Security/InMemorySessionManager.cs:33-35 | Sessiya evict etməyəndə yaddaş sızır | Uzun-müddət admin proses OOM | Orta |
| 9 | State | KompasOS.Infrastructure/Security/InMemorySessionManager.cs:117-124 | TouchAsync expiry yoxlamır | Expired sessiya "aktiv" görünür | Aşağı |
| 10 | State | KompasOS.Infrastructure/Security/InMemoryPinThrottle.cs:42-43 | `now` lock-dan kənar | Sabit-pəncərə invariantı pozulur | Aşağı |
| 11 | State | KompasOS.Infrastructure/Database/PostgresStartupRouteResolver.cs:111 | Naməlum xətada `Login`-ə fallback | DB down → Recovery əvəzinə login loop | Yüksək |
| 12 | State | KompasOS.Infrastructure/Database/PostgresStartupRouteResolver.cs:57 | Rol sütunu tapılmayanda silent Login | Yeni sxem (`role_id`) → SetupWizard heç açılmır | Orta |
| 13 | Hesablama | KompasOS.Core/Domain/Leaves/LeavePenalty.cs:46 | `Math.Ceiling` — 1 s → 1 dq | 15:15:01, allowance 15 → total 17 dq | Yüksək |
| 14 | Hesablama | KompasOS.Core/Domain/Leaves/LeavePenalty.cs:48 | int overflow yoxlanmır | Böyük drift halında `total` negativ | Aşağı |
| 15 | Hesablama | KompasOS.Core/UseCases/FineCalculationUseCase.cs:44 | `PercentOfSalary` sərhədi yoxdur | 0.15 vs 15 vs 1500 — hamısı qəbul | Yüksək |
| 16 | Hesablama | KompasOS.Core/UseCases/FineCalculationUseCase.cs:43 | "İşçi yoxdur" ≠ "0 məbləğ" fərqi qorunmur | GetMonthlyAsync 0 → cərimə 0 sükutla | Yüksək |
| 17 | Hesablama | KompasOS.Core/UseCases/AnnualLeaveUseCase.cs:193-204 | RestoreBalance uğursuz olsa balans consumed qalır | Deadlock → inkonsistent state | Yüksək |
| 18 | Hesablama | KompasOS.Core/UseCases/AnnualLeaveUseCase.cs:206-208 | Dispatch throw etsə audit atlanır | Approve olub, audit-də yoxdur | Kritik |
| 19 | Hesablama | KompasOS.Core/UseCases/SalesPointsUseCase.cs:63 | `points` range check use-case-də yoxdur | int.MinValue → overflow riski aqreqatda | Aşağı |
| 20 | İcazə | KompasOS.UI/Services/NavigationService.cs:108-110 | HasPermission yalnız rol defoltuna baxır | Fərdi grant/revoke ignor olunur | Kritik |
| 21 | İcazə | KompasOS.UI/Services/NavigationService.cs:51-56 | `NavigateTo<TView>()` guard bypass | Hər kim çağıra bilər — icazəsiz view | Yüksək |
| 22 | İcazə | KompasOS.UI/Services/NavigationService.cs:81-101 | Boş policy → auth-only istifadəçi keçir | Register-də boş policy silent açır | Yüksək |
| 23 | İcazə | KompasOS.Core/Domain/Auth/PermissionGuard.cs:33 | Naməlum permission → uncaught KeyNotFound | Legacy enum → UI crash | Orta |
| 24 | İcazə | KompasOS.Infrastructure/Security/Argon2PinHasher.cs:41-46 | Pepper boş qəbul edilir (warning only) | 4 rəqəm PIN offline brute-force | Kritik |
| 25 | İcazə | KompasOS.Infrastructure/Security/Argon2PinHasher.cs:64-71 | `IsUsingCurrentPepper` həmişə true, çağırılmır | Pepper rotasiya no-op | Orta |
| 26 | İcazə | KompasOS.Infrastructure/Security/Argon2PasswordAuthenticator.cs:155-164 | Naməlum rol → Seller | Typo-lu `role_code` privilege downgrade | Orta |
| 27 | İcazə | KompasOS.UI/ViewModels/KioskShellViewModel.cs:71-82 | Kiosk-a girişdə rol/scope/tenant yoxlanmır | Uydurma GUID-lərlə audit yazısı | Kritik |
| 28 | Silent | KompasOS.Infrastructure/Database/PostgresAttendanceEventLogger.cs:87-91 | Bütün exception fail-open | Session start audit-də yoxdur | Kritik |
| 29 | Silent | KompasOS.Infrastructure/Database/PostgresAttendanceEventLogger.cs:23,58 | `_tableExists` invalidation yoxdur | DDL sonra restart məcburi | Orta |
| 30 | Silent | KompasOS.Infrastructure/Database/PostgresStartupRouteResolver.cs:111 | Bütün xətalar `Login` ilə maskələnir | Real səbəb yalnız log-da | Yüksək |
| 31 | Silent | KompasOS.Infrastructure/Database/SystemClock.cs:17-18 | Həmişə `ServerVerified` | Bütün `UntrustedClock` guard-ları ölü kod | Kritik |
| 32 | Silent | KompasOS.Infrastructure/Database/SupabaseAuditLog.cs:60-68 | Bootstrap-da audit yalnız Serilog | Konfiq intermittent → silent audit gap | Orta |
| 33 | Silent | KompasOS.Infrastructure/Security/Argon2PasswordAuthenticator.cs:148-152 | Bütün SQL istisna generic "Error" | Səbəb istifadəçidən gizlənir | Aşağı |
| 34 | Silent | KompasOS.Infrastructure/Database/InProcessDomainEventDispatcher.cs:44-52 | Aggregate throw audit-i pozur | Save olub, Dispatch atır, Audit heç vaxt yazmır | Kritik |
| 35 | Silent | KompasOS.UI/App.xaml.cs:1046,1164,1217 | `catch { }` diaqnostika yazısında | Bug araşdırma faylı silent itir | Aşağı |
| 36 | Silent | KompasOS.Infrastructure/Database/SupabaseEmployeeCredentialsStore.cs:48,64,76 | `null` = "not found" = "no DSN" | Kiosk-da "hesab deaktiv" səhv mesajı | Yüksək |
| 37 | Silent | KompasOS.Infrastructure/Security/Argon2PinHasher.cs:36-46 | sync-over-async I/O UI thread-də bloklaya bilər | Python freeze bug reintroduksiyası | Yüksək |

---

**Yekun statistika:** 37 tapıntı — 9 Kritik, 13 Yüksək, 10 Orta, 5 Aşağı. Ən böyük konsentrasiya: (a) Kiosk state machine (5 tapıntı, əksəriyyəti Kritik), (b) `IServerClock` mock impl-i bütün vaxt-mühafizələrini xəbərsiz ölü koda çevirir, (c) `NavigationService` icazə qatı per-user override oxumur — CLAUDE.md-nin "seeing = permission" invariantını hər iki tərəfdə pozur.
