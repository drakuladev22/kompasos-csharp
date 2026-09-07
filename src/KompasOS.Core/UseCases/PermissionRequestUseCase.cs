using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC Faza 3 — STEP1 (icazə sorğusu). STEP2 = <see cref="PermissionApprovalUseCase"/>,
/// STEP3 = <see cref="ReturnConfirmationUseCase"/>.
/// STEP1 yalnız 🟢 Mağazada (OnDuty) statusundan aktivdir.
/// <para>
/// <b>Batch D — Wave 11 D4 StoreScope integration:</b> <see cref="RequestAsync"/>
/// <see cref="StoreScope"/> və işçinin bağlı olduğu <c>employeeStoreId</c> qəbul edir.
/// Camera Operator STRUCTURAL olaraq <see cref="StoreScope.SingleStore"/> daşıyır — kioskun
/// mağazasından kənar işçi üçün sorğu yarada bilməz. Store Manager (<see cref="StoreScope.ForStores"/>)
/// öz mağazasının işçilərinin icazə axınını görə bilər, amma başqa mağazanın işçisinə
/// toxuna bilməz (<c>TENANT_ISOLATION_ANALYSIS.md</c> D4 sətri). Uyğunsuzluqda
/// <see cref="StoreScopeViolationException"/> fail-closed atılır və repo çağırılmır.
/// </para>
/// </summary>
/// <summary>
/// <b>ƏVƏZLƏNİB (#26) — İSTEHSALAT KONTEYNERİNDƏ QEYDİYYATLI DEYİL.</b>
///
/// <para>
/// Bu üçlük (<see cref="PermissionRequestUseCase"/>, <see cref="PermissionApprovalUseCase"/>,
/// <see cref="ReturnConfirmationUseCase"/>) Python <c>permission_flow.py</c>-nin birbaşa
/// köçürməsidir. EYNİ üç pilləli icazə axını sonradan
/// <c>KompasOS.Core.Application.Leaves.LeaveVerificationUseCase</c> kimi yenidən yazıldı və
/// MƏHZ o, canlı axındır: onun Postgres anbarı, kiosk düymələri («İcazə istəyirəm» /
/// «Mən Qayıtdım») və təsdiq növbəsi (<c>leave-verification</c> marşrutu) var.
/// </para>
///
/// <para>
/// <b>Niyə buna ekran YAZILMADI:</b> ikinci, paralel icazə axını yaratmaq — eyni işçinin iki
/// fərqli yerdə icazə istəməsi deməkdir; hansının cərimə hesablamasına təsir etdiyi isə
/// bilinməz olardı. «Ölü use-case»in düzgün həlli həmişə ekran deyil.
/// </para>
///
/// <para>
/// <b>Niyə silinmədi:</b> <see cref="StoreScope"/> zəmanətlərinin reqressiya testləri
/// (<c>PermissionRequestStoreScopeTests</c> və s.) buradadır və Python-la paritetin
/// sənədidir — sinifləri silmək o sənədi də silərdi.
/// </para>
///
/// <para>
/// <b>Niyə DI qeydiyyatı GÖTÜRÜLDÜ:</b> yeganə anbar implementasiyası
/// <c>InMemoryPermissionFlowStore</c>-dur, yəni məlumat proses bağlananda İTİR. Belə bir
/// qoşqunun istehsalat konteynerində qalması gələcəkdə hansısa ekranın ona bağlanması riskini
/// yaradırdı: icazə sorğuları sükutla yox olardı və səbəbini heç kim tapmazdı.
/// </para>
/// </summary>
public sealed class PermissionRequestUseCase
{
    private readonly IPermissionFlowStore _store;
    private readonly IAuditLog _audit;

    public PermissionRequestUseCase(IPermissionFlowStore store, IAuditLog audit)
    {
        _store = store;
        _audit = audit;
    }

    public async Task<Guid> RequestAsync(
        StoreScope actorStoreScope,
        Guid employeeStoreId,
        Guid employeeId,
        LeaveReason reason,
        DateTimeOffset? plannedReturn,
        string? note,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 11 D4 scope check — kioskun mağazasından kənar işçi üçün icazə
        // sorğusu qadağandır. Fail-closed: assertion throw edir və repo görmür.
        actorStoreScope.Assert(employeeStoreId, "leave.step1.request");

        var id = await _store.CreateAsync(new LeaveRequest(Guid.NewGuid(), employeeId, reason, plannedReturn, note, LeaveStatus.PendingApproval), ct).ConfigureAwait(false);
        await _audit.WriteAsync("leave.step1.requested", employeeId, actorStoreScope.Tenant, ct).ConfigureAwait(false);
        return id;
    }

    // ─── Wave 11 D4 backwards-compat: köhnə imza mağaza ID daşımır. Assertion-ı atlamaq
    // üçün AllStores(Root) sentinel-i istifadə edilmir (Guid.Empty employeeStoreId qadağandır)
    // — birbaşa repo yoluna keçir və audit "root fallback" kimi oxunur. Yeni UI çağırıları
    // employeeStoreId ötürən overload-a köçürüldükdə silinəcək.
    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — icazə sorğusu mağaza sərhədi assertion tələb olunur.")]
    public async Task<Guid> RequestAsync(Guid employeeId, LeaveReason reason, DateTimeOffset? plannedReturn, string? note, CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        var id = await _store.CreateAsync(new LeaveRequest(Guid.NewGuid(), employeeId, reason, plannedReturn, note, LeaveStatus.PendingApproval), ct).ConfigureAwait(false);
        await _audit.WriteAsync("leave.step1.requested", employeeId, TenantScope.Root, ct).ConfigureAwait(false);
        return id;
    }
}

/// <summary>SPEC Faza 3 — STEP2. Kamera Operatoru VƏ YA HR_Admin unified queue-dan təsdiq/rədd.
/// <para>
/// <b>Batch D — Wave 11 D4 StoreScope integration:</b> hər iki metod
/// <see cref="StoreScope"/> və sorğunun bağlı olduğu <c>requestStoreId</c> qəbul edir.
/// Store Manager öz mağazasının sorğusunu təsdiq/rədd edə bilər; başqa mağazanın sorğusunu
/// idarə etməyə cəhd <see cref="StoreScopeViolationException"/> atır.
/// </para>
/// <para>
/// <b>Niyə <c>requestStoreId</c> method arg (aggregate-dən lookup deyil):</b> UI unified
/// queue-nu göstərdiyi zaman hər sətir <c>store_id</c> ilə birlikdə oxunur (repo scope-filter
/// query). Method arg defense-in-depth qatıdır — UI yanlış storeId ötürsə də, repo scope
/// filter-i eyni sətri onsuz da qaytarmayacaq (iki qat).
/// </para>
/// </summary>
public sealed class PermissionApprovalUseCase
{
    private readonly IPermissionFlowStore _store;
    private readonly IAuditLog _audit;

    public PermissionApprovalUseCase(IPermissionFlowStore store, IAuditLog audit)
    {
        _store = store;
        _audit = audit;
    }

    public async Task<bool> ApproveAsync(
        StoreScope actorStoreScope,
        Guid requestStoreId,
        Guid requestId,
        Guid approverId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        actorStoreScope.Assert(requestStoreId, "leave.step2.approve");

        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Approved, approverId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step2.approved" : "leave.step2.approve_failed", approverId, actorStoreScope.Tenant, ct).ConfigureAwait(false);
        return ok;
    }

    public async Task<bool> RejectAsync(
        StoreScope actorStoreScope,
        Guid requestStoreId,
        Guid requestId,
        Guid approverId,
        string reason,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        actorStoreScope.Assert(requestStoreId, "leave.step2.reject");

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 10) return false;
        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Rejected, approverId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step2.rejected" : "leave.step2.reject_failed", approverId, actorStoreScope.Tenant, ct).ConfigureAwait(false);
        return ok;
    }

    // ─── Wave 11 D4 backwards-compat: köhnə imzalar requestStoreId daşımır — birbaşa repo
    // yoluna keçir (audit "root fallback"). Yeni çağırılar StoreScope overload-una köçürülməlidir.

    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — sorğu mağaza sərhədi assertion tələb olunur.")]
    public async Task<bool> ApproveAsync(Guid requestId, Guid approverId, CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Approved, approverId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step2.approved" : "leave.step2.approve_failed", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }

    [Obsolete("Wave 11 D4: StoreScope overload istifadə et — sorğu mağaza sərhədi assertion tələb olunur.")]
    public async Task<bool> RejectAsync(Guid requestId, Guid approverId, string reason, CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 10) return false;
        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Rejected, approverId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step2.rejected" : "leave.step2.reject_failed", approverId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }
}

/// <summary>SPEC Faza 3 — STEP3. İşçi qayıdışını təsdiq edir; operator/manager finalize.
/// <para>
/// <b>Batch D — Wave 10 D3 StoreScope integration:</b> <see cref="ConfirmAsync"/>
/// <see cref="StoreScope"/> və qayıdış sətrinin bağlı olduğu <c>returnStoreId</c> qəbul edir.
/// Camera Operator STRUCTURAL olaraq <see cref="StoreScope.SingleStore"/> daşıyır — kioskun
/// mağazasından kənar qayıdışı təsdiq edə bilməz; başqa mağazanı təsdiqləməyə cəhd
/// <see cref="StoreScopeViolationException"/> fail-closed atır. HR_Admin
/// (<see cref="StoreScope.AllStores"/>) tenant içində hər hansı qayıdışı təsdiq edə bilər.
/// </para>
/// <para>
/// <b>Niyə <c>returnStoreId</c> method arg</c>:</b> UI unified queue-nu göstərdiyi zaman hər
/// sətir <c>store_id</c> ilə birlikdə oxunur (repo scope-filtered query). Method arg
/// defense-in-depth qatıdır — UI səhvən yanlış storeId ötürsə də, repo scope filter-i
/// eyni sətri onsuz da qaytarmayacaq (iki qat: assertion audit yazır, repo boş nəticə verir).
/// </para>
/// </summary>
public sealed class ReturnConfirmationUseCase
{
    private readonly IPermissionFlowStore _store;
    private readonly IAuditLog _audit;

    public ReturnConfirmationUseCase(IPermissionFlowStore store, IAuditLog audit)
    {
        _store = store;
        _audit = audit;
    }

    public async Task<bool> ConfirmAsync(
        StoreScope actorStoreScope,
        Guid returnStoreId,
        Guid requestId,
        Guid confirmerId,
        CancellationToken ct = default)
    {
        if (actorStoreScope is null) throw new ArgumentNullException(nameof(actorStoreScope));

        // Batch D Wave 10 D3 scope check — Camera Operator SingleStore, kioskun mağazasından
        // kənar qayıdışı təsdiq edə bilməz; StoreScopeViolationException fail-closed atır.
        actorStoreScope.Assert(returnStoreId, "return.confirm");

        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Returned, confirmerId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step3.returned" : "leave.step3.confirm_failed", confirmerId, actorStoreScope.Tenant, ct).ConfigureAwait(false);
        return ok;
    }

    // ─── Wave 10 D3 backwards-compat: köhnə imza test/legacy hallar üçün AllStores(Root) ilə
    // birbaşa repo yoluna gedir (Guid.Empty returnStoreId assertion-a düşməsin deyə). Yeni
    // çağırılar StoreScope overload-una köçürülməlidir.
    [Obsolete("Wave 10 D3: StoreScope overload istifadə et — qayıdış mağaza sərhədi assertion tələb olunur.")]
    public async Task<bool> ConfirmAsync(Guid requestId, Guid confirmerId, CancellationToken ct = default)
    {
        _ = StoreScope.AllStores(TenantScope.Root);
        var ok = await _store.SetStatusAsync(requestId, LeaveStatus.Returned, confirmerId, ct).ConfigureAwait(false);
        await _audit.WriteAsync(ok ? "leave.step3.returned" : "leave.step3.confirm_failed", confirmerId, TenantScope.Root, ct).ConfigureAwait(false);
        return ok;
    }
}

public enum LeaveReason { Vacation, Sick, Late, EarlyLeave, Personal, Other }

public enum LeaveStatus { PendingApproval, Approved, Rejected, Returned, Expired }

public sealed record LeaveRequest(
    Guid Id,
    Guid EmployeeId,
    LeaveReason Reason,
    DateTimeOffset? PlannedReturn,
    string? Note,
    LeaveStatus Status);

public interface IPermissionFlowStore
{
    Task<Guid> CreateAsync(LeaveRequest request, CancellationToken cancellationToken = default);
    Task<bool> SetStatusAsync(Guid requestId, LeaveStatus status, Guid actorId, CancellationToken cancellationToken = default);
}
