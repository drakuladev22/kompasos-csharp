using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Application.Announcements;

/// <summary>
/// SPEC Faza 8 — Elan (broadcast) axını (Python <c>announcements.py</c> kompakt köçürməsi).
/// <para>
/// <b>Bir-tərəfli:</b> reply/thread yoxdur. Fiziki DELETE yoxdur — geri çəkmə soft delete.
/// </para>
/// </summary>
public sealed class AnnouncementUseCase
{
    private readonly IAnnouncementRepository _repo;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly IBirthdayDirectory? _birthdays;

    /// <param name="birthdays">
    /// Yaxınlaşan ad günləri portu. <b>Opsionaldır və bu QƏSDƏNDİR:</b> elan yayımı ad
    /// günlərindən ASILI DEYİL — port qeydiyyatdan keçməsə də elanlar işləməlidir.
    /// <c>null</c> olduqda <see cref="ListUpcomingBirthdaysAsync"/> AÇIQ istisna atır
    /// (boş siyahı qaytarmır: «bu həftə ad günü yoxdur» yalanı ilə «port yoxdur» halı
    /// eyni görünərdi).
    /// </param>
    public AnnouncementUseCase(
        IAnnouncementRepository repo, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        IBirthdayDirectory? birthdays = null)
    {
        _repo = repo;
        _clock = clock;
        _events = events;
        _audit = audit;
        _birthdays = birthdays;
    }

    /// <summary>
    /// «Yaxınlaşan günlər» bölməsinin irəli baxış həddi (gün).
    ///
    /// <para>
    /// <b>Niyə <c>system_limits</c> açarı DEYİL:</b> <see cref="SystemLimitKey"/>-də ad günü
    /// üçün açar YOXDUR və yenisini əlavə etmək DB seed-i tələb edərdi (<c>system_limits</c>
    /// sətirləri quraşdırıcı ilə gəlir) — yəni miqrasiyasız quraşdırmada dəyər oxunmazdı və
    /// bölmə boş qalardı. Uydurma açar əlavə etmək əvəzinə hədd burada, TƏK yerdə sabitdir.
    /// </para>
    /// <para>
    /// <b>Niyə məhz 14:</b> elanların öz görünmə pəncərəsinin defoltu ilə eynidir
    /// (<c>ANNOUNCEMENT_VISIBILITY_DAYS = 14</c>) — hər iki bölmə eyni kartda yan-yana
    /// göstərilir və fərqli üfüqlər «niyə bu var, o yoxdur» sualını yaradardı.
    /// </para>
    /// </summary>
    public const int UpcomingBirthdayLookaheadDays = 14;

    /// <summary>
    /// Elan yayır.
    /// <para>
    /// <b>Batch D — Wave 13 D9 StoreScope integration:</b> hədəf mağazalar (<paramref name="targetStoreIds"/>)
    /// verilibsə, aktorun scope-u HAMISINI əhatə etməlidir — Store Manager öz mağazasından
    /// kənar mağazaya elan yaya bilməz. Boş/null siyahı (tenant-səviyyəli broadcast) üçün
    /// <see cref="StoreScopeCategory.AllStores"/> tələb olunur — Store Manager öz mağazasına
    /// yönəldilmiş elanı bilərəkdən <c>targetStoreIds=[myStore]</c> ilə göndərməlidir.
    /// </para>
    /// </summary>
    /// <param name="startsOn">Bayram aralığının başlanğıcı (DAXİLDİR) — <c>null</c> = tarixsiz elan.</param>
    /// <param name="endsOn">Bayram aralığının bitməsi (DAXİLDİR) — <c>null</c> = son tarixsiz.</param>
    public async Task<AnnouncementResult> BroadcastAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid createdBy, string titleAz, string message,
        AnnouncementScope scope, IReadOnlyCollection<Guid>? targetStoreIds = null,
        CancellationToken ct = default,
        DateOnly? startsOn = null, DateOnly? endsOn = null)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        if (targetStoreIds is null || targetStoreIds.Count == 0)
        {
            // Tenant-səviyyəli broadcast — hər mağaza görəcək, ona görə AllStores mütləq.
            actorStoreScope.AssertAllStores("announcement.broadcast");
        }
        else
        {
            foreach (var sid in targetStoreIds)
                actorStoreScope.Assert(sid, "announcement.broadcast");
        }
        return await BroadcastInternalAsync(tenantId, createdBy, titleAz, message, scope, targetStoreIds, startsOn, endsOn, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — elan hədəf mağaza scope check tələb edir.")]
    public Task<AnnouncementResult> BroadcastAsync(
        Guid tenantId, Guid createdBy, string titleAz, string message,
        AnnouncementScope scope, IReadOnlyCollection<Guid>? targetStoreIds = null,
        CancellationToken ct = default) =>
        BroadcastInternalAsync(tenantId, createdBy, titleAz, message, scope, targetStoreIds, null, null, ct);

    private async Task<AnnouncementResult> BroadcastInternalAsync(
        Guid tenantId, Guid createdBy, string titleAz, string message,
        AnnouncementScope scope, IReadOnlyCollection<Guid>? targetStoreIds,
        DateOnly? startsOn, DateOnly? endsOn,
        CancellationToken ct)
    {
        // Tarix VERİLİBSƏ, amma sütunlar yoxdursa — SÜKUTLA tarixsiz yazmırıq.
        // Müəllif «20–22 avqust bayramdır» yazıb «göndərildi» cavabı alsaydı, elan əslində
        // tarixsiz saxlanardı və bayram bitəndən sonra da görünərdi. Səbəb açıq deyilir.
        if ((startsOn is not null || endsOn is not null)
            && !await _repo.SupportsDateRangeAsync(ct).ConfigureAwait(false))
            return new AnnouncementResult(AnnouncementOutcome.DateRangeNotSupported, null);

        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnouncementResult(AnnouncementOutcome.UntrustedClock, null);

        Announcement announcement;
        try
        {
            announcement = new Announcement(
                announcementId: Guid.NewGuid(), tenantId: tenantId,
                createdBy: createdBy,
                titleAz: titleAz, message: message, scope: scope,
                targetStoreIds: targetStoreIds ?? Array.Empty<Guid>(),
                createdAt: now, updatedAt: now,
                startsOn: startsOn, endsOn: endsOn);
        }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("announcement.broadcast.invalid", createdBy, auditScope, ct).ConfigureAwait(false);
            return new AnnouncementResult(AnnouncementOutcome.InvalidInput, null);
        }

        await _repo.SaveAsync(announcement, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(announcement.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("announcement.broadcast.sent", createdBy, auditScope, ct).ConfigureAwait(false);
        return new AnnouncementResult(AnnouncementOutcome.Ok, announcement);
    }

    /// <summary>Admin elanı geri çəkir — sətir SİLİNMİR.
    /// <para>Wave 13 D9: elanın hədəf mağazaları scope-da olmalıdır — cross-store withdraw qadağan.</para>
    /// </summary>
    public async Task<AnnouncementResult> WithdrawAsync(
        StoreScope actorStoreScope,
        Guid tenantId, Guid announcementId, Guid deactivatedBy, CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));
        var loaded = await _repo.GetByIdAsync(tenantId, announcementId, ct).ConfigureAwait(false);
        if (loaded is null) return new AnnouncementResult(AnnouncementOutcome.NotFound, null);
        if (loaded.TargetStoreIds.Count == 0)
            actorStoreScope.AssertAllStores("announcement.withdraw");
        else
            foreach (var sid in loaded.TargetStoreIds)
                actorStoreScope.Assert(sid, "announcement.withdraw");
        return await WithdrawInternalAsync(tenantId, announcementId, deactivatedBy, ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 13 D9: StoreScope overload istifadə et — elan geri-çəkmə scope check tələb edir.")]
    public Task<AnnouncementResult> WithdrawAsync(
        Guid tenantId, Guid announcementId, Guid deactivatedBy, CancellationToken ct = default) =>
        WithdrawInternalAsync(tenantId, announcementId, deactivatedBy, ct);

    private async Task<AnnouncementResult> WithdrawInternalAsync(
        Guid tenantId, Guid announcementId, Guid deactivatedBy, CancellationToken ct)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new AnnouncementResult(AnnouncementOutcome.UntrustedClock, null);

        var announcement = await _repo.GetByIdAsync(tenantId, announcementId, ct).ConfigureAwait(false);
        if (announcement is null)
            return new AnnouncementResult(AnnouncementOutcome.NotFound, null);

        try { announcement.Withdraw(deactivatedBy, now); }
        catch (InvalidOperationException)
        {
            return new AnnouncementResult(AnnouncementOutcome.InvalidState, announcement);
        }

        await _repo.SaveAsync(announcement, ct).ConfigureAwait(false);
        await _audit.WriteAsync("announcement.withdraw.done", deactivatedBy, auditScope, ct).ConfigureAwait(false);
        return new AnnouncementResult(AnnouncementOutcome.Ok, announcement);
    }

    /// <summary>İşçinin görəcəyi aktiv elanların siyahısı — store-scoping və visibility pəncərəsi tətbiq olunmuş.</summary>
    public async Task<IReadOnlyList<Announcement>> ListVisibleAsync(
        Guid tenantId, Guid? storeId, int visibilityDays,
        CancellationToken ct = default)
    {
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var candidates = await _repo.ListActiveAsync(tenantId, storeId, now, visibilityDays, ct)
            .ConfigureAwait(false);

        // Domen qatında store-scope + visibility yenidən tətbiq — defense-in-depth.
        // Tarix aralığı da BURADA təkrar süzülür: sütunlar yoxdursa hər iki uc `null` gəlir
        // və şərt həmişə keçir, yəni miqrasiyasız qurulumda davranış dəyişmir.
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var visible = new List<Announcement>(candidates.Count);
        foreach (var a in candidates)
        {
            if (!a.IsActive) continue;
            if (!a.VisibleToStore(storeId)) continue;
            if (!a.IsWithinVisibilityWindow(now, visibilityDays)) continue;
            if (!a.IsWithinDateRange(today)) continue;
            visible.Add(a);
        }
        return visible;
    }

    /// <summary>İdarəetmə ekranının siyahısı — geri çəkilmişlər DƏ daxil (audit izi).</summary>
    public Task<IReadOnlyList<Announcement>> ListForManagementAsync(
        Guid tenantId, int limit = 100, CancellationToken ct = default) =>
        _repo.ListForManagementAsync(tenantId, limit, ct);

    /// <summary>Tarix aralığı sütunları bazada varmı — ekran sahələri buna görə açılır/bağlanır.</summary>
    public Task<bool> SupportsDateRangeAsync(CancellationToken ct = default) =>
        _repo.SupportsDateRangeAsync(ct);

    /// <summary>
    /// Yaxınlaşan ad günləri — bu gün daxil, <see cref="UpcomingBirthdayLookaheadDays"/> gün irəli.
    /// <para>
    /// <b>İcazə süzgəci YOXDUR və bu qəsdəndir:</b> ad günü bütün işçilərin ana ekranında
    /// görünür (istifadəçi tələbi). Həssas olan doğum İLİDİR — o, portdan onsuz da gəlmir
    /// (<see cref="EmployeeBirthday"/>).
    /// </para>
    /// <para>
    /// <b>İl sərhədi:</b> port yalnız KOBUD ay-gün pəncərəsi ilə süzür; dəqiq gün fərqi və
    /// sıralama <see cref="BirthdayCalendar"/>-dadır — 28 dekabrda 3 yanvar ad günü məhz
    /// burada düzgün «6 gün» kimi hesablanır. Pəncərə kənarına düşən sətir (29 fevral
    /// sürüşməsi) son <c>DaysUntil</c> yoxlaması ilə atılır.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<UpcomingBirthday>> ListUpcomingBirthdaysAsync(
        TenantScope tenantScope, CancellationToken ct = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        if (_birthdays is null)
            throw new InvalidOperationException(
                "Ad günü mənbəyi (IBirthdayDirectory) tətbiqdə qeydiyyatdan keçməyib.");

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var window = BirthdayCalendar.WindowFor(today, UpcomingBirthdayLookaheadDays);

        var rows = await _birthdays.ListInWindowAsync(tenantScope, window, ct).ConfigureAwait(false);

        var result = new List<UpcomingBirthday>(rows.Count);
        foreach (var r in rows)
        {
            int daysUntil;
            DateOnly occurrence;
            try
            {
                occurrence = BirthdayCalendar.NextOccurrence(today, r.Month, r.Day);
                daysUntil = occurrence.DayNumber - today.DayNumber;
            }
            catch (ArgumentOutOfRangeException)
            {
                // Pozulmuş ay/gün (sxema xarici mənbədən doldurulub) — sətir ATILIR,
                // bütün bölmə çökmür. Uydurma tarix də QOYULMUR.
                continue;
            }
            if (daysUntil > UpcomingBirthdayLookaheadDays) continue;
            result.Add(new UpcomingBirthday(r.EmployeeId, r.FullName, occurrence, daysUntil));
        }

        result.Sort((a, b) => a.DaysUntil != b.DaysUntil
            ? a.DaysUntil.CompareTo(b.DaysUntil)
            : string.Compare(a.FullName, b.FullName, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }
}

/// <summary>
/// Ana ekranın «Yaxınlaşan günlər» sətri. <see cref="Occurrence"/> bu ilki (və ya gələn ilki)
/// QEYD günüdür — doğum ili DEYİL və yaş hesablanmır.
/// </summary>
public sealed record UpcomingBirthday(
    Guid EmployeeId, string FullName, DateOnly Occurrence, int DaysUntil);

public enum AnnouncementOutcome
{
    Ok = 0,
    UntrustedClock = 1,
    NotFound = 2,
    InvalidInput = 3,
    InvalidState = 4,
    /// <summary>Tarix aralığı verilib, lakin <c>002</c> miqrasiyası icra edilməyib —
    /// elan SÜKUTLA tarixsiz yazılmır, səbəb istifadəçiyə deyilir.</summary>
    DateRangeNotSupported = 5,
}

public sealed record AnnouncementResult(AnnouncementOutcome Outcome, Announcement? Announcement);
