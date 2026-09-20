using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// SPEC bölmə 3, 5 / Faza 6 — İstifadəçi & Rol İdarəetməsi (Python <c>user_management.py</c> köçürməsi, kompakt).
/// <para>
/// <b>İyerarxiya qaydası buraya da tətbiq olunur:</b> Strict Hierarchy Guard yalnız icazə
/// dəyişikliyinə deyil, İŞÇİ üzərindəki hər idarəetmə əməliyyatına aiddir — HR_Admin CEO-nun
/// şifrəsini sıfırlaya bilməz, əks halda icazə iyerarxiyası şifrə sıfırlama yolu ilə yan
/// keçilərdi (aşağı rütbəli şəxs yuxarıdakının hesabını ələ keçirir).
/// </para>
/// <para>
/// <b>Deaktiv etmə ≠ silmə:</b> işçi silinmir — <see cref="Employee.Deactivate"/> soft-delete.
/// Cərimə/xal/audit sətirləri <c>employee_id</c>-yə bağlıdır; fiziki silmə keçmiş cərimənin
/// «kimə yazıldığı» sualını cavabsız qoyardı.
/// </para>
/// <para>
/// <b>Öz hesabını deaktiv etmə qadağandır:</b> sistemin son adminini itirmək riski.
/// </para>
/// </summary>
public sealed class UserManagementUseCase
{
    public const int MinStatusChangeReasonLength = 10;

    private readonly IEmployeeRepository _employees;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;
    private readonly DualControlDeadlockGuardUseCase? _deadlockGuard;

    /// <param name="deadlockGuard">
    /// Y-08 — Dual-Control Deadlock Guard. Python <c>user_management</c> konstruktorunda da
    /// <c>deadlock_guard</c> parametri var idi; C# portunda guard DI-a qeydiyyatdan keçmiş,
    /// lakin HEÇ VAXT çağırılmamışdı. Nəticə: Admin
    /// <c>can_approve_dual_control_override</c>-in SON daşıyıcısını deaktiv edəndə heç bir
    /// xəbərdarlıq çıxmırdı və gözləyən manual vaxt düzəlişləri / cərimə etirazları / növbə
    /// dəyişmə sorğuları sonsuza qədər qərarsız qalırdı.
    /// <para>
    /// <b>Nullable-dir</b>: guard BLOKLAMIR, xəbərdarlıq verir — onun yoxluğu işçi
    /// idarəetməsini dayandırmamalıdır (mövcud test/bootstrap çağırışları da dəyişmir).
    /// </para>
    /// </param>
    public UserManagementUseCase(
        IEmployeeRepository employees, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit,
        DualControlDeadlockGuardUseCase? deadlockGuard = null)
    {
        _employees = employees;
        _clock = clock;
        _events = events;
        _audit = audit;
        _deadlockGuard = deadlockGuard;
    }

    public async Task<Employee> CreateEmployeeAsync(
        Guid tenantId, Employee actor, EmployeeDraft draft,
        string? initialPasswordHash = null, string? initialPinHash = null,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (draft is null) throw new ArgumentNullException(nameof(draft));
        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            throw new InvalidOperationException("Untrusted clock — işçi yaradıla bilməz.");
        RequirePermission(actor, Permission.CanManageEmployees, now);
        AssertMayAssignPosition(actor, draft.Position);

        var employee = new Employee(
            employeeId: draft.EmployeeId,
            tenantId: tenantId,
            position: draft.Position,
            name: draft.Name,
            storeId: draft.StoreId,
            username: draft.Username,
            notificationEmail: draft.NotificationEmail,
            hasPassword: initialPasswordHash is not null,
            hasPin: initialPinHash is not null,
            // Admin ilk şifrəni təyin edirsə, işçi onu DƏYİŞMƏLİDİR (SPEC bölmə 2).
            mustChangePassword: initialPasswordHash is not null,
            hireDate: draft.HireDate,
            dateOfBirth: draft.DateOfBirth,
            scheduledDeactivationDate: draft.ScheduledDeactivationDate,
            referredByEmployeeId: draft.ReferredByEmployeeId);

        // Y-11: profil və sirr BİR əməliyyatda yazılır. Əvvəlki `SaveAsync` + `UpdateCredentialsAsync`
        // ardıcıllığı Postgres-də mümkün deyildi — `chk_employee_auth` CHECK-i sirrsiz INSERT-i
        // rədd edir (bax IEmployeeRepository.CreateAsync).
        await _employees.CreateAsync(
            employee, initialPasswordHash, initialPinHash,
            employee.PinSecurity.PepperVersion, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(employee.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.created", actor.Id, auditScope, ct).ConfigureAwait(false);
        return employee;
    }

    /// <summary>
    /// HR/Admin tərəfindən BAŞQASININ profilinin redaktəsi — ad, bildiriş e-poçtu, mağaza.
    ///
    /// <para>
    /// <b>FOTO PARAMETRİ SİLİNDİ.</b> Metod əvvəl <c>string? profilePhotoUrl</c> qəbul edirdi
    /// və gövdəsində onu SÜKUTLA ATIRDI (<c>Employee.ProfilePhotoUrl</c> private setter-dir).
    /// Yəni çağıran «foto yeniləndi» sanır, heç nə yazılmırdı. Səssiz uğursuzluq imzadan
    /// tamamilə çıxarıldı: foto saxlanması real port tələb edir (fayl storage + URL yazımı)
    /// və o port yaradılana qədər BELƏ BİR VƏD VERİLMİR.
    /// </para>
    /// </summary>
    public async Task<Employee> UpdateProfileAsync(
        Guid tenantId, Employee actor, Guid employeeId, EmployeeName name,
        string? notificationEmail, Guid? storeId,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanManageEmployees, now);

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        employee.ChangeName(name);
        employee.SetNotificationEmail(notificationEmail);
        employee.ChangeStore(storeId);

        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.updated", actor.Id, auditScope, ct).ConfigureAwait(false);
        return employee;
    }

    /// <summary>
    /// İşçinin ÖZ əlaqə məlumatını redaktəsi — bildiriş e-poçtu.
    ///
    /// <para>
    /// <b>NİYƏ AYRI METOD, <see cref="UpdateProfileAsync"/> DEYİL:</b> o metod
    /// <see cref="Permission.CanManageEmployees"/> tələb edir və bu, doğrudur — başqasının
    /// profilini dəyişmək HR işidir. Lakin həmin qapı adi işçinin ÖZ e-poçtunu düzəltməsini
    /// də bloklayırdı: səhv yazılmış ünvana görə aylıq hesabatı heç vaxt almayan işçi onu
    /// özü düzəldə bilmirdi. Burada icazə bayrağı YOX, KİMLİK yoxlanılır.
    /// </para>
    ///
    /// <para>
    /// <b>AD, MAĞAZA və VƏZİFƏ QƏSDƏN DAXİL DEYİL.</b> İşçi özünü adlandıra bilsəydi, audit
    /// izindəki ad dəyişər və «kim etdi» sualı şübhəli olardı; mağazanı özü dəyişsəydi
    /// <see cref="StoreScope"/> əsaslı bütün süzgəclər (cərimə, tabel, hesabat) sürüşərdi.
    /// Bunlar HR/Admin qərarıdır və <see cref="UpdateProfileAsync"/>-dədir.
    /// </para>
    ///
    /// <para>Audit sətri ayrıca hərəkət kodu ilə yazılır — «işçi özü dəyişdi» ilə
    /// «HR dəyişdi» sonradan bir-birindən ayırd edilə bilməlidir.</para>
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">
    /// <paramref name="actor"/> ilə <paramref name="employeeId"/> eyni deyilsə.
    /// </exception>
    public async Task<Employee> UpdateOwnContactAsync(
        Guid tenantId, Employee actor, Guid employeeId, string? notificationEmail,
        CancellationToken ct = default)
    {
        if (actor.Id != employeeId)
        {
            throw new UnauthorizedAccessException(
                "Bu yol yalnız öz profiliniz üçündür. Başqasının məlumatını dəyişmək üçün " +
                "«İstifadəçi İdarəetməsi» ekranı və `can_manage_employees` səlahiyyəti lazımdır.");
        }

        var auditScope = TenantScope.Create(tenantId);
        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);

        // Dəyər həqiqətən dəyişməyibsə audit sətri YAZILMIR — məzmunsuz audit sətirləri
        // izi seyrəldir və «nə vaxt dəyişdi» sualını çətinləşdirir.
        //
        // Müqayisə NORMALLAŞDIRILMIŞ dəyərlə aparılır: `SetNotificationEmail` yazarkən
        // trim edir və boş sətri `null`-a çevirir. Xam giriş ilə saxlanılmış dəyəri
        // müqayisə etsəydik, «a@b.c» → « a@b.c » kimi görünüşdə fərqli, əslində eyni
        // dəyər hər dəfə saxta audit sətri yaradardı.
        var normalized = string.IsNullOrWhiteSpace(notificationEmail) ? null : notificationEmail.Trim();
        if (string.Equals(employee.NotificationEmail, normalized, StringComparison.Ordinal))
            return employee;

        employee.SetNotificationEmail(notificationEmail);

        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.self_contact_updated", actor.Id, auditScope, ct).ConfigureAwait(false);
        return employee;
    }

    /// <summary>
    /// İşçinin ÖZ profil şəklini dəyişməsi.
    ///
    /// <para>
    /// <b>Niyə ayrı metod:</b> <see cref="UpdateProfileAsync"/>
    /// <see cref="Permission.CanManageEmployees"/> tələb edir — başqasının profilini
    /// dəyişmək HR işidir. Öz şəklini qoymaq isə HR müraciəti tələb etməməlidir.
    /// <see cref="UpdateOwnContactAsync"/> ilə eyni naxış: icazə bayrağı YOX, KİMLİK
    /// yoxlanılır.
    /// </para>
    ///
    /// <para>
    /// <b>Şəkil <c>data:</c> URI kimi gəlir</b> — səbəb <see cref="Employee.SetProfilePhoto"/>
    /// şərhindədir (ayrıca storage qatı yoxdur; lokal yol başqa cihazda boş qalardı).
    /// Ölçü həddi domendədir, burada təkrarlanmır.
    /// </para>
    ///
    /// <para>Audit sətri «işçi özü dəyişdi» kimi ayrıca kodla yazılır — HR dəyişikliyindən
    /// sonradan ayırd edilə bilməlidir.</para>
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">
    /// <paramref name="actor"/> ilə <paramref name="employeeId"/> eyni deyilsə.
    /// </exception>
    public async Task<Employee> UpdateOwnPhotoAsync(
        Guid tenantId, Employee actor, Guid employeeId, string? photo,
        CancellationToken ct = default)
    {
        if (actor.Id != employeeId)
        {
            throw new UnauthorizedAccessException(
                "Bu yol yalnız öz profiliniz üçündür. Başqasının şəklini dəyişmək üçün "
                + "«İstifadəçi İdarəetməsi» ekranı və `can_manage_employees` səlahiyyəti lazımdır.");
        }

        var auditScope = TenantScope.Create(tenantId);
        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);

        var normalized = string.IsNullOrWhiteSpace(photo) ? null : photo.Trim();
        if (string.Equals(employee.ProfilePhotoUrl, normalized, StringComparison.Ordinal))
            return employee;

        // Domen yoxlayır (format + hədd) və uyğunsuzluqda istisna atır — mesaj olduğu kimi
        // istifadəçiyə çatır.
        employee.SetProfilePhoto(photo);

        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync(
            normalized is null ? "employee.self_photo_removed" : "employee.self_photo_updated",
            actor.Id, auditScope, ct).ConfigureAwait(false);

        return employee;
    }

    /// <summary>Rol dəyişikliyi — anti-fraud override-ları avtomatik silir və audit-ə yazır.</summary>
    public async Task<Employee> ChangePositionAsync(
        Guid tenantId, Employee actor, Guid employeeId, Position newPosition,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanManageRoles, now);
        AssertMayAssignPosition(actor, newPosition);

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        // Y-08 — kritik flagların DƏYİŞİKLİKDƏN ƏVVƏLKİ dəsti. Rol dəyişikliyi anti-fraud
        // override-larını silir və rol-defoltlarını tamamilə əvəz edir, ona görə «hansı flag
        // İTİRİLİR» sualına yalnız iki dəstin fərqi cavab verir.
        var heldBefore = CriticalFlagsHeldBy(employee, now);

        var removed = employee.ChangePosition(newPosition);

        // Guard SAXLAMADAN ƏVVƏL çağırılır: aqreqat yaddaşda dəyişib, baza hələ toxunulmayıb —
        // «dəyişiklik hələ baş verməyib» şərti (CheckBeforeFlagLossAsync sənədi) qorunur.
        var heldAfter = CriticalFlagsHeldBy(employee, now);
        await WarnOnDeadlockAsync(
            auditScope, heldBefore.Where(f => !heldAfter.Contains(f)).ToList(), ct).ConfigureAwait(false);

        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.position_changed", actor.Id, auditScope, ct).ConfigureAwait(false);
        if (removed.Count > 0)
            await _audit.WriteAsync("employee.anti_fraud_overrides_revoked", actor.Id, auditScope, ct).ConfigureAwait(false);
        return employee;
    }

    /// <summary>
    /// Admin-vasitəçili şifrə sıfırlama. Yeni şifrə hash-i infra qatında hesablanır (SEC-016)
    /// və porta hazır ötürülür — bu use case yalnız «kim kimə» qaydasını qoruyur.
    /// </summary>
    public async Task ResetPasswordAsync(
        Guid tenantId, Employee actor, Guid employeeId, string newPasswordHash,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (string.IsNullOrWhiteSpace(newPasswordHash))
            throw new ArgumentException("Şifrə hash-i boş ola bilməz.", nameof(newPasswordHash));

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanResetPassword, now);

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        // Admin təyin etdiyi şifrəni işçi ilk girişdə DƏYİŞMƏLİDİR.
        employee.MarkPasswordReset();
        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _employees.UpdateCredentialsAsync(
            auditScope, employee.Id, newPasswordHash, pinHash: null,
            employee.PinSecurity.PepperVersion, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.password_reset", actor.Id, auditScope, ct).ConfigureAwait(false);
    }

    public async Task ResetPinAsync(
        Guid tenantId, Employee actor, Guid employeeId, string newPinHash,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (string.IsNullOrWhiteSpace(newPinHash))
            throw new ArgumentException("PIN hash-i boş ola bilməz.", nameof(newPinHash));

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanResetPin, now);

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        employee.MarkPinSet();
        employee.RegisterSuccessfulPinAttempt(); // lockout təmizlənir
        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _employees.UpdateCredentialsAsync(
            auditScope, employee.Id, passwordHash: null, pinHash: newPinHash,
            employee.PinSecurity.PepperVersion, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.pin_reset", actor.Id, auditScope, ct).ConfigureAwait(false);
    }

    public async Task<Employee> DeactivateAsync(
        Guid tenantId, Employee actor, Guid employeeId, string reason,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanManageEmployees, now);

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinStatusChangeReasonLength)
            throw new InvalidOperationException(
                $"Deaktivasiya səbəbi minimum {MinStatusChangeReasonLength} simvol olmalıdır.");

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);
        if (employee.Id == actor.Id)
            throw new InvalidOperationException(
                "İstifadəçi öz hesabını deaktiv edə bilməz — sistemin son adminini itirmək riski.");

        // Y-08: deaktivasiya işçinin BÜTÜN kritik flaglarını sistemdən çıxarır (deaktiv hesab
        // aktiv daşıyıcı sayılmır). Guard hələ SAXLAMADAN ƏVVƏL çağırılır.
        await WarnOnDeadlockAsync(auditScope, CriticalFlagsHeldBy(employee, now), ct).ConfigureAwait(false);

        employee.Deactivate();
        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.deactivated", actor.Id, auditScope, ct).ConfigureAwait(false);
        return employee;
    }

    public async Task<Employee> ReactivateAsync(
        Guid tenantId, Employee actor, Guid employeeId, string reason,
        CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        RequirePermission(actor, Permission.CanManageEmployees, now);

        var cleaned = (reason ?? string.Empty).Trim();
        if (cleaned.Length < MinStatusChangeReasonLength)
            throw new InvalidOperationException(
                $"Bərpa səbəbi minimum {MinStatusChangeReasonLength} simvol olmalıdır.");

        var employee = await Load(tenantId, employeeId, ct).ConfigureAwait(false);
        AssertMayManage(actor, employee);

        if (!employee.Activate())
        {
            // İdempotent: artıq aktiv hesabda heç nə dəyişmir, audit sətri də YAZILMIR.
            return employee;
        }

        await _employees.SaveAsync(employee, ct).ConfigureAwait(false);
        await _audit.WriteAsync("employee.reactivated", actor.Id, auditScope, ct).ConfigureAwait(false);
        return employee;
    }

    // ─────────────────────────── Y-08 deadlock guard ─────────────────────────── //

    /// <summary>
    /// Subyektin HAZIRDA daşıdığı kritik flaglar (<see cref="DeadlockCriticalFlags.Ordered"/>).
    /// <para>
    /// Sual EFFEKTİV icazə ilə verilir (<see cref="Employee.HasPermission"/>) — rol-defoltu tək
    /// başına oxumaq layihədə artıq bir neçə dəfə edilmiş səhvdir: fərdi <c>DENY</c> görünmür,
    /// fərdi <c>GRANT</c> isə itir. Kataloqda olmayan flag kodu SÜKUTLA atılmır, sadəcə
    /// «daşınmır» sayılır: guard-ın işi mövcud flagların örtüyünü ölçməkdir, kataloqu
    /// doğrulamaq deyil.
    /// </para>
    /// </summary>
    private static IReadOnlyList<string> CriticalFlagsHeldBy(Employee employee, DateTimeOffset now)
    {
        var held = new List<string>();
        foreach (var flag in DeadlockCriticalFlags.Ordered)
        {
            if (!PermissionCatalog.TryFromDbKey(flag.FlagCode, out var permission)) continue;
            if (employee.HasPermission(permission, now)) held.Add(flag.FlagCode);
        }
        return held;
    }

    /// <summary>
    /// Y-08 — guard-ı çağırır. <b>BLOKLAMIR</b> (guard-ın öz davranış qərarı): xəbərdarlıq
    /// audit jurnalına və <c>security_events</c>-ə yazılır, əməliyyat davam edir.
    /// <para>
    /// <b>İstisna udulmur.</b> Guard-ın uğursuzluğu <c>IAuditLog</c> yazısının uğursuzluğudur
    /// və o, layihədə fail-closed-dur — «xəbərdarlıq verildi» iddiası izsiz qala bilməz.
    /// </para>
    /// </summary>
    private async Task WarnOnDeadlockAsync(
        TenantScope scope, IReadOnlyList<string> losingFlags, CancellationToken ct)
    {
        if (_deadlockGuard is null || losingFlags.Count == 0) return;
        await _deadlockGuard.CheckBeforeFlagLossAsync(scope, losingFlags, ct).ConfigureAwait(false);
    }

    private async Task<Employee> Load(Guid tenantId, Guid employeeId, CancellationToken ct)
    {
        return await _employees.GetByIdAsync(tenantId, employeeId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("İşçi tapılmadı.");
    }

    private static void RequirePermission(Employee actor, Permission permission, DateTimeOffset now)
    {
        if (actor is null) throw new ArgumentNullException(nameof(actor));
        if (!actor.HasPermission(permission, now))
            throw new UnauthorizedAccessException(
                $"«{PermissionCatalog.DbKey(permission)}» səlahiyyəti yoxdur.");
    }

    /// <summary>Strict Hierarchy + Self-Escalation Guard — HR_Admin CEO-nu idarə edə bilməz.</summary>
    private static void AssertMayManage(Employee actor, Employee subject)
    {
        // Self-escalation: aktoru öz-özünə tətbiq edə bilər (öz profilinə baxış Employee.Profile-də), lakin
        // aşağı rütbəli hesab yuxarıdakının hesabını ələ keçirməməlidir.
        if (actor.Id == subject.Id) return;
        if (actor.Position.EffectiveSystemRole == SystemRole.Root) return;
        if (!actor.Outranks(subject))
            throw new UnauthorizedAccessException(
                $"Strict Hierarchy Guard: aktor '{actor.Position.Code}' " +
                $"hədəf '{subject.Position.Code}' üzərində əməliyyat apara bilməz.");
    }

    private static void AssertMayAssignPosition(Employee actor, Position position)
    {
        if (actor.Position.EffectiveSystemRole == SystemRole.Root) return;
        if (!actor.Position.Outranks(position))
            throw new UnauthorizedAccessException(
                $"Aktor '{actor.Position.Code}' bu vəzifəni ('{position.Code}') təyin edə bilməz.");
    }
}

/// <summary>Yeni/redaktə olunan işçi forması — ekranın topladığı sahələr.</summary>
public sealed record EmployeeDraft(
    Guid EmployeeId,
    Position Position,
    EmployeeName Name,
    Guid? StoreId = null,
    string? Username = null,
    string? NotificationEmail = null,
    DateOnly? HireDate = null,
    DateOnly? DateOfBirth = null,
    DateOnly? ScheduledDeactivationDate = null,
    Guid? ReferredByEmployeeId = null);
