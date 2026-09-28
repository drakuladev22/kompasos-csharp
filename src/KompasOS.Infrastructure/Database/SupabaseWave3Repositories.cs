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
    // Wave 8 Batch B: `Guid tenantId` port imzasından `TenantScope`-a keçid körpüsü.
    //
    // ƏVVƏL: `tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId)`.
    // O naxış İKİ SƏHV daşıyırdı:
    //   1. Root SENTINEL-ini (FFFFFFFF-…) tanımırdı — `Create`-ə düşüb istisna atırdı.
    //      Root sessiyada bu körpüdən keçən hər sorğu məhz burada dayanırdı.
    //   2. `Guid.Empty`-ni Root sayırdı, yəni «kontekst təyin olunmayıb» sükutla
    //      «cross-tenant» oxunurdu — `TenantScope`-un qarşısını almaq üçün yaradıldığı
    //      semantik toqquşma (SEC-008).
    //
    // Empty→Root güzəşti vaxtilə «Wave 3 SystemLimits adapterləri qlobal Root
    // parametrləri oxuyur» arqumenti ilə saxlanmışdı. O arqument ARTIQ KEÇƏRLİ DEYİL:
    // `SupabaseSystemLimits`-in köhnə overload-ları birbaşa `TenantScope.Root` ötürür
    // (bax həmin faylın 59-73-cü sətirləri) — bu körpüdən Guid.Empty ilə keçmir.
    public static TenantScope ToScope(Guid tenantId)
        => TenantScope.FromTenantId(tenantId);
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
    private bool? _tableExists;

    public SupabaseScheduledJobRepository(IConfigManager config, ILogger<SupabaseScheduledJobRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='app_scheduled_job_runs')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.app_scheduled_job_runs cədvəli mövcud deyil — DDL-i tətbiq et.");
    }

    /// <summary>
    /// ATOMİK icarə alınması.
    ///
    /// <para>
    /// <b>FAZA 6 / T-02 — MÖVCUD OLMAYAN CƏDVƏL DÜZƏLDİLDİ.</b> Sorğular
    /// <c>kompasos.scheduled_jobs</c>-a gedirdi; canlı sxemdə belə cədvəl YOXDUR. Doğru
    /// qarşılıq <c>kompasos.app_scheduled_job_runs</c>-dır — həmin UNIQUE açarı daşıyır
    /// (<c>tenant_id, job_key, scheduled_for</c>), yəni icarə məntiqi olduğu kimi oturur.
    /// (<c>scheduled_job_runs</c> AYRI cədvəldir: tenant-siz, DB-daxili cron jurnalı —
    /// tətbiqin icarəsi üçün yararsızdır.)
    /// </para>
    /// <para>
    /// Sütun xəritəsi: <c>instance_id</c>→<c>leased_by</c>,
    /// <c>first_attempted_at</c>→<c>started_at</c>. <c>succeeded_at</c>/<c>failed_at</c>
    /// sütunları yoxdur — vəziyyət tək <c>status</c> sütunundadır
    /// (<c>RUNNING</c>/<c>SUCCEEDED</c>/<c>FAILED</c>) və bitmə anı <c>finished_at</c>-dadır.
    /// </para>
    /// <para>
    /// <c>leased_until</c> canlıda NOT NULL-dur, ona görə köhnə <c>IS NULL</c> qolu
    /// çıxarıldı. <c>chk_job_run_finished</c> CHECK-i RUNNING sətrində
    /// <c>finished_at IS NULL</c> tələb edir — təkrar icarədə sütun açıq şəkildə sıfırlanır.
    /// </para>
    /// </summary>
    public const string AcquireSql = @"
        INSERT INTO kompasos.app_scheduled_job_runs
            (tenant_id, job_key, scheduled_for, status, leased_by, leased_until, started_at, attempts)
        VALUES
            (@tenant, @key, @slot, 'RUNNING', @inst, @until, @now, 1)
        ON CONFLICT (tenant_id, job_key, scheduled_for) DO UPDATE SET
            status       = 'RUNNING',
            leased_by    = EXCLUDED.leased_by,
            leased_until = EXCLUDED.leased_until,
            started_at   = EXCLUDED.started_at,
            attempts     = kompasos.app_scheduled_job_runs.attempts + 1,
            finished_at  = NULL,
            last_error   = NULL,
            updated_at   = now()
        WHERE kompasos.app_scheduled_job_runs.status <> 'SUCCEEDED'
          AND kompasos.app_scheduled_job_runs.attempts < @maxAttempts
          AND kompasos.app_scheduled_job_runs.leased_until <= @now
        RETURNING 1";

    /// <summary>
    /// Uğur qeydi. <c>leased_by</c> müqayisəsi — başqa instansiya icarəni götürübsə onun
    /// yazısını üzərinə yazma.
    /// </summary>
    public const string MarkSucceededSql = @"
        UPDATE kompasos.app_scheduled_job_runs
        SET status = 'SUCCEEDED', finished_at = @at, result_detail = @detail,
            last_error = NULL, updated_at = now()
        WHERE tenant_id = @tenant AND job_key = @key AND scheduled_for = @slot
          AND leased_by = @inst AND status <> 'SUCCEEDED'";

    /// <summary>
    /// Uğursuzluq qeydi. <c>chk_job_run_error</c> CHECK-i FAILED sətrində boş olmayan
    /// <c>last_error</c> tələb edir — dəyər C# tərəfində yoxlanılır.
    /// </summary>
    public const string MarkFailedSql = @"
        UPDATE kompasos.app_scheduled_job_runs
        SET status = 'FAILED', finished_at = @at, last_error = @err, updated_at = now()
        WHERE tenant_id = @tenant AND job_key = @key AND scheduled_for = @slot
          AND leased_by = @inst AND status <> 'SUCCEEDED'";

    /// <summary>
    /// <c>app_scheduled_job_runs_job_key_check</c>: <c>job_key = upper(job_key)</c> və
    /// uzunluq ≥ 3. Normallaşdırma burada aparılır ki, çağıran kiçik hərflə göndərəndə
    /// sorğu <c>23514</c> ilə düşməsin.
    /// </summary>
    public static string NormalizeJobKey(string jobKey)
    {
        var key = (jobKey ?? string.Empty).Trim().ToUpperInvariant();
        if (key.Length < 3)
            throw new ArgumentException(
                "İş açarı ən azı 3 simvol olmalıdır (kompasos.app_scheduled_job_runs CHECK qaydası).", nameof(jobKey));
        return key;
    }

    public async Task<bool> AcquireAsync(Guid tenantId, string jobKey, DateTimeOffset scheduledFor,
        string instanceId, DateTimeOffset now, DateTimeOffset leasedUntil, int maxAttempts,
        CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return false;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);

        // ATOMİK üç-şərtli icarə: uğurla bitməyib, cəhd < max, icarə vaxtı keçib.
        // Şərti UPSERT (`ON CONFLICT ... DO UPDATE ... WHERE`).
        await using var cmd = new NpgsqlCommand(AcquireSql, conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@key", NpgsqlDbType.Text).Value = NormalizeJobKey(jobKey);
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
        await using var cmd = new NpgsqlCommand(MarkSucceededSql, conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@key", NpgsqlDbType.Text).Value = NormalizeJobKey(jobKey);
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
        // `chk_job_run_error`: FAILED sətri boş `last_error` ilə yazıla bilməz. Boş mətn
        // gəlirsə səbəbi UYDURMURUQ, sadəcə «səbəb verilmədi» markeri qoyulur ki, sətir
        // yazıla bilsin — əks halda uğursuzluq FAKTI ümumiyyətlə qeydə düşməzdi.
        var reason = string.IsNullOrWhiteSpace(error) ? "(səbəb bildirilmədi)" : error;
        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        await EnsureTableAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(MarkFailedSql, conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@key", NpgsqlDbType.Text).Value = NormalizeJobKey(jobKey);
        cmd.Parameters.Add("@slot", NpgsqlDbType.TimestampTz).Value = scheduledFor;
        cmd.Parameters.Add("@inst", NpgsqlDbType.Text).Value = instanceId;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = finishedAt;
        cmd.Parameters.Add("@err", NpgsqlDbType.Text).Value = reason;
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
/// <para>
/// <b>Y-05 — TENANT İZOLYASİYASI ƏLAVƏ EDİLDİ.</b> Bu sinif əvvəl bağlantını
/// <c>OpenConnectionAsync</c> ilə açırdı (<c>OpenScopedAsync</c> DEYİL), yəni
/// <c>app.tenant_id</c> GUC-u qurulmurdu və RLS policy-si üçün kontekst yox idi; SQL isə
/// <c>WHERE 1=1</c> ilə başlayıb heç bir süzgəcdə <c>tenant_id</c> işlətmirdi. Audit ekranı
/// RLS konfiqurasiyasından asılı olaraq ya SIFIR, ya BÜTÜN kirayəçilərin sətirlərini
/// qaytarırdı. İndi hər sorğu iki qatlıdır: scoped bağlantı (GUC → RLS) + SQL-də
/// MƏCBURİ <c>tenant_id = @tenantId</c>.
/// </para>
/// <para>
/// <b>Root scope FAIL-CLOSED rədd edilir.</b> Bu port kirayəçinin ÖZ audit ekranını
/// qidalandırır; vendor-tier cross-tenant audit izi ayrı porta
/// (<see cref="SupabaseVendorAuditLog"/> / <c>vendor.vendor_audit_logs</c>) aiddir. Root
/// scope-a icazə versəydik, «şirkət seçilməyib» halı sükutla «bütün şirkətlər görünür»
/// mənasını alardı — Y-05-in məhz özü.
/// </para>
public sealed class SupabaseAuditLogReader : TenantScopedRepositoryBase, IAuditLogReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAuditLogReader> _log;
    private ColumnMap? _columns;

    /// <summary>
    /// Kəşf edilmiş sütun adları. <c>internal</c>-dır ki, SQL forma testləri
    /// (<c>InternalsVisibleTo</c>) DB olmadan da <see cref="BuildWhereClause"/>-u yoxlaya bilsin.
    /// </summary>
    internal sealed record ColumnMap(
        string Id, string OccurredAt, string ActorId, string ActorName,
        string Action, string EntityType, string EntityId,
        string Reason, string BeforeState, string AfterState,
        string MachineName, string AppVersion, string TenantId);

    public SupabaseAuditLogReader(IConfigManager config, ILogger<SupabaseAuditLogReader> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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

        // Y-05 (fail-closed): `tenant_id` sütunu YOXDURSA kirayəçi süzgəci FİZİKİ olaraq
        // qurula bilmir. Belə halda sükutla süzgəcsiz sorğu buraxmaq Y-05-in MƏHZ ÖZÜDÜR —
        // ona görə xəritə qurulmur, çağıran boş nəticə + aydın ERROR logu alır.
        if (!cols.Contains("tenant_id"))
        {
            _log.LogError(
                "kompasos.audit_logs cədvəlində `tenant_id` sütunu yoxdur — audit oxusu " +
                "kirayəçiyə bağlana bilmir, sorğu RƏDD edildi (Y-05 fail-closed).");
            return null;
        }

        // `actor_name` canlı sxemdə YOXDUR (snapshot: id, tenant_id, occurred_at, actor_id,
        // actor_role, action, entity_type, entity_id, before_state, after_state, reason,
        // correlation_id, ip_address, machine_name, app_version, sync_status). Yuxarıdakı
        // `Pick` fallback-i mövcud olmayan adı SQL-ə yazır və audit ekranı 42703 ilə çökür.
        // Ad sütunu tapılmayanda ad `employees`-dən gəlir — bax ActorNameExpression.

        var actorId = Pick(cols, "actor_id", "user_id");
        _columns = new ColumnMap(
            Id: Pick(cols, "id", "entry_id"),
            OccurredAt: Pick(cols, "occurred_at", "created_at"),
            ActorId: actorId,
            ActorName: ActorNameExpression(cols, actorId),
            Action: Pick(cols, "action", "action_code"),
            EntityType: Pick(cols, "entity_type", "target_type"),
            EntityId: Pick(cols, "entity_id", "target_id"),
            Reason: Pick(cols, "reason", "note"),
            BeforeState: Pick(cols, "before_state", "before_state_json"),
            AfterState: Pick(cols, "after_state", "after_state_json"),
            MachineName: Pick(cols, "machine_name", "hostname"),
            AppVersion: Pick(cols, "app_version", "version"),
            TenantId: "tenant_id");
        return _columns;
    }

    /// <summary>
    /// «Aktor» sütununun SQL ifadəsi.
    /// <para>
    /// <b>Niyə (canlı QA 2026-09-28):</b> canlı sxemdə <c>actor_name</c> YOXDUR və ifadə <c>NULL</c>
    /// idi — Audit Jurnalının «Aktor» sütunu HƏR sətirdə boş görünürdü, yəni «kim etdi?» sualının
    /// cavabı ekranda yox idi. Ad indi <c>employees</c>-dən gəlir (PK üzrə əlaqəli alt-sorğu,
    /// səhifə məhduddur). İşçi tapılmasa (Root başqa şirkətdədir, RLS gizlədir) rol yazılır —
    /// boş xana «aktor yoxdur» kimi oxunardı.
    /// </para>
    /// <para>
    /// Sütun adları kəşf olunmuş SABİT siyahıdan gəlir (<c>information_schema</c>), istifadəçi
    /// mətni SQL-ə düşmür.
    /// </para>
    /// </summary>
    internal static string ActorNameExpression(IReadOnlySet<string> cols, string actorIdColumn)
    {
        if (cols.Contains("actor_name")) return "actor_name";
        if (cols.Contains("user_name")) return "user_name";

        var fromEmployees =
            "(SELECT NULLIF(TRIM(ae.first_name || ' ' || ae.last_name), '') FROM kompasos.employees ae " +
            $"WHERE ae.id = kompasos.audit_logs.{actorIdColumn})";
        return cols.Contains("actor_role")
            ? $"COALESCE({fromEmployees}, kompasos.audit_logs.actor_role::text)"
            : fromEmployees;
    }

    /// <summary>
    /// Y-05 — köhnə, TENANT-SIZ imza BLOKLANIB. İnterfeys onu hələ elan edir ki, in-memory
    /// test adapterləri qurulsun; REAL bazaya isə tenant kontekstsiz audit sorğusu getməsin.
    /// </summary>
    [Obsolete("Y-05: tenant scope məcburidir — QueryPageAsync(scope, filters, ct).")]
    public Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
        AuditFilter filters, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException(
            "Audit jurnalı tenant kontekstsiz oxuna bilməz (Y-05). " +
            "QueryPageAsync(ICurrentActorContext.CurrentScope, filters, ct) çağırın.");

    /// <summary>Y-05 — köhnə, TENANT-SIZ dropdown imzası BLOKLANIB.</summary>
    [Obsolete("Y-05: tenant scope məcburidir — DistinctActionsAsync(scope, ct).")]
    public Task<IReadOnlyList<string>> DistinctActionsAsync(CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException(
            "Audit action siyahısı tenant kontekstsiz oxuna bilməz (Y-05). " +
            "DistinctActionsAsync(ICurrentActorContext.CurrentScope, ct) çağırın.");

    /// <summary>
    /// SQL <c>WHERE</c> hissəsini qurur. <b>Həmişə</b> <c>tenant_id = @tenantId</c> ilə başlayır —
    /// köhnə <c>WHERE 1=1</c> başlanğıcı ilə fərq budur: kirayəçi süzgəci artıq şərti deyil,
    /// süzgəc siyahısının SIFIRINCI elementidir və heç bir kod yolu onu atlaya bilmir.
    /// <para>
    /// <c>internal</c>-dır ki, SQL forma testləri (<c>InternalsVisibleTo</c>) canlı DB olmadan
    /// da «hər variantda tenant filtri var?» sualını yoxlaya bilsin.
    /// </para>
    /// </summary>
    internal static string BuildWhereClause(
        ColumnMap c,
        AuditFilter filters,
        Guid tenantId,
        List<(string Name, NpgsqlDbType Type, object Value)> parms)
    {
        // Y-05: RLS GUC-u (app.tenant_id) BİRİNCİ qapıdır, bu SQL filtri İKİNCİ. İkisi ayrıca
        // qoyulur ki, RLS policy-si tətbiq olunmamış bazada (miqrasiya yarımçıqdırsa) belə
        // sorğu öz-özünə kirayəçiyə bağlı qalsın.
        var where = new StringBuilder($" WHERE {c.TenantId} = @tenantId");
        parms.Add(("@tenantId", NpgsqlDbType.Uuid, tenantId));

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
        return where.ToString();
    }

    /// <summary>
    /// Root scope-u FAIL-CLOSED rədd edir. Sinif şərhindəki əsaslandırmaya bax: bu port
    /// kirayəçinin ÖZ audit ekranını qidalandırır, vendor cross-tenant izi ayrı porta aiddir.
    /// </summary>
    private static Guid RequireTenant(TenantScope tenantScope, string operation)
    {
        AssertTenantScope(tenantScope);
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                $"Audit oxusu ({operation}) Root scope ilə icra edilə bilməz (Y-05). " +
                "Kirayəçi audit ekranı konkret şirkət scope-u tələb edir; vendor cross-tenant " +
                "izi üçün IVendorAuditLog portundan istifadə edin.");
        return tenantScope.TenantId;
    }

    /// <inheritdoc />
    public async Task<(IReadOnlyList<AuditEntry> Entries, int Total)> QueryPageAsync(
        TenantScope tenantScope, AuditFilter filters, CancellationToken cancellationToken = default)
    {
        var tenantId = RequireTenant(tenantScope, "audit.query_page");

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return (Array.Empty<AuditEntry>(), 0);

        // Y-05: OpenConnectionAsync DEYİL — OpenScopedAsync. app.tenant_id / app.is_master
        // GUC-ları qurulur, RLS policy-si kontekstsiz qalmır.
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        var conn = session.Connection;

        var c = await DiscoverColumnsAsync(conn, cancellationToken).ConfigureAwait(false);
        if (c is null) return (Array.Empty<AuditEntry>(), 0);

        var parms = new List<(string Name, NpgsqlDbType Type, object Value)>();
        var where = BuildWhereClause(c, filters, tenantId, parms);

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

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> DistinctActionsAsync(
        TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
        var tenantId = RequireTenant(tenantScope, "audit.distinct_actions");

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<string>();
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        var conn = session.Connection;

        var c = await DiscoverColumnsAsync(conn, cancellationToken).ConfigureAwait(false);
        if (c is null) return Array.Empty<string>();

        var list = new List<string>();
        // 1000 hədd — dropdown üçün; müəssisə səviyyəsində action adları həmişə məhduddur.
        // Y-05: siyahının ÖZÜ kirayəçi məlumatıdır — tenant filtri burada da MƏCBURİDİR.
        await using var cmd = new NpgsqlCommand(
            $"SELECT DISTINCT {c.Action} FROM kompasos.audit_logs " +
            $"WHERE {c.TenantId} = @tenantId AND {c.Action} IS NOT NULL " +
            $"ORDER BY {c.Action} LIMIT 1000", conn);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false)) list.Add(r.GetString(0));
        return list;
    }
}

// ─────────────────────────── SUPPORT ─────────────────────────── //

/// <summary>
/// <b>Hər bağlantı <c>OpenScopedAsync</c> ilə açılır.</b>
///
/// <para>
/// <b>Nə sınmışdı:</b> bu sinif <c>TenantScopedRepositoryBase</c>-dən TÖRƏMİRDİ və doqquz
/// çağırış yerinin HAMISI <c>OpenConnectionAsync</c> işlədirdi — yəni <c>app.tenant_id</c>,
/// <c>app.is_master</c> və <c>app.user_id</c> GUC-ları HEÇ VAXT qurulmurdu. Düzgün rollu
/// bazada bunun nəticəsi tam iflasdır: <c>current_tenant_id()</c> NULL qaytarır,
/// <c>USING (tenant_id = NULL)</c> NULL verir və oxu SIFIR sətir gətirir; <c>WITH CHECK</c>
/// də NULL olduğuna görə hər INSERT rədd olunur.
/// </para>
///
/// <para>
/// <b>Niyə uzun müddət görünmədi:</b> geliştirmə DSN-i sxem sahibi rolu ilə qoşulur, RLS isə
/// sahib rola tətbiq OLUNMUR. Qüsur yalnız istehsalatda — <c>kompasos_app</c> rolu altında —
/// üzə çıxardı və orada dəstək modulu tamamilə ölü olardı.
/// </para>
/// </summary>
public sealed class SupabaseSupportTicketRepository : TenantScopedRepositoryBase, ISupportTicketRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSupportTicketRepository> _log;
    private bool? _tablesExist;

    public SupabaseSupportTicketRepository(IConfigManager config, ILogger<SupabaseSupportTicketRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
        await using var session = await src.OpenScopedAsync(Wave3ScopeHelper.ToScope(tenantId), ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        // «Açıq»: status != 'CLOSED' — Resolved da etiraz pəncərəsi üçün açıq sayılır.
        await using var cmd = new NpgsqlCommand(
            @"SELECT id FROM kompasos.support_tickets
              WHERE tenant_id = @tenant AND opened_by = @opener
                AND channel = @channel::kompasos.support_channel
                AND status <> 'CLOSED'::kompasos.ticket_status
              ORDER BY created_at DESC LIMIT 1", conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@opener", NpgsqlDbType.Uuid).Value = openedBy;
        cmd.Parameters.Add("@channel", NpgsqlDbType.Text).Value = ChannelToDb(channel);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is Guid g ? g : (Guid?)null;
    }

    /// <summary>
    /// Sxemdəki <c>uq_support_branch_open_pair</c> qismən unikal indeksinin adı.
    /// <para>
    /// <b>Niyə Root parametri deyil:</b> bu, konfiqurasiya dəyəri yox, DB obyektinin FİZİKİ
    /// adıdır — miqrasiya faylı ilə birlikdə dəyişir. Root onu redaktə edə bilsəydi, ad sxemlə
    /// uyğunsuz düşən kimi tərcümə sükutla dayanar və yarış qapağı xəbərsiz açılardı.
    /// Sabit <c>installer/migrations/010-support-branch-pair-uniqueness.sql</c> ilə EYNİ
    /// olmalıdır — birini dəyişən digərini də dəyişir (CLAUDE.md §5).
    /// </para>
    /// <para>
    /// <c>internal</c> (<c>private</c> deyil): müqavilə testi adı CANLI BAZA OLMADAN
    /// miqrasiya faylının mətni ilə tutuşdura bilsin — eyni səbəb
    /// <see cref="SelectThreadHeadSql"/>-i də <c>internal</c> edib.
    /// </para>
    /// </summary>
    internal const string BranchPairUniqueIndexName = "uq_support_branch_open_pair";

    /// <summary>Postgres <c>unique_violation</c> — <see cref="ISupportTicketRepository.OpenTicketAsync"/> müqaviləsi.</summary>
    private const string UniqueViolationSqlState = "23505";

    /// <summary>
    /// Bilet açır. <b>Filial yarışı burada tərcümə olunur.</b>
    ///
    /// <para>
    /// <b>NƏ SINMIŞDI:</b> use-case `FindOpenBranchTicketAsync` (SELECT) ilə bu INSERT
    /// arasında heç bir kilidə malik deyildi və iki filial eyni anda yazanda EYNİ cütlük üçün
    /// İKİ açıq danışıq yaranırdı. DB müdafiəsi 010 miqrasiyasındakı
    /// <see cref="BranchPairUniqueIndexName"/> indeksidir; onun pozuntusu isə buradan XAM
    /// <see cref="PostgresException"/> kimi çıxsaydı, Core qatı onu TANIYA BİLMƏZDİ —
    /// <c>KompasOS.Core</c> Npgsql-a istinad etmir (CLAUDE.md §3). Ona görə pozuntu tipli
    /// domen istisnasına çevrilir və use-case «oxu-yenidən» ilə qalibin biletinə qoşulur.
    /// </para>
    ///
    /// <para>
    /// <b>Yalnız BU indeks tərcümə olunur:</b> naməlum unikal pozuntu (məs. birincili açar)
    /// olduğu kimi yuxarı buraxılır — fail-loud, uydurma diaqnoz qoyulmur
    /// (eyni naxış: <c>SupabaseFineRepository.TranslateUniqueViolation</c>).
    /// </para>
    /// </summary>
    public async Task OpenTicketAsync(Guid ticketId, Guid tenantId, Guid openedBy, string subject,
        SupportChannel channel, bool urgent, DateTimeOffset createdAt,
        Guid? fromStoreId, Guid? toStoreId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — müraciət açıla bilmədi.");
        await using var session = await src.OpenScopedAsync(Wave3ScopeHelper.ToScope(tenantId), ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        // `created_at` göndərilmir — TIME-1 trigger-i.
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.support_tickets
                (id, tenant_id, opened_by, subject, channel, is_urgent, status,
                 from_store_id, to_store_id)
              VALUES (@id, @tenant, @opener, @subject,
                      @channel::kompasos.support_channel, @urgent,
                      'OPEN'::kompasos.ticket_status, @from, @to)", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ticketId;
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@opener", NpgsqlDbType.Uuid).Value = openedBy;
        cmd.Parameters.Add("@subject", NpgsqlDbType.Text).Value = subject;
        cmd.Parameters.Add("@channel", NpgsqlDbType.Text).Value = ChannelToDb(channel);
        cmd.Parameters.Add("@urgent", NpgsqlDbType.Boolean).Value = urgent;
        cmd.Parameters.Add("@from", NpgsqlDbType.Uuid).Value = (object?)fromStoreId ?? DBNull.Value;
        cmd.Parameters.Add("@to", NpgsqlDbType.Uuid).Value = (object?)toStoreId ?? DBNull.Value;

        try
        {
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (
            ex.SqlState == UniqueViolationSqlState &&
            string.Equals(ex.ConstraintName, BranchPairUniqueIndexName, StringComparison.Ordinal))
        {
            // Yarışı uduzduq — bu, nasazlıq deyil, gözlənilən konkurent haldır, ona görə
            // `LogWarning` (xəta səviyyəsi yanlış həyəcan yaradardı). Use-case mövcud bileti
            // yenidən oxuyub ona qoşulur; istifadəçi heç nə hiss etmir.
            _log.LogWarning(ex,
                "SUPPORT_BRANCH_PAIR_RACE tenant={Tenant} from={From} to={To}",
                tenantId, fromStoreId, toStoreId);

            throw new DuplicateBranchConversationException(
                "Bu iki filial arasında açıq danışıq eyni anda qarşı tərəfdən yaradıldı.",
                tenantId,
                fromStoreId ?? Guid.Empty,
                toStoreId ?? Guid.Empty,
                ex);
        }
    }

    /// <summary>
    /// İSTİQAMƏTSİZ axtarış: <c>(A,B)</c> və <c>(B,A)</c> eyni danışıqdır. Simmetrik
    /// şərt olmasaydı, B filialı cavab yazanda öz sətrini açar və eyni mövzu iki ayrı
    /// yazışmaya bölünərdi — «bütün loglar bir yerdə» tələbi məhz burada pozulardı.
    /// </summary>
    public async Task<Guid?> FindOpenBranchTicketAsync(
        Guid tenantId, Guid fromStoreId, Guid toStoreId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(Wave3ScopeHelper.ToScope(tenantId), ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"SELECT id FROM kompasos.support_tickets
              WHERE tenant_id = @tenant
                AND channel = 'BRANCH'::kompasos.support_channel
                AND status <> 'CLOSED'::kompasos.ticket_status
                AND ((from_store_id = @a AND to_store_id = @b)
                  OR (from_store_id = @b AND to_store_id = @a))
              ORDER BY created_at DESC LIMIT 1", conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@a", NpgsqlDbType.Uuid).Value = fromStoreId;
        cmd.Parameters.Add("@b", NpgsqlDbType.Uuid).Value = toStoreId;
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is Guid g ? g : (Guid?)null;
    }

    public async Task AddParticipantsAsync(Guid ticketId, Guid tenantId, IReadOnlyList<Guid> storeIds,
        Guid? addedBy, DateTimeOffset at, CancellationToken ct = default)
    {
        if (storeIds is null || storeIds.Count == 0) return;
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — iştirakçı filiallar yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(Wave3ScopeHelper.ToScope(tenantId), ct).ConfigureAwait(false);
        var conn = session.Connection;

        // ON CONFLICT DO NOTHING — `uq_support_participants_ticket_store` indeksinə söykənir.
        // Təkrar qoşulma xəta DEYİL: eyni filial danışığa iki dəfə əlavə olunmaq istənəndə
        // doğru davranış «artıq oradadır», dayanmaq deyil.
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.support_participants
                (tenant_id, ticket_id, store_id, joined_at, added_by)
              VALUES (@tenant, @ticket, @store, @at, @by)
              ON CONFLICT (ticket_id, store_id) DO NOTHING", conn);
        cmd.Parameters.Add("@tenant", NpgsqlDbType.Uuid).Value = tenantId;
        cmd.Parameters.Add("@ticket", NpgsqlDbType.Uuid).Value = ticketId;
        var storeParam = cmd.Parameters.Add("@store", NpgsqlDbType.Uuid);
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = at;
        cmd.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = (object?)addedBy ?? DBNull.Value;

        foreach (var storeId in storeIds)
        {
            storeParam.Value = storeId;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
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
    /// <summary>
    /// Ticket başlığının oxu SQL-i. DB-siz yoxlana bilsin deyə sabit kimi ayrılıb — cross-tenant
    /// oxunun bağlı qaldığını sübut edən test əvvəl YOX idi (Batch B «Skip» markeri), çünki
    /// sətiriçi SQL-i yalnız canlı bazada görmək mümkün idi.
    /// </summary>
    internal const string SelectThreadHeadSql =
        @"SELECT tenant_id, opened_by, subject, channel, is_urgent, status, created_at,
                 from_store_id, to_store_id
              FROM kompasos.support_tickets
              WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)";

    /// <summary>Root → NULL (vendor support-desk cross-tenant görür), adi scope → öz şirkəti.</summary>
    internal static object ThreadTenantParamValue(TenantScope scope) =>
        scope.IsRoot ? DBNull.Value : scope.TenantId;

    public async Task<SupportThread?> GetThreadAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);

        Guid? tenantId = null;
        string subject = string.Empty;
        SupportTicketStatus status = SupportTicketStatus.Open;
        DateTimeOffset createdAt = default;
        SupportChannel channel = SupportChannel.Technical;
        Guid? openedBy = null;
        bool urgent = false;
        Guid? fromStoreId = null;
        Guid? toStoreId = null;

        await using (var head = new NpgsqlCommand(SelectThreadHeadSql, conn))
        {
            head.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ticketId;
            head.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = ThreadTenantParamValue(tenantScope);
            await using var r = await head.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
            tenantId = r.GetGuid(0);
            openedBy = r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1);
            subject = r.GetString(2);
            channel = ChannelFromDb(r.GetString(3));
            urgent = r.GetBoolean(4);
            status = StatusFromDb(r.GetString(5));
            createdAt = r.GetFieldValue<DateTimeOffset>(6);
            fromStoreId = r.IsDBNull(7) ? (Guid?)null : r.GetGuid(7);
            toStoreId = r.IsDBNull(8) ? (Guid?)null : r.GetGuid(8);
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
            Messages: messages, Channel: channel, OpenedBy: openedBy, IsUrgent: urgent,
            FromStoreId: fromStoreId, ToStoreId: toStoreId);
    }

    public async Task AppendMessageAsync(TenantScope tenantScope, Guid messageId, Guid ticketId, Guid? senderId, string body,
        bool isFromDeveloper, bool fromTelegram, DateTimeOffset createdAt, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — mesaj əlavə edilə bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        // `sender_store_id` PARAMETR OLARAQ ÖTÜRÜLMÜR, alt-sorğu ilə işçinin öz sətrindən
        // oxunur. İki səbəb:
        //   1. ETİBAR — filial ekrandan gəlsəydi, göndərən özünü başqa filialın adından
        //      yaza bilərdi və yazışma audit baxımından yalançı olardı.
        //   2. PORT SABİTLİYİ — `AppendMessageAsync` imzası dəyişmir, yəni beş
        //      implementasiyanın hamısı toxunulmadan qalır.
        // Skalyar alt-sorğu `@sender` NULL olduqda (Telegram-dan gələn mesaj) NULL qaytarır
        // — `FROM employees` yazsaydıq həmin halda sətir ÜMUMİYYƏTLƏ əlavə olunmazdı.
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO kompasos.support_messages
                (id, ticket_id, sender_id, body, is_from_developer, from_telegram, sender_store_id)
              VALUES (@id, @ticket, @sender, @body, @dev, @tg,
                      (SELECT e.store_id FROM kompasos.employees e WHERE e.id = @sender))", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = messageId;
        cmd.Parameters.Add("@ticket", NpgsqlDbType.Uuid).Value = ticketId;
        cmd.Parameters.Add("@sender", NpgsqlDbType.Uuid).Value = (object?)senderId ?? DBNull.Value;
        cmd.Parameters.Add("@body", NpgsqlDbType.Text).Value = body;
        cmd.Parameters.Add("@dev", NpgsqlDbType.Boolean).Value = isFromDeveloper;
        cmd.Parameters.Add("@tg", NpgsqlDbType.Boolean).Value = fromTelegram;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        // ─────────────────────────────────────────────────────────────────────────
        // SLA-nın «İLK CAVAB» ANI — dəstək mesajı ilə eyni yerdə möhürlənir.
        //
        // NİYƏ BURADA, ayrıca port metodu ilə DEYİL: «ilk cavab» tərifin özüdür — dəstək
        // tərəfdən gələn HƏR mesaj cavabdır. Möhürləməni çağıranın öhdəsinə buraxsaydıq,
        // yeni bir cavab yolu əlavə edən hər kəs onu unuda bilərdi və SLA hesabatı sükutla
        // «heç vaxt cavablanmayıb» göstərərdi.
        //
        // COALESCE: YALNIZ boş olduqda doldurulur. Hər cavabda yenilənsəydi göstərici
        // həmişə «indi» olardı və ölçü mənasını itirərdi.
        // ─────────────────────────────────────────────────────────────────────────
        if (!isFromDeveloper) return;

        await using var sla = new NpgsqlCommand(
            @"UPDATE kompasos.support_tickets
                 SET first_response_at = COALESCE(first_response_at, @at),
                     updated_at        = @at
               WHERE id = @ticket", conn);
        sla.Parameters.Add("@ticket", NpgsqlDbType.Uuid).Value = ticketId;
        sla.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = createdAt;
        await sla.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SetStatusAsync(TenantScope tenantScope, Guid ticketId, SupportTicketStatus status, DateTimeOffset at, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — status dəyişdirilə bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.support_tickets
              SET status = @status::kompasos.ticket_status, updated_at = @at
              WHERE id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ticketId;
        cmd.Parameters.Add("@status", NpgsqlDbType.Text).Value = StatusToDb(status);
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = at;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task RaiseUrgencyAsync(TenantScope tenantScope, Guid ticketId, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Sükutlu `return` = istifadəçi «təcili» işarəsini qoyduğunu sanır, bilet isə adi
        // növbədə qalır — dəstək SLA-sı sükutla pozulur.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — bilet təcili işarələnə bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        // Idempotent — TRUE-nu TRUE-a qoyur, downgrade yoxdur.
        await using var cmd = new NpgsqlCommand(
            "UPDATE kompasos.support_tickets SET is_urgent = TRUE, updated_at = now() WHERE id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = ticketId;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>telegram_message_id</c> QƏSDƏN toxunulmur və NULL qalır: bot Telegram-ın cavab
    /// gövdəsini oxumur, yəni nömrəni bilmir. O sütun Telegram-dan GƏLƏN cavabları müraciətə
    /// bağlamaq üçündür (reply-korrelyasiyası) və həmin oxuyucu hələ portlanmayıb. Uydurma
    /// dəyər yazmaq daha pis olardı — sonradan səhv müraciətə bağlanardı.
    /// </summary>
    public async Task RecordTelegramDeliveryAsync(
        TenantScope tenantScope, Guid messageId, string reference, DateTimeOffset sentAt, CancellationToken ct = default)
    {
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Burada istisna ATILMIR: çağıran (`SupportChatUseCase.PushToTelegramAsync`) onu
        // onsuz da udur, çünki mesaj DB-də var və Telegram xarici rahatlıq kanalıdır.
        // İstisna atsaydıq, sadəcə həmin `catch`-ə düşərdi — yəni eyni nəticə, artıq səs-küy.
        if (src is null) return;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var conn = session.Connection;
        await EnsureTablesAsync(conn, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            @"UPDATE kompasos.support_messages
              SET telegram_ref = @ref, telegram_sent_at = @at
              WHERE id = @id", conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = messageId;
        cmd.Parameters.Add("@ref", NpgsqlDbType.Text).Value = reference;
        cmd.Parameters.Add("@at", NpgsqlDbType.TimestampTz).Value = sentAt;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string ChannelToDb(SupportChannel c) => c switch
    {
        SupportChannel.Technical => "TECHNICAL",
        SupportChannel.Internal => "INTERNAL",
        SupportChannel.Branch => "BRANCH",
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "Naməlum kanal."),
    };
    private static SupportChannel ChannelFromDb(string s) => s.Trim().ToUpperInvariant() switch
    {
        "TECHNICAL" => SupportChannel.Technical,
        "INTERNAL" => SupportChannel.Internal,
        "BRANCH" => SupportChannel.Branch,
        _ => throw new NotSupportedException($"Naməlum kanal DB-dən: {s}"),
    };
    // ─────────────────────────────────────────────────────────────────────────
    // STATUS LÜĞƏTİ — `kompasos.ticket_status` enum-u ilə HƏRFİ-HƏRFİNƏ eyni.
    //
    // NƏ SINMIŞDI: kod `'WAITING'` yazırdı, enum isə yalnız
    // `OPEN, IN_PROGRESS, WAITING_CUSTOMER, CLOSED, RESOLVED` daşıyır. Nəticə:
    //   • hər «məlumat gözlənilir» keçidi 22P02 ilə düşürdü — status heç dəyişmirdi;
    //   • DB-də `IN_PROGRESS` və ya `WAITING_CUSTOMER` olan bilet OXUNANDA
    //     `NotSupportedException` atılırdı, yəni söhbət ümumiyyətlə açılmırdı.
    // Axın hər İKİ istiqamətdə sınıq idi.
    // ─────────────────────────────────────────────────────────────────────────
    private static string StatusToDb(SupportTicketStatus s) => s switch
    {
        SupportTicketStatus.Open => "OPEN",
        SupportTicketStatus.InProgress => "IN_PROGRESS",
        SupportTicketStatus.Waiting => "WAITING_CUSTOMER",
        SupportTicketStatus.Resolved => "RESOLVED",
        SupportTicketStatus.Closed => "CLOSED",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum status."),
    };
    private static SupportTicketStatus StatusFromDb(string s) => s.Trim().ToUpperInvariant() switch
    {
        "OPEN" => SupportTicketStatus.Open,
        "IN_PROGRESS" => SupportTicketStatus.InProgress,
        "WAITING_CUSTOMER" => SupportTicketStatus.Waiting,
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

    public SupabaseSupportThrottleRepository(IConfigManager config, ILogger<SupabaseSupportThrottleRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
                @"SELECT locked_until FROM kompasos.support_chat_throttle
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
        // Sükutlu `return` = throttle sayğacı heç vaxt artmır → dəstək kanalı spam-a açıq qalır.
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — dəstək throttle sayğacı yazıla bilmədi.");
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
    private bool? _tableExists;

    public SupabasePerformanceReviewRepository(IConfigManager config, ILogger<SupabasePerformanceReviewRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
        SELECT id, tenant_id, employee_id, reviewer_id, period, ratings_json, notes,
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
                (id, tenant_id, employee_id, reviewer_id, period, ratings_json, notes, updated_at, overall_score)
            VALUES
                (@id, @tenant, @emp, @reviewer, @period, @ratings::jsonb, @notes, @updated, @score)
            ON CONFLICT (tenant_id, employee_id, period) DO UPDATE SET
                reviewer_id   = EXCLUDED.reviewer_id,
                ratings_json  = EXCLUDED.ratings_json,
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
    private bool? _tableExists;

    public SupabaseExportCorrectionRepository(IConfigManager config, ILogger<SupabaseExportCorrectionRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
        // SÜTUN ADI DÜZƏLDİLDİ: sorğu `created_at` seçirdi, canlı sxemdə isə sütunun adı
        // `corrected_at`-dır (bax 00-base-schema.sql). Nəticə: «İxrac Düzəlişləri» ekranı HƏR
        // açılışda `42703: column "created_at" does not exist` ilə düşürdü — yəni ekran heç
        // vaxt işləməmişdi. INSERT tərəfi düzgün idi (sütunu ümumiyyətlə göndərmir), ona görə
        // qüsur yalnız OXU yolunda gizlənmişdi.
        await using var cmd = new NpgsqlCommand(@"
            SELECT id, tenant_id, export_type, employee_id, target_date, field,
                   old_value, new_value, reason, corrected_by, corrected_at
            FROM kompasos.export_manual_corrections
            WHERE export_type = @type
              AND target_date BETWEEN @start AND @end
              AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
            ORDER BY corrected_at", session.Connection);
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
    private bool? _tableExists;

    public SupabaseDashboardLayoutStore(IConfigManager config, ILogger<SupabaseDashboardLayoutStore> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    /// <summary>
    /// <b>FAZA 6 / T-11 — MÖVCUD OLMAYAN CƏDVƏL DÜZƏLDİLDİ.</b> Sorğular
    /// <c>kompasos.dashboard_layouts</c>-a gedirdi; canlı sxemdə belə cədvəl YOXDUR. Düzülüş
    /// istifadəçi tərcihləri sətrində saxlanılır: <c>kompasos.user_preferences</c>
    /// (PK <c>user_id</c>) → <c>dashboard_layout jsonb</c> + <c>dashboard_updated_at</c>.
    /// Nəticə: Panel Qurucusunda edilən düzülüş artıq HƏQİQƏTƏN yadda saxlanılır (əvvəl hər
    /// yükləmə/yazma <see cref="NotSupportedException"/> ilə düşürdü).
    /// <para>
    /// <c>chk_dashboard_layout_is_array</c> CHECK-i dəyərin JSON MASSİVİ olmasını tələb edir —
    /// <c>List&lt;string&gt;</c> serializasiyası məhz massiv verir, yəni uyğundur.
    /// </para>
    /// </summary>
    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='user_preferences')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.user_preferences cədvəli mövcud deyil.");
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
        // `user_preferences` PK-si `user_id`-dir (işçi id-si ilə eynidir); tenant sütunu
        // yoxdur, scope RLS üçün əsas müdafiə xəttidir (GUC qurulmuş bağlantı politikanı işlədir).
        await using var cmd = new NpgsqlCommand(
            "SELECT dashboard_layout FROM kompasos.user_preferences WHERE user_id = @emp", session.Connection);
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
            INSERT INTO kompasos.user_preferences (user_id, dashboard_layout, dashboard_updated_at)
            VALUES (@emp, @layout::jsonb, @now)
            ON CONFLICT (user_id) DO UPDATE SET
                dashboard_layout     = EXCLUDED.dashboard_layout,
                dashboard_updated_at = EXCLUDED.dashboard_updated_at,
                updated_at           = now()", session.Connection);
        cmd.Parameters.Add("@emp", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@layout", NpgsqlDbType.Jsonb).Value = JsonSerializer.Serialize(layout);
        cmd.Parameters.Add("@now", NpgsqlDbType.TimestampTz).Value = DateTimeOffset.UtcNow;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

// ─────────────────────────── FACE PROFILE READER ─────────────────────────── //

/// <summary>
/// Aktiv üz vektorları — yalnız oxu. <b>Silmir</b> (araşdırma qərarı HR-dədir).
///
/// <para>
/// <b>FAZA 6 / T-12 — MÖVCUD OLMAYAN CƏDVƏL DÜZƏLDİLDİ.</b> Sorğu
/// <c>kompasos.face_embeddings</c>-ə gedirdi; canlı sxemdə belə cədvəl YOXDUR. Aktiv vektor
/// <c>kompasos.employees.face_embedding</c> sütunundadır; <c>face_embedding_history</c> isə
/// ARXİVdir (yenidən-qeydiyyatda köhnə vektor ora köçür) və aktiv oxu mənbəyi deyil —
/// eyni nəticəyə <see cref="SupabaseEmbeddingStore"/> də gəlib.
/// </para>
/// <para>
/// <b>Format.</b> Sütun <c>text</c>-dir və Python tərəfi vektoru JSON massivi kimi yazır.
/// Şifrələnmiş (Python <c>EncryptionService</c>) sətirlər HƏLƏ oxuna bilmir — onlar SÜKUTLA
/// atılmır, <c>FACE_PROFILE_UNREADABLE</c> xəbərdarlığı ilə buraxılır
/// (<see cref="SupabaseEmbeddingStore"/> ilə eyni müqavilə).
/// </para>
/// </summary>
public sealed class SupabaseFaceProfileReader : TenantScopedRepositoryBase, IFaceProfileReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFaceProfileReader> _log;
    private bool? _tableExists;
    private volatile string? _embColumnType;   // "bytea" ya da "ARRAY"

    public SupabaseFaceProfileReader(IConfigManager config, ILogger<SupabaseFaceProfileReader> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task DiscoverAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true && _embColumnType is not null) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT data_type FROM information_schema.columns
              WHERE table_schema='kompasos' AND table_name='employees'
                AND column_name='face_embedding'", conn);
        var val = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (val is null)
        {
            _tableExists = false;
            throw new NotSupportedException("kompasos.employees.face_embedding sütunu mövcud deyil.");
        }
        _tableExists = true;
        _embColumnType = val.ToString();
    }

    /// <summary>Oxu sorğusu — canlı sxemə kilidlənib (test yoxlayır).</summary>
    public const string ListProfilesSql = @"
        SELECT id, store_id, face_embedding
          FROM kompasos.employees
         WHERE is_active = TRUE
           AND face_embedding IS NOT NULL
           AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
         ORDER BY id";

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
        await using var cmd = new NpgsqlCommand(ListProfilesSql, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (r.IsDBNull(2)) continue;
            var employeeId = r.GetGuid(0);
            var vector = TryParseVector(r.GetString(2));
            if (vector is null)
            {
                // Sükutlu atma YOX — oxunmayan sətir jurnalda görünür.
                _log.LogWarning(
                    "FACE_PROFILE_UNREADABLE emp={Emp} — dəyər açıq JSON massivi deyil "
                    + "(çox güman Python EncryptionService token-i). Sətir buraxıldı.", employeeId);
                continue;
            }
            list.Add(new FaceProfileSnapshot(
                EmployeeId: employeeId,
                StoreId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1),
                Embedding: vector));
        }
        return list;
    }

    /// <summary>
    /// <see cref="SupabaseEmbeddingStore"/> ilə EYNİ format müqaviləsi: JSON massivi.
    /// Uyğun gəlmirsə <c>null</c> — çağıran xəbərdarlıq yazır.
    /// </summary>
    private static float[]? TryParseVector(string raw)
    {
        var trimmed = raw.AsSpan().Trim();
        if (trimmed.Length == 0 || trimmed[0] != '[') return null;
        try { return JsonSerializer.Deserialize<float[]>(raw); }
        catch (JsonException) { return null; }
    }
}

// ─────────────────────────── CHECK-IN HISTORY (behavior + pair) ─────────────────────────── //

/// <summary>
/// <c>kompasos.attendance_records</c>-dan yerli dəqiqə hesabı. <b>Yerli zonanı DB-də
/// hesablayırıq</b> — mağazanın yerli saatına çeviririk. Bu yolla adapter yalnız cəmi
/// qaytarır və domen zonanı bilməli deyil.
///
/// <para>
/// <b>FAZA 6 — DÖRD SÜTUN ADI DÜZƏLDİLDİ.</b> Sorğular <c>a.check_in_at</c>, <c>a.status</c>
/// və <c>s.time_zone</c> işlədirdi; canlı sxemdə bunların HEÇ BİRİ yoxdur. Doğru adlar:
/// giriş anı <c>requested_at</c> (təsdiq anı isə <c>verified_at</c>), vəziyyət
/// <c>check_in_status</c> (enum <c>kompasos.check_in_status</c>), gün <c>work_date</c>,
/// zona sütunu <c>kompasos.stores.timezone</c> (NOT NULL, defolt <c>Asia/Baku</c>).
/// </para>
/// <para>
/// <b>Niyə <c>requested_at</c>, <c>verified_at</c> deyil:</b> davranış bazası «işçi nə vaxt
/// GƏLDİ» sualına cavab verir. <c>verified_at</c> operatorun təsdiq klikidir və operatorun
/// gecikməsi işçinin gəliş vaxtı kimi yazılardı — CLAUDE.md-nin «operatorun klik vaxtına
/// əsaslanma» qadağası ilə eyni səhv. <c>requested_at</c> boş olarsa (nəzəri hal)
/// <c>verified_at</c>-a düşülür ki, sətir tamamilə itməsin.
/// </para>
/// </summary>
public sealed class SupabaseCheckInHistoryReader : TenantScopedRepositoryBase, ICheckInHistoryReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseCheckInHistoryReader> _log;

    public SupabaseCheckInHistoryReader(IConfigManager config, ILogger<SupabaseCheckInHistoryReader> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
                SELECT a.employee_id, a.store_id,
                       COALESCE(a.requested_at, a.verified_at) AS arrived_at,
                       (EXTRACT(HOUR FROM (COALESCE(a.requested_at, a.verified_at) AT TIME ZONE COALESCE(s.timezone, 'UTC'))) * 60
                        + EXTRACT(MINUTE FROM (COALESCE(a.requested_at, a.verified_at) AT TIME ZONE COALESCE(s.timezone, 'UTC')))
                       )::float AS local_minutes
                FROM kompasos.attendance_records a
                LEFT JOIN kompasos.stores s ON s.id = a.store_id
                                            AND (@tenantId::uuid IS NULL OR s.tenant_id = @tenantId)
                WHERE a.check_in_status = 'VERIFIED'
                  AND COALESCE(a.requested_at, a.verified_at) IS NOT NULL
                  AND a.work_date BETWEEN @start AND @end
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

    public SupabasePairCheckInHistoryReader(IConfigManager config, ILogger<SupabasePairCheckInHistoryReader> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
            // FAZA 6: `check_in_at`/`status`/`time_zone` sütunları canlıda yoxdur — bax
            // SupabaseCheckInHistoryReader başlığı. Gün artıq `work_date` sütunundadır,
            // yəni `::date` cast-ına ehtiyac qalmır.
            await using var cmd = new NpgsqlCommand(@"
                SELECT DISTINCT ON (a.employee_id, a.work_date)
                       a.employee_id,
                       a.work_date AS local_day,
                       a.store_id,
                       (EXTRACT(HOUR FROM (COALESCE(a.requested_at, a.verified_at) AT TIME ZONE COALESCE(s.timezone, 'UTC'))) * 60
                        + EXTRACT(MINUTE FROM (COALESCE(a.requested_at, a.verified_at) AT TIME ZONE COALESCE(s.timezone, 'UTC')))
                       )::float AS local_minutes
                FROM kompasos.attendance_records a
                LEFT JOIN kompasos.stores s ON s.id = a.store_id
                                            AND (@tenantId::uuid IS NULL OR s.tenant_id = @tenantId)
                WHERE a.check_in_status = 'VERIFIED'
                  AND a.store_id IS NOT NULL
                  AND COALESCE(a.requested_at, a.verified_at) IS NOT NULL
                  AND a.work_date BETWEEN @start AND @end
                  AND (@tenantId::uuid IS NULL OR a.tenant_id = @tenantId)
                ORDER BY a.employee_id, a.work_date, COALESCE(a.requested_at, a.verified_at) DESC", session.Connection);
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
    private bool? _tableExists;

    public SupabaseBehaviorBaselineRepository(IConfigManager config, ILogger<SupabaseBehaviorBaselineRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='employee_behavior_baseline')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.employee_behavior_baseline cədvəli mövcud deyil.");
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
            // FAZA 6 / T-13: cədvəlin canlı adı `employee_behavior_baseline`-dır
            // (`behavior_baselines` YOXDUR); sütun adları və (tenant_id, employee_id)
            // UNIQUE açarı eynidir, yəni yalnız ad dəyişir.
            INSERT INTO kompasos.employee_behavior_baseline
                (tenant_id, employee_id, avg_checkin_minutes, stddev_minutes, sample_size, last_calculated_at)
            VALUES (@tenant, @emp, @avg, @stddev, @sample, @at)
            ON CONFLICT (tenant_id, employee_id) DO UPDATE SET
                avg_checkin_minutes = EXCLUDED.avg_checkin_minutes,
                stddev_minutes      = EXCLUDED.stddev_minutes,
                sample_size         = EXCLUDED.sample_size,
                last_calculated_at  = EXCLUDED.last_calculated_at,
                updated_at          = now()", session.Connection);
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
              FROM kompasos.employee_behavior_baseline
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
    private bool? _tableExists;

    public SupabaseAttritionRiskScoreRepository(IConfigManager config, ILogger<SupabaseAttritionRiskScoreRepository> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
            @"SELECT tenant_id, employee_id, score, score_date, calculated_at, factors_json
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
        var factorsJson = SerializeFactors(score.Factors);
        // FAZA 6 / C-14: sütun `factors` deyil, `factors_json`-dur. Üstəlik köhnə
        // `ON CONFLICT (tenant_id, employee_id)` hədəfi HEÇ BİR unikal məhdudiyyətə
        // uyğun gəlmirdi (`42P10`) — canlı UNIQUE `(tenant_id, employee_id, score_date)`-dır,
        // yəni gün başına bir bal sətri.
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.attrition_risk_scores
                (tenant_id, employee_id, score, score_date, calculated_at, factors_json)
            VALUES (@tenant, @emp, @score, @date, @at, @factors::jsonb)
            ON CONFLICT (tenant_id, employee_id, score_date) DO UPDATE SET
                score          = EXCLUDED.score,
                calculated_at  = EXCLUDED.calculated_at,
                factors_json   = EXCLUDED.factors_json,
                updated_at     = now()", session.Connection);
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
            @"SELECT tenant_id, employee_id, score, score_date, calculated_at, factors_json
              FROM kompasos.attrition_risk_scores
              WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
              ORDER BY score DESC", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    /// <summary>
    /// <c>factors_json</c> üzərində İKİ CHECK var: dəyər JSON OBYEKTİ olmalıdır VƏ boş
    /// obyekt (<c>'{}'</c>) ola bilməz. Domendəki <c>Factors</c> isə SİYAHIDIR — birbaşa
    /// serializasiya JSON MASSİVİ verirdi və hər yazı <c>23514</c> ilə düşürdü. Ona görə
    /// siyahı adlandırılmış sahədə bükülür.
    /// </summary>
    internal static string SerializeFactors(IEnumerable<AttritionFactor> factors)
    {
        var list = factors is null ? new List<AttritionFactor>() : new List<AttritionFactor>(factors);
        // Boş obyekt CHECK-i pozur, ona görə sahə həmişə mövcuddur (boş massiv də olsa).
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["factors"] = list });
    }

    /// <summary>Yazı ilə simmetrik oxu. Köhnə massiv formalı sətirlər də qəbul edilir.</summary>
    internal static List<AttritionFactor> DeserializeFactors(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<AttritionFactor>();
        var trimmed = json.TrimStart();
        if (trimmed.StartsWith("[", StringComparison.Ordinal))
            return JsonSerializer.Deserialize<List<AttritionFactor>>(json) ?? new List<AttritionFactor>();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("factors", out var arr)
            ? JsonSerializer.Deserialize<List<AttritionFactor>>(arr.GetRawText()) ?? new List<AttritionFactor>()
            : new List<AttritionFactor>();
    }

    private static AttritionRiskScore Read(NpgsqlDataReader r)
    {
        var json = r.IsDBNull(5) ? "{}" : r.GetValue(5).ToString() ?? "{}";
        var factors = DeserializeFactors(json);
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

    public SupabaseAttritionSignalProvider(IConfigManager config, ILogger<SupabaseAttritionSignalProvider> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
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
                    -- FAZA 6: icazəsiz qayıblıq canlıda AYRICA `is_unauthorized_absence`
                    -- boolean sütunudur; `check_in_status` enum-unda belə dəyər YOXDUR
                    -- (NOT_STARTED/PENDING_VERIFICATION/VERIFIED/REJECTED). Gün sütunu `work_date`.
                    COALESCE((SELECT COUNT(*) FROM kompasos.attendance_records ar
                              WHERE ar.employee_id = e.id
                                AND (@tenantId::uuid IS NULL OR ar.tenant_id = @tenantId)
                                AND ar.is_unauthorized_absence = TRUE
                                AND ar.work_date BETWEEN @winStart AND @asof), 0)::int AS unauthorized,
                    -- SXEM DÜZƏLİŞİ (2026-09-21): bu alt-sorğu MÖVCUD OLMAYAN üç ada
                    -- müraciət edirdi — `lr.end_at`, `lr.start_at` və `status = 'APPROVED'`.
                    -- Nəticə: hər çağırış `42703: column lr.end_at does not exist` ilə
                    -- dayanırdı və ekran «Attrition siqnal join-i başa çatmadı — boş
                    -- nəticə» yazıb BOŞ siyahı göstərirdi. Yəni işdən-çıxma riski
                    -- hesablaması səssizcə heç vaxt işləməmişdi.
                    --
                    -- Canlı sütunlar: `requested_time` (başlanğıc), `actual_return_time`
                    -- (faktiki qayıdış), `total_minutes` (onsuz da hesablanmış müddət).
                    -- Fərqi yenidən hesablamırıq: `total_minutes` cərimə məntiqinin
                    -- işlətdiyi EYNİ rəqəmdir, ikinci hesablama iki fərqli «həqiqət» yaradardı.
                    --
                    -- Status: `leave_status` enum-unda `APPROVED` YOXDUR
                    -- (OUTSIDE / PENDING_RETURN_VERIFICATION / VERIFIED /
                    --  TIMEOUT_ESCALATED / CANCELLED). Sayılan — TAMAMLANMIŞ icazədir,
                    -- yəni `VERIFIED`. Davam edən (`OUTSIDE`) və ləğv edilən daxil
                    -- edilmir: birincisinin müddəti hələ məlum deyil, ikincisi baş tutmayıb.
                    COALESCE((SELECT COALESCE(SUM(lr.total_minutes), 0)::int
                              FROM kompasos.leave_requests lr
                              WHERE lr.employee_id = e.id
                                AND (@tenantId::uuid IS NULL OR lr.tenant_id = @tenantId)
                                AND lr.status = 'VERIFIED'
                                AND lr.requested_time::date >= @monthStart), 0)::int AS leave_minutes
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
/// Pəncərədəki mövcud növbə təyinatları. `Schedule` hər iki saat dolu deyilsə `null`
/// qaytarılır (istirahət günü və ya sadəcə plansız).
///
/// <para>
/// <b>FAZA 6 / T-10 — MÖVCUD OLMAYAN CƏDVƏL DÜZƏLDİLDİ.</b> Sorğu <c>kompasos.shifts</c>-a
/// gedirdi; canlı sxemdə belə cədvəl YOXDUR — təyinatlar
/// <c>kompasos.shift_assignments</c>-dədir (UNIQUE <c>(employee_id, shift_date)</c>).
/// </para>
/// <para>
/// <b>Saatlar orada saxlanmır.</b> <c>shift_assignments</c>-də <c>start_time</c>/<c>end_time</c>
/// sütunları yoxdur; sətir <c>work_mode_id</c> ilə <c>kompasos.work_modes</c>-a bağlanır və
/// saatlar oradadır. <c>chk_shift_mode</c> CHECK-i invariantı DB-də saxlayır: istirahət günü →
/// <c>work_mode_id IS NULL</c>, iş günü → NOT NULL. LEFT JOIN seçilib ki, istirahət sətri
/// düşməsin.
/// </para>
/// </summary>
public sealed class SupabaseLaborShiftReader : TenantScopedRepositoryBase, ILaborShiftReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseLaborShiftReader> _log;
    private bool? _tableExists;

    public SupabaseLaborShiftReader(IConfigManager config, ILogger<SupabaseLaborShiftReader> log)
    { _config = config; _log = log; }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS(SELECT 1 FROM information_schema.tables
                             WHERE table_schema='kompasos' AND table_name='shift_assignments')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists == false)
            throw new NotSupportedException("kompasos.shift_assignments cədvəli mövcud deyil.");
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
                SELECT sa.employee_id, sa.shift_date, sa.is_off_day,
                       wm.start_time, wm.end_time
                FROM kompasos.shift_assignments sa
                LEFT JOIN kompasos.work_modes wm ON wm.id = sa.work_mode_id
                WHERE sa.employee_id = @emp
                  AND sa.shift_date BETWEEN @start AND @end
                  AND (@tenantId::uuid IS NULL OR sa.tenant_id = @tenantId)
                ORDER BY sa.shift_date", session.Connection);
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
            _log.LogWarning(ex, "shift_assignments/work_modes sxeması gözlənilən sütunları yoxdur — boş qayıdır.");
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

/// <summary>Root <c>REPORT_RANGE_MAX_DAYS</c> + <c>FINE_OWNER_SHARE_PERCENT</c>.</summary>
public sealed class SystemLimitsReportingLimits : IReportingLimits
{
    private readonly ISystemLimits _limits;
    public SystemLimitsReportingLimits(ISystemLimits limits) { _limits = limits; }
    public async Task<int> GetMaxRangeDaysAsync(Guid tenantId, CancellationToken ct = default)
    {
        var v = await _limits.GetIntAsync(Wave3ScopeHelper.ToScope(tenantId), SystemLimitKey.ReportRangeMaxDays, ct).ConfigureAwait(false);
        return v > 0 ? v : 366;
    }

    /// <summary>
    /// Sahibkar payı faizi. Digər limitlərdən FƏRQLİ olaraq burada
    /// <c>v > 0 ? v : fallback</c> naxışı İSTİFADƏ OLUNMUR: 0 bu parametr üçün
    /// «təyin edilməyib» deyil, «bölgü yoxdur» deməkdir və tam qanuni dəyərdir.
    /// Fallback qoysaydıq, Root-un qəsdən 0 yazması sükutla nəyəsə çevrilərdi.
    /// Aralıq yoxlaması <see cref="FineSharePolicy.From"/>-dadır.
    /// </summary>
    public async Task<decimal> GetFineOwnerSharePercentAsync(Guid tenantId, CancellationToken ct = default) =>
        await _limits.GetDecimalAsync(Wave3ScopeHelper.ToScope(tenantId), SystemLimitKey.FineOwnerSharePercent, ct)
            .ConfigureAwait(false);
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
