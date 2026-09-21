#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Interfaces;

namespace KompasOS.Core.UseCases;

/// <summary>
/// Filial (mağaza) reyestrinin idarəetməsi — yaratma, redaktə, deaktiv/bərpa.
///
/// <para>
/// <b>NİYƏ LAZIM OLDU:</b> filial sətri YALNIZ ilk-açılış sihirbazında yaradıla bilirdi.
/// Quraşdırmadan sonra vendorun yeni filial açmaq üçün bazaya əl ilə <c>INSERT</c> etməkdən
/// başqa yolu yox idi — nə port, nə use case, nə ekran vardı.
/// </para>
///
/// <para>
/// <b>SƏLAHİYYƏT SEÇİMİ — <see cref="Permission.CanManagePositions"/> («can_manage_positions»).</b>
/// Kataloqda filial üçün ayrıca flag YOXDUR (64 flag-in heç biri
/// <c>can_manage_stores</c> deyil; ən yaxın adlar — <c>can_conduct_store_audit</c> —
/// əməliyyat fəaliyyətidir, master-data idarəetməsi deyil). Seçilən flag üç səbəbə görə
/// ən uyğunudur:
/// </para>
/// <list type="number">
/// <item><b>Eyni sinif obyekt.</b> <c>can_manage_positions</c> təşkilat SKELETİNİN
/// (vəzifə iyerarxiyası) qurulmasıdır; filial reyestri həmin skeletin məkan oxudur.
/// Hər ikisi ilk-açılış sihirbazının qurduğu struktur obyektidir.</item>
/// <item><b>Hardlock səviyyəsi düz gəlir.</b> Flag <see cref="HardlockLevel.RootCeo"/>-dur —
/// yəni HR_Admin-ə və ya Mağaza Menecerinə DELEQASİYA OLUNA BİLMİR. Mağaza Meneceri öz
/// filialının adını dəyişə, qurşağını sürüşdürə (gecikmə hesablamasını dəyişər!) və ya onu
/// deaktiv edə bilməməlidir.</item>
/// <item><b>Alternativlər pisdir.</b> <c>can_manage_employees</c> defolt olaraq
/// Admin+HR_Admin-dədir — HR filial bağlaya bilərdi. <c>can_manage_system_limits</c>
/// isə ROOT_ONLY-dir və CEO-nu kənarlaşdırardı, halbuki sihirbaz CEO-ya filial yaratmağa
/// onsuz da icazə verir.</item>
/// </list>
/// <para>
/// ⚠️ <b>migration-architect üçün:</b> uzunmüddətli düzgün həll ayrıca
/// <c>can_manage_stores</c> flag-idir. O, <c>kompasos.permission_flags</c>-da SEED sətri
/// tələb edir (canlı bazada 64 sətir var və C# kataloqu onlarla birbaşa uyğunlaşdırılıb),
/// yəni DDL/seed yazısı olmadan əlavə edilə bilməz — bu isə bu tapşırığın hüdudundan
/// kənardadır.
/// </para>
///
/// <para>
/// <b>SİLMƏ YOXDUR.</b> Davamiyyət, cərimə, növbə və gündəlik tabel sətirləri
/// <c>store_id</c> ilə bağlıdır — filial silinsəydi tarixçə sahibsiz qalar və audit izi
/// «harada baş verdi» sualına cavab verə bilməzdi. Bağlanan filial deaktiv olunur.
/// </para>
/// </summary>
public sealed class StoreManagementUseCase
{
    private readonly IStoreRepository _stores;
    private readonly IPermissionService _permissions;
    private readonly IAuditLog _audit;

    /// <summary>
    /// Filial başına tələb olunan işçi sayı. Opsionaldır ki, mövcud testlər və
    /// bootstrap qurulmaları dəyişməsin; qoşulmayanda ekran sahəni GİZLƏDİR —
    /// işləməyən sahəni göstərmək «yazdım, yadda qalmadı» qüsuru doğurardı.
    /// </summary>
    private readonly IStoreStaffingRepository? _staffing;

    public StoreManagementUseCase(
        IStoreRepository stores, IPermissionService permissions, IAuditLog audit,
        IStoreStaffingRepository? staffing = null)
    {
        _stores = stores;
        _permissions = permissions;
        _audit = audit;
        _staffing = staffing;
    }

    /// <summary>Tələb olunan işçi sayı portu qoşulubmu? Ekran sahəni buna görə göstərir.</summary>
    public bool SupportsStaffingRequirement => _staffing is not null;

    /// <summary>
    /// Bütün filialların tələb olunan işçi sayı — <c>storeId → say</c>.
    /// Tələb qoyulmamış filial siyahıda OLMUR.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, int>> ListRequiredStaffAsync(
        TenantScope tenantScope, Guid actorId, CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, actorId, ct).ConfigureAwait(false);
        if (_staffing is null) return new Dictionary<Guid, int>();
        return await _staffing.ListAsync(tenantScope, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Filialın tələb olunan işçi sayını yazır.
    ///
    /// <para>
    /// <b>Audit sətri KÖHNƏ və YENİ dəyəri daşıyır:</b> bu rəqəm növbə planlaşdırmasında
    /// xəbərdarlıq doğurur, yəni onu sükutla aşağı salmaq çatışmazlıq siqnalını söndürmək
    /// deməkdir. «Kim, nə vaxt, nədən-nəyə» sualının cavabı jurnalda qalmalıdır.
    /// </para>
    /// <para>
    /// <c>0</c> qanuni dəyərdir — «bu filial yoxlamadan çıxarılıb». Sətir silinmir, çünki
    /// bu da qərardır və izi qalmalıdır.
    /// </para>
    /// </summary>
    public async Task SetRequiredStaffAsync(
        TenantScope tenantScope, Guid actorId, Guid storeId, int requiredStaffCount,
        CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, actorId, ct).ConfigureAwait(false);

        if (_staffing is null)
            throw new InvalidOperationException(
                "İşçi sayı portu qoşulmayıb — dəyər yadda saxlanıla bilmir.");

        var previous = await _staffing.GetAsync(tenantScope, storeId, ct).ConfigureAwait(false);
        await _staffing.SetAsync(tenantScope, storeId, requiredStaffCount, actorId, ct).ConfigureAwait(false);

        await _audit.WriteAsync(
            $"store.required_staff:{storeId}:"
            + $"{previous?.ToString(CultureInfo.InvariantCulture) ?? "-"}"
            + $"->{requiredStaffCount.ToString(CultureInfo.InvariantCulture)}",
            // Aktor İŞÇİDİR — bax `CreateAsync`-dəki izah.
            actorId, tenantScope, ct).ConfigureAwait(false);
    }

    /// <summary>Bax sinif başlığındakı əsaslandırmaya.</summary>
    public static readonly Permission RequiredPermission = Permission.CanManagePositions;

    private static readonly string ManageKey = PermissionCatalog.DbKey(RequiredPermission);

    /// <summary>
    /// Filial kodunun formatı. Kod insan-oxunaqlı XARİCİ açardır (toplu idxal CSV-si filialı
    /// məhz kodla göstərir), ona görə boşluq və kiçik hərf qəbul edilmir — «BAKI 01» ilə
    /// «baki01» iki fərqli sətir yaradardı və idxal hansına düşdüyünü bilməzdi.
    /// </summary>
    internal static readonly Regex CodePattern = new(@"^[A-Z0-9][A-Z0-9_-]*$", RegexOptions.Compiled);

    internal const int MaxCodeLength = 32;
    internal const int MaxNameLength = 120;

    // ───────────────────────────── oxu ─────────────────────────────

    /// <summary>
    /// Filial siyahısı. «Görmək = səlahiyyət» qaydası burada da tətbiq olunur: ekranı yan
    /// keçən çağırış da eyni qapıdan keçir.
    /// </summary>
    public async Task<IReadOnlyList<StoreRecord>> ListAsync(
        TenantScope tenantScope, Guid actorId, bool includeInactive = true, CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, actorId, ct).ConfigureAwait(false);
        return await _stores.ListAsync(tenantScope, includeInactive, ct).ConfigureAwait(false);
    }

    /// <summary>Redaktə formasının qurşaq seçicisi üçün — bazanın tanıdığı adlar.</summary>
    public async Task<IReadOnlyList<string>> ListTimezonesAsync(
        TenantScope tenantScope, Guid actorId, CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, actorId, ct).ConfigureAwait(false);
        return await _stores.ListTimezonesAsync(tenantScope, ct).ConfigureAwait(false);
    }

    // ───────────────────────────── yaratma ─────────────────────────────

    /// <summary>
    /// Yeni filial. <paramref name="code"/> kirayəçi daxilində UNİKAL olmalıdır
    /// (<c>stores_tenant_id_code_key</c>) — təkrar kod bazaya çatmazdan ƏVVƏL tutulur ki,
    /// istifadəçi çılpaq <c>23505</c> əvəzinə anlaşılan mesaj görsün.
    /// </summary>
    public async Task<StoreRecord> CreateAsync(
        TenantScope tenantScope, Guid actorId,
        string code, string name, string brand, string? address, string timezone,
        CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, actorId, ct).ConfigureAwait(false);

        var normalizedCode = NormalizeCode(code);
        var normalizedName = RequireText(name, MaxNameLength, "Filial adı");
        var normalizedBrand = RequireText(brand, MaxNameLength, "Brend");
        var normalizedAddress = NormalizeOptional(address);
        var normalizedTz = await RequireKnownTimezoneAsync(tenantScope, timezone, ct).ConfigureAwait(false);

        // Deaktiv sətirlər də sayılır: kod onlarda qalır, yəni UNIQUE indeksi onları da tutur.
        var existing = await _stores.FindIdByCodeAsync(tenantScope, normalizedCode, ct).ConfigureAwait(false);
        if (existing is not null)
            throw new InvalidOperationException(
                $"«{normalizedCode}» kodu bu şirkətdə artıq işlədilir (deaktiv filiallar da daxil). " +
                "Kod filialın xarici açarıdır — təkrar ola bilməz.");

        var store = new StoreRecord(
            Id: Guid.NewGuid(),
            TenantId: tenantScope.TenantId,
            Code: normalizedCode,
            Name: normalizedName,
            Brand: normalizedBrand,
            Address: normalizedAddress,
            Timezone: normalizedTz,
            IsActive: true);

        await _stores.InsertAsync(tenantScope, store, ct).ConfigureAwait(false);
        // ═══ AKTOR İŞÇİDİR, MAĞAZA DEYİL (2026-09-21) ═══
        //
        // NƏ SINMIŞDI: buraya aktor kimi MAĞAZANIN id-si ötürülürdü.
        // `audit_logs.actor_id` sütununda `employees(id)` üzərinə xarici açar var —
        // mağaza id-si orada tapılmır və hər çağırış `23503` ilə dayanırdı. Audit
        // yazısı istisna UDMUR (qəsdən, CLAUDE.md §5), ona görə pozuntu BÜTÜN
        // əməliyyatı geri qaytarırdı.
        //
        // NƏTİCƏ ÖLÇÜLDÜ (QA rollararası ötürmə testi): CEO yeni filial AÇA BİLMİRDİ;
        // eyni səbəblə filialın redaktəsi və deaktivasiyası da işləmirdi — yəni
        // «Filial Reyestri» ekranının hər üç yazma yolu ölü idi.
        //
        // Mağazanın id-si mətn hissəsinə yazılır: audit sətri HƏM kimin etdiyini,
        // HƏM nəyə etdiyini göstərməlidir.
        await _audit.WriteAsync($"store.create:{store.Id}", actorId, tenantScope, ct).ConfigureAwait(false);
        return store;
    }

    // ───────────────────────────── redaktə ─────────────────────────────

    /// <summary>
    /// Filialın adı, brendi, ünvanı və SAAT QURŞAĞI.
    ///
    /// <para>
    /// <b><c>code</c> QƏSDƏN dəyişdirilmir.</b> O, toplu idxal CSV-lərinin filialı
    /// göstərdiyi insan-oxunaqlı xarici açardır; dəyişsəydi köhnə kodla gələn fayl sükutla
    /// «filial tapılmadı»-ya düşərdi. Səhv kodla yaradılmış filial deaktiv edilib yenisi
    /// açılır — bu yol audit izində görünür.
    /// </para>
    /// <para>
    /// <b>Qurşaq REAL təsirlidir:</b> <c>stores.timezone</c> gündəlik tabeldə «gün bitdimi»
    /// qərarında <c>… AT TIME ZONE st.timezone</c> kimi işlədilir. Səhv qurşaq davamiyyət
    /// statuslarını və deməli cərimə hesablamasını sürüşdürər — ona görə dəyər bazanın
    /// tanıdığı adlar siyahısına qarşı yoxlanılır, sərbəst mətn qəbul edilmir.
    /// </para>
    /// </summary>
    public async Task<StoreRecord> UpdateAsync(
        TenantScope tenantScope, Guid actorId, Guid storeId,
        string name, string brand, string? address, string timezone,
        CancellationToken ct = default)
    {
        await RequireAsync(tenantScope, actorId, ct).ConfigureAwait(false);

        var current = await _stores.GetByIdAsync(tenantScope, storeId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Filial tapılmadı (id={storeId}).");

        var updated = current with
        {
            Name = RequireText(name, MaxNameLength, "Filial adı"),
            Brand = RequireText(brand, MaxNameLength, "Brend"),
            Address = NormalizeOptional(address),
            Timezone = await RequireKnownTimezoneAsync(tenantScope, timezone, ct).ConfigureAwait(false),
        };

        await _stores.UpdateAsync(tenantScope, updated, ct).ConfigureAwait(false);
        // Aktor İŞÇİDİR — bax `CreateAsync`-dəki izah.
        await _audit.WriteAsync($"store.update:{storeId}", actorId, tenantScope, ct).ConfigureAwait(false);
        return updated;
    }

    // ───────────────────────────── deaktiv / bərpa ─────────────────────────────

    /// <summary>
    /// Filialı sıradan çıxarır — sətir SİLİNMİR, yalnız <c>is_active = false</c> olur.
    /// Təkrar çağırış sükutla keçmir: artıq deaktiv filialı «deaktiv etdim» kimi audit
    /// jurnalına yazmaq izi çirkləndirərdi.
    /// </summary>
    public Task DeactivateAsync(
        TenantScope tenantScope, Guid actorId, Guid storeId, CancellationToken ct = default) =>
        SetActiveAsync(tenantScope, actorId, storeId, isActive: false, ct);

    /// <summary>Səhvən bağlanmış filialın bərpası.</summary>
    public Task ReactivateAsync(
        TenantScope tenantScope, Guid actorId, Guid storeId, CancellationToken ct = default) =>
        SetActiveAsync(tenantScope, actorId, storeId, isActive: true, ct);

    private async Task SetActiveAsync(
        TenantScope tenantScope, Guid actorId, Guid storeId, bool isActive, CancellationToken ct)
    {
        await RequireAsync(tenantScope, actorId, ct).ConfigureAwait(false);

        var current = await _stores.GetByIdAsync(tenantScope, storeId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Filial tapılmadı (id={storeId}).");

        if (current.IsActive == isActive)
            throw new InvalidOperationException(
                isActive
                    ? $"«{current.Name}» artıq aktivdir."
                    : $"«{current.Name}» artıq deaktivdir.");

        await _stores.SetActiveAsync(tenantScope, storeId, isActive, ct).ConfigureAwait(false);
        // Aktor İŞÇİDİR — bax `CreateAsync`-dəki izah.
        await _audit.WriteAsync(
            (isActive ? "store.reactivate:" : "store.deactivate:") + storeId, actorId, tenantScope, ct)
            .ConfigureAwait(false);
    }

    // ───────────────────────────── köməkçilər ─────────────────────────────

    /// <summary>
    /// Səlahiyyət + scope qapısı. Root scope QADAĞANDIR: filial BİR şirkətin obyektidir,
    /// vendor sessiyası «hansı kirayəçiyə yaradılsın» sualına cavab verə bilmir və
    /// <c>TenantScope.Root</c>-un sentinel id-si <c>stores.tenant_id</c> FK-sını pozardı.
    /// </summary>
    private async Task RequireAsync(TenantScope tenantScope, Guid actorId, CancellationToken ct)
    {
        if (tenantScope is null) throw new ArgumentNullException(nameof(tenantScope));
        if (tenantScope.IsRoot)
            throw new InvalidOperationException(
                "Filial BİR şirkətin obyektidir — Root (vendor) sessiyasından idarə oluna bilməz.");

        var allowed = await _permissions
            .HasPermissionAsync(tenantScope, actorId, ManageKey, ct).ConfigureAwait(false);
        if (!allowed)
            throw new UnauthorizedAccessException(
                $"Filial reyestrini idarə etmək üçün «{ManageKey}» səlahiyyəti tələb olunur.");
    }

    internal static string NormalizeCode(string? code)
    {
        var trimmed = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (trimmed.Length == 0)
            throw new ArgumentException("Filial kodu boş ola bilməz.", nameof(code));
        if (trimmed.Length > MaxCodeLength)
            throw new ArgumentException(
                $"Filial kodu {MaxCodeLength} simvoldan uzun ola bilməz.", nameof(code));
        if (!CodePattern.IsMatch(trimmed))
            throw new ArgumentException(
                "Filial kodu yalnız BÖYÜK latın hərfləri, rəqəmlər, «-» və «_» daşıya bilər " +
                "(boşluqsuz) — o, toplu idxal fayllarının işlətdiyi xarici açardır.",
                nameof(code));
        return trimmed;
    }

    private static string RequireText(string? value, int maxLength, string fieldNameAz)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException($"{fieldNameAz} boş ola bilməz.", nameof(value));
        if (trimmed.Length > maxLength)
            throw new ArgumentException($"{fieldNameAz} {maxLength} simvoldan uzun ola bilməz.", nameof(value));
        return trimmed;
    }

    /// <summary>Boş ünvan <c>null</c> yazılır — cədvəldə sütun nullable-dır.</summary>
    private static string? NormalizeOptional(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    /// <summary>
    /// Qurşağın YOXLANMASI — bazanın tanıdığı adlar siyahısına qarşı.
    /// <para>
    /// <b>Boş siyahı fail-CLOSED-dur:</b> siyahı alınmayıbsa (bağlantı yoxdur, sorğu
    /// boşdur) hər hansı dəyəri qəbul etmək «yoxlandı» illüziyası yaradardı, səhv qurşaq
    /// isə aylar sonra gündəlik tabeldə üzə çıxardı.
    /// </para>
    /// </summary>
    private async Task<string> RequireKnownTimezoneAsync(
        TenantScope tenantScope, string? timezone, CancellationToken ct)
    {
        var trimmed = (timezone ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw new ArgumentException("Saat qurşağı boş ola bilməz.", nameof(timezone));

        var known = await _stores.ListTimezonesAsync(tenantScope, ct).ConfigureAwait(false);
        if (known.Count == 0)
            throw new InvalidOperationException(
                "Bazanın saat qurşağı siyahısı alınmadı — qurşaq yoxlanılmadan yazıla bilməz " +
                "(səhv dəyər gündəlik tabelin «gün bitdimi» qərarını sürüşdürərdi).");

        var match = known.FirstOrDefault(z => string.Equals(z, trimmed, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            throw new ArgumentException(
                $"«{trimmed}» Postgres-in tanıdığı saat qurşağı adı deyil (məsələn: «Asia/Baku»).",
                nameof(timezone));

        // Bazadakı YAZILIŞ formasını qaytarırıq — `AT TIME ZONE` böyük/kiçik hərfə görə
        // tolerantdır, amma sütunda kanonik ad saxlanılması hesabatları oxunaqlı saxlayır.
        return match;
    }
}
