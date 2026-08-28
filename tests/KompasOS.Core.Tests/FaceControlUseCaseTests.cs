using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class FaceControlUseCaseTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Camera_Unavailable_Yields_Manual_Approval_Not_Silent_Passthrough()
    {
        var (uc, audit) = Build(new StubFace(available: false));
        var d = await uc.VerifyAsync(User, FaceGatePoint.StepA);
        Assert.Equal(FaceGateOutcome.ManualApprovalRequired, d.Outcome);
        Assert.False(d.AllowsOperation);
        Assert.Contains(audit.Written, e => e.Action.Contains("camera_unavailable"));
    }

    [Fact]
    public async Task Untrusted_Clock_Yields_Manual_Approval()
    {
        var uc = new FaceControlUseCase(new StubFace(available: true), new StubClock(T0, TimeTrustLevel.Untrusted), new StubAudit());
        var d = await uc.VerifyAsync(User, FaceGatePoint.Login);
        Assert.Equal(FaceGateOutcome.ManualApprovalRequired, d.Outcome);
    }

    [Fact]
    public async Task Allowed_Decision_Allows_Operation()
    {
        var (uc, _) = Build(new StubFace(new FaceGateResult(FaceGateOutcome.Allowed, 0.95, null)));
        var d = await uc.VerifyAsync(User, FaceGatePoint.Step1);
        Assert.Equal(FaceGateOutcome.Allowed, d.Outcome);
        Assert.True(d.AllowsOperation);
    }

    [Fact]
    public async Task Low_Score_Downgrades_To_AllowedLowConfidence_But_Still_Passes()
    {
        var (uc, _) = Build(new StubFace(new FaceGateResult(FaceGateOutcome.Allowed, 0.50, null)));
        var d = await uc.VerifyAsync(User, FaceGatePoint.Step1, lowConfidenceThresholdOverride: 0.70);
        Assert.Equal(FaceGateOutcome.AllowedLowConfidence, d.Outcome);
        Assert.True(d.AllowsOperation);
    }

    [Fact]
    public async Task Blocked_Does_Not_Allow_Operation()
    {
        var (uc, _) = Build(new StubFace(new FaceGateResult(FaceGateOutcome.Blocked, 0.2, "mismatch")));
        var d = await uc.VerifyAsync(User, FaceGatePoint.Login);
        Assert.False(d.AllowsOperation);
    }

    [Fact]
    public async Task Locked_Outcome_Preserved_And_Audited()
    {
        var (uc, audit) = Build(new StubFace(new FaceGateResult(FaceGateOutcome.Locked, 0.0, null)));
        var d = await uc.VerifyAsync(User, FaceGatePoint.Login);
        Assert.Equal(FaceGateOutcome.Locked, d.Outcome);
        Assert.Contains(audit.Written, e => e.Action.Contains("Locked"));
    }

    [Fact]
    public async Task NotApplicable_Allows_Operation_Silently()
    {
        // Modul söndürülüb və ya mağaza pilot əhatəsindən kənardadır.
        var (uc, _) = Build(new StubFace(new FaceGateResult(FaceGateOutcome.NotApplicable, 0.0, null)));
        var d = await uc.VerifyAsync(User, FaceGatePoint.StepA);
        Assert.True(d.AllowsOperation);
    }

    [Fact]
    public async Task DualControl_Required_Blocks_Auto_Passthrough()
    {
        var (uc, _) = Build(new StubFace(new FaceGateResult(FaceGateOutcome.DualControlRequired, 0.6, "exempt")));
        var d = await uc.VerifyAsync(User, FaceGatePoint.Login);
        Assert.False(d.AllowsOperation);
    }

    private static (FaceControlUseCase uc, StubAudit audit) Build(StubFace face)
    {
        var audit = new StubAudit();
        var uc = new FaceControlUseCase(face, new StubClock(T0), audit);
        return (uc, audit);
    }

    private sealed class StubFace : IFaceControlService
    {
        private readonly FaceGateResult _result;
        public StubFace(bool available = true) { IsAvailable = available; _result = new FaceGateResult(FaceGateOutcome.Allowed, 0.9, null); }
        public StubFace(FaceGateResult result) { IsAvailable = true; _result = result; }
        public bool IsAvailable { get; }
        public Task<FaceGateResult> VerifyAsync(Guid userId, FaceGatePoint point, CancellationToken ct = default) =>
            Task.FromResult(_result);
    }

    private sealed class StubClock : IServerClock
    {
        private readonly DateTimeOffset _t; private readonly TimeTrustLevel _trust;
        public StubClock(DateTimeOffset t, TimeTrustLevel trust = TimeTrustLevel.ServerVerified) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset, TimeTrustLevel)> NowAsync(CancellationToken ct = default) => Task.FromResult((_t, _trust));
    }

    private sealed class StubAudit : IAuditLog
    {
        public List<(string Action, Guid? Subject)> Written { get; } = new();
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default)
        { Written.Add((a, s)); return Task.CompletedTask; }
    }
}
