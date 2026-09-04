using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Erp;
using KompasOS.Core.Domain.Security;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Erp;

/// <summary>
/// SPEC bölmə 7 (Python `erp_connection.py` köçürməsi) — 1C server bağlantı sihirbazı.
/// <para>
/// <b>Struktur qaydalar:</b>
/// (1) Permission.CanManageErpServers (ERP_INFRA qrupu, ADI can_manage_erp_connections ilə QARIŞDIRILMIR);
/// (2) Test nəticəsi çağırandan qəbul edilmir — use case özü işlədir;
/// (3) Test uğursuzsa sətir Draft qalır, aktiv olmur;
/// (4) Rollback TEST TƏLƏB ETMİR — «indi heç nə işləmir» halında lazımdır.
/// </para>
/// </summary>
public sealed class ErpConnectionUseCase
{
    private readonly IErpServerRepository _repo;
    private readonly IErpConnectionTester _tester;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IDomainEventDispatcher _events;
    private readonly IAuditLog _audit;

    public ErpConnectionUseCase(
        IErpServerRepository repo, IErpConnectionTester tester,
        IPermissionService permissions, IServerClock clock,
        IDomainEventDispatcher events, IAuditLog audit)
    {
        _repo = repo;
        _tester = tester;
        _permissions = permissions;
        _clock = clock;
        _events = events;
        _audit = audit;
    }

    /// <summary>[Bağlantını Test Et] — heç nə yazmır.</summary>
    public async Task<ErpTestResult> TestAsync(
        Guid tenantId, Guid actorId, ErpServer draft, CancellationToken ct = default)
    {
        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageErpServers, ct).ConfigureAwait(false))
            return new ErpTestResult(ErpOutcome.NotAuthorized, null);
        var result = await _tester.TestAsync(draft, ct).ConfigureAwait(false);
        return new ErpTestResult(result.Ok ? ErpOutcome.Ok : ErpOutcome.TestFailed, result);
    }

    /// <summary>Yeni server yaradır və yalnız test uğurlu olarsa aktivləşdirir.</summary>
    public async Task<ErpServerResult> CreateAsync(
        Guid tenantId, Guid actorId, string serverName, ErpConnectorType type,
        string host, int port, string infobase, string username, SecretHandle password,
        int syncIntervalSeconds, string? plainPassword = null, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageErpServers, ct).ConfigureAwait(false))
        {
            await _audit.WriteAsync("erp.create.denied", actorId, auditScope, ct).ConfigureAwait(false);
            return new ErpServerResult(ErpOutcome.NotAuthorized, null, null);
        }

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ErpServerResult(ErpOutcome.UntrustedClock, null, null);

        ErpServer server;
        try
        {
            server = ErpServer.Create(
                Guid.NewGuid(), tenantId, serverName, type, host, port, infobase, username, password,
                syncIntervalSeconds, actorId, now);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            await _audit.WriteAsync("erp.create.invalid", actorId, auditScope, ct).ConfigureAwait(false);
            return new ErpServerResult(ErpOutcome.InvalidInput, null, null);
        }

        // TEST NƏTİCƏSİ ÇAĞIRANDAN QƏBUL EDİLMİR (Python izahı) — use case özü işlədir.
        var test = await _tester.TestAsync(server, ct).ConfigureAwait(false);
        if (!test.Ok)
        {
            await _audit.WriteAsync("erp.create.test_failed", actorId, auditScope, ct).ConfigureAwait(false);
            return new ErpServerResult(ErpOutcome.TestFailed, server, test);
        }

        try { server.Activate(actorId, now); }
        catch (InvalidOperationException)
        {
            await _audit.WriteAsync("erp.create.not_activatable", actorId, auditScope, ct).ConfigureAwait(false);
            return new ErpServerResult(ErpOutcome.NotActivatable, server, test);
        }

        // Y-45 — açıq parol (varsa) repozitoriyaya ötürülür: yalnız orada AES-256-GCM
        // ilə şifrələnib `password_encrypted`-ə yazılır. `null` olduqda mövcud şifrəli
        // dəyər TOXUNULMUR — «adı dəyiş» əməliyyatı parolu silməməlidir.
        await _repo.SaveAsync(TenantScope.Create(tenantId), server, plainPassword, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(server.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("erp.server.added", actorId, auditScope, ct).ConfigureAwait(false);
        return new ErpServerResult(ErpOutcome.Ok, server, test);
    }

    /// <summary>Mövcud serveri yeniləyir. Test uğurluysa köhnə sətir backup-a düşür.</summary>
    public async Task<ErpServerResult> UpdateAsync(
        Guid tenantId, Guid actorId, Guid serverId, string serverName, ErpConnectorType type,
        string host, int port, string infobase, string username, SecretHandle password,
        int syncIntervalSeconds, string? plainPassword = null, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageErpServers, ct).ConfigureAwait(false))
            return new ErpServerResult(ErpOutcome.NotAuthorized, null, null);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ErpServerResult(ErpOutcome.UntrustedClock, null, null);

        var server = await _repo.GetAsync(TenantScope.Create(tenantId), serverId, ct).ConfigureAwait(false);
        if (server is null)
            return new ErpServerResult(ErpOutcome.NotFound, null, null);

        try
        {
            server.ReplaceConfig(serverName, type, host, port, infobase, username, password, syncIntervalSeconds, actorId, now);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            return new ErpServerResult(ErpOutcome.InvalidInput, server, null);
        }

        var test = await _tester.TestAsync(server, ct).ConfigureAwait(false);
        if (!test.Ok)
        {
            await _audit.WriteAsync("erp.update.test_failed", actorId, auditScope, ct).ConfigureAwait(false);
            return new ErpServerResult(ErpOutcome.TestFailed, server, test);
        }

        try { server.Activate(actorId, now); }
        catch (InvalidOperationException)
        {
            return new ErpServerResult(ErpOutcome.NotActivatable, server, test);
        }

        await _repo.BackupAsync(TenantScope.Create(tenantId), serverId, ct).ConfigureAwait(false);
        // Y-45 — açıq parol (varsa) repozitoriyaya ötürülür: yalnız orada AES-256-GCM
        // ilə şifrələnib `password_encrypted`-ə yazılır. `null` olduqda mövcud şifrəli
        // dəyər TOXUNULMUR — «adı dəyiş» əməliyyatı parolu silməməlidir.
        await _repo.SaveAsync(TenantScope.Create(tenantId), server, plainPassword, ct).ConfigureAwait(false);
        await _events.DispatchAllAsync(server.CollectEvents(), ct).ConfigureAwait(false);
        await _audit.WriteAsync("erp.server.updated", actorId, auditScope, ct).ConfigureAwait(false);
        return new ErpServerResult(ErpOutcome.Ok, server, test);
    }

    /// <summary>Bir kliklə geri qaytar — sonuncu işlək konfiqurasiya, test tələb olunmur.</summary>
    public async Task<ErpServerResult> RollbackAsync(
        Guid tenantId, Guid actorId, Guid serverId, CancellationToken ct = default)
    {
        // Wave 7 audit tenant izolyasiyası: audit sətri real tenant-a bağlanır (əvvəl Root → tenant_id NULL).
        var auditScope = TenantScope.Create(tenantId);

        if (!await _permissions.HasPermissionAsync(TenantScope.Create(tenantId), actorId, Permission.CanManageErpServers, ct).ConfigureAwait(false))
            return new ErpServerResult(ErpOutcome.NotAuthorized, null, null);

        var (now, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
            return new ErpServerResult(ErpOutcome.UntrustedClock, null, null);

        var restored = await _repo.RestoreLastBackupAsync(TenantScope.Create(tenantId), serverId, actorId, now, ct).ConfigureAwait(false);
        if (restored is null)
        {
            await _audit.WriteAsync("erp.rollback.no_backup", actorId, auditScope, ct).ConfigureAwait(false);
            return new ErpServerResult(ErpOutcome.NotFound, null, null);
        }
        // Geri qaytarma səbəbi audit sətrində qalır (Python izahı: dokumentdə deyil, sətirin özündə).
        await _audit.WriteAsync("erp.server.rolled_back", actorId, auditScope, ct).ConfigureAwait(false);
        return new ErpServerResult(ErpOutcome.Ok, restored, null);
    }
}

public enum ErpOutcome
{
    Ok = 0,
    NotAuthorized = 1,
    UntrustedClock = 2,
    InvalidInput = 3,
    TestFailed = 4,
    NotActivatable = 5,
    NotFound = 6,
}

public sealed record ErpServerResult(ErpOutcome Outcome, ErpServer? Server, ErpConnectionTestResult? Test);
public sealed record ErpTestResult(ErpOutcome Outcome, ErpConnectionTestResult? Test);
