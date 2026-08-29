using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Analytics;
using KompasOS.Core.Domain.Audit;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Compliance;
using KompasOS.Core.Domain.FaceControl;
using KompasOS.Core.Domain.Performance;
using KompasOS.Core.Domain.Policies;
using KompasOS.Core.Domain.Support;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

// Bu fayl Wave 3 use-case-lərinin lazım gördüyü portların **real Npgsql/Supabase**
// impl-lərini saxlayır. Şablon: SupabaseFineRepository / SupabaseOpsRepositories —
// hər sinifdə lazy `NpgsqlDataSource`, `information_schema` əsaslı cədvəl mövcudluğu,
// 100% parametrized SQL və client-verilən `created_at`-in DB trigger-i (TIME-1)
// tərəfindən əvəzlənməsi. Miqrasiya YARADILMIR (CLAUDE.md §7).
//
// DSN yoxdursa (bootstrap fazası): oxu boş, yazı InvalidOperationException — in-memory
// impl-lər DI-də paralel qeydiyyata düşür və UI test rejimində boot etsin deyə.

internal static class Wave3ScopeHelper
{
    // Wave 8 Batch B: Guid tenantId port imzasından TenantScope-a keçid. Empty gələrsə Root
    // sentinel-i qaytarır — köhnə davranışı (tenant_id NULL filter) qorumaq üçün, çünki bu
    // Wave 3 SystemLimits adapter-ləri global Root parametrləri oxuyurdu.
    public static TenantScope ToScope(Guid tenantId)
        => tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId);
}

// ─────────────────────────── SCHEDULED JOBS ─────────────────────────── //

/// <summary>
/// <c>kompasos.scheduled_jobs</c> — planlayıcı icarəsi. `Acquire` atomik
/// `INSERT ... ON CONFLICT (tenant_id, job_key, scheduled_for) DO UPDATE`-dır və şərtli
/// `WHERE` ilə YARAŞ-təhlükəsizdir: (a) tamamlanmış slot toxunulmaz,
/// (b) canlı icarə (`leased_until > now`) başqa instansiyaya keçmir,
/// (c) cəhd tavanı aşılıbsa yeni cəhd yoxdur. Bu üç şərtin ATOMİK yoxlanışı
/// DB kilidləri ilə təmin olunur — tətbiq tərəfindəki `SemaphoreSlim` çox-terminallı
/// quraşdırmada heç nə qorumur (bax <see cref="JobRunnerUseCase"/> başlığı).
/// </summary>
public sealed class SupabaseScheduledJobRepository : IScheduledJobRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseScheduledJobRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseScheduledJobRepository(IConfigManager config, ILogger<SupabaseScheduledJobRepository> log)
    { _config = config; _log = log; }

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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='scheduled_jobs')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.scheduled_jobs cədvəli mövcud deyil — DDL-i tətbiq et.");
    }

    public async Task<bool> AcquireAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
        string instanceId, DateTimeOffset now, DateTimeOffset leasedUntil, int maxAttempts,
        CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return false;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);

        // ATOMİK üç-şərtli icarə: succeeded_at NULL, cəhd < max, ya heç kim yoxdur ya
        // da icarə vaxtı keçib. Şərti UPSERT (`ON CONFLICT ... DO UPDATE ... WHERE`)
        // — `xmax` sistem sütunu ilə INSERT vs UPDATE ayrılır.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.scheduled_jobs
                (tenant_id, job_key, scheduled_for, instance_id, leased_until, attempts, first_attempted_at)
            VALUES
                (@tenant, @key, @slot, @inst, @until, 1, @now)
            ON CONFLICT (tenant_id, job_key, scheduled_for) DO UPDATE SET
                instance_id  = EXCLUDED.instance_id,
                leased_until = EXCLUDED.leased_until,
                attempts     = kompasos.scheduled_jobs.attempts + 1,
                failed_at    = NULL,
                last_error   = NULL
            WHERE kompasos.scheduled_jobs.succeeded_at IS NULL
              AND kompasos.scheduled_jobs.attempts < @maxAttempts
              AND (kompasos.scheduled_jobs.leased_until IS NULL
                   OR kompasos.scheduled_jobs.leased_until <= @now)
            RETURNING 1", conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@key", NpgsqlDbType.Text).Value = jobKey;
        cmd.Parameters.Add("@slot", NpgsqlDbType.TimestampTz).Value = scheduledFor;
        cmd.Parameters.Add("@inst", NpgsqlDbType.Text).Value = instanceId;
        cmd.Parameters.Add("@until", NpgsqlDbType.TimestampTz).Value = leasedUntil;
        cmd.Parameters.Add("@now", NpgsqlDbType.TimestampTz).Value = now;
        cmd.Parameters.Add("@maxAttempts", NpgsqlDbType.Integer).Value = maxAttempts;

        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is not null;
    }

    public async Task<bool> MarkSucceededAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
        string instanceId, DateTimeOffset finishedAt, string? resultDetail, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return false;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        // instance_id müqayisəsi — başqa instansiya süqut edibsə onun yazısını üzərinə yazma.
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.scheduled_jobs
            SET succeeded_at = @at, result_detail = @detail, last_error = NULL
            WHERE tenant_id = @tenant AND job_key = @key AND scheduled_for = @slot
              AND instance_id = @inst AND succeeded_at IS NULL", conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@key", NpgsqlDbType.Text).Value = jobKey;
        cmd.Parameters.Add("@slot", NpgsqlDbType.TimestampTz).Value = scheduledFor;
        cmd.Parameters.Add("@inst", NpgsqlDbType.Text).Value = instanceId;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = finishedAt;
        cmd.Parameters.Add("@detail", NpgsqlDbType.Text).Value = (object?)resultDetail ?? DBNull.Value;
        var rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return rows == 1;
    }

    public async Task<bool> MarkFailedAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
        string instanceId, DateTimeOffset finishedAt, string error, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return false;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            UPDATE kompasos.scheduled_jobs
            SET failed_at = @at, last_error = @err
            WHERE tenant_id = @tenant AND job_key = @key AND scheduled_for = @slot
              AND instance_id = @inst AND succeeded_at IS NULL", conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@key", NpgsqlDbType.Text).Value = jobKey;
        cmd.Parameters.Add("@slot", NpgsqlDbType.TimestampTz).Value = scheduledFor;
        cmd.Parameters.Add("@inst", NpgsqlDbType.Text).Value = instanceId;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = finishedAt;
        cmd.Parameters.Add("@err", NpgsqlDbType.Text).Value = error;
        var rows = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return rows == 1;
    }
}

// ─────────────────────────── AUDIT LOG READER ─────────────────────────── //

/// <summary>
/// <c>kompasos.audit_logs</c> oxuma portu. <b>Sxema-adaptivdir</b>: Python quraşdırıcısı
/// müxtəlif miqrasiya versiyalarında sütun adlarını dəyişə bilər
/// (<c>action</c>/<c>action_code</c>, <c>occurred_at</c>/<c>created_at</c>) — biz sabit
/// siyahıdan mövcud olanı seçirik (SupabaseEmployeeDirectory naxışı). Filter tərəfində
/// bütün dəyərlər parametrizədir; dinamik <c>WHERE</c> fraqmentləri yalnız kəşf edilmiş
/// sabit sütun adları ilə qurulur (identifier injection yoxdur).
/// </summary>
public sealed class SupabaseAuditLogReader : IAuditLogReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAuditLogReader> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ColumnMap? _columns;

    private sealed record ColumnMap(
        string Id, string OccurredAt, string ActorId, string ActorName,
        string Action, string EntityType, string EntityId,
        string Reason, string BeforeState, string AfterState,
        string MachineName, string AppVersion);

    public SupabaseAuditLogReader(IConfigManager config, ILogger<SupabaseAuditLogReader> log)
    { _config = config; _log = log; }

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

    private async Task<ColumnMap?> DiscoverColumnsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_columns is not null) return _columns;
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = new NpgsqlCommand(
            @"SELECT column_name FROM information_schema.columns
              WHERE table_schema='kompasos' AND table_name='audit_logs'", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await r.ReadAsync(ct).ConfigureAwait(false)) cols.Add(r.GetString(0));
        }
        if (cols.Count == 0) return null;

        static string Pick(HashSet<string> cols, params string[] candidates)
        {
            foreach (var c in candidates) if (cols.Contains(c)) return c;
            return candidates[0];   // sxema uyğunsuzluğunda ilk fallback — SQL xətası aydın olacaq
        }

        _columns = new ColumnMap(
            Id: Pick(cols, "id", "entry_id"),
            OccurredAt: Pick(cols, "occurred_at", "created_at"),
            ActorId: Pick(cols, "actor_id", "user_id"),
            ActorName: Pick(cols, "actor_name", "user_name"),
            Action: Pick(cols, "action", "action_code"),
            EntityType: Pick(cols, "entity_type", "target_type"),
            EntityId: Pick(cols, "entity_id", "target_id"),
            Reason: Pick(cols, "reason", "note"),
            BeforeState: Pick(cols, "before_state", "before_state_json"),
            AfterState: Pick(cols, "after_state", "after_state_json"),
            MachineName: Pick(cols, "machine_name", "hostname"),
            AppVersion: Pick(cols, "app_version", "version"));
        return _columns;
    }

    public async Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
        AuditFilter filters, CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return (Array.Empty<AuditEntry>(), 0);
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var c = await DiscoverColumnsAsync(conn, cancellationToken).ConfigureAwait(false);
        if (c is null) return (Array.Empty<AuditEntry>(), 0);

        var where = new StringBuilder(" WHERE 1=1");
        var parms = new List<(string Name, NpgsqlDbType Type, object Value)>();
        if (!string.IsNullOrEmpty(filters.Action))
        { where.Append($" AND {c.Action} = @action"); parms.Add(("@action", NpgsqlDbType.Text, filters.Action)); }
        if (!string.IsNullOrEmpty(filters.EntityType))
        { where.Append($" AND {c.EntityType} = @etype"); parms.Add(("@etype", NpgsqlDbType.Text, filters.EntityType)); }
        if (filters.ActorId.HasValue)
        { where.Append($" AND {c.ActorId} = @actor"); parms.Add(("@actor", NpgsqlDbType.Uuid, filters.ActorId.Value)); }
        if (filters.Since.HasValue)
        { where.Append($" AND {c.OccurredAt} >= @since"); parms.Add(("@since", NpgsqlDbType.TimestampTz, filters.Since.Value)); }
        if (filters.Until.HasValue)
        { where.Append($" AND {c.OccurredAt} <= @until"); parms.Add(("@until", NpgsqlDbType.TimestampTz, filters.Until.Value)); }
        if (!string.IsNullOrEmpty(filters.Search))
        {
            // ILIKE yalnız üç sərbəst-mətn sütununda — hər sütun ayrı OR-la (indeks planı üçün).
            where.Append($" AND ({c.Action} ILIKE @q OR COALESCE({c.Reason},'') ILIKE @q OR COALESCE({c.ActorName},'') ILIKE @q)");
            parms.Add(("@q", NpgsqlDbType.Text, "%" + filters.Search + "%"));
        }

        // PERF-5: `COUNT(*) OVER()` window funksiyası ilə səhifə + total TƏK sorğu.
        var sql =
            $"SELECT {c.Id}, {c.OccurredAt}, {c.ActorId}, COALESCE({c.ActorName},''), " +
            $"{c.Action}, COALESCE({c.EntityType},''), {c.EntityId}, {c.Reason}, " +
            $"{c.BeforeState}, {c.AfterState}, {c.MachineName}, {c.AppVersion}, " +
            $"COUNT(*) OVER() AS total_count " +
            $"FROM kompasos.audit_logs{where} " +
            $"ORDER BY {c.OccurredAt} DESC LIMIT @limit OFFSET @offset";

        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var p in parms) cmd.Parameters.Add(p.Name, p.Type).Value = p.Value;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = filters.Limit;
        cmd.Parameters.Add("@offset", NpgsqlDbType.Integer).Value = filters.Offset;

        var list = new List<AuditEntry>();
        int total = 0;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new AuditEntry(
                EntryId: r.GetInt64(0),
                OccurredAt: r.GetFieldValue<DateTimeOffset>(1),
                ActorId: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2),
                ActorName: r.GetString(3),
                Action: r.GetString(4),
                EntityType: r.GetString(5),
                EntityId: r.IsDBNull(6) ? null : r.GetValue(6).ToString(),
                Reason: r.IsDBNull(7) ? null : r.GetString(7),
                BeforeStateJson: r.IsDBNull(8) ? null : r.GetValue(8).ToString(),
                AfterStateJson: r.IsDBNull(9) ? null : r.GetValue(9).ToString(),
                MachineName: r.IsDBNull(10) ? null : r.GetString(10),
                AppVersion: r.IsDBNull(11) ? null : r.GetString(11)));
            total = r.GetInt32(12);   // hər sətirdə eyni window count
        }
        return (list, total);
    }

    public async Task<IReadOnlyList<string>> DistinctActionsAsync(CancellationToken cancellationToken = default)
    {
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<string>();
        await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var c = await DiscoverColumnsAsync(conn, cancellationToken).ConfigureAwait(false);
        if (c is null) return Array.Empty<string>();

        var list = new List<string>();
        // 1000 hədd — dropdown üçün; müəssəsə səviyyəsində action adları həmişə məhduddur.
        await using var cmd = new NpgsqlCommand(
            $"SELECT DISTINCT {c.Action} FROM kompasos.audit_logs " +
            $"WHERE {c.Action} IS NOT NULL ORDER BY {c.Action} LIMIT 1000", conn);
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false)) list.Add(r.GetString(0));
        return list;
    }
}

// ─────────────────────────── SUPPORT ─────────────────────────── //

public sealed class SupabaseSupportTicketRepository : ISupportTicketRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSupportTicketRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tablesExist;

    public SupabaseSupportTicketRepository(IConfigManager config, ILogger<SupabaseSupportTicketRepository> log)
    { _config = config; _log = log; }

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

    private async Task EnsureTablesAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tablesExist == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT
                EXISTS(SELECT 1 FROM information_schema.tables
                        WHERE table_schema='kompasos' AND table_name='support_tickets') AND
                EXISTS(SELECT 1 FROM information_schema.tables
                        WHERE table_schema='kompasos' AND table_name='support_messages')", conn);
        _tablesExist = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tablesExist == false)
            throw new NotSupportedException(
                "kompasos.support_tickets / support_messages cədvəlləri mövcud deyil — DDL-i tətbiq et.");
    }

    public async Task<Guid?> FindOpenTicketAsync(Guid tenantId, SupportChannel channel, Guid openedBy, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        // «Açıq»: status != 'CLOSED' — Resolved da etiraz pəncərəsi üçün açıq sayılır.
        await using var cmd = new NpgsqlCommand(
            @"SELECT id FROM kompasos.support_tickets
              WHERE tenant_id = @tenant AND opened_by = @opener
                AND channel = @channel AND status <> 'CLOSED'
              ORDER BY created_at DESC LIMIT 1", conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@opener", NpgsqlDbType.Uuid).Value = openedBy;
        cmd.Parameters.Add("@channel", NpgsqlDbType.Text).Value = ChannelToDb(channel);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is Guid g ? g : (Guid?)null;
    }

    public async Task OpenTicketAsync(Guid ticketId, Guid tenantId, Guid openedBy, string subject,
        SupportChannel channel, bool urgent, DateTimeOffset createdAt, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — müraciət açıla bilmədi.");
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        // `created_at` göndərilmir — TIME-1 trigger-i.
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.support_tickets
                (id, tenant_id, opened_by, subject, channel, urgent, status)
              VALUES (@id, @tenant, @opener, @subject, @channel, @urgent, 'OPEN')", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ticketId;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@opener", NpgsqlDbType.Uuid).Value = openedBy;
        cmd.Parameters.Add("@subject", NpgsqlDbType.Text).Value = subject;
        cmd.Parameters.Add("@channel", NpgsqlDbType.Text).Value = ChannelToDb(channel);
        cmd.Parameters.Add("@urgent", NpgsqlDbType.Boolean).Value = urgent;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Wave 7-dən əvvəlki tenant-siz oxu — cross-tenant sızma riski var.</summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<SupportThread?> GetThreadAsync(Guid ticketId, CancellationToken ct = default) =>
        GetThreadAsync(TenantScope.Root, ticketId, ct);

    /// <summary>
    /// Tenant-scope-lu oxu. Adi scope halında <c>WHERE id = @id AND tenant_id = @tenantId</c>
    /// fail-closed filter tətbiq olunur (cross-tenant support-desk oxu qadağan). Root scope
    /// halında <c>@tenantId</c> NULL göndərilir və planlaşdırıcı ikinci qolu buraxır — developer
    /// support-desk cross-tenant ticket oxuya bilər (bu, bilərəkdən seçilmiş sentineldir).
    /// </summary>
    public async Task<SupportThread?> GetThreadAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);

        Guid? tenantId = null;
        string subject = string.Empty;
        SupportTicketStatus status = SupportTicketStatus.Open;
        DateTimeOffset createdAt = default;
        SupportChannel channel = SupportChannel.Technical;
        Guid? openedBy = null;
        bool urgent = false;

        await using (var head = new NpgsqlCommand(
            @"SELECT tenant_id, opened_by, subject, channel, urgent, status, created_at
              FROM kompasos.support_tickets
              WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", conn))
        {
            head.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ticketId;
            head.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            await using var r = await head.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            tenantId = r.GetGuid(0);
            openedBy = r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1);
            subject = r.GetString(2);
            channel = ChannelFromDb(r.GetString(3));
            urgent = r.GetBoolean(4);
            status = StatusFromDb(r.GetString(5));
            createdAt = r.GetFieldValue<DateTimeOffset>(6);
        }

        var messages = new List<SupportMessage>();
        await using (var body = new NpgsqlCommand(
            @"SELECT id, sender_id, body, is_from_developer, from_telegram, created_at
              FROM kompasos.support_messages WHERE ticket_id = @id ORDER BY created_at", conn))
        {
            body.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ticketId;
            await using var r = await body.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                messages.Add(new SupportMessage(
                    MessageId: r.GetGuid(0),
                    TicketId: ticketId,
                    Body: r.GetString(2),
                    CreatedAt: r.GetFieldValue<DateTimeOffset>(5),
                    IsFromDeveloper: r.GetBoolean(3),
                    SenderId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1),
                    FromTelegram: r.GetBoolean(4)));
            }
        }
        return new SupportThread(
            TicketId: ticketId, Subject: subject, Status: status, CreatedAt: createdAt,
            Messages: messages, Channel: channel, OpenedBy: openedBy, IsUrgent: urgent);
    }

    public async Task AppendMessageAsync(Guid messageId, Guid ticketId, Guid? senderId, string body,
        bool isFromDeveloper, bool fromTelegram, DateTimeOffset createdAt, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — mesaj əlavə edilə bilmədi.");
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.support_messages
                (id, ticket_id, sender_id, body, is_from_developer, from_telegram)
              VALUES (@id, @ticket, @sender, @body, @dev, @tg)", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = messageId;
        cmd.Parameters.Add("@ticket", NpgsqlDbType.Uuid).Value = ticketId;
        cmd.Parameters.Add("@sender", NpgsqlDbType.Uuid).Value = (object?)senderId ?? DBNull.Value;
        cmd.Parameters.Add("@body", NpgsqlDbType.Text).Value = body;
        cmd.Parameters.Add("@dev", NpgsqlDbType.Boolean).Value = isFromDeveloper;
        cmd.Parameters.Add("@tg", NpgsqlDbType.Boolean).Value = fromTelegram;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SetStatusAsync(Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — status dəyişdirilə bilmədi.");
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.support_tickets
              SET status = @status, updated_at = @at
              WHERE id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ticketId;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(status);
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = at;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task RaiseUrgencyAsync(Guid ticketId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        // Idempotent — TRUE-nu TRUE-a qoyur, downgrade yoxdur.
        await using var cmd = new NpgsqlCommand(
            "UPDATE kompasos.support_tickets SET urgent = TRUE WHERE id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ticketId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string ChannelToDb(SupportChannel c) => c switch
    {
        SupportChannel.Technical => "TECHNICAL",
        SupportChannel.Internal => "INTERNAL",
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "Naməlum kanal."),
    };
    private static SupportChannel ChannelFromDb(string s) => s.Trim().ToUpperInvariant() switch
    {
        "TECHNICAL" => SupportChannel.Technical,
        "INTERNAL" => SupportChannel.Internal,
        _ => throw new NotSupportedException($"Naməlum kanal DB-dən: {s}"),
    };
    private static string StatusToDb(SupportTicketStatus s) => s switch
    {
        SupportTicketStatus.Open => "OPEN",
        SupportTicketStatus.Waiting => "WAITING",
        SupportTicketStatus.Resolved => "RESOLVED",
        SupportTicketStatus.Closed => "CLOSED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum status."),
    };
    private static SupportTicketStatus StatusFromDb(string s) => s.Trim().ToUpperInvariant() switch
    {
        "OPEN" => SupportTicketStatus.Open,
        "WAITING" => SupportTicketStatus.Waiting,
        "RESOLVED" => SupportTicketStatus.Resolved,
        "CLOSED" => SupportTicketStatus.Closed,
        _ => throw new NotSupportedException($"Naməlum status DB-dən: {s}"),
    };
}

/// <summary>
/// Sürət-həddi sayğacının iki primitivi. Riyaziyyat DB tərəfindədir — burada yalnız
/// <c>kompasos.support_chat_throttle</c> cədvəlindən lockout vaxtını oxu, mesaj göndərilməsini
/// isə <c>kompasos.record_support_message_throttle</c> saxlanılan funksiyası ilə qeyd et.
/// Sayğacın MƏNTİQİ (max/lockout dəqiqələri) DB-dədir; port geniş olsaydı tətbiq
/// tərəfindən manipulyasiya olardı (bax <see cref="ISupportThrottleRepository"/> başlığı).
/// </summary>
public sealed class SupabaseSupportThrottleRepository : TenantScopedRepositoryBase, ISupportThrottleRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSupportThrottleRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabaseSupportThrottleRepository(IConfigManager config, ILogger<SupabaseSupportThrottleRepository> log)
    { _config = config; _log = log; }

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

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<DateTimeOffset?> LockoutUntilAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
        LockoutUntilAsync(Wave3ScopeHelper.ToScope(tenantId), employeeId, ct);

    public async Task<DateTimeOffset?> LockoutUntilAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // Root scope halında NULL-OR-match: developer support-desk cross-tenant lockout
            // vəziyyətini görə bilər (adətən boş).
            await using var cmd = new NpgsqlCommand(
                @"SELECT lockout_until FROM kompasos.support_chat_throttle
                  WHERE employee_id = @emp AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
                session.Connection);
            cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (result is null || result is DBNull) return null;
            return (DateTimeOffset)result;
        }
        // Cədvəl yoxdursa null qaytar — throttle söndürülmüş sayılır (SEC pozulmur:
        // real quraşdırmada cədvəl mütləq DDL ilə yaradılır).
        catch (PostgresException ex) when (ex.SqlState == "42P01")
        {
            _log.LogWarning("support_chat_throttle cədvəli yoxdur — sürət qapısı susdu.");
            return null;
        }
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task RegisterMessageAsync(Guid tenantId, Guid employeeId, DateTimeOffset at, CancellationToken ct = default) =>
        RegisterMessageAsync(Wave3ScopeHelper.ToScope(tenantId), employeeId, at, ct);

    public async Task RegisterMessageAsync(TenantScope tenantScope, Guid employeeId, DateTimeOffset at, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // Saxlanılan funksiya sayğac + lockout-u ATOMİK yeniləyir. Port geniş deyil —
            // hədd və pəncərəni tətbiq tərəfindən oxutdurmuruq (bax interfeys başlığı).
            // Root scope-da funksiya çağırışı üçün tenant_id NULL göndərilir; DB tərəfindəki
            // funksiya bunu «bütün tenant üçün no-op» kimi rədd etməlidir (real callback yoxdur:
            // support widget həmişə real tenant kontekstində göndərir).
            await using var cmd = new NpgsqlCommand(
                "SELECT kompasos.record_support_message_throttle(@tenant, @emp, @at)",
                session.Connection);
            cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
            cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = at;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        // Funksiya yoxdursa fallback: sadə UPSERT (throttle söndürülür — real DDL həmişə mövcud
        // olmalıdır, bu yalnız test/dev-də susma yolu).
        catch (PostgresException ex) when (ex.SqlState is "42883" or "42P01")
        {
            _log.LogWarning("record_support_message_throttle funksiyası yoxdur — sayğac artırılmadı.");
        }
    }
}

// ─────────────────────────── PERFORMANCE REVIEWS ─────────────────────────── //

/// <summary><c>kompasos.performance_reviews</c> — `UNIQUE(tenant,employee,period)` ilə upsert.
/// `updated_at` biznes məzmununu daşıyır (təkrar qiymətləndirmə vaxtı) — üzərinə yazılır;
/// `created_at` isə TIME-1 trigger-i tərəfindən doldurulur.</summary>
public sealed class SupabasePerformanceReviewRepository : TenantScopedRepositoryBase, IPerformanceReviewRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePerformanceReviewRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabasePerformanceReviewRepository(IConfigManager config, ILogger<SupabasePerformanceReviewRepository> log)
    { _config = config; _log = log; }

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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='performance_reviews')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.performance_reviews cədvəli mövcud deyil.");
    }

    private const string SelectColumns = @"
        SELECT id, tenant_id, employee_id, reviewer_id, period, ratings, notes,
               created_at, updated_at, overall_score
        FROM kompasos.performance_reviews";

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<PerformanceReview?> GetAsync(Guid tenantId, Guid employeeId, string period, CancellationToken ct = default) =>
        GetAsync(Wave3ScopeHelper.ToScope(tenantId), employeeId, period, ct);

    public async Task<PerformanceReview?> GetAsync(TenantScope tenantScope, Guid employeeId, string period, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE employee_id = @emp AND period = @period AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@period", NpgsqlDbType.Text).Value = period;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveAsync(PerformanceReview review, CancellationToken ct = default) =>
        SaveAsync(Wave3ScopeHelper.ToScope(review.TenantId), review, ct);

    public async Task SaveAsync(TenantScope tenantScope, PerformanceReview review, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, review.TenantId, "performance_review.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — qiymətləndirmə yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // UNIQUE(tenant,employee,period) unikal indeks üzərində DO UPDATE — Python migrations/020.
        // `overall_score` üzərinə YAZILIR (Root düsturu dəyişsə yeni qiymətləndirmədə yeni bal;
        // BƏRPA yolunda köhnə sətir köhnə balla qalır — aqreqat başlığı).
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.performance_reviews
                (id, tenant_id, employee_id, reviewer_id, period, ratings, notes, updated_at, overall_score)
            VALUES
                (@id, @tenant, @emp, @reviewer, @period, @ratings::jsonb, @notes, @updated, @score)
            ON CONFLICT (tenant_id, employee_id, period) DO UPDATE SET
                reviewer_id   = EXCLUDED.reviewer_id,
                ratings       = EXCLUDED.ratings,
                notes         = EXCLUDED.notes,
                updated_at    = EXCLUDED.updated_at,
                overall_score = EXCLUDED.overall_score", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = review.Id;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = review.TenantId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = review.EmployeeId;
        cmd.Parameters.Add("@reviewer", NpgsqlDbType.Uuid).Value = review.ReviewerId;
        cmd.Parameters.Add("@period", NpgsqlDbType.Text).Value = review.Period;
        cmd.Parameters.Add("@ratings", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(review.Ratings);
        cmd.Parameters.Add("@notes", NpgsqlDbType.Text).Value = (object?)review.Notes ?? DBNull.Value;
        cmd.Parameters.Add("@updated", NpgsqlDbType.TimestampTz).Value = review.UpdatedAt;
        cmd.Parameters.Add("@score", NpgsqlDbType.Numeric).Value = review.OverallScore;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<PerformanceReview>> ListForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
        ListForEmployeeAsync(Wave3ScopeHelper.ToScope(tenantId), employeeId, ct);

    public async Task<IReadOnlyList<PerformanceReview>> ListForEmployeeAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<PerformanceReview>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE employee_id = @emp AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId) ORDER BY period DESC",
            session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    private static PerformanceReview Read(NpgsqlDataReader r)
    {
        var ratingsJson = r.IsDBNull(5) ? "{}" : r.GetValue(5).ToString() ?? "{}";
        var ratings = JsonSerializer.Deserialize<Dictionary<string, int>>(ratingsJson)
                      ?? new Dictionary<string, int>();
        return new PerformanceReview(
            reviewId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            employeeId: r.GetGuid(2),
            reviewerId: r.GetGuid(3),
            period: r.GetString(4),
            ratings: ratings,
            notes: r.IsDBNull(6) ? null : r.GetString(6),
            createdAt: r.GetFieldValue<DateTimeOffset>(7),
            updatedAt: r.GetFieldValue<DateTimeOffset>(8),
            overallScore: r.IsDBNull(9) ? (decimal?)null : r.GetDecimal(9));
    }
}

// ─────────────────────────── EXPORT CORRECTION ─────────────────────────── //

public sealed class SupabaseExportCorrectionRepository : TenantScopedRepositoryBase, IExportCorrectionRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseExportCorrectionRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseExportCorrectionRepository(IConfigManager config, ILogger<SupabaseExportCorrectionRepository> log)
    { _config = config; _log = log; }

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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='export_manual_corrections')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.export_manual_corrections cədvəli mövcud deyil.");
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveAsync(ExportCorrection entry, CancellationToken cancellationToken = default) =>
        SaveAsync(Wave3ScopeHelper.ToScope(entry.TenantId), entry, cancellationToken);

    public async Task SaveAsync(TenantScope tenantScope, ExportCorrection entry, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, entry.TenantId, "export_correction.save");

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — düzəliş yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        // Append-only: hər düzəliş yeni sətir. DB CHECK `LENGTH(reason) >= 10` — kod tərəfi
        // eyni həddi <see cref="ExportPreflightUseCase.MinReasonLength"/>-də tətbiq edir
        // (ikiqat müdafiə: skript-lə ekranı yan keçən üçün DB tərəfindəki CHECK saxlayır).
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.export_manual_corrections
                (id, tenant_id, export_type, employee_id, target_date, field,
                 old_value, new_value, reason, corrected_by)
            VALUES
                (@id, @tenant, @type, @emp, @date, @field,
                 @old, @new, @reason, @by)", session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = entry.CorrectionId;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = entry.TenantId;
        cmd.Parameters.Add("@type", NpgsqlDbType.Text).Value = entry.ExportType;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = entry.EmployeeId;
        cmd.Parameters.Add("@date", NpgsqlDbType.Date).Value = entry.TargetDate;
        cmd.Parameters.Add("@field", NpgsqlDbType.Text).Value = entry.Field;
        cmd.Parameters.Add("@old", NpgsqlDbType.Text).Value = (object?)entry.OldValue ?? DBNull.Value;
        cmd.Parameters.Add("@new", NpgsqlDbType.Text).Value = (object?)entry.NewValue ?? DBNull.Value;
        cmd.Parameters.Add("@reason", NpgsqlDbType.Text).Value = entry.Reason;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = entry.CorrectedBy;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<ExportCorrection>> ListForRangeAsync(
        Guid tenantId, string exportType, DateOnly start, DateOnly end,
        CancellationToken cancellationToken = default) =>
        ListForRangeAsync(Wave3ScopeHelper.ToScope(tenantId), exportType, start, end, cancellationToken);

    public async Task<IReadOnlyList<ExportCorrection>> ListForRangeAsync(
        TenantScope tenantScope, string exportType, DateOnly start, DateOnly end,
        CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<ExportCorrection>();
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, tenant_id, export_type, employee_id, target_date, field,
                   old_value, new_value, reason, corrected_by, created_at
            FROM kompasos.export_manual_corrections
            WHERE export_type = @type
              AND target_date BETWEEN @start AND @end
              AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
            ORDER BY created_at", session.Connection);
        cmd.Parameters.Add("@type", NpgsqlDbType.Text).Value = exportType;
        cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = start;
        cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = end;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            list.Add(new ExportCorrection(
                CorrectionId: r.GetGuid(0), TenantId: r.GetGuid(1), ExportType: r.GetString(2),
                EmployeeId: r.GetGuid(3), TargetDate: r.GetFieldValue<DateOnly>(4),
                Field: r.GetString(5),
                OldValue: r.IsDBNull(6) ? null : r.GetString(6),
                NewValue: r.IsDBNull(7) ? null : r.GetString(7),
                Reason: r.GetString(8), CorrectedBy: r.GetGuid(9),
                CorrectedAt: r.GetFieldValue<DateTimeOffset>(10)));
        return list;
    }
}

// ─────────────────────────── DASHBOARD LAYOUT ─────────────────────────── //

public sealed class SupabaseDashboardLayoutStore : TenantScopedRepositoryBase, IDashboardLayoutStore
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseDashboardLayoutStore> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseDashboardLayoutStore(IConfigManager config, ILogger<SupabaseDashboardLayoutStore> log)
    { _config = config; _log = log; }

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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='dashboard_layouts')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.dashboard_layouts cədvəli mövcud deyil.");
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et — RLS bağlantıda GUC ilə qurulur")]
    public Task<IReadOnlyList<string>?> LoadAsync(Guid employeeId, CancellationToken ct = default) =>
        LoadAsync(TenantScope.Root, employeeId, ct);

    public async Task<IReadOnlyList<string>?> LoadAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // JSONB text[] — `null` vs `[]` fərqlidir (bax IDashboardLayoutStore xülasə).
        // employee_id + tenant_id kompozit yoxdur — cədvəldə employee_id UNIQUE-dir;
        // scope RLS üçün əsas müdafiə xəttidir (GUC qurulmuş bağlantı politikanı işlədir).
        await using var cmd = new NpgsqlCommand(
            "SELECT layout FROM kompasos.dashboard_layouts WHERE employee_id = @emp", session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (result is null || result is DBNull) return null;
        var json = result.ToString() ?? "[]";
        return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et — RLS bağlantıda GUC ilə qurulur")]
    public Task SaveAsync(Guid employeeId, IReadOnlyList<string> layout, CancellationToken ct = default) =>
        SaveAsync(TenantScope.Root, employeeId, layout, ct);

    public async Task SaveAsync(TenantScope tenantScope, Guid employeeId, IReadOnlyList<string> layout, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — düzülüş yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // UPSERT — bir işçi üçün bir sətir. RLS bağlantıda qurulmuş `app.tenant_id`
        // GUC-u ilə cross-tenant yazma qarşısını alır.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.dashboard_layouts (employee_id, layout, updated_at)
            VALUES (@emp, @layout::jsonb, @now)
            ON CONFLICT (employee_id) DO UPDATE SET
                layout     = EXCLUDED.layout,
                updated_at = EXCLUDED.updated_at", session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@layout", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(layout);
        cmd.Parameters.Add("@now", NpgsqlDbType.TimestampTz).Value = DateTimeOffset.UtcNow;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

// ─────────────────────────── FACE PROFILE READER ─────────────────────────── //

/// <summary>
/// <c>kompasos.face_embeddings</c> — üz vektorları. <b>Silmir</b> (araşdırma qərarı HR-dədir);
/// yalnız oxu. Embedding sütunu <c>bytea</c> ya da <c>real[]</c> ola bilər —
/// sxema-adaptivdir. Boş vektorlar burada ATILMIR — filter use case tərəfindədir.
/// </summary>
public sealed class SupabaseFaceProfileReader : TenantScopedRepositoryBase, IFaceProfileReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFaceProfileReader> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;
    private volatile string? _embColumnType;   // "bytea" ya da "ARRAY"

    public SupabaseFaceProfileReader(IConfigManager config, ILogger<SupabaseFaceProfileReader> log)
    { _config = config; _log = log; }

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

    private async Task DiscoverAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true && _embColumnType is not null) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT data_type FROM information_schema.columns
              WHERE table_schema='kompasos' AND table_name='face_embeddings'
                AND column_name='embedding'", conn);
        var val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (val is null) { _tableExists = false; throw new NotSupportedException("kompasos.face_embeddings cədvəli və ya embedding sütunu mövcud deyil."); }
        _tableExists = true;
        _embColumnType = val.ToString();
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<FaceProfileSnapshot>> ListAllProfilesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        ListAllProfilesAsync(Wave3ScopeHelper.ToScope(tenantId), cancellationToken);

    public async Task<IReadOnlyList<FaceProfileSnapshot>> ListAllProfilesAsync(TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<FaceProfileSnapshot>();
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await DiscoverAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT employee_id, store_id, embedding
              FROM kompasos.face_embeddings
              WHERE is_active = TRUE
                AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (r.IsDBNull(2)) continue;
            float[] vector;
            if (_embColumnType == "ARRAY")
            {
                vector = r.GetFieldValue<float[]>(2);
            }
            else
            {
                // bytea: 4-byte little-endian float-lar (`FaceEncoder` yazma naxışı ilə eyni).
                var bytes = (byte[])r.GetValue(2);
                vector = new float[bytes.Length / 4];
                Buffer.BlockCopy(bytes, 0, vector, 0, vector.Length * 4);
            }
            list.Add(new FaceProfileSnapshot(
                EmployeeId: r.GetGuid(0),
                StoreId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1),
                Embedding: vector));
        }
        return list;
    }
}

// ─────────────────────────── CHECK-IN HISTORY (behavior + pair) ─────────────────────────── //

/// <summary>
/// <c>kompasos.attendance_records</c>-dan yerli dəqiqə hesabı. <b>Yerli zonanı DB-də
/// hesablayırıq</b>: `EXTRACT(EPOCH FROM check_in_at AT TIME ZONE tz)` — mağazanın
/// yerli saatına çevirir. Zona <c>kompasos.stores.time_zone</c>-dan (yoxdursa `UTC`).
/// Bu yolla adapter yalnız TypeScript-vari cəmi qaytarır və domen zonanı bilməli deyil.
/// </summary>
public sealed class SupabaseCheckInHistoryReader : TenantScopedRepositoryBase, ICheckInHistoryReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseCheckInHistoryReader> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabaseCheckInHistoryReader(IConfigManager config, ILogger<SupabaseCheckInHistoryReader> log)
    { _config = config; _log = log; }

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

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<CheckInObservation>> ListCheckInsAsync(
        Guid tenantId, DateOnly since, DateOnly until, CancellationToken ct = default) =>
        ListCheckInsAsync(Wave3ScopeHelper.ToScope(tenantId), since, until, ct);

    public async Task<IReadOnlyList<CheckInObservation>> ListCheckInsAsync(
        TenantScope tenantScope, DateOnly since, DateOnly until, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<CheckInObservation>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // Yalnız uğurla təsdiqlənmiş girişlər — VERIFIED. Yerli dəqiqə:
            // (EXTRACT(HOUR) * 60 + EXTRACT(MINUTE)) mağazanın zonasında.
            // JOIN-də hər iki cədvəldə tenant filter (attendance_records + stores).
            await using var cmd = new NpgsqlCommand(@"
                SELECT a.employee_id, a.store_id, a.check_in_at,
                       (EXTRACT(HOUR FROM (a.check_in_at AT TIME ZONE COALESCE(s.time_zone, 'UTC'))) * 60
                        + EXTRACT(MINUTE FROM (a.check_in_at AT TIME ZONE COALESCE(s.time_zone, 'UTC')))
                       )::float AS local_minutes
                FROM kompasos.attendance_records a
                LEFT JOIN kompasos.stores s ON s.id = a.store_id
                                            AND (@tenantId::uuid IS NULL OR s.tenant_id = @tenantId)
                WHERE a.status = 'VERIFIED'
                  AND a.check_in_at::date BETWEEN @start AND @end
                  AND (@tenantId::uuid IS NULL OR a.tenant_id = @tenantId)", session.Connection);
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = since;
            cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = until;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(new CheckInObservation(
                    EmployeeId: r.GetGuid(0),
                    StoreId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1),
                    CheckedInAtUtc: r.GetFieldValue<DateTimeOffset>(2),
                    LocalMinutesSinceMidnight: r.GetDouble(3)));
            }
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01" || ex.SqlState == "42703")
        {
            _log.LogWarning(ex, "attendance_records / stores sxeması gözlənilən deyil — check-in tarixçəsi boş.");
        }
        return list;
    }
}

/// <summary>Cüt korrelyasiyası üçün eyni cədvəlin fərqli oxu forması — gün + mağaza kilidli.</summary>
public sealed class SupabasePairCheckInHistoryReader : TenantScopedRepositoryBase, IPairCheckInHistoryReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePairCheckInHistoryReader> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabasePairCheckInHistoryReader(IConfigManager config, ILogger<SupabasePairCheckInHistoryReader> log)
    { _config = config; _log = log; }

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

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<EmployeeDailyCheckIn>> ListCheckInsAsync(
        Guid tenantId, DateOnly since, DateOnly until, CancellationToken ct = default) =>
        ListCheckInsAsync(Wave3ScopeHelper.ToScope(tenantId), since, until, ct);

    public async Task<IReadOnlyList<EmployeeDailyCheckIn>> ListCheckInsAsync(
        TenantScope tenantScope, DateOnly since, DateOnly until, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<EmployeeDailyCheckIn>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // GÜNDƏ SON GİRİŞ (PairCorrelationAnalyzer da eyni: `days[c.LocalDay] = ...`).
            // DISTINCT ON — gün + işçi başına yalnız ən son sətir. Hər iki JOIN cədvəlinə
            // tenant filter (attendance_records + stores) tətbiq olunur.
            await using var cmd = new NpgsqlCommand(@"
                SELECT DISTINCT ON (a.employee_id, a.check_in_at::date)
                       a.employee_id,
                       a.check_in_at::date AS local_day,
                       a.store_id,
                       (EXTRACT(HOUR FROM (a.check_in_at AT TIME ZONE COALESCE(s.time_zone, 'UTC'))) * 60
                        + EXTRACT(MINUTE FROM (a.check_in_at AT TIME ZONE COALESCE(s.time_zone, 'UTC')))
                       )::float AS local_minutes
                FROM kompasos.attendance_records a
                LEFT JOIN kompasos.stores s ON s.id = a.store_id
                                            AND (@tenantId::uuid IS NULL OR s.tenant_id = @tenantId)
                WHERE a.status = 'VERIFIED'
                  AND a.store_id IS NOT NULL
                  AND a.check_in_at::date BETWEEN @start AND @end
                  AND (@tenantId::uuid IS NULL OR a.tenant_id = @tenantId)
                ORDER BY a.employee_id, a.check_in_at::date, a.check_in_at DESC", session.Connection);
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = since;
            cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = until;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(new EmployeeDailyCheckIn(
                    EmployeeId: r.GetGuid(0),
                    LocalDay: r.GetFieldValue<DateOnly>(1),
                    StoreId: r.GetGuid(2),
                    LocalMinutesSinceMidnight: r.GetDouble(3)));
            }
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01" || ex.SqlState == "42703")
        {
            _log.LogWarning(ex, "attendance_records sxeması gözlənilən deyil — pair check-in boş.");
        }
        return list;
    }
}

// ─────────────────────────── BEHAVIOR BASELINE ─────────────────────────── //

public sealed class SupabaseBehaviorBaselineRepository : TenantScopedRepositoryBase, IBehaviorBaselineRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseBehaviorBaselineRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseBehaviorBaselineRepository(IConfigManager config, ILogger<SupabaseBehaviorBaselineRepository> log)
    { _config = config; _log = log; }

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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='behavior_baselines')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.behavior_baselines cədvəli mövcud deyil.");
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveAsync(BehaviorBaseline baseline, CancellationToken ct = default) =>
        SaveAsync(Wave3ScopeHelper.ToScope(baseline.TenantId), baseline, ct);

    public async Task SaveAsync(TenantScope tenantScope, BehaviorBaseline baseline, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, baseline.TenantId, "behavior_baseline.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — baz xətti yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        // Bir işçi = bir sətir (upsert). LastCalculatedAt biznes məzmununu daşıyır — üzərinə yazılır.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.behavior_baselines
                (tenant_id, employee_id, avg_checkin_minutes, stddev_minutes, sample_size, last_calculated_at)
            VALUES (@tenant, @emp, @avg, @stddev, @sample, @at)
            ON CONFLICT (tenant_id, employee_id) DO UPDATE SET
                avg_checkin_minutes = EXCLUDED.avg_checkin_minutes,
                stddev_minutes      = EXCLUDED.stddev_minutes,
                sample_size         = EXCLUDED.sample_size,
                last_calculated_at  = EXCLUDED.last_calculated_at", session.Connection);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = baseline.TenantId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = baseline.EmployeeId;
        cmd.Parameters.Add("@avg", NpgsqlDbType.Double).Value = baseline.AvgCheckinMinutes;
        cmd.Parameters.Add("@stddev", NpgsqlDbType.Double).Value = baseline.StddevMinutes;
        cmd.Parameters.Add("@sample", NpgsqlDbType.Integer).Value = baseline.SampleSize;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = baseline.LastCalculatedAt;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<BehaviorBaseline>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        ListForTenantAsync(Wave3ScopeHelper.ToScope(tenantId), ct);

    public async Task<IReadOnlyList<BehaviorBaseline>> ListForTenantAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<BehaviorBaseline>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT tenant_id, employee_id, avg_checkin_minutes, stddev_minutes, sample_size, last_calculated_at
              FROM kompasos.behavior_baselines
              WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new BehaviorBaseline(
                tenantId: r.GetGuid(0),
                employeeId: r.GetGuid(1),
                avgCheckinMinutes: r.GetDouble(2),
                stddevMinutes: r.GetDouble(3),
                sampleSize: r.GetInt32(4),
                lastCalculatedAt: r.GetFieldValue<DateTimeOffset>(5)));
        }
        return list;
    }
}

// ─────────────────────────── ATTRITION RISK ─────────────────────────── //

/// <summary>
/// <c>kompasos.attrition_risk_scores</c> — bir işçi = bir sətir (upsert). Amillər JSONB.
/// Bal sıxılmış (0-100) DECIMAL kimi saxlanır.
/// </summary>
public sealed class SupabaseAttritionRiskScoreRepository : TenantScopedRepositoryBase, IAttritionRiskScoreRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAttritionRiskScoreRepository> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseAttritionRiskScoreRepository(IConfigManager config, ILogger<SupabaseAttritionRiskScoreRepository> log)
    { _config = config; _log = log; }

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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='attrition_risk_scores')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.attrition_risk_scores cədvəli mövcud deyil.");
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<AttritionRiskScore?> GetLatestForEmployeeAsync(Guid tenantId, Guid employeeId, CancellationToken ct = default) =>
        GetLatestForEmployeeAsync(Wave3ScopeHelper.ToScope(tenantId), employeeId, ct);

    public async Task<AttritionRiskScore?> GetLatestForEmployeeAsync(TenantScope tenantScope, Guid employeeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT tenant_id, employee_id, score, score_date, calculated_at, factors
              FROM kompasos.attrition_risk_scores
              WHERE employee_id = @emp AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)",
            session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? Read(r) : null;
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task SaveAsync(AttritionRiskScore score, CancellationToken ct = default) =>
        SaveAsync(Wave3ScopeHelper.ToScope(score.TenantId), score, ct);

    public async Task SaveAsync(TenantScope tenantScope, AttritionRiskScore score, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, score.TenantId, "attrition_risk_score.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — risk balı yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        var factorsJson = JsonSerializer.Serialize(score.Factors);
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.attrition_risk_scores
                (tenant_id, employee_id, score, score_date, calculated_at, factors)
            VALUES (@tenant, @emp, @score, @date, @at, @factors::jsonb)
            ON CONFLICT (tenant_id, employee_id) DO UPDATE SET
                score          = EXCLUDED.score,
                score_date     = EXCLUDED.score_date,
                calculated_at  = EXCLUDED.calculated_at,
                factors        = EXCLUDED.factors", session.Connection);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = score.TenantId;
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = score.EmployeeId;
        cmd.Parameters.Add("@score", NpgsqlDbType.Double).Value = score.Score;
        cmd.Parameters.Add("@date", NpgsqlDbType.Date).Value = score.ScoreDate;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = score.CalculatedAt;
        cmd.Parameters.Add("@factors", NpgsqlDbType.Jsonb).Value = factorsJson;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<AttritionRiskScore>> ListLatestForTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        ListLatestForTenantAsync(Wave3ScopeHelper.ToScope(tenantId), ct);

    public async Task<IReadOnlyList<AttritionRiskScore>> ListLatestForTenantAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<AttritionRiskScore>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT tenant_id, employee_id, score, score_date, calculated_at, factors
              FROM kompasos.attrition_risk_scores
              WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
              ORDER BY score DESC", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    private static AttritionRiskScore Read(NpgsqlDataReader r)
    {
        var json = r.IsDBNull(5) ? "[]" : r.GetValue(5).ToString() ?? "[]";
        var factors = JsonSerializer.Deserialize<List<AttritionFactor>>(json)
                      ?? new List<AttritionFactor>();
        return new AttritionRiskScore(
            tenantId: r.GetGuid(0),
            employeeId: r.GetGuid(1),
            score: r.GetDouble(2),
            scoreDate: r.GetFieldValue<DateOnly>(3),
            calculatedAt: r.GetFieldValue<DateTimeOffset>(4),
            factors: factors);
    }
}

/// <summary>
/// SPEC Faza 9 #21 aqreqatı — <c>attendance_records</c> + <c>fines</c> + <c>employees</c>
/// join-i ilə HƏR işçi üçün son N ay aralığında xam siqnallar. `WindowMonths` iki yarıma
/// bölünür: son N/2 və əvvəlki N/2 (Python <c>attrition_rules.py</c> ilə eyni).
/// </summary>
public sealed class SupabaseAttritionSignalProvider : TenantScopedRepositoryBase, IAttritionSignalProvider
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAttritionSignalProvider> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SupabaseAttritionSignalProvider(IConfigManager config, ILogger<SupabaseAttritionSignalProvider> log)
    { _config = config; _log = log; }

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

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<EmployeeAttritionSignals>> ListSignalsAsync(
        Guid tenantId, int windowMonths, DateOnly asOf, CancellationToken ct = default) =>
        ListSignalsAsync(Wave3ScopeHelper.ToScope(tenantId), windowMonths, asOf, ct);

    public async Task<IReadOnlyList<EmployeeAttritionSignals>> ListSignalsAsync(
        TenantScope tenantScope, int windowMonths, DateOnly asOf, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<EmployeeAttritionSignals>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;

        var halfMonths = Math.Max(1, windowMonths / 2);
        var windowStart = asOf.AddMonths(-windowMonths);
        var midpoint = asOf.AddMonths(-halfMonths);
        var monthStart = new DateOnly(asOf.Year, asOf.Month, 1);

        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // Tək sorğu, üç ölçmə: cari yarı cərimə, əvvəlki yarı cərimə, icazəsiz qayıb.
            // İcazə dəqiqələri ayrı sorğu ilə (leave_requests cədvəli fərqli sxemli ola bilər).
            // BEŞ cədvəlin HƏR birinə tenant filter (employees + fines + attendance_records
            // + leave_requests + fines-subquery); Root scope halında NULL-OR-match hamısını buraxır.
            await using var cmd = new NpgsqlCommand(@"
                SELECT
                    e.id AS employee_id,
                    e.store_id,
                    e.hire_date,
                    COUNT(f.*) FILTER (WHERE f.fine_date >= @midpoint AND f.fine_date <= @asof)::int AS recent_half,
                    COUNT(f.*) FILTER (WHERE f.fine_date >= @winStart AND f.fine_date < @midpoint)::int AS prior_half,
                    COALESCE((SELECT COUNT(*) FROM kompasos.attendance_records ar
                              WHERE ar.employee_id = e.id
                                AND (@tenantId::uuid IS NULL OR ar.tenant_id = @tenantId)
                                AND ar.status = 'UNAUTHORIZED_ABSENCE'
                                AND ar.check_in_at::date BETWEEN @winStart AND @asof), 0)::int AS unauthorized,
                    COALESCE((SELECT COALESCE(SUM(EXTRACT(EPOCH FROM (lr.end_at - lr.start_at))/60), 0)::int
                              FROM kompasos.leave_requests lr
                              WHERE lr.employee_id = e.id
                                AND (@tenantId::uuid IS NULL OR lr.tenant_id = @tenantId)
                                AND lr.status = 'APPROVED'
                                AND lr.start_at::date >= @monthStart), 0)::int AS leave_minutes
                FROM kompasos.employees e
                LEFT JOIN kompasos.fines f ON f.employee_id = e.id
                                          AND (@tenantId::uuid IS NULL OR f.tenant_id = @tenantId)
                                          AND f.status IN ('PUBLISHED', 'REDUCED')
                WHERE (@tenantId::uuid IS NULL OR e.tenant_id = @tenantId)
                GROUP BY e.id, e.store_id, e.hire_date", session.Connection);
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            cmd.Parameters.Add("@asof", NpgsqlDbType.Date).Value = asOf;
            cmd.Parameters.Add("@winStart", NpgsqlDbType.Date).Value = windowStart;
            cmd.Parameters.Add("@midpoint", NpgsqlDbType.Date).Value = midpoint;
            cmd.Parameters.Add("@monthStart", NpgsqlDbType.Date).Value = monthStart;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(new EmployeeAttritionSignals(
                    EmployeeId: r.GetGuid(0),
                    StoreId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1),
                    HireDate: r.IsDBNull(2) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(2),
                    FineCountRecentHalf: r.GetInt32(3),
                    FineCountPriorHalf: r.GetInt32(4),
                    UnauthorizedAbsences: r.GetInt32(5),
                    LeaveMinutesUsed: r.GetInt32(6)));
            }
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01" || ex.SqlState == "42703")
        {
            // Fines / leave_requests / attendance sxeması gözlənilən deyil — attrition sükutla
            // boş qayıdır; use case aqreqat audit sətrini yenə yazır («0 işçi yeniləndi»).
            _log.LogWarning(ex, "Attrition siqnal join-i başa çatmadı — boş nəticə.");
        }
        return list;
    }
}

// ─────────────────────────── LABOR SHIFTS ─────────────────────────── //

/// <summary>
/// <c>kompasos.shifts</c>-dan pəncərədəki mövcud təyinatlar. `Schedule` iki NULLABLE
/// sütun (start_time, end_time) ilə saxlanır — hər ikisi dolu deyilsə `null` qaytarılır
/// (off day və ya sadəcə plansız). Sxema-adaptivdir: `is_off_day` və zaman sütunlarının
/// varlığı ilkin sorğuda yoxlanılır.
/// </summary>
public sealed class SupabaseLaborShiftReader : TenantScopedRepositoryBase, ILaborShiftReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseLaborShiftReader> _log;
    private NpgsqlDataSource? _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _tableExists;

    public SupabaseLaborShiftReader(IConfigManager config, ILogger<SupabaseLaborShiftReader> log)
    { _config = config; _log = log; }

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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='shifts')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.shifts cədvəli mövcud deyil.");
    }

    [Obsolete("Wave 10: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<StoredShift>> ListRangeAsync(Guid tenantId, Guid employeeId,
        DateOnly start, DateOnly end, CancellationToken ct = default) =>
        ListRangeAsync(Wave3ScopeHelper.ToScope(tenantId), employeeId, start, end, ct);

    public async Task<IReadOnlyList<StoredShift>> ListRangeAsync(TenantScope tenantScope, Guid employeeId,
        DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<StoredShift>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);
        try
        {
            await using var cmd = new NpgsqlCommand(@"
                SELECT employee_id, shift_date, COALESCE(is_off_day, FALSE),
                       start_time, end_time
                FROM kompasos.shifts
                WHERE employee_id = @emp
                  AND shift_date BETWEEN @start AND @end
                  AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                ORDER BY shift_date", session.Connection);
            cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
            cmd.Parameters.Add("@start", NpgsqlDbType.Date).Value = start;
            cmd.Parameters.Add("@end", NpgsqlDbType.Date).Value = end;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                ShiftSchedule? schedule = null;
                if (!r.IsDBNull(3) && !r.IsDBNull(4))
                {
                    schedule = new ShiftSchedule(
                        Start: r.GetFieldValue<TimeOnly>(3),
                        End: r.GetFieldValue<TimeOnly>(4));
                }
                list.Add(new StoredShift(
                    EmployeeId: r.GetGuid(0),
                    ShiftDate: r.GetFieldValue<DateOnly>(1),
                    IsOffDay: r.GetBoolean(2),
                    Schedule: schedule));
            }
        }
        catch (PostgresException ex) when (ex.SqlState == "42703")
        {
            _log.LogWarning(ex, "shifts sxeması gözlənilən sütunları yoxdur — boş qayıdır.");
        }
        return list;
    }
}

// ─────────────────────────── SYSTEM-LIMITS BACKED CONFIG PROVIDERS ─────────────────────────── //
//
// Aşağıdakı siniflər ISystemLimits (SupabaseSystemLimits) üzərində qurulub — Root parametrləri
// mərkəzi keş və defolt zənciri ilə oxunur (CLAUDE.md §5: limit/taymaut Root+DB tərəfindən).
// Kod tərəfindəki sabitlər YALNIZ fallback rolundadır.

/// <summary>Root <c>SCHEDULER_*</c> parametrləri.</summary>
public sealed class SystemLimitsJobRunnerLimits : IJobRunnerLimits
{
    private readonly ISystemLimits _limits;
    public SystemLimitsJobRunnerLimits(ISystemLimits limits) { _limits = limits; }
    public async Task<JobRunnerSettings> LoadAsync(Guid tenantId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        var nightly = await _limits.GetIntAsync(scope, SystemLimitKey.SchedulerNightlyHour, ct).ConfigureAwait(false);
        var lease = await _limits.GetIntAsync(scope, SystemLimitKey.SchedulerLeaseMinutes, ct).ConfigureAwait(false);
        var maxAttempts = await _limits.GetIntAsync(scope, SystemLimitKey.SchedulerMaxAttempts, ct).ConfigureAwait(false);
        var poll = await _limits.GetIntAsync(scope, SystemLimitKey.SchedulerPollIntervalMinutes, ct).ConfigureAwait(false);
        return new JobRunnerSettings(
            NightlyHour: nightly > 0 ? nightly : 3,
            LeaseMinutes: lease > 0 ? lease : 15,
            MaxAttempts: maxAttempts > 0 ? maxAttempts : 3,
            PollIntervalMinutes: poll > 0 ? poll : 5);
    }
}

/// <summary>Root <c>REPORT_RANGE_MAX_DAYS</c>.</summary>
public sealed class SystemLimitsReportingLimits : IReportingLimits
{
    private readonly ISystemLimits _limits;
    public SystemLimitsReportingLimits(ISystemLimits limits) { _limits = limits; }
    public async Task<int> GetMaxRangeDaysAsync(Guid tenantId, CancellationToken ct = default)
    {
        var v = await _limits.GetIntAsync(Wave3ScopeHelper.ToScope(tenantId), SystemLimitKey.ReportRangeMaxDays, ct).ConfigureAwait(false);
        return v > 0 ? v : 366;
    }
}

/// <summary>Root <c>BEHAVIOR_BASELINE_WINDOW_DAYS</c>.</summary>
public sealed class SystemLimitsBehaviorBaselineLimits : IBehaviorBaselineLimits
{
    private readonly ISystemLimits _limits;
    public SystemLimitsBehaviorBaselineLimits(ISystemLimits limits) { _limits = limits; }
    public async Task<int> GetWindowDaysAsync(Guid tenantId, CancellationToken ct = default)
    {
        var v = await _limits.GetIntAsync(Wave3ScopeHelper.ToScope(tenantId), SystemLimitKey.BehaviorBaselineWindowDays, ct).ConfigureAwait(false);
        return v > 0 ? v : 30;
    }
}

/// <summary>Root <c>BEHAVIOR_PAIR_*</c> — pəncərə <see cref="SystemLimitKey.BehaviorBaselineWindowDays"/>
/// ilə eyni açardan gəlir (UseCase başlığı: «pəncərə davranış baz xətti ilə eyni açar»).</summary>
public sealed class SystemLimitsPairCorrelationLimits : IPairCorrelationLimits
{
    private readonly ISystemLimits _limits;
    public SystemLimitsPairCorrelationLimits(ISystemLimits limits) { _limits = limits; }
    public async Task<PairCorrelationSettings> LoadAsync(Guid tenantId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        var threshold = await _limits.GetIntAsync(scope, SystemLimitKey.BehaviorPairCorrelationThreshold, ct).ConfigureAwait(false);
        var minShared = await _limits.GetIntAsync(scope, SystemLimitKey.BehaviorPairMinSharedDays, ct).ConfigureAwait(false);
        var syncMin = await _limits.GetIntAsync(scope, SystemLimitKey.BehaviorPairSyncMinutes, ct).ConfigureAwait(false);
        var window = await _limits.GetIntAsync(scope, SystemLimitKey.BehaviorBaselineWindowDays, ct).ConfigureAwait(false);
        return new PairCorrelationSettings(
            CorrelationThresholdPercent: threshold > 0 ? threshold : 70,
            MinSharedDays: minShared > 0 ? minShared : 10,
            SyncMinutes: syncMin > 0 ? syncMin : 5,
            WindowDays: window > 0 ? window : 30);
    }
}

/// <summary>Root <c>LABOR_*</c> parametrləri.</summary>
public sealed class SystemLimitsLaborLimitsProvider : ILaborLimitsProvider
{
    private readonly ISystemLimits _limits;
    public SystemLimitsLaborLimitsProvider(ISystemLimits limits) { _limits = limits; }
    public async Task<LaborLimits> LoadAsync(Guid tenantId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        var minRest = await _limits.GetIntAsync(scope, SystemLimitKey.LaborMinRestHours, ct).ConfigureAwait(false);
        var breakMin = await _limits.GetIntAsync(scope, SystemLimitKey.LaborMandatoryBreakMinutes, ct).ConfigureAwait(false);
        var breakAfter = await _limits.GetIntAsync(scope, SystemLimitKey.LaborBreakRequiredAfterHours, ct).ConfigureAwait(false);
        var maxDays = await _limits.GetIntAsync(scope, SystemLimitKey.LaborMaxConsecutiveWorkDays, ct).ConfigureAwait(false);
        return LaborLimits.Sanitize(minRest, breakMin, breakAfter, maxDays);
    }
}

/// <summary>Root <c>ATTRITION_*</c> yeddi çəkisi + <c>MONTHLY_LEAVE_MINUTES_LIMIT</c>.</summary>
public sealed class SystemLimitsAttritionRiskLimits : IAttritionRiskLimits
{
    private readonly ISystemLimits _limits;
    public SystemLimitsAttritionRiskLimits(ISystemLimits limits) { _limits = limits; }

    public async Task<AttritionWeights> GetWeightsAsync(Guid tenantId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        var fineTrend = await _limits.GetIntAsync(scope, SystemLimitKey.AttritionFineTrendWeight, ct).ConfigureAwait(false);
        var attend = await _limits.GetIntAsync(scope, SystemLimitKey.AttritionAttendanceViolationWeight, ct).ConfigureAwait(false);
        var newHirePts = await _limits.GetIntAsync(scope, SystemLimitKey.AttritionNewHireRiskPoints, ct).ConfigureAwait(false);
        var newHireMonths = await _limits.GetIntAsync(scope, SystemLimitKey.AttritionNewHireThresholdMonths, ct).ConfigureAwait(false);
        var leaveUsage = await _limits.GetIntAsync(scope, SystemLimitKey.AttritionLeaveUsageWeight, ct).ConfigureAwait(false);
        var window = await _limits.GetIntAsync(scope, SystemLimitKey.AttritionWindowMonths, ct).ConfigureAwait(false);
        var highRisk = await _limits.GetIntAsync(scope, SystemLimitKey.AttritionHighRiskThreshold, ct).ConfigureAwait(false);
        return new AttritionWeights(
            FineTrendWeight: fineTrend,
            AttendanceViolationWeight: attend,
            NewHireRiskPoints: newHirePts,
            NewHireThresholdMonths: newHireMonths > 0 ? newHireMonths : 6,
            LeaveUsageWeight: leaveUsage,
            WindowMonths: window > 0 ? window : 6,
            HighRiskThreshold: highRisk > 0 ? highRisk : 60);
    }

    public async Task<int> GetMonthlyLeaveMinutesLimitAsync(Guid tenantId, CancellationToken ct = default)
    {
        var v = await _limits.GetIntAsync(Wave3ScopeHelper.ToScope(tenantId), SystemLimitKey.MonthlyLeaveMinutesLimit, ct).ConfigureAwait(false);
        return v > 0 ? v : 480;
    }
}

/// <summary>Root <c>DASHBOARD_GRID_COLUMNS</c>.</summary>
public sealed class SystemLimitsDashboardLayoutLimits : IDashboardLayoutLimits
{
    private readonly ISystemLimits _limits;
    public SystemLimitsDashboardLayoutLimits(ISystemLimits limits) { _limits = limits; }
    public async Task<int> GetGridColumnsAsync(Guid tenantId, CancellationToken ct = default)
    {
        var v = await _limits.GetIntAsync(Wave3ScopeHelper.ToScope(tenantId), SystemLimitKey.DashboardGridColumns, ct).ConfigureAwait(false);
        return v > 0 ? v : KompasOS.Core.Domain.Dashboards.DashboardLayoutCatalog.MaxGridColumns;
    }
}
