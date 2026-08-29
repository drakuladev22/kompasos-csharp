using System;
using System.IO;
using System.Threading.Tasks;
using KompasOS.Infrastructure.Preferences;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

public sealed class FileThemeSettingsStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _path;

    public FileThemeSettingsStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "kompasos-theme-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _path = Path.Combine(_tempDir, "settings.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* nothing */ }
    }

    [Fact]
    public void Load_MissingFile_ReturnsSystem()
    {
        var store = new FileThemeSettingsStore(_path);
        Assert.Equal(ThemeMode.System, store.Load());
    }

    [Fact]
    public void Save_ThenLoad_Roundtrips()
    {
        var store = new FileThemeSettingsStore(_path);
        store.Save(ThemeMode.Light);

        var fresh = new FileThemeSettingsStore(_path);
        Assert.Equal(ThemeMode.Light, fresh.Load());
    }

    [Fact]
    public void Save_ThenLoad_Roundtrips_Dark()
    {
        var store = new FileThemeSettingsStore(_path);
        store.Save(ThemeMode.Dark);

        var fresh = new FileThemeSettingsStore(_path);
        Assert.Equal(ThemeMode.Dark, fresh.Load());
    }

    [Fact]
    public void Load_CorruptJson_ReturnsSystem()
    {
        File.WriteAllText(_path, "{ this is not: valid json ][");
        var store = new FileThemeSettingsStore(_path);
        Assert.Equal(ThemeMode.System, store.Load());
    }

    [Fact]
    public void Load_UnknownThemeString_ReturnsSystem()
    {
        File.WriteAllText(_path, "{\"theme\":\"Neon\"}");
        var store = new FileThemeSettingsStore(_path);
        Assert.Equal(ThemeMode.System, store.Load());
    }

    [Fact]
    public void Save_PreservesUnrelatedJsonKeys()
    {
        File.WriteAllText(_path, "{\"other\":\"keep-me\",\"theme\":\"Light\"}");
        var store = new FileThemeSettingsStore(_path);
        store.Save(ThemeMode.Dark);

        var raw = File.ReadAllText(_path);
        Assert.Contains("keep-me", raw, StringComparison.Ordinal);
        Assert.Equal(ThemeMode.Dark, store.Load());
    }

    [Fact]
    public async Task Save_Concurrent_DoesNotCorruptFile()
    {
        var store = new FileThemeSettingsStore(_path);
        // İlkin başlanğıc.
        store.Save(ThemeMode.System);

        var modes = new[] { ThemeMode.Light, ThemeMode.Dark, ThemeMode.System };
        var tasks = new Task[24];
        for (int i = 0; i < tasks.Length; i++)
        {
            int idx = i;
            tasks[i] = Task.Run(() =>
            {
                for (int j = 0; j < 20; j++)
                {
                    store.Save(modes[(idx + j) % modes.Length]);
                }
            });
        }
        await Task.WhenAll(tasks);

        var final = new FileThemeSettingsStore(_path).Load();
        Assert.Contains(final, modes);
    }
}
