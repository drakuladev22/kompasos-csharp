using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.OpenShifts;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Application.Shifts;   // ShiftPlanningUseCase
using KompasOS.Core.Domain.Shifts;        // ShiftSource

namespace KompasOS.Core.Application.OpenShifts;

/// <summary>
/// SPEC Faza 6 — Açıq növbə bazarı (Python <c>open_shift_market.py</c> kompakt köçürməsi).
/// <para>
/// <b>«İlk basan qazanır» yarışı repo qatındadır:</b> <see cref="IOpenShiftRepository.TryClaimAsync"/>
/// şərti UPDATE + rowcount ilə həll edir. UseCase yalnız artıq qazanılmış nəticəni obyektə yazır.
/// Aqreqat qatı (<see cref="OpenShiftPosting.Claim"/>) yerli yoxlamadan keçir — DEFENSE-IN-DEPTH.
/// </para>
/// </summary>
public sealed class OpenShiftMarketUseCase
{
    private readonly IOpenShiftRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    /// <summary>
    /// MƏCBURİ: geri buraxma yolunda sahiblik yoxlaması yetmir — <c>can_manage_shifts</c>
    /// daşıyan admin başqasının növbəsini qaytara BİLƏR, adi işçi isə YOX. Opsional
    /// olsaydı, qoşulmayan qurulma yenidən «hər kəs hər şeyi buraxa bilər» olardı.
    /// </summary>
    private readonly IPermissionService _permissions;

    /// <summary>
    /// Shift Matrix — tutulmuş növbə HƏMİN GÜN üçün təyinat sətri yaratmalıdır.
    /// <para>
    /// <b>Niyə opsionaldır:</b> <see cref="ShiftSwapUseCase"/>-dəki eyni naxış — port
    /// qoşulmayanda axın dayanmır, lakin hal SÜKUTLA keçmir
    /// (<c>openshift.claim.matrix_skipped</c> audit sətri yazılır).
    /// </para>
    /// </summary>
    private readonly ShiftPlanningUseCase? _planning;

    public OpenShiftMarketUseCase(
        IOpenShiftRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        IPermissionService permissions,
        ShiftPlanningUseCase? planning = null)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _planning = planning;
    }

    // ─────────────────────────── POST ─────────────────────────── //

    /// <summary>Admin yeni açıq növbə elanı yaradır. Eyni slot üçün ikinci açıq elan bloklanır.
    /// <para>Wave 13 D9: slot.StoreId aktorun scope-unda olmalıdır — Store Manager öz mağazasından
    /// kənar mağazaya açıq növbə elanı yaya bilməz.</para>
    /// </summary>
    public async Task<OpenShiftResult> PostAsync(
        StoreScope actorStoreScope,
        Guid tenantId, OpenShiftSlot slot, Guid postedBy, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        actorStoreScope.Assert(slot.StoreId, "openshift.post");
        return await PostInternalAsync(tenantId, slot, postedBy, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — open shift slot mağaza scope check tələb edir.")]
    public Task<OpenShiftResult> PostAsync(
        Guid tenantId, OpenShiftSlot slot, Guid postedBy, CancellationToken ct = default) =>
        PostInternalAsync(tenantId, slot, postedBy, ct);

    private async Task<OpenShiftResult> PostInternalAsync(
        Guid tenantId, OpenShiftSlot slot, Guid postedBy, CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OpenShiftResult(OpenShiftOutcome.UntrustedClock, null);

        // uq_open_shift_one_open_per_slot güzgüsü.
        var duplicate = await _repo.FindOpenBySlotAsync(tenantId, slot, ct).ConfigureAwait(false);
        if (duplicate is not null)
        {
            await _audit.WriteAsync("openshift.post.duplicate_slot", postedBy, auditScope, ct).ConfigureAwait(false);
            return new OpenShiftResult(OpenShiftOutcome.DuplicateSlot, duplicate);
        }

        var posting = new OpenShiftPosting(
            postingId: Guid.NewGuid(), tenantId: tenantId, slot: slot,
            postedBy: postedBy, createdAt: now);

        await _repo.SaveAsync(posting, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(posting.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("openshift.post.created", postedBy, auditScope, ct).ConfigureAwait(false);
        return new OpenShiftResult(OpenShiftOutcome.Ok, posting);
    }

    // ─────────────────────────── CLAIM (İLK BASAN QAZANIR) ─────────────────────────── //

    /// <summary>İşçi elanı tutur. Wave 13 D9: elanın StoreId-si scope-da olmalıdır.</summary>
    public async Task<OpenShiftResult> ClaimAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid postingId, Guid employeeId, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (loaded is null) return new OpenShiftResult(OpenShiftOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "openshift.claim");
        return await ClaimInternalAsync(tenantId, postingId, employeeId, loaded, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — open shift claim mağaza scope check tələb edir.")]
    public Task<OpenShiftResult> ClaimAsync(
        Guid tenantId, Guid postingId, Guid employeeId, CancellationToken ct = default) =>
        ClaimInternalAsync(tenantId, postingId, employeeId, null, ct);

    private async Task<OpenShiftResult> ClaimInternalAsync(
        Guid tenantId, Guid postingId, Guid employeeId,
        OpenShiftPosting? preloaded, CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OpenShiftResult(OpenShiftOutcome.UntrustedClock, null);

        // VƏZİFƏ AYRILIĞI — elanı açan onu ÖZÜ tuta bilməz.
        //
        // Qayda `OpenShiftPosting.Claim`-də var idi, lakin bu yol həmin metodu HEÇ VAXT
        // çağırmır (tutma şərti UPDATE ilə edilir), ona görə real istehsalda qayda işə
        // düşmürdü. Test isə yaşıl qalırdı, çünki sahtə repo aqreqatdan keçirdi — yəni
        // yaşıl test məhz sınıq istehsalı gizlədirdi. Yoxlama UPDATE-dən ƏVVƏLdir ki,
        // rədd «başqası qabaqladı» (RaceLost) ilə qarışmasın və istifadəçiyə YANLIŞ
        // izah verilməsin. SQL-də də ikinci qat var (bax repo).
        var target = preloaded ?? await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (target is null) return new OpenShiftResult(OpenShiftOutcome.NotFound, null);
        if (target.PostedBy is Guid poster && poster == employeeId)
        {
            await _audit.WriteAsync("openshift.claim.self_forbidden", employeeId, auditScope, ct).ConfigureAwait(false);
            return new OpenShiftResult(OpenShiftOutcome.SelfClaimForbidden, target);
        }

        // Şərti UPDATE — yarışın həqiqi qapağı.
        var won = await _repo.TryClaimAsync(tenantId, postingId, employeeId, now, ct).ConfigureAwait(false);
        if (!won)
        {
            await _audit.WriteAsync("openshift.claim.race_lost", employeeId, auditScope, ct).ConfigureAwait(false);
            var latest = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
            return new OpenShiftResult(OpenShiftOutcome.RaceLost, latest);
        }

        // Yarışı qazandıqdan sonra oxuyub aqreqat üzərində defense-in-depth check.
        var posting = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (posting is null)
            return new OpenShiftResult(OpenShiftOutcome.NotFound, null);

        // TUTMA = HƏMİN GÜNÜN PLANI. Bu sətir olmadan Shift Matrix-də həmin gün üçün
        // heç nə yoxdur: gecikmə hesablamasının istinad nöqtəsi (planlaşdırılmış başlanğıc)
        // itir, yəni işçi növbəni tutur, amma gecikməsi ölçülə bilmir və cərimə yazılmır.
        // `source` QƏSDƏN `ShiftSwap`-dır, `AdminMatrix` YOX — sətri admin yazmayıb
        // (Python `open_shift_market.py` ilə eyni qərar).
        if (_planning is not null)
        {
            await _planning.ApplyAssignmentAsync(
                auditScope, actorId: employeeId, employeeId: employeeId,
                shiftDate: posting.ShiftDate, isOffDay: false,
                workModeId: posting.WorkModeId,
                source: ShiftSource.ShiftSwap, ct).ConfigureAwait(false);
        }
        else
        {
            await _audit.WriteAsync("openshift.claim.matrix_skipped", employeeId, auditScope, ct).ConfigureAwait(false);
        }

        await _events.DispatchAllAsync(posting.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("openshift.claim.won", employeeId, auditScope, ct).ConfigureAwait(false);
        return new OpenShiftResult(OpenShiftOutcome.Ok, posting);
    }

    // ─────────────────────────── RELEASE (OP-4) ─────────────────────────── //

    /// <summary>Tutulmuş növbəni bazara qaytarır. Səbəb məcburidir.
    /// <para>Wave 13 D9: elanın StoreId-si scope-da olmalıdır.</para></summary>
    public async Task<OpenShiftResult> ReleaseAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid postingId, Guid releasedBy, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (loaded is null) return new OpenShiftResult(OpenShiftOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "openshift.release");
        return await ReleaseInternalAsync(tenantId, postingId, releasedBy, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — open shift release mağaza scope check tələb edir.")]
    public Task<OpenShiftResult> ReleaseAsync(
        Guid tenantId, Guid postingId, Guid releasedBy, string reason,
        CancellationToken ct = default) =>
        ReleaseInternalAsync(tenantId, postingId, releasedBy, reason, ct);

    private async Task<OpenShiftResult> ReleaseInternalAsync(
        Guid tenantId, Guid postingId, Guid releasedBy, string reason,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OpenShiftResult(OpenShiftOutcome.UntrustedClock, null);

        var posting = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (posting is null) return new OpenShiftResult(OpenShiftOutcome.NotFound, null);

        // SAHİBLİK + SƏLAHİYYƏT. Aqreqatın öz sənədi (OP-4) bu qaydanı VƏD EDİRDİ —
        // «tutan işçi ÖZÜ və ya can_manage_shifts sahibi» — lakin heç bir qatda
        // yoxlanmırdı: `releasedBy` heç yerdə `ClaimedBy` ilə tutuşdurulmurdu və sinifdə
        // icazə portu ümumiyyətlə yox idi. Ekranda («Burax» düyməsi) hər işçi hər açıq
        // növbə sətrini görür, yəni istənilən satıcı başqasının növbəsini bazara qaytara
        // bilirdi — həm növbə cədvəli, həm də həmin günün cəriməsi pozulurdu.
        if (posting.ClaimedBy != releasedBy &&
            !await _permissions.HasPermissionAsync(auditScope, releasedBy, Permission.CanManageShifts, ct)
                .ConfigureAwait(false))
        {
            await _audit.WriteAsync("openshift.release.denied", releasedBy, auditScope, ct).ConfigureAwait(false);
            return new OpenShiftResult(OpenShiftOutcome.PermissionDenied, posting);
        }

        try { posting.Release(releasedBy, now, reason); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("openshift.release.invalid_state", releasedBy, auditScope, ct).ConfigureAwait(false);
            return new OpenShiftResult(OpenShiftOutcome.InvalidState, posting);
        }

        await _repo.SaveAsync(posting, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(posting.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("openshift.release.done", releasedBy, auditScope, ct).ConfigureAwait(false);
        return new OpenShiftResult(OpenShiftOutcome.Ok, posting);
    }

    // ─────────────────────────── CANCEL (ADMIN) ─────────────────────────── //

    /// <summary>Admin elanı ləğv edir. Wave 13 D9: mağaza scope check.</summary>
    public async Task<OpenShiftResult> CancelAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid postingId, Guid cancelledBy, string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (loaded is null) return new OpenShiftResult(OpenShiftOutcome.NotFound, null);
        actorStoreScope.Assert(loaded.StoreId, "openshift.cancel");
        return await CancelInternalAsync(tenantId, postingId, cancelledBy, reason, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — open shift cancel mağaza scope check tələb edir.")]
    public Task<OpenShiftResult> CancelAsync(
        Guid tenantId, Guid postingId, Guid cancelledBy, string reason,
        CancellationToken ct = default) =>
        CancelInternalAsync(tenantId, postingId, cancelledBy, reason, ct);

    private async Task<OpenShiftResult> CancelInternalAsync(
        Guid tenantId, Guid postingId, Guid cancelledBy, string reason,
        CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new OpenShiftResult(OpenShiftOutcome.UntrustedClock, null);

        var posting = await _repo.GetByIdAsync(tenantId, postingId, ct).ConfigureAwait(false);
        if (posting is null) return new OpenShiftResult(OpenShiftOutcome.NotFound, null);

        try { posting.Cancel(cancelledBy, now, reason); }
        catch (InvalidOperationException)
        {
            return new OpenShiftResult(OpenShiftOutcome.InvalidState, posting);
        }

        await _repo.SaveAsync(posting, ct).ConfigureAwait(false);
        await _audit.WriteAsync("openshift.cancel.done", cancelledBy, auditScope, ct).ConfigureAwait(false);
        return new OpenShiftResult(OpenShiftOutcome.Ok, posting);
    }

    // ─────────────────────────── EXPIRE CYCLE (planlaşdırılmış) ─────────────────────────── //

    public async Task<int> RunExpiryCycleAsync(Guid tenantId, CancellationToken ct = default)
    {
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted) return 0;

        var expired = await _repo.ListExpiredOpenAsync(tenantId, now, ct).ConfigureAwait(false);
        var count = 0;
        foreach (var posting in expired)
        {
            if (!posting.Expire(now)) continue;
            await _repo.SaveAsync(posting, ct).ConfigureAwait(false);
            count++;
        }
        return count;
    }
}

public enum OpenShiftOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    DuplicateSlot = 3,
    RaceLost = 4,
    InvalidState = 5,

    /// <summary>
    /// Elanı AÇAN şəxs onu özü tutmağa cəhd etdi — vəzifə ayrılığı.
    /// <c>RaceLost</c>-dan AYRI kod olmalıdır: istifadəçiyə «başqası qabaqladı» demək
    /// yanlış izahdır və o, təkrar-təkrar cəhd edərdi.
    /// </summary>
    SelfClaimForbidden = 6,

    /// <summary>
    /// Geri buraxma: aktor nə növbəni tutan işçidir, nə də <c>can_manage_shifts</c> daşıyır.
    /// </summary>
    PermissionDenied = 7,
}

public sealed record OpenShiftResult(OpenShiftOutcome Outcome, OpenShiftPosting? Posting);
