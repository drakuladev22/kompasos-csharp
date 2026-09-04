using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Storage;
using KompasOS.Infrastructure.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Y-37 — <c>services.AddHttpClient()</c> tənzimlənmədiyi üçün BÜTÜN klientlərin taymautu
/// susmuş 100 saniyə idi və heç yerdə görünmürdü.
///
/// <para>
/// İki nəticəsi vardı: (a) uzun sürən yükləmə HƏMİŞƏ kəsilirdi — <c>AutoUpdateService</c>
/// 80 MB installer-i zəif kanalda heç vaxt tamamlaya bilmirdi; (b) qısa sürməli olmalı
/// çağırışların öz həddi yox idi. Bu testlər həllin İKİ tərəfini də kilidləyir: yükləmə
/// klient taymautundan ASILI DEYİL, sorğular isə öz həddi ilə kəsilir.
/// </para>
/// </summary>
public class HttpTimeoutRegressionTests
{
    // ─────────────────── AutoUpdateService: endirmə ───────────────────

    /// <summary>
    /// SABOTAJ QAPISI: `ResponseHeadersRead` → `ResponseContentRead` dəyişikliyi bu testi
    /// sındırır (yoxlanılıb) — həmin halda klient taymautu bütün gövdəyə tətbiq olunur.
    /// <para>
    /// <b>Qeyd:</b> bu test klient taymautunun 100 saniyəlik defoltunu ƏVƏZ ETMİR — o, DI
    /// tərəfində «update» adlı taymautsuz klientlə həll olunur. Burada yoxlanılan: axın
    /// rejimi saxlanılır və endirmə klient taymautunun ötürdüyü hissədə dayanmır.
    /// </para>
    /// </summary>
    [Fact]
    public async Task A_slow_download_is_not_killed_by_the_client_timeout()
    {
        var payload = Encoding.UTF8.GetBytes("KompasOS test installer məzmunu");
        var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

        // Klient taymautu QƏSDƏN çox kiçikdir (köhnə 100 saniyəlik defoltun modeli);
        // gövdə isə ondan UZUN müddətdə axır.
        var http = new HttpClient(new SlowBodyHandler(payload, TimeSpan.FromMilliseconds(700)))
        {
            Timeout = TimeSpan.FromMilliseconds(250),
        };
        var service = new AutoUpdateService(
            new NoManifests(), new NoRootLimits(), http, NullLogger<AutoUpdateService>.Instance);

        var update = new UpdateCheckResult(
            true, "1.0.0.0", "2.0.0.0", new Uri("https://vendor.example.com/setup.exe"), sha, null);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.DownloadAndPrepareAsync(update));

        // Endirmə VƏ checksum keçdi (əks halda mesaj «checksum» və ya «endirilmədi» olardı);
        // yalnız Authenticode imzası yoxdur — test faylı imzalanmayıb.
        Assert.Contains("Authenticode", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_download_that_exceeds_the_configured_limit_fails_with_a_clear_reason()
    {
        var payload = Encoding.UTF8.GetBytes("məzmun");
        var http = new HttpClient(new SlowBodyHandler(payload, TimeSpan.FromSeconds(5)));
        var service = new AutoUpdateService(
            new NoManifests(), new NoRootLimits(), http, NullLogger<AutoUpdateService>.Instance,
            new TinyDownloadTimeoutLimits());

        var update = new UpdateCheckResult(
            true, "1.0.0.0", "2.0.0.0", new Uri("https://vendor.example.com/setup.exe"), "deadbeef", null);

        var started = DateTimeOffset.UtcNow;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.DownloadAndPrepareAsync(update));

        Assert.Contains("endirilmədi", ex.Message, StringComparison.Ordinal);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(4),
            "UPDATE_DOWNLOAD_TIMEOUT_SECONDS tətbiq olunmadı.");
    }

    // ─────────────────── DriveApiClient: sorğu başına hədd ───────────────────

    [Fact]
    public async Task A_drive_request_is_bounded_even_on_a_shared_transport()
    {
        // Paylaşılan klientin öz `Timeout`-u YOXDUR (Infinite) — köhnə kodda bütün hədd məhz
        // orada idi, yəni `system_limits` dəyəri heç vaxt tətbiq olunmurdu.
        var transport = new HttpClient(new SlowBodyHandler(Array.Empty<byte>(), TimeSpan.FromSeconds(5)))
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var api = new DriveApiClient(
            new DriveOAuthClient("id", "secret"), "refresh-token", NullLogger.Instance,
            new DriveApiOptions { RequestTimeoutSeconds = 0.1, MaxRetries = 1 },
            transport);

        var started = DateTimeOffset.UtcNow;
        // Token yeniləməsi ilk sorğudur — o da hədd altındadır.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => api.FindFolderAsync("qovluq", null));

        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(3),
            "Sorğu başına taymaut tətbiq olunmadı — paylaşılan klientdə hədd yoxdur.");
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    /// <summary>Başlıqları DƏRHAL, gövdəni isə hissə-hissə (ləng) qaytaran handler.</summary>
    private sealed class SlowBodyHandler : HttpMessageHandler
    {
        private readonly byte[] _payload;
        private readonly TimeSpan _bodyDelay;

        public SlowBodyHandler(byte[] payload, TimeSpan bodyDelay)
        {
            _payload = payload;
            _bodyDelay = bodyDelay;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new SlowStream(_payload, _bodyDelay)),
            });
    }

    private sealed class SlowStream : Stream
    {
        private readonly byte[] _payload;
        private readonly TimeSpan _delay;
        private int _position;

        public SlowStream(byte[] payload, TimeSpan delay)
        {
            _payload = payload;
            _delay = delay;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(_delay, ct).ConfigureAwait(false);
            if (_position >= _payload.Length) return 0;
            var count = Math.Min(buffer.Length, _payload.Length - _position);
            _payload.AsSpan(_position, count).CopyTo(buffer.Span);
            _position += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _payload.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NoManifests : IUpdateManifestStore
    {
        public Task<UpdateManifest?> GetLatestForTenantAsync(Guid tenantId, string currentVersion, CancellationToken ct = default) =>
            Task.FromResult<UpdateManifest?>(null);
    }

    private sealed class NoRootLimits : IRootControlService
    {
#pragma warning disable CS0618
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<bool> SetAsync(string key, string rawValue, Guid actorId, SystemRole actorRole,
            CancellationToken cancellationToken = default) => Task.FromResult(false);
#pragma warning restore CS0618
    }

    private sealed class TinyDownloadTimeoutLimits : KompasOS.Core.Domain.Policies.ISystemLimits
    {
#pragma warning disable CS0618
        public ValueTask<string> GetStringAsync(KompasOS.Core.Domain.Policies.SystemLimitKey key, CancellationToken ct = default) => new(string.Empty);
        public ValueTask<int> GetIntAsync(KompasOS.Core.Domain.Policies.SystemLimitKey key, CancellationToken ct = default) => new(0);
        public ValueTask<bool> GetBoolAsync(KompasOS.Core.Domain.Policies.SystemLimitKey key, CancellationToken ct = default) => new(false);
        public ValueTask<decimal> GetDecimalAsync(KompasOS.Core.Domain.Policies.SystemLimitKey key, CancellationToken ct = default) => new(0.1m);
#pragma warning restore CS0618
    }
}
