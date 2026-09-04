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
/// <see cref="IStoreRepository"/> — <c>kompasos.stores</c> üçün Postgres adapteri.
///
/// <para>
/// <b>NİYƏ İNDİ YAZILDI:</b> filial sətrini yaradan yeganə kod yolu ilk-açılış sihirbazı idi
/// (<see cref="SupabaseFirstRunStoreWriter"/>). Quraşdırma bitdikdən sonra yeni filial açmaq,
/// adını düzəltmək və ya bağlanmış filialı sıradan çıxarmaq üçün heç bir port yox idi.
/// </para>
///
/// <para>
/// <b>SQL sabitləri <c>internal const</c>-dur</b> ki, sütun adları testlə KİLİDLƏNSİN —
/// səhv ad runtime-da Postgres <c>42703</c> kimi, yəni yalnız istifadəçi ekranı açanda üzə
/// çıxardı (bax <c>StoreRepositorySchemaShapeTests</c>). Bütün dəyərlər parametrləşdirilib;
/// sətir birləşdirilmiş SQL YOXDUR.
/// </para>
///
/// <para>
/// <b>Tenant izolyasiyası iki qatlıdır:</b> <c>OpenScopedAsync</c> bağlantıda
/// <c>app.tenant_id</c> GUC-unu qurur (RLS), üstəlik hər sorğuda ŞƏRTSİZ
/// <c>tenant_id = @t</c> filtri var.
/// <para>
/// <b>İkinci qat niyə məcburidir:</b> DSN-in Postgres rolu cədvəlin SAHİBİ və ya superuser
/// olduqda RLS BYPASS olunur (<c>FORCE ROW LEVEL SECURITY</c> qoyulmayıbsa) — yəni GUC-a
/// söykənən policy effektiv qapı OLMAYA bilər. Sorğudakı açıq filtr rol/RLS
/// konfiqurasiyasından ASILI OLMADAN işləyir, ona görə konkret tenant scope-u həmişə düzgün
/// süzülür.
/// </para>
/// </para>
///
/// <para>
/// <b>Root scope QADAĞANDIR (fail-closed).</b> Filial BİR şirkətin obyektidir; bu portda
/// cross-tenant «bütün filialları göstər» yolu QƏSDƏN yoxdur. Vendor əvvəlcə şirkəti seçir,
/// sonra <c>TenantScope.Create(seçilmiş tenant)</c> ilə çağırır (bax
/// <c>MonthlyReportsViewModel.ResolveTenantScopeQuiet</c>) — yəni Root sentinel-i buraya
/// heç vaxt çatmır. Əvvəlki variantda Root üçün <c>@t</c> NULL olub filtri söndürürdü;
/// ölü, lakin təhlükəli budaq olduğu üçün çıxarılıb.
/// </para>
/// </summary>
public sealed class SupabaseStoreRepository : TenantScopedRepositoryBase, IStoreRepository
{
    private readonly IConfigManager _config;
    private readonly ILogger<SupabaseStoreRepository> _log;

    public SupabaseStoreRepository(IConfigManager config, ILogger<SupabaseStoreRepository> log)
    {
        _config = config;
        _log = log;
    }

    // ─────────────────────────── SQL ───────────────────────────

    /// <summary>
    /// Oxu sütunları — canlı sxemə kilidlənib. Ordinal sıra <see cref="Read"/>-in
    /// gözləntisidir: sütun əlavə/silinsə mapper səhv sahəni oxuyar və bu, HEÇ BİR xəta
    /// vermədən yanlış data verərdi.
    /// </summary>
    internal const string SelectColumns = @"
        SELECT s.id, s.tenant_id, s.code, s.name, s.brand, s.address, s.timezone,
               s.is_active, s.technical_contact_employee_id
          FROM kompasos.stores s";

    /// <summary>
    /// Siyahı. Sıralama <c>is_active DESC, name</c> — deaktiv filiallar siyahının SONUNDA
    /// toplanır, amma GİZLƏNMİR: «bağlanmış filial yoxa çıxdı» görüntüsü yaranmasın.
    /// </summary>
    internal const string ListSql = SelectColumns + @"
         WHERE s.tenant_id = @t
           AND (@includeInactive OR s.is_active = true)
         ORDER BY s.is_active DESC, s.name";

    internal const string GetByIdSql = SelectColumns + @"
         WHERE s.id = @id AND s.tenant_id = @t";

    /// <summary>
    /// <c>(tenant_id, code)</c> üzrə axtarış — <c>stores_tenant_id_code_key</c> UNIQUE
    /// indeksinin güzgüsü. <c>is_active</c> filtri QƏSDƏN YOXDUR: baza unikallığı deaktiv
    /// sətri də əhatə edir, ona görə süzsəydik «kod boşdur» deyib UNIQUE pozuntusuna
    /// düşərdik.
    /// </summary>
    internal const string FindIdByCodeSql = @"
        SELECT s.id FROM kompasos.stores s
         WHERE s.tenant_id = @t AND s.code = @code
         LIMIT 1";

    internal const string InsertSql = @"
        INSERT INTO kompasos.stores
            (id, tenant_id, code, name, brand, address, timezone, is_active,
             technical_contact_employee_id, created_at, updated_at)
        VALUES (@id, @t, @code, @name, @brand, @addr, @tz, @active, @contact, now(), now())";

    /// <summary>
    /// Redaktə. <c>code</c>, <c>tenant_id</c> və <c>is_active</c> SİYAHIDA YOXDUR.
    /// <para>
    /// <b><c>code</c> niyə dəyişmir:</b> o, insan-oxunaqlı XARİCİ açardır — toplu idxal
    /// CSV-si filialı məhz kodla göstərir (<c>bulk_operations</c> onu UUID-ə çevirir).
    /// Kodun dəyişməsi köhnə kodla gələn faylı sükutla «filial tapılmadı»-ya salardı.
    /// </para>
    /// <para>
    /// <b><c>is_active</c> niyə burada deyil:</b> filialın bağlanması ayrıca audit olunan
    /// qərardır — adı düzəltmək əməliyyatı onu təsadüfən söndürə bilməməlidir
    /// (<see cref="SetActiveSql"/>).
    /// </para>
    /// </summary>
    internal const string UpdateSql = @"
        UPDATE kompasos.stores SET
            name       = @name,
            brand      = @brand,
            address    = @addr,
            timezone   = @tz,
            technical_contact_employee_id = @contact,
            updated_at = now()
         WHERE id = @id AND tenant_id = @t";

    internal const string SetActiveSql = @"
        UPDATE kompasos.stores SET
            is_active  = @active,
            updated_at = now()
         WHERE id = @id AND tenant_id = @t";

    /// <summary>
    /// Postgres-in tanıdığı qurşaq adları. <c>abbrev</c>-lər (<c>CET</c>, <c>MSK</c>…) və
    /// <c>posix/</c> dublikatları süzülür — onlar <c>AT TIME ZONE</c>-da işləsə də,
    /// istifadəçiyə seçim kimi verilməsi mənasız qarışıqlıq yaradardı. <c>UTC</c> açıq
    /// şəkildə saxlanılır.
    /// </summary>
    internal const string ListTimezonesSql = @"
        SELECT name FROM pg_timezone_names
         WHERE (name LIKE '%/%' OR name = 'UTC')
           AND name NOT LIKE 'posix/%'
         ORDER BY name";

    // ─────────────────────────── oxu ───────────────────────────

    public async Task<IReadOnlyList<StoreRecord>> ListAsync(
        TenantScope tenantScope, bool includeInactive, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertNotRoot(tenantScope, "store.list");

        var list = new List<StoreRecord>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListSql, session.Connection);
        AddTenantFilter(cmd, tenantScope);
        cmd.Parameters.Add("@includeInactive", NpgsqlDbType.Boolean).Value = includeInactive;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        return list;
    }

    public async Task<StoreRecord?> GetByIdAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertNotRoot(tenantScope, "store.get_by_id");

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return null;

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(GetByIdSql, session.Connection);
        AddTenantFilter(cmd, tenantScope);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = storeId;

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false)) return null;

        var store = Read(r);
        // WHERE filtri onsuz da tenant-i məhdudlaşdırır; bu assert gələcək refactor həmin
        // filtri itirsə pozuntunun SÜKUTLA deyil, istisna ilə üzə çıxmasını təmin edir.
        AssertTenantMatch(tenantScope, store.TenantId, "store.get_by_id");
        return store;
    }

    public async Task<Guid?> FindIdByCodeAsync(
        TenantScope tenantScope, string code, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertNotRoot(tenantScope, "store.find_by_code");
        if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("Kod boş ola bilməz.", nameof(code));

        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        // Fail-closed: bağlantı yoxdursa «kod boşdur» qaytarmaq təkrar koda YAŞIL İŞIQ
        // yandırardı; sətir sonra UNIQUE pozuntusu ilə düşər və istifadəçi səbəbi görməz.
        if (src is null)
            throw new InvalidOperationException(
                "Postgres bağlantısı konfiqurasiya olunmayıb — filial kodu yoxlanıla bilmədi.");

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(FindIdByCodeSql, session.Connection);
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;
        cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = code;

        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return v is null || v is DBNull ? (Guid?)null : (Guid)v;
    }

    public async Task<IReadOnlyList<string>> ListTimezonesAsync(
        TenantScope tenantScope, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);

        var list = new List<string>();
        var src = await GetSourceAsync(ct).ConfigureAwait(false);
        if (src is null) return list;

        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(ListTimezonesSql, session.Connection);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(r.GetString(0));
        return list;
    }

    // ─────────────────────────── yazı ───────────────────────────

    public async Task InsertAsync(TenantScope tenantScope, StoreRecord store, CancellationToken ct = default)
    {
        if (store is null) throw new ArgumentNullException(nameof(store));
        AssertTenantScope(tenantScope);
        AssertNotRoot(tenantScope, "store.insert");
        AssertTenantMatch(tenantScope, store.TenantId, "store.insert");

        var src = await RequireSourceAsync("filial yaradıla bilmədi", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(InsertSql, session.Connection);
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = store.Id;
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = store.TenantId;
        cmd.Parameters.Add("@code", NpgsqlDbType.Text).Value = store.Code;
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = store.Name;
        cmd.Parameters.Add("@brand", NpgsqlDbType.Text).Value = store.Brand;
        cmd.Parameters.Add("@addr", NpgsqlDbType.Text).Value = (object?)store.Address ?? DBNull.Value;
        cmd.Parameters.Add("@tz", NpgsqlDbType.Text).Value = store.Timezone;
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = store.IsActive;
        cmd.Parameters.Add("@contact", NpgsqlDbType.Uuid).Value =
            (object?)store.TechnicalContactEmployeeId ?? DBNull.Value;

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        _log.LogInformation("STORE_CREATED id={Store} code={Code} tz={Tz}",
            store.Id, store.Code, store.Timezone);
    }

    public async Task UpdateAsync(TenantScope tenantScope, StoreRecord store, CancellationToken ct = default)
    {
        if (store is null) throw new ArgumentNullException(nameof(store));
        AssertTenantScope(tenantScope);
        AssertNotRoot(tenantScope, "store.update");
        AssertTenantMatch(tenantScope, store.TenantId, "store.update");

        var src = await RequireSourceAsync("filial redaktəsi saxlanmadı", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(UpdateSql, session.Connection);
        cmd.Parameters.Add("@name", NpgsqlDbType.Text).Value = store.Name;
        cmd.Parameters.Add("@brand", NpgsqlDbType.Text).Value = store.Brand;
        cmd.Parameters.Add("@addr", NpgsqlDbType.Text).Value = (object?)store.Address ?? DBNull.Value;
        cmd.Parameters.Add("@tz", NpgsqlDbType.Text).Value = store.Timezone;
        cmd.Parameters.Add("@contact", NpgsqlDbType.Uuid).Value =
            (object?)store.TechnicalContactEmployeeId ?? DBNull.Value;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = store.Id;
        AddTenantFilter(cmd, tenantScope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        // 0 sətir = filial yoxdur və ya yad kirayəçiyə aiddir. Sükutla keçsəydik, ekran
        // «yadda saxlanıldı» deyər, baza isə dəyişməzdi.
        if (affected == 0)
            throw new InvalidOperationException(
                $"Filial tapılmadı və ya bu şirkətə aid deyil (id={store.Id}) — redaktə saxlanmadı.");

        _log.LogInformation("STORE_UPDATED id={Store} tz={Tz}", store.Id, store.Timezone);
    }

    public async Task SetActiveAsync(
        TenantScope tenantScope, Guid storeId, bool isActive, CancellationToken ct = default)
    {
        AssertTenantScope(tenantScope);
        AssertNotRoot(tenantScope, "store.set_active");

        var src = await RequireSourceAsync("filialın vəziyyəti dəyişdirilmədi", ct).ConfigureAwait(false);
        await using var session = await src.OpenScopedAsync(tenantScope, ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(SetActiveSql, session.Connection);
        cmd.Parameters.Add("@active", NpgsqlDbType.Boolean).Value = isActive;
        cmd.Parameters.Add("@id", NpgsqlDbType.Uuid).Value = storeId;
        AddTenantFilter(cmd, tenantScope);

        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (affected == 0)
            throw new InvalidOperationException(
                $"Filial tapılmadı və ya bu şirkətə aid deyil (id={storeId}) — vəziyyət dəyişdirilmədi.");

        _log.LogInformation("STORE_ACTIVE_CHANGED id={Store} active={Active}", storeId, isActive);
    }

    // ─────────────────────────── köməkçi ───────────────────────────

    /// <summary>
    /// <c>@t</c> HƏMİŞƏ konkret tenant id-sidir — bypass budağı yoxdur. Root scope daha
    /// əvvəl <see cref="AssertNotRoot"/> ilə kəsilir, ona görə burada
    /// <see cref="TenantScope.TenantId"/> heç vaxt Root sentinel-i olmur.
    /// </summary>
    private static void AddTenantFilter(NpgsqlCommand cmd, TenantScope tenantScope) =>
        cmd.Parameters.Add("@t", NpgsqlDbType.Uuid).Value = tenantScope.TenantId;

    /// <summary>
    /// Filial reyestrində cross-tenant əməliyyat YOXDUR (fail-closed).
    /// <para>
    /// Vendor (Root) hesabatlarda əvvəlcə ŞİRKƏTİ seçir və sonra
    /// <c>TenantScope.Create(seçilmiş tenant)</c> ilə çağırır — yəni Root sentinel-i bu
    /// porta legitim yolla çatmır. Sentinel gəlirsə bu, ya unudulmuş scope, ya da
    /// cross-tenant sızma cəhdidir; hər iki halda sükutlu «bütün filiallar» nəticəsi yox,
    /// görünən istisna doğrudur.
    /// </para>
    /// </summary>
    private static void AssertNotRoot(TenantScope tenantScope, string operation)
    {
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                $"Filial BİR şirkətin obyektidir — «{operation}» Root (vendor) scope-u ilə icra oluna bilməz. " +
                "Əvvəlcə şirkət seçilib TenantScope.Create(...) qurulmalıdır.");
    }

    // Ordinal sıra `SelectColumns` ilə bağlıdır:
    // 0 id · 1 tenant_id · 2 code · 3 name · 4 brand · 5 address · 6 timezone ·
    // 7 is_active · 8 technical_contact_employee_id
    private static StoreRecord Read(NpgsqlDataReader r) =>
        new(Id: r.GetGuid(0),
            TenantId: r.GetGuid(1),
            Code: r.GetString(2),
            Name: r.GetString(3),
            Brand: r.GetString(4),
            Address: r.IsDBNull(5) ? null : r.GetString(5),
            Timezone: r.GetString(6),
            IsActive: r.GetBoolean(7),
            TechnicalContactEmployeeId: r.IsDBNull(8) ? null : r.GetGuid(8));

    /// <summary>
    /// Yazı yolunda DSN yoxluğu fail-CLOSED-dur: sükutla <c>return</c> etsəydik ekran
    /// «filial yaradıldı» deyər, baza isə boş qalardı.
    /// </summary>
    private async Task<NpgsqlDataSource> RequireSourceAsync(string what, CancellationToken ct) =>
        await GetSourceAsync(ct).ConfigureAwait(false)
        ?? throw new InvalidOperationException($"Postgres bağlantısı konfiqurasiya olunmayıb — {what}.");

    private async Task<NpgsqlDataSource?> GetSourceAsync(CancellationToken ct)
    {
        // Y-15: bağlantı hovuzu ARTIQ per-repozitoriya deyil. Mərkəzi
        // NpgsqlDataSourceProvider proses üzrə TƏK NpgsqlDataSource saxlayır (Supabase pooler
        // sessiya limiti tükənmirdi deyə UI donmurdu) və DSN dəyişəndə köhnəsini drain edir.
        var src = await NpgsqlDataSourceProvider.For(_config).GetAsync(ct).ConfigureAwait(false);
        if (src is null)
            {
                _log.LogWarning("Postgres DSN yoxdur — filial reyestri repozitoriyası işləmir.");
                return null;
            }
        return src;
    }
}
