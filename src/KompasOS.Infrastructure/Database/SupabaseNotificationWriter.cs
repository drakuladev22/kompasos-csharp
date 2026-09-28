using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="INotificationWriter"/> — <c>kompasos.notifications</c>-a yazır; oxuyan tərəf
/// <see cref="SupabaseNotificationInbox"/>-dur.
///
/// <para>
/// <b>Toplu yazı TƏK sorğudur</b> (<c>INSERT … SELECT FROM employees</c>): elan 200 işçiyə
/// gedəndə 200 gediş-gəliş pooler-in 15 bağlantılıq limitini uzun müddət tutardı. Alıcı
/// siyahısı da SQL-də qurulur — client tərəfdə işçi siyahısını oxuyub geri yazmaq
/// <c>LIMIT 200</c>-lük kataloqda işçiləri sükutla düşürərdi.
/// </para>
///
/// <para>
/// <b>«Gündə bir dəfə» (<c>onceSince</c>) necə təkrarsız qalır:</b> proqram şəbəkədə bir
/// neçə kompüterdə eyni anda açılır və hər birinin gündəlik işçisi eyni ad gününü emal edir.
/// Tək <c>NOT EXISTS</c> iki kompüter eyni saniyədə yoxlayanda ikisini də buraxardı — ona görə
/// yazı tranzaksiyadadır və əvvəl eyni (tenant, kateqoriya, başlıq) üçün
/// <c>pg_advisory_xact_lock</c> tutulur: ikinci kompüter birincinin COMMIT-ini gözləyir və
/// onun sətrini görür. Unikal indeks seçilmədi: bildiriş cədvəli adi hadisələr üçün təkrar
/// başlığa İCAZƏ verməlidir (eyni adlı iki tapşırıq).
/// </para>
/// </summary>
public sealed class SupabaseNotificationWriter : TenantScopedRepositoryBase, INotificationWriter
{
    private readonly IConfigManager _config;

    public SupabaseNotificationWriter(IConfigManager config) => _config = config;

    /// <summary>
    /// Təkrar süzgəci — <c>@since</c> boşdursa heç nəyi kəsmir. <c>{0}</c> alıcı ifadəsidir
    /// (sabit sətirdən: <c>@recipient</c> və ya <c>e.id</c>; istifadəçi girişi DÜŞMÜR).
    /// </summary>
    private const string OnceSinceFilter = @"
           (@since::timestamptz IS NULL OR NOT EXISTS (
                SELECT 1 FROM kompasos.notifications n
                 WHERE n.tenant_id = @t
                   AND n.recipient_id = {0}
                   AND n.category = @category
                   AND n.title_az = @title
                   AND n.created_at >= @since))";

    internal static readonly string InsertOneSql = @"
        INSERT INTO kompasos.notifications (tenant_id, recipient_id, category, title_az, body_az, is_critical)
        SELECT @t, @recipient, @category, @title, @body, @critical
         WHERE " + OnceSinceFilter.Replace("{0}", "@recipient", StringComparison.Ordinal);

    /// <summary>
    /// Aktiv işçilərin hər birinə sətir. <c>@allStores</c> — filial süzgəci yoxdur (mağazası
    /// olmayan işçi də alır); əks halda yalnız <c>@stores</c>. Tenant süzgəci HƏMİŞƏ var.
    /// </summary>
    internal static readonly string InsertForActiveEmployeesSql = @"
        INSERT INTO kompasos.notifications (tenant_id, recipient_id, category, title_az, body_az, is_critical)
        SELECT @t, e.id, @category, @title, @body, @critical
          FROM kompasos.employees e
         WHERE e.tenant_id = @t
           AND e.is_active = TRUE
           AND (@allStores OR e.store_id = ANY(@stores))
           AND (@except::uuid IS NULL OR e.id <> @except)
           AND " + OnceSinceFilter.Replace("{0}", "e.id", StringComparison.Ordinal);

    /// <summary>
    /// Səlahiyyət sahiblərinə sətir — bax <see cref="INotificationWriter.WriteToPermissionHoldersAsync"/>.
    ///
    /// <para>
    /// <b>Səlahiyyət canlı görünüşdəndir</b> (<c>v_effective_permissions</c>: rol defoltu +
    /// müddəti bitməmiş fərdi GRANT/DENY) — <see cref="SupabasePermissionService"/> ilə EYNİ
    /// mənbə, yəni bildiriş alan adam həmin ekranı aça bilən adamdır.
    /// </para>
    /// <para>
    /// <b>Mağaza pilləsi</b> <c>enforce_anti_fraud_segregation</c> trigger-i ilə EYNİ tərifdir
    /// (sistem kodu, prioritet ≥ 4, <c>is_store_tier</c>) + kamera tipi: login həmin rolları
    /// öz filialına bağlayır (<c>StoreScope.SingleStore/ForStores</c>), kamera isə əlavə olaraq
    /// təyin olunduğu filialları görür (<c>camera_operator_store_assignment</c>).
    /// </para>
    /// <para>
    /// <b>Root (prioritet 0) alıcı deyil</b> — təchizatçı hesabıdır.
    /// </para>
    /// </summary>
    internal static readonly string InsertForPermissionHoldersSql = @"
        INSERT INTO kompasos.notifications (tenant_id, recipient_id, category, title_az, body_az, is_critical)
        SELECT @t, e.id, @category,
               replace(@title, @token, COALESCE(subj.full_name, @unknown)),
               replace(@body,  @token, COALESCE(subj.full_name, @unknown)),
               @critical
          FROM kompasos.employees e
          JOIN kompasos.positions p ON p.id = e.position_id
          JOIN kompasos.v_effective_permissions ep
            ON ep.user_id = e.id AND ep.flag_code = @flag AND ep.is_granted
          LEFT JOIN (SELECT s.store_id,
                            NULLIF(concat_ws(' ', s.first_name, s.last_name), '') AS full_name
                       FROM kompasos.employees s
                      WHERE s.id = @subject AND s.tenant_id = @t) subj ON TRUE
         WHERE e.tenant_id = @t
           AND e.is_active = TRUE
           AND p.priority > 0
           AND (@subject::uuid IS NULL OR e.id <> @subject)
           AND (
                NOT (p.is_store_tier OR p.is_camera_type OR p.priority >= 4
                     OR p.code IN ('MAGAZA_MENECERI', 'KAMERA_NEZARETCISI', 'SATICI'))
                OR e.store_id = COALESCE(@store::uuid, subj.store_id)
                OR EXISTS (SELECT 1 FROM kompasos.camera_operator_store_assignment a
                            WHERE a.operator_id = e.id
                              AND a.store_id = COALESCE(@store::uuid, subj.store_id)))
           AND " + OnceSinceFilter.Replace("{0}", "e.id", StringComparison.Ordinal);

    /// <summary>Ad tapılmasa (sahib silinib/anonimləşdirilib) mətndə qalan söz.</summary>
    internal const string UnknownSubjectName = "İşçi";

    private const string AdvisoryLockSql = "SELECT pg_advisory_xact_lock(hashtext(@key))";

    public async Task<int> WriteAsync(
        TenantScope tenantScope, Guid recipientId, NotificationContent content,
        CancellationToken ct = default, DateTimeOffset? onceSince = null)
    {
        AssertTenantScope(tenantScope);
        ArgumentNullException.ThrowIfNull(content);

        return await ExecuteAsync(tenantScope, content, onceSince, InsertOneSql, cmd =>
        {
            cmd.Parameters.Add("@recipient", NpgsqlDbType.Uuid).Value = recipientId;
        }, ct).ConfigureAwait(false);
    }

    public async Task<int> WriteToActiveEmployeesAsync(
        TenantScope tenantScope, IReadOnlyCollection<Guid>? storeIds, Guid? exceptEmployeeId,
        NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null)
    {
        AssertTenantScope(tenantScope);
        ArgumentNullException.ThrowIfNull(content);
        // Boş filial siyahısı «heç kim» deməkdir — «hamı»ya çevrilməməlidir.
        if (storeIds is { Count: 0 }) return 0;

        return await ExecuteAsync(tenantScope, content, onceSince, InsertForActiveEmployeesSql, cmd =>
        {
            cmd.Parameters.Add("@allStores", NpgsqlDbType.Boolean).Value = storeIds is null;
            cmd.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
                (storeIds ?? Array.Empty<Guid>()).ToArray();
            cmd.Parameters.Add("@except", NpgsqlDbType.Uuid).Value = (object?)exceptEmployeeId ?? DBNull.Value;
        }, ct).ConfigureAwait(false);
    }

    public async Task<int> WriteToPermissionHoldersAsync(
        TenantScope tenantScope, Permission permission, Guid? subjectEmployeeId, Guid? storeId,
        NotificationContent content, CancellationToken ct = default, DateTimeOffset? onceSince = null)
    {
        AssertTenantScope(tenantScope);
        ArgumentNullException.ThrowIfNull(content);

        return await ExecuteAsync(tenantScope, content, onceSince, InsertForPermissionHoldersSql, cmd =>
        {
            cmd.Parameters.Add("@flag", NpgsqlDbType.Text).Value = PermissionCatalog.DbKey(permission);
            cmd.Parameters.Add("@subject", NpgsqlDbType.Uuid).Value = (object?)subjectEmployeeId ?? DBNull.Value;
            cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;
            cmd.Parameters.Add("@token", NpgsqlDbType.Text).Value = NotificationContent.SubjectNameToken;
            cmd.Parameters.Add("@unknown", NpgsqlDbType.Text).Value = UnknownSubjectName;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ortaq icra: sessiya, məzmun parametrləri və (<paramref name="onceSince"/> varsa)
    /// tranzaksiya + məsləhət kilidi.
    /// </summary>
    private async Task<int> ExecuteAsync(
        TenantScope tenantScope, NotificationContent content, DateTimeOffset? onceSince,
        string sql, Action<NpgsqlCommand> bind, CancellationToken ct)
    {
        var src = await RequireSourceAsync(ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);

        // Kilid yalnız «gündə bir dəfə» yazısına lazımdır — adi hadisə bildirişi təkrar
        // yoxlamır, ona tranzaksiya açmaq əbəs gediş-gəliş olardı.
        await using var tx = onceSince is null
            ? null
            : await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        if (tx is not null)
        {
            await using var lockCmd = new NpgsqlCommand(AdvisoryLockSql, session.Connection, tx);
            lockCmd.Parameters.Add("@key", NpgsqlDbType.Text).Value =
                $"notify:{tenantScope.TenantId}:{content.Category}:{content.TitleAz}";
            await lockCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var cmd = new NpgsqlCommand(sql, session.Connection, tx);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@category", NpgsqlDbType.Text).Value = content.Category;
        cmd.Parameters.Add("@title", NpgsqlDbType.Text).Value = content.TitleAz;
        cmd.Parameters.Add("@body", NpgsqlDbType.Text).Value = content.BodyAz;
        cmd.Parameters.Add("@critical", NpgsqlDbType.Boolean).Value = content.IsCritical;
        cmd.Parameters.Add("@since", NpgsqlDbType.TimestampTz).Value =
            onceSince is DateTimeOffset since ? since.ToUniversalTime() : DBNull.Value;
        bind(cmd);

        var written = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (tx is not null) await tx.CommitAsync(ct).ConfigureAwait(false);
        return written;
    }

    private async Task<NpgsqlDataSource> RequireSourceAsync(CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — bildiriş yazıla bilmədi.");
        return src;
    }
}
