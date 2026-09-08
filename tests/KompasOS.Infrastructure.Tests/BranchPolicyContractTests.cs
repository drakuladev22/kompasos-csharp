using System;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// DRIFT QAPISI — filial siyasətinin FORMASI 009-da qalır. <b>Canlı Postgres tələb ETMİR</b>,
/// yəni adi Windows CI qaçışında da yaşıl/qırmızıdır.
///
/// <para>
/// <b>Niyə ayrıca qapı lazımdır:</b> <see cref="BranchChatRlsIsolationTests"/> yalnız
/// <c>KOMPASOS_TEST_PG_DSN</c> verildikdə real yoxlama aparır; DSN yoxdursa erkən
/// <c>return</c> ilə YAŞIL görünür. Bu, opt-in testlərin bilinən zəifliyidir: qapı var,
/// amma çox vaxt açılmır. Bu sinif isə həmişə qaçır və siyasətin əsas hissələrinin
/// miqrasiyadan SİLİNMƏDİYİNİ sübut edir.
/// </para>
///
/// <para>
/// Burada predikatın MƏNTİQİ yoxlanmır (onu yalnız Postgres icra edə bilər) — yoxlanan
/// odur ki, daralmanı təşkil edən dörd tikinti blokunun hamısı yerindədir. Onlardan biri
/// silinsə, filial təcridi sükutla açılardı.
/// </para>
/// </summary>
public class BranchPolicyContractTests
{
    [Theory]
    [InlineData("support_tickets")]
    [InlineData("support_messages")]
    public void Siyaset_009_faylindan_DEQIQ_bir_defe_cixarilir(string table)
    {
        // Çıxarış tapılmasa/çox tapsa `PolicyFromMigration` istisna atır — yəni bu çağırışın
        // özü müqavilədir: «siyasəti tapa bilmirəmsə, yoxlamamalı deyil, DAYANMALIYAM».
        var policy = BranchRlsFixture.PolicyFromMigration(table);

        Assert.Contains("CREATE POLICY tenant_isolation", policy, StringComparison.Ordinal);
        Assert.Contains("rls_test." + table, policy, StringComparison.Ordinal);
    }

    [Fact]
    public void Bilet_siyaseti_filial_daralmasinin_DORD_blokunu_dasiyir()
    {
        var policy = BranchRlsFixture.PolicyFromMigration("support_tickets");

        // 1. Aktorun filialı — daralmanın oxu.
        Assert.Contains("current_actor_store_id()", policy, StringComparison.Ordinal);
        // 2. Danışığı açan şəxs özü də görməlidir.
        Assert.Contains("opened_by", policy, StringComparison.Ordinal);
        // 3. Sonradan qoşulan filiallar.
        Assert.Contains("support_participants", policy, StringComparison.Ordinal);
        // 4. Daralma YALNIZ BRANCH-ə aiddir — bu şərt silinsə texniki dəstək də bağlanardı.
        Assert.Contains("channel <> 'BRANCH'", policy, StringComparison.Ordinal);
    }

    [Fact]
    public void Vendor_qolu_HER_IKI_siyasetde_qorunur()
    {
        // 008 bütün siyasətlərə master qolunu əlavə etmişdi. 009 onları YENİDƏN yazır —
        // qolu köçürməyi unutsaydıq, Root scope yenidən sıfır sətir görərdi (sessiyanın
        // əvvəlində tapılan 104-policy qüsurunun eynisi).
        foreach (var table in new[] { "support_tickets", "support_messages" })
        {
            var policy = BranchRlsFixture.PolicyFromMigration(table);
            Assert.Contains("current_is_master()", policy, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Test_muhitine_uygunlasdirma_MENTIQI_deyismir()
    {
        // Yalnız mühit adları əvəzlənir. `kompasos.` qalıqı test sxemində mövcud olmayan
        // obyektə müraciət deməkdir — sorğu 42P01 ilə düşərdi.
        var policy = BranchRlsFixture.PolicyFromMigration("support_tickets");

        Assert.DoesNotContain("kompasos.", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("public.current_is_master", policy, StringComparison.Ordinal);

        // Enum cast-ı atılıb (test cədvəlində `channel` sadə mətndir), lakin müqayisənin
        // ÖZÜ qalmalıdır — atılsaydı daralma bütün kanallara yayılardı.
        Assert.DoesNotContain("::rls_test.support_channel", policy, StringComparison.Ordinal);
        Assert.Contains("channel <> 'BRANCH'", policy, StringComparison.Ordinal);
    }
}
