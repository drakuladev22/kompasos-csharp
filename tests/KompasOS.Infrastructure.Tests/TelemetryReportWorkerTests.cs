using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Application.Vendor;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Vendor;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using KompasOS.Infrastructure.Vendor;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// #19 — TELEMETRİYA HESABATININ ÜÇ QAYDASI.
///
/// <para>
/// <b>Nə sınmışdı:</b> use-case, anbar və vendor paneli hazır idi, lakin <c>ReportAsync</c>-i
/// çağıran heç nə yox idi — panel həmişə boş qalırdı. Halqa əlavə olunanda üç səhv asanlıqla
/// yarana bilər: (1) natamam BUGÜNÜ göndərmək, (2) eyni günü təkrar göndərmək, (3) rədd
/// edilmiş cəhddən sonra günü «göndərilmiş» saymaq. Hər üçü burada kilidlənir.
/// </para>
/// </summary>
public sealed class TelemetryReportWorkerTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Server saatı: 2026-03-10 09:00 UTC → hesabat günü 2026-03-09 olmalıdır.</summary>
    private static readonly DateTimeOffset Now = new(2026, 3, 10, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Pəncərə_DÜNƏNdir_və_yarı_açıqdır()
    {
        var metrics = new RecordingMetrics();
        var worker = Build(metrics, out _);

        var result = await worker.RunOnceAsync(CancellationToken.None);

        Assert.Equal(TelemetryTickResult.Reported, result);

        // Natamam bugün GÖNDƏRİLMİR — əks halda hər tikdə artan rəqəmlər yazılardı və
        // qrafik günün saatından asılı olardı.
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 0, 0, 0, TimeSpan.Zero), metrics.LastStart);

        // Sərhəd yarı-açıqdır: 10-u SIFIR anı daxil deyil, yəni sərhəd günü iki ardıcıl
        // hesabatda təkrarlanmır.
        Assert.Equal(new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero), metrics.LastEnd);
    }

    [Fact]
    public async Task Eyni_gün_ikinci_dəfə_GÖNDƏRİLMİR()
    {
        var worker = Build(new RecordingMetrics(), out var repo);

        Assert.Equal(TelemetryTickResult.Reported, await worker.RunOnceAsync(CancellationToken.None));
        Assert.Equal(TelemetryTickResult.AlreadyReported, await worker.RunOnceAsync(CancellationToken.None));

        // Anbara YALNIZ bir sətir düşdü — tik 6 saatlıqdır, gün ərzində dörd dəfə işləyir.
        Assert.Single(repo.Written);
    }

    [Fact]
    public async Task Rədd_edilmiş_cəhd_günü_MÖHÜRLƏMİR()
    {
        // Doğrulanmamış saat → use-case `UntrustedClock` qaytarır və heç nə yazmır.
        var worker = Build(new RecordingMetrics(), out var repo, trust: TimeTrustLevel.Untrusted);

        Assert.Equal(TelemetryTickResult.Rejected, await worker.RunOnceAsync(CancellationToken.None));
        Assert.Empty(repo.Written);

        // ƏSAS ZƏMANƏT: möhür qoyulmadığı üçün növbəti tik EYNİ günü yenidən sınayır.
        // Möhür qoyulsaydı, o günün telemetriyası əbədi itərdi.
        Assert.Equal(TelemetryTickResult.Rejected, await worker.RunOnceAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Kirayəçi_yoxdursa_hesabat_hazırlanmır()
    {
        var metrics = new RecordingMetrics();
        var worker = Build(metrics, out var repo, noTenant: true);

        // Login gözlənilir və ya Root sessiyadır — bu, XƏTA deyil.
        Assert.Equal(TelemetryTickResult.NoTenant, await worker.RunOnceAsync(CancellationToken.None));
        Assert.Empty(repo.Written);
        Assert.Null(metrics.LastStart);
    }

    // ─────────────────────────── qoşqular ───────────────────────────

    /// <param name="noTenant">
    /// <c>true</c> → ambient kontekst boşdur (login gözlənilir və ya Root sessiya).
    /// AYRICA bayraqdır, <c>Guid?</c> DEYİL: <c>null</c> həm «defolt işlət», həm «boş qoy»
    /// kimi oxuna bilərdi və çağırış yeri iki mənalı olardı.
    /// </param>
    private static TelemetryReportWorker Build(
        RecordingMetrics metrics, out RecordingTelemetryRepo repo,
        TimeTrustLevel trust = TimeTrustLevel.ServerVerified,
        bool noTenant = false)
    {
        repo = new RecordingTelemetryRepo();
        var useCase = new VendorTelemetryUseCase(
            repo, new NoopLicenseClient(), new StaticClock(Now, trust), new NoopAudit());

        return new TelemetryReportWorker(
            useCase, metrics,
            new StaticAmbient(Tenant, explicitNull: noTenant),
            new StaticClock(Now, trust),
            NullLogger<TelemetryReportWorker>.Instance);
    }

    private sealed class StaticAmbient : IAmbientTenantContext
    {
        private readonly AmbientTenant? _current;

        public StaticAmbient(Guid tenantId, bool explicitNull)
        {
            _current = explicitNull
                ? null
                : new AmbientTenant(TenantScope.Create(tenantId), tenantId);
        }

        public AmbientTenant? Current => _current;
        public string UnavailableReasonAz => "Test qoşqusu: kirayəçi təyin edilməyib.";
    }

    private sealed class RecordingMetrics : ITelemetryMetricsSource
    {
        public DateTimeOffset? LastStart { get; private set; }
        public DateTimeOffset? LastEnd { get; private set; }

        public Task<TelemetryMetrics> CollectAsync(
            TenantScope scope, DateTimeOffset periodStart, DateTimeOffset periodEnd,
            CancellationToken ct = default)
        {
            LastStart = periodStart;
            LastEnd = periodEnd;
            return Task.FromResult(new TelemetryMetrics(5, 2, 1, 0, "1.0.0-test"));
        }
    }

    private sealed class RecordingTelemetryRepo : IVendorTelemetryRepository
    {
        public List<VendorTelemetry> Written { get; } = new();

        public Task WriteAsync(VendorTelemetry telemetry, CancellationToken ct = default)
        {
            Written.Add(telemetry);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<VendorTelemetry>> QueryAsync(
            Guid tenantId, DateTimeOffset since, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VendorTelemetry>>(Written);

        public Task<IReadOnlyList<VendorTelemetry>> QueryAllTenantsAsync(
            DateTimeOffset since, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<VendorTelemetry>>(Written);
    }

    private sealed class NoopLicenseClient : IVendorLicenseClient
    {
        public Task<VendorLicenseVerification> VerifyLicenseAsync(
            Guid tenantId, string licenseKey, CancellationToken ct = default) =>
            throw new NotSupportedException("Bu testdə lisenziya yoxlaması çağırılmır.");

        public Task ReportTelemetryAsync(VendorTelemetry telemetry, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<VendorBroadcastEnvelope> CheckForBroadcastAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException("Bu testdə yayım yoxlanmır.");
    }

    private sealed class StaticClock : IServerClock
    {
        private readonly DateTimeOffset _now;
        private readonly TimeTrustLevel _trust;

        public StaticClock(DateTimeOffset now, TimeTrustLevel trust)
        {
            _now = now;
            _trust = trust;
        }

        public Task<(DateTimeOffset ServerTime, TimeTrustLevel Trust)> NowAsync(CancellationToken ct = default) =>
            Task.FromResult((_now, _trust));
    }

    private sealed class NoopAudit : IAuditLog
    {
        public Task WriteAsync(string action, Guid? actorId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
