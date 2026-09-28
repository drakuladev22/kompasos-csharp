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
///
/// <para>
/// <b>FAZA 6 / K-01 — SXEM SÜRÜŞMƏSİ DÜZƏLDİLDİ.</b> INSERT əvvəl
/// <c>(action, subject_id, tenant_id)</c> yazırdı; canlı sxemdə (schema-snapshot.json)
/// <c>subject_id</c> ADLI SÜTUN YOXDUR. Nəticə: HƏR audit yazısı Postgres <c>42703</c>
/// ilə düşürdü və bu sinif istisnanı QƏSDƏN yuxarı buraxdığı üçün onu çağıran hər
/// use case (icazə dəyişikliyi, DB switch, manual override) geri qayıdırdı — yəni
/// CLAUDE.md-nin «hər manual override, DB switch və etiraz qərarı dəyişməz audit
/// jurnalına yazılır» qırmızı xətti həm audit, həm də əməliyyat tərəfindən pozulurdu.
/// </para>
///
/// <para>
/// Təsdiqlənmiş canlı sxem (<c>kompasos.audit_logs</c>, 16 sütun):
/// <code>
///   id bigint NOT NULL DEFAULT nextval(...)      -- PK
///   tenant_id      uuid NULL
///   occurred_at    timestamptz NOT NULL DEFAULT now()   -- server saatı, klient göndərmir
///   actor_id       uuid NULL
///   actor_role     text NULL
///   action         text NOT NULL
///   entity_type    text NOT NULL          -- ⚠ NOT NULL, DEFAULT YOXDUR
///   entity_id      uuid NULL
///   before_state / after_state  jsonb NULL
///   reason / correlation_id / ip_address / machine_name / app_version  NULL
///   sync_status    kompasos.sync_status NOT NULL DEFAULT 'SYNCED'
/// </code>
/// </para>
///
/// <para>
/// <b><c>subjectId</c> niyə <c>actor_id</c>-yə düşür, <c>entity_id</c>-yə YOX.</b> Bütün
/// çağırış yerləri (<c>UserManagementUseCase:86</c> — <c>actor.Id</c>,
/// <c>BackupAccessUseCase:83</c> — <c>actor.Id</c>, <c>ErpConnectionUseCase:106</c> —
/// <c>actorId</c>, <c>PinAuthUseCase:149</c> — autentifikasiya olunan işçi) portun
/// <c>subjectId</c> parametrinə ƏMƏLİYYATI EDƏNİ ötürür, əməliyyatın hədəfini yox.
/// Dəyəri <c>entity_id</c>-yə yazsaydıq audit sətri «kim etdi» sualına heç vaxt cavab
/// verməzdi və üstəlik hədəfi SƏHV göstərərdi. <c>entity_id</c> NULL qalır — port
/// müqaviləsi hədəfi daşımır və uydurma dəyər immutable sətirdə düzəldilə bilməz.
/// <b>Yenilənib 2026-09-27:</b> hədəfi bilən çağıran (rol icazəsi dəyişikliyi) indi
/// detallı overload ilə <c>entity_id</c> + <c>reason</c> ötürür; qısa imzada ikisi də NULL qalır.
/// </para>
///
/// <para>
/// <b><c>entity_type</c> necə doldurulur.</b> Sütun NOT NULL-dur və DEFAULT-u yoxdur, ona
/// görə dəyər MƏCBURİDİR. Layihədəki bütün action sabitləri <c>&lt;entity&gt;.&lt;fel&gt;.&lt;detal&gt;</c>
/// formasındadır (<c>employee.created</c>, <c>erp.server.added</c>, <c>db_switch.started</c>) —
/// birinci seqment məhz varlıq növüdür və <see cref="EntityTypeFromAction"/> onu determinist
/// çıxarır. Nöqtəsiz action üçün action-ın özü yazılır: heç nə uydurulmur, məlumat itmir.
/// </para>
/// </summary>
public sealed class SupabaseAuditLog : IAuditLog
{
    /// <summary>
    /// Yeganə yazı sorğusu — APPEND-ONLY. Test bunu kilidləyir (cədvəl + sütun adları,
    /// <c>occurred_at</c>-ın server saatı olması, <c>subject_id</c>-nin geri qayıtmaması).
    /// <para>
    /// <c>occurred_at</c> qəsdən göndərilmir: DB tərəfdəki <c>enforce_server_created_at</c>
    /// trigger-i və sütun DEFAULT-u server saatını qoyur — klient saatı manipulyasiya edilə
    /// bilər (CLAUDE.md: cərimə hesablaması VERİFİKASİYA OLUNMUŞ vaxta bağlıdır).
    /// </para>
    /// </summary>
    public const string InsertSql =
        "INSERT INTO kompasos.audit_logs (action, entity_type, actor_id, tenant_id, entity_id, reason) " +
        "VALUES (@a, @et, @actor, @t, @entity, @reason)";

    /// <summary>
    /// <c>entity_type</c> (NOT NULL) üçün determinist dəyər — action sətrinin birinci
    /// nöqtə-seqmenti. Public-dir ki, test «uydurma sabit yazılmır» invariantını yoxlaya bilsin.
    /// </summary>
    public static string EntityTypeFromAction(string action)
    {
        if (string.IsNullOrWhiteSpace(action))
            throw new ArgumentException("Audit sətri üçün `action` boş ola bilməz.", nameof(action));
        var trimmed = action.Trim();
        var dot = trimmed.IndexOf('.');
        return dot > 0 ? trimmed[..dot] : trimmed;
    }

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAuditLog> _log;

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
    public Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope, CancellationToken cancellationToken = default) =>
        WriteAsync(action, subjectId, tenantScope, entityId: null, reason: null, cancellationToken);

    /// <summary>
    /// Detallı INSERT — <c>entity_id</c> (hədəf) və <c>reason</c> (nə dəyişdi). Qısa imza da
    /// buraya düşür, yəni YEGANƏ yazı yolu budur: iki ayrı INSERT saxlasaydıq, sütun dəsti
    /// dəyişəndə biri sükutla köhnələrdi.
    /// </summary>
    public async Task WriteAsync(string action, Guid? subjectId, TenantScope tenantScope,
        Guid? entityId, string? reason, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
        {
            // Senior review #32 fix: Bootstrap-da audit yalnız Serilog-a düşür (DB yoxdur).
            // Əvvəllər INFORMATION səviyyəsi idi — istifadəçi hətta audit gap-i görmürdü.
            // İndi WARNING + explicit gap marker ki, compliance report-larda göründüsün.
            _log.LogWarning("AUDIT_GAP_BOOTSTRAP: {Action} → {Subject} tenant={Tenant} — DB yoxdur, event yalnız Serilog-da",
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
        await using var cmd = new NpgsqlCommand(InsertSql, conn);
        cmd.Parameters.Add("@a", NpgsqlTypes.NpgsqlDbType.Text).Value = action;
        cmd.Parameters.Add("@et", NpgsqlTypes.NpgsqlDbType.Text).Value = EntityTypeFromAction(action);
        cmd.Parameters.Add("@actor", NpgsqlTypes.NpgsqlDbType.Uuid).Value = (object?)subjectId ?? DBNull.Value;
        cmd.Parameters.Add("@t", NpgsqlTypes.NpgsqlDbType.Uuid).Value = tenantValue;
        cmd.Parameters.Add("@entity", NpgsqlTypes.NpgsqlDbType.Uuid).Value = (object?)entityId ?? DBNull.Value;
        cmd.Parameters.Add("@reason", NpgsqlTypes.NpgsqlDbType.Text).Value =
            string.IsNullOrWhiteSpace(reason) ? DBNull.Value : reason;

        try
        {
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedColumn
                                                       or PostgresErrorCodes.UndefinedTable)
        {
            // Sxem dreyfi audit izini görünməz şəkildə öldürməməlidir — səbəb mesajda
            // ADLA yazılır ki, növbəti dəfə `42703` sirr olaraq qalmasın.
            throw new InvalidOperationException(
                "`kompasos.audit_logs` gözlənilən sütun dəstinə (action, entity_type, actor_id, tenant_id, entity_id, reason) "
                + "malik deyil və ya cədvəl yoxdur — sxem gözlənilən versiyada deyil. Audit-siz əməliyyat qadağandır.", ex);
        }
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        return src;
    }
}
