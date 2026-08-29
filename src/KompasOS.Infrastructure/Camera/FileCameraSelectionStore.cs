using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Devices;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Camera;

/// <summary>
/// SPEC — kamera indeksini <c>%APPDATA%/KompasOS/camera-selection.json</c> faylında saxlayır.
/// <para>
/// <b>Konkurentlik:</b> yazı <see cref="FileShare.None"/>-la açılır — iki eyni-vaxtlı yazı
/// yarımçıq JSON qoymur (birinci tamamlayır, ikinci <c>IOException</c> alır → çağıran retry
/// edə bilər). Oxu <see cref="FileShare.Read"/>-lə açılır ki, yazı vaxtı bloklanmasın.
/// </para>
/// <para>
/// <b>Zəif deqradasiya:</b> fayl yoxdursa, korlanıbsa və ya index &lt; 0 olsa da <c>0</c>
/// qaytarılır — user picker açanda default kamera görünsün, açılış çökməsin.
/// </para>
/// </summary>
public sealed class FileCameraSelectionStore : ICameraSelectionStore
{
    private const string FileName = "camera-selection.json";
    private readonly string _filePath;
    private readonly ILogger<FileCameraSelectionStore>? _log;

    /// <summary>Production DI konstruktoru — %APPDATA%/KompasOS altında saxlayır.</summary>
    public FileCameraSelectionStore(ILogger<FileCameraSelectionStore> log)
        : this(DefaultPath(), log)
    {
    }

    /// <summary>Test konstruktoru — ixtiyari fayl yolu.</summary>
    public FileCameraSelectionStore(string filePath, ILogger<FileCameraSelectionStore>? log = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Fayl yolu boş ola bilməz.", nameof(filePath));
        _filePath = filePath;
        _log = log;
    }

    public async Task<int> GetSelectedIndexAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(_filePath)) return 0;
            await using var fs = new FileStream(
                _filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 4096, useAsync: true);
            var payload = await JsonSerializer.DeserializeAsync<CameraSelectionPayload>(
                fs, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (payload is null || payload.SelectedIndex < 0)
            {
                _log?.LogDebug("Camera selection faylı boş/mənfi — 0-a düşür.");
                return 0;
            }
            return payload.SelectedIndex;
        }
        catch (JsonException ex)
        {
            _log?.LogWarning(ex, "Camera selection JSON korlanıb, 0-a düşür: {Path}", _filePath);
            return 0;
        }
        catch (Exception ex)
        {
            _log?.LogWarning(ex, "Camera selection oxunmadı, 0-a düşür: {Path}", _filePath);
            return 0;
        }
    }

    public async Task SetSelectedIndexAsync(int index, CancellationToken cancellationToken = default)
    {
        if (index < 0)
            throw new ArgumentOutOfRangeException(nameof(index), "İndeks mənfi ola bilməz.");
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var payload = new CameraSelectionPayload { SelectedIndex = index };
        await using var fs = new FileStream(
            _filePath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true);
        await JsonSerializer.SerializeAsync(fs, payload, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    private static string DefaultPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dir = Path.Combine(appData, "KompasOS");
        return Path.Combine(dir, FileName);
    }

    private sealed class CameraSelectionPayload
    {
        public int SelectedIndex { get; set; }
    }
}
