using System;
using System.Collections.Generic;
using System.Linq;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Domain.Employees;

/// <summary>
/// Rol (vəzifə) aqreqatı — SPEC §3, Python <c>domain/entities/position.py</c> köçürməsi.
/// <para>
/// 7 defolt sistem rolu (<see cref="SystemRole"/>) və Root/CEO tərəfindən
/// yaradılan istənilən sayda custom rol. Hər rol sistem rolu semantikası ilə
/// bağlıdır (<see cref="EffectiveSystemRole"/>) və bu, hardlock/anti-fraud
/// qaydalarının custom rollara da tətbiqini təmin edir — belə ki, "custom rol
/// yaradıb qadağanı yan keçmək" yolu bağlanır.
/// </para>
/// <para>
/// <b>Anti-fraud işarələri (<see cref="IsCameraType"/>, <see cref="IsStoreTier"/>):</b>
/// custom rol prioritetinə görə ən yaxın sistem roluna düşür, amma
/// anti-fraud qadağası hərfi kod tanıyır — bu iki bool "camera-only" və
/// "store-tier" custom rollarını da qorumaya daxil edir (SPEC §3 SEC-001).
/// </para>
/// <para>
/// <b>Niyə AggregateRoot deyil:</b> Position hadisə yaymır — icazə dəyişikliyi
/// audit izini use case səviyyəsində yazır və Event Bus-a heç kim qulaq asmır.
/// </para>
/// </summary>
public sealed class Position
{
    private readonly HashSet<Permission> _grantedFlags = new();

    public Position(
        Guid id,
        string code,
        string nameAz,
        SystemRole effectiveSystemRole,
        Guid? tenantId = null,
        bool isSystem = false,
        bool isCameraType = false,
        bool isStoreTier = false,
        bool isActive = true)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Rol kodu boş ola bilməz.", nameof(code));
        if (string.IsNullOrWhiteSpace(nameAz))
            throw new ArgumentException("Rol adı boş ola bilməz.", nameof(nameAz));

        Id = id;
        Code = code.Trim().ToUpperInvariant();
        NameAz = nameAz.Trim();
        EffectiveSystemRole = effectiveSystemRole;
        TenantId = tenantId;
        IsSystem = isSystem;
        IsCameraType = isCameraType;
        IsStoreTier = isStoreTier;
        IsActive = isActive;
    }

    public Guid Id { get; }
    public string Code { get; }
    public string NameAz { get; private set; }
    public SystemRole EffectiveSystemRole { get; private set; }
    public Guid? TenantId { get; }
    public bool IsSystem { get; }
    public bool IsCameraType { get; }
    public bool IsStoreTier { get; }
    public bool IsActive { get; private set; }

    /// <summary>
    /// Rol enum-unun sıra nömrəsi (Root=0 … Seller=6) — YALNIZ GÖRÜNTÜ SIRALAMASI ÜÇÜN.
    /// <para>
    /// <b>Bu, İYERARXİYA PİLLƏSİ DEYİL</b> (Y-01). Pillə <see cref="RolePriority"/>-dədir və
    /// beş dəyərlidir: HR_Admin, Mağaza Meneceri və Kamera Nəzarətçisi EYNİ pillədədir.
    /// Səlahiyyət müqayisəsi üçün <see cref="Outranks"/> / <see cref="RoleGuard.CanActOn"/>
    /// istifadə et — bu propertini müqayisədə işlətmək məhz düzəldilən qüsurdur.
    /// </para>
    /// </summary>
    public int Priority => (int)EffectiveSystemRole;

    /// <summary>Bu rola verilmiş flag-lərin oxu-yönlü görüntüsü.</summary>
    public IReadOnlySet<Permission> GrantedFlags => _grantedFlags;

    /// <summary>
    /// Strict Hierarchy Guard — bərabər pillə <c>false</c> qaytarır.
    /// <para>
    /// <b>Y-01:</b> müqayisə əvvəl <see cref="Priority"/> (0…6) üzərində idi, yəni yeddi ayrı
    /// pillə sayılırdı və <c>StoreManager(4).Outranks(CameraOperator(5))</c> <c>true</c>
    /// qaytarırdı — Mağaza Meneceri <see cref="AssertMayBeEditedBy"/> qapısından keçib kamera
    /// operatorunun flag dəstinə toxuna bilirdi. İndi pillə <see cref="RolePriority"/>-dən
    /// gəlir (Python <c>_DEFAULT_PRIORITIES</c> və canlı <c>positions.priority</c> 0..4 ilə eyni).
    /// </para>
    /// </summary>
    public bool Outranks(Position other)
    {
        if (other is null) throw new ArgumentNullException(nameof(other));
        return RolePriority.Outranks(EffectiveSystemRole, other.EffectiveSystemRole);
    }

    /// <summary>
    /// Rola flag verir — SPEC §2.3 bütün qoruyucu qaydaları (hardlock, hədəf yoxlaması,
    /// anti-fraud kamera-only) <see cref="PermissionGuard"/>-a delegasiya olunur.
    /// </summary>
    public void Grant(Position actor, Guid actorId, Guid subjectId, Permission permission)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));

        var decision = PermissionGuard.CanGrant(
            actor.EffectiveSystemRole,
            actorId,
            EffectiveSystemRole,
            subjectId,
            permission);
        if (!decision.IsAllowed)
            throw new UnauthorizedAccessException(
                $"Flag verilə bilməz ({decision.ReasonCode}): {decision.Message}");

        AssertRoleMayHold(permission);
        _grantedFlags.Add(permission);
    }

    /// <summary>
    /// SAXLANMIŞ flag-i bərpa edir (anbar yolu) — <b>aktor yoxdur</b>.
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> <c>SupabasePositionRepository.LoadFlagsAsync</c> bazadan oxuduğu
    /// hər flag üçün <see cref="Grant"/> çağırırdı və aktor kimi sintetik Root verirdi.
    /// <see cref="Grant"/> isə Strict Hierarchy Guard-ı tətbiq edir: aktor hədəfdən
    /// <b>ciddi yuxarı</b> olmalıdır. ROOT vəzifəsi yüklənəndə aktor da Root, hədəf də Root
    /// olur — bərabər pillə <c>false</c> qaytarır, yəni HƏR flag rədd edilirdi və
    /// <b>Root vəzifəsi yaddaşa SIFIR icazə ilə düşürdü</b>. Jurnalda bu, onlarla
    /// «Flag bərpası bloklandı: … → ROOT» sətri kimi görünürdü; proqram çökmürdü, sadəcə
    /// sahibkar öz sisteminə icazəsiz qalırdı.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə ayrıca metod:</b> yükləmə VERMƏK deyil. Aktor qapıları («kim kimə verə
    /// bilər»: hardlock, iyerarxiya, öz-özünə eskalasiya) yalnız YENİ qərar anında
    /// mənalıdır. Saxlanmış sətir isə artıq baş vermiş faktdır — onu aktor qapısından
    /// keçirmək «keçmişi indiki səlahiyyətlə yenidən təsdiqlətmək» deməkdir və məhz
    /// yuxarıdakı qüsuru doğurur.
    /// </para>
    ///
    /// <para>
    /// <b>Nə QORUNUR:</b> rolun ÖZÜNƏ xas invariantlar (<see cref="AssertRoleMayHold"/>) —
    /// anti-fraud store-tier qadağası, kamera-only, kamera istisnası, cüt nəzarət. Bunlar
    /// aktordan asılı deyil və DB dreyfinə qarşı yeganə qalxandır: bazaya kamera roluna
    /// «cərimə kəs» flag-i düşsəydi, bərpa onu SÜKUTLA qəbul etməməlidir.
    /// </para>
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">
    /// Rol həmin flag-i PRİNSİPCƏ daşıya bilmirsə — anbar bunu xəbərdarlıq kimi loglayır.
    /// </exception>
    public void RestoreGrantedFlag(Permission permission)
    {
        AssertRoleMayHold(permission);
        _grantedFlags.Add(permission);
    }

    /// <summary>
    /// Rolun ÖZÜNƏ xas (aktordan asılı OLMAYAN) icazə invariantları — SPEC §3 SEC-001.
    ///
    /// <para>
    /// K-05: <see cref="PermissionGuard.CanGrant"/> yalnız SİSTEM rolunu görür; custom
    /// vəzifənin öz <see cref="IsCameraType"/>/<see cref="IsStoreTier"/> işarəsi ona
    /// çatmır. Python-dakı T6 dərsi məhz budur: prioritet-3 custom rol <c>HR_ADMIN</c> kimi
    /// görünüb anti-fraud qapısını yan keçirdi. Ona görə qaydalar BURADA, custom işarələr
    /// nəzərə alınmaqla təkrarlanır.
    /// </para>
    /// <para>
    /// Həm <see cref="Grant"/>, həm <see cref="RestoreGrantedFlag"/> bu yoxlamadan keçir —
    /// iki yerdə iki nüsxə saxlasaydıq, biri dəyişəndə digəri sükutla köhnələrdi.
    /// </para>
    /// </summary>
    private void AssertRoleMayHold(Permission permission)
    {
        var descriptor = PermissionCatalog.ByPermission[permission];
        var storeCapable = IsStoreTier || EffectiveSystemRole.IsStoreTier();
        var cameraCapable = IsCameraType || EffectiveSystemRole.IsCameraType();

        if (descriptor.IsAntiFraud && storeCapable)
        {
            throw new UnauthorizedAccessException(
                "Anti-fraud flag store-tier rola verilə bilməz (SEC-001).");
        }

        if (descriptor.ExcludesCameraRole && cameraCapable)
        {
            throw new UnauthorizedAccessException(
                "Bu flag kamera-tipli rola verilə bilməz — cəriməni YARADAN ilə TƏSDİQ EDƏN " +
                "eyni şəxs ola bilməz (SEC-001).");
        }

        // ROOT İSTİSNASI — qaydanın DÖRDÜNCÜ nüsxəsi (digərləri: `PermissionGuard`,
        // `PermissionDescriptor` özünü-yoxlaması və DB-dəki `enforce_anti_fraud_segregation`).
        // Sahibin qərarı ilə sistem sahibi bu flag-ləri daşıyır, əks halda «Cərimə ver»,
        // «Qayıdış Təsdiqi» və «Gəliş Təsdiq Növbəsi» ekranları ona bağlı qalırdı.
        // Dördü də eyni anda dəyişməlidir — biri unudulsa rol bazadan yüklənərkən
        // `RestoreGrantedFlag` istisna atır və proqram sahibi ÜMUMİYYƏTLƏ içəri buraxmır.
        if (descriptor.IsCameraOnly && !cameraCapable && EffectiveSystemRole != SystemRole.Root)
        {
            throw new UnauthorizedAccessException(
                "Bu flag yalnız kamera-tipli rollarda (və sistem sahibi Root-da) ola bilər (SEC-001).");
        }

        if (permission == Permission.CanApproveDualControlOverride && cameraCapable)
        {
            throw new UnauthorizedAccessException(
                "Kamera-tipli rol cüt nəzarət təsdiqini daşıya bilməz — operator öz " +
                "override-ını özü təsdiqləyərdi (SEC-001).");
        }
    }

    /// <summary>
    /// Rola verilmiş flag-i geri alır. VERMƏK qədər həssasdır — Strict Hierarchy Guard
    /// və mütləq ROOT_ONLY yoxlaması burada tətbiq olunur.
    /// </summary>
    public void Revoke(Position actor, Permission permission)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));
        AssertMayBeEditedBy(actor);
        AssertRootOnlyFlagAllowed(permission, actor);
        _grantedFlags.Remove(permission);
    }

    public bool HasFlag(Permission permission) => _grantedFlags.Contains(permission);

    /// <summary>
    /// Bu vəzifədə <paramref name="permission"/> flag-i ÜMUMİYYƏTLƏ dəyişdirilə bilərmi —
    /// aktordan asılı OLMAYAN vəzifə qaydası (aktor qapıları <see cref="Grant"/>/<see cref="Revoke"/>-dadır).
    ///
    /// <para>
    /// Custom vəzifə — hər flag (struktur qadağalar sonra ayrıca yoxlanılır). Sistem vəzifəsi —
    /// yalnız <see cref="PermissionCatalog.IsAdjustableOnSystemRoles"/> siyahısı və YALNIZ
    /// şirkətin öz nüsxəsində (<see cref="TenantId"/> dolu).
    /// </para>
    ///
    /// <para>
    /// <b>Niyə şablon (<c>tenant_id IS NULL</c>) bağlıdır:</b> şablon bütün şirkətlərin
    /// ortaq mənbəyidir və yeni şirkət ondan kopyalanır. Bir şirkətin rəhbəri onu dəyişsəydi,
    /// qərar BAŞQA şirkətlərin gələcək vəzifələrinə sızardı. Anbar da bunu bloklayır
    /// (tenant scope-da şablon yazılmır) — burada yoxlama ekranın düyməni əvvəlcədən
    /// bağlaması və istifadəçiyə anlaşılan səbəb göstərməsi üçündür.
    /// </para>
    ///
    /// <para>
    /// Flag matrisi ekranı da MƏHZ bu metodu çağırır — iki yerdə iki ayrı qayda saxlasaydıq,
    /// ekran açıq göstərib use-case rədd edərdi (və ya əksinə).
    /// </para>
    /// </summary>
    public bool AllowsFlagChange(Permission permission)
        => !IsSystem || (TenantId is not null && PermissionCatalog.IsAdjustableOnSystemRoles(permission));

    /// <summary>Rol-un flag dəstinə kim toxuna bilər (SPEC §3 SEC-006).</summary>
    /// <exception cref="UnauthorizedAccessException">Aktor kifayət qədər yüksək pillədə deyilsə.</exception>
    public void AssertMayBeEditedBy(Position actor)
    {
        if (actor is null)
            throw new UnauthorizedAccessException(
                $"AKTOR KONTEKSTİ YOXDUR: '{Code}' rolunun icazələri aktor məlum olmadan dəyişdirilə bilməz.");

        if (actor.EffectiveSystemRole == SystemRole.Root)
            return;

        if (!actor.Outranks(this))
            throw new UnauthorizedAccessException(
                $"STRICT HIERARCHY GUARD: yalnız ciddi şəkildə aşağı pilləli rola toxunmaq olar " +
                $"(aktor={actor.Code}, hədəf={Code}).");
    }

    /// <summary>Mütləq ROOT_ONLY yoxlaması — iyerarxiyadan ayrı və ondan asılı deyil.</summary>
    /// <exception cref="UnauthorizedAccessException">Aktor Root deyilsə və ya hədəf rol Root deyilsə.</exception>
    public void AssertRootOnlyFlagAllowed(Permission permission, Position? actor)
    {
        var hardlock = PermissionCatalog.HardlockOf(permission);
        if (hardlock != HardlockLevel.RootOnly) return;

        var actorRole = actor?.EffectiveSystemRole;
        if (actorRole != SystemRole.Root)
            throw new UnauthorizedAccessException(
                $"HARDLOCK (ROOT_ONLY): '{PermissionCatalog.DbKey(permission)}' flag-inə yalnız Root toxuna bilər.");

        if (EffectiveSystemRole != SystemRole.Root)
            throw new UnauthorizedAccessException(
                $"HARDLOCK (ROOT_ONLY): '{PermissionCatalog.DbKey(permission)}' flag-i yalnız Root rolunda ola bilər " +
                $"— '{Code}' roluna əlavə edilə bilməz.");
    }

    public void Deactivate()
    {
        if (IsSystem)
            throw new InvalidOperationException($"Sistem rolu '{Code}' deaktiv edilə bilməz.");
        IsActive = false;
    }

    public override string ToString() => $"Position(code={Code}, priority={EffectiveSystemRole})";

    /// <summary>SPEC §3 defolt 7 sistem rolunun sabit adları.</summary>
    public static Position CreateSystemRole(SystemRole role, Guid? id = null) => new(
        id: id ?? Guid.NewGuid(),
        code: role.ToString().ToUpperInvariant(),
        nameAz: SystemRoleName(role),
        effectiveSystemRole: role,
        tenantId: null,
        isSystem: true,
        isCameraType: role == SystemRole.CameraOperator,
        isStoreTier: role == SystemRole.StoreManager || role == SystemRole.Seller,
        isActive: true);

    private static string SystemRoleName(SystemRole role) => role switch
    {
        SystemRole.Root => "Root",
        SystemRole.Ceo => "CEO",
        SystemRole.Admin => "Admin",
        SystemRole.HrAdmin => "HR Admin",
        SystemRole.StoreManager => "Mağaza Meneceri",
        SystemRole.CameraOperator => "Kamera Nəzarətçisi",
        SystemRole.Seller => "Satıcı",
        _ => role.ToString(),
    };
}
