namespace KompasOS.Core.Domain.Devices;

/// <summary>
/// SPEC — sistemə qoşulmuş bir video-tutum cihazı. OpenCvSharp
/// <c>VideoCapture(int)</c>-i işlədən <see cref="Index"/> əsas identifikator sayılır;
/// <see cref="FriendlyName"/> istifadəçiyə göstərmək üçün insan-oxunaqlı ad;
/// <see cref="DevicePath"/> WMI-dən gəlmirsə <c>null</c> olur; <see cref="IsDefault"/>
/// sistem default kamerasını (adətən daxili webcam) işarələyir.
/// </summary>
public sealed record CameraDevice(int Index, string FriendlyName, string? DevicePath, bool IsDefault);
