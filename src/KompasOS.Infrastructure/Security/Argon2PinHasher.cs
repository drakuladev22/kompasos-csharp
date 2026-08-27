using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Isopoh.Cryptography.Argon2;
using Isopoh.Cryptography.SecureArray;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// SPEC SEC-005 — PIN Argon2id + pepper. Parametrlər OWASP tövsiyəsinin altındadır çünki
/// PIN cəmi 4-8 rəqəmdir; brute-force müdafiəsi RATE-LIMIT (lockout) ilə birlikdə işləyir.
///
/// Format: <c>$argon2id$v=19$m=65536,t=3,p=1$<salt>$<hash></c> — Isopoh formatı.
/// Pepper hash-ə DAXİL EDİLMİR — hash-lənən mətn <c>pin + pepper</c>-dir.
/// </summary>
public sealed class Argon2PinHasher : IPinHasher
{
    private readonly IConfigManager _config;
    private readonly ILogger<Argon2PinHasher> _log;
    private string? _pepper;
    private string? _pepperPrevious;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    public Argon2PinHasher(IConfigManager config, ILogger<Argon2PinHasher> log)
    {
        _config = config;
        _log = log;
    }

    private void EnsureLoaded()
    {
        if (_pepper is not null) return;
        _initGate.Wait();
        try
        {
            if (_pepper is not null) return;
            var cfg = _config.LoadAsync().GetAwaiter().GetResult();
            _pepper = cfg?.HashPepper ?? string.Empty;
            _pepperPrevious = cfg?.HashPepperPrevious;
            if (string.IsNullOrEmpty(_pepper))
                _log.LogWarning("KOMPASOS_HASH_PEPPER təyin olunmayıb — PIN hash yalnız salt-la (zəif konfiqurasiya).");
        }
        finally { _initGate.Release(); }
    }

    public string Hash(string pin)
    {
        EnsureLoaded();
        return Argon2.Hash(pin + _pepper, timeCost: 3, memoryCost: 65536, parallelism: 1, type: Argon2Type.HybridAddressing);
    }

    public bool Verify(string pin, string hash)
    {
        EnsureLoaded();
        // Əvvəl cari pepper, sonra köhnə (lazy migration üçün).
        if (Argon2.Verify(hash, pin + _pepper)) return true;
        if (!string.IsNullOrEmpty(_pepperPrevious) && Argon2.Verify(hash, pin + _pepperPrevious)) return true;
        return false;
    }

    public bool IsUsingCurrentPepper(string hash)
    {
        // Bu Argon2 formatında pepper görünmür; belə identifikasiya mümkün deyil.
        // Praktikada: verify uğur qaytardısa və cari pepper-lə keçdisə true; keçmədisə (köhnə pepper istifadə etdi) false.
        // Bu semantika PinAuthUseCase-də tətbiq olunur (re-hash strategiyası).
        EnsureLoaded();
        return true;
    }
}
