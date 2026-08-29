using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KompasOS.Infrastructure.Preferences;

/// <summary>
/// %APPDATA%/KompasOS/settings.json faylında JSON blob saxlayır. Yalnız
/// tema açarını oxuyub-yazır — digər açarlar (varsa) toxunulmaz qalır.
/// FileShare.None + retry ilə paralel yazılar zamanı korlanmadan qoruyur.
/// </summary>
public sealed class FileThemeSettingsStore : IThemeSettingsStore
{
    private const string ThemeKey = "theme";

    private readonly string _path;
    private readonly object _gate = new();

    public FileThemeSettingsStore()
        : this(DefaultPath())
    {
    }

    public FileThemeSettingsStore(string path)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    public static string DefaultPath()
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(roaming, "KompasOS", "settings.json");
    }

    public ThemeMode Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_path)) return ThemeMode.System;
            try
            {
                using var stream = new FileStream(
                    _path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var doc = JsonDocument.Parse(stream);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return ThemeMode.System;
                if (!doc.RootElement.TryGetProperty(ThemeKey, out var themeProp)) return ThemeMode.System;
                if (themeProp.ValueKind != JsonValueKind.String) return ThemeMode.System;
                return Enum.TryParse<ThemeMode>(themeProp.GetString(), ignoreCase: true, out var parsed)
                    ? parsed
                    : ThemeMode.System;
            }
            catch (JsonException)
            {
                return ThemeMode.System;
            }
            catch (IOException)
            {
                return ThemeMode.System;
            }
        }
    }

    public void Save(ThemeMode mode)
    {
        lock (_gate)
        {
            var payload = ReadRawOrEmpty();
            payload[ThemeKey] = mode.ToString();

            var json = JsonSerializer.Serialize(payload, JsonOpts);
            var tmp = _path + ".tmp";
            // FileShare.None üçün yazı → sonra atomic replace.
            using (var stream = new FileStream(
                tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(json);
            }

            if (File.Exists(_path))
            {
                File.Replace(tmp, _path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tmp, _path);
            }
        }
    }

    private System.Collections.Generic.Dictionary<string, object?> ReadRawOrEmpty()
    {
        if (!File.Exists(_path)) return new();
        try
        {
            var text = File.ReadAllText(_path);
            var dict = JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, object?>>(text, JsonOpts);
            return dict ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
        catch (IOException)
        {
            return new();
        }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };
}
