using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Infrastructure;
using KompasOS.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace KompasOS.Infrastructure.Database;

/// <summary>
/// <see cref="IStoreStaffingRepository"/> — <c>kompasos.store_staffing_requirements</c>
/// üçün Postgres adapteri.
///
/// <para>
/// <b>SXEM-ADAPTİVDİR (bu, əsas dizayn qərarıdır).</b> Cədvəl
/// <c>011-store-staffing.sql</c> ilə gəlir, miqrasiyanı isə OPERATOR tətbiq edir —
/// yəni proqram cədvəl HƏLƏ YOX ikən də işləməlidir. Hər çağırış əvvəlcə
/// <c>information_schema</c>-dan cədvəlin mövcudluğunu soruşur; yoxdursa oxu boş
/// nəticə qaytarır.
/// </para>
/// <para>
/// <b>Oxu fail-soft, YAZMA fail-loud.</b> Oxunun boş qayıtması yalnız xəbərdarlığın
/// hesablanmamasına gətirir — bloklayıcı qayda deyil. Yazma isə istifadəçinin AÇIQ
/// əməliyyatıdır: cədvəl yoxdursa «yadda saxlanıldı» yazıb heç nə etməmək ən pis
/// davranışdır, ona görə açıq istisna atılır və səbəb miqrasiya faylının adını
/// göstərir.
/// </para>
/// <para>
/// Tenant izolyasiyası iki qatlıdır — <c>OpenScopedAsync</c> (RLS GUC) + hər sorğuda
/// şərtsiz <c>tenant_id = @t</c> filtri. Səbəb <see cref="SupabaseStoreRepository"/>
/// başlığında izah olunub (DSN rolu cədvəl sahibidirsə RLS bypass ola bilər).
/// </para>
/// </summary>
public sealed class SupabaseStoreStaffingRepository : TenantScopedRepositoryBase, IStoreStaffingRepository
{
    /// <summary>Miqrasiya faylının adı — xəta mətnində operatora göstərilir.</summary>
    internal const string MigrationFileName = "011-store-staffing.sql";

    internal const string TableExistsSql = @"
        SELECT EXISTS (
            SELECT 1 FROM information_schema.tables
             WHERE table_schema = 'kompasos'
               AND table_name   = 'store_staffing_requirements')";

    internal const string ListSql = @"
        SELECT store_id, required_staff_count
          FROM kompasos.store_staffing_requirements
         WHERE tenant_id = @t";

    internal const string GetSql = @"
        SELECT required_staff_count
          FROM kompasos.store_staffing_requirements
         WHERE tenant_id = @t AND store_id = @store";

    /// <summary>
    /// Upsert. <c>updated_at</c> SİYAHIDA YOXDUR — onu DB trigger-i
    /// (<c>enforce_store_staffing_updated_at</c>) qoyur; client vaxtı qəbul edilmir (TIME-1).
    /// </summary>
    internal const string UpsertSql = @"
        INSERT INTO kompasos.store_staffing_requirements
            (tenant_id, store_id, required_staff_count, updated_by)
        VALUES (@t, @store, @count, @actor)
        ON CONFLICT (tenant_id, store_id) DO UPDATE SET
            required_staff_count = EXCLUDED.required_staff_count,
            updated_by           = EXCLUDED.updated_by";

    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseStoreStaffingRepository> _log;

    public SupabaseStoreStaffingRepository(
        IConfigManager config, ILogger<SupabaseStoreStaffingRepository> log)
    {
        _config = config;
        _log = log;
    }

    public async Task<IReadOnlyDictionary<Guid, int>> ListAsync(
        TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertNotRoot(tenantScope, "store_staffing.list");

        var map = new Dictionary<Guid, int>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return map;

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        if (!await TableExistsAsync(session.Connection, ct).ConfigureAwait(false)) return map;

        await using var cmd = new NpgsqlCommand(ListSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            map[r.GetGuid(0)] = r.GetInt32(1);
        return map;
    }

    public async Task<int?> GetAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertNotRoot(tenantScope, "store_staffing.get");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        if (!await TableExistsAsync(session.Connection, ct).ConfigureAwait(false)) return null;

        await using var cmd = new NpgsqlCommand(GetSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = storeId;

        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? (int?)null : Convert.ToInt32(v);
    }

    public async Task SetAsync(
        TenantScope tenantScope, Guid storeId, int requiredStaffCount, Guid actorId,
        CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertNotRoot(tenantScope, "store_staffing.set");

        // Hədd DB CHECK-i ilə EYNİDİR (CLAUDE.md §5 — «hər qayda İKİ yerdədir»).
        // Kod tərəfi istifadəçiyə anlaşılan mesaj verir; DB isə hər hansı başqa yazma
        // yolunu da bağlayır.
        if (requiredStaffCount is < 0 or > 200)
            throw new ArgumentOutOfRangeException(
                nameof(requiredStaffCount), requiredStaffCount,
                "Tələb olunan işçi sayı 0 ilə 200 arasında olmalıdır.");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — işçi sayı yadda saxlanılmadı.");

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        if (!await TableExistsAsync(session.Connection, ct).ConfigureAwait(false))
            throw new InvalidOperationException(
                $"«store_staffing_requirements» cədvəli yoxdur — `{MigrationFileName}` "
                + "miqrasiyası hələ tətbiq olunmayıb. Dəyər yadda saxlanılmadı.");

        await using var cmd = new NpgsqlCommand(UpsertSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@store", NpgsqlDbType.Uuid).Value = storeId;
        cmd.Parameters.Add("@count", NpgsqlDbType.Integer).Value = requiredStaffCount;
        cmd.Parameters.Add("@actor", NpgsqlDbType.Uuid).Value = actorId;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Cədvəl mövcuddurmu? Nəticə KEŞLƏNMİR — operator miqrasiyanı proqram AÇIQ ikən
    /// tətbiq edə bilər və keş onu «hələ də yoxdur» kimi göstərib istifadəçini
    /// yenidən başlatmağa məcbur edərdi. Sorğu `information_schema` üzərindədir və
    /// ucuzdur; bu ekran da tez-tez açılan ekran deyil.
    /// </summary>
    private async Task<bool> TableExistsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(TableExistsSql, conn);
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        var exists = v is bool b && b;

        // Yoxluq SÜKUTLA keçmir. Oxu boş qayıdanda işçi çatışmazlığı xəbərdarlığı
        // ÜMUMİYYƏTLƏ hesablanmır — operator bunu «çatışmazlıq yoxdur» kimi oxuyardı.
        // Bir dəfə (proses üzrə) xəbərdarlıq yazılır: təkrar yazsaq hər ekran açılışında
        // jurnalı doldurar və siqnal itərdi.
        if (!exists && !_missingTableLogged)
        {
            _missingTableLogged = true;
            _log.LogWarning(
                "«store_staffing_requirements» cədvəli yoxdur — `{Migration}` miqrasiyası "
                + "tətbiq olunmayıb. Filial işçi çatışmazlığı xəbərdarlığı HESABLANMIR.",
                MigrationFileName);
        }
        return exists;
    }

    /// <summary>Xəbərdarlıq proses üzrə BİR dəfə — jurnal dolmasın deyə.</summary>
    private bool _missingTableLogged;

    /// <summary>
    /// Root (vendor) scope-u QADAĞANDIR — eyni səbəblə ki, <see cref="SupabaseStoreRepository"/>-də:
    /// filial BİR şirkətin obyektidir. Vendor əvvəlcə şirkəti seçir, sonra
    /// <c>TenantScope.Create(...)</c> ilə çağırır; sentinel gəlirsə bu, unudulmuş scope-dur
    /// və sükutlu «bütün şirkətlər» nəticəsindən görünən istisna yaxşıdır.
    /// </summary>
    private static void AssertNotRoot(TenantScope tenantScope, string operation)
    {
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                $"Filial işçi sayı BİR şirkətin parametridir — «{operation}» Root (vendor) "
                + "scope-u ilə icra oluna bilməz. Əvvəlcə şirkət seçilməlidir.");
    }

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
            _log.LogWarning("Postgres DSN yoxdur — filial işçi sayı repozitoriyası işləmir.");
        return src;
    }
}
