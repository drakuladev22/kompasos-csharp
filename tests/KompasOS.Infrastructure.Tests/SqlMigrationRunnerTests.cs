using System;
using System.IO;
using System.Linq;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// <see cref="SqlMigrationRunner"/>-in DB-SİZ məntiqi: fayl kəşfi, sıra, istisna və
/// bölmə markeri.
///
/// <para>
/// <b>Niyə məhz bu üç şey:</b> icra hissəsi nazikdir (<c>ExecuteNonQuery</c>), risk isə
/// SIRADADIR. Miqrasiyalar bir-birindən asılıdır — <c>003</c> <c>000</c>-ın RLS
/// köməkçilərini tələb edir və onsuz fail-closed dayanır. Sıra bir dəfə pozulsa müştəri
/// bazası yarımçıq qalar və səbəbi görünməz olar.
/// </para>
/// <para>
/// Sonuncu test REAL <c>installer/migrations/</c> qovluğuna baxır — yəni yeni miqrasiya
/// əlavə edən şəxs sıra/adlandırma qaydasını avtomatik alır.
/// </para>
/// </summary>
public class SqlMigrationRunnerTests
{
    [Fact]
    public void Fayllar_ad_sirasi_ile_qaytarilir_ve_diagnose_atilir()
    {
        var dir = NewTempDir();
        try
        {
            // Qəsdən QARIŞIQ yaradılır — sıralama fayl sisteminin qaytardığı sıradan
            // asılı olmamalıdır.
            File.WriteAllText(Path.Combine(dir, "004-d.sql"), "SELECT 1;");
            File.WriteAllText(Path.Combine(dir, "000-a.sql"), "SELECT 1;");
            File.WriteAllText(Path.Combine(dir, "003-diagnose.sql"), "SELECT 1;");
            File.WriteAllText(Path.Combine(dir, "002-c.sql"), "SELECT 1;");
            File.WriteAllText(Path.Combine(dir, "001-b.sql"), "SELECT 1;");
            File.WriteAllText(Path.Combine(dir, "qeyd.txt"), "miqrasiya deyil");

            var names = SqlMigrationRunner.DiscoverFiles(dir).Select(Path.GetFileName).ToArray();

            Assert.Equal(new[] { "000-a.sql", "001-b.sql", "002-c.sql", "004-d.sql" }, names);
            Assert.DoesNotContain("003-diagnose.sql", names);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Bos_qovluq_aydin_istisna_atir()
    {
        var dir = NewTempDir();
        try
        {
            // Sükutla "0 miqrasiya tətbiq olundu" demək ƏN PİS variantdır: operator
            // bazanın hazır olduğunu sanardı.
            var ex = Assert.Throws<InvalidOperationException>(() => SqlMigrationRunner.DiscoverFiles(dir));
            Assert.Contains(".sql", ex.Message, StringComparison.Ordinal);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Olmayan_qovluq_aydin_istisna_atir() =>
        Assert.Throws<DirectoryNotFoundException>(
            () => SqlMigrationRunner.DiscoverFiles(Path.Combine(Path.GetTempPath(), "kompasos-yoxdur-" + Guid.NewGuid())));

    [Fact]
    public void Marker_fayli_ayri_hisselere_bolur()
    {
        var sql = "ALTER TYPE x ADD VALUE 'A';\n"
                + SqlMigrationRunner.SplitMarker + "\n"
                + "BEGIN;\nSELECT 'A'::x;\nCOMMIT;";

        var parts = SqlMigrationRunner.SplitParts(sql);

        Assert.Equal(2, parts.Count);
        Assert.Contains("ADD VALUE", parts[0], StringComparison.Ordinal);
        Assert.Contains("COMMIT", parts[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Markersiz_fayl_tek_hisse_qalir() =>
        Assert.Single(SqlMigrationRunner.SplitParts("BEGIN;\nSELECT 1;\nCOMMIT;"));

    [Fact]
    public void Yalniz_serhden_ibaret_hisse_atilir()
    {
        // Marker faylın SONUNDA qalsa arxasınca yalnız şərh gələ bilər — belə hissəni
        // DB-yə göndərmək mənasız jurnal sətri yaradır.
        var parts = SqlMigrationRunner.SplitParts(
            "SELECT 1;\n" + SqlMigrationRunner.SplitMarker + "\n-- yalnız şərh\n-- daha bir şərh");

        Assert.Single(parts);
    }

    /// <summary>
    /// REAL miqrasiya qovluğu — yeni fayl əlavə edən şəxs qaydanı avtomatik alır.
    /// </summary>
    [Fact]
    public void Real_miqrasiya_qovlugu_gozlenilen_sirani_verir()
    {
        var dir = Path.Combine(RepoRoot(), "installer", "migrations");
        var names = SqlMigrationRunner.DiscoverFiles(dir).Select(Path.GetFileName).ToArray();

        Assert.Equal(
            new[]
            {
                // `00-` (bir sıfır) QƏSDƏN `000-`-dan əvvəldir: ordinal sıralamada
                // '-' (45) < '0' (48). Baza sxemi hamıdan əvvəl gəlməlidir — qalan
                // fayllar mövcud cədvəllərə ALTER/policy yazır.
                "00-base-schema.sql",
                "000-rls-helpers.sql",
                "001-late-arrival-fine.sql",
                "002-announcement-date-range.sql",
                "003-db-switch-and-reminders.sql",
                "004-attendance-events.sql",
                // Lisenziya zənciri (vendor cədvəlləri) — baza sxemindəki
                // `vendor.enforce_vendor_append_only()`-dən asılıdır, ona görə SONDA.
                "005-vendor-license-chain.sql", "006-whats-new-targeting.sql",
                "007-smtp-delivery.sql",
                "008-rls-master-branch.sql",
                "009-support-branch-channel.sql",
                // Filial danışığında eyni cütlük üçün BİR açıq bilet — qismən unikal
                // indeks. 009-dan SONRA gəlməlidir: `support_tickets`-in filial
                // sütunlarını (`from_store_id`/`to_store_id`) məhz 009 yaradır.
                "010-support-branch-pair-uniqueness.sql",
                // Filial başına tələb olunan işçi sayı — `kompasos.stores`-a FK verir,
                // ona görə baza sxemindən SONRA. Növbə planlaşdırması bu rəqəmə görə
                // «filial işçisiz qalır» xəbərdarlığı hesablayır.
                "011-store-staffing.sql",
                // Fasilələr arası soyuma — `system_limits`-ə sətir yazır və yeni tenant
                // seed trigger-ini yenidən yaradır, ona görə baza sxemindən SONRA.
                "012-break-cooldown.sql",
                // Root kataloqunun tam seed-i. 012-dən SONRA olmalıdır: ikisi də soyuma
                // açarlarına toxunur və `ON CONFLICT DO NOTHING` ilk yazanı saxlayır —
                // sıra tərsinə olsaydı nəticə eyni olardı, lakin faylların oxunuşu
                // «kim nəyi əlavə etdi» sualını çaşdırardı.
                "013-seed-root-catalog.sql",
                // İcazə matrisini `PermissionCatalog` ilə uyğunlaşdırır. 009-dan SONRA
                // olmalıdır: 009 filial söhbəti qrantını verir, 014 isə onun səhv vəzifə
                // kodu ucbatından düşməyən hissəsini tamamlayır.
                "014-permission-matrix-reconcile.sql",
                // İşçi maaşı cədvəli — `employees`-ə FK verir, ona görə baza sxemindən SONRA.
                "015-employee-compensation.sql",
                // İş rejimləri + tenant defoltları. `seed_tenant_defaults`-i çağırdığı üçün
                // baza sxemindən SONRA olmalıdır; 013-dən asılı deyil (o, `system_limits`
                // yazır, bu isə `work_modes`/`leave_types`/`positions`).
                "016-seed-operational-catalogs.sql",
                // Hərəkətsizlik həddi 30 → 15. 013 ÇEKSUMLUDUR (tətbiq olunub), ona görə
                // dəyər yeni faylla gəlir — 013-ü redaktə etsək qoşucu onu təkrar icra
                // etmir və dəyişiklik heç bir bazaya çatmaz.
                "017-idle-timeout-15-minutes.sql",
                // Girisde uz qapisi acari. Eyni sebeb: 013 ve 017 ceksumludur, yeni
                // acar yalniz yeni fayl ile bazaya cata bilir.
                "018-face-gate-on-login.sql",
                // Nahar/çay fasiləsini şəxsi icazədən ayırır (`leave_types.break_kind`).
                // 016-dan SONRA: yenilədiyi sətirləri məhz 016 yaradır.
                "019-break-kind-separation.sql",
                "020-fix-position-text-encoding.sql",
                "021-root-sees-every-screen.sql",
                "022-app-role-grants.sql",
                "023-position-update-is-not-silently-discarded.sql",
                // Satici/menecer texniki desteye yaza bilir. 014 CEKSUMLUDUR
                // (tetbiq olunub), ona gore yeni qrant YALNIZ yeni faylla bazaya
                // cata bilir -- 014-u redakte etsek qosucu onu tekrar icra etmir.
                "024-store-tier-can-contact-support.sql",
                // Yeni bildiris sesi Root acari (2026-09-27) -- 013 tetbiq olunub,
                // ona gore acar ayrica faylla gelir (018 ile eyni sebeb).
                "025-notification-sound.sql",
                // Ehtiyat nusxe qurasdirmasi (2026-09-27) -- qovluq + qorunan acar.
                "026-backup-settings.sql",
                // KPI xallari ve hediyyeler (2026-09-28) -- 3 flag, xal derecesi,
                // 6 ayliq sifirlamanin sondurulmesi.
                "027-kpi-rewards.sql",
            },
            names);

        // `001` enum dəyəri əlavə etdiyi üçün İKİ hissə olmalıdır — birləşsə
        // «unsafe use of new value of enum type» ilə sınar.
        var oneOne = SqlMigrationRunner.SplitParts(
            File.ReadAllText(Path.Combine(dir, "001-late-arrival-fine.sql")));
        Assert.Equal(2, oneOne.Count);
        Assert.Contains("ADD VALUE", oneOne[0], StringComparison.Ordinal);
    }

    private static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kompasos-mig-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return dir!;
    }
}
