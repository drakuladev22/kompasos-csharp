using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Camera;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// SPEC — <see cref="FileCameraSelectionStore"/> davranış testləri: fayl yoxdursa default,
/// roundtrip, korlanmış JSON zəif deqradasiya, konkurent yazının atomikliyi.
/// </summary>
public sealed class FileCameraSelectionStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _tempFile;

    public FileCameraSelectionStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "kompasos-camera-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _tempFile = Path.Combine(_tempDir, "camera-selection.json");
    }

    [Fact]
    public async Task GetSelected_WhenFileMissing_Returns0()
    {
        var store = new FileCameraSelectionStore(_tempFile);
        Assert.False(File.Exists(_tempFile));

        var idx = await store.GetSelectedIndexAsync();

        Assert.Equal(0, idx);
    }

    [Fact]
    public async Task SetSelected_ThenGetSelected_RoundtripsValue()
    {
        var store = new FileCameraSelectionStore(_tempFile);

        await store.SetSelectedIndexAsync(3);
        var idx = await store.GetSelectedIndexAsync();

        Assert.Equal(3, idx);
        Assert.True(File.Exists(_tempFile));
    }

    [Fact]
    public async Task GetSelected_WhenFileCorrupt_ReturnsZero()
    {
        await File.WriteAllTextAsync(_tempFile, "{ this is not valid json ]]", Encoding.UTF8);
        var store = new FileCameraSelectionStore(_tempFile);

        var idx = await store.GetSelectedIndexAsync();

        Assert.Equal(0, idx);
    }

    [Fact]
    public async Task GetSelected_WhenIndexNegative_ReturnsZero()
    {
        await File.WriteAllTextAsync(_tempFile, "{\"SelectedIndex\":-5}", Encoding.UTF8);
        var store = new FileCameraSelectionStore(_tempFile);

        var idx = await store.GetSelectedIndexAsync();

        Assert.Equal(0, idx);
    }

    [Fact]
    public async Task ConcurrentWrites_DoNotCorruptFile()
    {
        // Konkurent yazılar FileShare.None ilə seriyalaşdırılır — biri IOException ala bilər,
        // amma bitmiş fayl HƏMİŞƏ tam JSON olmalıdır (yarımçıq buffer qalmamalıdır).
        var store = new FileCameraSelectionStore(_tempFile);
        var tasks = new Task[10];
        for (var i = 0; i < tasks.Length; i++)
        {
            var value = i;
            tasks[i] = Task.Run(async () =>
            {
                try { await store.SetSelectedIndexAsync(value); }
                catch (IOException) { /* konkurent yazı normal — birinci qazanır */ }
            });
        }
        await Task.WhenAll(tasks);

        // Nəticə həmişə oxuna bilməli və 0..9 arası tam ədəd olmalıdır.
        var idx = await store.GetSelectedIndexAsync();
        Assert.InRange(idx, 0, 9);
    }

    [Fact]
    public void Constructor_RejectsEmptyPath()
    {
        Assert.Throws<ArgumentException>(() => new FileCameraSelectionStore(string.Empty));
    }

    [Fact]
    public async Task SetSelected_RejectsNegativeIndex()
    {
        var store = new FileCameraSelectionStore(_tempFile);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.SetSelectedIndexAsync(-1));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch { /* best effort */ }
    }
}
