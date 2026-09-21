using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — Morning Check-in STEP A/B/C axını.
/// <list type="bullet">
/// <item><b>STEP A:</b> Server vaxtı yoxlaması (lokal saata ETİBAR EDILMIR)</item>
/// <item><b>STEP B:</b> PIN + Face Control (18 anti-fraud bənd)</item>
/// <item><b>STEP C:</b> Kamera Operatoru təsdiqi (dual-control)</item>
/// </list>
/// Hər addım <see cref="IAuditLog"/>-a yazılır. Faktiki attendance_records INSERT-i
/// <see cref="IAttendanceStore"/>-un öz üzərinədir (server-side trigger vaxtı zəmanətli edir).
/// <para>
/// <b>Batch D — Wave 10 D3 StoreScope integration:</b> <see cref="StartAsync"/>
/// <see cref="StoreScope"/> və işçinin bağlı olduğu <c>employeeStoreId</c> qəbul edir.
/// <b>Camera Operator STRUCTURAL olaraq <see cref="StoreScope.SingleStore"/> daşıyır</b> —
/// başqa mağazanın işçisinin check-in-inə əl atsa fail-closed
/// (<see cref="StoreScopeViolationException"/>) atılır. HR_Admin
/// (<see cref="StoreScope.AllStores"/>) hər hansı mağazanın işçisini keçirə bilər;
/// Store Manager isə öz mağaza siyahısındakı işçilər üçün keçir.
/// <b>Niyə method parametri</b> (constructor accessor deyil): UI kiosk cari mağazanı
/// login zamanı bilir və işçini seçəndə <c>employees.store_id</c>-ni onsuz da əlində
/// saxlayır (kiosk enrollment). Method arg defense-in-depth qatıdır — repo query onsuz
/// da scope-filtered olacaq, UC assertion isə audit-critical alarm channel-ə yazır.
/// </para>
/// </summary>
public sealed class MorningCheckInUseCase
{
    private readonly IServerClock _clock;
    private readonly IPinHasher _hasher;
    private readonly IEmployeeCredentialsStore _creds;
    private readonly IFaceControlService _face;
    private readonly IAttendanceStore _attendance;
    private readonly IAuditLog _audit;
    private readonly KompasOS.Core.Domain.Policies.ISystemLimits? _limits;

    /// <param name="limits">
    /// Y-35 — PIN kilid parametrləri (<c>PIN_MAX_FAILED_ATTEMPTS</c>, <c>PIN_LOCKOUT_MINUTES</c>).
    /// <para>
    /// <b>Niyə burada da lazımdır:</b> bu axın <see cref="PinAuthUseCase"/> ilə EYNİ sayğac
    /// sütunlarını (<c>pin_failed_attempts</c>, <c>pin_locked_until</c>) yazır. Biri Root-un
    /// dəyərini, digəri hardcode 5/15-i işlətsəydi, eyni hesab iki fərqli qaydaya görə
    /// kilidlənərdi — istifadəçi üçün izahsız davranış.
    /// </para>
    /// <c>null</c> → <see cref="PinPolicy.Default"/>.
    /// </param>
    public MorningCheckInUseCase(
        IServerClock clock,
        IPinHasher hasher,
        IEmployeeCredentialsStore creds,
        IFaceControlService face,
        IAttendanceStore attendance,
        IAuditLog audit,
        KompasOS.Core.Domain.Policies.ISystemLimits? limits = null)
    {
        _clock = clock;
        _hasher = hasher;
        _creds = creds;
        _face = face;
        _attendance = attendance;
        _audit = audit;
        _limits = limits;
    }

    /// <summary>
    /// STEP A → STEP B keçidi (STEP C dual-control — operator ekranından).
    /// Uğurlu halda <see cref="WorkerState.CheckingIn"/> vəziyyəti yaradır; STEP C təsdiqi
    /// ayrı use-case-də (<see cref="AttendanceApprovalUseCase"/>) həyata keçirilir.
    /// <para>
    /// Wave 10 D3: <paramref name="actorStoreScope"/> Camera Operator kioskun bağlı olduğu
    /// tək mağazanı əhatə edir (<see cref="StoreScope.SingleStore"/>);
    /// <paramref name="employeeStoreId"/> isə yoxlanılan işçinin bağlı olduğu mağazadır.
    /// Uyğunsuzluqda <see cref="StoreScopeViolationException"/> fail-closed atılır — sonrakı
    /// PIN/Face yoxlamaları çağırılmır (istisna adit alarm-a düşür).
    /// </para>
    /// </summary>
    public async Task<CheckInResult> StartAsync(
        StoreScope actorStoreScope,
        Guid employeeId,
        Guid employeeStoreId,
        string pin,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 10 D3 scope check — STEP A-dan ƏVVƏL. Motivasiya: STEP A kifayət qədər
        // ucuz olsa da (server vaxtı), assertion sıralaması "authorization first" qaydasına
        // uyğun olmalıdır — səlahiyyəti/scope-u olmayan aktor üçün heç bir sonrakı iş yolu
        // (audit-də belə "attempted_checkin" göstərilmir; StoreScopeViolationException özü
        // security-critical audit yoluna qoşulur).
        actorStoreScope.Assert(employeeStoreId, "checkin.step_a");

        return await StartInternalAsync(actorStoreScope.Tenant, employeeId, pin, ct).ConfigureAwait(false);
    }

    // ─── Y-04 (qalıq): köhnə `StartAsync(Guid, string, ct)` [Obsolete] overload-u SİLİNDİ.
    //
    // O, `TenantScope.Root` ötürürdü, yəni: mağaza sərhədi assertion-ı atlanırdı, credential
    // oxu/yazısında tenant filtri sönürdü, audit sətrinin `tenant_id`-si NULL düşürdü — və
    // Y-35-dən sonra PIN kilid limitləri də cross-tenant oxunmağa başlayardı. `[Obsolete]`
    // yalnız XƏBƏRDARLIQ verir, QAPI BAĞLAMIR: bu gün layihədə eyni naxışın başqa nümunəsi
    // də göründü. Produksiyada bu overload-un HEÇ BİR çağıranı yox idi (yalnız testlər),
    // ona görə saxlamağın qiyməti sırf risk idi.
    //
    // Silinmə tək başına kifayət etmir — `StoreScope.AllStores(TenantScope.Root)` eyni yolu
    // yenidən açardı. Ona görə aşağıda Root scope AÇIQ şəkildə rədd edilir.

    private async Task<CheckInResult> StartInternalAsync(TenantScope scope, Guid employeeId, string pin, CancellationToken ct)
    {
        // Y-04 fail-closed: check-in HƏMİŞƏ konkret tenant-ın işçisinə aiddir. Root scope
        // RLS-i söndürür (`app.is_master='true'`) və audit izini tenant-sız qoyur; vendor
        // cross-tenant check-in üçün legitim ssenari YOXDUR.
        if (scope.IsRoot)
            throw new InvalidOperationException(
                "Check-in Root (cross-tenant) scope ilə aparıla bilməz — işçinin öz tenant " +
                "scope-u ötürülməlidir (Y-04, SEC-008 fail-closed).");

        var (serverTime, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("checkin.step_a.untrusted_clock", employeeId, scope, ct).ConfigureAwait(false);
            return new CheckInResult(CheckInOutcome.UntrustedClock, null);
        }
        // Pepper yüklənməsi ilə yarışı bağlayır — bax `PinAuthUseCase`-dəki eyni qeyd.
        // Kiosk check-in ekranı açılışdan dərhal sonra PIN qəbul edə bilər.
        await _hasher.PreloadAsync(ct).ConfigureAwait(false);

        var creds = await _creds.GetAsync(scope, employeeId, ct).ConfigureAwait(false);

        // ─────────────────────────────────────────────────────────────────────
        // TƏHLÜKƏSİZLİK FIX — LOCKOUT BYPASS BAĞLANDI.
        //
        // Əvvəl bu metod `_hasher.Verify`-i BİRBAŞA çağırırdı: `creds.FailedAttempts`
        // oxunmurdu, `creds.LockedUntilUtc` yoxlanmırdı, `UpdateAttemptsAsync`
        // çağırılmırdı. Nəticə:
        //   (a) 4 rəqəmli PIN (10 000 variant) kiosk check-in ekranından limitsiz
        //       brute-force edilə bilirdi;
        //   (b) `PinAuthUseCase` tərəfindən KİLİDLƏNMİŞ hesab bu alternativ giriş
        //       nöqtəsindən hələ də daxil ola bilirdi — bütün lockout mexanizmi
        //       yan keçilirdi.
        // İndi `PinAuthUseCase` ilə eyni sayğac/kilid store-undan keçir.
        // ─────────────────────────────────────────────────────────────────────
        if (creds is null || creds.IsDeactivated)
        {
            await _audit.WriteAsync("checkin.step_b.invalid_pin", employeeId, scope, ct).ConfigureAwait(false);
            return new CheckInResult(CheckInOutcome.InvalidPin, null);
        }

        if (creds.LockedUntilUtc is DateTimeOffset lockedUntil && lockedUntil > serverTime)
        {
            await _audit.WriteAsync("checkin.step_b.pin_locked", employeeId, scope, ct).ConfigureAwait(false);
            return new CheckInResult(CheckInOutcome.PinLocked, null);
        }

        if (string.IsNullOrEmpty(creds.PinHash) || !_hasher.Verify(pin, creds.PinHash))
        {
            // Y-35: hədd və müddət Root-un `system_limits` sətrindən oxunur — `PinAuthUseCase`
            // ilə EYNİ mənbədən, çünki hər ikisi eyni sayğac sütunlarını yazır.
            var policy = _limits is null
                ? PinPolicy.Default
                : await PinPolicy.LoadAsync(_limits, scope, ct).ConfigureAwait(false);

            var newFailed = creds.FailedAttempts + 1;
            DateTimeOffset? newLocked = newFailed >= policy.MaxFailedAttempts
                ? serverTime.AddMinutes(policy.LockoutMinutes)
                : null;
            await _creds.UpdateAttemptsAsync(scope, employeeId, newFailed, newLocked, ct).ConfigureAwait(false);
            await _audit.WriteAsync("checkin.step_b.invalid_pin", employeeId, scope, ct).ConfigureAwait(false);
            return new CheckInResult(
                newLocked is not null ? CheckInOutcome.PinLocked : CheckInOutcome.InvalidPin, null);
        }

        // Uğurlu PIN — sayğac sıfırlanır (PinAuthUseCase ilə eyni davranış).
        await _creds.UpdateAttemptsAsync(scope, employeeId, 0, null, ct).ConfigureAwait(false);
        // Y-10: scope ÖTÜRÜLÜR — etalon üz vektoru RLS ilə qorunan `employees` sətrindədir.
        // Scope-suz çağırış heç nə tapmayib «qeydiyyat yoxdur» qaytarardi.
        var face = await _face.VerifyAsync(scope, employeeId, FaceGatePoint.StepA, ct).ConfigureAwait(false);

        // TƏHLÜKƏSİZLİK FIX (fail-open → fail-closed):
        // Əvvəl yalnız `Locked` və `Blocked` bloklanırdı — enum-un 8 dəyərindən 2-si.
        // `Retry`, `ManualApprovalRequired`, `DualControlRequired`, `NotApplicable`
        // sükutla KEÇİRDİ. Yəni kamera yad şəxs üçün `Retry, Score=0.31` qaytardıqda
        // davamiyyət qeydi yaradılırdı. İndi ALLOW-LIST: yalnız açıq şəkildə icazə
        // verilmiş nəticələr keçir, qalan hər şey (yeni əlavə olunan enum dəyərləri
        // daxil) rədd olunur.
        switch (face.Outcome)
        {
            // ═══ `NotApplicable` KEÇİR — 2026-09-21 düzəlişi ═══
            //
            // NƏ SINMIŞDI: yuxarıdakı allow-list düzgün bir qüsuru (fail-open) həll
            // edərkən `NotApplicable`-ı da blok siyahısına saldı. Lakin `NotApplicable`
            // «qapı RƏDD ETDİ» demək DEYİL — «qapı TƏTBİQ OLUNMUR» deməkdir: işçinin üz
            // qeydiyyatı yoxdur, yaxud ONNX model faylları quraşdırılmayıb (CLAUDE.md §4,
            // «möhtəşəm deqradasiya»).
            //
            // NƏTİCƏ ÖLÇÜLDÜ (QA iş günü ssenarisi): model faylları olmayan quraşdırmada
            // — yəni HAZIRKI buraxılışda — hər səhər girişi `face_blocked:NotApplicable`
            // ilə dayanırdı. Yeni işə götürülmüş işçi ümumiyyətlə işə başlaya bilmirdi;
            // davamiyyət sistemi bütövlükdə ölü idi və heç bir ekranda səbəb görünmürdü.
            //
            // Qərar kod bazasında ARTIQ VAR: `FaceControlUseCase.AllowsOperation` və onun
            // şərhi məhz bu halı təsvir edir — «praktiki nəticəsi: səhər növbəsi açıla
            // bilməyən mağaza». Burada onu TƏKRAR yazmaq əvəzinə həmin funksiya çağırılır:
            // iki nüsxə olduğu üçün biri düzələndə digəri sükutla köhnəlmişdi.
            case var allowed when FaceControlUseCase.AllowsOperation(allowed):
                break; // keç

            case FaceGateOutcome.ManualApprovalRequired:
            case FaceGateOutcome.DualControlRequired:
                // Bu budaqlar əvvəl ÖLÜ KOD idi (heç vaxt icra olunmurdu, çünki
                // yuxarıdakı şərt onları keçirirdi). İndi operator təsdiqinə yönləndirilir,
                // amma davamiyyət qeydi hələ yaradılmır.
                await _audit.WriteAsync($"checkin.step_b.face_needs_approval:{face.Outcome}",
                    employeeId, scope, ct).ConfigureAwait(false);
                return new CheckInResult(CheckInOutcome.FaceRejected, null);

            default:
                // Retry, Blocked, Locked + gələcəkdə əlavə olunan hər şey. Bunlar qapının
                // TƏTBİQ OLUNUB RƏDD ETDİYİ hallardır — `NotApplicable`-dan fərqi budur.
                await _audit.WriteAsync($"checkin.step_b.face_blocked:{face.Outcome}",
                    employeeId, scope, ct).ConfigureAwait(false);
                return new CheckInResult(CheckInOutcome.FaceRejected, null);
        }
        var attendanceId = await _attendance.CreatePendingAsync(employeeId, serverTime, ct).ConfigureAwait(false);
        await _audit.WriteAsync("checkin.step_b.pending", employeeId, scope, ct).ConfigureAwait(false);
        return new CheckInResult(CheckInOutcome.PendingOperatorApproval, attendanceId);
    }
}

public enum CheckInOutcome
{
    UntrustedClock = 0,
    InvalidPin = 1,
    FaceRejected = 2,
    PendingOperatorApproval = 3,
    Verified = 4,
    /// <summary>PIN sayğacı həddi keçdi — hesab müvəqqəti kilidlidir (PinAuthUseCase ilə ortaq kilid).</summary>
    PinLocked = 5
}

public sealed record CheckInResult(CheckInOutcome Outcome, Guid? AttendanceId);

public interface IServerClock
{
    /// <summary>SPEC — server vaxtı (NTP-yə qarşı yoxlanmış). Lokal DateTime.Now istifadə OLUNMUR.</summary>
    Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// STEP C təsdiqinin nəticəsi — <b>yalnız <c>bool</c> DEYİL</b>.
/// <para>
/// <b>Niyə genişləndi:</b> əvvəl <c>VerifyAsync</c> yalnız «alındı/alınmadı» qaytarırdı və
/// təsdiqlənən sətrin GECİKMƏ məlumatı (<c>is_late</c>, <c>late_minutes</c>) itirdi. İşə
/// gecikmə cəriməsi məhz həmin dəyərlərdən hesablandığı üçün çağıran qat onları AYRICA
/// SELECT ilə oxumalı olardı — bu isə UPDATE ilə SELECT arasında yarış pəncərəsi açardı
/// (sətir bu aralıqda dəyişə bilər). İndi dəyərlər EYNİ atomik <c>UPDATE … RETURNING</c>-dən
/// gəlir: cərimənin bazası təsdiq anında DB-nin gördüyü faktdır.
/// </para>
/// <para>
/// <b>Nullable identifikatorlar:</b> <see cref="Ok"/> <c>false</c> olduqda (sətir yoxdur və ya
/// artıq qərar alıb) heç bir sütun oxunmur — uydurma <see cref="Guid.Empty"/> qaytarmaq
/// «tenant tapılmadı» ilə «tenant sıfırdır» hallarını qarışdırardı.
/// </para>
/// </summary>
/// <param name="Ok">Sətir FAKTİKİ olaraq bu çağırışla VERIFIED oldu.</param>
/// <param name="TenantId">Təsdiqlənən sətrin tenant-ı (cərimə və audit üçün — Root sentinel DEYİL).</param>
/// <param name="EmployeeId">Cərimənin yazılacağı işçi.</param>
/// <param name="StoreId">Cərimənin yazılacağı mağaza (StoreScope assertion-u üçün).</param>
/// <param name="IsLate">İşçi növbənin başlanğıcına gecikibmi (<c>LATE_TOLERANCE_MINUTES</c> güzəştindən sonra).</param>
/// <param name="LateMinutes">Gecikmə dəqiqələri — cərimə düsturunun bazası.</param>
public sealed record AttendanceVerifyResult(
    bool Ok,
    Guid? TenantId,
    Guid? EmployeeId,
    Guid? StoreId,
    bool IsLate,
    int LateMinutes)
{
    /// <summary>Sətir toxunulmadı (yoxdur və ya artıq qərar alıb) — idempotent NOOP.</summary>
    public static readonly AttendanceVerifyResult NotApplied =
        new(false, null, null, null, false, 0);
}

/// <summary>
/// Kamera Operatorunun təsdiq növbəsindəki bir sətir.
/// <para>
/// <b>Niyə ayrıca oxu tipi:</b> növbə ekranı YALNIZ göstərmək üçün lazım olanı alır —
/// aqreqatın özünü (<c>AttendanceRecord</c>) çıxarsaydıq UI qatı domen mutasiya metodlarına
/// (<c>Verify</c>, <c>Reject</c>) birbaşa çata bilərdi və qərar use-case-i yan keçərdi.
/// </para>
/// </summary>
/// <param name="RequestedAtUtc">İşçinin kioskda «gəldim» dediyi an — operator gecikməni bununla görür.</param>
public sealed record PendingCheckIn(
    Guid AttendanceId,
    Guid TenantId,
    Guid EmployeeId,
    Guid StoreId,
    string EmployeeName,
    string? PositionName,
    DateTimeOffset RequestedAtUtc);

public interface IAttendanceStore
{
    Task<Guid> CreatePendingAsync(Guid employeeId, DateTimeOffset serverTime, CancellationToken cancellationToken = default);

    /// <summary>
    /// Operator təsdiqini gözləyən BUGÜNKÜ sətirlər (ən köhnə əvvəl — gözləmə müddəti
    /// prioritetdir).
    ///
    /// <para>
    /// <b>Default: DƏSTƏKLƏNMİR.</b> Port-un mövcud test qoşmaları bu üzvü yazmağa məcbur
    /// deyil; sükutla BOŞ siyahı qaytarmaq isə ən pis variant olardı — operator «növbə
    /// boşdur» görüb işçiləri gözlətdiyini bilməzdi.
    /// </para>
    /// </summary>
    /// <param name="storeId">
    /// <c>null</c> → tenant-in bütün mağazaları (CEO/HR görünüşü). Kamera Operatoru üçün
    /// çağıran öz mağazasını ötürür — scope assertion-ı use-case qatındadır.
    /// </param>
    Task<IReadOnlyList<PendingCheckIn>> ListPendingAsync(
        Guid tenantId, Guid? storeId, int limit, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(
            "Bu davamiyyət adapteri gözləyən təsdiq siyahısını dəstəkləmir.");

    /// <summary>
    /// STEP C təsdiqi. Sətri <c>PENDING_VERIFICATION → VERIFIED</c> keçirir və gecikmə
    /// məlumatı ilə birlikdə qaytarır (bax <see cref="AttendanceVerifyResult"/>).
    /// Sətir yoxdursa və ya artıq qərar alıbsa <see cref="AttendanceVerifyResult.NotApplied"/>.
    /// </summary>
    Task<AttendanceVerifyResult> VerifyAsync(Guid attendanceId, Guid verifiedByOperatorId, CancellationToken cancellationToken = default);

    Task<bool> RejectAsync(Guid attendanceId, Guid rejectedByOperatorId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// SAGA KOMPENSASİYASI — təsdiqdən sonrakı addım (cərimə) uğursuz olarsa sətri
    /// <c>VERIFIED → PENDING_VERIFICATION</c> geri qaytarır.
    /// <para>
    /// <b>Niyə lazımdır:</b> təsdiq və cərimə iki AYRI aqreqatdır; ikisi bir transaksiyada
    /// deyil. Kompensasiyasız qalsaydı davamiyyət «təsdiqləndi» görünərdi, cərimə isə heç vaxt
    /// yazılmazdı — operator təkrar cəhd edə bilməzdi, çünki sətir artıq
    /// <c>PENDING_VERIFICATION</c> deyildi (idempotentlik şərti onu bloklayır). Naxış
    /// <c>LeaveVerificationUseCase.TryCompensateVerificationAsync</c> ilə eynidir.
    /// </para>
    /// <para>
    /// <paramref name="verifiedByOperatorId"/> şərtə daxildir: yalnız TƏSDİQİ EDƏN operatorun
    /// sətri geri qaytarılır — başqa operatorun paralel təsdiqi sükutla ləğv olunmasın.
    /// </para>
    /// </summary>
    Task<bool> RevertVerificationAsync(Guid attendanceId, Guid verifiedByOperatorId, CancellationToken cancellationToken = default);
}
