using System.Text;
using Isopoh.Cryptography.Argon2;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// Şifrədən/koddan açar törətmə — Argon2id. Ehtiyat nüsxənin bərpa şifrəsi və quraşdırma paketinin
/// kodu EYNİ funksiyadan keçir: iki ayrı implementasiya gec-tez parametrdə ayrılardı və biri
/// zəifləyərdi.
/// </summary>
internal static class PasswordKdf
{
    /// <summary>Argon2id — işçi şifrəsi ilə eyni güc (64 MiB, 3 keçid). CLAUDE.md §5: Root parametri deyil.</summary>
    internal const int MemoryKiB = 65536;
    internal const int Iterations = 3;
    internal const int Parallelism = 1;

    internal static byte[] Argon2id(string password, byte[] salt, int memoryKiB, int iterations, int parallelism, int length)
    {
        var config = new Argon2Config
        {
            Type = Argon2Type.HybridAddressing,
            Version = Argon2Version.Nineteen,
            TimeCost = iterations,
            MemoryCost = memoryKiB,
            Lanes = parallelism,
            Threads = parallelism,
            Password = Encoding.UTF8.GetBytes(password),
            Salt = salt,
            HashLength = length,
        };
        using var argon2 = new Argon2(config);
        using var hash = argon2.Hash();
        return hash.Buffer.ToArray();
    }
}
