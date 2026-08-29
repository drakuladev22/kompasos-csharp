using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using IServerClock = KompasOS.Core.UseCases.IServerClock;
using IAuditLog = KompasOS.Core.UseCases.IAuditLog;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>SPEC bölmə 8 — <see cref="VendorTelemetryUseCase"/> invariantları:
/// aqreqasiya edilmiş int-only sayğaclar, untrusted clock rədd, yerli DB + klient hər ikisinə yazı.</summary>
public class VendorTelemetryUseCaseTests
{
    private static readonly Guid Tenant = new("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Untrusted_Clock_Blocks_Report()
    {
        var repo = new RecordingRepo();
        var client = new RecordingClient();
        var uc = new VendorTelemetryUseCase(repo, client,
            new FixedClock(T0, TimeTrustLevel.Untrusted), new NoopAudit());

        var r = await uc.ReportAsync(Tenant, T0, T0.AddHours(24), 5, 2, 0, 0, "1.0.0");
        Assert.Equal(VendorTelemetryOutcome.UntrustedClock, r.Outcome);
        Assert.Empty(repo.Written);
        Assert.Empty(client.Sent);
    }

    [Fact]
    public async Task Invalid_Period_Returns_InvalidPeriod()
    {
        var uc = new VendorTelemetryUseCase(new RecordingRepo(), new RecordingClient(),
            new FixedClock(T0, TimeTrustLevel.ServerVerified), new NoopAudit());

        var r = await uc.ReportAsync(Tenant, T0, T0.AddMinutes(30), 5, 2, 0, 0, "1.0.0");
        Assert.Equal(VendorTelemetryOutcome.InvalidPeriod, r.Outcome);
    }

    [Fact]
    public async Task Successful_Report_Writes_Local_And_Sends_To_Client()
    {
        var repo = new RecordingRepo();
        var client = new RecordingClient();
        var audit = new RecordingAudit();
        var uc = new VendorTelemetryUseCase(repo, client,
            new FixedClock(T0, TimeTrustLevel.ServerVerified), audit);

        var r = await uc.ReportAsync(Tenant, T0, T0.AddHours(24), 5, 2, 1, 0, "1.0.0");

        Assert.Equal(VendorTelemetryOutcome.Ok, r.Outcome);
        Assert.NotNull(r.Telemetry);
        Assert.Single(repo.Written);
        Assert.Single(client.Sent);
        Assert.Contains(audit.Actions, a => a.StartsWith("vendor.telemetry.sent"));
    }

    [Fact]
    public async Task Client_Failure_Propagates()
    {
        // Klient throw etsə istisna udulmur — telemetriya yolu "unut və davam et" DEYİL.
        var repo = new RecordingRepo();
        var uc = new VendorTelemetryUseCase(repo, new FailingClient(),
            new FixedClock(T0, TimeTrustLevel.ServerVerified), new NoopAudit());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uc.ReportAsync(Tenant, T0, T0.AddHours(24), 5, 2, 0, 0, "1.0.0"));
    }

    // ─────────────────────────── köməkçilər ─────────────────────────── //

    private sealed class RecordingRepo : IVendorTelemetryRepository
    {
        public readonly List<VendorTelemetry> Written = new();
        public Task WriteAsync(VendorTelemetry t, CancellationToken ct = default) { Written.Add(t); return Task.CompletedTask; }
        public Task<IReadOnlyList<VendorTelemetry>> QueryAsync(Guid tenantId, DateTimeOffset since, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VendorTelemetry>>(Written);
        public Task<IReadOnlyList<VendorTelemetry>> QueryAllTenantsAsync(DateTimeOffset since, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VendorTelemetry>>(Written);
    }

    private sealed class RecordingClient : IVendorLicenseClient
    {
        public readonly List<VendorTelemetry> Sent = new();
        public Task<VendorLicenseVerification> VerifyLicenseAsync(Guid tenantId, string key, CancellationToken ct = default) =>
            Task.FromResult(new VendorLicenseVerification(TenantSubscriptionStatus.Active, T0.AddDays(30), 7));
        public Task ReportTelemetryAsync(VendorTelemetry t, CancellationToken ct = default) { Sent.Add(t); return Task.CompletedTask; }
        public Task<VendorBroadcastEnvelope> CheckForBroadcastAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(new VendorBroadcastEnvelope(null, false, null, null));
    }

    private sealed class FailingClient : IVendorLicenseClient
    {
        public Task<VendorLicenseVerification> VerifyLicenseAsync(Guid tenantId, string key, CancellationToken ct = default) =>
            throw new InvalidOperationException("Vendor server əlçatmazdır.");
        public Task ReportTelemetryAsync(VendorTelemetry t, CancellationToken ct = default) =>
            throw new InvalidOperationException("Vendor server əlçatmazdır.");
        public Task<VendorBroadcastEnvelope> CheckForBroadcastAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new InvalidOperationException("Vendor server əlçatmazdır.");
    }

    private sealed class FixedClock : IServerClock
    {
        private readonly DateTimeOffset _t;
        private readonly TimeTrustLevel _trust;
        public FixedClock(DateTimeOffset t, TimeTrustLevel trust) { _t = t; _trust = trust; }
        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_t, _trust));
    }

    private sealed class RecordingAudit : IAuditLog
    {
        public readonly List<string> Actions = new();
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) { Actions.Add(a); return Task.CompletedTask; }
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string a, Guid? s, CancellationToken ct = default) => Task.CompletedTask;
    }
}
