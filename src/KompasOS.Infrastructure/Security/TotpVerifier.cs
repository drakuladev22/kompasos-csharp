using System;
using System.Collections.Concurrent;
using KompasOS.Core.UseCases;
using OtpNet;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SPEC Faza 3 — RFC 6238 TOTP (30s pəncərə, 6 rəqəm). ±1 pəncərəyə tolerans (client saatı skew).
///
/// BUG FIX (auth #7 — replay): <c>VerificationWindow(1,1)</c> bir kodu ~90 saniyə boyunca
/// qəbul edir, istifadə olunmuş kod isə HEÇ YERDƏ qeyd olunmurdu. Nəticədə eyni 6 rəqəmli kod
/// pəncərə ərzində dəfələrlə işlədilə bilirdi (çiynin üstündən baxma / log-dan oxuma → ikinci
/// sessiya). İndi uğurlu doğrulamadan sonra <c>(employeeId, timeStep)</c> cütü qısa müddətli
/// keşdə saxlanılır və təkrar istifadə rədd edilir.
///
/// <para><b>Əhatə:</b> keş proses-daxilidir (instance sahəsi, DI-da singleton). Çox-instansiyalı
/// yerləşdirmədə mərkəzi keş (DB/Redis) lazımdır — bu, tək-terminal kiosk modelinə uyğundur.</para>
/// </summary>
public sealed class TotpVerifier : ITotpVerifier
{
    private const int StepSeconds = 30;

    /// <summary>
    /// İstifadə olunmuş <c>(employeeId, timeStep)</c> cütləri və onların bitmə vaxtı.
    /// Instance sahəsidir (static deyil) — testlər bir-birinin vəziyyətini görməsin.
    /// <see cref="ConcurrentDictionary{TKey,TValue}.TryAdd"/> atomikdir: iki paralel eyni kod
    /// cəhdindən yalnız biri qazanır (ad-hoc lock lazım deyil).
    /// </summary>
    private readonly ConcurrentDictionary<(Guid EmployeeId, long TimeStep), DateTimeOffset> _used = new();

    /// <summary>Bir kodun maksimum yaşama müddəti: cari + ±1 pəncərə = 3 step (ehtiyatla 4).</summary>
    private static readonly TimeSpan UsedEntryTtl = TimeSpan.FromSeconds(StepSeconds * 4);

    public bool Verify(string secret, string code)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(code)) return false;
        try
        {
            var totp = Build(secret);
            return totp.VerifyTotp(code, out _, new VerificationWindow(previous: 1, future: 1));
        }
        catch
        {
            return false;
        }
    }

    public bool Verify(Guid employeeId, string secret, string code)
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(code)) return false;
        try
        {
            var totp = Build(secret);
            if (!totp.VerifyTotp(code, out var timeStep, new VerificationWindow(previous: 1, future: 1)))
                return false;

            PruneExpired();

            // TryAdd false qaytarırsa bu step artıq bu işçi üçün istifadə olunub → replay.
            if (!_used.TryAdd((employeeId, timeStep), DateTimeOffset.UtcNow.Add(UsedEntryTtl)))
                return false;

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Totp Build(string secret)
        => new(Base32Encoding.ToBytes(secret), step: StepSeconds, mode: OtpHashMode.Sha1, totpSize: 6);

    private void PruneExpired()
    {
        // Keş kiçikdir (yalnız son ~2 dəqiqədə 2FA edən işçilər) — sadə süpürgə kifayətdir.
        // Vaxtı keçmiş sətir onsuz da pəncərədən çıxıb: silinməsi təhlükəsizliyi zəiflətmir.
        if (_used.Count < 64) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _used)
        {
            if (kv.Value <= now) _used.TryRemove(kv.Key, out _);
        }
    }
}
