using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC — audit_logs cədvəlinə server-vaxtı ilə append-only yazır.
/// DB tərəfi <c>enforce_server_created_at</c> trigger-i klient-vaxtına etibar etmir.
///
/// **AUDIT YAZISI İSTİSNA UDMUR** (CLAUDE.md §5). Konfiqurasiya olunmuş DB-də
/// yazı uğursuz olarsa istisna use case-ə buraxılır ki, üst tranzaksiya geri
/// qaytarılsın. Yalnız BOOTSTRAP fazasında (config faylı hələ yazılmayıb, DSN
/// yoxdur) yumşaq deqradasiya olur — Serilog-a fallback yazı düşür və method
/// normal qayıdır. Sürətli quraşdırma zamanı audit-siz keçmək qəsdli müstəsnadir;
/// istifadəçi PIN daxil etməyə çatanda config artıq var olacaq.
///
/// <para>
/// <b>Wave 7 tenant izolyasiyası:</b> INSERT sətrinə <c>tenant_id</c> sütunu daxil edilir
/// (<see cref="IAuditLog.WriteAsync(string, Guid?, TenantScope, CancellationToken)"/> overload-u).
/// Köhnə <c>WriteAsync(action, subject, ct)</c> çağırıları hələ də compile olur amma
/// Obsolete warning verir — bu qol <see cref="TenantScope.Root"/> ilə "tenant_id NULL"
/// (vendor/master audit yazısı) semantikasına düşür.
/// </para>
/// </summary>
public sealed class SupabaseAuditLog : IAuditLog
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAuditLog> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabaseAuditLog(IConfigManager config, ILogger<SupabaseAuditLog> log)
    {
        _config = config;
        _log = log;
    }

    // Köhnə imza — Wave 7-yə qədər 61 çağırış yeri var. Backwards-compat SAXLA amma
    // yeni tenant-aware overload-a yönləndir. `TenantScope.Root` göndərilir ki, yeni
    // qol NULL `tenant_id` yazsın — mövcud davranış (kolon qəsdən boş) qorunur.
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §1.1)")]
    public Task WriteAsync(string action, Guid? subjectId, CancellationToken cancellationToken = default) =>
        WriteAsync(action, subjectId, TenantScope.Root, cancellationToken);

    /// <summary>
    /// Tenant-scope-lu INSERT: <c>tenant_id</c> sütununa <see cref="TenantScope.TenantId"/>
    /// yazılır; Root scope halında <c>NULL</c> (vendor audit izi cross-tenant görünsün deyə —
    /// bu bilərəkdən seçilmiş sentineldir, "kimsə forgot to set context" DEYİL).
    /// </summary>
    public async Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
        {
            // Bootstrap: config yoxdur → yalnız Serilog-a. İstifadəçi əməliyyatları
            // üçün DB gəldiyi anda bu yol GEDIR, aşağıdakı DB yazı qolu işlədir.
            _log.LogInformation("audit(bootstrap): {Action} → {Subject} (tenant={Tenant})",
                action, subjectId, tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString());
            return;
        }

        // Root scope: `tenant_id` NULL — vendor/master audit izi cross-tenant oxunsun deyə
        // (TENANT_ISOLATION_ANALYSIS §1.1 — Root sentinel-i "hələ təyin olunmayıb" deyil,
        // "bilərəkdən cross-tenant" deməkdir).
        object tenantValue = tenantScope.IsRoot
            ? DBNull.Value
            : tenantScope.TenantId;

        // Konfiqurasiya var — istisna geriyə buraxılır (use case rollback etsin).
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO kompasos.audit_logs (action, subject_id, tenant_id) VALUES (@a, @s, @t)", conn);
        cmd.Parameters.AddWithValue("@a", action);
        var subjectParam = cmd.Parameters.Add("@s", NpgsqlTypes.NpgsqlDbType.Uuid);
        subjectParam.Value = (object?)subjectId ?? DBNull.Value;
        cmd.Parameters.Add("@t", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantValue;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
