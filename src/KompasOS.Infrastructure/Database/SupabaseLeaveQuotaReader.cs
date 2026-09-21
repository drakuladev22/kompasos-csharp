using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Leaves;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// FAZA 6 / Y-24 + Y-25 — <see cref="ILeaveQuotaReader"/>-in Postgres portu.
///
/// <para>
/// Üç canlı cədvəldən oxuyur: <c>kompasos.leave_types</c> (<c>break_kind</c>),
/// <c>kompasos.daily_break_usage</c> (gündəlik sayğac) və <c>kompasos.leave_requests</c>
/// (aylıq cəm); qurşaq isə <c>kompasos.stores.timezone</c>-dan gəlir.
/// </para>
///
/// <para>
/// <b>Hamısı MÖVCUDDUR</b> — bu tapıntıda çatışmayan cədvəl deyil, KODdur: dörd Root
/// parametri (<c>LUNCH_BREAK_DAILY_COUNT</c>, <c>TEA_BREAK_DAILY_COUNT</c>,
/// <c>MONTHLY_LEAVE_MINUTES_LIMIT</c>) heç bir yerdən oxunmurdu, sayğac cədvəli isə
/// heç vaxt yazılmırdı.
/// </para>
/// </summary>
public sealed class SupabaseLeaveQuotaReader : TenantScopedRepositoryBase, ILeaveQuotaReader
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseLeaveQuotaReader> _log;

    public SupabaseLeaveQuotaReader(IConfigManager config, ILogger<SupabaseLeaveQuotaReader> log)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public const string SelectBreakKindSql = @"
        SELECT break_kind FROM kompasos.leave_types
         WHERE id = @typeId AND tenant_id = @tenantId";

    public const string SelectBreaksStartedSql = @"
        SELECT COALESCE(count_used, 0) FROM kompasos.daily_break_usage
         WHERE tenant_id = @tenantId AND employee_id = @employeeId
           AND usage_date = @usageDate AND break_type = @breakType";

    /// <summary>
    /// Sayğacın artırılması. <c>ON CONFLICT</c> açarı cədvəlin unikal düsturu ilə eynidir —
    /// paralel iki kiosk kliki halında ikinci INSERT sətri UPDATE-ə çevrilir və sayğac
    /// İTMİR (ayrı-ayrı SELECT+UPDATE ilə yazsaydıq, klassik oxu-yaz yarışı yaranardı).
    /// </summary>
    public const string UpsertBreakUsageSql = @"
        INSERT INTO kompasos.daily_break_usage
            (id, tenant_id, employee_id, usage_date, break_type, count_used, last_used_at)
        VALUES (gen_random_uuid(), @tenantId, @employeeId, @usageDate, @breakType, 1, @startedAt)
        ON CONFLICT (tenant_id, employee_id, usage_date, break_type) DO UPDATE SET
            count_used   = kompasos.daily_break_usage.count_used + 1,
            last_used_at = EXCLUDED.last_used_at";

    /// <summary>
    /// Ayın ŞƏXSİ İCAZƏ cəmi. <c>total_minutes</c> YALNIZ tamamlanmış (qayıdışı
    /// təsdiqlənmiş) sətirlərdə doludur — açıq icazə hələ «istifadə olunmuş» sayılmır,
    /// çünki müddəti məlum deyil. <c>COALESCE</c> boş ayda 0 verir.
    ///
    /// <para>
    /// <b>NAHAR VƏ ÇAY FASİLƏSİ BU CƏMƏ DAXİL DEYİL — iki ayrı məntiqdir.</b>
    /// </para>
    ///
    /// <para>
    /// <b>Nə sınmışdı:</b> sorğuda növ süzgəci YOX idi, yəni hər fasilə aylıq şəxsi icazə
    /// həddinə (<c>MONTHLY_LEAVE_MINUTES_LIMIT</c> = 240 dəq = 4 saat) yazılırdı. Bir
    /// nahar 60 dəqiqədir və ayda ~22 iş günü var: yalnız naharlar ~1320 dəqiqə edir.
    /// Nəticədə 4 saatlıq hədd ayın İKİNCİ günündə dolurdu və işçi bundan sonra hər
    /// fasilədə «aylıq hədd aşıldı» xəbərdarlığı alırdı — hədd faktiki olaraq mənasız idi.
    /// </para>
    ///
    /// <para>
    /// İki qayda AYRIDIR və ayrı qalmalıdır:
    /// <list type="bullet">
    ///   <item><b>Aylıq 4 saat</b> — şəxsi icazə (işdən şəxsi səbəblə çıxmaq).</item>
    ///   <item><b>Günlük nahar/çay</b> — öz müddəti, öz gündəlik sayı, öz soyuması
    ///         (<c>LUNCH_*</c> / <c>TEA_*</c> açarları). Şəxsi icazə hesabına yazılmır.</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// Süzgəc <c>leave_types.break_kind IS NULL</c> üzərindədir — həmin sütun kod tərəfdə
    /// də növün YEGANƏ mənbəyidir (<c>BreakKindExtensions.FromDbLabel</c>), yəni iki qat
    /// eyni faktı oxuyur. <c>LEFT JOIN</c>: növü silinmiş köhnə sətir şəxsi icazə sayılır
    /// (fail-closed — hədd işləməyə davam edir).
    /// </para>
    /// </summary>
    public const string SelectMonthlyUsedSql = @"
        SELECT COALESCE(SUM(r.total_minutes), 0)::int
          FROM kompasos.leave_requests r
          LEFT JOIN kompasos.leave_types t ON t.id = r.leave_type_id
         WHERE r.tenant_id = @tenantId
           AND r.employee_id = @employeeId
           AND r.total_minutes IS NOT NULL
           AND t.break_kind IS NULL
           AND r.requested_time >= @monthStart
           AND r.requested_time <  @monthEnd";

    public const string SelectStoreTimeZoneSql = @"
        SELECT timezone FROM kompasos.stores
         WHERE id = @storeId AND tenant_id = @tenantId";

    /// <summary>
    /// Sonuncu qayıdış anları — soyumanın başlanğıc nöqtələri: ümumi və hər fasilə növü
    /// üzrə ayrıca, BİR gediş-gəlişdə.
    ///
    /// <para>
    /// <c>COALESCE(actual_return_time, return_claimed_time)</c>: təsdiqlənmiş vaxt varsa o,
    /// yoxdursa işçinin «Mən Qayıtdım» anı. Yalnız təsdiqlənmişə baxsaydıq, kamera
    /// operatoru təsdiqi gecikdirəndə işçi əbədi soyumada qalardı — operatorun növbəsi
    /// işçinin cəzasına çevrilərdi.
    /// </para>
    /// <para>
    /// <c>FILTER (WHERE …)</c> növ üzrə ayırır. <c>LEFT JOIN</c> qəsdəndir: növü silinmiş
    /// və ya növsüz sətir ÜMUMİ sayğacdan düşməməlidir — o, hər halda bir çıxışdır.
    /// </para>
    /// <para>
    /// <c>lt.tenant_id = lr.tenant_id</c> şərti JOIN-in özündədir: kataloq sətri başqa
    /// tenant-a aid ola bilməz (tenant izolyasiyası birləşmə səviyyəsində).
    /// </para>
    /// </summary>
    public const string SelectLastLeaveEndsSql = @"
        SELECT MAX(COALESCE(lr.actual_return_time, lr.return_claimed_time))
                   AS any_end,
               MAX(COALESCE(lr.actual_return_time, lr.return_claimed_time))
                   FILTER (WHERE lt.break_kind = 'LUNCH') AS lunch_end,
               MAX(COALESCE(lr.actual_return_time, lr.return_claimed_time))
                   FILTER (WHERE lt.break_kind = 'TEA')   AS tea_end
          FROM kompasos.leave_requests lr
          LEFT JOIN kompasos.leave_types lt
                 ON lt.id = lr.leave_type_id
                AND lt.tenant_id = lr.tenant_id
         WHERE lr.tenant_id = @tenantId
           AND lr.employee_id = @employeeId
           AND COALESCE(lr.actual_return_time, lr.return_claimed_time) IS NOT NULL";

    public async Task<BreakKind> GetBreakKindAsync(
        TenantScope tenantScope, Guid leaveTypeId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectBreakKindSql, session.Connection);
        cmd.Parameters.Add("@typeId", NpgsqlDbType.Uuid).Value = leaveTypeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;

        var value = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        // Növ tapılmadı VƏ YA break_kind NULL — hər iki halda adi icazə növüdür.
        return value is null or DBNull ? BreakKind.None : BreakKindExtensions.FromDbLabel((string)value);
    }

    public async Task<int> GetBreaksStartedAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly usageDate, BreakKind kind,
        CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var label = kind.ToDbLabel();
        if (label is null) return 0;   // adi icazə sayğaca düşmür

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectBreaksStartedSql, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@usageDate", NpgsqlDbType.Date).Value = usageDate;
        cmd.Parameters.Add("@breakType", NpgsqlDbType.Text).Value = label;

        var value = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? 0 : Convert.ToInt32(value);
    }

    public async Task RecordBreakStartedAsync(
        TenantScope tenantScope, Guid employeeId, DateOnly usageDate, BreakKind kind,
        DateTimeOffset startedAt, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var label = kind.ToDbLabel();
        if (label is null) return;

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpsertBreakUsageSql, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@usageDate", NpgsqlDbType.Date).Value = usageDate;
        cmd.Parameters.Add("@breakType", NpgsqlDbType.Text).Value = label;
        cmd.Parameters.Add("@startedAt", NpgsqlDbType.TimestampTz).Value = startedAt;

        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<BreakCooldownWindows> GetLastLeaveEndsAsync(
        TenantScope tenantScope, Guid employeeId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectLastLeaveEndsSql, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        // Aqreqat sorğu HƏMİŞƏ bir sətir verir; sətir yoxdursa (gözlənilməz) hamısı null.
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return new BreakCooldownWindows(null, null, null);

        return new BreakCooldownWindows(
            ReadUtc(reader, 0), ReadUtc(reader, 1), ReadUtc(reader, 2));
    }

    /// <summary>
    /// <c>timestamptz</c> sütununu UTC-yə normallaşdırır. Domen yalnız UTC ilə işləyir
    /// (CLAUDE.md §4 «Vaxt»), ona görə ofset açıq şəkildə sıfırlanır.
    /// </summary>
    private static DateTimeOffset? ReadUtc(NpgsqlDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return null;
        var value = reader.GetValue(ordinal);
        return value is DateTimeOffset dto
            ? dto.ToUniversalTime()
            : new DateTimeOffset(DateTime.SpecifyKind((DateTime)value, DateTimeKind.Utc));
    }

    /// <summary>
    /// Aralıq artıq MÜTLƏQdir (UTC) — qurşaq hesablaması çağırandadır (bax
    /// <see cref="ILeaveQuotaReader.GetMonthlyUsedMinutesAsync"/>). Əvvəl bu metod il/ay
    /// alıb onu `TimeSpan.Zero` ilə UTC yarımgecəsinə çevirirdi, halbuki etiket mağazanın
    /// YERLİ günündən gəlirdi — iki fərqli təqvim ay sərhədində boşluq yaradırdı.
    /// </summary>
    public async Task<int> GetMonthlyUsedMinutesAsync(
        TenantScope tenantScope, Guid employeeId,
        DateTimeOffset monthStartUtc, DateTimeOffset monthEndUtc,
        CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");

        // Sərhədlər YARI-AÇIQdır: [start, end). «Ayın son günü 23:59:59» yazsaydıq,
        // həmin saniyədən sonrakı sətirlər heç bir aya düşməzdi.
        var monthStart = monthStartUtc.ToUniversalTime();
        var monthEnd = monthEndUtc.ToUniversalTime();

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectMonthlyUsedSql, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@employeeId", NpgsqlDbType.Uuid).Value = employeeId;
        cmd.Parameters.Add("@monthStart", NpgsqlDbType.TimestampTz).Value = monthStart;
        cmd.Parameters.Add("@monthEnd", NpgsqlDbType.TimestampTz).Value = monthEnd;

        var value = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? 0 : Convert.ToInt32(value);
    }

    public async Task<string?> GetStoreTimeZoneAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb.");

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SelectStoreTimeZoneSql, session.Connection);
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;

        var value = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? null : (string)value;
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct) =>
        await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
}
