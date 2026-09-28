using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 2 — <see cref="IPermissionService"/> tenant DB üzərində.
/// <list type="bullet">
/// <item>Cari icazəni <c>kompasos.v_effective_permissions</c> view-dan oxuyur (defolt + override).</item>
/// <item>Vermə/geri alma <see cref="PermissionGuard"/> ilə local yoxlanılır, sonra DB-yə yazılır;
///   DB tərəfindəki <c>enforce_permission_hardlock()</c> trigger-i əlavə müdafiə xəttidir.</item>
/// </list>
/// <para>
/// <b>Wave 8 B3 tenant izolyasiyası:</b> yeni TenantScope overload-ları
/// <see cref="TenantScopedNpgsqlSession"/> ilə <c>app.tenant_id</c> GUC-ını qurur,
/// SQL WHERE isə <c>(@tenantId::uuid IS NULL OR ...)</c> ilə ikinci qat filter tətbiq edir.
/// Root scope-da parametr NULL olur və filter düşür — vendor cross-tenant sorğusu.
/// </para>
/// <para>
/// <b>SXEM DÜZƏLİŞİ (canlı sxem üzrə):</b> bu fayl əvvəl mövcud OLMAYAN sütun adlarına
/// müraciət edirdi və HƏR sorğu <c>42703 undefined_column</c> atırdı:
/// <c>v_effective_permissions.flag_key/granted</c> (əslində <c>flag_code</c>/<c>is_granted</c>),
/// <c>user_permission_overrides.flag_key/granted/granted_at</c> (əslində <c>flag_code</c> +
/// <c>effect kompasos.permission_effect</c> + <c>created_at</c>) və
/// <c>employees.role</c> (bu sütun ÜMUMİYYƏTLƏ yoxdur — rol <c>positions</c>-dadır).
/// Nəticədə <c>HasPermissionAsync</c>-i çağıran hər ekran çökürdü.
/// </para>
/// </summary>
public sealed class SupabasePermissionService : TenantScopedRepositoryBase, IPermissionService
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePermissionService> _log;
    private readonly IAuditLog _audit;
    private readonly DualControlDeadlockGuardUseCase? _deadlockGuard;

    /// <param name="audit">
    /// K-06: icazə verilməsi/geri alınması DƏYİŞMƏZ audit jurnalına yazılmalıdır.
    /// Əvvəl bu sinifdə <see cref="IAuditLog"/> istinadı ÜMUMİYYƏTLƏ yox idi — hadisə
    /// yalnız Serilog-a düşürdü, yəni «kim, kimə, nə vaxt, hansı flag-i verdi» sualının
    /// cavabı audit cədvəlində mövcud deyildi. CLAUDE.md bunu açıq tələb edir.
    /// </param>
    /// <param name="deadlockGuard">
    /// Y-08 — Dual-Control Deadlock Guard. Guard DI-da qeydiyyatdan keçmiş, lakin SIFIR
    /// çağıranı vardı: <c>can_approve_dual_control_override</c>-in SON daşıyıcısından flag
    /// geri alınanda heç bir xəbərdarlıq çıxmırdı və gözləyən manual vaxt override-ları,
    /// cərimə etirazları, növbə dəyişmə sorğuları HEÇ VAXT son hala çatmırdı.
    /// <b>Nullable</b>: guard bloklamır, ona görə onun yoxluğu icazə əməliyyatını dayandırmır
    /// (mövcud testlər üç-arqumentli konstruktoru işlətməyə davam edir).
    /// </param>
    public SupabasePermissionService(
        IConfigManager config, ILogger<SupabasePermissionService> log, IAuditLog audit,
        DualControlDeadlockGuardUseCase? deadlockGuard = null)
    {
        _config = config;
        _log = log;
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _deadlockGuard = deadlockGuard;
    }

    // ─────────────────────────── K-14: override oxusu ─────────────────────────── //

    /// <summary>
    /// Canlı <c>kompasos.user_permission_overrides</c> sütunları:
    /// <c>id | user_id | flag_code | effect (GRANT|DENY) | reason | granted_by | created_at | expires_at</c>.
    /// <para>
    /// <b>Müddəti bitmiş sətir NƏTİCƏYƏ DÜŞMÜR</b> — <c>expires_at</c> keçmişdirsə override
    /// artıq qüvvədə deyil. Süzgəc SQL-dədir, C#-da yox: «indi» server saatıdır və iş
    /// masasının saatına güvənmək olmaz.
    /// </para>
    /// <para>
    /// Tenant filtri <c>employees</c> üzərindən qoyulur, çünki cədvəldə <c>tenant_id</c>
    /// sütunu yoxdur (grant/revoke SQL-ləri ilə eyni naxış).
    /// </para>
    /// </summary>
    internal const string ListOverridesSql =
        @"SELECT o.flag_code, o.effect::text
            FROM kompasos.user_permission_overrides o
           WHERE o.user_id = @u
             AND (o.expires_at IS NULL OR o.expires_at > NOW())
             AND (@tenantId::uuid IS NULL
                  OR EXISTS (SELECT 1 FROM kompasos.employees e
                             WHERE e.id = o.user_id AND e.tenant_id = @tenantId))";

    public async Task<PermissionOverrideSet> ListOverridesAsync(
        TenantScope tenantScope, Guid userId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
        {
            // Fail-closed: DSN yoxdursa boş dəst qaytarmaq DENY override-larını itirərdi.
            // Bura yalnız konfiqurasiyasız (bootstrap) halda çatılır; çağıran bunu
            // «icazələr naməlumdur» kimi göstərməlidir, «override yoxdur» kimi yox.
            throw new InvalidOperationException(
                "Postgres bağlantısı yoxdur — fərdi icazə override-ları oxuna bilmir.");
        }

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        var result = await ReadOverridesAsync(session.Connection, tenantScope, userId, cancellationToken)
            .ConfigureAwait(false);

        _log.LogInformation(
            "PERMISSION_OVERRIDES_LOADED user={User} granted={Granted} denied={Denied}",
            userId, result.Granted.Count, result.Denied.Count);
        return result;
    }

    /// <summary>
    /// Y-02 — override oxusunun bağlantı-paylaşan variantı. Grant/Revoke yolları rol oxusu,
    /// override oxusu və INSERT-i BİR bağlantıda aparır: ayrı bağlantı açsaydıq
    /// <c>app.tenant_id</c> GUC-u yenidən qurulur və eyni məntiqi əməliyyat iki fərqli
    /// sessiyaya bölünərdi.
    /// </summary>
    private async Task<PermissionOverrideSet> ReadOverridesAsync(
        NpgsqlConnection conn, TenantScope tenantScope, Guid userId, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(ListOverridesSql, conn);
        cmd.Parameters.Add("@u", NpgsqlDbType.Uuid).Value = userId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? DBNull.Value : tenantScope.TenantId;

        var granted = new HashSet<Permission>();
        var denied = new HashSet<Permission>();

        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var code = r.GetString(0);
            // Kataloqda olmayan açar (köhnə seed, silinmiş flag) SÜKUTLA ATILIR, lakin
            // loglanır: naməlum açarı «icazə» kimi qəbul etmək fail-open olardı.
            if (!PermissionCatalog.TryFromDbKey(code, out var permission))
            {
                _log.LogWarning("PERMISSION_OVERRIDE_UNKNOWN_FLAG user={User} flag={Flag}", userId, code);
                continue;
            }

            if (string.Equals(r.GetString(1), "DENY", StringComparison.Ordinal)) denied.Add(permission);
            else granted.Add(permission);
        }

        // DENY qazanır — hər iki dəstdə görünən flag qadağan sayılır.
        granted.ExceptWith(denied);
        return new PermissionOverrideSet(granted, denied);
    }

    /// <summary>
    /// Y-02/Y-03 — aktorun EFFEKTİV icazə vəziyyəti (DENY &gt; GRANT &gt; rol-defolt).
    /// <para>
    /// <b>Niyə hər qərar üçün oxunur:</b> <see cref="PermissionGuard"/> iki sual verir və
    /// hər ikisi aktorun ANLIQ vəziyyətindən asılıdır — «aktorda
    /// <c>can_control_user_permissions</c> var?» (Y-03) və «aktor payladığı flag-i özü
    /// daşıyır?» (Y-02). Rol-defoltunu tək başına oxumaq layihədə artıq üç dəfə edilmiş
    /// səhvdir: fərdi <c>DENY</c> görünmür, fərdi <c>GRANT</c> isə itir.
    /// </para>
    /// </summary>
    private async Task<EffectivePermissionSet> ReadActorPermissionsAsync(
        NpgsqlConnection conn, TenantScope tenantScope, Guid actorId, SystemRole actorRole,
        CancellationToken cancellationToken)
    {
        var overrides = await ReadOverridesAsync(conn, tenantScope, actorId, cancellationToken)
            .ConfigureAwait(false);
        return EffectivePermissionSet.Create(actorRole, overrides.Granted, overrides.Denied);
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken cancellationToken)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            {
                _log.LogWarning("Postgres DSN yoxdur — PermissionService fail-closed rejimdə (bütün cavablar false).");
                return null;
            }
        return src;
    }

    // ─────────────────────────── HasPermission ─────────────────────────── //
    //
    // Canlı `kompasos.v_effective_permissions` sütunları:
    //   user_id | tenant_id | flag_code | category | is_granted | is_overridden | actor_priority
    // View-də `tenant_id` OLDUĞU üçün tenant filteri birbaşa view üzərindən verilir —
    // əvvəlki `EXISTS (SELECT 1 FROM employees ...)` alt-sorğusuna ehtiyac yoxdur
    // (bir join az, indeks üzərində sadə bərabərlik).
    // Root scope: @tenantId NULL → filter düşür → vendor cross-tenant sorğusu.
    // SQL sabit kimi ayrılıb ki, sütun adları DB olmadan da test ilə kilidlənsin.
    internal const string HasPermissionSql =
        @"SELECT EXISTS (
            SELECT 1 FROM kompasos.v_effective_permissions p
            WHERE p.user_id = @u AND p.flag_code = @k AND p.is_granted = TRUE
              AND (@tenantId::uuid IS NULL OR p.tenant_id = @tenantId)
          )";

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<bool> HasPermissionAsync(Guid userId, string permissionKey, CancellationToken cancellationToken = default) =>
        HasPermissionAsync(TenantScope.Root, userId, permissionKey, cancellationToken);

    public async Task<bool> HasPermissionAsync(TenantScope tenantScope, Guid userId, string permissionKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return false;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(HasPermissionSql, session.Connection);
        cmd.Parameters.Add("@u", NpgsqlDbType.Uuid).Value = userId;
        cmd.Parameters.Add("@k", NpgsqlDbType.Text).Value = permissionKey;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        var r = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return r is bool b && b;
    }

    // ───────────────── Bir istifadəçinin BÜTÜN effektiv icazələri ───────────────── //
    //
    // `v_effective_permissions` hər istifadəçi üçün 66 flag-in HAMISINI qaytarır
    // (`CROSS JOIN permission_flags`), `is_granted` isə vəzifə matrisi + fərdi override
    // birləşməsidir. Ona görə İKİ sətir sayı lazımdır:
    //   • ümumi sətir sayı  → istifadəçi görünüşdə TAPILDIMI (vəzifəsi varmı, aktivdirmi),
    //   • verilmiş flag-lər → onun faktiki icazələri.
    // Bunları ayırmaq vacibdir: «heç bir icazəsi yoxdur» ilə «belə istifadəçi yoxdur»
    // eyni şey deyil, birincisi legitim konfiqurasiya, ikincisi məlumat qüsurudur.
    internal const string ListEffectiveSql =
        @"SELECT p.flag_code, p.is_granted
            FROM kompasos.v_effective_permissions p
           WHERE p.user_id = @u
             AND (@tenantId::uuid IS NULL OR p.tenant_id = @tenantId)";

    public async Task<IReadOnlySet<Permission>?> ListEffectiveAsync(
        TenantScope tenantScope, Guid userId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
        {
            // Fail-closed: boş dəst qaytarsaydıq çağıran «bu adamın icazəsi yoxdur»
            // nəticəsini çıxarardı və istifadəçi səbəbi görünməyən boş proqrama düşərdi.
            throw new InvalidOperationException(
                "Postgres bağlantısı yoxdur — effektiv icazə dəsti oxuna bilmir.");
        }

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListEffectiveSql, session.Connection);
        cmd.Parameters.Add("@u", NpgsqlDbType.Uuid).Value = userId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

        var granted = new HashSet<Permission>();
        var rows = 0;
        var unknown = 0;

        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows++;
            if (!r.GetBoolean(1)) continue;

            var code = r.GetString(0);
            // Kataloqda olmayan açar (bazaya əl ilə əlavə edilmiş flag) SÜKUTLA ATILIR:
            // kod onu onsuz da heç yerdə soruşmur. Sayı loglanır ki, sürüşmə görünsün.
            if (!PermissionCatalog.TryFromDbKey(code, out var permission)) { unknown++; continue; }
            granted.Add(permission);
        }

        if (rows == 0)
        {
            // Görünüş `JOIN positions` + `WHERE e.is_active` edir. Sıfır sətir demək:
            // istifadəçi deaktivdir, yaxud vəzifəsi yoxdur. Hər iki halda «icazəsi yoxdur»
            // deyib buraxmaq səhv olardı — bu, məlumat qüsurudur və görünməlidir.
            throw new InvalidOperationException(
                $"İstifadəçi effektiv icazə görünüşündə tapılmadı (id={userId}) — "
                + "vəzifəsi təyin olunmayıb və ya hesab deaktivdir.");
        }

        _log.LogInformation(
            "PERMISSION_EFFECTIVE_LOADED user={User} rows={Rows} granted={Granted} unknown={Unknown}",
            userId, rows, granted.Count, unknown);

        return granted;
    }

    // ─────────────────────────── CanGrant ─────────────────────────── //

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<bool> CanGrantAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) =>
        CanGrantAsync(TenantScope.Root, actorId, targetId, permissionKey, cancellationToken);

    public async Task<bool> CanGrantAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return false;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);

        var (actor, target) = await ReadRolesAsync(session.Connection, tenantScope, actorId, targetId, cancellationToken).ConfigureAwait(false);
        if (actor is null || target is null) return false;

        if (!PermissionCatalog.ByDbKey.TryGetValue(permissionKey, out var permission))
        {
            _log.LogWarning("Naməlum icazə açarı: {Key}", permissionKey);
            return false;
        }

        // Y-02/Y-03: qərar aktorun EFFEKTİV icazələri ilə verilir, statik rol-defoltu ilə yox.
        var actorPermissions = await ReadActorPermissionsAsync(
            session.Connection, tenantScope, actorId, actor.Value, cancellationToken).ConfigureAwait(false);

        var decision = PermissionGuard.CanGrant(actor.Value, actorId, target.Value, targetId, permission, actorPermissions);
        if (!decision.IsAllowed)
        {
            _log.LogInformation("CanGrant rədd: reason={Code}, msg={Msg}", decision.ReasonCode, decision.Message);
        }
        return decision.IsAllowed;
    }

    // ─────────────────────────── Grant ─────────────────────────── //

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task GrantPermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) =>
        GrantPermissionAsync(TenantScope.Root, actorId, targetId, permissionKey, cancellationToken);

    public async Task GrantPermissionAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);

        // PERF: tək bağlantı üzərində rol oxu + INSERT edilir — DB round-trip yarıya endi.
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Config yoxdur — grant edilə bilməz.");
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);

        var (actor, target) = await ReadRolesAsync(session.Connection, tenantScope, actorId, targetId, cancellationToken).ConfigureAwait(false);
        if (actor is null || target is null)
            throw new InvalidOperationException("Rollar oxunmadı — grant rədd edildi.");

        if (!PermissionCatalog.ByDbKey.TryGetValue(permissionKey, out var permission))
        {
            _log.LogWarning("Naməlum icazə açarı: {Key}", permissionKey);
            throw new InvalidOperationException("Naməlum icazə açarı.");
        }
        // Y-02/Y-03: aktorun EFFEKTİV icazələri (fərdi DENY/GRANT daxil) eyni bağlantıdan oxunur.
        var actorPermissions = await ReadActorPermissionsAsync(
            session.Connection, tenantScope, actorId, actor.Value, cancellationToken).ConfigureAwait(false);

        var decision = PermissionGuard.CanGrant(actor.Value, actorId, target.Value, targetId, permission, actorPermissions);
        if (!decision.IsAllowed)
        {
            _log.LogInformation("Grant rədd: reason={Code}, msg={Msg}", decision.ReasonCode, decision.Message);
            throw new InvalidOperationException($"Grant rədd edildi ({decision.ReasonCode}): {decision.Message}");
        }

        // Insert-in özündə tenant filter tətbiq etmək üçün yalnız hədəf employees-də tenant-a
        // aid olduqda INSERT edilir (WHERE EXISTS). Root scope halında (@tenantId NULL) hər
        // hansı tenant üzvünə override yazıla bilər — vendor administrasiyası üçün.
        await using var cmd = new NpgsqlCommand(GrantSql, session.Connection);
        cmd.Parameters.Add("@u", NpgsqlDbType.Uuid).Value = targetId;
        cmd.Parameters.Add("@k", NpgsqlDbType.Text).Value = permissionKey;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = actorId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        var rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (rows == 0)
            throw new InvalidOperationException("Hədəf istifadəçi çağıran scope-un tenant-ına aid deyil — grant rədd edildi (SEC-008 fail-closed).");
        _log.LogInformation("Permission {Key} → user {User} verildi (by {Actor}, tenant={Tenant})",
            permissionKey, targetId, actorId, tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString());

        // K-06: hadisə DƏYİŞMƏZ audit jurnalına da yazılır. Serilog fаylı rotasiya olunur və
        // lokal olaraq silinə bilər — icazə dəyişikliyi isə «kim, kimə, nə vaxt» sualına
        // qalıcı cavab tələb edir (CLAUDE.md). Audit yazısı UDULMUR: atılan istisna çağırana
        // çatır, çünki «icazə verildi, lakin izi yoxdur» halı qəbul edilməzdir.
        await _audit.WriteAsync($"permission.grant.{permissionKey}", targetId, tenantScope, cancellationToken)
            .ConfigureAwait(false);
    }

    // ─────────────────────────── Grant/Revoke SQL ─────────────────────────── //
    //
    // İkisi də SİMMETRİK upsert-dir. Bu simmetriya təhlükəsizlik tələbidir, üslub deyil:
    // senior review #6-da Revoke sırf `UPDATE` idi və icazə ROL-DEFOLTUNDAN gəldikdə
    // (yəni override sətri hələ mövcud olmadıqda) 0 sətir dəyişirdi — nəticədə heç nə
    // baş vermirdi, amma kod «geri alındı» loglayır və UI uğur göstərirdi. Deny sətri
    // MÜTLƏQ yaranmalıdır ki, `v_effective_permissions` rol-defoltunu örtsün.
    // SQL sabit kimi ayrılıb ki, bu invariant DB olmadan da test edilə bilsin.
    //
    // Canlı `kompasos.user_permission_overrides` sütunları:
    //   id | user_id | flag_code | effect kompasos.permission_effect | reason | granted_by
    //   | created_at | expires_at
    // Yəni «verildi/geri alındı» BOOLEAN deyil, `GRANT`/`DENY` enum-udur; vaxt sütunu isə
    // `granted_at` yox, `created_at`-dir. UNIQUE indeks (user_id, flag_code) —
    // upsert-in konflikt hədəfi budur.
    //   • `reason` NULL-a icazə verir → boş buraxılır (səbəb mətni ayrıca UI axınıdır).
    //   • `expires_at` TOXUNULMUR — müddətli override ayrı funksionallıqdır; burada
    //     yazılsa, sadə grant/revoke sükutla müddəti sıfırlayardı.

    internal const string GrantSql =
        @"INSERT INTO kompasos.user_permission_overrides (user_id, flag_code, effect, granted_by, created_at)
          SELECT @u, @k, 'GRANT'::kompasos.permission_effect, @by, NOW()
          WHERE @tenantId::uuid IS NULL
             OR EXISTS (SELECT 1 FROM kompasos.employees e
                        WHERE e.id = @u AND e.tenant_id = @tenantId)
          ON CONFLICT (user_id, flag_code) DO UPDATE SET effect = 'GRANT'::kompasos.permission_effect, granted_by = @by, created_at = NOW()";

    internal const string RevokeSql =
        @"INSERT INTO kompasos.user_permission_overrides (user_id, flag_code, effect, granted_by, created_at)
          SELECT @u, @k, 'DENY'::kompasos.permission_effect, @by, NOW()
          WHERE @tenantId::uuid IS NULL
             OR EXISTS (SELECT 1 FROM kompasos.employees e
                        WHERE e.id = @u AND e.tenant_id = @tenantId)
          ON CONFLICT (user_id, flag_code) DO UPDATE SET effect = 'DENY'::kompasos.permission_effect, granted_by = @by, created_at = NOW()";

    /// <summary>
    /// #25 — override sətrini SİLİR (rol defoltuna qaytarır).
    ///
    /// <para>
    /// Tenant süzgəci <b>upsert-lərlə eynidir</b>: `@tenantId` verilibsə sətir yalnız
    /// həmin şirkətin işçisinə aiddirsə silinir — əks halda vendor Root-un sorğusu
    /// başqa şirkətin sətrini silə bilərdi.
    /// </para>
    /// </summary>
    internal const string ResetSql =
        @"DELETE FROM kompasos.user_permission_overrides o
           WHERE o.user_id = @u AND o.flag_code = @k
             AND (@tenantId::uuid IS NULL
                  OR EXISTS (SELECT 1 FROM kompasos.employees e
                             WHERE e.id = o.user_id AND e.tenant_id = @tenantId))";

    // ─────────────────────────── Revoke ─────────────────────────── //

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task RevokePermissionAsync(Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default) =>
        RevokePermissionAsync(TenantScope.Root, actorId, targetId, permissionKey, cancellationToken);

    public async Task RevokePermissionAsync(TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        // Sükutlu `return` = «səlahiyyət geri alındı» görünüşü, əslində istifadəçidə QALIR.
        // Təhlükəsizlik əməliyyatının uğursuzluğu gizlədilə bilməz — fail-closed.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — səlahiyyət geri alına bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);

        var (actor, target) = await ReadRolesAsync(session.Connection, tenantScope, actorId, targetId, cancellationToken).ConfigureAwait(false);
        // Senior review #6 fix: bu iki yol əvvəl SÜKUTLA `return` edirdi — çağıran UI
        // «geri alındı» göstərirdi, icazə isə istifadəçidə QALIRDI. Təhlükəsizlik
        // əməliyyatının uğursuzluğu gizlədilə bilməz.
        if (actor is null || target is null)
            throw new InvalidOperationException(
                "Aktor və ya hədəf rolu oxunmadı — səlahiyyət geri alınmadı (fail-closed).");

        // Y-09 — ASİMMETRİYA BAĞLANDI. Əvvəl bu yolda YALNIZ `RoleGuard.CanActOn` vardı:
        // nə `can_control_user_permissions` yoxlaması (Y-03), nə hardlock qapısı. Nəticədə
        // Admin `can_manage_break_glass` (ROOT_ONLY) üçün DENY sətri yaza bilirdi — Root
        // olmayan aktor ROOT_ONLY flag-in vəziyyətini dəyişirdi (deadlock vektoru).
        //
        // `CanRevoke` `CanGrant`-dan QƏSDƏN daha yumşaqdır: hədəf tərəfi hardlock və
        // anti-fraud qaydaları TƏTBİQ EDİLMİR, əks halda qanunsuz yolla düşmüş flag geri
        // alına bilməzdi. Səbəbləri `PermissionGuard.CanRevoke` sənədindədir.
        if (!PermissionCatalog.ByDbKey.TryGetValue(permissionKey, out var permission))
        {
            _log.LogWarning("Naməlum icazə açarı: {Key}", permissionKey);
            throw new InvalidOperationException("Naməlum icazə açarı — revoke rədd edildi.");
        }

        var actorPermissions = await ReadActorPermissionsAsync(
            session.Connection, tenantScope, actorId, actor.Value, cancellationToken).ConfigureAwait(false);

        var decision = PermissionGuard.CanRevoke(
            actor.Value, actorId, target.Value, targetId, permission, actorPermissions);
        if (!decision.IsAllowed)
        {
            _log.LogWarning("Revoke rədd: reason={Code}, msg={Msg}", decision.ReasonCode, decision.Message);
            throw new UnauthorizedAccessException(
                $"Səlahiyyət geri alına bilməz ({decision.ReasonCode}): {decision.Message}");
        }

        // Y-08 — DEADLOCK GUARD, YAZIDAN ƏVVƏL. Geri alınan flag kritik siyahıdadırsa
        // (`DeadlockCriticalFlags`) guard «bu dəyişiklikdən sonra sıfır daşıyıcı qalacaq»
        // halını hesablayır, audit + `security_events` sətri yazır və bildiriş göndərir.
        // BLOKLAMIR — qərarı insan verir (guard-ın öz davranış qərarı, SPEC bölmə 3).
        //
        // Niyə INSERT-dən ƏVVƏL: `CheckBeforeFlagLossAsync` cari daşıyıcı sayını oxuyur və
        // «>1 qalırsa xəbərdarlıq yoxdur» qərarını verir. Yazıdan sonra çağırılsaydı, sayğac
        // artıq azalmış olardı və son daşıyıcı halı adi «örtük boşluğu» kimi görünərdi —
        // yəni «SON təsdiqçi bu əməliyyatla getdi» faktı audit izində itərdi.
        if (_deadlockGuard is not null && DeadlockCriticalFlags.Contains(permissionKey))
        {
            await _deadlockGuard
                .CheckBeforeFlagLossAsync(tenantScope, new[] { permissionKey }, cancellationToken)
                .ConfigureAwait(false);
        }

        await using var cmd = new NpgsqlCommand(RevokeSql, session.Connection);
        cmd.Parameters.Add("@u", NpgsqlDbType.Uuid).Value = targetId;
        cmd.Parameters.Add("@k", NpgsqlDbType.Text).Value = permissionKey;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = actorId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        var rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if (rows == 0)
            throw new InvalidOperationException(
                "Hədəf istifadəçi çağıran scope-un tenant-ına aid deyil — revoke rədd edildi (SEC-008 fail-closed).");
        _log.LogInformation("Permission {Key} → user {User} geri alındı (by {Actor}, tenant={Tenant})",
            permissionKey, targetId, actorId, tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString());

        // K-06 — grant ilə eyni səbəb. Geri alma daha da vacibdir: icazənin
        // GERİ ALINDIĞI an mübahisəli hallarda əsas sual olur.
        await _audit.WriteAsync($"permission.revoke.{permissionKey}", targetId, tenantScope, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// #25 — fərdi override silinir, istifadəçi ROL DEFOLTUNA qayıdır.
    ///
    /// <para>
    /// <b>Niyə deadlock guard BURADA DA var:</b> silmə əməliyyatı da flag itkisinə
    /// səbəb ola bilər — istifadəçidə <c>GRANT</c> override-ı vardısa və rol defoltu
    /// həmin flag-i daşımırsa, silmə icazəni GÖTÜRÜR. Guard olmasaydı son təsdiqçi
    /// sükutla itə bilərdi.
    /// </para>
    ///
    /// <para>
    /// <b>Sətir yoxdursa istisna ATILMIR:</b> «override yox idi» halı uğurdur —
    /// istifadəçi onsuz da rol defoltundadır. Revoke-dan fərq QƏSDƏNdir: orada 0 sətir
    /// tenant uyğunsuzluğu deməkdir (upsert həmişə sətir yaradır), burada isə normaldır.
    /// </para>
    /// </summary>
    public async Task ResetPermissionToRoleDefaultAsync(
        TenantScope tenantScope, Guid actorId, Guid targetId, string permissionKey,
        CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres DSN konfiqurasiya olunmayıb — override silinə bilmədi (fail-closed).");

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);

        if (_deadlockGuard is not null && DeadlockCriticalFlags.Contains(permissionKey))
        {
            await _deadlockGuard
                .CheckBeforeFlagLossAsync(tenantScope, new[] { permissionKey }, cancellationToken)
                .ConfigureAwait(false);
        }

        await using var cmd = new NpgsqlCommand(ResetSql, session.Connection);
        cmd.Parameters.Add("@u", NpgsqlDbType.Uuid).Value = targetId;
        cmd.Parameters.Add("@k", NpgsqlDbType.Text).Value = permissionKey;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

        var rows = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        _log.LogInformation(
            "Permission {Key} → user {User} rol defoltuna qaytarıldı (silinən sətir: {Rows}, by {Actor})",
            permissionKey, targetId, rows, actorId);

        await _audit.WriteAsync($"permission.reset.{permissionKey}", targetId, tenantScope, cancellationToken)
            .ConfigureAwait(false);
    }

    // ─────────────────────────── Role reads ─────────────────────────── //

    // `GetRolesAsync` (öz bağlantısını açan variant) SİLİNDİ — Y-02-dən sonra hər üç yol
    // (CanGrant/Grant/Revoke) rol oxusunu, override oxusunu və yazını BİR scoped session
    // üzərində aparır. Ayrı bağlantı `app.tenant_id` GUC-unu yenidən qurar və eyni məntiqi
    // qərarı iki fərqli sessiyaya bölərdi.

    /// <summary>
    /// Rol sorğusu — <paramref name="roleExpr"/> <see cref="PositionSchemaResolver"/>-dən gəlir.
    /// <para>
    /// String interpolyasiyası burada TƏHLÜKƏSİZDİR: <c>roleExpr</c> istifadəçi girişi deyil,
    /// resolver-in qapalı siyahısından (<c>UPPER(p.role_code)</c>, <c>UPPER(p.code)</c>, …)
    /// gələn sabitdir. Bütün DƏYƏRLƏR isə parametrlərlə ötürülür.
    /// </para>
    /// </summary>
    internal static string BuildReadRolesSql(string roleExpr) =>
        $@"SELECT e.id, {roleExpr} AS role_code
           FROM kompasos.employees e
           LEFT JOIN kompasos.positions p ON p.id = e.position_id
           WHERE e.id = ANY(@ids)
             AND (@tenantId::uuid IS NULL OR e.tenant_id = @tenantId)";

    private async Task<(SystemRole? actor, SystemRole? target)> ReadRolesAsync(NpgsqlConnection conn, TenantScope tenantScope, Guid actorId, Guid targetId, CancellationToken cancellationToken)
    {
        // `kompasos.employees`-də `role` sütunu YOXDUR (34 sütun; rol `positions.code`-dadır) —
        // köhnə `SELECT id, role FROM employees` sorğusu 42703 atırdı, yəni Grant/Revoke/CanGrant
        // tamamilə sınıq idi. Rol ifadəsi login ilə EYNİ mənbədən (PositionSchemaResolver)
        // alınır: iki ayrı rol-həlli məntiqi = iki ayrı cavab riski.
        // COALESCE(..., 'SELLER') QƏSDƏN YOXDUR — icazə əməliyyatında naməlum rolu Satıcı
        // saymaq fail-OPEN olardı; NULL → RoleCodeParser null → aşağıda CRITICAL log + fail-closed.
        var roleExpr = await PositionSchemaResolver
            .GetRoleColumnExpressionAsync(conn, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(BuildReadRolesSql(roleExpr), conn);
        cmd.Parameters.Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value = new[] { actorId, targetId };
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        SystemRole? actor = null, target = null;
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = r.GetGuid(0);
            // role NULL olduqda ParseRole NRE atardı — sxema-adaptive layihədə DB constraint zəmanətli deyil.
            // Senior review #1 fix: bu impl `MAGAZA_MENECERI` kodunu tanımırdı → null rol →
            // Revoke sükutla heç nə etmirdi. İndi vahid RoleCodeParser + CRITICAL log.
            var rawRole = r.IsDBNull(1) ? null : r.GetString(1);
            var role = RoleCodeParser.Parse(rawRole);
            if (role is null)
                _log.LogCritical(
                    "UNKNOWN_ROLE_CODE '{Code}' employee={Emp} — icazə əməliyyatı fail-closed rədd ediləcək. " +
                    "İşçinin position_id-sini/kompasos.positions rol kodunu düzəlt " +
                    "(kanonik: MAGAZA_MENECERI/KAMERA_NEZARETCISI/SATICI).",
                    rawRole, id);
            if (id == actorId) actor = role;
            if (id == targetId) target = role;
        }
        return (actor, target);
    }

    // ParseRole SİLİNDİ — vahid mənbə: KompasOS.Core.Domain.Auth.RoleCodeParser (review #1).
}

/// <summary>
/// Operatorun DSN-ini Npgsql bağlantı sətrinə çevirir və TLS siyasətini tətbiq edir.
/// <para>
/// <b>Loopback istisnası (2026-09-28):</b> bütün hostlar <c>localhost</c>/<c>127.x</c>/<c>::1</c>-dirsə
/// TLS məcburi DEYİL — defolt <c>Prefer</c>, açıq <c>sslmode=disable</c> isə qəbul olunur.
/// Səbəb: eyni kompüterdəki Postgres («Private Server», nüsxədən bərpanın hədəfi) Windows
/// quraşdırıcısında SSL-siz gəlir və proqram ona ÜMUMİYYƏTLƏ qoşula bilmirdi. Loopback trafiki
/// maşından çıxmır — onu dinləyə bilən artıq bu kompüterin idarəçisidir, yəni TLS burada heç
/// nəyi qorumur. Uzaq hostlar üçün H-1 qaydası (məcburi <c>Require</c>) olduğu kimi qalır.
/// </para>
/// </summary>
public static class DsnConverter
{
    public static string ToNpgsql(string dsn)
    {
        if (dsn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            dsn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(dsn);
            var b = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 5432,
                Database = uri.AbsolutePath.TrimStart('/'),
                SslMode = SslMode.Require
            };
            var parts = uri.UserInfo.Split(':', 2);
            b.Username = Uri.UnescapeDataString(parts[0]);
            if (parts.Length == 2) b.Password = Uri.UnescapeDataString(parts[1]);
            if (IsLoopbackOnly(b.Host))
                b.SslMode = UriSslMode(uri) ?? SslMode.Prefer;
            return b.ConnectionString;
        }

        // PENTEST FIX H-1: key/value formasında verilən DSN-ə də SSL mode Require
        // məcburi edirik. Əvvəlki impl DSN-i olduğu kimi qaytarırdı — operator SslMode=Disable
        // yazsa, TLS-siz açıq trafik keçərdi (kompromis olunmuş şəbəkədə credential leak).
        // Explicit SslMode Prefer/Require/VerifyCA/VerifyFull qalır, əks halda Require zorlanır.
        // Loopback hostda isə operatorun seçimi olduğu kimi qalır (bax sinif şərhi).
        try
        {
            var b = new NpgsqlConnectionStringBuilder(dsn);
            if (b.SslMode is SslMode.Disable or SslMode.Allow && !IsLoopbackOnly(b.Host))
                b.SslMode = SslMode.Require;
            return b.ConnectionString;
        }
        catch
        {
            // Parse edilə bilməyən DSN-i toxunmayaq — caller-ə error qayıtsın.
            return dsn;
        }
    }

    /// <summary>
    /// Npgsql bir neçə hostu vergüllə qəbul edir — istisna YALNIZ hamısı loopback-dirsə.
    /// Biri uzaqdırsa, bağlantı həmin hosta düşə bilər və TLS orada lazımdır.
    /// </summary>
    internal static bool IsLoopbackOnly(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        foreach (var raw in host.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var name = raw.Trim('[', ']');
            var colon = name.LastIndexOf(':');
            // «host:port» forması (IPv6 olmayan) — portu at.
            if (colon > 0 && name.IndexOf(':') == colon) name = name[..colon];
            if (string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase)) continue;
            if (System.Net.IPAddress.TryParse(name, out var ip) && System.Net.IPAddress.IsLoopback(ip)) continue;
            return false;
        }
        return true;
    }

    /// <summary>URI formasında <c>?sslmode=…</c> (yalnız loopback-də nəzərə alınır).</summary>
    private static SslMode? UriSslMode(Uri uri)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length != 2 || !kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase)) continue;
            return Uri.UnescapeDataString(kv[1]).ToLowerInvariant() switch
            {
                "disable" => SslMode.Disable,
                "allow" => SslMode.Allow,
                "prefer" => SslMode.Prefer,
                "require" => SslMode.Require,
                "verify-ca" => SslMode.VerifyCA,
                "verify-full" => SslMode.VerifyFull,
                _ => null,
            };
        }
        return null;
    }
}
