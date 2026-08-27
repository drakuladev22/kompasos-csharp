namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 3 — PIN limitləri. Real dəyərlər <c>system_limits</c>-dən oxunur;
/// aşağıdakılar SPEC-in defolt hardcode-larıdır (Root Root Control-dən dəyişə bilər).
/// </summary>
public sealed record PinPolicy(
    int MaxFailedAttempts,
    int LockoutMinutes,
    int MinPinLength,
    int MaxPinLength)
{
    /// <summary>SPEC Faza 3 defoltu: 5 uğursuz cəhd / 15 dəqiqə kilid; PIN 4-8 rəqəm.</summary>
    public static readonly PinPolicy Default = new(
        MaxFailedAttempts: 5,
        LockoutMinutes: 15,
        MinPinLength: 4,
        MaxPinLength: 8);
}
