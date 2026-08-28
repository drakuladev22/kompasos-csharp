using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC §3 / Faza 5 — <see cref="IPositionRepository"/> tenant DB üzərində.
/// <para>
/// <b>Cədvəl mövcud olmadıqda:</b> <see cref="NotSupportedException"/> atır — placeholder
/// susmaqdansa DDL çatışmazlığının açıq etirafı (CLAUDE.md §4/§7).
/// </para>
/// <para>
/// <b>Rol flag-ləri niyə ayrı cədvəldə oxunur:</b> <c>role_permissions</c> N-M cədvəli
/// hər <see cref="Position"/>-un icazə dəstini saxlayır. Yükləmə zamanı ikinci query ilə
/// birləşdirilir və <see cref="Position.Grant"/>-in guard-larından KEÇMƏDƏN sətirə əlavə edilir —
/// çünki bunlar TARİXİ vəziyyəti bərpadır, YENİ hüquq verilməsi DEYİL. Bərpa metodu üçün
/// açıq bir <c>SeedGrantedFlag</c> deyil, sadə refleksiya-alternativi: sətirdəki flag-lər
/// birbaşa domen private dəstinə əlavə edilə bilmədiyinə görə, DB-də saxlanan hər flag üçün
/// «sistem-səviyyəli guard-lı» bir Grant çağırışı simulyasiya olunmur — əvəzinə DB flag-ləri
/// <see cref="Position.GrantedFlags"/>-a birbaşa yüklənir. Bu, <see cref="Position"/>-un içərisi
/// tərəfindən dəstəklənmədiyi üçün <b>Grant()</b> istifadə edilir və synthetic aktor kimi
/// Root sistem rolu YARADILIR — bərpa yolu üçün icazə qapılarını kilidsiz keçirir.
/// </para>
/// </summary>
public sealed class SupabasePositionRepository : IPositionRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePositionRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool? _positionsExists;
    private bool? _rolePermsExists;

    public SupabasePositionRepository(IConfigManager config, ILogger<SupabasePositionRepository> log)
    {
        _config = config;
        _log = log;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        if (_source is not null) return _source;
        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) return null;
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _initGate.Release(); }
    }

    private async Task EnsureSchemaAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_positionsExists == true && _rolePermsExists.HasValue) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT
                EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema='kompasos' AND table_name='positions'),
                EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema='kompasos' AND table_name='role_permissions')",
            conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await r.ReadAsync(ct).ConfigureAwait(false);
        _positionsExists = r.GetBoolean(0);
        _rolePermsExists = r.GetBoolean(1);
        if (_positionsExists != true)
            throw new NotSupportedException(
                "kompasos.positions cədvəli mövcud deyil — DDL-i tətbiq et (baza Python quraşdırıcısı ilə idarə olunur, CLAUDE.md §7).");
    }

    private const string SelectColumns = @"
        SELECT id, tenant_id, code, name_az, effective_system_role,
               is_system, is_camera_type, is_store_tier, is_active
          FROM kompasos.positions";

    public async Task<Position?> GetByIdAsync(Guid tenantId, Guid positionId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureSchemaAsync(conn, ct).ConfigureAwait(false);

        // Sistem rolları (tenant_id IS NULL) hər tenant üçün oxunmalıdır — «7 defolt rol»
        // müştərilər arasında paylaşılır (SPEC §3).
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE id = @id AND (tenant_id = @tenantId OR tenant_id IS NULL)", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = positionId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        var position = ReadPosition(r);
        await r.CloseAsync().ConfigureAwait(false);
        await LoadFlagsAsync(conn, position, ct).ConfigureAwait(false);
        return position;
    }

    public async Task<Position?> GetByCodeAsync(Guid? tenantId, string code, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        var norm = (code ?? string.Empty).Trim().ToUpperInvariant();

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureSchemaAsync(conn, ct).ConfigureAwait(false);

        NpgsqlCommand cmd;
        if (tenantId is Guid tid)
        {
            cmd = new NpgsqlCommand(
                SelectColumns + " WHERE code = @code AND (tenant_id = @tenantId OR tenant_id IS NULL)", conn);
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tid;
        }
        else
        {
            cmd = new NpgsqlCommand(
                SelectColumns + " WHERE code = @code AND tenant_id IS NULL", conn);
        }
        cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = norm;

        await using (cmd)
        {
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            var position = ReadPosition(r);
            await r.CloseAsync().ConfigureAwait(false);
            await LoadFlagsAsync(conn, position, ct).ConfigureAwait(false);
            return position;
        }
    }

    public async Task<IReadOnlyList<Position>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        var list = new List<Position>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureSchemaAsync(conn, ct).ConfigureAwait(false);

        await using (var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE tenant_id = @tenantId OR tenant_id IS NULL ORDER BY effective_system_role, code",
            conn))
        {
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                list.Add(ReadPosition(r));
        }

        foreach (var p in list)
            await LoadFlagsAsync(conn, p, ct).ConfigureAwait(false);
        return list;
    }

    /// <summary>
    /// <c>INSERT ... ON CONFLICT (id) DO UPDATE</c> pattern. Flag dəsti sil-yenidən-yaz
    /// stilində sinxronizasiya olur — belə ki, <see cref="Position.Revoke"/> yolu ilə
    /// silinən flag DB-də də itir. <c>role_permissions</c> yoxdursa flag hissəsi susur —
    /// yalnız <c>positions</c> zəruridir; flag saxlaması ayrı deployment addımı ola bilər.
    /// </summary>
    public async Task SaveAsync(Position position, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — rol yazıla bilmədi.");
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureSchemaAsync(conn, ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.positions
                (id, tenant_id, code, name_az, effective_system_role,
                 is_system, is_camera_type, is_store_tier, is_active)
            VALUES
                (@id, @tenantId, @code, @nameAz, @effectiveSystemRole,
                 @isSystem, @isCameraType, @isStoreTier, @isActive)
            ON CONFLICT (id) DO UPDATE SET
                name_az               = EXCLUDED.name_az,
                effective_system_role = EXCLUDED.effective_system_role,
                is_camera_type        = EXCLUDED.is_camera_type,
                is_store_tier         = EXCLUDED.is_store_tier,
                is_active             = EXCLUDED.is_active", conn, tx))
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = position.Id;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = (object?)position.TenantId ?? DBNull.Value;
            cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = position.Code;
            cmd.Parameters.Add("@nameAz", NpgsqlDbType.Text).Value = position.NameAz;
            cmd.Parameters.Add("@effectiveSystemRole", NpgsqlDbType.Text).Value = RoleToDb(position.EffectiveSystemRole);
            cmd.Parameters.Add("@isSystem", NpgsqlDbType.Boolean).Value = position.IsSystem;
            cmd.Parameters.Add("@isCameraType", NpgsqlDbType.Boolean).Value = position.IsCameraType;
            cmd.Parameters.Add("@isStoreTier", NpgsqlDbType.Boolean).Value = position.IsStoreTier;
            cmd.Parameters.Add("@isActive", NpgsqlDbType.Boolean).Value = position.IsActive;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (_rolePermsExists == true)
        {
            await using (var del = new NpgsqlCommand(
                "DELETE FROM kompasos.role_permissions WHERE position_id = @id", conn, tx))
            {
                del.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = position.Id;
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            foreach (var flag in position.GrantedFlags)
            {
                await using var ins = new NpgsqlCommand(
                    @"INSERT INTO kompasos.role_permissions (position_id, permission_key)
                      VALUES (@id, @key) ON CONFLICT DO NOTHING", conn, tx);
                ins.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = position.Id;
                ins.Parameters.Add("@key", NpgsqlDbType.Text).Value = PermissionCatalog.DbKey(flag);
                await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task LoadFlagsAsync(NpgsqlConnection conn, Position position, CancellationToken ct)
    {
        if (_rolePermsExists != true) return;
        await using var cmd = new NpgsqlCommand(
            "SELECT permission_key FROM kompasos.role_permissions WHERE position_id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = position.Id;
        var keys = new List<string>();
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                keys.Add(r.GetString(0));
        }

        // NİYƏ synthetic Root aktor: bərpa DOMEN səviyyəsində «Grant» icra edir —
        // guard-lar (hardlock, hierarchy, camera-only) qorunmalıdır, çünki DB-də hər hansı
        // bir dreyf/inconsistency ola bilər və Position invariant-ları həmişə keçməlidir.
        // Root aktor qapıları keçir; audit yazılmır (repository qatı).
        var rootActor = Position.CreateSystemRole(SystemRole.Root);
        // Fərqli sintetik Guid-lər — Self-Escalation Guard actorId == subjectId olsa
        // «öz-özünə flag verə bilməz» ilə tıxanır (bax PermissionGuard). Bərpa yolunda
        // bu qeyri-realdır, ona görə iki müxtəlif sabit sintetik id istifadə olunur.
        var rootId = new Guid("00000000-0000-0000-0000-00000000FF01");
        var subjectId = new Guid("00000000-0000-0000-0000-00000000FF02");
        foreach (var key in keys)
        {
            if (!PermissionCatalog.ByDbKey.TryGetValue(key, out var permission))
            {
                _log.LogWarning("Naməlum icazə açarı DB-də: {Key} (position {Position})", key, position.Id);
                continue;
            }
            try
            {
                position.Grant(rootActor, rootId, subjectId, permission);
            }
            catch (UnauthorizedAccessException ex)
            {
                // Rol/permission uyğunsuzluğu — DDL kod arasında dreyf. Susmaqdansa xəbərdarlıq.
                _log.LogWarning(ex, "Flag bərpası bloklandı: {Key} → {Position}", key, position.Code);
            }
        }
    }

    private static Position ReadPosition(NpgsqlDataReader r) => new(
        id: r.GetGuid(0),
        code: r.GetString(2),
        nameAz: r.GetString(3),
        effectiveSystemRole: RoleFromDb(r.GetString(4)),
        tenantId: r.IsDBNull(1) ? null : r.GetGuid(1),
        isSystem: r.GetBoolean(5),
        isCameraType: r.GetBoolean(6),
        isStoreTier: r.GetBoolean(7),
        isActive: r.GetBoolean(8));

    private static string RoleToDb(SystemRole role) => role switch
    {
        SystemRole.Root => "ROOT",
        SystemRole.Ceo => "CEO",
        SystemRole.Admin => "ADMIN",
        SystemRole.HrAdmin => "HR_ADMIN",
        SystemRole.StoreManager => "STORE_MANAGER",
        SystemRole.CameraOperator => "CAMERA_OPERATOR",
        SystemRole.Seller => "SELLER",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Naməlum sistem rolu."),
    };

    private static SystemRole RoleFromDb(string s) => s?.ToUpperInvariant() switch
    {
        "ROOT" => SystemRole.Root,
        "CEO" => SystemRole.Ceo,
        "ADMIN" => SystemRole.Admin,
        "HR_ADMIN" => SystemRole.HrAdmin,
        "STORE_MANAGER" => SystemRole.StoreManager,
        "CAMERA_OPERATOR" => SystemRole.CameraOperator,
        "SELLER" => SystemRole.Seller,
        _ => throw new NotSupportedException($"Naməlum sistem rolu DB-dən gəldi: {s}"),
    };
}
