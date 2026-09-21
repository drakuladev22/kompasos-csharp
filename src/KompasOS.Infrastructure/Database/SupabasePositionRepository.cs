using System;
using System.Collections.Generic;
using System.Linq;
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
/// SPEC §3 / Faza 5 — <see cref="IPositionRepository"/> tenant DB üzərində.
/// <para>
/// <b>Cədvəl mövcud olmadıqda:</b> <see cref="NotSupportedException"/> atır — placeholder
/// susmaqdansa DDL çatışmazlığının açıq etirafı (CLAUDE.md §4/§7).
/// </para>
/// <para>
/// <b>Rol flag-ləri niyə ayrı cədvəldə oxunur:</b> <c>position_permissions</c> N-M cədvəli
/// hər <see cref="Position"/>-un icazə dəstini saxlayır. Yükləmə zamanı ikinci query ilə
/// birləşdirilir və <see cref="Position.Grant"/>-in guard-larından KEÇMƏDƏN sətirə əlavə edilir —
/// çünki bunlar TARİXİ vəziyyəti bərpadır, YENİ hüquq verilməsi DEYİL.
/// </para>
/// <para>
/// <b>Wave 9 Batch B tenant scope:</b> hər DML-də <c>OpenScopedAsync</c> GUC qurur. WHERE
/// <c>(tenant_id = @tenantId OR tenant_id IS NULL)</c> — sistem rolları («7 defolt») hər
/// tenant üçün görünür (SPEC §3). Root scope halında filter <c>@tenantId IS NULL</c> ilə
/// tamamilə açılır (bütün tenant-lər + sistem rolları).
/// </para>
///
/// <para>
/// <b>FAZA 6 / K-22 — İKİ SXEM SÜRÜŞMƏSİ DÜZƏLDİLDİ.</b>
/// </para>
/// <list type="number">
/// <item>
/// <b>Cədvəl adı.</b> Flag yazısı/oxusu <c>kompasos.role_permissions</c>-a gedirdi — canlı
/// sxemdə belə cədvəl YOXDUR, doğru ad <c>kompasos.position_permissions</c>-dır
/// (<c>position_id, flag_code, granted, granted_by, granted_at</c>; PK
/// <c>(position_id, flag_code)</c>, snapshot-da 706 sətir məlumat). Köhnə kod
/// <c>information_schema</c> probu ilə «cədvəl yoxdur» nəticəsi alıb DELETE/INSERT blokunu
/// və <c>LoadFlagsAsync</c>-i BÜTÜNLÜKLƏ, HEÇ BİR LOG YAZMADAN atlayırdı: vəzifə icazələri
/// nə yazılırdı, nə oxunurdu, UI isə «yadda saxlandı» göstərirdi. Prob tamamilə çıxarıldı —
/// cədvəl indi məcburidir və yoxdursa <see cref="NotSupportedException"/> atılır.
/// </item>
/// <item>
/// <b>Sütun adı.</b> <c>positions.effective_system_role</c> SELECT/INSERT/ORDER BY-da
/// işlədilirdi — canlı <c>kompasos.positions</c>-da belə sütun YOXDUR (13 sütun:
/// <c>id, tenant_id, code, name_az, priority, is_system, is_camera_type, description,
/// is_active, created_by, created_at, updated_at, is_store_tier</c>). Sistem rolu iki
/// yerdən bərpa olunur: kanonik <c>code</c> (<see cref="RoleCodeParser"/> — məhz bu üsulu
/// <see cref="PositionSchemaResolver"/> də seçir, yəni login yolu ilə eyni mənbə) və
/// fərdi vəzifələr üçün <c>priority</c> + <c>is_camera_type</c>/<c>is_store_tier</c>
/// üçlüyü. <c>priority</c> NOT NULL və DEFAULT-suzdur, ona görə yazı yolunda
/// <see cref="PriorityFor"/> ilə doldurulur; dəyərlər SPEC 2.1 cədvəlindəndir
/// (Root=0, CEO=1, Admin=2, HR_Admin/Mağaza_Meneceri/Kamera_Nəzarətçisi=3, Satıcı=4) və
/// canlı <c>chk_positions_priority_range</c> (0..4) ilə <c>chk_camera_role_priority</c>
/// (kamera → ≤3) CHECK-lərini ödəyir.
/// </item>
/// </list>
/// <para>
/// <b>Prioritet 3 niyə üç rola uyğun gəlir və bu necə həll olunur.</b> Python-un T6 dərsi
/// məhz budur: «prioritet-3 fərdi rol HR_ADMIN kimi görünüb anti-fraud qapısını yan keçirdi».
/// Ona görə tərs çevirmə əvvəlcə <c>is_camera_type</c>, sonra <c>is_store_tier</c> sütunlarına
/// baxır və yalnız hər ikisi <c>false</c> olduqda HR_Admin qaytarır. Diapazondan kənar
/// prioritet SÜKUTLA Satıcıya düşmür — <see cref="NotSupportedException"/> atılır.
/// </para>
/// </summary>
public sealed class SupabasePositionRepository : TenantScopedRepositoryBase, IPositionRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabasePositionRepository> _log;
    private bool? _positionsExists;
    private bool? _positionPermsExists;

    public SupabasePositionRepository(IConfigManager config, ILogger<SupabasePositionRepository> log)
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

    /// <summary>
    /// Sxem probu — hər iki cədvəl MƏCBURİDİR. `position_permissions` yoxdursa RBAC nə
    /// yazıla, nə oxuna bilər; köhnə kod bu halda sükutla davam edirdi və nəticə fail-open
    /// idi (geri alınmış icazə <c>PermissionGuard.HasDefault</c> fallback-ı ilə açıq qalırdı).
    /// </summary>
    public const string SchemaProbeSql = @"
        SELECT
          EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema='kompasos' AND table_name='positions'),
          EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema='kompasos' AND table_name='position_permissions')";

    private async Task EnsureSchemaAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_positionsExists == true && _positionPermsExists == true) return;
        await using var cmd = new NpgsqlCommand(SchemaProbeSql, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await r.ReadAsync(ct).ConfigureAwait(false);
        _positionsExists = r.GetBoolean(0);
        _positionPermsExists = r.GetBoolean(1);
        if (_positionsExists != true)
            throw new NotSupportedException(
                "kompasos.positions cədvəli mövcud deyil — DDL-i tətbiq et (baza Python quraşdırıcısı ilə idarə olunur, CLAUDE.md §7).");
        if (_positionPermsExists != true)
            throw new NotSupportedException(
                "kompasos.position_permissions cədvəli mövcud deyil — vəzifə icazələri nə yazıla, "
                + "nə oxuna bilər. Sükutla davam etmək fail-open olardı (geri alınmış icazə açıq qalar).");
    }

    /// <summary>
    /// Oxu sütunları — canlı sxemə kilidlənib. <c>effective_system_role</c> YOXDUR;
    /// rol <c>code</c> + <c>priority</c> + iki bayraqdan bərpa olunur (bax sinif şərhi).
    /// </summary>
    public const string SelectColumns = @"
        SELECT id, tenant_id, code, name_az, priority,
               is_system, is_camera_type, is_store_tier, is_active
          FROM kompasos.positions";

    /// <summary>
    /// SPEC 2.1 pillə cədvəli — canlı <c>positions.priority</c> (smallint, CHECK 0..4)
    /// üçün yeganə doğru mənbə. <c>Position.Priority</c> (domendə <c>(int)SystemRole</c>,
    /// 0..6) BU DEYİL: onu birbaşa yazsaydıq Kamera(5)/Satıcı(6)
    /// <c>chk_positions_priority_range</c>-i pozardı.
    /// </summary>
    public static short PriorityFor(SystemRole role) => role switch
    {
        SystemRole.Root => 0,
        SystemRole.Ceo => 1,
        SystemRole.Admin => 2,
        SystemRole.HrAdmin => 3,
        SystemRole.StoreManager => 3,
        SystemRole.CameraOperator => 3,
        SystemRole.Seller => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Naməlum sistem rolu."),
    };

    /// <summary>
    /// Sətirdən effektiv sistem rolu. Sıra qəsdəndir: kanonik <c>code</c> (7 sistem rolu)
    /// → prioritet+bayraq üçlüyü (fərdi vəzifələr). Naməlum prioritet üçün Satıcıya
    /// SÜKUTLA düşmək QADAĞANDIR — belə davranış icazəsiz istifadəçini legitim görsətərdi.
    /// </summary>
    public static SystemRole ResolveRole(string code, short priority, bool isCameraType, bool isStoreTier)
    {
        if (RoleCodeParser.TryParse(code, out var byCode)) return byCode;
        return priority switch
        {
            0 => SystemRole.Root,
            1 => SystemRole.Ceo,
            2 => SystemRole.Admin,
            // T6 dərsi: prioritet 3 ÜÇ rola uyğun gəlir — ayırd etmə bayraqlarla aparılır.
            3 when isCameraType => SystemRole.CameraOperator,
            3 when isStoreTier => SystemRole.StoreManager,
            3 => SystemRole.HrAdmin,
            4 => SystemRole.Seller,
            _ => throw new NotSupportedException(
                $"kompasos.positions sətrində tanınmayan rol: code='{code}', priority={priority}."),
        };
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<Position?> GetByIdAsync(Guid tenantId, Guid positionId, CancellationToken ct = default) =>
        GetByIdAsync(TenantScope.FromTenantId(tenantId), positionId, ct);

    public async Task<Position?> GetByIdAsync(TenantScope tenantScope, Guid positionId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureSchemaAsync(session.Connection, ct).ConfigureAwait(false);

        // Sistem rolları (tenant_id IS NULL) hər tenant üçün oxunmalıdır — «7 defolt rol»
        // müştərilər arasında paylaşılır (SPEC §3). Root scope halında @tenantId NULL — bütün
        // tenant-lər görünür, sistem rolları da içindədir.
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE id = @id AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId OR tenant_id IS NULL)",
            session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = positionId;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        var position = ReadPosition(r);
        await r.CloseAsync().ConfigureAwait(false);
        await LoadFlagsAsync(session.Connection, position, ct).ConfigureAwait(false);
        return position;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public async Task<Position?> GetByCodeAsync(Guid? tenantId, string code, CancellationToken ct = default)
    {
        var scope = tenantId is Guid tid && tid != Guid.Empty
            ? TenantScope.Create(tid)
            : TenantScope.Root;
        return await GetByCodeAsync(scope, code, ct).ConfigureAwait(false);
    }

    public async Task<Position?> GetByCodeAsync(TenantScope tenantScope, string code, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;
        var norm = (code ?? string.Empty).Trim().ToUpperInvariant();

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureSchemaAsync(session.Connection, ct).ConfigureAwait(false);

        // Root scope: bütün tenant-lər + sistem rolları görünür.
        // Adi scope: yalnız öz tenant + sistem rolları.
        await using var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE code = @code AND (@tenantId::uuid IS NULL OR tenant_id = @tenantId OR tenant_id IS NULL)",
            session.Connection);
        cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = norm;
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
            tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;
        var position = ReadPosition(r);
        await r.CloseAsync().ConfigureAwait(false);
        await LoadFlagsAsync(session.Connection, position, ct).ConfigureAwait(false);
        return position;
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<Position>> ListForTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        ListForTenantAsync(TenantScope.FromTenantId(tenantId), ct);

    public async Task<IReadOnlyList<Position>> ListForTenantAsync(TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        var list = new List<Position>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureSchemaAsync(session.Connection, ct).ConfigureAwait(false);

        await using (var cmd = new NpgsqlCommand(
            SelectColumns + " WHERE (@tenantId::uuid IS NULL OR tenant_id = @tenantId OR tenant_id IS NULL) ORDER BY priority, code",
            session.Connection))
        {
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                list.Add(ReadPosition(r));
        }

        list = DeduplicateAgainstSystemTemplates(list, tenantScope);

        foreach (var p in list)
            await LoadFlagsAsync(session.Connection, p, ct).ConfigureAwait(false);
        return list;
    }

    /// <summary>
    /// SİSTEM ŞABLONU İLƏ TENANT NÜSXƏSİ EYNİ SİYAHIDA GÖRÜNMÜR.
    ///
    /// <para>
    /// <b>Nə sınmışdı (QA ssenarisində tapıldı, 2026-09-21).</b> Sorğu QƏSDƏN həm
    /// tenant-ın öz vəzifələrini, həm də sistem şablonlarını (<c>tenant_id IS NULL</c>)
    /// gətirir — yeni şirkətdə şablon hələ kopyalanmamış ola bilər. Lakin kopyalandıqdan
    /// SONRA hər kod İKİ dəfə qayıdırdı: «Root, Root, CEO, CEO, …».
    /// </para>
    ///
    /// <para>
    /// Nəticə istifadəçidə birbaşa görünürdü — «Rol İdarəetməsi» ekranı 7 rol əvəzinə 14
    /// sətir, «Yeni işçi» dialoqunun vəzifə siyahısı isə hər adı iki dəfə göstərirdi.
    /// Daha pisi: siyahıdan ŞABLON seçilsəydi, işçi heç bir şirkətə aid olmayan vəzifəyə
    /// (<c>tenant_id IS NULL</c>) bağlanardı.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə kodda, SQL-də yox:</b> Root (cross-tenant) oxusunda süzgəc TƏTBİQ
    /// EDİLMİR — orada bütün şirkətlərin vəzifələri göstərilməlidir və koda görə eyni
    /// kodlu sətirlər fərqli şirkətlərə aiddir. Bu şərti SQL-də ifadə etmək
    /// <c>DISTINCT ON</c> + şərti qruplaşdırma tələb edərdi və oxunmaz olardı.
    /// </para>
    /// </summary>
    private static List<Position> DeduplicateAgainstSystemTemplates(
        List<Position> rows, TenantScope tenantScope)
    {
        if (tenantScope.IsRoot) return rows;

        var ownCodes = rows
            .Where(p => p.TenantId is not null)
            .Select(p => p.Code)
            .ToHashSet(StringComparer.Ordinal);

        // Şablon YALNIZ tenant-da hələ nüsxəsi olmayan kod üçün qalır.
        return rows.Where(p => p.TenantId is not null || !ownCodes.Contains(p.Code)).ToList();
    }

    [Obsolete("Wave 9 Batch B: TenantScope overload istifadə et — scope aqreqatın TenantId-si ilə uyğunlaşdırılır")]
    public Task SaveAsync(Position position, CancellationToken ct = default)
    {
        // Sistem rolu (tenant_id NULL) yalnız Root scope ilə yazıla bilər.
        var scope = position.TenantId is Guid tid && tid != Guid.Empty
            ? TenantScope.Create(tid)
            : TenantScope.Root;
        return SaveAsync(scope, position, ct);
    }

    /// <summary>
    /// <c>INSERT ... ON CONFLICT (id) DO UPDATE</c> pattern. Flag dəsti sil-yenidən-yaz
    /// stilində sinxronizasiya olur — belə ki, <see cref="Position.Revoke"/> yolu ilə
    /// silinən flag DB-də də itir.
    /// <para>
    /// <b>Wave 9 Batch B scope yoxlaması:</b> tenant-specific rol üçün
    /// <see cref="TenantScopedRepositoryBase.AssertTenantMatch"/> çağırılır. Sistem rolu
    /// (<c>position.TenantId IS NULL</c>) YALNIZ Root scope altında yazıla bilər —
    /// adi tenant sistem rolunu üzərinə yazsaydı digər tenant-ləri etkileyərdi.
    /// </para>
    /// </summary>
    public async Task SaveAsync(TenantScope tenantScope, Position position, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        if (position.TenantId is Guid pTid)
        {
            AssertTenantMatch(tenantScope, pTid, "position.save");
        }
        else if (!tenantScope.IsRoot)
        {
            // Sistem rolu yazma cəhdi tenant scope altında bloklanır — cross-tenant impact
            // yaradardı; yalnız Master aktoru bunu edə bilər.
            throw new UnauthorizedAccessException(
                "Sistem rolu (tenant_id IS NULL) yalnız Root scope altında yazıla bilər.");
        }

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException("Postgres bağlantısı konfiqurasiya olunmayıb — rol yazıla bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await EnsureSchemaAsync(session.Connection, ct).ConfigureAwait(false);
        await using var tx = await session.Connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var cmd = new NpgsqlCommand(UpsertPositionSql, session.Connection, tx))
        {
            cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = position.Id;
            cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = (object?)position.TenantId ?? DBNull.Value;
            cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = position.Code;
            cmd.Parameters.Add("@nameAz", NpgsqlDbType.Text).Value = position.NameAz;
            cmd.Parameters.Add("@priority", NpgsqlDbType.Smallint).Value = PriorityFor(position.EffectiveSystemRole);
            cmd.Parameters.Add("@isSystem", NpgsqlDbType.Boolean).Value = position.IsSystem;
            cmd.Parameters.Add("@isCameraType", NpgsqlDbType.Boolean).Value = position.IsCameraType;
            cmd.Parameters.Add("@isStoreTier", NpgsqlDbType.Boolean).Value = position.IsStoreTier;
            cmd.Parameters.Add("@isActive", NpgsqlDbType.Boolean).Value = position.IsActive;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Flag dəsti sil-yenidən-yaz: `Revoke` ilə götürülmüş flag DB-də də itməlidir.
        // Cədvəl artıq MƏCBURİDİR (EnsureSchemaAsync yoxdursa atır) — «sükutla atla» qolu
        // qəsdən silinib.
        await using (var del = new NpgsqlCommand(DeleteFlagsSql, session.Connection, tx))
        {
            del.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = position.Id;
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        foreach (var flag in position.GrantedFlags)
        {
            await using var ins = new NpgsqlCommand(InsertFlagSql, session.Connection, tx);
            ins.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = position.Id;
            ins.Parameters.Add("@key", NpgsqlDbType.Text).Value = PermissionCatalog.DbKey(flag);
            await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Vəzifə upsert-i — canlı sütun dəsti. <c>priority</c> NOT NULL və DEFAULT-suzdur,
    /// ona görə həmişə göndərilir. <c>code</c>/<c>is_system</c> DO UPDATE-də toxunulmur:
    /// birincisi <c>positions_tenant_id_code_key</c> UNIQUE-inin bir hissəsidir, ikincisi
    /// isə sistem rolunu fərdiyə çevirməyə imkan verməməlidir.
    /// </summary>
    public const string UpsertPositionSql = @"
        INSERT INTO kompasos.positions
            (id, tenant_id, code, name_az, priority,
             is_system, is_camera_type, is_store_tier, is_active)
        VALUES
            (@id, @tenantId, @code, @nameAz, @priority,
             @isSystem, @isCameraType, @isStoreTier, @isActive)
        ON CONFLICT (id) DO UPDATE SET
            name_az        = EXCLUDED.name_az,
            priority       = EXCLUDED.priority,
            is_camera_type = EXCLUDED.is_camera_type,
            is_store_tier  = EXCLUDED.is_store_tier,
            is_active      = EXCLUDED.is_active,
            updated_at     = now()";

    /// <summary>Flag sinxronizasiyasının silmə addımı.</summary>
    public const string DeleteFlagsSql =
        "DELETE FROM kompasos.position_permissions WHERE position_id = @id";

    /// <summary>
    /// Flag sinxronizasiyasının yazma addımı. <c>granted</c> açıq şəkildə <c>TRUE</c>
    /// göndərilir: cədvəl həm verilmiş, həm də (gələcəkdə) açıq şəkildə RƏDD edilmiş
    /// sətirləri daşıya bilir, biz isə yalnız verilənləri yazırıq.
    /// </summary>
    public const string InsertFlagSql = @"
        INSERT INTO kompasos.position_permissions (position_id, flag_code, granted)
        VALUES (@id, @key, TRUE)
        ON CONFLICT (position_id, flag_code) DO UPDATE SET granted = TRUE";

    /// <summary>
    /// Flag oxusu. <c>granted = TRUE</c> filtri MƏCBURİDİR — açıq şəkildə rədd edilmiş
    /// sətir (<c>granted = false</c>) icazə kimi bərpa olunsaydı, geri alma tərsinə işləyərdi.
    /// </summary>
    public const string SelectFlagsSql =
        "SELECT flag_code FROM kompasos.position_permissions WHERE position_id = @id AND granted = TRUE";

    private async Task LoadFlagsAsync(NpgsqlConnection conn, Position position, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(SelectFlagsSql, conn);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = position.Id;
        var keys = new List<string>();
        await using (var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                keys.Add(r.GetString(0));
        }

        // BƏRPA «GRANT» DEYİL.
        //
        // Nə sınmışdı: burada hər flag üçün `position.Grant(sintetikRootAktor, …)`
        // çağırılırdı. `Grant` Strict Hierarchy Guard-ı tətbiq edir — aktor hədəfdən
        // CİDDİ yuxarı olmalıdır. ROOT vəzifəsi yüklənəndə aktor da Root, hədəf də Root
        // olurdu; bərabər pillə `false` verir, yəni HƏR flag rədd edilirdi və Root
        // vəzifəsi yaddaşa SIFIR icazə ilə düşürdü. Jurnalda onlarla «Flag bərpası
        // bloklandı: … → ROOT» sətri qalırdı, proqram isə çökmürdü — sahibkar sadəcə öz
        // sistemində icazəsiz idi. Sintetik id-lər Self-Escalation Guard-ı keçirdi, lakin
        // iyerarxiya qapısını heç nə keçirə bilməzdi, çünki Root-dan yuxarı pillə yoxdur.
        //
        // İndi `RestoreGrantedFlag` işlədilir: aktor qapıları («kim kimə verə bilər»)
        // tətbiq olunmur, çünki saxlanmış sətir artıq baş vermiş faktdır; rolun ÖZÜNƏ xas
        // invariantlar (anti-fraud, kamera-only, cüt nəzarət) isə QALIR — DB dreyfinə
        // qarşı qalxan məhz onlardır.
        foreach (var key in keys)
        {
            if (!PermissionCatalog.ByDbKey.TryGetValue(key, out var permission))
            {
                _log.LogWarning("Naməlum icazə açarı DB-də: {Key} (position {Position})", key, position.Id);
                continue;
            }
            try
            {
                position.RestoreGrantedFlag(permission);
            }
            catch (UnauthorizedAccessException ex)
            {
                // Rol/permission uyğunsuzluğu — DB ilə kod arasında dreyf: bazada rolun
                // PRİNSİPCƏ daşıya bilməyəcəyi flag var (məs. kamera roluna «cərimə kəs»).
                // Susmaqdansa xəbərdarlıq. Bu qol artıq YALNIZ həqiqi dreyfdə işləyir —
                // əvvəl iyerarxiya qapısı ucbatından NORMAL yükləmədə də atəşlənirdi.
                _log.LogWarning(ex, "Flag bərpası bloklandı: {Key} → {Position}", key, position.Code);
            }
        }
    }

    // Ordinal sıra `SelectColumns` ilə birbaşa bağlıdır:
    // 0 id · 1 tenant_id · 2 code · 3 name_az · 4 priority ·
    // 5 is_system · 6 is_camera_type · 7 is_store_tier · 8 is_active
    private static Position ReadPosition(NpgsqlDataReader r)
    {
        var code = r.GetString(2);
        var priority = r.GetInt16(4);
        var isCameraType = r.GetBoolean(6);
        var isStoreTier = r.GetBoolean(7);
        return new Position(
            id: r.GetGuid(0),
            code: code,
            nameAz: r.GetString(3),
            effectiveSystemRole: ResolveRole(code, priority, isCameraType, isStoreTier),
            tenantId: r.IsDBNull(1) ? null : r.GetGuid(1),
            isSystem: r.GetBoolean(5),
            isCameraType: isCameraType,
            isStoreTier: isStoreTier,
            isActive: r.GetBoolean(8));
    }
}
