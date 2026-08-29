using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Domain.Devices;

/// <summary>
/// Port — mövcud kamera cihazlarının siyahısını qaytarır. Impl Windows-a bağlıdır
/// (WMI + OpenCvSharp probe); Core qatı yalnız kontrakta bilir ki, gələcəkdə Linux/mock
/// impl-ləri əlavə oluna bilsin.
/// </summary>
public interface ICameraDeviceEnumerator
{
    /// <summary>Aktual kamera siyahısı. Boş siyahı qaytara bilər.</summary>
    Task<IReadOnlyList<CameraDevice>> EnumerateAsync(CancellationToken cancellationToken = default);
}
