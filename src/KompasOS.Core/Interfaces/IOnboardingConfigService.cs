using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// Quraşdırma konfiqurasiyasının (Postgres DSN + tenant kimliyi + hash pepper) YOXLANMASI
/// və YAZILMASI.
///
/// <para>
/// <b>Niyə ayrıca port var.</b> Bu məntiq yalnız <c>App.xaml.cs</c>-in
/// <c>--onboard-config</c> CLI rejiminin içində, bir metodun daxilində yaşayırdı. Nəticədə
/// bağlantı qurmağın YEGANƏ yolu bu idi: terminal aç → mühit dəyişənləri təyin et →
/// <c>KompasOS.UI.exe --onboard-config</c> → <c>onboard.log</c> faylını oxu. Setup.exe alan
/// qeyri-texniki müştəri üçün bu, praktiki olaraq keçilməz addımdır — proqram açılır,
/// «Konfiqurasiya faylı yoxdur» deyir və orada dayanır. Məntiq porta çıxarılandan sonra
/// EYNİ davranış həm CLI-dən, həm də Bərpa ekranından çağırılır.
/// </para>
///
/// <para>
/// <b>Niyə <see cref="IConfigManager"/>-ə əlavə edilmədi.</b> O port QƏSDƏN demək olar
/// yalnız-oxudur (yeganə yazma üzvü <c>SaveTenantIdAsync</c>-dir və o da sirr yazmır).
/// Sirr yazan əməliyyat ayrı portda durur ki, «config oxuyuram» ilə «sirr yazıram»
/// çağırış yerlərinə baxanda fərqlənsin.
/// </para>
/// </summary>
public interface IOnboardingConfigService
{
    /// <summary>
    /// DSN-i YOXLAYIR — yazmır. Sıra: sətir formatı → bağlantı açılışı → <c>SELECT 1</c> →
    /// sxem → sistem seed-i.
    ///
    /// <para>
    /// <b>Niyə yazmadan əvvəl yoxlanılır:</b> <c>--onboard-config</c> verilən sətri OLDUĞU
    /// KİMİ yazırdı. Bir hərf səhv olsa fayl yenə də «uğurla» yazılır, səhv isə yalnız
    /// növbəti açılışda, tamam başqa mesajla («Baza sxemi tətbiq olunmayıb») üzə çıxırdı.
    /// </para>
    /// </summary>
    Task<OnboardingProbeResult> ProbeAsync(string? postgresDsn, CancellationToken ct = default);

    /// <summary>
    /// Konfiqurasiyanı yazır. Verilməyən sahələr MÖVCUD config-dən saxlanılır — yəni
    /// yalnız <c>TenantId</c> təyin etmək üçün DSN-i yenidən yazmaq lazım deyil.
    /// </summary>
    Task<OnboardingApplyResult> ApplyAsync(OnboardingRequest request, CancellationToken ct = default);

    /// <summary>
    /// QURAŞDIRMA PAKETİ yaradır — bu kompüterin bağlantısı, şirkəti, pepper-i və sirr açarı,
    /// <paramref name="code"/> ilə şifrəli. Yeni kompüter onu <see cref="ApplyInstallBundleAsync"/>
    /// ilə qəbul edir və birinci ilə EYNİ açarlarla işləyir (bax Infrastructure <c>InstallBundle</c>).
    /// Səlahiyyət (Root/CEO) çağıranın işidir — port yalnız faktı bilir.
    /// </summary>
    /// <exception cref="InvalidOperationException">Bu kompüterin config-i natamamdır (DSN/şirkət/pepper yoxdur).</exception>
    Task<byte[]> CreateInstallBundleAsync(string code, CancellationToken ct = default) =>
        throw new NotSupportedException($"{GetType().Name} quraşdırma paketi yarada bilmir.");

    /// <summary>
    /// Paketi açıb bu kompüterə yazır: DSN, şirkət, pepper, sirr açarı. Səhv kod və ya zədəli
    /// fayl İSTİSNA deyil, <c>Saved=false</c> + aydın səbəbdir (istifadəçi xətasıdır, nasazlıq yox).
    /// </summary>
    Task<OnboardingApplyResult> ApplyInstallBundleAsync(byte[] bundle, string code, CancellationToken ct = default) =>
        throw new NotSupportedException($"{GetType().Name} quraşdırma paketini qəbul edə bilmir.");
}

/// <summary>Yazılacaq dəyərlər. Boş buraxılan sahə «dəyişmə» deməkdir.</summary>
/// <param name="PostgresDsn">Tenant Postgres pooler DSN-i.</param>
/// <param name="TenantId">
/// Bu quraşdırmanın bağlı olduğu şirkət. Boş qalsa proqram First-Run sihirbazına düşür və
/// tenant orada yaradılır — vendor operatoru isə <c>provision-tenant.result</c> faylındakı
/// hazır kimliyi buraya yazır.
/// </param>
/// <param name="SupabaseUrl">REST client üçün (hazırda istifadə olunmur).</param>
/// <param name="SupabaseAnonKey">REST client üçün (hazırda istifadə olunmur).</param>
/// <param name="DeviceUuid">Verilməsə mövcud saxlanılır, yoxdursa yenisi törədilir.</param>
/// <param name="RestoredPepper">
/// Başqa yerdən gələn pepper — nüsxədən bərpa olunmuş baza və ya quraşdırma paketi. Həmin bazanın
/// hash-ları bu pepper ilə yaradılıb. Verilsə mövcud pepper-in YERİNƏ yazılır (adi onboarding-də
/// pepper heç vaxt dəyişmir).
/// </param>
/// <param name="SecretKey">
/// Başqa yerdən gələn sirr açarı (bazadakı şifrəli sirləri açan açar). Verilsə bu kompüterə
/// quraşdırılır; fərqli köhnə açar silinmir, yalnız deşifrə üçün saxlanılır.
/// </param>
/// <param name="ForceNewPepper">
/// Şirkətin artıq parol/PIN-li hesabları varsa və bu kompüterdə pepper yoxdursa, yeni pepper
/// YARADILMIR — o, bütün girişləri sükutla sındırardı. Bu bayraq YALNIZ fövqəladə haldır (pepper
/// həmişəlik itib, hamının parolu sıfırlanacaq) və operator tərəfindən açıq verilir.
/// </param>
public sealed record OnboardingRequest(
    string? PostgresDsn = null,
    Guid? TenantId = null,
    string? SupabaseUrl = null,
    string? SupabaseAnonKey = null,
    string? DeviceUuid = null,
    RestoredPepper? RestoredPepper = null,
    byte[]? SecretKey = null,
    bool ForceNewPepper = false)
{
    // Record-un avtomatik mətni DSN-i (parol daxil) jurnala çıxarardı.
    public override string ToString() =>
        $"OnboardingRequest(dsn={(string.IsNullOrWhiteSpace(PostgresDsn) ? "yox" : "var")}, tenant={TenantId?.ToString() ?? "yox"}, " +
        $"pepper={(RestoredPepper is null ? "yox" : "var")}, secretKey={(SecretKey is null ? "yox" : "var")}, force={ForceNewPepper})";
}

/// <summary>
/// <see cref="IOnboardingConfigService.ProbeAsync"/> nəticəsi.
/// </summary>
/// <param name="CanConnect">Bağlantı açıldı və <c>SELECT 1</c> cavab verdi.</param>
/// <param name="SchemaReady">
/// <c>kompasos.employees</c> və <c>kompasos.positions</c> mövcuddur. <c>false</c> olması
/// DSN-in səhv olduğu demək DEYİL — baza boşdur, miqrasiyalar tətbiq olunmayıb.
/// </param>
/// <param name="SeedReady">
/// Qlobal vəzifə sətirləri (<c>tenant_id IS NULL</c>) və icazə flag-ləri yerindədir.
/// Bunlarsız First-Run sihirbazı «CEO kodu tapılmadı» ilə dayanır — sxem var, seed yoxdur
/// halı ayrıca diaqnoz tələb edir, çünki səbəbi tamamilə başqadır.
/// </param>
/// <param name="ServerDescription">Server versiyası + host (parol YOX) — dəstəyə göndərilə bilən sətir.</param>
/// <param name="MessageAz">İstifadəçiyə göstərilən yekun cümlə.</param>
/// <param name="Details">Diaqnostika sətirləri. <b>Sirr saxlamır</b> — DSN parolu heç vaxt düşmür.</param>
public sealed record OnboardingProbeResult(
    bool CanConnect,
    bool SchemaReady,
    bool SeedReady,
    string? ServerDescription,
    string MessageAz,
    IReadOnlyList<string> Details);

/// <summary>
/// <see cref="IOnboardingConfigService.ApplyAsync"/> nəticəsi.
/// </summary>
/// <param name="Saved">Fayl yazıldı.</param>
/// <param name="PepperGenerated">
/// SEC-005: bu yazı zamanı yeni Argon2id pepper-i törədildi. Mövcud pepper HEÇ VAXT
/// sükutla dəyişdirilmir — dəyişsəydi bütün mövcud parol/PIN hash-ları etibarsız olardı.
/// </param>
/// <param name="TenantIdMissing">
/// Config yazıldı, lakin <c>TenantId</c> boşdur — bu quraşdırmada heç bir hesab login
/// ola bilməz. Çağıran bunu UCADAN göstərməlidir (proqram First-Run sihirbazına düşür).
/// </param>
/// <param name="MessageAz">İstifadəçiyə göstərilən yekun cümlə.</param>
/// <param name="Details">Diaqnostika sətirləri. <b>Sirr saxlamır.</b></param>
/// <param name="SchemaMigrationsApplied">
/// Config yazıldıqdan sonra AVTOMATİK tətbiq olunan miqrasiya sayı.
/// <c>0</c> iki fərqli şeyi bildirə bilər — hamısı onsuz da mövcud idi, YA DA ümumiyyətlə
/// cəhd edilmədi; fərqi <see cref="Details"/> sətirləri deyir.
/// </param>
/// <param name="SchemaError">
/// Sxem qurula bilmədi — səbəb. <c>null</c> = problem yoxdur.
///
/// <para>
/// <b>Niyə ayrıca sahə, niyə sadəcə <see cref="Saved"/>=false deyil:</b> config YAZILDI,
/// yalnız sxem qurulmadı. İkisini bir bayraqla göstərsəydik, çağıran «DSN-i yenidən yaz»
/// deyərdi — halbuki DSN düzgündür və təkrar yazmaq heç nəyi dəyişməzdi. Ayrı sahə
/// istifadəçini DOĞRU addıma yönəldir.
/// </para>
/// </param>
public sealed record OnboardingApplyResult(
    bool Saved,
    bool PepperGenerated,
    bool TenantIdMissing,
    string MessageAz,
    IReadOnlyList<string> Details,
    int SchemaMigrationsApplied = 0,
    string? SchemaError = null);
