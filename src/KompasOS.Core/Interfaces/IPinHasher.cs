namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC SEC-005 — PIN Argon2id hash-i pepper ilə. Hər sətir öz <c>pepper_version</c>-i saxlayır;
/// lazy migration: köhnə hash uğurlu doğrulamadan sonra yeni pepper-lə re-hash olunur.
/// </summary>
public interface IPinHasher
{
    /// <summary>PIN + cari pepper ilə Argon2id hash yaradır.</summary>
    string Hash(string pin);

    /// <summary>Verilmiş hash-i PIN + hər hansı bir pepper (cari və ya köhnə) ilə yoxlayır.</summary>
    bool Verify(string pin, string hash);

    /// <summary>Hash cari pepper-lə yaradılıb? False qayıdırsa re-hash lazımdır.</summary>
    bool IsUsingCurrentPepper(string hash);
}
