using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// İSTEHSALAT KONTEYNERİNDƏ QEYDİYYATDAN KEÇƏN HƏR <c>InMemory*</c> ADAPTER ƏSASLANDIRILIB.
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>InMemoryPayslipDataStore</c> istehsalat konteynerində qeydiyyatdan
/// keçmişdi və <b>UYDURMA maaş</b> qaytarırdı («Test İşçi», 800 baza, 120 bonus). Payslip
/// ekranı yazılan gün hər işçi öz OLMAYAN maaşını PDF kimi alacaqdı.
/// <c>InMemoryFeatureModuleToggles</c> isə vəziyyəti RAM-da saxlayırdı və onu dolduran metodu
/// heç kim çağırmırdı — yəni admin modulu söndürsə də proqram onu açıq sayırdı.
/// </para>
///
/// <para>
/// <b>Niyə bu testə ehtiyac var:</b> hər iki hal build-i pozmurdu, testləri qırmırdı və
/// runtime-da istisna atmırdı — sadəcə YALAN cavab verirdi. Belə adapterlər zamanla toplanır,
/// çünki onları əlavə etmək «hələlik» qərarı kimi görünür. Bu test hər birini AÇIQ
/// əsaslandırmaya məcbur edir.
/// </para>
///
/// <para>
/// <b>Testin qaydası sadədir:</b> <c>InMemory</c> ilə başlayan implementasiya tipi istehsalat
/// qeydiyyatında görünürsə, o, <see cref="DocumentedInMemoryAdapters"/>-də SƏBƏBİ ilə
/// yazılmalıdır. Səbəbsiz əlavə etmək qadağandır.
/// </para>
/// </summary>
public sealed class NoUndocumentedInMemoryProductionAdaptersTests
{
    /// <summary>
    /// İstehsalatda QALMASI ƏSASLANDIRILMIŞ <c>InMemory*</c> adapterlər.
    ///
    /// <para>
    /// Ortaq meyar: <b>adapterin saxladığı vəziyyət proses ömründən uzun yaşamamalıdır</b>
    /// (throttle sayğacı, bir sessiyalıq bildiriş) VƏ YA adapter heç nə saxlamır (log-a yazan
    /// bildirişçi). Vəziyyəti İTİRƏN, lakin davamlı olması GÖZLƏNİLƏN hər adapter buradan
    /// çıxarılıb real anbara bağlanmalıdır.
    /// </para>
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DocumentedInMemoryAdapters =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["InMemoryPinThrottle"] =
                "PIN cəhd sayğacı MAŞIN səviyyəsindədir — kioskun öz throttle-ı. Proses yenidən "
                + "başlayanda sıfırlanması qəbul edilir: DB tərəfdə store_pin_throttle ayrıca qat kimi işləyir.",
            ["InMemoryShiftConflictNotifier"] =
                "Bildirişçi — heç nə SAXLAMIR, yalnız log-a yazır. Növbə münaqişəsi ekranda onsuz da görünür.",
            // ÜÇ SƏTİR SİLİNDİ (backend audit) — həmin adapterlər ARTIQ istehsalatda deyil:
            //   • InMemorySecurityEventRecorder → SupabaseSecurityEventRecorder
            //   • InMemoryFlagHolderCounter     → SupabaseFlagHolderCounter
            //   • InMemoryPluginSignatureVerifier → HmacPluginSignatureVerifier / fail-closed
            // SONUNCUSUNUN ƏSASLANDIRMASI YANLIŞ İDİ: «açıq şəkildə yoxlanılmadı qaytarır»
            // yazılmışdı, əslində isə paket faylı mövcud olduqda HƏMİŞƏ `Verified=true`
            // qaytarırdı. Yanlış sənədləşmə boşluğu qapının arxasında gizlətmişdi — ona görə
            // bu siyahıya sətir əlavə edərkən adapterin KODU oxunmalıdır, adı yox.
            ["InMemoryShiftSwapNotifier"] =
                "Bildirişçi — heç nə saxlamır. E-poçt/Telegram kanalı qoşulanda bu adapter əvəzlənəcək.",
            ["InMemoryDeadlockGuardNotifier"] =
                "Bildirişçi — heç nə saxlamır; deadlock hadisəsi audit sətrində qalır.",
            ["InMemoryWorkModeScheduleReader"] =
                "Seed edilməmiş iş rejimi üçün null qaytaran FALLBACK — real cədvəl work_modes-dur "
                + "və o, ayrıca oxunur. Burada saxlanılan heç bir istifadəçi datası yoxdur.",
            ["InMemoryShiftStore"] =
                "Növbə başlat/bitir + handoff qeydi. Canlı sxemdə uyğun cədvəl yoxdur "
                + "(shift_handoff_notes yalnız qeyd saxlayır) — bax App.xaml.cs-dəki izah.",
            ["InMemoryBehaviorStore"] =
                "Davranış bazası hazırda null qaytarır (heç nə saxlamır) — fraud analitikası "
                + "employee_behavior_baseline cədvəlinə bağlananda əvəzlənəcək.",
            ["InMemoryDashboardCatalogProvider"] =
                "Vidcet KATALOQU — hansı vidcetlərin MÖVCUD olduğu KODLA müəyyən olunur "
                + "(hər vidcetin öz ekran komponenti var). İstifadəçinin SEÇİMİ isə DB-dədir "
                + "(dashboard layout). Yəni burada saxlanılan şey data deyil, kod inventarıdır.",
            ["InMemoryMasterSession"] =
                "Master panel sessiyası PROSES DAXİLİDİR və qəsdən belədir: panel bağlananda "
                + "vendor səlahiyyəti də bitməlidir. Davamlı saxlansaydı, açıq qalmış master "
                + "sessiyası növbəti açılışda avtomatik bərpa olunardı.",
            ["InMemoryLicenseClient"] =
                "`MTlsVendorLicenseClient` KONSTRUKTORUNDA sertifikat/pin tələb edir və onlarsız "
                + "istisna atır — qeydiyyata salsaq vendor infrastrukturu qurulana qədər tətbiq "
                + "resolve anında çökərdi. Müştəri tərəfli lisenziya TƏTBİQİ bu porta söykənmir: "
                + "o, tenant-ın öz bazasındakı license_tenants sətrindən oxunur "
                + "(bax App.xaml.cs-dəki əsaslandırma).",
            ["InMemoryAppVersionStore"] =
                "Canary rollout versiya reyestri. Vendor DB (app_versions) qoşulanda əvəzlənəcək; "
                + "hazırda yalnız proses-daxili sınaq üçündür və heç bir müştəri datası saxlamır.",
        };

    [Fact]
    public void Every_in_memory_production_adapter_is_documented()
    {
        var registered = ScanInMemoryRegistrations();

        var undocumented = registered
            .Where(t => !DocumentedInMemoryAdapters.ContainsKey(t))
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            undocumented.Count == 0,
            "İstehsalat konteynerində ƏSASLANDIRILMAMIŞ `InMemory*` adapter var. Belə adapter "
            + "sükutla yalan cavab verir (uydurma data və ya itən vəziyyət). Ya real anbara "
            + "bağlayın, ya da DocumentedInMemoryAdapters-ə SƏBƏBİ ilə əlavə edin:"
            + Environment.NewLine + string.Join(Environment.NewLine, undocumented));
    }

    /// <summary>
    /// Siyahı ÖLÜ QALMAMALIDIR: artıq qeydiyyatdan çıxarılmış ad silinməlidir, əks halda
    /// siyahı zamanla «hər şeyə icazə verən» filtrə çevrilər.
    /// </summary>
    [Fact]
    public void The_documented_list_has_no_stale_entries()
    {
        var registered = ScanInMemoryRegistrations();

        var stale = DocumentedInMemoryAdapters.Keys
            .Where(k => !registered.Contains(k))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "Bu adlar artıq istehsalat qeydiyyatında deyil — siyahıdan silinməlidir:"
            + Environment.NewLine + string.Join(Environment.NewLine, stale));
    }

    // ─────────────────────────── köməkçilər ───────────────────────────

    /// <summary>
    /// UI qovluğundakı bütün qeydiyyat çağırışlarında İMPLEMENTASİYA tipini axtarır —
    /// yalnız <c>App.xaml.cs</c> deyil, çünki qeydiyyatların bir hissəsi uzantı metodlarındadır.
    /// </summary>
    private static IReadOnlySet<string> ScanInMemoryRegistrations()
    {
        var found = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(UiSourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var src = File.ReadAllText(file, Encoding.UTF8);

            // Şərh sətirlərində adı çəkilən (tarixçə izahı) adapterlər SAYILMIR — yalnız
            // həqiqi qeydiyyat çağırışları. Ona görə `Add...<...>` naxışı axtarılır.
            foreach (Match m in Regex.Matches(
                src, @"Add(?:Singleton|Transient|Scoped|HostedService)\s*<[^>]*?\b(?<impl>InMemory\w+)\s*>",
                RegexOptions.Singleline))
            {
                found.Add(m.Groups["impl"].Value);
            }

            foreach (Match m in Regex.Matches(
                src, @"Add(?:Singleton|Transient|Scoped)\s*\(\s*\w+\s*=>\s*new\s+(?:[\w.]*\.)?(?<impl>InMemory\w+)"))
            {
                found.Add(m.Groups["impl"].Value);
            }
        }

        return found;
    }

    private static string UiSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "KompasOS.UI", "App.xaml.cs")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.UI");
    }
}
