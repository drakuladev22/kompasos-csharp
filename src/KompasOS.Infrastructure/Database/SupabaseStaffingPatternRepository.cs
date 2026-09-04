using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Staffing;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// SPEC v2 Faza 6 — <see cref="IStaffingPatternRepository"/> tenant DB üzərində
/// (Python <c>StaffingPatternRepository</c> güzgüsü).
/// <para>
/// <b>UPSERT açarı</b> <c>(tenant_id, store_id, weekday)</c>: hər həftə-günü üçün TƏK
/// CARİ nəticə saxlanır — yeni hesablama əvvəlkinin ÜZƏRİNƏ yazılır, tarix qalmır
/// (suggestion tam törəmə məlumatdır, tarix üçün mənbə <c>attendance_records</c>-dır).
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> hər DML-də <c>OpenScopedAsync</c> GUC-ları qurur;
/// SQL WHERE <c>(@tenantId::uuid IS NULL OR tenant_id = @tenantId)</c> defense-in-depth.
/// </para>
/// </summary>
public sealed class SupabaseStaffingPatternRepository : TenantScopedRepositoryBase, IStaffingPatternRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseStaffingPatternRepository> _log;
    private bool? _tableExists;

    public SupabaseStaffingPatternRepository(IConfigManager config, ILogger<SupabaseStaffingPatternRepository> log)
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

    private async Task EnsureTableAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_tableExists == true) return;
        await using var cmd = new NpgsqlCommand(
            @"SELECT EXISTS (SELECT 1 FROM information_schema.tables
                              WHERE table_schema = 'kompasos' AND table_name = 'staffing_pattern_suggestions')", conn);
        _tableExists = (bool)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        if (_tableExists != true)
            throw new NotSupportedException(
                "kompasos.staffing_pattern_suggestions cədvəli mövcud deyil — DDL-i tətbiq et (CLAUDE.md §7).");
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    public Task SaveAsync(StaffingPatternSuggestion suggestion, CancellationToken ct = default) =>
        SaveAsync(
            suggestion.TenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(suggestion.TenantId),
            suggestion,
            ct);

    public async Task SaveAsync(TenantScope tenantScope, StaffingPatternSuggestion suggestion, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertTenantMatch(tenantScope, suggestion.TenantId, "staffing_pattern.save");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — staffing suggestion yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        // FAZA 6 / C-20: sütunun canlı adı `weekday`-dir (`iso_weekday` YOXDUR) — həm INSERT
        // siyahısında, həm ON CONFLICT hədəfində, həm də oxu/sıralamada. Səhv ad UNIQUE
        // hədəfini də sındırırdı (`42P10`), yəni ştat təklifi nə yazılırdı, nə oxunurdu.
        // Dəyər semantikası dəyişmir: CHECK 1..7 (ISO həftə günü).
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO kompasos.staffing_pattern_suggestions
                (tenant_id, store_id, weekday, avg_historical_headcount,
                 campaign_adjusted_headcount, based_on_weeks, calculated_at)
            VALUES
                (@tenantId, @storeId, @isoWeekday, @avgHistorical,
                 @campaignAdjusted, @basedOnWeeks, @calculatedAt)
            ON CONFLICT (tenant_id, store_id, weekday) DO UPDATE SET
                avg_historical_headcount    = EXCLUDED.avg_historical_headcount,
                campaign_adjusted_headcount = EXCLUDED.campaign_adjusted_headcount,
                based_on_weeks              = EXCLUDED.based_on_weeks,
                calculated_at               = EXCLUDED.calculated_at,
                updated_at                  = now()", session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = suggestion.TenantId;
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = suggestion.StoreId;
        cmd.Parameters.Add("@isoWeekday", NpgsqlDbType.Smallint).Value = (short)suggestion.IsoWeekday;
        cmd.Parameters.Add("@avgHistorical", NpgsqlDbType.Numeric).Value = suggestion.AvgHistoricalHeadcount;
        cmd.Parameters.Add("@campaignAdjusted", NpgsqlDbType.Numeric).Value =
            (object?)suggestion.CampaignAdjustedHeadcount ?? DBNull.Value;
        // FAZA 6: `based_on_weeks` canlıda `smallint`-dir.
        cmd.Parameters.Add("@basedOnWeeks", NpgsqlDbType.Smallint).Value = (short)suggestion.BasedOnWeeks;
        cmd.Parameters.Add("@calculatedAt", NpgsqlDbType.TimestampTz).Value = suggestion.CalculatedAt;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<StaffingPatternSuggestion>> ListForStoreAsync(
        Guid tenantId, Guid storeId, CancellationToken ct = default) =>
        ListForStoreAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), storeId, ct);

    public async Task<IReadOnlyList<StaffingPatternSuggestion>> ListForStoreAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<StaffingPatternSuggestion>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureTableAsync(session.Connection, ct).ConfigureAwait(false);

        await using var cmd = new NpgsqlCommand(@"
            SELECT tenant_id, store_id, weekday, avg_historical_headcount,
                   campaign_adjusted_headcount, based_on_weeks, calculated_at
              FROM kompasos.staffing_pattern_suggestions
             WHERE store_id = @storeId
               AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
             ORDER BY weekday", session.Connection);
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new StaffingPatternSuggestion(
                tenantId: r.GetGuid(0),
                storeId: r.GetGuid(1),
                isoWeekday: r.GetInt16(2),
                avgHistoricalHeadcount: r.GetDecimal(3),
                campaignAdjustedHeadcount: r.IsDBNull(4) ? null : r.GetDecimal(4),
                basedOnWeeks: r.GetInt32(5),
                calculatedAt: r.GetFieldValue<DateTimeOffset>(6)));
        }
        return list;
    }
}

/// <summary>
/// SPEC v2 Faza 6 — <see cref="IStaffingHistoryProvider"/> tenant DB üzərində.
/// <para>
/// <b>Niyə iki mərhələli:</b> gün-gün DISTINCT işçi sayı yalnız «VERIFIED» sətirlərdən
/// hesablanır — «REJECTED» davamiyyət faktiki iş demək deyil, ona görə patternə düşməməlidir
/// (Python <c>StaffingHistoryProvider.headcount_by_day</c> ilə eyni süzgəc).
/// </para>
/// <para>
/// <b>ISODOW SQL tərəfində hesablanmır:</b> use case özü həftə-gününə görə qruplaşdırır
/// (<see cref="StaffingPatternUseCase"/>). Burada yalnız gün-gün xam say qaytarılır —
/// TIME-1 zəmanətinə paralel, DB tarixinə güvənilir (client-tərəfi düzəldə bilməz).
/// </para>
/// </summary>
public sealed class SupabaseStaffingHistoryProvider : TenantScopedRepositoryBase, IStaffingHistoryProvider
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseStaffingHistoryProvider> _log;

    public SupabaseStaffingHistoryProvider(IConfigManager config, ILogger<SupabaseStaffingHistoryProvider> log)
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

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<StoreDayHeadcount>> HeadcountByDayAsync(
        Guid tenantId, Guid storeId, DateOnly since, DateOnly until, CancellationToken ct = default) =>
        HeadcountByDayAsync(tenantId == Guid.Empty ? TenantScope.Root : TenantScope.Create(tenantId), storeId, since, until, ct);

    public async Task<IReadOnlyList<StoreDayHeadcount>> HeadcountByDayAsync(
        TenantScope tenantScope, Guid storeId, DateOnly since, DateOnly until, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<StoreDayHeadcount>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;

        try
        {
            await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
            // COUNT DISTINCT employee_id — eyni gün eyni işçinin ikinci verified sətri qoşa saymır.
            // Yalnız `VERIFIED` (rejected DAXİL DEYİL) — bax modul başlığındakı süzgəc.
            await using var cmd = new NpgsqlCommand(@"
                SELECT (created_at AT TIME ZONE 'UTC')::date AS work_date,
                       COUNT(DISTINCT employee_id) AS headcount
                  FROM kompasos.attendance_records
                 WHERE store_id = @storeId
                   AND status = 'VERIFIED'
                   AND (created_at AT TIME ZONE 'UTC')::date BETWEEN @since AND @until
                   AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId)
                 GROUP BY 1
                 ORDER BY 1", session.Connection);
            cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;
            cmd.Parameters.Add("@since", NpgsqlDbType.Date).Value = since;
            cmd.Parameters.Add("@until", NpgsqlDbType.Date).Value = until;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                list.Add(new StoreDayHeadcount(
                    WorkDate: r.GetFieldValue<DateOnly>(0),
                    Headcount: (int)r.GetInt64(1)));
            }
        }
        catch (Exception ex)
        {
            // Bu qat SUSAN degradation ilə keçir: müşahidə yoxdursa use case «məlumat yoxdur»
            // kimi davranır — RLS və ya sxema uyğunsuzluğu suggestion axınını bloklamamalıdır.
            _log.LogWarning(ex, "Attendance headcount alınmadı — scope={Scope} store={Store}",
                tenantScope.IsRoot ? "ROOT" : tenantScope.TenantId.ToString(), storeId);
        }
        return list;
    }
}
