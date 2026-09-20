using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC bölmə 7 — sihirbazın <see cref="IFirstRunEmployeeWriter"/> real portu.
/// <para>
/// <b>Yalnız INSERT (`create`, `save` DEYİL):</b> `save()` UPDATE-dir; olmayan sətri
/// yaratmazdı. Sihirbaz kontekstində ROOT/CEO ilk sətir olduğuna görə yalnız yaradılış lazımdır.
/// </para>
/// <para>
/// <b>PIN hash burada baş verir:</b> use case raw parolu ötürür, biz <see cref="Security.Argon2PinHasher"/>-a
/// eyni davranışla hash edirik. DB heç vaxt plain-i görməz.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> sihirbaz Root scope altında icra olunur — tenant hələ
/// yenicə yaradılıb, GUC diaqnostik məqsədlə <c>app.is_master=true</c> ilə açılır.
/// </para>
/// </summary>
public sealed class SupabaseFirstRunEmployeeWriter : TenantScopedRepositoryBase, IFirstRunEmployeeWriter
{
    private readonly IConfigManager _config;
    private readonly IPinHasher _hasher;
    private readonly ILogger<SupabaseFirstRunEmployeeWriter> _log;

    public SupabaseFirstRunEmployeeWriter(
        IConfigManager config, IPinHasher hasher, ILogger<SupabaseFirstRunEmployeeWriter> log)
    {
        _config = config;
        _hasher = hasher;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task CreateAsync(
        Guid employeeId, Guid tenantId, Guid positionId, string firstName, string lastName,
        Guid? storeId, string username, string? notificationEmail, string rawPassword,
        bool mustChangePassword, CancellationToken ct = default) =>
        CreateAsync(TenantScope.Root, employeeId, tenantId, positionId, firstName, lastName,
            storeId, username, notificationEmail, rawPassword, mustChangePassword, ct);

    public async Task CreateAsync(
        TenantScope tenantScope,
        Guid employeeId, Guid tenantId, Guid positionId, string firstName, string lastName,
        Guid? storeId, string username, string? notificationEmail, string rawPassword,
        bool mustChangePassword, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        // First-run bootstrap tenant sətrini yaradan aktoru Root sayır — scope Root deyilsə,
        // scope tenant argumentiylə uyğun olmalıdır (adi provisioning bir tenant altından digər
        // tenant yarada bilməz).
        if (!tenantScope.IsRoot)
            AssertTenantMatch(tenantScope, tenantId, "first_run.employee.create");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");

        // Raw parol dərhal hash-lənir və referensi düşür. `mustChangePassword` DB-də
        // `must_change_password` sütununda saxlanılır — ilk giriş məcburi dəyişməyə yönləndirir.
        //
        // FAZA 6 / C-18: sütun əvvəl `pin_change_required` adlanırdı; canlı sxemdə belə sütun
        // YOXDUR (`kompasos.employees` → `must_change_password`, NOT NULL DEFAULT false).
        // Nəticə: ilk-açılış sihirbazının İŞÇİ YARATMA addımı `42703` ilə düşürdü, yəni
        // quraşdırma heç vaxt tamamlanmırdı.
        //
        // Auth bug #1 fix-inin ardınca: `Hash` artıq sinxron lazy config yükləməsi ETMİR
        // (sync-over-async blok idi). Sihirbaz açılışdan SONRA config yaradır — yəni startup
        // preload-u həmin an uğursuz olmuş ola bilər. Ona görə burada açıq şəkildə async
        // preload edirik (idempotentdir).
        await _hasher.PreloadAsync(ct).ConfigureAwait(false);
        var hash = _hasher.Hash(rawPassword);

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        // ── SÜTUN: `password_hash` — `pin_hash` DEYİL ──
        //
        // NƏ SINMIŞDI: buradakı INSERT parol hash-ını `pin_hash` sütununa yazırdı, login
        // yolu isə `password_hash`-ı oxuyur (`Argon2PasswordAuthenticator`, SELECT-in 4-cü
        // sütunu). Nəticə: sihirbazın yaratdığı CEO üçün `password_hash` NULL qalır və
        // giriş HƏMİŞƏ rədd edilir.
        //
        // Ən pisi jurnaldakı formadır: `storedHash is null` ilə «parol səhvdir» EYNİ
        // `BAD_PASSWORD` sətrini yazırdı. Yəni simptom «parolu səhv yazırsan» kimi görünür,
        // əslində isə saxlanılmış parol ÜMUMİYYƏTLƏ yoxdur — operator (və biz) saatlarla
        // parol axtarırıq.
        //
        // İki sütun QƏSDƏN ayrıdır və qarışdırıla bilməz:
        //   • `password_hash` — masaüstü girişi (uzun parol)
        //   • `pin_hash`      — kiosk PIN-i (4-8 rəqəm, öz lockout sahələri ilə:
        //                        `pin_failed_attempts`, `pin_locked_until`)
        // Parolu `pin_hash`-a yazmaq onu həm də kiosk PIN-i kimi etibarlı edərdi.
        //
        // `password_changed_at` da doldurulur — parol siyasəti (köhnəlmə, məcburi dəyişmə)
        // bu sahəyə baxır; NULL qalsa hesab «parolu heç vaxt təyin edilməmiş» sayılardı.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.employees
                (id, tenant_id, position_id, first_name, last_name, store_id,
                 username, notification_email, password_hash, password_changed_at,
                 must_change_password, is_active)
            VALUES
                (@id, @t, @pos, @fn, @ln, @store, @user, @mail, @hash, NOW(), @change, TRUE)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@pos", NpgsqlDbType.Uuid).Value = positionId;
        cmd.Parameters.Add("@fn", NpgsqlDbType.Text).Value = firstName;
        cmd.Parameters.Add("@ln", NpgsqlDbType.Text).Value = lastName;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;
        cmd.Parameters.Add("@user", NpgsqlDbType.Text).Value = username;
        cmd.Parameters.Add("@mail", NpgsqlDbType.Text).Value = (object?)notificationEmail ?? DBNull.Value;
        cmd.Parameters.Add("@hash", NpgsqlDbType.Text).Value = hash;
        cmd.Parameters.Add("@change", NpgsqlDbType.Boolean).Value = mustChangePassword;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<int> CountActiveExecutivesAsync(Guid tenantId, CancellationToken ct = default) =>
        CountActiveExecutivesAsync(TenantScope.Root, tenantId, ct);

    public async Task<int> CountActiveExecutivesAsync(TenantScope tenantScope, Guid tenantId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (!tenantScope.IsRoot)
            AssertTenantMatch(tenantScope, tenantId, "first_run.count_executives");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return 0;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        // «Aktiv Root+CEO sayğacı» — şərti `position_permissions` ilə deyil, positions-un öz
        // sütunundan oxuyur (SETUP-3: sayğac flag-a baxmır).
        //
        // FAZA 6: sütun `role_code` YAZILMIŞDI — canlı `kompasos.positions`-da belə sütun yoxdur
        // (13 sütun: id, tenant_id, code, name_az, priority, is_system, is_camera_type,
        // description, is_active, created_by, created_at, updated_at, is_store_tier). Rol
        // kanonik `code` dəyərindədir (`PositionSchemaResolver` eyni nəticəyə gəlir). `42703`
        // burada sayğacı sıfır göstərmirdi — sorğunun ÖZÜ düşürdü.
        await using var cmd = new NpgsqlCommand(@"
            SELECT COUNT(*)
            FROM kompasos.employees e
            JOIN kompasos.positions p ON p.id = e.position_id
            WHERE e.tenant_id = @t AND e.is_active = TRUE
              AND UPPER(p.code) IN ('ROOT','CEO')", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? 0 : Convert.ToInt32(v);
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}

/// <summary>SPEC bölmə 7 — <see cref="IFirstRunStoreWriter"/> real portu.</summary>
public sealed class SupabaseFirstRunStoreWriter : TenantScopedRepositoryBase, IFirstRunStoreWriter
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFirstRunStoreWriter> _log;

    public SupabaseFirstRunStoreWriter(IConfigManager config, ILogger<SupabaseFirstRunStoreWriter> log)
    {
        _config = config;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task CreateAsync(
        Guid storeId, Guid tenantId, string code, string name, string brand, string address,
        CancellationToken ct = default) =>
        CreateAsync(TenantScope.Root, storeId, tenantId, code, name, brand, address, ct);

    public async Task CreateAsync(
        TenantScope tenantScope,
        Guid storeId, Guid tenantId, string code, string name, string brand, string address,
        CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (!tenantScope.IsRoot)
            AssertTenantMatch(tenantScope, tenantId, "first_run.store.create");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.stores (id, tenant_id, code, name, brand, address)
            VALUES (@id, @t, @code, @name, @brand, @addr)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = code;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = name;
        cmd.Parameters.Add("@brand", NpgsqlDbType.Text).Value = brand;
        cmd.Parameters.Add("@addr", NpgsqlDbType.Text).Value = address;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Guid?> GetIdByCodeAsync(Guid tenantId, string code, CancellationToken ct = default) =>
        GetIdByCodeAsync(TenantScope.Root, tenantId, code, ct);

    public async Task<Guid?> GetIdByCodeAsync(TenantScope tenantScope, Guid tenantId, string code, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (!tenantScope.IsRoot)
            AssertTenantMatch(tenantScope, tenantId, "first_run.store.get_by_code");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT id FROM kompasos.stores WHERE tenant_id = @t AND code = @c LIMIT 1", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@c", NpgsqlDbType.Text).Value = code;
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? (Guid?)null : (Guid)v;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}

/// <summary>SPEC bölmə 7 — <see cref="IFirstRunPositionLookup"/> real portu.</summary>
public sealed class SupabaseFirstRunPositionLookup : TenantScopedRepositoryBase, IFirstRunPositionLookup
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFirstRunPositionLookup> _log;

    public SupabaseFirstRunPositionLookup(IConfigManager config, ILogger<SupabaseFirstRunPositionLookup> log)
    {
        _config = config;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Guid?> GetPositionIdByRoleCodeAsync(Guid tenantId, string roleCode, CancellationToken ct = default) =>
        GetPositionIdByRoleCodeAsync(TenantScope.Root, tenantId, roleCode, ct);

    public async Task<Guid?> GetPositionIdByRoleCodeAsync(TenantScope tenantScope, Guid tenantId, string roleCode, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        // Positions cədvəli tenant-scoped-dir (bir çox konfiqurasiyada); tenant_id sütunu yoxdursa
        // sorğu 0 sətir qaytarar — sihirbaz `null` cavabı sükutla qəbul edir və istifadəçiyə xəbərdarlıq göstərir.
        await using var cmd = new NpgsqlCommand(
            // FAZA 6 (təkrar): burada da `role_code` yazılmışdı — canlı `kompasos.positions`-da
            // BELƏ SÜTUN YOXDUR. Eyni faylın yuxarısındakı `CountExecutivesAsync` bunu artıq
            // düzəldib (`UPPER(p.code)`), bu metod isə köhnə formada qalmışdı və `42703`
            // (`column "role_code" does not exist`) ilə DÜŞÜRDÜ.
            //
            // Nəticə istifadəçi üçün belə görünürdü: First-Run sihirbazında CEO addımına
            // çatan müştəri xam Postgres mətni alırdı — «Xəta: 42703: column "role_code"
            // does not exist» — və ilk hesabını heç cür yarada bilmirdi. Yəni sıfırdan
            // quraşdırma yolu 100% bağlı idi.
            //
            // Rol kanonik `code` sütunundadır; `UPPER` müqayisəsi `PositionSchemaResolver`
            // və `CountExecutivesAsync` ilə eyni davranışı verir.
            @"SELECT id FROM kompasos.positions
              WHERE UPPER(code) = UPPER(@c) AND (tenant_id IS NULL OR tenant_id = @t)
              ORDER BY tenant_id NULLS LAST
              LIMIT 1", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@c", NpgsqlDbType.Text).Value = roleCode ?? string.Empty;
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? (Guid?)null : (Guid)v;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}

/// <summary>SPEC bölmə 7 — <see cref="ITenantProvisioning"/> real portu.</summary>
public sealed class SupabaseTenantProvisioning : TenantScopedRepositoryBase, ITenantProvisioning
{
    /// <summary>
    /// Self-hosted tenant lövbər sətri — sütun adları canlı sxemə kilidlənib (test yoxlayır).
    ///
    /// <para>
    /// <b>FAZA 6 / C-17 — SXEM SÜRÜŞMƏSİ DÜZƏLDİLDİ.</b> Əvvəlki INSERT
    /// <c>(tenant_id, name, contact_email, self_hosted)</c> yazırdı. Canlı
    /// <c>kompasos.license_tenants</c>-də (20 sütun) <c>name</c> əslində <c>tenant_name</c>,
    /// <c>contact_email</c> əslində <c>company_contact_email</c>-dir, <c>self_hosted</c> isə
    /// ÜMUMİYYƏTLƏ YOXDUR. Üstəlik <c>license_key_hash</c> NOT NULL və DEFAULT-suzdur —
    /// göndərilmədiyi üçün sorğu onsuz da <c>23502</c> ilə düşərdi.
    /// </para>
    /// <para>
    /// <c>self_hosted</c> bayrağı layihədə HEÇ YERDƏ oxunmurdu (yalnız yazılırdı) — sütunun
    /// düşməsi ilə heç bir davranış itmir.
    /// </para>
    /// <para>
    /// Digər NOT NULL sütunlar (<c>status</c>, <c>grace_period_days</c>,
    /// <c>offline_grace_days</c>, <c>service_tier</c>, <c>install_date</c>) DEFAULT-ludur —
    /// qəsdən göndərilmir ki, lisenziya siyasəti DB-də tək yerdə qalsın.
    /// </para>
    /// </summary>
    public const string EnsureSelfHostedTenantSql = @"
        INSERT INTO kompasos.license_tenants
            (tenant_id, tenant_name, company_contact_email, license_key_hash)
        VALUES (@id, @name, @mail, @keyHash)
        ON CONFLICT (tenant_id) DO NOTHING
        RETURNING tenant_id";

    /// <summary>
    /// <c>license_key_hash</c> NOT NULL-dur, self-hosted quraşdırmada isə vendor lisenziya
    /// açarı YOXDUR. Ona görə tenant id-dən DETERMİNİST marker hash-i törədilir: idempotent
    /// təkrar çağırış eyni dəyəri verir, sətirdə isə heç bir sirr saxlanmır. Real vendor
    /// açarı sonradan verildikdə sətir <c>MasterLicensePanel</c> tərəfindən yenilənir.
    /// </summary>
    public static string SelfHostedLicenseKeyHash(Guid tenantId) =>
        TenantProvisioningSql.HashLicenseKey($"SELF_HOSTED:{tenantId:D}");

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseTenantProvisioning> _log;

    public SupabaseTenantProvisioning(IConfigManager config, ILogger<SupabaseTenantProvisioning> log)
    {
        _config = config;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<bool> EnsureSelfHostedTenantAsync(
        Guid tenantId, string name, string contactEmail, CancellationToken ct = default) =>
        EnsureSelfHostedTenantAsync(TenantScope.Root, tenantId, name, contactEmail, ct);

    public async Task<bool> EnsureSelfHostedTenantAsync(
        TenantScope tenantScope,
        Guid tenantId, string name, string contactEmail, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        // license_tenants cross-tenant metadata — YALNIZ Root scope altında yazıla bilər.
        if (!tenantScope.IsRoot)
            throw new UnauthorizedAccessException(
                "license_tenants sətri yalnız Root scope altında yaradıla bilər (adi tenant öz kimliyini yarada bilməz).");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        // ON CONFLICT DO NOTHING + RETURNING — yaradılıb-yaradılmadığını fərqləndirmək üçün.
        // Sətri geri qaytaran RETURNING yalnız INSERT gerçəkləşdikdə işə düşür.
        await using var cmd = new NpgsqlCommand(EnsureSelfHostedTenantSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = name;
        cmd.Parameters.Add("@mail", NpgsqlDbType.Text).Value = contactEmail;
        cmd.Parameters.Add("@keyHash", NpgsqlDbType.Text).Value = SelfHostedLicenseKeyHash(tenantId);
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is not null && v is not DBNull;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}
