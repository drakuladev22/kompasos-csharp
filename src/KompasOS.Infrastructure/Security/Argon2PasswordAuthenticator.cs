using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Security;

/// <summary>
/// Python `AdminLoginUseCase.login()` + `PasswordHashing.verify_password()` C# portu.
///
/// Axın:
/// 1) Config-dən DSN + TenantId + HashPepper oxu
/// 2) Employees cədvəlində username tap (WHERE username=@u AND tenant_id=@t AND is_active)
/// 3) Argon2id verify (mövcud olmayan hesab halında da sabit-vaxt yoxlama — timing oracle qorunması)
/// 4) Uğur → PasswordLoginResult(Success, employee-nin bütün metadata-sı ilə)
///
/// **Rol resolution**: employees.position_id → positions.role_code/role/system_role
/// (SupabaseEmployeeDirectory-də olduğu kimi eyni fallback zənciri).
/// </summary>
public sealed class Argon2PasswordAuthenticator : IPasswordAuthenticator
{
    private readonly IConfigManager _config;
    private readonly IPinThrottle _throttle;
    private readonly ILogger<Argon2PasswordAuthenticator> _log;

    // TƏHLÜKƏSİZLİK FIX: əvvəl parol login-də HEÇ BİR throttle/lockout yox idi —
    // `PasswordLoginOutcome.LockedOut` enum dəyəri mövcud idi, LoginViewModel onu
    // emal edirdi, amma bu authenticator onu HEÇ VAXT qaytarmırdı. Nəticədə `root`
    // hesabına limitsiz parol cəhdi mümkün idi. İndi mövcud IPinThrottle
    // infrastrukturu username açarı ilə təkrar istifadə olunur.
    //
    // Y-35 (qalıq): çağırışlar `PinThrottleKind.PasswordLogin` ötürür. Sayğacın özü kiosk
    // PIN-i ilə eyni infrastrukturdadır, LAKİN limitləri AYRIDIR — `KIOSK_STORE_PIN_*`
    // parametrləri terminalda onlarla işçinin PIN yazdığı ssenari üçün qəsdən yumşaqdır
    // (defolt 20 cəhd) və həmin dəyəri admin PAROL qapısına tətbiq etmək Root üçün
    // görünməz bir zəifləmə olardı. Parol yolu 5 cəhd / 15 dəqiqədə qalır.
    private static string ThrottleKey(string username) => "pwd:" + username.Trim().ToLowerInvariant();

    // Timing oracle qorunması üçün stub hash — mövcud olmayan istifadəçi halında bu ilə
    // Argon2 verify çağırırıq ki, "istifadəçi yoxdur" cavabı "parol səhvdir" cavabından
    // vaxtla fərqlənməsin.
    //
    // BUG FIX (auth #6): əvvəl bu ƏL İLƏ yazılmış `const string` idi. Salt/hash sahələri
    // düzgün uzunluqda Base64 deyildi, ona görə `Argon2.Verify` onu parse edə bilmirdi və
    // DƏRHAL throw edirdi → catch → naməlum istifadəçi ~1ms, mövcud istifadəçi ~80ms.
    // Yəni "timing qorunması" adlanan kod əslində enumeration oracle-ının ÖZÜ idi.
    // İndi stub startup-da REAL `Argon2.Hash(...)` ilə, eyni parametrlərlə generasiya olunur.
    private static readonly Lazy<string> DummyArgon2Hash = new(
        () => Isopoh.Cryptography.Argon2.Argon2.Hash(
            "kompasos-timing-stub-" + Guid.NewGuid().ToString("N"),
            timeCost: 3, memoryCost: 65536, parallelism: 1,
            type: Isopoh.Cryptography.Argon2.Argon2Type.HybridAddressing),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Regresiya testi üçün — stub-ın REAL, parse-oluna bilən Argon2 hash olduğunu sübut edir.</summary>
    internal static string TimingStubHash => DummyArgon2Hash.Value;

    public Argon2PasswordAuthenticator(
        IConfigManager config, IPinThrottle throttle, ILogger<Argon2PasswordAuthenticator> log)
    {
        _config = config;
        _throttle = throttle;
        _log = log;
    }

    // BUG FIX (auth #5): kontekstə `PepperPrevious` əlavə olundu — pepper rotasiyası zamanı
    // parol yolunun da köhnə pepper-ə fallback edə bilməsi üçün (PIN yolunda bu onsuz da var idi).
    private async Task<(NpgsqlDataSource? Source, string Pepper, string? PepperPrevious, Guid? TenantId)> GetContextAsync(CancellationToken ct)
    {
        // Y-15: hovuz mərkəzi NpgsqlDataSourceProvider-dədir — bu sinif artıq öz
        // NpgsqlDataSource-unu qurmur. Pepper/TenantId yenə config-dən oxunur, çünki onlar
        // hovuzla deyil, kriptoqrafiya kontekstilə bağlıdır.
        var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
        if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn))
            return (null, string.Empty, null, null);
        var source = await Database.NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        return (source, cfg.HashPepper ?? string.Empty, cfg.HashPepperPrevious, cfg.TenantId);
    }

    public async Task<PasswordLoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return new(PasswordLoginOutcome.InvalidCredentials, DiagnosticMessage: "Ad və ya parol boşdur.");

        var (source, pepper, pepperPrevious, tenantId) = await GetContextAsync(cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            _log.LogWarning("PasswordLogin: config və ya DSN yoxdur.");
            return new(PasswordLoginOutcome.Error, DiagnosticMessage: "Konfiqurasiya yoxdur.");
        }

        // BUG FIX (auth #4, cross-tenant login): əvvəl `TenantId` null olduqda SQL-dəki
        // `(@t::uuid IS NULL OR e.tenant_id = @t)` şərti BÜTÜN tenant-ləri açırdı, üstəlik
        // `ORDER BY` da yox idi — yəni A terminalından `admin` adı ilə B tenant-ın admini
        // (Postgres hansı sətri əvvəl qaytarsa) giriş edə bilirdi. İndi fail-closed:
        // tenant təyin olunmayıbsa login ÜMUMİYYƏTLƏ mümkün deyil (SETUP_WIZARD yoludur).
        if (tenantId is not Guid boundTenant)
        {
            _log.LogCritical(
                "LOGIN_BLOCKED_NO_TENANT username={U} — config-də TenantId yoxdur; cross-tenant giriş riski səbəbi ilə rədd edildi.",
                username);
            return new(PasswordLoginOutcome.Error,
                DiagnosticMessage: "Bu quraşdırma hələ bir təşkilata bağlanmayıb. Quraşdırmanı tamamlayın.");
        }

        // Brute-force qapısı — DB sorğusundan ƏVVƏL. Kilidli hesab üçün Argon2 verify
        // ümumiyyətlə çağırılmır (CPU tükənməsi hücumu da bağlanır).
        var throttleTenant = boundTenant;
        var throttleKey = ThrottleKey(username);
        var state = await _throttle.CheckAsync(throttleTenant, throttleKey, PinThrottleKind.PasswordLogin, cancellationToken).ConfigureAwait(false);
        if (state.IsLocked)
        {
            _log.LogWarning("LOGIN_LOCKED_OUT username={U} until={Until}", username, state.LockedUntilUtc);
            return new(PasswordLoginOutcome.LockedOut,
                DiagnosticMessage: "Hesab müvəqqəti bloklanıb — bir az sonra cəhd edin.");
        }

        try
        {
            await using var conn = await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            // Positions sxeması runtime discover — role sütun adı fərqli ola bilər
            // (role_code / role / system_role / heç biri). Cache proses-lokal.
            var roleExpr = await Database.PositionSchemaResolver
                .GetRoleColumnExpressionAsync(conn, cancellationToken).ConfigureAwait(false);

            var sql = $@"
                SELECT e.id, e.tenant_id, e.store_id,
                       e.password_hash, e.is_active,
                       e.must_change_password,
                       COALESCE(NULLIF(TRIM(BOTH FROM e.first_name || ' ' || e.last_name), ''), e.username, e.id::text) AS full_name,
                       e.username,
                       COALESCE({roleExpr}, 'SELLER') AS role_code,
                       -- Fərdi (custom) vəzifələr üçün rol məhz bu üçlüklə həll olunur:
                       -- kanonik kod tapılmayanda `ResolveRole` prioritet + iki bayraqla
                       -- effektiv sistem rolunu tapır. Sütunlar canlı sxemdə mövcuddur
                       -- (positions.priority smallint NOT NULL, is_camera_type/is_store_tier bool NOT NULL);
                       -- `positions` sətri olmayan işçi üçün COALESCE Satıcı pilləsini verir.
                       COALESCE(p.priority, 4)            AS role_priority,
                       COALESCE(p.is_camera_type, FALSE)  AS role_is_camera,
                       COALESCE(p.is_store_tier, FALSE)   AS role_is_store_tier
                FROM kompasos.employees e
                LEFT JOIN kompasos.positions p ON p.id = e.position_id
                WHERE LOWER(e.username) = LOWER(@u)
                  AND e.tenant_id = @t
                ORDER BY e.is_active DESC, e.id
                LIMIT 1";
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.Add("@u", NpgsqlDbType.Text).Value = username.Trim();
            // Tenant filtri artıq şərtsizdir (yuxarıdakı fail-closed yoxlaması @t-nin
            // null olmadığına zəmanət verir). ORDER BY determinizm üçündür — eyni tenant
            // daxilində username təkrarlanarsa LIMIT 1 təsadüfi sətir seçməsin.
            cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = boundTenant;

            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

            string? storedHash = null;
            Guid? empId = null, empTenant = null, empStore = null;
            bool isActive = false, mustChange = false;
            string? fullName = null, uname = null, roleCode = null;
            short rolePriority = 4;
            bool roleIsCamera = false, roleIsStoreTier = false;

            if (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                empId = r.GetGuid(0);
                empTenant = r.IsDBNull(1) ? null : r.GetGuid(1);
                empStore = r.IsDBNull(2) ? null : r.GetGuid(2);
                storedHash = r.IsDBNull(3) ? null : r.GetString(3);
                isActive = !r.IsDBNull(4) && r.GetBoolean(4);
                mustChange = !r.IsDBNull(5) && r.GetBoolean(5);
                fullName = r.IsDBNull(6) ? null : r.GetString(6);
                uname = r.IsDBNull(7) ? null : r.GetString(7);
                roleCode = r.IsDBNull(8) ? "SELLER" : r.GetString(8);
                rolePriority = r.IsDBNull(9) ? (short)4 : r.GetInt16(9);
                roleIsCamera = !r.IsDBNull(10) && r.GetBoolean(10);
                roleIsStoreTier = !r.IsDBNull(11) && r.GetBoolean(11);
            }
            await r.DisposeAsync().ConfigureAwait(false);

            // Timing oracle qorunması — hər halda Argon2 verify çağır
            var hashToVerify = storedHash ?? DummyArgon2Hash.Value;

            // BUG FIX (auth #5): əvvəl yalnız CARİ pepper yoxlanırdı. Pepper rotasiya
            // ediləndə (HashPepper → HashPepperPrevious) mövcud bütün parol hash-ları
            // köhnə pepper ilə yaradılmış olur — nəticədə ROOT/CEO daxil olmaqla bütün
            // admin login-ləri bir anda sınırdı. PIN yolunda bu fallback var idi, parol
            // yolunda yox. İndi zəncir var və timing bərabərliyi qorunur: previous pepper
            // konfiqurasiya olunubsa hər iki yolda EYNİ sayda Argon2 hesablanır
            // (short-circuit olmayan `|` qəsdən).
            //
            // SEC-005 MİQRASİYASI: yoxlama `IsNullOrEmpty` deyil, `is null`-dır. Bu iki hal
            // FƏRQLİDİR və onları qarışdırmaq mövcud quraşdırmaları kilidləyirdi:
            //   • `null` → əvvəlki pepper YOXDUR (təmiz quraşdırma) → əlavə hesablama lazım deyil.
            //   • `""`   → əvvəlki pepper BOŞ İDİ → mövcud hash-lar `parol + ""` şəklindədir.
            // `HashPepperFactory` pepper-siz config-ə ilk dəfə pepper təyin edəndə məhz `""`
            // yazır; `IsNullOrEmpty` onu «əvvəlki yoxdur» kimi oxuyub bütün köhnə parolları
            // (ROOT/CEO daxil) rədd edərdi.
            var okCurrent = SafeVerify(hashToVerify, password + pepper);
            bool passwordOk;
            if (pepperPrevious is null)
            {
                passwordOk = okCurrent;
            }
            else
            {
                var okPrevious = SafeVerify(hashToVerify, password + pepperPrevious);
                passwordOk = okCurrent | okPrevious;
            }

            if (empId is null || storedHash is null || !passwordOk)
            {
                await _throttle.RegisterAttemptAsync(throttleTenant, throttleKey, success: false, PinThrottleKind.PasswordLogin, cancellationToken)
                    .ConfigureAwait(false);

                // ÜÇ hal AYRILIR — əvvəl ikisi eyni `BAD_PASSWORD` kimi yazılırdı.
                //
                // NİYƏ VACİBDİR: `NO_PASSWORD_SET` (hesab var, `password_hash` NULL) parol
                // səhvi ilə eyni görünəndə diaqnoz tamamilə yanlış istiqamətə gedir —
                // operator düzgün parolu təkrar-təkrar yazır, biz isə pepper/hash axtarırıq.
                // Məhz bu baş verdi: sihirbaz parolu SƏHV SÜTUNA yazırdı, jurnal isə
                // «parol səhvdir» deyirdi.
                //
                // İSTİFADƏÇİYƏ göstərilən mətn DƏYİŞMİR (aşağıdakı ümumi cümlə) — hesabın
                // mövcudluğunu və ya parolunun qurulub-qurulmadığını kənara sızdırmaq
                // hesab-sayımı (enumeration) hücumuna qapı açardı. Fərq YALNIZ jurnaldadır.
                var reason = empId is null ? "UNKNOWN_ACCOUNT"
                           : storedHash is null ? "NO_PASSWORD_SET"
                           : "BAD_PASSWORD";

                if (reason == "NO_PASSWORD_SET")
                    _log.LogWarning(
                        "LOGIN_FAILED username={U} reason=NO_PASSWORD_SET — hesab mövcuddur, "
                        + "lakin `password_hash` BOŞDUR. Parol səhvi DEYİL: hesab parolsuz "
                        + "yaradılıb və ya hash başqa sütuna yazılıb.", username);
                else
                    _log.LogWarning("LOGIN_FAILED username={U} reason={Reason}", username, reason);
                return new(PasswordLoginOutcome.InvalidCredentials, DiagnosticMessage: "İstifadəçi adı və ya şifrə yanlışdır");
            }
            if (!isActive)
            {
                // Deaktiv hesab da fail sayılır — əks halda hücumçu deaktiv hesab üzərindən
                // limitsiz parol yoxlaya bilər (hesabın mövcudluğu oracle-ı).
                await _throttle.RegisterAttemptAsync(throttleTenant, throttleKey, success: false, PinThrottleKind.PasswordLogin, cancellationToken)
                    .ConfigureAwait(false);
                return new(PasswordLoginOutcome.Deactivated, DiagnosticMessage: "Hesab deaktiv edilib. HR-la əlaqə saxlayın.");
            }

            await _throttle.RegisterAttemptAsync(throttleTenant, throttleKey, success: true, PinThrottleKind.PasswordLogin, cancellationToken)
                .ConfigureAwait(false);

            // Rol həlli TƏK mənbədən gedir: `SupabasePositionRepository.ResolveRole`.
            // Sıra: kanonik kod (7 sistem rolu) → prioritet + iki bayraq (fərdi vəzifələr).
            //
            // BUG FIX: əvvəl burada birbaşa `RoleCodeParser.TryParse` çağırılırdı, o isə
            // YALNIZ 7 kanonik kodu tanıyır. Halbuki məhsulun özü `PositionManagementUseCase`
            // ilə ixtiyari kodlu fərdi vəzifə yaradır və kanonik adları QADAĞAN edir — yəni
            // yaradılan hər custom rol (KASSIR, ANBARDAR, MÜHASİB) tərifən parser-dən keçmirdi
            // və həmin işçi sistemə HEÇ CÜR girə bilmirdi. Eyni nəticə müştərinin mövcud
            // (Python-un idarə etdiyi) bazasındakı kirayəçiyə xas vəzifə kodları üçün də alınırdı.
            //
            // Fail-closed davranış QALIR: `ResolveRole` diapazondan kənar prioritet üçün
            // `NotSupportedException` atır — səssiz Satıcı downgrade-i yoxdur.
            SystemRole parsedRole;
            try
            {
                parsedRole = Database.SupabasePositionRepository.ResolveRole(
                    roleCode ?? string.Empty, rolePriority, roleIsCamera, roleIsStoreTier);
            }
            catch (NotSupportedException ex)
            {
                _log.LogCritical(ex,
                    "UNKNOWN_ROLE '{Code}' priority={Priority} camera={Camera} storeTier={StoreTier} " +
                    "employee={Emp} — giriş rədd edildi. kompasos.positions sətrində prioritet " +
                    "0..4 aralığında olmalıdır.",
                    roleCode, rolePriority, roleIsCamera, roleIsStoreTier, empId);
                return new(PasswordLoginOutcome.Error,
                    DiagnosticMessage: "Hesabın rolu tanınmadı. Administratora müraciət edin.");
            }

            if (mustChange)
                return new(PasswordLoginOutcome.MustChangePassword,
                    EmployeeId: empId, TenantId: empTenant, StoreId: empStore,
                    Role: parsedRole, FullName: fullName, Username: uname,
                    DiagnosticMessage: "Parol dəyişdirilməlidir.");

            return new(PasswordLoginOutcome.Success,
                EmployeeId: empId, TenantId: empTenant, StoreId: empStore,
                Role: parsedRole, FullName: fullName, Username: uname);
        }
        catch (Npgsql.PostgresException px)
        {
            // TƏHLÜKƏSİZLİK FIX: əvvəl `SqlState` + `MessageText` birbaşa
            // DiagnosticMessage-ə qoyulurdu, LoginViewModel isə onu StatusMessage kimi
            // ekrana yazır — yəni AUTENTİKASİYA OLUNMAMIŞ istifadəçi sxem adlarını,
            // cədvəl/sütun adlarını və SQLSTATE-i görürdü. Detal yalnız log-a düşür.
            _log.LogError(px, "PasswordLogin SQL {State}: {Message}", px.SqlState, px.MessageText);
            return new(PasswordLoginOutcome.Error,
                DiagnosticMessage: "Verilənlər bazasına qoşulmaq mümkün olmadı. Administratora müraciət edin.");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "PasswordLogin exception");
            return new(PasswordLoginOutcome.Error, DiagnosticMessage: "Xəta baş verdi. Log-a baxın.");
        }
    }

    /// <summary>
    /// İstifadəçinin öz şifrəsini dəyişməsi — <c>must_change_password</c> axınının qapanışı.
    /// Cari şifrə <see cref="LoginAsync"/> ilə yoxlanılır (throttle və timing qorunması
    /// oradan miras qalır), yeni şifrə <see cref="PasswordPolicy"/>-yə görə validasiya
    /// olunur, sonra Argon2id + pepper ilə hash-lənib yazılır.
    /// </summary>
    public async Task<PasswordChangeResult> ChangeOwnPasswordAsync(
        string username, string currentPassword, string newPassword,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(username))
            return new(PasswordChangeOutcome.InvalidCurrentPassword, "İstifadəçi adı boşdur.");
        if (string.IsNullOrEmpty(newPassword))
            return new(PasswordChangeOutcome.WeakPassword, "Yeni şifrə boşdur.");

        // 1) Yeni şifrə siyasəti — DB-yə toxunmadan əvvəl (ucuz yoxlama).
        var problems = PasswordPolicy.Default.Validate(newPassword);
        if (problems.Count > 0)
            return new(PasswordChangeOutcome.WeakPassword,
                PasswordPolicy.Describe(problems), problems);

        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
            return new(PasswordChangeOutcome.SameAsCurrent,
                "Yeni şifrə köhnə şifrə ilə eyni ola bilməz.");

        // 2) Cari şifrəni yoxla. LoginAsync throttle + lockout + timing qorumasını
        //    onsuz da tətbiq edir — burada təkrar etmirik.
        var login = await LoginAsync(username, currentPassword, cancellationToken).ConfigureAwait(false);
        switch (login.Outcome)
        {
            // MustChangePassword MƏHZ bu axının gəldiyi haldır — uğur sayılır.
            case PasswordLoginOutcome.Success:
            case PasswordLoginOutcome.MustChangePassword:
                break;
            case PasswordLoginOutcome.LockedOut:
                return new(PasswordChangeOutcome.LockedOut, login.DiagnosticMessage);
            case PasswordLoginOutcome.Deactivated:
                return new(PasswordChangeOutcome.Deactivated, login.DiagnosticMessage);
            case PasswordLoginOutcome.Error:
                return new(PasswordChangeOutcome.Error, login.DiagnosticMessage);
            default:
                return new(PasswordChangeOutcome.InvalidCurrentPassword,
                    "Cari şifrə yanlışdır.");
        }

        if (login.EmployeeId is not Guid empId)
            return new(PasswordChangeOutcome.Error, "İşçi kimliyi müəyyən edilmədi.");

        // 3) Yeni hash-i yaz + must_change_password təmizlə.
        //    Yeni hash HƏMİŞƏ cari pepper ilə yazılır — bu, rotasiyanın lazy migration-udur.
        var (source, pepper, _, _) = await GetContextAsync(cancellationToken).ConfigureAwait(false);
        if (source is null)
            return new(PasswordChangeOutcome.Error, "Konfiqurasiya yoxdur.");

        try
        {
            var newHash = Isopoh.Cryptography.Argon2.Argon2.Hash(
                newPassword + pepper, timeCost: 3, memoryCost: 65536, parallelism: 1,
                type: Isopoh.Cryptography.Argon2.Argon2Type.HybridAddressing);

            await using var conn = await source.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(
                "UPDATE kompasos.employees " +
                "SET password_hash = @h, must_change_password = FALSE, updated_at = NOW() " +
                "WHERE id = @id AND is_active = TRUE", conn);
            cmd.Parameters.Add("@h", NpgsqlDbType.Text).Value = newHash;
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = empId;

            var rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (rows == 0)
            {
                _log.LogWarning("PASSWORD_CHANGE_NO_ROWS employee={Emp}", empId);
                return new(PasswordChangeOutcome.Error, "Şifrə yenilənmədi — hesab tapılmadı.");
            }

            _log.LogInformation("PASSWORD_CHANGED employee={Emp}", empId);
            return new(PasswordChangeOutcome.Success);
        }
        catch (Npgsql.PostgresException px)
        {
            _log.LogError(px, "ChangeOwnPassword SQL {State}: {Message}", px.SqlState, px.MessageText);
            return new(PasswordChangeOutcome.Error,
                "Verilənlər bazasına yazmaq mümkün olmadı. Administratora müraciət edin.");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "ChangeOwnPassword exception");
            return new(PasswordChangeOutcome.Error, "Xəta baş verdi. Log-a baxın.");
        }
    }

    /// <summary>
    /// Argon2 verify, format xətası halında <c>false</c>. Çağıranlar hash-in həmişə
    /// parse-oluna bilən olmasına arxalanır (bax <see cref="DummyArgon2Hash"/>) — əks halda
    /// exception yolunun qısa qayıtması timing oracle yaradır (auth bug #6).
    /// </summary>
    private bool SafeVerify(string hash, string candidate)
    {
        try
        {
            return Isopoh.Cryptography.Argon2.Argon2.Verify(hash, candidate);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Argon2 verify uğursuz — parol formatı problemi.");
            return false;
        }
    }

    // ParseRole SİLİNDİ — senior review #1: 4 ayrı, bir-birinə zidd implementasiya vardı.
    // Vahid mənbə: KompasOS.Core.Domain.Auth.RoleCodeParser.
}
