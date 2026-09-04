#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// <c>kompasos.stores</c> — filial (mağaza) reyestrinin oxu/yazı portu.
///
/// <para>
/// <b>NİYƏ İNDİ YAZILDI:</b> mağaza sətri YALNIZ ilk-açılış sihirbazında yaradıla bilirdi
/// (<c>IFirstRunStoreWriter</c>). Quraşdırmadan sonra vendorun yeni filial açmaq, adı
/// düzəltmək və ya bağlanmış filialı sıradan çıxarmaq üçün HEÇ BİR yolu yox idi — nə port,
/// nə use case, nə ekran. Yeni filial açmaq üçün bazaya əl ilə <c>INSERT</c> etmək tələb
/// olunurdu.
/// </para>
///
/// <para>
/// <b>CANLI SXEM</b> (schema-snapshot ilə təsdiqlənib):
/// <code>
/// kompasos.stores(
///     id uuid PK DEFAULT gen_random_uuid(), tenant_id uuid NOT NULL FK,
///     code text NOT NULL, name text NOT NULL, brand text NOT NULL,
///     address text NULL, timezone text NOT NULL DEFAULT 'Asia/Baku',
///     is_active bool NOT NULL DEFAULT true,
///     created_at, updated_at timestamptz NOT NULL DEFAULT now(),
///     technical_contact_employee_id uuid NULL FK)
///   UNIQUE (tenant_id, code)   ← `stores_tenant_id_code_key`
/// </code>
/// </para>
///
/// <para>
/// <b>SİLMƏ ƏMƏLİYYATI QƏSDƏN YOXDUR.</b> Davamiyyət, cərimə, növbə və tabel sətirləri
/// <c>store_id</c> ilə bu cədvələ bağlıdır; sətir silinsəydi həmin tarixçə sahibsiz qalar,
/// audit izi isə «hansı filialda baş verdi» sualına cavab verə bilməzdi. Bağlanan filial
/// <see cref="SetActiveAsync"/> ilə <c>is_active = false</c> olur.
/// </para>
/// </summary>
public interface IStoreRepository
{
    /// <summary>
    /// Filial siyahısı. <paramref name="includeInactive"/> <c>false</c> olduqda yalnız
    /// aktivlər qayıdır (idarəetmə ekranı deaktivləri də göstərir — «bağlanmış filial
    /// yoxa çıxdı» görüntüsü yaranmasın).
    /// </summary>
    Task<IReadOnlyList<StoreRecord>> ListAsync(
        TenantScope tenantScope, bool includeInactive, CancellationToken ct = default);

    /// <summary>Tək filial. Tapılmazsa (və ya yad tenant-a aiddirsə) <c>null</c>.</summary>
    Task<StoreRecord?> GetByIdAsync(
        TenantScope tenantScope, Guid storeId, CancellationToken ct = default);

    /// <summary>
    /// <c>(tenant_id, code)</c> üzrə axtarış — təkrar kodu UNIQUE pozuntusundan ƏVVƏL
    /// tutmaq üçün. DEAKTİV sətirlər də sayılır: kod sətirdə qalır, yəni bazadakı unikallıq
    /// deaktiv filialı da əhatə edir.
    /// </summary>
    Task<Guid?> FindIdByCodeAsync(
        TenantScope tenantScope, string code, CancellationToken ct = default);

    /// <summary>Yeni filial sətri. <c>code</c> yalnız BURADA təyin olunur (sonra dəyişmir).</summary>
    Task InsertAsync(TenantScope tenantScope, StoreRecord store, CancellationToken ct = default);

    /// <summary>
    /// Redaktə: <c>name</c>, <c>brand</c>, <c>address</c>, <c>timezone</c>,
    /// <c>technical_contact_employee_id</c>. <c>code</c>, <c>tenant_id</c> və
    /// <c>is_active</c> BU YOLDAN dəyişmir — kod dəyişməzdir, aktivlik isə ayrıca
    /// audit olunan qərardır.
    /// </summary>
    Task UpdateAsync(TenantScope tenantScope, StoreRecord store, CancellationToken ct = default);

    /// <summary>Deaktiv/bərpa — <c>is_active</c> bayrağı. Sətir SİLİNMİR.</summary>
    Task SetActiveAsync(
        TenantScope tenantScope, Guid storeId, bool isActive, CancellationToken ct = default);

    /// <summary>
    /// Bazanın TANIDIĞI saat qurşağı adları (<c>pg_timezone_names</c>).
    ///
    /// <para>
    /// <b>Niyə bazadan, .NET-dən deyil:</b> <c>stores.timezone</c> dəyəri Postgres-də
    /// <c>… AT TIME ZONE st.timezone</c> kimi işlədilir (bax
    /// <c>SupabaseAttendanceFactProvider</c>) — yəni onu yoxlayan yeganə səlahiyyətli
    /// mənbə məhz Postgres-in öz qurşaq bazasıdır. Windows-da
    /// <c>TimeZoneInfo.GetSystemTimeZones()</c> «Azerbaijan Standard Time» kimi WINDOWS
    /// adları qaytarır, Postgres isə onları TANIMIR: belə dəyər yazılsaydı, xəta filial
    /// redaktəsində yox, AYLAR SONRA gündəlik tabel açılanda üzə çıxardı.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<string>> ListTimezonesAsync(
        TenantScope tenantScope, CancellationToken ct = default);
}

/// <summary>
/// Filial sətrinin oxunmuş/yazılacaq surəti.
///
/// <para>
/// <b>Niyə aqreqat deyil, record:</b> filialın davranışı yoxdur — invariantları
/// (kod formatı, qurşağın tanınması, kodun dəyişməzliyi) <c>StoreManagementUseCase</c>
/// tətbiq edir. Anemik entity yaratmaqdansa portun daşıdığı forma açıq saxlanılıb.
/// </para>
/// </summary>
public sealed record StoreRecord(
    Guid Id,
    Guid TenantId,
    string Code,
    string Name,
    string Brand,
    string? Address,
    string Timezone,
    bool IsActive,
    Guid? TechnicalContactEmployeeId = null);
