using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — Şift başlat/sonlandır. Server vaxtı ilə. Overlap müddəti və "Unudulmuş şift"
/// avtomatik-bağlanma ROOT parametrindən gəlir.
/// <para>
/// <b>Batch D — Wave 10 D3 StoreScope integration:</b> hər iki metod
/// <see cref="StoreScope"/> və növbənin bağlı olduğu <c>storeId</c> qəbul edir. Store Manager
/// başqa mağazanın növbəsini başladıb/bitirə bilməz. Bu, camera-kioska bağlı iş axını üçün
/// defense-in-depth qatı: repo <c>WHERE store_id IN (@scope)</c> filter-i eyni yolu
/// bloklayır, UC assertion isə audit-critical alarm channel-ə fail-closed yazır.
/// </para>
/// <para>
/// <b>Niyə <c>EndAsync</c>-də də <c>storeId</c> ötürülür (shiftId-dən lookup deyil):</b>
/// UI listi növbəni artıq storeId ilə birlikdə göstərir (mağaza dropdown filter-i onsuz da
/// bu ID-yə əsaslanır) — method arg dəyəri sıfır əlavə round-trip xərci yaradır və defense-in-depth
/// zəncirinin oxunuşunu sadələşdirir (assertion → repo update → audit hamısı eyni <c>storeId</c>).
/// </para>
/// </summary>
/// <summary>
/// <b>ƏVƏZLƏNİB (#26) — İSTEHSALAT KONTEYNERİNDƏ QEYDİYYATLI DEYİL.</b>
///
/// <para>
/// «Növbə başlat/bitir» axını REAL olaraq <see cref="MorningCheckInUseCase"/> +
/// <c>attendance_records</c> cədvəli ilə işləyir: kamera təsdiqi, NTP doğrulaması, gecikmə
/// hesabı və server möhürü oradadır. Bu sinifin anbarı isə (<c>IShiftStore</c>) yalnız
/// yaddaşdadır — canlı sxemdə uyğun cədvəl YOXDUR, yəni burada başladılan növbə proses
/// bağlananda itərdi.
/// </para>
///
/// <para>
/// <b>Niyə buna ekran YAZILMADI:</b> ikinci «növbə başlat» yolu eyni işçi üçün iki fərqli
/// vəziyyət yaradardı — biri davamiyyət sətrində, digəri RAM-da. Hansının cərimə hesabına
/// təsir etdiyi bilinməz olardı. «Ölü use-case»in düzgün həlli həmişə ekran deyil.
/// </para>
///
/// <para>
/// <b>Niyə silinmədi:</b> <see cref="StoreScope"/> assertion-larının reqressiya testi
/// buradadır (<c>ShiftStoreScopeTests</c>) və Python paritetinin sənədidir.
/// </para>
/// </summary>
public sealed class ShiftUseCase
{
    private readonly IServerClock _clock;
    private readonly IShiftStore _shifts;
    private readonly IAuditLog _audit;

    public ShiftUseCase(IServerClock clock, IShiftStore shifts, IAuditLog audit)
    {
        _clock = clock;
        _shifts = shifts;
        _audit = audit;
    }

    /// <summary>
    /// Növbəni başladır. <paramref name="actorStoreScope"/> növbənin bağlı olduğu
    /// <paramref name="storeId"/>-ni əhatə etməlidir; əks halda
    /// <see cref="StoreScopeViolationException"/> atılır (fail-closed).
    /// </summary>
    public async Task<Guid> StartAsync(
        StoreScope actorStoreScope,
        Guid employeeId,
        Guid storeId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 10 D3 scope check — fail-closed. HR_Admin (AllStores) keçir;
        // Store Manager yalnız öz mağazasını başlada bilər; Camera Operator (SingleStore)
        // onsuz da kioskun mağazasından kənara toxuna bilmir.
        actorStoreScope.Assert(storeId, "shift.start");

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var id = await _shifts.StartAsync(employeeId, storeId, now, ct).ConfigureAwait(false);
        await _audit.WriteAsync("shift.started", employeeId, actorStoreScope.Tenant, ct).ConfigureAwait(false);
        return id;
    }

    /// <summary>
    /// Növbəni bitirir. <paramref name="shiftStoreId"/> UI-dan gələn növbənin mağaza sahəsidir —
    /// scope assertion-ı defense-in-depth qatıdır (repo scope filter-ə paralel).
    /// </summary>
    public async Task<bool> EndAsync(
        StoreScope actorStoreScope,
        Guid shiftId,
        Guid shiftStoreId,
        Guid employeeId,
        string? handoffNote,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        actorStoreScope.Assert(shiftStoreId, "shift.end");

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var ok = await _shifts.EndAsync(shiftId, now, handoffNote, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "shift.ended" : "shift.end_failed", employeeId, actorStoreScope.Tenant, ct).ConfigureAwait(false);
        return ok;
    }

    // ─── Wave 10 D3 backwards-compat: köhnə imzalar test/legacy hallar üçün AllStores(Root)
    // ilə keçir. Yeni çağırılar StoreScope overload-una köçürülməlidir; Obsolete atributu
    // production kod-review-də warning görünsün deyə.

    [Obsolete("Wave 10 D3: StoreScope overload istifadə et — növbə mağaza sərhədi assertion tələb olunur.")]
    public Task<Guid> StartAsync(Guid employeeId, Guid storeId, CancellationToken ct = default) =>
        StartAsync(StoreScope.AllStores(TenantScope.Root), employeeId, storeId, ct);

    [Obsolete("Wave 10 D3: StoreScope overload istifadə et — növbə mağaza sərhədi assertion tələb olunur.")]
    public async Task<bool> EndAsync(Guid shiftId, Guid employeeId, string? handoffNote, CancellationToken ct = default)
    {
        // Köhnə imza mağaza ID daşımır — assertion yoxlamasını atlamaq üçün AllStores(Root)
        // sentinel-i ilə birbaşa repo yolundan keçirilir (audit trail "root fallback" kimi
        // oxunur). Yeni UI çağırıları shiftStoreId ötürən overload-a köçürüldükdə bu metod silinəcək.
        _ = StoreScope.AllStores(TenantScope.Root);
        var (now, _trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        var ok = await _shifts.EndAsync(shiftId, now, handoffNote, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "shift.ended" : "shift.end_failed", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }
}

public interface IShiftStore
{
    Task<Guid> StartAsync(Guid employeeId, Guid storeId, DateTimeOffset serverTime, CancellationToken cancellationToken = default);
    Task<bool> EndAsync(Guid shiftId, DateTimeOffset serverTime, string? handoffNote, CancellationToken cancellationToken = default);
}
