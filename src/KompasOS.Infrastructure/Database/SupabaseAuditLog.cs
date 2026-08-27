using System;
using System.Threading;
using System.Threading.Tasks;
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

    public async Task WriteAsync(string action, Guid? subjectId, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
        {
            // Bootstrap: config yoxdur → yalnız Serilog-a. İstifadəçi əməliyyatları
            // üçün DB gəldiyi anda bu yol GEDIR, aşağıdakı DB yazı qolu işlədir.
            _log.LogInformation("audit(bootstrap): {Action} → {Subject}", action, subjectId);
            return;
        }

        // Konfiqurasiya var — istisna geriyə buraxılır (use case rollback etsin).
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO kompasos.audit_logs (action, subject_id) VALUES (@a, @s)", conn);
        cmd.Parameters.AddWithValue("@a", action);
        var subjectParam = cmd.Parameters.Add("@s", NpgsqlTypes.NpgsqlDbType.Uuid);
        subjectParam.Value = (object?)subjectId ?? DBNull.Value;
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
