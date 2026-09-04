using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Timekeeping;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / K-08 — <c>NTP_MAX_DRIFT_SECONDS</c> və qardaş açarlar FAKTİKİ OXUNUR.
///
/// <para>
/// K-21-in kök qüsuru: 235 <c>SystemLimitKey</c> üzvünün 198-i heç yerdə oxunmurdu — Root
/// panelində dəyər dəyişdirilir, saxlanılır və HEÇ NƏYƏ təsir etmirdi. NTP açarları da bu
/// siyahıda idi. Bu testlər beş açarın hamısının oxunduğunu və dəyərin qüvvəyə mindiyini
/// sübut edir.
/// </para>
/// </summary>
public class NtpSyncWorkerLimitTests
{
    [Fact]
    public async Task Bes_NTP_Aciari_Da_Root_Parametrinden_OXUNUR()
    {
        var limits = new RecordingLimits(new Dictionary<SystemLimitKey, decimal>
        {
            [SystemLimitKey.NtpMaxDriftSeconds] = 15m,
            [SystemLimitKey.NtpPollIntervalSeconds] = 120m,
            [SystemLimitKey.NtpQueryTimeoutSeconds] = 1.5m,
            [SystemLimitKey.NtpSampleTtlSeconds] = 600m,
            [SystemLimitKey.NtpMaxRoundTripSeconds] = 0.75m,
        });

        var settings = await Worker(limits).ReadSettingsAsync(CancellationToken.None);

        Assert.Equal(15, settings.MaxDriftSeconds);
        Assert.Equal(120, settings.PollIntervalSeconds);
        Assert.Equal(1.5, settings.QueryTimeoutSeconds);
        Assert.Equal(600, settings.SampleTtlSeconds);
        Assert.Equal(0.75, settings.MaxRoundTripSeconds);

        Assert.Contains(SystemLimitKey.NtpMaxDriftSeconds, limits.Requested);
        Assert.Contains(SystemLimitKey.NtpPollIntervalSeconds, limits.Requested);
        Assert.Contains(SystemLimitKey.NtpQueryTimeoutSeconds, limits.Requested);
        Assert.Contains(SystemLimitKey.NtpSampleTtlSeconds, limits.Requested);
        Assert.Contains(SystemLimitKey.NtpMaxRoundTripSeconds, limits.Requested);
    }

    [Fact]
    public async Task Kesr_Deyerler_Sifira_Yuvarlanmir()
    {
        // Canlı bazada `NTP_QUERY_TIMEOUT_SECONDS = "3.0"`. `GetIntAsync` onu parse edə
        // bilməyib `0` qaytarardı → taymaut sıfır olar və HƏR ölçmə uğursuz sayılardı,
        // yəni NTP qatı «quraşdırılıb, amma heç vaxt işləmir» vəziyyətinə düşərdi.
        var limits = new RecordingLimits(new Dictionary<SystemLimitKey, decimal>
        {
            [SystemLimitKey.NtpQueryTimeoutSeconds] = 3.0m,
            [SystemLimitKey.NtpMaxRoundTripSeconds] = 2.0m,
        });

        var settings = await Worker(limits).ReadSettingsAsync(CancellationToken.None);

        Assert.Equal(3.0, settings.QueryTimeoutSeconds);
        Assert.Equal(2.0, settings.MaxRoundTripSeconds);
    }

    [Fact]
    public async Task Sifir_Ve_Menfi_Deyer_NTP_Yoxlamasini_SUKUTLA_Sondurmur()
    {
        // Root panelə «0» yazılması taymautu sıfırlayıb yoxlamanı faktiki söndürərdi.
        var limits = new RecordingLimits(new Dictionary<SystemLimitKey, decimal>
        {
            [SystemLimitKey.NtpMaxDriftSeconds] = 0m,
            [SystemLimitKey.NtpQueryTimeoutSeconds] = -5m,
        });

        var settings = await Worker(limits).ReadSettingsAsync(CancellationToken.None);

        Assert.True(settings.MaxDriftSeconds > 0);
        Assert.True(settings.QueryTimeoutSeconds > 0);
        // Fallback DefaultLimits-dən gəlir (NTP_MAX_DRIFT_SECONDS = 60).
        Assert.Equal(60, settings.MaxDriftSeconds);
    }

    [Fact]
    public void Fallback_Deyerleri_DefaultLimits_Cedvelinden_Gelir()
    {
        var fallback = NtpSettings.Fallback;

        Assert.Equal(60, fallback.MaxDriftSeconds);
        Assert.Equal(300, fallback.PollIntervalSeconds);
        Assert.Equal(3.0, fallback.QueryTimeoutSeconds);
        Assert.Equal(1800, fallback.SampleTtlSeconds);
        Assert.Equal(2.0, fallback.MaxRoundTripSeconds);
    }

    // ─────────────────── köməkçilər ─────────────────── //

    private static NtpSyncWorker Worker(ISystemLimits limits) => new(
        new NtpTimeSource(),
        new SntpClient(),
        limits,
        new NullConfigManager(),
        new NullDispatcher(),
        NullLogger<NtpSyncWorker>.Instance);

    private sealed class RecordingLimits : ISystemLimits
    {
        private readonly IReadOnlyDictionary<SystemLimitKey, decimal> _values;
        public List<SystemLimitKey> Requested { get; } = new();

        public RecordingLimits(IReadOnlyDictionary<SystemLimitKey, decimal> values) => _values = values;

        public ValueTask<decimal> GetDecimalAsync(
            TenantScope tenantScope, SystemLimitKey key, CancellationToken cancellationToken = default)
        {
            Requested.Add(key);
            return new ValueTask<decimal>(_values.TryGetValue(key, out var v)
                ? v
                : decimal.Parse(DefaultLimits.Get(key) ?? "0", System.Globalization.CultureInfo.InvariantCulture));
        }

        [Obsolete("tenant scope overload istifadə olunur")]
        public ValueTask<string> GetStringAsync(SystemLimitKey key, CancellationToken ct = default) => new(string.Empty);
        [Obsolete("tenant scope overload istifadə olunur")]
        public ValueTask<int> GetIntAsync(SystemLimitKey key, CancellationToken ct = default) => new(0);
        [Obsolete("tenant scope overload istifadə olunur")]
        public ValueTask<decimal> GetDecimalAsync(SystemLimitKey key, CancellationToken ct = default) => new(0m);
        [Obsolete("tenant scope overload istifadə olunur")]
        public ValueTask<bool> GetBoolAsync(SystemLimitKey key, CancellationToken ct = default) => new(false);
    }

    private sealed class NullConfigManager : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasConfig?>(null);
    }

    private sealed class NullDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAllAsync(IReadOnlyList<IDomainEvent> events, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
