#pragma warning disable CS0618
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using DomainTaskStatus = KompasOS.Core.Domain.Tasks.TaskStatus;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using TaskEntity = KompasOS.Core.Domain.Tasks.TaskItem;

namespace KompasOS.UI.Tests;

/// <summary>
/// Tapşırıq ekranları — «görmək = səlahiyyət» qapısı, domen nəticəsinin istifadəçiyə çatması
/// və boş vəziyyət.
///
/// <para>
/// <b>Testlər SABOTAJLA qurulub:</b> hər halda ekran icazəsi olmayan bir yoldan istifadə etməyə
/// məcbur edilir — bayraqsız aktor, UI ilə domenin FƏRQLİ cavab verdiyi hal (fərdi DENY),
/// icraçının öz sübutunu təsdiqləmə cəhdi, adapter portunun ümumiyyətlə olmaması.
/// </para>
/// </summary>
public class TaskAssignmentScreenTests
{
    private static readonly Guid Tenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Store = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Actor = new("33333333-3333-3333-3333-333333333333");
    private static readonly Guid Manager = new("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Seller = new("55555555-5555-5555-5555-555555555555");

    private static readonly DateTimeOffset Now = new(2026, 9, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Deadline = new(2026, 9, 5, 18, 0, 0, TimeSpan.Zero);

    // ═══════════════════════ LÖVHƏ — «GÖRMƏK = SƏLAHİYYƏT» ═══════════════════════

    [Fact]
    public async Task Bayraqsiz_Aktor_Ne_Lovheni_Ne_De_Yaratma_Duymesini_Gorur()
    {
        var vm = BuildBoard(out var repo, Array.Empty<Permission>());
        repo.Seed(TaskFor(Seller));

        await vm.LoadAsync();

        // Nə lövhə, nə düymə — hər ikisi XAML-da `Visibility`-yə bağlıdır, yəni vizual
        // ağacdan çıxır (deaktiv görünmür).
        Assert.False(vm.CanViewBoard);
        Assert.False(vm.CanAssign);
        Assert.Empty(vm.BoardItems);
    }

    [Fact]
    public async Task Yalniz_Yaratma_Bayragi_Olan_Lovheni_GORMUR()
    {
        // İki bayraq bir-birini ƏVƏZ ETMİR: iş verə bilmək başqasının işini görmək demək deyil.
        var vm = BuildBoard(out var repo, new[] { Permission.CanAssignTasks });
        repo.Seed(TaskFor(Seller));

        await vm.LoadAsync();

        Assert.True(vm.CanAssign);
        Assert.False(vm.CanViewBoard);
        Assert.Empty(vm.BoardItems);
    }

    [Fact]
    public async Task Lovhe_Bayragi_Olan_Filialin_Tapsiriqlarini_Gorur()
    {
        var vm = BuildBoard(out var repo, new[] { Permission.CanViewEmployeeReports });
        repo.Seed(TaskFor(Seller));

        await vm.LoadAsync();

        var row = Assert.Single(vm.BoardItems);
        Assert.Equal("Vitrin yığışdırılsın", row.Title);
        // Ad xəritəsi işləyir — sətirdə GUID görünmür.
        Assert.Equal("Aysel Satıcı", row.AssigneeName);
        Assert.Equal("28 May filialı", row.StoreName);
    }

    [Fact]
    public async Task Oz_Tapsiriqlarim_Bolmesi_BAYRAQSIZ_Gorunur()
    {
        // Süzgəc `assignee = özü`-dür; bayraq tələb etsəydik işçi öz işini görə bilməzdi.
        var vm = BuildBoard(out var repo, Array.Empty<Permission>());
        repo.Seed(TaskFor(Actor));

        await vm.LoadAsync();

        Assert.Single(vm.MyItems);
        Assert.True(vm.HasMyItems);
    }

    [Fact]
    public async Task Bos_Lovhe_Ucun_Bos_Veziyyet_Ve_Sebeb_Gosterilir()
    {
        var vm = BuildBoard(out _, new[] { Permission.CanViewEmployeeReports });

        await vm.LoadAsync();

        Assert.False(vm.HasBoardItems);
        // Səbəbi boş vəziyyət kartı deyir (HasBoardItems=false) — alt sətir onu TƏKRARLAMIR
        // (canlı QA, 2026-09-26: eyni cümlə ekranda iki-üç dəfə görünürdü).
        Assert.True(string.IsNullOrEmpty(vm.StatusMessage), vm.StatusMessage);
    }

    // ═══════════════════════ YARATMA ═══════════════════════

    [Fact]
    public async Task Icazesiz_Aktorda_Yaratma_Emri_DIALOQU_BELE_ACMIR()
    {
        var vm = BuildBoard(out var repo, Array.Empty<Permission>());
        var opened = false;
        vm.CreatePrompt = (_, _) => { opened = true; return null; };

        await vm.LoadAsync();
        await vm.CreateCommand.ExecuteAsync(null);

        Assert.False(opened);
        Assert.Empty(repo.All);
    }

    [Fact]
    public async Task Domen_Icazeni_Redd_Edende_Istifadeci_ACIQ_METN_Gorur()
    {
        // SABOTAJ: UI aktoru bayrağı DAŞIYIR, domen isə fərdi DENY görür (canlı effektiv
        // icazə görünüşü). Ekran sükutla heç nə etməməli, səbəbi yazmalıdır.
        var vm = BuildBoard(out var repo, new[] { Permission.CanAssignTasks }, domainGrants: false);
        vm.CreatePrompt = (stores, _) => DraftFor(stores, assignee: null);

        await vm.LoadAsync();
        await vm.CreateCommand.ExecuteAsync(null);

        Assert.Empty(repo.All);
        Assert.Equal(
            TaskWorkflowUseCase.DescribeOutcome(TaskWorkflowOutcome.PermissionDenied),
            vm.StatusMessage);
    }

    [Fact]
    public async Task Filiala_Tapsiriq_Filialin_MENECERINE_Yazilir()
    {
        var vm = BuildBoard(out var repo, new[] { Permission.CanAssignTasks });
        vm.CreatePrompt = (stores, _) => DraftFor(stores, assignee: null);

        await vm.LoadAsync();
        await vm.CreateCommand.ExecuteAsync(null);

        var saved = Assert.Single(repo.All.Values);
        Assert.Equal(Manager, saved.AssigneeId);
        Assert.Equal(Store, saved.StoreId);
        // Təsdiq mesajı yenilənmə icmalı ilə YUYULMUR — istifadəçi nəticəni görməlidir.
        Assert.Contains("yaradıldı", vm.StatusMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Menecer_Yoxdursa_USE_CASE_METNI_OLDUGU_KIMI_Gosterilir()
    {
        var vm = BuildBoard(out var repo, new[] { Permission.CanAssignTasks }, withManager: false);
        vm.CreatePrompt = (stores, _) => DraftFor(stores, assignee: null);

        await vm.LoadAsync();
        await vm.CreateCommand.ExecuteAsync(null);

        Assert.Empty(repo.All);
        // Ekran öz mətnini UYDURMUR — `DescribeOutcome` tək mənbədir.
        Assert.Equal(
            TaskWorkflowUseCase.DescribeOutcome(TaskWorkflowOutcome.StoreManagerMissing),
            vm.StatusMessage);
    }

    [Fact]
    public async Task Konkret_Sexse_Tapsiriq_Secilen_Adama_Yazilir()
    {
        var vm = BuildBoard(out var repo, new[] { Permission.CanAssignTasks });
        vm.CreatePrompt = (stores, _) => DraftFor(stores, assignee: Seller);

        await vm.LoadAsync();
        await vm.CreateCommand.ExecuteAsync(null);

        var saved = Assert.Single(repo.All.Values);
        Assert.Equal(Seller, saved.AssigneeId);
        Assert.Equal(Store, saved.StoreId);
    }

    /// <summary>
    /// F14 (canlı QA, 2026-09-26): menecer «Yeni tapşırıq»da başqa filialı və onun işçisini
    /// görürdü (saxlayanda «səlahiyyətiniz yoxdur (task.assign)»), «Kimə» siyahısında isə
    /// HR və kamera nəzarətçisi (eyni pillə) də var idi. «Avtomatik» seçim isə tapşırığı
    /// menecerin ÖZÜNƏ yazırdı.
    /// </summary>
    [Fact]
    public async Task Menecer_Yalniz_Oz_Filialini_Ve_Ozunden_Asagi_Iscileri_Gorur()
    {
        var repo = new Repo();
        var actor = new FakeActor(new[] { Permission.CanAssignTasks }, rootWithoutTenant: false)
        {
            ActorId = Manager,
            ActorRole = SystemRole.StoreManager,
            StoreScopeOverride = StoreScope.SingleStore(TenantScope.ForTests(Tenant), Store),
        };
        var directory = new StaffDirectory(withManager: true, storeStaffPort: true);
        var uc = MakeUseCase(repo, directory, new[] { Permission.CanAssignTasks });
        var other = new StoreRecord(Guid.NewGuid(), Tenant, "S2", "Gənclik filialı", "Kompas", null, "UTC", true);
        var vm = new TaskBoardViewModel(uc, new Stores(other), directory, new Clock(), actor,
            NullLogger<TaskBoardViewModel>.Instance);

        await vm.LoadAsync();
        Assert.Equal(new[] { Store }, vm.Stores.Select(s => s.Id));

        var options = await vm.LoadAssigneesAsync(Store);
        Assert.DoesNotContain(options, o => o.Id is null);     // «avtomatik» özünə düşərdi
        Assert.DoesNotContain(options, o => o.Id == Manager);  // özü
        Assert.DoesNotContain(options, o => o.Id == Actor);    // HR — eyni pillə
        Assert.Contains(options, o => o.Id == Seller);
    }

    [Fact]
    public async Task HR_Ucun_Avtomatik_Secim_Qalir_Ozu_Ise_Siyahida_Yoxdur()
    {
        var vm = BuildBoard(out _, new[] { Permission.CanAssignTasks });
        await vm.LoadAsync();

        var options = await vm.LoadAssigneesAsync(Store);

        Assert.Equal(TaskAssigneeOption.StoreManager, options[0]);
        Assert.DoesNotContain(options, o => o.Id == Actor);    // HR özü
        Assert.DoesNotContain(options, o => o.Id == Manager);  // menecer HR ilə eyni pillədədir
        Assert.Contains(options, o => o.Id == Seller);
    }

    [Fact]
    public async Task Filial_Isci_Portu_Yoxdursa_Secim_Siyahisi_BOS_QALMIR()
    {
        // Adapter `ListActiveByStoreAsync`-i implement etmir — seçim tamamilə itməməlidir.
        var vm = BuildBoard(out _, new[] { Permission.CanAssignTasks }, storeStaffPort: false);
        await vm.LoadAsync();

        var options = await vm.LoadAssigneesAsync(Store);

        Assert.NotEmpty(options);
        Assert.Contains(options, o => o.Id == Seller);
    }

    // ═══════════════════════ ŞİRKƏT KONTEKSTİ ═══════════════════════

    [Fact]
    public async Task Vendor_Root_Sirket_Secmeyibse_Sorgu_GONDERILMIR()
    {
        var vm = BuildBoard(out var repo, new[] { Permission.CanViewEmployeeReports, Permission.CanAssignTasks },
            rootWithoutTenant: true);
        var opened = false;
        vm.CreatePrompt = (_, _) => { opened = true; return null; };

        await vm.LoadAsync();
        await vm.CreateCommand.ExecuteAsync(null);

        Assert.True(vm.NeedsTenantSelection);
        Assert.Equal(0, repo.ReadCount);
        Assert.False(opened);
        Assert.Contains("şirkət", vm.StatusMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScopeTenantId_Aktorun_ActingScope_undan_Oxunur()
    {
        // Sabit `Guid.Empty` deyil: sorğu login-dən (Root sessiyada isə başlıq seçimindən) gəlir.
        var vm = BuildBoard(out _, Array.Empty<Permission>());
        Assert.Equal(Tenant, vm.ScopeTenantId);
    }

    // ═══════════════════════ ADAPTER PORTU YOXDUR ═══════════════════════

    [Fact]
    public async Task Lovhe_Portu_Implement_Edilmeyibse_SEBEB_Yazilir_Ekran_COKMUR()
    {
        var vm = BuildBoard(out var repo, new[] { Permission.CanViewEmployeeReports });
        repo.StoreBoardPortMissing = true;

        await vm.LoadAsync();

        Assert.Empty(vm.BoardItems);
        Assert.Contains("adapter", vm.StatusMessage!, StringComparison.OrdinalIgnoreCase);
    }

    // ═══════════════════════ TƏSDİQ NÖVBƏSİ ═══════════════════════

    [Fact]
    public async Task Bayraqsiz_Aktor_Tesdiq_Novbesini_GORMUR()
    {
        var vm = BuildReview(out var repo, Array.Empty<Permission>());
        repo.Seed(SubmittedTaskFor(Seller));

        await vm.LoadAsync();

        Assert.False(vm.CanReview);
        Assert.Empty(vm.Items);
        Assert.Equal(
            TaskWorkflowUseCase.DescribeOutcome(TaskWorkflowOutcome.PermissionDenied),
            vm.StatusMessage);
    }

    [Fact]
    public async Task Domen_Icazeni_Redd_Edende_Novbe_BOS_Qalir_Ve_Sebeb_Yazilir()
    {
        // SABOTAJ: UI bayrağı görür, domen görmür.
        var vm = BuildReview(out var repo, new[] { Permission.CanApproveTaskEvidence }, domainGrants: false);
        repo.Seed(SubmittedTaskFor(Seller));

        await vm.LoadAsync();

        Assert.Empty(vm.Items);
        Assert.Equal(
            TaskWorkflowUseCase.DescribeOutcome(TaskWorkflowOutcome.PermissionDenied),
            vm.StatusMessage);
    }

    [Fact]
    public async Task Icazeli_Aktor_Gozleyen_Sübutu_Gorur_Ve_Tesdiqleyir()
    {
        var vm = BuildReview(out var repo, new[] { Permission.CanApproveTaskEvidence });
        var task = SubmittedTaskFor(Seller);
        repo.Seed(task);
        vm.ConfirmDialog = (_, _) => true;

        await vm.LoadAsync();
        var row = Assert.Single(vm.Items);
        await vm.ApproveCommand.ExecuteAsync(row);

        Assert.Equal(DomainTaskStatus.Approved, repo.All[task.Id].Status);
    }

    [Fact]
    public async Task Tesdiq_Sorusulanda_Imtina_Edilse_Setir_DEYISMIR()
    {
        var vm = BuildReview(out var repo, new[] { Permission.CanApproveTaskEvidence });
        var task = SubmittedTaskFor(Seller);
        repo.Seed(task);
        vm.ConfirmDialog = (_, _) => false;

        await vm.LoadAsync();
        await vm.ApproveCommand.ExecuteAsync(Assert.Single(vm.Items));

        Assert.Equal(DomainTaskStatus.EvidenceSubmitted, repo.All[task.Id].Status);
    }

    [Fact]
    public async Task Redd_Sebebi_Verilmese_Emeliyyat_Ise_DUSMUR()
    {
        var vm = BuildReview(out var repo, new[] { Permission.CanApproveTaskEvidence });
        var task = SubmittedTaskFor(Seller);
        repo.Seed(task);
        vm.TextPrompt = (_, _, _) => null;   // istifadəçi ləğv etdi

        await vm.LoadAsync();
        await vm.RejectCommand.ExecuteAsync(Assert.Single(vm.Items));

        // Səbəbsiz rədd qeydə düşməməlidir.
        Assert.Equal(DomainTaskStatus.EvidenceSubmitted, repo.All[task.Id].Status);
        Assert.Null(repo.All[task.Id].RejectionReason);
    }

    [Fact]
    public async Task Sebeb_Verilende_Setir_Redd_Edilir_Ve_Sübut_SILINMIR()
    {
        var vm = BuildReview(out var repo, new[] { Permission.CanApproveTaskEvidence });
        var task = SubmittedTaskFor(Seller);
        repo.Seed(task);
        vm.TextPrompt = (_, _, _) => "Foto vitrini deyil, anbarı göstərir";

        await vm.LoadAsync();
        await vm.RejectCommand.ExecuteAsync(Assert.Single(vm.Items));

        var saved = repo.All[task.Id];
        Assert.Equal(DomainTaskStatus.Rejected, saved.Status);
        Assert.NotEmpty(saved.EvidenceUrls);
    }

    [Fact]
    public async Task Icraci_Oz_Sübutunu_Ozu_Tesdiqleye_Bilmir()
    {
        // 1) Görmək = səlahiyyət (canlı QA, 2026-09-26): aktorun ÖZ tapşırığı təsdiq
        //    növbəsində GÖSTƏRİLMİR — əvvəl «Təsdiqlə» düyməsi görünür, basanda xəta verirdi.
        // 2) Aqreqatın self-review qadağası ikinci qat olaraq qalır — əmr birbaşa çağırılsa
        //    use case `InvalidState` qaytarır və ekran həmin mətni olduğu kimi göstərir.
        var vm = BuildReview(out var repo, new[] { Permission.CanApproveTaskEvidence });
        var task = SubmittedTaskFor(Actor);
        repo.Seed(task);
        vm.ConfirmDialog = (_, _) => true;

        await vm.LoadAsync();
        Assert.Empty(vm.Items);

        await vm.ApproveCommand.ExecuteAsync(new TaskRow(task, _ => "Özüm", _ => "Filial", null));

        Assert.Equal(DomainTaskStatus.EvidenceSubmitted, repo.All[task.Id].Status);
        Assert.Equal(
            TaskWorkflowUseCase.DescribeOutcome(TaskWorkflowOutcome.InvalidState),
            vm.StatusMessage);
    }

    [Fact]
    public async Task Bos_Novbe_Ucun_Sebeb_Yazilir()
    {
        var vm = BuildReview(out _, new[] { Permission.CanApproveTaskEvidence });

        await vm.LoadAsync();

        Assert.False(vm.HasItems);
        // Səbəbi boş vəziyyət kartı deyir (HasItems=false) — alt sətir onu TƏKRARLAMIR.
        Assert.True(string.IsNullOrEmpty(vm.StatusMessage), vm.StatusMessage);
    }

    // ═══════════════════════ XAML: DEAKTİV DEYİL, YOX ═══════════════════════

    [Fact]
    public void Yaratma_Duymesi_Vizual_Agacdan_Cixir_DEAKTIV_EDILMIR()
    {
        var xaml = ReadView("TaskBoardView.xaml");

        Assert.Contains("Visibility=\"{Binding CanAssign", xaml, StringComparison.Ordinal);
        // «Görmək = səlahiyyət»: boz düymə də bir məlumatdır — istifadəçi olmayan bir
        // funksiyanın mövcudluğunu öyrənir.
        Assert.DoesNotContain("IsEnabled=\"{Binding CanAssign", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Lovhe_Bolmesi_Bayraqsiz_Aktorda_Render_OLUNMUR()
    {
        var xaml = ReadView("TaskBoardView.xaml");

        Assert.Contains("Visibility=\"{Binding CanViewBoard", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("IsEnabled=\"{Binding CanViewBoard", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Tesdiq_Novbesi_Bayraqsiz_Aktorda_Render_OLUNMUR()
    {
        var xaml = ReadView("TaskReviewView.xaml");

        // Növbə `CanReview` şərtli MultiDataTrigger arxasındadır.
        Assert.Contains("Binding=\"{Binding CanReview}\" Value=\"True\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("IsEnabled=\"{Binding CanReview", xaml, StringComparison.Ordinal);
    }

    // ═══════════════════════ köməkçilər ═══════════════════════

    private static string ReadView(string fileName)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);

        return File.ReadAllText(Path.Combine(dir!, "src", "KompasOS.UI", "Views", "Tasks", fileName));
    }

    private static TaskDraft? DraftFor(IReadOnlyList<TaskStoreOption> stores, Guid? assignee) =>
        new("Vitrin yığışdırılsın", "Səhər növbəsindən əvvəl", stores[0].Id, assignee,
            Deadline, TaskPriority.Normal, RequiresEvidence: true);

    private static TaskEntity TaskFor(Guid assignee) =>
        new(Guid.NewGuid(), Tenant, "Vitrin yığışdırılsın", assignee, Manager,
            Deadline, Now, "Səhər növbəsindən əvvəl", TaskPriority.Normal, Store);

    private static TaskEntity SubmittedTaskFor(Guid assignee)
    {
        var task = TaskFor(assignee);
        task.SubmitEvidence(new[] { "evidence://foto-1.jpg" }, Now);
        task.DiscardEvents();
        return task;
    }

    private static TaskBoardViewModel BuildBoard(
        out Repo repo,
        IReadOnlyCollection<Permission> permissions,
        bool domainGrants = true,
        bool withManager = true,
        bool storeStaffPort = true,
        bool rootWithoutTenant = false)
    {
        repo = new Repo();
        var actor = new FakeActor(permissions, rootWithoutTenant);
        var directory = new StaffDirectory(withManager, storeStaffPort);
        var uc = MakeUseCase(repo, directory, domainGrants ? permissions : Array.Empty<Permission>());

        return new TaskBoardViewModel(
            uc, new Stores(), directory, new Clock(), actor,
            NullLogger<TaskBoardViewModel>.Instance);
    }

    private static TaskReviewViewModel BuildReview(
        out Repo repo,
        IReadOnlyCollection<Permission> permissions,
        bool domainGrants = true)
    {
        repo = new Repo();
        var actor = new FakeActor(permissions, rootWithoutTenant: false);
        var directory = new StaffDirectory(withManager: true, storeStaffPort: true);
        var uc = MakeUseCase(repo, directory, domainGrants ? permissions : Array.Empty<Permission>());

        return new TaskReviewViewModel(
            uc, new Stores(), directory, new Clock(), actor,
            NullLogger<TaskReviewViewModel>.Instance);
    }

    private static TaskWorkflowUseCase MakeUseCase(
        Repo repo, StaffDirectory directory, IReadOnlyCollection<Permission> domainPermissions) =>
        new(repo, new Clock(), new NoopDispatcher(), new NoopAudit(),
            new Permissions(domainPermissions), directory);

    // ─────────────────── qoşqular ───────────────────

    private sealed class Repo : ITaskRepository
    {
        public Dictionary<Guid, TaskEntity> All { get; } = new();

        /// <summary>Oxu sayı — Root sessiyada sorğu ÜMUMİYYƏTLƏ getməməlidir.</summary>
        public int ReadCount { get; private set; }

        /// <summary>Adapter portu implement etməyib (real <c>SupabaseTaskRepository</c> halı).</summary>
        public bool StoreBoardPortMissing { get; set; }

        public void Seed(TaskEntity task) => All[task.Id] = task;

        public Task<TaskEntity?> GetByIdAsync(Guid tenantId, Guid taskId, CancellationToken ct = default)
        {
            ReadCount++;
            return Task.FromResult(All.TryGetValue(taskId, out var t) ? t : null);
        }

        public Task<IReadOnlyList<TaskEntity>> ListOverdueUnescalatedAsync(
            Guid tenantId, DateTimeOffset now, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TaskEntity>>(Array.Empty<TaskEntity>());

        public Task<IReadOnlyList<TaskEntity>> ListOpenForAssigneeAsync(
            TenantScope scope, Guid assigneeId, CancellationToken ct = default)
        {
            ReadCount++;
            return Task.FromResult<IReadOnlyList<TaskEntity>>(
                All.Values.Where(t => t.AssigneeId == assigneeId && t.Status.IsOutstanding()).ToList());
        }

        public Task<IReadOnlyList<TaskEntity>> ListForStoreScopeAsync(
            StoreScope scope, bool outstandingOnly, CancellationToken ct = default)
        {
            ReadCount++;
            if (StoreBoardPortMissing)
                throw new NotSupportedException("Repo `ListForStoreScopeAsync` portunu implement etmir.");

            return Task.FromResult<IReadOnlyList<TaskEntity>>(
                All.Values.Where(t => !outstandingOnly || t.Status.IsOutstanding()).ToList());
        }

        public Task<IReadOnlyList<TaskEntity>> ListAwaitingReviewAsync(
            StoreScope scope, CancellationToken ct = default)
        {
            ReadCount++;
            return Task.FromResult<IReadOnlyList<TaskEntity>>(
                All.Values.Where(t => t.Status == DomainTaskStatus.EvidenceSubmitted).ToList());
        }

        public Task SaveAsync(TaskEntity task, CancellationToken ct = default)
        {
            All[task.Id] = task;
            return Task.CompletedTask;
        }
    }

    private sealed class StaffDirectory : IEmployeeDirectory
    {
        private readonly bool _withManager;
        private readonly bool _storeStaffPort;

        public StaffDirectory(bool withManager, bool storeStaffPort)
        {
            _withManager = withManager;
            _storeStaffPort = storeStaffPort;
        }

        private IReadOnlyList<EmployeeSummary> Staff()
        {
            var list = new List<EmployeeSummary>
            {
                new(Seller, "Aysel Satıcı", SystemRole.Seller, "Satıcı", Store),
                new(Actor, "Rəşad HR", SystemRole.HrAdmin, "HR Admin", Store),
            };
            if (_withManager)
                list.Add(new EmployeeSummary(Manager, "Elvin Menecer", SystemRole.StoreManager, "Menecer", Store));
            return list;
        }

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default) =>
            Task.FromResult(Staff());

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveByStoreAsync(
            TenantScope scope, Guid storeId, CancellationToken ct = default)
        {
            if (!_storeStaffPort)
                throw new NotSupportedException("Directory `ListActiveByStoreAsync` portunu implement etmir.");
            return Task.FromResult(Staff());
        }
    }

    private sealed class Stores : IStoreRepository
    {
        private readonly StoreRecord[] _extra;
        public Stores(params StoreRecord[] extra) => _extra = extra;

        public Task<IReadOnlyList<StoreRecord>> ListAsync(
            TenantScope scope, bool includeInactive, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StoreRecord>>(new[]
            {
                new StoreRecord(Store, Tenant, "S1", "28 May filialı", "Kompas", null, "UTC", true),
            }.Concat(_extra).ToList());

        public Task<StoreRecord?> GetByIdAsync(TenantScope s, Guid id, CancellationToken ct = default) =>
            Task.FromResult<StoreRecord?>(null);
        public Task<Guid?> FindIdByCodeAsync(TenantScope s, string code, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(null);
        public Task InsertAsync(TenantScope s, StoreRecord store, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateAsync(TenantScope s, StoreRecord store, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetActiveAsync(TenantScope s, Guid id, bool active, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> ListTimezonesAsync(TenantScope s, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    /// <summary>Domen tərəfin EFFEKTİV icazə görünüşü — UI-dakından fərqli ola bilər.</summary>
    private sealed class Permissions : IPermissionService
    {
        private readonly HashSet<string> _keys;

        public Permissions(IReadOnlyCollection<Permission> granted) =>
            _keys = granted.Select(PermissionCatalog.DbKey).ToHashSet(StringComparer.Ordinal);

        public Task<bool> HasPermissionAsync(Guid userId, string key, CancellationToken ct = default) =>
            Task.FromResult(_keys.Contains(key));

        // Bu ekranlar icazə VERMİR/almır — yalnız oxuyur.
        public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string key, CancellationToken ct = default) =>
            Task.FromResult(false);
        public Task GrantPermissionAsync(Guid actorId, Guid targetId, string key, CancellationToken ct = default) =>
            Task.CompletedTask;
        public Task RevokePermissionAsync(Guid actorId, Guid targetId, string key, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeActor : ICurrentActorContext
    {
        private readonly HashSet<Permission> _permissions;
        private readonly bool _rootWithoutTenant;

        public FakeActor(IReadOnlyCollection<Permission> permissions, bool rootWithoutTenant)
        {
            _permissions = permissions.ToHashSet();
            _rootWithoutTenant = rootWithoutTenant;
        }

        public Guid ActorId { get; set; } = Actor;
        public SystemRole ActorRole { get; set; } = SystemRole.HrAdmin;

        public TenantScope CurrentScope =>
            _rootWithoutTenant ? TenantScope.Root : TenantScope.ForTests(Tenant);

        /// <summary>Vendor Root sessiyasında şirkət seçilməyibsə Root qalır (fail-closed).</summary>
        public TenantScope ActingScope => CurrentScope;

        /// <summary>Filial səviyyəli aktor (menecer) üçün — defolt «bütün filiallar».</summary>
        public StoreScope? StoreScopeOverride { get; set; }
        public StoreScope CurrentStoreScope => StoreScopeOverride ?? StoreScope.AllStores(CurrentScope);
        public bool IsAuthenticated => true;

        public event EventHandler? AuthChanged { add { } remove { } }

        public void SetAuthenticatedActor(Guid id, SystemRole role, TenantScope scope, StoreScope storeScope) { }
        public void SignOut() { }

        // Fərdi grant/revoke burada yaşayır — `PermissionCatalog.DefaultsByRole` DEYİL.
        public bool HasPermission(Permission permission) => _permissions.Contains(permission);
        public void SetOverrides(IReadOnlySet<Permission> granted, IReadOnlySet<Permission> denied) { }
    }

    private sealed class Clock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((Now, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
#pragma warning restore CS0618
