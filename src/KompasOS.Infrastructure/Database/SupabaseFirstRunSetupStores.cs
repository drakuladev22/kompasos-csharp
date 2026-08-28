using System;
using System.Threading;
using System.Threading.Tasks;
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
/// </summary>
public sealed class SupabaseFirstRunEmployeeWriter : IFirstRunEmployeeWriter
{
    private readonly IConfigManager _config;
    private readonly IPinHasher _hasher;
    private readonly ILogger<SupabaseFirstRunEmployeeWriter> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabaseFirstRunEmployeeWriter(
        IConfigManager config, IPinHasher hasher, ILogger<SupabaseFirstRunEmployeeWriter> log)
    {
        _config = config;
        _hasher = hasher;
        _log = log;
    }

    public async Task CreateAsync(
        Guid employeeId, Guid tenantId, Guid positionId, string firstName, string lastName,
        Guid? storeId, string username, string? notificationEmail, string rawPassword,
        bool mustChangePassword, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");

        // Raw parol dərhal hash-lənir və referensi düşür. `mustChangePassword` `pin_change_required`
        // flag-ı ilə DB-də saxlanılır — ilk giriş məcburi dəyişməyə yönləndirir.
        var hash = _hasher.Hash(rawPassword);

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.employees
                (id, tenant_id, position_id, first_name, last_name, store_id,
                 username, notification_email, pin_hash, pin_change_required, is_active)
            VALUES
                (@id, @t, @pos, @fn, @ln, @store, @user, @mail, @hash, @change, TRUE)", conn);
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

    public async Task<int> CountActiveExecutivesAsync(Guid tenantId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return 0;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        // «Aktiv Root+CEO sayğacı» — `positions.role_code IN ('ROOT','CEO')` şərtini `position_permissions`
        // ilə deyil, positions-un öz sütunundan oxuyur (SETUP-3: sayğac flag-a baxmır). Sxema-adaptiv
        // deyil, çünki role_code sistem enum-udur — kod kimi sabitdir.
        await using var cmd = new NpgsqlCommand(@"
            SELECT COUNT(*)
            FROM kompasos.employees e
            JOIN kompasos.positions p ON p.id = e.position_id
            WHERE e.tenant_id = @t AND e.is_active = TRUE
              AND p.role_code IN ('ROOT','CEO')", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? 0 : Convert.ToInt32(v);
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        if (_source is not null) return _source;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) return null;
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _gate.Release(); }
    }
}

/// <summary>SPEC bölmə 7 — <see cref="IFirstRunStoreWriter"/> real portu.</summary>
public sealed class SupabaseFirstRunStoreWriter : IFirstRunStoreWriter
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFirstRunStoreWriter> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabaseFirstRunStoreWriter(IConfigManager config, ILogger<SupabaseFirstRunStoreWriter> log)
    {
        _config = config;
        _log = log;
    }

    public async Task CreateAsync(
        Guid storeId, Guid tenantId, string code, string name, string brand, string address,
        CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.stores (id, tenant_id, code, name, brand, address)
            VALUES (@id, @t, @code, @name, @brand, @addr)", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = code;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = name;
        cmd.Parameters.Add("@brand", NpgsqlDbType.Text).Value = brand;
        cmd.Parameters.Add("@addr", NpgsqlDbType.Text).Value = address;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<Guid?> GetIdByCodeAsync(Guid tenantId, string code, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "SELECT id FROM kompasos.stores WHERE tenant_id = @t AND code = @c LIMIT 1", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@c", NpgsqlDbType.Text).Value = code;
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? (Guid?)null : (Guid)v;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        if (_source is not null) return _source;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) return null;
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _gate.Release(); }
    }
}

/// <summary>SPEC bölmə 7 — <see cref="IFirstRunPositionLookup"/> real portu.</summary>
public sealed class SupabaseFirstRunPositionLookup : IFirstRunPositionLookup
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFirstRunPositionLookup> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabaseFirstRunPositionLookup(IConfigManager config, ILogger<SupabaseFirstRunPositionLookup> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<Guid?> GetPositionIdByRoleCodeAsync(Guid tenantId, string roleCode, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        // Positions cədvəli tenant-scoped-dir (bir çox konfiqurasiyada); tenant_id sütunu yoxdursa
        // sorğu 0 sətir qaytarar — sihirbaz `null` cavabı sükutla qəbul edir və istifadəçiyə xəbərdarlıq göstərir.
        await using var cmd = new NpgsqlCommand(
            @"SELECT id FROM kompasos.positions
              WHERE role_code = @c AND (tenant_id IS NULL OR tenant_id = @t)
              ORDER BY tenant_id NULLS LAST
              LIMIT 1", conn);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@c", NpgsqlDbType.Text).Value = roleCode ?? string.Empty;
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? (Guid?)null : (Guid)v;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        if (_source is not null) return _source;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) return null;
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _gate.Release(); }
    }
}

/// <summary>SPEC bölmə 7 — <see cref="ITenantProvisioning"/> real portu.</summary>
public sealed class SupabaseTenantProvisioning : ITenantProvisioning
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseTenantProvisioning> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabaseTenantProvisioning(IConfigManager config, ILogger<SupabaseTenantProvisioning> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<bool> EnsureSelfHostedTenantAsync(
        Guid tenantId, string name, string contactEmail, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        // ON CONFLICT DO NOTHING + RETURNING — yaradılıb-yaradılmadığını fərqləndirmək üçün.
        // Sətri geri qaytaran RETURNING yalnız INSERT gerçəkləşdikdə işə düşür.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.license_tenants (tenant_id, name, contact_email, self_hosted)
            VALUES (@id, @name, @mail, TRUE)
            ON CONFLICT (tenant_id) DO NOTHING
            RETURNING tenant_id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = name;
        cmd.Parameters.Add("@mail", NpgsqlDbType.Text).Value = contactEmail;
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is not null && v is not DBNull;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        if (_source is not null) return _source;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_source is not null) return _source;
            var cfg = await _config.LoadAsync(ct).ConfigureAwait(false);
            if (cfg is null || string.IsNullOrWhiteSpace(cfg.PostgresDsn)) return null;
            _source = NpgsqlDataSource.Create(DsnConverter.ToNpgsql(cfg.PostgresDsn!));
            return _source;
        }
        finally { _gate.Release(); }
    }
}
