using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Integrations.OneC;
using KompasOS.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Y-41 — «ölü açarlar»: <c>DRIVE_*</c>, <c>ERP_REQUEST_TIMEOUT_SECONDS</c> canlı bazada VAR
/// idi, Root paneldə dəyişdirilirdi, lakin heç bir kod onları OXUMURDU. Administrator
/// taymautu artırırdı — heç nə dəyişmirdi.
///
/// <para>
/// Y-43-ün ikinci hissəsi (<c>one_c_connector_type</c>) də buradadır: açar mövcuddur
/// (<c>RootControlParameter</c> kataloqunda), lakin seçilməmiş halda seçici SÜKUTLA
/// <c>null</c> qaytarırdı.
/// </para>
/// </summary>
public class IntegrationLimitWiringTests
{
    // ─────────────────────────── Drive ───────────────────────────

    [Fact]
    public async Task Drive_options_come_from_system_limits()
    {
        var options = await SystemLimitsDriveApiOptions.LoadAsync(
            new FakeLimits(decimals: new() { [SystemLimitKey.DriveRequestTimeoutSeconds] = 12.5m },
                           ints: new() { [SystemLimitKey.DriveMaxRetries] = 6, [SystemLimitKey.DriveTokenRefreshMarginSeconds] = 120 }),
            TenantScope.Create(Guid.NewGuid()), NullLogger.Instance);

        Assert.Equal(12.5, options.RequestTimeoutSeconds);
        Assert.Equal(6, options.MaxRetries);
        Assert.Equal(120, options.TokenRefreshMarginSeconds);
    }

    [Fact]
    public async Task A_zero_drive_timeout_falls_back_instead_of_disabling_uploads()
    {
        var defaults = new DriveApiOptions();

        var options = await SystemLimitsDriveApiOptions.LoadAsync(
            new FakeLimits(), TenantScope.Create(Guid.NewGuid()), NullLogger.Instance);

        // Root panelə «0» yazmaq bütün yükləmələri dərhal ləğv edərdi — sükutlu söndürmə qapısı.
        Assert.Equal(defaults.RequestTimeoutSeconds, options.RequestTimeoutSeconds);
        Assert.Equal(defaults.MaxRetries, options.MaxRetries);
    }

    [Fact]
    public async Task An_absurd_drive_timeout_is_clamped()
    {
        var options = await SystemLimitsDriveApiOptions.LoadAsync(
            new FakeLimits(decimals: new() { [SystemLimitKey.DriveRequestTimeoutSeconds] = 999_999m },
                           ints: new() { [SystemLimitKey.DriveMaxRetries] = 999 }),
            TenantScope.Create(Guid.NewGuid()), NullLogger.Instance);

        Assert.Equal(SystemLimitsDriveApiOptions.MaxRequestTimeoutSeconds, options.RequestTimeoutSeconds);
        Assert.Equal(SystemLimitsDriveApiOptions.MaxRetryCount, options.MaxRetries);
    }

    [Fact]
    public async Task An_unreadable_limits_source_does_not_stop_the_drive_subsystem()
    {
        var options = await SystemLimitsDriveApiOptions.LoadAsync(
            new ThrowingLimits(), TenantScope.Create(Guid.NewGuid()), NullLogger.Instance);

        Assert.Equal(new DriveApiOptions().RequestTimeoutSeconds, options.RequestTimeoutSeconds);
    }

    // ─────────────────────────── ERP bağlantı testi ───────────────────────────

    [Fact]
    public async Task The_erp_connection_test_timeout_comes_from_system_limits()
    {
        var tester = new HttpOneCConnectionTester(
            new HttpClient(new SlowHandler(TimeSpan.FromSeconds(5))),
            NullLogger<HttpOneCConnectionTester>.Instance,
            new FakeLimits(decimals: new() { [SystemLimitKey.ErpRequestTimeoutSeconds] = 0.05m }));

        var started = DateTimeOffset.UtcNow;
        var result = await tester.TestAsync(Draft());

        Assert.False(result.Ok);
        Assert.Equal("http-timeout", result.Detail);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(3),
            "Taymaut `ERP_REQUEST_TIMEOUT_SECONDS`-dan tətbiq olunmadı.");
    }

    [Fact]
    public async Task A_timeout_is_reported_as_a_timeout_not_as_a_generic_error()
    {
        var tester = new HttpOneCConnectionTester(
            new HttpClient(new SlowHandler(TimeSpan.FromSeconds(5))),
            NullLogger<HttpOneCConnectionTester>.Instance,
            new FakeLimits(decimals: new() { [SystemLimitKey.ErpRequestTimeoutSeconds] = 0.05m }));

        var result = await tester.TestAsync(Draft());

        // İstifadəçi mətni səbəbi AÇIQ deməlidir — «TaskCanceledException» sətri yox.
        Assert.Contains("cavab vermədi", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_the_caller_is_not_swallowed_as_a_timeout()
    {
        var tester = new HttpOneCConnectionTester(
            new HttpClient(new SlowHandler(TimeSpan.FromSeconds(5))),
            NullLogger<HttpOneCConnectionTester>.Instance,
            new FakeLimits(decimals: new() { [SystemLimitKey.ErpRequestTimeoutSeconds] = 30m }));

        using var cts = new CancellationTokenSource();
        var task = tester.TestAsync(Draft(), cts.Token);
        cts.Cancel();

        // Kooperativ ləğv YUXARI qalxmalıdır — «server cavab vermədi» kimi maskalanmamalıdır.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    // ─────────────────────────── 1C konnektor seçicisi ───────────────────────────

    [Fact]
    public async Task The_connector_selector_reads_the_key_for_the_session_tenant()
    {
        var tenant = Guid.NewGuid();
        var root = new FakeRootControl("Http");
        var selector = new OneCConnectorSelector(
            new StubServiceProvider(), root, new FakeAmbient(tenant), NullLogger<OneCConnectorSelector>.Instance);

        var connector = await selector.SelectAsync();

        Assert.IsType<HttpOneCConnector>(connector);
        // Açarın yazılışı Root Panel kataloqundakı ilə EYNİ olmalıdır (kiçik hərf!) —
        // böyük hərfə çevirmək sətri tapılmaz edərdi.
        Assert.Equal("one_c_connector_type", root.LastKey);
        // Per-tenant: Root scope başqa şirkətin dəyərini götürə bilərdi.
        Assert.False(root.LastScope!.IsRoot);
        Assert.Equal(tenant, root.LastScope.TenantId);
    }

    [Fact]
    public async Task The_connector_selector_refuses_to_run_without_a_tenant()
    {
        var selector = new OneCConnectorSelector(
            new StubServiceProvider(), new FakeRootControl("Http"), new FakeAmbient(null),
            NullLogger<OneCConnectorSelector>.Instance);

        Assert.Null(await selector.SelectAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("None")]
    [InlineData("zibil")]
    public async Task An_unset_or_unknown_connector_type_yields_no_connector(string? value)
    {
        var selector = new OneCConnectorSelector(
            new StubServiceProvider(), new FakeRootControl(value), new FakeAmbient(Guid.NewGuid()),
            NullLogger<OneCConnectorSelector>.Instance);

        Assert.Null(await selector.SelectAsync());
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static ErpServer Draft() =>
        ErpServer.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Test", ErpConnectorType.Http,
            "example.invalid", 443, "base", "user",
            KompasOS.Core.Domain.Security.SecretHandle.None,
            syncIntervalSeconds: 300, createdBy: Guid.NewGuid(), createdAtUtc: DateTimeOffset.UtcNow);

    private sealed class SlowHandler : HttpMessageHandler
    {
        private readonly TimeSpan _delay;
        public SlowHandler(TimeSpan delay) => _delay = delay;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(_delay, ct).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class FakeAmbient : IAmbientTenantContext
    {
        public FakeAmbient(Guid? tenantId) =>
            Current = tenantId is { } id ? new AmbientTenant(TenantScope.Create(id), id) : null;

        public AmbientTenant? Current { get; }
        public string UnavailableReasonAz => "test: sessiya yoxdur";
    }

    private sealed class FakeRootControl : IRootControlService
    {
        private readonly string? _value;
        public string? LastKey { get; private set; }
        public TenantScope? LastScope { get; private set; }

        public FakeRootControl(string? value) => _value = value;

#pragma warning disable CS0618
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(_value);

        public Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole,
            CancellationToken cancellationToken = default) => Task.FromResult(false);
#pragma warning restore CS0618

        public Task<string?> GetAsync(TenantScope tenantScope, string key, CancellationToken cancellationToken = default)
        {
            LastKey = key;
            LastScope = tenantScope;
            return Task.FromResult(_value);
        }

        public Task<bool> SetAsync(TenantScope tenantScope, string key, string rawValue, Guid actorId,
            SystemRole actorRole, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class StubServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType switch
        {
            _ when serviceType == typeof(HttpOneCConnector) =>
                new HttpOneCConnector(NullLogger<HttpOneCConnector>.Instance),
            _ when serviceType == typeof(ComOneCConnector) =>
                new ComOneCConnector(NullLogger<ComOneCConnector>.Instance),
            _ when serviceType == typeof(FileExchangeConnector) =>
                new FileExchangeConnector(NullLogger<FileExchangeConnector>.Instance),
            _ => null,
        };
    }

    private sealed class FakeLimits : ISystemLimits
    {
        private readonly Dictionary<SystemLimitKey, decimal> _decimals;
        private readonly Dictionary<SystemLimitKey, int> _ints;

        public FakeLimits(
            Dictionary<SystemLimitKey, decimal>? decimals = null,
            Dictionary<SystemLimitKey, int>? ints = null)
        {
            _decimals = decimals ?? new();
            _ints = ints ?? new();
        }

#pragma warning disable CS0618
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default) => new(string.Empty);
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) => new(false);
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(_ints.TryGetValue(key, out var v) ? v : 0);
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) =>
            new(_decimals.TryGetValue(key, out var v) ? v : 0m);
#pragma warning restore CS0618
    }

    private sealed class ThrowingLimits : ISystemLimits
    {
#pragma warning disable CS0618
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default) => throw new InvalidOperationException("DB yoxdur");
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) => throw new InvalidOperationException("DB yoxdur");
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) => throw new InvalidOperationException("DB yoxdur");
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) => throw new InvalidOperationException("DB yoxdur");
#pragma warning restore CS0618
    }
}
