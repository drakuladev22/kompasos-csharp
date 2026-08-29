#pragma warning disable CS0618
using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

public class PayslipUseCaseTests
{
    [Fact]
    public async Task RenderMonthly_CallsData_And_Renderer()
    {
        var data = new StaticData(new PayslipData(Guid.NewGuid(), "T", "S", 2026, 1, 100, 10, 5, 2, 113, Array.Empty<PayslipLineItem>()));
        var renderer = new StaticRenderer(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D });
        var audit = new NoopAudit();
        var uc = new PayslipUseCase(data, renderer, audit);
        var bytes = await uc.RenderMonthlyAsync(Guid.NewGuid(), 2026, 1);
        Assert.Equal(5, bytes.Length);
        Assert.Equal(0x25, bytes[0]); // %
    }

    private sealed class StaticData : IPayslipDataStore
    {
        private readonly PayslipData _d;
        public StaticData(PayslipData d) => _d = d;
        public Task<PayslipData> GetMonthlyAsync(Guid e, int y, int m, CancellationToken ct = default) => Task.FromResult(_d);
    }
    private sealed class StaticRenderer : IPayslipRenderer
    {
        private readonly byte[] _bytes;
        public StaticRenderer(byte[] b) => _bytes = b;
        public Task<byte[]> RenderAsync(PayslipData d, CancellationToken ct = default) => Task.FromResult(_bytes);
    }
    private sealed class NoopAudit : IAuditLog { public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask; }
}
