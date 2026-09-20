#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Employees;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC v2 Faza 3.3 — <see cref="EmployeeTransferUseCase"/> invariantları:
/// açıq sorğu ikinci sorğunu bloklayır, DEADLOCK həlli — işçi öz sorğusunu geri çəkir.</summary>
public class EmployeeTransferUseCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Emp = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid From = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid To = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Hr = new("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Outsider = new("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Submit_Second_Blocked_When_Already_Open()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var first = await uc.SubmitAsync(Tenant, Emp, From, To, "başqa filiala keçmək");
        repo.OpenForEmployee = first.Request;   // ikincidə açıq göstər

        var second = await uc.SubmitAsync(Tenant, Emp, From, To, "yenidən keçmək istəyirəm");
        Assert.Equal(TransferOutcome.AlreadyOpen, second.Outcome);
    }

    [Fact]
    public async Task Submit_Same_Store_Blocked()
    {
        var uc = MakeUc(new Repo());
        var r = await uc.SubmitAsync(Tenant, Emp, From, From, "eyni filial");
        Assert.Equal(TransferOutcome.InvalidInput, r.Outcome);
    }

    [Fact]
    public async Task Approve_By_HR_Marks_Approved()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var s = await uc.SubmitAsync(Tenant, Emp, From, To, "başqa filiala keçmək");
        var r = await uc.ApproveAsync(Tenant, s.Request!.Id, Hr);
        Assert.Equal(TransferOutcome.Ok, r.Outcome);
        Assert.Equal(TransferStatus.Approved, r.Request!.Status);
        Assert.False(r.Request.IsWithdrawn);
    }

    [Fact]
    public async Task Withdraw_By_Requester_Marks_Rejected_But_IsWithdrawn()
    {
        // DEADLOCK həlli: sorğu REJECTED-ə keçir, amma DecidedBy = sorğuçu → IsWithdrawn=true.
        var repo = new Repo();
        var uc = MakeUc(repo);
        var s = await uc.SubmitAsync(Tenant, Emp, From, To, "başqa filiala keçmək");
        var r = await uc.WithdrawAsync(Tenant, s.Request!.Id, Emp, "vaz keçdim ondan uzun");
        Assert.Equal(TransferOutcome.Ok, r.Outcome);
        Assert.Equal(TransferStatus.Rejected, r.Request!.Status);
        Assert.True(r.Request.IsWithdrawn);
    }

    [Fact]
    public async Task Withdraw_By_Other_Blocked()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var s = await uc.SubmitAsync(Tenant, Emp, From, To, "başqa filiala keçmək");
        var r = await uc.WithdrawAsync(Tenant, s.Request!.Id, Outsider);
        Assert.Equal(TransferOutcome.Unauthorized, r.Outcome);
    }

    [Fact]
    public async Task Withdraw_After_Decision_Blocked()
    {
        var repo = new Repo();
        var uc = MakeUc(repo);
        var s = await uc.SubmitAsync(Tenant, Emp, From, To, "başqa filiala keçmək");
        await uc.ApproveAsync(Tenant, s.Request!.Id, Hr);
        var r = await uc.WithdrawAsync(Tenant, s.Request.Id, Emp);
        Assert.Equal(TransferOutcome.InvalidState, r.Outcome);
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private static EmployeeTransferUseCase MakeUc(Repo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified) =>
        MakeUc(repo, out _, trust);

    /// <summary>
    /// <paramref name="employees"/> də qaytarılır ki, test təsdiqdən SONRA işçinin
    /// filialını OXUYA bilsin — «təsdiqləndi» sözü kifayət deyil, köçürmənin özü yoxlanmalıdır.
    /// </summary>
    private static EmployeeTransferUseCase MakeUc(
        Repo repo, out TransferStubEmployees employees,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified)
    {
        employees = new TransferStubEmployees();
        employees.Add(Tenant, Emp, From);
        return new EmployeeTransferUseCase(repo,
            new StaticClock(T0, trust), new NoopDispatcher(), new NoopAudit(),
            AlwaysAllowPermissions.Instance, employees);
    }

    /// <summary>
    /// TƏSDİQ İŞÇİNİ HƏQİQƏTƏN KÖÇÜRÜR.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>ApproveInternalAsync</c> statusu <c>Approved</c> edir,
    /// <c>TransferDecidedEvent</c> yayır və bitirirdi. Həmin hadisəni dinləyən handler
    /// layihədə YOXDUR, yəni işçinin <c>store_id</c>-si heç vaxt dəyişmirdi: HR «Təsdiqlə»
    /// basır, ekran «Təsdiqləndi» yazır, işçi köhnə filialda qalırdı. Yuxarıdakı
    /// <c>Approve_By_HR_Marks_Approved</c> testi bunu TUTMURDU, çünki yalnız statusa baxırdı —
    /// köçürmənin ƏSL nəticəsinə yox.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Approve_İşçinin_filialını_HƏQİQƏTƏN_dəyişir()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, out var employees);

        Assert.Equal(From, employees.Find(Emp)!.StoreId);

        var s = await uc.SubmitAsync(Tenant, Emp, From, To, "başqa filiala keçmək");
        var r = await uc.ApproveAsync(Tenant, s.Request!.Id, Hr);

        Assert.Equal(TransferOutcome.Ok, r.Outcome);
        Assert.Equal(To, employees.Find(Emp)!.StoreId);
        Assert.True(employees.SaveCount > 0, "İşçi anbara heç yazılmadı — köçürmə baş vermədi.");
    }

    /// <summary>Rədd edilən sorğu işçini YERİNDƏN TƏRPƏTMİR.</summary>
    [Fact]
    public async Task Reject_filialı_dəyişmir()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, out var employees);

        var s = await uc.SubmitAsync(Tenant, Emp, From, To, "başqa filiala keçmək");
        await uc.RejectAsync(Tenant, s.Request!.Id, Hr, "uyğun görülmədi bu dəfə");

        Assert.Equal(From, employees.Find(Emp)!.StoreId);
        Assert.Equal(0, employees.SaveCount);
    }

    /// <summary>
    /// Qüvvəyə minmə tarixi gələcəkdirsə təsdiq AÇILMIR.
    /// <para>
    /// Alternativ iki davranışın ikisi də pisdir: ya işçi vaxtından əvvəl köçürülər, ya da
    /// «təsdiqləndi» yazılıb köçürmə heç vaxt baş verməz (layihədə gecikmiş köçürməni icra
    /// edəcək planlayıcı yoxdur). Sorğu gözləmədə qalır və səbəb açıq deyilir.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Gələcək_tarixli_köçürmə_vaxtından_əvvəl_təsdiqlənmir()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, out var employees);

        var future = DateOnly.FromDateTime(T0.UtcDateTime).AddDays(10);
        var s = await uc.SubmitAsync(Tenant, Emp, From, To, "başqa filiala keçmək", future);
        var r = await uc.ApproveAsync(Tenant, s.Request!.Id, Hr);

        Assert.Equal(TransferOutcome.NotYetEffective, r.Outcome);
        Assert.Equal(TransferStatus.PendingApproval, r.Request!.Status);
        Assert.Equal(From, employees.Find(Emp)!.StoreId);
    }

    /// <summary>Qüvvəyə minmə GÜNÜNÜN özü artıq qanuni təsdiq günüdür (sərhəd `&gt;`, `&gt;=` deyil).</summary>
    [Fact]
    public async Task Qüvvəyə_minmə_günü_təsdiq_açıqdır()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, out var employees);

        var today = DateOnly.FromDateTime(T0.UtcDateTime);
        var s = await uc.SubmitAsync(Tenant, Emp, From, To, "başqa filiala keçmək", today);
        var r = await uc.ApproveAsync(Tenant, s.Request!.Id, Hr);

        Assert.Equal(TransferOutcome.Ok, r.Outcome);
        Assert.Equal(To, employees.Find(Emp)!.StoreId);
    }

    private sealed class Repo : IEmployeeTransferRepository
    {
        public ConcurrentDictionary<Guid, EmployeeTransferRequest> All { get; } = new();
        public EmployeeTransferRequest? OpenForEmployee { get; set; }

        public Task<EmployeeTransferRequest?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var r) ? r : null);
        public Task<EmployeeTransferRequest?> FindOpenForEmployeeAsync(Guid t, Guid e, CancellationToken ct = default) =>
            Task.FromResult(OpenForEmployee);
        public Task SaveAsync(EmployeeTransferRequest r, CancellationToken ct = default) { All[r.Id] = r; return Task.CompletedTask; }
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public StaticClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, _trust));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
