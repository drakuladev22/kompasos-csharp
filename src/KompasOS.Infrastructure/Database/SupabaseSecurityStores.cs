using System;
using System.Collections.Generic;
using System.Text.Json;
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
/// Y-07 — <see cref="ISecurityEventRecorder"/>-in Postgres implementasiyası
/// (<c>kompasos.security_events</c>).
///
/// <para>
/// <b>NİYƏ BU FAYL VAR.</b> Portun yeganə implementasiyası
/// <see cref="InMemorySecurityEventRecorder"/> idi — RAM-dakı <c>ConcurrentQueue</c>, heç kim
/// boşaltmır, heç kim oxumur. Python versiyası eyni hadisələri Postgres cədvəlinə yazırdı.
/// Nəticə iki cür ziyan idi: (1) forensika mənbəyi YOX — «son təsdiqçi nə vaxt itdi»,
/// «hansı flag boş qaldı» sualının restartdan sonra cavabı qalmırdı; (2) uzun işləyən kiosk
/// terminalında növbə sonsuz böyüyürdü (yaddaş sızması).
/// </para>
///
/// <para>
/// <b>FAIL-SOFT — port müqaviləsi.</b> <see cref="ISecurityEventRecorder"/> açıq şəkildə
/// tələb edir ki, bu sink-in uğursuzluğu əməliyyatı geri qaytarmasın. Ona görə DB xətası
/// UDULUR, lakin SÜKUTLA YOX: hər uğursuzluq <c>LogError</c>, cədvəlin yoxluğu isə BİR DƏFƏ
/// <c>LogCritical</c> ilə eskalasiya olunur. Bu, layihənin «səssiz uğursuzluq yoxdur»
/// qaydası ilə «audit yazısı əməliyyatı bloklaya bilər, təhlükəsizlik telemetriyası isə
/// bloklamamalıdır» ayrımının kəsişməsidir — <see cref="IAuditLog"/> hələ də fail-closed-dur
/// və hər guard hadisəsi ORAYA da yazılır (bax <see cref="DualControlDeadlockGuardUseCase"/>).
/// </para>
///
/// <para>
/// <b>Sütunlar canlı sxemdən:</b> <c>id bigint</c> (sequence — yazılmır),
/// <c>tenant_id uuid NULL</c>, <c>occurred_at timestamptz DEFAULT now()</c>,
/// <c>event_type text NOT NULL</c>, <c>employee_id uuid</c>,
/// <c>username_attempt citext</c>, <c>ip_address inet</c>, <c>machine_name text</c>,
/// <c>details jsonb</c>.
/// </para>
///
/// <para>
/// <b>Root scope <c>tenant_id = NULL</c> yazır və bu QƏSDƏNDİR.</b> Sütun nullable-dır və
/// vendor-tier hadisəsi (cross-tenant diaqnostika) heç bir kirayəçiyə aid deyil. Hadisəni
/// ATMAQ isə pisin pisi olardı: təhlükəsizlik telemetriyasında boşluq hücumun ən çox
/// gizlənə biləcəyi yerdir.
/// </para>
/// </summary>
public sealed class SupabaseSecurityEventRecorder : TenantScopedRepositoryBase, ISecurityEventRecorder
{
    /// <summary>
    /// Hadisə yazısı. <c>occurred_at</c> SERVER saatı ilə doldurulur (<c>DEFAULT now()</c>) —
    /// iş masasının saatı ilə YOX: anti-fraud sistemi məhz saat oğurluğuna qarşıdır və
    /// forensika sətrinin vaxtı terminaldan asılı ola bilməz.
    /// </summary>
    public const string InsertSql = @"
        INSERT INTO kompasos.security_events
            (tenant_id, event_type, employee_id, username_attempt, ip_address, machine_name, details)
        VALUES
            (@tenantId, @eventType, @employeeId, @usernameAttempt::citext, @ip::inet, @machineName, @details)";

    /// <summary>Cədvəlin varlığı — bir dəfə yoxlanılır, nəticə cache-lənir.</summary>
    public const string TableProbeSql =
        @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                          WHERE table_schema='kompasos' AND table_name='security_events')";

    /// <summary>
    /// <c>details</c> sözlüyündən çıxarılan «birinci dərəcəli» açarlar — cədvəlin ayrıca
    /// sütunlarına yazılır ki, forensika sorğusu JSON açmadan süzə bilsin. Qalan açarlar
    /// <c>details</c> jsonb-də olduğu kimi qalır (heç nə itmir).
    /// </summary>
    public const string KeyEmployeeId = "employee_id";
    public const string KeyUsernameAttempt = "username_attempt";
    public const string KeyIpAddress = "ip_address";
    public const string KeyMachineName = "machine_name";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseSecurityEventRecorder> _log;

    // volatile: yoxlama nəticəsi bir dəfə yazılır, çoxlu oxucudan görünməlidir.
    // Kilid QƏSDƏN yoxdur — ən pis hal iki paralel probe sorğusudur, yarış nəticəsi eynidir
    // (CLAUDE.md konkurrensiya qeydi: ad-hoc lock-lardan qaçılır).
    private volatile bool _tableMissingLogged;
    private volatile object? _tableExists;

    public SupabaseSecurityEventRecorder(
        IConfigManager config,
        ILogger<SupabaseSecurityEventRecorder> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task RecordAsync(
        TenantScope tenantScope,
        string eventType,
        IReadOnlyDictionary<string, object?> details,
        CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) return;            // port müqaviləsi: heç vaxt atmır
        if (string.IsNullOrWhiteSpace(eventType))
        {
            _log.LogError("SECURITY_EVENT_NO_TYPE — boş event_type yazıla bilməz, sətir atıldı.");
            return;
        }

        try
        {
            var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(cancellationToken).ConfigureAwait(false);
            if (src is null)
            {
                _log.LogError(
                    "SECURITY_EVENT_NO_DSN type={Type} — Postgres bağlantısı yoxdur, hadisə yazılmadı.",
                    eventType);
                return;
            }

            await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
            if (!await TableExistsAsync(session.Connection, cancellationToken).ConfigureAwait(false))
                return;

            var payload = details is null
                ? new Dictionary<string, object?>()
                : new Dictionary<string, object?>(details, StringComparer.Ordinal);

            await using var cmd = new NpgsqlCommand(InsertSql, session.Connection);
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            cmd.Parameters.Add("@eventType", NpgsqlDbType.Text).Value = eventType;
            cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value =
                (object?)TakeGuid(payload, KeyEmployeeId) ?? DBNull.Value;
            cmd.Parameters.Add("@usernameAttempt", NpgsqlDbType.Text).Value =
                (object?)TakeString(payload, KeyUsernameAttempt) ?? DBNull.Value;
            cmd.Parameters.Add("@ip", NpgsqlDbType.Text).Value =
                (object?)TakeString(payload, KeyIpAddress) ?? DBNull.Value;
            // Terminal adı: çağıran açıq göndərməyibsə host adı yazılır — forensikada
            // «hansı kassada baş verdi» sualı ən çox verilən ikinci sualdır.
            cmd.Parameters.Add("@machineName", NpgsqlDbType.Text).Value =
                (object?)(TakeString(payload, KeyMachineName) ?? Environment.MachineName) ?? DBNull.Value;
            cmd.Parameters.Add("@details", NpgsqlDbType.Jsonb).Value = SerializeDetails(payload);

            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;   // ləğv istifadəçinin/host-un qərarıdır, «uğursuz yazı» deyil
        }
        catch (Exception ex)
        {
            // FAIL-SOFT: çağıran əməliyyat davam edir. Sükut YOX — sətir app.log-a düşür.
            _log.LogError(ex, "SECURITY_EVENT_WRITE_FAILED type={Type} tenant={Tenant}",
                eventType, tenantScope.IsRoot ? "root" : tenantScope.TenantId.ToString());
        }
    }

    /// <summary>
    /// <c>details</c> jsonb-si. Serializasiya EDİLƏ BİLMƏYƏN dəyər sətrin tamamilə
    /// atılmasına səbəb olmamalıdır — belə hal üçün dəyər <c>ToString()</c>-ə düşür.
    /// </summary>
    internal static string SerializeDetails(IReadOnlyDictionary<string, object?> payload)
    {
        try
        {
            return JsonSerializer.Serialize(payload);
        }
        catch (Exception)
        {
            var safe = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var kv in payload) safe[kv.Key] = kv.Value?.ToString();
            return JsonSerializer.Serialize(safe);
        }
    }

    private static Guid? TakeGuid(Dictionary<string, object?> payload, string key)
    {
        if (!payload.TryGetValue(key, out var raw) || raw is null) return null;
        payload.Remove(key);
        return raw switch
        {
            Guid g => g,
            string s when Guid.TryParse(s, out var parsed) => parsed,
            _ => null,
        };
    }

    private static string? TakeString(Dictionary<string, object?> payload, string key)
    {
        if (!payload.TryGetValue(key, out var raw) || raw is null) return null;
        payload.Remove(key);
        var text = raw.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private async Task<bool> TableExistsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists is bool cached) return cached;

        await using var cmd = new NpgsqlCommand(TableProbeSql, conn);
        var exists = (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false)) is true;
        _tableExists = exists;

        if (!exists && !_tableMissingLogged)
        {
            _tableMissingLogged = true;
            // Bu port DDL YAZMIR (CLAUDE.md §7). Cədvəl yoxdursa bu, miqrasiya çatışmazlığıdır
            // və operator onu görməlidir — istisna atmırıq (fail-soft müqaviləsi), amma
            // CRITICAL səviyyəsi ilə eskalasiya edirik.
            _log.LogCritical(
                "SECURITY_EVENTS_TABLE_MISSING — kompasos.security_events cədvəli yoxdur. "
                + "Təhlükəsizlik hadisələri HEÇ YERƏ yazılmır; miqrasiyaları tətbiq edin.");
        }
        return exists;
    }
}

/// <summary>
/// Y-08 dəstəyi — <see cref="IFlagHolderCounter"/>-in Postgres implementasiyası.
///
/// <para>
/// <b>Niyə guard-ı qoşmaq tək başına kifayət etmirdi.</b> Portun yeganə implementasiyası
/// <see cref="InMemoryFlagHolderCounter"/> idi və qeyd olunmamış flag üçün <c>0</c>
/// qaytarırdı. Guard-ı real çağırış yollarına bağlayıb sayğacı in-memory saxlasaydıq, HƏR
/// deaktivasiya və HƏR geri alma «bütün kritik flaglar daşıyıcısız» xəbərdarlığı doğurardı —
/// yəni bildiriş auditoriyası qaydasının qadağan etdiyi hal: həqiqi xəbərdarlığı səs-küydə
/// itirmək. Ona görə sayğac canlı <c>kompasos.v_effective_permissions</c> view-undan oxunur.
/// </para>
///
/// <para>
/// <b>View seçilib, <c>position_permissions</c> yox:</b> view rol-defoltu ilə fərdi
/// override-i (<c>GRANT</c>/<c>DENY</c>) artıq birləşdirir — <see cref="IPermissionService"/>
/// də qərarını məhz oradan verir. İki ayrı hesablama məntiqi = iki ayrı cavab riski.
/// </para>
///
/// <para>
/// <b>FAIL-CLOSED:</b> DSN yoxdursa və ya sorğu çökürsə <c>0</c> qaytarılır («daşıyıcı
/// yoxdur» → xəbərdarlıq verilir), istisna atılmır. Səhv istiqamət qəsdən seçilib: artıq
/// xəbərdarlıq zərərsizdir, buraxılmış xəbərdarlıq isə mağazada iş dayandıra bilər.
/// </para>
/// </summary>
public sealed class SupabaseFlagHolderCounter : TenantScopedRepositoryBase, IFlagHolderCounter
{
    /// <summary>
    /// AKTİV daşıyıcı sayı. Üç şərtin hər biri məcburidir:
    /// <list type="bullet">
    ///   <item><c>p.is_granted</c> — DENY override-i daşıyıcı saymır;</item>
    ///   <item><c>e.is_active</c> — deaktiv hesab təsdiq verə bilməz (guard-ın bütün mənası budur);</item>
    ///   <item><c>e.data_anonymized_at IS NULL</c> — anonimləşdirilmiş keçmiş işçi sayılmır.</item>
    /// </list>
    /// Tenant filtri view-un öz <c>tenant_id</c> sütunundandır.
    /// </summary>
    public const string CountSql = @"
        SELECT COUNT(*)
          FROM kompasos.v_effective_permissions p
          JOIN kompasos.employees e ON e.id = p.user_id
         WHERE p.flag_code = @flag
           AND p.is_granted = TRUE
           AND e.is_active = TRUE
           AND e.data_anonymized_at IS NULL
           AND (@tenantId::uuid IS NULL OR p.tenant_id = @tenantId)";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseFlagHolderCounter> _log;

    public SupabaseFlagHolderCounter(IConfigManager config, ILogger<SupabaseFlagHolderCounter> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<int> CountActiveWithFlagAsync(
        TenantScope tenantScope, string flagCode, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        if (string.IsNullOrWhiteSpace(flagCode)) return 0;

        try
        {
            var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(cancellationToken).ConfigureAwait(false);
            if (src is null)
            {
                _log.LogWarning(
                    "FLAG_HOLDER_COUNT_NO_DSN flag={Flag} — fail-closed 0 qaytarılır (xəbərdarlıq veriləcək).",
                    flagCode);
                return 0;
            }

            await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand(CountSql, session.Connection);
            cmd.Parameters.Add("@flag", NpgsqlDbType.Text).Value = flagCode;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

            var scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return scalar is long count ? (int)Math.Min(count, int.MaxValue) : 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.LogError(ex,
                "FLAG_HOLDER_COUNT_FAILED flag={Flag} — fail-closed 0 qaytarılır (xəbərdarlıq veriləcək).",
                flagCode);
            return 0;
        }
    }
}
