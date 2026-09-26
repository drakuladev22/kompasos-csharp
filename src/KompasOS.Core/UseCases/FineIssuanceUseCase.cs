using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;   // TimeTrustLevel
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 4 — YENİ cərimə yaradılması axını (Python <c>fine_issuance_use_case.py</c> ekvivalenti).
/// <para>
/// Məbləğ BU use case-də hesablanmır — hazır <see cref="Money"/> kimi ötürülür: ya gecikmə
/// axınından (<c>LeaveVerificationUseCase</c> STEP 3), ya da operatorun seçdiyi cərimə
/// növünün sabit məbləğindən (<c>fine_types.standard_amount</c>). Bu use case həmin
/// məbləğdən FAKTIKI <see cref="Fine"/> aqreqatı yaradır, repo-ya yazır və domen
/// hadisələrini dispatcher-ə göndərir.
/// </para>
/// <para>
/// <b>İki mənbəyə fərqli metodlar:</b> <see cref="IssueAutoDelayAsync"/> (icazə sorğusuna
/// bağlı, foto tələb etmir) və <see cref="IssueManualAsync"/> (operator müşahidəsi —
/// foto sübutu, cərimə növü, operator ID MƏCBURİDİR). Fərq DB CHECK ilə də zorlanır;
/// use case səviyyəsində iki ayrı imza pozunun sükutla düşməsinin qarşısını alır.
/// </para>
/// <para>
/// <b>İdempotentlik:</b> GUI forma açılışında yaradılan <c>idempotencyKey</c> ilə
/// çağırılır. Repo tərəfindən əvvəlki cərimə tapılarsa, YENİ yaradılış deyil, MÖVCUD
/// aqreqat qaytarılır — D7 audit tapıntısına cavab olaraq.
/// </para>
/// <para>
/// <b>Batch D — Wave 9 StoreScope integration:</b> hər iki metod <see cref="StoreScope"/>
/// və <paramref name="storeId"/> parametri qəbul edir. Cərimənin bağlanacağı mağaza aktorun
/// scope-una daxil olmasa, <see cref="StoreScopeViolationException"/> atılır (fail-closed).
/// <b>Niyə defense-in-depth:</b> Store Manager onsuz da <c>can_issue_fines</c> daşımır
/// (CameraOnly, CLAUDE.md §5), amma <see cref="StoreScope.Assert(Guid, string)"/> mağaza
/// sərhədini AYRICA yoxlayır — səlahiyyəti düzgün olan aktorun (məs. Root/Camera Operator
/// tenant içində SEC-004 dəlik açılsa) səhvən başqa mağazada cərimə yazmasının qarşısı alınır.
/// </para>
/// </summary>
public sealed class FineIssuanceUseCase
{
    private readonly IFineRepository _repo;
    private readonly IDomainEventDispatcher _events;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;
    private readonly IPermissionService _permissions;
    private readonly ICatalogRepository? _catalog;
    private readonly IPosThresholdRoleLookup? _roles;

    /// <param name="permissions">
    /// Y-31 — MƏCBURİ asılılıq (nullable defolt DEYİL). Nullable defolt qoysaydıq,
    /// yeni bir çağıran onu ötürməyi unutduqda cərimə yolu SÜKUTLA icazəsiz açılardı;
    /// məcburi parametr həmin səhvi kompilyasiya vaxtına çəkir.
    /// </param>
    /// <param name="catalog">
    /// Cərimə növü kataloqu — manual cərimənin MƏBLƏĞ MƏNBƏYİ (anti-fraud).
    ///
    /// <para>
    /// <b>Niyə nullable defolt, <c>permissions</c>-dan fərqli olaraq:</b> null halı burada
    /// sükutla İCAZƏ VERMİR — <see cref="IssueManualAsync"/> kataloq yoxdursa açıq istisna
    /// atır. Yəni «unudulmuş asılılıq» qapını açıq qoymur, BAĞLAYIR. Avtomatik gecikmə
    /// cəriməsi (<c>IssueAutoDelayAsync</c>) kataloqa söykənmir — məbləği domen siyasəti
    /// hesablayır — ona görə o yolu işlədən çağıranları məcbur etmirik.
    /// </para>
    /// </param>
    public FineIssuanceUseCase(
        IFineRepository repo,
        IDomainEventDispatcher events,
        IServerClock clock,
        IAuditLog audit,
        IPermissionService permissions,
        ICatalogRepository? catalog = null,
        IPosThresholdRoleLookup? roles = null)
    {
        _repo = repo;
        _events = events;
        _clock = clock;
        _audit = audit;
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _catalog = catalog;
        _roles = roles;
    }

    /// <summary>
    /// 3-STEP axınının gecikmə cəriməsi üçün DETERMİNİST idempotentlik açarı.
    /// <para>
    /// <b>Niyə determinist:</b> AUTO_DELAY cəriməsini GUI forması deyil,
    /// <c>LeaveVerificationUseCase</c> STEP 3-ü yaradır — orada "forma açılışında bir dəfə
    /// yaradılan açar" naxışı YOXDUR. Açar mənbə qeydin ID-sindən yenidən hesablandığı üçün
    /// təkrar cəhd (retry, ikiqat klik, proses çökdükdən sonra yenidən icra) EYNİ açarı verir
    /// və <see cref="IFineRepository.FindByIdempotencyKeyAsync(TenantScope, Guid, CancellationToken)"/>
    /// mövcud cəriməni qaytarır — İKİNCİ cərimə yaranmır.
    /// </para>
    /// <para>
    /// Tenant də açara daxildir: iki tenant-ın <c>leave_request_id</c>-ləri nəzəri olaraq
    /// üst-üstə düşsə belə açarlar ayrılır (repo axtarışı onsuz da tenant-scope-ludur — bu,
    /// ikinci qat).
    /// </para>
    /// </summary>
    public static Guid AutoDelayIdempotencyKey(Guid tenantId, Guid leaveRequestId)
        => Domain.Ids.DeterministicGuid.Create(AutoDelayKeyNamespace, $"{tenantId:N}:{leaveRequestId:N}");

    /// <summary>AUTO_DELAY açarlarının namespace-i — başqa determinist açar ailəsi ilə toqquşmasın.</summary>
    private static readonly Guid AutoDelayKeyNamespace = new("6b1d4f2a-9c3e-4a71-8f05-2d7c6e0b4a19");

    /// <summary>
    /// SAGA KOMPENSASİYASI (Python <c>undo_create_fine</c>) — geri qaytarılmış icazə
    /// təsdiqinin yaratdığı AUTO_DELAY cəriməsini ləğv edir.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> STEP 3 saqasında cərimə addımı uğursuz olanda YALNIZ icazə
    /// statusu geri qaytarılırdı. Cərimə isə artıq kommit olunmuş ola bilər (istisna
    /// hadisə yayımında və ya audit yazısında baş verir) — həmin YETİM sətir
    /// <c>PENDING_REVIEW</c> qalır, Aylıq İcmalda görünür və nəşr olunur. Nəticə: ləğv
    /// edilmiş təsdiqə görə İŞÇİDƏN PUL KƏSİLİR.
    /// </para>
    /// <para>
    /// <b>Üç qol, Python ilə eyni:</b> sətir yoxdursa heç nə (kommit olmamışdı);
    /// <c>PENDING_REVIEW</c> → «icmalda sil» (işçi onu heç vaxt görməyib);
    /// <c>PUBLISHED</c> → tam ləğv (işçi görüb, ona görə iz qalmalıdır). Artıq
    /// <c>REVERSED</c>/<c>REDUCED</c> olan sətir ATLANIR — metod idempotentdir.
    /// </para>
    /// </summary>
    /// <returns><c>true</c> — kompensasiya lazım deyildi və ya uğurla tamamlandı.</returns>
    public async Task<bool> CompensateAutoDelayAsync(
        StoreScope actorStoreScope, Guid tenantId, Guid idempotencyKey, Guid operatorId,
        DateTimeOffset at, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var scope = TenantScope.Create(tenantId);

        var fine = await _repo.FindByIdempotencyKeyAsync(scope, idempotencyKey, ct).ConfigureAwait(false);
        if (fine is null) return true;   // kommit olmamışdı — kompensasiya lazım deyil

        // Səbəb mətni `Fine.MinReversalReasonLength`-dən uzun olmalıdır.
        const string Reason = "Saqa kompensasiyası — icazə təsdiqi geri qaytarıldı.";

        switch (fine.Status)
        {
            case FineStatus.PendingReview:
                fine.DiscardInReview(operatorId, at, Reason);
                break;

            case FineStatus.Published:
                fine.Reverse(operatorId, at, Reason);
                break;

            default:
                // REVERSED / REDUCED / EXPORTED — təkrar kompensasiya etmirik.
                return true;
        }

        await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.compensated.auto_delay:{fine.Id}", operatorId, scope, ct)
            .ConfigureAwait(false);

        // Hadisələr ATILIR: kompensasiya «yeni fakt» deyil, geri qaytarmadır və abunəçiləri
        // ikinci dəfə xəbərdar etmək yanlış bildiriş axını yaradardı.
        fine.DiscardEvents();
        return true;
    }

    /// <summary>
    /// AUTO_LATE_ARRIVAL üçün DETERMİNİST idempotentlik açarı —
    /// <see cref="AutoDelayIdempotencyKey"/> ilə eyni naxış, mənbə sətri isə davamiyyət qeydidir.
    /// <para>
    /// Namespace AYRIdır: eyni UUID-nin təsadüfən həm <c>leave_request_id</c>, həm
    /// <c>attendance_record_id</c> kimi görünməsi nəzəri olsa da, iki mənbənin açarları
    /// toqquşsaydı biri digərinin cəriməsini «artıq mövcuddur» sayıb SÜKUTLA yaratmazdı.
    /// </para>
    /// </summary>
    public static Guid LateArrivalIdempotencyKey(Guid tenantId, Guid attendanceRecordId)
        => Domain.Ids.DeterministicGuid.Create(AutoLateArrivalKeyNamespace, $"{tenantId:N}:{attendanceRecordId:N}");

    /// <summary>AUTO_LATE_ARRIVAL açarlarının namespace-i.</summary>
    private static readonly Guid AutoLateArrivalKeyNamespace = new("0f3a7c58-2b64-4d19-9e0a-71c5d8b3f402");

    /// <summary>
    /// AUTO_DELAY — 3-STEP axınından gecikmə cəriməsi. Icazə sorğusuna bağlanır (bölmə 4).
    /// Foto sübutu MƏCBUR DEYİL; issuer null (avtomatik cərimə).
    /// <para>Batch D Wave 9: <see cref="StoreScope"/> ilə mağaza-səviyyəli assertion.</para>
    /// </summary>
    /// <param name="issuedAt">Cərimənin yaradılış möhürü. <c>null</c> olduqda
    /// <see cref="IServerClock"/>-dan oxunur. 3-STEP axını burada TƏSDİQ ANINI ötürür
    /// (Python <c>issued_at=verified_at</c>): eyni əməliyyatın iki sətri (leave + fine)
    /// auditdə fərqli saniyələrlə görünməməlidir.</param>
    public async Task<Fine> IssueAutoDelayAsync(
        StoreScope actorStoreScope,
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        Guid leaveRequestId,
        Money amount,
        Guid idempotencyKey,
        int appealWindowHours = Fine.DefaultAppealWindowHours,
        DateTimeOffset? issuedAt = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 9 scope check — fail-closed. Camera-only rolun store-out-of-scope
        // cərimə yazmasının qarşısı (defense-in-depth CameraOnly flag yoxlamasından SONRA).
        actorStoreScope.Assert(storeId, "fine.issue.auto_delay");

        var scope = TenantScope.Create(tenantId);

        // BUG FIX (vaxt etibarlılığı): əvvəl saatın `Trust` dəyəri `var (now, _)` ilə ATILIRDI —
        // bu, `TimeTrustLevel.Untrusted` saatı YOXLAMAYAN yeganə cərimə use case-i idi. Offline
        // kiosk saxta möhürlə cərimə yaza bilər, 72-saatlıq etiraz pəncərəsi isə yazıldığı anda
        // BİTMİŞ ola bilərdi. İndi `FineReviewUseCase.RequireTrustedNowAsync` ilə eyni naxış:
        // audit + fail-closed istisna. Yoxlama repo oxusundan ƏVVƏLdir — etibarsız node DB-yə
        // heç nə yazmır (və oxumur).
        var trustedNow = await RequireTrustedNowAsync(scope, employeeId, "auto_delay", ct).ConfigureAwait(false);

        // İdempotentlik ön-yoxlaması: eyni açarla yazılmış cərimə varsa yenidən yaratmırıq.
        // SÜRƏTLİ YOL — yarış-təhlükəsiz DEYİL (SELECT→INSERT atomik deyil); əsas zəmanət
        // aşağıdakı `DuplicateFineSubmissionException` tutmasındadır (Python
        // `ManualFineUseCase.issue()` ilə eyni iki-qatlı naxış).
        var existing = await _repo.FindByIdempotencyKeyAsync(scope, idempotencyKey, ct).ConfigureAwait(false);
        if (existing is not null) return existing;

        // 3-STEP axını TƏSDİQ ANINI ötürür; ötürülmədikdə yoxlanmış server vaxtı.
        var now = issuedAt ?? trustedNow;

        var fine = Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: tenantId,
            employeeId: employeeId,
            storeId: storeId,
            source: FineSource.AutoDelay,
            amount: amount,
            issuedAt: now,
            appealWindowHours: appealWindowHours,
            leaveRequestId: leaveRequestId,
            idempotencyKey: idempotencyKey);

        try
        {
            await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
        }
        catch (DuplicateFineSubmissionException)
        {
            // TOCTOU: SELECT-i keçmiş, lakin DB unikal indeksinə dəymiş ikinci sorğu.
            // `ConcurrentVerificationConflictException` BURADA TUTULMUR — o, idempotentlik
            // deyil, yarış qapağıdır və Saga kompensasiyasına sərbəst sızmalıdır.
            var raced = await ReloadAfterDuplicateAsync(scope, idempotencyKey, ct).ConfigureAwait(false);
            await _audit.WriteAsync($"fine.issue.auto_delay.duplicate_race:{raced.Id}", employeeId, scope, ct).ConfigureAwait(false);
            return raced;
        }

        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        // Audit istisna udmur (CLAUDE.md §5) — hardcoded sətir sabit kodlanmır, dbKey deyil.
        await _audit.WriteAsync($"fine.issued.auto_delay:{fine.Id}", employeeId, scope, ct).ConfigureAwait(false);
        return fine;
    }

    /// <summary>
    /// AUTO_LATE_ARRIVAL — İŞƏ gecikmə cəriməsi. Davamiyyət sətrinə bağlanır (STEP C təsdiqi).
    /// Foto sübutu MƏCBUR DEYİL; issuer null (avtomatik cərimə) — pulu operator deyil, QAYDA kəsir.
    /// <para>
    /// <b><see cref="IssueAutoDelayAsync"/> ilə fərq yalnız MƏNBƏDƏDİR:</b> orada
    /// <c>leave_request_id</c>, burada <c>attendance_record_id</c>. Vaxt etibarlılığı,
    /// idempotentlik ön-yoxlaması, TOCTOU tutması və audit naxışı EYNİDİR — iki metod
    /// bilərəkdən ayrıdır ki, mənbəyə-bağlı məcburi sahə sükutla düşməsin (DB CHECK-i də
    /// eyni ayırmanı zorlayır, bax migration 001).
    /// </para>
    /// </summary>
    /// <param name="attendanceRecordId">Cərimənin SÜBUT bazası — təsdiqlənmiş davamiyyət sətri.</param>
    /// <param name="issuedAt">Təsdiq anı. <c>null</c> olduqda yoxlanmış server vaxtı.</param>
    public async Task<Fine> IssueLateArrivalAsync(
        StoreScope actorStoreScope,
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        Guid attendanceRecordId,
        Money amount,
        Guid idempotencyKey,
        int appealWindowHours = Fine.DefaultAppealWindowHours,
        DateTimeOffset? issuedAt = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        actorStoreScope.Assert(storeId, "fine.issue.auto_late_arrival");

        var scope = TenantScope.Create(tenantId);

        // Etibarsız saatda cərimə YAZILMIR — 72-saatlıq etiraz pəncərəsi saxta möhürlə
        // başlaya bilməz (IssueAutoDelayAsync ilə eyni fail-closed qapı).
        var trustedNow = await RequireTrustedNowAsync(scope, employeeId, "auto_late_arrival", ct).ConfigureAwait(false);

        // SÜRƏTLİ YOL — yarış-təhlükəsiz deyil; əsas zəmanət aşağıdakı duplicate tutmasındadır.
        var existing = await _repo.FindByIdempotencyKeyAsync(scope, idempotencyKey, ct).ConfigureAwait(false);
        if (existing is not null) return existing;

        var now = issuedAt ?? trustedNow;

        var fine = Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: tenantId,
            employeeId: employeeId,
            storeId: storeId,
            source: FineSource.AutoLateArrival,
            amount: amount,
            issuedAt: now,
            appealWindowHours: appealWindowHours,
            idempotencyKey: idempotencyKey,
            attendanceRecordId: attendanceRecordId);

        try
        {
            await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
        }
        catch (DuplicateFineSubmissionException)
        {
            // TOCTOU: SELECT-i keçmiş, lakin DB unikal indeksinə dəymiş ikinci sorğu.
            // `ConcurrentVerificationConflictException` BURADA TUTULMUR — o, idempotentlik
            // deyil, yarış qapağıdır və Saga kompensasiyasına sərbəst sızmalıdır.
            var raced = await ReloadAfterDuplicateAsync(scope, idempotencyKey, ct).ConfigureAwait(false);
            await _audit.WriteAsync($"fine.issue.auto_late_arrival.duplicate_race:{raced.Id}", employeeId, scope, ct).ConfigureAwait(false);
            return raced;
        }

        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.issued.auto_late_arrival:{fine.Id}", employeeId, scope, ct).ConfigureAwait(false);
        return fine;
    }

    /// <summary>
    /// MANUAL_CAMERA — Kamera Operatorunun müşahidəsi. Foto sübutu, cərimə növü, operator ID
    /// MƏCBURİDİR (aqreqat konstruktoru yoxlayır; use case tərəfindən buraya baş vurulmur).
    /// <para>Batch D Wave 9: <see cref="StoreScope"/> ilə mağaza-səviyyəli assertion.</para>
    /// </summary>
    public async Task<Fine> IssueManualAsync(
        StoreScope actorStoreScope,
        Guid tenantId,
        Guid employeeId,
        Guid storeId,
        Guid operatorId,
        Guid fineTypeId,
        Money amount,
        string photoEvidenceUrl,
        Guid idempotencyKey,
        int appealWindowHours = Fine.DefaultAppealWindowHours,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Camera Operator STRUCTURAL olaraq SingleStore daşıyır — kioskun mağazasından
        // kənar cərimə yazması onsuz da mümkün deyil. Bu assertion ikinci qat: SEC-004
        // (structural role escalation) dəliklərinə qarşı.
        actorStoreScope.Assert(storeId, "fine.issue.manual");

        var scope = TenantScope.Create(tenantId);

        // SELF GUARD — operator ÖZÜNƏ cərimə yaza bilməz (canlı QA, 2026-09-26: kamera
        // nəzarətçisi öz adına cərimə yazdı və o, icmala düşdü). Cəriməni yazan onun
        // sübutunu da seçir — özünə yazılan cərimə nə nəzarət, nə cəza deyil, yalnız
        // audit izini çirkləndirir. Port tələb etmir, ona görə HƏR ŞEYDƏN ƏVVƏL yoxlanılır.
        if (employeeId == operatorId)
        {
            await _audit.WriteAsync("fine.issue.manual.self_denied", operatorId, scope, ct).ConfigureAwait(false);
            throw new UnauthorizedFineIssuanceException(
                "Özünüzə cərimə yaza bilməzsiniz — bunu başqa nəzarətçi etməlidir.");
        }

        // Y-31 — RUNTIME icazə qapısı. `PermissionCatalog`-da `can_issue_fines` yalnız
        // CameraOperator-un defolt flag-idir (IsAntiFraud + IsCameraOnly), lakin KATALOQ
        // yalnız DEFOLTU təsvir edir: fərdi GRANT/DENY override-ları və rol dəyişiklikləri
        // effektiv icazəni dəyişir. Bu yolda əvvəl YALNIZ mağaza sərhədi (StoreScope) və
        // saat etibarlılığı yoxlanılırdı — yəni `can_issue_fines` DAŞIMAYAN aktor da
        // manual cərimə yaza bilirdi. Avtomatik yol (IssueAutoDelayAsync) qəsdən bu
        // qapıdan keçmir: onu operator deyil, 3-STEP axını (sistem) başladır.
        await RequireIssuePermissionAsync(scope, operatorId, ct).ConfigureAwait(false);

        // BUG FIX (vaxt etibarlılığı): `var (now, _)` saatın etibarlılığını ATIRDI — bax
        // IssueAutoDelayAsync şərhi. Manual cərimədə risk daha böyükdür: `issuedAt` tamamilə
        // kioskun saatındandır və etiraz pəncərəsinin başlanğıcını təyin edir.
        var now = await RequireTrustedNowAsync(scope, operatorId, "manual", ct).ConfigureAwait(false);

        // ─────────────────────────────────────────────────────────────────────────
        // MƏBLƏĞ KATALOQDAN GƏLİR — ANTİ-FRAUD (SPEC bölmə 4).
        //
        // NƏ SINMIŞDI: məbləğ tamamilə çağırandan gəlirdi və heç bir yerdə kataloqla
        // TUTUŞDURULMURDU. `ManualFineIssueView`-də isə operator onu SƏRBƏST yazırdı.
        // Nəticə: kataloqda 5 AZN olan pozuntuya görə 500 AZN kəsmək də, tanışına 0.01 AZN
        // yazmaq da mümkün idi — audit sətri tamamilə normal görünürdü. `Fine.Issue`-nun
        // şərhi bunun ƏKSİNİ iddia edirdi («operator sərbəst məbləğ təyin edə bilməz»),
        // yəni qayda SƏNƏDLƏNMİŞ, lakin TƏTBİQ EDİLMƏMİŞ idi.
        //
        // `AmountForNewFine()` eyni anda DEAKTİV növü də bloklayır — o yoxlama da bu
        // yolda ümumiyyətlə keçilmirdi (metodun produksiyada çağıranı yox idi).
        if (_catalog is null)
            throw new InvalidOperationException(
                "Cərimə növü kataloqu inject edilməyib — manual cərimənin məbləği " +
                "yoxlanıla bilməz (fail-closed, anti-fraud).");

        var fineType = await _catalog.GetFineTypeAsync(scope, fineTypeId, ct).ConfigureAwait(false)
            ?? throw new DomainRuleException(
                $"Cərimə növü tapılmadı ({fineTypeId}) — manual cərimə yazıla bilməz.");

        var catalogAmount = fineType.AmountForNewFine();

        // Uyğunsuzluq SÜKUTLA düzəldilmir, AÇIQ rədd edilir: çağıran fərqli məbləğ
        // göndəribsə bu, ya UI qüsurudur, ya sui-istifadə cəhdi — hər ikisi görünməlidir.
        if (amount != catalogAmount)
            throw new DomainRuleException(
                $"Manual cərimənin məbləği kataloqla üst-üstə düşmür: göndərilən {amount}, " +
                $"«{fineType.Name}» növünün kataloq məbləği {catalogAmount}. " +
                "Operator sərbəst məbləğ təyin edə bilməz (anti-fraud, SPEC bölmə 4).");

        // Bundan sonra kataloq dəyəri işlədilir — parametr yalnız uyğunluq yoxlaması üçündür.
        amount = catalogAmount;

        await RequireOutranksAsync(scope, operatorId, employeeId, ct).ConfigureAwait(false);

        var existing = await _repo.FindByIdempotencyKeyAsync(scope, idempotencyKey, ct).ConfigureAwait(false);
        if (existing is not null) return existing;

        var fine = Fine.Issue(
            fineId: Guid.NewGuid(),
            tenantId: tenantId,
            employeeId: employeeId,
            storeId: storeId,
            source: FineSource.ManualCamera,
            amount: amount,
            issuedAt: now,
            appealWindowHours: appealWindowHours,
            fineTypeId: fineTypeId,
            issuedBy: operatorId,
            photoEvidenceUrl: photoEvidenceUrl,
            idempotencyKey: idempotencyKey);

        try
        {
            await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
        }
        catch (DuplicateFineSubmissionException)
        {
            // D7/SEC-7 (Python `ManualFineUseCase.issue()` sətir 336-355 köçürməsi): operatorun
            // ikiqat kliki. İSTİSNA ATMIRIQ — ekran "xəta" göstərsəydi operator ÜÇÜNCÜ dəfə
            // basardı, yəni qorunmaq istədiyimiz dövrəni genişləndirərdik.
            var raced = await ReloadAfterDuplicateAsync(scope, idempotencyKey, ct).ConfigureAwait(false);
            await _audit.WriteAsync($"fine.issue.manual.duplicate_race:{raced.Id}", operatorId, scope, ct).ConfigureAwait(false);
            return raced;
        }

        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.issued.manual:{fine.Id}", operatorId, scope, ct).ConfigureAwait(false);
        return fine;
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    /// <summary>
    /// Y-31 — manual cərimə üçün `can_issue_fines` effektiv icazəsi. Fail-closed:
    /// icazə xidməti xəta atsa da cərimə YAZILMIR.
    /// <para>
    /// <b>Niyə audit sətri istisnadan ƏVVƏL yazılır:</b> bloklanmış cəhdin özü anti-fraud
    /// siqnalıdır — «kim icazəsiz cərimə yazmağa çalışdı» sualı sonradan verilir.
    /// </para>
    /// </summary>
    /// <summary>
    /// STRICT HIERARCHY GUARD — operator yalnız özündən CİDDİ ŞƏKİLDƏ aşağı pillədəki işçiyə
    /// cərimə yaza bilər (<see cref="RoleGuard.CanActOn"/>, bərabər pillə DEYİL).
    ///
    /// <para>
    /// <b>Niyə (canlı QA, 2026-09-26):</b> kamera nəzarətçisinin siyahısında HR adminləri və
    /// digər nəzarətçilər də var idi və onlara cərimə yazmaq mümkün idi. Eyni pillədəki
    /// nəzarətçilərin bir-birinə cərimə yazması qarşılıqlı təzyiq alətinə çevrilir; HR-a
    /// cərimə isə onun öz etiraz qərarını mübahisəli edir.
    /// </para>
    ///
    /// <para>
    /// <b>Port yoxdursa fail-closed</b> — kataloq qapısı ilə eyni qayda: «unudulmuş
    /// asılılıq» qapını açıq qoymur, bağlayır. Rol oxunmasa (işçi tapılmadı) da rədd edilir.
    /// Port adı POS-dandır, lakin məzmunu ümumidir (işçinin sistem rolu) — ikinci eyni port
    /// yaratmaq iki mənbə demək olardı.
    /// </para>
    /// </summary>
    private async Task RequireOutranksAsync(TenantScope scope, Guid operatorId, Guid employeeId, CancellationToken ct)
    {
        if (_roles is null)
            throw new InvalidOperationException(
                "Rol portu inject edilməyib — iyerarxiya yoxlanıla bilməz (fail-closed).");

        var operatorRole = await _roles.GetRoleAsync(scope, operatorId, ct).ConfigureAwait(false);
        var targetRole = await _roles.GetRoleAsync(scope, employeeId, ct).ConfigureAwait(false);
        if (operatorRole is SystemRole op && targetRole is SystemRole target && RoleGuard.CanActOn(op, target))
            return;

        await _audit.WriteAsync("fine.issue.manual.hierarchy_denied", operatorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedFineIssuanceException(
            "Bu işçiyə cərimə yaza bilməzsiniz — cərimə yalnız sizdən aşağı vəzifədəki işçiyə yazılır.");
    }

    private async Task RequireIssuePermissionAsync(TenantScope scope, Guid operatorId, CancellationToken ct)
    {
        bool allowed;
        try
        {
            allowed = await _permissions
                .HasPermissionAsync(scope, operatorId, PermissionCatalog.DbKey(Permission.CanIssueFines), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Fail-closed: icazə mənbəyi əlçatmazdırsa «icazə var» fərz etmirik.
            await _audit.WriteAsync("fine.issue.manual.permission_unavailable", operatorId, scope, ct).ConfigureAwait(false);
            throw new UnauthorizedFineIssuanceException(
                "Cərimə icazəsi yoxlanıla bilmədi — cərimə yazılmadı (fail-closed).", ex);
        }

        if (!allowed)
        {
            await _audit.WriteAsync("fine.issue.manual.denied", operatorId, scope, ct).ConfigureAwait(false);
            throw new UnauthorizedFineIssuanceException(
                "Bu aktor `can_issue_fines` icazəsi daşımır — manual cərimə yazıla bilməz.");
        }
    }

    /// <summary>
    /// Etibarlı server vaxtı — `Untrusted` saatda cərimə YAZILMIR (fail-closed).
    /// <para>
    /// <b>Niyə istisna, `null` deyil:</b> hər iki metod <c>Task&lt;Fine&gt;</c> qaytarır və
    /// çağıranlar (Saga addımı daxil) "cərimə var" invariantına söykənir. Eyni naxış
    /// <c>FineReviewUseCase.RequireTrustedNowAsync</c>-dədir — audit sətri əvvəl yazılır ki,
    /// bloklanmış cəhd izsiz qalmasın.
    /// </para>
    /// </summary>
    private async Task<DateTimeOffset> RequireTrustedNowAsync(
        TenantScope auditScope, Guid actorId, string action, CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync($"fine.issue.{action}.untrusted_clock", actorId, auditScope, ct).ConfigureAwait(false);
            throw new InvalidOperationException(
                "Server vaxtı doğrulanmayıb — cərimə yazılmadı (72-saatlıq etiraz pəncərəsi " +
                "saxta möhürlə başlaya bilməz).");
        }
        return now;
    }

    /// <summary>
    /// Unikal-indeks toqquşmasından sonra MÖVCUD sətri qaytarır (idempotent nəticə).
    /// Tapılmazsa istisna sükutla udulmur: bu, DB zəmanətinin ÖZÜNÜN pozulmasıdır
    /// (indeks var, sətir yoxdur) — Python `fine_management.py:354` ilə eyni.
    /// </summary>
    private async Task<Fine> ReloadAfterDuplicateAsync(TenantScope scope, Guid idempotencyKey, CancellationToken ct)
    {
        var raced = await _repo.FindByIdempotencyKeyAsync(scope, idempotencyKey, ct).ConfigureAwait(false);
        return raced ?? throw new InvalidOperationException(
            "İdempotentlik zəmanəti pozuldu: unikal indeks toqquşdu, lakin mövcud cərimə " +
            $"tapılmadı (açar {idempotencyKey}).");
    }

    // ─── Wave 9 backwards-compat: köhnə imzalar test/legacy hallar üçün AllStores(Root) ilə keçir.
    // Yeni çağırılar StoreScope overload-una köçürülməlidir; Obsolete atributu warning verir.

    [Obsolete("Wave 9: StoreScope overload istifadə et — mağaza sərhədi assertion tələb olunur.")]
    public Task<Fine> IssueAutoDelayAsync(
        Guid tenantId, Guid employeeId, Guid storeId, Guid leaveRequestId,
        Money amount, Guid idempotencyKey,
        int appealWindowHours = Fine.DefaultAppealWindowHours,
        CancellationToken ct = default) =>
        IssueAutoDelayAsync(
            StoreScope.AllStores(TenantScope.Root),
            tenantId, employeeId, storeId, leaveRequestId, amount, idempotencyKey,
            appealWindowHours, issuedAt: null, ct);

    [Obsolete("Wave 9: StoreScope overload istifadə et — mağaza sərhədi assertion tələb olunur.")]
    public Task<Fine> IssueManualAsync(
        Guid tenantId, Guid employeeId, Guid storeId, Guid operatorId,
        Guid fineTypeId, Money amount, string photoEvidenceUrl, Guid idempotencyKey,
        int appealWindowHours = Fine.DefaultAppealWindowHours,
        CancellationToken ct = default) =>
        IssueManualAsync(
            StoreScope.AllStores(TenantScope.Root),
            tenantId, employeeId, storeId, operatorId, fineTypeId, amount,
            photoEvidenceUrl, idempotencyKey, appealWindowHours, ct);
}
