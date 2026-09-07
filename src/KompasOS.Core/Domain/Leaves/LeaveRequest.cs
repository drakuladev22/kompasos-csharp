using System;
using System.Collections.Generic;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Domain.Leaves;

// ---------------------------------------------------------------------------
// SPEC bölmə 4 — 3-STEP LEAVE VERIFICATION aqreqatı.
// Python `domain/entities/leave_request.py` (675 sətir) → C# kompakt köçürməsi.
//
// VƏZİYYƏT MAŞINI:
//   [STEP 1: İcazə İstəyirəm]  (yalnız 🟢 Mağazada statusundan)
//        ↓
//   🔵 OUTSIDE
//        ↓ [STEP 2: Mən Qayıtdım]  (düymə yalnız 🔵 halında görünür)
//   🟡 PendingReturnVerification
//        ↓                    ↓
//   [STEP 3A: Təsdiqlə]  [45 dəq timeout]
//        ↓                    ↓
//   ✅ Verified          ⚠️ TimeoutEscalated → HR_Admin/CEO manual
//
// ANTI-FRAUD:
//   * RequestedTime YALNIZ STEP 1-də NTP-yə qarşı yoxlanılmış vaxtla yazılır və HEÇ VAXT dəyişmir.
//   * Cərimə YALNIZ təsdiqlənmiş FAKTİKİ qayıdışdır — operator klik anına YOX (M-3).
//   * Timeout-dan sonra Store Manager təsdiq EDƏ BİLMƏZ (dual-control tiering).
// ---------------------------------------------------------------------------

/// <summary>SPEC bölmə 4 — İcazə sorğusu aqreqatı.</summary>
public sealed class LeaveRequest : AggregateRoot
{
    /// <summary>Timeout-dan sonra manual həll edə bilən rollar.
    /// Store Manager QƏSDƏN YOXDUR (dual-control tiering).</summary>
    public static readonly IReadOnlySet<SystemRole> TimeoutResolverRoles =
        new HashSet<SystemRole> { SystemRole.Root, SystemRole.Ceo, SystemRole.HrAdmin };

    /// <summary>30+ dəqiqəlik override → dual-control (bölmə 4 validasiya qaydası 4).
    /// <para>
    /// <b>Bu FALLBACK-dır, siyasət DEYİL:</b> həqiqi mənbə tenant-ın
    /// <c>DUAL_CONTROL_THRESHOLD_MINUTES</c> limitidir. Aqreqat özü limit portunu oxuya
    /// bilmədiyi üçün hədd HƏMİŞƏ use case-dən parametr kimi ötürülür; bu sabit yalnız
    /// çağıran onu ötürmədikdə (köhnə test/adapter yolları) dövrəyə düşür.
    /// </para></summary>
    public const int DefaultDualControlThresholdMinutes = 30;

    /// <summary>Ötürülmüş həddi normallaşdırır — qüsurlu (≤0) dəyər SPEC defoltuna düşür.
    /// <para>
    /// Sıfır/mənfi hədd «hər düzəliş ikinci təsdiq tələb edir» mənasına gələrdi və vaxt
    /// düzəlişi yolunu tamamilə bağlayardı; parse xətası bir konfiqurasiya sətri ucbatından
    /// bütün operatorları bloklamamalıdır (eyni naxış: <c>FINE_APPEAL_WINDOW_HOURS ≤ 0</c>).
    /// </para></summary>
    public static int NormalizeDualControlThreshold(int thresholdMinutes) =>
        thresholdMinutes > 0 ? thresholdMinutes : DefaultDualControlThresholdMinutes;

    /// <summary>
    /// İkinci təsdiqin gözləmə taymautu (<c>DUAL_CONTROL_APPROVAL_TIMEOUT_MINUTES</c>)
    /// üçün SPEC defoltu — <see cref="Domain.Policies.DefaultLimits"/> ilə eyni rəqəm.
    /// </summary>
    public const int DefaultDualControlApprovalTimeoutMinutes = 480;

    /// <summary>Ötürülmüş taymautu normallaşdırır — qüsurlu (≤0) dəyər SPEC defoltuna düşür.
    /// <para>
    /// Sıfır taymaut «gözləmə müddəti bitib» mənasına gəlirdi: <c>WaitingMinutes</c> həmişə
    /// ≥ 0 olduğu üçün <c>waiting &lt; 0</c> heç vaxt doğru olmur və HƏR gözləyən düzəliş
    /// təsdiq anında ləğv edilirdi. Root parametri boş/qüsurlu qalanda (oxucu parse
    /// xətasında 0 qaytarır) vaxt düzəlişi yolu tamamilə ölürdü.
    /// </para></summary>
    public static int NormalizeDualControlApprovalTimeout(int timeoutMinutes) =>
        timeoutMinutes > 0 ? timeoutMinutes : DefaultDualControlApprovalTimeoutMinutes;

    private LeaveRequest(
        Guid id, Guid tenantId, Guid employeeId, Guid storeId,
        DateTimeOffset requestedTime, Guid? leaveTypeId, int allowanceMinutes, bool ntpVerified)
    {
        Id = id;
        TenantId = tenantId;
        EmployeeId = employeeId;
        StoreId = storeId;
        RequestedTime = requestedTime;
        LeaveTypeId = leaveTypeId;
        AllowanceMinutes = allowanceMinutes;
        NtpVerified = ntpVerified;
        Status = LeaveStatus.Outside;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid EmployeeId { get; }
    public Guid StoreId { get; }
    public Guid? LeaveTypeId { get; }
    public int AllowanceMinutes { get; }

    /// <summary>STEP 1-in rəqəmsal möhürü — DƏYİŞMƏZ.</summary>
    public DateTimeOffset RequestedTime { get; }
    public bool NtpVerified { get; }

    public LeaveStatus Status { get; private set; }
    public DateTimeOffset? ReturnClaimedTime { get; private set; }
    public DateTimeOffset? ActualReturnTime { get; private set; }
    public DateTimeOffset? VerifiedAt { get; private set; }
    public Guid? VerifiedBy { get; private set; }
    public DateTimeOffset? EscalatedAt { get; private set; }
    public ManualOverride? Override { get; private set; }
    public LeavePenalty? Penalty { get; private set; }
    public string? CancellationReason { get; private set; }

    // ------------------------------ STEP 1 ---------------------------------- //

    /// <summary>STEP 1 — [İcazə İstəyirəm]. Yalnız 🟢 Mağazada statusundan mümkündür.</summary>
    public static LeaveRequest Open(
        Guid requestId, Guid tenantId, Guid employeeId, Guid storeId,
        DateTimeOffset requestedTime, bool employeeIsInStore,
        Guid? leaveTypeId = null, int allowanceMinutes = 0, bool ntpVerified = false)
    {
        RequireUtc(requestedTime, nameof(requestedTime));
        if (!employeeIsInStore)
            throw new InvalidOperationException(
                "İcazə yalnız 'Mağazada' statusundan istənilə bilər — işçi hələ günə başlamayıb.");

        var req = new LeaveRequest(requestId, tenantId, employeeId, storeId,
            requestedTime, leaveTypeId, allowanceMinutes, ntpVerified);
        req.RecordEvent(new LeaveRequestedEvent(requestId, tenantId, employeeId, storeId,
            leaveTypeId, requestedTime, ntpVerified, requestedTime));
        return req;
    }

    /// <summary>
    /// DB sətrindən BƏRPA (hidrasiya) — <c>Fine.Reconstitute</c> ilə eyni naxış.
    /// <para>
    /// <b>Vəziyyət maşınından KEÇMİR:</b> saxlanılmış sətir artıq keçidləri edib; <c>Open</c> +
    /// <c>ClaimReturn</c> + <c>VerifyReturn</c> ardıcıllığını təkrar icra etsəydik, hər bərpada
    /// yenidən domen hadisəsi yaranardı və dinləyicilər baş verməmiş əməliyyatı qeyd edərdi.
    /// Private konstruktor hadisə YAZMIR, ona görə burada <c>DiscardEvents</c> lazım deyil.
    /// </para>
    /// <para>
    /// <b>K-16 — <see cref="Override"/> ARTIQ BƏRPA OLUNUR.</b> <c>leave_requests</c>
    /// cədvəlində override-ın yalnız <c>was_manual_override</c> bayrağı var; tam sətir ayrıca
    /// <c>manual_time_overrides</c> cədvəlindədir və repository onu <paramref name="manualOverride"/>
    /// ilə ötürür. <b>Əvvəl bu parametr YOX İDİ və bərpa olunan aqreqatda <c>Override</c> həmişə
    /// <c>null</c> qalırdı</b> — yəni 30+ dəqiqəlik düzəliş tətbiq ediləndən sonra proqram sətri
    /// yenidən oxuyanda «gözləyən override yoxdur» görürdü: ikinci təsdiq (dual-control)
    /// FİZİKİ OLARAQ mümkün deyildi. <paramref name="manualOverride"/> ötürülmədikdə köhnə
    /// davranış (null) qorunur — mövcud test/in-memory adapterləri dəyişmir.
    /// </para>
    /// </summary>
    public static LeaveRequest Reconstitute(
        Guid id, Guid tenantId, Guid employeeId, Guid storeId,
        DateTimeOffset requestedTime, Guid? leaveTypeId, int allowanceMinutes, bool ntpVerified,
        LeaveStatus status,
        DateTimeOffset? returnClaimedTime,
        DateTimeOffset? actualReturnTime,
        DateTimeOffset? verifiedAt,
        Guid? verifiedBy,
        DateTimeOffset? escalatedAt,
        LeavePenalty? penalty,
        ManualOverride? manualOverride = null)
    {
        var req = new LeaveRequest(id, tenantId, employeeId, storeId,
            requestedTime, leaveTypeId, allowanceMinutes, ntpVerified)
        {
            Status = status,
            ReturnClaimedTime = returnClaimedTime,
            ActualReturnTime = actualReturnTime,
            VerifiedAt = verifiedAt,
            VerifiedBy = verifiedBy,
            EscalatedAt = escalatedAt,
            Penalty = penalty,
            Override = manualOverride,
        };
        return req;
    }

    // ------------------------------ STEP 2 ---------------------------------- //

    /// <summary>STEP 2 — [Mən Qayıtdım]. Status 🟡-ya keçir.</summary>
    public void ClaimReturn(DateTimeOffset claimedAt)
    {
        RequireUtc(claimedAt, nameof(claimedAt));
        RequireStatus(LeaveStatus.Outside, "qayıdış bildirişi");
        if (claimedAt < RequestedTime)
            throw new InvalidOperationException("Qayıdış bildirişi icazə vaxtından əvvəl ola bilməz.");

        ReturnClaimedTime = claimedAt;
        Status = LeaveStatus.PendingReturnVerification;
        RecordEvent(new LeaveReturnClaimedEvent(Id, TenantId, EmployeeId, claimedAt, claimedAt));
    }

    // ------------------------------ STEP 3 ---------------------------------- //

    /// <summary>
    /// STEP 3 Option A — [Təsdiqlə]. Cərimə bazası: qüvvədə olan override → return_claimed_time →
    /// fallback (verifiedAt). Fallback yalnız köhnə/qüsurlu qeyd üçün — normal axında ReturnClaimedTime olur.
    /// </summary>
    /// <param name="dualControlThresholdMinutes">
    /// <b>Y-23:</b> tenant-ın <c>DUAL_CONTROL_THRESHOLD_MINUTES</c> həddi — <b>eyni dəyər</b>
    /// <see cref="ApplyManualOverride"/>-a da ötürülür. Əvvəl bu yol sabit
    /// <see cref="DefaultDualControlThresholdMinutes"/> ilə müqayisə edirdi, «Vaxtı Əllə
    /// Təyin Et» yolu isə tenant parametrini oxuyurdu: Root həddi 10 dəqiqəyə endirəndə
    /// 12 dəqiqəlik düzəliş bir yoldan ikinci təsdiqə düşür, digərindən isə DƏRHAL qüvvəyə
    /// minib cəriməni azaldırdı. İki hədd — bir kod bazasında — qapını açıq saxlayırdı.
    /// </param>
    public LeavePenalty VerifyReturn(
        Guid operatorId, DateTimeOffset verifiedAt, DateTimeOffset? actualReturnTime = null,
        int dualControlThresholdMinutes = DefaultDualControlThresholdMinutes)
    {
        RequireUtc(verifiedAt, nameof(verifiedAt));
        RequireVerifiable();
        var dualControlThreshold = NormalizeDualControlThreshold(dualControlThresholdMinutes);

        // ─────────────────────────────────────────────────────────────────────
        // TƏHLÜKƏSİZLİK FIX — CƏRİMƏ SAXTAKARLIĞI YOLU BAĞLANDI.
        //
        // Əvvəl `actualReturnTime` parametri `ApplyManualOverride`-ın DÖRD
        // validasiya qaydasının HEÇ BİRİNDƏN keçmirdi və birbaşa cərimə
        // hesablamasına gedirdi. Nəticə: operator 15:00-da çıxıb 17:00-da qayıdan
        // işçi üçün `actualReturnTime = 15:15` göndərməklə 225 dəqiqəlik cəriməni
        // SIFIRA endirə bilirdi — `ManualTimeOverrideEvent` yazılmadan,
        // `WasManualOverride = false` ilə, audit-də vaxtında qayıdışdan
        // fərqlənməyən bir qeyd qoyaraq.
        //
        // İndi bu parametr verildikdə eyni qaydalar tətbiq olunur və hadisə
        // override kimi qeyd edilir (CLAUDE.md: "hər manual override immutable
        // audit log-a yazılır" + "cərimə VERIFIED vaxta əsaslanır").
        // ─────────────────────────────────────────────────────────────────────
        var isExplicitOverride = actualReturnTime is not null;
        if (actualReturnTime is DateTimeOffset explicitTime)
        {
            // Açıq vaxt = manual düzəliş. Gözləyən düzəliş varkən bu yol açıq qalsaydı,
            // operator təsdiq anında ikinci təsdiqi tamamilə atlaya bilərdi
            // (bax RequireNoPendingOverride şərhi).
            RequireNoPendingOverride("təsdiq zamanı açıq vaxt göstərilməsi");
            RequireUtc(explicitTime, nameof(actualReturnTime));
            if (explicitTime < RequestedTime)
                throw new InvalidOperationException("Override vaxtı sorğu vaxtından əvvəl ola bilməz.");
            if (explicitTime > verifiedAt)
                throw new InvalidOperationException("Gələcək vaxt qəbul edilmir.");

            // ─────────────────────────────────────────────────────────────────
            // DUAL-CONTROL DƏLİYİ BAĞLANDI (CLAUDE.md §5 — dual-control eskalasiyası).
            //
            // Əvvəl bu yol 30+ dəqiqəlik açıq vaxtı QƏBUL EDİRDİ: aşağıda hadisəyə
            // `RequiresDualControl: true` yazılırdı, LAKİN heç nə bloklamırdı —
            // vaxt dərhal qüvvəyə minir, cərimə hesablanır və yazılırdı. Yəni sistem
            // «ikinci təsdiq lazımdır» deyib özü onu gözləmirdi.
            //
            // Düzgün yol (`ApplyManualOverride`) eyni deltada `IsEffective = false`
            // qoyur və vaxt YALNIZ `ApproveOverride`-dan sonra qüvvəyə minir. Yəni bu
            // qısayol həmin invariantı yan keçirdi.
            //
            // Yeni davranış: hədd-üstü düzəliş bu yoldan RƏDD olunur və operator
            // dual-control tələb edən düzgün yola yönləndirilir. Hədd-altı düzəliş
            // dəyişməz qalır — `ApplyManualOverride` da onu dərhal qüvvəyə mindirir.
            // ─────────────────────────────────────────────────────────────────
            var explicitDelta = MinuteRounding.AbsCeilingMinutes(verifiedAt - explicitTime);
            if (explicitDelta >= dualControlThreshold)
            {
                throw new InvalidOperationException(
                    $"{explicitDelta} dəqiqəlik vaxt düzəlişi cüt nəzarət (dual-control) tələb edir " +
                    $"({dualControlThreshold} dəq və yuxarı). Təsdiq ekranından açıq vaxt " +
                    "göstərmək əvəzinə «Vaxtı Əllə Təyin Et» axınından istifadə edin — orada düzəliş " +
                    "ikinci təsdiqə qədər qüvvəyə minmir.");
            }
        }

        var actual = actualReturnTime ?? ResolvedReturnTime(fallback: verifiedAt);
        RequireUtc(actual, nameof(actualReturnTime));

        // LeavePenalty.Calculate `actual < RequestedTime` halında ArgumentException atır,
        // amma LeaveVerificationUseCase yalnız InvalidOperationException tutur → tutulmamış
        // istisna UI-a çıxıb crash verirdi. Burada eyni şərti InvalidOperationException-a
        // çeviririk ki, çağıran qat onu normal iş qaydası pozuntusu kimi emal etsin.
        if (actual < RequestedTime)
            throw new InvalidOperationException("Qayıdış vaxtı sorğu vaxtından əvvəl ola bilməz.");

        var penalty = LeavePenalty.Calculate(RequestedTime, actual, AllowanceMinutes);

        // Açıq vaxt göstərilibsə və bu, mövcud override zəncirindən fərqlidirsə —
        // bu FAKTİKİ olaraq manual override-dır və audit izi buraxmalıdır.
        if (isExplicitOverride && actual != ResolvedReturnTime(fallback: verifiedAt))
        {
            // BUG FIX: `(int)` kəsməsi 29:59-u 29 edir və `RequiresDualControl` bayrağını
            // YALAN yazırdı — bax MinuteRounding şərhi.
            var deltaMinutes = MinuteRounding.AbsCeilingMinutes(verifiedAt - actual);
            RecordEvent(new ManualTimeOverrideEvent(Id, TenantId, EmployeeId, operatorId,
                verifiedAt, actual, deltaMinutes,
                "VerifyReturn-da açıq vaxt göstərildi (implicit override)",
                // Y-23: hadisəyə yazılan bayraq da EYNİ (tenant) həddindən çıxır — əks halda
                // audit sətri «ikinci təsdiq lazım deyildi» deyərdi, halbuki qapı başqa hədlə
                // qərar verib.
                RequiresDualControl: deltaMinutes >= dualControlThreshold,
                verifiedAt));
        }

        ActualReturnTime = actual;
        VerifiedAt = verifiedAt;
        VerifiedBy = operatorId;
        Status = LeaveStatus.Verified;
        Penalty = penalty;

        RecordEvent(new LeaveVerifiedEvent(Id, TenantId, EmployeeId, operatorId,
            RequestedTime, actual, penalty.DelayMinutes, penalty.TotalMinutes,
            // Açıq vaxt göstərilməsi də override sayılır — əvvəl yalnız `Override is not null`
            // yoxlanırdı və explicit yol `false` verirdi.
            WasManualOverride: Override is not null || isExplicitOverride, verifiedAt));
        return penalty;
    }

    /// <summary>
    /// SAGA KOMPENSASİYASI (SPEC bölmə 1) — STEP 3-ün BİRİNCİ addımını geri alır.
    /// <para>
    /// Python <c>leave_verification.undo_update_status</c> köçürməsi. Cərimə yaradılması
    /// (ikinci addım) uğursuz olarsa icazə <see cref="LeaveStatus.Verified"/> QALMAMALIDIR:
    /// əks halda işçi cəriməsiz "təsdiqlənmiş" görünür, operator isə təkrar cəhd edə bilmir
    /// (<see cref="RequireVerifiable"/> statusa görə bloklayır) — yəni gecikmə əbədi itir.
    /// </para>
    /// <para>
    /// Toplanmış hadisələr də atılır: geri alınmış təsdiq üçün <c>LeaveVerifiedEvent</c>
    /// yayılsaydı, dinləyicilər baş verməmiş əməliyyatı qeyd edərdi.
    /// </para>
    /// </summary>
    /// <param name="previousStatus">Təsdiqdən ƏVVƏLKİ status — 🟡 və ya ⚠️ olmalıdır.</param>
    public void RevertVerification(LeaveStatus previousStatus)
    {
        if (Status != LeaveStatus.Verified)
            throw new InvalidOperationException(
                $"Yalnız təsdiqlənmiş icazənin təsdiqi geri alına bilər, cari: '{Status}'.");
        if (previousStatus is not (LeaveStatus.PendingReturnVerification or LeaveStatus.TimeoutEscalated))
            throw new InvalidOperationException(
                $"Kompensasiya yalnız 🟡/⚠️ vəziyyətinə qaytara bilər, istənilən: '{previousStatus}'.");

        Status = previousStatus;
        ActualReturnTime = null;
        VerifiedAt = null;
        VerifiedBy = null;
        Penalty = null;
        DiscardEvents();
    }

    /// <summary>Faktiki qayıdış zənciri (M-3): əvvəl qüvvədə olan override, sonra claimed, sonra fallback.
    /// Təsdiq gözləyən override HESABA GƏLMİR (<c>IsEffective=false</c>, fail-closed).</summary>
    public DateTimeOffset ResolvedReturnTime(DateTimeOffset fallback)
    {
        if (Override is { IsEffective: true } o) return o.OverriddenTime;
        if (ReturnClaimedTime is DateTimeOffset claimed) return claimed;
        return fallback;
    }

    /// <summary>STEP 3 Option B — [Vaxtı Əllə Təyin Et]. Dörd validasiya qaydası (bölmə 4).</summary>
    public ManualOverride ApplyManualOverride(
        Guid operatorId, DateTimeOffset overriddenTime, DateTimeOffset systemTime, string reason,
        int dualControlThresholdMinutes = DefaultDualControlThresholdMinutes)
    {
        RequireUtc(overriddenTime, nameof(overriddenTime));
        RequireUtc(systemTime, nameof(systemTime));
        RequireVerifiable();
        RequireNoPendingOverride("yeni vaxt düzəlişi");

        // (1) sorğu vaxtından əvvəl olma
        if (overriddenTime < RequestedTime)
            throw new InvalidOperationException("Override vaxtı sorğu vaxtından əvvəl ola bilməz.");
        // (2) gələcək vaxt
        if (overriddenTime > systemTime)
            throw new InvalidOperationException("Gələcək vaxt qəbul edilmir.");
        // (3) səbəb — ManualOverride konstruktoru daxildə yoxlayır (min 10 simvol),
        // amma dual-control yoxdursa override yaradılmadan öncə burada dərhal
        // yoxlayaq (ManualOverride öz Reject-də uzunluq yoxlayır, konstruktor yoxlamır).
        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < ManualOverride.MinReasonLength)
            throw new InvalidOperationException(
                $"Override səbəbi minimum {ManualOverride.MinReasonLength} simvol olmalıdır.");
        // (4) 30+ dəqiqə → dual-control.
        // BUG FIX: əvvəl `(int)Math.Abs(...TotalMinutes)` KƏSİRDİ — 29 dəqiqə 59 saniyəlik
        // düzəliş `29` sayılıb `29 >= 30` yoxlamasından düşürdü və ikinci təsdiq TƏLƏB
        // OLUNMURDU. Yuvarlaqlaşdırma indi nəzarətin XEYRİNƏdir (bax MinuteRounding).
        // Y-23: hədd `VerifyReturn` ilə EYNİ funksiyadan normallaşdırılır — qüsurlu tenant
        // dəyəri iki yolda iki fərqli davranış yaratmasın.
        var deltaMinutes = MinuteRounding.AbsCeilingMinutes(systemTime - overriddenTime);
        var requiresDualControl = deltaMinutes >= NormalizeDualControlThreshold(dualControlThresholdMinutes);

        var over = new ManualOverride(operatorId, systemTime, overriddenTime, cleaned,
            deltaMinutes, requiresDualControl);
        Override = over;

        RecordEvent(new ManualTimeOverrideEvent(Id, TenantId, EmployeeId, operatorId,
            systemTime, overriddenTime, deltaMinutes, cleaned, requiresDualControl, systemTime));
        return over;
    }

    /// <summary>Dual-control ikinci təsdiqi. Artıq təsdiqlənmiş icazəyə TƏTBİQ EDİLMİR (M-5) —
    /// cərimə artıq yazılıb; işçinin yolu 72-saatlıq etirazdır.</summary>
    public void ApproveOverride(Guid approverId, DateTimeOffset approvedAt)
    {
        var over = Override ?? throw new InvalidOperationException(
            "Təsdiqlənəcək override yoxdur.");
        if (Status == LeaveStatus.Verified)
            throw new InvalidOperationException(
                "İcazə artıq təsdiqlənib — vaxt düzəlişi geriyə dönük tətbiq edilmir.");
        over.Approve(approverId, approvedAt);
    }

    /// <summary>Dual-control «yox» cavabı (M-5). Rədd edilmiş override SİLİNMİR — audit üçün qalır.</summary>
    public void RejectOverride(Guid approverId, DateTimeOffset rejectedAt, string reason)
    {
        var over = Override ?? throw new InvalidOperationException("Təsdiqlənəcək override yoxdur.");
        over.Reject(approverId, rejectedAt, reason);
    }

    /// <summary>Təsdiqsiz qalmış override-i LƏĞV edir (planlaşdırılmış iş, M-5).
    /// Sükutla təsdiq YOX — sorğu ləğv olunur, orijinal vaxt qüvvədə qalır (fail-closed).</summary>
    public bool ExpireOverride(DateTimeOffset now, int timeoutMinutes)
    {
        RequireUtc(now, nameof(now));
        // Sıfır/mənfi hədd «dərhal ləğv et» YOX, «ləğv etmə» deməlidir: `WaitingMinutes`
        // həmişə ≥ 0 olduğu üçün 0 taymaut hər gözləyən düzəlişi məhv edərdi. Çağıran
        // tərəf onsuz da normallaşdırır — bu, ikinci qatdır (CLAUDE.md «qayda İKİ yerdə»).
        if (timeoutMinutes <= 0) return false;
        if (Override is not { IsPendingApproval: true } over) return false;
        var waiting = over.WaitingMinutes(now);
        if (waiting < timeoutMinutes) return false;
        over.ExpireAsRejected(now, waiting, timeoutMinutes);
        return true;
    }

    // ----------------------------- TIMEOUT ---------------------------------- //

    /// <summary>45 dəqiqəlik STEP 2 timeout eskalasiyası.</summary>
    /// <returns>Eskalasiya BU çağırışda baş verdisə <c>true</c> (təkrar bildiriş yox).</returns>
    public bool EscalateTimeout(DateTimeOffset now, int timeoutMinutes = 45)
    {
        RequireUtc(now, nameof(now));
        if (Status != LeaveStatus.PendingReturnVerification) return false;
        if (EscalatedAt is not null) return false;
        if (ReturnClaimedTime is null) return false;

        // BUG FIX: `(int)` kəsməsi 44:59-u `44` edirdi → `44 < 45` → HR_Admin/Store Manager
        // bildirişi GECİKİRDİ (sərhəddə oturan sorğu üçün bir dəqiqəyədək). Tavan
        // yuvarlaqlaşdırma eskalasiyanı zamanında işə salır — bax MinuteRounding.
        var waiting = MinuteRounding.CeilingMinutes(now - ReturnClaimedTime.Value);
        if (waiting < timeoutMinutes) return false;

        EscalatedAt = now;
        Status = LeaveStatus.TimeoutEscalated;
        RecordEvent(new LeaveVerificationTimeoutEscalatedEvent(
            Id, TenantId, EmployeeId, StoreId, waiting, now));
        return true;
    }

    /// <summary>Timeout-dan sonra kim manual həll edə bilər (bölmə 4 dual-control tiering).</summary>
    public static void AssertCanResolveTimeout(SystemRole role)
    {
        if (!TimeoutResolverRoles.Contains(role))
            throw new UnauthorizedAccessException(
                $"'{role}' rolu timeout-a düşmüş icazəni həll edə bilməz — " +
                "yalnız HR_Admin/CEO/Root (dual-control tiering, bölmə 4).");
    }

    // ------------------------------ köməkçi --------------------------------- //

    /// <summary>İcazəni ləğv edir (məs. işçi səhvən açıb). Təsdiqlənmiş icazə ləğv edilmir.</summary>
    public void Cancel(string reason)
    {
        if (Status == LeaveStatus.Verified)
            throw new InvalidOperationException("Təsdiqlənmiş icazə ləğv edilə bilməz.");
        Status = LeaveStatus.Cancelled;
        CancellationReason = reason;
    }

    private void RequireStatus(LeaveStatus expected, string action)
    {
        if (Status != expected)
            throw new InvalidOperationException(
                $"'{action}' üçün status '{expected}' olmalıdır, cari: '{Status}'.");
    }

    private void RequireVerifiable()
    {
        if (Status is not (LeaveStatus.PendingReturnVerification or LeaveStatus.TimeoutEscalated))
            throw new InvalidOperationException(
                $"Təsdiq/override üçün status 🟡/⚠️ olmalıdır, cari: '{Status}'.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // BUG FIX — DUAL-CONTROL-UN SÜKUTLA YAN KEÇİLMƏSİ BAĞLANDI.
    //
    // Əvvəl `ApplyManualOverride` mövcud, TƏSDİQ GÖZLƏYƏN override-ı sorğusuz
    // əvəzləyirdi (`Override = over;`). İstismar ssenarisi:
    //   1) operator 60 dəqiqəlik düzəliş tətbiq edir → RequiresDualControl=true,
    //      IsEffective=false; HR ekranına «təsdiq gözləyir» sətri düşür;
    //   2) HƏMİN operator dərhal 20 dəqiqəlik ikinci düzəliş tətbiq edir → yeni
    //      obyekt hədddən aşağı olduğu üçün IsEffective=true olur və DƏRHAL
    //      qüvvəyə minir; birinci sorğu obyektlə birlikdə yox olur;
    //   3) HR-ın ekranındakı «Təsdiqlə» düyməsi artıq BAŞQA obyektə baxır.
    // Nəticə: bir Kamera Operatoru həm vaxtı dəyişir, həm də cəriməni təkbaşına
    // yazır — CLAUDE.md §5 dual-control qaydasının məhz qadağan etdiyi hal.
    //
    // Eyni dəlik `VerifyReturn(actualReturnTime: ...)` açıq-vaxt yolunda da var
    // idi: gözləyən düzəlişi olan sorğu üçün operator təsdiq anında istədiyi vaxtı
    // ötürüb ikinci təsdiqi tamamilə atlaya bilərdi.
    //
    // PYTHON ETALONU İLƏ FƏRQ (QƏSDLİ): `src/domain/entities/leave_request.py:457`
    // də eyni sükutlu əvəzləməni edir — orada da guard YOXDUR. Yəni bu, köçürmə
    // səhvi deyil, Python versiyasından GƏLƏN gizli qüsurdur və bilərəkdən
    // DAŞINMIR. Rədd edilmiş/müddəti bitmiş düzəliş yenidən cəhdə MANE OLMUR
    // (Python `approve_override`: «Lazımdırsa yenidən düzəliş edin»).
    // ─────────────────────────────────────────────────────────────────────────
    private void RequireNoPendingOverride(string action)
    {
        if (Override is { IsPendingApproval: true } pending)
            throw new InvalidOperationException(
                $"Bu icazədə ikinci təsdiq gözləyən vaxt düzəlişi var ({pending.DeltaMinutes} dəqiqə) — " +
                $"«{action}» onu əvəz edə bilməz. Əvvəlcə HR_Admin/CEO təsdiqləsin və ya rədd etsin.");
    }

    private static void RequireUtc(DateTimeOffset moment, string field)
    {
        if (moment.Offset != TimeSpan.Zero)
            throw new ArgumentException(
                $"«{field}» UTC ofsetlə verilməlidir; verilib: {moment.Offset}.", field);
    }
}

// --------------------------- Domen hadisələri ------------------------------ //

public sealed record LeaveRequestedEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, Guid StoreId,
    Guid? LeaveTypeId, DateTimeOffset RequestedTime, bool NtpVerified,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record LeaveReturnClaimedEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, DateTimeOffset ClaimedAt,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record LeaveVerifiedEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, Guid OperatorId,
    DateTimeOffset RequestedTime, DateTimeOffset VerifiedActualTime,
    int DelayMinutes, int TotalMinutes, bool WasManualOverride,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record ManualTimeOverrideEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, Guid OperatorId,
    DateTimeOffset SystemTime, DateTimeOffset OverriddenTime,
    int DeltaMinutes, string Reason, bool RequiresDualControl,
    DateTimeOffset OccurredAt) : IDomainEvent;

public sealed record LeaveVerificationTimeoutEscalatedEvent(
    Guid LeaveRequestId, Guid TenantId, Guid EmployeeId, Guid StoreId,
    int WaitingMinutes, DateTimeOffset OccurredAt) : IDomainEvent;
