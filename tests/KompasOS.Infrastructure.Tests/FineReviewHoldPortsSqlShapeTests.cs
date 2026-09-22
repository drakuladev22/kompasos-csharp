using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KompasOS.Core.Domain.Auth;
using KompasOS.Core.Domain.Fines;
using KompasOS.Core.Domain.ValueObjects;
using KompasOS.Core.Interfaces;
using KompasOS.Infrastructure.Database;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// Y-30 saxlama qapılarının İKİ portu — <see cref="SupabaseFineEvidenceSyncReader"/> (T3) və
/// <see cref="SupabaseFineReviewEmployeeStatusReader"/> (D2) — canlı DB olmadan yoxlanılan
/// invariantlar (<c>StoreTaskPortsSqlShapeTests</c> naxışı).
///
/// <para>
/// Bu iki port «[Bütün Filiallara Göndər]» düyməsi ilə işçinin maaşından pul kəsilməsi
/// arasındakı YEGANƏ qapıdır. Hər ikisinin səhvi EKRANDA NORMAL görünür — cərimə sadəcə
/// nəşr olunur — ona görə forma və fail-closed semantikası sətir səviyyəsində kilidlənir.
/// </para>
/// </summary>
// Bu sinif BOŞ Postgres-də işləyə BİLMİR: sorğular `kompasos.*` production sxemasına
// dəyir (42P01). Ona görə `Postgres` deyil, `KompasosSchema` trait-i — CI-nin konteyner
// job-u onu SÜZÜR, çünki konteyner boş qalxır. Real dev DSN veriləndə (ci.yml,
// KOMPASOS_TEST_PG_DSN sirri) həmin testlər Windows job-unda qaçır.
[Trait("Requires", "KompasosSchema")]
public class FineReviewHoldPortsSqlShapeTests
{
    // ═════════════ T3 — sübutun HƏQİQƏTƏN Drive-da olması ═════════════ //

    /// <summary>
    /// <b>Bu faylın ƏN VACİB testi.</b> «Yükləndi» şərti İKİ sütunun BİRLİKDƏ təsdiqidir.
    /// <para>
    /// Səbəb: <c>evidence_upload_status</c> sütununun DB defoltu <c>'SYNCED'</c>-dir və
    /// <c>SupabaseFineRepository</c>-nin INSERT sütun siyahısında o sütun YOXDUR — yəni
    /// yeni yaradılan HƏR cərimə, şəkli hələ diskdə növbədə gözləyərkən, bazada
    /// <c>'SYNCED'</c> görünür. Yalnız statusa baxan sorğu həmişə «hər şey yüklənib»
    /// deyərdi və Y-30 qapısı canlı sistemdə TAM HƏRƏKƏTSİZ qalardı.
    /// </para>
    /// </summary>
    [Fact]
    public void Subut_Sorgusu_Yuklendi_Qerarini_Status_VE_Drive_Fayl_ID_sine_Esaslandirir()
    {
        var sql = Squeeze(SupabaseFineEvidenceSyncReader.UnsyncedEvidenceSql);

        Assert.Contains("f.evidence_upload_status::text = 'SYNCED'", sql, StringComparison.Ordinal);
        Assert.Contains("AND f.evidence_drive_file_id IS NOT NULL", sql, StringComparison.Ordinal);
        // Boş sətir `NULL` deyil, amma fayl ID-si də deyil — `IS NOT NULL` tək başına onu
        // «sübut var» sayardı.
        Assert.Contains("AND btrim(f.evidence_drive_file_id) <> ''", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>photo_evidence_url</c> MƏNBƏ DEYİL — MANUAL_CAMERA axınında o, LOKAL növbənin spool
    /// açarıdır. T3 qüsurunun kök səbəbi məhz bu iki sahənin qarışdırılmasıdır, ona görə
    /// sütunun adı sorğuda ÜMUMİYYƏTLƏ görünməməlidir.
    /// </summary>
    [Fact]
    public void Subut_Sorgusu_Lokal_Novbe_Acarina_photo_evidence_url_e_Toxunmur()
    {
        Assert.DoesNotContain("photo_evidence_url",
            SupabaseFineEvidenceSyncReader.UnsyncedEvidenceSql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Dəst nəşrində 21 filialın yüzlərlə sətri olur — sorğu <c>= ANY(@ids)</c> ilə TƏKDİR.
    /// <c>IN (...)</c> siyahısı sətir birləşdirməklə qurulsaydı bu, qadağan olunmuş dinamik
    /// SQL olardı (CLAUDE.md: 100% parametrləşdirilmiş SQL).
    /// </summary>
    [Fact]
    public void Subut_Sorgusu_Tek_Sorgudur_ANY_Massiv_Parametri_Isledir()
    {
        var sql = Squeeze(SupabaseFineEvidenceSyncReader.UnsyncedEvidenceSql);

        Assert.Contains("f.id = ANY(@ids)", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("IN (@", sql, StringComparison.Ordinal);
        // Bir SELECT, bir FROM — N+1 gediş-gəliş naxışının forma səviyyəsində qapağı.
        Assert.Equal(1, CountOccurrences(sql, "SELECT"));
        Assert.Equal(1, CountOccurrences(sql, "FROM"));
    }

    /// <summary>
    /// Kirayəçi süzgəci SƏRTDİR. Root qolu (<c>@t::uuid IS NULL OR …</c>) burada başqa
    /// şirkətin cəriməsinin sübutunu «yerindədir» kimi oxumağa imkan verərdi.
    /// </summary>
    [Fact]
    public void Subut_Sorgusu_Sert_Tenant_Suzgeci_Isledir_Root_Qolu_YOXDUR()
    {
        var sql = Squeeze(SupabaseFineEvidenceSyncReader.UnsyncedEvidenceSql);

        Assert.Contains("f.tenant_id = @t", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("@t::uuid IS NULL", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("IS NULL OR f.tenant_id", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Sorğu sətirləri SÜZMÜR, hər soruşulan sətrin vəziyyətini QAYTARIR
    /// (<c>is_synced</c> proyeksiyası). <c>WHERE … evidence_upload_status &lt;&gt; 'SYNCED'</c>
    /// forması «tapılmayan sətir» ilə «yüklənmiş sətir»i bir-birindən ayırd edilməz edərdi və
    /// fail-closed qərarı mümkünsüz olardı.
    /// </summary>
    [Fact]
    public void Subut_Sorgusu_Vaziyyeti_Qaytarir_SQL_de_Suzmur()
    {
        var sql = Squeeze(SupabaseFineEvidenceSyncReader.UnsyncedEvidenceSql);

        Assert.Contains("AS is_synced", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("<> 'SYNCED'", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("!= 'SYNCED'", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Cərimənin MƏNBƏYİ (<c>MANUAL_CAMERA</c>) SQL-də süzülmür — «hansı mənbənin sübutu
    /// məcburidir» BİZNES qaydasıdır və <c>FineReviewUseCase</c>-də yaşayır. SQL-ə köçürülsəydi
    /// qayda iki yerdə yaşayardı və yeni mənbə növü əlavə olunanda sükutla ayrılardı.
    /// </summary>
    [Fact]
    public void Subut_Sorgusu_Menbe_Suzgecini_Domenden_Ogurlamir()
    {
        var sql = SupabaseFineEvidenceSyncReader.UnsyncedEvidenceSql;

        Assert.DoesNotContain("MANUAL_CAMERA", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("f.source", sql, StringComparison.Ordinal);
    }

    // ═════════════ T3 — FAIL-CLOSED birləşdirmə semantikası (DB-siz) ═════════════ //

    /// <summary>
    /// <b>SABOTAJ HƏDƏFİ #1.</b> Sorğu bir sətri QAYTARMAYIBSA (silinib, RLS gizlədib, yarış)
    /// həmin cərimə «yüklənməyib» sayılır və SAXLANILIR. Əks davranış — tapılmayanı sükutla
    /// «qaydasında» saymaq — məhz sübutsuz pul kəsintisi olardı.
    /// </summary>
    [Fact]
    public void Tapilmayan_Setir_Saxlanilir_Nesr_Edilmir()
    {
        var found = Guid.NewGuid();
        var missing = Guid.NewGuid();

        var unsynced = SupabaseFineEvidenceSyncReader.ResolveUnsynced(
            new[] { found, missing },
            new (Guid, bool?)[] { (found, true) });

        Assert.Equal(new[] { missing }, unsynced);
    }

    /// <summary>
    /// <b>SABOTAJ HƏDƏFİ #2.</b> Naməlum vəziyyət (<c>is_synced = NULL</c>, məs. statusu
    /// <c>NULL</c> olan legacy sətir) SAXLAMADIR. «Bilmirəm» heç vaxt «nəşr et» demək deyil.
    /// </summary>
    [Fact]
    public void Namelum_Veziyyet_NULL_Saxlanilir_Nesr_Edilmir()
    {
        var unknown = Guid.NewGuid();

        var unsynced = SupabaseFineEvidenceSyncReader.ResolveUnsynced(
            new[] { unknown },
            new (Guid, bool?)[] { (unknown, null) });

        Assert.Equal(new[] { unknown }, unsynced);
    }

    /// <summary>Açıq <c>false</c> də saxlamadır — yükləmə hələ növbədədir.</summary>
    [Fact]
    public void Yuklenmemis_Setir_Saxlanilir()
    {
        var pending = Guid.NewGuid();

        var unsynced = SupabaseFineEvidenceSyncReader.ResolveUnsynced(
            new[] { pending },
            new (Guid, bool?)[] { (pending, false) });

        Assert.Equal(new[] { pending }, unsynced);
    }

    /// <summary>
    /// Təsdiqlənmiş sətir dəstdən ÇIXIR — qapı «hər şeyi saxla» rejimində ilişib qalmır,
    /// əks halda sübutu yerində olan cərimə də heç vaxt nəşr olunmazdı.
    /// </summary>
    [Fact]
    public void Tesdiqlenmis_Setir_Nesre_Buraxilir()
    {
        var ok = Guid.NewGuid();

        var unsynced = SupabaseFineEvidenceSyncReader.ResolveUnsynced(
            new[] { ok },
            new (Guid, bool?)[] { (ok, true) });

        Assert.Empty(unsynced);
    }

    /// <summary>
    /// <b>BOŞ MASSIV «HAMISI» DEYİL</b> (layihənin yazılı müqaviləsi): heç nə soruşulmayıbsa
    /// cavab da boşdur. Burada həm də DB-yə HEÇ getmədiyi sübut olunur — çatılmaz DSN ilə
    /// istisna atılmır, çünki sorğu ümumiyyətlə göndərilmir.
    /// </summary>
    [Fact]
    public async Task Bos_Massiv_Hamisi_Demek_Deyil_Bos_Netice_Qaytarir()
    {
        var reader = EvidenceReader();

        var result = await reader.UnsyncedEvidenceIdsAsync(
            TenantScope.Create(Guid.NewGuid()), Array.Empty<Guid>());

        Assert.Empty(result);
    }

    /// <summary>Təkrar id sorğuya BİR dəfə düşür və nəticəni pozmur.</summary>
    [Fact]
    public void Tekrar_Id_ler_Sorgudan_Evvel_Teklesdirilir()
    {
        var id = Guid.NewGuid();

        var unsynced = SupabaseFineEvidenceSyncReader.ResolveUnsynced(
            new[] { id, id },
            Array.Empty<(Guid, bool?)>());

        Assert.Single(unsynced);
    }

    // ═════════════ T3 — YAZMA TƏRƏFİ (oxu portu bunsuz ölü qalır) ═════════════ //

    /// <summary>
    /// <b>SABOTAJ HƏDƏFİ #4.</b> <c>evidence_upload_status</c> INSERT sütun siyahısında
    /// OLMALIDIR. Sütun siyahıdan düşsə DB defoltu (<c>'SYNCED'</c>) tətbiq olunur və hər
    /// cərimə — şəkli hələ diskdə növbədə gözləyərkən — «yükləndi» kimi doğulur. Onda oxu
    /// portunun status yarısı heç vaxt işə düşmür və Y-30 qapısı yazılmış, testlənmiş, yaşıl,
    /// amma İSTEHSALATDA HƏRƏKƏTSİZ olur.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cerime_INSERT_i_evidence_upload_status_Sutununu_Acar_Yazir(bool hasAttendanceColumn)
    {
        var insert = InsertPart(SupabaseFineRepository.SaveSqlFor(hasAttendanceColumn));

        Assert.Contains("evidence_upload_status", insert, StringComparison.Ordinal);
        // Dəyər PARAMETRDİR və enum tipinə AÇIQ cast olunur — mətn parametrinin enum sütununa
        // mənimsəmə cast-ı PostgreSQL-də yoxdur.
        Assert.Contains("@evidenceUploadStatus::kompasos.sync_status", insert, StringComparison.Ordinal);
        Assert.DoesNotContain("'PENDING'", insert, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>QALAN İKİ ENUM SÜTUNU DA AÇIQ CAST TƏLƏB EDİR.</b>
    ///
    /// <para>
    /// <b>Nə sınmışdı (ölçüldü 2026-09-22, real bazada).</b> Yuxarıdakı test yalnız
    /// <c>evidence_upload_status</c>-u qoruyurdu, halbuki <c>fines</c> cədvəlində ÜÇ enum
    /// sütunu var: <c>source</c> (<c>fine_source</c>), <c>status</c> (<c>fine_status</c>) və
    /// <c>evidence_upload_status</c> (<c>sync_status</c>). Cast yalnız sonuncuya qoyulmuşdu,
    /// digər ikisi mətn kimi gedirdi — nəticədə HƏR manual cərimə yazılışı
    /// <c>42804: column "source" is of type fine_source but expression is of type text</c>
    /// ilə dayanırdı. Yəni funksiya canlı sxemdə ÜMUMİYYƏTLƏ işləmirdi.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə vahid testlər tutmurdu:</b> in-memory adapter enum tipi tanımır və mətni
    /// məmnuniyyətlə qəbul edir. Qüsur yalnız real Postgres sxemində görünür, ona görə
    /// qapı SQL FORMASINDA olmalıdır — davranış testində yox.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cerime_INSERT_i_Butun_Enum_Sutunlarini_Acig_Cast_Ile_Yazir(bool hasAttendanceColumn)
    {
        var insert = InsertPart(SupabaseFineRepository.SaveSqlFor(hasAttendanceColumn));

        Assert.Contains("@source::kompasos.fine_source", insert, StringComparison.Ordinal);
        Assert.Contains("@status::kompasos.fine_status", insert, StringComparison.Ordinal);
        Assert.Contains("@evidenceUploadStatus::kompasos.sync_status", insert, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>«ƏBƏDİ PENDING» TƏLƏSİNİN QAPAĞI.</b> <c>evidence_upload_status</c>
    /// <c>ON CONFLICT DO UPDATE SET</c> siyahısında OLMAMALIDIR.
    /// <para>
    /// Aqreqatda «yükləmə vəziyyəti» sahəsi yoxdur, ona görə <c>EXCLUDED</c> dəyəri həmişə
    /// yaradılış qaydasından — hələ də dolu olan <c>PhotoEvidenceUrl</c>-dan — <c>PENDING</c>
    /// hesablanır. Sütun UPDATE qoluna düşsəydi ardıcıllıq belə olardı: şəkil yüklənir →
    /// <c>SYNCED</c> → HR nəşr edir → <c>SaveAsync</c> → status SÜKUTLA yenidən <c>PENDING</c>.
    /// Sətir <c>evidence_drive_file_id</c> DOLU, statusu <c>PENDING</c> olan ziddiyyətli hala
    /// düşər və bir daha heç vaxt nəşr oluna bilməzdi.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cerime_UPSERT_i_evidence_upload_status_u_Yeniden_Yazmir(bool hasAttendanceColumn)
    {
        var update = ConflictUpdatePart(SupabaseFineRepository.SaveSqlFor(hasAttendanceColumn));

        Assert.DoesNotContain("evidence_upload_status", update, StringComparison.Ordinal);
        // Eyni səbəblə foto istinadının özü də dəyişməzdir (mövcud müqavilə — birlikdə qorunur).
        Assert.DoesNotContain("photo_evidence_url", update, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>Fotolu sətir SAXLANILIR.</b> MANUAL_CAMERA cəriməsinin şəkli yaradılış anında hələ
    /// LOKAL spool-dadır — Drive-a çatana qədər status <c>PENDING</c> olmalıdır.
    /// </summary>
    [Fact]
    public void Fotolu_Cerime_PENDING_Ile_Yazilir()
    {
        Assert.Equal("PENDING", SupabaseFineRepository.EvidenceUploadStatusFor(ManualCameraFine()));
    }

    /// <summary>
    /// <b>Fotosuz sətir SAXLANILMIR.</b> <c>AUTO_DELAY</c> / <c>AUTO_LATE_ARRIVAL</c>
    /// cərimələrinin şəkli YOXDUR və olmamalıdır. Onlara <c>PENDING</c> yazsaydıq gözlənilən
    /// heç bir yükləmə olmadığı üçün HEÇ BİR avtomatik cərimə nəşr oluna bilməzdi — sistem
    /// tamamilə dayanardı. Bu, əks istiqamətdə eyni dərəcədə ağır nasazlıqdır.
    /// </summary>
    [Fact]
    public void Fotosuz_Avtomatik_Cerime_SYNCED_Ile_Yazilir_Sistem_Dayanmir()
    {
        Assert.Equal("SYNCED", SupabaseFineRepository.EvidenceUploadStatusFor(AutoDelayFine()));
    }

    /// <summary>
    /// Boş/yalnız-boşluqlu foto istinadı «foto var» sayılmır — belə sətir gəlməyəcək
    /// yükləməni əbədi gözləyərdi.
    /// </summary>
    [Fact]
    public void Bosluqdan_Ibaret_Foto_Istinadi_Foto_Sayilmir()
    {
        Assert.Equal("SYNCED", SupabaseFineRepository.EvidenceUploadStatusFor(
            ReconstitutedFineWithPhoto("   ")));
    }

    /// <summary>
    /// <b>AZAD ETMƏ YOLU BAĞLIDIR.</b> Yükləmə tamamlananda statusu <c>SYNCED</c>-ə keçirən
    /// yeganə yer <c>PostgresUploadOwnerLinkWriter.WriteFineAsync</c>-dir və o, statusu
    /// <c>evidence_drive_file_id</c> ilə EYNİ <c>UPDATE</c>-də yazır.
    /// <para>
    /// Bu test MƏNBƏ FAYLINI oxuyur, çünki həmin sorğu <c>private</c> inline sətirdir və o
    /// fayl bu işin sahibliyindən kənardadır. Yoxlanan şey formadır: əgər kimsə statusu həmin
    /// <c>UPDATE</c>-dən çıxarsa, fotolu hər cərimə <c>PENDING</c>-də ilişib qalar və heç vaxt
    /// nəşr olunmaz — yazma tərəfinin düzəlişi məhz bu yola güvənir.
    /// </para>
    /// </summary>
    [Fact]
    public void Yukleme_Axini_Statusu_SYNCED_e_Kecirir_Ebedi_PENDING_Yoxdur()
    {
        var path = Path.Combine(
            TestPaths.RepoRoot, "src", "KompasOS.Infrastructure", "Storage",
            "PostgresUploadOwnerLinkWriter.cs");
        Assert.True(File.Exists(path), $"Yükləmə yazıcısı tapılmadı: {path}");

        var source = Squeeze(File.ReadAllText(path));

        Assert.Contains("UPDATE kompasos.fines", source, StringComparison.Ordinal);
        Assert.Contains("SET evidence_drive_file_id = @ref", source, StringComparison.Ordinal);
        Assert.Contains("evidence_upload_status = 'SYNCED'::kompasos.sync_status",
            source, StringComparison.Ordinal);
    }

    /// <summary>
    /// Yazma tərəfi ilə oxu tərəfi EYNİ cüt sütuna baxır: yazıcı <c>SYNCED</c> + fayl ID-sini
    /// birlikdə yazır, oxucu isə <c>SYNCED</c> + fayl ID-sini birlikdə tələb edir. Biri
    /// dəyişib digəri qalsaydı qapı ya həmişə açıq, ya həmişə bağlı olardı.
    /// </summary>
    [Fact]
    public void Yazma_Ve_Oxu_Terefi_Eyni_Sutun_Cutune_Baxir()
    {
        var reader = Squeeze(SupabaseFineEvidenceSyncReader.UnsyncedEvidenceSql);

        Assert.Contains("evidence_upload_status", reader, StringComparison.Ordinal);
        Assert.Contains("evidence_drive_file_id", reader, StringComparison.Ordinal);
    }

    // ═════════════ D2 — işçinin aktivliyi ═════════════ //

    /// <summary>
    /// DÖRD şərtin hamısı SQL-dədir: kirayəçi, işçi, aktivlik və anonimləşdirmə.
    /// Anonimləşdirilmiş hesab giriş edə bilmir, yəni cərimənin etiraz pəncərəsi onun üçün
    /// heç vaxt açılmaz — belə sətrə cərimə nəşr etmək struktur olaraq yanlışdır.
    /// </summary>
    [Fact]
    public void Isci_Sorgusu_Tenant_Aktivlik_Ve_Anonimlesdirme_Uzre_Suzulur()
    {
        var sql = Squeeze(SupabaseFineReviewEmployeeStatusReader.IsActiveSql);

        Assert.Contains("e.id = @id", sql, StringComparison.Ordinal);
        Assert.Contains("AND e.tenant_id = @t", sql, StringComparison.Ordinal);
        Assert.Contains("AND e.is_active = TRUE", sql, StringComparison.Ordinal);
        Assert.Contains("AND e.data_anonymized_at IS NULL", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// Kirayəçi süzgəci SƏRTDİR — Root qolu başqa şirkətin işçisini «aktiv» kimi oxuyub
    /// çarpaz-tenant cərimə nəşrinə yol açardı.
    /// </summary>
    [Fact]
    public void Isci_Sorgusunda_Root_Ucun_NULL_Qolu_YOXDUR()
    {
        var sql = Squeeze(SupabaseFineReviewEmployeeStatusReader.IsActiveSql);

        Assert.DoesNotContain("@t::uuid IS NULL", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("IS NULL OR e.tenant_id", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>EXISTS</c> forması «tapılmadı» ilə «deaktivdir»i eyni cavaba — <c>false</c> —
    /// yığır; port müqaviləsinin tələb etdiyi fail-closed davranış budur. <c>SELECT
    /// is_active</c> yazılsaydı tapılmayan sətir <c>NULL</c> verər və çağıran onu
    /// «məlum deyil» kimi yoza bilərdi.
    /// </summary>
    [Fact]
    public void Isci_Sorgusu_EXISTS_Formasindadir_Tapilmayan_Isci_Deaktiv_Sayilir()
    {
        var sql = Squeeze(SupabaseFineReviewEmployeeStatusReader.IsActiveSql);

        Assert.StartsWith("SELECT EXISTS (", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT e.is_active", sql, StringComparison.Ordinal);
    }

    // ═════════════ Ümumi: parametrləşdirmə ═════════════ //

    /// <summary>
    /// Hər iki sorğuda interpolyasiya qalığı və sətir birləşdirməsi YOXDUR — bütün dəyərlər
    /// parametrdir (CLAUDE.md: 100% parametrləşdirilmiş SQL).
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Iki_Sorguda_Da_Setir_Birlesdirmesi_Ve_Interpolyasiya_Yoxdur(int index)
    {
        var sql = BothQueries()[index];

        Assert.DoesNotContain("{", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("||", sql, StringComparison.Ordinal);
        // Guid/UUID sətir kimi yapışdırılsaydı sorğuda defis-formalı literal görünərdi.
        Assert.DoesNotContain("'00000000-", sql, StringComparison.Ordinal);
    }

    // ═════════════ Root fail-closed (DB-siz — guard sorğudan ƏVVƏLdir) ═════════════ //

    /// <summary>
    /// Root scope hər iki portda <b>istisna</b> ilə rədd edilir. Səssiz boş nəticə T3-də
    /// «hamısının sübutu yerindədir», D2-də isə «hamısı deaktivdir» kimi oxunardı — ikisi də
    /// yanlış, biri isə birbaşa sübutsuz pul kəsintisi.
    /// </summary>
    [Fact]
    public async Task Root_Scope_Her_Iki_Portda_Fail_Closed_Istisna_Atir()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => EvidenceReader().UnsyncedEvidenceIdsAsync(TenantScope.Root, new[] { Guid.NewGuid() }));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => StatusReader().IsActiveAsync(TenantScope.Root, Guid.NewGuid()));
    }

    /// <summary>
    /// DSN yoxdursa BOŞ DƏST / <c>true</c> qaytarılmır — bağlantı nasazlığı «sübut yerindədir»
    /// və ya «işçi aktivdir» kimi oxunub cəriməni nəşrə buraxardı.
    /// </summary>
    [Fact]
    public async Task DSN_Yoxdursa_Sukutlu_Musbet_Cavab_Deyil_Istisna_Qayidir()
    {
        var tenant = TenantScope.Create(Guid.NewGuid());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => EvidenceReader().UnsyncedEvidenceIdsAsync(tenant, new[] { Guid.NewGuid() }));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => StatusReader().IsActiveAsync(tenant, Guid.NewGuid()));
    }

    /// <summary>Boş işçi ID «hər işçi» demək DEYİL — tap-me-later marker-i rədd edilir.</summary>
    [Fact]
    public async Task Bos_Isci_Id_si_Redd_Edilir()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => StatusReader().IsActiveAsync(TenantScope.Create(Guid.NewGuid()), Guid.Empty));
    }

    /// <summary><c>null</c> siyahı boş siyahı DEYİL — çağırış səhvi susdurulmur.</summary>
    [Fact]
    public async Task Null_Id_Siyahisi_Redd_Edilir()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => EvidenceReader().UnsyncedEvidenceIdsAsync(TenantScope.Create(Guid.NewGuid()), null!));
    }

    [Fact]
    public async Task Null_Scope_Her_Iki_Portda_Redd_Edilir()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => EvidenceReader().UnsyncedEvidenceIdsAsync(null!, new[] { Guid.NewGuid() }));

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => StatusReader().IsActiveAsync(null!, Guid.NewGuid()));
    }

    // ═════════════ Real Postgres (opt-in) ═════════════ //
    //
    // Sətir sabitləri sütun adlarının, `::text` cast-ının və `ANY(@ids)` sintaksisinin
    // etibarlılığını sübut etmir — onu yalnız Postgres deyə bilər.

    private static readonly string? Dsn = Environment.GetEnvironmentVariable("KOMPASOS_TEST_PG_DSN");

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Sorgu_Real_Postgres_de_Plan_Qurula_Bilir(int index)
    {
        if (string.IsNullOrWhiteSpace(Dsn)) return;

        await using var conn = new NpgsqlConnection(DsnConverter.ToNpgsql(Dsn!));
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(BothQueries()[index], conn);
        FillProbeParameters(cmd);
        await using var r = await cmd.ExecuteReaderAsync(CommandBehavior.SchemaOnly, CancellationToken.None);
        Assert.True(r.FieldCount > 0);
    }

    private static void FillProbeParameters(NpgsqlCommand cmd)
    {
        void Add(string name, NpgsqlDbType type, object value)
        {
            if (!cmd.CommandText.Contains(name, StringComparison.Ordinal)) return;
            cmd.Parameters.Add(name, type).Value = value;
        }

        Add("@t", NpgsqlDbType.Uuid, Guid.Empty);
        Add("@id", NpgsqlDbType.Uuid, Guid.Empty);
        Add("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid, Array.Empty<Guid>());
    }

    // ─────────────── köməkçilər ─────────────── //

    private static string[] BothQueries() => new[]
    {
        SupabaseFineEvidenceSyncReader.UnsyncedEvidenceSql,
        SupabaseFineReviewEmployeeStatusReader.IsActiveSql,
    };

    private static SupabaseFineEvidenceSyncReader EvidenceReader() =>
        new(new UnreachableConfigManager(), NullLogger<SupabaseFineEvidenceSyncReader>.Instance);

    private static SupabaseFineReviewEmployeeStatusReader StatusReader() =>
        new(new UnreachableConfigManager());

    /// <summary>Upsert-in INSERT hissəsi — <c>ON CONFLICT</c>-ə qədər.</summary>
    private static string InsertPart(string saveSql)
    {
        var at = saveSql.IndexOf("ON CONFLICT", StringComparison.Ordinal);
        Assert.True(at > 0, "Save SQL-i `ON CONFLICT` qolu daşımır — forma gözlənildiyi kimi deyil.");
        return Squeeze(saveSql[..at]);
    }

    /// <summary>Upsert-in <c>DO UPDATE SET</c> hissəsi — keçid matrisi qapısına (WHERE) qədər.</summary>
    private static string ConflictUpdatePart(string saveSql)
    {
        var from = saveSql.IndexOf("DO UPDATE SET", StringComparison.Ordinal);
        Assert.True(from > 0, "Save SQL-i `DO UPDATE SET` qolu daşımır — forma gözlənildiyi kimi deyil.");
        var to = saveSql.IndexOf("WHERE", from, StringComparison.Ordinal);
        Assert.True(to > from, "Keçid matrisi qapısı (WHERE) tapılmadı — K-04 müqaviləsi pozulub.");
        return Squeeze(saveSql[from..to]);
    }

    private static Fine ManualCameraFine() => Fine.Issue(
        fineId: Guid.NewGuid(), tenantId: Guid.NewGuid(), employeeId: Guid.NewGuid(),
        storeId: Guid.NewGuid(), source: FineSource.ManualCamera,
        amount: new Money(25m), issuedAt: DateTimeOffset.UtcNow,
        fineTypeId: Guid.NewGuid(), issuedBy: Guid.NewGuid(),
        // MANUAL_CAMERA axınında bu, LOKAL spool açarıdır — fayl hələ Drive-da DEYİL.
        photoEvidenceUrl: "spool/2026-09-01/foto.jpg", idempotencyKey: Guid.NewGuid());

    private static Fine AutoDelayFine() => Fine.Issue(
        fineId: Guid.NewGuid(), tenantId: Guid.NewGuid(), employeeId: Guid.NewGuid(),
        storeId: Guid.NewGuid(), source: FineSource.AutoDelay,
        amount: new Money(10m), issuedAt: DateTimeOffset.UtcNow,
        leaveRequestId: Guid.NewGuid());

    /// <summary><see cref="Fine.Issue"/> boş fotonu rədd edir (domen qaydası), ona görə
    /// sərhəd halı BƏRPA yolu ilə qurulur — DB-də belə sətir mövcud ola bilər.</summary>
    private static Fine ReconstitutedFineWithPhoto(string? photo) => Fine.Reconstitute(
        id: Guid.NewGuid(), tenantId: Guid.NewGuid(), employeeId: Guid.NewGuid(),
        storeId: Guid.NewGuid(), source: FineSource.ManualCamera,
        amount: new Money(25m), issuedAt: DateTimeOffset.UtcNow,
        fineTypeId: Guid.NewGuid(), leaveRequestId: null, issuedBy: Guid.NewGuid(),
        photoEvidenceUrl: photo, idempotencyKey: Guid.NewGuid(),
        status: FineStatus.PendingReview, publishedAt: null, reviewedBy: null,
        reviewDecisionReason: null, appealWindowClosesAt: null,
        reversedBy: null, reversedAt: null, reversalReason: null,
        exportedPeriod: null, reviewBatchId: null, hasOpenAppeal: false);

    /// <summary>Çoxsətirli SQL-i tək boşluqlu sətrə çevirir (sırf müqayisə üçün).</summary>
    private static string Squeeze(string sql) =>
        System.Text.RegularExpressions.Regex.Replace(sql, @"\s+", " ").Trim();

    private static int CountOccurrences(string haystack, string needle) =>
        haystack.Split(needle, StringSplitOptions.None).Length - 1;

    /// <summary>DSN-siz konfiqurasiya — adapter «bağlantı yoxdur» qoluna düşür.</summary>
    private sealed class UnreachableConfigManager : IConfigManager
    {
        public Task<KompasConfig?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<KompasConfig?>(null);

        public bool Exists => false;

        public string ConfigFilePath => "(test)";
    }
}
