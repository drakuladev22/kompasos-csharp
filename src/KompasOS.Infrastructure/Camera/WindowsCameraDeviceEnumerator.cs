using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Devices;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace KompasOS.Infrastructure.Camera;

/// <summary>
/// SPEC — Windows-da mövcud video-tutum cihazlarını sadalayır. İki mənbədən istifadə edir:
/// <list type="number">
/// <item>WMI <c>Win32_PnPEntity</c> (PNPClass=Camera/Image) → insan-oxunaqlı ad + DevicePath.</item>
/// <item>OpenCvSharp <c>VideoCapture(i)</c> probe (0..7) → hansı indekslərin real açıldığını
/// təsdiq edir; ad WMI sırasına görə heuristik uyğunlaşdırılır.</item>
/// </list>
/// <para>
/// Non-Windows və ya WMI xətası halında yalnız probe nəticələri qaytarılır («Camera N» adı ilə).
/// Beləliklə enumeration heç bir mühitdə <c>throw</c> etmir — kamera picker həmişə boş və ya
/// qismən doldurulmuş siyahı göstərə bilir.
/// </para>
/// </summary>
/// <remarks>
/// Probe zamanı hər <c>VideoCapture</c> dərhal <c>Dispose</c> olunur — native handle sızmır.
/// Probe UI thread-i bloklamamaq üçün <see cref="Task.Run(Action)"/>-də icra edilir (0..7
/// açılış-bağlanma dövriyyəsi bəzi drayverlərdə saniyələr çəkə bilər).
/// </remarks>
public sealed class WindowsCameraDeviceEnumerator : ICameraDeviceEnumerator
{
    private const int MaxProbeIndex = 8;
    private readonly ILogger<WindowsCameraDeviceEnumerator> _log;

    public WindowsCameraDeviceEnumerator(ILogger<WindowsCameraDeviceEnumerator> log)
    {
        _log = log;
    }

    public Task<IReadOnlyList<CameraDevice>> EnumerateAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<CameraDevice>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var wmiNames = TryReadWmiNames();
            var openIndices = ProbeIndices(cancellationToken);

            if (openIndices.Count == 0)
            {
                _log.LogInformation("Sistemdə açıla bilən kamera tapılmadı.");
                return Array.Empty<CameraDevice>();
            }

            var result = new List<CameraDevice>(openIndices.Count);
            for (var i = 0; i < openIndices.Count; i++)
            {
                var idx = openIndices[i];
                var name = i < wmiNames.Count
                    ? wmiNames[i].FriendlyName
                    : $"Camera {idx}";
                var path = i < wmiNames.Count ? wmiNames[i].DevicePath : null;
                result.Add(new CameraDevice(idx, name, path, IsDefault: idx == 0));
            }
            return result;
        }, cancellationToken);
    }

    private List<int> ProbeIndices(CancellationToken cancellationToken)
    {
        var opened = new List<int>();
        for (var i = 0; i < MaxProbeIndex; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VideoCapture? cap = null;
            try
            {
                cap = new VideoCapture(i);
                if (cap.IsOpened())
                {
                    opened.Add(i);
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "VideoCapture({Index}) probe xətası — keçilir.", i);
            }
            finally
            {
                cap?.Dispose();
            }
        }
        return opened;
    }

    private IReadOnlyList<(string FriendlyName, string? DevicePath)> TryReadWmiNames()
    {
        if (!OperatingSystem.IsWindows())
        {
            _log.LogDebug("WMI Windows-only — sadalama probe-a qalır.");
            return Array.Empty<(string, string?)>();
        }
        try
        {
            return ReadWmiWindowsOnly();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "WMI kamera sorğusu uğursuz oldu — sadalama probe-a qalır.");
            return Array.Empty<(string, string?)>();
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<(string FriendlyName, string? DevicePath)> ReadWmiWindowsOnly()
    {
        var list = new List<(string, string?)>();
        using var searcher = new System.Management.ManagementObjectSearcher(
            "SELECT Caption, DeviceID FROM Win32_PnPEntity " +
            "WHERE PNPClass='Camera' OR PNPClass='Image'");
        using var results = searcher.Get();
        foreach (var obj in results)
        {
            using (obj as IDisposable)
            {
                var caption = obj["Caption"]?.ToString();
                var deviceId = obj["DeviceID"]?.ToString();
                if (!string.IsNullOrWhiteSpace(caption))
                {
                    list.Add((caption!, deviceId));
                }
            }
        }
        return list;
    }
}
