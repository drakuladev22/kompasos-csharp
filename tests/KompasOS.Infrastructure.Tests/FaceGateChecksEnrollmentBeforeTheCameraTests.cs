using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.FaceControl;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Üz qapısı — canlı QA 2026-09-28 (real kamera + ONNX modelləri bu kompüterdə yüklüdür).
///
/// <para>
/// <b>Tapılanlar:</b> (1) etalon vektor kameradan SONRA oxunurdu — qeydiyyatsız işçi də kameraya
/// bağlı idi və kamera başqa pəncərədə açıq olanda girişi rədd olunurdu; (2) açılmayan etalon
/// (açar hər kompüterin özünündür) «qeydiyyat yoxdur» sayılırdı → NotApplicable → qapı sükutla
/// AÇIQ; (3) kadr gəlməyəndə işçiyə «kameraya düz baxın» deyilirdi.
/// </para>
///
/// <para>
/// Davranış testləri həqiqi modellərlə işləyir (<c>src/KompasOS.UI/Assets/models</c>, git-ə düşmür);
/// modellər yoxdursa erkən qayıdır. Sıra qaydası isə mənbə mətni ilə HƏR YERDƏ yoxlanır.
/// </para>
/// </summary>
public class FaceGateChecksEnrollmentBeforeTheCameraTests
{
    private static readonly TenantScope Scope = TenantScope.Create(Guid.Parse("0acfb881-e084-41f0-80cc-e7fc90950142"));

    /// <summary>Mövcud olmayan kamera indeksi — kadr heç vaxt gəlmir (başqa proqramın tutduğu kamera ilə eyni).</summary>
    private const int NoSuchCamera = 97;

    private static string ModelsDir() => Path.Combine(TestPaths.RepoRoot, "src", "KompasOS.UI", "Assets", "models");

    private static bool ModelsPresent() =>
        File.Exists(Path.Combine(ModelsDir(), "det_10g.onnx")) && File.Exists(Path.Combine(ModelsDir(), "w600k_r50.onnx"));

    [Fact]
    public void The_reference_is_read_before_the_camera_is_touched()
    {
        var code = File.ReadAllText(Path.Combine(
            TestPaths.RepoRoot, "src", "KompasOS.Infrastructure", "FaceControl", "FaceVerificationService.cs"));

        var reference = code.IndexOf("_state.GetReferenceEmbeddingAsync(", StringComparison.Ordinal);
        var camera = code.IndexOf("_camera.CaptureAsync(", StringComparison.Ordinal);

        Assert.True(reference > 0 && camera > 0, "hər iki çağırış faylda olmalıdır");
        Assert.True(reference < camera, "etalon kameradan ƏVVƏL oxunmalıdır — qeydiyyatsız işçi kameradan asılı olmamalıdır");
    }

    [Fact]
    public void An_unreadable_reference_is_not_the_same_as_no_enrollment()
    {
        var store = File.ReadAllText(Path.Combine(
            TestPaths.RepoRoot, "src", "KompasOS.Infrastructure", "Database", "SupabaseFaceEnrollmentStore.cs"));

        Assert.Contains("throw new FaceControl.FaceReferenceUnreadableException", store, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_employee_without_enrollment_passes_even_when_the_camera_gives_nothing()
    {
        if (!ModelsPresent()) return;
        await using var f = await Fixture.CreateAsync(new InMemoryFaceState());

        var r = await f.Service.VerifyAsync(Scope, Guid.NewGuid(), FaceGatePoint.Login);

        Assert.Equal(FaceGateOutcome.NotApplicable, r.Outcome);
    }

    [Fact]
    public async Task An_enrolled_employee_is_told_the_camera_gives_no_picture()
    {
        if (!ModelsPresent()) return;
        var state = new InMemoryFaceState();
        var employee = Guid.NewGuid();
        state.SetReference(employee, new float[512]);
        await using var f = await Fixture.CreateAsync(state);

        var r = await f.Service.VerifyAsync(Scope, employee, FaceGatePoint.Login);

        Assert.Equal(FaceGateOutcome.Retry, r.Outcome);
        Assert.Equal(FaceVerificationService.NoFrameReason, r.Reason);
    }

    [Fact]
    public async Task An_unreadable_reference_blocks_instead_of_letting_through()
    {
        if (!ModelsPresent()) return;
        await using var f = await Fixture.CreateAsync(new UnreadableReference());

        var r = await f.Service.VerifyAsync(Scope, Guid.NewGuid(), FaceGatePoint.Login);

        Assert.Equal(FaceGateOutcome.Blocked, r.Outcome);
        Assert.False(Core.UseCases.FaceControlUseCase.AllowsOperation(r.Outcome));
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly CameraManager _camera;
        private readonly FaceEncoder _encoder;
        private readonly AntiSpoofingService _anti;

        public FaceVerificationService Service { get; }

        private Fixture(IFaceState state)
        {
            _camera = new CameraManager(NullLogger<CameraManager>.Instance, NoSuchCamera);
            _encoder = new FaceEncoder(NullLogger<FaceEncoder>.Instance, ModelsDir());
            _anti = new AntiSpoofingService(NullLogger<AntiSpoofingService>.Instance, ModelsDir());
            Service = new FaceVerificationService(_camera, _encoder, _anti, state, new NoopAudit(),
                NullLogger<FaceVerificationService>.Instance);
        }

        public static Task<Fixture> CreateAsync(IFaceState state)
        {
            var f = new Fixture(state);
            Assert.True(f._encoder.IsReady, "modellər var, amma kodlayıcı hazır deyil — qoşqu səhvdir");
            return Task.FromResult(f);
        }

        public async ValueTask DisposeAsync()
        {
            await _camera.DisposeAsync();
            _encoder.Dispose();
            _anti.Dispose();
        }
    }

    private sealed class UnreadableReference : IFaceState
    {
        public Task<FaceStateSnapshot> GetAsync(Guid employeeId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new FaceStateSnapshot(0, 0, null));
        public Task<float[]?> GetReferenceEmbeddingAsync(Guid employeeId, CancellationToken cancellationToken = default) =>
            throw new FaceReferenceUnreadableException(employeeId, new InvalidOperationException("başqa kompüterin açarı"));
        public Task OnMatchAsync(Guid employeeId, double similarity, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<int> OnMismatchAsync(Guid employeeId, double similarity, CancellationToken cancellationToken = default) =>
            Task.FromResult(1);
    }

    private sealed class NoopAudit : Core.UseCases.IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
