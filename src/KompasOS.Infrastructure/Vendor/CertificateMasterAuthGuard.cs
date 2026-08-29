using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Vendor;

/// <summary>
/// SPEC bölmə 8 — <see cref="IMasterAuthGuard"/>-in vendor DB implementasiyası.
/// <para>
/// <b>Actor → Master leqasiyası:</b> Master aktoru vendor DB-də <c>vendor.master_actors</c> cədvəlində
/// yaşayır və mTLS sertifikat thumbprint-inə bağlanır (join <c>vendor.master_certificates</c>-ə).
/// Bu port sadəcə «bu actor_id Master-dir?» sualına cavab verir — sertifikat handshake-ni HTTP layer
/// (<see cref="MTlsVendorLicenseClient"/>) həyata keçirir, aktoru təyin edən logika UI/UseCase-də
/// (<c>MasterLicensePanelUseCase</c>) sertifikatdan çıxarılmış <c>actor_id</c>-ni bura ötürür.
/// </para>
/// <para>
/// <b>İki audit yolu (SPEC şəffaflıq maddəsi):</b> hər çağırış həm YERLI audit-ə (tenant DB
/// <c>audit_logs</c>), həm də UZAQ vendor audit-inə (<c>vendor.master_auth_events</c>) düşür.
/// Uzaq yol uğursuz olsa çağırış istisna ilə RƏDD OLUR — «bir yerdə audit itdi, digəri qalıb»
/// kifayət deyil (Master aktorun izsiz iş görməsi qadağadır).
/// </para>
/// <para>
/// <b>15 saniyəlik micro-keş:</b> Master License Panel ekranı bir açılışda 10+ dəfə bu portu
/// çağıra bilər (siyahı, seçim, dropdown-lar). Hər dəfə vendor DB-yə join etmək gecikmə yaradır.
/// Keş MÜHÜMDÜR — revoke edildikdən sonra 15 saniyə lag qəbulediləndir (canlı sessiya bloklanmalı
/// deyil, kill-switch onsuz da 24 saatlıq notice ilə gedir).
/// </para>
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class CertificateMasterAuthGuard : IMasterAuthGuard
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(15);

    private readonly VendorDataSource _vendorDb;
    private readonly IAuditLog _localAudit;
    private readonly ILogger<CertificateMasterAuthGuard> _log;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private bool? _tableExists;
    private readonly ConcurrentDictionary<Guid, (bool IsMaster, DateTimeOffset ExpiresAt)> _cache = new();

    public CertificateMasterAuthGuard(
        VendorDataSource vendorDb, IAuditLog localAudit,
        ILogger<CertificateMasterAuthGuard> log)
    {
        _vendorDb = vendorDb;
        _localAudit = localAudit;
        _log = log;
    }

    public async Task<bool> IsMasterActorAsync(Guid actorId, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty) return false;

        // Micro-keşdən yoxla — canlı sessiya iteraiyası üçün.
        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGetValue(actorId, out var entry) && entry.ExpiresAt > now)
            return entry.IsMaster;

        var src = await _vendorDb.GetAsync(ct).ConfigureAwait(false);
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);

        // Master actor: whitelist-də var, revoke edilməyib, ən azı bir aktiv sertifikatı var.
        bool isMaster;
        await using (var cmd = new NpgsqlCommand(@"
            SELECT EXISTS (
                SELECT 1
                FROM vendor.master_actors ma
                JOIN vendor.master_certificates mc ON mc.actor_id = ma.id
                WHERE ma.id = @a
                  AND ma.revoked_at IS NULL
                  AND mc.revoked_at IS NULL)", conn))
        {
            cmd.Parameters.Add("@a", NpgsqlDbType.Uuid).Value = actorId;
            isMaster = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        }

        // Uzaq audit — yerli audit-dən ƏVVƏL, ki uzaq uğursuz olsa çağırışçı istisna alsın
        // (yerli qeyd «master yoxlandı» sonra uzaq «yox, yoxlanmadı» ziddiyyəti yaratmasın).
        await WriteRemoteAuditAsync(conn, actorId, isMaster, ct).ConfigureAwait(false);
        await _localAudit.WriteAsync(
            isMaster ? "vendor.master_auth.granted" : "vendor.master_auth.denied",
            actorId, TenantScope.Root, ct).ConfigureAwait(false);

        _cache[actorId] = (isMaster, now.Add(CacheDuration));
        return isMaster;
    }

    private static async Task WriteRemoteAuditAsync(NpgsqlConnection conn, Guid actorId,
        bool granted, CancellationToken ct)
    {
        // Uzaq audit yazısı — TIME-1 (client vaxtı DB trigger-i ilə əvəz olunur), append-only.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO vendor.master_auth_events
                (id, actor_id, outcome)
            VALUES
                (gen_random_uuid(), @actor, @outcome)", conn);
        cmd.Parameters.Add("@actor", NpgsqlDbType.Uuid).Value = actorId;
        cmd.Parameters.Add("@outcome", NpgsqlDbType.Text).Value = granted ? "GRANTED" : "DENIED";
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_tableExists == true) return;
            await using var cmd = new NpgsqlCommand(
                @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                                  WHERE table_schema = 'vendor' AND table_name = 'master_actors')", conn);
            _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
            if (_tableExists == false)
                throw new NotSupportedException(
                    "vendor.master_actors cədvəli mövcud deyil — vendor DB-ni ayrıca provisionn et (SPEC bölmə 8).");
        }
        finally { _initGate.Release(); }
    }
}
