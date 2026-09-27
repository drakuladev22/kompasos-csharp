using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Employees;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="IBirthdayDirectory"/> → <c>kompasos.employees.date_of_birth</c>.
///
/// <para>
/// <b>İL SORĞUYA GİRMİR:</b> süzgəc yalnız <c>ay*100 + gün</c> açarı üzərindədir
/// (<see cref="BirthdayCalendar.MonthDayKey"/> ilə eyni düstur), çünki ad günü hər il
/// təkrarlanır. <c>date_of_birth</c>-un ili nə süzgəcə, nə də nəticəyə çıxır.
/// </para>
/// <para>
/// <b>İl sərhədi (<c>@wrap</c>):</b> pəncərə dekabrdan yanvara keçəndə <c>BETWEEN</c> HEÇ NƏ
/// tapmazdı (1228 &gt; 103) — bu halda şərt <c>OR</c>-a çevrilir. Pəncərənin özü
/// <see cref="BirthdayCalendar.WindowFor"/>-da qurulur ki, qayda vahid testlə kilidlənsin.
/// </para>
/// <para>
/// <b>Fail-closed süzgəclər:</b> tenant, <c>is_active</c> və <c>data_anonymized_at IS NULL</c>
/// SQL-dədir. Anonimləşdirilmiş işçi silinmə tələbi vermiş şəxsdir — adının hər səhər bütün
/// terminallarda görünməsi həmin tələbin pozulmasıdır.
/// </para>
/// </summary>
public sealed class SupabaseBirthdayDirectory : TenantScopedRepositoryBase, IBirthdayDirectory
{
    /// <summary>Bir ekranda göstərilməyəcək qədər çox sətri şəbəkədən keçirməmək üçün tavan.
    /// Kart onsuz da bir neçə sətir göstərir; tavan yalnız patoloji halın (yüzlərlə eyni
    /// günə düşən ad günü) yaddaşa təsirini kəsir.</summary>
    internal const int MaxRows = 200;

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseBirthdayDirectory> _log;

    // Sxema runtime-də dəyişmir — ad sütunu bir dəfə tapılıb SQL keşlənir.
    private volatile string? _cachedSql;

    public SupabaseBirthdayDirectory(IConfigManager config, ILogger<SupabaseBirthdayDirectory> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<IReadOnlyList<EmployeeBirthday>> ListInWindowAsync(
        TenantScope tenantScope, BirthdayWindow window, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        // Root scope-un konkret şirkəti YOXDUR. Süzgəci atmaq bütün müştəri şirkətlərinin
        // işçi adlarını bir siyahıda birləşdirərdi — ad günü bölməsi üçün heç bir səbəb
        // yoxdur, ona görə fail-closed.
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                "Ad günləri şirkət kontekstində oxunur — vendor Root sessiyasında göstərilmir.");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            // Boş siyahı «bu həftə ad günü yoxdur» kimi oxunardı — səbəb gizlədilmir.
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — ad günləri oxuna bilmədi.");

        var list = new List<EmployeeBirthday>();
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        var sql = _cachedSql ?? await BuildSqlAsync(session.Connection, ct).ConfigureAwait(false);
        _cachedSql = sql;

        await using var cmd = new NpgsqlCommand(sql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@from", NpgsqlDbType.Integer).Value = window.FromMonthDay;
        cmd.Parameters.Add("@to", NpgsqlDbType.Integer).Value = window.ToMonthDay;
        cmd.Parameters.Add("@wrap", NpgsqlDbType.Boolean).Value = window.WrapsYear;
        cmd.Parameters.Add("@limit", NpgsqlDbType.Integer).Value = MaxRows;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new EmployeeBirthday(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3),
                r.IsDBNull(4) ? null : r.GetGuid(4)));
        return list;
    }

    /// <summary>
    /// Sorğunun sabit hissəsi. <c>{0}</c> — ad ifadəsi (yalnız sxemadan tapılmış sütun
    /// ADLARINDAN qurulur, istifadəçi girişi buraya DÜŞMÜR).
    /// </summary>
    internal const string SqlTemplate = @"
        SELECT b.id, b.full_name, b.bmonth, b.bday, b.store_id
          FROM (SELECT e.id,
                       COALESCE({0}, e.id::text) AS full_name,
                       EXTRACT(MONTH FROM e.date_of_birth)::int AS bmonth,
                       EXTRACT(DAY   FROM e.date_of_birth)::int AS bday,
                       e.store_id
                  FROM kompasos.employees e
                 WHERE e.tenant_id = @t
                   AND e.date_of_birth IS NOT NULL
                   AND e.is_active
                   AND e.data_anonymized_at IS NULL) b
         WHERE (@wrap AND (b.bmonth * 100 + b.bday >= @from OR b.bmonth * 100 + b.bday <= @to))
            OR (NOT @wrap AND b.bmonth * 100 + b.bday BETWEEN @from AND @to)
         ORDER BY b.bmonth, b.bday, b.full_name
         LIMIT @limit";

    /// <summary>
    /// Ad sütunu quraşdırmadan-quraşdırmaya dəyişir (<see cref="SupabaseEmployeeDirectory"/>
    /// eyni siyahını işlədir). Seçim SABİT ağ siyahıdandır — sətir birləşdirməsi istifadəçi
    /// girişi ilə DEYİL, yalnız <c>information_schema</c>-dan gələn sütun adları ilə olur.
    /// </summary>
    internal static string NameExpressionFor(ISet<string> columns)
    {
        if (columns.Contains("full_name")) return "e.full_name";
        if (columns.Contains("display_name")) return "e.display_name";
        if (columns.Contains("name")) return "e.name";
        if (columns.Contains("first_name") && columns.Contains("last_name"))
            // `concat_ws` NULL-təhlükəsizdir: soyad boşdursa ad yenə qayıdır.
            return "NULLIF(concat_ws(' ', e.first_name, e.last_name), '')";
        if (columns.Contains("username")) return "e.username";
        return "e.id::text";
    }

    private async Task<string> BuildSqlAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = new NpgsqlCommand(
            @"SELECT column_name FROM information_schema.columns
               WHERE table_schema = 'kompasos' AND table_name = 'employees'", conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await r.ReadAsync(ct).ConfigureAwait(false)) columns.Add(r.GetString(0));
        }

        // Bu üç sütun olmadan sorğunun MƏNASI dəyişərdi: `tenant_id` olmasa başqa şirkətin
        // işçiləri, `data_anonymized_at` olmasa silinmə tələbi vermiş şəxs görünərdi.
        // Sükutla süzgəci atmaq əvəzinə səbəb AÇIQ deyilir.
        // `store_id` ad günü bildirişinin həmkarlarını seçir (DailyOccasionNotificationWorker).
        foreach (var required in new[] { "date_of_birth", "tenant_id", "is_active", "data_anonymized_at", "store_id" })
            if (!columns.Contains(required))
                throw new NotSupportedException(
                    $"kompasos.employees cədvəlində «{required}» sütunu yoxdur — ad günləri göstərilmir.");

        _log.LogDebug("BIRTHDAY_DIRECTORY_SCHEMA columns={Count}", columns.Count);
        return SqlTemplate.Replace("{0}", NameExpressionFor(columns), StringComparison.Ordinal);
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
