using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Domain.Employees;

/// <summary>
/// İşçi aqreqatı — SPEC §2/§3/§4. Python <c>domain/entities/employee.py</c> köçürməsi.
/// <para>
/// <b>İKİ AYRI AUTENTİFİKASİYA KONTEKSTİ (SPEC §2):</b>
/// <list type="bullet">
/// <item><b>Kiosk PIN:</b> 4 rəqəm, YALNIZ İcazə/Qayıdış və Morning Check-in axını
/// üçün. Mağaza meneceri daxil bütün rollar. Admin panelə girişə İSTİFADƏ OLUNMUR.</item>
/// <item><b>Admin-tier:</b> istifadəçi adı + güclü şifrə (SEC-016). Kamera
/// Nəzarətçisi də bu tier-dədir.</item>
/// </list>
/// </para>
/// <para>
/// <b>Notification email autentifikasiyadan ayrılıb (SEC-016):</b>
/// <see cref="NotificationEmail"/> yalnız bildiriş ünvanıdır — girişə TƏSİRİ
/// YOXDUR və boş ola bilər.
/// </para>
/// <para>
/// <b>Effektiv icazə:</b> rol-defolt + fərdi override (override üstündür).
/// </para>
/// </summary>
public sealed class Employee : AggregateRoot
{
    /// <summary>Kiosk PIN-i olmayan, YALNIZ admin-tier ilə girən rollar (SPEC §2).</summary>
    public static readonly IReadOnlySet<SystemRole> AdminTierRoles = new HashSet<SystemRole>
    {
        SystemRole.Root, SystemRole.Ceo, SystemRole.Admin, SystemRole.HrAdmin, SystemRole.CameraOperator,
    };

    private readonly Dictionary<Permission, PermissionOverride> _overrides = new();
    private readonly HashSet<Guid> _assignedStoreIds = new();

    public Employee(
        Guid employeeId,
        Guid tenantId,
        Position position,
        EmployeeName name,
        Guid? storeId = null,
        string? username = null,
        string? notificationEmail = null,
        bool hasPassword = false,
        bool hasPin = false,
        bool mustChangePassword = false,
        bool isActive = true,
        string? profilePhotoUrl = null,
        DateOnly? hireDate = null,
        DateOnly? dateOfBirth = null,
        DateOnly? scheduledDeactivationDate = null,
        Guid? referredByEmployeeId = null,
        DateTimeOffset? dataAnonymizedAt = null)
    {
        Id = employeeId;
        TenantId = tenantId;
        Position = position ?? throw new ArgumentNullException(nameof(position));
        Name = name;
        StoreId = storeId;
        Username = string.IsNullOrWhiteSpace(username) ? null : username.Trim().ToLowerInvariant();
        NotificationEmail = string.IsNullOrWhiteSpace(notificationEmail) ? null : notificationEmail.Trim();
        HasPassword = hasPassword;
        HasPin = hasPin;
        MustChangePassword = mustChangePassword;
        IsActive = isActive;
        ProfilePhotoUrl = profilePhotoUrl;
        HireDate = hireDate;
        DateOfBirth = dateOfBirth;
        ScheduledDeactivationDate = scheduledDeactivationDate;
        ReferredByEmployeeId = referredByEmployeeId;
        DataAnonymizedAt = dataAnonymizedAt;

        PinSecurity = new PinSecurityState();

        AssertHasAuthenticationMethod();
    }

    /// <summary>
    /// YALNIZ SƏLAHİYYƏT YOXLAMASI ÜÇÜN aktor — saxlanılan işçi qeydi DEYİL.
    ///
    /// <para>
    /// <b>Nə sınmışdı (sahib bildirdi, 2026-09-22).</b> UI qatı səlahiyyət yoxlamasına
    /// aktor ötürmək üçün <c>new Employee(…)</c> ilə süni obyekt qururdu. Konstruktor isə
    /// <see cref="AssertHasAuthenticationMethod"/> işlədir: ya PIN, ya da
    /// <b>istifadəçi adı + şifrə</b>. Yeddi çağırış yerindən beşi <c>hasPin: true</c>
    /// yazıb təsadüfən keçirdi; İKİSİ <c>hasPassword: true</c> yazmışdı, istifadəçi adı
    /// isə vermirdi — və onlar HƏMİŞƏ istisna atırdı:
    /// «Vəzifə dəyişikliyi uğursuz oldu» (<c>UserManagementViewModel</c>) və işçi profili
    /// ekranı. Yəni bütöv iki ekranın yazma tərəfi ölü idi, səbəb isə hədəf işçiyə aid
    /// görünürdü — halbuki problem AKTOR obyektində idi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə invariant burada tətbiq olunmur.</b> Qayda SAXLANILAN işçi üçündür: hesabı
    /// olan, lakin daxil ola bilməyən sətir mənasızdır. Səlahiyyət subyekti isə sətir
    /// deyil — o, yalnız KİMLİK və VƏZİFƏ daşıyır (<c>RoleGuard</c>, <c>PermissionGuard</c>
    /// məhz bunlara baxır). Aktorun necə daxil olduğu bu yoxlamalara dəxli yoxdur, çünki
    /// o, ARTIQ daxil olub.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə adlandırılmış fabrika, niyə «düzgün bayraq yaz» deyil.</b> Çağıran hər
    /// dəfə <c>hasPin</c> ilə <c>hasPassword</c> arasında seçim etməli olsaydı, tələ
    /// qalardı — bir dəfə səhv seçim yenidən ölü ekran verərdi. Burada seçim YOXDUR.
    /// </para>
    /// </summary>
    public static Employee ForAuthorization(Guid actorId, Guid tenantId, Position position)
    {
        if (position is null) throw new ArgumentNullException(nameof(position));

        // PIN bayrağı QOYULUR ki, obyekt öz-özü ilə ziddiyyətli olmasın: aktor sistemə
        // onsuz da daxil olub, yəni bir autentifikasiya vasitəsi mövcuddur. Hansı olduğu
        // UI qatına məlum deyil və bu yoxlamalarda istifadə olunmur.
        return new Employee(
            employeeId: actorId,
            tenantId: tenantId,
            position: position,
            name: new EmployeeName("Aktor", "Sessiya"),
            hasPin: true);
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Position Position { get; private set; }
    public EmployeeName Name { get; private set; }
    public Guid? StoreId { get; private set; }
    public string? Username { get; private set; }
    public string? NotificationEmail { get; private set; }
    public bool HasPassword { get; private set; }
    public bool HasPin { get; private set; }
    public bool MustChangePassword { get; set; }
    public bool IsActive { get; private set; }
    public string? ProfilePhotoUrl { get; private set; }
    public DateOnly? HireDate { get; }
    public DateOnly? DateOfBirth { get; private set; }
    public DateOnly? ScheduledDeactivationDate { get; set; }
    public Guid? ReferredByEmployeeId { get; }
    public DateTimeOffset? DataAnonymizedAt { get; private set; }

    /// <summary>PIN lockout vəziyyəti (SPEC §2: 5 səhv → 15 dəqiqə).</summary>
    public PinSecurityState PinSecurity { get; }

    /// <summary>Fərdi override-lərin oxu-yönlü görüntüsü.</summary>
    public IReadOnlyDictionary<Permission, PermissionOverride> Overrides =>
        new ReadOnlyDictionary<Permission, PermissionOverride>(_overrides);

    /// <summary>Kamera operatoruna təyin edilmiş mağazalar (çox-mağazalı, SPEC §4).</summary>
    public IReadOnlySet<Guid> AssignedStoreIds => _assignedStoreIds;

    public string FullName => Name.Full;

    // -------------------- autentifikasiya --------------------

    /// <summary>DB-dəki <c>chk_employee_auth</c> ilə eyni invariant.</summary>
    private void AssertHasAuthenticationMethod()
    {
        if (!HasPin && !(Username is not null && HasPassword))
            throw new InvalidOperationException(
                "İşçinin ən azı bir autentifikasiya vasitəsi olmalıdır (PIN, və ya istifadəçi adı + şifrə).");
    }

    /// <summary>Bu rol admin panelə istifadəçi adı + şifrə ilə girməlidirmi (SPEC §2).</summary>
    public bool RequiresAdminTierAuth => AdminTierRoles.Contains(Position.EffectiveSystemRole);

    /// <summary>
    /// Kiosk PIN handshake-i bu işçi üçün mümkündürmü.
    /// Kamera Nəzarətçisi SPEC §2-də sadə PIN-dən istisna edilib.
    /// </summary>
    public bool CanUseKioskPin =>
        HasPin && Position.EffectiveSystemRole != SystemRole.CameraOperator;

    /// <summary>Admin panelə giriş ön-şərtləri.</summary>
    public void AssertAdminLoginAllowed()
    {
        if (!IsActive)
            throw new InvalidOperationException("Hesab deaktiv edilib.");
        if (Username is null || !HasPassword)
            throw new InvalidOperationException(
                "Admin girişi üçün istifadəçi adı və şifrə təyin edilməlidir.");
    }

    // -------------------- PIN lockout --------------------

    /// <summary>
    /// Səhv PIN cəhdini qeyd edir. Kilidləndisə <c>true</c> qaytarır.
    /// Limitlər ISystemLimits-dən oxunmalıdır — burada verilən <paramref name="maxAttempts"/>/
    /// <paramref name="lockoutMinutes"/> use case tərəfindən ötürülür (SPEC defoltu: 5/15).
    /// </summary>
    public bool RegisterFailedPinAttempt(DateTimeOffset nowUtc, int maxAttempts, int lockoutMinutes)
    {
        if (nowUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Vaxt UTC olmalıdır.", nameof(nowUtc));
        PinSecurity.FailedAttempts += 1;
        if (PinSecurity.FailedAttempts >= maxAttempts)
        {
            PinSecurity.LockedUntilUtc = nowUtc.AddMinutes(lockoutMinutes);
            return true;
        }
        return false;
    }

    public void RegisterSuccessfulPinAttempt()
    {
        PinSecurity.FailedAttempts = 0;
        PinSecurity.LockedUntilUtc = null;
    }

    public bool IsPinLocked(DateTimeOffset nowUtc) => PinSecurity.IsLocked(nowUtc);

    // -------------------- icazələr --------------------

    /// <summary>
    /// Fərdi grant/deny əlavə edir. AKTOR YOXLAMASI (Hierarchy/Self-Escalation) BURADA
    /// APARILMIR — use case səviyyəsindədir (SPEC §3).
    /// </summary>
    public void ApplyOverride(PermissionOverride @override)
    {
        _overrides[@override.Permission] = @override;
    }

    public void RemoveOverride(Permission permission) => _overrides.Remove(permission);

    /// <summary>
    /// Rolu dəyişir və yeni rolda qadağan olan override-ları silir (SPEC §3 anti-fraud).
    /// </summary>
    /// <returns>Silinən flag-lərin siyahısı — çağıran onları audit-ə yazır.</returns>
    public IReadOnlyList<Permission> ChangePosition(Position position)
    {
        Position = position ?? throw new ArgumentNullException(nameof(position));
        var removed = new List<Permission>();
        foreach (var flag in new List<Permission>(_overrides.Keys))
        {
            var descriptor = PermissionCatalog.ByPermission[flag];
            var isStoreTier = position.IsStoreTier
                              || position.EffectiveSystemRole == SystemRole.StoreManager
                              || position.EffectiveSystemRole == SystemRole.Seller;
            if (descriptor.IsAntiFraud && isStoreTier)
            {
                _overrides.Remove(flag);
                removed.Add(flag);
                continue;
            }
            if (descriptor.Hardlock == HardlockLevel.RootOnly
                && position.EffectiveSystemRole != SystemRole.Root)
            {
                _overrides.Remove(flag);
                removed.Add(flag);
            }
        }
        return removed;
    }

    /// <summary>
    /// EFFEKTİV icazə: kamera-only hardlock → fərdi override → rol-defolt → <c>false</c>.
    /// SPEC §3: "Fərdi override rol-səviyyəli defolt icazədən üstün olur."
    /// <para>
    /// <b>Senior review #4 fix:</b> əvvəl burada camera-only yoxlaması YOX idi — yalnız
    /// <see cref="ChangePosition"/> override-ları təmizləyirdi, POSITION-dan gələn flag-ə
    /// (<c>Position.HasFlag</c>) isə heç kim toxunmurdu. Legacy/korlanmış positions sətri
    /// (və ya DB-yə birbaşa yazılmış flag) Mağaza Menecerinə <c>can_issue_fines</c> verə
    /// bilirdi. CLAUDE.md qırmızı xətti: Mağaza Meneceri/Satıcı qayıdış təsdiqi, vaxt
    /// override-i və cərimə vermə flag-lərini HEÇ VAXT daşıya bilməz — ona görə yoxlama
    /// SAXLANMA anında deyil, İSTİFADƏ anında da tətbiq olunur.
    /// </para>
    /// </summary>
    public bool HasPermission(Permission permission, DateTimeOffset nowUtc)
    {
        // Hardlock hər şeydən öncə: nə override, nə position flag-i onu aça bilməz.
        if (IsAntiFraudForbidden(permission)) return false;

        if (_overrides.TryGetValue(permission, out var @override) && @override.IsActive(nowUtc))
            return @override.Effect == PermissionEffect.Grant;
        // Naməlum rol (legacy DB) → fail-closed false; əvvəl birbaşa indexer
        // KeyNotFoundException atırdı.
        return Position.HasFlag(permission)
               || PermissionGuard.HasDefault(Position.EffectiveSystemRole, permission);
    }

    /// <summary>
    /// SEC-001 anti-fraud: anti-fraud flag store-tier rolda (Mağaza Meneceri, Satıcı və
    /// «store-tier» işarəli custom rol) heç bir yolla effektiv ola bilməz.
    /// Naməlum flag <see cref="PermissionCatalog.IsAntiFraud"/> tərəfindən anti-fraud
    /// sayılır (fail-closed) — bilinməyən flag store-tier rola sızmasın.
    /// <para>
    /// <b>K-05:</b> əvvəl burada <c>IsCameraOnly</c> oxunurdu; həmin bayraq o vaxt
    /// anti-fraud mənasını daşıyırdı. Bayraqlar üçə bölündükdən sonra doğru olan
    /// <see cref="PermissionCatalog.IsAntiFraud"/>-dır — <c>IsCameraOnly</c> indi
    /// «yalnız kamera rolunda ola bilər» deməkdir və burada işlədilsəydi qapı açılardı.
    /// </para>
    /// </summary>
    private bool IsAntiFraudForbidden(Permission permission)
    {
        if (!PermissionCatalog.IsAntiFraud(permission)) return false;
        var role = Position.EffectiveSystemRole;
        return Position.IsStoreTier
               || role == SystemRole.StoreManager
               || role == SystemRole.Seller;
    }

    public int Priority => Position.Priority;

    /// <summary>Strict Hierarchy Guard: bərabər pillə <c>false</c> qaytarır.</summary>
    public bool Outranks(Employee other)
    {
        if (other is null) throw new ArgumentNullException(nameof(other));
        return Position.Outranks(other.Position);
    }

    // -------------------- kamera operatoru: mağaza scope --------------------

    /// <summary>Kamera Operatoruna mağaza təyin edir (SPEC §4 çox-mağazalı).</summary>
    public void AssignStore(Guid storeId)
    {
        if (Position.EffectiveSystemRole != SystemRole.CameraOperator)
            throw new InvalidOperationException(
                $"Mağaza təyinatı yalnız Kamera Operatoru üçündür — cari rol: {Position.Code}.");
        _assignedStoreIds.Add(storeId);
    }

    public void UnassignStore(Guid storeId) => _assignedStoreIds.Remove(storeId);

    /// <summary>
    /// DEFOLT-TƏHLÜKƏSİZ (SPEC §4): kamera operatoru üçün təyinat yoxdursa
    /// HEÇ NƏ görünmür.
    /// </summary>
    public bool CanSeeStore(Guid storeId)
    {
        if (Position.EffectiveSystemRole == SystemRole.CameraOperator)
            return _assignedStoreIds.Contains(storeId);
        return StoreId == storeId;
    }

    // -------------------- profil --------------------

    public void ChangeName(EmployeeName name) => Name = name;

    public void ChangeStore(Guid? storeId) => StoreId = storeId;

    public void SetUsername(string? username)
    {
        Username = string.IsNullOrWhiteSpace(username) ? null : username.Trim().ToLowerInvariant();
        AssertHasAuthenticationMethod();
    }

    public void SetNotificationEmail(string? email) =>
        NotificationEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim();

    /// <summary>
    /// Profil şəklinin maksimum uzunluğu (işarə) — <c>data:</c> URI üçün praktiki hədd.
    ///
    /// <para>
    /// <b>Root parametri DEYİL</b> (CLAUDE.md §5 «üçüncü hal»): bu, biznes qərarı yox,
    /// sətir sütununun fiziki qorunmasıdır. Root onu qaldırsaydı, bir işçi sətri
    /// meqabaytlarla base64 daşıyar və `employees` üzərindəki HƏR sorğu (login, siyahı,
    /// tabel) həmin yükü çəkərdi — profil şəkli bütün sistemi yavaşladardı.
    /// </para>
    /// <para>
    /// 64 KB seçilib: 256×256 JPEG (q≈82) base64-də təxminən 20–34 KB tutur, yəni hədd
    /// normal şəkli HEÇ VAXT kəsmir, yalnız sui-istifadəni dayandırır.
    /// </para>
    /// </summary>
    public const int MaxProfilePhotoLength = 64 * 1024;

    /// <summary>
    /// Profil şəkli. Qəbul olunur: <c>data:image/…;base64,…</c> və ya <c>http(s)://…</c>.
    ///
    /// <para>
    /// <b>Niyə <c>data:</c> URI dəstəklənir:</b> `profile_photo_url` Supabase Storage üçün
    /// nəzərdə tutulmuşdu, lakin tətbiqdə yeganə yükləmə qatı (Drive) cərimə sübutuna
    /// bağlıdır. Lokal fayl yolu yazsaydıq şəkil yalnız BİR kompüterdə görünərdi — bazada
    /// «var», praktikada yox. Data URI bu düyünü açır: şəkil sətrin ÖZÜNDƏDİR, ona görə
    /// hər cihazda, əlavə infrastruktur olmadan görünür.
    /// </para>
    ///
    /// <para>
    /// <b>Sxem faylı yolu QƏBUL EDİLMİR</b> (<c>file:</c>, `C:\…`): məhz yuxarıdakı səbəb —
    /// sükutla «işləyir» görünüb başqa maşında boş qalardı. Səbəb açıq istisna ilə deyilir.
    /// </para>
    /// </summary>
    public void SetProfilePhoto(string? photo)
    {
        if (string.IsNullOrWhiteSpace(photo)) { ProfilePhotoUrl = null; return; }

        var value = photo.Trim();

        if (value.Length > MaxProfilePhotoLength)
        {
            throw new ArgumentException(
                $"Profil şəkli çox böyükdür ({value.Length} işarə, hədd {MaxProfilePhotoLength}). "
                + "Şəkil kiçildilməlidir.", nameof(photo));
        }

        var ok = value.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
              || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
              || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        if (!ok)
        {
            throw new ArgumentException(
                "Profil şəkli yalnız `data:image/…` və ya `http(s)://…` ola bilər. "
                + "Lokal fayl yolu qəbul edilmir — şəkil yalnız bir kompüterdə görünərdi.",
                nameof(photo));
        }

        ProfilePhotoUrl = value;
    }

    public void MarkPasswordSet() { HasPassword = true; MustChangePassword = false; }

    public void MarkPasswordReset() { HasPassword = true; MustChangePassword = true; }

    public void MarkPinSet() => HasPin = true;

    public void Deactivate() => IsActive = false;

    /// <summary>
    /// İşçini yenidən aktivləşdirir. Artıq aktivdirsə <c>false</c> qaytarır
    /// (idempotent — audit sətri yalnız həqiqi dəyişiklikdə yazılır).
    /// </summary>
    public bool Activate()
    {
        if (IsActive) return false;
        IsActive = true;
        return true;
    }

    /// <summary>
    /// SPEC §3.2 — retensiya müddəti keçmiş deaktiv işçinin PII sahələrini təmizləyir.
    /// İdempotent: artıq anonimləşdirilmiş işçidə <c>false</c> qaytarır.
    /// </summary>
    public bool AnonymizePersonalData(DateTimeOffset nowUtc)
    {
        if (IsActive)
            throw new InvalidOperationException(
                "Aktiv işçinin şəxsi məlumatı anonimləşdirilə bilməz.");
        if (DataAnonymizedAt is not null) return false;

        Name = EmployeeName.Anonymized;
        NotificationEmail = null;
        ProfilePhotoUrl = null;
        DateOfBirth = null;
        DataAnonymizedAt = nowUtc.ToUniversalTime();
        return true;
    }

    public override string ToString() => $"Employee(id={Id}, role={Position.Code})";
}

/// <summary>PIN lockout vəziyyəti (SPEC §2). Mutable — Employee-nin daxili state-i.</summary>
public sealed class PinSecurityState
{
    public int FailedAttempts { get; set; }
    public DateTimeOffset? LockedUntilUtc { get; set; }
    public int PepperVersion { get; set; } = 1;

    public bool IsLocked(DateTimeOffset nowUtc) =>
        LockedUntilUtc is DateTimeOffset until && nowUtc < until;
}

/// <summary>Fərdi grant/deny — rol-defoltdan üstündür.</summary>
public sealed record PermissionOverride(
    Permission Permission,
    PermissionEffect Effect,
    Guid GrantedBy,
    DateTimeOffset? ExpiresAt = null)
{
    public bool IsActive(DateTimeOffset nowUtc) =>
        ExpiresAt is null || nowUtc < ExpiresAt;
}

public enum PermissionEffect
{
    Grant = 0,
    Deny = 1,
}
