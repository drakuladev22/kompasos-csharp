using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Catalog;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.Fines;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 6 / Y-31 (UI yarısı) — manual cərimə ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>FineIssuanceUseCase.IssueManualAsync</c> tam yazılmışdı, lakin
/// produksiyada HEÇ BİR ÇAĞIRANI yox idi — operatorun gördüyü pozuntunu sistemə salmaq
/// üçün yol MÖVCUD DEYİLDİ.
/// </para>
/// </summary>
public class ManualFineIssueViewModelTests
{
    private static readonly Guid Store = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private static readonly Guid Employee = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid OtherCamera = Guid.Parse("dddddddd-0000-0000-0000-000000000004");
    private static readonly Guid HrAdmin = Guid.Parse("eeeeeeee-0000-0000-0000-000000000005");

    private sealed class Fixture : IDisposable
    {
        public string Dir { get; }
        public string PhotoPath { get; }
        public RecordingFineRepo Fines { get; } = new();
        public RecordingQueue Queue { get; }
        public StubCatalog Catalog { get; }
        public ManualFineIssueViewModel Vm { get; }
        public CurrentActorContext Actor { get; } = new();

        public Fixture(IPermissionService? permissions = null)
        {
            Dir = Path.Combine(Path.GetTempPath(), "kompasos-manual-fine", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            PhotoPath = Path.Combine(Dir, "sübut.jpg");
            File.WriteAllBytes(PhotoPath, new byte[] { 1, 2, 3 });

            Queue = new RecordingQueue();
            // Manual cərimənin məbləği kataloqdan gəlir — use case bu nüsxədən oxuyur,
            // test isə növü `Catalog.Types`-a qeyd edir (bax `FillValidForm`).
            Catalog = new StubCatalog();

#pragma warning disable CS0618 // test scope-u
            var tenant = TenantScope.ForTests(Guid.NewGuid());
#pragma warning restore CS0618
            var operatorId = Guid.NewGuid();
            Actor.SetAuthenticatedActor(
                operatorId, SystemRole.CameraOperator, tenant, StoreScope.SingleStore(tenant, Store));

            var clock = new FixedClock();
            var fines = new FineIssuanceUseCase(
                Fines, new NoopDispatcher(), clock, new NoopAudit(),
                permissions ?? new AllowAllPermissions(), Catalog, new OperatorOverSellers(operatorId));

            Vm = new ManualFineIssueViewModel(
                fines,
                new StubDirectory(() => Actor.ActorId),
                new CatalogManagementUseCase(Catalog, new AllowAllPermissions(), new NoopAudit()),
                new StubDriveScopeFactory(Queue),
                clock, Actor, NullLogger<ManualFineIssueViewModel>.Instance)
            {
                PickEvidenceFile = () => PhotoPath,
            };
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, recursive: true); } catch (IOException) { }
        }
    }

    private static void FillValidForm(Fixture f)
    {
        f.Vm.SelectedEmployee = new EmployeeSummary(Employee, "Test İşçi", SystemRole.Seller, "Satıcı", Store);

        // Mebleg KATALOQDAN gelir: nov kataloqa qeyd olunur, `SelectedFineType` teyin
        // olunanda `AmountText` avtomatik dolur. Evvel test burada `AmountText = "25"`
        // yazirdi — yeni SINIQ davranisi (operatorun sərbəst mebleyi) KILIDLEYIRDI.
        var type = new FineTypeCatalogItem(Guid.NewGuid(), Guid.NewGuid(), "Geyim", new Money(10m));
        f.Catalog.Types[type.Id] = type;
        f.Vm.SelectedFineType = type;

        f.Vm.SelectEvidenceCommand.Execute(null);
    }

    // ─────────────── validasiya ───────────────

    [Fact]
    public void Form_is_incomplete_until_every_required_field_is_filled()
    {
        using var f = new Fixture();
        Assert.False(f.Vm.CanIssue);

        FillValidForm(f);
        Assert.True(f.Vm.CanIssue);
    }

    /// <summary>
    /// Foto sübutu MƏCBURİDİR — onsuz cərimə sübutsuz pul kəsintisi olardı.
    /// </summary>
    [Fact]
    public void Fine_cannot_be_issued_without_photo_evidence()
    {
        using var f = new Fixture();
        f.Vm.SelectedEmployee = new EmployeeSummary(Employee, "Test", SystemRole.Seller, null, Store);
        f.Vm.SelectedFineType = new FineTypeCatalogItem(Guid.NewGuid(), Guid.NewGuid(), "Geyim", new Money(10m));

        Assert.False(f.Vm.CanIssue);
    }

    /// <summary>Sıfır cərimə audit sətrini mənasız, mənfi isə ödəniş edərdi.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("")]
    public void Non_positive_or_invalid_amounts_are_rejected(string amount)
    {
        using var f = new Fixture();
        FillValidForm(f);
        f.Vm.AmountText = amount;

        Assert.False(f.Vm.CanIssue);
    }

    [Theory]
    [InlineData("25", 25)]
    [InlineData("25.50", 25.5)]
    [InlineData("25,50", 25.5)]     // vergüllü giriş də qəbul olunur
    public void Amount_accepts_both_decimal_separators(string text, double expected)
    {
        using var f = new Fixture();
        f.Vm.AmountText = text;

        Assert.True(f.Vm.TryParseAmount(out var amount));
        Assert.Equal((decimal)expected, amount);
    }

    // ─────────────── göndəriş ───────────────

    /// <summary>
    /// ƏSAS AXIN: foto ƏVVƏLCƏ növbəyə düşür, sonra cərimə həmin açarla yazılır.
    /// Sıra vacibdir — cərimə sübut açarı olmadan yaradılmamalıdır.
    /// </summary>
    [Fact]
    public async Task Issuing_enqueues_the_photo_then_writes_the_fine_with_that_key()
    {
        using var f = new Fixture();
        FillValidForm(f);

        await f.Vm.IssueCommand.ExecuteAsync(null);

        var enqueued = Assert.Single(f.Queue.Enqueued);
        var fine = Assert.Single(f.Fines.Saved);
        Assert.Equal(enqueued, fine.PhotoEvidenceUrl);
        Assert.Equal(FineSource.ManualCamera, fine.Source);
        // KATALOQ mebleyi — operatorun yazdigi deyil (anti-fraud).
        Assert.Equal(new Money(10m), fine.Amount);
    }

    /// <summary>
    /// TAPINTI #3 — <b>idempotentlik açarı forma səviyyəsindədir, klik səviyyəsində yox.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> açar göndərmə anında <c>Guid.NewGuid()</c> ilə yaradılırdı, yəni
    /// HƏR cəhd yeni açarla gedirdi və <c>FindByIdempotencyKeyAsync</c> heç vaxt uyğunluq
    /// tapmırdı. Şəbəkə taymautundan sonra təkrar cəhd İKİNCİ cərimə yazırdı — D7
    /// zəmanətinin GUI yarısı faktiki olaraq ölü idi. <c>IsBusy</c> yalnız eyni prosesdəki
    /// ikiqat kliki tutur.
    /// </para>
    /// </summary>
    [Fact]
    public async Task The_idempotency_key_is_stable_across_retries_of_the_same_content()
    {
        using var f = new Fixture();
        FillValidForm(f);

        var before = f.Vm.SubmissionKey;
        await f.Vm.IssueCommand.ExecuteAsync(null);

        var fine = Assert.Single(f.Fines.Saved);
        Assert.Equal(before, fine.IdempotencyKey);
    }

    /// <summary>
    /// Məzmun DƏYİŞƏNDƏ açar yenilənir — əks halda operator xətadan sonra işçini düzəldib
    /// göndərsə, köhnə açar ƏVVƏLKİ cəriməni qaytarardı və ekran «yazıldı» deyərdi,
    /// halbuki düzəliş heç vaxt DB-yə getməzdi.
    /// </summary>
    [Fact]
    public void Changing_the_form_content_starts_a_new_submission_key()
    {
        using var f = new Fixture();
        FillValidForm(f);
        var first = f.Vm.SubmissionKey;

        f.Vm.SelectedEmployee = new EmployeeSummary(Guid.NewGuid(), "Başqa işçi", SystemRole.Seller, null, Store);

        Assert.NotEqual(first, f.Vm.SubmissionKey);
    }

    /// <summary>Uğurlu göndərişdən sonra da YENİ açar — növbəti cərimə ayrı sətirdir.</summary>
    [Fact]
    public async Task A_successful_issue_starts_a_new_submission_key()
    {
        using var f = new Fixture();
        FillValidForm(f);
        var used = f.Vm.SubmissionKey;

        await f.Vm.IssueCommand.ExecuteAsync(null);

        Assert.NotEqual(used, f.Vm.SubmissionKey);
    }

    /// <summary>Uğurdan sonra forma təmizlənir — növbəti pozuntu üçün hazır olsun.</summary>
    [Fact]
    public async Task Form_resets_after_a_successful_issue()
    {
        using var f = new Fixture();
        FillValidForm(f);

        await f.Vm.IssueCommand.ExecuteAsync(null);

        Assert.Null(f.Vm.SelectedEmployee);
        Assert.Null(f.Vm.EvidenceFilePath);
        Assert.Equal(string.Empty, f.Vm.AmountText);
        Assert.False(f.Vm.CanIssue);
    }

    /// <summary>
    /// F12 (canlı QA, 2026-09-26): əvvəl növ seçili qalır, məbləğ isə boşaldılırdı — eyni
    /// növü yenidən seçmək dəyişiklik sayılmadığı üçün məbləğ dolmurdu və düymə səbəbsiz
    /// sönük qalırdı. İndi növ də təmizlənir; nəticə mətni isə xam ID yox, adı daşıyır.
    /// </summary>
    [Fact]
    public async Task After_an_issue_the_type_is_cleared_and_the_result_names_the_employee()
    {
        using var f = new Fixture();
        FillValidForm(f);

        await f.Vm.IssueCommand.ExecuteAsync(null);

        Assert.Null(f.Vm.SelectedFineType);
        Assert.Contains("Test İşçi", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(f.Fines.Saved.Single().Id.ToString("N"), f.Vm.StatusMessage ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);

        // Növbəti cərimə: növ yenidən seçilən kimi məbləğ dolur və forma hazır olur.
        FillValidForm(f);
        Assert.True(f.Vm.CanIssue);
    }

    /// <summary>
    /// F11 (canlı QA, 2026-09-26): kamera nəzarətçisi siyahıda ÖZÜNÜ, HR-ı və digər
    /// nəzarətçini görürdü və özünə cərimə yaza bilmişdi. Görmək = səlahiyyət: siyahıda
    /// yalnız ondan CİDDİ aşağı pillə qalır.
    /// </summary>
    [Fact]
    public async Task The_list_shows_only_people_strictly_below_the_operator()
    {
        using var f = new Fixture();

        await f.Vm.LoadAsync();

        var ids = f.Vm.Employees.Select(e => e.Id).ToList();
        Assert.Equal(new[] { Employee }, ids);
    }

    /// <summary>Domen qatı: UI siyahısı yan keçilsə də özünə cərimə RƏDD olunur.</summary>
    [Fact]
    public async Task Fining_yourself_is_refused_by_the_domain()
    {
        using var f = new Fixture();
        FillValidForm(f);
        f.Vm.SelectedEmployee = new EmployeeSummary(f.Actor.ActorId, "Özüm", SystemRole.CameraOperator, "Kamera", Store);

        await f.Vm.IssueCommand.ExecuteAsync(null);

        Assert.Empty(f.Fines.Saved);
        Assert.Contains("Özünüzə cərimə yaza bilməzsiniz", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Domen qatı: eyni pillədəki nəzarətçiyə cərimə RƏDD olunur (strict hierarchy).</summary>
    [Fact]
    public async Task Fining_a_peer_is_refused_by_the_domain()
    {
        using var f = new Fixture();
        FillValidForm(f);
        f.Vm.SelectedEmployee = new EmployeeSummary(OtherCamera, "Digər Kamera", SystemRole.CameraOperator, "Kamera", Store);

        await f.Vm.IssueCommand.ExecuteAsync(null);

        Assert.Empty(f.Fines.Saved);
        Assert.Contains("aşağı vəzifədəki", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// Y-31 runtime qapısı: fərdi DENY override-ı olan aktor ekranı açsa da cərimə YAZA
    /// BİLMİR və səbəbi GÖRÜR (sükutlu uğursuzluq yoxdur).
    /// </summary>
    [Fact]
    public async Task Actor_without_the_permission_sees_the_reason_and_no_fine_is_written()
    {
        using var f = new Fixture(new DenyAllPermissions());
        FillValidForm(f);

        await f.Vm.IssueCommand.ExecuteAsync(null);

        Assert.Empty(f.Fines.Saved);
        Assert.Contains("can_issue_fines", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Yararsız foto növbəyə DÜŞMÜR və səbəb dərhal ekranda görünür.</summary>
    [Fact]
    public async Task Rejected_photo_shows_the_reason_and_writes_no_fine()
    {
        using var f = new Fixture();
        f.Queue.RejectWith = new EvidenceValidationException("Şəkil çox böyükdür.");
        FillValidForm(f);

        await f.Vm.IssueCommand.ExecuteAsync(null);

        Assert.Empty(f.Fines.Saved);
        Assert.Contains("çox böyükdür", f.Vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    // ─────────────────────────── qoşqular ─────────────────────────── //

    /// <summary>Yalnız cərimə növü siyahısını qaytaran minimal kataloq.</summary>
    private sealed class StubCatalog : ICatalogRepository
    {
        public Task<WorkMode?> GetWorkModeAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<WorkMode?>(null);
        public Task<IReadOnlyList<WorkMode>> ListWorkModesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<WorkMode>>(Array.Empty<WorkMode>());
        public Task SaveWorkModeAsync(WorkMode entry, CancellationToken ct = default) => Task.CompletedTask;

        /// <summary>
        /// Manual cerimenin mebleyi artiq KATALOQDAN gelir (anti-fraud) — use case bu
        /// metodla novu oxuyur. Evvel `null` qaytarirdi, yeni yoxlama umumiyyetle
        /// mumkun deyildi.
        /// </summary>
        public readonly Dictionary<Guid, FineTypeCatalogItem> Types = new();

        public Task<FineTypeCatalogItem?> GetFineTypeAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Types.TryGetValue(id, out var v) ? v : null);
        public Task<IReadOnlyList<FineTypeCatalogItem>> ListFineTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<FineTypeCatalogItem>>(new[]
            {
                new FineTypeCatalogItem(Guid.NewGuid(), tenantId, "Geyim qaydası", new Money(10m)),
            });
        public Task SaveFineTypeAsync(FineTypeCatalogItem entry, CancellationToken ct = default) => Task.CompletedTask;

        public Task<LeaveTypeCatalogItem?> GetLeaveTypeAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<LeaveTypeCatalogItem?>(null);
        public Task<IReadOnlyList<LeaveTypeCatalogItem>> ListLeaveTypesAsync(Guid tenantId, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<LeaveTypeCatalogItem>>(Array.Empty<LeaveTypeCatalogItem>());
        public Task SaveLeaveTypeAsync(LeaveTypeCatalogItem entry, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>Yalnız yükləmə növbəsini daşıyan Drive qrafı.</summary>
    private sealed class StubDriveScopeFactory : IDriveScopeFactory
    {
        private readonly IEvidenceUploadQueue _queue;
        public StubDriveScopeFactory(IEvidenceUploadQueue queue) => _queue = queue;
        public IDriveScope Create(TenantScope scope, Guid tenantId) => new QueueOnlyScope(scope, tenantId, _queue);
        public IDriveScope? CreateForCurrentTenant() => null;

        private sealed class QueueOnlyScope : IDriveScope
        {
            public QueueOnlyScope(TenantScope scope, Guid tenantId, IEvidenceUploadQueue queue)
            {
                Scope = scope;
                TenantId = tenantId;
                Queue = queue;
            }

            public TenantScope Scope { get; }
            public Guid TenantId { get; }
            public IEvidenceUploadQueue Queue { get; }
            public IDriveProviderFactory Providers => throw new NotSupportedException("test qoşqusu");
            public IMonthlyFineReportPublisher Reports => throw new NotSupportedException("test qoşqusu");
            public Task<UploadRunReport> RunUploadCycleAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
                => throw new NotSupportedException("test qoşqusu");
            public Task<QuotaCheckResult> CheckQuotaAsync(DateTimeOffset nowUtc, CancellationToken ct = default)
                => throw new NotSupportedException("test qoşqusu");
        }
    }

    private sealed class RecordingQueue : IEvidenceUploadQueue
    {
        public List<string> Enqueued { get; } = new();
        public Exception? RejectWith { get; set; }

        public Task<string> EnqueueAsync(
            Guid tenantId, UploadOwnerType ownerType, string ownerId, Guid storeId,
            string fileName, byte[] content, DateTimeOffset takenAtUtc, DateTimeOffset nowUtc,
            CancellationToken ct = default)
        {
            if (RejectWith is not null) throw RejectWith;
            var key = $"spool:{Guid.NewGuid():N}";
            Enqueued.Add(key);
            return Task.FromResult(key);
        }

        public Task<IReadOnlyList<PendingUpload>> ListPendingAsync(DateTimeOffset nowUtc, int limit = 20, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PendingUpload>>(Array.Empty<PendingUpload>());
        public Task<IReadOnlyList<PendingUpload>> ClaimPendingAsync(DateTimeOffset nowUtc, int limit = 20, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PendingUpload>>(Array.Empty<PendingUpload>());
        public Task ReleaseAsync(IReadOnlyList<string> entryIds, DateTimeOffset nowUtc, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<PendingUpload?> GetAsync(string entryId, CancellationToken ct = default)
            => Task.FromResult<PendingUpload?>(null);
        public Task<byte[]> ReadPlaintextAsync(PendingUpload item, CancellationToken ct = default)
            => Task.FromResult(Array.Empty<byte>());
        public Task MarkUploadedAsync(string entryId, StorageReference reference, DateTimeOffset nowUtc, bool deleteSpool = true, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<DateTimeOffset> MarkFailedAsync(string entryId, string error, DateTimeOffset nowUtc, CancellationToken ct = default)
            => Task.FromResult(nowUtc);
        public Task MarkRejectedAsync(string entryId, string error, DateTimeOffset nowUtc, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<DateTimeOffset> MarkLinkPendingAsync(string entryId, string error, DateTimeOffset nowUtc, CancellationToken ct = default)
            => Task.FromResult(nowUtc);
        public Task MarkLinkWrittenAsync(string entryId, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<IReadOnlyList<PendingUpload>> ClaimPendingLinksAsync(DateTimeOffset nowUtc, int limit = 20, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<PendingUpload>>(Array.Empty<PendingUpload>());
        public Task<bool> RequeueRejectedAsync(string entryId, DateTimeOffset nowUtc, CancellationToken ct = default)
            => Task.FromResult(false);
        public Task<int> PurgeUploadedAsync(DateTimeOffset olderThanUtc, CancellationToken ct = default)
            => Task.FromResult(0);
        public Task<IReadOnlyDictionary<UploadStatus, int>> GetCountsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<UploadStatus, int>>(new Dictionary<UploadStatus, int>());
    }

    /// <summary>Filialda satıcı, operatorun ÖZÜ, digər nəzarətçi və HR var — siyahı süzgəci
    /// üçün (canlı QA-dakı tərkib).</summary>
    private sealed class StubDirectory : IEmployeeDirectory
    {
        private readonly Func<Guid> _self;
        public StubDirectory(Func<Guid> self) => _self = self;

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EmployeeSummary>>(Array.Empty<EmployeeSummary>());

        public Task<IReadOnlyList<EmployeeSummary>> ListActiveByStoreAsync(
            TenantScope scope, Guid storeId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EmployeeSummary>>(new[]
            {
                new EmployeeSummary(Employee, "Test İşçi", SystemRole.Seller, "Satıcı", storeId),
                new EmployeeSummary(_self(), "QA Kamera", SystemRole.CameraOperator, "Kamera", storeId),
                new EmployeeSummary(OtherCamera, "Digər Kamera", SystemRole.CameraOperator, "Kamera", storeId),
                new EmployeeSummary(HrAdmin, "QA HR", SystemRole.HrAdmin, "HR", storeId),
            });
    }

    /// <summary>Rol cədvəli: operator kamera nəzarətçisidir, <see cref="OtherCamera"/> da;
    /// <see cref="HrAdmin"/> HR-dır; qalan hər kəs satıcıdır.</summary>
    private sealed class OperatorOverSellers : IPosThresholdRoleLookup
    {
        private readonly Guid _operator;
        public OperatorOverSellers(Guid operatorId) => _operator = operatorId;

        public Task<SystemRole?> GetRoleAsync(Guid employeeId, CancellationToken ct = default) =>
            Task.FromResult<SystemRole?>(
                employeeId == _operator || employeeId == OtherCamera ? SystemRole.CameraOperator
                : employeeId == HrAdmin ? SystemRole.HrAdmin
                : SystemRole.Seller);
    }

    private sealed class RecordingFineRepo : IFineRepository
    {
        public List<Fine> Saved { get; } = new();
        public Task<Fine?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<Fine?> FindByIdempotencyKeyAsync(Guid t, Guid k, CancellationToken ct = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> ListPendingReviewAsync(Guid t, Guid s, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Fine>>(Array.Empty<Fine>());
        public Task SaveAsync(Fine fine, CancellationToken ct = default)
        {
            Saved.Add(fine);
            return Task.CompletedTask;
        }
    }

    private sealed class NoopDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero), TimeTrustLevel.ServerVerified));
    }

    private sealed class AllowAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class DenyAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.FromResult(false);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default) => Task.CompletedTask;
    }
}
