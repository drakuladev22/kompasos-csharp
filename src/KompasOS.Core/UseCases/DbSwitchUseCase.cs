using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Attendance;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;

namespace KompasOS.Core.Application.Infrastructure;

/// <summary>
/// SPEC bölmə 2 (Python `db_switch.py` köçürməsi) — Cloud ↔ Private Server keçidi orkestratoru.
/// <para>
/// <b>Niyə xətti orkestrator, saga deyil (Python izahı):</b> hər addım üçün kompensasiya EYNİDİR
/// («köhnə bazaya qayıt») və saga vəziyyəti DB-də saxlayır — halbuki miqrasiya məhz DB-ni dəyişir,
/// vəziyyətin hansı bazada olduğu sualı cavabsız qalardı.
/// </para>
/// <para>
/// <b>Domain aqreqatı YALNIZ endpoint kataloqu + audit-dir</b> — real bağlantı yönləndirməsi,
/// bufer boşaltması, checksum hesablanması Infrastructure portlarındadır (data-sync-agent).
/// </para>
/// <para>
/// <b>Avtomatik rollback şərtləri:</b> (1) checksum-lar fərqlənir, (2) hər hansı istisna,
/// (3) maintenance window vaxtı bitir. «Qismən uğurlu keçid» statusu MÖVCUD DEYİL.
/// </para>
/// </summary>
public sealed class DbSwitchUseCase
{
    private readonly IReadOnlyModeController _readOnly;
    private readonly IOfflineBufferDrain _buffer;
    private readonly IDatabaseMigrator _migrator;
    private readonly IMigrationEventLog _eventLog;
    private readonly IPermissionService _permissions;
    private readonly IServerClock _clock;
    private readonly IAuditLog _audit;

    public DbSwitchUseCase(
        IReadOnlyModeController readOnly, IOfflineBufferDrain buffer,
        IDatabaseMigrator migrator, IMigrationEventLog eventLog,
        IPermissionService permissions, IServerClock clock, IAuditLog audit)
    {
        _readOnly = readOnly;
        _buffer = buffer;
        _migrator = migrator;
        _eventLog = eventLog;
        _permissions = permissions;
        _clock = clock;
        _audit = audit;
    }

    /// <summary>Təsdiq modalından əvvəl göstərilən xəbərdarlıqlar; bloklamır.</summary>
    public async Task<IReadOnlyList<string>> PreflightAsync(
        Guid tenantId, Guid actorId, MigrationPlan plan, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireRootPermissionAsync(scope, actorId, ct).ConfigureAwait(false);
        var warnings = new List<string>();
        var pending = await _buffer.PendingCountAsync(scope, ct).ConfigureAwait(false);
        if (pending > 0)
            warnings.Add($"{pending} sinxronlaşmamış offline yazı var — keçiddən əvvəl göndəriləcək (maks. {plan.DrainTimeoutSeconds}s).");
        if (await _readOnly.IsReadOnlyAsync(scope, ct).ConfigureAwait(false))
            warnings.Add("Sistem ARTIQ yalnız-oxu rejimindədir — başqa fasilə davam edə bilər.");
        return warnings;
    }

    public async Task<MigrationReport> ExecuteAsync(
        Guid tenantId, Guid actorId, MigrationPlan plan, CancellationToken ct = default)
    {
        var scope = TenantScope.Create(tenantId);
        await RequireRootPermissionAsync(scope, actorId, ct).ConfigureAwait(false);

        var (start, trust) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (trust == TimeTrustLevel.Untrusted)
        {
            await _audit.WriteAsync("db_switch.untrusted_clock", actorId, TenantScope.Root, ct).ConfigureAwait(false);
            var untrustedReport = new MigrationReport(plan) { Status = MigrationStatus.Failed, RollbackReason = "Untrusted clock" };
            return untrustedReport;
        }

        var report = new MigrationReport(plan);
        var window = new MaintenanceWindow(start, plan.WindowMinutes);
        report.EventId = await _eventLog.StartAsync(scope, actorId, plan.Source, plan.Destination, start, ct).ConfigureAwait(false);
        await _audit.WriteAsync("db_switch.started", actorId, TenantScope.Root, ct).ConfigureAwait(false);

        try
        {
            await RunPhasesAsync(scope, plan, window, report, ct).ConfigureAwait(false);
            report.Status = MigrationStatus.Completed;
        }
        catch (Exception ex)
        {
            // Hər istisna rollback deməkdir — dar `catch` yazsaq bir gün naməlum tip yarımçıq keçid qoyardı.
            report.RollbackReason = ex.Message;
            await RollbackAsync(scope, plan, report, ct).ConfigureAwait(false);
        }
        finally
        {
            // Read-only HƏR HALDA açılır — bir səhv bütün mağazaları bloklamamalıdır.
            await LeaveReadOnlySafeAsync(scope, ct).ConfigureAwait(false);
            await FinishAsync(scope, actorId, report, window, ct).ConfigureAwait(false);
        }
        return report;
    }

    private async Task RunPhasesAsync(
        TenantScope scope, MigrationPlan plan, MaintenanceWindow window,
        MigrationReport report, CancellationToken ct)
    {
        // 1. Texniki fasilə açılır.
        report.FailedPhase = MigrationPhase.OpenWindow;
        await _readOnly.EnterReadOnlyAsync(scope,
            $"Baza keçidi: {plan.Source.Kind} → {plan.Destination.Kind}", ct).ConfigureAwait(false);
        await DoneAsync(report, MigrationPhase.OpenWindow, window, ct).ConfigureAwait(false);

        // 2. Bufer boşaldılır — TAM sinxronizasiya tələb olunur.
        report.FailedPhase = MigrationPhase.DrainBuffer;
        var remaining = await _buffer.FlushAsync(scope, ct).ConfigureAwait(false);
        if (remaining > 0)
            throw new InvalidOperationException($"{remaining} offline yazı sinxronlaşdırıla bilmədi — keçid başlamır.");
        report.BufferFlushed = true;
        await DoneAsync(report, MigrationPhase.DrainBuffer, window, ct).ConfigureAwait(false);

        // 3. Mənbə checksum — bufer boşaldıqdan SONRA.
        report.FailedPhase = MigrationPhase.PreflightChecksum;
        var preflight = await _migrator.ChecksumAsync(scope, plan.Source, ct).ConfigureAwait(false);
        report.Checksums = new ChecksumPair(preflight);
        await DoneAsync(report, MigrationPhase.PreflightChecksum, window, ct).ConfigureAwait(false);

        // 4. Köçürmə.
        report.FailedPhase = MigrationPhase.CopyData;
        await _migrator.CopyAsync(scope, plan.Source, plan.Destination, ct).ConfigureAwait(false);
        await DoneAsync(report, MigrationPhase.CopyData, window, ct).ConfigureAwait(false);

        // 5. Hədəf checksum və müqayisə.
        report.FailedPhase = MigrationPhase.PostflightChecksum;
        var postflight = await _migrator.ChecksumAsync(scope, plan.Destination, ct).ConfigureAwait(false);
        report.Checksums = new ChecksumPair(preflight, postflight);
        if (!report.Checksums.Matched)
            throw new InvalidOperationException("Pre-flight və post-flight barmaq izləri fərqlənir — məlumat tam köçürülməyib.");
        await DoneAsync(report, MigrationPhase.PostflightChecksum, window, ct).ConfigureAwait(false);

        // 6. Bağlantının yönləndirilməsi — YALNIZ checksum uğurlu olduqdan sonra.
        report.FailedPhase = MigrationPhase.SwitchConnection;
        await _migrator.SwitchActiveAsync(scope, plan.Destination, ct).ConfigureAwait(false);
        await DoneAsync(report, MigrationPhase.SwitchConnection, window, ct).ConfigureAwait(false);

        // 7. Fasilə bağlanır — pəncərə yoxlaması aparılmır (sonuncu addım).
        report.FailedPhase = MigrationPhase.CloseWindow;
        report.CompletedPhases.Add(MigrationPhase.CloseWindow);
        report.FailedPhase = null;
    }

    private async Task DoneAsync(
        MigrationReport report, MigrationPhase phase, MaintenanceWindow window, CancellationToken ct)
    {
        report.CompletedPhases.Add(phase);
        var (now, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (window.IsExpired(now))
            throw new TimeoutException(
                $"Texniki fasilə vaxtı bitdi ({window.MaxMinutes} dəq) — «{phase}» addımından sonra.");
    }

    private async Task RollbackAsync(
        TenantScope scope, MigrationPlan plan, MigrationReport report, CancellationToken ct)
    {
        var reason = report.RollbackReason ?? "Naməlum xəta";
        try
        {
            await _migrator.RollbackAsync(scope, plan.Source, reason, ct).ConfigureAwait(false);
            report.Status = MigrationStatus.RolledBack;
        }
        catch (Exception ex)
        {
            // Ən pis hal — rollback-in özü uğursuz. FAILED status; istifadəçiyə açıq deyilir.
            report.Status = MigrationStatus.Failed;
            report.RollbackReason = $"{reason} · GERİ QAYTARMA DA UĞURSUZ OLDU: {ex.Message}";
        }
    }

    private async Task LeaveReadOnlySafeAsync(TenantScope scope, CancellationToken ct)
    {
        try { await _readOnly.LeaveReadOnlyAsync(scope, ct).ConfigureAwait(false); }
        catch
        {
            // Sistem read-only qalır — audit-ə kritik yazılır, istisna buradan aşağı buraxılmır
            // ki, əsas rollback yolu tamamlansın. Infrastructure log-u ayrıca kritik səviyyədə yazır.
            await _audit.WriteAsync("db_switch.read_only_stuck", null, TenantScope.Root, ct).ConfigureAwait(false);
        }
    }

    private async Task FinishAsync(
        TenantScope scope, Guid actorId, MigrationReport report, MaintenanceWindow window, CancellationToken ct)
    {
        var (endTime, _) = await _clock.NowAsync(ct).ConfigureAwait(false);
        if (report.EventId is Guid eventId)
        {
            await _eventLog.FinishAsync(
                scope, eventId, report.Status, report.Checksums, report.BufferFlushed,
                rolledBack: report.Status == MigrationStatus.RolledBack,
                rollbackReason: report.RollbackReason, windowEndUtc: endTime, ct).ConfigureAwait(false);
        }
        await _audit.WriteAsync(
            report.Succeeded ? "db_switch.completed"
            : report.Status == MigrationStatus.RolledBack ? "db_switch.rolled_back"
            : "db_switch.failed", actorId, TenantScope.Root, ct).ConfigureAwait(false);
    }

    private async Task RequireRootPermissionAsync(TenantScope scope, Guid actorId, CancellationToken ct)
    {
        if (!await _permissions.HasPermissionAsync(scope, actorId, Permission.CanSwitchDb, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("«can_switch_db» səlahiyyəti yoxdur — bu əməliyyat yalnız Root-dur.");
    }
}
