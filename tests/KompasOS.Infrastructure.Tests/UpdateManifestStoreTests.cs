using System.Linq;
using System;
using KompasOS.Infrastructure.Database;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// FAZA 6 / Y-42 — yeniləmə manifestinin mənbəyi.
///
/// <para>
/// <b>Nə sınmışdı:</b> portun yeganə implementasiyası HƏMİŞƏ <c>null</c> qaytaran
/// in-memory stub idi. Avtomatik yeniləmə tam yazılmışdı (Authenticode imza yoxlaması,
/// SHA-256, endirmə, quraşdırma), lakin HEÇ VAXT bir yenilik görmürdü —
/// <c>app_versions</c> cədvəli canlı sxemdə vardı və boş qalırdı.
/// </para>
/// </summary>
public class UpdateManifestStoreTests
{
    // ─────────────── versiya müqayisəsi ───────────────

    /// <summary>
    /// ƏSAS REGRESSİYA: müqayisə MƏTN olsaydı, <c>"1.10.0" &lt; "1.9.0"</c> doğru olardı və
    /// proqram istifadəçini GERİYƏ «yeniləyərdi».
    /// </summary>
    [Fact]
    public void Version_comparison_is_semantic_not_lexicographic()
    {
        Assert.True(SupabaseUpdateManifestStore.IsNewer("1.10.0", "1.9.0"));
        Assert.False(SupabaseUpdateManifestStore.IsNewer("1.9.0", "1.10.0"));

        // Mətn müqayisəsinin nə deyəcəyini sənədləşdiririk:
        Assert.True(string.CompareOrdinal("1.10.0", "1.9.0") < 0);
    }

    [Theory]
    [InlineData("2.0.0", "1.9.9", true)]
    [InlineData("1.0.1", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.0", false)]     // eyni versiya yenilik deyil
    [InlineData("0.9.0", "1.0.0", false)]     // geriyə yeniləmə YOX
    public void Only_strictly_newer_versions_are_offered(string candidate, string current, bool newer)
        => Assert.Equal(newer, SupabaseUpdateManifestStore.IsNewer(candidate, current));

    /// <summary>«v» prefiksi və ön-buraxılış şəkilçisi normallaşdırılır.</summary>
    [Theory]
    [InlineData("v1.2.0", "1.1.0", true)]
    [InlineData("1.2.0-beta", "1.1.0", true)]
    [InlineData("1.2.0", "v1.2.0", false)]
    public void Common_version_formats_are_normalized(string candidate, string current, bool newer)
        => Assert.Equal(newer, SupabaseUpdateManifestStore.IsNewer(candidate, current));

    /// <summary>
    /// Parse alınmasa yeniləmə TƏKLİF EDİLMİR — «əmin deyiliksə yeniləmirik». Yanlış
    /// formatlı versiya ilə yeniləmə başlatmaq imzalanmamış paket riskini artırardı.
    /// </summary>
    [Theory]
    [InlineData("latest", "1.0.0")]
    [InlineData("1.0.0", "")]
    [InlineData("", "1.0.0")]
    public void Unparseable_versions_never_trigger_an_update(string candidate, string current)
        => Assert.False(SupabaseUpdateManifestStore.IsNewer(candidate, current));

    // ─────────────── SQL forması ───────────────

    /// <summary>
    /// Kirayəçiyə TƏYİN EDİLMİŞ versiya ən üstündür — vendor konkret müştərini konkret
    /// versiyada saxlaya bilər (canary, geri qaytarma). Sorğu tenant ilə filtrlənməlidir.
    /// </summary>
    [Fact]
    public void Pinned_lookup_filters_by_tenant()
    {
        Assert.Contains("app_version_tenant_targets", SupabaseUpdateManifestStore.SelectPinnedSql, StringComparison.Ordinal);
        Assert.Contains("t.tenant_id = @tenantId", SupabaseUpdateManifestStore.SelectPinnedSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Dərc edilməmiş sətir istifadəçiyə GETMƏMƏLİDİR — o, hələ imzalanmamış ola bilər.
    /// </summary>
    [Fact]
    public void Channel_lookup_only_returns_published_rows()
    {
        Assert.Contains("published_at IS NOT NULL", SupabaseUpdateManifestStore.SelectLatestSql, StringComparison.Ordinal);
        Assert.Contains("channel = @channel", SupabaseUpdateManifestStore.SelectLatestSql, StringComparison.Ordinal);
    }

    /// <summary>Hər iki sorğu TƏK sətir gətirir — «ən son» sualının cavabı birdir.</summary>
    [Fact]
    public void Both_lookups_are_single_row()
    {
        Assert.Contains("LIMIT 1", SupabaseUpdateManifestStore.SelectPinnedSql, StringComparison.Ordinal);
        Assert.Contains("LIMIT 1", SupabaseUpdateManifestStore.SelectLatestSql, StringComparison.Ordinal);
    }

    /// <summary>Oxu sütunlarının SIRASI reader ordinal-larına bağlıdır — hər iki sorğuda EYNİ.</summary>
    [Fact]
    public void Both_lookups_project_the_same_five_columns_in_the_same_order()
    {
        static string Projection(string sql)
        {
            var start = sql.IndexOf("SELECT", StringComparison.Ordinal) + 6;
            var end = sql.IndexOf("FROM", StringComparison.Ordinal);
            return string.Join(",", sql[start..end]
                .Split(',', StringSplitOptions.TrimEntries)
                .Select(c => c.Contains('.') ? c[(c.IndexOf('.') + 1)..] : c));
        }

        Assert.Equal(Projection(SupabaseUpdateManifestStore.SelectLatestSql),
                     Projection(SupabaseUpdateManifestStore.SelectPinnedSql));
    }
}
