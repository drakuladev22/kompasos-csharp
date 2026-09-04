namespace KompasOS.Core.Domain.Auth;

/// <summary>
/// Y-01 — rol İYERARXİYA PİLLƏSİ. Python <c>domain/value_objects/authorization.py</c>
/// <c>RolePriority</c> + <c>_DEFAULT_PRIORITIES</c> portu.
///
/// <para>
/// <b>PROBLEM (Y-01):</b> <see cref="SystemRole"/> enum-unun ƏDƏDİ dəyəri (0…6) pillə
/// KİMİ istifadə olunurdu: <c>RoleGuard.CanActOn = (int)actor &lt; (int)target</c>. Bu, YEDDİ
/// ayrı pillə demək idi və nəticədə <c>CanActOn(StoreManager(4), CameraOperator(5))</c>
/// <c>true</c> qaytarırdı — Mağaza Meneceri kamera operatorunu deaktiv edə, icazəsini geri
/// ala bilirdi. Anti-fraud divarı (cəriməni yazan tərəfin mağaza rəhbərliyindən müstəqil
/// olması) struktur olaraq yıxılırdı.
/// </para>
///
/// <para>
/// <b>DOĞRU CƏDVƏL BEŞ PİLLƏDİR</b> və o, iki müstəqil yerdə artıq mövcuddur:
/// Python <c>_DEFAULT_PRIORITIES</c> və canlı <c>kompasos.positions.priority</c>
/// (<c>smallint</c>, <c>chk_positions_priority_range</c> 0..4). HR_Admin, Mağaza Meneceri
/// və Kamera Nəzarətçisi EYNİ pillədədir (<see cref="Operational"/> = 3) — yəni bir-birinə
/// TOXUNA BİLMİRLƏR, çünki Strict Hierarchy Guard bərabər pilləni rədd edir.
/// </para>
///
/// <para>
/// <b>Niyə enum-un dəyərini dəyişmirik:</b> <see cref="SystemRole"/> KİMLİK-dir və onun
/// ədədi dəyəri serialize olunmuş yerlərdə (UI sıralaması, köhnə qeydlər) görünür; üstəlik
/// üç rolu eyni ədədə salmaq enum-u ziddiyyətli edərdi. Pillə AYRI anlayışdır və burada,
/// bir yerdə saxlanılır — <c>SupabasePositionRepository.PriorityFor</c> DB yazısı üçün eyni
/// cədvəli daşıyır və <c>SchemaDriftFixSchemaShapeTests</c> onu kilidləyir; ikisi bir-birinə
/// UYĞUN olmalıdır (test bunu da yoxlayır).
/// </para>
/// </summary>
public static class RolePriority
{
    /// <summary>Root — təchizatçı (biz). TƏK BAŞINA bu pillədə.</summary>
    public const int Root = 0;

    /// <summary>CEO — müştəri sahibi. Root-dan DƏRHAL aşağı, AYRI pillə.</summary>
    public const int Executive = 1;

    /// <summary>Admin.</summary>
    public const int Admin = 2;

    /// <summary>HR_Admin, Mağaza Meneceri, Kamera Nəzarətçisi — ÜÇÜ DƏ eyni pillədə.</summary>
    public const int Operational = 3;

    /// <summary>Satıcı və digər personal.</summary>
    public const int Staff = 4;

    /// <summary>
    /// Rolun pilləsi. Naməlum enum dəyəri (legacy DB, yarımçıq miqrasiya) üçün istisna atır —
    /// sükutla bir pilləyə düşmək İSTİQAMƏTİNDƏN ASILI OLMAYARAQ səhvdir: aktor tərəfində
    /// fail-open, hədəf tərəfində fail-closed olardı. Qərar verən yerlər
    /// <see cref="TryOf"/> ilə fail-closed rədd etməlidir.
    /// </summary>
    public static int Of(SystemRole role) => role switch
    {
        SystemRole.Root => Root,
        SystemRole.Ceo => Executive,
        SystemRole.Admin => Admin,
        SystemRole.HrAdmin => Operational,
        SystemRole.StoreManager => Operational,
        SystemRole.CameraOperator => Operational,
        SystemRole.Seller => Staff,
        _ => throw new System.ArgumentOutOfRangeException(
            nameof(role), role, "Naməlum sistem rolu — pillə təyin edilə bilmir."),
    };

    /// <summary>Naməlum rol üçün <c>false</c> (fail-closed) — istisna atmır.</summary>
    public static bool TryOf(SystemRole role, out int priority)
    {
        switch (role)
        {
            case SystemRole.Root: priority = Root; return true;
            case SystemRole.Ceo: priority = Executive; return true;
            case SystemRole.Admin: priority = Admin; return true;
            case SystemRole.HrAdmin:
            case SystemRole.StoreManager:
            case SystemRole.CameraOperator: priority = Operational; return true;
            case SystemRole.Seller: priority = Staff; return true;
            default: priority = default; return false;
        }
    }

    /// <summary>
    /// <paramref name="actor"/> <paramref name="target"/>-dan CİDDİ ŞƏKİLDƏ yuxarıdırmı.
    /// Bərabər pillə <c>false</c> (Strict Hierarchy Guard); naməlum rol da <c>false</c>.
    /// </summary>
    public static bool Outranks(SystemRole actor, SystemRole target)
        => TryOf(actor, out var a) && TryOf(target, out var t) && a < t;
}
