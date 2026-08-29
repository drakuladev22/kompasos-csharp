using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Branding;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC TENANT-1 Faza 2 — <c>kompasos.tenant_branding</c> real port.
/// <para>
/// <b>Logo <c>bytea</c> kimi saxlanılır:</b> PNG başlıq imzası aqreqatda yoxlandığı üçün
/// biz burada baytları olduğu kimi yazırıq. Böyük loqolar audit JSONB-ni şişirdə bilər —
/// aqreqat 512 KB üst-həddi ilə qorunur.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> <c>OpenScopedAsync</c> GUC qurur; Save-də scope
/// <c>branding.TenantId</c> ilə tutuşdurulur.
/// </para>
/// </summary>
public sealed class SupabaseTenantBrandingRepository : TenantScopedRepositoryBase, ITenantBrandingRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseTenantBrandingRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseTenantBrandingRepository(IConfigManager config, ILogger<SupabaseTenantBrandingRepository> log)
    {
        _config = config;
        _log = log;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<TenantBranding?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
        GetAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), tenantId, ct);

    public async Task<TenantBranding?> GetAsync(TenantScope tenantScope, Guid tenantId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, tenantId, "tenant_branding.get");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT tenant_id, company_name, logo_png, accent_color, updated_by, updated_at
              FROM kompasos.tenant_branding WHERE tenant_id = @t", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        var logo = r.IsDBNull(2) ? null : (byte[])r.GetValue(2);
        return TenantBranding.Hydrate(
            tenantId: r.GetGuid(0),
            companyName: r.GetString(1),
            logoPng: logo,
            accentColor: r.IsDBNull(3) ? null : r.GetString(3),
            updatedBy: r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4),
            updatedAtUtc: r.IsDBNull(5) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(5));
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    public Task SaveAsync(TenantBranding branding, CancellationToken ct = default) =>
        SaveAsync(
            branding.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(branding.TenantId),
            branding, ct);

    public async Task SaveAsync(TenantScope tenantScope, TenantBranding branding, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, branding.TenantId, "tenant_branding.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.tenant_branding
                (tenant_id, company_name, logo_png, accent_color, updated_by, updated_at)
            VALUES (@t, @name, @logo, @acc, @by, @at)
            ON CONFLICT (tenant_id) DO UPDATE SET
                company_name = EXCLUDED.company_name,
                logo_png     = EXCLUDED.logo_png,
                accent_color = EXCLUDED.accent_color,
                updated_by   = EXCLUDED.updated_by,
                updated_at   = EXCLUDED.updated_at", session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = branding.TenantId;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = branding.CompanyName;
        cmd.Parameters.Add("@logo", NpgsqlDbType.Bytea).Value = (object?)branding.LogoPng ?? DBNull.Value;
        cmd.Parameters.Add("@acc", NpgsqlDbType.Text).Value = (object?)branding.AccentColor ?? DBNull.Value;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = (object?)branding.UpdatedBy ?? DBNull.Value;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value =
            (object?)branding.UpdatedAtUtc ?? DBNull.Value;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'tenant_branding')", conn);
        var exists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        _tableExists = exists;
        if (!exists)
            throw new NotSupportedException(
                "kompasos.tenant_branding cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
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
