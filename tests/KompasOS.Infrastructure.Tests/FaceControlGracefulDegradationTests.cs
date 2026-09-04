using System;
using System.IO;
using System.Threading.Tasks;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.FaceControl;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SPEC Faza 3 FAZA 5 — modellər olmayanda "möhtəşəm deqradasiya":
/// çökmür, "kamera/model yoxdur" tipli məlumat qaytarır.
/// </summary>
public class FaceControlGracefulDegradationTests
{
    private static string EmptyModelsDir()
    {
        var d = Path.Combine(Path.GetTempPath(), $"kompasos-face-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void FaceEncoder_IsReady_False_WhenModelsMissing()
    {
        using var enc = new FaceEncoder(NullLogger<FaceEncoder>.Instance, EmptyModelsDir());
        Assert.False(enc.IsReady);
    }

    [Fact]
    public void AntiSpoofing_IsReady_False_WhenModelMissing()
    {
        using var svc = new AntiSpoofingService(NullLogger<AntiSpoofingService>.Instance, EmptyModelsDir());
        Assert.False(svc.IsReady);
    }

    /// <summary>
    /// TƏHLÜKƏSİZLİK REQRESSİYASI: bu test əvvəl model yüklənmədikdə
    /// <see cref="FaceGateOutcome.NotApplicable"/> gözləyirdi və beləliklə bir
    /// zəifliyi SABİTLƏŞDİRİRDİ — <c>FaceControlUseCase.AllowsOperation</c>
    /// <c>NotApplicable</c>-ı İCAZƏ sayır, yəni <c>arcface_r100.onnx</c> faylının
    /// adını dəyişmək üz nəzarətini bütövlükdə söndürürdü (heç bir xəbərdarlıq olmadan).
    /// <para>
    /// İndi model nasazlığı <see cref="FaceGateOutcome.Blocked"/> qaytarır (fail-closed).
    /// <c>NotApplicable</c> semantikası yalnız «bu işçiyə üz nəzarəti tətbiq olunmur»
    /// (enrollment yoxdur) halına saxlanılır — o hal ayrıca testlə örtülüdür.
    /// </para>
    /// </summary>
    [Fact]
    public async Task OnnxFaceControlService_Returns_Blocked_WhenModelsMissing()
    {
        var dir = EmptyModelsDir();
        await using var cam = new CameraManager(NullLogger<CameraManager>.Instance);
        using var enc = new FaceEncoder(NullLogger<FaceEncoder>.Instance, dir);
        using var anti = new AntiSpoofingService(NullLogger<AntiSpoofingService>.Instance, dir);
        var state = new InMemoryFaceState();
        var audit = new NoopAudit();
        var verify = new FaceVerificationService(cam, enc, anti, state, audit, NullLogger<FaceVerificationService>.Instance);
        var svc = new OnnxFaceControlService(verify, enc, NullLogger<OnnxFaceControlService>.Instance);

        Assert.False(svc.IsAvailable);
        var r = await svc.VerifyAsync(Guid.NewGuid(), FaceGatePoint.StepA);

        Assert.Equal(FaceGateOutcome.Blocked, r.Outcome);
        // Ən vacib təsdiq: model yoxdursa əməliyyat KEÇMƏMƏLİDİR.
        Assert.False(KompasOS.Core.UseCases.FaceControlUseCase.AllowsOperation(r.Outcome));
    }

    [Fact]
    public void CosineSimilarity_IdenticalVectors_ReturnsOne()
    {
        var v = new float[] { 0.1f, 0.2f, 0.3f, 0.4f };
        var sim = FaceEncoder.CosineSimilarity(v, v);
        Assert.True(Math.Abs(sim - 1.0) < 1e-6);
    }

    [Fact]
    public void CosineSimilarity_OrthogonalVectors_ReturnsZero()
    {
        var a = new float[] { 1f, 0f, 0f };
        var b = new float[] { 0f, 1f, 0f };
        var sim = FaceEncoder.CosineSimilarity(a, b);
        Assert.True(Math.Abs(sim) < 1e-6);
    }

    private sealed class NoopAudit : KompasOS.Core.UseCases.IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, System.Threading.CancellationToken ct = default) => Task.CompletedTask;
    }
}
