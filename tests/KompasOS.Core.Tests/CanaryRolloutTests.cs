#pragma warning disable CS0618
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class CanaryRolloutTests
{
    [Fact]
    public async Task Publish_EmptyTargets_Throws()
    {
        var uc = new CanaryRolloutUseCase(new NoopStore(), new NoopAudit());
        await Assert.ThrowsAsync<InvalidOperationException>(() => uc.PublishAsync("v2", Array.Empty<Guid>(), Guid.NewGuid()));
    }

    [Fact]
    public async Task Publish_WithTenants_ReturnsId()
    {
        var uc = new CanaryRolloutUseCase(new NoopStore(), new NoopAudit());
        var id = await uc.PublishAsync("v2", new[] { Guid.NewGuid() }, Guid.NewGuid());
        Assert.NotEqual(Guid.Empty, id);
    }

    [Fact]
    public async Task Rollback_ShortReason_Rejected()
    {
        var uc = new CanaryRolloutUseCase(new NoopStore(), new NoopAudit());
        var ok = await uc.RollbackAsync(Guid.NewGuid(), "qısa", Guid.NewGuid());
        Assert.False(ok);
    }

    [Fact]
    public async Task Rollback_LongReason_Accepted()
    {
        var uc = new CanaryRolloutUseCase(new NoopStore(), new NoopAudit());
        var ok = await uc.RollbackAsync(Guid.NewGuid(), "Kritik xəta aşkarlandı, dərhal geri.", Guid.NewGuid());
        Assert.True(ok);
    }

    private sealed class NoopStore : IAppVersionStore
    {
        public Task<Guid> CreateAsync(string v, IReadOnlyCollection<Guid> t, CancellationToken ct = default) => Task.FromResult(Guid.NewGuid());
        public Task<bool> RollbackAsync(Guid id, CancellationToken ct = default) => Task.FromResult(true);
    }
    private sealed class NoopAudit : IAuditLog { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
