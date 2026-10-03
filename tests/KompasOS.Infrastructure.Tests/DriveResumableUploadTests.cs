using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using KompasOS.Core.Domain.Storage;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Ehtiyat nüsxə Drive-a hissə-hissə gedir: fayl yaddaşa bütöv yüklənmir və qırılan kanalda
/// SERVERİN SAXLADIĞI yerdən davam edilir (Google resumable protokolu, 308 + Range).
/// </summary>
public sealed class DriveResumableUploadTests
{
    private const int Chunk = DriveApiClient.ResumableChunkSize;

    [Fact]
    public async Task A_large_file_goes_up_in_2_MiB_chunks_and_arrives_intact()
    {
        var data = RandomBytes(2 * Chunk + 123_456);
        var drive = new FakeResumableDrive();

        var result = await Client(drive).UploadFileResumableAsync("a.kbak", new MemoryStream(data), data.Length, "folder", "application/octet-stream");

        Assert.Equal(data, drive.Stored);
        Assert.Equal("F1", result.FileId);
        Assert.Equal(Md5(data), result.Md5Checksum);
        var total = data.Length.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(new[]
        {
            $"bytes 0-{Chunk - 1}/{total}",
            $"bytes {Chunk}-{2 * Chunk - 1}/{total}",
            $"bytes {2 * Chunk}-{data.Length - 1}/{total}",
        }, drive.ContentRanges);
    }

    /// <summary>Review Focus #2 — server hissənin bir qismini saxlayıb 503 qaytarır.</summary>
    [Fact]
    public async Task After_a_failed_chunk_the_upload_resumes_from_what_the_server_kept()
    {
        var data = RandomBytes(2 * Chunk + 10);
        var drive = new FakeResumableDrive { FailChunkNumber = 2, KeepBytesOnFailure = 1000 };

        var result = await Client(drive).UploadFileResumableAsync("a.kbak", new MemoryStream(data), data.Length, "folder", "application/octet-stream");

        Assert.Equal(data, drive.Stored);
        Assert.Equal(Md5(data), result.Md5Checksum);
        Assert.Contains($"bytes */{data.Length}", drive.ContentRanges);   // vəziyyət soruşuldu
        Assert.Contains($"bytes {Chunk + 1000}-", string.Join("|", drive.ContentRanges), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lost_session_is_restarted_once()
    {
        var data = RandomBytes(Chunk + 5);
        var drive = new FakeResumableDrive { LoseFirstSession = true };

        var result = await Client(drive).UploadFileResumableAsync("a.kbak", new MemoryStream(data), data.Length, "folder", "application/octet-stream");

        Assert.Equal(2, drive.Sessions);
        Assert.Equal(data, drive.Stored);
        Assert.Equal("F2", result.FileId);
    }

    [Fact]
    public async Task A_permanent_error_is_not_retried()
    {
        var data = RandomBytes(100);
        var drive = new FakeResumableDrive { RejectChunksWith = HttpStatusCode.Forbidden };

        var ex = await Assert.ThrowsAsync<DriveApiException>(() =>
            Client(drive).UploadFileResumableAsync("a.kbak", new MemoryStream(data), data.Length, "folder", "application/octet-stream"));

        Assert.Equal(403, ex.StatusCode);
        Assert.Single(drive.ContentRanges);
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    private static DriveApiClient Client(FakeResumableDrive drive) =>
        new(new DriveOAuthClient("id", "secret"), "refresh", NullLogger.Instance,
            new DriveApiOptions { RequestTimeoutSeconds = 30, MaxRetries = 3 },
            new HttpClient(drive));

    private static byte[] RandomBytes(int n)
    {
        var bytes = new byte[n];
        new Random(42).NextBytes(bytes);
        return bytes;
    }

    private static string Md5(byte[] data) => Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant();

    /// <summary>Google resumable protokolunun yaddaşda modeli.</summary>
    private sealed class FakeResumableDrive : HttpMessageHandler
    {
        private readonly MemoryStream _stored = new();
        private long _total = -1;
        private int _chunkPuts;

        public int Sessions { get; private set; }
        public List<string> ContentRanges { get; } = new();
        public int FailChunkNumber { get; init; } = -1;
        public int KeepBytesOnFailure { get; init; }
        public bool LoseFirstSession { get; init; }
        public HttpStatusCode? RejectChunksWith { get; init; }
        public byte[] Stored => _stored.ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            if (url.StartsWith(DriveApiClient.TokenEndpoint, StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"access_token\":\"t\",\"expires_in\":3600}");

            if (request.Method == HttpMethod.Post && url.Contains("uploadType=resumable", StringComparison.Ordinal))
            {
                Sessions++;
                _total = long.Parse(request.Headers.GetValues("X-Upload-Content-Length").Single(), CultureInfo.InvariantCulture);
                _stored.SetLength(0);
                var ok = new HttpResponseMessage(HttpStatusCode.OK);
                ok.Headers.Location = new Uri($"https://upload.test/session/{Sessions}");
                return ok;
            }

            if (request.Method == HttpMethod.Put && url.StartsWith("https://upload.test/session/", StringComparison.Ordinal))
            {
                if (LoseFirstSession && url.EndsWith("/1", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                var range = request.Content!.Headers.ContentRange!;
                ContentRanges.Add(range.ToString());
                if (RejectChunksWith is HttpStatusCode reject)
                    return Json(reject, "{\"error\":{\"message\":\"icazə yoxdur\"}}");

                var bytes = await request.Content.ReadAsByteArrayAsync(ct);
                if (range.From is long from)
                {
                    if (from != _stored.Length)
                        return Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"offset\"}}");
                    if (++_chunkPuts == FailChunkNumber)
                    {
                        _stored.Write(bytes, 0, Math.Min(KeepBytesOnFailure, bytes.Length));
                        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    }
                    _stored.Write(bytes, 0, bytes.Length);
                }

                if (_stored.Length < _total)
                {
                    var incomplete = new HttpResponseMessage((HttpStatusCode)308);
                    if (_stored.Length > 0)
                        incomplete.Headers.TryAddWithoutValidation("Range", $"bytes=0-{_stored.Length - 1}");
                    return incomplete;
                }

                var md5 = Convert.ToHexString(MD5.HashData(_stored.ToArray())).ToLowerInvariant();
                return Json(HttpStatusCode.OK, $"{{\"id\":\"F{Sessions}\",\"md5Checksum\":\"{md5}\"}}");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
    }
}
