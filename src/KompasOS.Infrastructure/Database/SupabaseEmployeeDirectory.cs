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

public sealed class SupabaseEmployeeDirectory : TenantScopedRepositoryBase, IEmployeeDirectory
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseEmployeeDirectory> _log;
    // PERF: sxema runtime-də dəyişmir — kolonlar bir dəfə DB-dən oxunub cache edilir.
    // Əvvəllər hər ListActiveAsync() üçün əlavə information_schema round-trip olurdu.
    private volatile HashSet<string>? _cachedColumns;
    private volatile HashSet<string>? _cachedPositionColumns;
    // PERF: nameExpr də sabit qalır (kolonlar dəyişmirsə) — SQL string yenidən qurulmasın.
    // Wave 7: sxemada `tenant_id` sütunu olub-olmaması SQL-in şəklini dəyişir — iki
    // ayrı cache açarı saxlanılır (tenant-scope-lu və tenant-siz köhnə çağırış).
    private string? _cachedSqlWithTenant;
    private string? _cachedSqlNoTenant;
    private bool _hasTenantColumn;

    public SupabaseEmployeeDirectory(IConfigManager config, ILogger<SupabaseEmployeeDirectory> log)
    {
        _config = config;
        _log = log;
    }

    /// <summary>Wave 7-dən əvvəlki tenant-siz oxu — cross-tenant sızma riski var.</summary>
    [Obsolete("Wave 7: tenant scope məcburidir — TenantScope overload-una keç (TENANT_ISOLATION_ANALYSIS §2.2)")]
    public Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(CancellationToken cancellationToken = default) =>
        ListActiveAsync(TenantScope.Root, cancellationToken);

    /// <summary>
    /// Tenant-scope-lu oxu. Sxema-adaptiv: bəzi legacy tenant miqrasiyalarında
    /// <c>kompasos.employees</c> hələ <c>tenant_id</c> sütununa malik deyil — bu halda filter
    /// atılır, mövcud davranış (RLS-ə tabe) qorunur. Sütun mövcuddursa Root scope halında
    /// <c>@tenantId</c> NULL göndərilir və planlaşdırıcı ikinci qolu buraxır; adi scope halında
    /// <c>WHERE tenant_id = @tenantId</c> tətbiq edilir (SPEC L353 RLS policy ilə uyğun).
    /// </summary>
    public async Task<IReadOnlyList<EmployeeSummary>> ListActiveAsync(TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null) return Array.Empty<EmployeeSummary>();
        var list = new List<EmployeeSummary>();
        try
        {
            await using var conn = await src.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            await EnsureSqlCacheAsync(conn, cancellationToken).ConfigureAwait(false);
            var sql = _hasTenantColumn ? _cachedSqlWithTenant! : _cachedSqlNoTenant!;

            await using var cmd = new NpgsqlCommand(sql, conn);
            if (_hasTenantColumn)
            {
                // Root scope: NULL göndər → filter praktik olaraq keçilir.
                cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value =
                    tenantScope.IsRoot ? (object)DBNull.Value : tenantScope.TenantId;
            }
            await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var id = r.GetGuid(0);
                var name = r.IsDBNull(1) ? id.ToString() : r.GetString(1);
                var rawRole = r.IsDBNull(2) ? null : r.GetString(2);
                // Senior review #1 fix: burada ayrıca ParseRole vardı və `MAGAZA_MENECERI`
                // kodunu tanımırdı → Mağaza Meneceri HR siyahısında «Satıcı» görünürdü.
                // İndi vahid RoleCodeParser. Naməlum kod → sətir SİYAHIYA SALINMIR:
                // səhv rolla göstərmək istifadəçini yanıldır və seçildikdə səlahiyyət
                // qərarına təsir edir; CRITICAL log ilə admin xəbərdar olur.
                // BUG FIX: əvvəl yalnız `RoleCodeParser` yoxlanırdı və fərdi vəzifəyə
                // (KASSIR, ANBARDAR…) təyin olunmuş HƏR işçi siyahıdan sükutla düşürdü.
                SystemRole role;
                try
                {
                    role = SupabasePositionRepository.ResolveRole(
                        rawRole ?? string.Empty,
                        r.IsDBNull(5) ? (short)4 : r.GetInt16(5),
                        !r.IsDBNull(6) && r.GetBoolean(6),
                        !r.IsDBNull(7) && r.GetBoolean(7));
                }
                catch (NotSupportedException ex)
                {
                    _log.LogCritical(ex,
                        "UNKNOWN_ROLE '{Code}' employee={Emp} — işçi siyahıdan çıxarıldı. " +
                        "kompasos.positions sətrində `priority` 0..4 aralığında olmalıdır.",
                        rawRole, id);
                    continue;
                }
                var position = r.IsDBNull(3) ? null : r.GetString(3);
                var storeId = r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4);
                list.Add(new EmployeeSummary(id, name, role, position, storeId));
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "İşçi siyahısı alınmadı — RLS və ya sxema uyğunsuzluğu ola bilər.");
        }
        return list;
    }

    // ─────────────── BİR FİLİALIN işçiləri («filiala tapşırıq» axını) ─────────────── //

    /// <summary>
    /// <see cref="IEmployeeDirectory.ListActiveByStoreAsync"/> sorğusunun forması — SAF funksiya,
    /// DB olmadan testlənə bilsin deyə ayrılıb (<c>SupabaseAnnouncementRepository.ListActiveSqlFor</c>
    /// naxışı).
    ///
    /// <para>
    /// <b><paramref name="roleExpr"/> və <paramref name="positionNameExpr"/> istifadəçi girişi
    /// DEYİL:</b> onlar <see cref="PositionSchemaResolver"/>-in <c>information_schema</c>-dan
    /// oxuduğu SÜTUN ADLARINDAN qurulur (canlı sxemdə <c>UPPER(p.code)</c> / <c>p.name_az</c>).
    /// Sorğunun DƏYƏR daşıyan hər hissəsi — kirayəçi və filial — parametrdir.
    /// </para>
    ///
    /// <para>
    /// <b><see cref="IEmployeeDirectory.ListActiveAsync(TenantScope, CancellationToken)"/>-dan
    /// FƏRQLƏR:</b>
    /// <list type="bullet">
    ///   <item><c>LIMIT</c> YOXDUR — həmin metoddakı <c>LIMIT 200</c> məhz bu axında filialın
    ///     menecerini siyahıdan sala bilərdi (interfeys şərhi); bir filialın işçi sayı isə
    ///     onsuz da kiçikdir.</item>
    ///   <item><c>data_anonymized_at IS NULL</c> ƏLAVƏ edilib — anonimləşdirilmiş keçmiş işçi
    ///     («Anonimləşdirilib» adı ilə) filialın məsul şəxsi ola bilməz
    ///     (<c>PostgresReportRecipientDirectory</c> ilə eyni süzgəc).</item>
    ///   <item>Sıra <c>last_name, first_name</c>-dir: siyahı insana da göstərilə bilər, ad sırası
    ///     sabit olmalıdır.</item>
    /// </list>
    /// </para>
    /// </summary>
    internal static string BuildListActiveByStoreSql(string roleExpr, string positionNameExpr) => $@"
        SELECT e.id,
               COALESCE(NULLIF(TRIM(COALESCE(e.first_name, '') || ' ' || COALESCE(e.last_name, '')), ''), e.id::text),
               {roleExpr},
               {positionNameExpr},
               e.store_id,
               -- Fərdi (custom) vəzifə üçün rol həlli: kanonik kod tapılmayanda
               -- `SupabasePositionRepository.ResolveRole` prioritet + iki bayraqla
               -- effektiv sistem rolunu tapır. Bunlarsız KASSIR/ANBARDAR kimi
               -- kirayəçiyə xas vəzifəsi olan bir sətir BÜTÜN filial siyahısını
               -- istisna ilə dağıdırdı.
               COALESCE(p.priority, 4)           AS role_priority,
               COALESCE(p.is_camera_type, FALSE) AS role_is_camera,
               COALESCE(p.is_store_tier, FALSE)  AS role_is_store_tier
          FROM kompasos.employees e
          LEFT JOIN kompasos.positions p ON p.id = e.position_id
         WHERE e.tenant_id = @tenantId
           AND e.store_id = @storeId
           AND e.is_active = TRUE
           AND e.data_anonymized_at IS NULL
         ORDER BY e.last_name, e.first_name";

    /// <summary>
    /// BİR FİLİALIN aktiv işçiləri — «filiala tapşırıq» axınında filialın
    /// <see cref="SystemRole.StoreManager"/>-ini tapmaq üçün (qərarı use case verir, bu port
    /// yalnız DOĞRU siyahını qaytarır).
    ///
    /// <para>
    /// <b>Root scope FAIL-CLOSED rədd edilir</b> — <see cref="ListActiveAsync(TenantScope, CancellationToken)"/>-dan
    /// FƏRQLİ olaraq (orada Root bootstrap/canary üçün bilərəkdən açıqdır). Səbəb: bu siyahının
    /// yeganə istehlakçısı «filialın MƏSUL şəxsi kimdir» sualıdır və cavab kirayəçi sərhədini
    /// keçə bilməz — başqa şirkətin menecerini tapıb ona tapşırıq yazmaq audit izini yalanlayardı.
    /// Root sessiyada şirkət hələ seçilməyibsə <c>ICurrentActorContext</c> məhz
    /// <see cref="TenantScope.Root"/> qaytarır, yəni bu istisna «əvvəlcə şirkəti seç» halının
    /// görünən formasıdır.
    /// </para>
    ///
    /// <para>
    /// <b>Bu metod istisnaları UDMUR</b> — <see cref="ListActiveAsync(TenantScope, CancellationToken)"/>
    /// kimi <c>catch</c> + qismən siyahı DEYİL. Login seçicisində qısalmış siyahı istifadəçiyə
    /// dərhal görünür («adım yoxdur» → manual giriş), burada isə qısalmış siyahı
    /// <c>StoreManagerMissing</c>-ə çevrilir və istifadəçi MÖVCUD OLMAYAN problemi
    /// («filiala menecer təyin edilməyib») həll etməyə göndərilir.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<EmployeeSummary>> ListActiveByStoreAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);

        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                "Root (cross-tenant) scope ilə filialın işçiləri oxuna bilməz — filialın məsul " +
                "şəxsi bir kirayəçinin daxili faktıdır. Root sessiyada əvvəlcə şirkət seçilməlidir.");

        if (storeId == Guid.Empty)
            throw new ArgumentException(
                "Filial seçilməlidir — boş store ID ilə filialın işçiləri oxuna bilməz.", nameof(storeId));

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false);
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — filialın işçiləri oxuna bilmədi.");

        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);

        // Rol sütununun adı sxem versiyasına görə dəyişir (canlı bazada `code`) — layihənin
        // TƏK mənbəyi PositionSchemaResolver-dir; burada ikinci bir kəşf məntiqi yazılmır.
        var schema = await PositionSchemaResolver
            .GetSchemaAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        if (schema.RoleColumnExpr == PositionSchemaResolver.RoleFallbackExpr)
            throw new InvalidOperationException(
                "kompasos.positions cədvəlində rol sütunu (code/role_code/role/system_role) tapılmadı — " +
                "filialın meneceri müəyyən edilə bilməz. Fallback SEÇİLMİR: o, hər kəsi «Satıcı» " +
                "edərdi və nəticə «filiala menecer təyin edilməyib» kimi görünərdi.");

        var sql = BuildListActiveByStoreSql(schema.RoleColumnExpr, schema.PositionNameExpr);

        var list = new List<EmployeeSummary>();
        await using var cmd = new NpgsqlCommand(sql, session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@storeId", NpgsqlDbType.Uuid).Value = storeId;

        NpgsqlDataReader r;
        try
        {
            r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException px) when (px.SqlState == PostgresErrorCodes.UndefinedColumn)
        {
            // Legacy sxem: `data_anonymized_at`/`store_id`/`tenant_id` yoxdur. Sükutla süzgəci
            // atmaq QADAĞANDIR — açıq mesajla eskalasiya edilir.
            throw new InvalidOperationException(
                "kompasos.employees sxemi gözlənilən sütunları daşımır (tenant_id / store_id / " +
                "is_active / data_anonymized_at) — filialın işçiləri oxuna bilmədi. Miqrasiyaları icra edin.", px);
        }

        await using (r)
        {
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var id = r.GetGuid(0);
                var rawRole = r.IsDBNull(2) ? null : r.GetString(2);

                // Naməlum/boş rol kodu SÜZÜLÜB ATILMIR (ListActiveAsync-dən fərq): atılan sətir
                // məhz filialın meneceri ola bilər və nəticə «menecer yoxdur» kimi oxunardı —
                // yəni səhv, amma tamamilə inandırıcı cavab. Fail-closed + göstərişli mesaj.
                //
                // BUG FIX: əvvəl burada YALNIZ `RoleCodeParser` (7 kanonik kod) yoxlanırdı,
                // yəni məhsulun özünün yaratdığı hər fərdi vəzifə (KASSIR, ANBARDAR…) bütün
                // filial siyahısını istisna ilə dağıdırdı. İndi rol vahid mənbədən —
                // prioritet + iki bayraq da nəzərə alınmaqla — həll olunur.
                SystemRole role;
                try
                {
                    role = SupabasePositionRepository.ResolveRole(
                        rawRole ?? string.Empty,
                        r.IsDBNull(5) ? (short)4 : r.GetInt16(5),
                        !r.IsDBNull(6) && r.GetBoolean(6),
                        !r.IsDBNull(7) && r.GetBoolean(7));
                }
                catch (NotSupportedException ex)
                {
                    _log.LogCritical(ex,
                        "UNKNOWN_ROLE '{Code}' employee={Emp} store={Store} — filialın işçi siyahısı qurula bilmədi.",
                        rawRole, id, storeId);
                    throw new InvalidOperationException(
                        $"Filialın işçisinin ({id}) vəzifəsi tanınmır: «{rawRole ?? "(boş)"}». " +
                        "kompasos.positions sətrində `priority` 0..4 aralığında olmalıdır.", ex);
                }

                list.Add(new EmployeeSummary(
                    id,
                    r.IsDBNull(1) ? id.ToString() : r.GetString(1),
                    role,
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4)));
            }
        }

        return list;
    }

    /// <summary>
    /// Deaktiv işçilər — forması testlə kilidlənir. Sütun ifadələri <see cref="PositionSchemaResolver"/>-in
    /// kəşf etdiyi SABİT siyahıdandır, dəyərlər (kirayəçi) parametrdir. <c>LIMIT 200</c> —
    /// ekran siyahısının sığdırma həddi (aktiv siyahı ilə eyni, CLAUDE.md §5).
    /// </summary>
    internal static string BuildListInactiveSql(string roleExpr, string positionNameExpr) => $@"
        SELECT e.id,
               COALESCE(NULLIF(TRIM(COALESCE(e.first_name, '') || ' ' || COALESCE(e.last_name, '')), ''), e.id::text),
               {roleExpr},
               {positionNameExpr},
               e.store_id,
               COALESCE(p.priority, 4)           AS role_priority,
               COALESCE(p.is_camera_type, FALSE) AS role_is_camera,
               COALESCE(p.is_store_tier, FALSE)  AS role_is_store_tier
          FROM kompasos.employees e
          LEFT JOIN kompasos.positions p ON p.id = e.position_id
         WHERE e.tenant_id = @tenantId
           AND e.is_active = FALSE
           AND e.data_anonymized_at IS NULL
         ORDER BY e.last_name, e.first_name
         LIMIT 200";

    public async Task<IReadOnlyList<EmployeeSummary>> ListInactiveAsync(
        TenantScope tenantScope, CancellationToken cancellationToken = default)
    {
        AssertTenantScope(tenantScope);
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                "Root (cross-tenant) scope ilə deaktiv işçilər oxuna bilməz — əvvəlcə şirkət seçilməlidir.");

        var src = await GetSourceAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — deaktiv işçilər oxuna bilmədi.");
        await using var session = await src.OpenScopedAsync(tenantScope, cancellationToken).ConfigureAwait(false);

        var schema = await PositionSchemaResolver
            .GetSchemaAsync(session.Connection, cancellationToken).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            BuildListInactiveSql(schema.RoleColumnExpr, schema.PositionNameExpr), session.Connection);
        cmd.Parameters.Add("@tenantId", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;

        var list = new List<EmployeeSummary>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = r.GetGuid(0);
            var rawRole = r.IsDBNull(2) ? null : r.GetString(2);
            SystemRole role;
            try
            {
                role = SupabasePositionRepository.ResolveRole(
                    rawRole ?? string.Empty,
                    r.IsDBNull(5) ? (short)4 : r.GetInt16(5),
                    !r.IsDBNull(6) && r.GetBoolean(6),
                    !r.IsDBNull(7) && r.GetBoolean(7));
            }
            catch (NotSupportedException ex)
            {
                // Aktiv siyahı ilə eyni: rolu tanınmayan sətir səhv rolla göstərilmir.
                _log.LogCritical(ex, "UNKNOWN_ROLE '{Code}' employee={Emp} — deaktiv siyahıdan çıxarıldı.", rawRole, id);
                continue;
            }
            list.Add(new EmployeeSummary(
                id,
                r.IsDBNull(1) ? id.ToString() : r.GetString(1),
                role,
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? (Guid?)null : r.GetGuid(4)));
        }
        return list;
    }

    private async Task EnsureSqlCacheAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        if (_cachedSqlWithTenant is not null && _cachedSqlNoTenant is not null) return;

        var columns = _cachedColumns
            ?? await DiscoverColumnsAsync(conn, ct).ConfigureAwait(false);
        _cachedColumns = columns;
        _hasTenantColumn = columns.Contains("tenant_id");

        // Ada uyğun ən yaxşı sütunu seç: full_name → display_name → name → first+last → username → id
        // (bütün sütunlara `e.` prefiksi verilir — join edilmiş SQL-də ambiguity qarşısı üçün)
        string nameExpr;
        if (columns.Contains("full_name")) nameExpr = "e.full_name";
        else if (columns.Contains("display_name")) nameExpr = "e.display_name";
        else if (columns.Contains("name")) nameExpr = "e.name";
        else if (columns.Contains("first_name") && columns.Contains("last_name"))
            nameExpr = "COALESCE(e.first_name || ' ' || e.last_name, e.first_name, e.last_name)";
        else if (columns.Contains("username")) nameExpr = "e.username";
        else nameExpr = "e.id::text";

        // Kompas sxemasında rol employees-də deyil, positions cədvəlinin
        // role/role_code/system_role sütunundadır. Employees→Positions LEFT JOIN
        // ilə çıxarıb ParseRole-ə veririk. Position adı da eyni join-dan gəlir.
        var positionCols = _cachedPositionColumns ?? await DiscoverPositionColumnsAsync(conn, ct).ConfigureAwait(false);
        _cachedPositionColumns = positionCols;

        // ── SÜTUN AŞKARLAMASI `PositionSchemaResolver`-DƏNDİR — BURADA TƏKRARLANMIR ──
        //
        // NƏ SINMIŞDI: bu sinif eyni məntiqi ÖZÜ yazırdı və siyahısı natamam idi:
        //     rol  → role_code / role / system_role            (`code` YOX idi)
        //     ad   → title / name / display_name               (`name_az` YOX idi)
        // Bizim sxemdə isə məhz `code` və `name_az` var. Nəticədə hər iki axtarış `null`
        // qaytarırdı və SQL `'SELLER'::text` sabitinə düşürdü — yəni İşçi İdarəsi siyahısında
        // CEO da, HR Admin də, hamı «Satıcı» görünürdü, vəzifə sütunu isə boş idi.
        //
        // Login yolu eyni qüsuru DAŞIMIRDI, çünki o, `PositionSchemaResolver`-dən keçir və
        // orada hər iki fallback var. İki paralel implementasiya — biri natamam: səhv məhz
        // buradan doğurdu. İndi TƏK mənbə var.
        //
        // Bu, layihədə eyni sinfin təkrarıdır: `RoleCodeParser` da vaxtilə dörd ayrı
        // implementasiyadan bir mənbəyə yığılmışdı (bax həmin sinfin başlığı).
        var roleColumnExpr = await PositionSchemaResolver
            .GetRoleColumnExpressionAsync(conn, ct).ConfigureAwait(false);
        var positionNameExpr = await PositionSchemaResolver
            .GetPositionNameExpressionAsync(conn, ct).ConfigureAwait(false);

        // Rol sütunu HƏQİQƏTƏN tapıldımı — tapılmayıbsa join qurmağın mənası yoxdur.
        var hasRealRoleColumn = await PositionSchemaResolver
            .IsRoleColumnResolvedAsync(conn, ct).ConfigureAwait(false);
        var hasRealNameColumn = !string.Equals(positionNameExpr, "NULL::text", StringComparison.Ordinal);

        string roleExpr, positionExpr, joinExpr;
        if (columns.Contains("position_id") && (hasRealRoleColumn || hasRealNameColumn))
        {
            joinExpr = " LEFT JOIN kompasos.positions p ON p.id = e.position_id";

            // `COALESCE(..., 'SELLER')` SAXLANILIR: `positions` sətri olmayan işçi üçün
            // (silinmiş vəzifə, yarımçıq import) sorğu NULL qaytarmamalıdır — `ResolveRole`
            // sonra prioritetlə effektiv rolu tapır.
            roleExpr = hasRealRoleColumn ? $"COALESCE({roleColumnExpr}, 'SELLER')" : "'SELLER'::text";
            positionExpr = positionNameExpr;
        }
        else
        {
            joinExpr = string.Empty;
            roleExpr = columns.Contains("role") ? "role"
                : columns.Contains("role_code") ? "role_code"
                : columns.Contains("system_role") ? "system_role" : "'SELLER'::text";
            positionExpr = columns.Contains("position") ? "position" : "NULL::text";
        }
        var hasIsActive = columns.Contains("is_active");
        // ui-p1 tələbi (EmployeesListView "Mağaza" sütunu, bax IEmployeeDirectory.cs
        // EmployeeSummary.StoreId şərhi) — sütun yoxdursa NULL, boş siyahı YOX.
        var storeIdExpr = columns.Contains("store_id") ? "e.store_id" : "NULL::uuid";

        // Rol meta-üçlüyü: fərdi (custom) vəzifələr üçün `ResolveRole`-un tələb etdiyi
        // prioritet + iki bayraq. `positions` join olunmayan sxemdə həmin sütunlar YOXDUR,
        // ona görə sabitlə əvəzlənir (Satıcı pilləsi) — sorğu 42703 ilə sınmasın.
        var roleMetaExpr = joinExpr.Length > 0
            ? "COALESCE(p.priority, 4), COALESCE(p.is_camera_type, FALSE), COALESCE(p.is_store_tier, FALSE)"
            : "4::smallint, FALSE, FALSE";

        var selectExpr = $"SELECT e.id, COALESCE({nameExpr}, e.id::text), {roleExpr}, {positionExpr}, {storeIdExpr}, {roleMetaExpr} " +
                         $"FROM kompasos.employees e{joinExpr}";
        var orderLimit = " ORDER BY 2 LIMIT 200";

        // Tenant-siz variant köhnə obsoleted qol üçün saxlanılır.
        _cachedSqlNoTenant = selectExpr + (hasIsActive ? " WHERE e.is_active = TRUE" : string.Empty) + orderLimit;

        if (_hasTenantColumn)
        {
            // Root scope üçün NULL-OR-match — planner ikinci qolu tenantId NULL-da buraxır.
            var where = hasIsActive
                ? " WHERE e.is_active = TRUE AND (@tenantId::uuid IS NULL OR e.tenant_id = @tenantId)"
                : " WHERE (@tenantId::uuid IS NULL OR e.tenant_id = @tenantId)";
            _cachedSqlWithTenant = selectExpr + where + orderLimit;
        }
        else
        {
            // Sütun yoxdursa filter parametri də verilmir — bir SQL variantı işlədilir.
            _cachedSqlWithTenant = _cachedSqlNoTenant;
        }
    }

    private static async Task<HashSet<string>> DiscoverColumnsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = new NpgsqlCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema='kompasos' AND table_name='employees'", conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            set.Add(r.GetString(0));
        return set;
    }

    private static async Task<HashSet<string>> DiscoverPositionColumnsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT column_name FROM information_schema.columns WHERE table_schema='kompasos' AND table_name='positions'", conn);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
                set.Add(r.GetString(0));
        }
        catch { /* positions cədvəli yoxdursa boş dəst qaytarılır — legacy sxema yolu */ }
        return set;
    }

    // ParseRole SİLİNDİ — vahid mənbə: KompasOS.Core.Domain.Auth.RoleCodeParser (review #1).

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
