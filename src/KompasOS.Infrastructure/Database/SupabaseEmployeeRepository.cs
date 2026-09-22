using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// Y-11 — <see cref="IEmployeeRepository"/>-nin İLK Postgres implementasiyası.
///
/// <para>
/// <b>NİYƏ BU FAYL VAR.</b> Portun yeganə implementasiyası
/// <c>InMemoryEmployeeRepository</c> idi (Y-11-də SİLİNDİ): boş <c>ConcurrentDictionary</c>, DI-da
/// singleton, heç vaxt doldurulmurdu. <c>GetByIdAsync</c> HƏMİŞƏ <c>null</c> qaytarırdı, yəni
/// <see cref="KompasOS.Core.UseCases.UserManagementUseCase"/>-in HƏR yolu
/// («İşçi tapılmadı») ilə dayanırdı: HR nə PIN, nə şifrə sıfırlaya, nə işçini deaktiv edə,
/// nə də rolunu dəyişə bilirdi. Eyni səbəbdən <c>BulkOperationsUseCase</c>,
/// <c>PerformanceReviewsUseCase</c>, <c>DashboardLayoutUseCase</c> və
/// <c>EmployeeProfileViewModel</c> real məlumatla HEÇ VAXT icra olunmamışdı — həmin
/// modullardakı RBAC qapıları da praktikada sınaqdan keçməmişdi.
/// </para>
///
/// <para>
/// <b>SÜTUN ADLARI TƏXMİN EDİLMİR.</b> Canlı <c>kompasos.employees</c> (34 sütun) sxem
/// snapshot-ından götürülüb və <see cref="SupabaseEmployeeCredentialsStore"/> /
/// <see cref="SupabaseEmployeeDirectory"/> ilə eyni adları işlədir:
/// <c>pin_failed_attempts</c> (<c>failed_pin_attempts</c> DEYİL), <c>pepper_version</c>,
/// <c>data_anonymized_at</c>, <c>scheduled_deactivation_date</c>,
/// <c>referred_by_employee_id</c>. Rol sütunu <c>employees</c>-də YOXDUR — vəzifə
/// <see cref="IPositionRepository"/> vasitəsilə <c>kompasos.positions</c> +
/// <c>position_permissions</c>-dan bərpa olunur (login yolu ilə EYNİ mənbə).
/// </para>
///
/// <para>
/// <b>TENANT İZOLYASİYASI.</b> Hər sorğu <see cref="NpgsqlDataSourceExtensions.OpenScopedAsync"/>
/// ilə açılır (<c>app.tenant_id</c> GUC → RLS) VƏ SQL-də <c>tenant_id = @tenantId</c> sərt
/// filtri daşıyır (defense-in-depth). Root scope BURADA FAIL-CLOSED rədd edilir: işçi
/// aqreqatı bir kirayəçinin daxili faktıdır və bu portun bütün istehlakçıları (şifrə/PIN
/// sıfırlama, deaktivasiya, rol dəyişikliyi) məhz kirayəçi daxilində qərar verir.
/// </para>
///
/// <para>
/// <b>SAVE ≠ CREATE.</b> <see cref="SaveAsync"/> saf <c>UPDATE</c>-dir. Səbəb sxemdəki
/// <c>chk_employee_auth</c> CHECK-idir (<c>pin_hash IS NOT NULL OR (username IS NOT NULL AND
/// password_hash IS NOT NULL)</c>): sirrsiz <c>INSERT</c> həmişə <c>23514</c> ilə çökərdi,
/// çünki hash-lər porta AYRICA (<see cref="UpdateCredentialsAsync"/>) verilir. Ona görə
/// yaradılış <see cref="CreateAsync"/>-dədir və profil + sirr sətrini BİR atomar
/// <c>INSERT</c>-lə yazır. Sıfır sətir dəyişən <c>UPDATE</c> SÜKUTLA keçmir — istisna atılır,
/// əks halda UI «yadda saxlanıldı» göstərər, baza isə toxunulmamış qalardı.
/// </para>
/// </summary>
public sealed class SupabaseEmployeeRepository : TenantScopedRepositoryBase, IEmployeeRepository
{
    private readonly IConfigManager _config;
    private readonly IPositionRepository _positions;
    private readonly ILogger<SupabaseEmployeeRepository> _log;

    public SupabaseEmployeeRepository(
        IConfigManager config,
        IPositionRepository positions,
        ILogger<SupabaseEmployeeRepository> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _positions = positions ?? throw new ArgumentNullException(nameof(positions));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    // ─────────────────────────── SQL (test ilə kilidlənir) ─────────────────────────── //

    /// <summary>
    /// Aqreqatın oxu sütunları — SIRA <see cref="ReadRowAsync"/>-un ordinal-larına bağlıdır.
    /// <para>
    /// <c>username</c> və <c>notification_email</c> canlı sxemdə <c>citext</c>-dir; <c>::text</c>
    /// cast-ı Npgsql-in extension tipi üçün handler axtarmasının qarşısını alır.
    /// </para>
    /// <para>
    /// <b>Hash-lər SEÇİLMİR</b> — yalnız <c>IS NOT NULL</c> boolean-ı. SPEC SEC-016: sirr
    /// aqreqata düşməməlidir ki, təsadüfən log-a və ya DTO-ya çıxmasın.
    /// </para>
    /// </summary>
    public const string SelectColumns = @"
        SELECT e.id, e.tenant_id, e.position_id, e.first_name, e.last_name, e.store_id,
               e.username::text, e.notification_email::text,
               (e.password_hash IS NOT NULL), (e.pin_hash IS NOT NULL),
               e.must_change_password, e.is_active, e.profile_photo_url,
               e.hire_date, e.date_of_birth, e.scheduled_deactivation_date,
               e.referred_by_employee_id, e.data_anonymized_at,
               e.pin_failed_attempts, e.pin_locked_until, e.pepper_version
          FROM kompasos.employees e";

    /// <summary>Tək işçi — PK + MƏCBURİ tenant filtri.</summary>
    public const string SelectByIdSql = SelectColumns + @"
         WHERE e.id = @id AND e.tenant_id = @tenantId";

    /// <summary>
    /// Admin girişi üçün ad axtarışı. <c>@u::citext</c> cast-ı qəsdəndir: sütun <c>citext</c>-dir,
    /// müqayisə hərf registrindən asılı olmamalıdır (<c>chk_employee_username</c> da citext
    /// regex-i ilə yazılıb) və cast indeksi işlək saxlayır.
    /// </summary>
    public const string SelectByUsernameSql = SelectColumns + @"
         WHERE e.username = @u::citext AND e.tenant_id = @tenantId";

    /// <summary>
    /// Kiosk PIN namizədləri. <c>pin_hash IS NOT NULL</c> filtri SQL-dədir — PIN-siz işçini
    /// gətirib C#-da atmaq şəbəkə üzərindən artıq sətir daşımaq deməkdir.
    /// <c>data_anonymized_at IS NULL</c> <see cref="SupabaseEmployeeDirectory"/> ilə eyni
    /// səbəbdən: anonimləşdirilmiş keçmiş işçi kiosk siyahısında görünə bilməz.
    /// </summary>
    public const string SelectPinCandidatesSql = SelectColumns + @"
         WHERE e.tenant_id = @tenantId
           AND e.store_id = @storeId
           AND e.is_active = TRUE
           AND e.pin_hash IS NOT NULL
           AND e.data_anonymized_at IS NULL
         ORDER BY e.last_name, e.first_name";

    /// <summary>
    /// PROFİL yazısı — sirr sütunları (<c>password_hash</c>, <c>pin_hash</c>) QƏSDƏN YOXDUR
    /// (SPEC SEC-016). <c>deactivated_at</c> avtomatik idarə olunur: deaktivasiyada ilk dəfə
    /// möhürlənir, bərpada təmizlənir — «nə vaxt çıxarıldı» sualı UI-dan asılı qalmasın.
    /// </summary>
    public const string UpdateProfileSql = @"
        UPDATE kompasos.employees
           SET position_id                 = @positionId,
               first_name                  = @firstName,
               last_name                   = @lastName,
               store_id                    = @storeId,
               username                    = @username::citext,
               notification_email          = @email::citext,
               must_change_password        = @mustChange,
               is_active                   = @isActive,
               deactivated_at              = CASE WHEN @isActive THEN NULL
                                                  ELSE COALESCE(deactivated_at, now()) END,
               profile_photo_url           = @photo,
               hire_date                   = @hireDate,
               date_of_birth               = @dob,
               scheduled_deactivation_date = @schedDeact,
               data_anonymized_at          = @anonymizedAt,
               pin_failed_attempts         = @pinFailed,
               pin_locked_until            = @pinLocked,
               pepper_version              = @pepper,
               updated_at                  = now()
         WHERE id = @id AND tenant_id = @tenantId";

    /// <summary>
    /// Yaradılış — profil + sirr BİR sətirdə. <c>chk_employee_auth</c> yalnız belə ödənir
    /// (bax sinif şərhi). <c>ON CONFLICT DO NOTHING</c> YOXDUR: mövcud id ilə təkrar yaratma
    /// cəhdi <c>23505</c> ilə görünməlidir, sükutla «uğurlu» sayılmamalıdır.
    /// </summary>
    public const string InsertEmployeeSql = @"
        INSERT INTO kompasos.employees
            (id, tenant_id, position_id, first_name, last_name, store_id,
             username, notification_email, password_hash, pin_hash,
             must_change_password, is_active, hire_date, date_of_birth,
             scheduled_deactivation_date, referred_by_employee_id, pepper_version)
        VALUES
            (@id, @tenantId, @positionId, @firstName, @lastName, @storeId,
             @username::citext, @email::citext, @passwordHash, @pinHash,
             @mustChange, @isActive, @hireDate, @dob,
             @schedDeact, @referredBy, @pepper)";

    /// <summary>
    /// Sirr yazısı. <c>COALESCE</c> naxışı porta müqavilədən gəlir: verilməyən
    /// (<c>null</c>) hash TOXUNULMAZ qalır — şifrə sıfırlayanda PIN silinməməlidir.
    /// «Nə vaxt sıfırlandı» möhürləri yalnız həqiqətən dəyişən sahə üçün qoyulur.
    /// </summary>
    public const string UpdateCredentialsSql = @"
        UPDATE kompasos.employees
           SET password_hash        = COALESCE(@passwordHash, password_hash),
               password_changed_at  = CASE WHEN @passwordHash IS NULL
                                           THEN password_changed_at ELSE now() END,
               pin_hash             = COALESCE(@pinHash, pin_hash),
               pin_last_reset_at    = CASE WHEN @pinHash IS NULL
                                           THEN pin_last_reset_at ELSE now() END,
               pepper_version       = @pepper,
               updated_at           = now()
         WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)";

    /// <summary>Admin girişi üçün stored hash + pepper versiyası.</summary>
    public const string SelectPasswordHashSql = @"
        SELECT password_hash, pepper_version
          FROM kompasos.employees
         WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)";

    /// <summary>
    /// Fərdi icazə override-ləri. Müddəti bitmiş sətir GƏTİRİLMİR — süzgəc SQL-dədir, çünki
    /// «indi» server saatıdır (<see cref="SupabasePermissionService.ListOverridesSql"/> ilə
    /// eyni qərar). Tenant filtri <c>employees</c> üzərindəndir: cədvəldə <c>tenant_id</c> yoxdur.
    /// </summary>
    public const string SelectOverridesSql = @"
        SELECT o.user_id, o.flag_code, o.effect::text, o.granted_by, o.expires_at
          FROM kompasos.user_permission_overrides o
          JOIN kompasos.employees e ON e.id = o.user_id
         WHERE o.user_id = ANY(@ids)
           AND e.tenant_id = @tenantId
           AND (o.expires_at IS NULL OR o.expires_at > now())";

    /// <summary>
    /// Kamera operatorunun mağaza təyinatları (SPEC §4 çox-mağazalı). Təyinat yoxdursa
    /// operator HEÇ NƏ görmür (<see cref="Employee.CanSeeStore"/> defolt-təhlükəsizdir), ona
    /// görə bu oxunun buraxılması sükutlu icazə İTKİSİ olardı — aqreqat natamam yüklənərdi.
    /// </summary>
    public const string SelectStoreAssignmentsSql = @"
        SELECT a.operator_id, a.store_id
          FROM kompasos.camera_operator_store_assignment a
          JOIN kompasos.employees e ON e.id = a.operator_id
         WHERE a.operator_id = ANY(@ids)
           AND e.tenant_id = @tenantId";

    // ─────────────────────────── OXU ─────────────────────────── //

    public async Task<Employee?> GetByIdAsync(
        Guid tenantId, Guid employeeId, CancellationToken cancellationToken = default)
    {
        var scope = ScopeFor(tenantId, nameof(GetByIdAsync));
        var src = await RequireSourceAsync("işçi oxuna bilmədi", cancellationToken).ConfigureAwait(false);

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectByIdSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = scope.TenantId;

        var row = await ReadSingleRowAsync(cmd, cancellationToken).ConfigureAwait(false);
        if (row is null) return null;
        var employees = await MaterializeAsync(session, scope, new[] { row }, cancellationToken).ConfigureAwait(false);
        return employees.Count == 0 ? null : employees[0];
    }

    public async Task<Employee?> GetByUsernameAsync(
        Guid tenantId, string username, CancellationToken cancellationToken = default)
    {
        var scope = ScopeFor(tenantId, nameof(GetByUsernameAsync));
        if (string.IsNullOrWhiteSpace(username)) return null;

        var src = await RequireSourceAsync("işçi oxuna bilmədi", cancellationToken).ConfigureAwait(false);

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectByUsernameSql, session.Connection);
        cmd.Parameters.Add("@u", NpgsqlDbType.Text).Value = username.Trim();
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = scope.TenantId;

        var row = await ReadSingleRowAsync(cmd, cancellationToken).ConfigureAwait(false);
        if (row is null) return null;
        var employees = await MaterializeAsync(session, scope, new[] { row }, cancellationToken).ConfigureAwait(false);
        return employees.Count == 0 ? null : employees[0];
    }

    /// <summary>
    /// Kiosk PIN namizədləri. <b>Kamera Nəzarətçisi siyahıdan ÇIXARILIR</b> (SPEC §2 —
    /// port müqaviləsində açıq yazılıb): süzgəc <see cref="Employee.CanUseKioskPin"/>
    /// üzərindəndir, yəni qayda domendə bir dəfə yazılıb və burada TƏKRARLANMIR.
    /// </summary>
    public async Task<IReadOnlyList<Employee>> FindPinCandidatesAsync(
        Guid tenantId, Guid storeId, CancellationToken cancellationToken = default)
    {
        var scope = ScopeFor(tenantId, nameof(FindPinCandidatesAsync));
        if (storeId == Guid.Empty)
            throw new ArgumentException(
                "Filial seçilməlidir — boş store ID ilə PIN namizədləri oxuna bilməz.", nameof(storeId));

        var src = await RequireSourceAsync("PIN namizədləri oxuna bilmədi", cancellationToken).ConfigureAwait(false);

        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        var rows = new List<EmployeeRow>();
        await using (var cmd = new NpgsqlCommand(SelectPinCandidatesSql, session.Connection))
        {
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = scope.TenantId;
            cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
                rows.Add(ReadRow(r));
        }

        var employees = await MaterializeAsync(session, scope, rows, cancellationToken).ConfigureAwait(false);
        return employees.Where(e => e.CanUseKioskPin).ToList();
    }

    public async Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(
        Guid employeeId, CancellationToken cancellationToken = default) =>
        await GetPasswordHashAsync(TenantScope.Root, employeeId, cancellationToken).ConfigureAwait(false);

    public async Task<(string? PasswordHash, int PepperVersion)> GetPasswordHashAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await RequireSourceAsync("şifrə hash-i oxuna bilmədi", cancellationToken).ConfigureAwait(false);

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectPasswordHashSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false)) return (null, 1);
        return (r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? 1 : r.GetInt16(1));
    }

    // ─────────────────────────── YAZI ─────────────────────────── //

    /// <summary>
    /// Profil yazısı — saf <c>UPDATE</c> (bax sinif şərhi: <c>chk_employee_auth</c>).
    /// Sətir tapılmasa istisna atılır: «yeni işçi» yolu <see cref="CreateAsync"/>-dədir,
    /// «başqa kirayəçinin işçisi» yolu isə fail-closed rədd olunmalıdır.
    /// </summary>
    public async Task SaveAsync(Employee employee, CancellationToken cancellationToken = default)
    {
        if (employee is null) throw new ArgumentNullException(nameof(employee));
        var scope = ScopeFor(employee.TenantId, nameof(SaveAsync));

        var src = await RequireSourceAsync("işçi yazıla bilmədi", cancellationToken).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpdateProfileSql, session.Connection);
        BindProfile(cmd, employee);
        cmd.Parameters.Add("@pinFailed", NpgsqlDbType.Smallint).Value =
            (short)Math.Clamp(employee.PinSecurity.FailedAttempts, 0, short.MaxValue);
        cmd.Parameters.Add("@pinLocked", NpgsqlDbType.TimestampTz).Value =
            (object?)employee.PinSecurity.LockedUntilUtc ?? DBNull.Value;
        cmd.Parameters.Add("@anonymizedAt", NpgsqlDbType.TimestampTz).Value =
            (object?)employee.DataAnonymizedAt ?? DBNull.Value;

        var rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (rows == 0)
            throw new InvalidOperationException(
                $"İşçi ({employee.Id}) bu kirayəçidə tapılmadı — profil yazılmadı. " +
                "Yeni işçi üçün CreateAsync istifadə edin (SEC-008 fail-closed).");
    }

    /// <summary>
    /// Yaradılış — profil + sirr BİR <c>INSERT</c>-də (atomar, <c>chk_employee_auth</c> ödənir).
    /// </summary>
    public async Task CreateAsync(
        Employee employee, string? passwordHash, string? pinHash, int pepperVersion,
        CancellationToken cancellationToken = default)
    {
        if (employee is null) throw new ArgumentNullException(nameof(employee));
        var scope = ScopeFor(employee.TenantId, nameof(CreateAsync));

        if (passwordHash is null && pinHash is null)
            throw new InvalidOperationException(
                "İşçi ən azı bir autentifikasiya vasitəsi ilə yaradılmalıdır (PIN və ya şifrə) — " +
                "kompasos.employees üzərindəki chk_employee_auth CHECK-i bunu tələb edir.");

        var src = await RequireSourceAsync("işçi yaradıla bilmədi", cancellationToken).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(scope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(InsertEmployeeSql, session.Connection);
        BindProfile(cmd, employee);
        cmd.Parameters.Add("@passwordHash", NpgsqlDbType.Text).Value = (object?)passwordHash ?? DBNull.Value;
        cmd.Parameters.Add("@pinHash", NpgsqlDbType.Text).Value = (object?)pinHash ?? DBNull.Value;
        cmd.Parameters.Add("@referredBy", NpgsqlDbType.Uuid).Value =
            (object?)employee.ReferredByEmployeeId ?? DBNull.Value;
        // Pepper versiyası aqreqatdakı deyil, çağıranın hash-i HANSI pepper ilə hesabladığıdır.
        cmd.Parameters["@pepper"].Value = (short)Math.Max(1, pepperVersion);

        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task UpdateCredentialsAsync(
        Guid employeeId, string? passwordHash, string? pinHash, int pepperVersion,
        CancellationToken cancellationToken = default) =>
        UpdateCredentialsAsync(TenantScope.Root, employeeId, passwordHash, pinHash, pepperVersion, cancellationToken);

    public async Task UpdateCredentialsAsync(
        TenantScope tenantScope, Guid employeeId, string? passwordHash, string? pinHash,
        int pepperVersion, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        if (passwordHash is null && pinHash is null) return;   // yazılası dəyər yoxdur

        var src = await RequireSourceAsync("kredensial yazıla bilmədi", cancellationToken).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpdateCredentialsSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@passwordHash", NpgsqlDbType.Text).Value = (object?)passwordHash ?? DBNull.Value;
        cmd.Parameters.Add("@pinHash", NpgsqlDbType.Text).Value = (object?)pinHash ?? DBNull.Value;
        cmd.Parameters.Add("@pepper", NpgsqlDbType.Smallint).Value = (short)Math.Max(1, pepperVersion);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

        var rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        // Sükutlu keçid = «şifrə sıfırlandı» görünüşü, əslində köhnə şifrə QALIR.
        if (rows == 0)
            throw new InvalidOperationException(
                $"İşçi ({employeeId}) tapılmadı və ya başqa kirayəçiyə aiddir — kredensial yazılmadı.");
    }

    // ─────────────────────────── KÖMƏKÇİLƏR ─────────────────────────── //

    /// <summary>
    /// Xam sətir — aqreqat qurulmazdan əvvəlki ara forma. Ayrıca tip lazımdır, çünki
    /// <see cref="Position"/> AYRI sorğudan gəlir və oxucu açıq ikən ikinci sorğu
    /// göndərilə bilməz (Npgsql multiplexing-siz bağlantıda).
    /// </summary>
    private sealed record EmployeeRow(
        Guid Id, Guid TenantId, Guid PositionId, string FirstName, string LastName, Guid? StoreId,
        string? Username, string? NotificationEmail, bool HasPassword, bool HasPin,
        bool MustChangePassword, bool IsActive, string? PhotoUrl,
        DateOnly? HireDate, DateOnly? DateOfBirth, DateOnly? ScheduledDeactivation,
        Guid? ReferredBy, DateTimeOffset? AnonymizedAt,
        int PinFailedAttempts, DateTimeOffset? PinLockedUntil, int PepperVersion);

    private static EmployeeRow ReadRow(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        TenantId: r.GetGuid(1),
        PositionId: r.GetGuid(2),
        FirstName: r.GetString(3),
        LastName: r.IsDBNull(4) ? string.Empty : r.GetString(4),
        StoreId: r.IsDBNull(5) ? null : r.GetGuid(5),
        Username: r.IsDBNull(6) ? null : r.GetString(6),
        NotificationEmail: r.IsDBNull(7) ? null : r.GetString(7),
        HasPassword: r.GetBoolean(8),
        HasPin: r.GetBoolean(9),
        MustChangePassword: r.GetBoolean(10),
        IsActive: r.GetBoolean(11),
        PhotoUrl: r.IsDBNull(12) ? null : r.GetString(12),
        HireDate: r.IsDBNull(13) ? null : r.GetFieldValue<DateOnly>(13),
        DateOfBirth: r.IsDBNull(14) ? null : r.GetFieldValue<DateOnly>(14),
        ScheduledDeactivation: r.IsDBNull(15) ? null : r.GetFieldValue<DateOnly>(15),
        ReferredBy: r.IsDBNull(16) ? null : r.GetGuid(16),
        AnonymizedAt: r.IsDBNull(17) ? null : r.GetFieldValue<DateTimeOffset>(17),
        PinFailedAttempts: r.IsDBNull(18) ? 0 : r.GetInt16(18),
        PinLockedUntil: r.IsDBNull(19) ? null : r.GetFieldValue<DateTimeOffset>(19),
        PepperVersion: r.IsDBNull(20) ? 1 : r.GetInt16(20));

    private static async Task<EmployeeRow?> ReadSingleRowAsync(NpgsqlCommand cmd, CancellationToken ct)
    {
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        return ReadRow(r);
    }

    /// <summary>
    /// Xam sətirləri tam aqreqata çevirir: vəzifə (+ flag-lər), fərdi override-lər və kamera
    /// mağaza təyinatları. Override/təyinat oxuları BATCH-dir (<c>= ANY(@ids)</c>) — sətir
    /// başına ayrı sorğu N+1 yaradardı və kiosk siyahısı üçün bu hiss olunardı.
    /// </summary>
    private async Task<IReadOnlyList<Employee>> MaterializeAsync(
        TenantScopedNpgsqlSession session, TenantScope scope,
        IReadOnlyList<EmployeeRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return Array.Empty<Employee>();

        var positions = await LoadPositionsAsync(scope, rows, ct).ConfigureAwait(false);
        var ids = rows.Select(x => x.Id).ToArray();
        var overrides = await LoadOverridesAsync(session, scope, ids, ct).ConfigureAwait(false);
        var assignments = await LoadStoreAssignmentsAsync(session, scope, ids, ct).ConfigureAwait(false);

        var result = new List<Employee>(rows.Count);
        foreach (var row in rows)
        {
            if (!positions.TryGetValue(row.PositionId, out var position))
            {
                // Vəzifəsiz işçi qurula bilməz və «Satıcı»ya SÜKUTLA düşmək fail-open olardı
                // (anti-fraud qapıları rola bağlıdır). Sətir buraxılır + CRITICAL log.
                _log.LogCritical(
                    "EMPLOYEE_POSITION_MISSING employee={Emp} position={Pos} — işçi yüklənmədi. " +
                    "kompasos.positions sətri silinib və ya başqa kirayəçiyə aiddir.",
                    row.Id, row.PositionId);
                continue;
            }

            var employee = new Employee(
                employeeId: row.Id,
                tenantId: row.TenantId,
                position: position,
                name: new EmployeeName(row.FirstName, row.LastName),
                storeId: row.StoreId,
                username: row.Username,
                notificationEmail: row.NotificationEmail,
                hasPassword: row.HasPassword,
                hasPin: row.HasPin,
                mustChangePassword: row.MustChangePassword,
                isActive: row.IsActive,
                profilePhotoUrl: row.PhotoUrl,
                hireDate: row.HireDate,
                dateOfBirth: row.DateOfBirth,
                scheduledDeactivationDate: row.ScheduledDeactivation,
                referredByEmployeeId: row.ReferredBy,
                dataAnonymizedAt: row.AnonymizedAt);

            employee.PinSecurity.FailedAttempts = row.PinFailedAttempts;
            employee.PinSecurity.LockedUntilUtc = row.PinLockedUntil;
            employee.PinSecurity.PepperVersion = row.PepperVersion;

            if (overrides.TryGetValue(row.Id, out var list))
                foreach (var o in list) employee.ApplyOverride(o);

            if (position.EffectiveSystemRole == SystemRole.CameraOperator
                && assignments.TryGetValue(row.Id, out var stores))
                foreach (var storeId in stores) employee.AssignStore(storeId);

            result.Add(employee);
        }
        return result;
    }

    private async Task<Dictionary<Guid, Position>> LoadPositionsAsync(
        TenantScope scope, IReadOnlyList<EmployeeRow> rows, CancellationToken ct)
    {
        var wanted = rows.Select(x => x.PositionId).Distinct().ToList();
        var map = new Dictionary<Guid, Position>();

        // Bir neçə fərqli vəzifə varsa bütün siyahını bir dəfə oxumaq daha ucuzdur; tək
        // vəzifə üçün nöqtəvi sorğu. Sərhəd (2) özbaşına deyil: kiosk siyahısı adətən 3-5
        // vəzifə daşıyır, tək işçi oxusu isə HƏMİŞƏ bir.
        if (wanted.Count > 2)
        {
            foreach (var p in await _positions.ListForTenantAsync(scope, ct).ConfigureAwait(false))
                map[p.Id] = p;
            return map;
        }

        foreach (var id in wanted)
        {
            var p = await _positions.GetByIdAsync(scope, id, ct).ConfigureAwait(false);
            if (p is not null) map[id] = p;
        }
        return map;
    }

    private async Task<Dictionary<Guid, List<PermissionOverride>>> LoadOverridesAsync(
        TenantScopedNpgsqlSession session, TenantScope scope, Guid[] ids, CancellationToken ct)
    {
        var map = new Dictionary<Guid, List<PermissionOverride>>();
        await using var cmd = new NpgsqlCommand(SelectOverridesSql, session.Connection);
        cmd.Parameters.Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = ids;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = scope.TenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var userId = r.GetGuid(0);
            var code = r.GetString(1);
            if (!PermissionCatalog.TryFromDbKey(code, out var permission))
            {
                // Naməlum açarı «icazə» kimi qəbul etmək fail-open olardı — atılır, loglanır
                // (SupabasePermissionService.ReadOverridesAsync ilə eyni qərar).
                _log.LogWarning("PERMISSION_OVERRIDE_UNKNOWN_FLAG user={User} flag={Flag}", userId, code);
                continue;
            }

            var effect = string.Equals(r.GetString(2), "DENY", StringComparison.Ordinal)
                ? PermissionEffect.Deny
                : PermissionEffect.Grant;
            var grantedBy = r.IsDBNull(3) ? Guid.Empty : r.GetGuid(3);
            var expiresAt = r.IsDBNull(4) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(4);

            if (!map.TryGetValue(userId, out var list)) map[userId] = list = new List<PermissionOverride>();
            list.Add(new PermissionOverride(permission, effect, grantedBy, expiresAt));
        }
        return map;
    }

    private static async Task<Dictionary<Guid, List<Guid>>> LoadStoreAssignmentsAsync(
        TenantScopedNpgsqlSession session, TenantScope scope, Guid[] ids, CancellationToken ct)
    {
        var map = new Dictionary<Guid, List<Guid>>();
        await using var cmd = new NpgsqlCommand(SelectStoreAssignmentsSql, session.Connection);
        cmd.Parameters.Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = ids;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = scope.TenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var operatorId = r.GetGuid(0);
            if (!map.TryGetValue(operatorId, out var list)) map[operatorId] = list = new List<Guid>();
            list.Add(r.GetGuid(1));
        }
        return map;
    }

    /// <summary>Profil parametrlərinin ORTAQ bağlanması — INSERT və UPDATE eyni adları işlədir.</summary>
    private static void BindProfile(NpgsqlCommand cmd, Employee employee)
    {
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employee.Id;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = employee.TenantId;
        cmd.Parameters.Add("@positionId", NpgsqlDbType.Uuid).Value = employee.Position.Id;
        cmd.Parameters.Add("@firstName", NpgsqlDbType.Text).Value = employee.Name.FirstName;
        cmd.Parameters.Add("@lastName", NpgsqlDbType.Text).Value = employee.Name.LastName;
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = (object?)employee.StoreId ?? DBNull.Value;
        cmd.Parameters.Add("@username", NpgsqlDbType.Text).Value = (object?)employee.Username ?? DBNull.Value;
        cmd.Parameters.Add("@email", NpgsqlDbType.Text).Value = (object?)employee.NotificationEmail ?? DBNull.Value;
        cmd.Parameters.Add("@mustChange", NpgsqlDbType.Boolean).Value = employee.MustChangePassword;
        cmd.Parameters.Add("@isActive", NpgsqlDbType.Boolean).Value = employee.IsActive;
        cmd.Parameters.Add("@photo", NpgsqlDbType.Text).Value = (object?)employee.ProfilePhotoUrl ?? DBNull.Value;
        cmd.Parameters.Add("@hireDate", NpgsqlDbType.Date).Value = (object?)employee.HireDate ?? DBNull.Value;
        cmd.Parameters.Add("@dob", NpgsqlDbType.Date).Value = (object?)employee.DateOfBirth ?? DBNull.Value;
        cmd.Parameters.Add("@schedDeact", NpgsqlDbType.Date).Value =
            (object?)employee.ScheduledDeactivationDate ?? DBNull.Value;
        cmd.Parameters.Add("@pepper", NpgsqlDbType.Smallint).Value =
            (short)Math.Max(1, employee.PinSecurity.PepperVersion);
    }

    /// <summary>
    /// <c>Guid tenantId</c> → <see cref="TenantScope"/>. <b>Root FAIL-CLOSED rədd edilir:</b>
    /// işçi aqreqatı bir kirayəçinin daxili faktıdır və bu portun istehlakçıları (şifrə/PIN
    /// sıfırlama, deaktivasiya, rol dəyişikliyi) kirayəçi daxilində qərar verir. Root sessiyada
    /// şirkət hələ seçilməyibsə, bu istisna «əvvəlcə şirkəti seç» halının görünən formasıdır.
    /// </summary>
    private static TenantScope ScopeFor(Guid tenantId, string operation)
    {
        if (tenantId == Guid.Empty)
            throw new ArgumentException(
                $"«{operation}» tenant kontekstsiz çağırıla bilməz (SEC-008 fail-closed).", nameof(tenantId));
        return TenantScope.Create(tenantId);
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(string what, CancellationToken ct)
    {
        // Y-15: mərkəzi hovuz. Repozitoriya ÖZ NpgsqlDataSource.Create çağırışını ETMİR —
        // Supabase pooler sessiya limiti tükənəndə UI donurdu.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
        {
            // Sükutlu null = «işçi tapılmadı» ilə «DSN yoxdur» qarışığı — məhz bu qarışıq
            // Y-11-i bu qədər uzun görünməz saxlamışdı.
            _log.LogCritical("EMPLOYEE_REPO_NO_DSN — Postgres bağlantısı konfiqurasiya olunmayıb ({What}).", what);
            throw new InvalidOperationException($"Postgres bağlantısı konfiqurasiya olunmayıb — {what}.");
        }
        return src;
    }

    /// <summary>
    /// Kamera nəzarətçisinin filial təyinatlarını BİR tranzaksiyada tam əvəz edir.
    ///
    /// <para>
    /// <b>Niyə DELETE + INSERT, «fərqi hesabla» DEYİL:</b> cədvəlin açarı
    /// <c>(operator_id, store_id)</c> cütlüyüdür və sətirdə saxlanılası başqa vəziyyət
    /// yoxdur (<c>assigned_at</c> təyinatın özünün tarixidir). Fərq hesablamaq eyni
    /// nəticəni verər, lakin iki əlavə oxu tələb edərdi — pooler SESSİYA rejimindədir
    /// (CLAUDE.md §7), yəni artıq gediş-gəliş ucuz deyil.
    /// </para>
    ///
    /// <para>
    /// <b>Tranzaksiya MƏCBURİDİR:</b> silmə keçib əlavə sınsaydı, nəzarətçi BÜTÜN
    /// əhatəsini itirərdi və <c>CanSeeStore</c> fail-closed olduğuna görə heç nə görməzdi —
    /// yəni qismən uğursuzluq tam kor-luğa çevrilərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Rolun yoxlanışı BURADA DEYİL:</b> «yalnız kamera nəzarətçisi» qaydası domendədir
    /// (<see cref="Employee.AssignStore"/>) və use-case onu aqreqat üzərində tətbiq edir.
    /// Repozitoriya qaydanı TƏKRAR yoxlasaydı, iki mənbə yaranardı və biri dəyişəndə
    /// digəri səssizcə köhnələrdi.
    /// </para>
    /// </summary>
    public async Task ReplaceCameraStoreAssignmentsAsync(
        TenantScope tenantScope, Guid operatorId, IReadOnlyCollection<Guid> storeIds,
        Guid assignedBy, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        if (storeIds is null) throw new ArgumentNullException(nameof(storeIds));
        AssertTenantScope(tenantScope);

        var src = await RequireSourceAsync(
            "kamera nəzarətçisinin filial təyinatı yazıla bilmədi", cancellationToken)
            .ConfigureAwait(false);

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken)
            .ConfigureAwait(false);

        await using var tx = await session.Connection
            .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var del = new NpgsqlCommand(@"
            DELETE FROM kompasos.camera_operator_store_assignment
             WHERE operator_id = @op", session.Connection, tx))
        {
            del.Parameters.Add("@op", NpgsqlDbType.Uuid).Value = operatorId;
            await del.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (storeIds.Count > 0)
        {
            await using var ins = new NpgsqlCommand(@"
                INSERT INTO kompasos.camera_operator_store_assignment
                    (operator_id, store_id, assigned_by)
                SELECT @op, s, @by
                  FROM unnest(@stores) AS s
                ON CONFLICT (operator_id, store_id) DO NOTHING", session.Connection, tx);

            ins.Parameters.Add("@op", NpgsqlDbType.Uuid).Value = operatorId;
            ins.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = assignedBy;
            ins.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
                storeIds.ToArray();

            await ins.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}