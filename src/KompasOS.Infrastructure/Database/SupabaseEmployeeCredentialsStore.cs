using System;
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
/// SPEC Faza 3 — <see cref="IEmployeeCredentialsStore"/> tenant DB üzərində.
/// Sütunlar SPEC-in <c>employees</c> sxemasına uyğundur.
/// <para>
/// <b>Wave 8 B3 tenant izolyasiyası:</b> PIN hash / lockout sayğacları hər tenant üçün
/// AYRICA scope edilir — eyni <c>employee_id</c>-nin müxtəlif tenant-lərdə görünə bilməsi
/// halına qarşı (kadr köçürməsi, test data). Yeni TenantScope overload-ları
/// <see cref="TenantScopedNpgsqlSession"/> ilə <c>app.tenant_id</c> GUC-ını qurur — SQL
/// tərəfindəki <c>(@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c> filtri ilə birgə
/// defense-in-depth. Köhnə imzalar backwards-compat üçün saxlanılır və <see cref="TenantScope.Root"/>
/// scope-una düşür.
/// </para>
/// </summary>
public sealed class SupabaseEmployeeCredentialsStore : TenantScopedRepositoryBase, IEmployeeCredentialsStore
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseEmployeeCredentialsStore> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _initGate = new(1, 1);

    public SupabaseEmployeeCredentialsStore(IConfigManager config, ILogger<SupabaseEmployeeCredentialsStore> log)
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

    // Köhnə imza — Root scope-a düşür (Wave 8 B3-dən əvvəlki çağırış yerləri hələ mövcuddur).
    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<EmployeeCredentials?> GetAsync(Guid employeeId, CancellationToken cancellationToken = default) =>
        GetAsync(TenantScope.Root, employeeId, cancellationToken);

    public async Task<EmployeeCredentials?> GetAsync(TenantScope tenantScope, Guid employeeId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        // (@tenantId::uuid IS NULL OR tenant_id = @tenantId): Root scope halında filter atılır
        // (vendor cross-tenant diaqnostika); adi scope halında sərt filter.
        await using var cmd = new NpgsqlCommand(
            @"SELECT id, pin_hash, totp_secret, failed_pin_attempts, pin_locked_until, is_active
              FROM kompasos.employees
              WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false)) return null;
        return new EmployeeCredentials(
            EmployeeId: r.GetGuid(0),
            PinHash: r.IsDBNull(1) ? null : r.GetString(1),
            TotpSecret: r.IsDBNull(2) ? null : r.GetString(2),
            FailedAttempts: r.IsDBNull(3) ? 0 : r.GetInt32(3),
            LockedUntilUtc: r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
            IsDeactivated: !r.GetBoolean(5));
    }

    [Obsolete("Wave 8 B3: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task UpdateAttemptsAsync(Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken cancellationToken = default) =>
        UpdateAttemptsAsync(TenantScope.Root, employeeId, failedAttempts, lockedUntilUtc, cancellationToken);

    public async Task UpdateAttemptsAsync(TenantScope tenantScope, Guid employeeId, int failedAttempts, DateTimeOffset? lockedUntilUtc, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        // UPDATE-də tenant filter var: cross-tenant employee_id kollisyası halında yalnış
        // sətri toxumur — SEC-008 fail-closed müqaviləsi.
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.employees
              SET failed_pin_attempts = @f, pin_locked_until = @l
              WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@f", NpgsqlDbType.Integer).Value = failedAttempts;
        cmd.Parameters.Add("@l", NpgsqlDbType.TimestampTz).Value = (object?)lockedUntilUtc ?? DBNull.Value;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
