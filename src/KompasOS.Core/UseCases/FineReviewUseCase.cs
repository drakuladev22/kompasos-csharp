using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 4/6 — Aylıq İcmalda cərimə qərarı (Python <c>fine_review_use_case.py</c>
/// ekvivalenti). <see cref="FineIssuanceUseCase"/>-dən FƏRQLİ: bu, YENİ cərimə yaratmır,
/// artıq <see cref="FineStatus.PendingReview"/> statusunda olan cərimə üzərində QƏRAR verir.
/// <para>
/// <b>can_publish_fines HƏR İKİ metodda tələb olunur:</b> Rədd (<see cref="RejectAsync"/>)
/// də İCMAL SƏLAHİYYƏTİDİR (<see cref="Fine.DiscardInReview"/>) — "Sil" düyməsini görən
/// hər kəs onu Root/CEO/Admin/HR_Admin-dən başqası ola bilməz, çünki bu, CLAUDE.md §5-in
/// kamera-only anti-fraud siyahısındakı flag-dir (StoreManager/Seller-ə HEÇ VAXT verilmir).
/// </para>
/// <para>
/// <b>Batch D — Wave 9 StoreScope integration:</b> hər iki metod <see cref="StoreScope"/>
/// qəbul edir. Cərimə yükləndikdən sonra <c>fine.StoreId</c> aktorun scope-una qarşı yoxlanılır.
/// <b>Niyə defense-in-depth:</b> Store Manager onsuz da <c>can_publish_fines</c> daşımır
/// (CameraOnly), amma StoreScope assertion-u tenant içində cross-store review sızmasının qarşısını
/// alır — məs. HR_Admin çoxlu mağazaya sahibdir, amma UI-də başqa mağazanın fine-ı səhvən açılsa
/// fail-closed atır.
/// </para>
/// </summary>
public sealed class FineReviewUseCase
{
    private readonly IFineRepository _repo;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly ISystemLimits _limits;
    private readonly IFineEvidenceSyncReader? _evidenceSync;
    private readonly IFineReviewEmployeeStatusReader? _employees;

    /// <param name="limits">
    /// <b>Y-29 — MƏCBURİDİR</b> (Python <c>MonthlyFineReviewUseCase</c> ilə eyni qərar):
    /// etiraz pəncərəsi NƏŞR ANINDA dondurulur (<c>appeal_window_closes_at</c>) və sonradan
    /// düzəldilə bilmir. Limit mənbəyi olmayan nəşr işçinin etiraz hüququnu SÜKUTLA 72 saata
    /// sabitləyərdi — tenant <c>FINE_APPEAL_WINDOW_HOURS = 120</c> təyin etsə işçi 48 saatı
    /// itirirdi. Ona görə asılılıq opsional DEYİL.
    /// </param>
    /// <param name="evidenceSync">
    /// <b>Y-30 (T3)</b> — sübut şəklinin Drive-a HƏQİQƏTƏN yüklənib-yüklənmədiyini oxuyur.
    /// <c>null</c> = kompozisiya kökü portu hələ bağlamayıb; bu halda köhnə davranış DƏYİŞMİR
    /// (Python-dakı eyni naxış və eyni səbəb) — sükutla YENİ bloklama yaranmır.
    /// </param>
    /// <param name="employees">
    /// <b>Y-30 (D2)</b> — deaktiv işçi yoxlaması. <paramref name="evidenceSync"/> ilə eyni
    /// opsionallıq semantikası.
    /// </param>
    public FineReviewUseCase(
        IFineRepository repo,
        IPermissionService permissions,
        IServerClock clock,
        IDomainEventDispatcher events,
        IAuditLog audit,
        ISystemLimits limits,
        IFineEvidenceSyncReader? evidenceSync = null,
        IFineReviewEmployeeStatusReader? employees = null)
    {
        _repo = repo;
        _permissions = permissions;
        _clock = clock;
        _events = events;
        _audit = audit;
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _evidenceSync = evidenceSync;
        _employees = employees;
    }

    /// <summary>«Bütün Filiallara Göndər» — icmalda təsdiq. Etiraz pəncərəsi bu andan başlayır.
    /// <para>Batch D Wave 9: <see cref="StoreScope"/> ilə mağaza-səviyyəli defense-in-depth.</para></summary>
    public async Task<Fine> ApproveAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid fineId, Guid? reviewBatchId = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var scope = TenantScope.Create(tenantId);
        await RequirePermissionAsync(scope, actorId, "approve", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(scope, actorId, "approve", ct).ConfigureAwait(false);
        var fine = await LoadInTenantAsync(scope, tenantId, fineId, ct).ConfigureAwait(false);

        // Wave 9 scope check — fine YÜKLƏNDİKDƏN sonra, çünki store_id yalnız aggregate-dədir.
        // Fail-closed: uyğunsuzluqda mutation baş vermir, audit-də "denied" görünmür (violation
        // exception onsuz da IsSecurityCritical alarm channel-ə düşür — StoreScope.Assert şərhinə bax).
        actorStoreScope.Assert(fine.StoreId, "fine.review.approve");

        // ───────── Y-30 — NƏŞRDƏN ƏVVƏLKİ SAXLAMA QAPILARI (fail-closed) ─────────
        // Toplu axında (`PublishBatchAsync`) bunlar SƏTRİ TƏXİRƏ SALIR; tək-sətir yolunda
        // isə çağıran məhz BU cəriməni nəşr etməyi tələb etdiyi üçün sükutla «heç nə
        // etmədim» qaytarmaq olmaz — səbəb tipli istisna ilə YUXARI qaytarılır ki, ekran
        // operatora nəyi gözlədiyini deyə bilsin.
        var hold = await ResolveHoldAsync(scope, fine, ct).ConfigureAwait(false);
        if (hold is FinePublishHoldReason reason)
        {
            await _audit.WriteAsync($"fine.review.approve.held:{reason}:{fine.Id}", actorId, scope, ct)
                .ConfigureAwait(false);
            throw new FinePublishHeldException(reason, fine.Id);
        }

        var appealWindowHours = await ResolveAppealWindowHoursAsync(scope, ct).ConfigureAwait(false);
        fine.Publish(actorId, now, appealWindowHours: appealWindowHours, reviewBatchId: reviewBatchId);

        await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.review.approved:{fine.Id}", actorId, scope, ct).ConfigureAwait(false);
        return fine;
    }

    /// <summary>İcmalda «Sil» — cərimə heç vaxt işçiyə görünmür (bax <see cref="Fine.DiscardInReview"/>).
    /// <para>Batch D Wave 9: <see cref="StoreScope"/> ilə mağaza-səviyyəli defense-in-depth.</para></summary>
    public async Task<Fine> RejectAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, Guid fineId, string reason, Guid? reviewBatchId = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        var scope = TenantScope.Create(tenantId);
        await RequirePermissionAsync(scope, actorId, "reject", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(scope, actorId, "reject", ct).ConfigureAwait(false);
        var fine = await LoadInTenantAsync(scope, tenantId, fineId, ct).ConfigureAwait(false);

        actorStoreScope.Assert(fine.StoreId, "fine.review.reject");

        fine.DiscardInReview(actorId, now, reason, reviewBatchId);

        await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync($"fine.review.rejected:{fine.Id}", actorId, scope, ct).ConfigureAwait(false);
        return fine;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Y-30 — «[Bütün Filiallara Göndər]» TOPLU NƏŞRİ (Python `publish_batch` portu).
    //
    // NİYƏ TƏK-SƏTİR `ApproveAsync` KİFAYƏT ETMİRDİ:
    //   * `batch_id` — «bu cərimə hansı aylıq icmalda nəşr olundu?» sualı sətir-sətir
    //     təsdiqdə cavabsız qalırdı (hər klik ayrı təsadüfi batch və ya `null`);
    //   * `PublishResult` icmalı — nəşr edən şəxs NƏYİN nəşr OLUNMADIĞINI görmürdü;
    //   * saxlama qolları (deaktiv işçi, sinxronlaşmamış foto sübutu) heç yerdə YOX idi.
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Aylıq icmalın bütün qərarlarını BİR partiyada tətbiq edir.
    /// <para>
    /// <b>Qərar verilməmiş sətir «Saxla» sayılır</b> — UI-dakı defolt ilə eyni (Python
    /// <c>publish_batch</c>). Ona görə <paramref name="reviewedFineIds"/> icmal cədvəlinin
    /// TAM məzmunudur, <paramref name="decisions"/> isə yalnız fərqlənən sətirlərdir.
    /// </para>
    /// <para>
    /// <b>ATOMİKLİK MƏHDUDİYYƏTİ (açıq yazılır, gizlədilmir):</b> <see cref="IFineRepository"/>
    /// tranzaksiya portu vermir. Ona görə BÜTÜN qərarlar əvvəlcə yaddaşda tətbiq olunur
    /// (validasiya + saxlama qolları), yazı isə ondan SONRA başlayır — yəni qərar səhvi heç
    /// bir sətri yazmadan rədd olunur. Yazı ortasında nasazlıq baş verərsə əməliyyat
    /// <c>fine.review.batch.pending_reconciliation</c> audit sətri ilə işarələnib istisna
    /// YUXARI ötürülür (CLAUDE.md §1 saga qaydası: tutarsız hal SÜKUTLA qalmır).
    /// </para>
    /// </summary>
    /// <param name="reviewMonth">İcmal ayı — <c>YYYY-MM</c> (DB <c>chk_batch_month</c> güzgüsü).</param>
    public async Task<FinePublishResult> PublishBatchAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid actorId, string reviewMonth,
        IReadOnlyList<Guid> reviewedFineIds,
        IReadOnlyList<FineDecision>? decisions = null,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (reviewedFineIds is null) throw new ArgumentNullException(nameof(reviewedFineIds));
        RequireReviewMonth(reviewMonth);

        var scope = TenantScope.Create(tenantId);
        await RequirePermissionAsync(scope, actorId, "publish_batch", ct).ConfigureAwait(false);
        var now = await RequireTrustedNowAsync(scope, actorId, "publish_batch", ct).ConfigureAwait(false);

        var byId = new Dictionary<Guid, FineDecision>();
        foreach (var decision in decisions ?? Array.Empty<FineDecision>())
            byId[decision.FineId] = decision;

        var reviewed = new HashSet<Guid>(reviewedFineIds);
        var unknown = byId.Keys.Where(id => !reviewed.Contains(id)).ToList();
        if (unknown.Count > 0)
            throw new DomainRuleException(
                $"İcmalda olmayan cərimə üçün qərar verildi: {string.Join(", ", unknown)}");

        // Sətirlər YÜKLƏNİR və mağaza sərhədi hər biri üçün ayrıca yoxlanır (fail-closed:
        // bir sətir də scope-dan kənardırsa HEÇ NƏ yazılmır — yarımçıq partiya olmur).
        var pending = new List<Fine>();
        // Sıra QORUNUR (`Distinct`, dəst DEYİL): nəticə siyahıları və audit sətri icmal
        // cədvəlindəki sıra ilə oxunur — determinist çıxış diaqnostikanı asanlaşdırır.
        foreach (var fineId in reviewedFineIds.Distinct())
        {
            var fine = await LoadInTenantAsync(scope, tenantId, fineId, ct).ConfigureAwait(false);
            actorStoreScope.Assert(fine.StoreId, "fine.review.publish_batch");
            // Artıq nəşr olunmuş/ləğv edilmiş sətir SÜKUTLA atlanır — ikiqat klik və ya
            // paralel icmal partiyanı tamamilə rədd etməməlidir.
            if (fine.Status is FineStatus.PendingReview) pending.Add(fine);
        }

        if (pending.Count == 0)
            throw new DomainRuleException("Bu ay üçün nəşr gözləyən cərimə yoxdur.");

        // Limit BİR DƏFƏ oxunur: eyni basışda nəşr olunan cərimələrin pəncərəsi eyni
        // uzunluqda olmalıdır (dəst ortasında Root limiti dəyişsə iki fərqli müddət yaranardı).
        var appealWindowHours = await ResolveAppealWindowHoursAsync(scope, ct).ConfigureAwait(false);
        var unsyncedEvidence = await UnsyncedEvidenceIdsAsync(scope, pending, ct).ConfigureAwait(false);

        var batchId = Guid.NewGuid();
        var published = new List<Guid>();
        var discarded = new List<Guid>();
        var heldInactive = new List<Guid>();
        var heldMissingEvidence = new List<Guid>();
        var mutated = new List<Fine>();

        foreach (var fine in pending)
        {
            var decision = byId.TryGetValue(fine.Id, out var d) ? d : FineDecision.Keep(fine.Id);

            if (decision.Decision is FineReviewDecision.Discard)
            {
                // Səbəb uzunluğunu aqreqat yoxlayır (`MinReversalReasonLength`) — burada
                // TƏKRARLANMIR ki, qayda iki yerdə yaşamasın.
                fine.DiscardInReview(actorId, now, decision.Reason ?? string.Empty, batchId);
                discarded.Add(fine.Id);
                mutated.Add(fine);
                continue;
            }

            // SIRA ƏHƏMİYYƏTLİDİR (Python ilə eyni): deaktiv işçi ŞƏXSİN vəziyyətidir və
            // şəkil yüklənsə belə həll olunmur — ona görə əvvəl gəlir.
            if (await IsEmployeeInactiveAsync(scope, fine.EmployeeId, ct).ConfigureAwait(false))
            {
                heldInactive.Add(fine.Id);   // MUTASİYA YOXDUR — sətir PENDING_REVIEW qalır.
                continue;
            }

            if (unsyncedEvidence.Contains(fine.Id))
            {
                heldMissingEvidence.Add(fine.Id);
                continue;
            }

            fine.Publish(actorId, now, appealWindowHours: appealWindowHours, reviewBatchId: batchId);
            published.Add(fine.Id);
            mutated.Add(fine);
        }

        var saved = 0;
        try
        {
            foreach (var fine in mutated)
            {
                await _repo.SaveAsync(scope, fine, ct).ConfigureAwait(false);
                saved++;
            }
        }
        catch (Exception)
        {
            await _audit.WriteAsync(
                $"fine.review.batch.pending_reconciliation:{batchId}:saved={saved}/{mutated.Count}",
                actorId, scope, ct).ConfigureAwait(false);
            throw;
        }

        foreach (var fine in mutated)
            await _events.DispatchAllAsync(fine.CollectEvents(), ct).ConfigureAwait(false);

        await _audit.WriteAsync(
            $"fine.review.batch.published:{batchId}:month={reviewMonth}" +
            $":published={published.Count}:discarded={discarded.Count}" +
            $":held_inactive={heldInactive.Count}:held_missing_evidence={heldMissingEvidence.Count}" +
            $":appeal_window_hours={appealWindowHours}",
            actorId, scope, ct).ConfigureAwait(false);

        return new FinePublishResult(
            batchId, reviewMonth, appealWindowHours,
            published, discarded, heldInactive, heldMissingEvidence);
    }

    // ─── Wave 9 backwards-compat overload-ları — köhnə çağırış AllStores(Root) ilə keçir.
    [Obsolete("Wave 9: StoreScope overload istifadə et — mağaza sərhədi assertion tələb olunur.")]
    public Task<Fine> ApproveAsync(
        Guid tenantId, Guid actorId, Guid fineId, Guid? reviewBatchId = null,
        CancellationToken ct = default) =>
        ApproveAsync(StoreScope.AllStores(TenantScope.Root), tenantId, actorId, fineId, reviewBatchId, ct);

    [Obsolete("Wave 9: StoreScope overload istifadə et — mağaza sərhədi assertion tələb olunur.")]
    public Task<Fine> RejectAsync(
        Guid tenantId, Guid actorId, Guid fineId, string reason, Guid? reviewBatchId = null,
        CancellationToken ct = default) =>
        RejectAsync(StoreScope.AllStores(TenantScope.Root), tenantId, actorId, fineId, reason, reviewBatchId, ct);

    private async Task RequirePermissionAsync(TenantScope scope, Guid actorId, string action, CancellationToken ct)
    {
        if (await _permissions.HasPermissionAsync(scope, actorId, Permission.CanPublishFines, ct).ConfigureAwait(false))
            return;
        await _audit.WriteAsync($"fine.review.{action}.denied", actorId, scope, ct).ConfigureAwait(false);
        throw new UnauthorizedAccessException("«can_publish_fines» icazəsi yoxdur.");
    }

    // Wave 7 audit tenant izolyasiyası: çağıran metodda tenant əlçatandır — auditScope param kimi ötürülür
    // (əvvəl köməkçi metod Root yazırdı və rədd/permission-denied sətrləri tenant_id NULL düşürdü).
    private async Task<DateTimeOffset> RequireTrustedNowAsync(TenantScope auditScope, Guid actorId, string action, CancellationToken ct)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync($"fine.review.{action}.untrusted_clock", actorId, auditScope, ct).ConfigureAwait(false);
            throw new InvalidOperationException("Server vaxtı doğrulanmayıb — icmal qərarı dayandırıldı.");
        }
        return now;
    }

    /// <summary><see cref="IFineRepository.GetByIdAsync"/> tenant süzgəci APARMIR (RLS-ə tabe
    /// deyil, interfeys şərhi) — çarpaz-tenant sızmanın qarşısı BURADA alınır.</summary>
    private async Task<Fine> LoadInTenantAsync(TenantScope scope, Guid tenantId, Guid fineId, CancellationToken ct)
    {
        var fine = await _repo.GetByIdAsync(scope, fineId, ct).ConfigureAwait(false);
        if (fine is null || fine.TenantId != tenantId)
            throw new InvalidOperationException($"Cərimə tapılmadı: {fineId}");
        return fine;
    }

    /// <summary>
    /// Y-29 — tenant-ın <c>FINE_APPEAL_WINDOW_HOURS</c> dəyəri.
    /// <para>
    /// Qüsurlu (≤0) dəyər SPEC defoltuna düşür: sıfır pəncərə işçinin etiraz hüququnu
    /// tamamilə silərdi. Eyni normallaşdırma cərimə VERMƏ yolunda da var
    /// (<c>LeaveVerificationUseCase.IssueDelayFineAsync</c>) — indi hər iki uc eyni qaydadadır.
    /// </para>
    /// </summary>
    private async Task<int> ResolveAppealWindowHoursAsync(TenantScope scope, CancellationToken ct)
    {
        var hours = await _limits
            .GetIntAsync(scope, SystemLimitKey.FineAppealWindowHours, ct)
            .ConfigureAwait(false);
        return hours > 0 ? hours : Fine.DefaultAppealWindowHours;
    }

    /// <summary>Tək sətir üçün saxlama səbəbi — yoxdursa <c>null</c>.</summary>
    private async Task<FinePublishHoldReason?> ResolveHoldAsync(TenantScope scope, Fine fine, CancellationToken ct)
    {
        if (await IsEmployeeInactiveAsync(scope, fine.EmployeeId, ct).ConfigureAwait(false))
            return FinePublishHoldReason.InactiveEmployee;

        var unsynced = await UnsyncedEvidenceIdsAsync(scope, new[] { fine }, ct).ConfigureAwait(false);
        return unsynced.Contains(fine.Id) ? FinePublishHoldReason.UnsyncedEvidence : null;
    }

    /// <summary>
    /// D2 — işçi nəşr ANINDA deaktivdirsə cərimə nəşr edilmir: etiraz pəncərəsi
    /// <c>published_at</c>-dan başlayır, deaktiv hesab isə giriş edə bilmir, yəni AÇILA
    /// BİLMƏYƏN pəncərəli cərimə struktur olaraq natamamdır.
    /// <para>Port bağlanmayıbsa yoxlama APARILMIR (köhnə davranış) — tapılmayan işçi isə
    /// «deaktiv» sayılır: nəşr ETMƏMƏK bu axında həmişə təhlükəsiz tərəfdir.</para>
    /// </summary>
    private async Task<bool> IsEmployeeInactiveAsync(TenantScope scope, Guid employeeId, CancellationToken ct)
    {
        if (_employees is null) return false;
        return !await _employees.IsActiveAsync(scope, employeeId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// T3 — şəkli HƏLƏ Drive-a yüklənməmiş <see cref="FineSource.ManualCamera"/> cərimələri.
    /// <para>
    /// <b>SÜZGƏC BURADADIR, REPO-DA YOX:</b> «hansı mənbənin sübutu MƏCBURİDİR» BİZNES
    /// qaydasıdır (<see cref="Fine.Issue"/> onu yaradılışda tətbiq edir). SQL-ə köçürülsəydi
    /// qayda iki yerdə yaşayardı və yeni mənbə növü əlavə olunanda sükutla ayrılardı.
    /// <c>AUTO_DELAY</c>/<c>AUTO_LATE_ARRIVAL</c> cərimələrinin şəkli YOXDUR və olmamalıdır —
    /// onları bu dəstə salsaydıq gecikmə cərimələrinin HAMISI əbədi gözləyən qalardı.
    /// </para>
    /// </summary>
    private async Task<IReadOnlySet<Guid>> UnsyncedEvidenceIdsAsync(
        TenantScope scope, IReadOnlyCollection<Fine> candidates, CancellationToken ct)
    {
        if (_evidenceSync is null) return EmptyGuidSet;
        var cameraIds = candidates
            .Where(f => f.Source is FineSource.ManualCamera)
            .Select(f => f.Id)
            .ToList();
        if (cameraIds.Count == 0) return EmptyGuidSet;
        return await _evidenceSync.UnsyncedEvidenceIdsAsync(scope, cameraIds, ct).ConfigureAwait(false);
    }

    private static readonly IReadOnlySet<Guid> EmptyGuidSet = new HashSet<Guid>();

    /// <summary><c>YYYY-MM</c> — DB-dəki <c>chk_batch_month</c> ilə eyni qayda.</summary>
    private static void RequireReviewMonth(string value)
    {
        var parts = (value ?? string.Empty).Split('-');
        var valid = parts.Length == 2
            && parts[0].Length == 4 && parts[0].All(char.IsAsciiDigit)
            && parts[1].Length == 2 && parts[1].All(char.IsAsciiDigit)
            && int.TryParse(parts[1], out var month) && month is >= 1 and <= 12;
        if (!valid)
            throw new DomainRuleException($"İcmal ayı 'YYYY-MM' formatında olmalıdır: '{value}'.");
    }
}

/// <summary>İcmal cədvəlinin bir sətri üzrə qərar.</summary>
public sealed record FineDecision(Guid FineId, FineReviewDecision Decision, string? Reason = null)
{
    /// <summary>Defolt qərar — sətir nəşr olunur.</summary>
    public static FineDecision Keep(Guid fineId) => new(fineId, FineReviewDecision.Keep);

    /// <summary>«Sil» — səbəb MƏCBURİDİR (uzunluğu <see cref="Fine.DiscardInReview"/> yoxlayır).</summary>
    public static FineDecision Discard(Guid fineId, string reason) =>
        new(fineId, FineReviewDecision.Discard, reason);
}

public enum FineReviewDecision
{
    /// <summary>«Saxla» — nəşr olunur (UI defoltu).</summary>
    Keep = 0,
    /// <summary>«Sil» — <see cref="FineStatus.Reversed"/>, işçi onu HEÇ VAXT görmür.</summary>
    Discard = 1,
}

/// <summary>Nəşr niyə TƏXİRƏ salındı. Rədd DEYİL — sətir <see cref="FineStatus.PendingReview"/>
/// qalır və növbəti icmalda yenidən görünür.</summary>
public enum FinePublishHoldReason
{
    /// <summary>D2 — işçi deaktivdir: etiraz pəncərəsi açıla bilməz (giriş edə bilmir).</summary>
    InactiveEmployee = 0,
    /// <summary>T3 — foto sübutu hələ Drive-a yüklənməyib: SÜBUTSUZ pul kəsintisi olardı.</summary>
    UnsyncedEvidence = 1,
}

/// <summary>Tək-sətir təsdiqində saxlama qolu — çağıran ekran səbəbi istifadəçiyə göstərməlidir.</summary>
public sealed class FinePublishHeldException : Exception
{
    public FinePublishHeldException(FinePublishHoldReason reason, Guid fineId)
        : base(reason switch
        {
            FinePublishHoldReason.InactiveEmployee =>
                "İşçi deaktivdir — cərimə nəşr edilə bilməz, çünki etiraz pəncərəsi açıla bilməz. " +
                "Ya hesab bərpa edilməli, ya da cərimə əsaslandırılmış şəkildə silinməlidir.",
            _ =>
                "Sübut şəkli hələ Google Drive-a yüklənməyib — cərimə nəşr edilmədi. " +
                "Şəkil yüklənən kimi cərimə normal nəşr oluna bilər (yüklənmə dayanıbsa " +
                "Drive bağlantısını yoxlayın).",
        })
    {
        Reason = reason;
        FineId = fineId;
    }

    public FinePublishHoldReason Reason { get; }
    public Guid FineId { get; }
}

/// <summary>Kütləvi nəşrin nəticəsi — audit və UI təsdiq mesajı üçün.</summary>
/// <param name="AppealWindowHours">Partiyanın HAMISINA tətbiq olunan etiraz pəncərəsi (Y-29).</param>
/// <param name="HeldInactiveEmployee">Nəşr EDİLMƏYİB (D2) — <c>PENDING_REVIEW</c> qalır.</param>
/// <param name="HeldMissingEvidence">Nəşr EDİLMƏYİB (T3) — <c>PENDING_REVIEW</c> qalır.</param>
public sealed record FinePublishResult(
    Guid BatchId,
    string ReviewMonth,
    int AppealWindowHours,
    IReadOnlyList<Guid> Published,
    IReadOnlyList<Guid> Discarded,
    IReadOnlyList<Guid> HeldInactiveEmployee,
    IReadOnlyList<Guid> HeldMissingEvidence)
{
    public int Total => Published.Count + Discarded.Count;
    public bool HasHeldRows => HeldInactiveEmployee.Count > 0 || HeldMissingEvidence.Count > 0;
}

/// <summary>
/// T3 portu — sübut şəklinin Drive-a HƏQİQƏTƏN yüklənib-yüklənmədiyini oxuyur.
/// <para>
/// <b>Niyə <see cref="Fine"/> aqreqatına sahə ƏLAVƏ EDİLMİR:</b> cərimə yaradılan anda fayl
/// ID-si hələ yoxdur — «yüklənmə vəziyyəti» domen anlayışı DEYİL, infrastruktur detalıdır
/// (<c>fines.evidence_upload_status</c>). Aqreqata sahə əlavə etsəydik hər bərpa (mapper,
/// testlər, sahtələr) Drive vəziyyətini daşımalı olardı.
/// </para>
/// <para>
/// <b>Niyə DƏSTLƏ, tək-tək YOX:</b> aylıq icmalda 21 filialın yüzlərlə sətri olur; hər sətir
/// üçün ayrıca sorğu «[Bütün Filiallara Göndər]» düyməsini N+1 gediş-gəlişə çevirərdi.
/// </para>
/// <para>
/// <b>Implementasiya qeydi (data-sync):</b> mənbə sütun <c>evidence_upload_status</c>-dur,
/// <c>photo_evidence_url</c> DEYİL — sonuncu MANUAL_CAMERA axınında LOKAL növbə açarını
/// saxlayır (<see cref="IEvidenceUploadQueue"/>), yəni «dolu» olması şəklin Drive-da
/// olduğunu SÜBUT ETMİR. T3 qüsurunun kök səbəbi məhz bu iki sahənin qarışdırılmasıdır.
/// </para>
/// </summary>
public interface IFineEvidenceSyncReader
{
    /// <summary>Verilən id-lərdən şəkli HƏLƏ yüklənməmiş olanları qaytarır.
    /// Tapılmayan id nəticəyə DÜŞMÜR (başqa tenant-a aid ola bilər — RLS + açıq tenant şərti).</summary>
    Task<IReadOnlySet<Guid>> UnsyncedEvidenceIdsAsync(
        TenantScope scope, IReadOnlyList<Guid> fineIds, CancellationToken ct = default);
}

/// <summary>D2 portu — nəşr anında işçinin aktivliyi.
/// <para>Tapılmayan işçi üçün <c>false</c> qaytarılmalıdır: silinmiş/köçürülmüş sətir üçün də
/// nəşr etməmək təhlükəsiz tərəfdir.</para></summary>
public interface IFineReviewEmployeeStatusReader
{
    Task<bool> IsActiveAsync(TenantScope scope, Guid employeeId, CancellationToken ct = default);
}
