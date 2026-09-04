namespace KompasOS.Core.Interfaces;

/// <summary>
/// SEC-05: terminalın aparat kimliyinin heşi. Domain qatı `MachineGuid`-i XAM oxumur —
/// yalnız artıq heşlənmiş `MachineHash`-i alır (winreg / registry idxalı UI/Infrastructure-də).
/// </summary>
public interface IMachineIdentity
{
    /// <summary>Sabit hash (proses ömrü boyu eyni) — çağırışdan çağırışa dəyişməz.</summary>
    string MachineHash { get; }
}
