using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KompasOS.UI.Services;

/// <summary>
/// Google Drive inteqrasiyasının DI qeydiyyatı — BİR yerdə.
///
/// <para>
/// <b>Niyə <c>App.xaml.cs</c>-də sətir-sətir deyil, extension metod:</b> qeydiyyat qrafının
/// HƏQİQƏTƏN həll olunduğunu ancaq onu QURMAQLA yoxlamaq olar. Sətirlər birbaşa
/// <c>App.xaml.cs</c>-də qalsaydı, test onları TƏKRAR yazmalı olardı — yəni test istehsalat
/// konfiqurasiyasını yox, öz surətini yoxlayardı və ikisi bir-birindən sükutla ayrıla bilərdi.
/// İndi <c>DriveDependencyInjectionTests</c> MƏHZ bu metodu çağırır.
/// </para>
///
/// <para>
/// <b>Nə burada QEYDİYYATDAN KEÇMİR:</b> <see cref="IConfigManager"/>,
/// <c>SecretCipher</c> və loglama — onlar Drive-a aid deyil və tətbiqin başqa hissələri
/// tərəfindən onsuz da qeydiyyata alınır. Burada təkrar qeydiyyat həmin sətirlərin iki
/// mənbədən gəlməsi demək olardı.
/// </para>
/// </summary>
public static class DriveServiceRegistration
{
    /// <summary>
    /// Ön şərtlər (çağırandan ƏVVƏL qeydiyyatdan keçməlidir): <see cref="IConfigManager"/>,
    /// <c>SecretCipher</c>, <see cref="ICurrentActorContext"/> və <c>AddLogging</c>.
    /// </summary>
    public static IServiceCollection AddDriveIntegration(this IServiceCollection services)
    {
        // Sessiyanın tenant-ini Infrastructure-a ötürən körpü. Adapter UI-dadır, çünki
        // `ICurrentActorContext` UI tipidir və Infrastructure ondan asılı ola bilməz
        // (qat sırası: UI → Infrastructure → Core).
        services.AddSingleton<IAmbientTenantContext, CurrentActorAmbientTenantContext>();

        // ── Tenant-SİZ asılılıqlar: adi singleton ──
        services.AddSingleton<IDriveOAuthClientProvider, DriveOAuthClientStore>();
        services.AddSingleton<IDriveConnectionRepository, SupabaseDriveConnectionRepository>();
        services.AddSingleton<IUploadOwnerLinkWriter, PostgresUploadOwnerLinkWriter>();
        services.AddSingleton<IReportRecipientDirectory, PostgresReportRecipientDirectory>();

        // Müvəqqəti çıxış: in-app bildiriş portu hazır olanda YALNIZ bu sətir dəyişir,
        // `DriveQuotaMonitor` toxunulmur (bax LogDriveQuotaNotifier başlığı).
        services.AddSingleton<IDriveQuotaNotifier, LogDriveQuotaNotifier>();

        // Şəkil keşi bütün tenant-lər üçün ORTAQDIR: açar `StorageReference.CacheKey`
        // (bağlantı ID-si daxil) olduğu üçün fərqli tenant-lərin faylları qarışa bilməz.
        services.AddSingleton(sp => new ImageFileCache(
            sp.GetRequiredService<ILogger<ImageFileCache>>()));

        // Tənzimləmə AÇIQ qeydiyyatdadır: hədlərin bir yerdə görünməsi onları sonradan Root
        // panelə bağlamağı asanlaşdırır.
        services.AddSingleton(new DriveOptions());

        // ── Tenant-DAN asılı qraf ──
        // Növbə, provider fabriki, yükləmə işçisi, kvota monitoru və hesabat naşiri
        // konstruktorda `TenantScope` + `tenantId` tələb edir — bunlar RUNTIME datasıdır və
        // singleton kimi qurula bilməz. Fabrik singleton-dur, qrafı isə login-dən SONRA,
        // tenant başına qurub keşləyir (bax `DriveScopeFactory` başlığı).
        services.AddSingleton<DriveScopeFactory>();
        services.AddSingleton<IDriveScopeFactory>(sp => sp.GetRequiredService<DriveScopeFactory>());

        // Növbəni arxa fonda boşaldan servis. Proses açılışında (hələ login olmamış) başlayır
        // və aktiv tenant yoxdursa dövrəni ötürür — SƏBƏBİ loglayaraq, sükutla dayanmadan.
        services.AddHostedService<EvidenceUploadDrainService>();

        return services;
    }
}
