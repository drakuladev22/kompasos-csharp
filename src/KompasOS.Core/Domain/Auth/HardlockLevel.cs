namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// SPEC Faza 2.4 — flag-ə tətbiq olunan struktur zəmanət səviyyəsi.
///
/// **KRİTİK:** Ədədi dəyərlər Python `HardlockLevel` (authorization.py:142) ilə
/// HƏRFƏN eynidir — bu enum həm C# runtime-də, həm DB-də `hardlock_level INT`
/// sütununda saxlanılır və Python DB miqrasiyaları (`enforce_permission_hardlock`
/// SQL trigger-i) həmin ədədi dəyəri istifadə edir. Sıranı dəyişmək
/// production DB-də istifadəçilərə səhv icazələr verər.
///
/// Python sırası: NONE=0, ROOT_ONLY=1, ROOT_CEO=2, DELEGABLE=3.
/// </summary>
public enum HardlockLevel
{
    /// <summary>Adi flag — istənilən aktor öz pilləsindən aşağı verə bilər.</summary>
    None = 0,

    /// <summary>Yalnız Root — CEO və heç kimə verilə bilməz. 8 flag.</summary>
    RootOnly = 1,

    /// <summary>Yalnız Root və CEO — Admin və aşağı verilə bilməz.</summary>
    RootCeo = 2,

    /// <summary>Root/CEO tərəfindən Admin-ə həvalə oluna bilər (Hierarchy Guard-a tabe).</summary>
    Delegable = 3,
}

/// <summary>
/// Python `HardlockLevel.allows(role)` ekvivalenti — hansı rola verilə biləcəyini yoxlayır.
/// Extension method kimi ayrılıb ki, mövcud `HardlockLevel` enum-a əlavə üzv toxunulmasın.
/// </summary>
public static class HardlockLevelExtensions
{
    /// <summary>
    /// Bu hardlock səviyyəsi verilmiş rola icazə verirmi (Python `allows`-in birbaşa portu).
    /// </summary>
    public static bool Allows(this HardlockLevel level, SystemRole role) => level switch
    {
        HardlockLevel.None => true,
        HardlockLevel.RootOnly => role == SystemRole.Root,
        HardlockLevel.RootCeo => role == SystemRole.Root || role == SystemRole.Ceo,
        // DELEGABLE — Admin pilləsi VƏ ondan yuxarı (Root, CEO, Admin).
        // Python-un müqayisəsi symbolic (role.default_priority <= ADMIN) — C#-də
        // eyni məntiq: yalnız 3 rol icazəlidir (Root/CEO/Admin), Priority ada baxmır.
        HardlockLevel.Delegable => role == SystemRole.Root
                                || role == SystemRole.Ceo
                                || role == SystemRole.Admin,
        _ => false,
    };
}
