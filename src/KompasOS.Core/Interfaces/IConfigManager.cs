using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 7 — <c>kompasos.config</c> (AES-256-GCM ilə şifrəli, Python Fernet-ekvivalenti).
/// Tenant Supabase URL/anon açar, mərkəzi vendor DSN, cihaz UUID və s. saxlayır.
/// </summary>
public interface IConfigManager
{
    /// <summary>Fayl mövcuddursa yükləyir, açıq mətn olaraq qaytarır.</summary>
    Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Fayl mövcuddur?</summary>
    bool Exists { get; }

    /// <summary>Config faylının tam yolu (deyilən diaqnostika üçün).</summary>
    string ConfigFilePath { get; }

    /// <summary>
    /// <see cref="KompasConfig.TenantId"/>-ni config-ə yazır. Qalan sahələr TOXUNULMUR.
    ///
    /// <para>
    /// <b>Niyə lazımdır:</b> First-Run sihirbazı config-də <c>TenantId</c> olmayanda açılır
    /// (bax <c>PostgresStartupRouteResolver</c> qərar ağacı, hal 2). Sihirbaz yeni tenant
    /// kimliyi qurur, lakin onu YAZMAĞIN yolu yox idi — nəticədə növbəti açılışda kimlik
    /// itirdi, sihirbaz təkrar açıldı və hər cəhddən DB-də bir zibil tenant/mağaza sətri
    /// qaldı. Yaradılan CEO isə heç vaxt login ola bilmirdi, çünki
    /// <c>Argon2PasswordAuthenticator</c> config-dəki tenant ilə axtarır.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə tam <c>SaveAsync</c> deyil:</b> port-un qalan hissəsi QƏSDƏN yalnız-oxudur —
    /// sirlər (DSN, pepper) tətbiq içindən deyil, <c>--onboard-config</c> bootstrap yolundan
    /// yazılır. Bu metod yalnız BİR sahəni, özü də sirr olmayanı dəyişir.
    /// </para>
    ///
    /// <para>
    /// <b>Default: DƏSTƏKLƏNMİR.</b> Test qoşmaları və yalnız-oxu adapterlər bu üzvü
    /// yazmağa məcbur deyil; sükutla «yazdım» demək isə ən pis variantdır — çağıran
    /// kimliyin saxlandığını sanardı.
    /// </para>
    /// </summary>
    Task SaveTenantIdAsync(System.Guid tenantId, CancellationToken cancellationToken = default)
        => throw new System.NotSupportedException(
            "Bu konfiqurasiya adapteri yazmağı dəstəkləmir (yalnız-oxu).");
}

/// <summary>
/// <c>kompasos.config</c> içindəki dəyərlər. <c>PostgresDsn</c> tenant Postgres pooler DSN-idir
/// (Python .env-dəki <c>DATABASE_URL</c> ekvivalenti); mövcuddursa Npgsql birbaşa istifadə edir.
/// <c>TenantSupabaseUrl</c>+<c>AnonKey</c> Supabase REST client üçündür — CSHARP-2+-də
/// storage/RPC lazım olanda qoşulur.
/// </summary>
public sealed record KompasConfig(
    string? PostgresDsn,
    string? TenantSupabaseUrl,
    string? TenantSupabaseAnonKey,
    string? VendorSupabaseUrl,
    string? VendorSupabaseAnonKey,
    string DeviceUuid,
    // SPEC SEC-005: PIN Argon2id-də pepper (heç vaxt açıq mətnlə saxlanmır — kompasos.config AES-256-GCM içindədir).
    string? HashPepper = null,
    string? HashPepperPrevious = null,
    // Python `ApplicationContext.tenant_id` ekvivalenti — bu quraşdırma hansı tenant-ə
    // bağlıdır. TenantId olmadan SELECT-lər RLS-siz Root scope-a düşür və cross-tenant
    // sızma riski yaradır. Onboarding zamanı təchizatçıdan gələn və ya lisenziyalı
    // dəyər. Null qalırsa proqram SETUP_WIZARD route-una düşməlidir.
    System.Guid? TenantId = null);
