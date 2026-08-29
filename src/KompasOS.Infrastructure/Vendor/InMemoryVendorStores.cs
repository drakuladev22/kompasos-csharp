using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// Dev/test üçün 4 vendor portunun in-memory implementasiyaları — Supabase Vendor DSN
/// təyin edilməyibsə DI bunlara düşür. Bütün 4 sinif thread-safe (ConcurrentDictionary).
/// <para>
/// <b>Niyə istehsalatda BU İSTİFADƏ EDİLMİR:</b> kill-switch dövriyyəsi vendor DB-nin
/// mərkəzi audit-inə bağlıdır — in-memory versiya process restart-də sıfırlanır. Yalnız
/// unit test-lər üçün.
/// </para>
/// </summary>
public static class InMemoryVendorStores
{
    public sealed class InMemorySubscriptionRepository : IVendorSubscriptionRepository
    {
        private readonly ConcurrentDictionary<Guid, TenantSubscription> _byTenant = new();
        private readonly ConcurrentDictionary<Guid, KillSwitchOrder> _orders = new();
        private readonly ConcurrentDictionary<Guid, UpdateBroadcast> _broadcasts = new();

        public Task<IReadOnlyList<TenantSubscription>> ListAllAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TenantSubscription>>(_byTenant.Values.ToArray());

        public Task<TenantSubscription?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(_byTenant.TryGetValue(tenantId, out var s) ? s : null);

        public Task SaveAsync(TenantSubscription subscription, CancellationToken ct = default)
        {
            _byTenant[subscription.TenantId] = subscription;
            return Task.CompletedTask;
        }

        public Task<KillSwitchOrder?> GetKillSwitchOrderAsync(Guid orderId, CancellationToken ct = default) =>
            Task.FromResult(_orders.TryGetValue(orderId, out var o) ? o : null);

        public Task SaveKillSwitchOrderAsync(KillSwitchOrder order, CancellationToken ct = default)
        {
            _orders[order.Id] = order;
            return Task.CompletedTask;
        }

        public Task SaveUpdateBroadcastAsync(UpdateBroadcast broadcast, CancellationToken ct = default)
        {
            _broadcasts[broadcast.Id] = broadcast;
            return Task.CompletedTask;
        }
    }

    public sealed class InMemoryTelemetryRepository : IVendorTelemetryRepository
    {
        private readonly ConcurrentBag<VendorTelemetry> _rows = new();
        public IReadOnlyCollection<VendorTelemetry> All => _rows;

        public Task WriteAsync(VendorTelemetry telemetry, CancellationToken ct = default)
        {
            _rows.Add(telemetry);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<VendorTelemetry>> QueryAsync(
            Guid tenantId, DateTimeOffset since, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VendorTelemetry>>(
                _rows.Where(t => t.TenantId == tenantId && t.PeriodStart >= since)
                     .OrderBy(t => t.PeriodStart).ToArray());

        public Task<IReadOnlyList<VendorTelemetry>> QueryAllTenantsAsync(
            DateTimeOffset since, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VendorTelemetry>>(
                _rows.Where(t => t.PeriodStart >= since)
                     .OrderBy(t => t.PeriodStart).ToArray());
    }

    /// <summary>Test client — hər çağırışa əvvəldən yerləşdirilmiş cavabı qaytarır.</summary>
    public sealed class InMemoryLicenseClient : IVendorLicenseClient
    {
        public VendorLicenseVerification? NextVerify { get; set; }
        public VendorBroadcastEnvelope? NextBroadcast { get; set; }
        public List<VendorTelemetry> Reported { get; } = new();

        public Task<VendorLicenseVerification> VerifyLicenseAsync(
            Guid tenantId, string licenseKey, CancellationToken ct = default) =>
            Task.FromResult(NextVerify ?? new VendorLicenseVerification(
                TenantSubscriptionStatus.Grace, DateTimeOffset.UtcNow.AddMinutes(2), 0));

        public Task ReportTelemetryAsync(VendorTelemetry telemetry, CancellationToken ct = default)
        {
            Reported.Add(telemetry);
            return Task.CompletedTask;
        }

        public Task<VendorBroadcastEnvelope> CheckForBroadcastAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(NextBroadcast ?? new VendorBroadcastEnvelope(null, false, null, null));
    }

    public sealed class InMemoryMasterAuthGuard : IMasterAuthGuard
    {
        private readonly ConcurrentDictionary<Guid, bool> _whitelist = new();

        public void Enroll(Guid actorId) => _whitelist[actorId] = true;
        public void Revoke(Guid actorId) => _whitelist.TryRemove(actorId, out _);

        public Task<bool> IsMasterActorAsync(Guid actorId, CancellationToken ct = default) =>
            Task.FromResult(_whitelist.TryGetValue(actorId, out var yes) && yes);
    }
}
