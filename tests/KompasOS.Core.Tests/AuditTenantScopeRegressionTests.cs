using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Leaves;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
// Domain.Leaves.LeaveRequest ile UseCases.LeaveRequest DTO adi toqqusur.
using LeaveRequest = KompasOS.Core.Domain.Leaves.LeaveRequest;

namespace KompasOS.Core.Tests;

/// <summary>
/// Wave 7 — audit sətirlərinin tenant izolyasiyası.
/// <para>
/// <b>Tutduğu reqressiya:</b> tenant-səviyyəli əməliyyatlar audit-i
/// <see cref="TenantScope.Root"/> ilə yazırdı; <c>SupabaseAuditLog</c> Root scope üçün
/// <c>tenant_id = NULL</c> INSERT edir (bilərəkdən seçilmiş vendor/cross-tenant sentinel).
/// Nəticədə TƏK PC-də bir neçə müştəri şirkətinin lisenziyasını idarə edən istifadəçidə
/// A şirkətinin audit izi B şirkətininkindən AYRILMIRDI — tenant-səviyyəli audit hesabatı
/// praktikada boş qalırdı.
/// </para>
/// <para>
/// Bu testlər davranışı deyil, YALNIZ audit sətrinin tenant sahəsini kilidləyir: eyni
/// nəticə (outcome) qaytarılır, amma yazılan scope real tenant-dır.
/// </para>
/// </summary>
public class AuditTenantScopeRegressionTests
{
    private static readonly Guid TenantA = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = new("99999999-9999-9999-9999-999999999999");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Store = new("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    // ─────────────── Cərimə axını (STEP 1 → 3, real yol) ─────────────── //
    //
    // QEYD: bu testlər əvvəl `FineCalculationUseCase` (maaşın faizi) üzərində idi.
    // Həmin model SİLİNDİ — o, nə Python-da (`percent_of_salary` sıfır dəfə keçir),
    // nə də canlı sxemdə (`kompasos.fine_types` sabit `standard_amount` saxlayır,
    // maaş cədvəli ümumiyyətlə yoxdur) mövcud deyildi və production çağıranı yox idi.
    // Testlər REAL cərimə yaradan axına (`LeaveVerificationUseCase` STEP 3) köçürüldü —
    // audit tenant izolyasiyası eyni gücdə, amma yaşayan kod üzərində kilidlənir.

    [Fact]
    public async Task Icaze_Axini_Audit_Tenant_Scope_Ile_Yazilir()
    {
        var audit = new RecordingAudit();
        var clock = new FixedClock(T0);
        var uc = new LeaveVerificationUseCase(
            new EmptyLeaveRepo(), clock, new NoopDispatcher(), audit,
            MakeFineIssuance(clock, audit), new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
            TestPermissions.AllowAll(), TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());

        await uc.OpenLeaveAsync(TenantA, Emp, Store, employeeIsInStore: true);

        Assert.NotEmpty(audit.Entries);
        Assert.All(audit.Entries, e =>
        {
            Assert.False(e.Scope.IsRoot);            // tenant_id NULL DEYİL
            Assert.Equal(TenantA, e.Scope.TenantId);
        });
    }

    [Fact]
    public async Task Iki_Tenant_Audit_Izi_Ayrilir()
    {
        // ƏSAS SSENARİ: eyni PC-də A və B şirkəti idarə olunur — audit sətirləri
        // bir-birinə qarışmamalıdır (vendor multi-tenant iş rejimi).
        var audit = new RecordingAudit();

        LeaveVerificationUseCase Make()
        {
            var clock = new FixedClock(T0);
            return new LeaveVerificationUseCase(
                new EmptyLeaveRepo(), clock, new NoopDispatcher(), audit,
                MakeFineIssuance(clock, audit),
                new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
                TestPermissions.AllowAll(), TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());
        }

        await Make().OpenLeaveAsync(TenantA, Emp, Store, employeeIsInStore: true);
        var countAfterA = audit.Entries.Count;
        await Make().OpenLeaveAsync(TenantB, Emp, Store, employeeIsInStore: true);

        Assert.True(countAfterA > 0 && audit.Entries.Count > countAfterA);
        Assert.All(audit.Entries.Take(countAfterA), e => Assert.Equal(TenantA, e.Scope.TenantId));
        Assert.All(audit.Entries.Skip(countAfterA), e => Assert.Equal(TenantB, e.Scope.TenantId));
        Assert.All(audit.Entries, e => Assert.False(e.Scope.IsRoot));
    }

    [Fact]
    public void Bos_Tenant_Fail_Closed()
    {
        // SEC-008: Guid.Empty "kontekst təyin olunmayıb" deməkdir — audit-siz keçmir.
        Assert.Throws<ArgumentException>(() => TenantScope.Create(Guid.Empty));
    }

    // ─────────────── İcazə axını STEP 1/2/3 ─────────────── //

    [Fact]
    public async Task LeaveVerification_Step1_Butun_Audit_Setirleri_Tenant_Scope_Ile()
    {
        var audit = new RecordingAudit();
        var clock = new FixedClock(T0);
        var uc = new LeaveVerificationUseCase(
            new EmptyLeaveRepo(), clock, new NoopDispatcher(), audit,
            MakeFineIssuance(clock, audit), new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
            TestPermissions.AllowAll(), TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());

        var r = await uc.OpenLeaveAsync(TenantA, Emp, Store, employeeIsInStore: true);

        Assert.Equal(LeaveVerificationOutcome.Ok, r.Outcome);   // davranış dəyişmir
        Assert.NotEmpty(audit.Entries);
        Assert.All(audit.Entries, e =>
        {
            Assert.False(e.Scope.IsRoot);
            Assert.Equal(TenantA, e.Scope.TenantId);
        });
    }

    [Fact]
    public async Task LeaveVerification_Redd_Qolu_Da_Tenant_Scope_Ile_Yazilir()
    {
        // Rədd/xəta qolları da tenant hesabatında görünməlidir — əks halda "nə üçün
        // cərimə yazılmadı" sualının izi yalnız NULL tenant-lı sətirdə qalırdı.
        var audit = new RecordingAudit();
        var clock = new FixedClock(T0, TimeTrustLevel.Untrusted);
        var uc = new LeaveVerificationUseCase(
            new EmptyLeaveRepo(), clock, new NoopDispatcher(), audit,
            MakeFineIssuance(clock, audit), new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
            TestPermissions.AllowAll(), TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());

        var r = await uc.OpenLeaveAsync(TenantA, Emp, Store, employeeIsInStore: true);

        Assert.Equal(LeaveVerificationOutcome.UntrustedClock, r.Outcome);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal("leave.step1.untrusted_clock", entry.Action);
        Assert.Equal(TenantA, entry.Scope.TenantId);
    }

    [Fact]
    public async Task LeaveVerification_Step2_NotFound_Qolu_Tenant_Scope_Ile()
    {
        var audit = new RecordingAudit();
        var clock = new FixedClock(T0);
        var uc = new LeaveVerificationUseCase(
            new EmptyLeaveRepo(), clock, new NoopDispatcher(), audit,
            MakeFineIssuance(clock, audit), new KompasOS.Core.Domain.Policies.DefaultOnlySystemLimits(),
            TestPermissions.AllowAll(), TestLeaveQuotas.Unlimited, new StubLeaveTypeCatalog());

        var r = await uc.ClaimReturnAsync(TenantA, Emp);

        Assert.Equal(LeaveVerificationOutcome.NotFound, r.Outcome);
        Assert.All(audit.Entries, e => Assert.Equal(TenantA, e.Scope.TenantId));
    }

    // ─────────────── Köməkçi test ikiliyi ─────────────── //

    /// <summary>STEP 3-ün cərimə addımı bu testlərdə İŞƏ DÜŞMÜR (BR-002 defoltu 0.00 dərəcə),
    /// lakin asılılıq məcburidir — audit izini pozmasın deyə eyni <c>RecordingAudit</c> verilir.</summary>
    private static FineIssuanceUseCase MakeFineIssuance(IServerClock clock, IAuditLog audit) =>
        new(new StubFineRepo(), new NoopDispatcher(), clock, audit, TestPermissions.AllowAll());

    private sealed class StubFineRepo : IFineRepository
    {
        public Task<KompasOS.Core.Domain.Fines.Fine?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<KompasOS.Core.Domain.Fines.Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default)
            => Task.FromResult<KompasOS.Core.Domain.Fines.Fine?>(null);
        public Task<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<KompasOS.Core.Domain.Fines.Fine>>(Array.Empty<KompasOS.Core.Domain.Fines.Fine>());
        public Task SaveAsync(KompasOS.Core.Domain.Fines.Fine f, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed record AuditEntryRecord(string Action, Guid? SubjectId, TenantScope Scope);

    /// <summary>TenantScope overload-unu override edən qeyd-edici audit — köhnə (Root-a
    /// düşən) overload çağırılsa test bilərəkdən sınsın deyə NotSupported atır.</summary>
    private sealed class RecordingAudit : IAuditLog
    {
        public List<AuditEntryRecord> Entries { get; } = new();

        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) =>
            throw new NotSupportedException(
                "Wave 7: tenant-scope-suz audit overload-u istifadə olunmamalıdır.");

        public Task WriteAsync(string action, Guid? subjectId, TenantScope scope, CancellationToken ct = default)
        {
            Entries.Add(new AuditEntryRecord(action, subjectId, scope));
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public FixedClock(DateTimeOffset t, TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
        { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<KompasOS.Core.Domain.IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class EmptyLeaveRepo : ILeaveRequestRepository
    {
        public Task<LeaveRequest?> GetOpenForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<LeaveRequest?>(null);
        public Task<LeaveRequest?> GetOpenForEmployeeForUpdateAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<LeaveRequest?>(null);
        public Task<LeaveRequest?> GetByIdAsync(Guid tenantId, Guid leaveRequestId, CancellationToken ct = default) =>
            Task.FromResult<LeaveRequest?>(null);
        public Task<IReadOnlyList<LeaveRequest>> ListPendingVerificationAsync(
            Guid tenantId, IReadOnlyCollection<Guid> storeIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LeaveRequest>>(Array.Empty<LeaveRequest>());
        public Task SaveAsync(LeaveRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }

    // `StaticRule` / `StaticSalary` stub-ları silindi — onların implement etdiyi
    // `IFineRuleStore` / `IEmployeeSalaryStore` portları da silindi (ölü model:
    // Python-da `percent_of_salary` sıfır dəfə keçir, canlı sxemdə belə sütun yoxdur,
    // production çağıranı yox idi).
}
