#pragma warning disable CS0618
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Tasks;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using TaskEntity = KompasOS.Core.Domain.Tasks.TaskItem;
using TaskStatus = KompasOS.Core.Domain.Tasks.TaskStatus;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// «Filiala iş tapşırma» — səlahiyyət qapısı, mağaza sərhədi və filial menecerinin təyini.
///
/// <para>
/// <b>Nəyi kilidləyir:</b>
/// <list type="number">
///   <item><c>can_assign_tasks</c> və <c>can_approve_task_evidence</c> DOMEN qatında tələb
///     olunur — Python-da vardı, C# köçürməsində itmişdi.</item>
///   <item>İki bayraq AYRIDIR: yaratma səlahiyyəti təsdiq səlahiyyəti vermir.</item>
///   <item>Bayraq TƏLƏB OLUNMAYAN yollar (öz-düzəliş, sübut göndərmə, planlayıcı eskalasiyası)
///     qapının həddindən artıq geniş tutulmadığını təsdiqləyir.</item>
///   <item>Mağaza-kəsimli aktor üçün <c>storeId</c> məcburidir — <c>null</c> qaçış yolu bağlıdır.</item>
///   <item>Filialın məsulu <c>role = STORE_MANAGER</c>-dən tapılır; tapılmasa təxmini adam
///     SEÇİLMİR və heç bir sətir yazılmır.</item>
/// </list>
/// </para>
/// </summary>
public class TaskAssignmentPermissionTests
{
    private static readonly Guid Tenant = new("aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa");
    private static readonly Guid OtherTenant = new("bbbbbbbb-1111-4111-8111-bbbbbbbbbbbb");
    private static readonly Guid MyStore = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid OtherStore = new("22222222-1111-4111-8111-222222222222");
    private static readonly Guid Manager = new("33333333-1111-4111-8111-333333333333");
    private static readonly Guid SecondManager = new("34343434-1111-4111-8111-343434343434");
    private static readonly Guid Seller = new("44444444-1111-4111-8111-444444444444");
    private static readonly Guid Assigner = new("55555555-1111-4111-8111-555555555555");
    private static readonly Guid Reviewer = new("66666666-1111-4111-8111-666666666666");
    private static readonly Guid TechContact = new("77777777-1111-4111-8111-777777777777");

    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Deadline = new(2026, 3, 5, 9, 0, 0, TimeSpan.Zero);

    private const string AssignKey = "can_assign_tasks";
    private const string ApproveKey = "can_approve_task_evidence";

    /// <summary>Filialın tapşırıq lövhəsinə baxış — Satıcı/Kamera Operatorunda YOXDUR.</summary>
    private const string StoreBoardKey = "can_view_employee_reports";

    private static StoreScope AllStores => StoreScope.AllStores(TenantScope.ForTests(Tenant));
    private static StoreScope MyStoreScope => StoreScope.ForStores(TenantScope.ForTests(Tenant), new[] { MyStore });

    // ─────────────────── 1. YARATMA SƏLAHİYYƏTİ ─────────────────── //

    [Fact]
    public async Task Assign_Without_CanAssignTasks_Is_Denied()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions()); // heç bir icazə yoxdur

        var r = await uc.AssignAsync(AllStores, Tenant, "rəf düzülüşü", Seller, Assigner, Deadline);

        Assert.Equal(TaskWorkflowOutcome.PermissionDenied, r.Outcome);
        Assert.Null(r.Task);
        Assert.Empty(repo.All);          // sətir YAZILMIR
    }

    [Fact]
    public async Task Assign_With_CanAssignTasks_Succeeds()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions(AssignKey));

        var r = await uc.AssignAsync(AllStores, Tenant, "rəf düzülüşü", Seller, Assigner, Deadline);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Equal(TaskStatus.Open, r.Task!.Status);
        Assert.Single(repo.All);
    }

    [Fact]
    public async Task Assign_Denial_Is_Audited()
    {
        var audit = new RecordingAudit();
        var uc = MakeUc(new Repo(), new TogglePermissions(), audit);

        await uc.AssignAsync(AllStores, Tenant, "rəf düzülüşü", Seller, Assigner, Deadline);

        Assert.Contains("task.assign.denied", audit.Actions);
    }

    // ─────────────────── 2. TƏSDİQ SƏLAHİYYƏTİ AYRIDIR ─────────────────── //

    [Fact]
    public async Task Approve_Without_CanApproveTaskEvidence_Is_Denied()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions(AssignKey));
        var task = await SubmittedTaskAsync(repo);

        var r = await uc.ApproveEvidenceAsync(AllStores, Tenant, task.Id, Reviewer);

        Assert.Equal(TaskWorkflowOutcome.PermissionDenied, r.Outcome);
        Assert.Equal(TaskStatus.EvidenceSubmitted, repo.All[task.Id].Status); // status DƏYİŞMİR
    }

    [Fact]
    public async Task Reject_Without_CanApproveTaskEvidence_Is_Denied()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions(AssignKey));
        var task = await SubmittedTaskAsync(repo);

        var r = await uc.RejectEvidenceAsync(
            AllStores, Tenant, task.Id, Reviewer, "sənəd oxunmur, yenidən göndər");

        Assert.Equal(TaskWorkflowOutcome.PermissionDenied, r.Outcome);
        Assert.Equal(TaskStatus.EvidenceSubmitted, repo.All[task.Id].Status);
    }

    /// <summary>
    /// İki bayraq bir-birini ƏVƏZ ETMİR: yalnız təsdiq səlahiyyəti olan aktor tapşırıq
    /// YARADA bilməz. Əks halda «tapşırığı verən öz sübutunu təsdiqləyə bilməz» ayrımı
    /// mənasız olardı.
    /// </summary>
    [Fact]
    public async Task ApproveFlag_Alone_Cannot_Create_Task()
    {
        var uc = MakeUc(new Repo(), new TogglePermissions(ApproveKey));

        var r = await uc.AssignAsync(AllStores, Tenant, "rəf düzülüşü", Seller, Assigner, Deadline);

        Assert.Equal(TaskWorkflowOutcome.PermissionDenied, r.Outcome);
    }

    [Fact]
    public async Task Approve_With_Flag_Succeeds()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions(AssignKey, ApproveKey));
        var task = await SubmittedTaskAsync(repo);

        var r = await uc.ApproveEvidenceAsync(AllStores, Tenant, task.Id, Reviewer);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Equal(TaskStatus.Approved, r.Task!.Status);
    }

    // ─────────────────── 3. BAYRAQ TƏLƏB ETMƏYƏN YOLLAR ─────────────────── //

    /// <summary>
    /// Öz-düzəliş sorğusu <c>can_assign_tasks</c> TƏLƏB ETMİR (Python-un açıq qərarı) —
    /// əks halda flag-siz hər işçi bu yolu ümumiyyətlə işlədə bilməzdi.
    /// </summary>
    [Fact]
    public async Task SelfCorrection_Needs_No_Flag()
    {
        var uc = MakeUc(new Repo(), new TogglePermissions());

        var r = await uc.RequestSelfCorrectionAsync(
            MyStoreScope, Tenant, "kamera məni səhv qeyd edib", Seller, Deadline, storeId: MyStore);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Equal(TaskSource.EmployeeSelfCorrection, r.Task!.Source);
        Assert.Equal(Seller, r.Task.AssignedBy);
    }

    /// <summary>
    /// Öz-düzəliş sorğusu FİLİALA bağlanır — Python <c>store_id=actor.store_id</c>.
    /// Bağlanmasaydı, sorğu filial menecerinin təsdiq növbəsində GÖRÜNMƏZDİ.
    /// </summary>
    [Fact]
    public async Task SelfCorrection_Carries_StoreId()
    {
        var uc = MakeUc(new Repo(), new TogglePermissions());

        var r = await uc.RequestSelfCorrectionAsync(
            MyStoreScope, Tenant, "kamera məni səhv qeyd edib", Seller, Deadline, storeId: MyStore);

        Assert.Equal(MyStore, r.Task!.StoreId);
    }

    /// <summary>Sübut göndərmə SAHİBLİK ilə qorunur, bayraqla yox.</summary>
    [Fact]
    public async Task SubmitEvidence_Needs_No_Flag_Only_Ownership()
    {
        var repo = new Repo();
        var creator = MakeUc(repo, new TogglePermissions(AssignKey));
        var assigned = await creator.AssignAsync(AllStores, Tenant, "rəf düzülüşü", Seller, Assigner, Deadline);

        var flagless = MakeUc(repo, new TogglePermissions());
        var mine = await flagless.SubmitEvidenceAsync(
            AllStores, Tenant, assigned.Task!.Id, Seller, new[] { "http://ev/1" });
        Assert.Equal(TaskWorkflowOutcome.Ok, mine.Outcome);

        var stranger = await flagless.SubmitEvidenceAsync(
            AllStores, Tenant, assigned.Task.Id, Reviewer, new[] { "http://ev/2" });
        Assert.Equal(TaskWorkflowOutcome.Unauthorized, stranger.Outcome);
    }

    /// <summary>Planlayıcının insan aktoru yoxdur — eskalasiya icazə qapısından KEÇMİR.</summary>
    [Fact]
    public async Task EscalationCycle_Needs_No_Flag()
    {
        var repo = new Repo();
        var task = new TaskEntity(Guid.NewGuid(), Tenant, "gecikmiş tapşırıq",
            Seller, Assigner, Deadline, T0);
        repo.All[task.Id] = task;

        var uc = MakeUc(repo, new TogglePermissions(), now: Deadline.AddMinutes(30));

        Assert.Equal(1, await uc.RunEscalationCycleAsync(Tenant));
        Assert.Equal(TaskStatus.Overdue, repo.All[task.Id].Status);
    }

    // ─────────────────── 4. storeId = null QAÇIŞ YOLU ─────────────────── //

    [Fact]
    public async Task ForStores_Actor_Cannot_Assign_Without_StoreId()
    {
        var uc = MakeUc(new Repo(), new TogglePermissions(AssignKey));

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.AssignAsync(MyStoreScope, Tenant, "rəf düzülüşü", Seller, Assigner, Deadline, storeId: null));

        Assert.Equal("task.assign.store_required", ex.Operation);
    }

    [Fact]
    public async Task SingleStore_Actor_Cannot_Assign_Without_StoreId()
    {
        var uc = MakeUc(new Repo(), new TogglePermissions(AssignKey));
        var kiosk = StoreScope.SingleStore(TenantScope.ForTests(Tenant), MyStore);

        await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.AssignAsync(kiosk, Tenant, "rəf düzülüşü", Seller, Assigner, Deadline, storeId: null));
    }

    /// <summary>
    /// <c>AllStores</c> aktoru üçün <c>storeId=null</c> QANUNİDİR — şəbəkə-səviyyəli tapşırıq
    /// (Root direktivi). Qapı yalnız mağaza-kəsimli aktora aiddir.
    /// </summary>
    [Fact]
    public async Task AllStores_Actor_May_Assign_Network_Wide_Task()
    {
        var uc = MakeUc(new Repo(), new TogglePermissions(AssignKey));

        var r = await uc.AssignAsync(AllStores, Tenant, "şəbəkə direktivi", Seller, Assigner, Deadline, storeId: null);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Null(r.Task!.StoreId);
    }

    [Fact]
    public async Task ForStores_Actor_Cannot_Assign_To_Foreign_Store()
    {
        var uc = MakeUc(new Repo(), new TogglePermissions(AssignKey));

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.AssignAsync(MyStoreScope, Tenant, "rəf düzülüşü", Seller, Assigner, Deadline, storeId: OtherStore));

        Assert.Equal("task.assign", ex.Operation);
    }

    /// <summary>Tenant izolyasiyası: aktorun scope-u ilə hədəf <c>tenantId</c> uyğun olmalıdır.</summary>
    [Fact]
    public async Task Cross_Tenant_Assign_Is_Blocked()
    {
        var uc = MakeUc(new Repo(), new TogglePermissions(AssignKey));

        await Assert.ThrowsAsync<TenantMismatchException>(() =>
            uc.AssignAsync(AllStores, OtherTenant, "yad kirayəçi", Seller, Assigner, Deadline));
    }

    // ─────────────────── 5. FİLİALA TAPŞIRIQ ─────────────────── //

    [Fact]
    public async Task AssignToStore_Writes_Task_To_Store_Manager()
    {
        var repo = new Repo();
        var directory = new StoreStaffDirectory()
            .Add(MyStore, Manager, SystemRole.StoreManager)
            .Add(MyStore, Seller, SystemRole.Seller);
        var uc = MakeUc(repo, new TogglePermissions(AssignKey), directory: directory);

        var r = await uc.AssignToStoreAsync(AllStores, Tenant, "filial təmizliyi", MyStore, Assigner, Deadline);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Equal(Manager, r.Task!.AssigneeId);
        Assert.Equal(MyStore, r.Task.StoreId);
        Assert.Single(repo.All);            // BİR sətir — hər işçiyə ayrı sətir YOX
    }

    [Fact]
    public async Task AssignToStore_Without_Manager_Writes_Nothing()
    {
        var repo = new Repo();
        // Filialda işçi VAR, amma menecer YOXDUR.
        var directory = new StoreStaffDirectory().Add(MyStore, Seller, SystemRole.Seller);
        var uc = MakeUc(repo, new TogglePermissions(AssignKey), directory: directory);

        var r = await uc.AssignToStoreAsync(AllStores, Tenant, "filial təmizliyi", MyStore, Assigner, Deadline);

        Assert.Equal(TaskWorkflowOutcome.StoreManagerMissing, r.Outcome);
        Assert.Null(r.Task);
        Assert.Empty(repo.All);
    }

    /// <summary>
    /// Filialın TEXNİKİ əlaqə şəxsi menecer sayılmır. <c>stores.technical_contact_employee_id</c>
    /// Python-da yalnız disk/RAM nasazlığı bildirişinin alıcısıdır — ona iş tapşırığı yazmaq
    /// audit izini yalanlayardı.
    /// </summary>
    [Fact]
    public async Task AssignToStore_Does_Not_Fall_Back_To_Technical_Contact()
    {
        var repo = new Repo();
        var directory = new StoreStaffDirectory()
            .Add(MyStore, TechContact, SystemRole.Admin)      // texniki əlaqə şəxsi
            .Add(MyStore, Seller, SystemRole.Seller);
        var uc = MakeUc(repo, new TogglePermissions(AssignKey), directory: directory);

        var r = await uc.AssignToStoreAsync(AllStores, Tenant, "filial təmizliyi", MyStore, Assigner, Deadline);

        Assert.Equal(TaskWorkflowOutcome.StoreManagerMissing, r.Outcome);
        Assert.Empty(repo.All);
    }

    [Fact]
    public async Task AssignToStore_With_Two_Managers_Is_Ambiguous()
    {
        var repo = new Repo();
        var directory = new StoreStaffDirectory()
            .Add(MyStore, Manager, SystemRole.StoreManager)
            .Add(MyStore, SecondManager, SystemRole.StoreManager);
        var uc = MakeUc(repo, new TogglePermissions(AssignKey), directory: directory);

        var r = await uc.AssignToStoreAsync(AllStores, Tenant, "filial təmizliyi", MyStore, Assigner, Deadline);

        Assert.Equal(TaskWorkflowOutcome.StoreManagerAmbiguous, r.Outcome);
        Assert.Empty(repo.All);
    }

    [Fact]
    public async Task AssignToStore_Without_Flag_Is_Denied()
    {
        var directory = new StoreStaffDirectory().Add(MyStore, Manager, SystemRole.StoreManager);
        var uc = MakeUc(new Repo(), new TogglePermissions(), directory: directory);

        var r = await uc.AssignToStoreAsync(AllStores, Tenant, "filial təmizliyi", MyStore, Assigner, Deadline);

        Assert.Equal(TaskWorkflowOutcome.PermissionDenied, r.Outcome);
    }

    [Fact]
    public async Task AssignToStore_Foreign_Store_Is_Blocked_Before_Permission_Check()
    {
        var directory = new StoreStaffDirectory().Add(OtherStore, Manager, SystemRole.StoreManager);
        var uc = MakeUc(new Repo(), new TogglePermissions(AssignKey), directory: directory);

        var ex = await Assert.ThrowsAsync<StoreScopeViolationException>(() =>
            uc.AssignToStoreAsync(MyStoreScope, Tenant, "yad filial", OtherStore, Assigner, Deadline));

        Assert.Equal("task.assign_to_store", ex.Operation);
    }

    [Fact]
    public async Task AssignToStore_Manager_Assigning_To_Own_Store_Succeeds()
    {
        var repo = new Repo();
        var directory = new StoreStaffDirectory().Add(MyStore, Manager, SystemRole.StoreManager);
        var uc = MakeUc(repo, new TogglePermissions(AssignKey), directory: directory);

        var r = await uc.AssignToStoreAsync(MyStoreScope, Tenant, "inventarizasiya", MyStore, Manager, Deadline);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        // Menecer öz filialına yazanda icraçı da özüdür — sübutunu BAŞQASI təsdiqləməlidir
        // (aqreqatın self-review qadağası). Bu, kilid deyil, cüt nəzarətdir.
        Assert.Equal(Manager, r.Task!.AssigneeId);
        Assert.Equal(Manager, r.Task.AssignedBy);
    }

    // ─────────────────── 6. OXU QAPILARI ─────────────────── //

    [Fact]
    public async Task ReviewQueue_Without_Flag_Returns_Denied_And_Empty()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions());

        var r = await uc.ListAwaitingReviewAsync(AllStores, Reviewer);

        Assert.Equal(TaskWorkflowOutcome.PermissionDenied, r.Outcome);
        Assert.Empty(r.Tasks);
        Assert.False(repo.AwaitingReviewCalled);   // port ÇAĞIRILMIR
    }

    [Fact]
    public async Task ReviewQueue_With_Flag_Reads_Port()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions(ApproveKey));

        var r = await uc.ListAwaitingReviewAsync(AllStores, Reviewer);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.True(repo.AwaitingReviewCalled);
    }

    /// <summary>
    /// SIZMA QAPISI: adi Satıcı öz filialının tapşırıq lövhəsini GÖRMÜR.
    /// <para>
    /// Login-də Satıcı <see cref="StoreScope.SingleStore"/>, Mağaza Meneceri isə
    /// <see cref="StoreScope.ForStores"/> alır — hər ikisi mağaza-kəsimlidir. Kəsim tək qapı
    /// olsaydı, satıcı kimin nə iş aldığını və kimin gecikdiyini görərdi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task StoreBoard_Is_Hidden_From_Plain_Seller()
    {
        var repo = new Repo();
        var sellerScope = StoreScope.SingleStore(TenantScope.ForTests(Tenant), MyStore);
        var uc = MakeUc(repo, new TogglePermissions()); // satıcının nəzarət bayrağı yoxdur

        var r = await uc.ListForStoreScopeAsync(sellerScope, Seller);

        Assert.Equal(TaskWorkflowOutcome.PermissionDenied, r.Outcome);
        Assert.Empty(r.Tasks);
        Assert.Null(repo.LastStoreScope);   // port ÇAĞIRILMIR
    }

    /// <summary>
    /// Nəzarət bayrağı olsa belə kəsim qalır: menecerin scope-u porta OLDUĞU KİMİ ötürülür,
    /// use case onu genişləndirmir.
    /// </summary>
    [Fact]
    public async Task StoreBoard_With_Flag_Passes_Scope_Through_Unwidened()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions(StoreBoardKey));

        var r = await uc.ListForStoreScopeAsync(MyStoreScope, Manager);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Equal(StoreScopeCategory.ForStores, repo.LastStoreScope!.Category);
        Assert.Contains(MyStore, repo.LastStoreScope.StoreIds);
        Assert.DoesNotContain(OtherStore, repo.LastStoreScope.StoreIds);
    }

    [Fact]
    public async Task MyTasks_Needs_No_Flag()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions());

        var r = await uc.ListMyOpenTasksAsync(AllStores, Seller, Seller);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
    }

    /// <summary>
    /// YAD işçinin şəxsi siyahısı bayraqsız OXUNMUR.
    ///
    /// <para>
    /// <b>Niyə bu test var (QA ADDIM 3, 2026-09-22-də ölçüldü).</b> Metodun aktor parametri
    /// YOX idi — çağıran hansı işçinin ID-sini versə, onun şəxsi siyahısını alırdı və yad
    /// filialın meneceri ilə sınananda 1 sətir QAYITDI. Məhsulun yeganə çağırışı öz ID-sini
    /// ötürdüyü üçün istismar olunmurdu, lakin qapı çağıranın nizam-intizamında deyil,
    /// PORTDA olmalıdır. Test məhz o qapını kilidləyir.
    /// </para>
    /// </summary>
    [Fact]
    public async Task MyTasks_Foreign_Employee_Without_Flag_Is_Denied()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions());   // heç bir icazə yoxdur

        var r = await uc.ListMyOpenTasksAsync(MyStoreScope, Assigner, Seller);

        Assert.Equal(TaskWorkflowOutcome.PermissionDenied, r.Outcome);
        Assert.Empty(r.Tasks);
    }

    /// <summary>
    /// Bayraq VARSA yad işçinin siyahısı oxunur — qapı «heç kim oxumasın» deyil,
    /// «hesabat bayrağı olan oxusun» deməkdir (eyni bayraq filial lövhəsində də tələb olunur).
    /// </summary>
    [Fact]
    public async Task MyTasks_Foreign_Employee_With_Flag_Is_Allowed()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions(StoreBoardKey));

        var r = await uc.ListMyOpenTasksAsync(MyStoreScope, Assigner, Seller);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
    }

    /// <summary>
    /// <b>SIZMA QAPISI.</b> Bayraq olsa BELƏ yad işçinin siyahısı yalnız AKTORUN
    /// filialından oxunur — scope porta OLDUĞU KİMİ ötürülür, genişləndirilmir.
    ///
    /// <para>
    /// <b>Nə sınmışdı (QA ilə ölçüldü, 2026-09-22, real bazada).</b> Metod yalnız
    /// <c>TenantScope</c> alırdı və qapı kimi tək <c>can_view_employee_reports</c>
    /// yoxlanılırdı. Həmin bayraq isə defolt olaraq HƏR mağaza menecerindədir, sorğu da
    /// tenant səviyyəsində idi — nəticədə A filialının meneceri B filialının satıcısının
    /// şəxsi siyahısını oxuyurdu və <b>8 sətir</b> qaytarırdı. Bayraq «hesabata baxa
    /// bilər» deməkdir, «bütün şəbəkəni görə bilər» demək DEYİL.
    /// </para>
    /// </summary>
    [Fact]
    public async Task MyTasks_Foreign_Employee_Is_Limited_To_Actor_Stores()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions(StoreBoardKey));

        var r = await uc.ListMyOpenTasksAsync(MyStoreScope, Manager, Seller);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);

        // Oxu FİLİAL portundan getdi (tenant-səviyyəli «hamısı» portundan YOX)
        // və aktorun əhatəsi genişləndirilmədi.
        Assert.Equal(StoreScopeCategory.ForStores, repo.LastStoreScope!.Category);
        Assert.Contains(MyStore, repo.LastStoreScope.StoreIds);
        Assert.DoesNotContain(OtherStore, repo.LastStoreScope.StoreIds);
    }

    /// <summary>
    /// ÖZ siyahısı filial süzgəcindən KEÇMİR: işçi başqa filialda işləsə belə öz
    /// tapşırığını görməlidir. Əks halda köçürülmüş işçi öz açıq işini itirərdi.
    /// </summary>
    [Fact]
    public async Task MyTasks_Own_List_Is_Not_Store_Filtered()
    {
        var repo = new Repo();
        var uc = MakeUc(repo, new TogglePermissions());

        var r = await uc.ListMyOpenTasksAsync(MyStoreScope, Seller, Seller);

        Assert.Equal(TaskWorkflowOutcome.Ok, r.Outcome);
        Assert.Null(repo.LastStoreScope);   // filial portu ÇAĞIRILMIR
    }

    // ─────────────────── 7. PORT MÜQAVİLƏLƏRİ FAIL-CLOSED ─────────────────── //

    /// <summary>
    /// Implement edilməmiş oxu portları BOŞ SİYAHI qaytarmır — boş siyahı «filialda tapşırıq
    /// yoxdur» kimi oxunardı və menecer işin görüldüyünü sanardı.
    /// </summary>
    [Fact]
    public async Task Unimplemented_Read_Ports_Throw_Not_Return_Empty()
    {
        ITaskRepository portless = new PortlessTaskRepo();

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            portless.ListForStoreScopeAsync(AllStores, outstandingOnly: true));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            portless.ListAwaitingReviewAsync(AllStores));
    }

    [Fact]
    public async Task Unimplemented_Store_Staff_Port_Throws()
    {
        IEmployeeDirectory portless = new PortlessDirectory();

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            portless.ListActiveByStoreAsync(TenantScope.ForTests(Tenant), MyStore));
    }

    // ─────────────────── köməkçilər ─────────────────── //

    /// <summary>Sübutu göndərilmiş, təsdiq gözləyən tapşırıq — qərar testlərinin başlanğıc vəziyyəti.</summary>
    private static async Task<TaskEntity> SubmittedTaskAsync(Repo repo)
    {
        var creator = MakeUc(repo, new TogglePermissions(AssignKey));
        var assigned = await creator.AssignAsync(AllStores, Tenant, "rəf düzülüşü", Seller, Assigner, Deadline);
        await creator.SubmitEvidenceAsync(AllStores, Tenant, assigned.Task!.Id, Seller, new[] { "http://ev/1" });
        return assigned.Task;
    }

    private static TaskWorkflowUseCase MakeUc(
        Repo repo, IPermissionService permissions, IAuditLog? audit = null,
        IEmployeeDirectory? directory = null, DateTimeOffset? now = null) =>
        new(repo, new StaticClock(now ?? T0), new NoopDispatcher(), audit ?? new RecordingAudit(),
            permissions, directory ?? new StoreStaffDirectory());

    private sealed class Repo : ITaskRepository
    {
        public ConcurrentDictionary<Guid, TaskEntity> All { get; } = new();
        public bool AwaitingReviewCalled { get; private set; }
        public StoreScope? LastStoreScope { get; private set; }

        public Task<TaskEntity?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.TryGetValue(id, out var task) ? task : null);

        public Task<IReadOnlyList<TaskEntity>> ListOverdueUnescalatedAsync(
            Guid t, DateTimeOffset now, CancellationToken ct = default)
        {
            var list = new List<TaskEntity>();
            foreach (var task in All.Values)
                if (task.NeedsEscalation(now)) list.Add(task);
            return Task.FromResult<IReadOnlyList<TaskEntity>>(list);
        }

        public Task<IReadOnlyList<TaskEntity>> ListOpenForAssigneeAsync(
            TenantScope scope, Guid assigneeId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TaskEntity>>(Array.Empty<TaskEntity>());

        public Task<IReadOnlyList<TaskEntity>> ListForStoreScopeAsync(
            StoreScope scope, bool outstandingOnly, CancellationToken ct = default)
        {
            LastStoreScope = scope;
            return Task.FromResult<IReadOnlyList<TaskEntity>>(Array.Empty<TaskEntity>());
        }

        public Task<IReadOnlyList<TaskEntity>> ListAwaitingReviewAsync(
            StoreScope scope, CancellationToken ct = default)
        {
            AwaitingReviewCalled = true;
            LastStoreScope = scope;
            return Task.FromResult<IReadOnlyList<TaskEntity>>(Array.Empty<TaskEntity>());
        }

        public Task SaveAsync(TaskEntity task, CancellationToken ct = default)
        { All[task.Id] = task; return Task.CompletedTask; }
    }

    /// <summary>Yeni oxu portlarını implement ETMƏYƏN adapter — defolt davranışın sınağı üçün.</summary>
    private sealed class PortlessTaskRepo : ITaskRepository
    {
        public Task<TaskEntity?> GetByIdAsync(Guid t, Guid id, CancellationToken ct = default) =>
            Task.FromResult<TaskEntity?>(null);
        public Task<IReadOnlyList<TaskEntity>> ListOverdueUnescalatedAsync(
            Guid t, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TaskEntity>>(Array.Empty<TaskEntity>());
        public Task SaveAsync(TaskEntity task, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        public StaticClock(DateTimeOffset t) => _t = t;
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public List<string> Actions { get; } = new();
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
        { Actions.Add(action); return Task.CompletedTask; }
    }
}
#pragma warning restore CS0618
