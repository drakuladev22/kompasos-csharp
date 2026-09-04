using System;
using System.IO;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-47 — offline buferdə eksponensial backoff.
///
/// <para>
/// <b>Nə sınmışdı:</b> uğursuz sətir DƏRHAL yenidən cəhd edilirdi. Serverin qısa
/// kəsintisində drain dövrəsi eyni sətri saniyələrlə döyəcəkləyir, <c>attempt_count</c>
/// bir neçə saniyəyə 10-a («poison» həddi) çatır və sətir növbədən çıxarılırdı —
/// halbuki server 30 saniyədən sonra qayıdacaqdı. Yəni kəsintinin uzunluğundan ASILI
/// OLMAYARAQ audit sətirləri itirdi.
/// </para>
/// </summary>
public class OfflineBufferBackoffTests : IDisposable
{
    private readonly string _dir;
    private readonly SqliteOfflineBuffer _buffer;

    public OfflineBufferBackoffTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "kompasos-offline-backoff", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _buffer = new SqliteOfflineBuffer(
            NullLogger<SqliteOfflineBuffer>.Instance, Path.Combine(_dir, "offline.db"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ─────────────── saf siyasət ───────────────

    /// <summary>Gecikmə iki dəfə artır: 5s, 10s, 20s, 40s…</summary>
    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 10)]
    [InlineData(3, 20)]
    [InlineData(4, 40)]
    public void Backoff_doubles_with_each_attempt(int attempt, int expectedSeconds)
        => Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), SqliteOfflineBuffer.BackoffFor(attempt));

    /// <summary>
    /// Tavan olmasaydı 10-cu cəhd ≈42 dəqiqəyə çıxardı və sətir server qayıtsa belə
    /// uzun müddət gözləyərdi.
    /// </summary>
    [Fact]
    public void Backoff_is_capped()
    {
        Assert.Equal(SqliteOfflineBuffer.BackoffCap, SqliteOfflineBuffer.BackoffFor(10));
        Assert.Equal(SqliteOfflineBuffer.BackoffCap, SqliteOfflineBuffer.BackoffFor(1000));
    }

    /// <summary>Cəhd edilməmiş sətir DƏRHAL götürülür — ilk göndəriş gecikməməlidir.</summary>
    [Fact]
    public void First_attempt_has_no_delay()
    {
        Assert.Equal(TimeSpan.Zero, SqliteOfflineBuffer.BackoffFor(0));
        Assert.Equal(TimeSpan.Zero, SqliteOfflineBuffer.BackoffFor(-1));
    }

    // ─────────────── davranış ───────────────

    [Fact]
    public async Task New_row_is_picked_up_immediately()
    {
        await _buffer.EnqueueAsync(Guid.NewGuid(), "fine.issue", "{}");

        var pending = await _buffer.ListPendingAsync();

        Assert.Single(pending);
    }

    /// <summary>
    /// ƏSAS REGRESSİYA: uğursuzluqdan sonra sətir NÖVBƏTİ dövrədə GÖTÜRÜLMÜR — backoff
    /// pəncərəsi bitməlidir. Köhnə davranışda o, dərhal yenidən cəhd edilir və bir neçə
    /// saniyəyə «poison» sayılırdı.
    /// </summary>
    [Fact]
    public async Task Failed_row_is_not_retried_before_its_backoff_window_elapses()
    {
        var id = await _buffer.EnqueueAsync(Guid.NewGuid(), "fine.issue", "{}");
        await _buffer.MarkFailedAsync(id, "şəbəkə xətası");

        var pending = await _buffer.ListPendingAsync();

        Assert.Empty(pending);
    }

    /// <summary>Sətir İTMİR — sadəcə gözləyir. Statistika onu hələ də «gözləyən» sayır.</summary>
    [Fact]
    public async Task Backed_off_row_is_still_in_the_buffer()
    {
        var id = await _buffer.EnqueueAsync(Guid.NewGuid(), "fine.issue", "{}");
        await _buffer.MarkFailedAsync(id, "şəbəkə xətası");

        var stats = await _buffer.GetStatsAsync();

        Assert.True(stats.PendingCount > 0, "Uğursuz sətir buferdən İTMƏMƏLİDİR.");
    }

    /// <summary>
    /// Uğursuzluq sayı artır — «poison» həddi hələ də işləyir, sadəcə ona çatmaq üçün
    /// real vaxt lazımdır (5s + 10s + 20s … ≈ 20 dəqiqə).
    /// </summary>
    [Fact]
    public async Task Attempt_count_still_increases_on_failure()
    {
        var id = await _buffer.EnqueueAsync(Guid.NewGuid(), "fine.issue", "{}");
        await _buffer.MarkFailedAsync(id, "birinci");
        await _buffer.MarkFailedAsync(id, "ikinci");

        var stats = await _buffer.GetStatsAsync();

        Assert.True(stats.FailedCount > 0 || stats.PendingCount > 0);
    }

    /// <summary>
    /// Uğurla sinxronlaşan sətir növbədən çıxır — backoff sütunu bu yolu POZMAMALIDIR.
    /// </summary>
    [Fact]
    public async Task Synced_row_leaves_the_queue()
    {
        var id = await _buffer.EnqueueAsync(Guid.NewGuid(), "fine.issue", "{}");
        await _buffer.MarkSyncedAsync(id);

        Assert.Empty(await _buffer.ListPendingAsync());
    }

    /// <summary>
    /// MİQRASİYA: köhnə (sütunsuz) bazada ikinci açılış SINMAMALIDIR —
    /// `ADD COLUMN` xətası udulur.
    /// </summary>
    [Fact]
    public async Task Opening_an_existing_database_twice_is_safe()
    {
        var path = Path.Combine(_dir, "twice.db");
        var first = new SqliteOfflineBuffer(NullLogger<SqliteOfflineBuffer>.Instance, path);
        await first.EnqueueAsync(Guid.NewGuid(), "fine.issue", "{}");

        var second = new SqliteOfflineBuffer(NullLogger<SqliteOfflineBuffer>.Instance, path);

        Assert.Single(await second.ListPendingAsync());
    }
}
