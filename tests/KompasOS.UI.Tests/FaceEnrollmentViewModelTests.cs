using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.FaceControl;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.UI.Services;
using KompasOS.UI.ViewModels.FaceControl;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

#pragma warning disable CS0618

namespace KompasOS.UI.Tests;

/// <summary>
/// FAZA 6 / Y-10 — üz qeydiyyatı ekranı.
///
/// <para>
/// <b>Nə sınmışdı:</b> üz nəzarəti faktiki olaraq mövcud deyildi — qeydiyyatı aparacaq
/// ekran yox idi, nəticə heç yerə yazılmırdı və <c>FACE_ENROLLMENT_GRACE_DAYS</c> heç bir
/// kod tərəfindən oxunmurdu.
/// </para>
/// </summary>
public class FaceEnrollmentViewModelTests
{
    private static readonly Guid Tenant = Guid.Parse("aaaaaaaa-9999-9999-9999-000000000010");
    private static readonly Guid Admin = Guid.Parse("bbbbbbbb-9999-9999-9999-000000000010");
    private static readonly Guid Worker = Guid.Parse("cccccccc-9999-9999-9999-000000000010");
    private static readonly Guid Store = Guid.Parse("dddddddd-9999-9999-9999-000000000010");
    private static readonly DateTimeOffset T0 = new(2026, 9, 4, 9, 0, 0, TimeSpan.Zero);

    private static (FaceEnrollmentViewModel Vm, RecordingWriter Writer, StubCapture Capture) Build(
        bool hasPermission = true,
        bool captureReady = true,
        bool listThrows = false,
        DateOnly? hireDate = null)
    {
        var directory = new StubDirectory(hireDate ?? new DateOnly(2026, 8, 1)) { Throws = listThrows };
        var writer = new RecordingWriter();
        var capture = new StubCapture { IsReadyValue = captureReady };

        var useCase = new FaceEnrollmentUseCase(
            capture, writer, directory, new AllowAllPermissions(),
            new DefaultOnlySystemLimits(), new FixedClock(), new NoopAudit());

        var actor = new CurrentActorContext();
        var scope = TenantScope.ForTests(Tenant);
        actor.SetAuthenticatedActor(Admin, SystemRole.HrAdmin, scope, StoreScope.AllStores(scope));
        if (!hasPermission)
            actor.SetOverrides(
                new HashSet<Permission>(),
                new HashSet<Permission> { Permission.CanManageEmployees });

        var vm = new FaceEnrollmentViewModel(
            useCase, directory, capture, actor, NullLogger<FaceEnrollmentViewModel>.Instance);
        return (vm, writer, capture);
    }

    // ─────────────── yükləmə ───────────────

    /// <summary>
    /// Qeydiyyatsız işçi möhləti ilə birlikdə görünür. Möhlət sayğacı ViewModel-də
    /// hesablanmır — use case-dən gəlir ki, eyni qayda iki yerdə yaşamasın.
    /// </summary>
    [Fact]
    public async Task Unenrolled_employees_are_listed_with_their_deadline()
    {
        var (vm, _, _) = Build(hireDate: new DateOnly(2026, 9, 1));

        await vm.LoadAsync();

        var row = Assert.Single(vm.Unenrolled);
        Assert.Equal("Test İşçi", row.FullName);
        Assert.Equal(new DateOnly(2026, 9, 8), row.Grace.Deadline);   // 1 sen + 7 gün
    }

    /// <summary>
    /// Oxu xətası SÜKUTLA boş siyahıya çevrilmir: boş siyahı «hamının qeydiyyatı var»
    /// kimi oxunur və üz nəzarətinin faktiki söndüyünü gizlədərdi.
    /// </summary>
    [Fact]
    public async Task Read_failure_is_surfaced_instead_of_an_empty_list()
    {
        var (vm, _, _) = Build(listThrows: true);

        await vm.LoadAsync();

        Assert.Empty(vm.Unenrolled);
        Assert.Contains("oxunmadı", vm.StatusMessage!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Kamera/model hazır deyilsə səbəb AÇIQ yazılır və düymə sönür — operator boş yerə
    /// düyməni basıb «alınmadı» mesajı almamalıdır.
    /// </summary>
    [Fact]
    public async Task Unready_camera_disables_the_button_and_says_why()
    {
        var (vm, _, _) = Build(captureReady: false);

        await vm.LoadAsync();

        Assert.False(vm.CanStartEnrollment);
        Assert.Contains("hazır deyil", vm.StatusMessage!, StringComparison.Ordinal);
    }

    // ─────────────── qeydiyyat ───────────────

    /// <summary>
    /// TAM AXIN: kadr al → təsdiqlə → vektor yazılır.
    /// </summary>
    [Fact]
    public async Task Confirming_the_captured_frame_persists_the_vector()
    {
        var (vm, writer, _) = Build();
        await vm.LoadAsync();
        vm.Selected = vm.Unenrolled[0];

        await vm.CaptureCommand.ExecuteAsync(null);
        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.True(writer.Saved.ContainsKey(Worker));
        Assert.Contains("tamamlandı", vm.StatusMessage!, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>ƏN VACİB ZƏMANƏT.</b> Kadr alındı — HƏLƏ HEÇ NƏ YAZILMAYIB.
    ///
    /// <para>
    /// Əvvəl bu iki addım BİR idi: operator düyməni basır, vektor dərhal bazaya düşürdü
    /// və kimin üzünün yazıldığı heç vaxt görünmürdü. Etalon vektor geri qaytarıla bilmir,
    /// ona görə yoxlama YAZIDAN ƏVVƏL olmalıdır.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Capturing_alone_writes_nothing()
    {
        var (vm, writer, capture) = Build();
        await vm.LoadAsync();
        vm.Selected = vm.Unenrolled[0];

        await vm.CaptureCommand.ExecuteAsync(null);

        Assert.Equal(1, capture.Calls);          // kamera işlədi
        Assert.Empty(writer.Saved);              // baza TOXUNULMADI
        Assert.True(vm.IsAwaitingConfirmation);
        Assert.NotNull(vm.ConfirmationPrompt);
    }

    /// <summary>«Ləğv et» — kadr atılır, baza toxunulmur.</summary>
    [Fact]
    public async Task Discarding_the_capture_writes_nothing()
    {
        var (vm, writer, _) = Build();
        await vm.LoadAsync();
        vm.Selected = vm.Unenrolled[0];

        await vm.CaptureCommand.ExecuteAsync(null);
        vm.DiscardCommand.Execute(null);

        Assert.False(vm.IsAwaitingConfirmation);
        Assert.Null(vm.CapturedFrame);
        Assert.Empty(writer.Saved);
    }

    /// <summary>
    /// Təsdiqsiz yazı YOLU YOXDUR: kadr alınmadan «Təsdiqlə» heç nə etmir.
    /// </summary>
    [Fact]
    public async Task Confirming_without_a_capture_writes_nothing()
    {
        var (vm, writer, _) = Build();
        await vm.LoadAsync();
        vm.Selected = vm.Unenrolled[0];

        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.Empty(writer.Saved);
        Assert.Contains("Kadr al", vm.StatusMessage!, StringComparison.Ordinal);
    }

    /// <summary>
    /// İŞÇİ DƏYİŞDİ — gözləyən kadr ATILIR.
    ///
    /// <para>
    /// Bu olmasaydı operator A üçün kadr alıb, siyahıda B-ni seçib «Təsdiqlə» basa
    /// bilərdi: B-nin sətrinə A-nın üzü yazılardı və heç nə bunu göstərməzdi.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Changing_the_selected_employee_discards_the_pending_capture()
    {
        var (vm, writer, _) = Build();
        await vm.LoadAsync();
        vm.Selected = vm.Unenrolled[0];
        await vm.CaptureCommand.ExecuteAsync(null);

        vm.Selected = null;                       // seçim dəyişdi
        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.False(vm.IsAwaitingConfirmation);
        Assert.Empty(writer.Saved);
    }

    /// <summary>Seçim olmadan kamera işə DÜŞMÜR.</summary>
    [Fact]
    public async Task Nothing_happens_without_a_selection()
    {
        var (vm, writer, capture) = Build();
        await vm.LoadAsync();

        await vm.CaptureCommand.ExecuteAsync(null);

        Assert.Equal(0, capture.Calls);
        Assert.Empty(writer.Saved);
    }

    /// <summary>
    /// «Görmək = səlahiyyət»: flag olmayanda panel gizlənir (XAML `Visibility`-si buna
    /// bağlıdır) VƏ runtime-da əməliyyat bloklanır — fərdi DENY override ekran açıq
    /// qalarkən qüvvəyə minə bilər.
    /// </summary>
    [Fact]
    public async Task Without_the_permission_the_enrollment_is_blocked_at_runtime_too()
    {
        var (vm, writer, capture) = Build(hasPermission: false);
        await vm.LoadAsync();
        vm.Selected = vm.Unenrolled[0];

        await vm.CaptureCommand.ExecuteAsync(null);

        Assert.False(vm.CanEnroll);
        Assert.Equal(0, capture.Calls);
        Assert.Empty(writer.Saved);
        Assert.Contains("səlahiyyət", vm.StatusMessage!, StringComparison.Ordinal);
    }

    /// <summary>
    /// Nəticə mətni siyahının yenilənməsindən SONRA da qalır — `LoadAsync` `StatusMessage`-i
    /// sıfırlayır, ona görə nəticə lokal saxlanılıb geri yazılır.
    /// </summary>
    [Fact]
    public async Task The_result_message_survives_the_refresh()
    {
        var (vm, _, _) = Build();
        await vm.LoadAsync();
        vm.Selected = vm.Unenrolled[0];

        await vm.CaptureCommand.ExecuteAsync(null);
        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.NotNull(vm.StatusMessage);
        Assert.Contains("Test İşçi", vm.StatusMessage!, StringComparison.Ordinal);
    }

    // ─────────────── qoşqu ───────────────

    private sealed class StubDirectory : IFaceEnrollmentDirectory
    {
        private readonly DateOnly _hireDate;
        public StubDirectory(DateOnly hireDate) => _hireDate = hireDate;
        public bool Throws { get; init; }

        public Task<IReadOnlyList<UnenrolledEmployee>> ListUnenrolledAsync(
            TenantScope scope, DateOnly? hiredBefore = null, int limit = 500, CancellationToken ct = default)
        {
            if (Throws) throw new InvalidOperationException("baza qoşulmayıb");
            return Task.FromResult<IReadOnlyList<UnenrolledEmployee>>(
                new[] { new UnenrolledEmployee(Worker, Store, "Test İşçi", _hireDate) });
        }

        public Task<IReadOnlyList<EnrolledEmployee>> ListEnrolledAsync(
            TenantScope scope, int limit = 500, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<EnrolledEmployee>>(Array.Empty<EnrolledEmployee>());
    }

    private sealed class StubCapture : IFaceCaptureService
    {
        public bool IsReadyValue { get; set; } = true;
        public int Calls { get; private set; }
        public bool IsReady => IsReadyValue;

        public Task<FaceCaptureResult> CaptureEnrollmentAsync(Guid employeeId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new FaceCaptureResult(new float[512], LivenessScore: 0.95));
        }
    }

    private sealed class RecordingWriter : IFaceEnrollmentWriter
    {
        public Dictionary<Guid, float[]> Saved { get; } = new();

        public Task SaveAsync(TenantScope scope, Guid employeeId, float[] embedding,
            DateTimeOffset enrolledAt, CancellationToken ct = default)
        { Saved[employeeId] = embedding; return Task.CompletedTask; }

        public Task<DateTimeOffset?> GetEnrolledAtAsync(
            TenantScope scope, Guid employeeId, CancellationToken ct = default)
            => Task.FromResult<DateTimeOffset?>(null);
    }

    private sealed class AllowAllPermissions : IPermissionService
    {
        public Task<bool> HasPermissionAsync(Guid u, string k, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task<bool> CanGrantAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task GrantPermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RevokePermissionAsync(Guid a, Guid t, string k, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class FixedClock : IServerClock
    {
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default)
            => Task.FromResult((T0, TimeTrustLevel.ServerVerified));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? subjectId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}

#pragma warning restore CS0618
