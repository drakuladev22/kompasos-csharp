using System;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging.Abstractions;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="SupabaseStoreRepository"/> — sxem müqaviləsi.
///
/// <para>
/// <b>NİYƏ BU TESTLƏR VAR:</b> filial reyestrinin portu bu iterasiyaya qədər ümumiyyətlə
/// yox idi; yeni adapter canlı sxemə qarşı yazılıb. Aşağıdakı testlər cədvəl və sütun
/// adlarını KİLİDLƏYİR ki, səhv ad runtime-da Postgres <c>42703</c> kimi — yəni yalnız
/// vendor ekranı açanda — üzə çıxmasın.
/// </para>
/// </summary>
public class StoreRepositorySchemaShapeTests
{
    // ─────────────── cədvəl / sütun adları ───────────────

    [Theory]
    [InlineData("kompasos.stores")]
    [InlineData("s.id")]
    [InlineData("s.tenant_id")]
    [InlineData("s.code")]
    [InlineData("s.name")]
    [InlineData("s.brand")]
    [InlineData("s.address")]
    [InlineData("s.timezone")]
    [InlineData("s.is_active")]
    [InlineData("s.technical_contact_employee_id")]
    public void Select_Targets_The_Live_Schema(string fragment) =>
        Assert.Contains(fragment, SupabaseStoreRepository.SelectColumns, StringComparison.Ordinal);

    /// <summary>
    /// Oxu sırası mapper-in ordinal gözləntisinə bağlıdır — sütun əlavə/silinsə
    /// <c>Read</c> səhv sahəni oxuyar və bu, HEÇ BİR xəta vermədən yanlış data verər
    /// (məsələn brend sütunu ünvan kimi göstərilər).
    /// </summary>
    [Fact]
    public void Select_Has_Exactly_Nine_Columns()
    {
        var selectList = SupabaseStoreRepository.SelectColumns
            .Split("FROM", StringSplitOptions.None)[0]
            .Replace("SELECT", string.Empty, StringComparison.Ordinal);
        Assert.Equal(9, selectList.Split(',').Length);
    }

    [Theory]
    [InlineData("kompasos.stores")]
    [InlineData("code")]
    [InlineData("name")]
    [InlineData("brand")]
    [InlineData("address")]
    [InlineData("timezone")]
    [InlineData("is_active")]
    [InlineData("technical_contact_employee_id")]
    public void Insert_Targets_The_Live_Schema(string fragment) =>
        Assert.Contains(fragment, SupabaseStoreRepository.InsertSql, StringComparison.Ordinal);

    // ─────────────── unikallıq açarı ───────────────

    /// <summary>
    /// Kod axtarışı <c>stores_tenant_id_code_key</c> UNIQUE indeksinin güzgüsüdür —
    /// yalnız <c>code</c> üzrə axtarsaydıq, BAŞQA şirkətin eyni kodu bu şirkətdə kodu
    /// «tutulmuş» göstərərdi.
    /// </summary>
    [Fact]
    public void Code_Lookup_Is_Scoped_To_The_Tenant()
    {
        Assert.Contains("s.tenant_id = @t", SupabaseStoreRepository.FindIdByCodeSql, StringComparison.Ordinal);
        Assert.Contains("s.code = @code", SupabaseStoreRepository.FindIdByCodeSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Kod axtarışı DEAKTİV sətirləri də görməlidir: baza unikallığı <c>is_active</c>-ə
    /// baxmır, ona görə süzsəydik «kod boşdur» deyib UNIQUE pozuntusuna düşərdik.
    /// </summary>
    [Fact]
    public void Code_Lookup_Does_Not_Filter_By_Active() =>
        Assert.DoesNotContain("is_active", SupabaseStoreRepository.FindIdByCodeSql, StringComparison.Ordinal);

    // ─────────────── redaktənin hüdudları ───────────────

    /// <summary>
    /// <b>ƏSAS REGRESSİYA.</b> <c>code</c> insan-oxunaqlı XARİCİ açardır (toplu idxal CSV-si
    /// filialı məhz kodla göstərir). UPDATE onu dəyişsəydi, köhnə kodla gələn fayl sükutla
    /// «filial tapılmadı»-ya düşərdi.
    /// </summary>
    [Fact]
    public void Update_Never_Touches_The_Code_Column() =>
        Assert.DoesNotContain("code", UpdateSetClause, StringComparison.Ordinal);

    /// <summary>
    /// <c>is_active</c> adi redaktədən dəyişməməlidir — filialın bağlanması ayrıca audit
    /// olunan qərardır, «adı düzəlt» əməliyyatı onu təsadüfən söndürə bilməz.
    /// </summary>
    [Fact]
    public void Update_Never_Touches_The_Active_Flag() =>
        Assert.DoesNotContain("is_active", UpdateSetClause, StringComparison.Ordinal);

    /// <summary>Kirayəçi dəyişdirilməsi (filialın başqa şirkətə «köçürülməsi») mümkün deyil.</summary>
    [Fact]
    public void Update_Never_Touches_The_Tenant_Column() =>
        Assert.DoesNotContain("tenant_id", UpdateSetClause, StringComparison.Ordinal);

    [Theory]
    [InlineData("name")]
    [InlineData("brand")]
    [InlineData("address")]
    [InlineData("timezone")]
    [InlineData("technical_contact_employee_id")]
    public void Update_Writes_The_Editable_Columns(string column) =>
        Assert.Contains(column, UpdateSetClause, StringComparison.Ordinal);

    /// <summary>
    /// <c>SET … WHERE</c> arasındakı hissə — yəni HƏQİQƏTƏN dəyişdirilən sütunlar.
    /// <c>WHERE</c> qolunu daxil etsəydik, oradakı <c>tenant_id = @t</c> filtri
    /// «tenant dəyişdirilir» kimi yanlış oxunardı.
    /// </summary>
    private static string UpdateSetClause =>
        SupabaseStoreRepository.UpdateSql
            .Split(" SET", StringSplitOptions.None)[1]
            .Split("WHERE", StringSplitOptions.None)[0];

    /// <summary>Hər yazı <c>updated_at</c>-i irəli aparır — sətrin nə vaxt dəyişdiyi itməsin.</summary>
    [Fact]
    public void Update_Bumps_UpdatedAt() =>
        Assert.Contains("updated_at = now()", SupabaseStoreRepository.UpdateSql, StringComparison.Ordinal);

    [Fact]
    public void SetActive_Bumps_UpdatedAt() =>
        Assert.Contains("updated_at = now()", SupabaseStoreRepository.SetActiveSql, StringComparison.Ordinal);

    // ─────────────── silmə YOXDUR ───────────────

    /// <summary>
    /// <b>ƏSAS REGRESSİYA.</b> Davamiyyət, cərimə, növbə və tabel sətirləri <c>store_id</c>
    /// ilə bu cədvələ bağlıdır — <c>DELETE</c> həmin tarixçəni sahibsiz qoyardı. Deaktivlik
    /// yeganə «sıradan çıxarma» yoludur.
    /// </summary>
    [Theory]
    [InlineData("Insert")]
    [InlineData("Update")]
    [InlineData("SetActive")]
    [InlineData("List")]
    [InlineData("GetById")]
    [InlineData("FindIdByCode")]
    public void No_Sql_Statement_Deletes_A_Store(string which) =>
        Assert.DoesNotContain("DELETE", SqlOf(which), StringComparison.OrdinalIgnoreCase);

    // ─────────────── tenant izolyasiyası ───────────────

    /// <summary>
    /// Hər oxu/yazı sorğusunda açıq <c>tenant_id</c> filtri olmalıdır — RLS GUC-una ƏLAVƏ
    /// qat. Zərurət: DSN-in Postgres rolu cədvəlin sahibi/superuser olduqda RLS bypass
    /// edilir, yəni GUC-a söykənən policy tək qapı sayıla bilməz.
    /// </summary>
    [Theory]
    [InlineData("List")]
    [InlineData("GetById")]
    [InlineData("Update")]
    [InlineData("SetActive")]
    [InlineData("FindIdByCode")]
    public void Tenant_Filter_Is_Present(string which) =>
        Assert.Contains("tenant_id = @t", SqlOf(which), StringComparison.Ordinal);

    /// <summary>
    /// <b>ƏSAS REGRESSİYA.</b> Filtrin ŞƏRTSİZ olması: <c>(@t::uuid IS NULL OR …)</c> kimi
    /// bypass budağı olmamalıdır. Belə budaq Root scope-da (və ya <c>@t</c> doldurulmamış
    /// hər hansı refactor-da) filtri SÜKUTLA söndürüb bütün kirayəçilərin filiallarını
    /// qaytarardı.
    /// </summary>
    [Theory]
    [InlineData("List")]
    [InlineData("GetById")]
    [InlineData("Update")]
    [InlineData("SetActive")]
    [InlineData("FindIdByCode")]
    public void Tenant_Filter_Has_No_Bypass_Branch(string which) =>
        Assert.DoesNotContain("IS NULL OR", SqlOf(which), StringComparison.Ordinal);

    private static string SqlOf(string which) => which switch
    {
        "List" => SupabaseStoreRepository.ListSql,
        "GetById" => SupabaseStoreRepository.GetByIdSql,
        "Update" => SupabaseStoreRepository.UpdateSql,
        "SetActive" => SupabaseStoreRepository.SetActiveSql,
        "FindIdByCode" => SupabaseStoreRepository.FindIdByCodeSql,
        "Insert" => SupabaseStoreRepository.InsertSql,
        _ => SupabaseStoreRepository.ListTimezonesSql,
    };

    // ─────────────── parametrləşdirmə ───────────────

    /// <summary>
    /// Heç bir SQL sabiti sətir interpolasiyası/birləşdirmə izi daşımamalıdır — bütün
    /// dəyərlər <c>@parametr</c> ilə keçir (Python versiyasındakı təhlükəsizlik tələbi).
    /// </summary>
    [Theory]
    [InlineData("Insert")]
    [InlineData("Update")]
    [InlineData("SetActive")]
    [InlineData("List")]
    [InlineData("GetById")]
    [InlineData("FindIdByCode")]
    [InlineData("ListTimezones")]
    public void Sql_Uses_Only_Bound_Parameters(string which)
    {
        var sql = SqlOf(which);
        Assert.DoesNotContain("{", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("' +", sql, StringComparison.Ordinal);
    }

    // ─────────────── qurşaq siyahısı ───────────────

    /// <summary>
    /// Qurşaq adları POSTGRES-in öz kataloqundan gəlməlidir. Windows
    /// <c>TimeZoneInfo</c> adları («Azerbaijan Standard Time») <c>AT TIME ZONE</c>-da
    /// tanınmır — belə dəyər yazılsaydı, xəta filial redaktəsində yox, aylar sonra gündəlik
    /// tabel açılanda üzə çıxardı.
    /// </summary>
    [Fact]
    public void Timezones_Come_From_The_Postgres_Catalog() =>
        Assert.Contains("pg_timezone_names", SupabaseStoreRepository.ListTimezonesSql, StringComparison.Ordinal);

    // ─────────────── Root scope fail-closed ───────────────

    /// <summary>
    /// <b>ƏSAS REGRESSİYA.</b> Filial BİR şirkətin obyektidir — bu portda cross-tenant
    /// «bütün filialları göstər» yolu YOXDUR.
    ///
    /// <para>
    /// Vendor (Root sessiya) hesabatlarda əvvəlcə ŞİRKƏTİ seçir və sonra
    /// <c>TenantScope.Create(seçilmiş tenant)</c> ilə çağırır, yəni Root sentinel-i buraya
    /// legitim yolla çatmır. Sentinel gəlirsə bu, ya unudulmuş scope, ya cross-tenant sızma
    /// cəhdidir — hər iki halda sükutlu «hamısı» nəticəsi yox, görünən istisna doğrudur.
    /// </para>
    /// <para>
    /// Yoxlama DB-siz aparılır: Root qapısı bağlantı açılmazdan ƏVVƏL işləyir.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Root_Scope_Cannot_Read_The_Store_Registry()
    {
        var repo = NewRepository();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.ListAsync(TenantScope.Root, includeInactive: true));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.GetByIdAsync(TenantScope.Root, Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.FindIdByCodeAsync(TenantScope.Root, "BAKI-01"));
    }

    [Fact]
    public async Task Root_Scope_Cannot_Write_To_The_Store_Registry()
    {
        var repo = NewRepository();
        var store = new StoreRecord(
            Guid.NewGuid(), Guid.NewGuid(), "BAKI-01", "Nizami", "Enza Home", null, "Asia/Baku", true);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.InsertAsync(TenantScope.Root, store));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.UpdateAsync(TenantScope.Root, store));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.SetActiveAsync(TenantScope.Root, store.Id, isActive: false));
    }

    private static SupabaseStoreRepository NewRepository() =>
        new(new NoDsnConfigManager(), NullLogger<SupabaseStoreRepository>.Instance);

    /// <summary>DSN-siz konfiq — Root qapısı bağlantıdan əvvəl işlədiyi üçün kifayətdir.</summary>
    private sealed class NoDsnConfigManager : IConfigManager
    {
        public bool Exists => false;
        public string ConfigFilePath => "(test)";
        public Task<KompasConfig?> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult<KompasConfig?>(null);
    }
}
