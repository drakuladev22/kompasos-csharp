using System;
using KompasOS.Core.UseCases;
using OtpNet;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SPEC Faza 3 — RFC 6238 TOTP (30s pəncərə, 6 rəqəm). ±1 pəncərəyə tolerans (client saatı skew).
/// </summary>
public sealed class TotpVerifier : ITotpVerifier
{
    public bool Verify(string secret, string code)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(code)) return false;
        try
        {
            var bytes = Base32Encoding.ToBytes(secret);
            var totp = new Totp(bytes, step: 30, mode: OtpHashMode.Sha1, totpSize: 6);
            return totp.VerifyTotp(code, out _, new VerificationWindow(previous: 1, future: 1));
        }
        catch
        {
            return false;
        }
    }
}
