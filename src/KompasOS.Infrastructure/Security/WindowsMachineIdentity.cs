using System;
using System.Security.Cryptography;
using System.Text;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SEC-05: `HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid`-i oxuyub SHA-256 hash-lə
/// qaytaran Windows impl. Fallback: reyestr oxunmazsa NewGuid-a keçir (dev/test) —
/// production kioskda MachineGuid həmişə əlçatandır.
/// </summary>
public sealed class WindowsMachineIdentity : IMachineIdentity
{
    public string MachineHash { get; }

    public WindowsMachineIdentity(ILogger<WindowsMachineIdentity> log)
    {
        string source;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Cryptography");
            source = key?.GetValue("MachineGuid") as string ?? Guid.NewGuid().ToString();
            if (string.IsNullOrEmpty(source))
            {
                source = Guid.NewGuid().ToString();
                log.LogWarning("MachineGuid boşdur — fallback GUID istifadə olunur.");
            }
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "MachineGuid oxunmadı — fallback GUID istifadə olunur.");
            source = Guid.NewGuid().ToString();
        }

        // SHA-256 — MachineGuid-in özü olduğu kimi log-a düşməsin
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes("kompasos-machine::" + source), hash);
        MachineHash = Convert.ToHexString(hash);
    }
}
