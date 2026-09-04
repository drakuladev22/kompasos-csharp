using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Announcements;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC Faza 8 — <see cref="IAnnouncementRepository"/> → <c>kompasos.announcements</c> +
/// <c>kompasos.announcement_targets</c>.
/// <para>
/// Kiosk «Elanlar» kartı <c>AnnouncementUseCase.ListVisibleAsync</c> vasitəsilə bu adapterdən
/// qidalanır.
/// </para>
/// <para>
/// <b>Hədəf mağazalar ARRAY alt-sorğusu ilə gəlir, ayrıca sorğu ilə YOX:</b> hər elan üçün
/// bir <c>SELECT ... FROM announcement_targets</c> göndərmək klassik N+1 olardı — 20 elan
/// üçün 21 gediş-gəliş. Alt-sorğu <c>idx_announcement_targets_store</c> üzərində işləyir və
/// nəticə bir sətirdə qayıdır.
/// </para>
/// <para>
/// <b>Store-scoping HƏM SQL-də, HƏM domendə tətbiq olunur</b> (defense-in-depth):
/// <see cref="Announcement.VisibleToStore"/> use case qatında yenidən yoxlanılır. SQL şərti
/// isə SİLİNMİR — onsuz bütün tenant elanları şəbəkədən keçərdi və başqa filialın elanı
/// (məsələn «X mağazasında inventarizasiya») qısa müddət də olsa yaddaşa düşərdi.
/// </para>
/// </summary>
public sealed class SupabaseAnnouncementRepository : TenantScopedRepositoryBase, IAnnouncementRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseAnnouncementRepository> _log;

    public SupabaseAnnouncementRepository(IConfigManager config, ILogger<SupabaseAnnouncementRepository> log)
    {
        _config = config;
        _log = log;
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

    /// <summary><c>ARRAY(...)</c> boş nəticədə boş massiv qaytarır (NULL yox) — <c>COALESCE</c>
    /// lazım deyil və oxu tərəfində null-yoxlaması yaranmır.</summary>
    private const string SelectColumnsPrefix = @"
        SELECT a.id, a.tenant_id, a.created_by, a.title_az, a.message, a.scope,
               a.is_active, a.deactivated_at, a.deactivated_by, a.created_at, a.updated_at,
               ARRAY(SELECT tg.store_id
                       FROM kompasos.announcement_targets tg
                      WHERE tg.announcement_id = a.id
                      ORDER BY tg.store_id) AS target_store_ids,
               ";

    private const string SelectColumnsSuffix = @"
        FROM kompasos.announcements a";

    /// <summary>
    /// Sütunlar YOXDURSA onların yerinə <c>NULL::date</c> seçilir — siyahıdan ÇIXARILMIR.
    /// <b>Səbəb <see cref="ReadAnnouncement"/>-dur:</b> həmin metod ORDİNAL-bağlıdır
    /// (<c>r.GetGuid(0)</c> … <c>12</c>/<c>13</c>) və sütun sadəcə atılsaydı ordinal sıra
    /// sürüşərdi. İki variant YALNIZ bu ifadə ilə fərqlənir
    /// (<c>SupabaseFineRepository.AttendanceColumn*Expr</c> ilə eyni naxış).
    /// </summary>
    internal const string DateRangePresentExpr = "a.starts_on, a.ends_on";
    internal const string DateRangeMissingExpr = "NULL::date AS starts_on, NULL::date AS ends_on";

    internal static string SelectColumnsFor(bool hasDateRange) =>
        SelectColumnsPrefix
        + (hasDateRange ? DateRangePresentExpr : DateRangeMissingExpr)
        + SelectColumnsSuffix;

    /// <summary>
    /// «Bu gün görünən» tarix şərti — HƏR İKİ UC DAXİLDİR, <c>NULL</c> = həddsiz
    /// (<c>installer/migrations/002-announcement-date-range.sql</c> semantikası və aqreqatdakı
    /// <c>Announcement.IsWithinDateRange</c> ilə eyni qayda; iki qat zidd nəticə verməməlidir).
    /// </summary>
    private const string DateRangePredicate = @"
          AND (a.starts_on IS NULL OR a.starts_on <= @today)
          AND (a.ends_on   IS NULL OR a.ends_on   >= @today)";

    /// <summary>Kiosk «Elanlar» kartının sorğusu — forması testlə kilidlənir (tenant süzgəci,
    /// görünmə pəncərəsi, store-scoping və hədəflərin N+1-siz oxunması).</summary>
    internal static string ListActiveSqlFor(bool hasDateRange) =>
        SelectColumnsFor(hasDateRange) + @"
        WHERE a.is_active
          AND (@t::uuid IS NULL OR a.tenant_id = @t)
          AND (@days <= 0 OR a.created_at + make_interval(days => @days) > @now)
          AND (a.scope = 'ALL'
               OR (@store::uuid IS NOT NULL
                   AND EXISTS (SELECT 1
                                 FROM kompasos.announcement_targets tf
                                WHERE tf.announcement_id = a.id
                                  AND tf.store_id = @store)))"
        + (hasDateRange ? DateRangePredicate : string.Empty) + @"
        ORDER BY a.created_at DESC";

    /// <summary>
    /// İdarəetmə siyahısı — geri çəkilmiş elanlar DA daxildir (fiziki DELETE yoxdur, ona görə
    /// «yoxa çıxdı» görüntüsü yaranmamalıdır). Görünmə pəncərəsi TƏTBİQ EDİLMİR: müəllif öz
    /// köhnə elanını axtara bilməlidir. <c>@limit</c> ilə tavan qoyulur.
    /// </summary>
    internal static string ListForManagementSqlFor(bool hasDateRange) =>
        SelectColumnsFor(hasDateRange) + @"
        WHERE (@t::uuid IS NULL OR a.tenant_id = @t)
        ORDER BY a.created_at DESC
        LIMIT @limit";

    public async Task<Announcement?> GetByIdAsync(
        Guid tenantId, Guid announcementId, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        var hasDateRange = await EnsureDateRangeProbeAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            SelectColumnsFor(hasDateRange) + " WHERE a.id = @id AND (@t::uuid IS NULL OR a.tenant_id = @t)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = announcementId;
        AddTenant(cmd, scope);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadAnnouncement(r) : null;
    }

    /// <summary>
    /// <c>starts_on</c> sütununun mövcudluğu — açılışdan sonra BİR DƏFƏ soruşulur və keşlənir
    /// (<c>SupabaseFineRepository.EnsureSchemaAsync</c> ilə eyni naxış: <c>Volatile</c>
    /// <c>int</c>, çünki <c>bool?</c> atomik yazılmır).
    /// <para>
    /// <b>Yalnız <c>starts_on</c> soruşulur:</b> hər iki sütun eyni miqrasiya faylının eyni
    /// tranzaksiyasında yaranır — birini yoxlamaq kifayətdir və ikinci şərt sorğunu
    /// mürəkkəbləşdirməkdən başqa iş görməzdi.
    /// </para>
    /// </summary>
    private async Task<bool> EnsureDateRangeProbeAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var cached = Volatile.Read(ref _dateRangeProbe);
        if (cached != ProbeUnknown) return cached == ProbeWithDateRange;

        await using var cmd = new NpgsqlCommand("SELECT " + DateRangeColumnExistsSql, conn);
        var has = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        Volatile.Write(ref _dateRangeProbe, has ? ProbeWithDateRange : ProbeWithoutDateRange);
        return has;
    }

    private const int ProbeUnknown = 0;
    private const int ProbeWithDateRange = 1;
    private const int ProbeWithoutDateRange = 2;
    private int _dateRangeProbe = ProbeUnknown;

    /// <summary>Sxem sualının TƏK mənbəyi.</summary>
    internal const string DateRangeColumnExistsSql =
        @"EXISTS (SELECT 1 FROM information_schema.columns
                   WHERE table_schema = 'kompasos' AND table_name = 'announcements'
                     AND column_name  = 'starts_on')";

    /// <summary>
    /// <inheritdoc cref="IAnnouncementRepository.SupportsDateRangeAsync"/>
    /// <para>
    /// Bağlantı konfiqurasiya olunmayıbsa <c>false</c> QAYTARILMIR — bu, «miqrasiya icra
    /// edilməyib» kimi oxunardı, halbuki səbəb tamam başqadır. Fail-loud.
    /// </para>
    /// </summary>
    public async Task<bool> SupportsDateRangeAsync(CancellationToken ct = default)
    {
        var cached = Volatile.Read(ref _dateRangeProbe);
        if (cached != ProbeUnknown) return cached == ProbeWithDateRange;

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — elan sxemi yoxlana bilmədi.");

        await using var conn = await src.OpenConnectionAsync(ct).ConfigureAwait(false);
        return await EnsureDateRangeProbeAsync(conn, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Announcement>> ListForManagementAsync(
        Guid tenantId, int limit, CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — elanlar oxuna bilmədi.");

        var list = new List<Announcement>();
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        var hasDateRange = await EnsureDateRangeProbeAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListForManagementSqlFor(hasDateRange), session.Connection);
        AddTenant(cmd, scope);
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = limit <= 0 ? 100 : limit;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadAnnouncement(r));
        return list;
    }

    /// <summary>
    /// Aktiv + görünmə pəncərəsində + işçinin mağazasına aid elanlar
    /// (<c>idx_announcements_active</c> qismən indeksinin forması).
    /// <para>
    /// <b><c>visibilityDays &lt;= 0</c> → sərhədsiz</b>, aqreqatdakı
    /// <see cref="Announcement.IsWithinVisibilityWindow"/> ilə EYNİ qayda: Root həddi sıfırlasa
    /// sistem elanları tamamilə gizlətməməlidir. Şərt SQL-də də belə yazılıb ki, iki qat
    /// bir-birinə zidd nəticə verməsin.
    /// </para>
    /// <para>
    /// <b><c>storeId = null</c> (mərkəz ofis / mağazaya bağlanmamış terminal):</b>
    /// <c>STORE_LIST</c> elanları GİZLƏNİR, <c>ALL</c> yenə görünür — aqreqatın
    /// <see cref="Announcement.VisibleToStore"/> qaydası ilə eyni.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<Announcement>> ListActiveAsync(
        Guid tenantId, Guid? storeId, DateTimeOffset now, int visibilityDays,
        CancellationToken ct = default)
    {
        var scope = Wave3ScopeHelper.ToScope(tenantId);
        AssertTenantScope(scope);

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            // Boş siyahı «aktiv elan yoxdur» kimi oxunardı — halbuki elan bayram qrafiki və ya
            // təhlükəsizlik xəbərdarlığı ola bilər. Kart istisnanı tutub səbəbi göstərir.
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — elanlar oxuna bilmədi.");

        var list = new List<Announcement>();
        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        var hasDateRange = await EnsureDateRangeProbeAsync(session.Connection, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListActiveSqlFor(hasDateRange), session.Connection);
        AddTenant(cmd, scope);
        cmd.Parameters.Add("@days", NpgsqlDbType.Integer).Value = visibilityDays;
        cmd.Parameters.Add("@now", NpgsqlDbType.TimestampTz).Value = now;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = (object?)storeId ?? DBNull.Value;
        // «Bu gün» SERVER vaxtından gəlir (`now` parametri), terminalın lokal saatından yox —
        // saatı sürüşmüş kioskda bayram elanı bir gün tez/gec görünərdi.
        if (hasDateRange)
            cmd.Parameters.Add("@today", NpgsqlDbType.Date).Value =
                DateOnly.FromDateTime(now.UtcDateTime);

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(ReadAnnouncement(r));
        return list;
    }

    /// <summary>
    /// Elan + hədəf sətirləri BİR tranzaksiyada. Ayrı-ayrı yazılsaydı aradakı çökmə
    /// <c>STORE_LIST</c> elanını HƏDƏFSİZ qoyardı — yəni onu heç kim görməzdi, halbuki
    /// müəllif «göndərildi» cavabını almışdı.
    /// <para>
    /// Hədəflər <c>DELETE</c> + <c>INSERT</c> ilə tam əvəzlənir: hədəf siyahısı çoxluqdur,
    /// fərqli yenilənməsi (hansı silindi/əlavə olundu) bu aqreqat üçün mənasızdır.
    /// </para>
    /// </summary>
    public async Task SaveAsync(Announcement announcement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(announcement);
        var scope = Wave3ScopeHelper.ToScope(announcement.TenantId);
        AssertTenantScope(scope);
        AssertTenantMatch(scope, announcement.TenantId, "announcement.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — elan yazıla bilmədi.");

        await using var session = await src.OpenScopedAsync(scope, ct).ConfigureAwait(false);
        var hasDateRange = await EnsureDateRangeProbeAsync(session.Connection, ct).ConfigureAwait(false);

        // Tarixi olan elanı sütunsuz bazaya yazmaq CƏHDİ burada dayandırılır. Use case bunu
        // əvvəlcədən yoxlayır (`DateRangeNotSupported`); bu, portun öz müdafiə qatıdır —
        // başqa çağırış yolu yaransa da tarix SÜKUTLA itməməlidir.
        if (!hasDateRange && (announcement.StartsOn is not null || announcement.EndsOn is not null))
            throw new NotSupportedException(
                "Elan tarix aralığı ilə yaradılıb, lakin bazada «starts_on/ends_on» sütunları yoxdur — " +
                "installer/migrations/002-announcement-date-range.sql icra edilməyib.");

        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var head = new NpgsqlCommand(SaveHeadSqlFor(hasDateRange), session.Connection, tx))
        {
            head.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = announcement.Id;
            head.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = announcement.TenantId;
            head.Parameters.Add("@by", NpgsqlDbType.Uuid).Value = announcement.CreatedBy;
            head.Parameters.Add("@title", NpgsqlDbType.Text).Value = announcement.TitleAz;
            head.Parameters.Add("@msg", NpgsqlDbType.Text).Value = announcement.Message;
            head.Parameters.Add("@scope", NpgsqlDbType.Text).Value = ScopeToDb(announcement.Scope);
            head.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = announcement.IsActive;
            head.Parameters.Add("@deactivatedAt", NpgsqlDbType.TimestampTz).Value =
                (object?)announcement.DeactivatedAt ?? DBNull.Value;
            head.Parameters.Add("@deactivatedBy", NpgsqlDbType.Uuid).Value =
                (object?)announcement.DeactivatedBy ?? DBNull.Value;
            head.Parameters.Add("@createdAt", NpgsqlDbType.TimestampTz).Value = announcement.CreatedAt;
            head.Parameters.Add("@updatedAt", NpgsqlDbType.TimestampTz).Value = announcement.UpdatedAt;
            if (hasDateRange)
            {
                head.Parameters.Add("@startsOn", NpgsqlDbType.Date).Value =
                    (object?)announcement.StartsOn ?? DBNull.Value;
                head.Parameters.Add("@endsOn", NpgsqlDbType.Date).Value =
                    (object?)announcement.EndsOn ?? DBNull.Value;
            }
            await head.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var clear = new NpgsqlCommand(
            "DELETE FROM kompasos.announcement_targets WHERE announcement_id = @id",
            session.Connection, tx))
        {
            clear.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = announcement.Id;
            await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (announcement.TargetStoreIds.Count > 0)
        {
            // `unnest` — hədəflər TƏK sorğuda yazılır; mağaza başına ayrı INSERT N+1 olardı.
            await using var targets = new NpgsqlCommand(@"
                INSERT INTO kompasos.announcement_targets (tenant_id, announcement_id, store_id)
                SELECT @t, @id, s FROM unnest(@stores::uuid[]) AS s
                ON CONFLICT (announcement_id, store_id) DO NOTHING",
                session.Connection, tx);
            targets.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = announcement.TenantId;
            targets.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = announcement.Id;
            targets.Parameters.Add("@stores", NpgsqlDbType.Array | NpgsqlDbType.Uuid).Value =
                announcement.TargetStoreIds.ToArray();
            await targets.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Baş sətrin yazısı. Oxu yolundan FƏRQLİ olaraq burada sütunlar sadəcə SİYAHIDAN
    /// ÇIXARILIR (<c>NULL</c> yazılmır): <c>INSERT</c>-də ordinal problemi yoxdur, parametrlər
    /// adla bağlanır (<c>SupabaseFineRepository.SaveColumns*</c> ilə eyni bölgü).
    /// </summary>
    private static string SaveHeadSqlFor(bool hasDateRange) => @"
            INSERT INTO kompasos.announcements
                (id, tenant_id, created_by, title_az, message, scope,
                 is_active, deactivated_at, deactivated_by, created_at, updated_at"
        + (hasDateRange ? ", starts_on, ends_on" : string.Empty) + @")
            VALUES
                (@id, @t, @by, @title, @msg, @scope,
                 @active, @deactivatedAt, @deactivatedBy, @createdAt, @updatedAt"
        + (hasDateRange ? ", @startsOn, @endsOn" : string.Empty) + @")
            ON CONFLICT (id) DO UPDATE SET
                title_az       = EXCLUDED.title_az,
                message        = EXCLUDED.message,
                scope          = EXCLUDED.scope,
                is_active      = EXCLUDED.is_active,
                deactivated_at = EXCLUDED.deactivated_at,
                deactivated_by = EXCLUDED.deactivated_by,
                updated_at     = EXCLUDED.updated_at"
        + (hasDateRange ? @",
                starts_on      = EXCLUDED.starts_on,
                ends_on        = EXCLUDED.ends_on" : string.Empty);

    private static void AddTenant(NpgsqlCommand cmd, TenantScope scope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value =
            scope.IsRoot ? (object)DBNull.Value : scope.TenantId;

    private static Announcement ReadAnnouncement(NpgsqlDataReader r) =>
        Announcement.Reconstitute(
            announcementId: r.GetGuid(0),
            tenantId: r.GetGuid(1),
            createdBy: r.GetGuid(2),
            titleAz: r.GetString(3),
            message: r.GetString(4),
            scope: ScopeFromDb(r.GetString(5)),
            targetStoreIds: r.GetFieldValue<Guid[]>(11),
            createdAt: r.GetFieldValue<DateTimeOffset>(9).ToUniversalTime(),
            updatedAt: r.GetFieldValue<DateTimeOffset>(10).ToUniversalTime(),
            isActive: r.GetBoolean(6),
            deactivatedAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7).ToUniversalTime(),
            deactivatedBy: r.IsDBNull(8) ? null : r.GetGuid(8),
            // 12/13 — sütunlar yoxdursa sorğu `NULL::date` seçir, yəni ordinal sabit qalır.
            startsOn: r.IsDBNull(12) ? null : r.GetFieldValue<DateOnly>(12),
            endsOn: r.IsDBNull(13) ? null : r.GetFieldValue<DateOnly>(13));

    private static string ScopeToDb(AnnouncementScope s) => s switch
    {
        AnnouncementScope.All => "ALL",
        AnnouncementScope.StoreList => "STORE_LIST",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Naməlum elan əhatəsi."),
    };

    private static AnnouncementScope ScopeFromDb(string s) => s switch
    {
        "ALL" => AnnouncementScope.All,
        "STORE_LIST" => AnnouncementScope.StoreList,
        _ => throw new NotSupportedException($"Naməlum elan əhatəsi DB-dən gəldi: {s}"),
    };
}
